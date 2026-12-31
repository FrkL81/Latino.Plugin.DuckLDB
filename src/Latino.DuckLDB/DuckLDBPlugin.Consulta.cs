using System.Text;
using DuckDB.NET.Data;
using Latino.Core.Runtime;
using Latino.Core.Types;

namespace Latino.DuckLDB;

public static partial class DuckLDBPlugin
{
    #region Helpers de consulta

    private static readonly string[] ClavesConsulta = { "maxFilas", "tiempoLimiteMs" };

    private static readonly string[] ClavesRecorrido = { "lote", "maxFilas", "tiempoLimiteMs" };

    private static readonly Dictionary<int, string> NombresTipoSentencia = new()
    {
        [0] = "INVALID",
        [1] = "SELECT",
        [2] = "INSERT",
        [3] = "UPDATE",
        [4] = "EXPLAIN",
        [5] = "DELETE",
        [6] = "PREPARE",
        [7] = "CREATE",
        [8] = "EXECUTE",
        [9] = "ALTER",
        [10] = "TRANSACTION",
        [11] = "COPY",
        [12] = "ANALYZE",
        [13] = "SET",
        [14] = "CREATE_FUNCTION",
        [15] = "DROP",
        [16] = "EXPORT",
        [17] = "PRAGMA",
        [18] = "VACUUM",
        [19] = "CALL",
        [20] = "SET",
        [21] = "LOAD",
        [22] = "RELATION",
        [23] = "INSTALL",
        [24] = "LOGICAL_PLAN",
        [25] = "ATTACH",
        [26] = "DETACH",
        [27] = "MULTI",
        [28] = "COPY_DATABASE",
        [29] = "UPDATE_EXTENSIONS",
        [30] = "MERGE_INTO"
    };

    /// <summary>
    /// Rechaza sentencias INSTALL, LOAD y UPDATE EXTENSIONS inspeccionando el tipo de cada
    /// sentencia preparada con la API C de DuckDB y, como respaldo, la primera palabra clave
    /// de cada sentencia (ignorando comentarios y literales).
    /// </summary>
    private static List<int> VerificarSentenciaSegura(DbEntry entry, string sql, string fn)
    {
        List<int> tipos;
        try
        {
            IntPtr nativa = entry.Conexion.NativeConnection.DangerousGetHandle();
            tipos = NativeDuckDb.TiposDeSentencia(nativa, sql);
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            throw new RuntimeError(null!, $"duckldb.{fn}(): no se pudo inspeccionar la sentencia con la biblioteca nativa: {ex.Message}");
        }

        // Los tipos nativos de DuckDB no distinguen INSTALL de LOAD (ambos son LOAD_STATEMENT):
        // la palabra clave inicial de cada sentencia decide cuál de los dos mensajes corresponde.
        var palabras = PalabrasClaveIniciales(sql);
        for (int i = 0; i < tipos.Count; i++)
        {
            int tipo = tipos[i];
            string palabra = i < palabras.Count ? palabras[i].ToUpperInvariant() : "";
            if (tipo == NativeDuckDb.TipoSentenciaLoad)
            {
                if (palabra is "INSTALL" or "FORCE")
                    throw new RuntimeError(null!,
                        $"duckldb.{fn}(): la sentencia INSTALL está prohibida por seguridad (permitirDescargas está desactivado por defecto).");
                throw new RuntimeError(null!,
                    $"duckldb.{fn}(): la sentencia LOAD está prohibida por seguridad. " +
                    "Las extensiones solo podrán cargarse explícitamente con duckldb.cargarExtension() en el Hito 2.");
            }
            if (tipo == NativeDuckDb.TipoSentenciaExtension)
                throw new RuntimeError(null!,
                    $"duckldb.{fn}(): la sentencia INSTALL está prohibida por seguridad (permitirDescargas está desactivado por defecto).");
            if (tipo == NativeDuckDb.TipoSentenciaUpdateExtensions)
                throw new RuntimeError(null!,
                    $"duckldb.{fn}(): la sentencia UPDATE EXTENSIONS está prohibida por seguridad (permitirDescargas está desactivado por defecto).");
        }

        // Respaldo léxico: cubre sentencias que no se pudieron preparar (p. ej. tablas inexistentes).
        foreach (string palabra in palabras)
        {
            if (string.Equals(palabra, "INSTALL", StringComparison.OrdinalIgnoreCase)
                || string.Equals(palabra, "FORCE", StringComparison.OrdinalIgnoreCase))
                throw new RuntimeError(null!,
                    $"duckldb.{fn}(): la sentencia INSTALL está prohibida por seguridad (permitirDescargas está desactivado por defecto).");
            if (string.Equals(palabra, "LOAD", StringComparison.OrdinalIgnoreCase))
                throw new RuntimeError(null!,
                    $"duckldb.{fn}(): la sentencia LOAD está prohibida por seguridad. " +
                    "Las extensiones solo podrán cargarse explícitamente con duckldb.cargarExtension() en el Hito 2.");
        }

        return tipos;
    }

    /// <summary>Devuelve el valor de texto de una columna de un diccionario, comparando claves sin distinguir mayúsculas.</summary>
    private static string ValorTexto(LatinoDictionary fila, string columna)
    {
        foreach (var par in fila.Pairs)
        {
            if (par.Key is LatinoString clave && string.Equals(clave.Value, columna, StringComparison.OrdinalIgnoreCase))
                return par.Value is LatinoString texto ? texto.Value : "";
        }
        return "";
    }

    /// <summary>Extrae la primera palabra clave de cada sentencia SQL ignorando comentarios y literales.</summary>
    private static List<string> PalabrasClaveIniciales(string sql)
    {
        var resultado = new List<string>();
        string? actual = null;
        int i = 0, n = sql.Length;
        bool esperandoInicio = true;

        while (i < n)
        {
            char c = sql[i];
            if (c == '-' && i + 1 < n && sql[i + 1] == '-')
            {
                while (i < n && sql[i] != '\n') i++;
                continue;
            }
            if (c == '/' && i + 1 < n && sql[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < n && !(sql[i] == '*' && sql[i + 1] == '/')) i++;
                i = Math.Min(n, i + 2);
                continue;
            }
            if (c == '\'' || c == '"')
            {
                char comilla = c;
                i++;
                while (i < n)
                {
                    if (sql[i] == comilla)
                    {
                        if (i + 1 < n && sql[i + 1] == comilla) { i += 2; continue; }
                        i++;
                        break;
                    }
                    i++;
                }
                esperandoInicio = false;
                continue;
            }
            if (c == ';')
            {
                if (actual is not null) { resultado.Add(actual); actual = null; }
                esperandoInicio = true;
                i++;
                continue;
            }
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (esperandoInicio)
            {
                if (char.IsLetter(c) || c == '_')
                {
                    int inicio = i;
                    while (i < n && (char.IsLetterOrDigit(sql[i]) || sql[i] == '_')) i++;
                    actual = sql.Substring(inicio, i - inicio);
                    esperandoInicio = false;
                    continue;
                }
                esperandoInicio = false;
            }
            i++;
        }
        if (actual is not null) resultado.Add(actual);
        return resultado;
    }

    private static void AplicarParametros(DuckDBCommand cmd, LatinoObject? parametros, string fn)
    {
        if (EsNulo(parametros)) return;
        if (parametros is LatinoList lista)
        {
            foreach (var elemento in lista.Elements)
            {
                var parametro = new DuckDBParameter { Value = Conversor.AHaciaParametro(elemento) };
                cmd.Parameters.Add(parametro);
            }
            return;
        }
        if (parametros is LatinoDictionary dic)
        {
            foreach (var par in dic.Pairs)
            {
                string nombre = ClaveDe(par.Key, fn, "params");
                if (nombre.StartsWith('$')) nombre = nombre[1..];
                if (nombre.Length == 0)
                    throw new RuntimeError(null!, $"duckldb.{fn}(): los nombres de 'params' no pueden estar vacíos.");
                cmd.Parameters.Add(new DuckDBParameter(nombre, Conversor.AHaciaParametro(par.Value)));
            }
            return;
        }
        throw ErrorTipo(fn, "params", "lista o diccionario", parametros);
    }

    private static DuckDBCommand CrearComando(DbEntry entry, string sql, LatinoObject? parametros, string fn, bool streaming)
    {
        var cmd = entry.Conexion.CreateCommand();
        cmd.CommandText = sql;
        cmd.UseStreamingMode = streaming;
        AplicarParametros(cmd, parametros, fn);
        return cmd;
    }

    private static List<string> UnicizarNombres(IReadOnlyList<string> nombres)
    {
        var usados = new HashSet<string>(StringComparer.Ordinal);
        var resultado = new List<string>(nombres.Count);
        foreach (string nombre in nombres)
        {
            string baseNombre = string.IsNullOrEmpty(nombre) ? "columna" : nombre;
            string candidato = baseNombre;
            int sufijo = 0;
            while (!usados.Add(candidato))
            {
                sufijo++;
                candidato = baseNombre + "_" + sufijo.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            resultado.Add(candidato);
        }
        return resultado;
    }

    private sealed class LectorFilas : IDisposable
    {
        public required DuckDBDataReader Lector { get; init; }
        public required List<string> Nombres { get; init; }
        public required List<string> Tipos { get; init; }

        public LatinoDictionary LeerFila()
        {
            var fila = Conversor.NuevoDiccionario();
            for (int i = 0; i < Nombres.Count; i++)
                fila.Pairs[new LatinoString(Nombres[i])] = LeerValor(i);
            return fila;
        }

        /// <summary>Lee la columna indicada de la fila actual con el lector tipado adecuado.</summary>
        public LatinoObject LeerValor(int i)
        {
            object? valor;
            if (Lector.IsDBNull(i))
            {
                valor = null;
            }
            else if (Tipos[i].StartsWith("INTERVAL", StringComparison.OrdinalIgnoreCase))
            {
                // DuckDB.NET convierte INTERVAL a TimeSpan en GetValue y falla si hay meses;
                // la lectura tipada conserva meses, días y microsegundos exactos.
                valor = Lector.GetFieldValue<DuckDB.NET.Native.DuckDBInterval>(i);
            }
            else if (Tipos[i].StartsWith("DECIMAL", StringComparison.OrdinalIgnoreCase))
            {
                // GetValue devuelve System.Decimal (máx. ~28-29 dígitos); la lectura tipada
                // conserva los 38 dígitos de DECIMAL(p, s) sin redondeo.
                valor = Lector.GetFieldValue<DuckDB.NET.Native.DuckDBDecimal>(i);
            }
            else
            {
                valor = Lector.GetValue(i);
            }
            return Conversor.DesdeValor(valor, Tipos[i]);
        }

        public void Dispose() => Lector.Dispose();
    }

    private static LectorFilas AbrirLector(DuckDBCommand cmd)
    {
        var lector = cmd.ExecuteReader();
        try
        {
            int columnas = lector.FieldCount;
            var nombres = new List<string>(columnas);
            var tipos = new List<string>(columnas);
            for (int i = 0; i < columnas; i++)
            {
                nombres.Add(lector.GetName(i));
                tipos.Add(lector.GetDataTypeName(i));
            }
            return new LectorFilas { Lector = lector, Nombres = UnicizarNombres(nombres), Tipos = tipos };
        }
        catch
        {
            lector.Dispose();
            throw;
        }
    }

    private static RuntimeError ErrorMaxFilas(string fn, int maxFilas) =>
        new(null!,
            $"duckldb.{fn}(): la consulta superó el límite de maxFilas ({maxFilas} filas). " +
            "Ajusta 'maxFilas' o usa 0 para no limitar (el resultado nunca se trunca).");

    private static (int maxFilas, int tiempoLimiteMs) LeerOpcionesConsulta(string fn, LatinoObject? opciones)
    {
        var ops = LeerOpciones(fn, opciones, ClavesConsulta);
        int maxFilas = OpcionEntero(fn, ops, "maxFilas", MaxFilasDefecto, 0);
        int tiempo = OpcionEntero(fn, ops, "tiempoLimiteMs", 0, 0);
        return (maxFilas, tiempo);
    }

    private static string NombreTipo(int tipo) => NombresTipoSentencia.TryGetValue(tipo, out var nombre) ? nombre : "DESCONOCIDO";

    #endregion

    #region 2. Consulta (10)

    [LatinoExtension("duckldb.ejecutar",
        Args = "db, sql, [params]",
        Help = "Ejecuta una sentencia SQL sin devolver filas (DDL/DML/COPY/SET...). 'params' es una lista para '?' o un diccionario para '$nombre'. " +
               "Devuelve { filasAfectadas, tipo }.",
        Returns = "diccionario")]
    public static LatinoObject Ejecutar(List<LatinoObject> args)
    {
        ValidarAridad("ejecutar", args, 2, 3);
        var entry = ObtenerEntrada(ExigirCadena("ejecutar", "db", args[0]));
        string sql = ExigirTextoNoVacio("ejecutar", "sql", args[1]);
        LatinoObject? parametros = args.Count >= 3 ? args[2] : null;

        return ConBloqueo(entry, () =>
        {
            List<int> tipos = VerificarSentenciaSegura(entry, sql, "ejecutar");
            int filas;
            using (var cmd = CrearComando(entry, sql, parametros, "ejecutar", streaming: false))
            {
                filas = cmd.ExecuteNonQuery();
            }
            string tipo = tipos.Count switch
            {
                0 => "DESCONOCIDO",
                1 => NombreTipo(tipos[0]),
                _ => "MULTIPLE"
            };
            return Conversor.DiccionarioDe(
                ("filasAfectadas", new LatinoNumber(filas < 0 ? 0 : filas)),
                ("tipo", new LatinoString(tipo)));
        });
    }

    [LatinoExtension("duckldb.consultar",
        Args = "db, sql, [params], [opciones]",
        Help = "Ejecuta una consulta y devuelve una lista de diccionarios (una por fila). " +
               "Opciones: maxFilas (100000; 0 = sin límite; al superarlo lanza error) y tiempoLimiteMs (0 = sin límite).",
        Returns = "lista")]
    public static LatinoObject Consultar(List<LatinoObject> args)
    {
        ValidarAridad("consultar", args, 2, 4);
        var entry = ObtenerEntrada(ExigirCadena("consultar", "db", args[0]));
        string sql = ExigirTextoNoVacio("consultar", "sql", args[1]);
        LatinoObject? parametros = args.Count >= 3 ? args[2] : null;
        LatinoObject? opciones = args.Count >= 4 ? args[3] : null;
        var (maxFilas, tiempoLimiteMs) = LeerOpcionesConsulta("consultar", opciones);

        return ConBloqueo(entry, () =>
        {
            VerificarSentenciaSegura(entry, sql, "consultar");
            var filas = ConTiempoLimite(entry, tiempoLimiteMs, () =>
            {
                var resultado = new List<LatinoObject>();
                using var cmd = CrearComando(entry, sql, parametros, "consultar", streaming: true);
                using var lector = AbrirLector(cmd);
                while (lector.Lector.Read())
                {
                    if (maxFilas > 0 && resultado.Count >= maxFilas)
                        throw ErrorMaxFilas("consultar", maxFilas);
                    resultado.Add(lector.LeerFila());
                }
                return resultado;
            });
            return new LatinoList(filas);
        });
    }

    [LatinoExtension("duckldb.consultarUno",
        Args = "db, sql, [params]",
        Help = "Ejecuta una consulta y devuelve el primer registro como diccionario, o nulo si no hay filas.",
        Returns = "diccionario | nulo")]
    public static LatinoObject ConsultarUno(List<LatinoObject> args)
    {
        ValidarAridad("consultarUno", args, 2, 3);
        var entry = ObtenerEntrada(ExigirCadena("consultarUno", "db", args[0]));
        string sql = ExigirTextoNoVacio("consultarUno", "sql", args[1]);
        LatinoObject? parametros = args.Count >= 3 ? args[2] : null;

        return ConBloqueo(entry, () =>
        {
            VerificarSentenciaSegura(entry, sql, "consultarUno");
            using var cmd = CrearComando(entry, sql, parametros, "consultarUno", streaming: true);
            using var lector = AbrirLector(cmd);
            if (!lector.Lector.Read()) return LatinoNull.Instance;
            return lector.LeerFila();
        });
    }

    [LatinoExtension("duckldb.valor",
        Args = "db, sql, [params]",
        Help = "Ejecuta una consulta y devuelve el valor escalar de la primera columna de la primera fila, o nulo si no hay filas.",
        Returns = "cualquiera")]
    public static LatinoObject Valor(List<LatinoObject> args)
    {
        ValidarAridad("valor", args, 2, 3);
        var entry = ObtenerEntrada(ExigirCadena("valor", "db", args[0]));
        string sql = ExigirTextoNoVacio("valor", "sql", args[1]);
        LatinoObject? parametros = args.Count >= 3 ? args[2] : null;

        return ConBloqueo(entry, () =>
        {
            VerificarSentenciaSegura(entry, sql, "valor");
            using var cmd = CrearComando(entry, sql, parametros, "valor", streaming: true);
            using var lector = AbrirLector(cmd);
            if (lector.Nombres.Count == 0)
                throw new RuntimeError(null!, "duckldb.valor(): la consulta no devolvió columnas.");
            if (!lector.Lector.Read()) return LatinoNull.Instance;
            return lector.LeerValor(0);
        });
    }

    [LatinoExtension("duckldb.consultarColumnas",
        Args = "db, sql, [params]",
        Help = "Ejecuta una consulta y devuelve el resultado por columnas: diccionario { columna: [valores...] }. " +
               "Aplica el límite por defecto de 100000 filas (al superarlo lanza error).",
        Returns = "diccionario")]
    public static LatinoObject ConsultarColumnas(List<LatinoObject> args)
    {
        ValidarAridad("consultarColumnas", args, 2, 3);
        var entry = ObtenerEntrada(ExigirCadena("consultarColumnas", "db", args[0]));
        string sql = ExigirTextoNoVacio("consultarColumnas", "sql", args[1]);
        LatinoObject? parametros = args.Count >= 3 ? args[2] : null;

        return ConBloqueo(entry, () =>
        {
            VerificarSentenciaSegura(entry, sql, "consultarColumnas");
            using var cmd = CrearComando(entry, sql, parametros, "consultarColumnas", streaming: true);
            using var lector = AbrirLector(cmd);
            int columnas = lector.Nombres.Count;
            var listas = new List<LatinoObject>[columnas];
            for (int i = 0; i < columnas; i++) listas[i] = new List<LatinoObject>();

            int filas = 0;
            while (lector.Lector.Read())
            {
                if (filas >= MaxFilasDefecto) throw ErrorMaxFilas("consultarColumnas", MaxFilasDefecto);
                for (int i = 0; i < columnas; i++)
                    listas[i].Add(lector.LeerValor(i));
                filas++;
            }

            var resultado = Conversor.NuevoDiccionario();
            for (int i = 0; i < columnas; i++)
                resultado.Pairs[new LatinoString(lector.Nombres[i])] = new LatinoList(listas[i]);
            return resultado;
        });
    }

    [LatinoExtension("duckldb.recorrer",
        Args = "db, sql, funcion, [params], [opciones]",
        Help = "Recorre el resultado de una consulta llamando a 'funcion'. Con lote=1 (defecto) llama funcion(fila, indice); " +
               "con lote>1 llama funcion(listaDeFilas, indiceLote). Si la función devuelve falso se detiene. " +
               "Opciones: lote (1), maxFilas (100000; 0 = sin límite) y tiempoLimiteMs (0 = sin límite). Devuelve las filas procesadas.",
        Returns = "decimal")]
    public static LatinoObject Recorrer(Interpreter interp, List<LatinoObject> args)
    {
        ValidarAridad("recorrer", args, 3, 5);
        var entry = ObtenerEntrada(ExigirCadena("recorrer", "db", args[0]));
        string sql = ExigirTextoNoVacio("recorrer", "sql", args[1]);
        if (args[2] is not ICallable callback)
            throw ErrorTipo("recorrer", "funcion", "funcion", args[2]);
        LatinoObject? parametros = args.Count >= 4 ? args[3] : null;
        LatinoObject? opciones = args.Count >= 5 ? args[4] : null;

        var ops = LeerOpciones("recorrer", opciones, ClavesRecorrido);
        int lote = OpcionEntero("recorrer", ops, "lote", 1, 1);
        int maxFilas = OpcionEntero("recorrer", ops, "maxFilas", MaxFilasDefecto, 0);
        int tiempoLimiteMs = OpcionEntero("recorrer", ops, "tiempoLimiteMs", 0, 0);

        return ConBloqueo(entry, () =>
        {
            VerificarSentenciaSegura(entry, sql, "recorrer");
            return ConTiempoLimite(entry, tiempoLimiteMs, () =>
            {
                using var cmd = CrearComando(entry, sql, parametros, "recorrer", streaming: true);
                using var lector = AbrirLector(cmd);
                long procesadas = 0;
                long indiceLote = 0;
                var acumulado = lote > 1 ? new List<LatinoObject>(lote) : null;

                while (lector.Lector.Read())
                {
                    if (maxFilas > 0 && procesadas >= maxFilas)
                        throw ErrorMaxFilas("recorrer", maxFilas);

                    var fila = lector.LeerFila();
                    procesadas++;

                    if (lote == 1)
                    {
                        var respuesta = callback.Call(interp, new List<LatinoObject>
                        {
                            fila, new LatinoNumber(procesadas - 1)
                        });
                        if (respuesta is LatinoBoolean b && !b.Value) break;
                    }
                    else
                    {
                        acumulado!.Add(fila);
                        if (acumulado.Count == lote)
                        {
                            var respuesta = callback.Call(interp, new List<LatinoObject>
                            {
                                new LatinoList(new List<LatinoObject>(acumulado)), new LatinoNumber(indiceLote)
                            });
                            indiceLote++;
                            acumulado.Clear();
                            if (respuesta is LatinoBoolean b && !b.Value) break;
                        }
                    }
                }

                if (lote > 1 && acumulado is { Count: > 0 })
                {
                    callback.Call(interp, new List<LatinoObject>
                    {
                        new LatinoList(acumulado), new LatinoNumber(indiceLote)
                    });
                }

                return (LatinoObject)new LatinoNumber(procesadas);
            });
        });
    }

    [LatinoExtension("duckldb.transaccion",
        Args = "db, funcion",
        Help = "Ejecuta 'funcion(db)' dentro de una transacción: hace COMMIT si termina bien y ROLLBACK si lanza un error. " +
               "Devuelve el valor retornado por la función. No se permiten transacciones anidadas.",
        Returns = "cualquiera")]
    public static LatinoObject Transaccion(Interpreter interp, List<LatinoObject> args)
    {
        ValidarAridad("transaccion", args, 2, 2);
        string id = ExigirCadena("transaccion", "db", args[0]);
        if (args[1] is not ICallable callback)
            throw ErrorTipo("transaccion", "funcion", "funcion", args[1]);

        var entry = ObtenerEntrada(id);
        lock (entry.SyncRoot)
        {
            if (entry.Cerrada)
                throw new RuntimeError(null!, $"Conexión inválida o ya cerrada: '{id}'.");
            if (entry.TransaccionActiva > 0)
                throw new RuntimeError(null!, "No se permiten transacciones anidadas en DuckDB.");

            entry.TransaccionActiva++;
            DuckDBTransaction? transaccion = null;
            bool confirmada = false;
            try
            {
                transaccion = entry.Conexion.BeginTransaction();
                LatinoObject resultado;
                try
                {
                    resultado = callback.Call(interp, new List<LatinoObject> { new LatinoString(id) });
                }
                catch
                {
                    try { transaccion.Rollback(); } catch { /* mejor esfuerzo */ }
                    transaccion = null;
                    throw;
                }

                transaccion.Commit();
                confirmada = true;
                return resultado;
            }
            catch (RuntimeError)
            {
                throw;
            }
            catch (DuckDBException ex)
            {
                throw TraducirError(ex, "duckldb.transaccion()");
            }
            finally
            {
                if (!confirmada && transaccion is not null)
                {
                    try { transaccion.Rollback(); } catch { /* mejor esfuerzo */ }
                }
                try { transaccion?.Dispose(); } catch { /* mejor esfuerzo */ }
                entry.TransaccionActiva--;
            }
        }
    }

    [LatinoExtension("duckldb.explicar",
        Args = "db, sql",
        Help = "Devuelve el plan lógico y físico de una consulta como { logico, fisico } (EXPLAIN).",
        Returns = "diccionario")]
    public static LatinoObject Explicar(List<LatinoObject> args)
    {
        ValidarAridad("explicar", args, 2, 2);
        var entry = ObtenerEntrada(ExigirCadena("explicar", "db", args[0]));
        string sql = ExigirTextoNoVacio("explicar", "sql", args[1]);

        return ConBloqueo(entry, () =>
        {
            VerificarSentenciaSegura(entry, sql, "explicar");
            string? logico = null, fisico = null;
            using (var cmd = CrearComando(entry, "EXPLAIN " + sql, null, "explicar", streaming: false))
            using (var lector = AbrirLector(cmd))
            {
                while (lector.Lector.Read())
                {
                    var fila = lector.LeerFila();
                    string clave = ValorTexto(fila, "explain_key");
                    string valor = ValorTexto(fila, "explain_value");
                    if (string.Equals(clave, "logical_plan", StringComparison.OrdinalIgnoreCase)) logico = valor;
                    else if (string.Equals(clave, "physical_plan", StringComparison.OrdinalIgnoreCase)) fisico = valor;
                }
            }
            return Conversor.DiccionarioDe(
                ("logico", logico is null ? LatinoNull.Instance : new LatinoString(logico)),
                ("fisico", fisico is null ? LatinoNull.Instance : new LatinoString(fisico)));
        });
    }

    private static LatinoObject DescribirSql(DbEntry entry, string sql, string fn, string comando)
    {
        VerificarSentenciaSegura(entry, sql, fn);
        using var cmd = CrearComando(entry, comando + " " + sql, null, fn, streaming: false);
        using var lector = AbrirLector(cmd);
        var resultado = new List<LatinoObject>();
        while (lector.Lector.Read())
        {
            var fila = lector.LeerFila();
            var salida = Conversor.NuevoDiccionario();
            salida.Pairs[new LatinoString("nombre")] = ValorDe(fila, "column_name", LatinoNull.Instance);
            salida.Pairs[new LatinoString("tipo")] = ValorDe(fila, "column_type", LatinoNull.Instance);
            LatinoObject nulo = ValorDe(fila, "null", new LatinoString("YES"));
            salida.Pairs[new LatinoString("permiteNulos")] = nulo is LatinoString ns
                ? new LatinoBoolean(string.Equals(ns.Value, "YES", StringComparison.OrdinalIgnoreCase))
                : new LatinoBoolean(false);
            salida.Pairs[new LatinoString("clave")] = ValorDe(fila, "key", LatinoNull.Instance);
            salida.Pairs[new LatinoString("porDefecto")] = ValorDe(fila, "default", LatinoNull.Instance);
            salida.Pairs[new LatinoString("extra")] = ValorDe(fila, "extra", LatinoNull.Instance);
            resultado.Add(salida);
        }
        return new LatinoList(resultado);
    }

    private static LatinoObject ValorDe(LatinoDictionary fila, string clave, LatinoObject defecto) =>
        fila.Pairs.TryGetValue(new LatinoString(clave), out var valor) ? valor : defecto;

    [LatinoExtension("duckldb.describir",
        Args = "db, sql",
        Help = "Describe las columnas del resultado de una consulta o de una tabla (DESCRIBE): " +
               "devuelve una lista de { nombre, tipo, permiteNulos, clave, porDefecto, extra }.",
        Returns = "lista")]
    public static LatinoObject Describir(List<LatinoObject> args)
    {
        ValidarAridad("describir", args, 2, 2);
        var entry = ObtenerEntrada(ExigirCadena("describir", "db", args[0]));
        string sql = ExigirTextoNoVacio("describir", "sql", args[1]);

        return ConBloqueo(entry, () => DescribirSql(entry, sql, "describir", "DESCRIBE"));
    }

    [LatinoExtension("duckldb.resumir",
        Args = "db, sql",
        Help = "Devuelve el resumen estadístico (SUMMARIZE) del resultado de una consulta o de una tabla.",
        Returns = "lista")]
    public static LatinoObject Resumir(List<LatinoObject> args)
    {
        ValidarAridad("resumir", args, 2, 2);
        var entry = ObtenerEntrada(ExigirCadena("resumir", "db", args[0]));
        string sql = ExigirTextoNoVacio("resumir", "sql", args[1]);

        return ConBloqueo(entry, () =>
        {
            VerificarSentenciaSegura(entry, sql, "resumir");
            using var cmd = CrearComando(entry, "SUMMARIZE " + sql, null, "resumir", streaming: false);
            using var lector = AbrirLector(cmd);
            var resultado = new List<LatinoObject>();
            while (lector.Lector.Read())
                resultado.Add(lector.LeerFila());
            return new LatinoList(resultado);
        });
    }

    #endregion
}
