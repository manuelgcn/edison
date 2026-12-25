using Edison.Domain;
using Edison.Protocol;

namespace Edison.Server;

// Historial — Manuel
public partial class ManejadorCliente
{
    // CR10. Contesta él mismo: el OK con la cantidad y una trama por actividad.
    private async Task<Trama?> HistorialAsync(CancellationToken token)
    {
        await new Listados(_protocolo).EnviarAsync(Comandos.Historial,
            (await _servidor.Actividades.ListarDeAsync(_usuario!)).Select(a => new EscritorDatos()
                .EscribirMarca(a.Momento)
                .EscribirString(TipoEnProtocolo(a.Tipo))
                .EscribirString(a.Detalle)), token);
        return null;
    }

    // Los valores de la §7 de protocolo.md: viajan como texto legible, no como el número del enum.
    private static string TipoEnProtocolo(TipoActividad tipo) => tipo switch
    {
        TipoActividad.Login => "LOGIN",
        TipoActividad.ModeloAlta => "MODELO_ALTA",
        TipoActividad.ModeloModificacion => "MODELO_MODIFICACION",
        TipoActividad.ModeloBaja => "MODELO_BAJA",
        TipoActividad.ReservaCreada => "RESERVA_CREADA",
        TipoActividad.ReservaCancelada => "RESERVA_CANCELADA",
        TipoActividad.Compra => "COMPRA",
        _ => throw new ArgumentOutOfRangeException(nameof(tipo))
    };
}
