using Edison.Contratos;
using Edison.Domain;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Edison.Estadisticas;
using Edison.Protocol;

// Servidor de estadísticas comerciales (decisiones §7.1): consume eventos de RabbitMQ, los guarda en su
// propia base (edison_estadisticas, §7.6) y los expone por REST (SEC1, SEC2) y por WebSocket (CA1). El
// puerto sale de ASPNETCORE_HTTP_PORTS, la variable estándar de ASP.NET (§7.7).
var rabbit = new ConfiguracionRabbit(
    Configuracion.Texto(ClavesConfig.RabbitmqHost),
    Configuracion.Texto(ClavesConfig.RabbitmqUsuario),
    Configuracion.Texto(ClavesConfig.RabbitmqPassword));

var baseDatos = new BaseDatos(Configuracion.Texto(ClavesConfig.DbConexion));
await baseDatos.EsperarAsync();

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.Services.AddControllers();
builder.Services.AddSingleton(rabbit);
builder.Services.AddSingleton(new RepositorioEstadisticas(baseDatos));
builder.Services.AddSingleton<SuscripcionesEnVivo>();
// El host lo arranca con la app y le cancela el token al apagarse (Ctrl+C o el SIGTERM de docker stop).
builder.Services.AddHostedService<ConsumidorEventos>();

// El único dato obligatorio de la API es el nombre de SEC1 (los filtros de SEC2 son texto opcional): si llega
// vacío (/estadisticas/modelos/%20), 400 con {error} y no el ValidationProblemDetails del framework (§7.5).
builder.Services.Configure<ApiBehaviorOptions>(opciones =>
    opciones.InvalidModelStateResponseFactory = _ =>
        new BadRequestObjectResult(new ErrorApi("Falta el nombre del modelo")));

WebApplication app = builder.Build();

// Todos los errores llevan cuerpo (§7.5): si el repositorio falla (MySQL caído durante un GET), 500 con
// { "error" } en vez de una respuesta vacía. El detalle va al log, no al cliente.
app.UseExceptionHandler(manejo => manejo.Run(async contexto =>
{
    Exception? error = contexto.Features.Get<IExceptionHandlerFeature>()?.Error;
    Console.WriteLine($"Error en {contexto.Request.Method} {contexto.Request.Path}: {error?.Message}");
    contexto.Response.StatusCode = StatusCodes.Status500InternalServerError;
    await contexto.Response.WriteAsJsonAsync(new ErrorApi("Error interno del servidor de estadísticas"),
        ContratoJson.Opciones);
}));

// Un 404 o 405 del routing no pasa por el controller (por ejemplo POST /estadisticas, o
// /estadisticas/modelos sin nombre), así que llegaría vacío: también lleva {error} (§7.5). Solo actúa si la
// respuesta no tiene cuerpo: no pisa los 400 del controller ni los de la ruta del WebSocket.
app.UseStatusCodePages(async contexto =>
{
    HttpRequest pedido = contexto.HttpContext.Request;
    await contexto.HttpContext.Response.WriteAsJsonAsync(
        new ErrorApi($"No existe {pedido.Method} {pedido.Path}"), ContratoJson.Opciones);
});

// Ping cada 15 s y, si no contesta el pong en otros 15, se lo corta: un cliente que desapareció sin cerrar
// (proceso matado, red caída) se detecta y su ReceiveAsync termina con error. Sin KeepAliveTimeout solo se
// mandarían pongs sin esperar respuesta, y recién lo notaría la retransmisión TCP, minutos después.
app.UseWebSockets(new WebSocketOptions
{
    KeepAliveInterval = TimeSpan.FromSeconds(15), KeepAliveTimeout = TimeSpan.FromSeconds(15),
});
app.MapControllers();

// CA1. Un pedido HTTP común (sin Upgrade) a esta ruta no es un WebSocket: 400 con cuerpo.
app.Map("/ws/estadisticas/modelos/{nombre}", async (HttpContext contexto, string nombre,
    SuscripcionesEnVivo enVivo, IHostApplicationLifetime vida) =>
{
    if (!contexto.WebSockets.IsWebSocketRequest)
    {
        contexto.Response.StatusCode = StatusCodes.Status400BadRequest;
        await contexto.Response.WriteAsJsonAsync(new ErrorApi("Esta ruta es un WebSocket"), ContratoJson.Opciones);
        return;
    }
    // Como el REST: un nombre vacío (/ws/estadisticas/modelos/%20) se rechaza antes de aceptar el socket.
    if (string.IsNullOrWhiteSpace(nombre))
    {
        contexto.Response.StatusCode = StatusCodes.Status400BadRequest;
        await contexto.Response.WriteAsJsonAsync(new ErrorApi("Falta el nombre del modelo"), ContratoJson.Opciones);
        return;
    }
    using System.Net.WebSockets.WebSocket socket = await contexto.WebSockets.AcceptWebSocketAsync();
    // El nombre, de la ruta cruda y no del parámetro: ver EstadisticasController.NombreDeModelo.
    await enVivo.AtenderAsync(socket, EstadisticasController.NombreDeModelo(contexto), vida.ApplicationStopping);
});

await app.RunAsync();
