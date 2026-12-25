using Edison.Contratos;
using Grpc.Core;
using Grpc.Net.Client;
using static Edison.Contratos.Edison;

namespace Edison.Pagos;

// Cliente gRPC del servidor principal (decisiones §7.3), como el ejemplo de RPC de clase: un canal
// HTTP/2 y el stub generado a partir de edison.proto. El canal se crea una vez y se reutiliza; el
// controller traduce el resultado a HTTP.
public sealed class ClienteServidorGrpc : IDisposable
{
    private static readonly TimeSpan PlazoGrpc = TimeSpan.FromSeconds(5);

    private readonly GrpcChannel _canal;
    private readonly EdisonClient _cliente;

    public ClienteServidorGrpc(string url)
    {
        _canal = GrpcChannel.ForAddress(url);
        _cliente = new EdisonClient(_canal);
    }

    // SGP1. Ok devuelve el monto congelado; los errores esperados se traducen a un resultado para que
    // el controller no dependa de RpcException. El detalle es el mensaje del servidor.
    public async Task<ResultadoAsociacionPago> AsociarPagoAsync(int reservaId, string usuario, int pagoId)
    {
        try
        {
            AsociarPagoRespuesta respuesta = await _cliente.AsociarPagoAsync(new AsociarPagoPedido
            {
                ReservaId = reservaId,
                Usuario = usuario,
                PagoId = pagoId
            }, deadline: DateTime.UtcNow.Add(PlazoGrpc));
            return new ResultadoAsociacionPago(EstadoAsociacionPago.Ok, respuesta.Monto, null);
        }
        catch (RpcException ex)
        {
            return ex.StatusCode switch
            {
                StatusCode.NotFound => new(EstadoAsociacionPago.NoExiste, 0, ex.Status.Detail),
                StatusCode.FailedPrecondition => new(EstadoAsociacionPago.NoAsociable, 0, ex.Status.Detail),
                StatusCode.Unavailable or StatusCode.DeadlineExceeded or StatusCode.Cancelled =>
                    new(EstadoAsociacionPago.NoDisponible, 0, ex.Status.Detail),
                _ => new(EstadoAsociacionPago.Error, 0, ex.Status.Detail)
            };
        }
    }

    // Compensación si AsociarPago funcionó y después falla el UPDATE del monto, o si su respuesta fue
    // ambigua. NoAsociado significa que la reserva no quedó apuntando a este pago: borrar es seguro.
    // NoDisponible y Error no permiten saberlo, así que el controller conserva el pago.
    public async Task<EstadoLiberacionPago> LiberarPagoAsync(int reservaId, int pagoId)
    {
        try
        {
            await _cliente.LiberarPagoAsync(new LiberarPagoPedido { ReservaId = reservaId, PagoId = pagoId },
                deadline: DateTime.UtcNow.Add(PlazoGrpc));
            return EstadoLiberacionPago.Ok;
        }
        catch (RpcException ex)
        {
            return ex.StatusCode switch
            {
                StatusCode.FailedPrecondition => EstadoLiberacionPago.NoAsociado,
                StatusCode.Unavailable or StatusCode.DeadlineExceeded or StatusCode.Cancelled =>
                    EstadoLiberacionPago.NoDisponible,
                _ => EstadoLiberacionPago.Error
            };
        }
        catch (Exception)
        {
            return EstadoLiberacionPago.Error;
        }
    }

    // SGP3. Solo NoExiste significa que el servidor contestó NotFound; NoDisponible no permite afirmar
    // que la reserva no exista, así que el controller no devuelve 404. Es una lectura, no hay nada que
    // compensar: cualquier otro error (Unimplemented si la imagen del servidor es vieja, Unknown si se
    // cayó su base) sube al manejador de Program, que lo loguea y responde 500 con {error}.
    public async Task<ExistenciaReserva> ComprobarReservaAsync(int reservaId)
    {
        try
        {
            await _cliente.ExisteReservaAsync(new ExisteReservaPedido { ReservaId = reservaId },
                deadline: DateTime.UtcNow.Add(PlazoGrpc));
            return ExistenciaReserva.Existe;
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.NotFound)
        {
            return ExistenciaReserva.NoExiste;
        }
        catch (RpcException ex) when (ex.StatusCode is StatusCode.Unavailable or StatusCode.DeadlineExceeded
                                          or StatusCode.Cancelled)
        {
            return ExistenciaReserva.NoDisponible;
        }
    }

    public void Dispose() => _canal.Dispose();
}

public enum EstadoAsociacionPago
{
    Ok,
    NoExiste,
    NoAsociable,
    NoDisponible,
    Error
}

public enum EstadoLiberacionPago
{
    Ok,
    NoAsociado,
    NoDisponible,
    Error
}

public enum ExistenciaReserva
{
    Existe,
    NoExiste,
    NoDisponible
}

public record ResultadoAsociacionPago(EstadoAsociacionPago Estado, long Monto, string? Detalle);
