using System.Reflection;
using DuckDB.NET.Data;
using DuckDB.NET.Data.DataChunk.Reader;
using DuckDB.NET.Data.DataChunk.Writer;
using Latino.Core.Runtime;
using Latino.Core.Types;

namespace Latino.DuckLDB;

public static partial class DuckLDBPlugin
{
    #region UDF en SQL (Hito 3)

    private const int TipoUdfCadena = 0;
    private const int TipoUdfDecimal = 1;
    private const int TipoUdfLogico = 2;

    /// <summary>Candado global compartido por todas las UDF: serializa toda llamada al intérprete de Latino.</summary>
    private static readonly object CandadoInterprete = new();

    /// <summary>Id de la conexión cuya UDF está ejecutando al intérprete en el hilo actual (para detectar reentrancia).</summary>
    [ThreadStatic]
    private static string? _udfConexionId;

    private static readonly MethodInfo[] MetodosRegistroUdf = typeof(DuckDBConnection)
        .GetMethods(BindingFlags.Public | BindingFlags.Instance)
        .Where(m => m.Name == "RegisterScalarFunction" && m.IsGenericMethodDefinition)
        .ToArray();

    private static RuntimeError ErrorReentranciaUdf(string id) =>
        new(null!,
            $"No se permite la reentrancia: no se puede invocar duckldb.* sobre la conexión '{id}' desde dentro de una función " +
            "registrada con duckldb.registrarFuncion().");

    /// <summary>Excepción marcadora para que TraducirError devuelva el mensaje original de la UDF como RuntimeError.</summary>
    private sealed class ErrorFuncionRegistrada : Exception
    {
        public ErrorFuncionRegistrada(string mensaje) : base(mensaje) { }
    }

    private static void ValidarNombreFuncionUdf(string nombre)
    {
        bool valido = nombre.Length is > 0 and <= 128;
        for (int i = 0; valido && i < nombre.Length; i++)
        {
            char c = nombre[i];
            if (c == '_' || (c < 128 && char.IsLetter(c))) continue;
            if (i > 0 && c is >= '0' and <= '9') continue;
            valido = false;
        }
        if (!valido)
            throw new RuntimeError(null!,
                $"duckldb.registrarFuncion(): 'nombre' inválido '{nombre}'. Usa un identificador SQL simple: letras ASCII, " +
                "dígitos o '_', sin comenzar por dígito (máximo 128 caracteres).");
    }

    private static int NormalizarTipoUdf(string etiqueta, LatinoObject? valor)
    {
        if (valor is not LatinoString s)
            throw new RuntimeError(null!,
                $"duckldb.registrarFuncion(): {etiqueta} (se recibió {(valor is null ? "nulo" : valor.TypeName)}).");
        switch (NormalizarClave(s.Value))
        {
            case "cadena": return TipoUdfCadena;
            case "decimal": return TipoUdfDecimal;
            case "logico": return TipoUdfLogico;
            default:
                throw new RuntimeError(null!,
                    $"duckldb.registrarFuncion(): {etiqueta} '{s.Value}'. Válidos: cadena, decimal, logico.");
        }
    }

    private static Type TipoClrUdf(int tipo) => tipo switch
    {
        TipoUdfCadena => typeof(string),
        TipoUdfDecimal => typeof(double),
        _ => typeof(bool)
    };

    private static string NombreTipoUdf(int tipo) => tipo switch
    {
        TipoUdfCadena => "cadena",
        TipoUdfDecimal => "decimal",
        _ => "logico"
    };

    private static LatinoObject LeerArgumentoUdf(IDuckDBDataReader lector, ulong indice, int tipo)
    {
        switch (tipo)
        {
            case TipoUdfCadena: return new LatinoString(lector.GetValue<string>(indice));
            case TipoUdfDecimal: return new LatinoNumber(lector.GetValue<double>(indice));
            default: return new LatinoBoolean(lector.GetValue<bool>(indice));
        }
    }

    private static void EscribirResultadoUdf(IDuckDBDataWriter escritor, ulong indice, int tipoSalida, object? valor)
    {
        if (valor is null)
        {
            escritor.WriteNull(indice);
            return;
        }
        switch (tipoSalida)
        {
            case TipoUdfCadena: escritor.WriteValue((string)valor, indice); break;
            case TipoUdfDecimal: escritor.WriteValue((double)valor, indice); break;
            default: escritor.WriteValue((bool)valor, indice); break;
        }
    }

    private static object? ConvertirResultadoUdf(string nombre, int tipoSalida, LatinoObject? resultado)
    {
        if (EsNulo(resultado)) return null;
        switch (tipoSalida)
        {
            case TipoUdfCadena when resultado is LatinoString s:
                return s.Value;
            case TipoUdfDecimal when resultado is LatinoNumber n:
                return n.Value;
            case TipoUdfLogico when resultado is LatinoBoolean b:
                return b.Value;
            default:
                throw new ErrorFuncionRegistrada(
                    $"La función registrada '{nombre}' debe devolver {NombreTipoUdf(tipoSalida)} " +
                    $"(se recibió {resultado!.TypeName}).");
        }
    }

    /// <summary>
    /// Llama al callback de Latino bajo el candado global del intérprete y con la marca de reentrancia activa.
    /// Devuelve el valor CLR listo para escribir en DuckDB (string, double, bool o null para SQL NULL).
    /// </summary>
    private static object? InvocarUdf(DbEntry entry, Interpreter interp, string nombre, int tipoSalida, ICallable funcion,
        LatinoObject[] argumentos)
    {
        lock (CandadoInterprete)
        {
            string? conexionAnterior = _udfConexionId;
            _udfConexionId = entry.Id;
            try
            {
                LatinoObject? resultado;
                try
                {
                    resultado = funcion.Call(interp, new List<LatinoObject>(argumentos));
                }
                catch (ErrorFuncionRegistrada)
                {
                    throw;
                }
                catch (RuntimeError re)
                {
                    throw new ErrorFuncionRegistrada($"La función registrada '{nombre}' falló: {re.Message}");
                }
                catch (Exception ex)
                {
                    throw new ErrorFuncionRegistrada($"La función registrada '{nombre}' falló: {ex.Message}");
                }
                return ConvertirResultadoUdf(nombre, tipoSalida, resultado);
            }
            finally
            {
                _udfConexionId = conexionAnterior;
            }
        }
    }

    private static void RegistrarFuncionEscalar(DbEntry entry, Interpreter interp, string nombre, int[] tiposEntrada,
        int tipoSalida, ICallable funcion)
    {
        int aridad = tiposEntrada.Length;
        MethodInfo? metodo = null;
        foreach (var candidato in MetodosRegistroUdf)
        {
            if (candidato.GetGenericArguments().Length == aridad + 1)
            {
                metodo = candidato;
                break;
            }
        }
        if (metodo is null)
            throw new RuntimeError(null!,
                $"duckldb.registrarFuncion(): no se encontró la sobrecarga de registro para {aridad} parámetros.");

        var tiposGenericos = new Type[aridad + 1];
        for (int i = 0; i < aridad; i++) tiposGenericos[i] = TipoClrUdf(tiposEntrada[i]);
        tiposGenericos[aridad] = TipoClrUdf(tipoSalida);
        MethodInfo cerrado = metodo.MakeGenericMethod(tiposGenericos);

        // HandlesNulls: DuckDB entrega también las filas con NULL; la acción escribe NULL sin invocar al callback.
        // IsPureFunction = false: el callback de Latino puede tener efectos secundarios; marcarlo volátil evita
        // que el optimizador lo pliegue o lo evalúe más de una vez por fila con argumentos constantes.
        var opciones = new ScalarFunctionOptions { HandlesNulls = true, IsPureFunction = false };

        object accion;
        if (aridad == 0)
        {
            accion = new Action<IDuckDBDataWriter, ulong>((escritor, cantidad) =>
            {
                for (ulong i = 0; i < cantidad; i++)
                {
                    object? valor = InvocarUdf(entry, interp, nombre, tipoSalida, funcion, Array.Empty<LatinoObject>());
                    EscribirResultadoUdf(escritor, i, tipoSalida, valor);
                }
            });
        }
        else
        {
            accion = new Action<IReadOnlyList<IDuckDBDataReader>, IDuckDBDataWriter, ulong>((lectores, escritor, cantidad) =>
            {
                var argumentos = new LatinoObject[aridad];
                for (ulong i = 0; i < cantidad; i++)
                {
                    bool hayNulo = false;
                    for (int r = 0; r < aridad; r++)
                    {
                        if (!lectores[r].IsValid(i))
                        {
                            hayNulo = true;
                            break;
                        }
                    }
                    if (hayNulo)
                    {
                        escritor.WriteNull(i);
                        continue;
                    }

                    for (int r = 0; r < aridad; r++)
                        argumentos[r] = LeerArgumentoUdf(lectores[r], i, tiposEntrada[r]);
                    object? valor = InvocarUdf(entry, interp, nombre, tipoSalida, funcion, argumentos);
                    EscribirResultadoUdf(escritor, i, tipoSalida, valor);
                }
            });
        }

        object?[] parametros = metodo.GetParameters().Length == 4
            ? new object?[] { nombre, accion, opciones, false }
            : new object?[] { nombre, accion, opciones };
        try
        {
            cerrado.Invoke(entry.Conexion, parametros);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            throw new RuntimeError(null!,
                $"duckldb.registrarFuncion(): no se pudo registrar la función '{nombre}': {ex.InnerException.Message}");
        }
    }

    [LatinoExtension("duckldb.registrarFuncion",
        Args = "db, nombre, tiposEntrada, tipoSalida, funcion",
        Help = "Registra una función escalar SQL en la conexión que invoca 'funcion' del intérprete de Latino. " +
               "tiposEntrada es una lista de 0 a 4 tipos ('cadena'|'decimal'|'logico') y tipoSalida uno de esos tipos. " +
               "Si algún argumento SQL es NULL devuelve NULL sin llamar a 'funcion'. " +
               "Las llamadas al intérprete se serializan con un candado global y no se permite invocar duckldb.* sobre la misma " +
               "conexión desde dentro de 'funcion'. Devuelve cierto si se registró.",
        Returns = "logico")]
    public static LatinoObject RegistrarFuncion(Interpreter interp, List<LatinoObject> args)
    {
        ValidarAridad("registrarFuncion", args, 5, 5);
        var entry = ObtenerEntrada(ExigirCadena("registrarFuncion", "db", args[0]));
        string nombre = ExigirTextoNoVacio("registrarFuncion", "nombre", args[1]);
        ValidarNombreFuncionUdf(nombre);

        var listaTipos = ExigirLista("registrarFuncion", "tiposEntrada", args[2]);
        if (listaTipos.Elements.Count > 4)
            throw new RuntimeError(null!,
                $"duckldb.registrarFuncion(): se admiten como máximo 4 parámetros de entrada (se recibieron {listaTipos.Elements.Count}).");
        var tiposEntrada = new int[listaTipos.Elements.Count];
        for (int i = 0; i < tiposEntrada.Length; i++)
            tiposEntrada[i] = NormalizarTipoUdf("tipo de entrada inválido", listaTipos.Elements[i]);

        int tipoSalida = NormalizarTipoUdf("tipo de salida inválido", args[3]);
        if (args[4] is not ICallable funcion)
            throw ErrorTipo("registrarFuncion", "funcion", "funcion", args[4]);

        return ConBloqueo(entry, () =>
        {
            RegistrarFuncionEscalar(entry, interp, nombre, tiposEntrada, tipoSalida, funcion);
            return new LatinoBoolean(true);
        });
    }

    #endregion
}
