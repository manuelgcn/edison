using Edison.Admin;
using Edison.Protocol;

// Cliente administrativo (decisiones §7.1): consola contra el servidor de estadísticas. CA1 por WebSocket,
// CA2 por REST.
Console.InputEncoding = Console.OutputEncoding = System.Text.Encoding.UTF8;

// "http://estadisticas:5003" en el compose, "http://localhost:5003" con dotnet run.
var baseUrl = new Uri(Configuracion.Texto(ClavesConfig.EstadisticasUrl));
using var http = new HttpClient { BaseAddress = baseUrl, Timeout = TimeSpan.FromSeconds(10) };
var estadisticas = new ClienteEstadisticas(http, baseUrl);

Console.WriteLine($"[Admin] Estadísticas en {baseUrl}.");
await Menu.MostrarAsync("EDISON · ADMINISTRACIÓN", "Salir",
    ("Estadísticas de un modelo en vivo (CA1)", estadisticas.EnVivoAsync),
    ("Estadísticas generales (CA2)", estadisticas.GeneralesAsync));
Console.WriteLine("[Admin] Chau.");
