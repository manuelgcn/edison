# Acta de decisiones — Kickoff

**Fecha:** 16/09/2026 · **Jira:** OPRED-11
(épica `OPRED-1 · Kickoff y setup del repo`) · **Participantes:** los tres integrantes.

Este documento fija las decisiones de arranque del obligatorio **EDISON** (Programación de Redes).
Es el acta del kickoff: registra *qué* se decidió y *por qué*. El detalle comando por comando del
protocolo es un documento aparte (`protocolo.md`, OPRED-13).

---

## 1. Formato de trama

Protocolo **orientado a caracteres** sobre TCP, como pide la letra. Toda la trama es texto; no se
usa representación binaria de enteros.

```
CMD(2)        LARGO(4)          DATOS(variable, ≤ 9999 bytes)
"00".."99"    "0000".."9999"    bytes UTF-8
```

- **Cabecera de 6 bytes ASCII** (2 + 4), de largo fijo.
- `CMD` y `LARGO` van **alineados a la derecha con relleno `'0'`**, según la letra: *"los valores
  deberán ir alineados a la derecha, los bytes de relleno deberán tener el valor 0"*. Es decir,
  el comando 2 viaja como `"02"` y un cuerpo de 15 bytes como `"0015"`.

### Por qué sacamos `HEADER` (`REQ`/`RES`) del ejemplo de la letra (17/09)

La letra da la trama `HEADER(RES/REQ) · CMD · LARGO · DATOS` como **sugerencia**, aclarando
explícitamente que *"el siguiente protocolo es una sugerencia, los estudiantes pueden (y deben)
hacer cambios al mismo"*. De los cuatro campos, `HEADER` es el único que no aporta información que
el receptor no tenga ya por otra vía: el protocolo es estrictamente síncrono —1 petición del
cliente, 1 o más respuestas del servidor, nunca al revés, nunca una trama no solicitada— así que
cada lado ya sabe, por su rol en la conexión, si lo próximo que va a leer es una petición o una
respuesta. Ningún código rama según ese valor. Sacarlo deja la cabecera en 6 bytes en vez de 9.

Sí mantenemos que el `CMD` de la respuesta repita el de la petición (§3 de
[`protocolo.md`](protocolo.md)): a diferencia de `HEADER`, funciona como chequeo de sincronización
barato —si el stream se desfasa, un `CMD` que no coincide lo delata— y no agrega ningún campo
nuevo, porque `CMD` ya iba en la trama de todos modos.

### La implementación sigue el prototipo de la cátedra (17/09)

La capa de transporte se implementa como el prototipo `ProtocoloComunicacion` que dio la cátedra, y
no como una versión propia: `NetworkDataHelper` sobre `Socket`, con `EnviarTodosAsync`/`RecibirTodosAsync`
iterando hasta completar porque `Send` y `Receive` pueden mover menos bytes de los pedidos, y una
clase `Protocolo` que se construye con el socket y manda primero la parte fija y después la
variable. Los ajustes sobre el prototipo son únicamente los que la letra obliga:

| Ajuste | Por qué |
|---|---|
| `CMD(2)` en la cabecera | el prototipo manda un mensaje suelto; la letra define 15 operaciones distintas |
| Campos con largo de 4 dígitos dentro de `DATOS` | Login manda dos valores y AltaModelo cinco, y la letra prohíbe parsers existentes tipo JSON |
| `ExcepcionProtocolo` separada de `SocketException` | la letra exige notificar el error al cliente y **seguir funcionando**: trama mal formada se responde `ERR`, conexión caída cierra el manejador |
| `DATOS` se maneja como `byte[]` y no como `string` | el `RecibirMensaje` del prototipo devuelve `string`; midiendo los largos de campo en caracteres, `"contraseña"` (10 caracteres, **11 bytes**) desfasa al lector |

Dos cosas se evaluaron y quedaron afuera, porque no las pide la letra ni están en el prototipo:
escribir la trama en un único `Write` —cada socket lo atiende un solo hilo, así que no hay dos
escritores compitiendo por el mismo stream— y un `UTF8Encoding` con `throwOnInvalidBytes` en lugar
del `Encoding.UTF8` de la cátedra.

**`NoDelay` en el socket (26/09).** En las pruebas entre dos PCs, subir 5,2 MB tardaba 32 s: unos
50 ms por chunk. `EnviarTramaAsync` manda la cabecera y los datos en dos `Send`, y con el algoritmo de
Nagle el segundo espera el ACK del primero, que el receptor demora por ACK diferido. Medido contra
el servidor real, entre la cabecera del OK y sus datos pasaban 45 ms. El login costaba 57 ms y
con `NoDelay` 5 ms. En loopback no se ve, porque Windows no aplica esas esperas al tráfico local.
`Protocolo` pone `NoDelay = true` en su constructor, así que cubre a los dos extremos y la trama
sigue saliendo en dos partes, como en el prototipo.

### Campos dentro de DATOS

Cada campo va **precedido por su largo en 4 dígitos ASCII**, seguido del contenido en **UTF-8**.
No hay separadores ni secuencias de escape, por lo que un campo puede contener cualquier carácter
—incluidos dígitos, saltos de línea o el propio delimitador de otro formato— sin ambigüedad.

> **El largo cuenta bytes UTF-8, no caracteres.** No es lo mismo: `"contraseña"` son 10 caracteres
> pero **11 bytes** (la `ñ` ocupa 2). Siempre medir sobre `Encoding.UTF8.GetBytes(...)`, nunca sobre
> `string.Length`. Es la fuente de desincronización más probable del protocolo: si el largo declarado
> no coincide con los bytes escritos, el lector queda desfasado y todas las tramas siguientes se
> corrompen.

Los enteros (precio, stock, identificadores) se serializan como su **representación decimal en
texto**, sujeta a la misma regla de largo. El formato concreto de fechas y de precios con decimales
se definió en [`protocolo.md`](protocolo.md) (OPRED-13): precios en **centavos** y fechas en
**`AAAAMMDD`**.

### Ejemplos

**Login** (`CMD 02`) del usuario `ana` con contraseña `1234`:

```
02 0015 0003ana00041234
└┬┘ └─┬┘ └───────┬─────┘
 │    │          └── DATOS: "0003"+"ana" (7) + "0004"+"1234" (8) = 15 bytes
 │    └── LARGO = 15, relleno a 4 dígitos
 └── CMD = 2, relleno a 2 dígitos
```

**Respuesta de error** a ese login:

```
02 0050 0003ERR000210 0033Usuario o contraseña incorrectos
```

El mensaje son **32 caracteres pero 33 bytes** (la `ñ`), y el largo declarado es `0033`. El ejemplo
está elegido a propósito: ilustra la regla de arriba.

### Consecuencias del techo de 9999 bytes

`LARGO` de 4 dígitos implica `DATOS ≤ 9999 bytes`. Esto no es un detalle menor: condiciona dos
decisiones de diseño que de otro modo parecerían arbitrarias.

- **Imágenes: chunks de 8192 bytes** (OPRED-18). Una imagen no entra en una trama, así que se
  transfiere en tramas sucesivas de 8 KB.
- **Listados: una trama por ítem** (OPRED-19), precedidas de una trama con la cantidad total, para
  que el receptor sepa cuántas esperar. Un catálogo completo tampoco entra en 9999 bytes, y hacerlo
  ítem por ítem evita tener que paginar a mano.

> **Regla adicional — la trama de chunk transporta solo el chunk.**
> Un chunk consume 8192 bytes + 4 de su largo = **8196 de los 9999** disponibles. Quedan ~1800 bytes
> de margen, suficiente para que alguien agregue el nombre del archivo "porque entra"… hasta que un
> nombre largo o un cambio de tamaño de chunk lo desborde. Los metadatos (nombre, tamaño total,
> cantidad de chunks) van en una **trama previa**, no acompañando al chunk.
>
> Esta regla **no salió de la reunión**: se detectó al revisar la aritmética del presupuesto.
> Queda propuesta para validación del equipo.

### Cómo viaja el campo `bytes` del chunk (17/09)

**Va binario crudo dentro de `DATOS`**, no en Base64. El campo del chunk lleva su largo en 4 dígitos
como cualquier otro, y después los bytes tal cual, sin pasar por `Encoding`. Es la **única** excepción
a "todo campo es UTF-8": la cabecera y todos los demás campos siguen siendo texto, así que el
protocolo sigue siendo orientado a caracteres en todo lo que se negocia.

**Por qué no Base64:** infla 4/3. Un chunk de 8192 bytes da 10924 caracteres, que no entra ni en
`MaxCampo` (9995) ni en `LARGO` (9999), así que habría que bajar el chunk a 7494 bytes —el múltiplo
de 3 más grande cuyo Base64 entra—. Una imagen de 5 MB pasaría de **640 chunks y 5 MB en el cable** a
**~700 chunks y ~6,7 MB**, más un encode y un decode por chunk en cada extremo. Lo que se compra a
cambio es no tener ninguna excepción que explicar, y se juzgó que no vale ese precio.

**Lo que hay que cuidar al implementarlo (OPRED-18):** que nadie haga `GetString` sobre ese campo.
`Constantes.Codificacion` es `Encoding.UTF8` normal, que **reemplaza en silencio** los bytes
inválidos: un `0xFF` de un JPEG se convertiría en `U+FFFD` y la imagen llegaría corrupta sin que
salte ningún error. El campo crudo se copia del `FileStream` al socket y del socket al `FileStream`,
sin pasar nunca por `string`.

---

## 2. Supuestos sobre la letra

La letra deja varios puntos abiertos. Estos son los supuestos que adoptamos, con el requerimiento
que resuelve cada uno.

| Supuesto | CR |
|---|---|
| **disponibles = stock − confirmadas** | CR5, CR8 |
| Cada reserva se procesa **N segundos después de creada** (N configurable, por reserva) | CR5 |
| Al modificar stock, el **nuevo stock debe ser > reservas activas** | CR3 |
| **activas = pendientes + confirmadas** | CR3, CR4, CR6 |
| Se puede cancelar una reserva **pendiente o confirmada**, nunca una rechazada | CR6 |
| **compras = reservas confirmadas** | CR10 |
| Filtros de búsqueda: **nombre, precio mínimo, precio máximo, mínimo de disponibles, entrega hasta** | CR7 |
| El **nombre del modelo no es modificable** (es la clave única del catálogo) | CR2, CR3 |

Notas sobre el porqué de los dos menos evidentes:

- *disponibles = stock − confirmadas*: las reservas pendientes **no** descuentan stock. La letra dice
  que las reservas "afectan al stock una vez confirmadas", y que al procesarse una solicitud sin
  unidades disponibles debe rechazarse — lo que solo tiene sentido si lo pendiente no reservó nada
  todavía.
- *el temporizador corre por reserva, no global*: "pasará a confirmada o rechazada luego de un tiempo
  configurable" se cuenta desde la creación de cada solicitud.

---

## 3. .NET 10 y compilados

- Target: **`net10.0`** en los cuatro proyectos.
- Entrega compilada: **self-contained, win-x64**.

```powershell
dotnet publish src/Edison.Server -c Release -r win-x64 --self-contained true
dotnet publish src/Edison.Client -c Release -r win-x64 --self-contained true
```

**Por qué self-contained:** la defensa es presencial y corre la aplicación en varias máquinas del
laboratorio, con Windows 10/11 y sin garantía de que tengan el runtime de .NET 10 instalado. Un
publish self-contained no depende de nada preinstalado.

---

## 5. Datos de prueba precargados (OPRED-31)

Los carga `db/init.sql` en MySQL al crear el volumen (§6.1), para probar y defender sin tener que
dar de alta todo a mano. En el Ob1 los cargaba `Edison.Server/DatosPrueba.cs` en memoria; ahora
persisten entre reinicios y se vuelve a ellos con `docker compose down -v`.

| Usuario | Contraseña |
|---|---|
| `ana` | `1234` |
| `bruno` | `contraseña` |
| `carla` | `1234` |

La contraseña de `bruno` lleva `ñ` a propósito: son 10 caracteres y 11 bytes, y prueba la regla de
largo en bytes de §1.

| Modelo | Creador | Precio (USD) | Entrega | Stock | Para probar |
|---|---|---|---|---|---|
| Aurora GT | ana | 65.000,00 | 15/12/2026 | 5 | reserva de `bruno` |
| Brisa City | ana | 28.900,00 | 26/02/2027 | 3 | reserva de `carla` |
| Última Unidad | bruno | 99.999,00 | 01/03/2027 | 1 | dos clientes reservando la última unidad (CR5) |
| Ñandú Pick-up | carla | 47.500,50 | 20/01/2027 | 4 | descripción con `\|`, tildes y saltos de línea |

Las dos reservas nacen pendientes y el worker las confirma a los `SegundosProcesamientoReservas` de
arrancar el servidor. Los modelos no tienen imagen: se suben con `SubirImagen` (CR2).

---

## 6. Obligatorio 2 — Kickoff (OPRED-67, 09/10)

**Jira:** OPRED-67 (épica `OPRED-58 · Ob2 ·
Kickoff y decisiones`). La letra del Ob2 cambia tres restricciones del Ob1: todo pasa a `Task` y
`async`/`await` (**`Thread` queda prohibido**), los datos pasan a una base en Docker y la
configuración deja de ser un archivo. Siguen prohibidos `BinaryFormatter` y los parsers existentes
(JSON, XML), y no se puede usar **multi-stage build**. El protocolo no cambia.

Las decisiones siguen el teórico `PDR - Docker` de la cátedra, salvo donde se indica.

### 6.1 Motor y acceso a datos

- **MySQL 8.4** (imagen `mysql:8.4`, la del teórico), en su propio contenedor, con los datos en un
  **volumen con nombre** (`edison-db:/var/lib/mysql`).
- Acceso con **`MySqlConnector`** (ADO.NET async: `OpenAsync`, `ExecuteReaderAsync`,
  `ExecuteNonQueryAsync`) y **SQL escrito a mano**, siempre con parámetros (`@nombre`), nunca
  concatenando. **Sin ORM**: la letra no lo prohíbe, pero tampoco hace falta para cuatro tablas y
  así no hay que consultarlo con los docentes.
- El esquema y los datos de prueba (§5) salen de **`db/init.sql`**, montado en
  `/docker-entrypoint-initdb.d/`. Corre solo con el volumen vacío; para volver a los datos de prueba
  se borra el volumen (`docker compose down -v`). `DatosPrueba.cs` desaparece.
- Charset **`utf8mb4`** en la base y `SET NAMES utf8mb4` en `init.sql`: `bruno`/`contraseña` y
  `Ñandú Pick-up` tienen que salir de la base igual que entraron.
- Tablas: `usuarios`, `modelos`, `reservas` y `actividades` (el historial de CR10 también es dato).
  Las **imágenes siguen en disco** (la letra lo excluye de la base); `modelos` guarda solo el nombre
  del archivo, como hoy `Modelo.Imagen`.
- **Concurrencia:** los `lock` de los repositorios se van —no se puede hacer `await` dentro de un
  `lock`, y con varias conexiones la base es la que serializa—. Las reglas que cruzan colecciones
  (confirmar solo si hay disponibles, CR5; stock nuevo mayor que las activas, CR3) van en una
  transacción que **empieza bloqueando la fila del modelo** con `SELECT … FROM modelos WHERE
  nombre = @nombre FOR UPDATE`; recién después se cuentan las reservas activas y se hace el
  `UPDATE`. Una transacción sola no alcanza: en `REPEATABLE READ` (el default de InnoDB) el
  `SELECT` común lee una foto sin bloquear, y dos confirmaciones de reservas distintas verían el
  mismo último disponible y actualizarían filas distintas sin chocar. Tampoco sirve la condición
  dentro del `UPDATE`, porque los disponibles se cuentan sobre `reservas`, la misma tabla que se
  actualiza. El `FOR UPDATE` serializa todo lo que toca el mismo modelo, como hoy el `lock`.
- **Esperar a la base:** `depends_on: condition: service_healthy` en el compose con el
  `healthcheck` de `mysqladmin ping`, y además el servidor reintenta la conexión al arrancar
  (`Task.Delay` entre intentos), para que también funcione con `docker run` suelto.

### 6.2 Variables de entorno en lugar de `config.txt`

`config.txt` y `LectorConfig` se eliminan. `Configuracion` mantiene `Texto`/`Entero`, pero lee de
`Environment.GetEnvironmentVariable`; **si falta una variable el proceso no arranca** y dice cuál
falta. Ningún valor por defecto queda escrito en el código: los defaults van en el `ENV` del
Dockerfile, y el compose (o `docker run -e`) los pisa.

| Variable | Quién | Valor en Docker |
|---|---|---|
| `SERVIDOR_IP` | servidor | `0.0.0.0` (con `127.0.0.1` no lo alcanza nadie desde fuera del contenedor) |
| `SERVIDOR_HOST` | cliente | `servidor` (nombre del servicio en el compose) |
| `SERVIDOR_PUERTO` | ambos | `6000` |
| `CARPETA_IMAGENES` | servidor | `/app/imagenes` |
| `CARPETA_COMPROBANTES` | servidor | `/app/comprobantes` |
| `CARPETA_DESCARGAS` | cliente | `/app/descargas` |
| `SEGUNDOS_PROCESAMIENTO_RESERVAS` | servidor | `10` |
| `TAMANIO_MAXIMO_IMAGEN_MB` | servidor | `5` |
| `DB_CONEXION` | servidor | `Server=db;Port=3306;Database=edison;User ID=edison;Password=…` |

- Nombres **en mayúsculas**, como en el teórico. Siguen centralizados en `ClavesConfig`.
- El cliente resuelve `SERVIDOR_HOST` con `Dns.GetHostAddressesAsync`: `IPAddress.Parse("servidor")`
  lanza, y así el mismo valor sirve con un nombre, con `localhost` o con una IP literal.
- Las contraseñas de MySQL van en un **`.env`** que no se sube: está en `.gitignore` desde este
  acta, y el `.dockerignore` (§6.3) también lo excluye para que ningún `COPY` lo meta en la imagen.
  Al repo se sube `.env.example`.
- Para correr **sin Docker** (`dotnet run` en Windows, como en el Ob1) cada proyecto lleva un
  `Properties/launchSettings.json` con las mismas variables; `dotnet run` las toma solo.

### 6.3 Imágenes de Docker y carpetas montadas al host

- **Una sola etapa**, como pide la letra y como el teórico (opción A): `FROM
  mcr.microsoft.com/dotnet/sdk:10.0`, copiar primero los `.csproj` y hacer `restore` (capa
  cacheable), después el código y `dotnet publish -c Release`. La imagen pesa ~1,3 GB por llevar el
  SDK; es el costo aceptado. Un `.dockerignore` deja afuera `bin/`, `obj/`, `data/` y `.env`.
- El publish **self-contained win-x64** del Ob1 (§3) no aplica dentro del contenedor (Linux).
- **Bind mounts** para todo lo que hay que ver desde el host (lo pide la letra para imágenes y
  comprobantes):

| Host | Contenedor | Servicio |
|---|---|---|
| `./data/imagenes` | `/app/imagenes` | servidor |
| `./data/comprobantes` | `/app/comprobantes` | servidor |
| `./data/descargas` | `/app/descargas` | cliente |
| volumen `edison-db` | `/var/lib/mysql` | db (no hace falta verlo desde el host) |

- Las rutas del contenedor van por variable de entorno, no fijas en el código. Hoy
  `Path.Combine(AppContext.BaseDirectory, carpeta)` ya respeta una ruta absoluta, así que no cambia.
- **`TZ: America/Montevideo`** en el servidor: el contenedor corre en UTC y las fechas de reservas,
  historial y comprobantes tienen que ser las locales.
- El cliente es de consola: en el compose lleva `stdin_open: true` y `tty: true` y se lanza con
  **`docker compose run --rm cliente`**, un cliente por terminal (SR2). Sin `-it`, `ReadLine`
  devuelve `null` y el cliente termina al arrancar.
- Se entrega `docker-compose.yml` (opcional según la letra) con los tres servicios, además de los
  dos Dockerfile y la guía de ejecución con `docker run` y con compose.

### 6.4 Requerimiento 5: cancelación y comprobantes

**Una `Task` por reserva pendiente**, que reemplaza al hilo que revisaba cada segundo
(`Servidor.ProcesarReservas`):

1. Al crear la reserva se crea su `CancellationTokenSource` y se lanza su tarea:
   `await Task.Delay(SegundosProcesamiento, token)` y después confirmar o rechazar según
   disponibles, como hoy (CR5, supuestos de §2).
2. Las `CancellationTokenSource` de las reservas pendientes viven en un
   `ConcurrentDictionary<int, CancellationTokenSource>` del servidor, por id de reserva.
3. **Cancelar una pendiente** (CR6) llama a `Cancel()`: el `Task.Delay` termina con
   `OperationCanceledException` y la reserva nunca llega a procesarse. Es exactamente lo que pide la
   letra: cancelar el mecanismo que la haría rechazarse, usando la cancelación de `Task`.
4. **Carrera cancelar contra procesar:** si las dos llegan a la vez, decide la base. Las dos
   transiciones son `UPDATE … WHERE id = @id AND estado = 'Pendiente'`, y la que afecta 0 filas
   perdió. No hace falta ningún lock en memoria.
5. **Al arrancar el servidor**, como ahora las reservas sobreviven al reinicio, las pendientes que
   ya vencieron se procesan **una por una en orden de id** antes de aceptar conexiones (como hoy
   `ProcesarPendientes`, que respeta el orden de llegada); lanzarlas como tareas con espera 0 las
   haría competir y una posterior podría quedarse con el último disponible. Las que todavía no
   vencieron reciben su tarea con el tiempo que les falta.
6. Al cerrarse el servidor, las tareas se cancelan con el token general (§6.5); las reservas
   quedan pendientes en la base y el punto 5 las retoma.

**Comprobante:** se genera **cuando la reserva pasa a confirmada** (las "aprobadas" de la letra),
después de confirmar en la base y fuera de la transacción.

- Nombre: **`comprobante-<idReserva>.txt`** en `CARPETA_COMPROBANTES`. El id es único, así que el
  nombre no se repite.
- Formato: **texto plano UTF-8**, una línea `Campo: valor` por dato, escrito a mano (la letra
  prohíbe parsers): número de reserva, usuario, modelo, precio en USD, fecha de entrega, fecha de la
  solicitud y fecha de confirmación.
- Se escribe con `File.WriteAllTextAsync`. Si falla la escritura, la reserva **sigue confirmada**
  y se informa en la consola del servidor: el comprobante es una consecuencia de confirmar, no una
  condición.
- Si después se cancela una reserva confirmada, **el comprobante se conserva**: registra que la
  confirmación existió. La cancelación queda en el historial (CR10).
- El cliente no tiene comando para descargarlo; la letra solo pide verlo desde el host.

### 6.5 Cierre del servidor en Docker

La letra permite ignorar el cierre por consola. Igual se mantiene un **cierre controlado único**, con
un `CancellationTokenSource` general que dispara cualquiera de estas tres vías:

- **`docker stop`** manda `SIGTERM` (y a los 10 s, `SIGKILL`). Se atrapa con
  `PosixSignalRegistration.Create(PosixSignal.SIGTERM, …)`, cancelando el token en lugar de dejar
  que el proceso muera.
- `Ctrl+C` (`Console.CancelKeyPress`) y el comando `salir`, que se mantienen para correrlo fuera de
  Docker.

El cierre: deja de aceptar, cancela las tareas de reservas, cierra las conexiones de los clientes y
hace `await Task.WhenAll(...)` de todas las tareas antes de terminar.

**Ob3:** el cierre sigue siendo uno solo, pero el token ya no es propio. Como el servidor hospeda
Kestrel para gRPC, es el del host (`app.Lifetime.ApplicationStopping`), que atiende `SIGTERM` y
`Ctrl+C`; `salir` llama a `app.Lifetime.StopApplication()`. Ya no hay `PosixSignalRegistration`.

> **Ojo con el loop actual de `Program.cs`:** termina cuando `Console.ReadLine()` devuelve `null`.
> Con `docker compose up` el servidor no tiene stdin, `ReadLine` devuelve `null` enseguida y el
> servidor se apagaría apenas arranca. Un `null` en la consola **no** es una orden de cierre: en ese
> caso el servidor espera al token.

### 6.6 Grep de control

El grep de OPRED-53 se invierte. Para el Ob2 tiene que dar vacío: `Thread` (incluye `Thread.Sleep`;
se usa `Task.Delay`), `ThreadPool`, `.Wait()`, `.Result`, `BinaryFormatter`, `JSON`,
`XmlSerializer`. `Task.Wait()`/`.Result` bloquean un hilo esperando una tarea, que es justo lo que
el modelo `async` viene a evitar.

### 6.7 Para el PDF: audit externo (OPRED-104, 28/10)

Un audit externo marcó 10 hallazgos; 8 se corrigieron en código y 2 van como aclaración. Al armar el
PDF, esto entra así:

**Entre las modificaciones respecto al Ob1**, cada una con su motivación:

1. Bind mounts de `imagenes` y `descargas` (OPRED-94): las imágenes se ven desde el host, como pide
   la letra.
2. La subida de imagen contesta el último OK recién con la imagen guardada en la base: antes, si
   MySQL fallaba, el cliente veía un éxito falso y leía un ERR de más en el comando siguiente.
3. Tope de 8378 bytes para la descripción en el alta y la modificación: más larga, la respuesta del
   detalle del modelo (`21`) no entra en los 9999 bytes de una trama y el modelo queda ilegible.
4. El nombre de la imagen descargada se limpia con las reglas de Windows: el servidor corre en Linux
   (Docker), que acepta `:`, y el cliente de Windows rechazaba el archivo.
5. Cambiar la imagen exige que el modelo siga siendo de quien sube: si lo daban de baja durante la
   subida y otro daba de alta uno con el mismo nombre, la imagen pisaba la del otro.
6. El historial se registra como best-effort (se loguea si falla), igual que COMPRA: antes una
   operación hecha se reportaba como error y el cliente reintentaba, por ejemplo duplicando la
   reserva. Login no cambia.
7. El cliente rechaza un precio enorme antes de multiplicarlo: antes caía con `OverflowException`.
8. Se borró el código sincrónico sin uso de `Edison.Protocol` (unas 165 líneas), que había quedado
   del paso a `async`.

**Aclaraciones:**

- **Contraseñas en texto plano**, en reposo (MySQL) y en tránsito (TCP sin cifrar): limitación
  conocida que la letra no pide resolver. Mejora posible: PBKDF2 con salt
  (`Rfc2898DeriveBytes.Pbkdf2`) en `RepositorioUsuarios`.
- **Sin tests automáticos**, a propósito, igual que en el Ob1. El plan de pruebas manual (Anexo 1)
  suma los escenarios del Ob2: cancelar una reserva pendiente, cancelar contra confirmar, reprogramar
  las pendientes al arrancar (OPRED-89), el comprobante, una imagen del tamaño máximo y `docker stop`
  con clientes conectados.

## 7. Obligatorio 3 — Kickoff (OPRED-106, 31/10)

**Jira:** OPRED-106 (épica `OPRED-105 · Ob3 ·
Kickoff, contratos y reglas del repo`). El Ob3 agrega ventas: una reserva confirmada pasa a venta
cuando se acredita su pago. Suma cinco módulos (servidor de pagos, de estadísticas y de
comprobantes, cliente web y cliente administrativo) y obliga a usar **gRPC, RabbitMQ, REST, Webhook
y WebSocket**, todos con el modelo asincrónico de .NET. Cambian dos restricciones del Ob2: ahora se
permiten parsers existentes (JSON), y el servidor principal **tiene** que usar multi-stage build. El
protocolo TCP no cambia y el cliente de consola sigue igual.

### 7.1 Qué tecnología usa cada comunicación

| De → a | Tecnología | Para qué |
|---|---|---|
| Pagos y web → servidor | **gRPC** (unario) | login, catálogo, reservas del usuario, asociar y liberar un pago |
| Servidor → estadísticas, comprobantes, web | **RabbitMQ** (exchange topic) | eventos de reservas, ventas y modelos |
| Pagos → servidor | **RabbitMQ** (cola `pagos.acreditados`) | pagos acreditados (SGP4) |
| Web y Postman → pagos; admin y Postman → estadísticas | **REST** | registrar, procesar y consultar pagos; consultar estadísticas |
| Web → navegador; estadísticas → admin | **WebSocket** | precio y stock en vivo (CWP3); estadísticas en vivo (CA1) |
| Comprobantes → URL externa | **Webhook** | avisar que el comprobante está listo (SC3) |

El criterio sigue la comparación del teórico: MOM es como el correo postal y RPC como una llamada
telefónica.

- **gRPC** donde el que llama necesita la respuesta para seguir: validar credenciales o saber si
  una reserva se puede pagar.
- **RabbitMQ** donde el otro lado puede estar caído y el aviso no se puede perder (SP2, SGP4).
- **REST** para lo que se prueba desde Postman.
- **WebSocket** donde el servidor tiene que empujar datos.
- **Webhook** hacia afuera.

SC3 es opcional en la letra, pero el webhook es obligatorio y ese es el único lugar donde tiene
sentido, así que se hace.

**Proyectos nuevos:**
- `Edison.Contratos`: el `.proto` y los eventos, compartido por todos.
- `Edison.Pagos`, `Edison.Web`, `Edison.Estadisticas`, `Edison.Comprobantes` y `Edison.Admin`.

El servidor pasa a `Sdk.Web` para hospedar gRPC en Kestrel junto al listener TCP del Ob2, con el
mismo token de cierre (§6.5).

### 7.2 Supuestos sobre la letra

- **Pago asociado (SP1).** Una reserva tiene pago asociado desde que se **registra** un pago que no
  fue rechazado, no recién cuando se acredita. Desde ese momento no se puede cancelar. Si el pago se
  rechaza, la reserva se libera: se puede volver a pagar o cancelar.

  Así no puede pasar que alguien cancele mientras el pago se procesa y quede acreditado el pago de
  una reserva cancelada.
- **Reservas confirmadas (SEC1)** cuenta las **vigentes**: una confirmada que después se cancela se
  resta. Una reserva vendida sigue contando como confirmada, y además como venta.

  Estadísticas guarda **cada reserva que contó**, no un contador. Así una cancelación solo resta si
  esa reserva había sumado: las confirmadas antes del Ob3 nunca entran, y su cancelación no
  descuenta nada.
- **URL del webhook (SC3).** Es un campo **opcional por pago** (`webhookUrl`), que viaja en
  `PagoAcreditado` y `VentaRegistrada` hasta comprobantes. Sin URL no se notifica.

  La URL la pone quien paga. Solo se valida que sea `http` o `https` absoluta, de hasta 2048
  caracteres: pagos responde `422` si no lo es, y comprobantes vuelve a mirar el esquema antes de
  notificar. No se filtra el destino, así que vale cualquier host, también un servicio de la red
  interna de Docker. El POST no va firmado: quien lo recibe no puede comprobar que lo mandó
  comprobantes. Es una limitación conocida, no un descuido. La mejora es firmar el cuerpo (HMAC con un
  secreto compartido, en un encabezado) y limitar los destinos.
- **Filtros de CA2:** `desde` y `hasta` (fecha de la venta) y `top` (largo del ranking). Los tres
  son opcionales.
- **El modelo se identifica por su `nombre`**, como en el Ob2: es la PK y ninguna operación lo
  cambia.
- **Importes en centavos**, enteros, como `Modelo.Precio`. Los totales van en `long` y `BIGINT`:
  400 ventas de 65.000 USD ya no entran en un `int`.
- **Procesar el pago (SGP2) es una llamada aparte.** Registrar deja el pago `Pendiente`. El botón
  "Pagar" de la web registra y después procesa, con resultado aleatorio. Desde Postman se puede
  forzar el resultado con `?resultado=acreditado|rechazado`, para que las pruebas se puedan repetir.
- **Con la notificación apagada** (`NOTIFICAR_PAGOS_ACREDITADOS=false`), el pago queda `Acreditado`
  pero el servidor no se entera. La reserva sigue confirmada, con pago asociado y sin venta. Es lo
  que pide la letra al permitir apagarla.

  Al reactivarla solo se notifican los pagos que se acrediten después. Los anteriores no se vuelven a
  publicar, y repetir su procesamiento da `409`: la reserva queda confirmada y con pago asociado, así
  que no se puede cancelar ni pagar de nuevo. No hay recuperación automática. Pasa lo mismo si el
  broker está caído al acreditar y pagos se reinicia antes de que vuelva, porque los pagos por
  publicar esperan en memoria.

  Se recupera a mano (probado el 22/11): en la consola de RabbitMQ (`http://localhost:15672`), cola
  `pagos.acreditados`, "Publish message", se publica el `PagoAcreditado` de ese pago (campos en §7.4).
  El de la prueba, para el pago 1 de la reserva 2 de `carla`:

  ```json
  {"eventoId":"<un GUID nuevo>","pagoId":1,"reservaId":2,"usuario":"carla","monto":2890000,"fecha":"2026-11-22T13:17:33","webhookUrl":null}
  ```

  El servidor registra la venta y la reserva pasa a `Vendida`. Mejora posible: un outbox en pagos.
- **Pagos y estadísticas no piden autenticación.** Son servicios internos: los usan el backend web,
  el cliente administrativo y Postman. Al usuario lo valida la web, con su JWT.
- **El catálogo es público.** Su WebSocket no pide token: no expone datos de ningún usuario, y el
  `WebSocket` del navegador no puede mandar el header `Authorization`.
- **Las estadísticas cuentan eventos, no leen la base del servidor.** Cuentan desde que existe la
  cola `estadisticas`, que el servidor declara al conectarse al broker (§7.4). Las dos reservas de los
  datos de prueba (§5) nacen pendientes: el servidor las retoma al arrancar, las confirma al cumplirse
  `SEGUNDOS_PROCESAMIENTO_RESERVAS` (10 s en Docker) y publica sus eventos. Con la base recién creada,
  estadísticas arranca entonces con dos reservas confirmadas (una de Aurora GT y una de Brisa City) y
  sin ventas, no en cero. Lo anterior a la cola no se reprocesa: si la base del servidor ya tenía
  reservas confirmadas o ventas, no figuran.
- **Dos comprobantes distintos.** El de reserva del Ob2 (§6.4) lo sigue generando el servidor. El
  de venta (SC1) es otro, y lo genera el servicio de comprobantes.
- **El historial (CR10) no cambia.** `COMPRA` se sigue registrando cuando la reserva pasa a
  confirmada, como en el Ob1 (§2: compras = reservas confirmadas). La venta del Ob3 no agrega ninguna
  entrada al historial: se ve como estado `VENDIDA` en "Mis reservas" del cliente TCP y como pago
  `Acreditado` en "Mis pagos" de la web.

### 7.3 Contrato gRPC (`edison.proto`)

Hay un solo `.proto`, en `Edison.Contratos` (proto3, `package edison`, servicio `Edison`), y todos lo
referencian. El ejemplo de clase lo copia en cada proyecto, y así se desincronizan.

| Método | Pide | Devuelve | Errores (`StatusCode`) |
|---|---|---|---|
| `Login` | `usuario`, `password` | vacío | `Unauthenticated` |
| `Catalogo` | vacío | lista de `id` (el nombre), `nombre`, `precio`, `disponibles` | |
| `ReservasConfirmadas` | `usuario` | lista de `reserva_id`, `modelo`, `precio`, `tiene_pago` | |
| `AsociarPago` | `reserva_id`, `usuario`, `pago_id` | `monto` (el precio congelado) | `NotFound`, `FailedPrecondition` |
| `LiberarPago` | `reserva_id`, `pago_id` | vacío | `FailedPrecondition` |
| `ExisteReserva` | `reserva_id` | vacío | `NotFound` |

**`AsociarPago`** es una sola sentencia:

```sql
UPDATE reservas SET pago_id = @p
WHERE id = @r AND usuario = @u AND estado = 'Confirmada' AND pago_id IS NULL
```

- Si no afecta ninguna fila, se distingue el caso:
  - la reserva no existe o es de otro usuario: `NotFound`, sin decir cuál de las dos;
  - existe pero no está confirmada, o ya tiene pago: `FailedPrecondition`.
- Esa sentencia cubre SGP1, la regla de no cancelar de SP1 y la de "reserva del usuario
  autenticado" de CWP4.
- La carrera con una cancelación la decide la base, como en el §6.4: la cancelación también lleva
  `AND pago_id IS NULL`.

**`LiberarPago`** es `UPDATE reservas SET pago_id = NULL WHERE id = @r AND pago_id = @p AND estado =
'Confirmada'`.

**`ExisteReserva`** (SGP3) existe para que `GET /reservas/{id}/pagos` devuelva 404 cuando la reserva
no existe: pagos solo tiene `edison_pagos` (§7.6) y no puede mirar la tabla `reservas`. Responde
vacío si la fila está y `NotFound` si no. No mira el estado: una reserva cancelada o rechazada
también existe y puede tener pagos (un pago rechazado libera la reserva).

**`Catalogo`** (CWP2) devuelve además `id`: es el nombre del modelo, la PK de `modelos` y el
identificador que ya usan el protocolo TCP, los eventos y las reservas. No se agrega un id numérico
porque sería una segunda identidad que nadie más usa, y CWP3 actualiza el catálogo por nombre.

Los importes van en `int64`; `reserva_id` y `pago_id`, en `int32`, porque son `AUTO_INCREMENT` en sus
tablas. Cada método tiene su propio mensaje de pedido y de respuesta, aunque esté vacío: así se puede
agregar un campo sin cambiar la firma.

El servicio `Edison` genera una clase con el mismo nombre que el namespace raíz: desde `namespace
Edison.Pagos`, `Edison.EdisonBase` no compila, porque `Edison` se resuelve al namespace. Los proyectos
usan `using static Edison.Contratos.Edison;` y escriben `EdisonBase` o `EdisonClient`.

### 7.4 Contrato de RabbitMQ

- Exchange **`edison.eventos`**, de tipo **topic** y **durable**.
- Mensajes en JSON (`System.Text.Json`), con `Persistent = true` y `MessageId` = `eventoId` (GUID).
- Quien publica usa **publisher confirms**.
- Todas las colas son **durables**. Las declara y las bindea cada consumidor, y **además el servidor
  al arrancar**. Un mensaje que llega a un exchange sin colas se descarta, así que sin esto se
  perderían los eventos de un servicio que todavía nunca arrancó.

| Routing key | Lo publica | Cuándo | Campos |
|---|---|---|---|
| `reserva.confirmada` | servidor | `ProcesarAsync`, incluidas las que retoma al arrancar | `eventoId`, `reservaId`, `usuario`, `modelo`, `precio`, `fecha` |
| `reserva.cancelada` | servidor | `CancelarAsync` | ídem |
| `venta.registrada` | servidor | al registrar la venta (SP3) | `eventoId`, `ventaId`, `reservaId`, `pagoId`, `comprador`, `modelo`, `descripcion`, `fechaEntrega`, `monto`, `fecha`, `webhookUrl?` |
| `modelo.modificado` | servidor | alta, modificación, cambio de imagen, y toda confirmación o cancelación (cambian los disponibles) | `eventoId`, `modelo`, `precio`, `disponibles`, `fecha` |
| `modelo.eliminado` | servidor | baja | `eventoId`, `modelo`, `fecha` |

| Cola | Bindings | La consume |
|---|---|---|
| `estadisticas` | `reserva.confirmada`, `reserva.cancelada`, `venta.registrada` | estadísticas |
| `comprobantes.ventas` | `venta.registrada` | comprobantes, con N instancias en competencia |
| `web.catalogo` | `modelo.*` | web |
| `pagos.acreditados` | ninguno: se publica por el exchange default | servidor |

`PagoAcreditado` lleva `eventoId`, `pagoId`, `reservaId`, `usuario`, `monto`, `fecha` y
`webhookUrl?`.

**Tipos (`Edison.Contratos`):** `eventoId` es `Guid`; `reservaId`, `ventaId`, `pagoId` y `disponibles`,
`int`; `precio` y `monto`, `long`; `fecha` y `fechaEntrega`, `DateTime` en ISO 8601. El JSON va en
camelCase y se lee con `ContratoJson.Opciones`: si falta un campo obligatorio da `JsonException`, y el
mensaje se trata como JSON inválido.

**Reglas para los consumidores:**
- **Ack manual después de procesar** (`autoAck: false`).
- La entrega es *at-least-once*, así que todo consumidor tiene que tolerar duplicados:
  - la venta, con `ventas.pago_id UNIQUE`;
  - estadísticas, con `reserva_id` y `venta_id` como PK de sus tablas;
  - comprobantes, con un archivo por `ventaId` que se sobrescribe.
- Un mensaje que no se puede leer (JSON inválido) se rechaza **sin requeue** y se loguea. Si no,
  vuelve a la cola una y otra vez (*poison message*, teórico de MOM).
- Comprobantes usa `prefetchCount: 1` (fair dispatch).

**Publicación:** después del commit. Si el broker no responde, se loguea y se reintenta. El outbox
transaccional queda como mejora para el PDF.

### 7.5 APIs REST y WebSocket

| Servicio | Endpoint | Para qué |
|---|---|---|
| pagos | `POST /pagos` `{reservaId, usuario, webhookUrl?}` → 201 | SGP1 |
| pagos | `POST /pagos/{id}/procesamiento[?resultado=…]` | SGP2; si se rechaza, llama a `LiberarPago` |
| pagos | `GET /pagos/{id}`, `GET /reservas/{id}/pagos`, `GET /pagos?usuario=` | SGP3 y CWP4 |
| web | `POST /api/login`, `GET /api/catalogo`, `GET /api/reservas`, `POST /api/pagos`, `GET /api/pagos` | CWP1, CWP2 y CWP4 |
| web | `WS /ws/catalogo` | CWP3 |
| estadísticas | `GET /estadisticas/modelos/{nombre}` | SEC1 |
| estadísticas | `GET /estadisticas[?desde&hasta&top]` | SEC2 y CA2 |
| estadísticas | `WS /ws/estadisticas/modelos/{nombre}` | CA1: el estado al conectarse y uno nuevo por cada evento |

**Web:**
- Todo menos `/api/login` y `/api/catalogo` lleva `Authorization: Bearer`.
- **JWT** firmado con HS256 (`JWT_CLAVE`), con el usuario en `sub` y una expiración de
  `JWT_MINUTOS`.
- El **logout** descarta el token en el navegador. No hay sesión en el servidor (stateless), y la
  expiración corta acota el riesgo.
- En `POST /api/pagos` el usuario sale **del token**, nunca del cuerpo.
- `/ws/catalogo` manda un JSON por cada evento de `web.catalogo`: `{tipo, id, nombre, precio,
  disponibles}`, con `tipo` igual a la routing key. Con `modelo.eliminado`, `precio` y `disponibles` van
  en `null`. El navegador no manda nada.

**Errores:** llevan un cuerpo `{ "error": "…" }` además del status.

**Pagos (OPRED-125):** `POST /pagos` inserta el pago `Pendiente`, llama a `AsociarPago` (deadline de
5 s) y fija el monto. `404` reserva inexistente o ajena; `409` reserva no confirmada, cancelada,
rechazada o con pago; `400` JSON mal formado; `422` datos inválidos, incluido `usuario` faltante;
`503` servidor principal no disponible. Todos con `{error}`. Si el servidor confirma que no asoció, el
pago se borra. Si la respuesta es ambigua (`Unavailable`, `DeadlineExceeded`, `Error` o una excepción),
se intenta `LiberarPago`; si esa liberación tampoco se puede confirmar, el pago se conserva
`Pendiente` y sin monto para no dejar la reserva apuntando a una fila borrada. Esa ventana sin
transacción distribuida queda como limitación conocida.

**Pagos (OPRED-126):** los tres GET de consulta devuelven el mismo `Pago` del `201` de SGP1, con
`estado` como texto y ordenados por `id`. `GET /pagos/{id}` da `404` con `{error}` si no existe y no
usa gRPC: si el servidor principal está caído, sigue respondiendo. `GET /reservas/{id}/pagos` da
`404` si la reserva no existe (lo pregunta con `ExisteReserva`), `200` con la colección vacía si
existe y no tiene pagos, y `503` si el servidor no está disponible. `GET /pagos?usuario=` es un
filtro **opcional** por query string, como los de estadísticas: sin `usuario` devuelve toda la
colección, y si supera los 255 caracteres, `400`. Los tres son solo lectura: el repositorio de
OPRED-119 ya tenía las consultas y no hay lógica de negocio nueva. Cualquier otro error de gRPC
(`Unimplemented` si la imagen del servidor es anterior al RPC) es `500` y queda en el log. Un id que no
es entero (`/pagos/abc`) no matchea la ruta, y `UseStatusCodePages` le pone igual el `{error}` al `404`.

**Pagos (OPRED-134):** `POST /pagos/{id}/procesamiento` espera `SEGUNDOS_PROCESAMIENTO_PAGO` (la
demora simulada) y deja el pago `Acreditado` o `Rechazado`: al azar, o forzado con
`?resultado=acreditado|rechazado`. Cualquier otro valor da `400`. Responde `200` con el mismo `Pago`
de SGP3, `404` si no existe y `409` si ya se procesó o todavía no tiene monto. El `UPDATE` es uno solo y
condicionado, así que de dos procesamientos simultáneos pasa uno y el otro recibe `409`. Acreditado
encola `PagoAcreditado` (SGP4). Rechazado llama a `LiberarPago` **después** del `UPDATE`: liberando antes,
un acreditado simultáneo dejaría una reserva que ya no apunta a su pago, y el servidor descartaría la
notificación. Si la liberación no se confirma (servidor caído), el pago queda `Rechazado` y se responde
`503`. Repetir el procesamiento de un rechazado reintenta la liberación: `200` si ahora la confirma,
`409` si ya estaba hecha y `503` si sigue sin respuesta. Es la única excepción a "procesado → `409`", y
es seguro porque `LiberarPago` solo libera si la reserva sigue apuntando a ese pago. No se vuelve a
`Pendiente`: un `DeadlineExceeded` puede haber liberado igual.

### 7.6 Datos

- **Un solo contenedor MySQL con tres bases:** `edison` (el servidor), `edison_pagos` y
  `edison_estadisticas`. Cada servicio usa la suya y ninguno lee la de otro.
- **`init.sql`** crea las dos nuevas y le da al usuario `edison` un `GRANT` explícito sobre ellas,
  porque la imagen solo le da permisos sobre `MYSQL_DATABASE`. Como siempre, corre solo con el
  volumen vacío (`docker compose down -v`).
- El volumen de MySQL pasa a llamarse **`edison-db-ob3`** (en el Ob2 era `edison-db`, §6.1 y §6.3):
  con el volumen del Ob2 en la misma máquina no correría `db/init.sql`, y faltarían las columnas y
  las bases nuevas. Si en la máquina ya se corrió una versión anterior del Ob3, antes hay que hacer
  `docker compose down -v`.

| Base | Cambios |
|---|---|
| `edison` | `reservas.precio` (congelado al reservar); `reservas.pago_id` (nullable); estado `Vendida`, que también cuenta en `Disponibles` y `Activas`; tabla `ventas (id, reserva_id, pago_id UNIQUE, monto, fecha)` |
| `edison_pagos` | `pagos (id, reserva_id, usuario, monto, estado, webhook_url, fecha_creacion, fecha_procesado)`, con estados `Pendiente`, `Acreditado` y `Rechazado` |
| `edison_estadisticas` | `reservas (reserva_id PK, modelo, cancelada)`: se inserta al confirmar y se marca al cancelar (OPRED-132: marca y no borrado, así un `reserva.confirmada` repetido después no la vuelve a contar); SEC1 cuenta las no canceladas por modelo. `ventas (venta_id PK, reserva_id, modelo, monto, fecha)`: de acá salen el filtro por fecha y el ranking. Las PK hacen idempotente el consumo |

### 7.7 Configuración y Docker

Siguen las reglas del §6.2: variables de entorno, sin defaults en el código y con los defaults en el
`ENV` del Dockerfile. Los servicios ASP.NET toman su puerto de la variable estándar
`ASPNETCORE_HTTP_PORTS`.

| Servicio | Puerto | Variables nuevas |
|---|---|---|
| servidor | 6000 (TCP) y **5000** (gRPC, HTTP/2) | `GRPC_PUERTO`, `RABBITMQ_*` |
| pagos | 5001 | `DB_CONEXION`, `SERVIDOR_GRPC_URL`, `NOTIFICAR_PAGOS_ACREDITADOS`, `SEGUNDOS_PROCESAMIENTO_PAGO`, `RABBITMQ_*` |
| web | 5002 (se abre en el navegador) | `SERVIDOR_GRPC_URL`, `PAGOS_URL`, `JWT_CLAVE`, `JWT_MINUTOS`, `RABBITMQ_*` |
| estadísticas | 5003 | `DB_CONEXION`, `RABBITMQ_*` |
| comprobantes | sin puerto (se escala) | `CARPETA_COMPROBANTES_VENTA`, `SEGUNDOS_GENERACION_COMPROBANTE`, `RABBITMQ_*` |
| admin | sin puerto | `ESTADISTICAS_URL` |
| rabbitmq | 5672 y 15672 (consola) | `RABBITMQ_DEFAULT_USER` y `RABBITMQ_DEFAULT_PASS`, del `.env` |

`RABBITMQ_*` son `RABBITMQ_HOST`, `RABBITMQ_USUARIO` y `RABBITMQ_PASSWORD`. Las contraseñas del
broker y `JWT_CLAVE` van en el `.env`.

**Criterio del compose.** Todo secreto sale del `.env`, que no se sube: `MYSQL_PASSWORD`,
`MYSQL_ROOT_PASSWORD`, `RABBITMQ_PASSWORD` y `JWT_CLAVE`. También salen de ahí `RABBITMQ_USUARIO` y
`NOTIFICAR_PAGOS_ACREDITADOS`. Las seis van con `:?`, así que compose avisa y no arranca si falta
alguna. Al repo se sube `.env.example`, con contraseñas ficticias, y se copia con
`cp .env.example .env`. Lo que queda escrito bajo `environment:` son nombres de servicios de la red
interna (`db`, `rabbitmq`, `servidor` y `pagos`, en `DB_CONEXION`, `RABBITMQ_HOST`,
`SERVIDOR_GRPC_URL` y `PAGOS_URL`) y datos no secretos (`MYSQL_DATABASE`, `MYSQL_USER` y `TZ`), como
en el compose del teórico. En `DB_CONEXION` lo único secreto es la contraseña, y se interpola desde
el `.env`. `MYSQL_USER` y los nombres de las bases no pasan a variables porque `db/init.sql` los usa
fijos en sus `GRANT`.

**Imágenes:**
- El servidor es **multi-stage**: build con `sdk:10.0` y etapa final con `aspnet:10.0` (aspnet y no
  runtime, porque hospeda Kestrel). Antes de cambiarlo se mide el single-stage actual, para tener
  números con qué comparar (OPRED-118). Resultado en [`imagen-servidor.md`](imagen-servidor.md): la imagen
  baja de 1.572 MB a 368 MB (−77 %) y la memoria de 89 MiB a 28 MiB (−69 %), medido el 22/11 con el
  servidor de la entrega. La primera medición, del 12/11, era anterior a gRPC y RabbitMQ.
- El resto es de una sola etapa, como en el teórico.

**RabbitMQ:**
- Imagen `rabbitmq:4-management`, la del teórico.
- Volumen `edison-rabbitmq`. Sin él, los mensajes persistentes no sobreviven a recrear el
  contenedor. Además lleva `hostname: rabbitmq` fijo: RabbitMQ guarda los datos bajo
  `rabbit@<hostname>`, y con el hostname por defecto (el ID del contenedor) arranca vacío al
  recrearlo aunque el volumen sea el mismo (probado en OPRED-116).
- Healthcheck `rabbitmq-diagnostics -q ping`, y todos los servicios dependen de él con
  `service_healthy`.

**Comprobantes:** sin `container_name` ni puerto, para poder escalarlo con
`docker compose up -d --scale comprobantes=3`, y con un bind mount `./data/comprobantes-venta`.

**Admin:** perfil `admin` con tty, como el cliente (§6.3).
