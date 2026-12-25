using Edison.Contratos;
using Edison.Domain;
using Edison.Protocol;

namespace Edison.Server;

// Reservas — Juan Martín
public partial class ManejadorCliente
{
    // CR5.
    private async Task<Trama?> CrearReservaAsync(LectorDatos datos)
    {
        string nombre = datos.LeerString().Trim();

        (Reserva? reserva, bool existe) = await _servidor.Modelos.ReservarAsync(nombre, _usuario!);
        if (!existe)
            return Respuestas.Error(Comandos.CrearReserva, CodigosError.ModeloNoExiste,
                $"No existe un modelo llamado '{nombre}'");
        if (reserva is null)
            return Respuestas.Error(Comandos.CrearReserva, CodigosError.SinUnidadesDisponibles,
                $"No quedan unidades disponibles de '{nombre}'");

        // Antes del historial: si registrar falla, la reserva ya existe y igual tiene que procesarse.
        _servidor.ProgramarReserva(reserva);
        await RegistrarActividadAsync(TipoActividad.ReservaCreada,
            $"{reserva.Modelo} (reserva {reserva.Id})");

        // Siempre PENDIENTE: no se lee reserva.Estado porque su tarea ya podría haberla procesado.
        return Respuestas.Ok(Comandos.CrearReserva, new EscritorDatos()
            .EscribirInt(reserva.Id)
            .EscribirString("PENDIENTE"));
    }

    // CR9. Un listado contesta él mismo con Listados.EnviarAsync y devuelve null.
    private async Task<Trama?> ListarReservasAsync(CancellationToken token)
    {
        await new Listados(_protocolo).EnviarAsync(Comandos.ListarReservas,
            (await _servidor.Modelos.ListarReservasDeAsync(_usuario!)).Select(r => new EscritorDatos()
                .EscribirInt(r.Id)
                .EscribirString(r.Modelo)
                .EscribirString(EstadoEnProtocolo(r.Estado))
                .EscribirMarca(r.Creada)
                .EscribirMarca(r.Actualizada)), token);
        return null;
    }

    // PENDIENTE, CONFIRMADA, RECHAZADA, CANCELADA, VENDIDA (§7 de protocolo.md): coinciden con el enum en mayúsculas.
    private static string EstadoEnProtocolo(EstadoReserva estado) => estado.ToString().ToUpperInvariant();

    // CR6.
    private async Task<Trama?> CancelarReservaAsync(LectorDatos datos)
    {
        int id = datos.LeerInt();

        (ResultadoCancelacion resultado, string? modelo, int precio) = await _servidor.Modelos.CancelarAsync(id, _usuario!);
        switch (resultado)
        {
            case ResultadoCancelacion.NoExiste:
                return Respuestas.Error(Comandos.CancelarReserva, CodigosError.ReservaNoExiste,
                    $"No existe la reserva {id}");
            case ResultadoCancelacion.NoEsDuenio:
                return Respuestas.Error(Comandos.CancelarReserva, CodigosError.NoEsDuenioReserva,
                    "Solo quien hizo la reserva puede cancelarla");
            case ResultadoCancelacion.NoCancelable:
                return Respuestas.Error(Comandos.CancelarReserva, CodigosError.ReservaNoCancelable,
                    "Solo se puede cancelar una reserva pendiente o confirmada");
            case ResultadoCancelacion.TienePago:
                return Respuestas.Error(Comandos.CancelarReserva, CodigosError.ReservaConPago,
                    "La reserva tiene un pago asociado y no se puede cancelar");
        }

        // Después del UPDATE: si la tarea vence en el medio, ProcesarAsync ya la encuentra cancelada.
        await _servidor.CancelarTareaReservaAsync(id);
        var cancelada = new ReservaCancelada(Guid.NewGuid(), id, _usuario!, modelo!, precio, DateTime.Now);
        _servidor.Eventos.Publicar(RoutingKeys.ReservaCancelada, cancelada.EventoId, cancelada);
        await _servidor.PublicarModeloAsync(modelo!);
        await RegistrarActividadAsync(TipoActividad.ReservaCancelada, $"{modelo} (reserva {id})");
        return Respuestas.Ok(Comandos.CancelarReserva);
    }
}
