# Arquitectura del Ob3 y diseño de sus componentes (OPRED-145)

Secciones del PDF para los puntos 1, 2, 3, 4, 6, 9 y 10 de la letra. Las decisiones de fondo están en
[`decisiones.md` §7](decisiones.md#7-obligatorio-3--kickoff-opred-106-3110); acá se explican para el
lector del PDF. Las referencias con `§` son de ese documento; las que no lo llevan (3.4, sección 4)
son de este.

## 1. Arquitectura (punto 1)

El Ob3 agrega ventas al sistema de reservas: una reserva confirmada pasa a venta cuando se acredita su
pago. Son siete módulos, más un proyecto con los contratos que comparten y dos servicios de
infraestructura.

| Módulo | Proyecto | Tecnología | Expone | Usa |
|---|---|---|---|---|
| Servidor principal | `Edison.Server` | .NET 10, ASP.NET Core (Kestrel) | protocolo TCP propio (6000) y gRPC (5000) | MySQL `edison`, RabbitMQ |
| Cliente principal | `Edison.Client` | consola .NET 10, sin funcionalidad nueva | | TCP del servidor |
| Servidor de pagos | `Edison.Pagos` | ASP.NET Core | REST (5001) | gRPC del servidor, MySQL `edison_pagos`, RabbitMQ |
| Cliente web de pagos | `Edison.Web` | backend ASP.NET Core y página HTML/JS estática | REST `/api/*` y WebSocket (5002) | gRPC del servidor, REST de pagos, RabbitMQ |
| Servidor de estadísticas | `Edison.Estadisticas` | ASP.NET Core | REST y WebSocket (5003) | RabbitMQ, MySQL `edison_estadisticas` |
| Servidor de comprobantes | `Edison.Comprobantes` | servicio .NET sin puerto, escalable | | RabbitMQ, webhook externo |
| Cliente administrativo | `Edison.Admin` | consola .NET 10 | | REST y WebSocket de estadísticas |
| Contratos | `Edison.Contratos` | biblioteca: `edison.proto` y los eventos | | |
| Base de datos | `db` | MySQL 8.4, un contenedor con tres bases | 3306 | |
| Broker | `rabbitmq` | RabbitMQ 4 con consola de administración | 5672 y 15672 | |

El servidor principal sigue siendo el dueño de usuarios, modelos y reservas. Los demás servicios no
leen su base: le piden lo que necesitan por gRPC o se enteran de los cambios por RabbitMQ. Cada
servicio tiene su propia base, y ninguno lee la de otro.

![Diagrama de componentes UML](diagramas/componentes-ob3.svg)

*Diagrama de componentes. Cada dependencia lleva la tecnología con la que se comunican.*

### Despliegue

Todo corre con Docker Compose en una red `edison`. RabbitMQ va en Docker, como pide la letra, con
volumen propio para que los mensajes persistentes sobrevivan a recrear el contenedor. Comprobantes no
tiene puerto ni `container_name`, para poder escalarlo con
`docker compose up -d --scale comprobantes=3` (SC2).

![Diagrama de despliegue UML](diagramas/despliegue-ob3.svg)

*Diagrama de despliegue del compose (§7.7): nueve servicios. `cliente` y `admin` son de consola y
tienen perfil propio, así que se lanzan con `docker compose run`.*

## 2. Comunicación entre componentes (punto 3)

El criterio sale de la comparación del teórico entre RPC y MOM (RPC, p. 20): "es como contrastar el
servicio telefónico con el servicio Postal". Una llamada telefónica necesita a los dos del otro lado
al mismo tiempo, y el que llama espera la respuesta. Una carta no: se deja en el correo y el otro la
lee cuando puede.

- Donde el que llama **necesita la respuesta para seguir**, RPC (gRPC).
- Donde el otro lado **puede estar caído y el aviso no se puede perder**, MOM (RabbitMQ).
- Lo que se **prueba desde Postman** y lo que consume el navegador, REST.
- Donde el **servidor tiene que empujar** datos a un cliente, WebSocket.
- Hacia una **plataforma externa**, webhook.

| De → a | Mecanismo | Para qué | Por qué este y no otro |
|---|---|---|---|
| Pagos y web → servidor | **gRPC** unario | login, catálogo, reservas confirmadas del usuario, asociar y liberar un pago, y comprobar que una reserva existe (SGP3) | Pagos no puede devolver `201` sin saber si la reserva se puede pagar y por cuánto: necesita la respuesta en el momento. Un request/reply sobre colas obligaría a correlacionar respuestas y manejar timeouts a mano. Contra REST: hay un solo contrato tipado (`edison.proto`) que genera cliente y servidor, y los errores viajan como `StatusCode` (`NotFound`, `FailedPrecondition`, `Unauthenticated`). Son llamadas internas, no se prueban desde Postman. |
| Servidor → estadísticas, comprobantes y web | **RabbitMQ**, exchange topic `edison.eventos` | reservas confirmadas y canceladas, ventas, cambios de modelos | SP2 pide que los eventos no se pierdan si un servicio está caído y que cada uno reciba solo los suyos. Con gRPC o REST el servidor tendría que conocer a cada consumidor, reintentar cuando no está y guardar lo que no pudo entregar. Con el broker publica una vez, y cada cola guarda lo suyo hasta que su consumidor vuelve. |
| Pagos → servidor | **RabbitMQ**, cola `pagos.acreditados` | pagos acreditados (SGP4) | Si el servidor está caído cuando se acredita el pago, la notificación tiene que esperarlo. Con gRPC, pagos tendría que guardar y reintentar las notificaciones pendientes: sería escribir una cola a mano. Va por el exchange default directo a la cola: hay un solo consumidor y no hace falta enrutar. |
| Web y Postman → pagos; admin y Postman → estadísticas; navegador → web | **REST** | registrar, procesar y consultar pagos; consultar estadísticas; la API del navegador | La letra pide una colección de Postman, y HTTP con JSON es lo que hablan Postman y el `fetch` del navegador. Los datos son recursos con URL propia (`/pagos/{id}`, `/reservas/{id}/pagos`, `/estadisticas/modelos/{nombre}`). La web usa la misma API de pagos en vez de un segundo contrato. |
| Web → navegador; estadísticas → admin | **WebSocket** | precio y stock en vivo (CWP3); estadísticas de un modelo en vivo (CA1) | Hay que mostrar el cambio sin que el usuario recargue. Con *short polling* se piden datos aunque no haya cambios, y el cambio llega tarde según el intervalo. *Long polling* reabre la conexión después de cada cambio (REST, p. 56). SSE alcanzaría para un solo sentido; se usa WebSocket porque la letra lo exige, porque el navegador lo trae nativo (WebSockets, p. 3) y porque .NET tiene `ClientWebSocket` para la consola de admin. |
| Comprobantes → plataforma externa | **Webhook** | avisar que el comprobante de una venta está listo (SC3) | Una plataforma externa (webhook.site, Discord) no puede leer nuestras colas ni conviene que pregunte cada tanto: el webhook es el *callback* HTTP que la llama cuando pasa el evento (REST, p. 62). La URL es opcional y viene con cada pago (§7.2). |

Las cinco tecnologías se usan y todas con el modelo asincrónico de .NET: los métodos del servicio
gRPC son `async`, RabbitMQ usa la API async de `RabbitMQ.Client` 7 (`BasicPublishAsync`,
`AsyncEventingBasicConsumer`, `BasicAckAsync`), y los controladores REST, el WebSocket y el webhook
usan `async`/`await` de ASP.NET Core y `HttpClient`.

## 3. Decisiones de diseño (punto 4)

### 3.1 Exchange topic

Los eventos salen por un solo exchange, `edison.eventos`, de tipo **topic**. Cada consumidor tiene su
cola, bindeada solo a las routing keys que le interesan (MOM, p. 37):

| Cola | Bindings | La consume |
|---|---|---|
| `estadisticas` | `reserva.confirmada`, `reserva.cancelada`, `venta.registrada` | estadísticas |
| `comprobantes.ventas` | `venta.registrada` | comprobantes, con varias instancias en competencia |
| `web.catalogo` | `modelo.*` | web |
| `pagos.acreditados` | ninguno: se publica por el exchange default | servidor |

- **Contra fanout:** todas las colas recibirían todos los eventos, y SP2 pide que cada sistema reciba
  únicamente los que le interesan.
- **Contra direct:** también filtra, pero solo por clave exacta. Con topic, la web se suscribe a
  `modelo.*` con un binding, y un evento de modelo nuevo le llega sin tocar nada.

### 3.2 Que los eventos no se pierdan

SP2 pide que un evento no se pierda si el servicio que lo espera está caído. Hacen falta todas estas
piezas; con una sola que falte, el evento se pierde en algún caso:

- **Exchange y colas durables, y mensajes persistentes** (`Persistent = true`): sobreviven a un
  reinicio del broker. El contenedor de RabbitMQ tiene volumen y `hostname` fijo, porque RabbitMQ
  guarda los datos bajo `rabbit@<hostname>`.
- **El servidor declara y bindea las colas de todos los consumidores al conectarse.** Un mensaje
  publicado a un exchange sin colas se descarta: sin esto, se perderían los eventos de un servicio que
  todavía no arrancó nunca. Cada consumidor también las declara, y la primera declaración las crea.
- **Publisher confirms y `mandatory`**: el `await` de la publicación vuelve cuando el broker guardó el
  mensaje, y falla si no lo pudo enrutar a ninguna cola.
- **Se publica después del commit**, en `PublicadorEventos`: quien cambia algo solo encola, y una
  sola tarea publica en orden. Si el broker no está, reintenta cada 5 s sin trabar al cliente TCP ni a
  la tarea de la reserva.

**Limitación conocida:** la cola de `PublicadorEventos` está en memoria. Si el servidor se cierra con
el broker caído, lo que no se publicó en 3 s se pierde (las ventas no, ver 3.4). La mejora es un
*outbox* transaccional: guardar el evento en la misma transacción que el cambio y publicarlo desde la
base.

### 3.3 El orden de los eventos

La cola respeta el orden en que se encola, no el orden de los commits. Eso deja dos carreras:

- **Eventos de un modelo.** Si dos clientes cambian el mismo modelo a la vez, uno puede leer el estado
  viejo y encolarlo después del nuevo, y la web se queda con un precio o un stock viejos. Lo mismo con
  una baja y una alta del mismo nombre. Por eso `Servidor.PublicarModeloAsync` lee el modelo y encola su
  evento en un solo paso, con un `SemaphoreSlim`. Publica el estado que encuentra: `modelo.modificado`
  si está y `modelo.eliminado` si ya no está, también desde la baja. Como cada uno lee después de su
  commit y en turno, el último evento de un nombre es su estado final.
  - `SemaphoreSlim` y no `lock`: adentro hay un `await` (el `SELECT`), y en un `lock` no se puede.
  - Uno solo para todos los modelos y no uno por modelo: lo que protege es un `SELECT` por clave
    primaria y un encolado, así que el costo es chico y no hay un diccionario de semáforos que limpiar.
- **El catálogo en la página (CWP3).** La web no guarda el catálogo: reenvía cada evento de
  `web.catalogo` a los navegadores de `/ws/catalogo`. Lo que cambie con el socket cerrado no le llega a
  esa pestaña, así que la página pide `GET /api/catalogo` recién con el socket abierto, y otra vez al
  reconectarse. Un cambio que llega mientras el GET está en camino espera y se aplica después: el GET
  pudo leer antes que ese cambio, y aplicado al revés lo pisaría. Si el GET falla, no se aplica ningún
  cambio suelto (la tabla quedaría a medias): se cierra el socket y se reintenta. Y solo pinta la
  conexión que sigue abierta: la respuesta de un socket que se cerró con el GET en camino se descarta,
  porque puede ser más vieja que la de la conexión nueva. Como los eventos llegan en orden
  (prefetch 1 y un solo consumidor), el último que se aplica de cada modelo es su estado final.
- **Confirmación y cancelación de una reserva.** Al cancelar se espera a que termine la tarea de esa
  reserva (`CancelarTareaReservaAsync`): si la confirmó justo antes, `reserva.confirmada` ya está
  encolada y `reserva.cancelada` sale después, en el orden de la base.

### 3.4 Una notificación, una venta (SP3)

RabbitMQ entrega *at least once*: si el consumidor no confirma, el mensaje se reenvía (MOM, p. 50).
Para que cada pago se procese una sola vez, el teórico combina esa entrega con un consumidor
idempotente (MOM, p. 53). En `ConsumidorPagos`:

- **Ack manual**, con `prefetchCount: 1`.
- **La venta es idempotente.** En una transacción,
  `UPDATE reservas SET estado = 'Vendida' WHERE id = @r AND pago_id = @p AND estado = 'Confirmada'` y,
  si cambió la fila, el `INSERT` en `ventas`. Un pago repetido ya no encuentra la reserva confirmada, y
  además `ventas.pago_id` es `UNIQUE`.
- **El ack va recién cuando el broker confirmó `venta.registrada`**
  (`PublicadorEventos.PublicarConfirmadoAsync`). Si el ack fuera apenas después del commit y el
  servidor cayera antes de publicar, el pago ya no volvería y estadísticas y comprobantes nunca se
  enterarían de la venta.
- **Un pago repetido vuelve a publicar la misma venta.** Cubre el caso de un servidor que cayó entre
  el commit y la confirmación. Estadísticas (`venta_id` como clave primaria) y comprobantes (un archivo
  por venta que se sobrescribe) toleran el duplicado.
- **Un mensaje que no se puede leer se rechaza sin volver a la cola.** Si no, vuelve una y otra vez
  (*poison message*). Lo mismo con un pago de una reserva que no lo tiene asociado: reintentarlo no lo
  arregla.
- **Con MySQL caído**, espera 5 s y lo devuelve a la cola.

### 3.5 `AsociarPago` como única fuente de la regla

Registrar un pago (SGP1) llama por gRPC a `AsociarPago`, que es una sola sentencia:

```sql
UPDATE reservas SET pago_id = @p
WHERE id = @r AND usuario = @u AND estado = 'Confirmada' AND pago_id IS NULL
```

- Cubre SGP1 (solo reservas confirmadas y sin otro pago), la regla de SP1 de no cancelar una reserva
  con pago, y la de CWP4 (la reserva tiene que ser del usuario autenticado).
- Pagos no repite la validación: no tiene los datos, y dos copias de la regla terminan distintas.
- La carrera con una cancelación la decide la base, porque cancelar también exige `pago_id IS NULL`.
- Si no cambia ninguna fila, un `SELECT` aparte solo elige el error: `NotFound` si la reserva no existe
  o es de otro usuario (sin decir cuál, para no revelar reservas ajenas) y `FailedPrecondition` si no
  se puede pagar.
- Si el pago se rechaza, `LiberarPago` saca el `pago_id`, y la reserva se puede volver a pagar o
  cancelar.

**En `Edison.Pagos`:** `POST /pagos` valida el cuerpo, inserta el pago `Pendiente` (para tener el
`pagoId`), llama a `AsociarPago` y fija el monto devuelto. Si el servidor responde `NotFound` o
`FailedPrecondition`, borra el pago y devuelve 404/409; si no está disponible, 503. Las dos llamadas
gRPC tienen deadline de 5 s. Si la respuesta de `AsociarPago` es ambigua, intenta `LiberarPago` antes
de borrar; si esa liberación tampoco se confirma, conserva el pago `Pendiente` y sin monto para no
dejar la reserva apuntando a una fila borrada. Esa ventana sin transacción distribuida es una
limitación conocida. Un JSON mal formado es 400 y los datos inválidos, 422, incluido `usuario`
faltante. Un doble click crea un segundo pago, pero `AsociarPago` falla y se borra. El procesamiento
(SGP2) y la notificación (SGP4) están en 4.2.

**Consultar (SGP3):** los tres GET no agregan lógica de negocio; el repositorio ya tenía las
consultas desde OPRED-119. `GET /pagos/{id}` es un `SELECT` por PK: `404 {error}` si no hay fila y
no llama al servidor, así que sigue funcionando con el servidor caído. `GET /reservas/{id}/pagos`
sí necesita al servidor, porque `edison_pagos` no tiene la tabla `reservas` (3.7): le pregunta con
`ExisteReserva` (deadline de 5 s) y distingue `404` (no existe) de `503` (no se pudo comprobar);
cualquier otro error de gRPC es un `500` que queda en el log. Si existe y no tiene pagos, `200 []`.
A diferencia del `404` de `POST /pagos`, esto sí dice si una reserva existe: pagos es un servicio
interno sin autenticación (§7.2), y la página no lo llama: pasa por la web, que usa el usuario del
token. `GET /pagos?usuario=` es un filtro **opcional** por query string, como los de estadísticas:
sin `usuario`, la colección completa. Un id que no es entero (`/pagos/abc`) no llega al controller,
y aun así el `404` lleva `{error}`. La asociación navegable del teórico de REST es justamente
`/reservas/{id}/pagos`: el path dice a qué recurso pertenece la colección.

### 3.6 gRPC dentro del proceso del servidor

El servicio gRPC (`ServicioGrpc`) corre en Kestrel, con HTTP/2 en el puerto 5000, en el mismo proceso
que el listener TCP del Ob2. Por eso el servidor pasó a `Microsoft.NET.Sdk.Web`.

- **Comparte los repositorios**: las reglas de reservas y pagos están en un solo lugar.
- **Comparte el token de cierre**: el del host (`ApplicationStopping`), que atiende `Ctrl+C` y el
  `SIGTERM` de `docker stop`.
- **Contra un servicio aparte:** tendría que leer la base `edison` por su cuenta y duplicar las
  reglas.

Hay un solo `edison.proto`, en `Edison.Contratos`, y todos lo referencian. El ejemplo de clase lo
copia en cada proyecto, y las copias se desincronizan.

### 3.7 Una base por servicio

- Un solo contenedor MySQL con tres bases: `edison`, `edison_pagos` y `edison_estadisticas`.
- Cada servicio usa la suya y ninguno lee la de otro. Por eso el servidor guarda el `pago_id` sin
  clave foránea.
- Un contenedor y no tres porque alcanza para el volumen del obligatorio y simplifica el compose.

### 3.8 Multi-stage en el servidor

La letra exige multi-stage en el servidor principal y pide justificarlo con números. La etapa de build
usa `sdk:10.0` y la final `aspnet:10.0` (no `runtime`, porque hospeda Kestrel). Se midió el mismo
servidor, el de la entrega (con gRPC y RabbitMQ), construido de las dos formas: con el Dockerfile
single-stage del Ob2 aplicado al servidor de hoy y con el multi-stage del repo. La medición completa
está en [`imagen-servidor.md`](imagen-servidor.md).

| Medida | Single-stage (Dockerfile del Ob2) | Multi-stage (Ob3) |
|---|---|---|
| Tamaño de la imagen | 1.572 MB | 368 MB (−77 %) |
| Lo propio sobre la imagen base | 268 MB | 3,4 MB |
| Trae SDK y código fuente | sí | no |
| Memoria del contenedor | 89 MiB | 28 MiB (−69 %) |
| Arranque hasta "escuchando" | 1,2 s | 0,7 s |
| Build con un `.cs` cambiado | 4,6 s | 4,5 s |

La imagen final no lleva el compilador ni las fuentes: pesa y ocupa menos, y tiene menos superficie de
ataque. El build con un `.cs` cambiado tarda lo mismo de las dos formas.

El resto de los servicios usa una sola etapa, como en el teórico: la letra solo pide multi-stage para
el servidor principal.

### 3.9 Ejemplos de clase: qué seguimos y dónde nos apartamos

Los ejemplos de clase muestran la forma de cada tecnología, y la seguimos:

- RabbitMQ con la API async de `RabbitMQ.Client` 7.
- Comprobantes como el *worker queue*: cola durable, `prefetchCount: 1` y ack después de procesar.
- gRPC con `Sdk.Web` y `Grpc.AspNetCore` en el servidor. Los clientes (pagos y web) arman el canal con
  `GrpcChannel.ForAddress` y usan el `EdisonClient` generado. Hay un solo canal por proceso,
  reutilizado: crear uno por llamada abriría una conexión HTTP/2 nueva cada vez.
- WebSocket con `UseWebSockets()` y `AcceptWebSocketAsync` en el servidor. El navegador usa
  `new WebSocket(...)` en JS puro y mensajes en JSON.

Nos apartamos en lo que el ejemplo simplifica para mostrar una sola idea y el obligatorio no puede:

| Ejemplo de clase | Nosotros | Por qué |
|---|---|---|
| El suscriptor del exchange topic declara una cola temporal (`QueueDeclareAsync()` sin nombre: exclusiva y que se borra al desconectarse) | Colas durables con nombre fijo, declaradas también por el servidor (3.1) | Con una cola temporal, un evento publicado mientras la web está caída no tiene a dónde ir. Se perdería, y SP2 pide que no. Además, el servidor publica con `mandatory`, así que reintentaría ese evento, y como publica en orden frenaría también las reservas y las ventas de atrás (3.2). |
| `autoAck: true` | Ack manual después de procesar (3.4) | Con autoAck, un mensaje se da por entregado al recibirlo, y si el consumidor cae a mitad del trabajo se pierde. |
| La lista de sockets conectados es una `List<WebSocket>` estática, y el broadcast escribe en cada socket sin coordinar | Una colección segura para varios hilos (*thread-safe*), y un solo envío a la vez por socket | Los clientes se conectan y desconectan desde varias tareas a la vez. Un `WebSocket` no admite dos `SendAsync` simultáneos, y acá dos eventos de RabbitMQ seguidos pueden llegar a mandarse juntos. |
| Recibe con un buffer de 4 KB sin mirar `EndOfMessage` | El cliente administrativo, el único programa .NET nuestro que lee mensajes de un WebSocket, junta los pedazos hasta `EndOfMessage`. Los dos servidores WebSocket (web y estadísticas) solo leen para enterarse del cierre y descartan lo que llegue; al enviar, cada mensaje va entero (`endOfMessage: true`) | Un mensaje más largo que el buffer llegaría cortado. A los servidores no les llegan mensajes: ni la página ni el cliente administrativo mandan nada por el socket. En la página, el `WebSocket` del navegador ya entrega cada mensaje entero. |
| `CancellationToken.None`, y `Console.ReadLine()` para que no termine el proceso | El token de cierre del host (§6.5) en todos los servicios. Al cancelarse, cada WebSocket manda su aviso de cierre y, si el otro lado no contesta en 2 s, se corta. La lectura de esos sockets queda con `CancellationToken.None` a propósito | `docker stop` tiene que cerrar ordenado, y en Docker no hay consola. En .NET, cancelar un `ReceiveAsync` aborta el socket y el aviso de cierre no sale. |
| `while (true)` en el productor de tareas | Toda condición de salida va en el `while` (reglas del repo) | Lo pidieron así en clase. |
| `localhost` y puertos fijos en el código | Variables de entorno sin defaults (§6.2) | En Docker cada servicio está en otro contenedor. |
| La página del chat la sirve nginx, y la API habilita CORS para cualquier origen | La página sale del `wwwroot` del backend web | Un solo origen, sin CORS. La página solo habla con la web, que traduce a gRPC y a REST. Pagos y el gRPC del servidor no piden token: son servicios internos sin autenticación (§7.2). El compose publica sus puertos (5001 y 5000) al host para Postman y para correr servicios con `dotnet run`, así que quien llega a ellos opera sin iniciar sesión; en un despliegue real quedarían solo en la red interna. |
| Dockerfile con la imagen del SDK y `dotnet run` | Multi-stage en el servidor principal (3.8) | Lo exige la letra del Ob3. |
| El `.proto` copiado en cada proyecto | Uno solo, en `Edison.Contratos` (3.6) | Las copias se desincronizan. |

En clase también se vio SSE para que el servidor empuje datos. La razón para usar WebSocket está en la
sección 2.

## 4. Diseño de cada componente (punto 2)

Una subsección por módulo: sus clases, qué hace cada una y el flujo principal.

### 4.1 Servidor principal (`Edison.Server`)

| Clase | Responsabilidad |
|---|---|
| `Program` | Lee la configuración, espera a MySQL, arma `PublicadorEventos`, `Servidor` y `ConsumidorPagos`, y levanta Kestrel con el servicio gRPC. Define el orden de cierre. |
| `Servidor` | Acepta clientes TCP y les da un `ManejadorCliente` con su `Task`; programa una `Task` por reserva pendiente (Ob2). Publica `reserva.confirmada` y, con `PublicarModeloAsync`, el estado de un modelo. |
| `ManejadorCliente` y `Handlers*` | El protocolo TCP del Ob1 y el Ob2. Cancelar una reserva con pago da el error `RESERVA_CON_PAGO`; alta, modificación, imagen, baja y cancelación publican sus eventos. |
| `ServicioGrpc` | Los seis métodos de `edison.proto`: `Login`, `Catalogo`, `ReservasConfirmadas`, `AsociarPago`, `LiberarPago` y `ExisteReserva`. Traduce los resultados del repositorio a `StatusCode`. |
| `PublicadorEventos` | Una cola en memoria y una tarea que publica en orden, con confirms y `mandatory`, reintentando cada 5 s. Declara exchange, colas y bindings al conectar. `PublicarConfirmadoAsync` avisa cuando el broker confirmó. |
| `ConsumidorPagos` | Consume `pagos.acreditados`, registra la venta y publica `venta.registrada` (3.4). |
| `RepositorioModelos` | Las reglas que tocan modelos y reservas, en SQL con parámetros. Del Ob3: precio congelado, `AsociarPagoAsync`, `LiberarPagoAsync`, `ListarConfirmadasDeAsync`, `RegistrarVentaAsync` y `ExisteReservaAsync`. |
| `Edison.Contratos` | `edison.proto`, los eventos como `record` y los nombres del exchange, las routing keys y las colas. También los `record` JSON de las APIs de pagos y de estadísticas, que comparten quien responde y quien consume. |

**Qué publica el servidor y cuándo** (siempre después del commit):

| Routing key | Dónde | Cuándo |
|---|---|---|
| `reserva.confirmada` | `Servidor` | al confirmarse una reserva, incluidas las que retoma al arrancar |
| `reserva.cancelada` | `HandlersReservas` | al cancelar |
| `venta.registrada` | `ConsumidorPagos` | al registrar la venta, y otra vez si llega el mismo pago |
| `modelo.modificado` / `modelo.eliminado` | `Servidor.PublicarModeloAsync` | alta, modificación, imagen, baja, y toda confirmación o cancelación (cambian los disponibles) |

**Cierre.** El token del host corta la aceptación TCP y las tareas de las reservas. Después:

1. se cierran los clientes TCP;
2. Kestrel deja terminar las llamadas gRPC en curso;
3. termina el consumo de pagos, que todavía puede publicar ventas;
4. el publicador tiene 3 s para vaciar su cola.

Un pago que quedó a medias no se confirmó, así que el broker lo vuelve a entregar al arrancar.

### 4.2 Servidor de pagos (`Edison.Pagos`)

API REST sobre su propia base, `edison_pagos`. No tiene reglas de reservas: se las pregunta al
servidor principal por gRPC (3.5).

| Clase | Responsabilidad |
|---|---|
| `Program` | Lee la configuración, espera a MySQL y registra el repositorio, el cliente gRPC y el publicador: el real, o el nulo si `NOTIFICAR_PAGOS_ACREDITADOS` es `false`. Los 500 y los 404 o 405 del routing salen con `{error}`. |
| `PagosController` | Los cinco endpoints: `POST /pagos` (SGP1), `POST /pagos/{id}/procesamiento` (SGP2 y SGP4) y los tres GET de consulta (SGP3). Valida el pedido y traduce cada resultado a su status HTTP. |
| `RepositorioPagos` | La tabla `pagos`, en SQL con parámetros. `ProcesarAsync` es un solo `UPDATE`, que exige que el pago siga `Pendiente` y ya tenga monto. |
| `ClienteServidorGrpc` | Un `GrpcChannel` para todo el proceso y el `EdisonClient` generado. `AsociarPago`, `LiberarPago` y `ExisteReserva` llevan deadline de 5 s, y cada `RpcException` esperada se traduce a un resultado propio: el controller no depende de gRPC. |
| `PublicadorPagosRabbit` | SGP4. Una cola en memoria y una tarea que publica `PagoAcreditado` en `pagos.acreditados`, por el exchange default, con mensaje persistente, confirms y `mandatory`. Declara la cola al conectar, reintenta cada 5 s y al cerrar tiene 3 s para vaciarse. |
| `PublicadorPagosDeshabilitado` | El publicador nulo, con la notificación apagada: solo loguea. No se leen las variables `RABBITMQ_*` ni se abre una conexión al broker. |

**Flujo.** Registrar y consultar (SGP1 y SGP3) están en 3.5. Procesar (SGP2) es
`POST /pagos/{id}/procesamiento`: espera `SEGUNDOS_PROCESAMIENTO_PAGO` con `Task.Delay`, porque no hay
un medio de pago real, y deja el pago `Acreditado` o `Rechazado`. El resultado es al azar, o forzado
con `?resultado=acreditado|rechazado` para que las pruebas se puedan repetir. El cambio de estado es
un solo `UPDATE` condicionado: de dos procesamientos a la vez pasa uno, y el otro recibe `409`.

- **Acreditado (SGP4):** después del `UPDATE` encola `PagoAcreditado` y responde. El pedido HTTP no
  espera al broker: si RabbitMQ está caído, la tarea del publicador reintenta.
- **Rechazado:** llama a `LiberarPago`, también después del `UPDATE`. Si el servidor no confirma la
  liberación, responde `503` y el pago queda `Rechazado`; repetir el pedido reintenta la liberación.

### 4.3 Cliente web de pagos (`Edison.Web`)

Es el backend del navegador: sirve la página y expone `/api/*` y `/ws/catalogo` en el mismo origen.
No tiene base ni reglas propias: traduce a gRPC (servidor) y a REST (pagos), y reenvía a la página
los eventos de `web.catalogo`.

| Clase | Responsabilidad |
|---|---|
| `Program` | Lee la configuración y arma el pipeline: los archivos estáticos de `wwwroot`, `AddJwtBearer`, los controllers y el WebSocket `/ws/catalogo`, con keep-alive cada 15 s. Un `EdisonClient` sobre un solo `GrpcChannel` y un `HttpClient` hacia pagos con timeout de 30 s, los dos para todo el proceso. Los 401, 404, 405 y 500 salen con `{error}`. |
| `LoginController` y `Tokens` | CWP1. `POST /api/login` valida las credenciales con el RPC `Login` (deadline de 5 s) y emite un JWT HS256 con el usuario en `sub` y la expiración de `JWT_MINUTOS`. `Tokens` exige una clave de 32 bytes o más y valida solo HS256, sin emisor ni audiencia y sin tolerancia de reloj. |
| `CatalogoController` | CWP2. `GET /api/catalogo`, público: llama al RPC `Catalogo` y lo devuelve como JSON. |
| `ReservasController` | CWP4. `GET /api/reservas`: las reservas confirmadas del usuario del token, con el RPC `ReservasConfirmadas`. |
| `PagosController` | CWP4. `POST /api/pagos` registra el pago en pagos y lo procesa, en un solo pedido; `GET /api/pagos` lista los pagos del usuario. El usuario sale siempre del token, nunca del cuerpo. Los errores de pagos se devuelven con su status y su `{error}`; si pagos no contesta, `503`. |
| `ConsumidorCatalogo` | CWP3. `BackgroundService` que consume `web.catalogo` con `prefetchCount: 1` y ack manual, después de reenviar el cambio. Un mensaje que no se puede leer se rechaza sin requeue. |
| `CatalogoEnVivo` | Los sockets conectados a `/ws/catalogo`, en un `ConcurrentDictionary`. Manda cada cambio a todos a la vez, con un `SemaphoreSlim` y un límite de 5 s por socket: una pestaña que no lee no frena a las demás ni a la cola. |
| `ContratosWeb` | Los `record` JSON de la API. Los mensajes de protobuf y los eventos de RabbitMQ no se mandan tal cual al navegador. |
| `wwwroot` (`index.html` y `app.js`) | HTML y JS sin framework: `fetch` a `/api/*` con el `Bearer` y `new WebSocket` a `/ws/catalogo`. El token vive en `sessionStorage` y "Salir" lo borra: no hay sesión en el servidor. |

**Flujo.**

- **Login:** la página manda usuario y contraseña, la web los valida por gRPC y devuelve el JWT. Los
  pedidos siguientes lo llevan en `Authorization: Bearer`, y `AddJwtBearer` lo valida en cada uno.
- **Catálogo en vivo:** la página abre el socket, pide `GET /api/catalogo` y después aplica cada
  cambio que le llega (3.3).
- **Pagar:** el botón "Pagar" hace un `POST /api/pagos`. La web llama a `POST /pagos` y a
  `POST /pagos/{id}/procesamiento` en pagos, y la página muestra el resultado y vuelve a pedir las
  reservas y los pagos (sección 5).

### 4.4 Servidor de estadísticas (`Edison.Estadisticas`)

No lee la base del servidor: cuenta los eventos que le llegan por la cola `estadisticas` y los guarda
en la suya, `edison_estadisticas`.

| Clase | Responsabilidad |
|---|---|
| `Program` | Lee la configuración, espera a MySQL y registra el repositorio, las suscripciones y el consumidor, que el host arranca con la aplicación y cancela al apagarse. Mapea los controllers y el WebSocket `/ws/estadisticas/modelos/{nombre}`, con keep-alive cada 15 s. Los 500 y los 404 o 405 del routing salen con `{error}`. |
| `ConsumidorEventos` | `BackgroundService` que consume `estadisticas` con `prefetchCount: 1` y ack manual, después de guardar. Un JSON inválido, o datos que la base rechaza, se descartan sin requeue. Con MySQL caído espera 5 s y devuelve el mensaje a la cola. Después del ack le avisa a `SuscripcionesEnVivo`. |
| `RepositorioEstadisticas` | Guarda una fila por reserva y una por venta, con su id como clave primaria y `ON DUPLICATE KEY UPDATE`: un evento repetido no suma dos veces. Una cancelación marca la fila en vez de borrarla. Las cuentas de SEC1 y SEC2 salen de un `COUNT` y un `SUM`, no de contadores guardados. |
| `EstadisticasController` | `GET /estadisticas/modelos/{nombre}` (SEC1) y `GET /estadisticas` con los filtros opcionales `desde`, `hasta` y `top` (SEC2 y CA2). Un filtro inválido es `400` con `{error}`. |
| `SuscripcionesEnVivo` | CA1. Los sockets suscriptos a cada modelo. Manda el estado al conectarse y uno nuevo por cada evento de ese modelo, con un `SemaphoreSlim` y un límite de 5 s por socket. |

**Flujo.** Llega un evento, se guarda y se hace el ack. Recién después se avisa a los suscriptores de
ese modelo: avisar no es parte de guardar el evento. Cada suscriptor lee el estado de la base dentro
de su turno, así nunca recibe uno más viejo que el que ya le llegó. Lo que viaja por el WebSocket es
el mismo `EstadisticasModelo` que devuelve SEC1 por REST.

### 4.5 Servidor de comprobantes (`Edison.Comprobantes`)

No tiene puerto ni base: consume `comprobantes.ventas`, escribe un archivo por venta y, si el pago
traía URL, llama al webhook.

| Clase | Responsabilidad |
|---|---|
| `Program` | Lee la configuración y arma un host sin servidor HTTP. Registra un solo `HttpClient` para todo el proceso, con timeout de 10 s, y `WorkerComprobantes`, al que el host le cancela el token con `Ctrl+C` o con el `SIGTERM` de `docker stop`. |
| `WorkerComprobantes` | `BackgroundService`. Conexión con recuperación automática; declara el exchange, la cola `comprobantes.ventas` y su binding; consume con `prefetchCount: 1` y ack manual. Por cada venta genera el archivo y notifica. |
| `ComprobanteVenta` | El nombre del archivo, `comprobante-venta-<ventaId>.txt`, y su texto: venta, reserva, pago y fecha; comprador; vehículo, descripción y entrega; importe en USD, y qué instancia lo generó. |
| `NotificadorWebhook` | SC3. El `POST` con JSON a la URL del pago, con sus reintentos. `EsValida` acepta solo URL absolutas `http` o `https`. |

**Por cada mensaje:**

1. Lee el JSON. Si no se puede leer, lo rechaza sin requeue.
2. Espera `SEGUNDOS_GENERACION_COMPROBANTE` con `Task.Delay`: la generación "demora bastante" (SC2) y
   se simula sin bloquear.
3. Escribe el comprobante en un archivo temporal y lo renombra: quien mira la carpeta nunca ve uno a
   medias.
4. Si la venta trae `webhookUrl`, notifica.
5. Recién ahí hace el ack.

**Cómo se reparte el trabajo (SC2).** Todas las instancias consumen la misma cola durable
(*competing consumers*). Con `prefetchCount: 1` cada una tiene un mensaje por vez, y RabbitMQ le da el
siguiente a la que se libera; sin eso reparte por turno, sin mirar cuál está ocupada. El ack es manual
y va al terminar: si una instancia se apaga a mitad, el mensaje vuelve a la cola y lo toma otra. Las
instancias no se coordinan entre ellas, así que escalar es
`docker compose up -d --scale comprobantes=3`. En la prueba con tres instancias, seis ventas
simultáneas se repartieron 2, 2 y 2, sin pisarse archivos y con un webhook por comprobante.

**Si algo falla:**

- **No se puede escribir el archivo** (disco, permisos): espera 5 s y devuelve el mensaje a la cola.
- **El broker no está al arrancar:** reintenta la conexión cada 5 s.
- **Llega dos veces la misma venta** (la entrega es *at least once*): el archivo lleva el id de la
  venta y se sobrescribe.

**Política del webhook:**

- **Cuerpo:** JSON con `content` (una línea de resumen; es el campo que muestra Discord), `ventaId`,
  `archivo` (el nombre) y `comprobante` (el texto entero).
- **Intentos:** hasta 3, con timeout de 10 s cada uno y esperas de 2 s y 4 s entre ellos. Es una falla
  que el destino no conteste o que no responda 2xx.
- **Si fallan los tres:** se loguea y se hace el ack igual, porque el comprobante ya está generado. Esa
  notificación no se vuelve a intentar.
- **Una URL que no es `http` ni `https`** no se intenta.
- **Puede llegar repetido:** si la instancia se apaga mientras notifica o antes del ack, o si el
  servidor vuelve a publicar la venta (3.4), se notifica otra vez. El receptor puede deduplicar por
  `ventaId`.

Lo que esta política deja sin resolver está en la sección 7.

### 4.6 Cliente administrativo (`Edison.Admin`)

Consola contra el servidor de estadísticas. No usa RabbitMQ ni tiene base.

| Clase | Responsabilidad |
|---|---|
| `Program` | Lee `ESTADISTICAS_URL`, crea el `HttpClient` (timeout de 10 s) y muestra el menú. |
| `Menu` | El mismo loop que el menú del cliente principal: opciones numeradas hasta elegir 0. Un error de HTTP o de WebSocket se avisa y vuelve al menú, en vez de cerrar la consola. |
| `ClienteEstadisticas` | Las dos opciones. CA1 (`EnVivoAsync`): abre un `ClientWebSocket` a `/ws/estadisticas/modelos/{nombre}`, con 10 s de plazo para conectar, y muestra cada estado que empuja el servidor, hasta que se aprieta Enter; ahí manda el aviso de cierre y espera la respuesta. CA2 (`GeneralesAsync`): pide los tres filtros, todos opcionales, y llama a `GET /estadisticas`. |

### 4.7 Cliente principal (`Edison.Client`)

No tiene funcionalidad nueva en el Ob3: son los menús y el protocolo TCP del Ob2. El estado `VENDIDA`
llega como texto y el error `43` con su mensaje, y así los muestra (sección 6).

## 5. Diagrama de secuencia de una venta (punto 6)

![Diagrama de secuencia UML de una venta](diagramas/secuencia-venta.svg)

*Del botón "Pagar" de la web hasta el comprobante y las estadísticas.*

1. La web registra el pago en pagos (`POST /pagos`). Pagos lo asocia a la reserva por gRPC
   (`AsociarPago`), y desde ahí la reserva ya no se puede cancelar.
2. La web pide procesarlo (`POST /pagos/{id}/procesamiento`), con resultado simulado.
3. Si se acredita, pagos publica `PagoAcreditado` en `pagos.acreditados`. Si se rechaza, libera la
   reserva con `LiberarPago`.
4. El servidor registra la venta, publica `venta.registrada` y recién cuando el broker la confirmó
   hace el ack del pago.
5. Estadísticas y una de las instancias de comprobantes reciben la venta cada una por su cola.
   Comprobantes genera el comprobante y, si el pago traía URL, llama al webhook.

## 6. Cambios sobre los requerimientos anteriores (punto 9)

| Requerimiento anterior | Cambio en el Ob3 | Motivo |
|---|---|---|
| Crear una reserva | Guarda el precio del modelo en ese momento (`reservas.precio`). El comprobante de reserva del Ob2 usa ese precio. | SP1: cambiar el precio del modelo no afecta las reservas hechas. |
| Estados de una reserva | Nuevo estado `VENDIDA`: una confirmada con el pago acreditado. Sigue ocupando su unidad (cuenta en los disponibles) y no se cancela. | SP1: la reserva confirmada pasa a venta. |
| Cancelar una reserva | Una confirmada con pago asociado no se cancela: error `43 RESERVA_CON_PAGO`. | SP1. Pago asociado es un pago registrado y no rechazado (§7.2). |
| Baja de un modelo | Un modelo con ventas no se puede dar de baja: una vendida cuenta como reserva activa para siempre. | La venta y su comprobante necesitan los datos del modelo. |
| Protocolo TCP | El formato de las tramas no cambia. Suma el estado `VENDIDA` y el código de error `43`, documentados en [`protocolo.md`](protocolo.md). | El cliente de consola no necesita cambios para esto: muestra el estado como texto y cualquier error con su código y mensaje. |
| Altas, bajas, cambios y reservas | Además de responder al cliente, publican eventos en RabbitMQ. | SP2. |
| Comprobante de reserva (Ob2) | Lo sigue generando el servidor. El de venta (SC1) es otro y lo genera el servicio de comprobantes. | Son documentos distintos: uno por reservar y otro por comprar. |
| Configuración | Variables nuevas `GRPC_PUERTO` y `RABBITMQ_HOST`, `RABBITMQ_USUARIO` y `RABBITMQ_PASSWORD`. | gRPC y RabbitMQ (§7.7). Siguen sin defaults en el código. |
| Imagen del servidor | De una etapa a multi-stage. | Lo exige la letra del Ob3 (3.8). |

### Modificaciones al código, archivo por archivo

| Archivo | Cambio | Por qué |
|---|---|---|
| `db/init.sql` | `reservas.precio` y `reservas.pago_id`; estado `Vendida`; tabla `ventas` con `pago_id UNIQUE`. Crea las bases `edison_pagos` y `edison_estadisticas`, con su `GRANT` y sus tablas. | SP1, SP3 y 3.7. |
| `Reserva.cs`, `CodigosError.cs` | Estado `Vendida`; código `ReservaConPago = 43`. | SP1. |
| `RepositorioModelos.cs` | Reservar congela el precio; los disponibles cuentan las vendidas; cancelar exige `pago_id IS NULL`; métodos nuevos para gRPC y para la venta, incluido `ExisteReservaAsync`. | SP1, SP3, SGP3 y 3.5. |
| `HandlersReservas.cs` | Error `RESERVA_CON_PAGO`; espera la tarea de la reserva antes de publicar `reserva.cancelada`. | SP1 y 3.3. |
| `HandlersModelos.cs`, `HandlersImagenes.cs` | Llaman a `PublicarModeloAsync` después de cada cambio. | SP2 y CWP3. |
| `Servidor.cs` | Publica `reserva.confirmada`; `PublicarModeloAsync` con el semáforo; `CancelarTareaReservaAsync`. | SP2 y 3.3. |
| `Program.cs` | Kestrel con gRPC junto al listener TCP; arranca el publicador y el consumo de pagos; nuevo orden de cierre. | 3.6 y 4.1. |
| `Edison.Server.csproj` | `Sdk.Web`, `Grpc.AspNetCore.Server`, `RabbitMQ.Client` y la referencia a `Edison.Contratos`. | gRPC y RabbitMQ. |
| `ServicioGrpc.cs`, `PublicadorEventos.cs`, `ConsumidorPagos.cs`, `Venta.cs` | Nuevos. | 4.1. |
| `Edison.Contratos` | Proyecto nuevo con `edison.proto`, los eventos, los nombres de colas y los `record` JSON de las APIs de pagos y de estadísticas (`Pagos.cs`, `Estadisticas.cs`). | 3.6; un solo contrato para quien responde y quien consume. |
| `edison.proto`, `ServicioGrpc.cs` | `ModeloCatalogo` suma `id` (el nombre del modelo) y `Catalogo` lo completa. | CWP2. |
| `ClavesConfig.cs`, `Configuracion.cs` | Las claves nuevas: `GRPC_PUERTO`, `RABBITMQ_*`, `SERVIDOR_GRPC_URL`, `PAGOS_URL`, `ESTADISTICAS_URL`, `JWT_CLAVE`, `JWT_MINUTOS`, `NOTIFICAR_PAGOS_ACREDITADOS`, `SEGUNDOS_PROCESAMIENTO_PAGO`, `CARPETA_COMPROBANTES_VENTA` y `SEGUNDOS_GENERACION_COMPROBANTE`. `Configuracion.Booleano` lee `true` o `false`, también sin default. | Configuración por variables de entorno (§6.2 y §7.7). El booleano es para poder apagar la notificación de SGP4. |
| `src/Edison.Server/Dockerfile` | Multi-stage: `sdk:10.0` para compilar y `aspnet:10.0` para correr. | 3.8. |
| `src/Edison.Pagos/PagosController.cs`, `RepositorioPagos.cs`, `ClienteServidorGrpc.cs`, `Program.cs` | Proyecto nuevo. `POST /pagos` (inserta, asocia por gRPC y fija el monto) y los tres GET de consulta. El cliente gRPC lleva deadline de 5 s y traduce los errores a un resultado. Todos los errores con `{error}`. | SGP1, SGP3 y 3.5. |
| `src/Edison.Pagos/PublicadorPagosAcreditados.cs` | Nuevo: `PublicadorPagosRabbit`, que publica en `pagos.acreditados`, y `PublicadorPagosDeshabilitado`, para la notificación apagada. | SGP4 y 4.2. |
| `src/Edison.Pagos/PagosController.cs`, `RepositorioPagos.cs`, `Program.cs` | `POST /pagos/{id}/procesamiento`: demora simulada, resultado al azar o forzado, `PagoAcreditado` al acreditar y `LiberarPago` al rechazar, reintentable si el servidor no responde. Variable nueva `SEGUNDOS_PROCESAMIENTO_PAGO`. | SGP2 y SGP4. |
| `src/Edison.Web/Dockerfile`, `docker-compose.yml` | Una etapa (`sdk:10.0`) con `wwwroot` en la publicación; servicio `web` en el 5002, que llega a `servidor`, `pagos` y `rabbitmq` por su nombre de servicio. | 3.8 y §7.7. |
| `src/Edison.Pagos/Dockerfile` | Una etapa (`sdk:10.0`): restore de las csproj y `dotnet publish`; el puerto va en `ASPNETCORE_HTTP_PORTS`. | 3.8: multi-stage solo el servidor principal. |
| `docker-compose.yml`, `.env.example` | Servicios `rabbitmq` (volumen, healthcheck y usuario del `.env`) y `pagos` (5001, base `edison_pagos`, `SERVIDOR_GRPC_URL` al servidor); el servidor espera a que el broker esté sano y publica el 5000. | RabbitMQ en Docker, como pide la letra, y el despliegue de pagos (§7.7). |
| `src/Edison.Web/CatalogoController.cs`, `ContratosWeb.cs`, `wwwroot/app.js` | Nuevos el controller y el DTO JSON; la página pide `GET /api/catalogo` (desde CWP3, con el socket abierto) y deja el id de cada fila. | CWP2 y §7.5. |
| `src/Edison.Web/LoginController.cs`, `Tokens.cs`, `Program.cs`, `wwwroot/app.js` | `POST /api/login` valida por gRPC y emite un JWT HS256 (`JWT_CLAVE`, `JWT_MINUTOS`); `AddJwtBearer` lo valida en cada pedido y el 401 lleva `{error}`. La página guarda el token en `sessionStorage` y "Salir" lo borra. | CWP1 y §7.5. |
| `src/Edison.Web/ReservasController.cs`, `PagosController.cs`, `wwwroot/app.js` | `GET /api/reservas` (gRPC), `POST /api/pagos` (registra y procesa en pagos) y `GET /api/pagos`, con el usuario del token; la página muestra las reservas con "Pagar" y los pagos con su estado. | CWP4 y §7.2. |
| `src/Edison.Web/ConsumidorCatalogo.cs`, `CatalogoEnVivo.cs`, `Program.cs`, `wwwroot/app.js` | Nuevos el consumidor de `web.catalogo` y la lista de sockets de `/ws/catalogo`; la página abre el socket, pide el catálogo con el socket abierto y aplica cada cambio a su fila. | CWP3 y 3.3. |
| `src/Edison.Estadisticas/` (`Program.cs`, `ConsumidorEventos.cs`, `RepositorioEstadisticas.cs`, `EstadisticasController.cs`, `SuscripcionesEnVivo.cs`) | Proyecto nuevo: consume la cola `estadisticas`, guarda cada reserva y cada venta en `edison_estadisticas`, y expone las dos consultas REST y el WebSocket en vivo. | SEC1, SEC2, CA1 y 4.4. |
| `src/Edison.Comprobantes/` (`Program.cs`, `WorkerComprobantes.cs`, `ComprobanteVenta.cs`, `NotificadorWebhook.cs`) | Proyecto nuevo: consume `comprobantes.ventas` con `prefetchCount: 1` y ack manual, genera el comprobante de cada venta y llama al webhook. | SC1, SC2, SC3 y 4.5. |
| `src/Edison.Admin/` (`Program.cs`, `Menu.cs`, `ClienteEstadisticas.cs`) | Proyecto nuevo: consola con las estadísticas de un modelo en vivo, por WebSocket, y las generales con filtros, por REST. | CA1, CA2 y 4.6. |
| `src/Edison.Estadisticas/Dockerfile`, `src/Edison.Comprobantes/Dockerfile`, `src/Edison.Admin/Dockerfile`, `docker-compose.yml` | Una etapa (`sdk:10.0`) cada uno. Servicios `estadisticas` (5003, base `edison_estadisticas`), `comprobantes` (sin puerto ni `container_name`, con `./data/comprobantes-venta` montada) y `admin` (perfil `admin`, con tty). | 3.8 y §7.7. Comprobantes sin puerto ni nombre fijo para poder escalarlo (SC2). |
| `docs/postman/` | Nuevos la colección y su environment, con los pedidos a pagos, a la web y a estadísticas. | La letra pide una colección de Postman en el repo. |
| `src/Edison.Client/MenuModelos.cs`, `Program.cs`, `Edison.Client.csproj` | Una imagen de 2 GB o más se rechaza antes de mandarla, y un error de disco o de permisos al subir o descargar cierra el cliente con un mensaje. Se quitó la referencia a `Edison.Domain`, que no usaba. | Audit final (OPRED-152): en los dos casos el cliente terminaba con una excepción sin controlar. |
| `HandlersModelos.cs`, `ManejadorCliente.cs` | Los mensajes de los errores `24` y `25` nombran también las reservas vendidas. Cuando un cliente termina, su socket se cierra con `Shutdown` y `Close`, igual que en el apagado. | Audit final (OPRED-152): las vendidas cuentan como activas (sección 6), y el cierre ordenado es de los dos lados. |

## 7. Errores encontrados y posibles mejoras (punto 10)

**Errores encontrados en la revisión de los PR y corregidos antes de mergear:**

- Un `modelo.modificado` con datos viejos podía quedar como el último evento de un modelo, y un
  `modelo.eliminado` podía salir después del evento de un modelo recreado con el mismo nombre (3.3).
- `reserva.cancelada` podía salir antes que la `reserva.confirmada` de la misma reserva (3.3).
- Un broker que no contestaba trababa el cierre del servidor: ahora tiene 3 s de gracia.
- El ack del pago se hacía antes de que el broker confirmara `venta.registrada`, y la venta se podía
  perder si el servidor caía en ese momento (3.4).

**Limitaciones conocidas.** Cada una dice dónde está y, si la hay, su mejora:

- **Los eventos del servidor esperan en memoria.** Si el servidor se cierra con el broker caído, se
  pierde lo que no se publicó en 3 s; las ventas no (3.4). Es el `shortcut:` de
  `PublicadorEventos.cs` (3.2). Mejora: un *outbox* transaccional.
- **Un pago puede quedar a medias desde la página.** Si pagos se cae entre registrar y procesar, o el
  servidor no confirma la liberación de un rechazado, la página no ofrece reintentar: se termina con
  `POST /pagos/{id}/procesamiento` desde Postman. Es el `shortcut:` de `Edison.Web/PagosController.cs`.
  Mejora: un botón "Procesar" en "Mis pagos".
- **Un pago acreditado cuya notificación no salió no se vuelve a notificar.** Pasa si la notificación
  estaba apagada (`NOTIFICAR_PAGOS_ACREDITADOS=false`), o si el broker estaba caído y pagos se reinició
  antes de publicar: su cola también está en memoria. La reserva queda confirmada, con pago y sin
  venta, y no se puede cancelar ni volver a pagar (`Edison.Pagos/PagosController.cs`,
  `PublicadorPagosAcreditados.cs`; §7.2). Se recupera a mano, publicando el `PagoAcreditado` en la cola
  `pagos.acreditados` desde la consola de RabbitMQ: probado, el servidor registra la venta. Mejora: un
  *outbox* en pagos, que vuelva a publicar lo que no se notificó.
- **Registrar un pago no es atómico.** El pago y la reserva están en bases distintas y no hay
  transacción distribuida: si `AsociarPago` y `LiberarPago` no contestan, el pago queda `Pendiente` y
  sin monto, y la reserva puede quedar asociada a él (3.5).
- **El webhook no lleva firma y acepta cualquier destino.** El receptor no tiene cómo comprobar quién
  lo llama, y la URL solo tiene que ser `http` o `https`: también vale un nombre interno de la red de
  Docker (`NotificadorWebhook.cs`, `Edison.Pagos/PagosController.cs`). Mejora: firmar el cuerpo con
  HMAC y filtrar los destinos.
- **El webhook se notifica dentro del procesamiento del mensaje.** Un destino que no contesta retiene
  a esa instancia de comprobantes hasta unos 36 s (tres intentos de 10 s y esperas de 2 s y 4 s), y
  después la notificación se abandona (4.5). Mejora: una cola propia de notificaciones.
- **Pagos y estadísticas no piden autenticación** (§7.2), y sus puertos se publican al host para
  Postman (3.9). Al usuario lo valida la web, con su JWT.
- **El `sub` del JWT es el nombre como lo tipeó el usuario** (`BRUNO`), no como está registrado
  (`bruno`): el RPC `Login` no devuelve el nombre (`LoginController.cs`, `edison.proto`). No rompe
  nada, porque las comparaciones en MySQL no distinguen mayúsculas; se nota en el nombre que muestra
  la página y en el `usuario` de sus pagos. Mejora: que `Login` devuelva el nombre registrado, como
  el login TCP.
- **`POST /api/pagos` responde `200` y `POST /pagos` responde `201`.** El de la web registra y procesa
  en un solo pedido, y devuelve el pago ya procesado, igual que `POST /pagos/{id}/procesamiento`
  (`Edison.Web/PagosController.cs`).
- **El historial no registra la venta.** `COMPRA` se sigue registrando al confirmarse la reserva
  (supuesto del Ob1, §2), y la venta no agrega una entrada: se ve como estado `VENDIDA` en "Mis
  reservas" del cliente (`Servidor.cs`).
- **El `CancellationToken` no llega a las consultas de MySQL.** `BaseDatos.AbrirAsync` y los
  repositorios no lo reciben, así que una consulta en curso no se corta al apagar ni cuando vence el
  deadline de quien llamó (`Edison.Domain/BaseDatos.cs`). Mejora: propagar el token del host y el de
  cada llamada.
- **Un modelo sin disponibles no se puede modificar**, y con todas sus unidades vendidas ya no vuelve
  a tenerlos ni se puede dar de baja (`RepositorioModelos.ModificarAsync`; sección 9 de
  [`protocolo.md`](protocolo.md); sección 6).
- **La solución no tiene tests unitarios ni de integración**, igual que en el Ob1 y el Ob2 (§6.7): se
  prueba a mano y con la colección de Postman.

**Posibles mejoras**, además de las que acompañan a cada limitación:

- Un *dead letter exchange* para los mensajes rechazados, en vez de solo loguearlos.
- Un semáforo por modelo si el servidor tuviera mucha carga de cambios a modelos (3.3).
- Contraseñas con hash; siguen en texto plano como en el Ob2.
