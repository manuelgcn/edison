using System.Net;
using System.Net.Sockets;
using Edison.Protocol;

namespace Edison.Client;

// La conexión con el servidor y la sesión del lado cliente, compartidas por todos los menús.
public sealed class Cliente : IDisposable
{
    private readonly Socket _socket = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
    private readonly Protocolo _protocolo;

    // Lo toman las operaciones mientras esperan respuesta y ServidorCerro para mirar el socket: así
    // el vigía nunca confunde los bytes de una respuesta en curso con un cierre. SemaphoreSlim y no
    // lock porque lock no admite await adentro.
    private readonly SemaphoreSlim _semaforo = new(1, 1);

    // Desde que nos vamos por decisión propia, el cierre del servidor ya no es una caída.
    private volatile bool _cerrando;

    // Usuario logueado, o null si no hay sesión.
    public string? Usuario { get; set; }

    private Cliente()
    {
        // Puerto 0: el sistema asigna cualquier puerto local, como en el prototipo.
        _socket.Bind(new IPEndPoint(IPAddress.Any, 0));
        _protocolo = new Protocolo(_socket);
    }

    // Un constructor no puede esperar a ConnectAsync, por eso la conexión va en una fábrica.
    public static async Task<Cliente> ConectarAsync(string ip, int puerto, CancellationToken token)
    {
        var cliente = new Cliente();
        try
        {
            await cliente._socket.ConnectAsync(new IPEndPoint(IPAddress.Parse(ip), puerto), token);
            return cliente;
        }
        catch
        {
            cliente.Dispose();
            throw;
        }
    }

    // Manda la petición y espera la respuesta. Si es OK devuelve el lector en los campos del
    // comando; si es ERR tira ExcepcionRespuestaError con el código. Si se cae la conexión, SocketException.
    public Task<LectorDatos> EnviarAsync(int comando, EscritorDatos? datos, CancellationToken token) =>
        ExclusivoAsync(async () =>
        {
            await _protocolo.EnviarTramaAsync(datos is null ? Trama.SinDatos(comando) : new Trama(comando, datos), token);
            return Respuestas.Leer(comando, await _protocolo.RecibirTramaAsync(token));
        }, token);

    // Los listados (20, 31, 40): un ítem por lector, ya posicionado en sus campos.
    public Task<List<LectorDatos>> EnviarListadoAsync(int comando, EscritorDatos? datos, CancellationToken token) =>
        ExclusivoAsync(async () =>
        {
            await _protocolo.EnviarTramaAsync(datos is null ? Trama.SinDatos(comando) : new Trama(comando, datos), token);
            return await new Listados(_protocolo).RecibirAsync(comando, token);
        }, token);

    // Subida (13): metadatos y chunks bajo el mismo turno, porque entre una cosa y la otra el servidor
    // solo espera chunks. Cada chunk espera su OK, y un ERR sale como ExcepcionRespuestaError.
    public Task SubirArchivoAsync(int comando, EscritorDatos metadatos, string ruta, CancellationToken token) =>
        ExclusivoAsync(async () =>
        {
            await _protocolo.EnviarTramaAsync(new Trama(comando, metadatos), token);
            Respuestas.Leer(comando, await _protocolo.RecibirTramaAsync(token));
            await new TransferenciaArchivos(_protocolo).EnviarArchivoAsync(comando, ruta, esperarOk: true, token);
            return 0;
        }, token);

    // Descarga (22): pide la imagen y baja los chunks en el mismo turno; devuelve dónde quedó.
    public Task<string> DescargarArchivoAsync(int comando, EscritorDatos datos, string carpeta, CancellationToken token) =>
        ExclusivoAsync(async () =>
        {
            await _protocolo.EnviarTramaAsync(new Trama(comando, datos), token);
            (string archivo, int tamanio) = TransferenciaArchivos.LeerMetadatos(
                Respuestas.Leer(comando, await _protocolo.RecibirTramaAsync(token)));
            Directory.CreateDirectory(carpeta);
            string ruta = Path.Combine(carpeta, archivo);
            await new TransferenciaArchivos(_protocolo).RecibirArchivoAsync(comando, ruta, tamanio, responderOk: false, token);
            return ruta;
        }, token);

    // Un intercambio a la vez sobre el socket. Si se cancela con el intercambio empezado, el stream
    // queda a mitad de una trama y la próxima operación leería una respuesta ajena: se cierra la conexión.
    private async Task<T> ExclusivoAsync<T>(Func<Task<T>> intercambio, CancellationToken token)
    {
        await _semaforo.WaitAsync(token);
        try { return await intercambio(); }
        catch (OperationCanceledException)
        {
            Dispose();
            throw;
        }
        finally { _semaforo.Release(); }
    }

    // Sin una petición en curso el servidor nunca manda nada (el protocolo es síncrono): si el socket
    // está legible y no trae bytes, es que lo cerraron del otro lado. Con una operación en curso no
    // mira, y esa operación se entera sola con su SocketException.
    public bool ServidorCerro()
    {
        if (_cerrando || !_semaforo.Wait(0)) return false;
        try { return _socket.Poll(0, SelectMode.SelectRead) && _socket.Available == 0; }
        catch (SocketException) { return true; }
        catch (ObjectDisposedException) { return false; }
        finally { _semaforo.Release(); }
    }

    // Se marca antes de mandar el 99: el servidor cierra apenas contesta, y el vigía lo tomaría por una caída.
    public async Task CerrarAsync()
    {
        _cerrando = true;
        await EnviarAsync(Comandos.Cerrar, null, CancellationToken.None);
    }

    public void Dispose()
    {
        _cerrando = true;
        // Puede ser la segunda vez: ExclusivoAsync ya cerró tras una cancelación y después llega el using.
        try { _socket.Shutdown(SocketShutdown.Both); } catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
        _socket.Close();
        // El semáforo no se libera: el vigía puede estar por tomarlo, y SemaphoreSlim sin
        // AvailableWaitHandle no retiene recursos del sistema.
    }
}
