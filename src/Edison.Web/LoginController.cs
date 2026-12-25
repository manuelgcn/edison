using Edison.Contratos;
using Grpc.Core;
using Microsoft.AspNetCore.Mvc;
using static Edison.Contratos.Edison;
using EstadoGrpc = Grpc.Core.StatusCode;

namespace Edison.Web;

// CWP1 (decisiones §7.5): los mismos usuarios que el Ob1 y el Ob2. Las credenciales las valida el servidor
// principal por gRPC; si están bien, la web emite el JWT. No hay /api/logout: no hay sesión en el servidor que
// borrar, y la página descarta el token.
[ApiController]
[Route("api/login")]
public class LoginController : ControllerBase
{
    private static readonly TimeSpan PlazoGrpc = TimeSpan.FromSeconds(5);

    private readonly EdisonClient _servidor;
    private readonly Tokens _tokens;

    public LoginController(EdisonClient servidor, Tokens tokens)
    {
        _servidor = servidor;
        _tokens = tokens;
    }

    // 200 con { token }; 422 si falta el usuario o la contraseña, 401 si no son correctos y 503 sin el servidor
    // principal. Todos los errores con {error}.
    [HttpPost]
    public async Task<ActionResult<TokenWeb>> Entrar([FromBody] LoginWeb pedido)
    {
        // Como el cliente de consola: el usuario se recorta y la contraseña viaja tal cual.
        string usuario = pedido.Usuario?.Trim() ?? "";
        if (usuario.Length == 0 || string.IsNullOrEmpty(pedido.Password))
            return UnprocessableEntity(new ErrorApi("usuario y password son obligatorios"));

        try
        {
            await _servidor.LoginAsync(new LoginPedido { Usuario = usuario, Password = pedido.Password },
                deadline: DateTime.UtcNow.Add(PlazoGrpc));
        }
        catch (RpcException ex) when (ex.StatusCode == EstadoGrpc.Unauthenticated)
        {
            return Unauthorized(new ErrorApi("Usuario o contraseña incorrectos"));
        }
        catch (RpcException ex) when (ex.StatusCode is EstadoGrpc.Unavailable or EstadoGrpc.DeadlineExceeded
                                          or EstadoGrpc.Cancelled)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new ErrorApi("El servidor principal no está disponible"));
        }
        return new TokenWeb(_tokens.Emitir(usuario));
    }
}
