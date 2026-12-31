using System.Runtime.InteropServices;

namespace Latino.DuckLDB;

/// <summary>
/// P/Invoke mínimo sobre la API C de DuckDB para lo que DuckDB.NET.Data 2.0.1 no expone
/// públicamente: tipo de sentencia preparada (para rechazar INSTALL/LOAD) y versión de la nativa.
/// </summary>
internal static class NativeDuckDb
{
    private const string Libreria = "duckdb";

    internal const int EstadoExito = 0;
    internal const int TipoSentenciaLoad = 21;
    internal const int TipoSentenciaExtension = 23;
    internal const int TipoSentenciaUpdateExtensions = 29;

    [DllImport(Libreria, EntryPoint = "duckdb_library_version", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr duckdb_library_version();

    [DllImport(Libreria, EntryPoint = "duckdb_extract_statements", CallingConvention = CallingConvention.Cdecl)]
    private static extern ulong duckdb_extract_statements(
        IntPtr connection,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string query,
        out IntPtr extractedStatements);

    [DllImport(Libreria, EntryPoint = "duckdb_prepare_extracted_statement", CallingConvention = CallingConvention.Cdecl)]
    private static extern int duckdb_prepare_extracted_statement(
        IntPtr connection,
        IntPtr extractedStatements,
        ulong index,
        out IntPtr preparedStatement);

    [DllImport(Libreria, EntryPoint = "duckdb_prepared_statement_type", CallingConvention = CallingConvention.Cdecl)]
    private static extern int duckdb_prepared_statement_type(IntPtr preparedStatement);

    [DllImport(Libreria, EntryPoint = "duckdb_destroy_prepare", CallingConvention = CallingConvention.Cdecl)]
    private static extern void duckdb_destroy_prepare(ref IntPtr preparedStatement);

    [DllImport(Libreria, EntryPoint = "duckdb_destroy_extracted", CallingConvention = CallingConvention.Cdecl)]
    private static extern void duckdb_destroy_extracted(ref IntPtr extractedStatements);

    /// <summary>Versión de la biblioteca nativa tal cual la reporta DuckDB (p. ej. "v2.0.1").</summary>
    internal static string VersionNativa()
    {
        IntPtr ptr = duckdb_library_version();
        return ptr == IntPtr.Zero ? "" : (Marshal.PtrToStringUTF8(ptr) ?? "");
    }

    /// <summary>
    /// Inspecciona el tipo de cada sentencia preparada del texto SQL usando la API C.
    /// Devuelve la lista de tipos detectados (vacía si el texto no se pudo analizar).
    /// </summary>
    internal static List<int> TiposDeSentencia(IntPtr conexionNativa, string sql)
    {
        var tipos = new List<int>();
        if (conexionNativa == IntPtr.Zero) return tipos;

        IntPtr extraidas = IntPtr.Zero;
        try
        {
            ulong cantidad = duckdb_extract_statements(conexionNativa, sql, out extraidas);
            if (cantidad == 0 || extraidas == IntPtr.Zero) return tipos;
            for (ulong i = 0; i < cantidad; i++)
            {
                IntPtr sentencia = IntPtr.Zero;
                try
                {
                    int estado = duckdb_prepare_extracted_statement(conexionNativa, extraidas, i, out sentencia);
                    if (estado == EstadoExito && sentencia != IntPtr.Zero)
                        tipos.Add(duckdb_prepared_statement_type(sentencia));
                }
                finally
                {
                    if (sentencia != IntPtr.Zero) duckdb_destroy_prepare(ref sentencia);
                }
            }
        }
        finally
        {
            if (extraidas != IntPtr.Zero) duckdb_destroy_extracted(ref extraidas);
        }
        return tipos;
    }
}
