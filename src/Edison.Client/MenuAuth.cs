using Edison.Protocol;

namespace Edison.Client;

// CR1 — Juan Martín.
public sealed class MenuAuth
{
    private readonly Cliente _cliente;

    public MenuAuth(Cliente cliente)
    {
        _cliente = cliente;
    }

    public Task MostrarAsync() => Menu.MostrarAsync("Autenticación", "Volver",
        ("Registrarse", RegistroAsync),
        ("Iniciar sesión", LoginAsync),
        ("Cerrar sesión", LogoutAsync));

    private async Task RegistroAsync()
    {
        string usuario = Leer("Usuario").Trim();
        string password = Leer("Contraseña");

        await _cliente.EnviarAsync(Comandos.Registro,
            new EscritorDatos().EscribirString(usuario).EscribirString(password), CancellationToken.None);
        Console.WriteLine($"Usuario '{usuario}' registrado.");
    }

    private async Task LoginAsync()
    {
        if (_cliente.Usuario is not null)
        {
            Console.WriteLine($"Ya iniciaste sesión como {_cliente.Usuario}.");
            return;
        }

        string usuario = Leer("Usuario").Trim();
        string password = Leer("Contraseña");

        LectorDatos respuesta = await _cliente.EnviarAsync(Comandos.Login,
            new EscritorDatos().EscribirString(usuario).EscribirString(password), CancellationToken.None);

        // El servidor devuelve el nombre como quedó registrado, que puede diferir en mayúsculas.
        _cliente.Usuario = respuesta.LeerString();
        Console.WriteLine(respuesta.LeerString());
    }

    private async Task LogoutAsync()
    {
        await _cliente.EnviarAsync(Comandos.Logout, null, CancellationToken.None);
        _cliente.Usuario = null;
        Console.WriteLine("Sesión cerrada.");
    }

    // Sin Trim: la contraseña tiene que llegar tal cual la escribió el usuario.
    private static string Leer(string etiqueta)
    {
        Console.Write($"{etiqueta}: ");
        return Console.ReadLine() ?? "";
    }
}
