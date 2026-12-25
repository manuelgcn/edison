using System.Text;
using System.Text.Json;
using Edison.Contratos;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Edison.Comprobantes;

// SC1 y SC2 (decisiones §7.4): work queue con competing consumers, como el ejemplo worker-queue de clase.
// Todas las instancias consumen la misma cola durable `comprobantes.ventas`; con prefetchCount 1 cada una
// toma un mensaje por vez y RabbitMQ le da el siguiente a la que se libera (fair dispatch). Escalar es solo
// levantar más instancias: no se coordinan entre ellas.
public class WorkerComprobantes : BackgroundService
{
    private static readonly TimeSpan Reintento = TimeSpan.FromSeconds(5);

    private readonly ConnectionFactory _fabrica;
    private readonly ConfiguracionComprobantes _config;
    private readonly NotificadorWebhook _webhook;
    // Para la demo de SC2: en Docker es el id del contenedor, distinto en cada réplica.
    private readonly string _instancia = Environment.MachineName;

    public WorkerComprobantes(ConfiguracionComprobantes config, NotificadorWebhook webhook)
    {
        _fabrica = new ConnectionFactory
        {
            HostName = config.RabbitHost, UserName = config.RabbitUsuario, Password = config.RabbitPassword,
            AutomaticRecoveryEnabled = true,
        };
        _config = config;
        _webhook = webhook;
    }

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        Directory.CreateDirectory(_config.Carpeta);
        while (!token.IsCancellationRequested)
        {
            try
            {
                await using IConnection conexion = await _fabrica.CreateConnectionAsync(token);
                await using IChannel canal = await conexion.CreateChannelAsync(cancellationToken: token);
                // El servidor también los declara al arrancar (§7.4); el que llegue primero los crea.
                await canal.ExchangeDeclareAsync(Exchanges.Eventos, ExchangeType.Topic, durable: true,
                    cancellationToken: token);
                await canal.QueueDeclareAsync(Colas.ComprobantesVentas, durable: true, exclusive: false,
                    autoDelete: false, cancellationToken: token);
                foreach (string routingKey in Colas.Bindings[Colas.ComprobantesVentas])
                    await canal.QueueBindAsync(Colas.ComprobantesVentas, Exchanges.Eventos, routingKey,
                        cancellationToken: token);
                // Fair dispatch: sin esto RabbitMQ reparte por turno sin mirar quién está ocupado, y una
                // instancia puede acumular varios comprobantes lentos mientras otra no hace nada.
                await canal.BasicQosAsync(0, 1, false, token);
                var consumidor = new AsyncEventingBasicConsumer(canal);
                consumidor.ReceivedAsync += (_, entrega) => ProcesarAsync(canal, entrega, token);
                await canal.BasicConsumeAsync(Colas.ComprobantesVentas, autoAck: false, consumidor, token);
                Console.WriteLine($"[{_instancia}] Consumiendo {Colas.ComprobantesVentas}.");
                await Task.Delay(Timeout.Infinite, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                Console.WriteLine($"[{_instancia}] RabbitMQ: {ex.Message} (se reintenta en {Reintento.TotalSeconds} s)");
                try { await Task.Delay(Reintento, token); } catch (OperationCanceledException) { }
            }
        }
        Console.WriteLine($"[{_instancia}] Cerrado.");
    }

    private async Task ProcesarAsync(IChannel canal, BasicDeliverEventArgs entrega, CancellationToken token)
    {
        VentaRegistrada? venta = null;
        try
        {
            venta = JsonSerializer.Deserialize<VentaRegistrada>(entrega.Body.Span, ContratoJson.Opciones);
        }
        catch (JsonException ex)
        {
            Console.WriteLine($"[{_instancia}] Venta ilegible: {ex.Message}");
        }
        if (venta is null)
        {
            // Sin requeue: si no, el mismo mensaje vuelve una y otra vez (poison message, §7.4).
            await canal.BasicRejectAsync(entrega.DeliveryTag, requeue: false);
            return;
        }

        string archivo = ComprobanteVenta.NombreArchivo(venta.VentaId);
        string texto;
        try
        {
            Console.WriteLine($"[{_instancia}] Venta {venta.VentaId}: generando comprobante...");
            // La generación "demora bastante" (SC2): se simula sin bloquear, con Task.Delay.
            await Task.Delay(TimeSpan.FromSeconds(_config.SegundosGeneracion), token);
            texto = ComprobanteVenta.Texto(venta, _instancia, DateTime.Now);
            await GuardarAsync(archivo, texto, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Se apaga a mitad: sin ack, el canal se cierra y RabbitMQ se lo da a otra instancia.
            Console.WriteLine($"[{_instancia}] Venta {venta.VentaId}: se apaga sin terminar, vuelve a la cola.");
            return;
        }
        catch (Exception ex)
        {
            // Disco lleno, archivo abierto por otro programa, permisos: cualquier falla al generarlo vuelve a la
            // cola. Si la excepción saliera del handler, RabbitMQ.Client la tragaría con el mensaje sin ack ni
            // nack, y con prefetch 1 esta instancia no recibiría nunca más otro.
            Console.WriteLine($"[{_instancia}] Venta {venta.VentaId}: no se pudo generar el comprobante " +
                              $"({ex.Message}); vuelve a la cola en {Reintento.TotalSeconds} s.");
            try { await Task.Delay(Reintento, token); } catch (OperationCanceledException) { return; }
            await canal.BasicNackAsync(entrega.DeliveryTag, multiple: false, requeue: true);
            return;
        }
        Console.WriteLine($"[{_instancia}] Venta {venta.VentaId}: {archivo} listo.");

        // SC3, después de guardarlo. Si el webhook no contesta igual se hace el ack: el comprobante ya existe.
        if (venta.WebhookUrl is not null)
        {
            if (!NotificadorWebhook.EsValida(venta.WebhookUrl))
                Console.WriteLine($"[{_instancia}] Venta {venta.VentaId}: webhook '{venta.WebhookUrl}' inválido, " +
                                  "no se notifica.");
            else
            {
                try
                {
                    bool ok = await _webhook.NotificarAsync(venta.WebhookUrl, venta, archivo, texto, _instancia,
                        token);
                    Console.WriteLine(ok
                        ? $"[{_instancia}] Venta {venta.VentaId}: webhook notificado."
                        : $"[{_instancia}] Venta {venta.VentaId}: el webhook no respondió, se sigue sin notificar.");
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    // Apagando con el comprobante ya escrito: sin ack, otra instancia lo regenera y notifica.
                    return;
                }
            }
        }

        await canal.BasicAckAsync(entrega.DeliveryTag, multiple: false);
    }

    // A un archivo temporal y después se renombra: quien mire la carpeta nunca ve un comprobante a medias, y
    // dos instancias con la misma venta (un reenvío) no mezclan sus escrituras.
    private async Task GuardarAsync(string archivo, string texto, CancellationToken token)
    {
        string destino = Path.Combine(_config.Carpeta, archivo);
        string temporal = Path.Combine(_config.Carpeta, $".{archivo}.{_instancia}.{Guid.NewGuid():N}.tmp");
        try
        {
            // UTF-8 sin BOM, como los comprobantes de reserva del servidor.
            await File.WriteAllTextAsync(temporal, texto, new UTF8Encoding(false), token);
            File.Move(temporal, destino, overwrite: true);
        }
        finally
        {
            // Si se cortó a mitad (apagado, disco lleno), el temporal no queda tirado en la carpeta. Después
            // del Move ya no existe, y File.Delete de algo que no existe no falla.
            File.Delete(temporal);
        }
    }
}

public record ConfiguracionComprobantes(string RabbitHost, string RabbitUsuario, string RabbitPassword,
    string Carpeta, int SegundosGeneracion);
