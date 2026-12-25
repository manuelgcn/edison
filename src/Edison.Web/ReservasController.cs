using Edison.Contratos;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using static Edison.Contratos.Edison;
using EstadoGrpc = Grpc.Core.StatusCode;

namespace Edison.Web;

// CWP4 (decisiones §7.5): las reservas confirmadas del usuario del token, las que se pueden pagar. Las arma el
// servidor principal con ReservasConfirmadas por gRPC.
[ApiController]
[Authorize]
[Route("api/reservas")]
public class ReservasController : ControllerBase
{
    private static readonly TimeSpan PlazoGrpc = TimeSpan.FromSeconds(5);

    private readonly EdisonClient _servidor;

    public ReservasController(EdisonClient servidor) => _servidor = servidor;

    // 200 con { reservaId, modelo, precio, tienePago }; el precio es el congelado al reservar (SP1). 503 sin el
    // servidor principal; el resto de los errores, 500 por el manejador global.
    [HttpGet]
    public async Task<ActionResult<List<ReservaWeb>>> Listar()
    {
        try
        {
            ReservasConfirmadasRespuesta respuesta = await _servidor.ReservasConfirmadasAsync(
                new ReservasConfirmadasPedido { Usuario = User.Identity!.Name! },
                deadline: DateTime.UtcNow.Add(PlazoGrpc));
            return respuesta.Reservas
                .Select(r => new ReservaWeb(r.ReservaId, r.Modelo, r.Precio, r.TienePago))
                .ToList();
        }
        catch (RpcException ex) when (ex.StatusCode is EstadoGrpc.Unavailable or EstadoGrpc.DeadlineExceeded
                                          or EstadoGrpc.Cancelled)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new ErrorApi("El servidor principal no está disponible"));
        }
    }
}
