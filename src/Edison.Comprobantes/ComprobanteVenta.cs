using System.Globalization;
using Edison.Contratos;

namespace Edison.Comprobantes;

// SC1: el comprobante de una venta, con los datos del vehículo, el comprador, el importe y la fecha. Es otro
// distinto del de reserva del Ob2, que sigue generando el servidor (decisiones §7.2).
public static class ComprobanteVenta
{
    public static readonly CultureInfo Uruguay = CultureInfo.GetCultureInfo("es-UY");

    // Por id de venta: si la misma venta llega dos veces (at-least-once), se sobrescribe en vez de duplicarse.
    public static string NombreArchivo(int ventaId) => $"comprobante-venta-{ventaId}.txt";

    // es-UY explícito, así sale "USD 65.000,00" aunque el contenedor no tenga el locale instalado.
    public static string Texto(VentaRegistrada venta, string generadoPor, DateTime generado) =>
        "COMPROBANTE DE VENTA - EDISON\n" +
        $"Venta: {venta.VentaId}\n" +
        $"Reserva: {venta.ReservaId}\n" +
        $"Pago: {venta.PagoId}\n" +
        $"Fecha de la venta: {venta.Fecha.ToString("dd/MM/yyyy HH:mm:ss", Uruguay)}\n" +
        "\n" +
        $"Comprador: {venta.Comprador}\n" +
        "\n" +
        $"Vehículo: {venta.Modelo}\n" +
        $"Descripción: {venta.Descripcion}\n" +
        $"Entrega: {venta.FechaEntrega.ToString("dd/MM/yyyy", Uruguay)}\n" +
        "\n" +
        $"Importe: USD {(venta.Monto / 100m).ToString("N2", Uruguay)}\n" +
        "\n" +
        $"Generado por {generadoPor} el {generado.ToString("dd/MM/yyyy HH:mm:ss", Uruguay)}\n";
}
