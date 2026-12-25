using System.Text;
using Edison.Protocol;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Edison.Web;

// CWP1 (decisiones §7.5): un JWT firmado con HS256 y JWT_CLAVE, con el usuario en sub y una expiración de
// JWT_MINUTOS. El servidor no guarda sesiones (stateless): cada pedido trae el token, y alcanza con validar la
// firma y la expiración. El logout es que la página lo descarte; la expiración corta acota lo que sirve uno
// robado.
public class Tokens
{
    // HS256 pide una clave de al menos 256 bits: con una más corta la librería falla al firmar.
    private const int BytesMinimosClave = 32;

    private readonly TimeSpan _duracion;

    public SymmetricSecurityKey Clave { get; }

    public Tokens(string clave, int minutos)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(clave);
        if (bytes.Length < BytesMinimosClave)
            throw new InvalidOperationException(
                $"La variable de entorno '{ClavesConfig.JwtClave}' tiene que tener al menos {BytesMinimosClave} bytes");
        if (minutos <= 0)
            throw new InvalidOperationException(
                $"La variable de entorno '{ClavesConfig.JwtMinutos}' tiene que ser mayor que 0");
        Clave = new SymmetricSecurityKey(bytes);
        _duracion = TimeSpan.FromMinutes(minutos);
    }

    public string Emitir(string usuario) => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
    {
        Claims = new Dictionary<string, object> { [JwtRegisteredClaimNames.Sub] = usuario },
        Expires = DateTime.UtcNow.Add(_duracion),
        SigningCredentials = new SigningCredentials(Clave, SecurityAlgorithms.HmacSha256),
    });

    // Lo emite y lo valida este mismo backend: no hay emisor ni audiencia de terceros que comprobar. Solo HS256,
    // para que un token con otro alg (o "none") no pase; y sin los 5 minutos de tolerancia por defecto, así dura
    // JWT_MINUTOS.
    public TokenValidationParameters Validacion() => new()
    {
        IssuerSigningKey = Clave,
        ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
        ValidateIssuer = false,
        ValidateAudience = false,
        ClockSkew = TimeSpan.Zero,
        NameClaimType = JwtRegisteredClaimNames.Sub,
    };
}
