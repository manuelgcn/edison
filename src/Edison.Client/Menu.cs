using Edison.Protocol;

namespace Edison.Client;

// El loop de consola que comparten todos los menús: muestra las opciones numeradas, corre la
// elegida y vuelve a mostrarlas hasta que se elige 0.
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

            // null es fin de la entrada (Ctrl+Z): se sale como con 0 en vez de repetir el menú para siempre.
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
                catch (ExcepcionRespuestaError ex)
                {
                    // El servidor rechazó la operación pero la conexión sigue sana, así que se avisa y se
                    // vuelve al menú. Conexión caída o stream desfasado no se atrapan acá: suben a Program.
                    Console.WriteLine($"Error {ex.Codigo}: {ex.Message}");
                }
            }
        }
    }
}
