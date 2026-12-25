namespace Edison.Contratos;

// Mensajes de RabbitMQ (decisiones.md §7.4). Importes en centavos.

public record ReservaConfirmada(Guid EventoId, int ReservaId, string Usuario, string Modelo, long Precio,
    DateTime Fecha);

public record ReservaCancelada(Guid EventoId, int ReservaId, string Usuario, string Modelo, long Precio,
    DateTime Fecha);

public record VentaRegistrada(Guid EventoId, int VentaId, int ReservaId, int PagoId, string Comprador,
    string Modelo, string Descripcion, DateTime FechaEntrega, long Monto, DateTime Fecha,
    string? WebhookUrl = null);

public record ModeloModificado(Guid EventoId, string Modelo, long Precio, int Disponibles, DateTime Fecha);

public record ModeloEliminado(Guid EventoId, string Modelo, DateTime Fecha);

public record PagoAcreditado(Guid EventoId, int PagoId, int ReservaId, string Usuario, long Monto,
    DateTime Fecha, string? WebhookUrl = null);
