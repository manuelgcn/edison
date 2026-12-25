# Plan de pruebas (OPRED-148)

Tiene dos partes, las dos ejecutadas sobre `docker compose` con la
base recién creada:

- **Regresión del Ob1 y el Ob2 (T01–T23).** Los escenarios del plan del Ob2 (OPRED-98), vueltos a
  correr sobre el stack del Ob3, porque la letra pide que esos requerimientos se sigan cumpliendo.
  Donde el Ob3 cambió el comportamiento, el resultado esperado lo dice.
- **Escenarios nuevos del Ob3 (T24–T54):** pagos, ventas, eventos durables, comprobantes, cliente
  web, estadísticas y cliente administrativo.

## Ejecución

| | Regresión (T01–T23, T25 y T40) | Escenarios del Ob3 (el resto) |
|---|---|---|
| Versión | `0c91c6f` (`develop` con el PR 99) | `56b3278` (la punta del PR 99, en el audit final de OPRED-152), con el mismo árbol que `0c91c6f` |
| Fecha | 22/11/2026, 14:40 a 14:44 (T40, 14:50) | 22/11/2026, 14:00 |

- **Entorno:** Docker Desktop 29.9.3. Cada corrida en un worktree limpio y con su propio proyecto
  de compose (`docker compose -p <proyecto> down -v` y `up -d --build`), con el `.env` copiado de
  `.env.example` y los defaults de los Dockerfile: `SEGUNDOS_PROCESAMIENTO_RESERVAS=10`,
  `TAMANIO_MAXIMO_IMAGEN_MB=5`, `SEGUNDOS_PROCESAMIENTO_PAGO=3` y
  `SEGUNDOS_GENERACION_COMPROBANTE=8`.
- **Cómo:** con scripts que manejan el cliente de consola con la entrada por pipe
  (`docker compose run --rm -T cliente`), llaman a las APIs REST, escuchan los WebSocket y miran las
  colas con la API de la consola de RabbitMQ. El estado se verificó en MySQL
  (`docker compose exec db mysql …`) y en las carpetas de `data/`. La web se probó por su API REST y
  su WebSocket: ni la página en un navegador ni el menú de CA1 del cliente administrativo se
  manejaron en estas corridas (el de CA2 sí).
- **Datos:** los usuarios y modelos de [`db/init.sql`](../db/init.sql) (decisiones §5). `diego` y los
  modelos `Zeta Imagen`, `Zeta Test`, `Prueba «|» ñandú`, `Lote Prueba`, `Linea 4/4` y `Otra Carpeta`
  se crearon durante la prueba. Los números de reserva, pago y venta son los de cada corrida.
- **Ob2:** su ejecución (28/10/2026, sobre `079e14f`) queda en el historial de este archivo
  (`1ea1839`).

**Datos de prueba.** Alcanzan los de `db/init.sql`, sin agregar más. Las reservas 1 (`bruno`,
`Aurora GT`) y 2 (`carla`, `Brisa City`) quedan confirmadas a los 10 s de levantar: son las que pagan
la colección de Postman y el guion del webhook del README. Para tener más reservas listas para pagar,
alcanza con reservar desde el cliente y esperar 10 s.

## Regresión del Ob1

| # | Escenario | Resultado esperado | Resultado obtenido |
|---|---|---|---|
| T01 | Registrar un usuario que ya existe. | ERR 11; el cliente sigue en el menú. | OK: `Error 11: Ya existe el usuario 'ana'` y vuelve al menú de autenticación. |
| T02 | Iniciar sesión con una contraseña incorrecta y luego con la correcta. | ERR 10 y luego OK; el historial registra el inicio de sesión. | OK: ERR 10 («Usuario o contraseña incorrectos»), después `Bienvenido, ana.`. El historial muestra el inicio de sesión y la base tiene uno solo: el fallido no se registra. |
| T03 | Iniciar sesión con el mismo usuario desde dos clientes. | Ambos inician sesión; cada conexión mantiene su propia sesión. | OK: dos clientes con `bruno` y las dos conexiones abiertas a la vez; los dos listan la reserva 1 `CONFIRMADA`. |
| T04 | Alta de modelo con un nombre repetido, un precio negativo o una fecha inválida. | Nombre repetido: ERR 21. Precio negativo o fecha inválida: el cliente los rechaza antes de enviarlos. | OK: ERR 21 («Ya existe un modelo llamado 'Aurora GT'»); `-5` da «Precio inválido.» y `31/02/2027` «Fecha inválida.». |
| T05 | Alta con una imagen de hasta 5 MB y descarga desde otro cliente. | El archivo descargado es idéntico al original (mismo tamaño y *hash*). | OK: `ana` da de alta `Zeta Imagen` con un archivo de 2 MiB desde `data/subir`; `carla` lo descarga en `data/descargas` con el mismo SHA-256. |
| T06 | Otro usuario intenta modificar o dar de baja un modelo ajeno. | ERR 22. | OK: `carla` sobre `Aurora GT` recibe ERR 22 en la modificación y en la baja. |
| T07 | Modificar el stock a un valor que no supera las reservas activas. | ERR 24; el stock no cambia. Desde el Ob3, las vendidas también cuentan. | OK: con la reserva 1 confirmada, stock 0 y stock 1 dan ERR 24 («El stock nuevo tiene que ser mayor que las reservas pendientes, confirmadas y vendidas»); el stock sigue en 5. |
| T08 | Modelo con stock 1; dos clientes lo reservan casi a la vez; esperar N segundos. | Una reserva CONFIRMADA y otra RECHAZADA; el modelo queda con 0 disponibles. | OK: `ana` y `carla` en paralelo sobre `Última Unidad`, creadas en el mismo segundo y procesadas a los 10 s: la 3 queda `Confirmada` y la 4 `Rechazada`. Solo la 3 tiene comprobante, y el catálogo web muestra 0 disponibles. |
| T09 | Cancelar una reserva confirmada y reservar desde otro cliente. | La unidad vuelve a estar disponible y la nueva reserva se confirma. | OK: `carla` cancela la 3; la 5 de `ana` queda `Confirmada`. |
| T10 | Cancelar una reserva rechazada. | ERR 41. | OK: ERR 41 al cancelar la 4 («Solo se puede cancelar una reserva pendiente o confirmada»). |
| T11 | Dar de baja un modelo con una reserva pendiente; cancelarla y repetir la baja. | Primero ERR 25; luego OK y la imagen se borra del disco. | OK: `carla` reserva `Zeta Imagen` (la 6) y, con la 6 todavía pendiente, la baja da ERR 25. Cancelada la 6, la baja da OK y la imagen desaparece de `data/imagenes`. |
| T12 | Buscar con cada filtro y con filtros combinados. | Resultados correctos; los modelos agotados aparecen con 0 disponibles, salvo que se filtre por mínimo de disponibles. | OK: sin filtros, nombre (`brisa`), precio mínimo, precio máximo, mínimo de disponibles, entrega hasta y los cinco combinados. `Última Unidad` aparece con 0 y desaparece con mínimo 1. |
| T13 | Cortar el cliente (`docker kill`) a mitad de una subida o de una descarga. | El servidor sigue atendiendo a los demás clientes; una subida cortada no deja archivo en el servidor. | OK: con el cliente limitado a 5 % de CPU (`docker update --cpus 0.05`), la subida se cortó a los 8192 bytes, el primer chunk. El `.parcial` del servidor se borró y la imagen anterior de `Aurora GT` quedó con su SHA-256. Cortada la descarga, el servidor siguió atendiendo: `bruno` entra y busca. |
| T14 | Enviar bytes sin formato con un cliente de prueba. | El servidor responde ERR 91 o cierra esa conexión, y sigue funcionando. | OK: por un socket desde el host responde `ERR 91` («El CMD no es numérico: 'XX'») y cierra esa conexión; después otro cliente inicia sesión. |
| T15 | `docker compose stop servidor` con tres clientes conectados. | Los clientes muestran que se perdió la conexión y terminan; el proceso del servidor termina. | OK: `ana`, `bruno` y `carla` muestran «Se perdió la conexión con el servidor.» y terminan. `docker compose stop` tardó 0,6 s y el servidor loguea «Servidor cerrado.» (SIGTERM, sin llegar al SIGKILL de los 10 s). |
| T16 | Cambiar el puerto y la carpeta de imágenes solo con variables de entorno. | Ambas aplicaciones usan la nueva configuración sin recompilar. Desde el Ob3, un segundo servidor también necesita `DB_CONEXION` y las `RABBITMQ_*`. | OK: un segundo servidor con `-e SERVIDOR_PUERTO=6001 -e CARPETA_IMAGENES=/app/otra` (más la base y el broker del compose) y un cliente con `-e SERVIDOR_HOST=… -e SERVIDOR_PUERTO=6001` se conectan. El alta de `Otra Carpeta` con imagen deja el archivo en `/app/otra` de ese contenedor, y `data/imagenes` no cambia. Sin `SERVIDOR_PUERTO`, con `abc` en su lugar o el cliente sin `SERVIDOR_HOST`, no arrancan y dicen cuál. |
| T17 | Descripción con «\|», tildes y «ñ», y el modelo de prueba con saltos de línea. | El texto llega intacto al consultar el detalle. | OK: alta y detalle de `Prueba «\|» ñandú` con «Texto con «\|», tildes áéíóú y ñ», y el detalle de `Ñandú Pick-up` con sus tres líneas, `×` y `m³`. |
| T18 | Revisar el historial después de usar todas las operaciones. | Aparecen inicio de sesión, altas, modificaciones, bajas, reservas creadas y canceladas, y compras. | OK: están los siete tipos. `diego` los tiene todos: inicio de sesión, alta, reserva creada, compra, modificación, reserva cancelada y baja. |

## Regresión del Ob2

| # | Escenario | Resultado esperado | Resultado obtenido |
|---|---|---|---|
| T19 | Cancelar una reserva pendiente y esperar que pase el plazo. | Queda CANCELADA: pasado el plazo no se confirma ni se rechaza, y no hay comprobante. | OK: la 7 queda `Cancelada` con la última actualización en el momento de cancelar; a los 13 s sigue igual y no hay `comprobante-7.txt`. |
| T20 | Cancelar justo cuando vence el plazo (cancelar contra confirmar). | Gana la primera transición en la base: o queda cancelada sin comprobante, o se confirmó, se cancela después y el comprobante se conserva. | OK: cancelando a los 9 y 9,5 s, cancelada sin comprobante (8 y 9); a los 10, 10,5 y 11 s, confirmada, cancelada y con comprobante (10 a 12). Desde un script no hay simultaneidad exacta garantizada: lo que se verifica es que el estado nunca queda inconsistente. |
| T21 | Reserva confirmada. | El comprobante aparece en `data/comprobantes` del host. Desde el Ob3 lleva el precio congelado al reservar. | OK: `comprobante-1.txt` y `comprobante-2.txt` con reserva, usuario, modelo, precio, entrega, fecha de solicitud y de confirmación, 10 s después. |
| T22 | Reiniciar el servidor con una reserva pendiente. | Usuarios, modelos y reservas siguen en MySQL; la pendiente se procesa al arrancar. | OK: `diego` se registra, da de alta `Zeta Test` y lo reserva (la 13). Se detiene el servidor antes de los 10 s y se arranca de nuevo a los 12 s: loguea «Reservas pendientes retomadas: 1.», la 13 queda `Confirmada` con su comprobante, y `diego` inicia sesión y ve su modelo. |
| T23 | Imagen de exactamente el máximo (5 MiB = 5 242 880 bytes) y de un byte más. | La de 5 MiB se acepta; la de un byte más da ERR 61. La subida se ve desde el host. | OK: 5 242 881 bytes da ERR 61 («La imagen supera el máximo de 5 MB») y la conexión sigue; 5 242 880 se sube a `Aurora GT` y aparece en `data/imagenes` con el mismo SHA-256. |

## Escenarios nuevos del Ob3

Entre paréntesis, el requerimiento de la letra que prueba cada caso. Los montos van en centavos, como
los devuelven las APIs.

### Pagos (SGP1–SGP4)

| # | Escenario | Resultado esperado | Resultado obtenido |
|---|---|---|---|
| T24 | Registrar un pago (`POST /pagos`) para una reserva pendiente (SGP1). | 409: solo se paga una reserva confirmada. | OK: la reserva de `bruno` a `Brisa City`, recién creada, da 409. |
| T25 | Registrar un pago para una reserva cancelada (SGP1). | 409. | OK: la 7, que se canceló en T19, da 409 («La reserva 7 no está confirmada o ya tiene un pago asociado»). Corrió con la regresión. |
| T26 | Registrar un pago para la reserva de otro usuario, por la API de pagos y desde la web (SGP1, CWP4). | 404 en pagos: para ese usuario la reserva no existe. La web no deja pagarla. | OK: pagos da 404 con `bruno` sobre una reserva de `ana`; la web, con el token de `bruno`, también la rechaza. |
| T27 | Registrar un segundo pago con uno pendiente, y un pago para una reserva ya vendida (SGP1). | 409 los dos. | OK: 409 y 409. |
| T28 | Consultar un pago y los pagos de una reserva (SGP3). | El pago con su estado; la lista con uno solo. | OK: `GET /pagos/{id}` da `Pendiente` y `GET /reservas/{id}/pagos` trae uno. |
| T29 | Pago acreditado con `NOTIFICAR_PAGOS_ACREDITADOS=false` (SGP4). | El pago queda `Acreditado` y no se registra la venta. | OK: acreditado y la cantidad de ventas no cambia. |
| T30 | Volver a `true` sin tocar nada más, y después publicar a mano el `PagoAcreditado` en la cola `pagos.acreditados` (SGP4). | El pago anterior no se vuelve a notificar (limitación documentada en `arquitectura-ob3.md` §7); publicado a mano, el servidor registra la venta. | OK: sin venta al reactivar; con el mensaje publicado desde la API de la consola de RabbitMQ, la venta aparece. |

### Ventas (SP1–SP3)

| # | Escenario | Resultado esperado | Resultado obtenido |
|---|---|---|---|
| T31 | Reservar `Aurora GT`, cambiar su precio desde el cliente de consola y pagar (SP1). | La reserva conserva el precio que tenía al crearla y la venta sale con ese monto. | OK: la reserva sigue en 6 500 000 con el modelo en 7 000 000; la venta se registra por 6 500 000. |
| T32 | Pago acreditado de punta a punta (SP3). | Venta en el servidor, comprobante de venta y estadísticas actualizadas. | OK: venta 2 por 6 500 000, `comprobante-venta-2.txt` y `GET /estadisticas/modelos/Aurora GT` con las ventas y el total facturado. |
| T33 | Publicar dos veces más el mismo `PagoAcreditado` (SP3). | Una sola venta; estadísticas no la cuenta dos veces. | OK: las ventas pasan de 2 a 3 con las tres notificaciones, y estadísticas dice 3, igual que el servidor. |
| T34 | Seis pagos acreditados a la vez (SP3). | Seis ventas. | OK: seis ventas. |
| T35 | Cancelar una reserva vendida, y una con un pago pendiente (SP1). | ERR 41 y ERR 43. | OK: ERR 41 y ERR 43 desde el cliente de consola. |
| T36 | Apagar estadísticas, comprobantes y web, generar reservas y ventas, y volver a levantarlos (SP2). | Mientras están caídos, los eventos esperan en sus colas; al volver se procesan todos. | OK: `estadisticas` 8 mensajes, `web.catalogo` 9 y `comprobantes.ventas` 1, todas sin consumidores. Al levantarlos se vacían, estadísticas cuenta la venta y las seis reservas nuevas, y aparece el comprobante pendiente. |

### Comprobantes (SC1–SC3)

| # | Escenario | Resultado esperado | Resultado obtenido |
|---|---|---|---|
| T37 | Comprobante de una venta (SC1). | `data/comprobantes-venta/comprobante-venta-<id>.txt` con vehículo, comprador, importe y fecha. | OK: venta 2, reserva 5, pago 9, `Aurora GT`, `Comprador: ana`, `USD 65.000,00` y la fecha. |
| T38 | `docker compose up -d --scale comprobantes=3` y seis ventas (SC2). | Las tres instancias se reparten las ventas. | OK: 2, 2 y 2, según el log de cada instancia. |
| T39 | Pago con `webhookUrl` (SC3). | Un POST por comprobante, con el JSON de la venta. | OK contra un receptor HTTP local: llega `{"content":"Comprobante de la venta 2 listo: …","ventaId":2,…}` con `Content-Length: 459` (sin `chunked`), y uno por cada una de las seis ventas de T38. |
| T40 | El mismo webhook contra un servicio real (SC3). | El POST se ve en webhook.site (o el mensaje en Discord). | OK: con la base recién creada, pago de la reserva 1 de `bruno` con una URL propia de webhook.site, procesado con `?resultado=acreditado`, como en el guion del README. El log de comprobantes dice `Venta 1: webhook notificado.` y webhook.site muestra un POST `application/json` (`Content-Length: 463`) con `content` («Comprobante de la venta 1 listo: Aurora GT para bruno, USD 65.000,00.»), `ventaId`, `archivo` y `comprobante`. |

### Cliente web (CWP1–CWP4)

| # | Escenario | Resultado esperado | Resultado obtenido |
|---|---|---|---|
| T41 | Iniciar sesión en la web con un usuario registrado por el cliente de consola (CWP1). | 200 con el JWT. | OK: `diego` se registra por TCP y entra en la web. |
| T42 | Pedir `/api/reservas` sin token y con un token inventado, e iniciar sesión con una contraseña incorrecta (CWP1). | 401 en los tres. | OK: 401, 401 y 401. |
| T43 | Reservas confirmadas desde el cliente de consola (CWP2). | El catálogo web descuenta los disponibles. | OK: `Aurora GT` −1, `Ñandú Pick-up` −2 y `Última Unidad` −1. |
| T44 | Con un cliente WebSocket de prueba escuchando `/ws/catalogo` (el que abre la página), confirmar reservas y cambiar un precio desde el cliente de consola (CWP3). | El WebSocket empuja cada cambio. | OK: llega un `modelo.modificado` por cada reserva confirmada y otro con `"precio":7000000`. |
| T45 | Pagar desde la web (CWP4). | Pago acreditado; un rechazo deja la reserva pagable; "Mis pagos" muestra el estado. | OK: acreditado al tercer intento (los dos rechazos dejaron la reserva pagable) y `GET /api/pagos` lista solo los pagos de `ana`. |

### Estadísticas y cliente administrativo (SEC1, SEC2, CA1, CA2)

| # | Escenario | Resultado esperado | Resultado obtenido |
|---|---|---|---|
| T46 | Estadísticas de un modelo, también con `/` en el nombre (SEC1). | Reservas confirmadas, ventas y total facturado del modelo. | OK: `Aurora GT` con 2 reservas, 2 ventas y 13 000 000; `Linea 4/4` (pedido como `Linea%204%2F4`) con su reserva. |
| T47 | Pedidos mal formados a estadísticas (SEC1, SEC2). | Código de error con un cuerpo `{error}`. | OK: `POST /estadisticas` 405, `GET /estadisticas/modelos` 404, nombre vacío 400 y `top=0` 400, todos con `{"error": …}`. |
| T48 | Estadísticas generales (SEC2). | Total de ventas, facturación y ranking iguales a los del servidor. | OK: 11 ventas y 39 907 402 en los dos; el ranking lo encabeza `Lote Prueba` y `top=2` trae dos. |
| T49 | Con un cliente WebSocket de prueba escuchando `/ws/estadisticas/modelos/Aurora GT` (el que abre el cliente administrativo en CA1), confirmar una reserva y pagarla (CA1). | Un estado nuevo con cada reserva confirmada y cada venta del modelo. | OK: empuja la reserva confirmada y la venta. |
| T50 | Cliente administrativo, "Estadísticas generales" sin filtros, con filtros y con un filtro inválido (CA2). | Los datos, "Sin ventas en el período" y el aviso del filtro. | OK: los tres, y el ranking de dos posiciones. |

### Colección de Postman y cliente de consola sobre el Ob3

| # | Escenario | Resultado esperado | Resultado obtenido |
|---|---|---|---|
| T51 | La colección `docs/postman/` completa, en orden y con la base recién creada. | Todos los tests pasan. | OK con Newman: 26 pedidos, 25 aserciones y 0 fallas. |
| T52 | "Mis reservas" en el cliente de consola con una reserva pagada. | Aparece `VENDIDA` (estado nuevo del Ob3). | OK. |
| T53 | Dar de baja y bajar el stock de un modelo con ventas. | ERR 25 y ERR 24, con un mensaje que nombra las vendidas. | OK: «El modelo tiene reservas pendientes, confirmadas o vendidas» y «El stock nuevo tiene que ser mayor que las reservas pendientes, confirmadas y vendidas». |
| T54 | Subir un archivo que no existe y uno de 2 GB. | El cliente avisa y sigue en el menú. | OK: «No existe el archivo.» y «El archivo es demasiado grande: pesa 2 GB o más.», sin excepción. |

## Observaciones

- **Variable de entorno faltante (T16):** sigue como en el Ob2. El mensaje dice cuál falta o cuál
  está mal, pero sale como `Unhandled exception` con la pila. Funciona según §6.2; mostrar solo el
  mensaje sería más prolijo.
- **Descarga cortada (T13):** un cliente terminado con `docker kill` (SIGKILL) no llega a borrar su
  `.parcial` en `data/descargas`; en la corrida quedó `Aurora GT.bin.parcial`. El archivo final nunca
  se crea, así que no queda una imagen rota con el nombre real.
- **T16 comparte la base y el broker.** El segundo servidor usa la misma MySQL: la base apunta a una
  imagen que el servidor principal no tiene (`Otra Carpeta`). Desde el Ob3 también consume la cola
  `pagos.acreditados` («RabbitMQ: consumiendo pagos.acreditados.») y retoma las reservas pendientes
  al arrancar, así que se corre sin pagos en curso ni reservas pendientes, y se borra al terminar
  (`docker rm -f`). Para volver a los datos de prueba: `docker compose down -v`.
- **T13 con `docker update`:** el cliente se limita a 5 % de CPU recién después de iniciar sesión,
  para no esperar que arranque `dotnet run` con esa CPU.
- **Desde Git Bash**, un `-e CARPETA_IMAGENES=/app/otra` llega convertido en ruta de Windows; hay
  que usar `MSYS_NO_PATHCONV=1` (o PowerShell).
