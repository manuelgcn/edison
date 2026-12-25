# Ejecutar EDISON

Guía completa: Docker, variables, Postman y ejecución sin Docker.

## Ejecutar con Docker

Requiere Docker con `docker compose`. Todo se corre desde la raíz del repositorio.

**1. Contraseñas.** Copiar `.env.example` a `.env` y cambiar las contraseñas (sin `;`) y
`JWT_CLAVE` (32 caracteres o más). El `.env` no se sube; sin él, o si le falta una variable, compose
no arranca y dice cuál.

```powershell
Copy-Item .env.example .env
```

**2. Base, RabbitMQ y servicios.** Construye las imágenes y levanta MySQL, RabbitMQ, el servidor,
pagos (REST en <http://localhost:5001>), el cliente web (la página en <http://localhost:5002>),
estadísticas (REST en <http://localhost:5003>) y comprobantes. La primera vez MySQL carga
`db/init.sql` (esquema y datos de prueba) y cada servicio espera lo que necesita. La consola de
RabbitMQ queda en <http://localhost:15672>, con `RABBITMQ_USUARIO` y `RABBITMQ_PASSWORD` del `.env`.

Si ya corriste una versión anterior del Ob3 en esta máquina, `docker compose down -v` antes:
`db/init.sql` solo se carga con el volumen vacío.

```powershell
docker compose up -d --build
docker compose logs -f servidor
```

**3. Clientes.** Son de consola y compose no los levanta con `up` (tienen los perfiles `cliente` y
`admin`); la primera vez, `docker compose run` construye su imagen. Uno por terminal; para probar
SR2, abrir dos terminales con el cliente:

```powershell
docker compose run --rm cliente
docker compose run --rm admin
```

El cliente administrativo tiene dos opciones. "Estadísticas de un modelo en vivo" (CA1) pide el nombre
(por ejemplo `Aurora GT`), muestra su estado y uno nuevo con cada reserva confirmada o cancelada y cada
venta de ese modelo, hasta apretar Enter. "Estadísticas generales" (CA2) pide los filtros opcionales:
desde y hasta (`aaaa-mm-dd`) y el largo del ranking. Las estadísticas no arrancan en cero: cuentan las
dos reservas de prueba, que el servidor confirma a los 10 s de levantar.

**4. Cerrar.** `docker compose stop` (o `docker compose down`) manda `SIGTERM` y el servidor cierra
ordenado: deja de aceptar, cancela las reservas pendientes y cierra los clientes conectados, que
avisan que se perdió la conexión. También se puede escribir `salir` en su consola con
`docker compose attach servidor`. Los datos quedan en los volúmenes `edison-db-ob3` y `edison-rabbitmq`
(los mensajes persistentes del broker); para volver a los datos de prueba: `docker compose down -v`.

### Comprobantes en paralelo (SC2) y webhook (SC3)

Cada venta deja `data/comprobantes-venta/comprobante-venta-<id de la venta>.txt` unos 8 s después
(`SEGUNDOS_GENERACION_COMPROBANTE`). Para repartir el trabajo entre tres instancias y ver cuál toma
cada venta (cada línea del log trae entre corchetes el id del contenedor que la escribió):

```powershell
docker compose up -d --scale comprobantes=3
docker compose logs -f comprobantes
```

Para ver el webhook sin depender del azar: registrar un pago con `webhookUrl` (una URL propia de
<https://webhook.site>) y procesarlo forzando el resultado. La reserva tiene que estar confirmada y
sin pago (si no, 409); con la base recién creada sirve la 1, de `bruno`, a partir de los 10 s de
levantar:

```powershell
$pago = Invoke-RestMethod -Method Post -Uri http://localhost:5001/pagos -ContentType "application/json" `
  -Body '{ "reservaId": 1, "usuario": "bruno", "webhookUrl": "https://webhook.site/<tu-id>" }'
Invoke-RestMethod -Method Post -Uri "http://localhost:5001/pagos/$($pago.id)/procesamiento?resultado=acreditado"
docker compose logs -f comprobantes
```

En el log aparecen `generando comprobante...`, `comprobante-venta-<id>.txt listo.` y
`webhook notificado.`; en webhook.site, un POST con un JSON de cuatro campos: `content` (un resumen en
texto), `ventaId`, `archivo` y `comprobante` (el texto completo). Por `content`, la misma URL puede
ser un webhook de Discord, que muestra ese texto como mensaje. Hace hasta 3 intentos (espera 2 s y
4 s; 10 s de timeout cada uno); si el destino falla, queda `el webhook no respondió, se sigue sin
notificar.` y el comprobante igual está generado. Desde la página también se puede: campo "URL del
webhook (opcional)" al pagar, pero ahí el resultado del pago es al azar.

### Archivos desde el host

Las carpetas de `data/` son bind mounts: Docker las crea si no existen y lo que escriben los
contenedores se ve directo en el host.

| En el host | En el contenedor | Qué hay |
|---|---|---|
| `data/imagenes` | `servidor:/app/imagenes` | imágenes de los modelos subidas por los clientes |
| `data/comprobantes` | `servidor:/app/comprobantes` | `comprobante-<id>.txt` de cada reserva confirmada |
| `data/comprobantes-venta` | `comprobantes:/app/comprobantes-venta` | `comprobante-venta-<id>.txt` de cada venta (todas las réplicas escriben acá) |
| `data/descargas` | `cliente:/app/descargas` | imágenes que descarga el cliente |
| `data/subir` | `cliente:/app/subir` (solo lectura) | imágenes para subir desde el cliente |

El cliente lee la imagen a subir de su propio disco, así que dentro del contenedor solo ve
`data/subir`: copiar ahí la imagen y, al subirla, indicar la ruta `/app/subir/<archivo>`.

### Variables de entorno en Docker

Los valores por defecto están en el `ENV` de cada Dockerfile; compose o `docker run -e` los pisan.

| Variable | Contenedor | Valor |
|---|---|---|
| `SERVIDOR_IP` | servidor | `0.0.0.0` |
| `SERVIDOR_PUERTO` | servidor y cliente | `6000` |
| `GRPC_PUERTO` | servidor | `5000` (gRPC sobre HTTP/2, en la misma IP que el TCP) |
| `CARPETA_IMAGENES` | servidor | `/app/imagenes` |
| `CARPETA_COMPROBANTES` | servidor | `/app/comprobantes` |
| `SEGUNDOS_PROCESAMIENTO_RESERVAS` | servidor | `10` |
| `TAMANIO_MAXIMO_IMAGEN_MB` | servidor | `5` |
| `DB_CONEXION` | servidor, pagos y estadísticas | `Server=db;Port=3306;Database=edison`, `edison_pagos` o `edison_estadisticas` según el servicio; la arma compose desde el `.env` |
| `SERVIDOR_HOST` | cliente | `servidor` (nombre del servicio o del contenedor) |
| `CARPETA_DESCARGAS` | cliente | `/app/descargas` |
| `SERVIDOR_GRPC_URL` | pagos y web | `http://servidor:5000` (gRPC sobre HTTP/2) |
| `PAGOS_URL` | web | `http://pagos:5001` |
| `JWT_CLAVE` | web | del `.env`, 32 caracteres o más (firma de los JWT) |
| `JWT_MINUTOS` | web | `30` |
| `NOTIFICAR_PAGOS_ACREDITADOS` | pagos | `true` o `false`, del `.env`; con `false` no se conecta a RabbitMQ |
| `SEGUNDOS_PROCESAMIENTO_PAGO` | pagos | `3` (demora simulada de SGP2) |
| `CARPETA_COMPROBANTES_VENTA` | comprobantes | `/app/comprobantes-venta` |
| `SEGUNDOS_GENERACION_COMPROBANTE` | comprobantes | `8` (demora simulada de SC2) |
| `ESTADISTICAS_URL` | admin | `http://estadisticas:5003` |
| `ASPNETCORE_HTTP_PORTS` | pagos, web y estadísticas | `5001`, `5002` y `5003`: el puerto HTTP, con la variable estándar de ASP.NET |
| `RABBITMQ_HOST` | servidor, pagos, web, estadísticas y comprobantes | `rabbitmq` (nombre del servicio), lo pone compose |
| `RABBITMQ_USUARIO`, `RABBITMQ_PASSWORD` | servidor, pagos, web, estadísticas y comprobantes | del `.env` |
| `MYSQL_PASSWORD`, `MYSQL_ROOT_PASSWORD` | db | del `.env` |
| `RABBITMQ_DEFAULT_USER`, `RABBITMQ_DEFAULT_PASS` | rabbitmq | `RABBITMQ_USUARIO` y `RABBITMQ_PASSWORD` del `.env` |

### Sin compose (`docker run`)

Lo mismo a mano. Los contenedores se tienen que llamar `db`, `rabbitmq`, `servidor`, `pagos` y
`estadisticas`, porque son los nombres que usan `DB_CONEXION`, `RABBITMQ_HOST`, `SERVIDOR_GRPC_URL`,
el `SERVIDOR_HOST` del cliente, `PAGOS_URL` y el `ESTADISTICAS_URL` del admin.
En PowerShell, con la contraseña en `$pass` (acá la misma para MySQL y RabbitMQ):

```powershell
$pass = "<MYSQL_PASSWORD>"
docker network create edison
docker build -f src/Edison.Server/Dockerfile -t edison-servidor .
docker build -f src/Edison.Client/Dockerfile -t edison-cliente .
docker build -f src/Edison.Pagos/Dockerfile -t edison-pagos .
docker build -f src/Edison.Web/Dockerfile -t edison-web .
docker build -f src/Edison.Estadisticas/Dockerfile -t edison-estadisticas .
docker build -f src/Edison.Comprobantes/Dockerfile -t edison-comprobantes .
docker build -f src/Edison.Admin/Dockerfile -t edison-admin .

docker run -d --name db --network edison -e MYSQL_DATABASE=edison -e MYSQL_USER=edison `
  -e MYSQL_PASSWORD=$pass -e MYSQL_ROOT_PASSWORD=$pass -e TZ=America/Montevideo `
  -v edison-db-ob3:/var/lib/mysql -v "${PWD}/db/init.sql:/docker-entrypoint-initdb.d/init.sql:ro" mysql:8.4

docker run -d --name rabbitmq --hostname rabbitmq --network edison -p 5672:5672 -p 15672:15672 `
  -e RABBITMQ_DEFAULT_USER=edison -e RABBITMQ_DEFAULT_PASS=$pass `
  -v edison-rabbitmq:/var/lib/rabbitmq rabbitmq:4-management

docker run -d --name servidor --network edison -p 6000:6000 -p 5000:5000 `
  -e "DB_CONEXION=Server=db;Port=3306;Database=edison;User ID=edison;Password=$pass" `
  -e RABBITMQ_HOST=rabbitmq -e RABBITMQ_USUARIO=edison -e RABBITMQ_PASSWORD=$pass `
  -v "${PWD}/data/imagenes:/app/imagenes" -v "${PWD}/data/comprobantes:/app/comprobantes" edison-servidor

docker run -d --name pagos --network edison -p 5001:5001 `
  -e "DB_CONEXION=Server=db;Port=3306;Database=edison_pagos;User ID=edison;Password=$pass" `
  -e SERVIDOR_GRPC_URL=http://servidor:5000 -e NOTIFICAR_PAGOS_ACREDITADOS=true `
  -e RABBITMQ_HOST=rabbitmq -e RABBITMQ_USUARIO=edison -e RABBITMQ_PASSWORD=$pass edison-pagos

docker run -d --name web --network edison -p 5002:5002 `
  -e SERVIDOR_GRPC_URL=http://servidor:5000 -e PAGOS_URL=http://pagos:5001 -e "JWT_CLAVE=<JWT_CLAVE>" `
  -e RABBITMQ_HOST=rabbitmq -e RABBITMQ_USUARIO=edison -e RABBITMQ_PASSWORD=$pass edison-web

docker run -d --name estadisticas --network edison -p 5003:5003 `
  -e "DB_CONEXION=Server=db;Port=3306;Database=edison_estadisticas;User ID=edison;Password=$pass" `
  -e RABBITMQ_HOST=rabbitmq -e RABBITMQ_USUARIO=edison -e RABBITMQ_PASSWORD=$pass edison-estadisticas

# Sin --name ni puerto: repetir la línea levanta otra instancia (SC2).
docker run -d --network edison -v "${PWD}/data/comprobantes-venta:/app/comprobantes-venta" `
  -e RABBITMQ_HOST=rabbitmq -e RABBITMQ_USUARIO=edison -e RABBITMQ_PASSWORD=$pass edison-comprobantes

docker run -it --rm --network edison -v "${PWD}/data/descargas:/app/descargas" `
  -v "${PWD}/data/subir:/app/subir:ro" edison-cliente
docker run -it --rm --network edison edison-admin
```

Sin `-it` el cliente y el admin terminan apenas arrancan. El servidor reintenta la conexión a MySQL
hasta ~90 s mientras carga `init.sql`. Para cerrarlo: `docker stop servidor`.

## Probar las APIs con Postman

La colección y su environment están en [`postman/`](postman/): los pedidos REST de pagos,
web y estadísticas. Los WebSocket se prueban con la página (CWP3) y el cliente administrativo (CA1).

1. En Postman, **Import** de `edison-ob3.postman_collection.json` y
   `edison-ob3.postman_environment.json`, y elegir el environment **EDISON local** (apunta a
   `localhost:5001`, `5002` y `5003`).
2. La variable `webhookUrl` del environment viene vacía (sin webhook); para ver SC3, ponerle una URL
   propia de <https://webhook.site>.
3. Correr la colección **en orden y sobre la base recién creada** (`docker compose down -v` y
   `docker compose up -d --build`), unos 15 s después de levantar: usa las reservas 1 y 2 de los datos
   de prueba, que se confirman a los 10 s, y la 1 termina vendida. En una segunda corrida sin recrear
   la base, el primer pedido da 409 y los que dependen de él fallan.

## Compilar desde el código (sin Docker)

Requiere el SDK de .NET 10.

```powershell
dotnet build Edison.slnx
```

La configuración va por **variables de entorno**; si falta una, la aplicación no arranca y dice
cuál. `dotnet run` toma los valores de `Properties/launchSettings.json` de cada proyecto (los siete
tienen el suyo). Lo que lleva contraseña (`DB_CONEXION`, `RABBITMQ_USUARIO`, `RABBITMQ_PASSWORD`,
`JWT_CLAVE`) no está ahí: se pasa con `$env:` en la misma terminal. Si el stack completo de compose
está levantado, parar antes el servicio que se va a correr a mano (por ejemplo
`docker compose stop servidor`): usa el mismo puerto. Servidor y cliente:

| Variable | Server | Client | Uso |
|---|---|---|---|
| `SERVIDOR_IP` | ✓ | | IP donde escucha el servidor (`0.0.0.0` para aceptar desde otra máquina) |
| `SERVIDOR_HOST` | | ✓ | nombre o IP del servidor al que se conecta el cliente |
| `SERVIDOR_PUERTO` | ✓ | ✓ | puerto TCP |
| `GRPC_PUERTO` | ✓ | | puerto gRPC (HTTP/2), el que usan pagos y la web |
| `CARPETA_IMAGENES` | ✓ | | dónde guarda el servidor las imágenes subidas |
| `CARPETA_COMPROBANTES` | ✓ | | dónde guarda el servidor los comprobantes de las reservas confirmadas |
| `SEGUNDOS_PROCESAMIENTO_RESERVAS` | ✓ | | segundos hasta confirmar o rechazar una reserva |
| `TAMANIO_MAXIMO_IMAGEN_MB` | ✓ | | tamaño máximo de imagen aceptado |
| `CARPETA_DESCARGAS` | | ✓ | dónde guarda el cliente las imágenes descargadas |
| `DB_CONEXION` | ✓ | | cadena de conexión a MySQL (no está en `launchSettings.json` porque lleva la contraseña) |
| `RABBITMQ_HOST` | ✓ | | host del broker; `localhost` en `launchSettings.json` |
| `RABBITMQ_USUARIO`, `RABBITMQ_PASSWORD` | ✓ | | credenciales del broker, las del `.env` |

El servidor no arranca sin la base: al iniciar reintenta la conexión 30 veces, cada 3 s, y después
termina. Sin RabbitMQ arranca igual y reintenta la conexión cada 5 s.
Para correrlo con `dotnet run`, levantar la base y RabbitMQ (con el `.env` copiado de `.env.example`)
y pasarle lo que falta en la misma terminal; el cliente va en otra terminal:

```powershell
docker compose up -d db rabbitmq
$env:DB_CONEXION = "Server=127.0.0.1;Port=3306;Database=edison;User ID=edison;Password=<MYSQL_PASSWORD del .env>"
$env:RABBITMQ_USUARIO = "edison"
$env:RABBITMQ_PASSWORD = "<RABBITMQ_PASSWORD del .env>"
dotnet run --project src/Edison.Server
```

```powershell
dotnet run --project src/Edison.Client
```

Las carpetas relativas se toman desde el binario. Para correr en dos PCs, poner en `SERVIDOR_IP` la
IP de la máquina del servidor (o `0.0.0.0`) y en `SERVIDOR_HOST` del cliente esa misma IP.

### Servidor de pagos (Ob3)

`Edison.Pagos` es la API REST de pagos (SGP1 a SGP3) y publica los pagos acreditados en RabbitMQ
(SGP4). Para correrlo con `dotnet run`, levantar la base, RabbitMQ y el servidor principal para tener
el gRPC del puerto 5000, y pasarle sus variables. El `--build` hace falta si la imagen del servidor es
anterior a un cambio de `edison.proto`: sin él, un método gRPC nuevo responde `Unimplemented`.

```powershell
docker compose up -d --build db rabbitmq servidor
$env:DB_CONEXION = "Server=127.0.0.1;Port=3306;Database=edison_pagos;User ID=edison;Password=<MYSQL_PASSWORD del .env>"
$env:SERVIDOR_GRPC_URL = "http://localhost:5000"
$env:NOTIFICAR_PAGOS_ACREDITADOS = "true"
$env:RABBITMQ_HOST = "localhost"
$env:RABBITMQ_USUARIO = "edison"
$env:RABBITMQ_PASSWORD = "<RABBITMQ_PASSWORD del .env>"
dotnet run --project src/Edison.Pagos
```

`ASPNETCORE_HTTP_PORTS` ya vale 5001 en `launchSettings.json`. La base `edison_pagos` la crea
`db/init.sql`.

| Variable | Uso |
|---|---|
| `DB_CONEXION` | MySQL de pagos; el `Database` tiene que ser `edison_pagos` (no `edison`) |
| `SERVIDOR_GRPC_URL` | URL del gRPC del servidor principal, por ejemplo `http://localhost:5000` |
| `ASPNETCORE_HTTP_PORTS` | puerto REST de pagos; 5001 en `launchSettings.json` |
| `NOTIFICAR_PAGOS_ACREDITADOS` | `true` publica `PagoAcreditado` en RabbitMQ; `false` lo desactiva. Sin default en el código |
| `SEGUNDOS_PROCESAMIENTO_PAGO` | demora simulada de SGP2; 3 en el Dockerfile y en `launchSettings.json` |
| `RABBITMQ_HOST` | host del broker; `localhost` al correr con `dotnet run`. Solo se lee si la notificación está encendida |
| `RABBITMQ_USUARIO` / `RABBITMQ_PASSWORD` | credenciales del broker, las del `.env` |

**SGP4.** Con `NOTIFICAR_PAGOS_ACREDITADOS=true`, al acreditarse un pago se publica `PagoAcreditado`
en la cola durable `pagos.acreditados` (exchange default) con mensaje persistente. Para verlo, entrar
a `http://localhost:15672` → **Queues** → `pagos.acreditados` → **Get messages**: el JSON tiene que
traer `eventoId`, `pagoId`, `reservaId`, `usuario`, `monto`, `fecha` y `webhookUrl`, y las propiedades
`delivery_mode=2` y `message_id`. No hace falta que el servidor principal lo consuma: si está caído, el
mensaje queda esperando en la cola. Si RabbitMQ está caído, la API arranca igual y el publicador
reintenta cada 5 s; al apagar la app espera hasta 3 s para vaciar lo encolado. Con `false`, el pago
queda `Acreditado` pero no se publica nada.

**SGP2.** `POST /pagos/{id}/procesamiento` espera `SEGUNDOS_PROCESAMIENTO_PAGO` y deja el pago
`Acreditado` o `Rechazado` al azar; con `?resultado=acreditado` o `?resultado=rechazado` se fuerza, para
que las pruebas se puedan repetir. Responde 200 con el pago, 404 si no existe y 409 si ya se procesó.
Acreditado publica `PagoAcreditado` (SGP4) y el servidor registra la venta; rechazado libera la reserva,
que se puede volver a pagar o cancelar. Si el servidor principal no responde al liberar, el pago queda
rechazado y la respuesta es 503: repetir el mismo POST reintenta la liberación.

`POST /pagos` recibe `{ "reservaId": 1, "usuario": "bruno", "webhookUrl": "..." }` y el webhook es
opcional. `GET /pagos/{id}` devuelve un pago o 404; `GET /reservas/{id}/pagos` los de una reserva
(404 si la reserva no existe) y `GET /pagos?usuario=...` los de un usuario, con el filtro opcional.
Los ejemplos completos están en `src/Edison.Pagos/Edison.Pagos.http`.

### Cliente web (Ob3)

`Edison.Web` es el backend del navegador (CWP1–CWP4): sirve la página de `wwwroot` en
<http://localhost:5002> y traduce a gRPC con el servidor principal y a REST con pagos. Con Docker
viene en el `docker compose up -d --build` de arriba (servicio `web`). Para correrlo con `dotnet run`,
levantar antes lo demás:

```powershell
docker compose up -d --build db rabbitmq servidor pagos
$env:SERVIDOR_GRPC_URL = "http://localhost:5000"
$env:PAGOS_URL = "http://localhost:5001"
$env:RABBITMQ_HOST = "localhost"
$env:RABBITMQ_USUARIO = "edison"
$env:RABBITMQ_PASSWORD = "<RABBITMQ_PASSWORD del .env>"
$env:JWT_CLAVE = "<JWT_CLAVE del .env, 32 caracteres o más>"
dotnet run --project src/Edison.Web
```

`ASPNETCORE_HTTP_PORTS` y `JWT_MINUTOS` (30) ya están en `launchSettings.json`.

**Sesión (CWP1).** `POST /api/login` con `{ "usuario": "bruno", "password": "contraseña" }` (los
usuarios del Ob1) devuelve `{ "token": "…" }`, un JWT que vence a los `JWT_MINUTOS`. Lo que es de un
usuario se pide con `Authorization: Bearer <token>`; sin token, o con uno vencido, la respuesta es 401.
No hay logout en el servidor: la página borra el token (botón "Salir").

**Pagos del usuario (CWP4).** Con sesión, la página muestra las reservas confirmadas del usuario
(`GET /api/reservas`) y sus pagos (`GET /api/pagos`). "Pagar" hace `POST /api/pagos` con
`{ "reservaId": 1 }` (y `webhookUrl` si se completa): la web registra el pago en pagos y lo procesa,
con resultado al azar, así que tarda lo que `SEGUNDOS_PROCESAMIENTO_PAGO`. El usuario sale del token,
nunca del cuerpo. Hace falta pagos corriendo (`docker compose up -d --build db rabbitmq servidor pagos`).

`GET /api/catalogo` es público y
devuelve `id` (el nombre del modelo), `nombre`, `precio` en centavos y `disponibles`. Los ejemplos
están en `src/Edison.Web/Edison.Web.http`.

El catálogo se actualiza solo (CWP3): la página abre `ws://localhost:5002/ws/catalogo` y recibe un
cambio por cada `modelo.modificado` o `modelo.eliminado` de RabbitMQ (cola `web.catalogo`). Para verlo,
con la página abierta, cambiá el precio de un modelo, reservalo, dalo de alta o de baja desde el
cliente de consola. Si la web se corta, la página dice "Sin conexión en vivo; reintentando…", se
reconecta cada 3 s y vuelve a pedir el catálogo entero.

### Estadísticas y cliente administrativo (Ob3)

`Edison.Estadisticas` consume los eventos de RabbitMQ (cola `estadisticas`), los guarda en su base
`edison_estadisticas` y los expone en <http://localhost:5003>. `Edison.Admin` es la consola que lo usa.

| Endpoint | Qué devuelve |
|---|---|
| `GET /estadisticas/modelos/{nombre}` | SEC1: reservas confirmadas, ventas y total facturado del modelo |
| `GET /estadisticas?desde=&hasta=&top=` | SEC2 y CA2: total de ventas, facturación y ranking; los tres filtros son opcionales (fechas `aaaa-mm-dd`) |
| `WS /ws/estadisticas/modelos/{nombre}` | CA1: el estado del modelo al conectarse y uno nuevo por cada evento |

Con `dotnet run`, cada uno en su terminal; los eventos los publica el servidor principal:

```powershell
docker compose up -d --build db rabbitmq servidor
$env:DB_CONEXION = "Server=127.0.0.1;Port=3306;Database=edison_estadisticas;User ID=edison;Password=<MYSQL_PASSWORD del .env>"
$env:RABBITMQ_USUARIO = "edison"
$env:RABBITMQ_PASSWORD = "<RABBITMQ_PASSWORD del .env>"
dotnet run --project src/Edison.Estadisticas
```

```powershell
dotnet run --project src/Edison.Admin
```

`ASPNETCORE_HTTP_PORTS` (5003), `RABBITMQ_HOST` y el `ESTADISTICAS_URL` del admin
(`http://localhost:5003`) ya están en `launchSettings.json`.

### Servidor de comprobantes (Ob3)

`Edison.Comprobantes` no tiene puerto: consume `venta.registrada` de la cola `comprobantes.ventas`,
genera el comprobante de la venta (SC1) y, si el pago traía `webhookUrl`, lo notifica (SC3). Varias
instancias se reparten la cola (SC2). Cómo verlo está en
[Comprobantes en paralelo (SC2) y webhook (SC3)](#comprobantes-en-paralelo-sc2-y-webhook-sc3). Con
`dotnet run`, una terminal por instancia:

```powershell
docker compose up -d --build db rabbitmq servidor pagos
$env:RABBITMQ_USUARIO = "edison"
$env:RABBITMQ_PASSWORD = "<RABBITMQ_PASSWORD del .env>"
dotnet run --project src/Edison.Comprobantes
```

`RABBITMQ_HOST`, `SEGUNDOS_GENERACION_COMPROBANTE` (8) y `CARPETA_COMPROBANTES_VENTA`
(`comprobantes-venta`, que se crea al lado del binario) ya están en `launchSettings.json`.

## Datos de prueba

La base arranca con usuarios, modelos y reservas de prueba, que carga `db/init.sql` (para volver a ellos: `docker compose down -v`):

| Usuario | Contraseña |
|---|---|
| `ana` | `1234` |
| `bruno` | `contraseña` |
| `carla` | `1234` |

Las reservas de prueba son la 1 (`bruno`, Aurora GT) y la 2 (`carla`, Brisa City): nacen pendientes y
el servidor las confirma a los 10 s de arrancar. El detalle de los modelos precargados está en [`decisiones.md`](decisiones.md#5-datos-de-prueba-precargados-opred-31).
