using System.Net;
using Edison.Domain;
using Edison.Protocol;
using Edison.Server;
using Microsoft.AspNetCore.Server.Kestrel.Core;

string ip = Configuracion.Texto(ClavesConfig.ServidorIp);
int puerto = Configuracion.Entero(ClavesConfig.ServidorPuerto);
int puertoGrpc = Configuracion.Entero(ClavesConfig.GrpcPuerto);

// Una ruta relativa se toma desde el binario y no desde donde se lo lanzó.
string carpetaImagenes = Path.Combine(AppContext.BaseDirectory, Configuracion.Texto(ClavesConfig.CarpetaImagenes));
string carpetaComprobantes = Path.Combine(AppContext.BaseDirectory, Configuracion.Texto(ClavesConfig.CarpetaComprobantes));
int tamanioMaximoImagen = Configuracion.Entero(ClavesConfig.TamanioMaximoImagenMb) * 1024 * 1024;

int segundosProcesamientoReservas = Configuracion.Entero(ClavesConfig.SegundosProcesamientoReservas);

// Antes de aceptar clientes. Los datos de prueba ya los carga db/init.sql.
var baseDatos = new BaseDatos(Configuracion.Texto(ClavesConfig.DbConexion));
await baseDatos.EsperarAsync();

string rabbitmqHost = Configuracion.Texto(ClavesConfig.RabbitmqHost);
string rabbitmqUsuario = Configuracion.Texto(ClavesConfig.RabbitmqUsuario);
string rabbitmqPassword = Configuracion.Texto(ClavesConfig.RabbitmqPassword);

// Conecta en segundo plano: si el broker no está, los eventos esperan en memoria y se reintenta (SP2).
var eventos = new PublicadorEventos(rabbitmqHost, rabbitmqUsuario, rabbitmqPassword);

var servidor = new Servidor(ip, puerto, carpetaImagenes, carpetaComprobantes, tamanioMaximoImagen,
    segundosProcesamientoReservas, baseDatos, eventos);

var pagos = new ConsumidorPagos(rabbitmqHost, rabbitmqUsuario, rabbitmqPassword, servidor.Modelos, eventos);

// gRPC (§7.1) en Kestrel, en el mismo proceso que el listener TCP y con los mismos repositorios. HTTP/2
// sin TLS. El endpoint va en el código: launchSettings.json no existe dentro del contenedor.
WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(kestrel =>
    kestrel.Listen(IPAddress.Parse(ip), puertoGrpc, escucha => escucha.Protocols = HttpProtocols.Http2));
builder.Services.AddGrpc();
builder.Services.AddSingleton(servidor.Modelos);
builder.Services.AddSingleton(servidor.Usuarios);
// await using: el host espera a que se lo libere antes de dejar terminar el proceso.
await using WebApplication app = builder.Build();
app.MapGrpcService<ServicioGrpc>();

// El token de cierre (§6.5) es el del host: desde StartAsync atiende Ctrl+C y el SIGTERM de docker stop.
// Recién ahí: una señal mientras se espera a MySQL mata el proceso como siempre, sin nada que cerrar.
CancellationToken cierre = app.Lifetime.ApplicationStopping;
// 'salir' sigue valiendo con la consola adjunta. Un null (sin stdin, como en Docker) no es una orden
// de cierre: el servidor queda esperando la señal (decisiones §6.5).
_ = Task.Run(() =>
{
    while (Console.ReadLine() is string linea)
    {
        if (!linea.Trim().Equals("salir", StringComparison.OrdinalIgnoreCase)) continue;
        app.Lifetime.StopApplication();
        return;
    }
});

await app.StartAsync();
// SP3, con el mismo token de cierre.
Task consumoPagos = pagos.EjecutarAsync(cierre);
try
{
    // Si el Bind falla, la excepción sale por acá.
    await servidor.IniciarAsync(cierre);
}
finally
{
    // Después de cerrar los clientes TCP: Kestrel deja terminar las llamadas gRPC en curso. StopAsync
    // cancela el token aunque IniciarAsync haya fallado, así que el consumo de pagos también termina.
    await app.StopAsync();
    // Antes que el publicador, porque publica las ventas.
    await consumoPagos;
    // Al final, cuando ya nadie publica.
    await eventos.DetenerAsync();
}
Console.WriteLine("Servidor cerrado.");
