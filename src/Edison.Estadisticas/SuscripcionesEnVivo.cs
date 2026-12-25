using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;
using Edison.Contratos;

namespace Edison.Estadisticas;

// CA1 (decisiones §7.5): /ws/estadisticas/modelos/{nombre}. Al conectarse el cliente recibe el estado del
// modelo, y después uno nuevo cada vez que el consumidor procesa un evento de ese modelo. El servidor empuja:
// es lo que REST no puede hacer.
public class SuscripcionesEnVivo
{
    // Un cliente que no lee (proceso suspendido, consola trabada) llena el buffer TCP y su SendAsync no
    // vuelve nunca. Con este límite se lo corta a él, en vez de trabar al consumidor de eventos que espera la
    // notificación.
    private static readonly TimeSpan LimiteEnvio = TimeSpan.FromSeconds(5);
    // Al apagar: lo que se espera a que el cliente conteste el cierre antes de cortarlo.
    private static readonly TimeSpan GraciaCierre = TimeSpan.FromSeconds(2);

    // Por modelo, sin distinguir mayúsculas, como la PK de modelos (§6.1). Cada socket con su id para poder
    // sacarlo solo a él. Los diccionarios por modelo no se borran: así no hay carrera entre anotarse y limpiar.
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<Guid, Suscriptor>> _porModelo =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly RepositorioEstadisticas _repositorio;

    public SuscripcionesEnVivo(RepositorioEstadisticas repositorio)
    {
        _repositorio = repositorio;
    }

    // Atiende una conexión hasta que el cliente la cierra o se apaga el servicio.
    public async Task AtenderAsync(WebSocket socket, string modelo, CancellationToken apagado)
    {
        var suscriptor = new Suscriptor(socket);
        var id = Guid.NewGuid();
        ConcurrentDictionary<Guid, Suscriptor> suscriptores = _porModelo.GetOrAdd(modelo, _ => new());
        // Primero se anota y después manda el estado: un evento que entre en el medio igual le llega.
        suscriptores[id] = suscriptor;
        Console.WriteLine($"WebSocket: suscripción a '{modelo}' ({suscriptores.Count} en ese modelo).");

        // Al apagar no se cancela la lectura: en .NET cancelar un ReceiveAsync aborta el socket y el aviso de
        // cierre nunca sale. Se manda el cierre, el cliente lo contesta y el ReceiveAsync de abajo termina solo.
        await using CancellationTokenRegistration alApagar =
            apagado.Register(() => _ = CerrarAlApagarAsync(suscriptor));
        try
        {
            await EnviarEstadoAsync(suscriptor, modelo);

            // El cliente no manda nada; leer es la forma de enterarse de que cerró. CloseSent: ya le mandamos el
            // cierre al apagar y falta leer su respuesta.
            var buffer = new byte[256];
            WebSocketReceiveResult? resultado = null;
            while (resultado?.MessageType != WebSocketMessageType.Close &&
                   socket.State is WebSocketState.Open or WebSocketState.CloseSent)
                resultado = await socket.ReceiveAsync(buffer, CancellationToken.None);

            // Lo cerró el cliente: se contesta el cierre.
            if (socket.State == WebSocketState.CloseReceived)
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Chau", CancellationToken.None);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
        {
            // El cliente se fue sin el handshake de cierre (proceso matado, red caída), se lo cortó por no leer, o
            // se lo abortó al apagar porque no contestó: no hay nada que contestar.
        }
        catch (Exception ex)
        {
            // El estado inicial no se pudo leer (MySQL caído): se le avisa por el cierre en vez de dejarlo colgado.
            Console.WriteLine($"WebSocket de '{modelo}': {ex.Message}");
            try
            {
                await socket.CloseAsync(WebSocketCloseStatus.InternalServerError, "Sin acceso a la base",
                    CancellationToken.None);
            }
            catch (Exception) { }
        }
        finally
        {
            suscriptores.TryRemove(id, out _);
            Console.WriteLine($"WebSocket: se fue una suscripción a '{modelo}'.");
        }
    }

    // Lo llama el consumidor después de guardar un evento. Cada suscriptor lee su estado de la base dentro
    // de su propio turno: así nunca recibe uno más viejo que el que ya le llegó.
    public async Task NotificarAsync(string modelo)
    {
        if (!_porModelo.TryGetValue(modelo, out ConcurrentDictionary<Guid, Suscriptor>? suscriptores)) return;

        foreach (Suscriptor suscriptor in suscriptores.Values)
        {
            try
            {
                await EnviarEstadoAsync(suscriptor, modelo);
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
            {
                // Se cerró mientras tanto, o no leyó a tiempo y se abortó: AtenderAsync lo saca de la lista.
            }
            catch (Exception ex)
            {
                // MySQL caído: se sigue con los demás. El evento ya está guardado y con ack; el próximo lo pone al día.
                Console.WriteLine($"WebSocket: no se pudo avisar el cambio de '{modelo}': {ex.Message}");
            }
        }
    }

    private async Task EnviarEstadoAsync(Suscriptor suscriptor, string modelo)
    {
        // Un WebSocket admite un solo SendAsync a la vez; el turno también ordena las lecturas de la base.
        using var limite = new CancellationTokenSource(LimiteEnvio);
        await suscriptor.Turno.WaitAsync(limite.Token);
        try
        {
            if (suscriptor.Socket.State != WebSocketState.Open) return;
            EstadisticasModelo estado = await _repositorio.ObtenerModeloAsync(modelo);
            byte[] json = JsonSerializer.SerializeToUtf8Bytes(estado, ContratoJson.Opciones);
            // Cancelar el envío aborta ese socket: su ReceiveAsync falla y AtenderAsync lo limpia.
            await suscriptor.Socket.SendAsync(json, WebSocketMessageType.Text, endOfMessage: true, limite.Token);
        }
        finally
        {
            suscriptor.Turno.Release();
        }
    }

    // Manda el cierre en su turno (no puede cruzarse con un SendAsync) y, si el cliente no contesta en
    // GraciaCierre, lo corta.
    private static async Task CerrarAlApagarAsync(Suscriptor suscriptor)
    {
        WebSocket socket = suscriptor.Socket;
        try
        {
            using var limite = new CancellationTokenSource(LimiteEnvio);
            await suscriptor.Turno.WaitAsync(limite.Token);
            try
            {
                if (socket.State == WebSocketState.Open)
                    await socket.CloseOutputAsync(WebSocketCloseStatus.EndpointUnavailable, "El servicio se apaga",
                        limite.Token);
            }
            finally
            {
                suscriptor.Turno.Release();
            }
            await Task.Delay(GraciaCierre);
        }
        catch (Exception) { }
        if (socket.State != WebSocketState.Closed) socket.Abort();
    }

    // El SemaphoreSlim no se libera con Dispose: sin AvailableWaitHandle no tiene recursos del sistema, y
    // liberarlo mientras una notificación lo tiene tomado haría fallar su Release.
    private sealed class Suscriptor
    {
        public WebSocket Socket { get; }
        public SemaphoreSlim Turno { get; } = new(1, 1);

        public Suscriptor(WebSocket socket)
        {
            Socket = socket;
        }
    }
}
