namespace Edison.Domain;

// COMPRA se registra cuando una reserva pasa a confirmada: las compras son las reservas confirmadas.
public enum TipoActividad
{
    Login,
    ModeloAlta,
    ModeloModificacion,
    ModeloBaja,
    ReservaCreada,
    ReservaCancelada,
    Compra
}

public record Actividad(string Usuario, TipoActividad Tipo, string Detalle, DateTime Momento);
