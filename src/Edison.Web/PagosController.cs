using System.Text.Json;
using Edison.Contratos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Edison.Web;

// CWP4 (decisiones §7.2 y §7.5): pagar una reserva del usuario del token y ver sus pagos. La web no tiene reglas
// de pagos: traduce a la API REST del servidor de pagos, que ya valida (con AsociarPago en el servidor
// principal) que la reserva sea de ese usuario y se pueda pagar.
[ApiController]
[Authorize]
[Route("api/pagos")]
public class PagosController : ControllerBase
{
    private readonly HttpClient _pagos;

    public PagosController(HttpClient pagos) => _pagos = pagos;

    // El usuario sale del token, nunca del cuerpo (§7.5): con otro nombre en el cuerpo no se paga la reserva
    // de otro.
    private string Usuario => User.Identity!.Name!;

    // El botón Pagar registra y procesa en un solo pedido, con resultado al azar (§7.2). 200 con el pago ya
    // Acreditado o Rechazado. Los errores de pagos (404 reserva ajena o inexistente, 409 ya con pago, 422, 503)
    // llegan con su status y su {error}; si pagos no contesta, 503.
    // shortcut: si pagos se cae entre registrar y procesar, o el servidor no confirma la liberación de un
    // rechazado, el pago queda a medias y la página no ofrece reintentar; se termina con
    // POST /pagos/{id}/procesamiento (Postman). Agregar un "Procesar" en Mis pagos si hiciera falta.
    [HttpPost]
    public async Task<ActionResult<Pago>> Pagar([FromBody] PagarReservaWeb pedido)
    {
        try
        {
            using HttpResponseMessage registro = await _pagos.PostAsJsonAsync("pagos",
                new RegistrarPago(pedido.ReservaId, Usuario, pedido.WebhookUrl), ContratoJson.Opciones);
            if (!registro.IsSuccessStatusCode) return await ErrorDePagosAsync(registro);
            Pago pago = (await registro.Content.ReadFromJsonAsync<Pago>(ContratoJson.Opciones))!;

            using HttpResponseMessage proceso = await _pagos.PostAsync($"pagos/{pago.Id}/procesamiento", null);
            if (!proceso.IsSuccessStatusCode) return await ErrorDePagosAsync(proceso);
            return (await proceso.Content.ReadFromJsonAsync<Pago>(ContratoJson.Opciones))!;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return PagosNoDisponible();
        }
    }

    // CWP4: el estado de los pagos del usuario, del más viejo al más nuevo.
    [HttpGet]
    public async Task<ActionResult<List<Pago>>> Listar()
    {
        try
        {
            using HttpResponseMessage respuesta =
                await _pagos.GetAsync($"pagos?usuario={Uri.EscapeDataString(Usuario)}");
            if (!respuesta.IsSuccessStatusCode) return await ErrorDePagosAsync(respuesta);
            return (await respuesta.Content.ReadFromJsonAsync<List<Pago>>(ContratoJson.Opciones))!;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return PagosNoDisponible();
        }
    }

    // Pagos ya responde los errores con {error} (§7.5): se devuelven con el mismo status y el mismo texto.
    private static async Task<ObjectResult> ErrorDePagosAsync(HttpResponseMessage respuesta)
    {
        ErrorApi? error = null;
        try
        {
            error = await respuesta.Content.ReadFromJsonAsync<ErrorApi>(ContratoJson.Opciones);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException) { }
        return new ObjectResult(error ?? new ErrorApi($"El servidor de pagos respondió {(int)respuesta.StatusCode}"))
        {
            StatusCode = (int)respuesta.StatusCode,
        };
    }

    private ObjectResult PagosNoDisponible() =>
        StatusCode(StatusCodes.Status503ServiceUnavailable, new ErrorApi("El servidor de pagos no está disponible"));
}
