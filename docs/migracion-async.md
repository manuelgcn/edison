# Migración a `async`/`await` (OPRED-100)

Sección del PDF que pide la letra: las modificaciones al código respecto al Ob1 y su motivación. El
Ob1 (release `v1.0.0`) usaba un `Thread` por cliente, un hilo aceptador y un hilo que revisaba las
reservas cada segundo, con `lock` sobre los repositorios en memoria. El Ob2 prohíbe `Thread` y pide
`Task` con `async`/`await`; la decisión está en [`decisiones.md` §6](decisiones.md#6-obligatorio-2--kickoff-opred-67-0910).
El protocolo no cambió.

## Qué cambió, clase por clase

| Clase | Ob1 | Ob2 | Por qué |
|---|---|---|---|
| `NetworkDataHelper` | `Socket.Send` / `Receive` en un bucle hasta mover todos los bytes | `SendAsync` / `ReceiveAsync` con `CancellationToken`, mismo bucle | Mientras espera bytes de la red no ocupa un hilo, y el cierre del servidor puede cortar una lectura en curso. |
| `Protocolo`, `TransferenciaArchivos`, `Listados` | métodos sincrónicos | `RecibirTramaAsync`, `EnviarTramaAsync`, `EnviarArchivoAsync`, … | Siguen a `NetworkDataHelper`: si la base es `async`, todo lo que la llama también. El código sincrónico que quedó sin uso se borró (§6.7). |
| `Servidor` (aceptación) | `_hiloAceptador = new Thread(Aceptar)` con `Accept()` bloqueante | `await _escucha.AcceptAsync(token)` dentro de `IniciarAsync` | El token del cierre corta la espera de una conexión nueva sin cerrar el socket desde otro hilo. |
| `ManejadorCliente` | `new Thread(Atender)` por cliente; `Esperar()` = `Join()` | `Tarea = AtenderAsync(token)`, una `Task` por cliente | Cien clientes ya no son cien hilos bloqueados en `Receive`: mientras no llega nada, la tarea no ocupa ningún hilo (SR2). |
| `Servidor` (reservas) | `_hiloReservas` recorría las pendientes cada segundo con `Thread.Sleep(1000)` | una `Task` por reserva pendiente: `await Task.Delay(espera, token)` y después confirmar o rechazar | Cada reserva se procesa justo a su plazo, y cancelarla corta su espera con su propio `CancellationTokenSource` (req. 5, ver [`base-de-datos.md`](base-de-datos.md)). |
| `Servidor.Detener` | `_hiloAceptador.Join()`, `_hiloReservas.Join()` y un `Esperar()` por cliente | `await Task.WhenAll(...)` de las tareas de reservas y de clientes | Espera a todas juntas sin bloquear el hilo que cierra. |
| `Program` (servidor) | bucle de `Console.ReadLine` hasta `salir` | un `CancellationTokenSource` de cierre que disparan `SIGTERM` (`PosixSignalRegistration`), `Ctrl+C` y `salir` | En Docker no hay consola: `docker stop` manda `SIGTERM`, y un `ReadLine` que devuelve `null` ya no apaga el servidor (§6.5). **En el Ob3**, con el servidor hospedado en Kestrel para gRPC, el cierre pasó a usar el token del host (`app.Lifetime.ApplicationStopping`), que atiende `SIGTERM` y `Ctrl+C`; `salir` llama a `app.Lifetime.StopApplication()`. Ya no hay `PosixSignalRegistration` ni un `CancellationTokenSource` propio. |
| `Program` (cliente) | vigía `new Thread` con `Thread.Sleep(500)` y `Join` al final | vigía `Task.Run` con `await Task.Delay(500, token)`; al salir se cancela el token y se espera la tarea | Misma función (avisar si el servidor se cae mientras el menú espera en `ReadLine`), sin `Thread`. |
| `Program` (cliente) | `IPAddress.Parse` sobre `ServidorIp` de `config.txt` | `Dns.GetHostAddressesAsync` sobre `SERVIDOR_HOST` y selección de una dirección IPv4; `ConectarAsync` recibe el literal | En Docker el host es el nombre del servicio (`servidor`), que `IPAddress.Parse` no acepta; además, `localhost` puede resolver primero a `::1` y el socket está atado a IPv4. |
| `Cliente` | `lock (_lock)` alrededor de cada pedido y respuesta; `Monitor.TryEnter(_lock)` en `ServidorCerro` | `SemaphoreSlim(1, 1)` con `await WaitAsync` en cada operación y `_semaforo.Wait(0)` en `ServidorCerro`; `CerrarAsync` usa el mismo camino async | No se puede hacer `await` dentro de un `lock`; el semáforo evita mezclar respuestas y el vigía no lee el socket en medio de una. `_cerrando` ya existía en el Ob1. |
| `Cliente` (conexión) | constructor `Cliente(ip, puerto)` con `Connect()` bloqueante | constructor privado y la fábrica `static ConectarAsync(ip, puerto, token)`, que hace `await ConnectAsync(...)` y devuelve el cliente ya conectado | Un constructor no puede esperar. Con la fábrica no existe un `Cliente` sin conectar: si la conexión falla, se libera el socket y la excepción llega a `Program`. |
| `RepositorioModelos`, `RepositorioUsuarios`, `RepositorioActividades` | colecciones en memoria con `lock (_lock)` en cada método | MySQL con `MySqlConnector` async; las reglas que cruzan modelos y reservas en una transacción con `SELECT … FOR UPDATE` | Con varias conexiones y `await`, quien serializa es la base, no un `lock` del proceso. Ver [`base-de-datos.md`](base-de-datos.md#reglas-de-stock-sin-lock). |
| `BaseDatos` (nueva) | — | `EsperarAsync` reintenta la conexión 30 veces con `await Task.Delay(3 s)` | El servidor puede arrancar antes que MySQL; la espera no bloquea un hilo. |
| `Configuracion` | `LectorConfig` leía `config.txt` | `Environment.GetEnvironmentVariable`, sin defaults en el código | Lo pide la letra para Docker (§6.2). |

**Lo que no cambió:** `Servidor` sigue usando `lock (_lockClientes)` para la lista de clientes
conectados. Ahí no hay ningún `await` adentro (solo `Add`, `Remove` y `ToArray`), así que el `lock`
es correcto y más simple que un semáforo. En el cliente, `_cerrando` y el UTF-8 de consola ya
existían en el Ob1; el Ob2 solo cambia cómo se toma el bloqueo y cómo se hace el cierre asincrónico.

## Las tareas del servidor

Reemplaza al diagrama de hilos del Ob1. Todas cuelgan del mismo token de cierre.

> **Ob3:** el diagrama es el del Ob2. Con el servidor hospedado en Kestrel para gRPC, `Program` ya no
> crea un `CancellationTokenSource`: el token de cierre es `app.Lifetime.ApplicationStopping`, que
> disparan `SIGTERM`, `Ctrl+C` y `salir` (con `StopApplication()`). Del mismo token cuelga además el
> consumo de pagos de RabbitMQ (`ConsumidorPagos.EjecutarAsync`). El resto del árbol sigue igual, salvo
> que `CancelarTareaReserva` hoy se llama `CancelarTareaReservaAsync`. El orden de cierre del Ob3
> está en [`arquitectura-ob3.md`](arquitectura-ob3.md), sección 4.1.

```mermaid
flowchart TD
    P["Program<br/>CancellationTokenSource de cierre"] -->|SIGTERM / Ctrl+C / salir| C((Cancel))
    P --> B["BaseDatos.EsperarAsync<br/>reintentos con Task.Delay"]
    B --> I["Servidor.IniciarAsync"]
    I --> R["RetomarPendientesAsync<br/>vencidas en orden de id"]
    R --> A["bucle AcceptAsync(token)"]
    A -->|por conexión| M["ManejadorCliente.AtenderAsync<br/>una Task por cliente"]
    M -->|crear reserva| T["ProcesarReservaAsync<br/>una Task por reserva:<br/>Task.Delay(espera, token)"]
    M -->|cancelar reserva| X["CancelarTareaReserva(id)<br/>cts.Cancel()"]
    X -.corta el Delay.-> T
    R -->|no vencidas| T
    T -->|confirmada| K["comprobante-&lt;id&gt;.txt"]
    C -.-> A
    C -.-> M
    C -.-> T
    A -->|al cancelar| D["DetenerAsync<br/>Task.WhenAll(reservas)<br/>cerrar clientes<br/>Task.WhenAll(clientes)"]
```

En el Ob1 eran 2 hilos fijos más uno por cliente. En el Ob2 los hilos salen del pool de .NET solo
mientras hay trabajo que hacer: una tarea que espera la red, un `Task.Delay` o una consulta a MySQL
no ocupa ninguno.

## Beneficios respecto al Ob1

- **Escala con los clientes conectados.** Un cliente inactivo es una tarea esperando, no un hilo
  bloqueado con su memoria de pila.
- **Reservas a su plazo exacto.** Antes una reserva se procesaba hasta un segundo tarde (el
  `Sleep(1000)` del hilo que revisaba), y el hilo trabajaba aunque no hubiera ninguna pendiente.
- **Cancelación real (req. 5).** Cancelar una reserva pendiente corta su `Task.Delay` con su
  `CancellationTokenSource`; antes solo se cambiaba el estado y el hilo la salteaba en la vuelta
  siguiente.
- **Cierre ordenado en Docker.** Un solo token de cierre llega a la aceptación, a cada cliente y a
  cada reserva, y `docker stop` lo dispara. Antes había que escribir `salir` en la consola.
- **Sin estado compartido en memoria.** Los datos están en MySQL y sobreviven al reinicio: las
  reservas pendientes se retoman al arrancar.
- **Control automático.** El grep de control da vacío: no queda `Thread`,
  `Thread.Sleep`, `.Wait()` ni `.Result` en el código.
