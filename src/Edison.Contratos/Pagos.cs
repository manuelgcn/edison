using System.Text.Json.Serialization;

namespace Edison.Contratos;

// Contratos REST de pagos (decisiones §7.5). Los comparten el servidor de pagos y la web, como
// Estadisticas.cs, así no escriben el mismo JSON distinto. Importes en centavos.

// SGP1. webhookUrl es opcional (SC3): si no viene, el pago queda sin notificación. Usuario es
// nullable para que la falta llegue al controller y se traduzca a 422; con string, [ApiController]
// corta antes con 400.
public record RegistrarPago(int ReservaId, string? Usuario, string? WebhookUrl = null);

// Una fila de edison_pagos.pagos. Monto es null mientras AsociarPago no devolvió el precio congelado.
public record Pago(int Id, int ReservaId, string Usuario, long? Monto, EstadoPago Estado, string? WebhookUrl,
    DateTime FechaCreacion, DateTime? FechaProcesado);

// El JSON de la API usa el nombre del estado y no el número (SGP3 y la web).
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum EstadoPago
{
    Pendiente,
    Acreditado,
    Rechazado
}
