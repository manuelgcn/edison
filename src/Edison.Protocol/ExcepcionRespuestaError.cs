namespace Edison.Protocol;

// Un ERR que contestó el otro extremo. A diferencia del resto de las ExcepcionProtocolo, la trama
// llegó bien y se leyó entera: el stream sigue sincronizado y la conexión se puede seguir usando.
public class ExcepcionRespuestaError : ExcepcionProtocolo
{
    public ExcepcionRespuestaError(string mensaje, int codigo)
        : base(mensaje, codigo)
    {
    }
}
