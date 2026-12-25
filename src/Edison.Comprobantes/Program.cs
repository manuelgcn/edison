using Edison.Comprobantes;
using Edison.Protocol;

// Servidor de comprobantes de venta (decisiones §7.1): sin puerto ni interfaz, solo consume venta.registrada.
// Se escala con más instancias (SC2): docker compose up -d --scale comprobantes=3.
var config = new ConfiguracionComprobantes(
    Configuracion.Texto(ClavesConfig.RabbitmqHost),
    Configuracion.Texto(ClavesConfig.RabbitmqUsuario),
    Configuracion.Texto(ClavesConfig.RabbitmqPassword),
    // Una ruta relativa se toma desde el binario, como las carpetas del servidor.
    Path.Combine(AppContext.BaseDirectory, Configuracion.Texto(ClavesConfig.CarpetaComprobantesVenta)),
    Configuracion.Entero(ClavesConfig.SegundosGeneracionComprobante));

if (config.SegundosGeneracion < 0)
    throw new InvalidOperationException(
        $"{ClavesConfig.SegundosGeneracionComprobante} vale {config.SegundosGeneracion} y no puede ser negativo");

HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);
builder.Services.AddSingleton(config);
// Un HttpClient para todo el proceso (no uno por pedido, que agota los sockets), con un timeout corto: un
// webhook que no contesta no puede tener a la instancia parada 100 s.
builder.Services.AddSingleton(new NotificadorWebhook(new HttpClient { Timeout = TimeSpan.FromSeconds(10) }));
// El host le cancela el token con Ctrl+C o con el SIGTERM de docker stop.
builder.Services.AddHostedService<WorkerComprobantes>();

await builder.Build().RunAsync();
