namespace Edison.Domain;

// §6.4. Una reserva confirmada: el precio es el congelado al reservar; la entrega, la del modelo al confirmar.
public class Comprobante
{
    public int IdReserva { get; }
    public string Usuario { get; }
    public string Modelo { get; }
    public int Precio { get; }
    public DateTime FechaEntrega { get; }
    public DateTime Solicitada { get; }
    public DateTime Confirmada { get; }

    public Comprobante(int idReserva, string usuario, string modelo, int precio, DateTime fechaEntrega,
        DateTime solicitada, DateTime confirmada)
    {
        IdReserva = idReserva;
        Usuario = usuario;
        Modelo = modelo;
        Precio = precio;
        FechaEntrega = fechaEntrega;
        Solicitada = solicitada;
        Confirmada = confirmada;
    }

    public string NombreArchivo => $"comprobante-{IdReserva}.txt";

    // Una línea "Campo: valor" por dato, escrita a mano (la letra prohíbe parsers).
    public string Texto() =>
        $"Reserva: {IdReserva}\n" +
        $"Usuario: {Usuario}\n" +
        $"Modelo: {Modelo}\n" +
        $"Precio: USD {Precio / 100m:N2}\n" +
        $"Entrega: {FechaEntrega:dd/MM/yyyy}\n" +
        $"Solicitada: {Solicitada:dd/MM/yyyy HH:mm:ss}\n" +
        $"Confirmada: {Confirmada:dd/MM/yyyy HH:mm:ss}\n";
}
