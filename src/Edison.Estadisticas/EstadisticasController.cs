using Edison.Contratos;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;

namespace Edison.Estadisticas;

// SEC1 y SEC2 (decisiones §7.5). El recurso va en el path y los filtros en el query string, todos opcionales
// (CA2). Sin autenticación: es un servicio interno que usan el cliente administrativo y Postman (§7.2).
[ApiController]
[Route("estadisticas")]
public class EstadisticasController : ControllerBase
{
    private readonly RepositorioEstadisticas _repositorio;

    public EstadisticasController(RepositorioEstadisticas repositorio)
    {
        _repositorio = repositorio;
    }

    // SEC1: reservas confirmadas vigentes, ventas acreditadas y total facturado del modelo.
    [HttpGet("modelos/{nombre}")]
    public async Task<ActionResult<EstadisticasModelo>> PorModelo(string nombre)
    {
        if (string.IsNullOrWhiteSpace(nombre))
            return BadRequest(new ErrorApi("Falta el nombre del modelo"));
        return await _repositorio.ObtenerModeloAsync(NombreDeModelo(HttpContext));
    }

    // El nombre se saca de la ruta tal como llegó y se decodifica entero. El parámetro que arma ASP.NET viene
    // decodificado menos %2F, y ahí un "/" (%2F) y un "%2F" literal (%252F) quedan iguales: uno de los dos
    // modelos daría ceros o las estadísticas del otro. Lo usa también el WebSocket de CA1.
    public static string NombreDeModelo(HttpContext contexto)
    {
        string ruta = contexto.Features.GetRequiredFeature<IHttpRequestFeature>().RawTarget;
        int consulta = ruta.IndexOf('?');
        if (consulta >= 0) ruta = ruta[..consulta];
        ruta = ruta.TrimEnd('/');
        return Uri.UnescapeDataString(ruta[(ruta.LastIndexOf('/') + 1)..]).Trim();
    }

    // SEC2 y CA2: total de ventas, facturación y ranking. desde y hasta son fechas (aaaa-mm-dd) de la venta,
    // inclusive; top es el largo del ranking.
    [HttpGet]
    public async Task<ActionResult<EstadisticasGenerales>> Generales([FromQuery] string? desde,
        [FromQuery] string? hasta, [FromQuery] string? top)
    {
        // Se leen como texto para contestar un error con cuerpo (§7.5) en vez del ProblemDetails genérico.
        if (!LeerFecha(desde, out DateOnly? fechaDesde))
            return BadRequest(new ErrorApi($"'desde' vale '{desde}' y se esperaba una fecha aaaa-mm-dd"));
        if (!LeerFecha(hasta, out DateOnly? fechaHasta))
            return BadRequest(new ErrorApi($"'hasta' vale '{hasta}' y se esperaba una fecha aaaa-mm-dd"));
        // El repositorio compara con < el día siguiente a hasta: el último día representable no tiene siguiente.
        if (fechaHasta == DateOnly.MaxValue)
            fechaHasta = null;
        if (fechaDesde > fechaHasta)
            return BadRequest(new ErrorApi("'desde' no puede ser posterior a 'hasta'"));

        int? largo = null;
        if (!string.IsNullOrWhiteSpace(top))
        {
            if (!int.TryParse(top, out int valor) || valor < 1)
                return BadRequest(new ErrorApi($"'top' vale '{top}' y se esperaba un entero mayor que 0"));
            largo = valor;
        }

        return await _repositorio.ObtenerGeneralesAsync(fechaDesde, fechaHasta, largo);
    }

    // Vacío o ausente es "sin filtro".
    private static bool LeerFecha(string? texto, out DateOnly? fecha)
    {
        fecha = null;
        if (string.IsNullOrWhiteSpace(texto)) return true;
        if (!DateOnly.TryParseExact(texto.Trim(), "yyyy-MM-dd", out DateOnly valor)) return false;
        fecha = valor;
        return true;
    }
}
