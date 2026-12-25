using System.Globalization;
using Edison.Protocol;

namespace Edison.Client;

// CR5, CR6 y CR9 — Juan Martín.
public sealed class MenuReservas
{
    private readonly Cliente _cliente;

    public MenuReservas(Cliente cliente)
    {
        _cliente = cliente;
    }

    public Task MostrarAsync() => Menu.MostrarAsync("Reservas", "Volver",
        ("Reservar un modelo", CrearReservaAsync),
        ("Mis reservas", ListarReservasAsync),
        ("Cancelar una reserva", CancelarReservaAsync));

    private async Task CrearReservaAsync()
    {
        Console.Write("Modelo: ");
        string modelo = Console.ReadLine()?.Trim() ?? "";

        LectorDatos datos = await _cliente.EnviarAsync(Comandos.CrearReserva, new EscritorDatos().EscribirString(modelo), CancellationToken.None);
        int id = datos.LeerInt();
        Console.WriteLine($"Reserva {id} creada ({datos.LeerString()}). En unos segundos se confirma o se rechaza.");
    }

    private async Task ListarReservasAsync()
    {
        List<LectorDatos> reservas = await _cliente.EnviarListadoAsync(Comandos.ListarReservas, null, CancellationToken.None);
        if (reservas.Count == 0)
        {
            Console.WriteLine("No tenés reservas.");
            return;
        }

        Console.WriteLine();
        Console.WriteLine($"{"N°",5}  {"Modelo",-25} {"Estado",-11} {"Creada",-19}  Última actualización");
        foreach (LectorDatos datos in reservas)
        {
            int id = datos.LeerInt();
            string modelo = datos.LeerString();
            string estado = datos.LeerString();
            DateTime creada = datos.LeerMarca();
            DateTime actualizada = datos.LeerMarca();
            Console.WriteLine($"{id,5}  {modelo,-25} {estado,-11} {creada:dd/MM/yyyy HH:mm:ss}  {actualizada:dd/MM/yyyy HH:mm:ss}");
        }
    }

    private async Task CancelarReservaAsync()
    {
        Console.Write("Número de reserva: ");
        if (!int.TryParse(Console.ReadLine()?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int id))
        {
            Console.WriteLine("Número inválido.");
            return;
        }

        await _cliente.EnviarAsync(Comandos.CancelarReserva, new EscritorDatos().EscribirInt(id), CancellationToken.None);
        Console.WriteLine($"Reserva {id} cancelada.");
    }
}
