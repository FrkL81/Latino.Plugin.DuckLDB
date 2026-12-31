using System.Globalization;
using System.Text;
using DuckDB.NET.Data;
using Latino.Core.Runtime;
using Latino.Core.Types;

namespace Latino.DuckLDB;

public static partial class DuckLDBPlugin
{
    #region Helpers de datos

    /// <summary>Entrecomilla un identificador (posiblemente calificado con '.') y duplica comillas internas.</summary>
    private static string EntrecomillarIdentificador(string fn, string parametro, string nombre, bool permitirCalificado = true)
    {
        if (string.IsNullOrWhiteSpace(nombre))
            throw new RuntimeError(null!, $"duckldb.{fn}(): '{parametro}' no puede estar vacío.");
        if (nombre.IndexOf('\0') >= 0)
            throw new RuntimeError(null!, $"duckldb.{fn}(): '{parametro}' no puede contener el carácter nulo.");

        string[] partes = permitirCalificado ? nombre.Split('.') : new[] { nombre };
        var sb = new StringBuilder();
        foreach (string parte in partes)
        {
            if (parte.Length == 0)
                throw new RuntimeError(null!, $"duckldb.{fn}(): nombre de tabla inválido '{nombre}'.");
            if (sb.Length > 0) sb.Append('.');
            sb.Append('"').Append(parte.Replace("\"", "\"\"")).Append('"');
        }
        return sb.ToString();
    }

    private static string EntrecomillarColumna(string nombre) => "\"" + nombre.Replace("\"", "\"\"") + "\"";

    private static (string esquema, string tabla) PartesDeTabla(string nombre)
    {
        int punto = nombre.LastIndexOf('.');
        if (punto < 0) return ("", nombre);
        return (nombre[..punto], nombre[(punto + 1)..]);
    }

    private static bool ExisteTablaInterno(DuckDBConnection conexion, string tabla)
    {
        var (esquema, nombre) = PartesDeTabla(tabla);
        using var cmd = conexion.CreateCommand();
        if (esquema.Length == 0)
        {
            cmd.CommandText = "SELECT count(*) FROM information_schema.tables WHERE table_schema = current_schema() AND lower(table_name) = lower(?)";
            cmd.Parameters.Add(new DuckDBParameter { Value = nombre });
        }
        else
        {
            cmd.CommandText = "SELECT count(*) FROM information_schema.tables WHERE lower(table_schema) = lower(?) AND lower(table_name) = lower(?)";
            cmd.Parameters.Add(new DuckDBParameter { Value = esquema });
            cmd.Parameters.Add(new DuckDBParameter { Value = nombre });
        }
        object? resultado = cmd.ExecuteScalar();
        return resultado is not null and not DBNull && Convert.ToInt64(resultado, CultureInfo.InvariantCulture) > 0;
    }

    private static List<LatinoDictionary> LeerFilasComoDiccionarios(string fn, string parametro, LatinoObject? valor)
    {
        var lista = ExigirLista(fn, parametro, valor);
        var filas = new List<LatinoDictionary>(lista.Elements.Count);
        int indice = 0;
        foreach (var elemento in lista.Elements)
        {
            if (elemento is not LatinoDictionary dic)
                throw new RuntimeError(null!, $"duckldb.{fn}(): cada elemento de '{parametro}' debe ser un diccionario (el elemento {indice} es '{elemento.TypeName}').");
            filas.Add(dic);
            indice++;
        }
        return filas;
    }

    private static List<string> ColumnasDeFilas(string fn, List<LatinoDictionary> filas)
    {
        var columnas = new List<string>();
        foreach (var fila in filas)
        {
            foreach (var par in fila.Pairs)
            {
                string clave = ClaveDe(par.Key, fn, "filas");
                if (clave.Length == 0)
                    throw new RuntimeError(null!, $"duckldb.{fn}(): los nombres de columna no pueden estar vacíos.");
                if (!columnas.Contains(clave, StringComparer.Ordinal)) columnas.Add(clave);
            }
        }
        return columnas;
    }

    private static string InferirTipo(IReadOnlyList<LatinoObject> valores, string fn, string columna, int profundidad)
    {
        if (profundidad > 8)
            throw new RuntimeError(null!, $"duckldb.{fn}(): la columna '{columna}' es demasiado profunda para inferir su tipo; especifica 'esquema'.");

        var noNulos = new List<LatinoObject>();
        foreach (var v in valores)
            if (!EsNulo(v)) noNulos.Add(v);
        if (noNulos.Count == 0) return "VARCHAR";

        bool todos = true;
        foreach (var v in noNulos) if (v is not LatinoBoolean) { todos = false; break; }
        if (todos) return "BOOLEAN";

        todos = true;
        foreach (var v in noNulos) if (v is not LatinoNumber) { todos = false; break; }
        if (todos)
        {
            bool todosEnteros = true;
            foreach (var v in noNulos)
            {
                double d = ((LatinoNumber)v).Value;
                if (double.IsNaN(d) || double.IsInfinity(d) || Math.Truncate(d) != d || d < -9.007199254740992E15 || d > 9.007199254740992E15)
                {
                    todosEnteros = false;
                    break;
                }
            }
            return todosEnteros ? "BIGINT" : "DOUBLE";
        }

        todos = true;
        foreach (var v in noNulos) if (v is not LatinoString) { todos = false; break; }
        if (todos) return "VARCHAR";

        todos = true;
        foreach (var v in noNulos) if (v is not LatinoList) { todos = false; break; }
        if (todos)
        {
            var elementos = new List<LatinoObject>();
            foreach (var v in noNulos) elementos.AddRange(((LatinoList)v).Elements);
            string tipoElemento = InferirTipo(elementos, fn, columna, profundidad + 1);
            return tipoElemento + "[]";
        }

        todos = true;
        foreach (var v in noNulos) if (v is not LatinoDictionary) { todos = false; break; }
        if (todos)
        {
            var claves = new List<string>();
            foreach (var v in noNulos)
            {
                foreach (var par in ((LatinoDictionary)v).Pairs)
                {
                    string clave = ClaveDe(par.Key, fn, columna);
                    if (!claves.Contains(clave, StringComparer.Ordinal)) claves.Add(clave);
                }
            }
            if (claves.Count == 0)
                throw new RuntimeError(null!, $"duckldb.{fn}(): no se puede inferir el tipo de la columna '{columna}' (STRUCT vacío); especifica 'esquema'.");

            var partes = new List<string>();
            foreach (string clave in claves)
            {
                var valoresCampo = new List<LatinoObject>();
                foreach (var v in noNulos)
                {
                    if (((LatinoDictionary)v).Pairs.TryGetValue(new LatinoString(clave), out var campo))
                        valoresCampo.Add(campo);
                }
                partes.Add(EntrecomillarColumna(clave) + " " + InferirTipo(valoresCampo, fn, columna + "." + clave, profundidad + 1));
            }
            return "STRUCT(" + string.Join(", ", partes) + ")";
        }

        throw new RuntimeError(null!, $"duckldb.{fn}(): tipos mixtos o no soportados en la columna '{columna}'; especifica 'esquema'.");
    }

    private static (List<string> columnas, List<string> tipos) InferirEsquema(string fn, List<LatinoDictionary> filas)
    {
        var columnas = ColumnasDeFilas(fn, filas);
        if (columnas.Count == 0)
            throw new RuntimeError(null!, $"duckldb.{fn}(): 'filas' debe contener al menos una columna.");

        var tipos = new List<string>(columnas.Count);
        foreach (string columna in columnas)
        {
            var valores = new List<LatinoObject>(filas.Count);
            foreach (var fila in filas)
            {
                if (fila.Pairs.TryGetValue(new LatinoString(columna), out var valor))
                    valores.Add(valor);
            }
            tipos.Add(InferirTipo(valores, fn, columna, 0));
        }
        return (columnas, tipos);
    }

    private static (List<string> columnas, List<string> tipos) LeerEsquemaExplicito(string fn, LatinoDictionary esquema)
    {
        var columnas = new List<string>();
        var tipos = new List<string>();
        foreach (var par in esquema.Pairs)
        {
            string columna = ClaveDe(par.Key, fn, "esquema");
            if (columna.Length == 0)
                throw new RuntimeError(null!, $"duckldb.{fn}(): los nombres de columna de 'esquema' no pueden estar vacíos.");
            string tipo = ExigirTextoNoVacio(fn, $"esquema['{columna}']", par.Value);
            if (tipo.IndexOf('\0') >= 0 || tipo.Contains(';') || tipo.Contains("--", StringComparison.Ordinal) || tipo.Contains("/*", StringComparison.Ordinal))
                throw new RuntimeError(null!, $"duckldb.{fn}(): tipo SQL inválido '{tipo}' para la columna '{columna}'.");
            if (columnas.Contains(columna, StringComparer.Ordinal))
                throw new RuntimeError(null!, $"duckldb.{fn}(): la columna '{columna}' está repetida en 'esquema'.");
            columnas.Add(columna);
            tipos.Add(tipo.Trim());
        }
        if (columnas.Count == 0)
            throw new RuntimeError(null!, $"duckldb.{fn}(): 'esquema' debe declarar al menos una columna.");
        return (columnas, tipos);
    }

    private static RuntimeError ErrorConversion(string contexto, string tipoEsperado, LatinoObject recibido) =>
        new(null!, $"{contexto}: se esperaba un valor compatible con {tipoEsperado} (se recibió {recibido.TypeName}).");

    private static long EnteroDesde(LatinoObject valor, string contexto, string tipoEsperado, long min, long max)
    {
        if (valor is LatinoNumber n)
        {
            double d = n.Value;
            if (double.IsNaN(d) || double.IsInfinity(d) || Math.Truncate(d) != d || d < min || d > max)
                throw ErrorConversion(contexto, tipoEsperado, valor);
            return (long)d;
        }
        if (valor is LatinoString s && long.TryParse(s.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long parseado))
        {
            if (parseado < min || parseado > max) throw ErrorConversion(contexto, tipoEsperado, valor);
            return parseado;
        }
        throw ErrorConversion(contexto, tipoEsperado, valor);
    }

    private static double DoubleDesde(LatinoObject valor, string contexto, string tipoEsperado)
    {
        if (valor is LatinoNumber n) return n.Value;
        if (valor is LatinoString s && double.TryParse(s.Value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parseado))
            return parseado;
        throw ErrorConversion(contexto, tipoEsperado, valor);
    }

    private static decimal DecimalDesde(LatinoObject valor, string contexto, string tipoEsperado)
    {
        if (valor is LatinoNumber n && !double.IsNaN(n.Value) && !double.IsInfinity(n.Value))
        {
            try { return (decimal)n.Value; }
            catch (OverflowException) { throw ErrorConversion(contexto, tipoEsperado, valor); }
        }
        if (valor is LatinoString s && decimal.TryParse(s.Value.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out decimal parseado))
            return parseado;
        throw ErrorConversion(contexto, tipoEsperado, valor);
    }

    private static object ListaTipada(LatinoObject valor, string tipoElemento, string contexto)
    {
        if (valor is not LatinoList lista) throw ErrorConversion(contexto, tipoElemento + "[]", valor);
        string tipo = tipoElemento.Trim().ToUpperInvariant();
        if (tipo.EndsWith("[]")) tipo = tipo[..^2].Trim();

        if (tipo is "TINYINT" or "INT1") return lista.Elements.Select(e => (sbyte)EnteroDesde(e, contexto, tipo, sbyte.MinValue, sbyte.MaxValue)).ToArray();
        if (tipo is "SMALLINT" or "INT2") return lista.Elements.Select(e => (short)EnteroDesde(e, contexto, tipo, short.MinValue, short.MaxValue)).ToArray();
        if (tipo is "INTEGER" or "INT" or "INT4") return lista.Elements.Select(e => (int)EnteroDesde(e, contexto, tipo, int.MinValue, int.MaxValue)).ToArray();
        if (tipo is "BIGINT" or "INT8") return lista.Elements.Select(e => EnteroDesde(e, contexto, tipo, long.MinValue, long.MaxValue)).ToArray();
        if (tipo is "UTINYINT") return lista.Elements.Select(e => (byte)EnteroDesde(e, contexto, tipo, byte.MinValue, byte.MaxValue)).ToArray();
        if (tipo is "USMALLINT") return lista.Elements.Select(e => (ushort)EnteroDesde(e, contexto, tipo, ushort.MinValue, ushort.MaxValue)).ToArray();
        if (tipo is "UINTEGER") return lista.Elements.Select(e => (uint)EnteroDesde(e, contexto, tipo, uint.MinValue, uint.MaxValue)).ToArray();
        if (tipo is "UBIGINT") return lista.Elements.Select(e => (ulong)EnteroDesde(e, contexto, tipo, 0, long.MaxValue)).ToArray();
        if (tipo is "FLOAT" or "REAL" or "FLOAT4") return lista.Elements.Select(e => (float)DoubleDesde(e, contexto, tipo)).ToArray();
        if (tipo is "DOUBLE" or "FLOAT8") return lista.Elements.Select(e => DoubleDesde(e, contexto, tipo)).ToArray();
        if (tipo.StartsWith("DECIMAL")) return lista.Elements.Select(e => DecimalDesde(e, contexto, tipo)).ToArray();
        if (tipo is "BOOLEAN" or "BOOL" or "LOGICAL") return lista.Elements.Select(e => e is LatinoBoolean b ? b.Value : throw ErrorConversion(contexto, tipo, e)).ToArray();
        if (tipo.StartsWith("VARCHAR") || tipo.StartsWith("CHAR") || tipo is "TEXT" or "STRING")
            return lista.Elements.Select(e => EsNulo(e) ? null : e is LatinoString s ? s.Value : throw ErrorConversion(contexto, tipo, e)).ToArray();

        var generica = new List<object?>(lista.Elements.Count);
        foreach (var e in lista.Elements) generica.Add(ConvertirParaTipo(e, tipoElemento, contexto));
        return generica.ToArray();
    }

    /// <summary>Convierte un valor Latino al tipo CLR adecuado para una columna SQL concreta.</summary>
    private static object? ConvertirParaTipo(LatinoObject valor, string? tipoSql, string contexto)
    {
        if (EsNulo(valor)) return DBNull.Value;
        if (string.IsNullOrWhiteSpace(tipoSql)) return Conversor.AHaciaParametro(valor);

        string tipoOriginal = tipoSql.Trim();
        string tipo = tipoOriginal.ToUpperInvariant();

        if (tipo.EndsWith("[]")) return ListaTipada(valor, tipoOriginal[..^2], contexto);
        int corchete = tipo.IndexOf('[');
        if (corchete > 0 && tipo.EndsWith("]") && !tipo.StartsWith("STRUCT"))
            return ListaTipada(valor, tipoOriginal[..corchete], contexto);

        if (tipo is "BOOLEAN" or "BOOL" or "LOGICAL")
            return valor is LatinoBoolean b ? b.Value : throw ErrorConversion(contexto, tipoOriginal, valor);
        if (tipo is "TINYINT" or "INT1") return (sbyte)EnteroDesde(valor, contexto, tipoOriginal, sbyte.MinValue, sbyte.MaxValue);
        if (tipo is "SMALLINT" or "INT2") return (short)EnteroDesde(valor, contexto, tipoOriginal, short.MinValue, short.MaxValue);
        if (tipo is "INTEGER" or "INT" or "INT4") return (int)EnteroDesde(valor, contexto, tipoOriginal, int.MinValue, int.MaxValue);
        if (tipo is "BIGINT" or "INT8") return EnteroDesde(valor, contexto, tipoOriginal, long.MinValue, long.MaxValue);
        if (tipo is "UTINYINT") return (byte)EnteroDesde(valor, contexto, tipoOriginal, byte.MinValue, byte.MaxValue);
        if (tipo is "USMALLINT") return (ushort)EnteroDesde(valor, contexto, tipoOriginal, ushort.MinValue, ushort.MaxValue);
        if (tipo is "UINTEGER") return (uint)EnteroDesde(valor, contexto, tipoOriginal, uint.MinValue, uint.MaxValue);
        if (tipo is "UBIGINT") return (ulong)EnteroDesde(valor, contexto, tipoOriginal, 0, long.MaxValue);
        if (tipo is "HUGEINT" or "INT128")
        {
            if (valor is LatinoNumber n && Math.Truncate(n.Value) == n.Value && n.Value >= -1.7e38 && n.Value <= 1.7e38) return (Int128)n.Value;
            if (valor is LatinoString s && Int128.TryParse(s.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out Int128 i128)) return i128;
            throw ErrorConversion(contexto, tipoOriginal, valor);
        }
        if (tipo is "UHUGEINT" or "UINT128")
        {
            if (valor is LatinoNumber n && Math.Truncate(n.Value) == n.Value && n.Value >= 0 && n.Value <= 3.4e38) return (UInt128)n.Value;
            if (valor is LatinoString s && UInt128.TryParse(s.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out UInt128 u128)) return u128;
            throw ErrorConversion(contexto, tipoOriginal, valor);
        }
        if (tipo is "FLOAT" or "REAL" or "FLOAT4") return (float)DoubleDesde(valor, contexto, tipoOriginal);
        if (tipo is "DOUBLE" or "FLOAT8") return DoubleDesde(valor, contexto, tipoOriginal);
        if (tipo.StartsWith("DECIMAL")) return DecimalDesde(valor, contexto, tipoOriginal);
        if (tipo.StartsWith("VARCHAR") || tipo.StartsWith("CHAR") || tipo is "TEXT" or "STRING")
            return valor is LatinoString s2 ? s2.Value : throw ErrorConversion(contexto, tipoOriginal, valor);
        if (tipo == "UUID")
        {
            if (valor is LatinoString su && Guid.TryParse(su.Value, out Guid g)) return g;
            throw ErrorConversion(contexto, tipoOriginal, valor);
        }
        if (tipo == "BLOB" || tipo == "BYTEA" || tipo == "BINARY" || tipo == "VARBINARY")
        {
            if (valor is LatinoString sb)
            {
                try { return Convert.FromBase64String(sb.Value); }
                catch (FormatException) { throw new RuntimeError(null!, $"{contexto}: BLOB debe ser una cadena Base64 válida."); }
            }
            throw ErrorConversion(contexto, tipoOriginal, valor);
        }
        if (tipo == "DATE")
        {
            if (valor is LatinoString sd && DateOnly.TryParse(sd.Value.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly fecha)) return fecha;
            throw ErrorConversion(contexto, tipoOriginal, valor);
        }
        if (tipo is "TIME" or "TIME_NS")
        {
            if (valor is LatinoString st && TimeOnly.TryParse(st.Value.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out TimeOnly hora)) return hora;
            throw ErrorConversion(contexto, tipoOriginal, valor);
        }
        if (tipo is "TIMESTAMP" or "DATETIME" or "TIMESTAMP_S" or "TIMESTAMP_MS" or "TIMESTAMP_NS")
        {
            if (valor is LatinoString sts && DateTime.TryParse(sts.Value.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime ts)) return ts;
            throw ErrorConversion(contexto, tipoOriginal, valor);
        }
        if (tipo is "TIMESTAMPTZ" or "TIMESTAMP WITH TIME ZONE")
        {
            if (valor is LatinoString stz && DateTimeOffset.TryParse(stz.Value.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset tz)) return tz;
            throw ErrorConversion(contexto, tipoOriginal, valor);
        }
        if (tipo.StartsWith("INTERVAL"))
        {
            if (valor is LatinoString si) return si.Value;
            throw ErrorConversion(contexto, tipoOriginal, valor);
        }
        return Conversor.AHaciaParametro(valor);
    }

    #endregion

    #region Literales SQL para tipos complejos (STRUCT/MAP)

    private abstract record TipoSqlAst(string Texto);
    private sealed record TipoSimpleAst(string Texto) : TipoSqlAst(Texto);
    private sealed record TipoListaAst(string Texto, TipoSqlAst Elemento) : TipoSqlAst(Texto);
    private sealed record TipoStructAst(string Texto, List<(string Nombre, TipoSqlAst Tipo)> Campos) : TipoSqlAst(Texto);
    private sealed record TipoMapaAst(string Texto, TipoSqlAst Clave, TipoSqlAst Valor) : TipoSqlAst(Texto);

    /// <summary>Divide un texto por un separador ignorando paréntesis, corchetes, comillas y llaves internas.</summary>
    private static List<string> DividirTopLevel(string texto, char separador)
    {
        var partes = new List<string>();
        int profundidad = 0;
        char comilla = '\0';
        int inicio = 0;
        for (int i = 0; i < texto.Length; i++)
        {
            char c = texto[i];
            if (comilla != '\0')
            {
                if (c == comilla)
                {
                    if (i + 1 < texto.Length && texto[i + 1] == comilla) { i++; continue; }
                    comilla = '\0';
                }
                continue;
            }
            if (c == '\'' || c == '"') { comilla = c; continue; }
            if (c == '(' || c == '[' || c == '{') profundidad++;
            else if (c == ')' || c == ']' || c == '}') profundidad--;
            else if (c == separador && profundidad == 0)
            {
                partes.Add(texto[inicio..i]);
                inicio = i + 1;
            }
        }
        partes.Add(texto[inicio..]);
        return partes;
    }

    private static (string nombre, string resto) LeerIdentificadorInicial(string texto)
    {
        string t = texto.TrimStart();
        if (t.Length == 0) return ("", "");
        if (t[0] == '"')
        {
            var sb = new StringBuilder();
            int i = 1;
            while (i < t.Length)
            {
                if (t[i] == '"')
                {
                    if (i + 1 < t.Length && t[i + 1] == '"') { sb.Append('"'); i += 2; continue; }
                    i++;
                    break;
                }
                sb.Append(t[i]);
                i++;
            }
            return (sb.ToString(), t[i..].TrimStart());
        }
        int fin = 0;
        while (fin < t.Length && !char.IsWhiteSpace(t[fin]) && t[fin] != '(' && t[fin] != '[') fin++;
        return (t[..fin], t[fin..].TrimStart());
    }

    private static TipoSqlAst ParsearTipo(string texto)
    {
        string t = texto.Trim();
        if (t.EndsWith(']'))
        {
            // Lista: T[] o T[n]
            int profundidad = 0;
            int abre = -1;
            for (int i = t.Length - 1; i >= 0; i--)
            {
                if (t[i] == ']') profundidad++;
                else if (t[i] == '[')
                {
                    profundidad--;
                    if (profundidad == 0) { abre = i; break; }
                }
            }
            if (abre > 0)
            {
                string dentro = t[(abre + 1)..^1].Trim();
                if (dentro.Length == 0 || dentro.All(char.IsDigit))
                    return new TipoListaAst(t, ParsearTipo(t[..abre]));
            }
        }

        string upper = t.ToUpperInvariant();
        if (upper.StartsWith("STRUCT(", StringComparison.Ordinal) || upper.StartsWith("STRUCT ", StringComparison.Ordinal))
        {
            int abre = t.IndexOf('(');
            int cierra = t.LastIndexOf(')');
            if (abre > 0 && cierra > abre)
            {
                var campos = new List<(string, TipoSqlAst)>();
                foreach (string parte in DividirTopLevel(t[(abre + 1)..cierra], ','))
                {
                    string p = parte.Trim();
                    if (p.Length == 0) continue;
                    var (nombre, resto) = LeerIdentificadorInicial(p);
                    campos.Add((nombre, ParsearTipo(resto)));
                }
                return new TipoStructAst(t, campos);
            }
        }
        if (upper.StartsWith("MAP(", StringComparison.Ordinal) || upper.StartsWith("MAP ", StringComparison.Ordinal))
        {
            int abre = t.IndexOf('(');
            int cierra = t.LastIndexOf(')');
            if (abre > 0 && cierra > abre)
            {
                var partes = DividirTopLevel(t[(abre + 1)..cierra], ',');
                if (partes.Count == 2)
                    return new TipoMapaAst(t, ParsearTipo(partes[0]), ParsearTipo(partes[1]));
            }
        }
        return new TipoSimpleAst(t);
    }

    private static bool ContieneComplejo(TipoSqlAst tipo) => tipo switch
    {
        TipoStructAst => true,
        TipoMapaAst => true,
        TipoListaAst lista => ContieneComplejo(lista.Elemento),
        _ => false
    };

    private static string LiteralEscalar(LatinoObject valor, string contexto, string tipoEsperado)
    {
        switch (valor)
        {
            case LatinoBoolean b:
                return b.Value ? "TRUE" : "FALSE";
            case LatinoNumber n:
                if (double.IsNaN(n.Value) || double.IsInfinity(n.Value))
                    throw ErrorConversion(contexto, tipoEsperado, valor);
                if (Math.Truncate(n.Value) == n.Value && n.Value >= -9.007199254740992E15 && n.Value <= 9.007199254740992E15)
                    return ((long)n.Value).ToString(CultureInfo.InvariantCulture);
                return n.Value.ToString("R", CultureInfo.InvariantCulture);
            case LatinoString s:
                return "'" + EscaparLiteralSql(s.Value) + "'";
            default:
                throw ErrorConversion(contexto, tipoEsperado, valor);
        }
    }

    /// <summary>Construye una expresión SQL literal tipada para valores STRUCT/MAP (y listas que los contienen).</summary>
    private static string LiteralComplejo(LatinoObject valor, TipoSqlAst tipo, string contexto)
    {
        string tipoTexto = tipo.Texto;
        if (EsNulo(valor)) return $"CAST(NULL AS {tipoTexto})";

        switch (tipo)
        {
            case TipoListaAst lista:
            {
                if (valor is not LatinoList l)
                    throw ErrorConversion(contexto, tipoTexto, valor);
                if (l.Elements.Count == 0)
                    return $"CAST([] AS {tipoTexto})";
                var elementos = l.Elements.Select(e => LiteralComplejo(e, lista.Elemento, contexto));
                return $"CAST([{string.Join(", ", elementos)}] AS {tipoTexto})";
            }
            case TipoStructAst st:
            {
                if (valor is not LatinoDictionary d)
                    throw ErrorConversion(contexto, tipoTexto, valor);
                var partes = new List<string>(st.Campos.Count);
                foreach (var (campo, tipoCampo) in st.Campos)
                {
                    LatinoObject campoValor = LatinoNull.Instance;
                    if (d.Pairs.TryGetValue(new LatinoString(campo), out var exacto))
                    {
                        campoValor = exacto;
                    }
                    else
                    {
                        foreach (var par in d.Pairs)
                        {
                            if (par.Key is LatinoString ks && string.Equals(ks.Value, campo, StringComparison.OrdinalIgnoreCase))
                            {
                                campoValor = par.Value;
                                break;
                            }
                        }
                    }
                    partes.Add($"'{EscaparLiteralSql(campo)}': {LiteralComplejo(campoValor, tipoCampo, contexto + "." + campo)}");
                }
                foreach (var par in d.Pairs)
                {
                    string clave = ClaveDe(par.Key, "struct", "valores");
                    bool conocido = false;
                    foreach (var (campo, _) in st.Campos)
                    {
                        if (string.Equals(campo, clave, StringComparison.OrdinalIgnoreCase)) { conocido = true; break; }
                    }
                    if (!conocido)
                        throw new RuntimeError(null!, $"{contexto}: el campo '{clave}' no existe en el tipo {tipoTexto}.");
                }
                return $"CAST({{{string.Join(", ", partes)}}} AS {tipoTexto})";
            }
            case TipoMapaAst mapa:
            {
                if (valor is not LatinoDictionary d)
                    throw ErrorConversion(contexto, tipoTexto, valor);
                var claves = new List<string>();
                var valores = new List<string>();
                foreach (var par in d.Pairs)
                {
                    string clave = par.Key is LatinoString ks ? ks.Value : par.Key.ToString();
                    claves.Add(LiteralComplejo(new LatinoString(clave), mapa.Clave, contexto + " (clave)"));
                    valores.Add(LiteralComplejo(par.Value, mapa.Valor, contexto));
                }
                string listaClaves = claves.Count == 0
                    ? $"CAST([] AS {mapa.Clave.Texto}[])"
                    : $"CAST([{string.Join(", ", claves)}] AS {mapa.Clave.Texto}[])";
                string listaValores = valores.Count == 0
                    ? $"CAST([] AS {mapa.Valor.Texto}[])"
                    : $"CAST([{string.Join(", ", valores)}] AS {mapa.Valor.Texto}[])";
                return $"map({listaClaves}, {listaValores})";
            }
            default:
            {
                string literal = LiteralEscalar(valor, contexto, tipoTexto);
                return $"CAST({literal} AS {tipoTexto})";
            }
        }
    }

    /// <summary>
    /// Devuelve la expresión SQL para un valor de columna: '?' con parámetro para tipos simples,
    /// o un literal tipado para columnas con STRUCT/MAP (que el binding no puede parametrizar).
    /// </summary>
    private static string ExpresionDeValor(LatinoObject valor, string tipoSql, string contexto, List<object?> parametros)
    {
        TipoSqlAst tipo = ParsearTipo(tipoSql);
        if (ContieneComplejo(tipo))
            return LiteralComplejo(valor, tipo, contexto);
        parametros.Add(ConvertirParaTipo(valor, tipoSql, contexto) ?? DBNull.Value);
        return "?";
    }

    #endregion

    #region 3. Datos (6)

    [LatinoExtension("duckldb.crearTabla",
        Args = "db, nombre, filas, [esquema]",
        Help = "Crea la tabla 'nombre' e inserta 'filas' (lista de diccionarios) en una sola transacción. " +
               "'esquema' es un diccionario { columna: 'TIPO SQL' }; si se omite, se infiere de los valores. " +
               "Devuelve la cantidad de filas insertadas.",
        Returns = "decimal")]
    public static LatinoObject CrearTabla(List<LatinoObject> args)
    {
        ValidarAridad("crearTabla", args, 3, 4);
        var entry = ObtenerEntrada(ExigirCadena("crearTabla", "db", args[0]));
        string nombre = ExigirTextoNoVacio("crearTabla", "nombre", args[1]);
        var filas = LeerFilasComoDiccionarios("crearTabla", "filas", args[2]);
        LatinoObject? esquemaValor = args.Count >= 4 ? args[3] : null;

        return ConBloqueo(entry, () =>
        {
            ExigirEscritura(entry);
            string tablaSql = EntrecomillarIdentificador("crearTabla", "nombre", nombre);

            List<string> columnas;
            List<string> tipos;
            if (!EsNulo(esquemaValor))
                (columnas, tipos) = LeerEsquemaExplicito("crearTabla", ExigirDiccionario("crearTabla", "esquema", esquemaValor));
            else
                (columnas, tipos) = InferirEsquema("crearTabla", filas);

            // Validar filas contra el esquema antes de tocar la base de datos.
            var conjunto = new HashSet<string>(columnas, StringComparer.Ordinal);
            for (int i = 0; i < filas.Count; i++)
            {
                foreach (var par in filas[i].Pairs)
                {
                    string clave = ClaveDe(par.Key, "crearTabla", "filas");
                    if (!conjunto.Contains(clave))
                        throw new RuntimeError(null!, $"duckldb.crearTabla(): la fila {i} contiene la columna desconocida '{clave}'.");
                }
            }

            var definicion = string.Join(", ", columnas.Select((c, i) => EntrecomillarColumna(c) + " " + tipos[i]));
            var columnasSql = string.Join(", ", columnas.Select(EntrecomillarColumna));

            using var transaccion = entry.Conexion.BeginTransaction();
            try
            {
                using (var crear = entry.Conexion.CreateCommand())
                {
                    crear.CommandText = $"CREATE TABLE {tablaSql} ({definicion})";
                    crear.ExecuteNonQuery();
                }

                for (int i = 0; i < filas.Count; i++)
                {
                    var fila = filas[i];
                    var parametros = new List<object?>(columnas.Count);
                    var expresiones = new List<string>(columnas.Count);
                    for (int c = 0; c < columnas.Count; c++)
                    {
                        LatinoObject valor = fila.Pairs.TryGetValue(new LatinoString(columnas[c]), out var v) ? v : LatinoNull.Instance;
                        string contexto = $"duckldb.crearTabla(): fila {i}, columna '{columnas[c]}'";
                        expresiones.Add(ExpresionDeValor(valor, tipos[c], contexto, parametros));
                    }
                    using var insertar = entry.Conexion.CreateCommand();
                    insertar.CommandText = $"INSERT INTO {tablaSql} ({columnasSql}) VALUES ({string.Join(", ", expresiones)})";
                    foreach (object? parametro in parametros)
                        insertar.Parameters.Add(new DuckDBParameter { Value = parametro ?? DBNull.Value });
                    insertar.ExecuteNonQuery();
                }

                transaccion.Commit();
                return (LatinoObject)new LatinoNumber(filas.Count);
            }
            catch (RuntimeError)
            {
                try { transaccion.Rollback(); } catch { /* mejor esfuerzo */ }
                throw;
            }
            catch (Exception ex) when (ex is DuckDBException or InvalidCastException or FormatException or OverflowException or ArgumentException)
            {
                try { transaccion.Rollback(); } catch { /* mejor esfuerzo */ }
                throw TraducirError(ex, "duckldb.crearTabla()");
            }
        });
    }

    private static List<(string nombre, string tipo)> DescribirColumnasTabla(DuckDBConnection conexion, string tablaSql)
    {
        var columnas = new List<(string, string)>();
        using var cmd = conexion.CreateCommand();
        cmd.CommandText = "DESCRIBE " + tablaSql;
        using var lector = cmd.ExecuteReader();
        while (lector.Read())
        {
            string nombre = lector.IsDBNull(0) ? "" : lector.GetString(0);
            string tipo = lector.IsDBNull(1) ? "" : lector.GetString(1);
            columnas.Add((nombre, tipo));
        }
        return columnas;
    }

    private static LatinoDictionary BuscarColumna(LatinoDictionary fila, string columna, out LatinoObject? valor)
    {
        if (fila.Pairs.TryGetValue(new LatinoString(columna), out valor)) return fila;
        foreach (var par in fila.Pairs)
        {
            if (par.Key is LatinoString s && string.Equals(s.Value, columna, StringComparison.OrdinalIgnoreCase))
            {
                valor = par.Value;
                return fila;
            }
        }
        valor = null;
        return fila;
    }

    [LatinoExtension("duckldb.insertar",
        Args = "db, tabla, fila",
        Help = "Inserta una fila (diccionario columna -> valor) en la tabla indicada, convirtiendo cada valor al tipo de la columna. Devuelve 1.",
        Returns = "decimal")]
    public static LatinoObject Insertar(List<LatinoObject> args)
    {
        ValidarAridad("insertar", args, 3, 3);
        var entry = ObtenerEntrada(ExigirCadena("insertar", "db", args[0]));
        string tabla = ExigirTextoNoVacio("insertar", "tabla", args[1]);
        var fila = ExigirDiccionario("insertar", "fila", args[2]);

        return ConBloqueo(entry, () =>
        {
            ExigirEscritura(entry);
            string tablaSql = EntrecomillarIdentificador("insertar", "tabla", tabla);
            if (!ExisteTablaInterno(entry.Conexion, tabla))
                throw new RuntimeError(null!, $"La tabla '{tabla}' no existe. Detalle: no se encontró la tabla o vista en la base de datos.");
            var columnasTabla = DescribirColumnasTabla(entry.Conexion, tablaSql);
            if (columnasTabla.Count == 0)
                throw new RuntimeError(null!, $"La tabla '{tabla}' no existe o no tiene columnas.");

            var mapa = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (nombreCol, tipoCol) in columnasTabla) mapa[nombreCol] = tipoCol;

            var nombres = new List<string>();
            var valores = new List<LatinoObject>();
            foreach (var par in fila.Pairs)
            {
                string clave = ClaveDe(par.Key, "insertar", "fila");
                if (!mapa.ContainsKey(clave))
                    throw new RuntimeError(null!, $"duckldb.insertar(): la columna '{clave}' no existe en la tabla '{tabla}'.");
                nombres.Add(clave);
                valores.Add(par.Value);
            }
            if (nombres.Count == 0)
                throw new RuntimeError(null!, "duckldb.insertar(): 'fila' no puede estar vacía.");

            string columnasSql = string.Join(", ", nombres.Select(EntrecomillarColumna));
            var parametros = new List<object?>(nombres.Count);
            var expresiones = new List<string>(nombres.Count);
            for (int i = 0; i < nombres.Count; i++)
            {
                string contexto = $"duckldb.insertar(): columna '{nombres[i]}'";
                expresiones.Add(ExpresionDeValor(valores[i], mapa[nombres[i]], contexto, parametros));
            }
            using var cmd = entry.Conexion.CreateCommand();
            cmd.CommandText = $"INSERT INTO {tablaSql} ({columnasSql}) VALUES ({string.Join(", ", expresiones)})";
            foreach (object? parametro in parametros)
                cmd.Parameters.Add(new DuckDBParameter { Value = parametro ?? DBNull.Value });
            cmd.ExecuteNonQuery();
            return (LatinoObject)new LatinoNumber(1);
        });
    }

    private static void AplicarValorAppender(IDuckDBAppenderRow destino, object? valor)
    {
        switch (valor)
        {
            case null:
            case DBNull:
                destino.AppendNullValue();
                break;
            case bool b: destino.AppendValue((bool?)b); break;
            case sbyte sb: destino.AppendValue((sbyte?)sb); break;
            case short sh: destino.AppendValue((short?)sh); break;
            case int i: destino.AppendValue((int?)i); break;
            case long l: destino.AppendValue((long?)l); break;
            case Int128 i128: destino.AppendValue((Int128?)i128); break;
            case byte by: destino.AppendValue((byte?)by); break;
            case ushort ush: destino.AppendValue((ushort?)ush); break;
            case uint ui: destino.AppendValue((uint?)ui); break;
            case ulong ul: destino.AppendValue((ulong?)ul); break;
            case UInt128 u128: destino.AppendValue((UInt128?)u128); break;
            case float f: destino.AppendValue((float?)f); break;
            case double d: destino.AppendValue((double?)d); break;
            case decimal dec: destino.AppendValue((decimal?)dec); break;
            case string s: destino.AppendValue(s); break;
            case Guid g: destino.AppendValue((Guid?)g); break;
            case DateOnly dOnly: destino.AppendValue((DateOnly?)dOnly); break;
            case TimeOnly tOnly: destino.AppendValue((TimeOnly?)tOnly); break;
            case DateTime dt: destino.AppendValue((DateTime?)dt); break;
            case DateTimeOffset dto: destino.AppendValue((DateTimeOffset?)dto); break;
            case byte[] bytes: destino.AppendValue(bytes); break;
            case long[] la: destino.AppendValue<long>(la); break;
            case double[] da: destino.AppendValue<double>(da); break;
            case bool[] ba: destino.AppendValue<bool>(ba); break;
            case string?[] sa: destino.AppendValue<string?>(sa); break;
            case decimal[] deca: destino.AppendValue<decimal>(deca); break;
            case float[] fa: destino.AppendValue<float>(fa); break;
            case int[] ia: destino.AppendValue<int>(ia); break;
            case short[] sha: destino.AppendValue<short>(sha); break;
            case sbyte[] sba: destino.AppendValue<sbyte>(sba); break;
            case uint[] uia: destino.AppendValue<uint>(uia); break;
            case ulong[] ula: destino.AppendValue<ulong>(ula); break;
            case ushort[] usha: destino.AppendValue<ushort>(usha); break;
            case byte[][] b2: destino.AppendValue<byte[]>(b2); break;
            default:
                throw new InvalidCastException($"Tipo no soportado por el Appender: {valor.GetType().Name}.");
        }
    }

    private static bool TipoCompatibleConAppender(string tipoSql)
    {
        string tipo = tipoSql.Trim().ToUpperInvariant();
        if (tipo.EndsWith("[]")) return TipoCompatibleConAppender(tipo[..^2]);
        if (tipo.StartsWith("STRUCT") || tipo.StartsWith("MAP") || tipo.StartsWith("UNION") || tipo.StartsWith("INTERVAL")
            || tipo.StartsWith("BIT") || tipo.StartsWith("GEOMETRY") || tipo.StartsWith("VARIANT") || tipo.StartsWith("TIME WITH TIME ZONE") || tipo == "TIME_NS")
            return false;
        return true;
    }

    [LatinoExtension("duckldb.insertarVarios",
        Args = "db, tabla, filas",
        Help = "Inserta masivamente 'filas' (lista de diccionarios) en la tabla usando el Appender de DuckDB dentro de una transacción: " +
               "si una fila falla se revierte todo. Devuelve la cantidad de filas insertadas.",
        Returns = "decimal")]
    public static LatinoObject InsertarVarios(List<LatinoObject> args)
    {
        ValidarAridad("insertarVarios", args, 3, 3);
        var entry = ObtenerEntrada(ExigirCadena("insertarVarios", "db", args[0]));
        string tabla = ExigirTextoNoVacio("insertarVarios", "tabla", args[1]);
        var filas = LeerFilasComoDiccionarios("insertarVarios", "filas", args[2]);
        if (filas.Count == 0)
            throw new RuntimeError(null!, "duckldb.insertarVarios(): 'filas' no puede estar vacía.");

        return ConBloqueo(entry, () =>
        {
            ExigirEscritura(entry);
            string tablaSql = EntrecomillarIdentificador("insertarVarios", "tabla", tabla);
            if (!ExisteTablaInterno(entry.Conexion, tabla))
                throw new RuntimeError(null!, $"La tabla '{tabla}' no existe. Detalle: no se encontró la tabla o vista en la base de datos.");
            var columnasTabla = DescribirColumnasTabla(entry.Conexion, tablaSql);
            if (columnasTabla.Count == 0)
                throw new RuntimeError(null!, $"La tabla '{tabla}' no existe o no tiene columnas.");

            var nombresColumna = columnasTabla.Select(c => c.nombre).ToList();
            var tiposColumna = columnasTabla.Select(c => c.tipo).ToList();
            var mapa = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < nombresColumna.Count; i++) mapa[nombresColumna[i]] = i;

            // Validar claves de todas las filas antes de abrir la transacción.
            for (int f = 0; f < filas.Count; f++)
            {
                foreach (var par in filas[f].Pairs)
                {
                    string clave = ClaveDe(par.Key, "insertarVarios", "filas");
                    if (!mapa.ContainsKey(clave))
                        throw new RuntimeError(null!, $"duckldb.insertarVarios(): la fila {f} contiene la columna desconocida '{clave}'.");
                }
            }

            bool usarAppender = tiposColumna.All(TipoCompatibleConAppender);
            using var transaccion = entry.Conexion.BeginTransaction();
            try
            {
                if (usarAppender)
                {
                    var (esquemaAppender, nombreAppender) = PartesDeTabla(tabla);
                    using (var appender = esquemaAppender.Length == 0
                        ? entry.Conexion.CreateAppender(nombreAppender)
                        : entry.Conexion.CreateAppender(esquemaAppender, nombreAppender))
                    {
                        for (int f = 0; f < filas.Count; f++)
                        {
                            var fila = filas[f];
                            try
                            {
                                var filaAppender = appender.CreateRow();
                                for (int c = 0; c < nombresColumna.Count; c++)
                                {
                                    LatinoObject valor = fila.Pairs.TryGetValue(new LatinoString(nombresColumna[c]), out var v) ? v : LatinoNull.Instance;
                                    string contexto = $"fila {f}, columna '{nombresColumna[c]}'";
                                    AplicarValorAppender(filaAppender, ConvertirParaTipo(valor, tiposColumna[c], contexto));
                                }
                                filaAppender.EndRow();
                            }
                            catch (RuntimeError rex)
                            {
                                throw new RuntimeError(null!,
                                    $"duckldb.insertarVarios(): falló la fila {f}; se revirtió toda la carga. Detalle: {rex.Message}");
                            }
                            catch (Exception ex)
                            {
                                throw new RuntimeError(null!,
                                    $"duckldb.insertarVarios(): falló la fila {f} al añadirla con el Appender; se revirtió toda la carga. Detalle: {ex.Message}");
                            }
                        }
                        appender.Close();
                    }
                }
                else
                {
                    // Fallback para columnas complejas (STRUCT/MAP/INTERVAL...): INSERT por fila con literales tipados.
                    string columnasSql = string.Join(", ", nombresColumna.Select(EntrecomillarColumna));
                    for (int f = 0; f < filas.Count; f++)
                    {
                        var fila = filas[f];
                        try
                        {
                            var parametros = new List<object?>(nombresColumna.Count);
                            var expresiones = new List<string>(nombresColumna.Count);
                            for (int c = 0; c < nombresColumna.Count; c++)
                            {
                                LatinoObject valor = fila.Pairs.TryGetValue(new LatinoString(nombresColumna[c]), out var v) ? v : LatinoNull.Instance;
                                string contexto = $"fila {f}, columna '{nombresColumna[c]}'";
                                expresiones.Add(ExpresionDeValor(valor, tiposColumna[c], contexto, parametros));
                            }
                            using var insertar = entry.Conexion.CreateCommand();
                            insertar.CommandText = $"INSERT INTO {tablaSql} ({columnasSql}) VALUES ({string.Join(", ", expresiones)})";
                            foreach (object? parametro in parametros)
                                insertar.Parameters.Add(new DuckDBParameter { Value = parametro ?? DBNull.Value });
                            insertar.ExecuteNonQuery();
                        }
                        catch (RuntimeError rex)
                        {
                            throw new RuntimeError(null!,
                                $"duckldb.insertarVarios(): falló la fila {f}; se revirtió toda la carga. Detalle: {rex.Message}");
                        }
                        catch (Exception ex)
                        {
                            throw new RuntimeError(null!,
                                $"duckldb.insertarVarios(): falló la fila {f}; se revirtió toda la carga. Detalle: {ex.Message}");
                        }
                    }
                }

                transaccion.Commit();
                return (LatinoObject)new LatinoNumber(filas.Count);
            }
            catch (RuntimeError)
            {
                try { transaccion.Rollback(); } catch { /* mejor esfuerzo */ }
                throw;
            }
            catch (Exception ex)
            {
                try { transaccion.Rollback(); } catch { /* mejor esfuerzo */ }
                throw TraducirError(ex, "duckldb.insertarVarios()");
            }
        });
    }

    [LatinoExtension("duckldb.tablas",
        Args = "db",
        Help = "Devuelve la lista ordenada de tablas y vistas del esquema actual.",
        Returns = "lista")]
    public static LatinoObject Tablas(List<LatinoObject> args)
    {
        ValidarAridad("tablas", args, 1, 1);
        var entry = ObtenerEntrada(ExigirCadena("tablas", "db", args[0]));

        return ConBloqueo(entry, () =>
        {
            var nombres = new List<string>();
            using var cmd = entry.Conexion.CreateCommand();
            cmd.CommandText = "SELECT table_name FROM information_schema.tables WHERE table_schema = current_schema() ORDER BY table_name";
            using var lector = cmd.ExecuteReader();
            while (lector.Read())
            {
                if (!lector.IsDBNull(0)) nombres.Add(lector.GetString(0));
            }
            return new LatinoList(nombres.Select(n => (LatinoObject)new LatinoString(n)).ToList());
        });
    }

    [LatinoExtension("duckldb.columnas",
        Args = "db, tabla",
        Help = "Describe las columnas de una tabla: lista de { nombre, tipo, permiteNulos, clave, porDefecto, extra }.",
        Returns = "lista")]
    public static LatinoObject Columnas(List<LatinoObject> args)
    {
        ValidarAridad("columnas", args, 2, 2);
        var entry = ObtenerEntrada(ExigirCadena("columnas", "db", args[0]));
        string tabla = ExigirTextoNoVacio("columnas", "tabla", args[1]);

        return ConBloqueo(entry, () =>
        {
            if (!ExisteTablaInterno(entry.Conexion, tabla))
                throw new RuntimeError(null!, $"La tabla '{tabla}' no existe.");
            string tablaSql = EntrecomillarIdentificador("columnas", "tabla", tabla);
            return DescribirSql(entry, tablaSql, "columnas", "DESCRIBE");
        });
    }

    [LatinoExtension("duckldb.existeTabla",
        Args = "db, tabla",
        Help = "Devuelve cierto si la tabla o vista existe en el esquema actual (o en el esquema indicado como 'esquema.tabla').",
        Returns = "logico")]
    public static LatinoObject ExisteTabla(List<LatinoObject> args)
    {
        ValidarAridad("existeTabla", args, 2, 2);
        var entry = ObtenerEntrada(ExigirCadena("existeTabla", "db", args[0]));
        string tabla = ExigirTextoNoVacio("existeTabla", "tabla", args[1]);

        return ConBloqueo(entry, () => new LatinoBoolean(ExisteTablaInterno(entry.Conexion, tabla)));
    }

    #endregion
}
