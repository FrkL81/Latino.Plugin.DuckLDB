using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;

namespace Latino.DuckLDB;

/// <summary>
/// Resolución aislada de los ensamblados administrados de DuckDB.NET y de la nativa oficial
/// (SPEC §2). CRÍTICO: esta clase NO debe referenciar ningún tipo de DuckDB.NET (ni campos,
/// ni métodos, ni "using DuckDB.NET..."), para garantizar que el resolver quede registrado
/// antes de que el JIT cargue DuckDB.NET.Data / DuckDB.NET.Bindings.
/// </summary>
internal static class DependencyResolver
{
    private const string EnsambladoBindings = "DuckDB.NET.Bindings";

    private static readonly string[] NombresNativa =
    {
        "duckdb.dll", "libduckdb.so", "libduckdb.dylib"
    };

    private static int _registrado;
    private static string _directorioPlugin = "";

    [ModuleInitializer]
    internal static void Init()
    {
        if (Interlocked.Exchange(ref _registrado, 1) != 0) return;

        string pluginDir = Path.GetDirectoryName(typeof(DependencyResolver).Assembly.Location)
                           ?? AppContext.BaseDirectory;
        _directorioPlugin = pluginDir;

        // 1. Ensamblados administrados (DuckDB.NET.Data, DuckDB.NET.Bindings, Apache.Arrow y
        //    cualquier otra DLL transitiva que acompañe a duckldb.dll) desde la carpeta del plugin.
        AssemblyLoadContext.Default.Resolving += (context, nombre) =>
        {
            if (string.IsNullOrEmpty(nombre.Name)) return null;
            string candidato = Path.Combine(pluginDir, nombre.Name + ".dll");
            return File.Exists(candidato) ? context.LoadFromAssemblyPath(candidato) : null;
        };

        // 2. Nativa oficial (duckdb.dll / libduckdb.so / libduckdb.dylib) desde la carpeta del plugin.
        //    Se registra el resolvedor en el propio ensamblado (P/Invoke de NativeDuckDb) y en el
        //    ensamblado de bindings (que se carga aquí sin ejecutar ningún P/Invoke).
        try
        {
            NativeLibrary.SetDllImportResolver(typeof(DependencyResolver).Assembly, ResolverNativa);

            Assembly? bindings = AssemblyLoadContext.Default.Assemblies
                .FirstOrDefault(a => string.Equals(a.GetName().Name, EnsambladoBindings, StringComparison.OrdinalIgnoreCase));

            if (bindings is null)
            {
                string rutaBindings = Path.Combine(pluginDir, EnsambladoBindings + ".dll");
                if (File.Exists(rutaBindings))
                    bindings = AssemblyLoadContext.Default.LoadFromAssemblyPath(rutaBindings);
            }

            if (bindings is not null)
                NativeLibrary.SetDllImportResolver(bindings, ResolverNativa);
        }
        catch (InvalidOperationException)
        {
            // Ya existe un resolvedor registrado para el ensamblado (p. ej. reentrada en tests).
        }
        catch (IOException)
        {
            // La nativa se resolverá por el sondeo por defecto si no está junto al plugin.
        }
    }

    private static IntPtr ResolverNativa(string nombreBiblioteca, Assembly ensamblado, DllImportSearchPath? rutaBusqueda)
    {
        string archivo = nombreBiblioteca;
        if (!archivo.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
            && !archivo.EndsWith(".so", StringComparison.OrdinalIgnoreCase)
            && !archivo.EndsWith(".dylib", StringComparison.OrdinalIgnoreCase))
        {
            archivo = OperatingSystem.IsWindows() ? archivo + ".dll"
                : OperatingSystem.IsMacOS() ? "lib" + archivo + ".dylib"
                : "lib" + archivo + ".so";
        }

        foreach (string oficial in NombresNativa)
        {
            if (!string.Equals(archivo, oficial, StringComparison.OrdinalIgnoreCase)) continue;
            string candidato = Path.Combine(_directorioPlugin, oficial);
            if (File.Exists(candidato))
                return NativeLibrary.Load(candidato);
        }
        return IntPtr.Zero;
    }
}
