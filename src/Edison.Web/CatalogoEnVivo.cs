using System.Collections.Concurrent;
using System.Net.WebSockets;

namespace Edison.Web;

// CWP3 (decisiones §7.5): los navegadores conectados a /ws/catalogo. ConsumidorCatalogo le pasa cada cambio de
// un modelo y se reenvía a todos. No guarda el catálogo: el estado inicial es GET /api/catalogo, que la página
// pide con el socket ya abierto.
public class CatalogoEnVivo
{
    // Un navegador que no lee (pestaña colgada) llena el buffer TCP y su SendAsync no vuelve nunca. Con este
    // límite se lo corta a él, en vez de trabar al consumidor de la cola.
    private static readonly TimeSpan LimiteEnvio = TimeSpan.FromSeconds(5);
    // Al apagar: lo que se espera a que el navegador conteste el cierre antes de cortarlo.
    private static readonly TimeSpan GraciaCierre = TimeSpan.FromSeconds(2);

    // Se anotan y se van desde la tarea de cada conexión mientras el consumidor recorre la lista: por eso es
    // concurrente, y no la List<WebSocket> del ejemplo de clase. Cada uno con su id para sacarlo solo a él.
    private readonly ConcurrentDictionary<Guid, Conectado> _conectados = new();

    // Atiende una conexión hasta que el navegador la cierra o se apaga el servicio.
    public async Task AtenderAsync(WebSocket socket, CancellationToken apagado)
    {
        var conectado = new Conectado(socket);
        var id = Guid.NewGuid();
        _conectados[id] = conectado;
        Console.WriteLine($"WebSocket: se abrió el catálogo en vivo ({_conectados.Count} conectados).");

        // Al apagar no se cancela la lectura: en .NET cancelar un ReceiveAsync aborta el socket y el aviso de
        // cierre nunca sale. Se manda el cierre, el navegador lo contesta y el ReceiveAsync de abajo termina solo.
        await using CancellationTokenRegistration alApagar =
            apagado.Register(() => _ = CerrarAlApagarAsync(conectado));
        try
        {
            // La página no manda nada: leer es la forma de enterarse de que cerró, así que no hace falta juntar
            // los pedazos hasta EndOfMessage. CloseSent: ya le mandamos el cierre al apagar y falta su respuesta.
            var buffer = new byte[256];
            WebSocketReceiveResult? resultado = null;
            while (resultado?.MessageType != WebSocketMessageType.Close &&
                   socket.State is WebSocketState.Open or WebSocketState.CloseSent)
                resultado = await socket.ReceiveAsync(buffer, CancellationToken.None);

            // Lo cerró el navegador (se fue de la página): se contesta el cierre.
            if (socket.State == WebSocketState.CloseReceived)
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Chau", CancellationToken.None);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
        {
            // Se fue sin el handshake de cierre (pestaña matada, red caída), se lo cortó por no leer, o se lo
            // abortó al apagar porque no contestó: no hay nada que contestar.
        }
        finally
        {
            _conectados.TryRemove(id, out _);
            Console.WriteLine($"WebSocket: se cerró un catálogo en vivo ({_conectados.Count} conectados).");
        }
    }

    // A todos a la vez: cada socket tiene su propio turno, así que uno lento no demora a los demás. Vuelve
    // cuando todos recibieron o fallaron, y nunca lanza.
    public Task EnviarATodosAsync(byte[] json) =>
        Task.WhenAll(_conectados.Values.Select(conectado => EnviarAsync(conectado, json)));

    private static async Task EnviarAsync(Conectado conectado, byte[] json)
    {
        try
        {
            // Un WebSocket admite un solo SendAsync a la vez, y un cambio puede llegar mientras sale el anterior.
            using var limite = new CancellationTokenSource(LimiteEnvio);
            await conectado.Turno.WaitAsync(limite.Token);
            try
            {
                if (conectado.Socket.State == WebSocketState.Open)
                    // Cancelar el envío aborta ese socket: su ReceiveAsync falla y AtenderAsync lo saca.
                    await conectado.Socket.SendAsync(json, WebSocketMessageType.Text, endOfMessage: true,
                        limite.Token);
            }
            finally
            {
                conectado.Turno.Release();
            }
        }
        catch (Exception)
        {
            // Se cerró mientras tanto, no leyó a tiempo o ya se descartó: AtenderAsync lo saca de la lista, y
            // a los demás les llega igual.
        }
    }

    // Manda el cierre en su turno (no puede cruzarse con un SendAsync) y, si el navegador no contesta en
    // GraciaCierre, lo corta. Sin esto, docker stop esperaría a que cada pestaña se vaya sola.
    private static async Task CerrarAlApagarAsync(Conectado conectado)
    {
        WebSocket socket = conectado.Socket;
        try
        {
            using var limite = new CancellationTokenSource(LimiteEnvio);
            await conectado.Turno.WaitAsync(limite.Token);
            try
            {
                if (socket.State == WebSocketState.Open)
                    await socket.CloseOutputAsync(WebSocketCloseStatus.EndpointUnavailable, "El servicio se apaga",
                        limite.Token);
            }
            finally
            {
                conectado.Turno.Release();
            }
            await Task.Delay(GraciaCierre);
        }
        catch (Exception) { }
        if (socket.State != WebSocketState.Closed) socket.Abort();
    }

    // El SemaphoreSlim no se libera con Dispose: sin AvailableWaitHandle no tiene recursos del sistema, y
    // liberarlo mientras un envío lo tiene tomado haría fallar su Release.
    private sealed class Conectado
    {
        public WebSocket Socket { get; }
        public SemaphoreSlim Turno { get; } = new(1, 1);

        public Conectado(WebSocket socket)
        {
            Socket = socket;
        }
    }
}
