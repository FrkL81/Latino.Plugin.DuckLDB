using System.Globalization;
using System.Text;
using DuckDB.NET.Data;
using Latino.Core.Runtime;
using Latino.Core.Types;

namespace Latino.DuckLDB;

public static partial class DuckLDBPlugin
{
    #region Helpers de archivos

    private static readonly string[] ClavesLeerCsv =
    {
        "maxFilas", "tiempoLimiteMs", "delimitador", "encabezado", "codificacion", "nulos", "columnas", "autoDetectar", "ignorarErrores"
    };

    private static readonly string[] ClavesLeerParquet = { "maxFilas", "tiempoLimiteMs", "hiveParticion" };

    private static readonly string[] ClavesLeerJson = { "maxFilas", "tiempoLimiteMs", "formatoJson" };

    private static readonly string[] ClavesImportar =
    {
        "tipo", "reemplazar", "tiempoLimiteMs", "delimitador", "encabezado", "codificacion", "nulos", "columnas",
        "autoDetectar", "ignorarErrores", "formatoJson", "hiveParticion"
    };

    private static readonly string[] ClavesExportar =
    {
        "formato", "sobrescribir", "delimitador", "encabezado", "codificacion", "nulos", "particionarPor", "comprimir", "tiempoLimiteMs"
    };

    private static readonly string[] ClavesConvertir =
    {
        "formatoOrigen", "formatoDestino", "carpetasPermitidas", "sobrescribir", "delimitador", "encabezado", "codificacion",
        "nulos", "formatoJson", "delimitadorDestino", "encabezadoDestino", "codificacionDestino", "nulosDestino",
        "particionarPor", "comprimir", "tiempoLimiteMs"
    };

    /// <summary>Gestiona archivos y carpetas temporales creados durante una operación de archivos.</summary>
    private sealed class ArchivosTemporales : IDisposable
    {
        private readonly List<string> _archivos = new();
        private readonly List<string> _directorios = new();

        public string NuevoArchivo(string extension = ".tmp")
        {
            string ruta = Path.Combine(Path.GetTempPath(), "duckldb_" + Guid.NewGuid().ToString("N") + extension);
            _archivos.Add(ruta);
            return ruta;
        }

        public string NuevoDirectorio()
        {
            string ruta = Path.Combine(Path.GetTempPath(), "duckldb_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(ruta);
            _directorios.Add(ruta);
            return ruta;
        }

        public void Descartar(string ruta)
        {
            try { if (File.Exists(ruta)) File.Delete(ruta); } catch { /* mejor esfuerzo */ }
            try { if (Directory.Exists(ruta)) Directory.Delete(ruta, true); } catch { /* mejor esfuerzo */ }
        }

        public void Dispose()
        {
            foreach (string archivo in _archivos) { try { if (File.Exists(archivo)) File.Delete(archivo); } catch { /* mejor esfuerzo */ } }
            foreach (string directorio in _directorios) { try { if (Directory.Exists(directorio)) Directory.Delete(directorio, true); } catch { /* mejor esfuerzo */ } }
        }
    }

    private static List<string> LeerRutas(string fn, string parametro, LatinoObject? valor)
    {
        if (valor is LatinoString s) return new List<string> { ExigirTextoNoVacio(fn, parametro, s) };
        if (valor is LatinoList) return LeerListaTextos(fn, parametro, valor);
        throw ErrorTipo(fn, parametro, "cadena o lista de cadenas", valor);
    }

    private static bool EsDentroDe(string hijo, string padre)
    {
        StringComparison comparacion = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        string h = hijo.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string p = padre.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (h.Length == 0 || p.Length == 0) return false;
        if (string.Equals(h, p, comparacion)) return true;
        return h.StartsWith(p + Path.DirectorySeparatorChar, comparacion) || h.StartsWith(p + Path.AltDirectorySeparatorChar, comparacion);
    }

    /// <summary>Resuelve enlaces simbólicos componente a componente para obtener la ruta real.</summary>
    private static string ResolverRutaReal(string rutaCompleta)
    {
        string raiz = Path.GetPathRoot(rutaCompleta) ?? "";
        string[] partes = rutaCompleta[raiz.Length..].Split(
            new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
        string actual = raiz;
        foreach (string parte in partes)
        {
            string siguiente = Path.Combine(actual, parte);
            try
            {
                FileSystemInfo info = Directory.Exists(siguiente) ? new DirectoryInfo(siguiente) : new FileInfo(siguiente);
                if (info.Exists && info.LinkTarget is not null)
                {
                    var destino = info.ResolveLinkTarget(returnFinalTarget: true);
                    if (destino is not null) siguiente = Path.GetFullPath(destino.FullName);
                }
            }
            catch (IOException) { /* sin permisos o enlace roto: se conserva la ruta literal */ }
            catch (UnauthorizedAccessException) { }
            actual = siguiente;
        }
        return actual;
    }

    private static void ValidarRutaPermitida(DbEntry entry, string ruta, string fn, string parametro)
    {
        if (entry.CarpetasPermitidas is null) return;

        foreach (string segmento in ruta.Replace('\\', '/').Split('/'))
        {
            if (segmento == "..")
                throw new RuntimeError(null!, $"duckldb.{fn}(): '{parametro}' contiene '..' y no está permitida: '{ruta}'.");
        }

        string completa;
        try
        {
            completa = Path.GetFullPath(ruta);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new RuntimeError(null!, $"duckldb.{fn}(): ruta inválida '{ruta}': {ex.Message}");
        }

        string real = ResolverRutaReal(completa);
        foreach (string permitida in entry.CarpetasPermitidas)
        {
            string permitidaReal = ResolverRutaReal(permitida);
            if (EsDentroDe(real, permitidaReal) || EsDentroDe(real, permitida)) return;
        }
        throw new RuntimeError(null!, $"duckldb.{fn}(): la ruta '{ruta}' está fuera de 'carpetasPermitidas'.");
    }

    private static Encoding? CodificacionDe(string fn, string parametro, string valor)
    {
        switch (NormalizarClave(valor))
        {
            case "utf8": return null; // DuckDB lee/escribe UTF-8 de forma nativa
            case "latin1":
            case "iso88591":
            case "latin":
                return Encoding.Latin1;
            case "ascii": return Encoding.ASCII;
            case "utf16":
            case "utf16le":
            case "unicode":
                return Encoding.Unicode;
            case "utf16be":
            case "bigendianunicode":
                return Encoding.BigEndianUnicode;
            default:
                throw new RuntimeError(null!,
                    $"duckldb.{fn}(): '{parametro}' no soporta la codificación '{valor}'. " +
                    "Válidas: utf-8, latin-1, iso-8859-1, ascii, utf-16, utf-16le, utf-16be.");
        }
    }

    private static List<string> ExpandirArchivos(string ruta)
    {
        if (ruta.IndexOf('*') < 0 && ruta.IndexOf('?') < 0)
            return new List<string> { Path.GetFullPath(ruta) };

        string? directorio = Path.GetDirectoryName(ruta);
        string patron = Path.GetFileName(ruta);
        if (string.IsNullOrEmpty(directorio)) directorio = Directory.GetCurrentDirectory();
        if (!Directory.Exists(directorio)) return new List<string>();

        string[] archivos = Directory.GetFiles(directorio, patron, SearchOption.TopDirectoryOnly);
        Array.Sort(archivos, StringComparer.Ordinal);
        return archivos.Select(Path.GetFullPath).ToList();
    }

    private static List<string> TranscodificarATemporalUtf8(List<string> rutas, Encoding codificacion, ArchivosTemporales temp)
    {
        var resultado = new List<string>();
        foreach (string ruta in rutas)
        {
            List<string> archivos = ExpandirArchivos(ruta);
            if (archivos.Count == 0)
            {
                resultado.Add(ruta); // inexistente o glob sin coincidencias: DuckDB reportará el error
                continue;
            }
            foreach (string archivo in archivos)
            {
                if (!File.Exists(archivo))
                {
                    resultado.Add(archivo);
                    continue;
                }
                string destino = temp.NuevoArchivo(".csv");
                string texto = File.ReadAllText(archivo, codificacion);
                File.WriteAllText(destino, texto, new UTF8Encoding(false));
                resultado.Add(destino);
            }
        }
        return resultado;
    }

    private static string MarcadoresRuta(int cantidad) =>
        cantidad == 1 ? "?" : "[" + string.Join(", ", Enumerable.Repeat("?", cantidad)) + "]";

    private static string DiccionarioColumnasSql(string fn, LatinoDictionary columnas)
    {
        if (columnas.Pairs.Count == 0)
            throw new RuntimeError(null!, $"duckldb.{fn}(): 'columnas' no puede estar vacío.");
        var partes = new List<string>();
        foreach (var par in columnas.Pairs)
        {
            string nombre = ClaveDe(par.Key, fn, "columnas");
            if (nombre.Length == 0)
                throw new RuntimeError(null!, $"duckldb.{fn}(): los nombres de 'columnas' no pueden estar vacíos.");
            string tipo = ExigirTextoNoVacio(fn, $"columnas['{nombre}']", par.Value);
            if (tipo.IndexOf('\0') >= 0 || tipo.Contains(';') || tipo.Contains("--", StringComparison.Ordinal) || tipo.Contains("/*", StringComparison.Ordinal))
                throw new RuntimeError(null!, $"duckldb.{fn}(): tipo SQL inválido '{tipo}' en 'columnas'.");
            partes.Add("'" + EscaparLiteralSql(nombre) + "': '" + EscaparLiteralSql(tipo.Trim()) + "'");
        }
        return "{" + string.Join(", ", partes) + "}";
    }

    private static string FormatoJsonSql(string fn, string? formatoJson)
    {
        switch (NormalizarClave(formatoJson ?? "auto"))
        {
            case "auto":
            case "autodetect":
                return "auto";
            case "arreglo":
            case "array":
                return "array";
            case "ndjson":
            case "jsonl":
            case "lineas":
            case "newlinedelimited":
                return "newline_delimited";
            default:
                throw new RuntimeError(null!,
                    $"duckldb.{fn}(): 'formatoJson' inválido '{formatoJson}'. Válidos: auto, arreglo, ndjson.");
        }
    }

    private static string FuenteCsvSql(List<string> rutas, string delimitador, bool encabezado, string? nulos,
        LatinoDictionary? columnas, bool autoDetectar, bool ignorarErrores, string fn)
    {
        if (delimitador.Length != 1)
            throw new RuntimeError(null!, $"duckldb.{fn}(): 'delimitador' debe ser exactamente un carácter.");
        var sb = new StringBuilder("read_csv(");
        sb.Append(MarcadoresRuta(rutas.Count));
        sb.Append(", delimiter = '").Append(EscaparLiteralSql(delimitador)).Append('\'');
        sb.Append(", header = ").Append(encabezado ? "true" : "false");
        if (nulos is not null) sb.Append(", nullstr = '").Append(EscaparLiteralSql(nulos)).Append('\'');
        if (columnas is not null) sb.Append(", columns = ").Append(DiccionarioColumnasSql(fn, columnas));
        sb.Append(", auto_detect = ").Append(autoDetectar ? "true" : "false");
        if (ignorarErrores) sb.Append(", ignore_errors = true");
        sb.Append(')');
        return sb.ToString();
    }

    private static string FuenteParquetSql(List<string> rutas, bool? hiveParticion)
    {
        var sb = new StringBuilder("read_parquet(");
        sb.Append(MarcadoresRuta(rutas.Count));
        if (hiveParticion.HasValue) sb.Append(", hive_partitioning = ").Append(hiveParticion.Value ? "true" : "false");
        sb.Append(')');
        return sb.ToString();
    }

    private static string FuenteJsonSql(List<string> rutas, string fn, string? formatoJson)
    {
        string formato = FormatoJsonSql(fn, formatoJson);
        return "read_json(" + MarcadoresRuta(rutas.Count) + ", format = '" + formato + "')";
    }

    private static List<LatinoObject> LeerResultadosLimitados(LectorFilas lector, int maxFilas, string fn)
    {
        var filas = new List<LatinoObject>();
        while (lector.Lector.Read())
        {
            if (maxFilas > 0 && filas.Count >= maxFilas) throw ErrorMaxFilas(fn, maxFilas);
            filas.Add(lector.LeerFila());
        }
        return filas;
    }

    private static LatinoObject ConsultarFuente(DbEntry entry, string fn, string sql, List<string> rutasMotor,
        int maxFilas, int tiempoLimiteMs, List<LatinoObject>? parametrosExtra = null)
    {
        return ConTiempoLimite(entry, tiempoLimiteMs, () =>
        {
            using var cmd = entry.Conexion.CreateCommand();
            cmd.CommandText = sql;
            cmd.UseStreamingMode = true;
            foreach (string ruta in rutasMotor) cmd.Parameters.Add(new DuckDBParameter { Value = ruta });
            if (parametrosExtra is not null)
                foreach (var p in parametrosExtra) cmd.Parameters.Add(new DuckDBParameter { Value = Conversor.AHaciaParametro(p) });
            using var lector = AbrirLector(cmd);
            var filas = LeerResultadosLimitados(lector, maxFilas, fn);
            return (LatinoObject)new LatinoList(filas);
        });
    }

    private static string? OpcionTextoNulo(string fn, Dictionary<string, LatinoObject> opciones, string clave)
    {
        if (!opciones.TryGetValue(clave, out var valor) || EsNulo(valor)) return null;
        return ExigirCadena(fn, clave, valor);
    }

    private static List<string>? OpcionParticion(string fn, Dictionary<string, LatinoObject> opciones, string clave)
    {
        if (!opciones.TryGetValue(clave, out var valor) || EsNulo(valor)) return null;
        if (valor is LatinoString s) return new List<string> { ExigirTextoNoVacio(fn, clave, s) };
        return LeerListaTextos(fn, clave, valor);
    }

    #endregion

    #region 4. Archivos (7)

    [LatinoExtension("duckldb.leerCsv",
        Args = "db, ruta, [opciones]",
        Help = "Lee un CSV (ruta con comodines o lista de rutas) y devuelve una lista de diccionarios. " +
               "Opciones: delimitador (','), encabezado (cierto), codificacion ('utf-8'; acepta latin-1, utf-16...), " +
               "nulos (nulo), columnas ({nombre: 'TIPO'}), autoDetectar (cierto), ignorarErrores (falso), maxFilas (100000), tiempoLimiteMs (0).",
        Returns = "lista")]
    public static LatinoObject LeerCsv(List<LatinoObject> args)
    {
        ValidarAridad("leerCsv", args, 2, 3);
        var entry = ObtenerEntrada(ExigirCadena("leerCsv", "db", args[0]));
        var rutas = LeerRutas("leerCsv", "ruta", args[1]);
        var ops = LeerOpciones("leerCsv", args.Count >= 3 ? args[2] : null, ClavesLeerCsv);

        int maxFilas = OpcionEntero("leerCsv", ops, "maxFilas", MaxFilasDefecto, 0);
        int tiempo = OpcionEntero("leerCsv", ops, "tiempoLimiteMs", 0, 0);
        string delimitador = OpcionTexto("leerCsv", ops, "delimitador", ",") ?? ",";
        bool encabezado = OpcionLogico("leerCsv", ops, "encabezado", true);
        string codificacion = OpcionTexto("leerCsv", ops, "codificacion", "utf-8") ?? "utf-8";
        Encoding? encoding = CodificacionDe("leerCsv", "codificacion", codificacion);
        string? nulos = OpcionTextoNulo("leerCsv", ops, "nulos");
        LatinoDictionary? columnas = ops.TryGetValue("columnas", out var vc) && !EsNulo(vc) ? ExigirDiccionario("leerCsv", "columnas", vc) : null;
        bool autoDetectar = OpcionLogico("leerCsv", ops, "autoDetectar", true);
        bool ignorarErrores = OpcionLogico("leerCsv", ops, "ignorarErrores", false);

        return ConBloqueo(entry, () =>
        {
            foreach (string ruta in rutas) ValidarRutaPermitida(entry, ruta, "leerCsv", "ruta");
            using var temp = new ArchivosTemporales();
            List<string> rutasMotor = encoding is null ? rutas : TranscodificarATemporalUtf8(rutas, encoding, temp);
            string fuente = FuenteCsvSql(rutasMotor, delimitador, encabezado, nulos, columnas, autoDetectar, ignorarErrores, "leerCsv");
            return ConsultarFuente(entry, "leerCsv", "SELECT * FROM " + fuente, rutasMotor, maxFilas, tiempo);
        });
    }

    [LatinoExtension("duckldb.leerParquet",
        Args = "db, ruta, [opciones]",
        Help = "Lee un Parquet (ruta con comodines o lista de rutas; incluye particionado hive) y devuelve una lista de diccionarios. " +
               "Opciones: hiveParticion (nulo = criterio de DuckDB), maxFilas (100000), tiempoLimiteMs (0).",
        Returns = "lista")]
    public static LatinoObject LeerParquet(List<LatinoObject> args)
    {
        ValidarAridad("leerParquet", args, 2, 3);
        var entry = ObtenerEntrada(ExigirCadena("leerParquet", "db", args[0]));
        var rutas = LeerRutas("leerParquet", "ruta", args[1]);
        var ops = LeerOpciones("leerParquet", args.Count >= 3 ? args[2] : null, ClavesLeerParquet);

        int maxFilas = OpcionEntero("leerParquet", ops, "maxFilas", MaxFilasDefecto, 0);
        int tiempo = OpcionEntero("leerParquet", ops, "tiempoLimiteMs", 0, 0);
        bool? hive = ops.TryGetValue("hiveParticion", out var vh) && !EsNulo(vh) ? ExigirLogico("leerParquet", "hiveParticion", vh) : null;

        return ConBloqueo(entry, () =>
        {
            foreach (string ruta in rutas) ValidarRutaPermitida(entry, ruta, "leerParquet", "ruta");
            string fuente = FuenteParquetSql(rutas, hive);
            return ConsultarFuente(entry, "leerParquet", "SELECT * FROM " + fuente, rutas, maxFilas, tiempo);
        });
    }

    [LatinoExtension("duckldb.leerJson",
        Args = "db, ruta, [opciones]",
        Help = "Lee un JSON (arreglo o NDJSON; ruta con comodines o lista de rutas) y devuelve una lista de diccionarios. " +
               "Opciones: formatoJson ('auto'|'arreglo'|'ndjson'), maxFilas (100000), tiempoLimiteMs (0).",
        Returns = "lista")]
    public static LatinoObject LeerJson(List<LatinoObject> args)
    {
        ValidarAridad("leerJson", args, 2, 3);
        var entry = ObtenerEntrada(ExigirCadena("leerJson", "db", args[0]));
        var rutas = LeerRutas("leerJson", "ruta", args[1]);
        var ops = LeerOpciones("leerJson", args.Count >= 3 ? args[2] : null, ClavesLeerJson);

        int maxFilas = OpcionEntero("leerJson", ops, "maxFilas", MaxFilasDefecto, 0);
        int tiempo = OpcionEntero("leerJson", ops, "tiempoLimiteMs", 0, 0);
        string? formatoJson = OpcionTexto("leerJson", ops, "formatoJson", "auto");

        return ConBloqueo(entry, () =>
        {
            foreach (string ruta in rutas) ValidarRutaPermitida(entry, ruta, "leerJson", "ruta");
            string fuente = FuenteJsonSql(rutas, "leerJson", formatoJson);
            return ConsultarFuente(entry, "leerJson", "SELECT * FROM " + fuente, rutas, maxFilas, tiempo);
        });
    }

    private static string FormatoDeRuta(string fn, string ruta, bool esDestino)
    {
        string extension = Path.GetExtension(ruta).TrimStart('.').ToLowerInvariant();
        switch (extension)
        {
            case "csv":
            case "tsv":
                return "csv";
            case "parquet":
            case "pq":
                return "parquet";
            case "json":
                return "json";
            case "ndjson":
            case "jsonl":
                return esDestino ? "ndjson" : "json";
            default:
                throw new RuntimeError(null!, $"duckldb.{fn}(): no se pudo inferir el formato de '{ruta}'; especifica la opción de formato.");
        }
    }

    private static string NormalizarFormatoOrigen(string fn, string formato)
    {
        switch (NormalizarClave(formato))
        {
            case "auto": return "auto";
            case "csv": return "csv";
            case "parquet": return "parquet";
            case "json":
            case "ndjson":
            case "jsonl":
                return "json";
            default:
                throw new RuntimeError(null!, $"duckldb.{fn}(): formato de origen inválido '{formato}'. Válidos: auto, csv, parquet, json.");
        }
    }

    private static string NormalizarFormatoDestino(string fn, string formato)
    {
        switch (NormalizarClave(formato))
        {
            case "auto": return "auto";
            case "csv": return "csv";
            case "parquet": return "parquet";
            case "json":
            case "arreglo":
                return "json";
            case "ndjson":
            case "jsonl":
            case "lineas":
                return "ndjson";
            default:
                throw new RuntimeError(null!, $"duckldb.{fn}(): formato de destino inválido '{formato}'. Válidos: auto, csv, parquet, json, ndjson.");
        }
    }

    [LatinoExtension("duckldb.importar",
        Args = "db, tabla, ruta, [opciones]",
        Help = "Crea la tabla indicada a partir de un archivo CSV, Parquet o JSON (CREATE TABLE AS SELECT). Devuelve las filas importadas. " +
               "Opciones: tipo ('auto'|'csv'|'parquet'|'json'), reemplazar (falso), delimitador (','), encabezado (cierto), " +
               "codificacion ('utf-8'), nulos (nulo), columnas, autoDetectar (cierto), ignorarErrores (falso), formatoJson ('auto'), " +
               "hiveParticion (nulo), tiempoLimiteMs (0).",
        Returns = "decimal")]
    public static LatinoObject Importar(List<LatinoObject> args)
    {
        ValidarAridad("importar", args, 3, 4);
        var entry = ObtenerEntrada(ExigirCadena("importar", "db", args[0]));
        string tabla = ExigirTextoNoVacio("importar", "tabla", args[1]);
        var rutas = LeerRutas("importar", "ruta", args[2]);
        var ops = LeerOpciones("importar", args.Count >= 4 ? args[3] : null, ClavesImportar);

        string tipo = NormalizarFormatoOrigen("importar", OpcionTexto("importar", ops, "tipo", "auto") ?? "auto");
        if (tipo == "auto") tipo = FormatoDeRuta("importar", rutas[0], esDestino: false);
        bool reemplazar = OpcionLogico("importar", ops, "reemplazar", false);
        int tiempo = OpcionEntero("importar", ops, "tiempoLimiteMs", 0, 0);
        string delimitador = OpcionTexto("importar", ops, "delimitador", ",") ?? ",";
        bool encabezado = OpcionLogico("importar", ops, "encabezado", true);
        string codificacion = OpcionTexto("importar", ops, "codificacion", "utf-8") ?? "utf-8";
        Encoding? encoding = CodificacionDe("importar", "codificacion", codificacion);
        string? nulos = OpcionTextoNulo("importar", ops, "nulos");
        LatinoDictionary? columnas = ops.TryGetValue("columnas", out var vc) && !EsNulo(vc) ? ExigirDiccionario("importar", "columnas", vc) : null;
        bool autoDetectar = OpcionLogico("importar", ops, "autoDetectar", true);
        bool ignorarErrores = OpcionLogico("importar", ops, "ignorarErrores", false);
        string? formatoJson = OpcionTexto("importar", ops, "formatoJson", "auto");
        bool? hive = ops.TryGetValue("hiveParticion", out var vh) && !EsNulo(vh) ? ExigirLogico("importar", "hiveParticion", vh) : null;

        return ConBloqueo(entry, () =>
        {
            ExigirEscritura(entry);
            foreach (string ruta in rutas) ValidarRutaPermitida(entry, ruta, "importar", "ruta");
            string tablaSql = EntrecomillarIdentificador("importar", "tabla", tabla);

            using var temp = new ArchivosTemporales();
            List<string> rutasMotor = rutas;
            string fuente;
            if (tipo == "csv")
            {
                if (encoding is not null) rutasMotor = TranscodificarATemporalUtf8(rutas, encoding, temp);
                fuente = FuenteCsvSql(rutasMotor, delimitador, encabezado, nulos, columnas, autoDetectar, ignorarErrores, "importar");
            }
            else if (tipo == "parquet")
            {
                fuente = FuenteParquetSql(rutasMotor, hive);
            }
            else
            {
                fuente = FuenteJsonSql(rutasMotor, "importar", formatoJson);
            }

            return ConTiempoLimite(entry, tiempo, () =>
            {
                using var cmd = entry.Conexion.CreateCommand();
                cmd.CommandText = $"CREATE {(reemplazar ? "OR REPLACE " : "")}TABLE {tablaSql} AS SELECT * FROM {fuente}";
                foreach (string ruta in rutasMotor) cmd.Parameters.Add(new DuckDBParameter { Value = ruta });
                cmd.ExecuteNonQuery();

                using var contar = entry.Conexion.CreateCommand();
                contar.CommandText = $"SELECT count(*) FROM {tablaSql}";
                object? total = contar.ExecuteScalar();
                long filas = total is null or DBNull ? 0 : Convert.ToInt64(total, CultureInfo.InvariantCulture);
                return (LatinoObject)new LatinoNumber(filas);
            });
        });
    }

    private static string OpcionesCopyDestino(string fn, string formato, string delimitador, bool encabezado, string? nulos,
        List<string>? particionarPor, string? comprimir)
    {
        var partes = new List<string>();
        if (formato == "csv")
        {
            if (delimitador.Length != 1)
                throw new RuntimeError(null!, $"duckldb.{fn}(): 'delimitador' debe ser exactamente un carácter.");
            partes.Add("FORMAT CSV");
            partes.Add("DELIMITER '" + EscaparLiteralSql(delimitador) + "'");
            partes.Add("HEADER " + (encabezado ? "true" : "false"));
            if (nulos is not null) partes.Add("NULL '" + EscaparLiteralSql(nulos) + "'");
            if (comprimir is not null) partes.Add("COMPRESSION '" + EscaparLiteralSql(comprimir) + "'");
        }
        else if (formato == "parquet")
        {
            partes.Add("FORMAT PARQUET");
            if (comprimir is not null) partes.Add("COMPRESSION '" + EscaparLiteralSql(comprimir) + "'");
            if (particionarPor is not null)
                partes.Add("PARTITION_BY (" + string.Join(", ", particionarPor.Select(c => EntrecomillarColumna(ExigirTextoNoVacio(fn, "particionarPor", new LatinoString(c))))) + ")");
        }
        else if (formato == "json")
        {
            partes.Add("FORMAT JSON");
            partes.Add("ARRAY true");
        }
        else if (formato == "ndjson")
        {
            partes.Add("FORMAT JSON");
            partes.Add("ARRAY false");
        }
        else
        {
            throw new RuntimeError(null!, $"duckldb.{fn}(): formato de destino no soportado '{formato}'.");
        }
        return string.Join(", ", partes);
    }

    private static string RutaTemporalDestino(string destino)
    {
        string? directorio = Path.GetDirectoryName(destino);
        string nombre = Path.GetFileName(destino);
        if (string.IsNullOrEmpty(directorio)) directorio = Directory.GetCurrentDirectory();
        return Path.Combine(directorio, "." + nombre + ".tmp-" + Guid.NewGuid().ToString("N"));
    }

    private static void PrepararDestino(string fn, string destino, bool esDirectorio, bool sobrescribir)
    {
        if (esDirectorio)
        {
            if (File.Exists(destino))
                throw new RuntimeError(null!, $"duckldb.{fn}(): el destino '{destino}' es un archivo y se esperaba una carpeta particionada.");
            if (Directory.Exists(destino) && !sobrescribir && Directory.EnumerateFileSystemEntries(destino).Any())
                throw new RuntimeError(null!, $"duckldb.{fn}(): la carpeta de destino '{destino}' ya existe y tiene contenido. Usa 'sobrescribir: cierto' para reemplazarla.");
        }
        else
        {
            if (Directory.Exists(destino))
                throw new RuntimeError(null!, $"duckldb.{fn}(): el destino '{destino}' es una carpeta y se esperaba un archivo.");
            if (File.Exists(destino) && !sobrescribir)
                throw new RuntimeError(null!, $"duckldb.{fn}(): el archivo de destino '{destino}' ya existe. Usa 'sobrescribir: cierto' para reemplazarlo.");
        }
    }

    private static void FinalizarDestino(string fn, string temporal, string destino, bool esDirectorio, bool sobrescribir)
    {
        try
        {
            if (esDirectorio)
            {
                if (Directory.Exists(destino))
                {
                    if (!sobrescribir && Directory.EnumerateFileSystemEntries(destino).Any())
                        throw new RuntimeError(null!, $"duckldb.{fn}(): la carpeta de destino '{destino}' ya existe y tiene contenido.");
                    Directory.Delete(destino, true);
                }
                Directory.Move(temporal, destino);
            }
            else
            {
                if (File.Exists(destino) && !sobrescribir)
                    throw new RuntimeError(null!, $"duckldb.{fn}(): el archivo de destino '{destino}' ya existe. Usa 'sobrescribir: cierto' para reemplazarlo.");
                File.Move(temporal, destino, sobrescribir);
            }
        }
        catch (RuntimeError)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new RuntimeError(null!, $"duckldb.{fn}(): no se pudo mover el resultado a '{destino}': {ex.Message}");
        }
    }

    /// <summary>Ejecuta COPY (consulta) TO ruta con la ruta parametrizada; si el binding no admite parámetro, usa literal escapado.</summary>
    private static void EjecutarCopy(DbEntry entry, string fn, string consulta, List<string> parametrosConsulta,
        string rutaDestino, string opcionesCopy, int tiempoLimiteMs)
    {
        string sqlParam = $"COPY ({consulta}) TO ? ({opcionesCopy})";
        try
        {
            ConTiempoLimite(entry, tiempoLimiteMs, () =>
            {
                using var cmd = entry.Conexion.CreateCommand();
                cmd.CommandText = sqlParam;
                foreach (string p in parametrosConsulta) cmd.Parameters.Add(new DuckDBParameter { Value = p });
                cmd.Parameters.Add(new DuckDBParameter { Value = rutaDestino });
                cmd.ExecuteNonQuery();
                return true;
            });
        }
        catch (RuntimeError ex) when (MensajeIndicaRutaNoParametrizable(ex.Message))
        {
            string sqlLiteral = $"COPY ({consulta}) TO '{EscaparLiteralSql(rutaDestino)}' ({opcionesCopy})";
            ConTiempoLimite(entry, tiempoLimiteMs, () =>
            {
                using var cmd = entry.Conexion.CreateCommand();
                cmd.CommandText = sqlLiteral;
                foreach (string p in parametrosConsulta) cmd.Parameters.Add(new DuckDBParameter { Value = p });
                cmd.ExecuteNonQuery();
                return true;
            });
        }
    }

    private static bool MensajeIndicaRutaNoParametrizable(string mensaje) =>
        mensaje.Contains("parameter", StringComparison.OrdinalIgnoreCase)
        || mensaje.Contains("constant", StringComparison.OrdinalIgnoreCase)
        || mensaje.Contains("parser", StringComparison.OrdinalIgnoreCase);

    /// <summary>Escribe el resultado de 'consulta' (con sus parámetros) en el destino de forma atómica.</summary>
    private static (string rutaFinal, long filas) ExportarInterno(DbEntry entry, string fn, string consulta, List<string> parametrosConsulta,
        string destino, string formato, bool sobrescribir, string delimitador, bool encabezado, string? nulos,
        Encoding? encodingDestino, List<string>? particionarPor, string? comprimir, int tiempoLimiteMs)
    {
        string rutaFinal = Path.GetFullPath(destino);
        bool esDirectorio = particionarPor is not null && particionarPor.Count > 0;
        if (esDirectorio && formato != "parquet")
            throw new RuntimeError(null!, $"duckldb.{fn}(): 'particionarPor' solo está soportado con formato Parquet.");

        PrepararDestino(fn, rutaFinal, esDirectorio, sobrescribir);
        string? directorioPadre = Path.GetDirectoryName(rutaFinal);
        if (!string.IsNullOrEmpty(directorioPadre) && !Directory.Exists(directorioPadre))
        {
            try { Directory.CreateDirectory(directorioPadre); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new RuntimeError(null!, $"duckldb.{fn}(): no se pudo crear la carpeta '{directorioPadre}': {ex.Message}");
            }
        }

        string opcionesCopy = OpcionesCopyDestino(fn, formato, delimitador, encabezado, nulos, particionarPor, comprimir);
        string temporal = RutaTemporalDestino(rutaFinal);
        bool esCsvConTranscodificacion = formato == "csv" && encodingDestino is not null;
        string temporalCopy = esCsvConTranscodificacion ? RutaTemporalDestino(rutaFinal) : temporal;
        bool movido = false;
        try
        {
            if (esDirectorio) Directory.CreateDirectory(temporal);
            EjecutarCopy(entry, fn, consulta, parametrosConsulta, temporalCopy, opcionesCopy, tiempoLimiteMs);

            if (esCsvConTranscodificacion)
            {
                string texto = File.ReadAllText(temporalCopy, new UTF8Encoding(false));
                File.WriteAllText(temporal, texto, encodingDestino!);
                try { File.Delete(temporalCopy); } catch { /* mejor esfuerzo */ }
            }

            FinalizarDestino(fn, temporal, rutaFinal, esDirectorio, sobrescribir);
            movido = true;
        }
        finally
        {
            if (!movido)
            {
                try { if (File.Exists(temporal)) File.Delete(temporal); } catch { /* mejor esfuerzo */ }
                try { if (Directory.Exists(temporal)) Directory.Delete(temporal, true); } catch { /* mejor esfuerzo */ }
            }
            if (esCsvConTranscodificacion)
            {
                try { if (File.Exists(temporalCopy)) File.Delete(temporalCopy); } catch { /* mejor esfuerzo */ }
            }
        }

        long filas = ContarFilas(entry, fn, consulta, parametrosConsulta, tiempoLimiteMs);
        return (rutaFinal, filas);
    }

    private static long ContarFilas(DbEntry entry, string fn, string consulta, List<string> parametrosConsulta, int tiempoLimiteMs)
    {
        return ConTiempoLimite(entry, tiempoLimiteMs, () =>
        {
            using var cmd = entry.Conexion.CreateCommand();
            cmd.CommandText = $"SELECT count(*) FROM ({consulta}) AS __duckldb_conteo";
            foreach (string p in parametrosConsulta) cmd.Parameters.Add(new DuckDBParameter { Value = p });
            object? total = cmd.ExecuteScalar();
            return total is null or DBNull ? 0L : Convert.ToInt64(total, CultureInfo.InvariantCulture);
        });
    }

    [LatinoExtension("duckldb.exportar",
        Args = "db, consulta, ruta, [opciones]",
        Help = "Exporta el resultado de una consulta SQL a CSV, Parquet, JSON (arreglo) o NDJSON de forma atómica (archivo temporal + movimiento). " +
               "Opciones: formato (inferido por extensión), sobrescribir (falso), delimitador (','), encabezado (cierto), " +
               "codificacion ('utf-8'), nulos (nulo), particionarPor (columnas, solo Parquet), comprimir (nulo), tiempoLimiteMs (0). " +
               "Devuelve { ruta, formato, filas }.",
        Returns = "diccionario")]
    public static LatinoObject Exportar(List<LatinoObject> args)
    {
        ValidarAridad("exportar", args, 3, 4);
        var entry = ObtenerEntrada(ExigirCadena("exportar", "db", args[0]));
        string consulta = ExigirTextoNoVacio("exportar", "consulta", args[1]).Trim().TrimEnd(';').TrimEnd();
        string ruta = ExigirTextoNoVacio("exportar", "ruta", args[2]);
        var ops = LeerOpciones("exportar", args.Count >= 4 ? args[3] : null, ClavesExportar);

        string formato = NormalizarFormatoDestino("exportar", OpcionTexto("exportar", ops, "formato", "auto") ?? "auto");
        if (formato == "auto") formato = FormatoDeRuta("exportar", ruta, esDestino: true);
        bool sobrescribir = OpcionLogico("exportar", ops, "sobrescribir", false);
        string delimitador = OpcionTexto("exportar", ops, "delimitador", ",") ?? ",";
        bool encabezado = OpcionLogico("exportar", ops, "encabezado", true);
        string codificacion = OpcionTexto("exportar", ops, "codificacion", "utf-8") ?? "utf-8";
        Encoding? encoding = CodificacionDe("exportar", "codificacion", codificacion);
        string? nulos = OpcionTextoNulo("exportar", ops, "nulos");
        List<string>? particionarPor = OpcionParticion("exportar", ops, "particionarPor");
        string? comprimir = OpcionTextoNulo("exportar", ops, "comprimir");
        int tiempo = OpcionEntero("exportar", ops, "tiempoLimiteMs", 0, 0);

        return ConBloqueo(entry, () =>
        {
            VerificarSentenciaSegura(entry, consulta, "exportar");
            ValidarRutaPermitida(entry, ruta, "exportar", "ruta");
            var (rutaFinal, filas) = ExportarInterno(entry, "exportar", consulta, new List<string>(), ruta, formato,
                sobrescribir, delimitador, encabezado, nulos, encoding, particionarPor, comprimir, tiempo);
            return Conversor.DiccionarioDe(
                ("ruta", new LatinoString(rutaFinal)),
                ("formato", new LatinoString(formato)),
                ("filas", new LatinoNumber(filas)));
        });
    }

    private static void CerrarEntradaInterna(DbEntry entry)
    {
        lock (entry.SyncRoot)
        {
            if (entry.Cerrada) return;
            entry.Cerrada = true;
            try { entry.Conexion.Close(); } finally { entry.Conexion.Dispose(); }
        }
        if (!entry.EsMemoria) _rutasActivas.TryRemove(entry.RutaNormalizada, out _);
    }

    [LatinoExtension("duckldb.convertir",
        Args = "origen, destino, [opciones]",
        Help = "Convierte un archivo CSV, Parquet o JSON (origen con comodines o lista) a CSV, Parquet, JSON o NDJSON de forma atómica, " +
               "sin dejar conexiones abiertas. Opciones: formatoOrigen ('auto'), formatoDestino ('auto'), carpetasPermitidas (nulo), " +
               "sobrescribir (falso), delimitador (','), encabezado (cierto), codificacion ('utf-8'), nulos (nulo), formatoJson ('auto'), " +
               "delimitadorDestino (','), encabezadoDestino (cierto), codificacionDestino ('utf-8'), nulosDestino (nulo), " +
               "particionarPor (columnas, solo Parquet), comprimir (nulo), tiempoLimiteMs (0). Devuelve { origen, destino, formatoOrigen, formatoDestino, filas }.",
        Returns = "diccionario")]
    public static LatinoObject Convertir(List<LatinoObject> args)
    {
        ValidarAridad("convertir", args, 2, 3);
        var origen = LeerRutas("convertir", "origen", args[0]);
        string destino = ExigirTextoNoVacio("convertir", "destino", args[1]);
        var ops = LeerOpciones("convertir", args.Count >= 3 ? args[2] : null, ClavesConvertir);

        string formatoOrigen = NormalizarFormatoOrigen("convertir", OpcionTexto("convertir", ops, "formatoOrigen", "auto") ?? "auto");
        if (formatoOrigen == "auto") formatoOrigen = FormatoDeRuta("convertir", origen[0], esDestino: false);
        string formatoDestino = NormalizarFormatoDestino("convertir", OpcionTexto("convertir", ops, "formatoDestino", "auto") ?? "auto");
        if (formatoDestino == "auto") formatoDestino = FormatoDeRuta("convertir", destino, esDestino: true);

        List<string>? carpetas = null;
        if (ops.TryGetValue("carpetasPermitidas", out var vc) && !EsNulo(vc))
        {
            List<string> crudas = vc is LatinoString cs
                ? new List<string> { ExigirTextoNoVacio("convertir", "carpetasPermitidas", cs) }
                : LeerListaTextos("convertir", "carpetasPermitidas", vc);
            carpetas = NormalizarCarpetasPermitidas("convertir", crudas);
        }

        bool sobrescribir = OpcionLogico("convertir", ops, "sobrescribir", false);
        string delimitador = OpcionTexto("convertir", ops, "delimitador", ",") ?? ",";
        bool encabezado = OpcionLogico("convertir", ops, "encabezado", true);
        string codificacion = OpcionTexto("convertir", ops, "codificacion", "utf-8") ?? "utf-8";
        Encoding? encodingOrigen = CodificacionDe("convertir", "codificacion", codificacion);
        string? nulos = OpcionTextoNulo("convertir", ops, "nulos");
        string? formatoJson = OpcionTexto("convertir", ops, "formatoJson", "auto");
        string delimitadorDestino = OpcionTexto("convertir", ops, "delimitadorDestino", ",") ?? ",";
        bool encabezadoDestino = OpcionLogico("convertir", ops, "encabezadoDestino", true);
        string codificacionDestino = OpcionTexto("convertir", ops, "codificacionDestino", "utf-8") ?? "utf-8";
        Encoding? encodingDestino = CodificacionDe("convertir", "codificacionDestino", codificacionDestino);
        string? nulosDestino = OpcionTextoNulo("convertir", ops, "nulosDestino");
        List<string>? particionarPor = OpcionParticion("convertir", ops, "particionarPor");
        string? comprimir = OpcionTextoNulo("convertir", ops, "comprimir");
        int tiempo = OpcionEntero("convertir", ops, "tiempoLimiteMs", 0, 0);

        var entry = AbrirConexion(":memory:", false, false, carpetas, null, null, null, "UTC", null, "convertir", registrar: false);
        try
        {
            return ConBloqueo(entry, () =>
            {
                foreach (string ruta in origen) ValidarRutaPermitida(entry, ruta, "convertir", "origen");
                ValidarRutaPermitida(entry, destino, "convertir", "destino");

                using var temp = new ArchivosTemporales();
                List<string> rutasMotor = origen;
                string fuente;
                if (formatoOrigen == "csv")
                {
                    if (encodingOrigen is not null) rutasMotor = TranscodificarATemporalUtf8(origen, encodingOrigen, temp);
                    fuente = FuenteCsvSql(rutasMotor, delimitador, encabezado, nulos, null, true, false, "convertir");
                }
                else if (formatoOrigen == "parquet")
                {
                    fuente = FuenteParquetSql(rutasMotor, null);
                }
                else
                {
                    fuente = FuenteJsonSql(rutasMotor, "convertir", formatoJson);
                }

                string tablaTemporal = "__duckldb_conv_" + Guid.NewGuid().ToString("N");
                using (var crear = entry.Conexion.CreateCommand())
                {
                    crear.CommandText = $"CREATE TEMP TABLE {tablaTemporal} AS SELECT * FROM {fuente}";
                    foreach (string ruta in rutasMotor) crear.Parameters.Add(new DuckDBParameter { Value = ruta });
                    crear.ExecuteNonQuery();
                }

                try
                {
                    var (rutaFinal, filas) = ExportarInterno(entry, "convertir", "SELECT * FROM " + tablaTemporal, new List<string>(),
                        destino, formatoDestino, sobrescribir, delimitadorDestino, encabezadoDestino, nulosDestino,
                        encodingDestino, particionarPor, comprimir, tiempo);
                    string origenTexto = origen.Count == 1 ? origen[0] : string.Join(", ", origen);
                    return Conversor.DiccionarioDe(
                        ("origen", new LatinoString(origenTexto)),
                        ("destino", new LatinoString(rutaFinal)),
                        ("formatoOrigen", new LatinoString(formatoOrigen)),
                        ("formatoDestino", new LatinoString(formatoDestino)),
                        ("filas", new LatinoNumber(filas)));
                }
                finally
                {
                    try
                    {
                        using var borrar = entry.Conexion.CreateCommand();
                        borrar.CommandText = $"DROP TABLE IF EXISTS {tablaTemporal}";
                        borrar.ExecuteNonQuery();
                    }
                    catch { /* la conexión es temporal y se cierra igualmente */ }
                }
            });
        }
        finally
        {
            CerrarEntradaInterna(entry);
        }
    }

    [LatinoExtension("duckldb.infoParquet",
        Args = "db, ruta",
        Help = "Devuelve los metadatos de uno o varios archivos Parquet: { ruta, archivos, filas, gruposFila, creadoPor, " +
               "versionFormato, columnas: [{ nombre, tipo, repeticion, tipoConvertido, escala, precision, tipoLogico, tipoDuckDB }], " +
               "detalle: [{ archivo, filas, gruposFila }] }.",
        Returns = "diccionario")]
    public static LatinoObject InfoParquet(List<LatinoObject> args)
    {
        ValidarAridad("infoParquet", args, 2, 2);
        var entry = ObtenerEntrada(ExigirCadena("infoParquet", "db", args[0]));
        var rutas = LeerRutas("infoParquet", "ruta", args[1]);

        return ConBloqueo(entry, () =>
        {
            foreach (string ruta in rutas) ValidarRutaPermitida(entry, ruta, "infoParquet", "ruta");

            var detalle = new List<LatinoObject>();
            long filasTotales = 0;
            long gruposTotales = 0;
            string? creadoPor = null, versionFormato = null;
            int archivos = 0;

            using (var cmd = entry.Conexion.CreateCommand())
            {
                cmd.CommandText = "SELECT file_name, created_by, num_rows, num_row_groups, format_version FROM parquet_file_metadata(" + MarcadoresRuta(rutas.Count) + ")";
                foreach (string ruta in rutas) cmd.Parameters.Add(new DuckDBParameter { Value = ruta });
                using var lector = cmd.ExecuteReader();
                while (lector.Read())
                {
                    string archivo = lector.IsDBNull(0) ? "" : lector.GetString(0);
                    string? creador = lector.IsDBNull(1) ? null : lector.GetString(1);
                    long filas = lector.IsDBNull(2) ? 0 : lector.GetInt64(2);
                    long grupos = lector.IsDBNull(3) ? 0 : lector.GetInt64(3);
                    string? version = lector.IsDBNull(4) ? null : lector.GetInt64(4).ToString(CultureInfo.InvariantCulture);
                    archivos++;
                    filasTotales += filas;
                    gruposTotales += grupos;
                    if (creadoPor is null) creadoPor = creador;
                    if (versionFormato is null) versionFormato = version;
                    detalle.Add(Conversor.DiccionarioDe(
                        ("archivo", new LatinoString(archivo)),
                        ("filas", new LatinoNumber(filas)),
                        ("gruposFila", new LatinoNumber(grupos))));
                }
            }

            var columnas = new List<LatinoObject>();
            using (var cmd = entry.Conexion.CreateCommand())
            {
                cmd.CommandText = "SELECT name, type, repetition_type, converted_type, scale, precision, logical_type, duckdb_type FROM parquet_schema(?)";
                cmd.Parameters.Add(new DuckDBParameter { Value = rutas[0] });
                using var lector = cmd.ExecuteReader();
                while (lector.Read())
                {
                    string? tipo = lector.IsDBNull(1) ? null : lector.GetString(1);
                    string? tipoDuck = lector.IsDBNull(7) ? null : lector.GetString(7);
                    if (tipo is null && tipoDuck is null) continue; // entrada raíz del esquema
                    columnas.Add(Conversor.DiccionarioDe(
                        ("nombre", new LatinoString(lector.IsDBNull(0) ? "" : lector.GetString(0))),
                        ("tipo", tipo is null ? LatinoNull.Instance : new LatinoString(tipo)),
                        ("repeticion", lector.IsDBNull(2) ? LatinoNull.Instance : new LatinoString(lector.GetString(2))),
                        ("tipoConvertido", lector.IsDBNull(3) ? LatinoNull.Instance : new LatinoString(lector.GetString(3))),
                        ("escala", lector.IsDBNull(4) ? LatinoNull.Instance : new LatinoNumber(lector.GetInt64(4))),
                        ("precision", lector.IsDBNull(5) ? LatinoNull.Instance : new LatinoNumber(lector.GetInt64(5))),
                        ("tipoLogico", lector.IsDBNull(6) ? LatinoNull.Instance : new LatinoString(lector.GetString(6))),
                        ("tipoDuckDB", tipoDuck is null ? LatinoNull.Instance : new LatinoString(tipoDuck))));
                }
            }

            string rutaTexto = rutas.Count == 1 ? rutas[0] : string.Join(", ", rutas);
            return Conversor.DiccionarioDe(
                ("ruta", new LatinoString(rutaTexto)),
                ("archivos", new LatinoNumber(archivos)),
                ("filas", new LatinoNumber(filasTotales)),
                ("gruposFila", new LatinoNumber(gruposTotales)),
                ("creadoPor", creadoPor is null ? LatinoNull.Instance : new LatinoString(creadoPor)),
                ("versionFormato", versionFormato is null ? LatinoNull.Instance : new LatinoString(versionFormato)),
                ("columnas", new LatinoList(columnas)),
                ("detalle", new LatinoList(detalle)));
        });
    }

    #endregion
}
