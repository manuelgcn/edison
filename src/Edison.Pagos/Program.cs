using Edison.Contratos;
using Edison.Domain;
using Edison.Pagos;
using Edison.Protocol;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

// Servidor de gestión de pagos (§7.1): API REST sobre su propia base, edison_pagos (§7.6), y cliente
// gRPC del servidor principal (§7.3). El puerto sale de ASPNETCORE_HTTP_PORTS, la variable estándar de
// ASP.NET (§7.7).
string cadenaConexion = Configuracion.Texto(ClavesConfig.DbConexion);
string servidorGrpcUrl = Configuracion.Texto(ClavesConfig.ServidorGrpcUrl);
// Sin default: si falta, el proceso no arranca y dice cuál falta (§6.2).
bool notificarPagos = Configuracion.Booleano(ClavesConfig.NotificarPagosAcreditados);
// SGP2: la demora simulada del procesamiento. Negativa no tiene sentido y Task.Delay la rechazaría en cada pedido.
int segundosProcesamiento = Configuracion.Entero(ClavesConfig.SegundosProcesamientoPago);
if (segundosProcesamiento < 0)
    throw new InvalidOperationException(
        $"La variable de entorno '{ClavesConfig.SegundosProcesamientoPago}' no puede ser negativa");

var baseDatos = new BaseDatos(cadenaConexion);
await baseDatos.EsperarAsync();

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.Services.AddControllers();
builder.Services.AddSingleton(new RepositorioPagos(baseDatos));
builder.Services.AddSingleton(new ProcesamientoPagos(TimeSpan.FromSeconds(segundosProcesamiento)));

// SGP4. Con la notificación apagada no se leen RABBITMQ_* ni se abre conexión al broker; el publicador
// nulo deja que los pagos se sigan acreditando. El real conecta en segundo plano, así la API arranca
// aunque RabbitMQ esté caído y reintenta antes de publicar. OPRED-134 llama a Publicar después del UPDATE.
// Se libera al apagar la app (await using), que es lo que espera la gracia de cierre del publicador.
await using IPublicadorPagosAcreditados publicador = notificarPagos
    ? new PublicadorPagosRabbit(Configuracion.Texto(ClavesConfig.RabbitmqHost),
        Configuracion.Texto(ClavesConfig.RabbitmqUsuario), Configuracion.Texto(ClavesConfig.RabbitmqPassword))
    : new PublicadorPagosDeshabilitado();
builder.Services.AddSingleton(publicador);

// El canal gRPC se crea una vez y se libera al apagar la app (como el using var del ejemplo de clase).
using var clienteGrpc = new ClienteServidorGrpc(servidorGrpcUrl);
builder.Services.AddSingleton(clienteGrpc);

// Un JSON mal formado o un tipo que no se puede convertir es 400, como en estadísticas. Las
// validaciones semánticas del controller (reservaId, usuario, webhookUrl) devuelven 422 (§7.5).
builder.Services.Configure<ApiBehaviorOptions>(opciones =>
    opciones.InvalidModelStateResponseFactory = _ =>
        new BadRequestObjectResult(new ErrorApi("El cuerpo del pago no es válido")));

WebApplication app = builder.Build();

// Todos los errores llevan cuerpo (§7.5): si el repositorio o el cliente gRPC fallan, 500 con
// { "error" } en vez de una respuesta vacía. El detalle va al log, no al cliente.
app.UseExceptionHandler(manejo => manejo.Run(async contexto =>
{
    Exception? error = contexto.Features.Get<IExceptionHandlerFeature>()?.Error;
    Console.WriteLine($"Error en {contexto.Request.Method} {contexto.Request.Path}: {error?.Message}");
    contexto.Response.StatusCode = StatusCodes.Status500InternalServerError;
    await contexto.Response.WriteAsJsonAsync(new ErrorApi("Error interno del servidor de pagos"),
        ContratoJson.Opciones);
}));

// Un 404 o 405 del routing no pasa por el controller (por ejemplo /pagos/abc, que no cumple {id:int}),
// así que llegaría vacío: también lleva {error} (§7.5). Solo actúa si la respuesta no tiene cuerpo.
app.UseStatusCodePages(async contexto =>
{
    HttpRequest pedido = contexto.HttpContext.Request;
    await contexto.HttpContext.Response.WriteAsJsonAsync(
        new ErrorApi($"No existe {pedido.Method} {pedido.Path}"), ContratoJson.Opciones);
});

app.MapControllers();
await app.RunAsync();
