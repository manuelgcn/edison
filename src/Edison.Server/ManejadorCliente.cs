using System.Net.Sockets;
using Edison.Domain;
using Edison.Protocol;

namespace Edison.Server;

// Partial: el dispatcher vive acá y los handlers de cada grupo en su HandlersXxx.cs, así cada dueño
// toca solo su archivo y comparten la sesión (_usuario) sin pasarla de un lado a otro.
public partial class ManejadorCliente
{
    private readonly Socket _socket;
    private readonly Protocolo _protocolo;
    private readonly Servidor _servidor;
    private string? _usuario;

    // Modelo dado de alta en el comando anterior: la imagen que el cliente sube enseguida es parte del
    // alta (CR2) y no una modificación (CR3). Cualquier comando en el medio la borra.
    private string? _altaAnterior;

    // La guarda el servidor para esperarla al cerrar.
    public Task Tarea { get; private set; } = Task.CompletedTask;

    public ManejadorCliente(Socket socket, Servidor servidor)
    {
        _socket = socket;
        _servidor = servidor;
        _protocolo = new Protocolo(socket);
    }

    public void Iniciar(CancellationToken token) => Tarea = AtenderAsync(token);

    private async Task AtenderAsync(CancellationToken token)
    {
        // Hasta el primer await que de verdad espera, esto corre dentro del bucle de aceptación: si el
        // cliente ya mandó un comando, la lectura y el handler pueden terminar sin soltar el hilo (los
        // que no llegan a MySQL, como Logout o un comando sin sesión), y frenarían al siguiente Accept.
        await Task.Yield();

        try
        {
            while (!token.IsCancellationRequested)
            {
                Trama trama;
                try
                {
                    trama = await _protocolo.RecibirTramaAsync(token);
                }
                catch (ExcepcionProtocolo ex)
                {
                    await IntentarEnviarAsync(Respuestas.Error(0, ex.Codigo, ex.Message), token);
                    break;
                }

                try
                {
                    Trama? respuesta = await ProcesarAsync(trama, token);
                    if (respuesta is not null)
                        await _protocolo.EnviarTramaAsync(respuesta, token);
                    if (trama.Comando == Comandos.Cerrar) break;
                }
                catch (ExcepcionProtocolo ex)
                {
                    await _protocolo.EnviarTramaAsync(
                        Respuestas.Error(trama.Comando, ex.Codigo, ex.Message), token);
                }
                catch (Exception ex) when (ex is not SocketException and not ObjectDisposedException
                                               and not OperationCanceledException)
                {
                    await _protocolo.EnviarTramaAsync(Respuestas.Error(
                        trama.Comando, CodigosError.ErrorInterno, "Error interno del servidor"), token);
                }
            }
        }
        catch (SocketException) { }
        catch (ObjectDisposedException) { }
        catch (OperationCanceledException) { }
        finally
        {
            Cerrar();
            _servidor.Quitar(this);
        }
    }

    // null: el comando ya contestó por su cuenta (los de varias tramas, como la subida por chunks).
    private async Task<Trama?> ProcesarAsync(Trama trama, CancellationToken token)
    {
        string? altaAnterior = _altaAnterior;
        _altaAnterior = null;

        if (!Comandos.EsValido(trama.Comando))
            return Respuestas.Error(trama.Comando, CodigosError.ComandoDesconocido, "Comando desconocido");

        if (Comandos.RequiereSesion(trama.Comando) && _usuario is null)
            return Respuestas.Error(trama.Comando, CodigosError.NoAutenticado, "Hay que iniciar sesión");

        return trama.Comando switch
        {
            Comandos.Cerrar => Respuestas.Ok(trama.Comando),

            // HandlersAuth.cs
            Comandos.Registro => await RegistroAsync(trama.Lector()),
            Comandos.Login => await LoginAsync(trama.Lector()),
            Comandos.Logout => Logout(),

            // HandlersModelos.cs
            Comandos.AltaModelo => await AltaModeloAsync(trama.Lector()),
            Comandos.ModificarModelo => await ModificarModeloAsync(trama.Lector()),
            Comandos.BajaModelo => await BajaModeloAsync(trama.Lector()),
            Comandos.ListarModelos => await ListarModelosAsync(trama.Lector(), token),

            // HandlersImagenes.cs
            Comandos.SubirImagen => await SubirImagenAsync(trama.Lector(), altaAnterior, token),
            Comandos.DetalleModelo => await DetalleModeloAsync(trama.Lector()),
            Comandos.DescargarImagen => await DescargarImagenAsync(trama.Lector(), token),

            // HandlersReservas.cs
            Comandos.CrearReserva => await CrearReservaAsync(trama.Lector()),
            Comandos.ListarReservas => await ListarReservasAsync(token),
            Comandos.CancelarReserva => await CancelarReservaAsync(trama.Lector()),

            // HandlersHistorial.cs
            Comandos.Historial => await HistorialAsync(token),

            // EsValido ya filtró; llegar acá es un comando nuevo que alguien olvidó rutear.
            _ => NoImplementado(trama.Comando)
        };
    }

    // Lo devuelve cada handler que su dueño todavía no completó.
    private static Trama NoImplementado(int comando) =>
        Respuestas.Error(comando, CodigosError.ErrorInterno, "Comando no implementado");

    // Para lo que ya quedó hecho en la base: si el historial falla, contestar ERR haría que el cliente
    // reintente y, por ejemplo, duplique la reserva. Se pierde la entrada, como con COMPRA en Servidor.
    private async Task RegistrarActividadAsync(TipoActividad tipo, string detalle)
    {
        try
        {
            await _servidor.Actividades.RegistrarAsync(_usuario!, tipo, detalle);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"No se pudo registrar {tipo} de {_usuario}: {ex.Message}");
        }
    }

    private async Task IntentarEnviarAsync(Trama trama, CancellationToken token)
    {
        try { await _protocolo.EnviarTramaAsync(trama, token); } catch (Exception) { }
    }

    public void Cerrar()
    {
        try { _socket.Shutdown(SocketShutdown.Both); } catch (Exception) { }
        try { _socket.Close(); } catch (Exception) { }
    }
}
