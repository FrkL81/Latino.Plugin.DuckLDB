<p align="center">
  <img src="assets/banner-DuckLDB.webp" alt="Latino.Plugin.DuckLDB — Motor SQL analítico embebido (DuckDB 2.0.1) para Latino.NET" width="100%">
</p>

# Latino.Plugin.DuckLDB (`duckldb.dll`)

<p align="center">
  <a href="https://github.com/FrkL81/Latino.Plugin.DuckLDB/actions/workflows/ci.yml"><img src="https://github.com/FrkL81/Latino.Plugin.DuckLDB/actions/workflows/ci.yml/badge.svg" alt="CI"></a>
  <a href="https://github.com/FrkL81/Latino.Plugin.DuckLDB/releases/latest"><img src="https://img.shields.io/github/v/release/FrkL81/Latino.Plugin.DuckLDB?label=release" alt="Release"></a>
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white">
  <img alt="Latino.NET v1.0.81+" src="https://img.shields.io/badge/Latino.NET-v1.0.81%2B-50FA7B">
  <img alt="DuckDB 2.0.1" src="https://img.shields.io/badge/DuckDB-2.0.1-FFF000?logo=duckdb&logoColor=black">
  <img alt="Licencia MIT" src="https://img.shields.io/badge/licencia-MIT-blue">
</p>

`duckldb.dll` es el plugin OLAP de **Latino.NET**: expone **DuckDB 2.0.1** en proceso
como un diccionario de **36 funciones** (`duckldb.conectar`, `duckldb.consultar`,
`duckldb.registrarFuncion`, ...) para consultar y transformar datos analíticos desde
scripts de Latino.

Completa la tríada de almacenamiento de Latino.NET:

| Motor | Rol | Lenguaje / formato |
| --- | --- | --- |
| **SQLite** (plugin `sqlite`) | OLTP: transacciones, catálogos, aplicación | SQL relacional |
| **LatinoDB** (plugin `latinodb`) | NoSQL documental: objetos y colecciones | Documentos JSON |
| **DuckLDB** (`duckldb.dll`) | **OLAP**: análisis columnar, CSV/Parquet/JSON, agregaciones | SQL analítico (DuckDB) |

Características principales:

- Resolución **aislada** de dependencias: `duckldb.dll` carga `DuckDB.NET.Data`,
  `DuckDB.NET.Bindings`, `Apache.Arrow`, `Apache.Arrow.Scalars` y la nativa `duckdb.dll`
  desde su propia carpeta, sin necesitar ni copiar `Latino.Core.dll`.
- **Serialización por conexión** y **candado global** sobre el intérprete en las UDF.
- **Seguridad por defecto**: sin descargas de extensiones, sin `INSTALL`/`LOAD` en SQL,
  acceso restringible a carpetas y validación de sentencias antes de ejecutarlas.
- Escrituras **atómicas** en archivos y exportaciones de base completa.

## Requisitos

- **.NET 10** (runtime de .NET 10 o superior).
- **Latino.NET v1.0.81+** (aporta `Latino.Core.dll` y el intérprete `latino.exe`).
- **Windows**: **Microsoft Visual C++ Redistributable** (x64) instalado; la biblioteca
  nativa `duckdb.dll` depende de la biblioteca de tiempo de ejecución de Visual C++.
- **AVX2 en Windows con los binarios oficiales de DuckDB v2.0.1**: los paquetes
  `duckdb-shared-libs-windows-amd64.tar.gz` y `duckdb-shared-libs-linux-amd64.tar.gz`
  publicados en el release `v2.0.1` de DuckDB están compilados para CPU con AVX2. En
  Windows, una CPU sin AVX2 puede provocar una excepción de instrucción ilegal o un
  error de CPU no soportada al cargar la nativa.
  - **Cómo obtener una nativa *baseline* (sin AVX2)**: compila DuckDB v2.0.1 desde
    fuentes con un compilador que use el conjunto de instrucciones x86-64 base (sin
    `-march=native` ni `-mavx2`). Por ejemplo, con GCC/MinGW-w64:

    ```bash
    git clone --depth 1 --branch v2.0.1 https://github.com/duckdb/duckdb
    cd duckdb
    cmake -S . -B build -DCMAKE_BUILD_TYPE=Release -DBUILD_UNITTESTS=OFF -DBUILD_SHELL=OFF
    cmake --build build -j
    ```

    En Windows con MinGW-w64 (GCC), enlaza la biblioteca estática de pthreads
    (`-static`) para que el resultado no dependa de `libwinpthread-1.dll` y copia
    `build/src/libduckdb.dll` como `native/win-x64/duckdb.dll`. En Linux, copia
    `build/src/libduckdb.so` como `native/linux-x64/libduckdb.so`. Este repositorio usa
    por defecto una nativa *baseline* compilada con MinGW-w64 GCC, porque la CPU de
    desarrollo no dispone de AVX2.

## Instalación

Descomprime `duckldb-v1.0.0-win-x64.zip` (o `duckldb-v1.0.0-linux-x64.zip`) y copia en
la carpeta `lib/` de tu instalación de Latino.NET estas **6 DLLs**:

| Archivo | Origen | Notas |
| --- | --- | --- |
| `duckldb.dll` | plugin | Nombre en minúsculas, obligatorio |
| `DuckDB.NET.Data.dll` | administrada | Binding ADO.NET de DuckDB |
| `DuckDB.NET.Bindings.dll` | administrada | P/Invoke a la nativa |
| `Apache.Arrow.dll` | administrada | Formato columnar de Arrow |
| `Apache.Arrow.Scalars.dll` | administrada | Escalares de Arrow |
| `duckdb.dll` (Windows) / `libduckdb.so` (Linux) | nativa | Biblioteca de DuckDB 2.0.1 |

> **No copies `Latino.Core.dll`** en `lib/`: la aporta el runtime de Latino.NET. Tampoco
> se distribuyen `*.deps.json` ni `*.pdb`.

La distribución incluye además `LICENSE`, `THIRD-PARTY-NOTICES.txt` y este `README.md`.

## Inicio rápido

```latino
incluir("duckldb")

db = duckldb.conectar("analitica.duckdb")

# 1. Crear una tabla e insertar filas en bloque (Appender, todo o nada)
filas = [
    {"id": 1, "nombre": "Ana Ñandú", "monto": 125.5, "activo": cierto},
    {"id": 2, "nombre": "José Pérez", "monto": 80, "activo": falso}
]
duckldb.crearTabla(db, "ventas", filas)

# 2. CSV, Parquet y JSON: exportar y leer
duckldb.exportar(db, "SELECT * FROM ventas ORDER BY id", "ventas.csv")
desdeCsv = duckldb.leerCsv(db, "ventas.csv")

duckldb.exportar(db, "SELECT * FROM ventas ORDER BY id", "ventas.parquet")
desdeParquet = duckldb.leerParquet(db, "ventas.parquet")

duckldb.exportar(db, "SELECT * FROM ventas ORDER BY id", "ventas.json")
desdeJson = duckldb.leerJson(db, "ventas.json")

# 3. Insertar varios registros
duckldb.insertarVarios(db, "ventas", [
    {"id": 3, "nombre": "Luis", "monto": 42, "activo": cierto},
    {"id": 4, "nombre": "María", "monto": 0, "activo": falso}
])

# 4. Recorrer un resultado fila a fila con una función de Latino
montos = []
procesadas = duckldb.recorrer(db, "SELECT monto FROM ventas WHERE activo ORDER BY id", funcion(fila, indice)
    lista.agregar(montos, fila["monto"])
fin)

# 5. Registrar una función de Latino como UDF SQL
duckldb.registrarFuncion(db, "etiqueta", ["cadena", "decimal"], "cadena", funcion(nombre, monto)
    si (monto >= 100)
        ret nombre .. " (VIP)"
    sino
        ret nombre
    fin
fin)
vip = duckldb.consultar(db, "SELECT etiqueta(nombre, monto) AS e FROM ventas WHERE monto > 0 ORDER BY id")

# 6. Consultas analíticas
resumen = duckldb.consultarUno(db, "SELECT count(*) AS filas, sum(monto) AS total FROM ventas")
plan = duckldb.explicar(db, "SELECT * FROM ventas WHERE monto > 50")

duckldb.cerrar(db)
```

## Seguridad

- **`permitirDescargas` es `falso` por defecto**: al abrir una conexión no se instalan ni
  autocargan extensiones desde Internet.
- **`INSTALL`, `LOAD` y `UPDATE EXTENSIONS` están prohibidos en SQL** (`ejecutar`,
  `consultar`, `recorrer`, `explicar`, `exportar`, ...): se detectan tanto por el tipo de
  sentencia preparada (API C de DuckDB) como por la primera palabra clave de cada
  sentencia. Las extensiones solo se cargan de forma explícita con
  `duckldb.cargarExtension()`.
- **`cargarExtension(db, nombre)`** valida el nombre con `^[a-z0-9_]+$`, busca primero el
  binario local en `lib/duckdb_extensiones/` o junto a `duckldb.dll` y solo permite
  `INSTALL` cuando `permitirDescargas: cierto` **y** no hay `carpetasPermitidas`. Si la
  extensión está incorporada en el binario (`parquet`, `json`, `icu`, ...), se carga sin
  tocar el disco ni la red.
- **`carpetasPermitidas`** restringe el acceso a archivos: se configura
  `allowed_directories`, se desactiva `enable_external_access` y se bloquea la
  configuración (`lock_configuration = true`). Cualquier ruta fuera de esas carpetas (o
  con `..`) se rechaza antes de llegar a DuckDB. Aplica a `leerCsv`, `leerParquet`,
  `leerJson`, `importar`, `exportar`, `convertir`, `infoParquet`, `adjuntar`,
  `exportarBase` e `importarBase`.
- **`soloLectura: cierto`** abre el archivo en modo solo lectura y rechaza escrituras;
  `adjuntar` fuerza `READ_ONLY` en las bases adjuntadas cuando la conexión principal es
  de solo lectura.
- **`importarBase`** exige que existan `schema.sql` y `load.sql` y aplica
  `VerificarSentenciaSegura` a ambos antes de ejecutar `IMPORT DATABASE`.
- **UDF (`registrarFuncion`)**: las llamadas al intérprete de Latino se serializan con un
  candado global; si el callback intenta invocar cualquier `duckldb.*` sobre la **misma**
  conexión se lanza un `RuntimeError` de reentrancia (evita interbloqueos) y la conexión
  sigue usable. Los argumentos `NULL` se propagan como `NULL` sin invocar al callback.
- **Escrituras atómicas**: `exportar`, `convertir`, `exportarBase` escriben en una ruta
  temporal y mueven el resultado al destino; si algo falla no dejan archivos temporales
  ni sobrescriben el destino sin `sobrescribir: cierto`.

## Referencia de las 36 funciones

Todas las funciones se exponen en el diccionario `duckldb` (nombre `duckldb.<funcion>`).
Las opciones desconocidas producen un `RuntimeError`. Convenciones: `[params]` es una
lista para marcadores `?` o un diccionario para `$nombre`; `[opciones]` es un
diccionario.

### Conexión y mantenimiento (6)

| Función | Firma | Retorno | Descripción |
| --- | --- | --- | --- |
| `conectar` | `conectar([ruta], [opciones])` | `cadena` | Abre o crea una base DuckDB (por defecto `:memory:`) y devuelve el ID de conexión. Opciones: `soloLectura`, `permitirDescargas`, `carpetasPermitidas`, `limiteMemoriaMb`, `hilos`, `carpetaTemporal`, `zonaHoraria`, `compatibilidad`. |
| `cerrar` | `cerrar(db)` | `logico` | Cierra la conexión y libera el archivo de inmediato. Devuelve `falso` si no existía o ya estaba cerrada. |
| `info` | `info(db)` | `diccionario` | Metadatos: `ruta`, `esMemoria`, `soloLectura`, `permitirDescargas`, `carpetasPermitidas`, `zonaHoraria`, `compatibilidad`, `limiteMemoriaMb`, `hilos`, `carpetaTemporal`, `versionMotor`, `tamanoBytes`, `enTransaccion`. |
| `version` | `version()` | `cadena` | Versión de la biblioteca nativa de DuckDB (p. ej. `"2.0.1"`). |
| `checkpoint` | `checkpoint(db)` | `logico` | Fuerza el checkpoint del WAL al archivo principal. Falla dentro de una transacción activa. |
| `creditos` | `creditos()` | `diccionario` | Atribución y versiones del plugin, motor y componentes (`plugin`, `version`, `motor`, `versionMotor`, `licencia`, `autorMotor`, `binding`, `licenciaBinding`, `componentes`, `notaNativa`). |

### Consulta (10)

| Función | Firma | Retorno | Descripción |
| --- | --- | --- | --- |
| `ejecutar` | `ejecutar(db, sql, [params])` | `diccionario` | Ejecuta SQL sin devolver filas (DDL/DML/COPY/SET...). Devuelve `{ filasAfectadas, tipo }`. |
| `consultar` | `consultar(db, sql, [params], [opciones])` | `lista` | Lista de diccionarios (una por fila). Opciones: `maxFilas` (100000; 0 = sin límite), `tiempoLimiteMs` (0). |
| `consultarUno` | `consultarUno(db, sql, [params])` | `diccionario \| nulo` | Primer registro como diccionario, o `nulo` si no hay filas. |
| `valor` | `valor(db, sql, [params])` | `cualquiera` | Valor escalar de la primera columna de la primera fila, o `nulo`. |
| `consultarColumnas` | `consultarColumnas(db, sql, [params])` | `diccionario` | Resultado por columnas: `{ columna: [valores...] }` (límite por defecto de 100000 filas). |
| `recorrer` | `recorrer(db, sql, funcion, [params], [opciones])` | `decimal` | Recorre el resultado llamando a `funcion(fila, indice)` (con `lote: 1`) o `funcion(listaDeFilas, indiceLote)` (con `lote > 1`). Si devuelve `falso` se detiene. Opciones: `lote`, `maxFilas`, `tiempoLimiteMs`. Devuelve las filas procesadas. |
| `transaccion` | `transaccion(db, funcion)` | `cualquiera` | Ejecuta `funcion(db)` dentro de una transacción: `COMMIT` si termina bien, `ROLLBACK` si lanza error. Devuelve el valor de la función. No permite anidación. |
| `explicar` | `explicar(db, sql)` | `diccionario` | Plan lógico y físico (`EXPLAIN`): `{ logico, fisico }`. |
| `describir` | `describir(db, sql)` | `lista` | Describe columnas del resultado o de una tabla (`DESCRIBE`): `{ nombre, tipo, permiteNulos, clave, porDefecto, extra }`. |
| `resumir` | `resumir(db, sql)` | `lista` | Resumen estadístico (`SUMMARIZE`) del resultado o de una tabla. |

### Datos y tablas (6)

| Función | Firma | Retorno | Descripción |
| --- | --- | --- | --- |
| `crearTabla` | `crearTabla(db, nombre, filas, [esquema])` | `decimal` | Crea la tabla e inserta `filas` en una transacción. `esquema` es `{ columna: "TIPO SQL" }`; si se omite se infiere de los valores. Devuelve las filas insertadas. |
| `insertar` | `insertar(db, tabla, fila)` | `decimal` | Inserta una fila (diccionario columna → valor) convirtiendo al tipo de la columna. Devuelve `1`. |
| `insertarVarios` | `insertarVarios(db, tabla, filas)` | `decimal` | Inserción masiva con el Appender de DuckDB en una transacción: si una fila falla se revierte todo. Devuelve las filas insertadas. |
| `tablas` | `tablas(db)` | `lista` | Lista ordenada de tablas y vistas del esquema actual. |
| `columnas` | `columnas(db, tabla)` | `lista` | Columnas de una tabla: `{ nombre, tipo, permiteNulos, clave, porDefecto, extra }`. |
| `existeTabla` | `existeTabla(db, tabla)` | `logico` | `cierto` si la tabla o vista existe (acepta `esquema.tabla`). |

### Archivos (7)

| Función | Firma | Retorno | Descripción |
| --- | --- | --- | --- |
| `leerCsv` | `leerCsv(db, ruta, [opciones])` | `lista` | Lee un CSV (comodines o lista de rutas). Opciones: `delimitador`, `encabezado`, `codificacion`, `nulos`, `columnas`, `autoDetectar`, `ignorarErrores`, `maxFilas`, `tiempoLimiteMs`. |
| `leerParquet` | `leerParquet(db, ruta, [opciones])` | `lista` | Lee un Parquet (comodines o lista; incluye particionado hive). Opciones: `hiveParticion`, `maxFilas`, `tiempoLimiteMs`. |
| `leerJson` | `leerJson(db, ruta, [opciones])` | `lista` | Lee JSON en arreglo o NDJSON. Opciones: `formatoJson` (`auto`/`arreglo`/`ndjson`), `maxFilas`, `tiempoLimiteMs`. |
| `importar` | `importar(db, tabla, ruta, [opciones])` | `decimal` | Crea la tabla desde CSV, Parquet o JSON (`CREATE TABLE AS SELECT`). Opciones: `tipo`, `reemplazar`, `delimitador`, `encabezado`, `codificacion`, `nulos`, `columnas`, `autoDetectar`, `ignorarErrores`, `formatoJson`, `hiveParticion`, `tiempoLimiteMs`. Devuelve las filas importadas. |
| `exportar` | `exportar(db, consulta, ruta, [opciones])` | `diccionario` | Exporta el resultado de una consulta a CSV, Parquet, JSON o NDJSON de forma atómica. Opciones: `formato`, `sobrescribir`, `delimitador`, `encabezado`, `codificacion`, `nulos`, `particionarPor`, `comprimir`, `tiempoLimiteMs`. Devuelve `{ ruta, formato, filas }`. |
| `convertir` | `convertir(origen, destino, [opciones])` | `diccionario` | Convierte CSV/Parquet/JSON a CSV/Parquet/JSON/NDJSON de forma atómica y sin dejar conexiones abiertas. Opciones: `formatoOrigen`, `formatoDestino`, `carpetasPermitidas`, `sobrescribir`, `delimitador`, `encabezado`, `codificacion`, `nulos`, `formatoJson`, `delimitadorDestino`, `encabezadoDestino`, `codificacionDestino`, `nulosDestino`, `particionarPor`, `comprimir`, `tiempoLimiteMs`. Devuelve `{ origen, destino, formatoOrigen, formatoDestino, filas }`. |
| `infoParquet` | `infoParquet(db, ruta)` | `diccionario` | Metadatos de uno o varios Parquet: `{ ruta, archivos, filas, gruposFila, creadoPor, versionFormato, columnas, detalle }`. |

### Bases adjuntadas y extensiones (6)

| Función | Firma | Retorno | Descripción |
| --- | --- | --- | --- |
| `adjuntar` | `adjuntar(db, ruta, alias, [opciones])` | `logico` | Adjunta otra base (`ATTACH`). Opciones: `soloLectura` (falso; se fuerza si la conexión principal es solo lectura), `tipo` (`duckdb`/`sqlite`/`postgres`/`mysql`). `alias` debe ser un identificador simple. |
| `separar` | `separar(db, alias)` | `logico` | Separa la base adjuntada (`DETACH DATABASE`). |
| `exportarBase` | `exportarBase(db, carpeta, [opciones])` | `logico` | Exporta toda la base (`schema.sql`, `load.sql` y datos) con `EXPORT DATABASE` de forma atómica. Opciones: `formato` (`parquet`/`csv`), `sobrescribir` (falso). |
| `importarBase` | `importarBase(db, carpeta)` | `logico` | Importa una base exportada (`IMPORT DATABASE`). Exige `schema.sql` y `load.sql` y bloquea `INSTALL`/`LOAD`/`UPDATE EXTENSIONS` en ambos. |
| `extensiones` | `extensiones(db)` | `lista` | Lista de `{ nombre, instalada, cargada, descripcion, origen, rutaInstalacion }` desde `duckdb_extensions()`. |
| `cargarExtension` | `cargarExtension(db, nombre)` | `logico` | Carga una extensión: busca primero el binario local (`lib/duckdb_extensiones/` o junto a `duckldb.dll`) y solo descarga con `INSTALL` si `permitirDescargas: cierto` y no hay `carpetasPermitidas`. |

### UDF en SQL (1)

| Función | Firma | Retorno | Descripción |
| --- | --- | --- | --- |
| `registrarFuncion` | `registrarFuncion(db, nombre, tiposEntrada, tipoSalida, funcion)` | `logico` | Registra una función escalar SQL que invoca `funcion` de Latino. `tiposEntrada`: lista de 0 a 4 tipos (`cadena`, `decimal`, `logico`); `tipoSalida`: uno de esos tipos. `NULL` → `NULL` sin llamar al callback; candado global del intérprete; reentrancia sobre la misma conexión rechazada. |

## Compilación y pruebas

Requisitos para desarrollar: .NET 10 SDK, una copia de Latino.NET en `runtime/` (con
`runtime/lib/Latino.Core.dll` y `runtime/latino.exe`) y la nativa en
`native/win-x64/duckdb.dll` (o `native/linux-x64/libduckdb.so`). La ruta de
`Latino.Core.dll` puede pasarse con `-p:LatinoCorePath=...` y la de la nativa con
`-p:DuckDbNativeDir=...` (proyecto de pruebas).

```bash
# Compilar y ejecutar las pruebas xUnit (55 pruebas)
dotnet build Latino.DuckLDB.slnx -c Release
dotnet test Latino.DuckLDB.slnx -c Release

# Suite E2E en Latino, aislada y SIN Latino.Core.dll:
# copiar en una carpeta temporal duckldb.dll, DuckDB.NET.Data.dll, DuckDB.NET.Bindings.dll,
# Apache.Arrow.dll, Apache.Arrow.Scalars.dll, duckdb.dll (o libduckdb.so) y
# pruebas/probar_duckldb.lat, y ejecutar desde la raíz del repositorio:
.\runtime\latino.exe <carpeta_temporal>\probar_duckldb.lat
```

### Empaquetado y verificación `SHA256SUMS.txt`

El empaquetador es una File-Based App de .NET 10 (`build_duckldb.cs`). Compila en
Release, ejecuta las pruebas, valida la salida del plugin (sin `Latino.Core.dll`, sin
`*.deps.json`, sin `*.pdb`) y genera un ZIP determinista por plataforma junto a
`dist/final/SHA256SUMS.txt`:

```bash
dotnet run build_duckldb.cs -- --rid win-x64
# o indicando rutas explícitas:
dotnet run build_duckldb.cs -- --rid linux-x64 --core-path /ruta/Latino.Core.dll --native-path /ruta/libduckdb.so

# Verificar los checksums (Linux, macOS, Git Bash en Windows):
cd dist/final
sha256sum -c SHA256SUMS.txt
```

En PowerShell: `Get-FileHash .\dist\final\duckldb-v1.0.0-win-x64.zip -Algorithm SHA256` y
compáralo con la línea correspondiente de `SHA256SUMS.txt`. Los artefactos generados son
`dist/final/duckldb-v1.0.0-win-x64.zip` y `dist/final/duckldb-v1.0.0-linux-x64.zip`.

El flujo de integración continua (`.github/workflows/ci.yml`) repite estos pasos en
`windows-latest` y `ubuntu-latest`: descarga Latino.NET v1.0.81, `probar.dll` v1.0.0 y
las bibliotecas nativas oficiales de DuckDB v2.0.1 verificando sus SHA-256, ejecuta
xUnit y la suite E2E aislada, empaqueta y publica los artefactos `duckldb-dist-win-x64`
y `duckldb-dist-linux-x64`.

## Licencia

El plugin se distribuye bajo licencia **MIT** (ver `LICENSE`,
Copyright (c) 2026 Franklin A. Lara P.). Las licencias de DuckDB, DuckDB.NET y Apache
Arrow se reproducen en `THIRD-PARTY-NOTICES.txt`.
