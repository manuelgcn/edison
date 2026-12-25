using System.Net.Sockets;

namespace Edison.Protocol;

// Envío y recepción sobre un Socket garantizando que se transfieran TODOS los bytes: Send y
// Receive pueden mover menos bytes de los pedidos, así que se itera hasta completar.
public class NetworkDataHelper
{
    private readonly Socket _socket;

    public NetworkDataHelper(Socket socket)
    {
        _socket = socket ?? throw new ArgumentNullException(nameof(socket));
    }

    public async Task EnviarTodosAsync(byte[] datos, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(datos);

        int offset = 0;
        int size = datos.Length;

        while (offset < size)
        {
            int enviados = await _socket.SendAsync(datos.AsMemory(offset, size - offset), SocketFlags.None, token);
            if (enviados == 0)
                throw new SocketException();
            offset += enviados;
        }
    }

    public async Task<byte[]> RecibirTodosAsync(int cantidad, CancellationToken token)
    {
        byte[] datos = new byte[cantidad];
        int offset = 0;

        while (offset < cantidad)
        {
            int recibidos = await _socket.ReceiveAsync(datos.AsMemory(offset, cantidad - offset), SocketFlags.None, token);
            if (recibidos == 0)
                throw new SocketException();
            offset += recibidos;
        }

        return datos;
    }
}
