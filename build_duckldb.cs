// Empaquetador multiplataforma de Latino.Plugin.DuckLDB (File-Based App .NET 10).
//
// Uso:
//   dotnet run build_duckldb.cs [--core-path <ruta>] [--native-path <ruta>] [--rid win-x64|linux-x64]
//
// Variables de entorno equivalentes: LATINO_CORE_PATH y DUCKDB_NATIVE_PATH.
// Salida: dist/stage/ (contenido del paquete), dist/final/duckldb-v1.0.0-<rid>.zip (determinista)
// y dist/final/SHA256SUMS.txt (UTF-8 sin BOM, LF estricto).
//
// El proceso es fail-fast: ante el primer error se detiene con código de salida distinto de cero.

using System.Diagnostics;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

try
{
    Console.OutputEncoding = new UTF8Encoding(false);
    return Empaquetador.Ejecutar(args);
}
catch (EmpaquetadorError ex)
{
    Console.Error.WriteLine("ERROR: " + ex.Message);
    return 1;
}
catch (Exception ex)
{
    Console.Error.WriteLine("ERROR inesperado: " + ex);
    return 1;
}

internal sealed class EmpaquetadorError : Exception
{
    public EmpaquetadorError(string mensaje) : base(mensaje) { }
}

internal sealed class Opciones
{
    public string? CorePath;
    public string? NativePath;
    public string? Rid;
    public bool Ayuda;
}

internal sealed class Entrada
{
    public Entrada(string nombre, string rutaStage, int modo)
    {
        Nombre = nombre;
        RutaStage = rutaStage;
        Modo = modo;
    }

    public string Nombre { get; }
    public string RutaStage { get; }
    public int Modo { get; }
}

internal sealed class EntradaCentral
{
    public string Nombre = "";
    public ushort VersionCreador;
    public ushort Flags;
    public ushort Metodo;
    public ushort HoraDos;
    public ushort FechaDos;
    public uint Crc;
    public uint TamanoComprimido;
    public uint TamanoSinComprimir;
    public uint ExternalAttrs;
}

internal static class Empaquetador
{
    private const string Version = "1.0.0";
    private const string Solucion = "Latino.DuckLDB.slnx";

    // Timestamp fijo del ZIP: 2026-01-01T00:00:00Z en formato DOS (hora 00:00:00, fecha 1980+46 / 01 / 01).
    private const ushort HoraDosFija = 0;
    private const ushort FechaDosFija = ((2026 - 1980) << 9) | (1 << 5) | 1;

    // Modos Unix (archivo regular + permisos) que se guardan en los atributos externos del ZIP.
    private const int ModoArchivo = 0x81A4;     // 0o100644
    private const int ModoEjecutable = 0x81ED;  // 0o100755

    private static readonly string[] NombresAdministradosObligatorios =
    {
        "duckldb.dll",
        "DuckDB.NET.Data.dll",
        "DuckDB.NET.Bindings.dll",
        "Apache.Arrow.dll",
        "Apache.Arrow.Scalars.dll",
    };

    private static readonly string[] Documentos = { "LICENSE", "THIRD-PARTY-NOTICES.txt", "README.md" };

    private static readonly uint[] TablaCrc = CrearTablaCrc();

    public static int Ejecutar(string[] args)
    {
        Opciones opciones = LeerArgumentos(args);
        if (opciones.Ayuda)
        {
            ImprimirAyuda();
            return 0;
        }

        string repo = BuscarRaizRepositorio();
        string host = RidActual();
        string rid = opciones.Rid ?? host;
        if (rid != "win-x64" && rid != "linux-x64")
            throw new EmpaquetadorError($"RID no soportado '{rid}'. Valores admitidos: win-x64, linux-x64.");
        string nombreNativoEsperado = rid == "win-x64" ? "duckdb.dll" : "libduckdb.so";

        string corePath = ResolverCore(repo, opciones.CorePath);
        string nativePath = ResolverNativa(repo, rid, nombreNativoEsperado, opciones.NativePath);

        Console.WriteLine($"[build_duckldb] version     : {Version}");
        Console.WriteLine($"[build_duckldb] repositorio : {repo}");
        Console.WriteLine($"[build_duckldb] rid         : {rid} (host: {host})");
        Console.WriteLine($"[build_duckldb] Latino.Core : {corePath}");
        Console.WriteLine($"[build_duckldb] nativa      : {nativePath}");

        string dist = Path.Combine(repo, "dist");
        string stage = Path.Combine(dist, "stage");
        string final = Path.Combine(dist, "final");
        RecrearDirectorio(stage);
        RecrearDirectorio(final);

        // 1. Compilación Release de la solución completa.
        string dirNativa = Path.GetDirectoryName(nativePath)!;
        string nombreNativo = Path.GetFileName(nativePath);
        var propiedades = new List<string>
        {
            $"-p:LatinoCorePath={corePath}",
            $"-p:DuckDbNativeDir={dirNativa}",
            $"-p:DuckDbNativeName={nombreNativo}",
        };

        Console.WriteLine("[build_duckldb] 1/7 dotnet build -c Release ...");
        var argsBuild = new List<string> { "build", Solucion, "-c", "Release", "--nologo" };
        argsBuild.AddRange(propiedades);
        int rc = Correr("dotnet", argsBuild, repo);
        if (rc != 0)
            throw new EmpaquetadorError($"'dotnet build' falló con código {rc}. Se detiene el empaquetado.");

        // 2. Pruebas xUnit (solo si el RID coincide con la plataforma anfitriona).
        if (string.Equals(rid, host, StringComparison.Ordinal))
        {
            Console.WriteLine("[build_duckldb] 2/7 dotnet test -c Release --no-build ...");
            rc = Correr("dotnet", new[] { "test", Solucion, "-c", "Release", "--no-build", "--nologo" }, repo);
            if (rc != 0)
                throw new EmpaquetadorError($"'dotnet test' falló con código {rc}. Se detiene el empaquetado.");
        }
        else
        {
            Console.WriteLine($"[build_duckldb] 2/7 pruebas omitidas: rid '{rid}' distinto del host '{host}'.");
        }

        // 3. Verificación de la salida del plugin.
        Console.WriteLine("[build_duckldb] 3/7 verificando la salida del plugin ...");
        string salidaPlugin = Path.Combine(repo, "src", "Latino.DuckLDB", "bin", "Release", "net10.0");
        if (!Directory.Exists(salidaPlugin))
            throw new EmpaquetadorError($"No existe la carpeta de salida del plugin: {salidaPlugin}");

        string[] archivosSalida = Directory.GetFiles(salidaPlugin);
        string[] nombresSalida = archivosSalida.Select(f => Path.GetFileName(f)).ToArray();

        string? duckldb = nombresSalida.FirstOrDefault(n => string.Equals(n, "duckldb.dll", StringComparison.OrdinalIgnoreCase));
        if (duckldb is null)
            throw new EmpaquetadorError("La salida del plugin no contiene 'duckldb.dll'.");
        if (!string.Equals(duckldb, "duckldb.dll", StringComparison.Ordinal))
            throw new EmpaquetadorError($"La salida del plugin contiene '{duckldb}' en lugar de 'duckldb.dll' (el nombre debe estar en minúsculas).");

        if (nombresSalida.Any(n => string.Equals(n, "Latino.Core.dll", StringComparison.OrdinalIgnoreCase)))
            throw new EmpaquetadorError("La salida del plugin contiene 'Latino.Core.dll'; no debe distribuirse.");

        string? deps = nombresSalida.FirstOrDefault(n => n.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase));
        if (deps is not null)
            throw new EmpaquetadorError($"La salida del plugin contiene '{deps}'; no debe distribuirse ningún *.deps.json.");

        string? pdb = nombresSalida.FirstOrDefault(n => n.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase));
        if (pdb is not null)
            throw new EmpaquetadorError($"La salida del plugin contiene '{pdb}'; no debe distribuirse ningún *.pdb.");

        foreach (string requerido in NombresAdministradosObligatorios)
        {
            if (!nombresSalida.Any(n => string.Equals(n, requerido, StringComparison.Ordinal)))
                throw new EmpaquetadorError($"Falta '{requerido}' en la salida del plugin ({salidaPlugin}).");
        }

        // 4. Copia a dist/stage/.
        Console.WriteLine("[build_duckldb] 4/7 copiando a dist/stage/ ...");
        var entradas = new List<Entrada>();

        foreach (string archivo in archivosSalida
                     .Where(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                     .OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal))
        {
            string nombre = Path.GetFileName(archivo);
            if (string.Equals(nombre, "Latino.Core.dll", StringComparison.OrdinalIgnoreCase)) continue;
            if (string.Equals(nombre, nombreNativo, StringComparison.OrdinalIgnoreCase)) continue;
            AgregarEntrada(entradas, stage, nombre, archivo, ModoArchivo);
        }

        AgregarEntrada(entradas, stage, nombreNativo, nativePath, rid == "linux-x64" ? ModoEjecutable : ModoArchivo);

        foreach (string documento in Documentos)
        {
            string origen = Path.Combine(repo, documento);
            if (!File.Exists(origen))
                throw new EmpaquetadorError($"Falta el documento requerido en la raíz del repositorio: {documento}");
            AgregarEntrada(entradas, stage, documento, origen, ModoArchivo);
        }

        foreach (string requerido in NombresAdministradosObligatorios)
        {
            if (!entradas.Any(e => string.Equals(e.Nombre, requerido, StringComparison.Ordinal)))
                throw new EmpaquetadorError($"El paquete preparado no contiene '{requerido}'.");
        }

        // 5. ZIP determinista.
        entradas.Sort((a, b) => string.CompareOrdinal(a.Nombre, b.Nombre));
        string nombreZip = $"duckldb-v{Version}-{rid}.zip";
        string rutaZip = Path.Combine(final, nombreZip);
        Console.WriteLine($"[build_duckldb] 5/7 generando ZIP determinista dist/final/{nombreZip} ...");
        EscribirZip(rutaZip, entradas);

        // 6. SHA256SUMS.txt (UTF-8 sin BOM, LF estricto) + validación del ZIP.
        Console.WriteLine("[build_duckldb] 6/7 generando y validando dist/final/SHA256SUMS.txt ...");
        string hashZip = Sha256HexArchivo(rutaZip);
        string nombreSumas = "SHA256SUMS.txt";
        string rutaSumas = Path.Combine(final, nombreSumas);
        string lineaSuma = $"{hashZip}  {nombreZip}\n";
        File.WriteAllBytes(rutaSumas, new UTF8Encoding(false).GetBytes(lineaSuma));

        ValidarZip(rutaZip, entradas, nombreNativo, rid);
        ValidarSumas(rutaSumas, hashZip, nombreZip);

        // 7. Resumen.
        Console.WriteLine("[build_duckldb] 7/7 resumen del paquete:");
        Console.WriteLine($"  ZIP     : dist/final/{nombreZip}");
        Console.WriteLine($"  Tamano  : {new FileInfo(rutaZip).Length} bytes");
        Console.WriteLine($"  SHA-256 : {hashZip}");
        Console.WriteLine($"  Sumas   : dist/final/{nombreSumas} -> {lineaSuma.TrimEnd('\n')}");
        Console.WriteLine("  Entradas (orden ordinal, modo Unix, tamano, comprimido):");
        using (var zip = ZipFile.OpenRead(rutaZip))
        {
            foreach (ZipArchiveEntry ze in zip.Entries)
            {
                string nombre = ze.FullName;
                Entrada entrada = entradas.First(e => string.Equals(e.Nombre, nombre, StringComparison.Ordinal));
                string hash = Sha256HexArchivo(entrada.RutaStage);
                Console.WriteLine($"    {nombre,-28} {ModoOctal(entrada.Modo),-9} {ze.Length,12} {ze.CompressedLength,12}  {hash}");
            }
        }
        Console.WriteLine("[build_duckldb] OK");
        return 0;
    }

    private static Opciones LeerArgumentos(string[] args)
    {
        var o = new Opciones();
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            string Siguiente(string nombre)
            {
                if (i + 1 >= args.Length)
                    throw new EmpaquetadorError($"Falta el valor para '{nombre}'.");
                return args[++i];
            }

            switch (a)
            {
                case "--help":
                case "-h":
                case "/?":
                    o.Ayuda = true;
                    break;
                case "--core-path":
                    o.CorePath = Siguiente(a);
                    break;
                case "--native-path":
                    o.NativePath = Siguiente(a);
                    break;
                case "--rid":
                    o.Rid = Siguiente(a);
                    break;
                default:
                    if (a.StartsWith("--core-path=", StringComparison.Ordinal))
                        o.CorePath = a["--core-path=".Length..];
                    else if (a.StartsWith("--native-path=", StringComparison.Ordinal))
                        o.NativePath = a["--native-path=".Length..];
                    else if (a.StartsWith("--rid=", StringComparison.Ordinal))
                        o.Rid = a["--rid=".Length..];
                    else
                        throw new EmpaquetadorError($"Argumento no reconocido: '{a}'. Usa --help para ver el uso.");
                    break;
            }
        }
        return o;
    }

    private static void ImprimirAyuda()
    {
        Console.WriteLine("Empaquetador de Latino.Plugin.DuckLDB");
        Console.WriteLine("Uso: dotnet run build_duckldb.cs [opciones]");
        Console.WriteLine();
        Console.WriteLine("Opciones:");
        Console.WriteLine("  --core-path <ruta>    Ruta a Latino.Core.dll o a la carpeta que lo contiene");
        Console.WriteLine("                        (o variable de entorno LATINO_CORE_PATH).");
        Console.WriteLine("                        Por defecto: runtime/lib/Latino.Core.dll");
        Console.WriteLine("  --native-path <ruta>  Ruta a la nativa oficial duckdb.dll / libduckdb.so o a su carpeta");
        Console.WriteLine("                        (o variable de entorno DUCKDB_NATIVE_PATH).");
        Console.WriteLine("                        Por defecto: native/<rid>/duckdb.dll | libduckdb.so");
        Console.WriteLine("  --rid <rid>           win-x64 | linux-x64 (por defecto: plataforma actual)");
        Console.WriteLine("  --help                Muestra esta ayuda");
        Console.WriteLine();
        Console.WriteLine("Salida: dist/stage/, dist/final/duckldb-v1.0.0-<rid>.zip, dist/final/SHA256SUMS.txt");
    }

    private static string BuscarRaizRepositorio()
    {
        DirectoryInfo? actual = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (actual is not null)
        {
            if (File.Exists(Path.Combine(actual.FullName, Solucion)))
                return actual.FullName;
            actual = actual.Parent;
        }
        throw new EmpaquetadorError($"No se encontró '{Solucion}' en el directorio actual ni en sus ancestros. Ejecuta el empaquetador desde el repositorio.");
    }

    private static string RidActual()
    {
        if (OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64)
            return "win-x64";
        if (OperatingSystem.IsLinux() && RuntimeInformation.ProcessArchitecture == Architecture.X64)
            return "linux-x64";
        throw new EmpaquetadorError($"Plataforma no soportada ({RuntimeInformation.RuntimeIdentifier}). RIDs admitidos: win-x64, linux-x64.");
    }

    private static string ResolverCore(string repo, string? valor)
    {
        string? ruta = valor ?? Environment.GetEnvironmentVariable("LATINO_CORE_PATH");
        if (string.IsNullOrWhiteSpace(ruta))
            ruta = Path.Combine(repo, "runtime", "lib", "Latino.Core.dll");
        if (Directory.Exists(ruta))
            ruta = Path.Combine(ruta, "Latino.Core.dll");
        string completa = Path.GetFullPath(ruta);
        if (!File.Exists(completa))
            throw new EmpaquetadorError($"No se encontró Latino.Core.dll en '{completa}'. Usa --core-path <ruta> o la variable LATINO_CORE_PATH.");
        if (!string.Equals(Path.GetFileName(completa), "Latino.Core.dll", StringComparison.OrdinalIgnoreCase))
            throw new EmpaquetadorError($"La ruta de Latino.Core debe apuntar a 'Latino.Core.dll' (se recibió '{completa}').");
        return completa;
    }

    private static string ResolverNativa(string repo, string rid, string nombreEsperado, string? valor)
    {
        string? ruta = valor ?? Environment.GetEnvironmentVariable("DUCKDB_NATIVE_PATH");
        if (string.IsNullOrWhiteSpace(ruta))
            ruta = Path.Combine(repo, "native", rid, nombreEsperado);
        if (Directory.Exists(ruta))
            ruta = Path.Combine(ruta, nombreEsperado);
        string completa = Path.GetFullPath(ruta);
        if (!File.Exists(completa))
            throw new EmpaquetadorError($"No se encontró la biblioteca nativa oficial en '{completa}'. Usa --native-path <ruta> o la variable DUCKDB_NATIVE_PATH.");
        if (!string.Equals(Path.GetFileName(completa), nombreEsperado, StringComparison.Ordinal))
            throw new EmpaquetadorError($"La nativa para '{rid}' debe llamarse '{nombreEsperado}' (se recibió '{Path.GetFileName(completa)}').");
        return completa;
    }

    private static void RecrearDirectorio(string ruta)
    {
        if (Directory.Exists(ruta))
            Directory.Delete(ruta, true);
        Directory.CreateDirectory(ruta);
    }

    private static int Correr(string programa, IEnumerable<string> argumentos, string directorio)
    {
        var psi = new ProcessStartInfo(programa)
        {
            WorkingDirectory = directorio,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string argumento in argumentos)
            psi.ArgumentList.Add(argumento);

        using var proceso = new Process { StartInfo = psi };
        proceso.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not null) Console.WriteLine("    " + e.Data);
        };
        proceso.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null) Console.Error.WriteLine("    " + e.Data);
        };

        try
        {
            proceso.Start();
        }
        catch (Exception ex)
        {
            throw new EmpaquetadorError($"No se pudo iniciar '{programa}': {ex.Message}");
        }

        proceso.BeginOutputReadLine();
        proceso.BeginErrorReadLine();
        proceso.WaitForExit();
        return proceso.ExitCode;
    }

    private static void AgregarEntrada(List<Entrada> entradas, string stage, string nombre, string origen, int modo)
    {
        if (entradas.Any(e => string.Equals(e.Nombre, nombre, StringComparison.Ordinal)))
            throw new EmpaquetadorError($"Entrada duplicada en el paquete: '{nombre}'.");
        string destino = Path.Combine(stage, nombre);
        File.Copy(origen, destino, overwrite: true);
        entradas.Add(new Entrada(nombre, destino, modo));
    }

    private static string ModoOctal(int modo) => "0" + Convert.ToString(modo, 8);

    // ---------------------------------------------------------------------------------------
    // ZIP determinista (escritura manual de cabeceras locales + directorio central + EOCD)
    // ---------------------------------------------------------------------------------------

    private static void EscribirZip(string rutaZip, List<Entrada> entradas)
    {
        using var fs = new FileStream(rutaZip, FileMode.Create, FileAccess.Write, FileShare.None);
        using var bw = new BinaryWriter(fs, new UTF8Encoding(false));
        using var central = new MemoryStream();
        using var cw = new BinaryWriter(central, new UTF8Encoding(false));

        foreach (Entrada entrada in entradas)
        {
            byte[] datos = File.ReadAllBytes(entrada.RutaStage);
            byte[] comprimido = Deflate(datos);
            uint crc = Crc32(datos);
            byte[] nombre = Encoding.ASCII.GetBytes(entrada.Nombre);
            uint offsetLocal = checked((uint)fs.Position);

            // Cabecera local de archivo.
            bw.Write(0x04034B50u);
            bw.Write((ushort)20);          // versión necesaria: 2.0
            bw.Write((ushort)0);           // flags: sin indicadores especiales
            bw.Write((ushort)8);           // método: deflate
            bw.Write(HoraDosFija);
            bw.Write(FechaDosFija);
            bw.Write(crc);
            bw.Write((uint)comprimido.Length);
            bw.Write((uint)datos.Length);
            bw.Write((ushort)nombre.Length);
            bw.Write((ushort)0);           // longitud de campo extra
            bw.Write(nombre);
            bw.Write(comprimido);

            // Entrada del directorio central.
            cw.Write(0x02014B50u);
            cw.Write((ushort)((3 << 8) | 20)); // versión creadora: Unix (3), 2.0
            cw.Write((ushort)20);              // versión necesaria: 2.0
            cw.Write((ushort)0);               // flags
            cw.Write((ushort)8);               // método: deflate
            cw.Write(HoraDosFija);
            cw.Write(FechaDosFija);
            cw.Write(crc);
            cw.Write((uint)comprimido.Length);
            cw.Write((uint)datos.Length);
            cw.Write((ushort)nombre.Length);
            cw.Write((ushort)0);               // campo extra
            cw.Write((ushort)0);               // comentario
            cw.Write((ushort)0);               // disco inicial
            cw.Write((ushort)0);               // atributos internos
            cw.Write((uint)(entrada.Modo << 16)); // atributos externos: modo Unix
            cw.Write(offsetLocal);
            cw.Write(nombre);
        }

        bw.Flush();
        uint offsetCentral = checked((uint)fs.Position);
        byte[] directorio = central.ToArray();
        fs.Write(directorio, 0, directorio.Length);

        // Fin del directorio central (EOCD).
        bw.Write(0x06054B50u);
        bw.Write((ushort)0);                    // número de disco
        bw.Write((ushort)0);                    // disco del directorio central
        bw.Write((ushort)entradas.Count);       // entradas en este disco
        bw.Write((ushort)entradas.Count);       // entradas totales
        bw.Write((uint)directorio.Length);      // tamaño del directorio central
        bw.Write(offsetCentral);                // offset del directorio central
        bw.Write((ushort)0);                    // longitud del comentario
        bw.Flush();
    }

    private static byte[] Deflate(byte[] datos)
    {
        using var ms = new MemoryStream();
        using (var ds = new DeflateStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            ds.Write(datos, 0, datos.Length);
        return ms.ToArray();
    }

    private static uint[] CrearTablaCrc()
    {
        var tabla = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? (c >> 1) ^ 0xEDB88320u : c >> 1;
            tabla[i] = c;
        }
        return tabla;
    }

    private static uint Crc32(byte[] datos)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (byte b in datos)
            crc = TablaCrc[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return ~crc;
    }

    private static string Sha256HexArchivo(string ruta)
    {
        using FileStream fs = File.OpenRead(ruta);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }

    // ---------------------------------------------------------------------------------------
    // Validación del ZIP y de SHA256SUMS.txt
    // ---------------------------------------------------------------------------------------

    private static void ValidarZip(string rutaZip, List<Entrada> esperadas, string nombreNativo, string rid)
    {
        byte[] bytes = File.ReadAllBytes(rutaZip);
        if (bytes.Length < 22 || bytes[0] != 0x50 || bytes[1] != 0x4B || bytes[2] != 0x03 || bytes[3] != 0x04)
            throw new EmpaquetadorError("ZIP inválido: no comienza con la firma de archivo local PK\\x03\\x04.");

        List<EntradaCentral> centrales = LeerDirectorioCentral(bytes, out int totalEocd, out int totalCentral);
        if (totalEocd != esperadas.Count || totalCentral != esperadas.Count || centrales.Count != esperadas.Count)
            throw new EmpaquetadorError($"ZIP inválido: el directorio central declara {centrales.Count} entradas y se esperaban {esperadas.Count}.");

        for (int i = 0; i < esperadas.Count; i++)
        {
            EntradaCentral c = centrales[i];
            Entrada e = esperadas[i];

            if (!string.Equals(c.Nombre, e.Nombre, StringComparison.Ordinal))
                throw new EmpaquetadorError($"ZIP inválido: la entrada {i} es '{c.Nombre}' y se esperaba '{e.Nombre}' (orden ordinal).");
            if (c.Nombre.Contains('\\') || c.Nombre.StartsWith("/", StringComparison.Ordinal) || c.Nombre.Contains("..", StringComparison.Ordinal))
                throw new EmpaquetadorError($"ZIP inválido: nombre de entrada no permitido '{c.Nombre}'.");
            if (c.Flags != 0)
                throw new EmpaquetadorError($"ZIP inválido: la entrada '{c.Nombre}' tiene flags {c.Flags} (se esperaba 0).");
            if (c.Metodo != 8)
                throw new EmpaquetadorError($"ZIP inválido: la entrada '{c.Nombre}' usa método {c.Metodo} (se esperaba deflate = 8).");
            if (c.HoraDos != HoraDosFija || c.FechaDos != FechaDosFija)
                throw new EmpaquetadorError($"ZIP inválido: la entrada '{c.Nombre}' no tiene el timestamp fijo 2026-01-01T00:00:00Z (hora {c.HoraDos}, fecha 0x{c.FechaDos:X4}).");
            if (c.VersionCreador != ((3 << 8) | 20))
                throw new EmpaquetadorError($"ZIP inválido: la entrada '{c.Nombre}' no declara versión creadora Unix 2.0 (0x{c.VersionCreador:X4}).");
            if (c.ExternalAttrs != (uint)(e.Modo << 16))
                throw new EmpaquetadorError($"ZIP inválido: la entrada '{c.Nombre}' tiene modo Unix {ModoOctal((int)((c.ExternalAttrs >> 16) & 0xFFFF))} y se esperaba {ModoOctal(e.Modo)}.");
        }

        using (ZipArchive zip = ZipFile.OpenRead(rutaZip))
        {
            if (zip.Entries.Count != esperadas.Count)
                throw new EmpaquetadorError($"ZIP inválido: contiene {zip.Entries.Count} entradas y se esperaban {esperadas.Count}.");

            for (int i = 0; i < esperadas.Count; i++)
            {
                ZipArchiveEntry ze = zip.Entries[i];
                Entrada e = esperadas[i];
                if (!string.Equals(ze.FullName, e.Nombre, StringComparison.Ordinal))
                    throw new EmpaquetadorError($"ZIP inválido: la entrada {i} es '{ze.FullName}' y se esperaba '{e.Nombre}'.");

                using Stream s = ze.Open();
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                byte[] contenido = ms.ToArray();
                byte[] original = File.ReadAllBytes(e.RutaStage);
                if (contenido.Length != original.Length || ze.Length != original.Length)
                    throw new EmpaquetadorError($"ZIP inválido: el tamano de '{e.Nombre}' no coincide con el archivo preparado.");
                if (!SHA256.HashData(contenido).AsSpan().SequenceEqual(SHA256.HashData(original)))
                    throw new EmpaquetadorError($"ZIP inválido: el contenido descomprimido de '{e.Nombre}' no coincide con el archivo preparado.");
            }

            foreach (ZipArchiveEntry ze in zip.Entries)
            {
                string nombre = ze.FullName;
                if (string.Equals(nombre, "Latino.Core.dll", StringComparison.OrdinalIgnoreCase))
                    throw new EmpaquetadorError("ZIP inválido: contiene 'Latino.Core.dll'.");
                if (nombre.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase))
                    throw new EmpaquetadorError($"ZIP inválido: contiene simbolos de depuracion '{nombre}'.");
                if (nombre.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase))
                    throw new EmpaquetadorError($"ZIP inválido: contiene '{nombre}'.");
            }

            if (!zip.Entries.Any(z => string.Equals(z.FullName, nombreNativo, StringComparison.Ordinal)))
                throw new EmpaquetadorError($"ZIP inválido: falta la biblioteca nativa '{nombreNativo}'.");
        }

        if (rid == "linux-x64")
        {
            EntradaCentral so = centrales.First(c => c.Nombre == "libduckdb.so");
            if (((so.ExternalAttrs >> 16) & 0xFFFF) != ModoEjecutable)
                throw new EmpaquetadorError("ZIP inválido: 'libduckdb.so' debe tener modo Unix 0100755.");
        }
    }

    private static List<EntradaCentral> LeerDirectorioCentral(byte[] bytes, out int totalEocd, out int totalCentral)
    {
        int eocd = -1;
        int limite = Math.Max(0, bytes.Length - 22 - 65535);
        for (int i = bytes.Length - 22; i >= limite; i--)
        {
            if (bytes[i] == 0x50 && bytes[i + 1] == 0x4B && bytes[i + 2] == 0x05 && bytes[i + 3] == 0x06)
            {
                eocd = i;
                break;
            }
        }
        if (eocd < 0)
            throw new EmpaquetadorError("ZIP inválido: no se encontró el registro de fin de directorio central (EOCD).");

        totalCentral = BitConverter.ToUInt16(bytes, eocd + 8);
        totalEocd = BitConverter.ToUInt16(bytes, eocd + 10);
        uint tamanoCentral = BitConverter.ToUInt32(bytes, eocd + 12);
        uint offsetCentral = BitConverter.ToUInt32(bytes, eocd + 16);
        if (offsetCentral + tamanoCentral > (uint)bytes.Length)
            throw new EmpaquetadorError("ZIP inválido: el directorio central excede el tamano del archivo.");

        var lista = new List<EntradaCentral>();
        int pos = (int)offsetCentral;
        int fin = (int)(offsetCentral + tamanoCentral);
        while (pos < fin)
        {
            if (pos + 46 > bytes.Length || BitConverter.ToUInt32(bytes, pos) != 0x02014B50u)
                throw new EmpaquetadorError($"ZIP inválido: firma de entrada central incorrecta en el offset {pos}.");
            ushort versionCreador = BitConverter.ToUInt16(bytes, pos + 4);
            ushort flags = BitConverter.ToUInt16(bytes, pos + 8);
            ushort metodo = BitConverter.ToUInt16(bytes, pos + 10);
            ushort hora = BitConverter.ToUInt16(bytes, pos + 12);
            ushort fecha = BitConverter.ToUInt16(bytes, pos + 14);
            uint crc = BitConverter.ToUInt32(bytes, pos + 16);
            uint comprimido = BitConverter.ToUInt32(bytes, pos + 20);
            uint sinComprimir = BitConverter.ToUInt32(bytes, pos + 24);
            ushort largoNombre = BitConverter.ToUInt16(bytes, pos + 28);
            ushort largoExtra = BitConverter.ToUInt16(bytes, pos + 30);
            ushort largoComentario = BitConverter.ToUInt16(bytes, pos + 32);
            uint attrsExternos = BitConverter.ToUInt32(bytes, pos + 38);
            string nombre = Encoding.UTF8.GetString(bytes, pos + 46, largoNombre);

            lista.Add(new EntradaCentral
            {
                Nombre = nombre,
                VersionCreador = versionCreador,
                Flags = flags,
                Metodo = metodo,
                HoraDos = hora,
                FechaDos = fecha,
                Crc = crc,
                TamanoComprimido = comprimido,
                TamanoSinComprimir = sinComprimir,
                ExternalAttrs = attrsExternos,
            });

            pos += 46 + largoNombre + largoExtra + largoComentario;
        }
        return lista;
    }

    private static void ValidarSumas(string rutaSumas, string hashZip, string nombreZip)
    {
        byte[] bytes = File.ReadAllBytes(rutaSumas);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            throw new EmpaquetadorError("SHA256SUMS.txt inválido: contiene BOM UTF-8 (debe ser UTF-8 sin BOM).");
        string texto;
        try
        {
            texto = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            throw new EmpaquetadorError("SHA256SUMS.txt inválido: no es UTF-8 válido.");
        }
        if (texto.Contains('\r'))
            throw new EmpaquetadorError("SHA256SUMS.txt inválido: contiene CR (se exige LF estricto).");
        if (!texto.EndsWith("\n", StringComparison.Ordinal))
            throw new EmpaquetadorError("SHA256SUMS.txt inválido: no termina en LF.");
        string esperado = $"{hashZip}  {nombreZip}\n";
        if (!string.Equals(texto, esperado, StringComparison.Ordinal))
            throw new EmpaquetadorError($"SHA256SUMS.txt inválido: contenido '{texto.TrimEnd('\n')}' y se esperaba '{esperado.TrimEnd('\n')}'.");
    }
}
