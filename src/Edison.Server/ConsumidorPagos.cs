using System.Text.Json;
using Edison.Contratos;
using Edison.Domain;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Edison.Server;

// SP3 (decisiones §7.4). Consume pagos.acreditados con ack manual: registra la venta, publica
// venta.registrada y, cuando el broker la confirmó, recién ahí hace el ack del pago. Si el servidor cae
// antes, el broker vuelve a entregar el pago y RegistrarVentaAsync devuelve la misma venta, sin registrar otra.
public class ConsumidorPagos
{
    private static readonly TimeSpan Reintento = TimeSpan.FromSeconds(5);

    private readonly ConnectionFactory _fabrica;
    private readonly RepositorioModelos _modelos;
    private readonly PublicadorEventos _eventos;

    public ConsumidorPagos(string host, string usuario, string password, RepositorioModelos modelos,
        PublicadorEventos eventos)
    {
        // Con recuperación automática: si se corta, la librería reconecta y vuelve a consumir. Solo la
        // primera conexión se reintenta a mano.
        _fabrica = new ConnectionFactory
        {
            HostName = host, UserName = usuario, Password = password, AutomaticRecoveryEnabled = true,
        };
        _modelos = modelos;
        _eventos = eventos;
    }

    // Hasta que se cancele el token. Lo que quede sin ack al cerrar vuelve a la cola y sale al arrancar.
    public async Task EjecutarAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await using IConnection conexion = await _fabrica.CreateConnectionAsync(token);
                await using IChannel canal = await conexion.CreateChannelAsync(cancellationToken: token);
                // Pagos también la declara antes de publicar: la que llegue primero la crea (§7.4).
                await canal.QueueDeclareAsync(Colas.PagosAcreditados, durable: true, exclusive: false,
                    autoDelete: false, cancellationToken: token);
                // De a uno: el ack va después de MySQL, y así no se acumulan entregas sin confirmar.
                await canal.BasicQosAsync(0, 1, false, token);
                var consumidor = new AsyncEventingBasicConsumer(canal);
                consumidor.ReceivedAsync += (_, entrega) => ProcesarAsync(canal, entrega, token);
                await canal.BasicConsumeAsync(Colas.PagosAcreditados, autoAck: false, consumidor, token);
                Console.WriteLine($"RabbitMQ: consumiendo {Colas.PagosAcreditados}.");
                await Task.Delay(Timeout.Infinite, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                Console.WriteLine($"RabbitMQ ({Colas.PagosAcreditados}): {ex.Message} " +
                                  $"(se reintenta en {Reintento.TotalSeconds} s)");
                try { await Task.Delay(Reintento, token); } catch (OperationCanceledException) { }
            }
        }
    }

    private async Task ProcesarAsync(IChannel canal, BasicDeliverEventArgs entrega, CancellationToken token)
    {
        PagoAcreditado? pago = null;
        try
        {
            pago = JsonSerializer.Deserialize<PagoAcreditado>(entrega.Body.Span, ContratoJson.Opciones);
        }
        catch (JsonException ex)
        {
            Console.WriteLine($"Pago acreditado ilegible: {ex.Message}");
        }
        if (pago is null)
        {
            // Sin requeue: si no, el mismo mensaje vuelve una y otra vez (poison message, §7.4).
            await canal.BasicRejectAsync(entrega.DeliveryTag, requeue: false);
            return;
        }

        Venta? venta;
        try
        {
            venta = await _modelos.RegistrarVentaAsync(pago.ReservaId, pago.PagoId);
        }
        catch (Exception ex)
        {
            // MySQL caído: vuelve a la cola, después de esperar para no girar en vacío. Al cerrar no se
            // contesta: el canal se cierra y el broker lo entrega de nuevo al arrancar.
            Console.WriteLine($"No se pudo registrar la venta del pago {pago.PagoId}: {ex.Message} " +
                              $"(se reintenta en {Reintento.TotalSeconds} s)");
            try { await Task.Delay(Reintento, token); } catch (OperationCanceledException) { return; }
            await canal.BasicNackAsync(entrega.DeliveryTag, multiple: false, requeue: true);
            return;
        }

        if (venta is null)
        {
            // La reserva no tiene ese pago asociado o no estaba confirmada: reintentar no lo arregla.
            Console.WriteLine($"Pago {pago.PagoId} acreditado para la reserva {pago.ReservaId}, que no lo tiene " +
                              "asociado: no se registra la venta.");
            await canal.BasicRejectAsync(entrega.DeliveryTag, requeue: false);
            return;
        }

        var evento = new VentaRegistrada(Guid.NewGuid(), venta.Id, venta.ReservaId, venta.PagoId, venta.Comprador,
            venta.Modelo, venta.Descripcion, venta.FechaEntrega, venta.Monto, venta.Fecha, pago.WebhookUrl);
        // El ack, recién cuando el broker confirmó venta.registrada: si el servidor cae antes, el pago vuelve a
        // la cola y la venta se publica de nuevo. Al cerrar no se espera y queda sin ack.
        try
        {
            await _eventos.PublicarConfirmadoAsync(RoutingKeys.VentaRegistrada, evento.EventoId, evento)
                .WaitAsync(token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        Console.WriteLine($"Venta {venta.Id} de la reserva {venta.ReservaId} (pago {venta.PagoId}): " +
                          "venta.registrada publicada.");
        await canal.BasicAckAsync(entrega.DeliveryTag, multiple: false);
    }
}
