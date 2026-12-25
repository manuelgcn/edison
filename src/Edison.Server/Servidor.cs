using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Edison.Contratos;
using Edison.Domain;
using MySqlConnector;

namespace Edison.Server;

// Acepta con AcceptAsync y le da a cada cliente su propio ManejadorCliente con su Task (SR2).
public class Servidor
{
    private readonly Socket _escucha;
    private readonly IPEndPoint _punto;
    private readonly List<ManejadorCliente> _clientes = new();
    private readonly object _lockClientes = new();
    private readonly TimeSpan _esperaReservas;
    private CancellationToken _token;

    // §6.4. Cómo cancelar cada reserva pendiente, y su tarea para esperarla en el cierre.
    private readonly ConcurrentDictionary<int, CancellationTokenSource> _reservasPendientes = new();
    private readonly ConcurrentDictionary<int, Task> _tareasReservas = new();

    // §7.4. Leer la foto de un modelo y encolar su evento van en un solo turno. Si no, con dos handlers sobre
    // el mismo modelo una foto vieja puede encolarse última, o un modelo.modificado después de su
    // modelo.eliminado, y la cola de PublicadorEventos respeta el orden de encolado, no el de los commits.
    // Uno solo para todos los modelos: lo que cubre es un SELECT y un TryWrite.
    private readonly SemaphoreSlim _turnoEventosModelo = new(1, 1);

    // Estado compartido por todos los manejadores, en MySQL.
    public RepositorioModelos Modelos { get; }
    public RepositorioActividades Actividades { get; }
    public RepositorioUsuarios Usuarios { get; }
    public PublicadorEventos Eventos { get; }

    public string CarpetaImagenes { get; }
    public string CarpetaComprobantes { get; }
    public int TamanioMaximoImagen { get; }

    public Servidor(string ip, int puerto, string carpetaImagenes, string carpetaComprobantes,
        int tamanioMaximoImagen, int segundosProcesamientoReservas, BaseDatos baseDatos, PublicadorEventos eventos)
    {
        Eventos = eventos;
        Modelos = new RepositorioModelos(baseDatos);
        Actividades = new RepositorioActividades(baseDatos);
        Usuarios = new RepositorioUsuarios(baseDatos);
        CarpetaImagenes = carpetaImagenes;
        CarpetaComprobantes = carpetaComprobantes;
        TamanioMaximoImagen = tamanioMaximoImagen;
        Directory.CreateDirectory(carpetaImagenes);
        Directory.CreateDirectory(carpetaComprobantes);
        _punto = new IPEndPoint(IPAddress.Parse(ip), puerto);
        _escucha = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        _esperaReservas = TimeSpan.FromSeconds(segundosProcesamientoReservas);
    }

    // Acepta hasta que se cancele el token; recién termina cuando cerraron todos los clientes.
    public async Task IniciarAsync(CancellationToken token)
    {
        _escucha.Bind(_punto);
        _escucha.Listen(100);
        _token = token;
        Console.WriteLine($"Servidor EDISON escuchando en {_punto}. Ctrl+C, docker stop o 'salir' para cerrar.");

        try
        {
            await RetomarPendientesAsync();
            while (!token.IsCancellationRequested)
            {
                try
                {
                    Socket socket = await _escucha.AcceptAsync(token);
                    var manejador = new ManejadorCliente(socket, this);
                    lock (_lockClientes) _clientes.Add(manejador);
                    manejador.Iniciar(token);
                }
                catch (SocketException ex) when (!token.IsCancellationRequested)
                {
                    Console.WriteLine($"Error aceptando: {ex.Message}");
                }
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            await DetenerAsync();
        }
    }

    // CR5, §6.4. Lanza la tarea de una reserva recién creada. Su token cuelga del general, así el
    // cierre también la cancela y la reserva queda pendiente en la base.
    public void ProgramarReserva(Reserva reserva) => ProgramarReserva(reserva, _esperaReservas);

    private void ProgramarReserva(Reserva reserva, TimeSpan espera)
    {
        var cancelacion = CancellationTokenSource.CreateLinkedTokenSource(_token);
        // El token se lee antes de publicar la fuente: otra conexión del mismo usuario puede cancelar
        // (y liberar) la reserva apenas entra al diccionario.
        CancellationToken token = cancelacion.Token;
        _reservasPendientes[reserva.Id] = cancelacion;
        Task tarea = ProcesarReservaAsync(reserva, espera, token);
        _tareasReservas[reserva.Id] = tarea;
        // Si ya terminó (cierre en curso), su finally corrió antes de que se la agregara.
        if (tarea.IsCompleted) _tareasReservas.TryRemove(reserva.Id, out _);
    }

    // CR6, §6.4. Corta la espera de una reserva que se acaba de cancelar en la base. Si su tarea ya
    // estaba procesándola, el UPDATE de ProcesarAsync exige que siga pendiente y no la toca: decide
    // la base. Si ya no estaba en el diccionario (confirmada o rechazada), no hace nada.
    // Termina cuando terminó su tarea: si la confirmó justo antes de la cancelación, así encoló
    // reserva.confirmada y quien cancela publica reserva.cancelada después, en el orden de la base.
    public Task CancelarTareaReservaAsync(int id)
    {
        if (_reservasPendientes.TryRemove(id, out CancellationTokenSource? cancelacion))
        {
            cancelacion.Cancel();
            cancelacion.Dispose();
        }
        // WhenAny no relanza: un error de la tarea no es de esta cancelación.
        return _tareasReservas.TryGetValue(id, out Task? tarea) ? Task.WhenAny(tarea) : Task.CompletedTask;
    }

    // §6.4 punto 5. En orden de id: las vencidas se procesan una por una antes de aceptar clientes, para
    // que una posterior no le gane la última unidad a la primera (si MySQL falla, se reintenta sin
    // pasar a la siguiente). Lo que falta se calcula al llegar a cada una: también vence mientras se
    // procesan las anteriores. Las que no vencieron reciben su tarea con lo que les falta.
    private async Task RetomarPendientesAsync()
    {
        List<(Reserva Reserva, DateTime Creada)> pendientes = await Modelos.ListarPendientesAsync();
        foreach ((Reserva reserva, DateTime creada) in pendientes)
        {
            TimeSpan falta = creada + _esperaReservas - DateTime.Now;
            if (falta > TimeSpan.Zero) ProgramarReserva(reserva, falta);
            else await ProcesarReservaAsync(reserva, TimeSpan.Zero, _token);
        }
        if (pendientes.Count > 0)
            Console.WriteLine($"Reservas pendientes retomadas: {pendientes.Count}.");
    }

    private async Task ProcesarReservaAsync(Reserva reserva, TimeSpan espera, CancellationToken token)
    {
        try
        {
            await Task.Delay(espera, token);

            bool procesada = false;
            Comprobante? comprobante = null;
            while (!procesada)
            {
                // Si MySQL falla, se reintenta al segundo en vez de dejarla pendiente hasta el reinicio.
                try
                {
                    comprobante = await Modelos.ProcesarAsync(reserva);
                    procesada = true;
                }
                catch (MySqlException ex)
                {
                    Console.WriteLine($"No se pudo procesar la reserva {reserva.Id}: {ex.Message}");
                    await Task.Delay(1000, token);
                }
            }

            if (comprobante is not null) await CerrarConfirmadaAsync(comprobante);
        }
        catch (OperationCanceledException) { }
        finally
        {
            // Quien la saca del diccionario es quien la libera, así nadie cancela una ya liberada.
            if (_reservasPendientes.TryRemove(reserva.Id, out CancellationTokenSource? cancelacion))
                cancelacion.Dispose();
            _tareasReservas.TryRemove(reserva.Id, out _);
        }
    }

    // La reserva ya quedó confirmada: si MySQL falla se pierde la entrada del historial.
    private async Task CerrarConfirmadaAsync(Comprobante comprobante)
    {
        var confirmada = new ReservaConfirmada(Guid.NewGuid(), comprobante.IdReserva, comprobante.Usuario,
            comprobante.Modelo, comprobante.Precio, comprobante.Confirmada);
        Eventos.Publicar(RoutingKeys.ReservaConfirmada, confirmada.EventoId, confirmada);
        await PublicarModeloAsync(comprobante.Modelo);
        try
        {
            await Actividades.RegistrarAsync(comprobante.Usuario, TipoActividad.Compra,
                $"{comprobante.Modelo} (reserva {comprobante.IdReserva})");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"No se pudo registrar la compra de la reserva {comprobante.IdReserva}: {ex.Message}");
        }
        await GuardarComprobanteAsync(comprobante);
    }

    // §6.4. Sin token: es chico, y cortarlo en el cierre dejaría un comprobante a medias. Si falla,
    // la reserva sigue confirmada.
    private async Task GuardarComprobanteAsync(Comprobante comprobante)
    {
        try
        {
            await File.WriteAllTextAsync(Path.Combine(CarpetaComprobantes, comprobante.NombreArchivo),
                comprobante.Texto());
        }
        catch (Exception ex)
        {
            Console.WriteLine($"No se pudo guardar el comprobante de la reserva {comprobante.IdReserva}: {ex.Message}");
        }
    }

    // §7.4. Después de cada commit que toca un modelo, incluida la baja, publica su estado en ese momento:
    // modelo.modificado con precio y disponibles, o modelo.eliminado si ya no está. Como cada uno lee
    // después de su commit y en turno, el último evento de un nombre es su estado final, aunque lo den de
    // baja y lo vuelvan a crear en el medio. Si MySQL falla el cambio ya está hecho: se loguea y el
    // catálogo de la web se corrige con el próximo evento del modelo.
    public async Task PublicarModeloAsync(string nombre)
    {
        await _turnoEventosModelo.WaitAsync();
        try
        {
            (Modelo? modelo, int disponibles, _) = await Modelos.ObtenerCopiaAsync(nombre);
            if (modelo is null)
            {
                var eliminado = new ModeloEliminado(Guid.NewGuid(), nombre, DateTime.Now);
                Eventos.Publicar(RoutingKeys.ModeloEliminado, eliminado.EventoId, eliminado);
                return;
            }
            var evento = new ModeloModificado(Guid.NewGuid(), modelo.Nombre, modelo.Precio, disponibles, DateTime.Now);
            Eventos.Publicar(RoutingKeys.ModeloModificado, evento.EventoId, evento);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"No se pudo publicar el cambio del modelo '{nombre}': {ex.Message}");
        }
        finally
        {
            _turnoEventosModelo.Release();
        }
    }

    public void Quitar(ManejadorCliente manejador)
    {
        lock (_lockClientes) _clientes.Remove(manejador);
    }

    private async Task DetenerAsync()
    {
        try { _escucha.Close(); } catch (Exception) { }
        // El token general ya las canceló: solo se espera a las que estaban en medio de MySQL.
        await Task.WhenAll(_tareasReservas.Values);

        ManejadorCliente[] activos;
        lock (_lockClientes) activos = _clientes.ToArray();

        foreach (ManejadorCliente manejador in activos) manejador.Cerrar();

        await Task.WhenAll(activos.Select(manejador => manejador.Tarea));
    }
}
