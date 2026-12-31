using DuckDB.NET.Data;
using Latino.Core.Runtime;
using Latino.Core.Types;

namespace Latino.DuckLDB;

public static partial class DuckLDBPlugin
{
    #region Helpers de bases y extensiones

    private static readonly string[] ClavesAdjuntar = { "soloLectura", "tipo" };

    private static readonly string[] ClavesExportarBase = { "formato", "sobrescribir" };

    /// <summary>Valida que el alias sea un identificador simple y lo devuelve entrecomillado y escapado.</summary>
    private static string EntrecomillarAliasBase(string fn, string alias)
    {
        bool valido = alias.Length is > 0 and <= 128;
        for (int i = 0; valido && i < alias.Length; i++)
        {
            char c = alias[i];
            if (c == '_' || char.IsLetter(c)) continue;
            if (i > 0 && char.IsDigit(c)) continue;
            valido = false;
        }
        if (!valido)
            throw new RuntimeError(null!,
                $"duckldb.{fn}(): 'alias' inválido '{alias}'. Debe ser un identificador simple: letras, dígitos o '_', " +
                "sin comenzar por dígito y sin espacios ni signos.");
        return EntrecomillarIdentificador(fn, "alias", alias, permitirCalificado: false);
    }

    private static string NormalizarTipoAdjunto(string fn, string tipo)
    {
        switch (NormalizarClave(tipo))
        {
            case "duckdb": return "duckdb";
            case "sqlite": return "sqlite";
            case "postgres":
            case "postgresql": return "postgres";
            case "mysql": return "mysql";
            default:
                throw new RuntimeError(null!,
                    $"duckldb.{fn}(): 'tipo' no soportado '{tipo}'. Válidos: duckdb, sqlite, postgres, mysql.");
        }
    }

    private static string NormalizarFormatoBase(string fn, string formato)
    {
        switch (NormalizarClave(formato))
        {
            case "parquet": return "parquet";
            case "csv": return "csv";
            default:
                throw new RuntimeError(null!,
                    $"duckldb.{fn}(): 'formato' inválido '{formato}'. Válidos: parquet, csv.");
        }
    }

    private static string RutaCompletaBase(string fn, string parametro, string ruta)
    {
        try
        {
            return Path.GetFullPath(ruta);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new RuntimeError(null!, $"duckldb.{fn}(): '{parametro}' inválida '{ruta}': {ex.Message}");
        }
    }

    private static void EjecutarComandoExtension(DbEntry entry, string sql)
    {
        using var cmd = entry.Conexion.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    /// <summary>Consulta el estado de una extensión; devuelve false si duckdb_extensions() no está disponible.</summary>
    private static bool EstadoExtension(DbEntry entry, string nombre, out bool existe, out bool instalada, out bool cargada)
    {
        existe = false;
        instalada = false;
        cargada = false;
        try
        {
            using var cmd = entry.Conexion.CreateCommand();
            cmd.CommandText = "SELECT installed, loaded FROM duckdb_extensions() WHERE lower(extension_name) = ?";
            cmd.Parameters.Add(new DuckDBParameter { Value = nombre });
            using var lector = cmd.ExecuteReader();
            if (!lector.Read()) return true;
            existe = true;
            instalada = !lector.IsDBNull(0) && lector.GetBoolean(0);
            cargada = !lector.IsDBNull(1) && lector.GetBoolean(1);
            return true;
        }
        catch (DuckDBException)
        {
            // duckdb_extensions() recorre el repositorio de extensiones y falla si el acceso externo
            // está restringido (p. ej. carpetasPermitidas con enable_external_access = false).
            return false;
        }
    }

    private static bool IntentarCargarExtensionInterna(DbEntry entry, string nombre)
    {
        try
        {
            EjecutarComandoExtension(entry, $"LOAD \"{nombre}\"");
            return true;
        }
        catch (DuckDBException)
        {
            return false;
        }
    }

    /// <summary>Busca el binario local de una extensión en 'lib/duckdb_extensiones/' o junto a duckldb.dll.</summary>
    private static string? BuscarBinarioExtensionLocal(string nombre)
    {
        string? baseDir = null;
        try
        {
            string ubicacion = typeof(DuckLDBPlugin).Assembly.Location;
            if (!string.IsNullOrEmpty(ubicacion)) baseDir = Path.GetDirectoryName(ubicacion);
        }
        catch (Exception)
        {
            // sin ubicación de ensamblado: se usa la carpeta base de la aplicación
        }
        if (string.IsNullOrEmpty(baseDir)) baseDir = AppContext.BaseDirectory;
        if (string.IsNullOrEmpty(baseDir)) return null;

        string[] nombresArchivo = OperatingSystem.IsWindows()
            ? new[] { nombre + ".duckdb_extension.dll", nombre + ".duckdb_extension" }
            : new[] { nombre + ".duckdb_extension.so", nombre + ".duckdb_extension" };
        string[] carpetas =
        {
            Path.Combine(baseDir, "lib", "duckdb_extensiones"),
            baseDir
        };
        foreach (string carpeta in carpetas)
        {
            if (!Directory.Exists(carpeta)) continue;
            foreach (string archivo in nombresArchivo)
            {
                string ruta = Path.Combine(carpeta, archivo);
                if (File.Exists(ruta)) return Path.GetFullPath(ruta);
            }
        }
        return null;
    }

    #endregion

    #region 5. Bases y extensiones (6)

    [LatinoExtension("duckldb.adjuntar",
        Args = "db, ruta, alias, [opciones]",
        Help = "Adjunta otra base de datos DuckDB a la conexión actual (ATTACH) con el alias indicado. " +
               "Opciones: soloLectura (falso; se fuerza en cierto si la conexión principal es solo lectura), " +
               "tipo ('duckdb'|'sqlite'|'postgres'|'mysql'). Devuelve cierto si se adjuntó.",
        Returns = "logico")]
    public static LatinoObject Adjuntar(List<LatinoObject> args)
    {
        ValidarAridad("adjuntar", args, 3, 4);
        var entry = ObtenerEntrada(ExigirCadena("adjuntar", "db", args[0]));
        string ruta = ExigirTextoNoVacio("adjuntar", "ruta", args[1]);
        string alias = ExigirTextoNoVacio("adjuntar", "alias", args[2]);
        var ops = LeerOpciones("adjuntar", args.Count >= 4 ? args[3] : null, ClavesAdjuntar);

        bool soloLectura = OpcionLogico("adjuntar", ops, "soloLectura", false);
        string tipo = NormalizarTipoAdjunto("adjuntar", OpcionTexto("adjuntar", ops, "tipo", "duckdb") ?? "duckdb");
        string aliasSql = EntrecomillarAliasBase("adjuntar", alias);

        return ConBloqueo(entry, () =>
        {
            bool esMemoria = string.Equals(ruta, ":memory:", StringComparison.Ordinal);
            string rutaFinal = ruta;
            if (!esMemoria)
            {
                ValidarRutaPermitida(entry, ruta, "adjuntar", "ruta");
                rutaFinal = RutaCompletaBase("adjuntar", "ruta", ruta);
                if (entry.SoloLectura) soloLectura = true;
                if (soloLectura && !File.Exists(rutaFinal))
                    throw new RuntimeError(null!, $"El archivo '{ruta}' no existe; no se puede adjuntar en modo solo lectura.");
            }

            var partes = new List<string>();
            if (tipo != "duckdb") partes.Add("TYPE " + tipo);
            if (soloLectura) partes.Add("READ_ONLY");
            string opcionesSql = partes.Count > 0 ? " (" + string.Join(", ", partes) + ")" : "";

            using var cmd = entry.Conexion.CreateCommand();
            cmd.CommandText = $"ATTACH ? AS {aliasSql}{opcionesSql}";
            cmd.Parameters.Add(new DuckDBParameter { Value = rutaFinal });
            cmd.ExecuteNonQuery();
            return new LatinoBoolean(true);
        });
    }

    [LatinoExtension("duckldb.separar",
        Args = "db, alias",
        Help = "Separa la base de datos adjuntada con el alias indicado (DETACH DATABASE). Devuelve cierto si se separó.",
        Returns = "logico")]
    public static LatinoObject Separar(List<LatinoObject> args)
    {
        ValidarAridad("separar", args, 2, 2);
        var entry = ObtenerEntrada(ExigirCadena("separar", "db", args[0]));
        string alias = ExigirTextoNoVacio("separar", "alias", args[1]);
        string aliasSql = EntrecomillarAliasBase("separar", alias);

        return ConBloqueo(entry, () =>
        {
            using var cmd = entry.Conexion.CreateCommand();
            cmd.CommandText = $"DETACH DATABASE {aliasSql}";
            cmd.ExecuteNonQuery();
            return new LatinoBoolean(true);
        });
    }

    [LatinoExtension("duckldb.exportarBase",
        Args = "db, carpeta, [opciones]",
        Help = "Exporta toda la base de datos (schema.sql, load.sql y los datos de cada tabla) a una carpeta mediante EXPORT DATABASE, " +
               "de forma atómica (carpeta temporal + movimiento). Opciones: formato ('parquet'|'csv'), sobrescribir (falso). " +
               "Devuelve cierto si se exportó.",
        Returns = "logico")]
    public static LatinoObject ExportarBase(List<LatinoObject> args)
    {
        ValidarAridad("exportarBase", args, 2, 3);
        var entry = ObtenerEntrada(ExigirCadena("exportarBase", "db", args[0]));
        string carpeta = ExigirTextoNoVacio("exportarBase", "carpeta", args[1]);
        var ops = LeerOpciones("exportarBase", args.Count >= 3 ? args[2] : null, ClavesExportarBase);

        string formato = NormalizarFormatoBase("exportarBase", OpcionTexto("exportarBase", ops, "formato", "parquet") ?? "parquet");
        bool sobrescribir = OpcionLogico("exportarBase", ops, "sobrescribir", false);

        return ConBloqueo(entry, () =>
        {
            ValidarRutaPermitida(entry, carpeta, "exportarBase", "carpeta");
            string rutaFinal = RutaCompletaBase("exportarBase", "carpeta", carpeta);
            PrepararDestino("exportarBase", rutaFinal, esDirectorio: true, sobrescribir);

            string? padre = Path.GetDirectoryName(rutaFinal);
            if (!string.IsNullOrEmpty(padre) && !Directory.Exists(padre))
            {
                try
                {
                    Directory.CreateDirectory(padre);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new RuntimeError(null!, $"duckldb.exportarBase(): no se pudo crear la carpeta '{padre}': {ex.Message}");
                }
            }

            string temporal = RutaTemporalDestino(rutaFinal);
            bool movido = false;
            try
            {
                string formatoSql = formato == "parquet" ? "PARQUET" : "CSV";
                EjecutarComandoExtension(entry, $"EXPORT DATABASE '{EscaparLiteralSql(temporal)}' (FORMAT {formatoSql})");
                FinalizarDestino("exportarBase", temporal, rutaFinal, esDirectorio: true, sobrescribir);
                movido = true;
            }
            finally
            {
                if (!movido)
                {
                    try { if (Directory.Exists(temporal)) Directory.Delete(temporal, true); } catch { /* mejor esfuerzo */ }
                    try { if (File.Exists(temporal)) File.Delete(temporal); } catch { /* mejor esfuerzo */ }
                }
            }
            return new LatinoBoolean(true);
        });
    }

    [LatinoExtension("duckldb.importarBase",
        Args = "db, carpeta",
        Help = "Importa en la conexión una base de datos exportada con duckldb.exportarBase() (IMPORT DATABASE). " +
               "Verifica que existan 'schema.sql' y 'load.sql' y que ninguno contenga INSTALL, LOAD ni UPDATE EXTENSIONS. " +
               "Devuelve cierto si se importó.",
        Returns = "logico")]
    public static LatinoObject ImportarBase(List<LatinoObject> args)
    {
        ValidarAridad("importarBase", args, 2, 2);
        var entry = ObtenerEntrada(ExigirCadena("importarBase", "db", args[0]));
        string carpeta = ExigirTextoNoVacio("importarBase", "carpeta", args[1]);

        return ConBloqueo(entry, () =>
        {
            ExigirEscritura(entry);
            ValidarRutaPermitida(entry, carpeta, "importarBase", "carpeta");
            string rutaFinal = RutaCompletaBase("importarBase", "carpeta", carpeta);

            if (!Directory.Exists(rutaFinal))
                throw new RuntimeError(null!, $"duckldb.importarBase(): la carpeta '{carpeta}' no existe.");
            string schema = Path.Combine(rutaFinal, "schema.sql");
            string load = Path.Combine(rutaFinal, "load.sql");
            if (!File.Exists(schema) || !File.Exists(load))
            {
                string faltante = !File.Exists(schema) ? "schema.sql" : "load.sql";
                throw new RuntimeError(null!,
                    $"duckldb.importarBase(): la carpeta '{carpeta}' no contiene '{faltante}'; " +
                    "debe ser una carpeta generada por duckldb.exportarBase().");
            }

            VerificarSentenciaSegura(entry, File.ReadAllText(schema), "importarBase");
            VerificarSentenciaSegura(entry, File.ReadAllText(load), "importarBase");

            EjecutarComandoExtension(entry, $"IMPORT DATABASE '{EscaparLiteralSql(rutaFinal)}'");
            return new LatinoBoolean(true);
        });
    }

    [LatinoExtension("duckldb.extensiones",
        Args = "db",
        Help = "Lista las extensiones conocidas por DuckDB como diccionarios " +
               "{ nombre, instalada, cargada, descripcion, origen, rutaInstalacion } (de duckdb_extensions()).",
        Returns = "lista")]
    public static LatinoObject Extensiones(List<LatinoObject> args)
    {
        ValidarAridad("extensiones", args, 1, 1);
        var entry = ObtenerEntrada(ExigirCadena("extensiones", "db", args[0]));

        return ConBloqueo(entry, () =>
        {
            var lista = new List<LatinoObject>();
            using var cmd = entry.Conexion.CreateCommand();
            cmd.CommandText =
                "SELECT extension_name, installed, loaded, description, install_mode, install_path " +
                "FROM duckdb_extensions() ORDER BY extension_name";
            using var lector = cmd.ExecuteReader();
            while (lector.Read())
            {
                string nombre = lector.IsDBNull(0) ? "" : lector.GetString(0);
                bool instalada = !lector.IsDBNull(1) && lector.GetBoolean(1);
                bool cargada = !lector.IsDBNull(2) && lector.GetBoolean(2);
                string? descripcion = lector.IsDBNull(3) ? null : lector.GetString(3);
                string? origen = lector.IsDBNull(4) ? null : lector.GetString(4);
                string? rutaInstalacion = lector.IsDBNull(5) ? null : lector.GetString(5);
                lista.Add(Conversor.DiccionarioDe(
                    ("nombre", new LatinoString(nombre)),
                    ("instalada", new LatinoBoolean(instalada)),
                    ("cargada", new LatinoBoolean(cargada)),
                    ("descripcion", descripcion is null ? LatinoNull.Instance : new LatinoString(descripcion)),
                    ("origen", origen is null ? LatinoNull.Instance : new LatinoString(origen)),
                    ("rutaInstalacion", rutaInstalacion is null ? LatinoNull.Instance : new LatinoString(rutaInstalacion))));
            }
            return new LatinoList(lista);
        });
    }

    [LatinoExtension("duckldb.cargarExtension",
        Args = "db, nombre",
        Help = "Carga una extensión de DuckDB en la conexión. Busca primero el binario local en 'lib/duckdb_extensiones/' o junto a " +
               "duckldb.dll; si no existe, solo descarga con INSTALL cuando permitirDescargas es cierto y no hay carpetasPermitidas. " +
               "El nombre debe cumplir ^[a-z0-9_]+$ (se normaliza a minúsculas). Devuelve cierto si quedó cargada.",
        Returns = "logico")]
    public static LatinoObject CargarExtension(List<LatinoObject> args)
    {
        ValidarAridad("cargarExtension", args, 2, 2);
        var entry = ObtenerEntrada(ExigirCadena("cargarExtension", "db", args[0]));
        string original = ExigirTextoNoVacio("cargarExtension", "nombre", args[1]);
        string nombre = original.Trim().ToLowerInvariant();
        if (!EsNombreExtensionValido(nombre))
            throw new RuntimeError(null!,
                $"duckldb.cargarExtension(): nombre de extensión inválido '{original}'. " +
                "Usa solo letras minúsculas, dígitos y '_' (p. ej. 'parquet').");

        return ConBloqueo(entry, () =>
        {
            bool disponible = EstadoExtension(entry, nombre, out bool existe, out bool instalada, out bool cargada);
            if (disponible && existe && cargada) return new LatinoBoolean(true);

            // Con el acceso externo restringido duckdb_extensions() no está disponible: si la extensión
            // está incorporada en el binario, LOAD por nombre funciona sin tocar el sistema de archivos.
            if (!disponible && IntentarCargarExtensionInterna(entry, nombre))
                return new LatinoBoolean(true);

            string? local = BuscarBinarioExtensionLocal(nombre);
            if (local is not null)
            {
                EjecutarComandoExtension(entry, $"LOAD '{EscaparLiteralSql(local)}'");
                return new LatinoBoolean(true);
            }

            if (disponible && existe && instalada)
            {
                // Incorporada en el binario o instalada previamente: DuckDB resuelve su ruta con LOAD.
                EjecutarComandoExtension(entry, $"LOAD \"{nombre}\"");
                return new LatinoBoolean(true);
            }

            if (entry.CarpetasPermitidas is not null)
                throw new RuntimeError(null!,
                    $"duckldb.cargarExtension(): no se encontró la extensión local '{nombre}' en 'lib/duckdb_extensiones/' " +
                    "ni junto a duckldb.dll, y no se puede descargar porque 'carpetasPermitidas' restringe el acceso externo.");
            if (!entry.PermitirDescargas)
                throw new RuntimeError(null!,
                    $"duckldb.cargarExtension(): no se encontró la extensión local '{nombre}' en 'lib/duckdb_extensiones/' " +
                    "ni junto a duckldb.dll, y las descargas están desactivadas (permitirDescargas: falso).");

            EjecutarComandoExtension(entry, $"INSTALL \"{nombre}\"");
            EjecutarComandoExtension(entry, $"LOAD \"{nombre}\"");
            return new LatinoBoolean(true);
        });
    }

    private static bool EsNombreExtensionValido(string nombre)
    {
        if (nombre.Length == 0 || nombre.Length > 64) return false;
        foreach (char c in nombre)
        {
            if (c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_') continue;
            return false;
        }
        return true;
    }

    #endregion
}
