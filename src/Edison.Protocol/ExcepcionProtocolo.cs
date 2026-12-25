namespace Edison.Protocol;

// Trama mal formada, distinta de una SocketException de conexión caída: acá el otro extremo sigue
// vivo, así que el servidor responde ERR en vez de cerrar el manejador.
public class ExcepcionProtocolo : Exception
{
    public int Codigo { get; }

    public ExcepcionProtocolo(string mensaje, int codigo = CodigosError.TramaMalFormada)
        : base(mensaje)
    {
        Codigo = codigo;
    }
}
