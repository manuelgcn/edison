using Edison.Protocol;

namespace Edison.Client;

// CR10 — Manuel. Es una sola consulta, así que no abre un submenú: muestra el historial directo.
public sealed class MenuHistorial
{
    private readonly Cliente _cliente;

    public MenuHistorial(Cliente cliente)
    {
        _cliente = cliente;
    }

    public async Task MostrarAsync()
    {
        List<LectorDatos> actividades = await _cliente.EnviarListadoAsync(Comandos.Historial, null, CancellationToken.None);
        if (actividades.Count == 0)
        {
            Console.WriteLine("Todavía no hay actividades registradas.");
            return;
        }

        foreach (LectorDatos datos in actividades)
        {
            DateTime momento = datos.LeerMarca();
            string tipo = datos.LeerString();
            string detalle = datos.LeerString();
            Console.WriteLine($"{momento:dd/MM/yyyy HH:mm:ss}  {Descripcion(tipo),-22} {detalle}");
        }
    }

    // Un tipo que este cliente no conoce se muestra tal cual llegó.
    private static string Descripcion(string tipo) => tipo switch
    {
        "LOGIN" => "Inicio de sesión",
        "MODELO_ALTA" => "Modelo creado",
        "MODELO_MODIFICACION" => "Modelo modificado",
        "MODELO_BAJA" => "Modelo eliminado",
        "RESERVA_CREADA" => "Reserva creada",
        "RESERVA_CANCELADA" => "Reserva cancelada",
        "COMPRA" => "Compra",
        _ => tipo
    };
}
