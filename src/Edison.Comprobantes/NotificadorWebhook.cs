using System.Net.Http.Json;
using Edison.Contratos;

namespace Edison.Comprobantes;

// SC3: al terminar el comprobante, POST a la URL que vino con el pago (webhookUrl, decisiones §7.2). Es el
// "webhook" de la letra: avisarle a un sistema externo que algo pasó, en vez de que él pregunte.
public class NotificadorWebhook
{
    private const int Intentos = 3;
    private static readonly TimeSpan EsperaInicial = TimeSpan.FromSeconds(2);

    private readonly HttpClient _http;

    public NotificadorWebhook(HttpClient http)
    {
        _http = http;
    }

    // true si el destino contestó 2xx. Hasta 3 intentos si no contesta o da error, con esperas de 2 s y 4 s: con
    // el timeout de 10 s por intento (Program.cs) son unos 36 s en el peor caso, y en ese rato esta instancia no
    // toma otra venta. Si igual falla, quien llama loguea y sigue: el comprobante ya está generado (riesgo de
    // los webhooks, teórico de REST).
    public async Task<bool> NotificarAsync(string url, VentaRegistrada venta, string archivo, string texto,
        string instancia, CancellationToken token)
    {
        // "content" es lo que muestra Discord; webhook.site y similares muestran el JSON entero.
        var cuerpo = new
        {
            content = $"Comprobante de la venta {venta.VentaId} listo: {venta.Modelo} para {venta.Comprador}, " +
                      $"USD {(venta.Monto / 100m).ToString("N2", ComprobanteVenta.Uruguay)}.",
            ventaId = venta.VentaId,
            archivo,
            comprobante = texto,
        };

        TimeSpan espera = EsperaInicial;
        for (int intento = 1; intento <= Intentos; intento++)
        {
            try
            {
                // Ya en memoria, HttpClient manda Content-Length; chunked, un receptor simple lo lee vacío.
                using JsonContent contenido = JsonContent.Create(cuerpo);
                await contenido.LoadIntoBufferAsync();
                using HttpResponseMessage respuesta = await _http.PostAsync(url, contenido, token);
                if (respuesta.IsSuccessStatusCode) return true;
                Console.WriteLine($"[{instancia}] Webhook de la venta {venta.VentaId}: {(int)respuesta.StatusCode} " +
                                  $"(intento {intento}/{Intentos}).");
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException &&
                                       !token.IsCancellationRequested)
            {
                // TaskCanceledException sin el token cancelado es el timeout del HttpClient.
                Console.WriteLine($"[{instancia}] Webhook de la venta {venta.VentaId}: {ex.Message} " +
                                  $"(intento {intento}/{Intentos}).");
            }

            if (intento < Intentos)
            {
                await Task.Delay(espera, token);
                espera *= 2;
            }
        }
        return false;
    }

    // Solo http y https absolutas: una URL rara no se intenta (y no se reintenta) en vez de fallar tres veces.
    public static bool EsValida(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && (uri.Scheme == Uri.UriSchemeHttp ||
                                                               uri.Scheme == Uri.UriSchemeHttps);
}
