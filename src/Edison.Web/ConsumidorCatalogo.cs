using System.Text.Json;
using Edison.Contratos;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Edison.Web;

// CWP3 (decisiones §7.4): consume la cola durable web.catalogo, bindeada a modelo.*, y reenvía cada cambio a
// los navegadores de /ws/catalogo. El servidor publica después de cada commit que toca un modelo (alta,
// modificación, imagen, baja, reserva confirmada o cancelada) con el estado de ese momento, así que el último
// evento de un nombre es su estado final.
public class ConsumidorCatalogo : BackgroundService
{
    private static readonly TimeSpan Reintento = TimeSpan.FromSeconds(5);

    private readonly ConnectionFactory _fabrica;
    private readonly CatalogoEnVivo _enVivo;

    public ConsumidorCatalogo(ConfiguracionRabbit rabbit, CatalogoEnVivo enVivo)
    {
        // Con recuperación automática, como los otros consumidores: si se corta, la librería reconecta y vuelve
        // a consumir. Solo la primera conexión se reintenta a mano.
        _fabrica = new ConnectionFactory
        {
            HostName = rabbit.Host, UserName = rabbit.Usuario, Password = rabbit.Password,
            AutomaticRecoveryEnabled = true,
        };
        _enVivo = enVivo;
    }

    // Sin el broker la web arranca igual (login, catálogo y pagos no lo necesitan) y se reintenta cada 5 s.
    protected override async Task ExecuteAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await using IConnection conexion = await _fabrica.CreateConnectionAsync(token);
                await using IChannel canal = await conexion.CreateChannelAsync(cancellationToken: token);
                // El servidor también declara exchange, cola y bindings al arrancar (§7.4); el que llegue
                // primero los crea, con los mismos parámetros.
                await canal.ExchangeDeclareAsync(Exchanges.Eventos, ExchangeType.Topic, durable: true,
                    cancellationToken: token);
                await canal.QueueDeclareAsync(Colas.WebCatalogo, durable: true, exclusive: false,
                    autoDelete: false, cancellationToken: token);
                foreach (string routingKey in Colas.Bindings[Colas.WebCatalogo])
                    await canal.QueueBindAsync(Colas.WebCatalogo, Exchanges.Eventos, routingKey,
                        cancellationToken: token);
                // De a uno y en orden: si dos cambios del mismo modelo se reordenaran, la página se quedaría
                // con el viejo.
                await canal.BasicQosAsync(0, 1, false, token);
                var consumidor = new AsyncEventingBasicConsumer(canal);
                consumidor.ReceivedAsync += (_, entrega) => ProcesarAsync(canal, entrega);
                await canal.BasicConsumeAsync(Colas.WebCatalogo, autoAck: false, consumidor, token);
                Console.WriteLine($"RabbitMQ: consumiendo {Colas.WebCatalogo}.");
                await Task.Delay(Timeout.Infinite, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                Console.WriteLine($"RabbitMQ ({Colas.WebCatalogo}): {ex.Message} " +
                                  $"(se reintenta en {Reintento.TotalSeconds} s)");
                try { await Task.Delay(Reintento, token); } catch (OperationCanceledException) { }
            }
        }
    }

    private async Task ProcesarAsync(IChannel canal, BasicDeliverEventArgs entrega)
    {
        CambioCatalogoWeb? cambio;
        try
        {
            cambio = Interpretar(entrega.RoutingKey, entrega.Body.Span);
        }
        catch (JsonException ex)
        {
            Console.WriteLine($"Evento {entrega.RoutingKey} ilegible: {ex.Message}");
            cambio = null;
        }
        if (cambio is null)
        {
            // Sin requeue: si no, el mismo mensaje vuelve una y otra vez (poison message, §7.4).
            await canal.BasicRejectAsync(entrega.DeliveryTag, requeue: false);
            return;
        }

        // Ack después de mandarlo: si la web se cae a mitad, el broker lo vuelve a entregar, y repetir un
        // estado no cambia la fila. Cada envío tiene un límite de 5 s, así que una pestaña que no lee no traba
        // la cola.
        await _enVivo.EnviarATodosAsync(JsonSerializer.SerializeToUtf8Bytes(cambio, ContratoJson.Opciones));
        await canal.BasicAckAsync(entrega.DeliveryTag, multiple: false);
    }

    // Se lee el evento con el contrato (§7.4) y se manda a la página un DTO propio, nunca los bytes tal cual.
    // null si la routing key no es de esta cola (no debería pasar con el binding modelo.*).
    private static CambioCatalogoWeb? Interpretar(string routingKey, ReadOnlySpan<byte> cuerpo)
    {
        switch (routingKey)
        {
            case RoutingKeys.ModeloModificado:
            {
                ModeloModificado evento = Leer<ModeloModificado>(cuerpo);
                return new CambioCatalogoWeb(routingKey, evento.Modelo, evento.Modelo, evento.Precio,
                    evento.Disponibles);
            }
            case RoutingKeys.ModeloEliminado:
            {
                ModeloEliminado evento = Leer<ModeloEliminado>(cuerpo);
                return new CambioCatalogoWeb(routingKey, evento.Modelo, evento.Modelo, null, null);
            }
            default:
                Console.WriteLine($"Routing key inesperada en {Colas.WebCatalogo}: {routingKey}");
                return null;
        }
    }

    // ContratoJson.Opciones da JsonException si falta un campo obligatorio; "null" como cuerpo también.
    private static T Leer<T>(ReadOnlySpan<byte> cuerpo) =>
        JsonSerializer.Deserialize<T>(cuerpo, ContratoJson.Opciones)
        ?? throw new JsonException("El cuerpo es null");
}
