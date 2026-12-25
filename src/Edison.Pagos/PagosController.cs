using Edison.Contratos;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Edison.Pagos;

// SGP1 (decisiones §7.3 y §7.5): registrar un pago contra el servidor principal. Pagos no repite la
// regla de reservas: inserta el pago Pendiente para tener el id, llama a AsociarPago y, si el servidor
// confirma que no lo asoció, borra la fila. Si la respuesta es ambigua, intenta liberar la reserva
// antes de borrar.
[ApiController]
[Route("pagos")]
public class PagosController : ControllerBase
{
    private const int LargoMaximoUsuario = 255;
    private const int LargoMaximoWebhook = 2048;

    private readonly RepositorioPagos _pagos;
    private readonly ClienteServidorGrpc _servidor;
    private readonly IPublicadorPagosAcreditados _publicador;
    private readonly ProcesamientoPagos _procesamiento;
    private readonly ILogger<PagosController> _log;

    public PagosController(RepositorioPagos pagos, ClienteServidorGrpc servidor,
        IPublicadorPagosAcreditados publicador, ProcesamientoPagos procesamiento, ILogger<PagosController> log)
    {
        _pagos = pagos;
        _servidor = servidor;
        _publicador = publicador;
        _procesamiento = procesamiento;
        _log = log;
    }

    // Devuelve 201 con el pago Pendiente y el monto congelado por el servidor. Los errores llevan
    // cuerpo {error} (§7.5): 422 si el pedido no es válido, 404 si la reserva no existe o es de otro
    // usuario, 409 si no se puede pagar y 503 si el servidor principal no está disponible.
    [HttpPost]
    public async Task<ActionResult<Pago>> Registrar([FromBody] RegistrarPago pedido)
    {
        if (pedido.ReservaId <= 0)
            return UnprocessableEntity(new ErrorApi("reservaId debe ser mayor que 0"));

        string usuario = pedido.Usuario?.Trim() ?? "";
        if (usuario.Length == 0)
            return UnprocessableEntity(new ErrorApi("usuario es obligatorio"));
        if (usuario.Length > LargoMaximoUsuario)
            return UnprocessableEntity(new ErrorApi($"usuario no puede superar los {LargoMaximoUsuario} caracteres"));

        string? webhookUrl = string.IsNullOrWhiteSpace(pedido.WebhookUrl) ? null : pedido.WebhookUrl.Trim();
        if (webhookUrl is not null && !WebhookValido(webhookUrl))
            return UnprocessableEntity(new ErrorApi("webhookUrl debe ser una URL http o https válida"));

        Pago pago = await _pagos.AgregarAsync(pedido.ReservaId, usuario, webhookUrl);

        ResultadoAsociacionPago resultado;
        try
        {
            resultado = await _servidor.AsociarPagoAsync(pedido.ReservaId, usuario, pago.Id);
        }
        catch (Exception ex)
        {
            await CompensarPagoAsync(pedido.ReservaId, pago.Id);
            _log.LogError(ex, "Falló AsociarPago para la reserva {ReservaId} y el pago {PagoId}",
                pedido.ReservaId, pago.Id);
            return StatusCode(StatusCodes.Status500InternalServerError,
                new ErrorApi("Error interno del servidor de pagos"));
        }

        if (resultado.Estado != EstadoAsociacionPago.Ok)
        {
            switch (resultado.Estado)
            {
                // El servidor confirmó que no asoció la reserva: borrar el pago es seguro.
                case EstadoAsociacionPago.NoExiste:
                    await BorrarPagoAsync(pago.Id);
                    return NotFound(new ErrorApi(
                        resultado.Detalle ?? "La reserva no existe o no pertenece al usuario"));
                case EstadoAsociacionPago.NoAsociable:
                    await BorrarPagoAsync(pago.Id);
                    return Conflict(new ErrorApi(
                        resultado.Detalle ?? "La reserva no está confirmada o ya tiene un pago"));

                // No se sabe si el UPDATE de la reserva llegó a commitear: intentar liberarla antes
                // de borrar el pago.
                case EstadoAsociacionPago.NoDisponible:
                    await CompensarPagoAsync(pedido.ReservaId, pago.Id);
                    return StatusCode(StatusCodes.Status503ServiceUnavailable,
                        new ErrorApi("El servidor principal no está disponible"));
                default:
                    await CompensarPagoAsync(pedido.ReservaId, pago.Id);
                    return StatusCode(StatusCodes.Status500InternalServerError,
                        new ErrorApi("Error interno del servidor de pagos"));
            }
        }

        try
        {
            if (!await _pagos.FijarMontoAsync(pago.Id, resultado.Monto))
                throw new InvalidOperationException($"El pago {pago.Id} ya no existe");
        }
        catch (Exception ex)
        {
            await CompensarPagoAsync(pedido.ReservaId, pago.Id);
            _log.LogError(ex, "No se pudo fijar el monto del pago {PagoId}", pago.Id);
            return StatusCode(StatusCodes.Status500InternalServerError,
                new ErrorApi("No se pudo registrar el pago"));
        }

        return Created($"/pagos/{pago.Id}", pago with { Monto = resultado.Monto });
    }

    // SGP2 (decisiones §7.2 y §7.5): simula el procesamiento con una demora y un resultado aleatorio, o forzado
    // con ?resultado=acreditado|rechazado para que las pruebas se puedan repetir. 200 con el pago procesado;
    // 400 si resultado no es ninguno de los dos, 404 si el pago no existe y 409 si ya se procesó o el servidor
    // todavía no terminó de asociarlo (sin monto). Acreditado: notifica al servidor (SGP4). Rechazado: libera
    // la reserva, y 503 si no se pudo confirmar.
    [HttpPost("{id:int}/procesamiento")]
    public async Task<ActionResult<Pago>> Procesar(int id, [FromQuery] string? resultado)
    {
        // Comparación explícita y no Enum.TryParse, que aceptaría "1" o "Pendiente".
        EstadoPago estado;
        if (string.IsNullOrWhiteSpace(resultado))
            estado = Random.Shared.Next(2) == 0 ? EstadoPago.Acreditado : EstadoPago.Rechazado;
        else if (resultado.Trim().Equals("acreditado", StringComparison.OrdinalIgnoreCase))
            estado = EstadoPago.Acreditado;
        else if (resultado.Trim().Equals("rechazado", StringComparison.OrdinalIgnoreCase))
            estado = EstadoPago.Rechazado;
        else
            return BadRequest(new ErrorApi("resultado debe ser acreditado o rechazado"));

        Pago? pago = await _pagos.ObtenerAsync(id);
        if (pago is null)
            return NotFound(new ErrorApi($"No existe el pago {id}"));
        // Un rechazado cuya liberación no se pudo confirmar se termina repitiendo el pedido.
        if (pago.Estado == EstadoPago.Rechazado)
            return await LiberarReservaAsync(pago, reintento: true);
        if (pago.Estado != EstadoPago.Pendiente)
            return Conflict(new ErrorApi($"El pago {id} ya fue procesado"));
        if (pago.Monto is not long monto)
            return Conflict(new ErrorApi($"El pago {id} todavía no está asociado a su reserva"));

        // No hay medio de pago real (SGP2): la demora hace de procesador.
        await Task.Delay(_procesamiento.Demora);

        // fecha_procesado es DATETIME sin fracción: se trunca al segundo, así el 200 coincide con un GET.
        DateTime ahora = new(DateTime.Now.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond);
        // Un solo UPDATE condicionado: de dos procesamientos a la vez pasa uno, y el otro recibe 409.
        if (!await _pagos.ProcesarAsync(id, estado, ahora))
            return Conflict(new ErrorApi($"El pago {id} ya fue procesado"));
        pago = pago with { Estado = estado, FechaProcesado = ahora };

        if (estado == EstadoPago.Rechazado)
            return await LiberarReservaAsync(pago, reintento: false);

        // SGP4: después del UPDATE, para no avisar de un pago que no quedó acreditado. Solo encola: el pedido no
        // espera al broker.
        _publicador.Publicar(new PagoAcreditado(Guid.NewGuid(), pago.Id, pago.ReservaId, pago.Usuario, monto,
            ahora, pago.WebhookUrl));
        return pago;
    }

    // SGP3: el pago es un recurso con URL propia, así que se consulta con GET. 404 con cuerpo
    // {error} si no existe, como el resto de los errores (§7.5). La ruta lleva el int para que un
    // id no numérico no llegue al repositorio.
    [HttpGet("{id:int}")]
    public async Task<ActionResult<Pago>> Consultar(int id)
    {
        Pago? pago = await _pagos.ObtenerAsync(id);
        if (pago is null)
            return NotFound(new ErrorApi($"No existe el pago {id}"));
        return pago;
    }

    // SGP3: asociación navegable del teórico de REST (el path dice a qué reserva pertenece la
    // colección). Pagos no tiene la tabla reservas, así que la existencia se la pregunta al
    // servidor por gRPC. Si existe y no tiene pagos, la colección vacía; si el servidor no está, 503.
    [HttpGet("/reservas/{reservaId:int}/pagos")]
    public async Task<ActionResult<List<Pago>>> PorReserva(int reservaId)
    {
        switch (await _servidor.ComprobarReservaAsync(reservaId))
        {
            case ExistenciaReserva.NoExiste:
                return NotFound(new ErrorApi($"No existe la reserva {reservaId}"));
            case ExistenciaReserva.NoDisponible:
                return StatusCode(StatusCodes.Status503ServiceUnavailable,
                    new ErrorApi("El servidor principal no está disponible"));
            default:
                return await _pagos.ListarPorReservaAsync(reservaId);
        }
    }

    // CWP4 (SGP3): filtro por query string, opcional como los de estadísticas. Sin usuario, toda la
    // colección; con usuario, los pagos de ese usuario. Ordenados por id en el repositorio.
    [HttpGet]
    public async Task<ActionResult<List<Pago>>> Listar([FromQuery] string? usuario)
    {
        if (string.IsNullOrWhiteSpace(usuario))
            return await _pagos.ListarTodosAsync();
        usuario = usuario.Trim();
        if (usuario.Length > LargoMaximoUsuario)
            return BadRequest(new ErrorApi($"usuario no puede superar los {LargoMaximoUsuario} caracteres"));
        return await _pagos.ListarPorUsuarioAsync(usuario);
    }

    // Rechazado libera la reserva (§7.2): se puede volver a pagar o cancelar. Va después del UPDATE: si se
    // liberara antes y un procesamiento simultáneo lo acreditara, el servidor descartaría ese PagoAcreditado
    // porque la reserva ya no apunta al pago. LiberarPago solo libera si la reserva sigue apuntando a este pago,
    // así que repetirlo es seguro: si no se pudo confirmar, el pago queda Rechazado y repetir el procesamiento
    // reintenta. No se vuelve a Pendiente: un DeadlineExceeded puede haber liberado igual.
    private async Task<ActionResult<Pago>> LiberarReservaAsync(Pago pago, bool reintento)
    {
        switch (await _servidor.LiberarPagoAsync(pago.ReservaId, pago.Id))
        {
            case EstadoLiberacionPago.Ok:
                return pago;
            // La reserva ya no apuntaba a este pago: en un reintento, porque ya se había liberado.
            case EstadoLiberacionPago.NoAsociado when reintento:
                return Conflict(new ErrorApi($"El pago {pago.Id} ya fue procesado"));
            case EstadoLiberacionPago.NoAsociado:
                _log.LogWarning("La reserva {ReservaId} no apuntaba al pago rechazado {PagoId}", pago.ReservaId,
                    pago.Id);
                return pago;
            default:
                _log.LogError("El pago {PagoId} quedó rechazado, pero no se pudo confirmar la liberación de la " +
                              "reserva {ReservaId}", pago.Id, pago.ReservaId);
                return StatusCode(StatusCodes.Status503ServiceUnavailable, new ErrorApi(
                    $"El pago {pago.Id} quedó rechazado, pero no se pudo confirmar con el servidor principal la " +
                    $"liberación de la reserva {pago.ReservaId}. Repetí el procesamiento para reintentar"));
        }
    }

    private static bool WebhookValido(string url) =>
        url.Length <= LargoMaximoWebhook &&
        Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    // Si AsociarPago confirmó que no asoció la reserva, la fila no debe quedar. Si el borrado falla,
    // se loguea y se devuelve el error original; el pago queda Pendiente y sin monto, así que no se
    // procesa.
    private async Task BorrarPagoAsync(int pagoId)
    {
        try
        {
            await _pagos.EliminarAsync(pagoId);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "No se pudo borrar el pago {PagoId}", pagoId);
        }
    }

    // Libera la reserva antes de borrar el pago. Solo se borra si LiberarPago confirmó que la reserva
    // quedó libre (Ok) o que no apuntaba a este pago (NoAsociado). Si no se pudo confirmar, se
    // conserva el pago Pendiente y sin monto: no hay transacción distribuida entre las dos bases.
    private async Task CompensarPagoAsync(int reservaId, int pagoId)
    {
        EstadoLiberacionPago liberacion = await _servidor.LiberarPagoAsync(reservaId, pagoId);
        switch (liberacion)
        {
            case EstadoLiberacionPago.Ok:
            case EstadoLiberacionPago.NoAsociado:
                await BorrarPagoAsync(pagoId);
                break;
            default:
                _log.LogError(
                    "No se pudo confirmar la liberación de la reserva {ReservaId} del pago {PagoId} " +
                    "({Estado}); se conserva el pago",
                    reservaId, pagoId, liberacion);
                break;
        }
    }
}

// SGP2: la demora simulada del procesamiento, de SEGUNDOS_PROCESAMIENTO_PAGO (§7.7).
public record ProcesamientoPagos(TimeSpan Demora);
