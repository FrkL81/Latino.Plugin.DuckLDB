using System.Reflection;
using System.Text;
using Latino.Core.Runtime;
using Latino.Core.Types;
using Xunit;

namespace Latino.DuckLDB.Tests;

public sealed class DuckLDBTests : IDisposable
{
    private readonly string _raiz;
    private readonly List<string> _idsAbiertos = new();

    public DuckLDBTests()
    {
        _raiz = Path.Combine(Path.GetTempPath(), "duckldb_tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_raiz);
    }

    public void Dispose()
    {
        foreach (string id in _idsAbiertos)
        {
            try { Cerrar(id); } catch { /* mejor esfuerzo */ }
        }
        for (int i = 0; i < 8; i++)
        {
            try
            {
                if (Directory.Exists(_raiz)) Directory.Delete(_raiz, true);
                break;
            }
            catch (IOException) { Thread.Sleep(50); }
            catch (UnauthorizedAccessException) { Thread.Sleep(50); }
        }
    }

    #region Helpers

    private static LatinoString S(string v) => new(v);
    private static LatinoNumber N(double v) => new(v);
    private static LatinoBoolean B(bool v) => new(v);
    private static LatinoList L(params LatinoObject[] items) => new(items.ToList());

    private static LatinoDictionary D(params (string Clave, LatinoObject Valor)[] pares)
    {
        var dic = new Dictionary<LatinoObject, LatinoObject>(LatinoObjectComparer.Instance);
        foreach (var (clave, valor) in pares)
            dic[new LatinoString(clave)] = valor;
        return new LatinoDictionary(dic, false);
    }

    private static LatinoObject V(LatinoDictionary dic, string clave) => dic.Pairs[new LatinoString(clave)];
    private static double Num(LatinoObject o) => ((LatinoNumber)o).Value;
    private static string Txt(LatinoObject o) => ((LatinoString)o).Value;
    private static bool Log(LatinoObject o) => ((LatinoBoolean)o).Value;
    private static List<LatinoObject> Elems(LatinoObject o) => ((LatinoList)o).Elements;
    private static LatinoDictionary Dic(LatinoObject o) => (LatinoDictionary)o;
    private static bool EsNuloLatino(LatinoObject o) => ReferenceEquals(o, LatinoNull.Instance);

    private string Conectar(string? ruta = ":memory:", LatinoDictionary? opciones = null)
    {
        var args = new List<LatinoObject>();
        if (ruta is not null) args.Add(S(ruta));
        if (opciones is not null) args.Add(opciones);
        string id = Txt(DuckLDBPlugin.Conectar(args));
        _idsAbiertos.Add(id);
        return id;
    }

    private static LatinoObject Cerrar(string id) => DuckLDBPlugin.Cerrar(new List<LatinoObject> { S(id) });

    private static LatinoObject Ejecutar(string db, string sql, LatinoObject? parametros = null)
    {
        var args = new List<LatinoObject> { S(db), S(sql) };
        if (parametros is not null) args.Add(parametros);
        return DuckLDBPlugin.Ejecutar(args);
    }

    private static LatinoObject Consultar(string db, string sql, LatinoObject? parametros = null, LatinoObject? opciones = null)
    {
        var args = new List<LatinoObject> { S(db), S(sql) };
        if (parametros is not null || opciones is not null) args.Add(parametros ?? LatinoNull.Instance);
        if (opciones is not null) args.Add(opciones);
        return DuckLDBPlugin.Consultar(args);
    }

    private static LatinoObject ConsultarUno(string db, string sql, LatinoObject? parametros = null)
    {
        var args = new List<LatinoObject> { S(db), S(sql) };
        if (parametros is not null) args.Add(parametros);
        return DuckLDBPlugin.ConsultarUno(args);
    }

    private static LatinoObject Valor(string db, string sql, LatinoObject? parametros = null)
    {
        var args = new List<LatinoObject> { S(db), S(sql) };
        if (parametros is not null) args.Add(parametros);
        return DuckLDBPlugin.Valor(args);
    }

    private static LatinoObject ConsultarColumnas(string db, string sql, LatinoObject? parametros = null)
    {
        var args = new List<LatinoObject> { S(db), S(sql) };
        if (parametros is not null) args.Add(parametros);
        return DuckLDBPlugin.ConsultarColumnas(args);
    }

    private static LatinoObject LeerCsv(string db, LatinoObject ruta, LatinoDictionary? opciones = null)
    {
        var args = new List<LatinoObject> { S(db), ruta };
        if (opciones is not null) args.Add(opciones);
        return DuckLDBPlugin.LeerCsv(args);
    }

    private static LatinoObject LeerParquet(string db, LatinoObject ruta, LatinoDictionary? opciones = null)
    {
        var args = new List<LatinoObject> { S(db), ruta };
        if (opciones is not null) args.Add(opciones);
        return DuckLDBPlugin.LeerParquet(args);
    }

    private static LatinoObject LeerJson(string db, LatinoObject ruta, LatinoDictionary? opciones = null)
    {
        var args = new List<LatinoObject> { S(db), ruta };
        if (opciones is not null) args.Add(opciones);
        return DuckLDBPlugin.LeerJson(args);
    }

    private static LatinoObject Importar(string db, string tabla, LatinoObject ruta, LatinoDictionary? opciones = null)
    {
        var args = new List<LatinoObject> { S(db), S(tabla), ruta };
        if (opciones is not null) args.Add(opciones);
        return DuckLDBPlugin.Importar(args);
    }

    private static LatinoObject Exportar(string db, string consulta, string ruta, LatinoDictionary? opciones = null)
    {
        var args = new List<LatinoObject> { S(db), S(consulta), S(ruta) };
        if (opciones is not null) args.Add(opciones);
        return DuckLDBPlugin.Exportar(args);
    }

    private static LatinoObject Convertir(LatinoObject origen, string destino, LatinoDictionary? opciones = null)
    {
        var args = new List<LatinoObject> { origen, S(destino) };
        if (opciones is not null) args.Add(opciones);
        return DuckLDBPlugin.Convertir(args);
    }

    private static NativeFunction Funcion(Func<List<LatinoObject>, LatinoObject> cuerpo) =>
        new((_, a) => cuerpo(a), -1);

    private static NativeFunction FuncionInterp(Func<Interpreter, List<LatinoObject>, LatinoObject> cuerpo) =>
        new(cuerpo, -1);

    private static LatinoObject Adjuntar(string db, string ruta, string alias, LatinoDictionary? opciones = null)
    {
        var args = new List<LatinoObject> { S(db), S(ruta), S(alias) };
        if (opciones is not null) args.Add(opciones);
        return DuckLDBPlugin.Adjuntar(args);
    }

    private static LatinoObject Separar(string db, string alias) =>
        DuckLDBPlugin.Separar(new List<LatinoObject> { S(db), S(alias) });

    private static LatinoObject ExportarBase(string db, string carpeta, LatinoDictionary? opciones = null)
    {
        var args = new List<LatinoObject> { S(db), S(carpeta) };
        if (opciones is not null) args.Add(opciones);
        return DuckLDBPlugin.ExportarBase(args);
    }

    private static LatinoObject ImportarBase(string db, string carpeta) =>
        DuckLDBPlugin.ImportarBase(new List<LatinoObject> { S(db), S(carpeta) });

    private static LatinoObject Extensiones(string db) =>
        DuckLDBPlugin.Extensiones(new List<LatinoObject> { S(db) });

    private static LatinoObject CargarExtension(string db, string nombre) =>
        DuckLDBPlugin.CargarExtension(new List<LatinoObject> { S(db), S(nombre) });

    private static LatinoObject RegistrarFuncion(string db, string nombre, LatinoObject tiposEntrada, string tipoSalida, LatinoObject funcion) =>
        DuckLDBPlugin.RegistrarFuncion(null!, new List<LatinoObject> { S(db), S(nombre), tiposEntrada, S(tipoSalida), funcion });

    #endregion

    #region Conexión (6)

    [Fact]
    public void Version_y_creditos()
    {
        Assert.Equal("2.0.1", Txt(DuckLDBPlugin.Version(new List<LatinoObject>())));
        var c = Dic(DuckLDBPlugin.Creditos(new List<LatinoObject>()));
        Assert.Equal("duckldb", Txt(V(c, "plugin")));
        Assert.Equal("1.0.0", Txt(V(c, "version")));
        Assert.Equal("DuckDB", Txt(V(c, "motor")));
        Assert.Equal("2.0.1", Txt(V(c, "versionMotor")));
        Assert.Equal("MIT", Txt(V(c, "licencia")));
        Assert.Equal("DuckDB.NET.Data 2.0.1", Txt(V(c, "binding")));
        Assert.True(Elems(V(c, "componentes")).Count >= 4);
    }

    [Fact]
    public void Conectar_memoria_e_info()
    {
        string db = Conectar();
        var info = Dic(DuckLDBPlugin.Info(new List<LatinoObject> { S(db) }));
        Assert.Equal(":memory:", Txt(V(info, "ruta")));
        Assert.True(Log(V(info, "esMemoria")));
        Assert.False(Log(V(info, "soloLectura")));
        Assert.False(Log(V(info, "permitirDescargas")));
        Assert.Equal("2.0.1", Txt(V(info, "versionMotor")));
        Assert.Equal("UTC", Txt(V(info, "zonaHoraria")));
        Assert.True(EsNuloLatino(V(info, "carpetasPermitidas")));
        Assert.True(EsNuloLatino(V(info, "compatibilidad")));
        Assert.False(Log(V(info, "enTransaccion")));
        Assert.Equal("UTC", Txt(Valor(db, "SELECT current_setting('TimeZone')")));
    }

    [Fact]
    public void Conectar_sin_argumentos_usa_memoria()
    {
        string id = Txt(DuckLDBPlugin.Conectar(new List<LatinoObject>()));
        _idsAbiertos.Add(id);
        Assert.True(Log(V(Dic(DuckLDBPlugin.Info(new List<LatinoObject> { S(id) })), "esMemoria")));
        Assert.Equal(1, Num(Valor(id, "SELECT 1")));
    }

    [Fact]
    public void Cerrar_libera_y_rechaza_uso_posterior()
    {
        string db = Conectar();
        Assert.True(Log(Cerrar(db)));
        Assert.False(Log(Cerrar(db)));
        var ex = Assert.Throws<RuntimeError>(() => DuckLDBPlugin.Info(new List<LatinoObject> { S(db) }));
        Assert.Contains("Conexión inválida o ya cerrada", ex.Message);
        Assert.False(Log(Cerrar("no-existe")));
    }

    [Fact]
    public void Archivo_fisico_persistencia_doble_apertura_y_borrado_inmediato()
    {
        string ruta = Path.Combine(_raiz, "persistencia.duckdb");
        string db = Conectar(ruta);
        Ejecutar(db, "CREATE TABLE t (id INTEGER, nombre VARCHAR)");
        Ejecutar(db, "INSERT INTO t VALUES (?, ?)", L(N(1), S("Ana")));
        Assert.True(Log(DuckLDBPlugin.Checkpoint(new List<LatinoObject> { S(db) })));

        var exDoble = Assert.Throws<RuntimeError>(() => Conectar(ruta));
        Assert.Contains("ya tiene una conexión abierta", exDoble.Message);

        Assert.True(Log(Cerrar(db)));
        Assert.True(File.Exists(ruta));

        string db2 = Conectar(ruta);
        Assert.Equal("Ana", Txt(Valor(db2, "SELECT nombre FROM t WHERE id = 1")));
        Assert.False(Log(V(Dic(DuckLDBPlugin.Info(new List<LatinoObject> { S(db2) })), "esMemoria")));
        Assert.True(Log(Cerrar(db2)));

        // cerrar(db) libera el archivo de inmediato: se puede borrar en Windows sin esperas
        File.Delete(ruta);
        Assert.False(File.Exists(ruta));
        if (File.Exists(ruta + ".wal")) File.Delete(ruta + ".wal");
    }

    [Fact]
    public void SoloLectura_rechaza_escrituras_y_permite_lecturas()
    {
        string ruta = Path.Combine(_raiz, "solo_lectura.duckdb");
        string db = Conectar(ruta);
        Ejecutar(db, "CREATE TABLE t (a INTEGER)");
        Ejecutar(db, "INSERT INTO t VALUES (7)");
        Assert.True(Log(Cerrar(db)));

        string ro = Conectar(ruta, D(("soloLectura", B(true))));
        Assert.True(Log(V(Dic(DuckLDBPlugin.Info(new List<LatinoObject> { S(ro) })), "soloLectura")));
        Assert.Equal(7, Num(Valor(ro, "SELECT a FROM t")));
        var ex = Assert.Throws<RuntimeError>(() => Ejecutar(ro, "INSERT INTO t VALUES (8)"));
        Assert.Contains("solo lectura", ex.Message);
        Assert.True(Log(Cerrar(ro)));

        // archivo inexistente en solo lectura
        var exNoExiste = Assert.Throws<RuntimeError>(() => Conectar(Path.Combine(_raiz, "no_existe.duckdb"), D(("soloLectura", B(true)))));
        Assert.Contains("no existe", exNoExiste.Message);
    }

    [Fact]
    public void Compatibilidad_v1_5_0()
    {
        string ruta = Path.Combine(_raiz, "compat.duckdb");
        string db = Conectar(ruta, D(("compatibilidad", S("v1.5.0"))));
        var info = Dic(DuckLDBPlugin.Info(new List<LatinoObject> { S(db) }));
        Assert.Equal("v1.5.0", Txt(V(info, "compatibilidad")));
        Ejecutar(db, "CREATE TABLE t (a INTEGER)");
        Ejecutar(db, "INSERT INTO t VALUES (5)");
        Assert.True(Log(Cerrar(db)));

        string db2 = Conectar(ruta);
        Assert.Equal(5, Num(Valor(db2, "SELECT a FROM t")));
        Assert.True(Log(Cerrar(db2)));
    }

    [Fact]
    public void Opciones_de_conectar_validacion_y_aplicacion()
    {
        var exDesc = Assert.Throws<RuntimeError>(() => Conectar(":memory:", D(("desconocida", B(true)))));
        Assert.Contains("opción desconocida", exDesc.Message);

        var exTipo = Assert.Throws<RuntimeError>(() => Conectar(":memory:", D(("soloLectura", S("si")))));
        Assert.Contains("'soloLectura' debe ser logico", exTipo.Message);

        var exMem = Assert.Throws<RuntimeError>(() => Conectar(":memory:", D(("limiteMemoriaMb", N(0)))));
        Assert.Contains("limiteMemoriaMb", exMem.Message);

        var exHilos = Assert.Throws<RuntimeError>(() => Conectar(":memory:", D(("hilos", N(0)))));
        Assert.Contains("hilos", exHilos.Message);

        string temporal = Path.Combine(_raiz, "tmp_duck");
        string db = Conectar(":memory:", D(
            ("limiteMemoriaMb", N(64)),
            ("hilos", N(2)),
            ("carpetaTemporal", S(temporal)),
            ("zonaHoraria", S("America/Bogota"))));
        var info = Dic(DuckLDBPlugin.Info(new List<LatinoObject> { S(db) }));
        Assert.Equal(64, Num(V(info, "limiteMemoriaMb")));
        Assert.Equal(2, Num(V(info, "hilos")));
        Assert.Equal(Path.GetFullPath(temporal), Txt(V(info, "carpetaTemporal")));
        Assert.Equal("America/Bogota", Txt(V(info, "zonaHoraria")));
        Assert.True(Directory.Exists(temporal));
        Assert.Equal("America/Bogota", Txt(Valor(db, "SELECT current_setting('TimeZone')")));
    }

    [Fact]
    public void Aridad_y_tipos_invalidos()
    {
        Assert.Contains("entre 0 y 2", Assert.Throws<RuntimeError>(() => DuckLDBPlugin.Conectar(new List<LatinoObject> { S("a"), LatinoNull.Instance, LatinoNull.Instance })).Message);
        Assert.Contains("exactamente 0", Assert.Throws<RuntimeError>(() => DuckLDBPlugin.Version(new List<LatinoObject> { S("x") })).Message);
        Assert.Contains("exactamente 1", Assert.Throws<RuntimeError>(() => DuckLDBPlugin.Cerrar(new List<LatinoObject>())).Message);
        Assert.Contains("debe ser cadena", Assert.Throws<RuntimeError>(() => DuckLDBPlugin.Info(new List<LatinoObject> { N(5) })).Message);
        Assert.Contains("no puede estar vacía", Assert.Throws<RuntimeError>(() => DuckLDBPlugin.Conectar(new List<LatinoObject> { S("  ") })).Message);
    }

    [Fact]
    public void CarpetasPermitidas_bloquea_fuera_punto_punto_y_enlaces_simbolicos()
    {
        string permitida = Path.Combine(_raiz, "permitida");
        string otra = Path.Combine(_raiz, "otra");
        Directory.CreateDirectory(permitida);
        Directory.CreateDirectory(otra);
        string csvDentro = Path.Combine(permitida, "dentro.csv");
        string csvFuera = Path.Combine(otra, "fuera.csv");
        File.WriteAllText(csvDentro, "a,b\n1,hola\n", new UTF8Encoding(false));
        File.WriteAllText(csvFuera, "a,b\n2,chau\n", new UTF8Encoding(false));

        string db = Conectar(":memory:", D(("carpetasPermitidas", L(S(permitida)))));
        var info = Dic(DuckLDBPlugin.Info(new List<LatinoObject> { S(db) }));
        Assert.Single(Elems(V(info, "carpetasPermitidas")));

        // dentro de la carpeta permitida: funciona
        var filas = Elems(LeerCsv(db, S(csvDentro)));
        Assert.Single(filas);
        Assert.Equal("hola", Txt(V(Dic(filas[0]), "b")));

        // fuera de la carpeta permitida: lo bloquea el plugin
        var exFuera = Assert.Throws<RuntimeError>(() => LeerCsv(db, S(csvFuera)));
        Assert.Contains("fuera de 'carpetasPermitidas'", exFuera.Message);

        // '..' explícito: rechazado aunque resuelva dentro
        var exPunto = Assert.Throws<RuntimeError>(() => LeerCsv(db, S(Path.Combine(permitida, "..", "permitida", "dentro.csv"))));
        Assert.Contains("..", exPunto.Message);

        // aunque se construya SQL a mano, DuckDB bloquea el acceso externo
        var exSql = Assert.Throws<RuntimeError>(() => Consultar(db, $"SELECT * FROM read_csv('{csvFuera.Replace("\\", "/")}')"));
        Assert.Contains("Detalle:", exSql.Message);

        // la configuración queda bloqueada: no se puede reactivar el acceso externo
        var exSet = Assert.Throws<RuntimeError>(() => Ejecutar(db, "SET enable_external_access = true"));
        Assert.Contains("Detalle:", exSet.Message);

        // enlace simbólico dentro de la carpeta que apunta fuera: rechazado
        string enlace = Path.Combine(permitida, "enlace.csv");
        bool enlaceCreado = false;
        try
        {
            File.CreateSymbolicLink(enlace, csvFuera);
            enlaceCreado = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            enlaceCreado = false;
        }
        if (enlaceCreado)
        {
            var exEnlace = Assert.Throws<RuntimeError>(() => LeerCsv(db, S(enlace)));
            Assert.Contains("fuera de 'carpetasPermitidas'", exEnlace.Message);
        }
    }

    [Fact]
    public void CarpetasPermitidas_validacion_de_opcion()
    {
        var exListaVacia = Assert.Throws<RuntimeError>(() => Conectar(":memory:", D(("carpetasPermitidas", L()))));
        Assert.Contains("al menos un elemento", exListaVacia.Message);
        var exNoExiste = Assert.Throws<RuntimeError>(() => Conectar(":memory:", D(("carpetasPermitidas", L(S(Path.Combine(_raiz, "fantasma")))))));
        Assert.Contains("no existe", exNoExiste.Message);
    }

    [Fact]
    public void Checkpoint_en_memoria_y_en_archivo()
    {
        string ruta = Path.Combine(_raiz, "checkpoint.duckdb");
        string db = Conectar(ruta);
        Ejecutar(db, "CREATE TABLE t (a INTEGER)");
        Ejecutar(db, "INSERT INTO t VALUES (1)");
        Assert.True(Log(DuckLDBPlugin.Checkpoint(new List<LatinoObject> { S(db) })));
        Assert.True(Log(Cerrar(db)));

        string mem = Conectar();
        // En :memory: CHECKPOINT es una operación válida (no-op) o un error controlado; nunca debe romper la conexión.
        try
        {
            DuckLDBPlugin.Checkpoint(new List<LatinoObject> { S(mem) });
        }
        catch (RuntimeError)
        {
            // aceptable: el mensaje proviene de DuckDB y la conexión sigue usable
        }
        Assert.Equal(1, Num(Valor(mem, "SELECT 1")));
    }

    [Fact]
    public void Instalar_y_load_rechazados_por_seguridad()
    {
        string db = Conectar();
        var exInstall = Assert.Throws<RuntimeError>(() => Ejecutar(db, "INSTALL httpfs"));
        Assert.Contains("INSTALL está prohibida", exInstall.Message);

        var exLoad = Assert.Throws<RuntimeError>(() => Ejecutar(db, "LOAD httpfs"));
        Assert.Contains("LOAD está prohibida", exLoad.Message);
        Assert.Contains("Usa duckldb.cargarExtension()", exLoad.Message);
        Assert.DoesNotContain("Hito 2", exLoad.Message);

        var exConsultar = Assert.Throws<RuntimeError>(() => Consultar(db, "INSTALL httpfs"));
        Assert.Contains("INSTALL está prohibida", exConsultar.Message);

        // con comentarios y en minúsculas
        var exComentario = Assert.Throws<RuntimeError>(() => Ejecutar(db, "-- comentario\n  install httpfs"));
        Assert.Contains("INSTALL está prohibida", exComentario.Message);

        // sentencia múltiple: la segunda es INSTALL
        var exMultiple = Assert.Throws<RuntimeError>(() => Ejecutar(db, "SELECT 1; INSTALL httpfs"));
        Assert.Contains("INSTALL está prohibida", exMultiple.Message);

        // UPDATE EXTENSIONS también se rechaza
        var exUpdate = Assert.Throws<RuntimeError>(() => Ejecutar(db, "UPDATE EXTENSIONS"));
        Assert.Contains("prohibida", exUpdate.Message);

        // permitirDescargas=true no desactiva el rechazo de INSTALL/LOAD explícitos
        string db2 = Conectar(":memory:", D(("permitirDescargas", B(true))));
        Assert.True(Log(V(Dic(DuckLDBPlugin.Info(new List<LatinoObject> { S(db2) })), "permitirDescargas")));
        var exInstall2 = Assert.Throws<RuntimeError>(() => Ejecutar(db2, "INSTALL httpfs"));
        Assert.Contains("INSTALL está prohibida", exInstall2.Message);

        // LOAD como nombre de tabla no se confunde con la sentencia LOAD
        Ejecutar(db, "CREATE TABLE load (x INTEGER)");
        Ejecutar(db, "INSERT INTO load VALUES (9)");
        Assert.Equal(9, Num(Valor(db, "SELECT x FROM load")));
    }

    #endregion

    #region Consulta (10)

    [Fact]
    public void Ejecutar_devuelve_filas_afectadas_y_tipo()
    {
        string db = Conectar();
        var crear = Dic(Ejecutar(db, "CREATE TABLE t (id INTEGER, nombre VARCHAR)"));
        Assert.Equal(0, Num(V(crear, "filasAfectadas")));
        Assert.Equal("CREATE", Txt(V(crear, "tipo")));

        var ins = Dic(Ejecutar(db, "INSERT INTO t VALUES (?, ?)", L(N(1), S("Ana"))));
        Assert.Equal(1, Num(V(ins, "filasAfectadas")));
        Assert.Equal("INSERT", Txt(V(ins, "tipo")));

        // parámetros con nombre
        Ejecutar(db, "INSERT INTO t VALUES ($id, $nombre)", D(("id", N(2)), ("nombre", S("Luis"))));
        // parámetros con prefijo $
        Ejecutar(db, "INSERT INTO t VALUES ($id, $nombre)", D(("$id", N(3)), ("$nombre", S("Eva"))));

        Assert.Equal(3, Num(Valor(db, "SELECT count(*) FROM t")));
        Assert.Equal("Eva", Txt(Valor(db, "SELECT nombre FROM t WHERE id = ?", L(N(3)))));

        var paramsInvalidos = Assert.Throws<RuntimeError>(() => Ejecutar(db, "SELECT ?", S("no-lista")));
        Assert.Contains("lista o diccionario", paramsInvalidos.Message);
    }

    [Fact]
    public void Consultar_convierte_todos_los_tipos()
    {
        string db = Conectar();
        const string sql = """
            SELECT
                true AS b,
                CAST(42 AS TINYINT) AS ti,
                CAST(-32000 AS SMALLINT) AS si,
                CAST(123456 AS INTEGER) AS i,
                CAST(9007199254740991 AS BIGINT) AS big_ok,
                CAST(9007199254740993 AS BIGINT) AS big_grande,
                CAST(18446744073709551615 AS UBIGINT) AS ubig_grande,
                CAST(170141183460469231731687303715884105727 AS HUGEINT) AS huge,
                CAST(1.5 AS DOUBLE) AS d,
                CAST(123.45 AS DECIMAL(10,2)) AS dec_ok,
                CAST(12345678901234567890.1234567890 AS DECIMAL(30,10)) AS dec_grande,
                'niño con tilde: áéíóú' AS texto,
                DATE '2024-02-29' AS fecha,
                TIME '13:45:30.123456' AS hora,
                TIMESTAMP '2024-01-15 10:30:00' AS ts,
                INTERVAL '1 year 2 months 3 days 4 hours 5 minutes 6 seconds' AS iv,
                [1, 2, 3] AS lista,
                {'a': 1, 'b': 'x'} AS estructura,
                MAP {'k1': 10, 'k2': 20} AS mapa,
                from_hex('414243') AS blob,
                uuid '550e8400-e29b-41d4-a716-446655440000' AS uid,
                NULL::INTEGER AS nada
            """;
        var fila = Dic(ConsultarUno(db, sql));

        Assert.True(Log(V(fila, "b")));
        Assert.Equal(42, Num(V(fila, "ti")));
        Assert.Equal(-32000, Num(V(fila, "si")));
        Assert.Equal(123456, Num(V(fila, "i")));
        Assert.Equal(9007199254740991d, Num(V(fila, "big_ok")));
        Assert.Equal("9007199254740993", Txt(V(fila, "big_grande")));
        Assert.Equal("18446744073709551615", Txt(V(fila, "ubig_grande")));
        Assert.Equal("170141183460469231731687303715884105727", Txt(V(fila, "huge")));
        Assert.Equal(1.5, Num(V(fila, "d")), 6);
        Assert.Equal(123.45, Num(V(fila, "dec_ok")), 6);
        Assert.Equal("12345678901234567890.1234567890", Txt(V(fila, "dec_grande")));
        Assert.Equal("niño con tilde: áéíóú", Txt(V(fila, "texto")));
        Assert.Equal("2024-02-29", Txt(V(fila, "fecha")));
        Assert.Equal("13:45:30.123456", Txt(V(fila, "hora")));
        Assert.Equal("2024-01-15T10:30:00", Txt(V(fila, "ts")));

        var intervalo = Dic(V(fila, "iv"));
        Assert.Equal(14, Num(V(intervalo, "meses")));
        Assert.Equal(3, Num(V(intervalo, "dias")));
        Assert.Equal((4 * 3600 + 5 * 60 + 6) * 1_000_000d, Num(V(intervalo, "microsegundos")));

        var lista = Elems(V(fila, "lista"));
        Assert.Equal(new[] { 1d, 2d, 3d }, lista.Select(Num).ToArray());

        var estructura = Dic(V(fila, "estructura"));
        Assert.Equal(1, Num(V(estructura, "a")));
        Assert.Equal("x", Txt(V(estructura, "b")));

        var mapa = Dic(V(fila, "mapa"));
        Assert.Equal(10, Num(V(mapa, "k1")));
        Assert.Equal(20, Num(V(mapa, "k2")));

        Assert.Equal("QUJD", Txt(V(fila, "blob")));
        Assert.Equal("550e8400-e29b-41d4-a716-446655440000", Txt(V(fila, "uid")));
        Assert.True(EsNuloLatino(V(fila, "nada")));
    }

    [Fact]
    public void Consultar_columnas_duplicadas_se_renombran()
    {
        string db = Conectar();
        var fila = Dic(ConsultarUno(db, "SELECT 1 AS a, 2 AS a, 3 AS a, 4 AS b"));
        Assert.Equal(1, Num(V(fila, "a")));
        Assert.Equal(2, Num(V(fila, "a_1")));
        Assert.Equal(3, Num(V(fila, "a_2")));
        Assert.Equal(4, Num(V(fila, "b")));
    }

    [Fact]
    public void Consultar_parametros_posicionales_y_nombrados()
    {
        string db = Conectar();
        Assert.Equal(5, Num(Valor(db, "SELECT ? + ?", L(N(2), N(3)))));
        Assert.Equal(42, Num(Valor(db, "SELECT $x * 2", D(("x", N(21))))));
        Assert.Equal("ñandú", Txt(Valor(db, "SELECT $t", D(("t", S("ñandú"))))));
        var filas = Elems(Consultar(db, "SELECT ? AS v", L(B(true))));
        Assert.True(Log(V(Dic(filas[0]), "v")));
        var filasNulas = Elems(Consultar(db, "SELECT ? AS v", L(LatinoNull.Instance)));
        Assert.True(EsNuloLatino(V(Dic(filasNulas[0]), "v")));
        // lista como parámetro
        var conLista = Elems(Consultar(db, "SELECT ? AS v", L(L(N(1), N(2), N(3)))));
        Assert.Equal(new[] { 1d, 2d, 3d }, Elems(V(Dic(conLista[0]), "v")).Select(Num).ToArray());
    }

    [Fact]
    public void ConsultarUno_y_valor_borde()
    {
        string db = Conectar();
        Assert.True(EsNuloLatino(ConsultarUno(db, "SELECT 1 AS a WHERE false")));
        Assert.True(EsNuloLatino(Valor(db, "SELECT 1 WHERE false")));
        Assert.True(EsNuloLatino(Valor(db, "SELECT NULL")));
        var uno = Dic(ConsultarUno(db, "SELECT 10 AS a, 20 AS b UNION ALL SELECT 30, 40"));
        Assert.Equal(10, Num(V(uno, "a")));
        Assert.Equal(20, Num(V(uno, "b")));
        Assert.Equal(7, Num(Valor(db, "SELECT 7 AS unico")));
    }

    [Fact]
    public void ConsultarColumnas_devuelve_resultado_por_columnas()
    {
        string db = Conectar();
        var res = Dic(ConsultarColumnas(db, "SELECT range AS n, range * 10 AS diez FROM range(3)"));
        Assert.Equal(new[] { 0d, 1d, 2d }, Elems(V(res, "n")).Select(Num).ToArray());
        Assert.Equal(new[] { 0d, 10d, 20d }, Elems(V(res, "diez")).Select(Num).ToArray());
    }

    [Fact]
    public void MaxFilas_por_defecto_y_personalizado()
    {
        string db = Conectar();
        var ex = Assert.Throws<RuntimeError>(() => Consultar(db, "SELECT range AS n FROM range(3)", null, D(("maxFilas", N(2)))));
        Assert.Contains("maxFilas (2", ex.Message);

        var exacto = Elems(Consultar(db, "SELECT range AS n FROM range(3)", null, D(("maxFilas", N(3)))));
        Assert.Equal(3, exacto.Count);

        var sinLimite = Elems(Consultar(db, "SELECT range AS n FROM range(1000)", null, D(("maxFilas", N(0)))));
        Assert.Equal(1000, sinLimite.Count);

        var exDefecto = Assert.Throws<RuntimeError>(() => Consultar(db, "SELECT range AS n FROM range(100001)"));
        Assert.Contains("maxFilas (100000", exDefecto.Message);

        var exNegativo = Assert.Throws<RuntimeError>(() => Consultar(db, "SELECT 1", null, D(("maxFilas", N(-1)))));
        Assert.Contains("mayor o igual que 0", exNegativo.Message);
    }

    [Fact]
    public void TiempoLimiteMs_interrumpe_y_deja_la_conexion_usable()
    {
        string db = Conectar();
        var ex = Assert.Throws<RuntimeError>(() => Consultar(db,
            "SELECT count(*) FROM range(100000000) a, range(100) b",
            null, D(("tiempoLimiteMs", N(150)))));
        Assert.Contains("tiempo límite", ex.Message);
        Assert.Contains("150 ms", ex.Message);

        // la conexión sigue usable
        Assert.Equal(123, Num(Valor(db, "SELECT 123")));
        Assert.Single(Elems(Consultar(db, "SELECT 1 AS x")));
    }

    [Fact]
    public void Explicar_describir_y_resumir()
    {
        string db = Conectar();
        Ejecutar(db, "CREATE TABLE nums (n INTEGER, s VARCHAR)");
        Ejecutar(db, "INSERT INTO nums VALUES (1, 'a'), (2, 'b'), (NULL, 'c')");

        var plan = Dic(DuckLDBPlugin.Explicar(new List<LatinoObject> { S(db), S("SELECT * FROM nums WHERE n > 1") }));
        Assert.False(EsNuloLatino(V(plan, "logico")));
        Assert.False(EsNuloLatino(V(plan, "fisico")));
        Assert.Contains("nums", Txt(V(plan, "logico")));
        Assert.True(Txt(V(plan, "fisico")).Length > 20);

        var desc = Elems(DuckLDBPlugin.Describir(new List<LatinoObject> { S(db), S("SELECT n, s FROM nums") }));
        Assert.Equal(2, desc.Count);
        Assert.Equal("n", Txt(V(Dic(desc[0]), "nombre")));
        Assert.Equal("INTEGER", Txt(V(Dic(desc[0]), "tipo")));
        Assert.True(Log(V(Dic(desc[0]), "permiteNulos")));
        Assert.Equal("s", Txt(V(Dic(desc[1]), "nombre")));
        Assert.Equal("VARCHAR", Txt(V(Dic(desc[1]), "tipo")));

        var resumen = Elems(DuckLDBPlugin.Resumir(new List<LatinoObject> { S(db), S("SELECT * FROM nums") }));
        Assert.Equal(2, resumen.Count);
        var filaN = Dic(resumen.First(r => Txt(V(Dic(r), "column_name")) == "n"));
        Assert.Equal(3, Num(V(filaN, "count")));
        // SUMMARIZE entrega min/max como texto en DuckDB 2.x
        Assert.Equal("1", Txt(V(filaN, "min")));
        Assert.Equal("2", Txt(V(filaN, "max")));

        // INSTALL dentro de EXPLAIN/DESCRIBE también se rechaza
        Assert.Contains("prohibida", Assert.Throws<RuntimeError>(() => DuckLDBPlugin.Explicar(new List<LatinoObject> { S(db), S("INSTALL httpfs") })).Message);
        Assert.Contains("prohibida", Assert.Throws<RuntimeError>(() => DuckLDBPlugin.Describir(new List<LatinoObject> { S(db), S("INSTALL httpfs") })).Message);
    }

    [Fact]
    public void Recorrer_por_fila_y_detencion_temprana()
    {
        string db = Conectar();
        var vistos = new List<double>();
        var indices = new List<double>();
        var funcion = Funcion(args =>
        {
            var fila = Dic(args[0]);
            vistos.Add(Num(V(fila, "n")));
            indices.Add(Num(args[1]));
            return new LatinoBoolean(vistos.Count < 3);
        });
        var resultado = DuckLDBPlugin.Recorrer(null!, new List<LatinoObject>
        {
            S(db), S("SELECT range AS n FROM range(10)"), funcion
        });
        Assert.Equal(3, Num(resultado));
        Assert.Equal(new[] { 0d, 1d, 2d }, vistos.ToArray());
        Assert.Equal(new[] { 0d, 1d, 2d }, indices.ToArray());
    }

    [Fact]
    public void Recorrer_por_lote_y_detencion_temprana()
    {
        string db = Conectar();
        var lotes = new List<int>();
        var funcion = Funcion(args =>
        {
            var lote = Elems(args[0]);
            lotes.Add(lote.Count);
            Assert.Equal(lotes.Count - 1, Num(args[1]));
            return new LatinoBoolean(lotes.Count < 2);
        });
        var resultado = DuckLDBPlugin.Recorrer(null!, new List<LatinoObject>
        {
            S(db), S("SELECT range AS n FROM range(5)"), funcion, LatinoNull.Instance, D(("lote", N(2)))
        });
        Assert.Equal(4, Num(resultado));
        Assert.Equal(new[] { 2, 2 }, lotes.ToArray());
    }

    [Fact]
    public void Recorrer_lote_incompleto_y_maxFilas()
    {
        string db = Conectar();
        var lotes = new List<int>();
        var funcion = Funcion(args =>
        {
            lotes.Add(Elems(args[0]).Count);
            return new LatinoBoolean(true);
        });
        var resultado = DuckLDBPlugin.Recorrer(null!, new List<LatinoObject>
        {
            S(db), S("SELECT range AS n FROM range(5)"), funcion, LatinoNull.Instance, D(("lote", N(2)))
        });
        Assert.Equal(5, Num(resultado));
        Assert.Equal(new[] { 2, 2, 1 }, lotes.ToArray());

        var ex = Assert.Throws<RuntimeError>(() => DuckLDBPlugin.Recorrer(null!, new List<LatinoObject>
        {
            S(db), S("SELECT range AS n FROM range(5)"), funcion, LatinoNull.Instance, D(("maxFilas", N(3)), ("lote", N(2)))
        }));
        Assert.Contains("maxFilas (3", ex.Message);

        var exFuncion = Assert.Throws<RuntimeError>(() => DuckLDBPlugin.Recorrer(null!, new List<LatinoObject> { S(db), S("SELECT 1"), S("no") }));
        Assert.Contains("'funcion' debe ser funcion", exFuncion.Message);
    }

    [Fact]
    public void Transaccion_commit_rollback_y_rechazo_de_anidacion()
    {
        string db = Conectar();
        Ejecutar(db, "CREATE TABLE t (a INTEGER)");

        var commit = FuncionInterp((_, args) =>
        {
            string id = Txt(args[0]);
            Ejecutar(id, "INSERT INTO t VALUES (1)");
            Ejecutar(id, "INSERT INTO t VALUES (2)");
            return S("hecho");
        });
        Assert.Equal("hecho", Txt(DuckLDBPlugin.Transaccion(null!, new List<LatinoObject> { S(db), commit })));
        Assert.Equal(2, Num(Valor(db, "SELECT count(*) FROM t")));

        var rollback = FuncionInterp((_, args) =>
        {
            string id = Txt(args[0]);
            Ejecutar(id, "INSERT INTO t VALUES (3)");
            throw new RuntimeError(null!, "fallo simulado");
        });
        var ex = Assert.Throws<RuntimeError>(() => DuckLDBPlugin.Transaccion(null!, new List<LatinoObject> { S(db), rollback }));
        Assert.Contains("fallo simulado", ex.Message);
        Assert.Equal(2, Num(Valor(db, "SELECT count(*) FROM t")));

        // anidación rechazada
        var anidada = FuncionInterp((interp, args) =>
        {
            string id = Txt(args[0]);
            return DuckLDBPlugin.Transaccion(interp, new List<LatinoObject> { S(id), commit });
        });
        var exAnidada = Assert.Throws<RuntimeError>(() => DuckLDBPlugin.Transaccion(null!, new List<LatinoObject> { S(db), anidada }));
        Assert.Contains("anidadas", exAnidada.Message);
        Assert.Equal(2, Num(Valor(db, "SELECT count(*) FROM t")));

        // tras el rollback la conexión sigue usable y sin transacción activa
        Assert.False(Log(V(Dic(DuckLDBPlugin.Info(new List<LatinoObject> { S(db) })), "enTransaccion")));
    }

    #endregion

    #region Datos (6)

    [Fact]
    public void CrearTabla_infiere_esquema_y_datos()
    {
        string db = Conectar();
        var filas = L(
            D(("id", N(1)), ("nombre", S("Ana Ñandú")), ("activo", B(true)), ("monto", N(10.5)), ("etiquetas", L(S("a"), S("b"))), ("meta", D(("x", N(1))))),
            D(("id", N(2)), ("nombre", S("Luis")), ("activo", B(false)), ("monto", N(20)), ("etiquetas", L()), ("meta", D(("x", N(2)), ("y", S("z")))), ("nota", S("sólo en la fila 2"))));
        Assert.Equal(2, Num(DuckLDBPlugin.CrearTabla(new List<LatinoObject> { S(db), S("personas"), filas })));

        Assert.True(Log(DuckLDBPlugin.ExisteTabla(new List<LatinoObject> { S(db), S("personas") })));
        var cols = Elems(DuckLDBPlugin.Columnas(new List<LatinoObject> { S(db), S("personas") }));
        var tipos = cols.Select(c => Txt(V(Dic(c), "nombre")) + ":" + Txt(V(Dic(c), "tipo"))).ToList();
        Assert.Contains("id:BIGINT", tipos);
        Assert.Contains("nombre:VARCHAR", tipos);
        Assert.Contains("activo:BOOLEAN", tipos);
        Assert.Contains("monto:DOUBLE", tipos);
        Assert.Contains("etiquetas:VARCHAR[]", tipos);
        Assert.Contains("nota:VARCHAR", tipos);
        Assert.Contains(tipos, t => t.StartsWith("meta:STRUCT("));

        var fila1 = Dic(ConsultarUno(db, "SELECT * FROM personas WHERE id = 1"));
        Assert.Equal("Ana Ñandú", Txt(V(fila1, "nombre")));
        Assert.True(Log(V(fila1, "activo")));
        Assert.Equal(10.5, Num(V(fila1, "monto")), 6);
        Assert.Equal(new[] { "a", "b" }, Elems(V(fila1, "etiquetas")).Select(Txt).ToArray());
        Assert.Equal(1, Num(V(Dic(V(fila1, "meta")), "x")));
        Assert.True(EsNuloLatino(V(fila1, "nota")));

        var fila2 = Dic(ConsultarUno(db, "SELECT * FROM personas WHERE id = 2"));
        Assert.Equal("sólo en la fila 2", Txt(V(fila2, "nota")));
        Assert.Equal("z", Txt(V(Dic(V(fila2, "meta")), "y")));
        Assert.Equal(2, Num(V(Dic(V(fila2, "meta")), "x")));
    }

    [Fact]
    public void CrearTabla_con_esquema_explicito_y_tipos()
    {
        string db = Conectar();
        var esquema = D(
            ("id", S("BIGINT")),
            ("precio", S("DECIMAL(12,2)")),
            ("fecha", S("DATE")),
            ("hora", S("TIME")),
            ("ts", S("TIMESTAMP")),
            ("datos", S("BLOB")),
            ("uid", S("UUID")),
            ("lista", S("BIGINT[]")),
            ("activo", S("BOOLEAN")),
            ("nota", S("VARCHAR")));
        var filas = L(
            D(("id", N(1)), ("precio", N(19.99)), ("fecha", S("2024-03-01")), ("hora", S("08:15:00")),
              ("ts", S("2024-03-01T08:15:00")), ("datos", S("QUJD")), ("uid", S("550e8400-e29b-41d4-a716-446655440000")),
              ("lista", L(N(1), N(2))), ("activo", B(true)), ("nota", S("ñ"))),
            D(("id", S("9007199254740993")), ("precio", S("1000000000.55")), ("fecha", S("2024-12-31")), ("hora", S("23:59:59")),
              ("ts", S("2024-12-31T23:59:59")), ("datos", S("QUJD")), ("uid", S("550e8400-e29b-41d4-a716-446655440000")),
              ("lista", L()), ("activo", B(false)), ("nota", LatinoNull.Instance)));

        Assert.Equal(2, Num(DuckLDBPlugin.CrearTabla(new List<LatinoObject> { S(db), S("tipos"), filas, esquema })));
        var cols = Elems(DuckLDBPlugin.Columnas(new List<LatinoObject> { S(db), S("tipos") }));
        Assert.Equal("DECIMAL(12,2)", Txt(V(Dic(cols[1]), "tipo")));

        var fila = Dic(ConsultarUno(db, "SELECT * FROM tipos WHERE id = 1"));
        Assert.Equal(19.99, Num(V(fila, "precio")), 6);
        Assert.Equal("2024-03-01", Txt(V(fila, "fecha")));
        Assert.Equal("08:15:00", Txt(V(fila, "hora")));
        Assert.Equal("2024-03-01T08:15:00", Txt(V(fila, "ts")));
        Assert.Equal("QUJD", Txt(V(fila, "datos")));
        Assert.Equal("550e8400-e29b-41d4-a716-446655440000", Txt(V(fila, "uid")));
        Assert.Equal(new[] { 1d, 2d }, Elems(V(fila, "lista")).Select(Num).ToArray());
        Assert.True(Log(V(fila, "activo")));
        Assert.Equal("ñ", Txt(V(fila, "nota")));

        var fila2 = Dic(ConsultarUno(db, "SELECT * FROM tipos WHERE id = 9007199254740993"));
        Assert.Equal("9007199254740993", Txt(V(fila2, "id")));
        Assert.Empty(Elems(V(fila2, "lista")));
        Assert.True(EsNuloLatino(V(fila2, "nota")));
    }

    [Fact]
    public void CrearTabla_errores_de_validacion()
    {
        string db = Conectar();
        // tipos mixtos sin esquema
        var exMixto = Assert.Throws<RuntimeError>(() => DuckLDBPlugin.CrearTabla(new List<LatinoObject>
        {
            S(db), S("mixta"), L(D(("a", N(1))), D(("a", S("texto"))))
        }));
        Assert.Contains("tipos mixtos", exMixto.Message);

        // columna desconocida respecto al esquema
        var exColumna = Assert.Throws<RuntimeError>(() => DuckLDBPlugin.CrearTabla(new List<LatinoObject>
        {
            S(db), S("t"), L(D(("a", N(1)), ("b", N(2)))), D(("a", S("BIGINT")))
        }));
        Assert.Contains("columna desconocida 'b'", exColumna.Message);

        // tabla duplicada
        DuckLDBPlugin.CrearTabla(new List<LatinoObject> { S(db), S("dup"), L(D(("a", N(1)))) });
        var exDup = Assert.Throws<RuntimeError>(() => DuckLDBPlugin.CrearTabla(new List<LatinoObject> { S(db), S("dup"), L(D(("a", N(1)))) }));
        Assert.Contains("Detalle:", exDup.Message);

        // error de conversión en una fila: no debe quedar la tabla creada (rollback)
        var exConv = Assert.Throws<RuntimeError>(() => DuckLDBPlugin.CrearTabla(new List<LatinoObject>
        {
            S(db), S("rollback_t"), L(D(("a", S("no-numero")))), D(("a", S("BIGINT")))
        }));
        Assert.Contains("fila 0", exConv.Message);
        Assert.False(Log(DuckLDBPlugin.ExisteTabla(new List<LatinoObject> { S(db), S("rollback_t") })));

        // esquema vacío
        Assert.Contains("al menos una columna", Assert.Throws<RuntimeError>(() => DuckLDBPlugin.CrearTabla(new List<LatinoObject> { S(db), S("vacia"), L(), D() })).Message);
    }

    [Fact]
    public void Insertar_y_columnas_desconocidas()
    {
        string db = Conectar();
        Ejecutar(db, "CREATE TABLE t (id BIGINT, nombre VARCHAR, monto DECIMAL(10,2), fecha DATE)");
        Assert.Equal(1, Num(DuckLDBPlugin.Insertar(new List<LatinoObject>
        {
            S(db), S("t"), D(("id", N(1)), ("nombre", S("Ana")), ("monto", S("12.50")), ("fecha", S("2024-05-01")))
        })));
        // columnas omitidas quedan nulas; nombres de columna sin distinguir mayúsculas
        DuckLDBPlugin.Insertar(new List<LatinoObject> { S(db), S("T"), D(("ID", N(2))) });
        var fila = Dic(ConsultarUno(db, "SELECT * FROM t WHERE id = 1"));
        Assert.Equal("Ana", Txt(V(fila, "nombre")));
        Assert.Equal(12.5, Num(V(fila, "monto")), 6);
        Assert.Equal("2024-05-01", Txt(V(fila, "fecha")));
        Assert.True(EsNuloLatino(V(Dic(ConsultarUno(db, "SELECT * FROM t WHERE id = 2")), "nombre")));

        var ex = Assert.Throws<RuntimeError>(() => DuckLDBPlugin.Insertar(new List<LatinoObject> { S(db), S("t"), D(("inexistente", N(1))) }));
        Assert.Contains("no existe en la tabla", ex.Message);

        var exVacia = Assert.Throws<RuntimeError>(() => DuckLDBPlugin.Insertar(new List<LatinoObject> { S(db), S("t"), D() }));
        Assert.Contains("no puede estar vacía", exVacia.Message);
    }

    [Fact]
    public void InsertarVarios_con_appender_y_rollback()
    {
        string db = Conectar();
        DuckLDBPlugin.CrearTabla(new List<LatinoObject>
        {
            S(db), S("ventas"), L(),
            D(("id", S("BIGINT")), ("cliente", S("VARCHAR")), ("activo", S("BOOLEAN")), ("monto", S("DOUBLE")),
              ("fecha", S("DATE")), ("etiquetas", S("VARCHAR[]")))
        });

        var filas = new List<LatinoObject>();
        for (int i = 0; i < 500; i++)
        {
            filas.Add(D(
                ("id", N(i)),
                ("cliente", S("Cliente ñ " + i)),
                ("activo", B(i % 2 == 0)),
                ("monto", N(i * 1.5)),
                ("fecha", S("2024-01-15")),
                ("etiquetas", L(S("a"), S("b")))));
        }
        filas.Add(D(("id", N(500)), ("cliente", LatinoNull.Instance), ("activo", B(false)), ("monto", N(0)), ("fecha", LatinoNull.Instance), ("etiquetas", L())));

        Assert.Equal(501, Num(DuckLDBPlugin.InsertarVarios(new List<LatinoObject> { S(db), S("ventas"), L(filas.ToArray()) })));
        Assert.Equal(501, Num(Valor(db, "SELECT count(*) FROM ventas")));
        var primera = Dic(ConsultarUno(db, "SELECT * FROM ventas WHERE id = 10"));
        Assert.Equal("Cliente ñ 10", Txt(V(primera, "cliente")));
        Assert.True(Log(V(primera, "activo")));
        Assert.Equal(15, Num(V(primera, "monto")), 6);
        Assert.Equal("2024-01-15", Txt(V(primera, "fecha")));
        Assert.Equal(new[] { "a", "b" }, Elems(V(primera, "etiquetas")).Select(Txt).ToArray());

        // Rollback: la fila 2 tiene un valor inválido para BIGINT
        var malas = L(
            D(("id", N(1)), ("cliente", S("ok"))),
            D(("id", S("no-numero")), ("cliente", S("mala"))),
            D(("id", N(3)), ("cliente", S("ok"))));
        var ex = Assert.Throws<RuntimeError>(() => DuckLDBPlugin.InsertarVarios(new List<LatinoObject> { S(db), S("ventas"), malas }));
        Assert.Contains("fila 1", ex.Message);
        Assert.Contains("revirtió", ex.Message);
        Assert.Equal(501, Num(Valor(db, "SELECT count(*) FROM ventas")));

        // columna desconocida
        var exCol = Assert.Throws<RuntimeError>(() => DuckLDBPlugin.InsertarVarios(new List<LatinoObject>
        {
            S(db), S("ventas"), L(D(("id", N(1)), ("fantasma", S("x"))))
        }));
        Assert.Contains("columna desconocida 'fantasma'", exCol.Message);

        // lista vacía
        Assert.Contains("no puede estar vacía", Assert.Throws<RuntimeError>(() => DuckLDBPlugin.InsertarVarios(new List<LatinoObject> { S(db), S("ventas"), L() })).Message);
    }

    [Fact]
    public void InsertarVarios_tabla_inexistente()
    {
        string db = Conectar();
        var ex = Assert.Throws<RuntimeError>(() => DuckLDBPlugin.InsertarVarios(new List<LatinoObject> { S(db), S("no_existe"), L(D(("a", N(1)))) }));
        Assert.Contains("Detalle:", ex.Message);
    }

    [Fact]
    public void Tablas_columnas_y_existeTabla()
    {
        string db = Conectar();
        Ejecutar(db, "CREATE TABLE zeta (a INTEGER)");
        Ejecutar(db, "CREATE TABLE alfa (id BIGINT NOT NULL, nombre VARCHAR DEFAULT 'x')");
        Ejecutar(db, "CREATE VIEW vista AS SELECT * FROM alfa");

        var tablas = Elems(DuckLDBPlugin.Tablas(new List<LatinoObject> { S(db) })).Select(Txt).ToList();
        Assert.Equal(new[] { "alfa", "vista", "zeta" }, tablas.ToArray());

        Assert.True(Log(DuckLDBPlugin.ExisteTabla(new List<LatinoObject> { S(db), S("ALFA") })));
        Assert.True(Log(DuckLDBPlugin.ExisteTabla(new List<LatinoObject> { S(db), S("vista") })));
        Assert.False(Log(DuckLDBPlugin.ExisteTabla(new List<LatinoObject> { S(db), S("no_existe") })));

        var cols = Elems(DuckLDBPlugin.Columnas(new List<LatinoObject> { S(db), S("alfa") }));
        Assert.Equal(2, cols.Count);
        var id = Dic(cols[0]);
        Assert.Equal("id", Txt(V(id, "nombre")));
        Assert.Equal("BIGINT", Txt(V(id, "tipo")));
        Assert.False(Log(V(id, "permiteNulos")));
        var nombre = Dic(cols[1]);
        Assert.Equal("VARCHAR", Txt(V(nombre, "tipo")));
        Assert.Equal("'x'", Txt(V(nombre, "porDefecto")));

        var ex = Assert.Throws<RuntimeError>(() => DuckLDBPlugin.Columnas(new List<LatinoObject> { S(db), S("no_existe") }));
        Assert.Contains("no existe", ex.Message);
    }

    [Fact]
    public void Identificadores_con_espacios_y_comillas()
    {
        string db = Conectar();
        Assert.Equal(1, Num(DuckLDBPlugin.CrearTabla(new List<LatinoObject> { S(db), S("mis datos"), L(D(("a b", N(1)))) })));
        Assert.True(Log(DuckLDBPlugin.ExisteTabla(new List<LatinoObject> { S(db), S("mis datos") })));
        Assert.Equal(1, Num(Valor(db, "SELECT \"a b\" FROM \"mis datos\"")));
        DuckLDBPlugin.Insertar(new List<LatinoObject> { S(db), S("mis datos"), D(("a b", N(2))) });
        Assert.Equal(2, Num(Valor(db, "SELECT count(*) FROM \"mis datos\"")));

        Assert.Equal(1, Num(DuckLDBPlugin.CrearTabla(new List<LatinoObject> { S(db), S("raro\"nombre"), L(D(("x", N(5)))) })));
        Assert.True(Log(DuckLDBPlugin.ExisteTabla(new List<LatinoObject> { S(db), S("raro\"nombre") })));

        var exNula = Assert.Throws<RuntimeError>(() => DuckLDBPlugin.CrearTabla(new List<LatinoObject> { S(db), S("a\u0000b"), L(D(("x", N(1)))) }));
        Assert.Contains("carácter nulo", exNula.Message);
    }

    #endregion

    #region Archivos (7)

    private string CrearTablaMuestra(string db)
    {
        Ejecutar(db, "CREATE TABLE muestra (id BIGINT, nombre VARCHAR, monto DOUBLE, activo BOOLEAN, fecha DATE)");
        Ejecutar(db, "INSERT INTO muestra VALUES (1, 'Ana Ñandú', 10.5, true, DATE '2024-01-15'), " +
                     "(2, 'José Pérez', NULL, false, DATE '2024-02-29'), " +
                     "(3, NULL, 30.25, NULL, NULL)");
        return "SELECT id, nombre, monto, activo, fecha FROM muestra ORDER BY id";
    }

    [Fact]
    public void Csv_ida_y_vuelta_utf8()
    {
        string db = Conectar();
        string consulta = CrearTablaMuestra(db);
        string ruta = Path.Combine(_raiz, "muestra.csv");

        var res = Dic(Exportar(db, consulta, ruta));
        Assert.Equal(Path.GetFullPath(ruta), Txt(V(res, "ruta")));
        Assert.Equal("csv", Txt(V(res, "formato")));
        Assert.Equal(3, Num(V(res, "filas")));
        Assert.True(File.Exists(ruta));

        var filas = Elems(LeerCsv(db, S(ruta)));
        Assert.Equal(3, filas.Count);
        var f1 = Dic(filas[0]);
        Assert.Equal(1, Num(V(f1, "id")));
        Assert.Equal("Ana Ñandú", Txt(V(f1, "nombre")));
        Assert.Equal(10.5, Num(V(f1, "monto")), 6);
        Assert.True(Log(V(f1, "activo")));
        Assert.Equal("2024-01-15", Txt(V(f1, "fecha")));
        var f2 = Dic(filas[1]);
        Assert.True(EsNuloLatino(V(f2, "monto")));
        var f3 = Dic(filas[2]);
        Assert.True(EsNuloLatino(V(f3, "nombre")));
        Assert.True(EsNuloLatino(V(f3, "activo")));

        // la exportación es atómica: no quedan temporales junto al destino
        Assert.DoesNotContain(Directory.GetFiles(_raiz), f => Path.GetFileName(f).Contains(".tmp-"));
    }

    [Fact]
    public void Csv_latin1_con_separador_punto_y_coma()
    {
        string db = Conectar();
        string consulta = CrearTablaMuestra(db);
        string ruta = Path.Combine(_raiz, "latin1.csv");

        var res = Dic(Exportar(db, consulta, ruta, D(("delimitador", S(";")), ("codificacion", S("latin-1")))));
        Assert.Equal(3, Num(V(res, "filas")));

        byte[] bytes = File.ReadAllBytes(ruta);
        // 'Ñ' en latin-1 es 0xD1 y 'ú' es 0xFA; la secuencia no es UTF-8 válida; el separador ';' debe estar presente
        Assert.Contains((byte)0xD1, bytes);
        Assert.Contains((byte)0xFA, bytes);
        Assert.Throws<DecoderFallbackException>(() => new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes));
        Assert.Contains(";", Encoding.Latin1.GetString(bytes));

        var filas = Elems(LeerCsv(db, S(ruta), D(("delimitador", S(";")), ("codificacion", S("latin-1")))));
        Assert.Equal(3, filas.Count);
        Assert.Equal("Ana Ñandú", Txt(V(Dic(filas[0]), "nombre")));
        Assert.Equal("José Pérez", Txt(V(Dic(filas[1]), "nombre")));

        // leerlo como UTF-8 debe fallar o dar distinto (demuestra que la codificación importa)
        var ex = Assert.Throws<RuntimeError>(() => LeerCsv(db, S(ruta), D(("delimitador", S(";")))));
        Assert.Contains("Detalle:", ex.Message);
    }

    [Fact]
    public void Csv_sin_encabezado_columnas_explicitas_y_nulos()
    {
        string ruta = Path.Combine(_raiz, "sin_encabezado.csv");
        File.WriteAllText(ruta, "1;uno;NA\r\n2;dos;x\r\n", new UTF8Encoding(false));
        string db = Conectar();
        var filas = Elems(LeerCsv(db, S(ruta), D(
            ("delimitador", S(";")),
            ("encabezado", B(false)),
            ("nulos", S("NA")),
            ("columnas", D(("id", S("BIGINT")), ("nombre", S("VARCHAR")), ("nota", S("VARCHAR")))))));
        Assert.Equal(2, filas.Count);
        var f0 = Dic(filas[0]);
        Assert.Equal(1, Num(V(f0, "id")));
        Assert.Equal("uno", Txt(V(f0, "nombre")));
        Assert.True(EsNuloLatino(V(f0, "nota")));
    }

    [Fact]
    public void LeerCsv_con_glob_y_lista_de_rutas()
    {
        string db = Conectar();
        string consulta = CrearTablaMuestra(db);
        string ruta1 = Path.Combine(_raiz, "parte1.csv");
        string ruta2 = Path.Combine(_raiz, "parte2.csv");
        Exportar(db, consulta + " LIMIT 2", ruta1);
        Exportar(db, consulta + " LIMIT 1 OFFSET 2", ruta2);

        var porGlob = Elems(LeerCsv(db, S(Path.Combine(_raiz, "parte*.csv"))));
        Assert.Equal(3, porGlob.Count);
        var porLista = Elems(LeerCsv(db, L(S(ruta1), S(ruta2))));
        Assert.Equal(3, porLista.Count);

        var ex = Assert.Throws<RuntimeError>(() => LeerCsv(db, S(Path.Combine(_raiz, "no_existe.csv"))));
        Assert.Contains("Detalle:", ex.Message);
        Assert.Contains("No files found", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Parquet_ida_y_vuelta_e_infoParquet()
    {
        string db = Conectar();
        string consulta = CrearTablaMuestra(db);
        string ruta = Path.Combine(_raiz, "muestra.parquet");

        var res = Dic(Exportar(db, consulta, ruta));
        Assert.Equal("parquet", Txt(V(res, "formato")));
        Assert.Equal(3, Num(V(res, "filas")));
        Assert.True(File.Exists(ruta));

        var filas = Elems(LeerParquet(db, S(ruta)));
        Assert.Equal(3, filas.Count);
        var f2 = Dic(filas[1]);
        Assert.Equal("José Pérez", Txt(V(f2, "nombre")));
        Assert.Equal("2024-02-29", Txt(V(f2, "fecha")));
        Assert.True(EsNuloLatino(V(f2, "monto")));

        var info = Dic(DuckLDBPlugin.InfoParquet(new List<LatinoObject> { S(db), S(ruta) }));
        Assert.Equal(1, Num(V(info, "archivos")));
        Assert.Equal(3, Num(V(info, "filas")));
        Assert.True(Num(V(info, "gruposFila")) >= 1);
        Assert.False(EsNuloLatino(V(info, "creadoPor")));
        var columnas = Elems(V(info, "columnas"));
        Assert.Equal(new[] { "id", "nombre", "monto", "activo", "fecha" }, columnas.Select(c => Txt(V(Dic(c), "nombre"))).ToArray());
        Assert.Equal("BIGINT", Txt(V(Dic(columnas[0]), "tipoDuckDB")));
        Assert.Equal("VARCHAR", Txt(V(Dic(columnas[1]), "tipoDuckDB")));
        Assert.Equal("DATE", Txt(V(Dic(columnas[4]), "tipoDuckDB")));
    }

    [Fact]
    public void Parquet_particionado_y_sobrescritura()
    {
        string db = Conectar();
        Ejecutar(db, "CREATE TABLE ventas (region VARCHAR, anio INTEGER, monto DOUBLE)");
        Ejecutar(db, "INSERT INTO ventas VALUES ('norte', 2023, 10), ('norte', 2024, 20), ('sur', 2024, 30)");
        string carpeta = Path.Combine(_raiz, "particionado");

        var res = Dic(Exportar(db, "SELECT * FROM ventas", carpeta, D(("formato", S("parquet")), ("particionarPor", L(S("region"))))));
        Assert.Equal(3, Num(V(res, "filas")));
        Assert.True(Directory.Exists(carpeta));
        var archivos = Directory.GetFiles(carpeta, "*.parquet", SearchOption.AllDirectories);
        Assert.Equal(2, archivos.Length);

        // lectura del particionado con glob recursivo (las columnas de partición se reconstruyen)
        var filas = Elems(LeerParquet(db, S(Path.Combine(carpeta, "**", "*.parquet"))));
        Assert.Equal(3, filas.Count);
        Assert.Contains(filas, f => Txt(V(Dic(f), "region")) == "norte" && Num(V(Dic(f), "anio")) == 2024 && Num(V(Dic(f), "monto")) == 20);

        // sin sobrescribir: falla porque la carpeta tiene contenido
        var ex = Assert.Throws<RuntimeError>(() => Exportar(db, "SELECT * FROM ventas", carpeta, D(("formato", S("parquet")), ("particionarPor", L(S("region"))))));
        Assert.Contains("sobrescribir", ex.Message);

        // con sobrescribir: se reemplaza completamente
        var res2 = Dic(Exportar(db, "SELECT * FROM ventas WHERE region = 'sur'", carpeta, D(("formato", S("parquet")), ("particionarPor", L(S("region"))), ("sobrescribir", B(true)))));
        Assert.Equal(1, Num(V(res2, "filas")));
        Assert.Single(Directory.GetFiles(carpeta, "*.parquet", SearchOption.AllDirectories));

        var info = Dic(DuckLDBPlugin.InfoParquet(new List<LatinoObject> { S(db), S(Path.Combine(carpeta, "**", "*.parquet")) }));
        Assert.Equal(1, Num(V(info, "archivos")));
        Assert.Equal(1, Num(V(info, "filas")));
    }

    [Fact]
    public void Json_arreglo_y_ndjson_ida_y_vuelta()
    {
        string db = Conectar();
        string consulta = CrearTablaMuestra(db);
        string rutaArreglo = Path.Combine(_raiz, "muestra.json");
        string rutaNdjson = Path.Combine(_raiz, "muestra.ndjson");

        var resA = Dic(Exportar(db, consulta, rutaArreglo));
        Assert.Equal("json", Txt(V(resA, "formato")));
        string texto = File.ReadAllText(rutaArreglo, Encoding.UTF8);
        Assert.StartsWith("[", texto.TrimStart());
        Assert.Contains("Ñandú", texto);

        var filasA = Elems(LeerJson(db, S(rutaArreglo)));
        Assert.Equal(3, filasA.Count);
        Assert.Equal("Ana Ñandú", Txt(V(Dic(filasA[0]), "nombre")));
        Assert.True(EsNuloLatino(V(Dic(filasA[1]), "monto")));

        var resN = Dic(Exportar(db, consulta, rutaNdjson));
        Assert.Equal("ndjson", Txt(V(resN, "formato")));
        string[] lineas = File.ReadAllLines(rutaNdjson, Encoding.UTF8);
        Assert.Equal(3, lineas.Length);
        Assert.All(lineas, l => Assert.StartsWith("{", l.TrimStart()));

        var filasN = Elems(LeerJson(db, S(rutaNdjson)));
        Assert.Equal(3, filasN.Count);
        Assert.Equal("José Pérez", Txt(V(Dic(filasN[1]), "nombre")));

        // formatoJson explícito
        var filasExplicitas = Elems(LeerJson(db, S(rutaArreglo), D(("formatoJson", S("arreglo")))));
        Assert.Equal(3, filasExplicitas.Count);
        var filasNd = Elems(LeerJson(db, S(rutaNdjson), D(("formatoJson", S("ndjson")))));
        Assert.Equal(3, filasNd.Count);
    }

    [Fact]
    public void Importar_csv_parquet_y_json()
    {
        string db = Conectar();
        string consulta = CrearTablaMuestra(db);
        string csv = Path.Combine(_raiz, "imp.csv");
        string parquet = Path.Combine(_raiz, "imp.parquet");
        string json = Path.Combine(_raiz, "imp.json");
        Exportar(db, consulta, csv);
        Exportar(db, consulta, parquet);
        Exportar(db, consulta, json);

        Assert.Equal(3, Num(Importar(db, "desde_csv", S(csv))));
        Assert.Equal(3, Num(Importar(db, "desde_parquet", S(parquet))));
        Assert.Equal(3, Num(Importar(db, "desde_json", S(json))));
        Assert.Equal(3, Num(Valor(db, "SELECT count(*) FROM desde_csv")));
        Assert.Equal("Ana Ñandú", Txt(Valor(db, "SELECT nombre FROM desde_parquet WHERE id = 1")));
        Assert.Equal("José Pérez", Txt(Valor(db, "SELECT nombre FROM desde_json WHERE id = 2")));

        // tipo explícito y reemplazar
        Assert.Equal(3, Num(Importar(db, "desde_csv", S(csv), D(("reemplazar", B(true))))));
        var exDup = Assert.Throws<RuntimeError>(() => Importar(db, "desde_csv", S(csv)));
        Assert.Contains("Detalle:", exDup.Message);

        // tipo explícito para archivo con extensión no reconocida
        string sinExtension = Path.Combine(_raiz, "datos.bin");
        File.Copy(csv, sinExtension);
        Assert.Equal(3, Num(Importar(db, "desde_bin", S(sinExtension), D(("tipo", S("csv"))))));
    }

    [Fact]
    public void Convertir_entre_formatos_y_seguridad()
    {
        string db = Conectar();
        string consulta = CrearTablaMuestra(db);
        string csv = Path.Combine(_raiz, "conv.csv");
        string parquet = Path.Combine(_raiz, "conv.parquet");
        string json = Path.Combine(_raiz, "conv.ndjson");
        string csvFinal = Path.Combine(_raiz, "conv_final.csv");
        Exportar(db, consulta, csv);

        var r1 = Dic(Convertir(S(csv), parquet));
        Assert.Equal("csv", Txt(V(r1, "formatoOrigen")));
        Assert.Equal("parquet", Txt(V(r1, "formatoDestino")));
        Assert.Equal(3, Num(V(r1, "filas")));
        Assert.True(File.Exists(parquet));

        var r2 = Dic(Convertir(S(parquet), json));
        Assert.Equal(3, Num(V(r2, "filas")));
        Assert.Equal(3, Num(Valor(db, $"SELECT count(*) FROM read_json('{json.Replace("\\", "/")}')")));

        var r3 = Dic(Convertir(S(json), csvFinal, D(("delimitadorDestino", S(";")), ("codificacionDestino", S("latin-1")))));
        Assert.Equal(3, Num(V(r3, "filas")));
        Assert.Contains((byte)0xD1, File.ReadAllBytes(csvFinal));

        // sin sobrescribir falla
        var exExiste = Assert.Throws<RuntimeError>(() => Convertir(S(csv), parquet));
        Assert.Contains("sobrescribir", exExiste.Message);
        Assert.Equal(3, Num(V(Dic(Convertir(S(csv), parquet, D(("sobrescribir", B(true))))), "filas")));

        // carpetasPermitidas en convertir
        string permitida = Path.Combine(_raiz, "zona");
        Directory.CreateDirectory(permitida);
        string csvDentro = Path.Combine(permitida, "origen.csv");
        Exportar(db, consulta, csvDentro);
        string dentro = Path.Combine(permitida, "dentro.parquet");
        Assert.Equal(3, Num(V(Dic(Convertir(S(csvDentro), dentro, D(("carpetasPermitidas", L(S(permitida)))))), "filas")));
        Assert.True(File.Exists(dentro));

        string fuera = Path.Combine(_raiz, "fuera.parquet");
        var exFuera = Assert.Throws<RuntimeError>(() => Convertir(S(csv), fuera, D(("carpetasPermitidas", L(S(permitida))))));
        Assert.Contains("fuera de 'carpetasPermitidas'", exFuera.Message);
        Assert.False(File.Exists(fuera));

        var exOrigen = Assert.Throws<RuntimeError>(() => Convertir(S(csv), Path.Combine(permitida, "otro.parquet"), D(("carpetasPermitidas", L(S(permitida))))));
        Assert.Contains("fuera de 'carpetasPermitidas'", exOrigen.Message);

        // no quedan temporales
        Assert.DoesNotContain(Directory.GetFiles(_raiz, "*", SearchOption.AllDirectories), f => Path.GetFileName(f).Contains(".tmp-"));
    }

    [Fact]
    public void Exportar_valida_destino_y_es_atomico()
    {
        string db = Conectar();
        string ruta = Path.Combine(_raiz, "atomo.csv");
        Exportar(db, "SELECT 1 AS a", ruta);
        string original = File.ReadAllText(ruta);

        var ex = Assert.Throws<RuntimeError>(() => Exportar(db, "SELECT 2 AS a", ruta));
        Assert.Contains("ya existe", ex.Message);
        Assert.Equal(original, File.ReadAllText(ruta));

        // si la consulta falla, el destino existente no se toca y no quedan temporales
        string rutaNueva = Path.Combine(_raiz, "fallida.csv");
        var exConsulta = Assert.Throws<RuntimeError>(() => Exportar(db, "SELECT * FROM tabla_que_no_existe", rutaNueva));
        Assert.Contains("Detalle:", exConsulta.Message);
        Assert.False(File.Exists(rutaNueva));
        Assert.DoesNotContain(Directory.GetFiles(_raiz), f => Path.GetFileName(f).Contains(".tmp-"));

        // sobrescribir reemplaza
        Exportar(db, "SELECT 2 AS a", ruta, D(("sobrescribir", B(true))));
        Assert.Contains("2", File.ReadAllText(ruta));

        // carpeta como destino de archivo
        var exCarpeta = Assert.Throws<RuntimeError>(() => Exportar(db, "SELECT 1", _raiz, D(("formato", S("csv")))));
        Assert.Contains("es una carpeta", exCarpeta.Message);
    }

    [Fact]
    public void Opciones_desconocidas_en_todas_las_funciones()
    {
        string db = Conectar();
        Assert.Contains("opción desconocida", Assert.Throws<RuntimeError>(() => Consultar(db, "SELECT 1", null, D(("inventada", N(1))))).Message);
        Assert.Contains("opción desconocida", Assert.Throws<RuntimeError>(() => LeerCsv(db, S(Path.Combine(_raiz, "x.csv")), D(("inventada", N(1))))).Message);
        Assert.Contains("opción desconocida", Assert.Throws<RuntimeError>(() => LeerParquet(db, S(Path.Combine(_raiz, "x.parquet")), D(("inventada", N(1))))).Message);
        Assert.Contains("opción desconocida", Assert.Throws<RuntimeError>(() => LeerJson(db, S(Path.Combine(_raiz, "x.json")), D(("inventada", N(1))))).Message);
        Assert.Contains("opción desconocida", Assert.Throws<RuntimeError>(() => Exportar(db, "SELECT 1", Path.Combine(_raiz, "y.csv"), D(("inventada", N(1))))).Message);
        Assert.Contains("opción desconocida", Assert.Throws<RuntimeError>(() => Convertir(S(Path.Combine(_raiz, "a.csv")), Path.Combine(_raiz, "b.parquet"), D(("inventada", N(1))))).Message);
        Assert.Contains("opción desconocida", Assert.Throws<RuntimeError>(() => DuckLDBPlugin.Recorrer(null!, new List<LatinoObject> { S(db), S("SELECT 1"), Funcion(_ => B(true)), LatinoNull.Instance, D(("inventada", N(1))) })).Message);
        Assert.Contains("opción desconocida", Assert.Throws<RuntimeError>(() => Importar(db, "t", S(Path.Combine(_raiz, "x.csv")), D(("inventada", N(1))))).Message);
    }

    #endregion

    #region Bases y extensiones (6)

    [Fact]
    public void Adjuntar_y_separar_con_soloLectura_y_consultas_cruzadas()
    {
        string rutaA = Path.Combine(_raiz, "principal.duckdb");
        string rutaB = Path.Combine(_raiz, "otra.duckdb");

        string dbB = Conectar(rutaB);
        Ejecutar(dbB, "CREATE TABLE personas (id INTEGER, nombre VARCHAR)");
        Ejecutar(dbB, "INSERT INTO personas VALUES (1, 'Ñandú'), (2, NULL)");
        Assert.True(Log(Cerrar(dbB)));

        string dbA = Conectar(rutaA);
        Ejecutar(dbA, "CREATE TABLE local (id INTEGER, ciudad VARCHAR)");
        Ejecutar(dbA, "INSERT INTO local VALUES (1, 'Lima'), (2, 'Cusco')");

        // Adjuntar en solo lectura y consultar cruzando ambas bases
        Assert.True(Log(Adjuntar(dbA, rutaB, "otra", D(("soloLectura", B(true))))));
        var filas = Elems(Consultar(dbA,
            "SELECT p.id, p.nombre, l.ciudad FROM otra.personas p JOIN local l ON l.id = p.id ORDER BY p.id"));
        Assert.Equal(2, filas.Count);
        Assert.Equal("Ñandú", Txt(V(Dic(filas[0]), "nombre")));
        Assert.Equal("Lima", Txt(V(Dic(filas[0]), "ciudad")));
        Assert.True(EsNuloLatino(V(Dic(filas[1]), "nombre")));
        Assert.Equal("Cusco", Txt(V(Dic(filas[1]), "ciudad")));
        Assert.Equal(2, Num(Valor(dbA, "SELECT count(*) FROM otra.personas")));

        // La base adjuntada en solo lectura rechaza escrituras
        var exRo = Assert.Throws<RuntimeError>(() => Ejecutar(dbA, "INSERT INTO otra.personas VALUES (3, 'X')"));
        Assert.Contains("solo lectura", exRo.Message);

        // Separar: la base deja de estar accesible y separar de nuevo falla
        Assert.True(Log(Separar(dbA, "otra")));
        var exConsulta = Assert.Throws<RuntimeError>(() => Consultar(dbA, "SELECT * FROM otra.personas"));
        Assert.Contains("Detalle:", exConsulta.Message);
        var exSeparar = Assert.Throws<RuntimeError>(() => Separar(dbA, "otra"));
        Assert.Contains("Detalle:", exSeparar.Message);

        // Volver a adjuntar en lectura/escritura (por defecto) y escribir en la adjuntada
        Assert.True(Log(Adjuntar(dbA, rutaB, "otra")));
        Ejecutar(dbA, "INSERT INTO otra.personas VALUES (3, 'Nuevo')");
        Assert.Equal(3, Num(Valor(dbA, "SELECT count(*) FROM otra.personas")));
        var exDup = Assert.Throws<RuntimeError>(() => Adjuntar(dbA, rutaB, "otra"));
        Assert.Contains("Detalle:", exDup.Message);
        Assert.True(Log(Separar(dbA, "otra")));

        // :memory: como base adjuntada
        Assert.True(Log(Adjuntar(dbA, ":memory:", "temporal")));
        Ejecutar(dbA, "CREATE TABLE temporal.x (v INTEGER)");
        Ejecutar(dbA, "INSERT INTO temporal.x VALUES (7)");
        Assert.Equal(7, Num(Valor(dbA, "SELECT v FROM temporal.x")));
        Assert.True(Log(Separar(dbA, "temporal")));
    }

    [Fact]
    public void Adjuntar_valida_alias_ruta_opciones_y_conexion_solo_lectura()
    {
        string db = Conectar();
        string ruta = Path.Combine(_raiz, "otra.duckdb");

        foreach (string alias in new[] { "mal alias", "a.b", "a;b", "1alias", "a\"b", "a-b" })
        {
            var ex = Assert.Throws<RuntimeError>(() => Adjuntar(db, ruta, alias));
            Assert.Contains("'alias' inválido", ex.Message);
        }
        var exVacio = Assert.Throws<RuntimeError>(() => Adjuntar(db, ruta, "   "));
        Assert.Contains("no puede estar vacío", exVacio.Message);
        var exSepAlias = Assert.Throws<RuntimeError>(() => Separar(db, "mal alias"));
        Assert.Contains("'alias' inválido", exSepAlias.Message);

        var exOp = Assert.Throws<RuntimeError>(() => Adjuntar(db, ruta, "otra", D(("inventada", B(true)))));
        Assert.Contains("opción desconocida", exOp.Message);
        var exTipo = Assert.Throws<RuntimeError>(() => Adjuntar(db, ruta, "otra", D(("tipo", S("oracle")))));
        Assert.Contains("'tipo' no soportado", exTipo.Message);
        var exNoExiste = Assert.Throws<RuntimeError>(() => Adjuntar(db, Path.Combine(_raiz, "no_existe.duckdb"), "falta", D(("soloLectura", B(true)))));
        Assert.Contains("no existe", exNoExiste.Message);

        // carpetasPermitidas: bloquea rutas fuera y con '..', permite dentro
        string permitida = Path.Combine(_raiz, "permitida");
        Directory.CreateDirectory(permitida);
        string dbP = Conectar(":memory:", D(("carpetasPermitidas", L(S(permitida)))));
        var exFuera = Assert.Throws<RuntimeError>(() => Adjuntar(dbP, ruta, "otra"));
        Assert.Contains("fuera de 'carpetasPermitidas'", exFuera.Message);
        var exPuntos = Assert.Throws<RuntimeError>(() => Adjuntar(dbP, permitida + "/../otra.duckdb", "otra"));
        Assert.Contains("'..'", exPuntos.Message);
        string dentro = Path.Combine(permitida, "adjunta.duckdb");
        Assert.True(Log(Adjuntar(dbP, dentro, "adjunta", D(("tipo", S("duckdb"))))));
        Ejecutar(dbP, "CREATE TABLE adjunta.t (v INTEGER)");
        Ejecutar(dbP, "INSERT INTO adjunta.t VALUES (5)");
        Assert.Equal(5, Num(Valor(dbP, "SELECT v FROM adjunta.t")));
        Assert.True(Log(Separar(dbP, "adjunta")));

        // Conexión principal solo lectura: adjuntar fuerza READ_ONLY
        string rutaRo = Path.Combine(_raiz, "ro.duckdb");
        string dbCrear = Conectar(rutaRo);
        Ejecutar(dbCrear, "CREATE TABLE t (v INTEGER)");
        Ejecutar(dbCrear, "INSERT INTO t VALUES (1)");
        Assert.True(Log(Cerrar(dbCrear)));
        string rutaOtra = Path.Combine(_raiz, "otra_rw.duckdb");
        string dbOtra = Conectar(rutaOtra);
        Ejecutar(dbOtra, "CREATE TABLE t (v INTEGER)");
        Ejecutar(dbOtra, "INSERT INTO t VALUES (9)");
        Assert.True(Log(Cerrar(dbOtra)));
        string dbRo = Conectar(rutaRo, D(("soloLectura", B(true))));
        Assert.True(Log(Adjuntar(dbRo, rutaOtra, "adj")));
        Assert.Equal(9, Num(Valor(dbRo, "SELECT v FROM adj.t")));
        var exRo = Assert.Throws<RuntimeError>(() => Ejecutar(dbRo, "INSERT INTO adj.t VALUES (10)"));
        Assert.Contains("solo lectura", exRo.Message);
        Assert.True(Log(Separar(dbRo, "adj")));
    }

    [Fact]
    public void ExportarBase_e_importarBase_ida_y_vuelta()
    {
        string db = Conectar();
        Ejecutar(db, "CREATE TABLE personas (id INTEGER, nombre VARCHAR, monto DECIMAL(10,2))");
        Ejecutar(db, "INSERT INTO personas VALUES (1, 'Ñandú', 12.50), (2, NULL, NULL)");
        Ejecutar(db, "CREATE TABLE notas (clave VARCHAR, valor DOUBLE)");
        Ejecutar(db, "INSERT INTO notas VALUES ('a', 1.5), ('ñ', -2.25)");

        string carpeta = Path.Combine(_raiz, "respaldo");
        Assert.True(Log(ExportarBase(db, carpeta)));
        Assert.True(File.Exists(Path.Combine(carpeta, "schema.sql")));
        Assert.True(File.Exists(Path.Combine(carpeta, "load.sql")));
        Assert.True(File.Exists(Path.Combine(carpeta, "personas.parquet")));
        Assert.True(File.Exists(Path.Combine(carpeta, "notas.parquet")));
        Assert.DoesNotContain(Directory.GetFileSystemEntries(_raiz), e => Path.GetFileName(e).Contains(".tmp-"));

        string db2 = Conectar();
        Assert.True(Log(ImportarBase(db2, carpeta)));
        Assert.Equal(2, Num(Valor(db2, "SELECT count(*) FROM personas")));
        Assert.Equal("Ñandú", Txt(Valor(db2, "SELECT nombre FROM personas WHERE id = 1")));
        Assert.True(EsNuloLatino(Valor(db2, "SELECT nombre FROM personas WHERE id = 2")));
        Assert.True(EsNuloLatino(Valor(db2, "SELECT monto FROM personas WHERE id = 2")));
        Assert.Equal(12.5, Num(Valor(db2, "SELECT monto FROM personas WHERE id = 1")));
        Assert.Equal("ñ", Txt(Valor(db2, "SELECT clave FROM notas WHERE valor = -2.25")));
        Assert.Equal(2, Num(Valor(db2, "SELECT count(*) FROM notas")));

        // Importar de nuevo sobre las mismas tablas falla con detalle de DuckDB
        var exDup = Assert.Throws<RuntimeError>(() => ImportarBase(db2, carpeta));
        Assert.Contains("Detalle:", exDup.Message);

        // Formato CSV
        string carpetaCsv = Path.Combine(_raiz, "respaldo_csv");
        Assert.True(Log(ExportarBase(db, carpetaCsv, D(("formato", S("csv"))))));
        Assert.True(File.Exists(Path.Combine(carpetaCsv, "personas.csv")));
        Assert.True(File.Exists(Path.Combine(carpetaCsv, "schema.sql")));
        Assert.True(File.Exists(Path.Combine(carpetaCsv, "load.sql")));
        string db3 = Conectar();
        Assert.True(Log(ImportarBase(db3, carpetaCsv)));
        Assert.Equal("Ñandú", Txt(Valor(db3, "SELECT nombre FROM personas WHERE id = 1")));
        Assert.True(EsNuloLatino(Valor(db3, "SELECT nombre FROM personas WHERE id = 2")));
        Assert.Equal(2, Num(Valor(db3, "SELECT count(*) FROM notas")));
    }

    [Fact]
    public void ExportarBase_sobrescritura_y_seguridad()
    {
        string db = Conectar();
        Ejecutar(db, "CREATE TABLE t (v INTEGER)");
        Ejecutar(db, "INSERT INTO t VALUES (1)");

        string carpeta = Path.Combine(_raiz, "exp");
        Assert.True(Log(ExportarBase(db, carpeta)));
        var ex = Assert.Throws<RuntimeError>(() => ExportarBase(db, carpeta));
        Assert.Contains("ya existe y tiene contenido", ex.Message);
        Assert.Contains("sobrescribir", ex.Message);
        Assert.True(Log(ExportarBase(db, carpeta, D(("sobrescribir", B(true))))));

        // El destino es un archivo
        string archivo = Path.Combine(_raiz, "archivo.txt");
        File.WriteAllText(archivo, "x");
        var exArchivo = Assert.Throws<RuntimeError>(() => ExportarBase(db, archivo));
        Assert.Contains("es un archivo", exArchivo.Message);

        var exOp = Assert.Throws<RuntimeError>(() => ExportarBase(db, Path.Combine(_raiz, "x"), D(("inventada", B(true)))));
        Assert.Contains("opción desconocida", exOp.Message);
        var exFmt = Assert.Throws<RuntimeError>(() => ExportarBase(db, Path.Combine(_raiz, "x"), D(("formato", S("json")))));
        Assert.Contains("'formato' inválido", exFmt.Message);

        // importarBase: carpeta inexistente, sin schema.sql o sin load.sql
        var exNo = Assert.Throws<RuntimeError>(() => ImportarBase(db, Path.Combine(_raiz, "no_existe")));
        Assert.Contains("no existe", exNo.Message);
        string incompleta = Path.Combine(_raiz, "incompleta");
        Directory.CreateDirectory(incompleta);
        var exFalta = Assert.Throws<RuntimeError>(() => ImportarBase(db, incompleta));
        Assert.Contains("schema.sql", exFalta.Message);
        File.WriteAllText(Path.Combine(incompleta, "schema.sql"), "CREATE TABLE x (v INTEGER);");
        var exFalta2 = Assert.Throws<RuntimeError>(() => ImportarBase(db, incompleta));
        Assert.Contains("load.sql", exFalta2.Message);

        // schema.sql con INSTALL -> bloqueado por VerificarSentenciaSegura
        string maliciosa = Path.Combine(_raiz, "maliciosa");
        Directory.CreateDirectory(maliciosa);
        File.WriteAllText(Path.Combine(maliciosa, "schema.sql"), "INSTALL httpfs;\nCREATE TABLE x (v INTEGER);\n");
        File.WriteAllText(Path.Combine(maliciosa, "load.sql"), "");
        var exInst = Assert.Throws<RuntimeError>(() => ImportarBase(db, maliciosa));
        Assert.Contains("INSTALL está prohibida", exInst.Message);

        // load.sql con LOAD -> bloqueado
        string maliciosa2 = Path.Combine(_raiz, "maliciosa2");
        Directory.CreateDirectory(maliciosa2);
        File.WriteAllText(Path.Combine(maliciosa2, "schema.sql"), "CREATE TABLE x (v INTEGER);\n");
        File.WriteAllText(Path.Combine(maliciosa2, "load.sql"), "LOAD httpfs;\n");
        var exLoad = Assert.Throws<RuntimeError>(() => ImportarBase(db, maliciosa2));
        Assert.Contains("LOAD está prohibida", exLoad.Message);
        Assert.Contains("cargarExtension", exLoad.Message);

        // carpetasPermitidas: exportar e importar dentro funciona; fuera se rechaza
        string permitida = Path.Combine(_raiz, "permitida");
        Directory.CreateDirectory(permitida);
        string dbP = Conectar(":memory:", D(("carpetasPermitidas", L(S(permitida)))));
        Ejecutar(dbP, "CREATE TABLE dentro (v INTEGER)");
        Ejecutar(dbP, "INSERT INTO dentro VALUES (42)");
        string destino = Path.Combine(permitida, "base");
        Assert.True(Log(ExportarBase(dbP, destino)));
        var exFuera = Assert.Throws<RuntimeError>(() => ExportarBase(dbP, Path.Combine(_raiz, "fuera")));
        Assert.Contains("fuera de 'carpetasPermitidas'", exFuera.Message);
        Assert.False(Directory.Exists(Path.Combine(_raiz, "fuera")));

        string dbP2 = Conectar(":memory:", D(("carpetasPermitidas", L(S(permitida)))));
        Assert.True(Log(ImportarBase(dbP2, destino)));
        Assert.Equal(42, Num(Valor(dbP2, "SELECT v FROM dentro")));
        var exImpFuera = Assert.Throws<RuntimeError>(() => ImportarBase(dbP2, carpeta));
        Assert.Contains("fuera de 'carpetasPermitidas'", exImpFuera.Message);
    }

    [Fact]
    public void Extensiones_lista_parquet_json_icu()
    {
        string db = Conectar();
        var lista = Elems(Extensiones(db));
        Assert.True(lista.Count >= 3);
        var porNombre = new Dictionary<string, LatinoDictionary>();
        foreach (var item in lista)
        {
            var d = Dic(item);
            Assert.Equal(6, d.Pairs.Count);
            foreach (string clave in new[] { "nombre", "instalada", "cargada", "descripcion", "origen", "rutaInstalacion" })
                Assert.True(d.Pairs.ContainsKey(new LatinoString(clave)), $"falta la clave '{clave}'");
            string nombre = Txt(V(d, "nombre"));
            Assert.False(string.IsNullOrWhiteSpace(nombre));
            Assert.False(string.IsNullOrWhiteSpace(Txt(V(d, "descripcion"))));
            Assert.False(string.IsNullOrWhiteSpace(Txt(V(d, "origen"))));
            porNombre[nombre] = d;
        }

        foreach (string nombre in new[] { "parquet", "json", "icu" })
        {
            Assert.True(porNombre.ContainsKey(nombre), $"debe listarse '{nombre}'");
            Assert.True(Log(V(porNombre[nombre], "instalada")));
            Assert.True(Log(V(porNombre[nombre], "cargada")));
            Assert.Equal("STATICALLY_LINKED", Txt(V(porNombre[nombre], "origen")));
            Assert.Equal("(BUILT-IN)", Txt(V(porNombre[nombre], "rutaInstalacion")));
        }

        Assert.True(porNombre.ContainsKey("httpfs"));
        Assert.False(Log(V(porNombre["httpfs"], "instalada")));
        Assert.False(Log(V(porNombre["httpfs"], "cargada")));
        Assert.Equal("NOT_INSTALLED", Txt(V(porNombre["httpfs"], "origen")));
    }

    [Fact]
    public void CargarExtension_nombres_y_descargas()
    {
        string db = Conectar();

        // Extensiones incorporadas ya cargadas: cierto sin descargar nada
        Assert.True(Log(CargarExtension(db, "parquet")));
        Assert.True(Log(CargarExtension(db, "json")));
        Assert.True(Log(CargarExtension(db, "JSON")));

        foreach (string malo in new[] { "../malo", "parquet; DROP TABLE x", "con espacio", "parquet!", "ñandú", "a/b", "a\\b" })
        {
            var ex = Assert.Throws<RuntimeError>(() => CargarExtension(db, malo));
            Assert.Contains("nombre de extensión inválido", ex.Message);
        }
        var exVacio = Assert.Throws<RuntimeError>(() => CargarExtension(db, "   "));
        Assert.Contains("no puede estar vacío", exVacio.Message);

        // Sin binario local y con permitirDescargas falso: error claro en español
        var exDesc = Assert.Throws<RuntimeError>(() => CargarExtension(db, "httpfs"));
        Assert.Contains("no se encontró la extensión local", exDesc.Message);
        Assert.Contains("permitirDescargas", exDesc.Message);
        var exInexistente = Assert.Throws<RuntimeError>(() => CargarExtension(db, "extension_que_no_existe"));
        Assert.Contains("no se encontró la extensión local", exInexistente.Message);
        Assert.Contains("permitirDescargas", exInexistente.Message);

        // Con carpetasPermitidas tampoco se permite descargar aunque permitirDescargas sea cierto
        string permitida = Path.Combine(_raiz, "permitida");
        Directory.CreateDirectory(permitida);
        string dbP = Conectar(":memory:", D(("carpetasPermitidas", L(S(permitida))), ("permitirDescargas", B(true))));
        var exCarpetas = Assert.Throws<RuntimeError>(() => CargarExtension(dbP, "httpfs"));
        Assert.Contains("no se encontró la extensión local", exCarpetas.Message);
        Assert.Contains("carpetasPermitidas", exCarpetas.Message);

        // La conexión sigue usable
        Assert.Equal(1, Num(Valor(db, "SELECT 1")));
    }

    #endregion

    #region UDF en SQL (1)

    [Fact]
    public void RegistrarFuncion_aridades_y_tipos()
    {
        string db = Conectar();

        // 0 parámetros -> cadena
        int llamadasCero = 0;
        Assert.True(Log(RegistrarFuncion(db, "constante", L(), "cadena", Funcion(_ =>
        {
            llamadasCero++;
            return S("k" + llamadasCero);
        }))));
        Assert.Equal("k1", Txt(Valor(db, "SELECT constante()")));
        Assert.Equal("k2", Txt(Valor(db, "SELECT constante()")));
        Assert.Equal("VARCHAR", Txt(Valor(db, "SELECT typeof(constante())")));

        // 1 parámetro cadena -> cadena; NULL se propaga sin llamar al callback
        int llamadasUno = 0;
        Assert.True(Log(RegistrarFuncion(db, "doble", L(S("cadena")), "cadena", Funcion(args =>
        {
            llamadasUno++;
            Assert.IsType<LatinoString>(args[0]);
            string s = ((LatinoString)args[0]).Value;
            return S(s + s);
        }))));
        Assert.Equal("abab", Txt(Valor(db, "SELECT doble('ab')")));
        Assert.Equal("VARCHAR", Txt(Valor(db, "SELECT typeof(doble('ab'))")));
        llamadasUno = 0;
        Assert.True(EsNuloLatino(Valor(db, "SELECT doble(NULL)")));
        Assert.Equal(0, llamadasUno);
        var filas = Elems(Consultar(db, "SELECT doble(s) AS r FROM (VALUES ('a'), (NULL), ('b')) t(s)"));
        Assert.Equal(3, filas.Count);
        Assert.Equal("aa", Txt(V(Dic(filas[0]), "r")));
        Assert.True(EsNuloLatino(V(Dic(filas[1]), "r")));
        Assert.Equal("bb", Txt(V(Dic(filas[2]), "r")));
        Assert.Equal(2, llamadasUno);

        // 1 parámetro decimal -> decimal
        Assert.True(Log(RegistrarFuncion(db, "mitad", L(S("decimal")), "decimal", Funcion(args =>
        {
            Assert.IsType<LatinoNumber>(args[0]);
            return N(((LatinoNumber)args[0]).Value / 2.0);
        }))));
        Assert.Equal(4.5, Num(Valor(db, "SELECT mitad(9)")));
        Assert.Equal("DOUBLE", Txt(Valor(db, "SELECT typeof(mitad(9.0))")));
        Assert.True(EsNuloLatino(Valor(db, "SELECT mitad(NULL)")));

        // 1 parámetro logico -> logico
        Assert.True(Log(RegistrarFuncion(db, "invertir", L(S("logico")), "logico", Funcion(args =>
        {
            Assert.IsType<LatinoBoolean>(args[0]);
            return B(!((LatinoBoolean)args[0]).Value);
        }))));
        Assert.False(Log(Valor(db, "SELECT invertir(true)")));
        Assert.True(Log(Valor(db, "SELECT invertir(false)")));
        Assert.Equal("BOOLEAN", Txt(Valor(db, "SELECT typeof(invertir(true))")));
        Assert.True(EsNuloLatino(Valor(db, "SELECT invertir(NULL)")));

        // 2 parámetros (cadena, decimal) -> cadena
        int llamadasDos = 0;
        Assert.True(Log(RegistrarFuncion(db, "repetir", L(S("cadena"), S("decimal")), "cadena", Funcion(args =>
        {
            llamadasDos++;
            Assert.IsType<LatinoString>(args[0]);
            Assert.IsType<LatinoNumber>(args[1]);
            return S(string.Concat(Enumerable.Repeat(((LatinoString)args[0]).Value, (int)((LatinoNumber)args[1]).Value)));
        }))));
        Assert.Equal("xxx", Txt(Valor(db, "SELECT repetir('x', 3)")));
        Assert.Equal(1, llamadasDos);
        Assert.True(EsNuloLatino(Valor(db, "SELECT repetir(NULL, 3)")));
        Assert.True(EsNuloLatino(Valor(db, "SELECT repetir('x', NULL)")));
        Assert.Equal(1, llamadasDos);

        // 3 parámetros (cadena, decimal, logico) -> cadena
        Assert.True(Log(RegistrarFuncion(db, "combo3", L(S("cadena"), S("decimal"), S("logico")), "cadena", Funcion(args =>
        {
            Assert.IsType<LatinoBoolean>(args[2]);
            return S(((LatinoString)args[0]).Value + ((LatinoNumber)args[1]).Value + (((LatinoBoolean)args[2]).Value ? "!" : "?"));
        }))));
        Assert.Equal("a2.5!", Txt(Valor(db, "SELECT combo3('a', 2.5, true)")));
        Assert.True(EsNuloLatino(Valor(db, "SELECT combo3('a', 2.5, NULL)")));

        // 4 parámetros (cadena, decimal, logico, cadena) -> logico
        Assert.True(Log(RegistrarFuncion(db, "combo4", L(S("cadena"), S("decimal"), S("logico"), S("cadena")), "logico", Funcion(args =>
        {
            Assert.Equal(4, args.Count);
            return B(((LatinoString)args[0]).Value.Length + ((LatinoNumber)args[1]).Value > 0
                && ((LatinoBoolean)args[2]).Value && ((LatinoString)args[3]).Value == "z");
        }))));
        Assert.True(Log(Valor(db, "SELECT combo4('a', 2.5, true, 'z')")));
        Assert.False(Log(Valor(db, "SELECT combo4('a', 2.5, false, 'z')")));
        Assert.True(EsNuloLatino(Valor(db, "SELECT combo4('a', 2.5, true, NULL)")));
        Assert.Equal("BOOLEAN", Txt(Valor(db, "SELECT typeof(combo4('a', 2.5, true, 'z'))")));

        // Re-registrar el mismo nombre reemplaza la implementación
        Assert.True(Log(RegistrarFuncion(db, "doble", L(S("cadena")), "cadena", Funcion(_ => S("nuevo")))));
        Assert.Equal("nuevo", Txt(Valor(db, "SELECT doble('ab')")));
    }

    [Fact]
    public void RegistrarFuncion_errores_y_validaciones()
    {
        string db = Conectar();

        var exAridad = Assert.Throws<RuntimeError>(() =>
            DuckLDBPlugin.RegistrarFuncion(null!, new List<LatinoObject> { S(db), S("f"), L(), S("cadena") }));
        Assert.Contains("acepta exactamente 5", exAridad.Message);

        foreach (string malo in new[] { "mal nombre", "1funcion", "a-b", "a;b", "función" })
        {
            var ex = Assert.Throws<RuntimeError>(() => RegistrarFuncion(db, malo, L(), "cadena", Funcion(_ => S("x"))));
            Assert.Contains("'nombre' inválido", ex.Message);
        }
        var exVacio = Assert.Throws<RuntimeError>(() => RegistrarFuncion(db, " ", L(), "cadena", Funcion(_ => S("x"))));
        Assert.Contains("no puede estar vacío", exVacio.Message);

        var exNoLista = Assert.Throws<RuntimeError>(() => RegistrarFuncion(db, "f", S("cadena"), "cadena", Funcion(_ => S("x"))));
        Assert.Contains("'tiposEntrada' debe ser lista", exNoLista.Message);

        var exMax = Assert.Throws<RuntimeError>(() =>
            RegistrarFuncion(db, "f", L(S("cadena"), S("cadena"), S("cadena"), S("cadena"), S("cadena")), "cadena", Funcion(_ => S("x"))));
        Assert.Contains("máximo 4", exMax.Message);

        var exTipoEntrada = Assert.Throws<RuntimeError>(() => RegistrarFuncion(db, "f", L(S("entero")), "cadena", Funcion(_ => S("x"))));
        Assert.Contains("tipo de entrada inválido", exTipoEntrada.Message);
        Assert.Contains("cadena, decimal, logico", exTipoEntrada.Message);
        var exTipoEntradaElem = Assert.Throws<RuntimeError>(() => RegistrarFuncion(db, "f", L(N(1)), "cadena", Funcion(_ => S("x"))));
        Assert.Contains("tipo de entrada inválido", exTipoEntradaElem.Message);

        var exTipoSalida = Assert.Throws<RuntimeError>(() => RegistrarFuncion(db, "f", L(), "entero", Funcion(_ => S("x"))));
        Assert.Contains("tipo de salida inválido", exTipoSalida.Message);

        var exFuncion = Assert.Throws<RuntimeError>(() => RegistrarFuncion(db, "f", L(), "cadena", S("no-callable")));
        Assert.Contains("'funcion' debe ser funcion", exFuncion.Message);

        // Los tipos se normalizan (mayúsculas y tildes)
        Assert.True(Log(RegistrarFuncion(db, "normalizada", L(S("Cadena"), S("Lógico"), S("DECIMAL")), "Lógico", Funcion(_ => B(true)))));
        Assert.True(Log(Valor(db, "SELECT normalizada('a', true, 1.5)")));

        // Error de usuario -> RuntimeError con el mensaje original
        Assert.True(Log(RegistrarFuncion(db, "explota", L(S("cadena")), "cadena", Funcion(args =>
        {
            throw new RuntimeError(null!, "boom desde latino: " + ((LatinoString)args[0]).Value);
        }))));
        var exBoom = Assert.Throws<RuntimeError>(() => Valor(db, "SELECT explota('dato')"));
        Assert.Contains("La función registrada 'explota' falló", exBoom.Message);
        Assert.Contains("boom desde latino: dato", exBoom.Message);

        // Retorno de tipo equivocado -> RuntimeError claro
        Assert.True(Log(RegistrarFuncion(db, "malTipo", L(), "decimal", Funcion(_ => S("no-es-numero")))));
        var exTipo = Assert.Throws<RuntimeError>(() => Valor(db, "SELECT malTipo()"));
        Assert.Contains("debe devolver decimal", exTipo.Message);
        Assert.Contains("se recibió cadena", exTipo.Message);

        // Devolver nulo de Latino -> SQL NULL
        Assert.True(Log(RegistrarFuncion(db, "devuelveNulo", L(S("cadena")), "decimal", Funcion(_ => LatinoNull.Instance))));
        Assert.True(EsNuloLatino(Valor(db, "SELECT devuelveNulo('x')")));

        // Tras los errores la conexión sigue usable y se pueden registrar más funciones
        Assert.Equal(1, Num(Valor(db, "SELECT 1")));
        Assert.True(Log(RegistrarFuncion(db, "despues", L(), "cadena", Funcion(_ => S("ok")))));
        Assert.Equal("ok", Txt(Valor(db, "SELECT despues()")));
    }

    [Fact]
    public void RegistrarFuncion_reentrancia()
    {
        string db = Conectar();

        Assert.True(Log(RegistrarFuncion(db, "reentra", L(S("cadena")), "cadena", Funcion(_ =>
            DuckLDBPlugin.Valor(new List<LatinoObject> { S(db), S("SELECT 1") })))));
        var ex = Assert.Throws<RuntimeError>(() => Valor(db, "SELECT reentra('x')"));
        Assert.Contains("La función registrada 'reentra' falló", ex.Message);
        Assert.Contains("reentrancia", ex.Message);

        // La conexión sigue usable y no quedó bloqueada
        Assert.Equal(1, Num(Valor(db, "SELECT 1")));
        var info = Dic(DuckLDBPlugin.Info(new List<LatinoObject> { S(db) }));
        Assert.False(Log(V(info, "enTransaccion")));

        // Cerrar la conexión desde dentro de la UDF también se rechaza sin cerrarla
        Assert.True(Log(RegistrarFuncion(db, "reentraCerrar", L(), "logico", Funcion(_ =>
        {
            DuckLDBPlugin.Cerrar(new List<LatinoObject> { S(db) });
            return B(true);
        }))));
        var exCerrar = Assert.Throws<RuntimeError>(() => Valor(db, "SELECT reentraCerrar()"));
        Assert.Contains("reentrancia", exCerrar.Message);
        Assert.Equal(1, Num(Valor(db, "SELECT 1")));

        // Operar sobre otra conexión desde la UDF sí está permitido
        string otra = Conectar();
        Assert.True(Log(RegistrarFuncion(db, "otraConexion", L(), "decimal", Funcion(_ =>
            DuckLDBPlugin.Valor(new List<LatinoObject> { S(otra), S("SELECT 5") })))));
        Assert.Equal(5, Num(Valor(db, "SELECT otraConexion()")));

        // Tras las UDF fallidas, las operaciones normales siguen funcionando
        Assert.True(Log(RegistrarFuncion(db, "normal", L(S("cadena")), "cadena", Funcion(args => args[0]))));
        Assert.Equal("eco", Txt(Valor(db, "SELECT normal('eco')")));
        Assert.Equal(2, Num(Valor(db, "SELECT count(*) FROM (VALUES (1), (2)) t(v)")));
    }

    [Fact]
    public void Reflexion_36_funciones_camelCase_con_metadatos_completos()
    {
        var metodos = typeof(DuckLDBPlugin)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Select(m => (Metodo: m, Atributo: m.GetCustomAttribute<LatinoExtensionAttribute>()))
            .Where(x => x.Atributo is not null)
            .ToList();

        Assert.Equal(36, metodos.Count);
        Assert.Equal(36, metodos.Select(x => x.Atributo!.FunctionName).Distinct(StringComparer.Ordinal).Count());

        string[] retornosValidos = { "cadena", "decimal", "logico", "lista", "diccionario", "cualquiera", "nulo" };
        foreach (var (metodo, atributo) in metodos)
        {
            string nombre = atributo!.FunctionName;
            Assert.StartsWith("duckldb.", nombre);
            string corto = nombre["duckldb.".Length..];
            Assert.Matches("^[a-z][a-zA-Z0-9]*$", corto);
            Assert.Equal("duckldb." + char.ToLowerInvariant(metodo.Name[0]) + metodo.Name[1..], nombre);
            Assert.NotNull(atributo.Args);
            Assert.False(string.IsNullOrWhiteSpace(atributo.Help));
            var tokens = atributo.Returns.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            Assert.NotEmpty(tokens);
            Assert.All(tokens, t => Assert.Contains(t, retornosValidos));
            Assert.Equal(typeof(LatinoObject), metodo.ReturnType);
            Assert.True(metodo.IsPublic && metodo.IsStatic);
        }

        var esperadas = new[]
        {
            "conectar", "cerrar", "info", "version", "checkpoint", "creditos",
            "ejecutar", "consultar", "consultarUno", "valor", "consultarColumnas", "recorrer", "transaccion",
            "explicar", "describir", "resumir",
            "crearTabla", "insertar", "insertarVarios", "tablas", "columnas", "existeTabla",
            "leerCsv", "leerParquet", "leerJson", "importar", "exportar", "convertir", "infoParquet",
            "adjuntar", "separar", "exportarBase", "importarBase", "extensiones", "cargarExtension", "registrarFuncion"
        };
        var reales = metodos.Select(x => x.Atributo!.FunctionName["duckldb.".Length..])
            .OrderBy(x => x, StringComparer.Ordinal).ToArray();
        Assert.Equal(esperadas.OrderBy(x => x, StringComparer.Ordinal).ToArray(), reales);
    }

    #endregion
}
