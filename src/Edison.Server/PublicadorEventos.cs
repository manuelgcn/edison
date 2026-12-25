using System.Text.Json;
using System.Threading.Channels;
using Edison.Contratos;
using RabbitMQ.Client;

namespace Edison.Server;

// SP2 (decisiones §7.4). Publica en el exchange topic durable, con mensajes persistentes y publisher
// confirms. Quien llama solo encola, después del commit: una sola tarea publica en orden, y si el broker
// no está reintenta el mismo mensaje sin trabar al cliente TCP ni a la tarea de la reserva.
public class PublicadorEventos
{
    private static readonly TimeSpan Reintento = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan GraciaCierre = TimeSpan.FromSeconds(3);

    private readonly ConnectionFactory _fabrica;
    private readonly Channel<(string RoutingKey, Guid EventoId, byte[] Cuerpo, TaskCompletionSource? Confirmado)> _cola =
        Channel.CreateUnbounded<(string, Guid, byte[], TaskCompletionSource?)>();
    // Lo cancela DetenerAsync: corta la conexión, la publicación en curso y la espera de un reintento.
    private readonly CancellationTokenSource _cierre = new();
    private readonly Task _tarea;
    private IConnection? _conexion;
    private IChannel? _canal;

    public PublicadorEventos(string host, string usuario, string password)
    {
        // Sin recuperación automática: ante cualquier falla se cierra todo y se reconecta acá, que además
        // vuelve a declarar las colas.
        _fabrica = new ConnectionFactory
        {
            HostName = host, UserName = usuario, Password = password, AutomaticRecoveryEnabled = false,
        };
        _tarea = TrabajarAsync();
    }

    public void Publicar<T>(string routingKey, Guid eventoId, T evento) =>
        _cola.Writer.TryWrite((routingKey, eventoId, JsonSerializer.SerializeToUtf8Bytes(evento, ContratoJson.Opciones),
            null));

    // Como Publicar, pero termina cuando el broker confirmó el mensaje: para quien recién después hace el ack
    // de lo que lo originó (SP3). Va por la misma cola, así que mantiene el orden. Si se cierra sin
    // publicarlo, termina cancelada.
    public Task PublicarConfirmadoAsync<T>(string routingKey, Guid eventoId, T evento)
    {
        var confirmado = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_cola.Writer.TryWrite((routingKey, eventoId,
                JsonSerializer.SerializeToUtf8Bytes(evento, ContratoJson.Opciones), confirmado)))
            confirmado.SetCanceled();
        return confirmado.Task;
    }

    // Cuando ya nadie publica: le da GraciaCierre para publicar lo que quedó encolado, y lo que no salió en
    // ese tiempo se descarta. Así un broker que no contesta no traba el cierre (docker stop espera 10 s).
    public async Task DetenerAsync()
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
        // Conecta sin esperar al primer evento, así las colas de los consumidores existen desde el arranque.
        bool conectado = false;
        while (!conectado && !_cierre.IsCancellationRequested)
            conectado = await IntentarAsync(null);

        while (await _cola.Reader.WaitToReadAsync())
        {
            _cola.Reader.TryPeek(out var evento);
            if (await IntentarAsync(evento))
            {
                _cola.Reader.TryRead(out _);
                evento.Confirmado?.TrySetResult();
            }
            else if (_cierre.IsCancellationRequested)
            {
                // shortcut: la cola vive en memoria, así que cerrar con el broker caído pierde estos eventos;
                // el outbox transaccional (§7.4) es la mejora. Las ventas no: su pago queda sin ack y vuelve.
                Console.WriteLine($"RabbitMQ: se cierra sin publicar {_cola.Reader.Count} eventos.");
                while (_cola.Reader.TryRead(out var descartado))
                    descartado.Confirmado?.TrySetCanceled();
                return;
            }
        }
    }

    // Conecta si hace falta y publica el evento, si hay. false si falló, después de esperar el reintento.
    private async Task<bool> IntentarAsync(
        (string RoutingKey, Guid EventoId, byte[] Cuerpo, TaskCompletionSource? Confirmado)? evento)
    {
        try
        {
            _canal ??= await ConectarAsync();
            if (evento is var (routingKey, eventoId, cuerpo, _))
            {
                var propiedades = new BasicProperties
                {
                    Persistent = true, MessageId = eventoId.ToString(), ContentType = "application/json",
                };
                // Con confirms, el await vuelve cuando el broker lo guardó; mandatory hace que también falle
                // si no lo enrutó a ninguna cola, y al reconectar se vuelven a declarar.
                await _canal.BasicPublishAsync(Exchanges.Eventos, routingKey, mandatory: true, propiedades, cuerpo,
                    _cierre.Token);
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

    // Las colas durables de todos los consumidores (§7.4): un mensaje a un exchange sin colas se descarta.
    private async Task<IChannel> ConectarAsync()
    {
        CancellationToken token = _cierre.Token;
        _conexion = await _fabrica.CreateConnectionAsync(token);
        IChannel canal = await _conexion.CreateChannelAsync(new CreateChannelOptions(
            publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true), token);
        await canal.ExchangeDeclareAsync(Exchanges.Eventos, ExchangeType.Topic, durable: true,
            cancellationToken: token);
        foreach ((string cola, string[] routingKeys) in Colas.Bindings)
        {
            await canal.QueueDeclareAsync(cola, durable: true, exclusive: false, autoDelete: false,
                cancellationToken: token);
            foreach (string routingKey in routingKeys)
                await canal.QueueBindAsync(cola, Exchanges.Eventos, routingKey, cancellationToken: token);
        }
        Console.WriteLine("RabbitMQ: conectado.");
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
