# Imagen del servidor: multi-stage contra single-stage (OPRED-118; medido de nuevo el 22/11, OPRED-152)

La letra del Ob3 exige multi-stage en el servidor principal y pide justificar con números por qué es
mejor que single-stage. Se midió el mismo servidor, el de la entrega (con gRPC y RabbitMQ), construido
de las dos formas:

- **Single-stage:** el Dockerfile del Ob2 (commit `355e516`: `sdk:10.0`, `dotnet build` y `dotnet run`),
  con `Edison.Contratos` y el puerto de gRPC agregados para que compile el servidor de hoy.
- **Multi-stage:** el del repo, [`src/Edison.Server/Dockerfile`](../src/Edison.Server/Dockerfile)
  (`sdk:10.0` para compilar, `aspnet:10.0` para correr, `dotnet publish` y `dotnet Edison.Server.dll`).

## Resultados

Mediana de tres corridas.

| Medida | Single-stage | Multi-stage | Diferencia |
|---|---|---|---|
| Tamaño de la imagen (`docker images`) | 1.572 MB | 368 MB | **−77 %** |
| Tamaño comprimido (`docker save \| gzip`) | 453 MB | 104 MB | −77 % |
| Lo propio, sobre la imagen base | 268 MB (sobre 1.304 MB del SDK) | 3,4 MB (sobre 364 MB de aspnet) | −99 % |
| Capas | 22 | 8 | −14 |
| Trae el SDK | sí (1) | no (0) | |
| Trae el código fuente | sí: 55 `.cs` y 4 `.csproj` | no: 0 | |
| Build en frío (`--no-cache`) | 12,9 s | 8,7 s | −4,2 s |
| Build con un `.cs` cambiado | 4,6 s | 4,5 s | igual |
| Rebuild sin cambios | 0,5 s | 0,5 s | igual |
| Arranque hasta "escuchando" | 1,2 s | 0,7 s | −0,5 s |
| Memoria del contenedor (`docker stats`) | 89 MiB | 28 MiB | **−69 %** |
| Procesos | 2: `dotnet run` y el servidor | 1: el servidor | |
| `docker stop` | 0,2 s, cierre ordenado | 0,3 s, cierre ordenado | igual |

## Lectura

- **Tamaño.** La imagen final no lleva el SDK (compilador, MSBuild, NuGet), que es casi todo lo que
  pesaba. Lo que cambia entre versiones del servidor baja de 268 MB a 3,4 MB: si el host ya tiene la
  imagen base, un deploy descarga eso y nada más. De esos 268 MB, 119 MB son los paquetes NuGet
  restaurados, y 99 MB de ellos son `Grpc.Tools`, el compilador de `.proto`, que solo hace falta para
  compilar.
- **Superficie de ataque.** Sin SDK ni fuentes, quien entre al contenedor no puede compilar ni leer el
  código, y hay menos paquetes que parchear.
- **Memoria y arranque.** `dotnet run` deja vivo el CLI de .NET como proceso padre del servidor, y
  además evalúa el proyecto antes de arrancarlo. Con `dotnet Edison.Server.dll` corre solo el servidor.
- **Tiempo de build.** Con un cambio de código o sin cambios tardan lo mismo: las dos compilan con el
  mismo SDK y aprovechan la misma caché de `restore`. En frío el multi-stage fue más rápido, y sus
  tres corridas variaron más (11,7 s, 8,2 s y 8,7 s) que las del single-stage (12,9 s, 12,8 s y 13,1 s).
- **Cierre.** Las dos reciben el SIGTERM de `docker stop` y cierran ordenado (§6.5): `dotnet run` lo
  reenvía al servidor.

**Primera medición (12/11, OPRED-118).** Se hizo con el servidor de ese día, antes de sumarle gRPC y
RabbitMQ: 1.354 MB contra 344 MB (−75 %) y 39 MB propios contra 1,8 MB. Con las dependencias del Ob3
la diferencia creció, porque el single-stage se queda con todo lo que el build descarga.

## Cómo se midió

Docker 29.9.3 sobre WSL2, con 16 CPU y 15,5 GiB de RAM para Docker; `sdk:10.0` y `aspnet:10.0`
(Ubuntu 24.04) ya descargadas. Cada build se hizo desde una copia limpia del repo (`develop`,
`451fdc8`):

- **En frío:** `docker build --no-cache -f src/Edison.Server/Dockerfile .`
- **Con un `.cs` cambiado:** se agregó un comentario a `Program.cs` y se volvió a construir.
- **Sin cambios:** el mismo build otra vez.
- **Capas:** `docker image inspect --format '{{len .RootFS.Layers}}'`.
- **SDK y fuentes:** `dotnet --list-sdks` y `find / -name '*.cs'` dentro de la imagen.
- **Arranque:** desde `docker run` hasta que el log dice "escuchando", contra MySQL 8.4 (con
  `db/init.sql`) y RabbitMQ ya levantados.
- **Memoria:** `docker stats --no-stream` ocho segundos después de arrancar, sin clientes.
- **Procesos:** `docker top`.
