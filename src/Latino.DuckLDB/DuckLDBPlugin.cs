using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using DuckDB.NET.Data;
using Latino.Core.Runtime;
using Latino.Core.Types;

namespace Latino.DuckLDB;

/// <summary>
/// API pública del plugin duckldb.dll (SPEC §3, Hito 1: 29 funciones camelCase).
/// Envuelve DuckDB 2.0.1 vía DuckDB.NET.Data 2.0.1 con resolución aislada de dependencias
/// administradas y nativas, serialización por conexión y validación estricta de opciones.
/// </summary>
public static partial class DuckLDBPlugin
{
    internal const string VersionPlugin = "1.0.0";
    private const int MaxFilasDefecto = 100000;
    private const string MensajeSoloLectura = "La base de datos está abierta en modo solo lectura.";

    private static readonly string[] ClavesConexion =
    {
        "soloLectura", "permitirDescargas", "carpetasPermitidas", "limiteMemoriaMb",
        "hilos", "carpetaTemporal", "zonaHoraria", "compatibilidad"
    };

    private static readonly ConcurrentDictionary<string, DbEntry> _conexiones = new(StringComparer.Ordinal);

    private static readonly ConcurrentDictionary<string, string> _rutasActivas =
        new(OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);

    private static long _secuenciaId;

    #region Modelo interno

    internal sealed class DbEntry
    {
        public required string Id { get; init; }
        public required DuckDBConnection Conexion { get; init; }
        public required string RutaNormalizada { get; init; }
        public required bool EsMemoria { get; init; }
        public required bool SoloLectura { get; init; }
        public required bool PermitirDescargas { get; init; }
        public required List<string>? CarpetasPermitidas { get; init; }
        public required string ZonaHoraria { get; init; }
        public required string? Compatibilidad { get; init; }
        public required double? LimiteMemoriaMb { get; init; }
        public required int? Hilos { get; init; }
        public required string? CarpetaTemporal { get; init; }
        public object SyncRoot { get; } = new();
        public bool Cerrada { get; set; }
        public int TransaccionActiva { get; set; }
    }

    #endregion

    #region Helpers de validación

    private static bool EsNulo(LatinoObject? valor) => valor is null || ReferenceEquals(valor, LatinoNull.Instance);

    private static void ValidarAridad(string fn, List<LatinoObject> args, int min, int max)
    {
        if (args.Count < min || args.Count > max)
            throw new RuntimeError(null!,
                $"duckldb.{fn}() acepta {(min == max ? $"exactamente {min}" : $"entre {min} y {max}")} " +
                $"argumento{(max == 1 ? "" : "s")} (se recibieron {args.Count}).");
    }

    private static RuntimeError ErrorTipo(string fn, string parametro, string esperado, LatinoObject? recibido) =>
        new(null!, $"duckldb.{fn}(): '{parametro}' debe ser {esperado} (se recibió {(recibido is null ? "nulo" : recibido.TypeName)}).");

    private static string ExigirCadena(string fn, string parametro, LatinoObject? valor, bool permitirNulo = false)
    {
        if (EsNulo(valor))
        {
            if (permitirNulo) return "";
            throw ErrorTipo(fn, parametro, "cadena", valor);
        }
        if (valor is not LatinoString s)
            throw ErrorTipo(fn, parametro, "cadena", valor);
        return s.Value;
    }

    private static string ExigirTextoNoVacio(string fn, string parametro, LatinoObject? valor)
    {
        string texto = ExigirCadena(fn, parametro, valor);
        if (string.IsNullOrWhiteSpace(texto))
            throw new RuntimeError(null!, $"duckldb.{fn}(): '{parametro}' no puede estar vacío.");
        return texto;
    }

    private static bool ExigirLogico(string fn, string parametro, LatinoObject? valor)
    {
        if (valor is not LatinoBoolean b)
            throw ErrorTipo(fn, parametro, "logico", valor);
        return b.Value;
    }

    private static double ExigirNumero(string fn, string parametro, LatinoObject? valor)
    {
        if (valor is not LatinoNumber n)
            throw ErrorTipo(fn, parametro, "decimal", valor);
        return n.Value;
    }

    private static int ExigirEntero(string fn, string parametro, LatinoObject? valor, int minimo = int.MinValue)
    {
        double n = ExigirNumero(fn, parametro, valor);
        if (double.IsNaN(n) || double.IsInfinity(n) || Math.Truncate(n) != n || n < int.MinValue || n > int.MaxValue)
            throw new RuntimeError(null!, $"duckldb.{fn}(): '{parametro}' debe ser un entero (se recibió {n.ToString("R", CultureInfo.InvariantCulture)}).");
        int entero = (int)n;
        if (entero < minimo)
            throw new RuntimeError(null!, $"duckldb.{fn}(): '{parametro}' debe ser mayor o igual que {minimo} (se recibió {entero}).");
        return entero;
    }

    private static LatinoDictionary ExigirDiccionario(string fn, string parametro, LatinoObject? valor)
    {
        if (valor is not LatinoDictionary d)
            throw ErrorTipo(fn, parametro, "diccionario", valor);
        return d;
    }

    private static LatinoList ExigirLista(string fn, string parametro, LatinoObject? valor)
    {
        if (valor is not LatinoList l)
            throw ErrorTipo(fn, parametro, "lista", valor);
        return l;
    }

    private static string ClaveDe(LatinoObject clave, string fn, string parametro)
    {
        if (clave is not LatinoString s)
            throw new RuntimeError(null!, $"duckldb.{fn}(): las claves de '{parametro}' deben ser cadenas (se recibió '{clave.TypeName}').");
        return s.Value;
    }

    /// <summary>Normaliza un nombre de clave: sin acentos, en minúsculas y solo alfanumérico.</summary>
    private static string NormalizarClave(string clave)
    {
        var sb = new StringBuilder(clave.Length);
        foreach (char c in clave.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                continue;
            if (char.IsLetterOrDigit(c))
                sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    /// <summary>Lee un diccionario de opciones validando que todas las claves pertenezcan a la lista blanca.</summary>
    private static Dictionary<string, LatinoObject> LeerOpciones(string fn, LatinoObject? valor, string[] clavesValidas)
    {
        var resultado = new Dictionary<string, LatinoObject>(StringComparer.Ordinal);
        if (EsNulo(valor)) return resultado;
        var dic = ExigirDiccionario(fn, "opciones", valor);
        foreach (var par in dic.Pairs)
        {
            string original = ClaveDe(par.Key, fn, "opciones");
            string normalizada = NormalizarClave(original);
            string? canonica = null;
            foreach (string candidata in clavesValidas)
            {
                if (NormalizarClave(candidata) == normalizada)
                {
                    canonica = candidata;
                    break;
                }
            }
            if (canonica is null)
                throw new RuntimeError(null!,
                    $"duckldb.{fn}(): opción desconocida '{original}'. Opciones válidas: {string.Join(", ", clavesValidas)}.");
            if (resultado.ContainsKey(canonica))
                throw new RuntimeError(null!, $"duckldb.{fn}(): la opción '{canonica}' está repetida.");
            resultado[canonica] = par.Value;
        }
        return resultado;
    }

    private static bool OpcionLogico(string fn, Dictionary<string, LatinoObject> opciones, string clave, bool defecto)
    {
        if (!opciones.TryGetValue(clave, out var valor)) return defecto;
        if (EsNulo(valor)) return defecto;
        return ExigirLogico(fn, clave, valor);
    }

    private static int OpcionEntero(string fn, Dictionary<string, LatinoObject> opciones, string clave, int defecto, int minimo = 0)
    {
        if (!opciones.TryGetValue(clave, out var valor) || EsNulo(valor)) return defecto;
        return ExigirEntero(fn, clave, valor, minimo);
    }

    private static string? OpcionTexto(string fn, Dictionary<string, LatinoObject> opciones, string clave, string? defecto = null, bool noVacio = true)
    {
        if (!opciones.TryGetValue(clave, out var valor) || EsNulo(valor)) return defecto;
        return noVacio ? ExigirTextoNoVacio(fn, clave, valor) : ExigirCadena(fn, clave, valor);
    }

    private static List<string>? OpcionListaTextos(string fn, Dictionary<string, LatinoObject> opciones, string clave)
    {
        if (!opciones.TryGetValue(clave, out var valor) || EsNulo(valor)) return null;
        return LeerListaTextos(fn, clave, valor);
    }

    private static List<string> LeerListaTextos(string fn, string parametro, LatinoObject? valor)
    {
        var lista = ExigirLista(fn, parametro, valor);
        if (lista.Elements.Count == 0)
            throw new RuntimeError(null!, $"duckldb.{fn}(): '{parametro}' debe contener al menos un elemento.");
        var textos = new List<string>(lista.Elements.Count);
        foreach (var elemento in lista.Elements)
        {
            string texto = ExigirTextoNoVacio(fn, parametro, elemento);
            textos.Add(texto);
        }
        return textos;
    }

    #endregion

    #region Helpers de conexión, errores y bloqueo

    private static string EscaparLiteralSql(string texto) => texto.Replace("'", "''");

    private static string VersionMotor
    {
        get
        {
            string version = NativeDuckDb.VersionNativa();
            if (string.IsNullOrEmpty(version)) return "2.0.1";
            return version.TrimStart('v', 'V');
        }
    }

    private static DbEntry ObtenerEntrada(string id)
    {
        if (!_conexiones.TryGetValue(id, out var entry) || entry.Cerrada)
            throw new RuntimeError(null!, $"Conexión inválida o ya cerrada: '{id}'.");
        if (string.Equals(_udfConexionId, id, StringComparison.Ordinal))
            throw ErrorReentranciaUdf(id);
        return entry;
    }

    private static void ExigirEscritura(DbEntry entry)
    {
        if (entry.SoloLectura)
            throw new RuntimeError(null!, MensajeSoloLectura);
    }

    private static RuntimeError TraducirError(Exception ex, string? contexto = null, int tiempoLimiteMs = 0, bool interrumpido = false)
    {
        if (ex is RuntimeError re) return re;
        if (ex is DuckDBException && ex.InnerException is ErrorFuncionRegistrada errorFuncion)
            return new RuntimeError(null!, errorFuncion.Message);
        string detalle = (ex.Message ?? "").Trim();
        if (interrumpido || tiempoLimiteMs > 0 && (detalle.Contains("INTERRUPT", StringComparison.OrdinalIgnoreCase)
            || detalle.Contains("Interrupted", StringComparison.OrdinalIgnoreCase)
            || detalle.Contains("interrupted", StringComparison.Ordinal)))
        {
            return new RuntimeError(null!,
                $"La operación excedió el tiempo límite de {tiempoLimiteMs} ms y fue interrumpida; la conexión sigue disponible. Detalle: {detalle}");
        }
        if (detalle.Contains("read-only", StringComparison.OrdinalIgnoreCase)
            || detalle.Contains("read only", StringComparison.OrdinalIgnoreCase)
            || detalle.Contains("READ_ONLY", StringComparison.Ordinal))
            return new RuntimeError(null!, $"{MensajeSoloLectura} Detalle: {detalle}");
        if (detalle.Contains("open result", StringComparison.OrdinalIgnoreCase))
            return new RuntimeError(null!,
                "La conexión tiene un resultado en flujo abierto (p. ej. dentro del callback de duckldb.recorrer()); " +
                $"no se puede ejecutar otra sentencia en la misma conexión hasta terminar de leerlo. Detalle: {detalle}");
        string prefijo = string.IsNullOrEmpty(contexto) ? "Error de DuckDB" : contexto!;
        return new RuntimeError(null!, $"{prefijo}. Detalle: {detalle}");
    }

    /// <summary>Ejecuta una operación serializada sobre la conexión traduciendo todo fallo a RuntimeError.</summary>
    private static LatinoObject ConBloqueo(DbEntry entry, Func<LatinoObject> accion)
    {
        lock (entry.SyncRoot)
        {
            if (entry.Cerrada)
                throw new RuntimeError(null!, $"Conexión inválida o ya cerrada: '{entry.Id}'.");
            try
            {
                return accion();
            }
            catch (RuntimeError)
            {
                throw;
            }
            catch (DuckDBException ex)
            {
                throw TraducirError(ex);
            }
            catch (IOException ex)
            {
                throw new RuntimeError(null!, $"Error de entrada/salida: {ex.Message}");
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new RuntimeError(null!, $"Sin permisos para acceder al archivo: {ex.Message}");
            }
            catch (ObjectDisposedException ex)
            {
                throw new RuntimeError(null!, $"La conexión ya fue cerrada: {ex.Message}");
            }
            catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidOperationException
                or InvalidCastException or OverflowException or NotSupportedException)
            {
                throw new RuntimeError(null!, $"Operación no válida: {ex.Message}");
            }
        }
    }

    /// <summary>Ejecuta una acción con interrupción automática de DuckDB al agotarse el tiempo límite.</summary>
    private static T ConTiempoLimite<T>(DbEntry entry, int tiempoLimiteMs, Func<T> accion)
    {
        if (tiempoLimiteMs <= 0) return accion();

        int terminado = 0;
        int disparado = 0;
        var temporizador = new Timer(_ =>
        {
            if (Volatile.Read(ref terminado) != 0) return;
            Interlocked.Exchange(ref disparado, 1);
            try { entry.Conexion.NativeConnection.Interrupt(); }
            catch { /* la conexión pudo cerrarse durante la interrupción */ }
        }, null, tiempoLimiteMs, Timeout.Infinite);

        try
        {
            return accion();
        }
        catch (Exception ex) when (Volatile.Read(ref disparado) != 0)
        {
            throw TraducirError(ex, null, tiempoLimiteMs, interrumpido: true);
        }
        finally
        {
            Volatile.Write(ref terminado, 1);
            temporizador.Dispose();
        }
    }

    private static void EjecutarSetInterno(DuckDBConnection conexion, string sql, string fn)
    {
        try
        {
            using var cmd = conexion.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }
        catch (DuckDBException ex)
        {
            throw TraducirError(ex, $"duckldb.{fn}(): no se pudo configurar la conexión");
        }
    }

    private static string FormatearMemoria(double mb) =>
        mb.ToString("0.###", CultureInfo.InvariantCulture) + "MB";

    private static DbEntry AbrirConexion(
        string? ruta,
        bool soloLectura,
        bool permitirDescargas,
        List<string>? carpetasPermitidas,
        double? limiteMemoriaMb,
        int? hilos,
        string? carpetaTemporal,
        string zonaHoraria,
        string? compatibilidad,
        string fn,
        bool registrar = true)
    {
        bool esMemoria = ruta is null || string.Equals(ruta, ":memory:", StringComparison.Ordinal);
        string rutaNormalizada = ":memory:";

        if (!esMemoria)
        {
            try
            {
                rutaNormalizada = Path.GetFullPath(ruta!);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                throw new RuntimeError(null!, $"duckldb.{fn}(): ruta inválida '{ruta}': {ex.Message}");
            }

            if (soloLectura)
            {
                if (!File.Exists(rutaNormalizada))
                    throw new RuntimeError(null!, $"El archivo '{ruta}' no existe; no se puede abrir en modo solo lectura.");
            }
            else
            {
                string? directorio = Path.GetDirectoryName(rutaNormalizada);
                if (!string.IsNullOrEmpty(directorio) && !Directory.Exists(directorio))
                {
                    try
                    {
                        Directory.CreateDirectory(directorio);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        throw new RuntimeError(null!, $"No se pudo crear la carpeta '{directorio}': {ex.Message}");
                    }
                }
            }
        }

        string id = "db-" + Interlocked.Increment(ref _secuenciaId).ToString(CultureInfo.InvariantCulture);
        bool reservada = false;

        if (!esMemoria)
        {
            if (!_rutasActivas.TryAdd(rutaNormalizada, id))
            {
                string existente = _rutasActivas.TryGetValue(rutaNormalizada, out var idExistente) ? idExistente : "?";
                throw new RuntimeError(null!,
                    $"El archivo '{Path.GetFileName(rutaNormalizada)}' ya tiene una conexión abierta (ID: {existente}). " +
                    "Ciérrala antes de volver a abrirlo.");
            }
            reservada = true;
        }

        DuckDBConnection? conexion = null;
        try
        {
            var csb = new DuckDBConnectionStringBuilder
            {
                DataSource = esMemoria ? ":memory:" : rutaNormalizada,
                AccessMode = soloLectura ? DuckDBAccessMode.ReadOnly : DuckDBAccessMode.ReadWrite,
                AutoinstallKnownExtensions = permitirDescargas,
                AutoloadKnownExtensions = permitirDescargas
            };
            if (!permitirDescargas)
            {
                csb.AllowCommunityExtensions = false;
                csb.AllowUnsignedExtensions = false;
            }
            if (limiteMemoriaMb.HasValue) csb.MemoryLimit = FormatearMemoria(limiteMemoriaMb.Value);
            if (hilos.HasValue) csb.Threads = hilos.Value;
            if (carpetaTemporal is not null) csb.TempDirectory = carpetaTemporal;
            if (compatibilidad is not null) csb.StorageCompatibilityVersion = compatibilidad;

            conexion = new DuckDBConnection(csb.ConnectionString);
            conexion.Open();
            // EXPLAIN devuelve solo el plan físico por defecto en DuckDB 2.x; 'ALL' expone también el lógico.
            EjecutarSetInterno(conexion, "SET explain_output = 'ALL'", fn);

            if (carpetasPermitidas is not null)
            {
                string lista = string.Join(", ", carpetasPermitidas.Select(p => "'" + EscaparLiteralSql(p.Replace('\\', '/')) + "'"));
                EjecutarSetInterno(conexion, $"SET allowed_directories = [{lista}]", fn);
                EjecutarSetInterno(conexion, "SET enable_external_access = false", fn);
            }
            EjecutarSetInterno(conexion, $"SET TimeZone = '{EscaparLiteralSql(zonaHoraria)}'", fn);
            if (carpetasPermitidas is not null)
                EjecutarSetInterno(conexion, "SET lock_configuration = true", fn);

            var entry = new DbEntry
            {
                Id = id,
                Conexion = conexion,
                RutaNormalizada = rutaNormalizada,
                EsMemoria = esMemoria,
                SoloLectura = soloLectura,
                PermitirDescargas = permitirDescargas,
                CarpetasPermitidas = carpetasPermitidas,
                ZonaHoraria = zonaHoraria,
                Compatibilidad = compatibilidad,
                LimiteMemoriaMb = limiteMemoriaMb,
                Hilos = hilos,
                CarpetaTemporal = carpetaTemporal
            };
            if (registrar) _conexiones[id] = entry;
            return entry;
        }
        catch (RuntimeError)
        {
            conexion?.Dispose();
            if (reservada) _rutasActivas.TryRemove(rutaNormalizada, out _);
            throw;
        }
        catch (Exception ex)
        {
            conexion?.Dispose();
            if (reservada) _rutasActivas.TryRemove(rutaNormalizada, out _);
            throw TraducirError(ex, $"duckldb.{fn}(): no se pudo abrir la conexión");
        }
    }

    private static List<string>? NormalizarCarpetasPermitidas(string fn, List<string>? carpetas)
    {
        if (carpetas is null) return null;
        var normalizadas = new List<string>(carpetas.Count);
        foreach (string carpeta in carpetas)
        {
            string completa;
            try
            {
                completa = Path.GetFullPath(carpeta).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                throw new RuntimeError(null!, $"duckldb.{fn}(): carpeta inválida '{carpeta}': {ex.Message}");
            }
            if (completa.Length == 0) completa = Path.GetPathRoot(carpeta) ?? carpeta;
            if (!Directory.Exists(completa))
                throw new RuntimeError(null!, $"duckldb.{fn}(): la carpeta permitida '{carpeta}' no existe.");
            if (!normalizadas.Contains(completa, OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase))
                normalizadas.Add(completa);
        }
        return normalizadas;
    }

    #endregion

    #region 1. Conexión y Mantenimiento (6)

    [LatinoExtension("duckldb.conectar",
        Args = "[ruta], [opciones]",
        Help = "Abre o crea una base de datos DuckDB en la ruta indicada (por defecto ':memory:'). " +
               "Opciones: soloLectura (falso), permitirDescargas (falso), carpetasPermitidas (nulo), " +
               "limiteMemoriaMb (motor), hilos (motor), carpetaTemporal (sistema), zonaHoraria ('UTC'), compatibilidad (nulo).",
        Returns = "cadena")]
    public static LatinoObject Conectar(List<LatinoObject> args)
    {
        ValidarAridad("conectar", args, 0, 2);

        string? ruta = ":memory:";
        if (args.Count >= 1 && !EsNulo(args[0]))
        {
            ruta = ExigirCadena("conectar", "ruta", args[0]);
            if (string.IsNullOrWhiteSpace(ruta))
                throw new RuntimeError(null!, "duckldb.conectar(): 'ruta' no puede estar vacía.");
        }

        var opciones = args.Count >= 2 ? LeerOpciones("conectar", args[1], ClavesConexion) : new Dictionary<string, LatinoObject>();

        bool soloLectura = OpcionLogico("conectar", opciones, "soloLectura", false);
        bool permitirDescargas = OpcionLogico("conectar", opciones, "permitirDescargas", false);

        List<string>? carpetasPermitidas = null;
        if (opciones.TryGetValue("carpetasPermitidas", out var valorCarpetas) && !EsNulo(valorCarpetas))
        {
            List<string> crudas = valorCarpetas is LatinoString cs
                ? new List<string> { ExigirTextoNoVacio("conectar", "carpetasPermitidas", cs) }
                : LeerListaTextos("conectar", "carpetasPermitidas", valorCarpetas);
            carpetasPermitidas = NormalizarCarpetasPermitidas("conectar", crudas);
        }

        double? limiteMemoriaMb = null;
        if (opciones.TryGetValue("limiteMemoriaMb", out var valorMemoria) && !EsNulo(valorMemoria))
        {
            double mb = ExigirNumero("conectar", "limiteMemoriaMb", valorMemoria);
            if (double.IsNaN(mb) || double.IsInfinity(mb) || mb <= 0)
                throw new RuntimeError(null!, "duckldb.conectar(): 'limiteMemoriaMb' debe ser un número mayor que 0.");
            limiteMemoriaMb = mb;
        }

        int? hilos = null;
        if (opciones.TryGetValue("hilos", out var valorHilos) && !EsNulo(valorHilos))
            hilos = ExigirEntero("conectar", "hilos", valorHilos, 1);

        string? carpetaTemporal = null;
        if (opciones.TryGetValue("carpetaTemporal", out var valorTemp) && !EsNulo(valorTemp))
        {
            string texto = ExigirTextoNoVacio("conectar", "carpetaTemporal", valorTemp);
            try
            {
                carpetaTemporal = Path.GetFullPath(texto);
                Directory.CreateDirectory(carpetaTemporal);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                throw new RuntimeError(null!, $"duckldb.conectar(): 'carpetaTemporal' inválida '{texto}': {ex.Message}");
            }
        }

        string zonaHoraria = OpcionTexto("conectar", opciones, "zonaHoraria", "UTC") ?? "UTC";
        string? compatibilidad = OpcionTexto("conectar", opciones, "compatibilidad", null);

        var entry = AbrirConexion(ruta, soloLectura, permitirDescargas, carpetasPermitidas, limiteMemoriaMb,
            hilos, carpetaTemporal, zonaHoraria, compatibilidad, "conectar");
        return new LatinoString(entry.Id);
    }

    [LatinoExtension("duckldb.cerrar",
        Args = "db",
        Help = "Cierra la conexión indicada y libera el archivo de inmediato. Devuelve falso si la conexión no existía o ya estaba cerrada.",
        Returns = "logico")]
    public static LatinoObject Cerrar(List<LatinoObject> args)
    {
        ValidarAridad("cerrar", args, 1, 1);
        string id = ExigirCadena("cerrar", "db", args[0]);
        if (string.Equals(_udfConexionId, id, StringComparison.Ordinal))
            throw ErrorReentranciaUdf(id);

        if (!_conexiones.TryRemove(id, out var entry))
            return new LatinoBoolean(false);

        try
        {
            lock (entry.SyncRoot)
            {
                if (entry.Cerrada) return new LatinoBoolean(false);
                entry.Cerrada = true;
                try
                {
                    entry.Conexion.Close();
                }
                finally
                {
                    entry.Conexion.Dispose();
                }
            }
            return new LatinoBoolean(true);
        }
        catch (DuckDBException ex)
        {
            throw TraducirError(ex, "duckldb.cerrar(): no se pudo cerrar la conexión");
        }
        finally
        {
            if (!entry.EsMemoria)
                _rutasActivas.TryRemove(entry.RutaNormalizada, out _);
        }
    }

    [LatinoExtension("duckldb.info",
        Args = "db",
        Help = "Devuelve los metadatos de la conexión: ruta, esMemoria, soloLectura, permitirDescargas, carpetasPermitidas, " +
               "zonaHoraria, compatibilidad, limiteMemoriaMb, hilos, carpetaTemporal, versionMotor, tamanoBytes y enTransaccion.",
        Returns = "diccionario")]
    public static LatinoObject Info(List<LatinoObject> args)
    {
        ValidarAridad("info", args, 1, 1);
        var entry = ObtenerEntrada(ExigirCadena("info", "db", args[0]));

        return ConBloqueo(entry, () =>
        {
            long tamano = 0;
            if (!entry.EsMemoria)
            {
                try
                {
                    var fi = new FileInfo(entry.RutaNormalizada);
                    tamano = fi.Exists ? fi.Length : 0;
                }
                catch (IOException)
                {
                    tamano = 0;
                }
            }

            LatinoObject carpetas = LatinoNull.Instance;
            if (entry.CarpetasPermitidas is not null)
                carpetas = new LatinoList(entry.CarpetasPermitidas.Select(c => (LatinoObject)new LatinoString(c)).ToList());

            return Conversor.DiccionarioDe(
                ("ruta", new LatinoString(entry.RutaNormalizada)),
                ("esMemoria", new LatinoBoolean(entry.EsMemoria)),
                ("soloLectura", new LatinoBoolean(entry.SoloLectura)),
                ("permitirDescargas", new LatinoBoolean(entry.PermitirDescargas)),
                ("carpetasPermitidas", carpetas),
                ("zonaHoraria", new LatinoString(entry.ZonaHoraria)),
                ("compatibilidad", entry.Compatibilidad is null ? LatinoNull.Instance : new LatinoString(entry.Compatibilidad)),
                ("limiteMemoriaMb", entry.LimiteMemoriaMb.HasValue ? new LatinoNumber(entry.LimiteMemoriaMb.Value) : LatinoNull.Instance),
                ("hilos", entry.Hilos.HasValue ? new LatinoNumber(entry.Hilos.Value) : LatinoNull.Instance),
                ("carpetaTemporal", entry.CarpetaTemporal is null ? LatinoNull.Instance : new LatinoString(entry.CarpetaTemporal)),
                ("versionMotor", new LatinoString(VersionMotor)),
                ("tamanoBytes", new LatinoNumber(tamano)),
                ("enTransaccion", new LatinoBoolean(entry.TransaccionActiva > 0)));
        });
    }

    [LatinoExtension("duckldb.version",
        Args = "",
        Help = "Devuelve la versión de la biblioteca nativa de DuckDB enlazada (p. ej. '2.0.1').",
        Returns = "cadena")]
    public static LatinoObject Version(List<LatinoObject> args)
    {
        ValidarAridad("version", args, 0, 0);
        string version;
        try
        {
            version = VersionMotor;
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            throw new RuntimeError(null!, $"No se pudo cargar la biblioteca nativa duckdb: {ex.Message}");
        }
        if (string.IsNullOrEmpty(version))
            throw new RuntimeError(null!, "La biblioteca nativa duckdb no reportó su versión.");
        return new LatinoString(version);
    }

    [LatinoExtension("duckldb.checkpoint",
        Args = "db",
        Help = "Fuerza el checkpoint del WAL al archivo principal de la base de datos. Falla dentro de una transacción activa.",
        Returns = "logico")]
    public static LatinoObject Checkpoint(List<LatinoObject> args)
    {
        ValidarAridad("checkpoint", args, 1, 1);
        var entry = ObtenerEntrada(ExigirCadena("checkpoint", "db", args[0]));

        return ConBloqueo(entry, () =>
        {
            if (entry.TransaccionActiva > 0)
                throw new RuntimeError(null!, "No se puede ejecutar 'checkpoint' dentro de una transacción activa.");
            using var cmd = entry.Conexion.CreateCommand();
            cmd.CommandText = "CHECKPOINT";
            cmd.ExecuteNonQuery();
            return new LatinoBoolean(true);
        });
    }

    [LatinoExtension("duckldb.creditos",
        Args = "",
        Help = "Devuelve la atribución y datos de versión del plugin, del motor DuckDB y de sus componentes.",
        Returns = "diccionario")]
    public static LatinoObject Creditos(List<LatinoObject> args)
    {
        ValidarAridad("creditos", args, 0, 0);
        var componentes = new List<LatinoObject>
        {
            new LatinoString("DuckDB 2.0.1 (MIT)"),
            new LatinoString("DuckDB.NET.Data 2.0.1 (MIT)"),
            new LatinoString("DuckDB.NET.Bindings 2.0.1 (MIT)"),
            new LatinoString("Apache.Arrow 23.0.0 (Apache-2.0)"),
            new LatinoString("Apache.Arrow.Scalars 23.0.0 (Apache-2.0)")
        };
        return Conversor.DiccionarioDe(
            ("plugin", new LatinoString("duckldb")),
            ("version", new LatinoString(VersionPlugin)),
            ("motor", new LatinoString("DuckDB")),
            ("versionMotor", new LatinoString(VersionMotor)),
            ("licencia", new LatinoString("MIT")),
            ("autorMotor", new LatinoString("DuckDB Foundation / CWI")),
            ("binding", new LatinoString("DuckDB.NET.Data 2.0.1")),
            ("licenciaBinding", new LatinoString("MIT")),
            ("componentes", new LatinoList(componentes)),
            ("notaNativa", new LatinoString("En Windows requiere Microsoft Visual C++ Redistributable; la biblioteca nativa duckdb.dll se resuelve desde la carpeta del plugin.")));
    }

    #endregion
}
