using System.Text.Json;
using System.Threading.Channels;
using Edison.Contratos;
using RabbitMQ.Client;

namespace Edison.Pagos;

// SGP4 (decisiones §7.4). Publica PagoAcreditado en la cola durable pagos.acreditados, por el exchange
// default, con mensaje persistente y publisher confirms. Es el mismo esquema que el Send/NewTask de clase:
// conectar, declarar la cola y publicar; acá quien llama solo encola y una única tarea publica en orden,
// así un broker caído no traba el pedido HTTP ni se pierde el orden de los pagos.
public interface IPublicadorPagosAcreditados : IAsyncDisposable
{
    // Encola el evento después del UPDATE a Acreditado; la tarea de fondo lo publica.
    void Publicar(PagoAcreditado pago);
}

public sealed class PublicadorPagosRabbit : IPublicadorPagosAcreditados
{
    private static readonly TimeSpan Reintento = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan GraciaCierre = TimeSpan.FromSeconds(3);

    private readonly ConnectionFactory _fabrica;
    private readonly Channel<PagoAcreditado> _cola = Channel.CreateUnbounded<PagoAcreditado>();
    // Lo cancela DisposeAsync: corta la conexión, la publicación en curso y la espera de un reintento.
    private readonly CancellationTokenSource _cierre = new();
    private readonly Task _tarea;
    private IConnection? _conexion;
    private IChannel? _canal;

    public PublicadorPagosRabbit(string host, string usuario, string password)
    {
        // Sin recuperación automática: ante cualquier falla se cierra todo y se reconecta acá, que además
        // vuelve a declarar la cola.
        _fabrica = new ConnectionFactory
        {
            HostName = host, UserName = usuario, Password = password, AutomaticRecoveryEnabled = false,
        };
        // No conecta en el constructor: si RabbitMQ está caído la API igual arranca, y la tarea reintenta.
        _tarea = TrabajarAsync();
    }

    public void Publicar(PagoAcreditado pago) => _cola.Writer.TryWrite(pago);

    // Cuando ya nadie publica: le da GraciaCierre para publicar lo que quedó encolado, y lo que no salió en
    // ese tiempo se descarta. Así un broker que no contesta no traba el cierre (docker stop espera 10 s).
    public async ValueTask DisposeAsync()
    {
        _cola.Writer.TryComplete();
        // Count incluye el que se está publicando: recién sale de la cola cuando el broker lo confirmó.
        if (_cola.Reader.Count == 0) await _cierre.CancelAsync();
        else _cierre.CancelAfter(GraciaCierre);
        await _tarea;
        await CerrarAsync();
        _cierre.Dispose();
    }

    private async Task TrabajarAsync()
    {
        // Conecta sin esperar al primer pago, así la cola existe desde el arranque y el mensaje tiene dónde
        // esperar aunque el servidor principal nunca haya arrancado (SGP4).
        bool conectado = false;
        while (!conectado && !_cierre.IsCancellationRequested)
            conectado = await IntentarAsync(null);

        while (await _cola.Reader.WaitToReadAsync())
        {
            _cola.Reader.TryPeek(out PagoAcreditado? pago);
            if (await IntentarAsync(pago))
            {
                _cola.Reader.TryRead(out _);
            }
            else if (_cierre.IsCancellationRequested)
            {
                // La cola vive en memoria, así que cerrar con el broker caído pierde estos pagos; el outbox
                // transaccional (§7.4) es la mejora. El pago ya quedó Acreditado en la base de todos modos.
                Console.WriteLine($"RabbitMQ: se cierra sin publicar {_cola.Reader.Count} pagos.");
                while (_cola.Reader.TryRead(out _)) { }
                return;
            }
        }
    }

    // Conecta si hace falta y publica el pago, si hay. false si falló, después de esperar el reintento.
    private async Task<bool> IntentarAsync(PagoAcreditado? pago)
    {
        try
        {
            _canal ??= await ConectarAsync();
            if (pago is not null)
            {
                byte[] cuerpo = JsonSerializer.SerializeToUtf8Bytes(pago, ContratoJson.Opciones);
                var propiedades = new BasicProperties
                {
                    // delivery_mode=2: el mensaje sobrevive a un reinicio del broker (cola + mensaje durables).
                    Persistent = true,
                    MessageId = pago.EventoId.ToString(),
                    ContentType = "application/json",
                };

                // Con confirms, el await vuelve cuando el broker lo guardó; mandatory hace que también falle
                // si no lo enrutó a ninguna cola. Exchange vacío es el default: la routing key es la cola.
                await _canal.BasicPublishAsync(exchange: string.Empty, routingKey: Colas.PagosAcreditados,
                    mandatory: true, basicProperties: propiedades, body: cuerpo, cancellationToken: _cierre.Token);

                Console.WriteLine($"Pago {pago.PagoId} acreditado: PagoAcreditado publicado.");
            }
            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"RabbitMQ: {ex.Message} (se reintenta en {Reintento.TotalSeconds} s)");
            await CerrarAsync();
            try { await Task.Delay(Reintento, _cierre.Token); } catch (OperationCanceledException) { }
            return false;
        }
    }

    // La cola durable es la de SGP4: se declara también acá, así el mensaje tiene dónde esperar aunque el
    // servidor principal esté caído (SGP4).
    private async Task<IChannel> ConectarAsync()
    {
        CancellationToken token = _cierre.Token;
        _conexion = await _fabrica.CreateConnectionAsync(token);
        IChannel canal = await _conexion.CreateChannelAsync(new CreateChannelOptions(
            publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true), token);
        await canal.QueueDeclareAsync(Colas.PagosAcreditados, durable: true, exclusive: false,
            autoDelete: false, cancellationToken: token);
        Console.WriteLine($"RabbitMQ: publicando en {Colas.PagosAcreditados}.");
        return canal;
    }

    private async Task CerrarAsync()
    {
        try { if (_canal is not null) await _canal.DisposeAsync(); } catch (Exception) { }
        try { if (_conexion is not null) await _conexion.DisposeAsync(); } catch (Exception) { }
        _canal = null;
        _conexion = null;
    }
}

// NOTIFICAR_PAGOS_ACREDITADOS=false: el pago se acredita igual, pero no se publica ni se piden las
// variables de RabbitMQ. La venta de ese pago no se registra: al volver a prenderla no se re-notifican los
// acreditados anteriores (limitación, decisiones §7.2).
public sealed class PublicadorPagosDeshabilitado : IPublicadorPagosAcreditados
{
    public void Publicar(PagoAcreditado pago) =>
        Console.WriteLine($"Notificación de pagos deshabilitada: no se publica el pago {pago.PagoId}.");

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
