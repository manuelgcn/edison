using System.Text.Json;
using Edison.Contratos;
using MySqlConnector;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Edison.Estadisticas;

// Consume la cola durable `estadisticas` (decisiones §7.4), bindeada solo a reserva.confirmada,
// reserva.cancelada y venta.registrada: recibe únicamente los eventos que le interesan (SP2). Ack manual
// después de guardar: si el servicio se cae a mitad, el evento vuelve a la cola en vez de perderse, y la
// PK de cada tabla hace que el reproceso no cuente dos veces.
public class ConsumidorEventos : BackgroundService
{
    private static readonly TimeSpan Reintento = TimeSpan.FromSeconds(5);
    // Explícito: el contenedor no trae el locale y mostraría 65,000.00.
    private static readonly System.Globalization.CultureInfo Uruguay =
        System.Globalization.CultureInfo.GetCultureInfo("es-UY");

    // Errores de MySQL por los datos del evento, no por la base: reintentarlos falla siempre igual. Si volvieran a
    // la cola, con un solo consumidor y prefetch 1 ese mensaje quedaría primero para siempre y no dejaría pasar
    // a ningún otro. 3819 es el CHECK que falla (un monto negativo), que MySqlErrorCode no tiene con nombre.
    private static readonly HashSet<int> ErroresDeDatos =
    [
        (int)MySqlErrorCode.DataTooLong, (int)MySqlErrorCode.ColumnCannotBeNull,
        (int)MySqlErrorCode.TruncatedWrongValue, (int)MySqlErrorCode.TruncatedWrongValueForField,
        (int)MySqlErrorCode.WarningDataOutOfRange, (int)MySqlErrorCode.DataOutOfRange, 3819,
    ];

    private readonly ConnectionFactory _fabrica;
    private readonly RepositorioEstadisticas _repositorio;
    private readonly SuscripcionesEnVivo _enVivo;

    public ConsumidorEventos(ConfiguracionRabbit rabbit, RepositorioEstadisticas repositorio,
        SuscripcionesEnVivo enVivo)
    {
        // Con recuperación automática, como el consumidor de pagos del servidor: si se corta, la librería
        // reconecta y vuelve a consumir. Solo la primera conexión se reintenta a mano.
        _fabrica = new ConnectionFactory
        {
            HostName = rabbit.Host, UserName = rabbit.Usuario, Password = rabbit.Password,
            AutomaticRecoveryEnabled = true,
        };
        _repositorio = repositorio;
        _enVivo = enVivo;
    }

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
                await canal.QueueDeclareAsync(Colas.Estadisticas, durable: true, exclusive: false,
                    autoDelete: false, cancellationToken: token);
                foreach (string routingKey in Colas.Bindings[Colas.Estadisticas])
                    await canal.QueueBindAsync(Colas.Estadisticas, Exchanges.Eventos, routingKey,
                        cancellationToken: token);
                // De a uno: los eventos de una reserva se procesan en el orden en que llegaron.
                await canal.BasicQosAsync(0, 1, false, token);
                var consumidor = new AsyncEventingBasicConsumer(canal);
                consumidor.ReceivedAsync += (_, entrega) => ProcesarAsync(canal, entrega, token);
                await canal.BasicConsumeAsync(Colas.Estadisticas, autoAck: false, consumidor, token);
                Console.WriteLine($"RabbitMQ: consumiendo {Colas.Estadisticas}.");
                await Task.Delay(Timeout.Infinite, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                Console.WriteLine($"RabbitMQ ({Colas.Estadisticas}): {ex.Message} " +
                                  $"(se reintenta en {Reintento.TotalSeconds} s)");
                try { await Task.Delay(Reintento, token); } catch (OperationCanceledException) { }
            }
        }
    }

    private async Task ProcesarAsync(IChannel canal, BasicDeliverEventArgs entrega, CancellationToken token)
    {
        Func<Task<string>>? guardar;
        try
        {
            guardar = Interpretar(entrega.RoutingKey, entrega.Body.Span);
        }
        catch (JsonException ex)
        {
            Console.WriteLine($"Evento {entrega.RoutingKey} ilegible: {ex.Message}");
            guardar = null;
        }
        if (guardar is null)
        {
            // Sin requeue: si no, el mismo mensaje vuelve una y otra vez (poison message, §7.4).
            await canal.BasicRejectAsync(entrega.DeliveryTag, requeue: false);
            return;
        }

        string modelo;
        try
        {
            modelo = await guardar();
        }
        catch (MySqlException ex) when (ErroresDeDatos.Contains(ex.Number))
        {
            // JSON válido pero con datos que la base no acepta (un modelo de más de 255 caracteres, un monto
            // negativo): se descarta como un JSON inválido, sin requeue.
            Console.WriteLine($"Evento {entrega.RoutingKey} con datos inválidos, se descarta: {ex.Message}");
            await canal.BasicRejectAsync(entrega.DeliveryTag, requeue: false);
            return;
        }
        catch (Exception ex)
        {
            // MySQL caído: vuelve a la cola, después de esperar para no girar en vacío. Al apagar no se
            // contesta: el canal se cierra y el broker lo entrega de nuevo al arrancar.
            Console.WriteLine($"No se pudo guardar el evento {entrega.RoutingKey}: {ex.Message} " +
                              $"(se reintenta en {Reintento.TotalSeconds} s)");
            try { await Task.Delay(Reintento, token); } catch (OperationCanceledException) { return; }
            await canal.BasicNackAsync(entrega.DeliveryTag, multiple: false, requeue: true);
            return;
        }

        await canal.BasicAckAsync(entrega.DeliveryTag, multiple: false);
        // Después del ack: avisar a los clientes en vivo no es parte de guardar el evento. Cada envío tiene un
        // límite de 5 s, así que un cliente que no lee no traba la cola (SuscripcionesEnVivo).
        await _enVivo.NotificarAsync(modelo);
    }

    // Qué hacer con cada routing key. Devuelve el modelo afectado, para avisarle a sus suscriptores. null si
    // la routing key no es de esta cola (no debería pasar con los bindings de §7.4).
    private Func<Task<string>>? Interpretar(string routingKey, ReadOnlySpan<byte> cuerpo)
    {
        switch (routingKey)
        {
            case RoutingKeys.ReservaConfirmada:
            {
                ReservaConfirmada evento = Leer<ReservaConfirmada>(cuerpo);
                return async () =>
                {
                    await _repositorio.RegistrarConfirmadaAsync(evento);
                    Console.WriteLine($"Reserva {evento.ReservaId} confirmada ({evento.Modelo}).");
                    return evento.Modelo;
                };
            }
            case RoutingKeys.ReservaCancelada:
            {
                ReservaCancelada evento = Leer<ReservaCancelada>(cuerpo);
                return async () =>
                {
                    await _repositorio.RegistrarCanceladaAsync(evento);
                    Console.WriteLine($"Reserva {evento.ReservaId} cancelada ({evento.Modelo}).");
                    return evento.Modelo;
                };
            }
            case RoutingKeys.VentaRegistrada:
            {
                VentaRegistrada evento = Leer<VentaRegistrada>(cuerpo);
                return async () =>
                {
                    await _repositorio.RegistrarVentaAsync(evento);
                    Console.WriteLine($"Venta {evento.VentaId} ({evento.Modelo}, USD " +
                                      $"{(evento.Monto / 100m).ToString("N2", Uruguay)}).");
                    return evento.Modelo;
                };
            }
            default:
                Console.WriteLine($"Routing key inesperada en {Colas.Estadisticas}: {routingKey}");
                return null;
        }
    }

    // ContratoJson.Opciones da JsonException si falta un campo obligatorio; "null" como cuerpo también.
    private static T Leer<T>(ReadOnlySpan<byte> cuerpo) =>
        JsonSerializer.Deserialize<T>(cuerpo, ContratoJson.Opciones)
        ?? throw new JsonException("El cuerpo es null");
}

// Los datos de conexión al broker, leídos una vez en Program.
public record ConfiguracionRabbit(string Host, string Usuario, string Password);
