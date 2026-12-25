namespace Edison.Web;

// POST /api/login (CWP1, decisiones §7.5). Nullable para que un campo que falta llegue al controller y sea 422,
// como en pagos; con string, [ApiController] cortaría antes con 400.
public record LoginWeb(string? Usuario, string? Password);

// El JWT que la página manda después en Authorization: Bearer.
public record TokenWeb(string Token);

// GET /api/reservas (CWP4): una reserva confirmada del usuario, con el precio congelado al reservar (SP1).
// tienePago: ya tiene un pago registrado y no rechazado, así que no se puede volver a pagar (§7.2).
public record ReservaWeb(int ReservaId, string Modelo, long Precio, bool TienePago);

// POST /api/pagos (CWP4). Sin usuario: sale del token. webhookUrl es opcional (SC3).
public record PagarReservaWeb(int ReservaId, string? WebhookUrl = null);

// Respuesta JSON de /api/catalogo (CWP2, decisiones §7.5). El id es el nombre del modelo: es la clave
// de modelos y el identificador que ya usan el protocolo, los eventos y las reservas (§7.3). El precio
// va en centavos, como en el resto de las APIs.
public record ModeloCatalogoWeb(string Id, string Nombre, long Precio, int Disponibles);

// Mensaje de /ws/catalogo (CWP3, §7.5): un cambio de un modelo. Tipo es la routing key del evento. Con
// modelo.modificado trae los mismos campos que /api/catalogo, y la página actualiza la fila o la agrega si es
// un alta; con modelo.eliminado, precio y disponibles van en null y la fila se saca.
public record CambioCatalogoWeb(string Tipo, string Id, string Nombre, long? Precio, int? Disponibles);
