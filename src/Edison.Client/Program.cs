using System.Net;
using System.Net.Sockets;
using Edison.Client;
using Edison.Protocol;

// Sin esto la consola lee con la página de códigos del sistema (p. ej. 932), que no tiene "ñ", y la
// contraseña "contraseña" llega distinta al servidor.
Console.InputEncoding = Console.OutputEncoding = System.Text.Encoding.UTF8;

string host = Configuracion.Texto(ClavesConfig.ServidorHost);
int puerto = Configuracion.Entero(ClavesConfig.ServidorPuerto);

// Relativa al binario, como la carpeta de imágenes del servidor.
string carpetaDescargas = Path.Combine(AppContext.BaseDirectory, Configuracion.Texto(ClavesConfig.CarpetaDescargas));

using var finVigia = new CancellationTokenSource();
Task vigia = Task.CompletedTask;
try
{
    // Con un nombre ("servidor" en el compose, "localhost") IPAddress.Parse lanza; se resuelve acá.
    // Solo IPv4: Cliente enlaza el socket a IPAddress.Any, y en Windows localhost da ::1 primero.
    IPAddress direccion = (await Dns.GetHostAddressesAsync(host))
        .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
        ?? throw new SocketException((int)SocketError.HostNotFound);
    string ip = direccion.ToString();

    using var cliente = await Cliente.ConectarAsync(ip, puerto, CancellationToken.None);
    Console.WriteLine($"[Cliente] Conectado a {ip}:{puerto}.");

    // Vigía: el menú espera en ReadLine sin tocar el socket, así que sin esta tarea un cierre del
    // servidor (SR4) recién se notaría en la próxima operación. ReadLine no se puede interrumpir,
    // por eso termina el proceso con Environment.Exit. Si nos vamos nosotros, el finally cancela el
    // token y espera la tarea: nada queda corriendo de fondo.
    vigia = Task.Run(async () =>
    {
        try
        {
            // ServidorCerro da false desde Cerrar o Dispose, así que nuestra salida no es una caída.
            while (!cliente.ServidorCerro())
                await Task.Delay(500, finVigia.Token);
        }
        catch (OperationCanceledException) { return; }

        Console.WriteLine();
        Console.WriteLine("[Cliente] Se perdió la conexión con el servidor.");
        Console.WriteLine("[Cliente] Conexión cerrada.");
        Environment.Exit(0);
    });

    // Un menú por grupo, cada uno en su archivo: cada dueño completa sus opciones sin tocar las
    // de otro.
    await Menu.MostrarAsync("EDISON", "Salir",
        ("Autenticación", new MenuAuth(cliente).MostrarAsync),
        ("Modelos", new MenuModelos(cliente, carpetaDescargas).MostrarAsync),
        ("Reservas", new MenuReservas(cliente).MostrarAsync),
        ("Historial", new MenuHistorial(cliente).MostrarAsync));

    await cliente.CerrarAsync();
}
catch (SocketException)
{
    // No se pudo conectar, o el servidor cerró la conexión mientras trabajábamos.
    Console.WriteLine("[Cliente] Se perdió la conexión con el servidor.");
}
catch (ExcepcionProtocolo ex)
{
    // Llegar acá significa que el stream quedó desfasado: no se puede seguir.
    Console.WriteLine($"[Cliente] Error de protocolo: {ex.Message}");
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
{
    // Disco o permisos al subir o descargar: el intercambio pudo quedar a medias y no se puede seguir.
    Console.WriteLine($"[Cliente] Error de archivo: {ex.Message}");
}
finally
{
    finVigia.Cancel();
    await vigia;
    Console.WriteLine("[Cliente] Conexión cerrada.");
}
