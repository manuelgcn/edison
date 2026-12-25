namespace Edison.Domain;

public enum EstadoReserva
{
    Pendiente,
    Confirmada,
    Rechazada,
    Cancelada,
    Vendida  // SP3: confirmada con el pago acreditado; sigue ocupando la unidad y ya no se cancela
}

// Lo que se lee de una reserva recién creada o confirmada. El estado vive en la base y lo cambian
// los UPDATE de RepositorioModelos, así que acá no se guarda.
public class Reserva
{
    public int Id { get; }
    public string Usuario { get; }
    public string Modelo { get; }

    public Reserva(int id, string usuario, string modelo)
    {
        Id = id;
        Usuario = usuario;
        Modelo = modelo;
    }
}
