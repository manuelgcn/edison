namespace Edison.Domain;

// Copia de una fila de modelos: cambiarla no cambia la base.
public class Modelo
{
    // Es la clave del catálogo, por eso no se modifica.
    public string Nombre { get; }
    public string Creador { get; }
    public string Descripcion { get; set; }

    // En centavos: sin decimales, no hay separador que acordar ni redondeo.
    public int Precio { get; set; }
    public DateTime FechaEntrega { get; set; }
    public int Stock { get; set; }

    // Nombre del archivo en la carpeta de imágenes del servidor; null si el modelo no tiene.
    public string? Imagen { get; set; }

    public Modelo(string nombre, string descripcion, int precio, DateTime fechaEntrega,
        int stock, string creador)
    {
        Nombre = nombre;
        Descripcion = descripcion;
        Precio = precio;
        FechaEntrega = fechaEntrega;
        Stock = stock;
        Creador = creador;
    }
}
