using System.Text.Json;

namespace Edison.Contratos;

public static class Exchanges
{
    public const string Eventos = "edison.eventos";
}

public static class RoutingKeys
{
    public const string ReservaConfirmada = "reserva.confirmada";
    public const string ReservaCancelada = "reserva.cancelada";
    public const string VentaRegistrada = "venta.registrada";
    public const string ModeloModificado = "modelo.modificado";
    public const string ModeloEliminado = "modelo.eliminado";
    public const string Modelos = "modelo.*";
}

public static class Colas
{
    public const string Estadisticas = "estadisticas";
    public const string ComprobantesVentas = "comprobantes.ventas";
    public const string WebCatalogo = "web.catalogo";

    // Sin bindings: se publica por el exchange default, con el nombre de la cola como routing key.
    public const string PagosAcreditados = "pagos.acreditados";

    // Las declaran el consumidor y el servidor al arrancar (§7.4): sale de acá para que coincidan.
    public static readonly IReadOnlyDictionary<string, string[]> Bindings = new Dictionary<string, string[]>
    {
        [Estadisticas] = [RoutingKeys.ReservaConfirmada, RoutingKeys.ReservaCancelada, RoutingKeys.VentaRegistrada],
        [ComprobantesVentas] = [RoutingKeys.VentaRegistrada],
        [WebCatalogo] = [RoutingKeys.Modelos],
    };
}

public static class ContratoJson
{
    // camelCase, como en §7.4. Un mensaje al que le falta un campo obligatorio da JsonException en
    // vez de llegar con null: el consumidor lo rechaza sin requeue, como un JSON inválido.
    public static readonly JsonSerializerOptions Opciones = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };
}
