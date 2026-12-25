namespace Edison.Admin;

// El mismo loop que Menu.cs del cliente del Ob2: opciones numeradas hasta elegir 0. Acá los errores son de
// HTTP o de WebSocket: se avisa y se vuelve al menú en vez de cerrar la consola.
public static class Menu
{
    public static async Task MostrarAsync(string titulo, string opcionCero, params (string Texto, Func<Task> Accion)[] opciones)
    {
        int opcion = -1;
        while (opcion != 0)
        {
            Console.WriteLine();
            Console.WriteLine($"--- {titulo} ---");
            for (int i = 0; i < opciones.Length; i++)
                Console.WriteLine($"{i + 1}) {opciones[i].Texto}");
            Console.WriteLine($"0) {opcionCero}");
            Console.Write("> ");

            // null es fin de la entrada (Ctrl+Z, o sin tty en Docker): se sale como con 0.
            string? linea = Console.ReadLine();
            if (linea is null)
            {
                opcion = 0;
            }
            else if (!int.TryParse(linea, out opcion) || opcion < 0 || opcion > opciones.Length)
            {
                Console.WriteLine("Opción inválida.");
                opcion = -1;
            }
            else if (opcion > 0)
            {
                try
                {
                    await opciones[opcion - 1].Accion();
                }
                // JsonException y NotSupportedException: ESTADISTICAS_URL apunta a otro servicio, que contesta
                // algo que no es el JSON de estadísticas.
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException
                                               or System.Net.WebSockets.WebSocketException
                                               or System.Text.Json.JsonException or NotSupportedException)
                {
                    Console.WriteLine($"No se pudo hablar con el servidor de estadísticas: {ex.Message}");
                }
            }
        }
    }
}
