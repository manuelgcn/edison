using Edison.Contratos;
using Edison.Protocol;
using Edison.Web;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using static Edison.Contratos.Edison;

// Cliente web de pagos (decisiones §7.1): backend del navegador. Sirve la página de wwwroot y expone /api/* y
// /ws/catalogo en el mismo origen; adentro habla gRPC con el servidor, REST con pagos y consume RabbitMQ. El
// puerto sale de ASPNETCORE_HTTP_PORTS, la variable estándar de ASP.NET (§7.7).
string servidorGrpcUrl = Configuracion.Texto(ClavesConfig.ServidorGrpcUrl);
string pagosUrl = Configuracion.Texto(ClavesConfig.PagosUrl);
var rabbit = new ConfiguracionRabbit(
    Configuracion.Texto(ClavesConfig.RabbitmqHost),
    Configuracion.Texto(ClavesConfig.RabbitmqUsuario),
    Configuracion.Texto(ClavesConfig.RabbitmqPassword));
// CWP1: la clave va en el .env, como las contraseñas (§7.7).
var tokens = new Tokens(Configuracion.Texto(ClavesConfig.JwtClave), Configuracion.Entero(ClavesConfig.JwtMinutos));

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
// Un canal y un HttpClient para todo el proceso: reusan las conexiones en vez de abrir una por pedido.
builder.Services.AddSingleton(new EdisonClient(GrpcChannel.ForAddress(servidorGrpcUrl)));
// 30 s y no los 100 por defecto: procesar un pago tarda SEGUNDOS_PROCESAMIENTO_PAGO, y un pagos colgado no tiene
// que dejar al navegador esperando casi dos minutos.
builder.Services.AddSingleton(new HttpClient { BaseAddress = new Uri(pagosUrl), Timeout = TimeSpan.FromSeconds(30) });
builder.Services.AddSingleton(rabbit);
builder.Services.AddControllers();
// Un JSON mal formado es 400 con {error}, como en pagos; sin esto sale el ProblemDetails de ASP.NET (§7.5).
builder.Services.Configure<ApiBehaviorOptions>(opciones =>
    opciones.InvalidModelStateResponseFactory = _ =>
        new BadRequestObjectResult(new ErrorApi("El cuerpo del pedido no es válido")));

// CWP1. Valida el Bearer de cada pedido a un [Authorize]; no hay sesiones (stateless).
builder.Services.AddSingleton(tokens);
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(opciones =>
{
    // sub queda como sub, sin traducirlo al ClaimTypes.NameIdentifier de WS-Federation.
    opciones.MapInboundClaims = false;
    opciones.TokenValidationParameters = tokens.Validacion();
    // Todos los errores llevan {error} (§7.5): sin esto, el 401 llega vacío.
    opciones.Events = new JwtBearerEvents
    {
        OnChallenge = async contexto =>
        {
            contexto.HandleResponse();
            contexto.Response.StatusCode = StatusCodes.Status401Unauthorized;
            contexto.Response.Headers.WWWAuthenticate = "Bearer";
            string mensaje = contexto.AuthenticateFailure is null
                ? "Falta el token: iniciá sesión"
                : "El token no es válido o venció: iniciá sesión de nuevo";
            await contexto.Response.WriteAsJsonAsync(new ErrorApi(mensaje), ContratoJson.Opciones);
        },
    };
});
builder.Services.AddAuthorization();
// CWP3. El host arranca el consumidor con la app y le cancela el token al apagarse (Ctrl+C o docker stop).
builder.Services.AddSingleton<CatalogoEnVivo>();
builder.Services.AddHostedService<ConsumidorCatalogo>();

WebApplication app = builder.Build();

// Todos los errores llevan cuerpo (§7.5): si falla una llamada al servidor o a pagos, 500 con { "error" } en
// vez de una respuesta vacía. El detalle va al log, no al navegador.
app.UseExceptionHandler(manejo => manejo.Run(async contexto =>
{
    Exception? error = contexto.Features.Get<IExceptionHandlerFeature>()?.Error;
    Console.WriteLine($"Error en {contexto.Request.Method} {contexto.Request.Path}: {error?.Message}");
    contexto.Response.StatusCode = StatusCodes.Status500InternalServerError;
    await contexto.Response.WriteAsJsonAsync(new ErrorApi("Error interno del cliente web"), ContratoJson.Opciones);
}));

// Un 404 o 405 del routing (GET /api/login, /api/x) no pasa por un controller y llegaría vacío: también lleva
// {error} (§7.5), como en pagos. Solo actúa si la respuesta no tiene cuerpo.
app.UseStatusCodePages(async contexto =>
{
    HttpRequest pedido = contexto.HttpContext.Request;
    await contexto.HttpContext.Response.WriteAsJsonAsync(
        new ErrorApi($"No existe {pedido.Method} {pedido.Path}"), ContratoJson.Opciones);
});

// index.html en "/" y el resto de wwwroot tal cual: la página y la API comparten origen, así que no hace
// falta CORS.
app.UseDefaultFiles();
app.UseStaticFiles();
// Ping cada 15 s y, si no contesta el pong en otros 15, se lo corta: una pestaña que desapareció sin cerrar
// (red caída, notebook suspendida) se detecta y deja de recibir cambios. El navegador contesta los pings solo.
app.UseWebSockets(new WebSocketOptions
{
    KeepAliveInterval = TimeSpan.FromSeconds(15), KeepAliveTimeout = TimeSpan.FromSeconds(15),
});
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();

// CWP3. Público, como GET /api/catalogo (§7.2). Un pedido HTTP común (sin Upgrade) no es un WebSocket: 400 con
// cuerpo.
app.Map("/ws/catalogo", async (HttpContext contexto, CatalogoEnVivo enVivo, IHostApplicationLifetime vida) =>
{
    if (!contexto.WebSockets.IsWebSocketRequest)
    {
        contexto.Response.StatusCode = StatusCodes.Status400BadRequest;
        await contexto.Response.WriteAsJsonAsync(new ErrorApi("Esta ruta es un WebSocket"), ContratoJson.Opciones);
        return;
    }
    using System.Net.WebSockets.WebSocket socket = await contexto.WebSockets.AcceptWebSocketAsync();
    await enVivo.AtenderAsync(socket, vida.ApplicationStopping);
});

await app.RunAsync();
