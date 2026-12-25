namespace Edison.Contratos;

// Respuestas de la API REST y del WebSocket de estadísticas (decisiones §7.5). Las comparten el servidor de
// estadísticas y el cliente administrativo, así no escriben el mismo JSON distinto. Importes en centavos.

// SEC1. ReservasConfirmadas cuenta las vigentes, incluidas las que ya se vendieron (§7.2).
public record EstadisticasModelo(string Modelo, int ReservasConfirmadas, int Ventas, long TotalFacturado);

// SEC2. Ranking ordenado por ventas, después por facturado y por nombre, para que el orden sea estable.
public record EstadisticasGenerales(int TotalVentas, long Facturacion, IReadOnlyList<PosicionRanking> Ranking,
    DateOnly? Desde, DateOnly? Hasta, int? Top);

public record PosicionRanking(int Posicion, string Modelo, int Ventas, long Facturado);

// Cuerpo de todos los errores de las APIs REST (§7.5): además del status, el porqué.
public record ErrorApi(string Error);
