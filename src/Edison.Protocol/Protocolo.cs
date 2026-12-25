using System.Net.Sockets;

namespace Edison.Protocol;

// Trama: CMD(2) | LARGO(4) | DATOS(LARGO). Misma mecánica que el prototipo de la cátedra —parte
// fija adelante, parte variable atrás— con CMD agregado para distinguir la operación.
public class Protocolo
{
    private readonly NetworkDataHelper _red;

    public Protocolo(Socket socket)
    {
        // La trama sale en dos Send (cabecera y datos). Con Nagle, el segundo espera el ACK del
        // primero, que el otro extremo demora unos 40 ms (ACK diferido): en una red real cada trama
        // pagaba esa espera, y la subida de imágenes, con un OK por chunk, la pagaba en cada chunk.
        socket.NoDelay = true;
        _red = new NetworkDataHelper(socket);
    }

    public async Task EnviarTramaAsync(Trama trama, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(trama);

        string cabecera = Digitos.Formatear(trama.Comando, Constantes.DigitosComando)
                          + Digitos.Formatear(trama.Datos.Length, Constantes.DigitosLargo);

        await _red.EnviarTodosAsync(Constantes.Codificacion.GetBytes(cabecera), token);
        await _red.EnviarTodosAsync(trama.Datos, token);
    }

    // Si esto tira ExcepcionProtocolo el stream ya quedó desfasado y no hay forma de
    // resincronizarlo, así que quien llame cierra la conexión.
    public async Task<Trama> RecibirTramaAsync(CancellationToken token)
    {
        byte[] cabecera = await _red.RecibirTodosAsync(Constantes.LargoCabecera, token);

        int comando = Digitos.Parsear(
            cabecera, 0, Constantes.DigitosComando, "El CMD");
        int largo = Digitos.Parsear(
            cabecera, Constantes.DigitosComando, Constantes.DigitosLargo, "El LARGO");

        // No se valida Comandos.EsValido: eso es del dispatcher, que distingue
        // ComandoDesconocido de TramaMalFormada.
        return new Trama(comando, await _red.RecibirTodosAsync(largo, token));
    }
}
