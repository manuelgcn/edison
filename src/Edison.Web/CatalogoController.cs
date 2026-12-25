using Edison.Contratos;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using static Edison.Contratos.Edison;
using EstadoGrpc = Grpc.Core.StatusCode;

namespace Edison.Web;

// CWP2 (decisiones §7.3 y §7.5): el catálogo de la página. Es público y lo arma el servidor principal;
// la web solo traduce su RPC a JSON, como pagos traduce su REST.
[ApiController]
[Route("api/catalogo")]
public class CatalogoController : ControllerBase
{
    private static readonly TimeSpan PlazoGrpc = TimeSpan.FromSeconds(5);

    private readonly EdisonClient _servidor;

    public CatalogoController(EdisonClient servidor) => _servidor = servidor;

    // Devuelve id (el nombre del modelo), nombre, precio en centavos y disponibles. Sin el servidor
    // principal no hay catálogo: 503 con {error}, como en pagos. El resto de los errores sube al
    // manejador global, que los loguea y responde 500.
    [HttpGet]
    [AllowAnonymous]
    public async Task<ActionResult<List<ModeloCatalogoWeb>>> Listar()
    {
        try
        {
            CatalogoRespuesta respuesta = await _servidor.CatalogoAsync(new CatalogoPedido(),
                deadline: DateTime.UtcNow.Add(PlazoGrpc));
            return respuesta.Modelos
                .Select(modelo => new ModeloCatalogoWeb(modelo.Id, modelo.Nombre, modelo.Precio,
                    modelo.Disponibles))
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
