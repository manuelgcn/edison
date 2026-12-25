using Edison.Domain;
using Edison.Protocol;

namespace Edison.Server;

// Autenticación — Juan Martín
public partial class ManejadorCliente
{
    // CR1.
    private async Task<Trama?> RegistroAsync(LectorDatos datos)
    {
        string nombre = datos.LeerString().Trim();
        string password = datos.LeerString();

        if (nombre.Length == 0 || password.Length == 0)
            return Respuestas.Error(Comandos.Registro, CodigosError.DatosInvalidos,
                "El usuario y la contraseña no pueden ser vacíos");

        // Sin este chequeo MySQL rechaza el INSERT y el cliente recibe un ErrorInterno.
        if (nombre.Length > RepositorioUsuarios.LargoMaximo || password.Length > RepositorioUsuarios.LargoMaximo)
            return Respuestas.Error(Comandos.Registro, CodigosError.DatosInvalidos,
                $"El usuario y la contraseña no pueden pasar de {RepositorioUsuarios.LargoMaximo} caracteres");

        if (!await _servidor.Usuarios.AgregarAsync(new Usuario(nombre, password)))
            return Respuestas.Error(Comandos.Registro, CodigosError.UsuarioYaExiste,
                $"Ya existe el usuario '{nombre}'");

        return Respuestas.Ok(Comandos.Registro);
    }

    // CR1. Devuelve el nombre tal como se registró: el repositorio no distingue mayúsculas, así que
    // "ana" puede entrar como "Ana" y el cliente tiene que quedarse con el mismo que usa el servidor.
    private async Task<Trama?> LoginAsync(LectorDatos datos)
    {
        if (_usuario is not null)
            return Respuestas.Error(Comandos.Login, CodigosError.SesionYaIniciada,
                "Esta conexión ya tiene una sesión iniciada");

        string nombre = datos.LeerString().Trim();
        string password = datos.LeerString();

        string? registrado = await _servidor.Usuarios.ValidarAsync(nombre, password);
        if (registrado is null)
            return Respuestas.Error(Comandos.Login, CodigosError.CredencialesInvalidas,
                "Usuario o contraseña incorrectos");

        // La sesión recién después del INSERT: si MySQL falla, el cliente recibe ErrorInterno y la
        // conexión no puede quedar logueada.
        await _servidor.Actividades.RegistrarAsync(registrado, TipoActividad.Login, "");
        _usuario = registrado;
        return Respuestas.Ok(Comandos.Login, new EscritorDatos()
            .EscribirString(registrado)
            .EscribirString($"Bienvenido, {registrado}."));
    }

    // CR1. No cierra la conexión: queda lista para otro login. Sincrónico: no tiene nada que esperar.
    private Trama Logout()
    {
        _usuario = null;
        return Respuestas.Ok(Comandos.Logout);
    }
}
