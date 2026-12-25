using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Edison.Contratos;

namespace Edison.Admin;

// Las dos opciones del cliente administrativo contra el servidor de estadísticas (decisiones §7.5).
public class ClienteEstadisticas
{
    private static readonly CultureInfo Uruguay = CultureInfo.GetCultureInfo("es-UY");

    private readonly HttpClient _http;
    private readonly Uri _baseUrl;

    public ClienteEstadisticas(HttpClient http, Uri baseUrl)
    {
        _http = http;
        _baseUrl = baseUrl;
    }

    // CA1. Abre el WebSocket del modelo y muestra cada estado que empuja el servidor, hasta que se aprieta Enter.
    public async Task EnVivoAsync()
    {
        Console.Write("Modelo: ");
        string? modelo = Console.ReadLine()?.Trim();
        if (string.IsNullOrEmpty(modelo))
        {
            Console.WriteLine("Hay que escribir el nombre del modelo.");
            return;
        }

        // ws:// o wss:// según la URL base; el nombre escapado, porque puede tener espacios y tildes.
        var url = new UriBuilder(_baseUrl)
        {
            Scheme = _baseUrl.Scheme == Uri.UriSchemeHttps ? "wss" : "ws",
            Path = $"/ws/estadisticas/modelos/{Uri.EscapeDataString(modelo)}",
        }.Uri;

        using var salir = new CancellationTokenSource();
        using var socket = new ClientWebSocket();
        // Con plazo, como el HttpClient de CA2: contra un host que no contesta, sin él la opción queda muda lo que
        // tarde el intento de conexión del sistema operativo.
        using (var limite = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
        {
            try { await socket.ConnectAsync(url, limite.Token); }
            catch (OperationCanceledException)
            {
                Console.WriteLine("El servidor de estadísticas no contestó en 10 s.");
                return;
            }
        }
        Console.WriteLine($"En vivo: {modelo}. Enter para volver al menú.");

        // ReadLine no se puede cancelar, así que espera en otra tarea; el Enter cancela el token de la lectura.
        Task<string?> enter = Task.Run(Console.ReadLine);
        Task recibir = RecibirAsync(socket, salir.Token);
        Task primera = await Task.WhenAny(enter, recibir);

        if (primera == enter)
        {
            // Cierre ordenado: CloseOutputAsync manda el aviso sin leer (ya hay un ReceiveAsync esperando, y no
            // puede haber dos). El servidor saca la suscripción y contesta el cierre, que le llega a ese
            // ReceiveAsync y termina RecibirAsync. Cancelar el token antes abortaría el socket sin avisar.
            try
            {
                if (socket.State == WebSocketState.Open)
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Vuelvo al menú",
                        CancellationToken.None);
            }
            catch (WebSocketException) { }
            // Si el servidor no contesta en 3 s, se corta igual.
            if (await Task.WhenAny(recibir, Task.Delay(TimeSpan.FromSeconds(3))) != recibir)
                await salir.CancelAsync();
            await AbsorberAsync(recibir);
        }
        else
        {
            // El servidor cerró (se apagó) o se cortó la red: el Enter igual hace falta para volver al menú.
            await AbsorberAsync(recibir);
            Console.WriteLine("El servidor cerró la conexión. Enter para volver al menú.");
            await enter;
        }
    }

    // CA2. Los tres filtros son opcionales: Enter los deja vacíos.
    public async Task GeneralesAsync()
    {
        string? desde = Preguntar("Desde (aaaa-mm-dd, Enter para no filtrar): ");
        string? hasta = Preguntar("Hasta (aaaa-mm-dd, Enter para no filtrar): ");
        string? top = Preguntar("Cuántos modelos en el ranking (Enter para todos): ");

        var filtros = new List<string>();
        if (desde is not null) filtros.Add($"desde={Uri.EscapeDataString(desde)}");
        if (hasta is not null) filtros.Add($"hasta={Uri.EscapeDataString(hasta)}");
        if (top is not null) filtros.Add($"top={Uri.EscapeDataString(top)}");
        string ruta = filtros.Count == 0 ? "estadisticas" : $"estadisticas?{string.Join('&', filtros)}";

        using HttpResponseMessage respuesta = await _http.GetAsync(ruta);
        if (respuesta.StatusCode == HttpStatusCode.BadRequest)
        {
            ErrorApi? error = await respuesta.Content.ReadFromJsonAsync<ErrorApi>(ContratoJson.Opciones);
            Console.WriteLine($"Filtro inválido: {error?.Error}");
            return;
        }
        respuesta.EnsureSuccessStatusCode();
        EstadisticasGenerales generales = await respuesta.Content.ReadFromJsonAsync<EstadisticasGenerales>(
            ContratoJson.Opciones) ?? throw new HttpRequestException("Respuesta vacía");

        Console.WriteLine();
        Console.WriteLine($"Período: {Periodo(generales.Desde, generales.Hasta)}");
        Console.WriteLine($"Ventas: {generales.TotalVentas}");
        Console.WriteLine($"Facturación: {Usd(generales.Facturacion)}");
        if (generales.Ranking.Count == 0)
        {
            Console.WriteLine("Sin ventas en el período.");
            return;
        }
        Console.WriteLine("Ranking de modelos más vendidos:");
        foreach (PosicionRanking posicion in generales.Ranking)
            Console.WriteLine($"  {posicion.Posicion}. {posicion.Modelo}: {posicion.Ventas} " +
                              $"{(posicion.Ventas == 1 ? "venta" : "ventas")}, {Usd(posicion.Facturado)}");
    }

    private static async Task RecibirAsync(ClientWebSocket socket, CancellationToken token)
    {
        var buffer = new byte[4096];
        // CloseSent: ya mandamos el cierre y falta leer la respuesta del servidor (puede llegar antes un estado).
        while (socket.State is WebSocketState.Open or WebSocketState.CloseSent && !token.IsCancellationRequested)
        {
            // Un mensaje puede llegar en varios pedazos: se junta hasta EndOfMessage.
            using var mensaje = new MemoryStream();
            WebSocketReceiveResult resultado;
            do
            {
                resultado = await socket.ReceiveAsync(buffer, token);
                mensaje.Write(buffer, 0, resultado.Count);
            } while (!resultado.EndOfMessage && resultado.MessageType != WebSocketMessageType.Close);

            if (resultado.MessageType == WebSocketMessageType.Close) return;
            Mostrar(mensaje.ToArray());
        }
    }

    private static void Mostrar(byte[] json)
    {
        EstadisticasModelo? estado;
        try
        {
            estado = JsonSerializer.Deserialize<EstadisticasModelo>(json, ContratoJson.Opciones);
        }
        catch (JsonException)
        {
            Console.WriteLine($"Mensaje inesperado: {Encoding.UTF8.GetString(json)}");
            return;
        }
        if (estado is null) return;
        Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {estado.Modelo}: {estado.ReservasConfirmadas} reservas " +
                          $"confirmadas · {estado.Ventas} ventas · {Usd(estado.TotalFacturado)} facturado");
    }

    // La tarea de recepción termina con error o cancelada según cómo se cortó; ya se avisó al usuario.
    private static async Task AbsorberAsync(Task tarea)
    {
        try { await tarea; }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException) { }
    }

    private static string? Preguntar(string texto)
    {
        Console.Write(texto);
        string? linea = Console.ReadLine()?.Trim();
        return string.IsNullOrEmpty(linea) ? null : linea;
    }

    private static string Periodo(DateOnly? desde, DateOnly? hasta) => (desde, hasta) switch
    {
        (null, null) => "todo",
        (DateOnly d, null) => $"desde el {d:dd/MM/yyyy}",
        (null, DateOnly h) => $"hasta el {h:dd/MM/yyyy}",
        (DateOnly d, DateOnly h) => $"del {d:dd/MM/yyyy} al {h:dd/MM/yyyy}",
    };

    private static string Usd(long centavos) => $"USD {(centavos / 100m).ToString("N2", Uruguay)}";
}
