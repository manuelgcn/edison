namespace Edison.Protocol;

// Toda respuesta empieza con "OK" o "ERR". Si es ERR, siguen el código y el mensaje.
// El CMD siempre repite el de la petición: sin HEADER, es el único chequeo de sincronización.
public static class Respuestas
{
    public static Trama Ok(int comando, EscritorDatos? datos = null)
    {
        byte[] estado = new EscritorDatos().EscribirString(Constantes.EstadoOk).ToArray();
        byte[] resto = datos?.ToArray() ?? Array.Empty<byte>();

        byte[] cuerpo = new byte[estado.Length + resto.Length];
        Buffer.BlockCopy(estado, 0, cuerpo, 0, estado.Length);
        Buffer.BlockCopy(resto, 0, cuerpo, estado.Length, resto.Length);

        return new Trama(comando, cuerpo);
    }

    public static Trama Error(int comando, int codigo, string mensaje) =>
        new(comando, new EscritorDatos()
            .EscribirString(Constantes.EstadoError)
            .EscribirInt(codigo)
            .EscribirString(mensaje));

    // Del lado que espera la respuesta: devuelve el lector parado después del "OK", en los campos
    // propios del comando. Un ERR se tira como ExcepcionRespuestaError con el código y el mensaje
    // que mandó el otro extremo.
    public static LectorDatos Leer(int comando, Trama respuesta)
    {
        if (respuesta.Comando != comando)
            throw new ExcepcionProtocolo(
                $"Se esperaba la respuesta al comando {comando} y llegó la del {respuesta.Comando}");

        LectorDatos lector = respuesta.Lector();
        string estado = lector.LeerString();

        if (estado == Constantes.EstadoOk)
            return lector;

        if (estado == Constantes.EstadoError)
        {
            int codigo = lector.LeerInt();
            throw new ExcepcionRespuestaError(lector.LeerString(), codigo);
        }

        throw new ExcepcionProtocolo($"Estado de respuesta desconocido: '{estado}'");
    }
}
