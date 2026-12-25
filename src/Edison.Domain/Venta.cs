namespace Edison.Domain;

// SP3. Una venta con lo que lleva el evento venta.registrada (§7.4). Monto en centavos: el precio congelado.
public record Venta(int Id, int ReservaId, int PagoId, string Comprador, string Modelo, string Descripcion,
    DateTime FechaEntrega, long Monto, DateTime Fecha);
