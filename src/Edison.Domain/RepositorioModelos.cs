using System.Data;
using MySqlConnector;

namespace Edison.Domain;

// Tablas modelos y reservas de init.sql. Las reglas que cruzan las dos (reservar mira el stock, la
// baja mira las reservas) van en una transacción que empieza con SELECT … FOR UPDATE sobre la fila
// del modelo: eso serializa todo lo que toca el mismo modelo, como antes el lock (decisiones §6.1).
// READ COMMITTED para que las cuentas que siguen al FOR UPDATE vean lo que commiteó quien tenía la
// fila antes; en REPEATABLE READ podrían leer una foto vieja.
public class RepositorioModelos
{
    // VARCHAR(255) de modelos.nombre en init.sql.
    public const int LargoMaximoNombre = 255;

    // En bytes UTF-8: lo que deja libre la respuesta de DetalleModelo (21) en los 9999 de una trama
    // con nombre y creador en su peor caso (255 caracteres de 3 bytes) y los enteros de 10 dígitos.
    public const int BytesMaximoDescripcion = 8378;

    // Disponibles = stock − (confirmadas + vendidas); activas = pendientes + confirmadas + vendidas. Sobre
    // la fila m de modelos. Una vendida ocupa su unidad para siempre y no deja dar de baja el modelo.
    private const string Disponibles =
        "m.stock - (SELECT COUNT(*) FROM reservas r WHERE r.modelo = m.nombre AND r.estado IN ('Confirmada', 'Vendida'))";
    private const string Activas =
        "(SELECT COUNT(*) FROM reservas r WHERE r.modelo = m.nombre AND r.estado IN ('Pendiente', 'Confirmada', 'Vendida'))";
    private const string Columnas = "m.nombre, m.descripcion, m.precio, m.fecha_entrega, m.stock, m.creador, m.imagen";

    private readonly BaseDatos _baseDatos;

    public RepositorioModelos(BaseDatos baseDatos)
    {
        _baseDatos = baseDatos;
    }

    // La clave primaria resuelve dos altas simultáneas del mismo nombre: el segundo INSERT falla.
    public async Task<bool> AgregarAsync(Modelo modelo)
    {
        ArgumentNullException.ThrowIfNull(modelo);

        await using MySqlConnection conexion = await _baseDatos.AbrirAsync();
        await using var comando = new MySqlCommand(
            "INSERT INTO modelos (nombre, creador, descripcion, precio, fecha_entrega, stock, imagen) " +
            "VALUES (@nombre, @creador, @descripcion, @precio, @entrega, @stock, @imagen)", conexion);
        comando.Parameters.AddWithValue("@nombre", modelo.Nombre);
        comando.Parameters.AddWithValue("@creador", modelo.Creador);
        comando.Parameters.AddWithValue("@descripcion", modelo.Descripcion);
        comando.Parameters.AddWithValue("@precio", modelo.Precio);
        comando.Parameters.AddWithValue("@entrega", modelo.FechaEntrega.Date);
        comando.Parameters.AddWithValue("@stock", modelo.Stock);
        comando.Parameters.AddWithValue("@imagen", modelo.Imagen);
        try
        {
            await comando.ExecuteNonQueryAsync();
            return true;
        }
        catch (MySqlException ex) when (ex.ErrorCode == MySqlErrorCode.DuplicateKeyEntry)
        {
            return false;
        }
    }

    // Una sola sentencia: el modelo y sus cuentas salen de la misma foto.
    public async Task<(Modelo? Modelo, int Disponibles, int Reservadas)> ObtenerCopiaAsync(string nombre)
    {
        await using MySqlConnection conexion = await _baseDatos.AbrirAsync();
        await using var comando = new MySqlCommand(
            $"SELECT {Columnas}, {Disponibles}, {Activas} FROM modelos m WHERE m.nombre = @nombre", conexion);
        comando.Parameters.AddWithValue("@nombre", nombre);

        await using MySqlDataReader lector = await comando.ExecuteReaderAsync();
        if (!await lector.ReadAsync())
            return (null, 0, 0);
        return (LeerModelo(lector), lector.GetInt32(7), lector.GetInt32(8));
    }

    // CR7. Foto del catálogo en una sentencia; quien llama filtra y ordena afuera.
    public async Task<List<(Modelo Modelo, int Disponibles)>> ListarAsync()
    {
        await using MySqlConnection conexion = await _baseDatos.AbrirAsync();
        await using var comando = new MySqlCommand($"SELECT {Columnas}, {Disponibles} FROM modelos m", conexion);

        var modelos = new List<(Modelo, int)>();
        await using MySqlDataReader lector = await comando.ExecuteReaderAsync();
        while (await lector.ReadAsync())
            modelos.Add((LeerModelo(lector), lector.GetInt32(7)));
        return modelos;
    }

    // Cambiada en false si el modelo ya no está o no es de creador (lo dieron de baja mientras se subía
    // la imagen, y otro pudo dar de alta uno con el mismo nombre). En Anterior queda la imagen
    // reemplazada, para que quien llama la borre del disco. El FOR UPDATE evita que dos subidas
    // simultáneas lean la misma Anterior y una imagen quede huérfana.
    public async Task<(bool Cambiada, string? Anterior)> CambiarImagenAsync(string nombre, string creador, string imagen)
    {
        await using MySqlConnection conexion = await _baseDatos.AbrirAsync();
        await using MySqlTransaction transaccion = await conexion.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        await using var bloqueo = new MySqlCommand(
            "SELECT imagen FROM modelos WHERE nombre = @nombre AND creador = @creador FOR UPDATE", conexion, transaccion);
        bloqueo.Parameters.AddWithValue("@nombre", nombre);
        bloqueo.Parameters.AddWithValue("@creador", creador);
        object? anterior = await bloqueo.ExecuteScalarAsync();
        if (anterior is null)
            return (false, null);

        await using var cambio = new MySqlCommand(
            "UPDATE modelos SET imagen = @imagen WHERE nombre = @nombre", conexion, transaccion);
        cambio.Parameters.AddWithValue("@imagen", imagen);
        cambio.Parameters.AddWithValue("@nombre", nombre);
        await cambio.ExecuteNonQueryAsync();
        await transaccion.CommitAsync();
        return (true, anterior as string);  // DBNull: no tenía imagen.
    }

    // CR3. null deja el campo como está. Las dos reglas (quedan disponibles, el stock nuevo supera a
    // las reservas activas) se miran con la fila del modelo bloqueada, para que una reserva confirmada
    // entre el chequeo y la escritura no las invalide. Como QuitarAsync, exige que siga siendo de creador.
    public async Task<ResultadoModificacion> ModificarAsync(string nombre, string creador, string? descripcion,
        int? precio, DateTime? entrega, int? stock)
    {
        await using MySqlConnection conexion = await _baseDatos.AbrirAsync();
        await using MySqlTransaction transaccion = await conexion.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        (int Disponibles, int Activas)? cuentas = await BloquearAsync(conexion, transaccion, nombre, creador);
        if (cuentas is null)
            return ResultadoModificacion.NoExiste;
        if (cuentas.Value.Disponibles <= 0)
            return ResultadoModificacion.SinDisponibles;
        if (stock is not null && stock <= cuentas.Value.Activas)
            return ResultadoModificacion.StockMenorAReservas;

        await using var cambio = new MySqlCommand(
            "UPDATE modelos SET descripcion = COALESCE(@descripcion, descripcion), " +
            "precio = COALESCE(@precio, precio), fecha_entrega = COALESCE(@entrega, fecha_entrega), " +
            "stock = COALESCE(@stock, stock) WHERE nombre = @nombre", conexion, transaccion);
        cambio.Parameters.AddWithValue("@descripcion", descripcion);
        cambio.Parameters.AddWithValue("@precio", precio);
        cambio.Parameters.AddWithValue("@entrega", entrega?.Date);
        cambio.Parameters.AddWithValue("@stock", stock);
        cambio.Parameters.AddWithValue("@nombre", nombre);
        await cambio.ExecuteNonQueryAsync();
        await transaccion.CommitAsync();
        return ResultadoModificacion.Ok;
    }

    // Solo si sigue siendo de creador: si otro lo dio de baja y lo volvió a crear desde que quien
    // llama lo consultó, no se borra el modelo ajeno. En Imagen queda la del modelo quitado para
    // borrarla del disco. Las reservas activas se cuentan con la fila bloqueada, así no se cuela una
    // reserva entre el chequeo y el DELETE.
    public async Task<(bool Quitado, string? Imagen, bool TieneReservasActivas)> QuitarAsync(string nombre,
        string creador)
    {
        await using MySqlConnection conexion = await _baseDatos.AbrirAsync();
        await using MySqlTransaction transaccion = await conexion.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        (int Disponibles, int Activas)? cuentas = await BloquearAsync(conexion, transaccion, nombre, creador);
        if (cuentas is null)
            return (false, null, false);
        if (cuentas.Value.Activas > 0)
            return (false, null, true);

        await using var imagen = new MySqlCommand(
            "SELECT imagen FROM modelos WHERE nombre = @nombre", conexion, transaccion);
        imagen.Parameters.AddWithValue("@nombre", nombre);
        string? archivo = await imagen.ExecuteScalarAsync() as string;

        await using var baja = new MySqlCommand("DELETE FROM modelos WHERE nombre = @nombre", conexion, transaccion);
        baja.Parameters.AddWithValue("@nombre", nombre);
        await baja.ExecuteNonQueryAsync();
        await transaccion.CommitAsync();
        return (true, archivo, false);
    }

    // CR5. La reserva nace pendiente y no descuenta stock; solo se rechaza de entrada si ya no quedan
    // unidades. Reserva null si no se creó: Existe distingue modelo inexistente de modelo sin unidades.
    // Con la fila bloqueada, para que una baja no deje una reserva activa de un modelo borrado. El
    // INSERT … SELECT copia el precio de esa misma fila bloqueada: queda congelado en la reserva (SP1).
    public async Task<(Reserva? Reserva, bool Existe)> ReservarAsync(string nombreModelo, string usuario)
    {
        await using MySqlConnection conexion = await _baseDatos.AbrirAsync();
        await using MySqlTransaction transaccion = await conexion.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        await using var bloqueo = new MySqlCommand(
            "SELECT nombre FROM modelos WHERE nombre = @nombre FOR UPDATE", conexion, transaccion);
        bloqueo.Parameters.AddWithValue("@nombre", nombreModelo);
        // El nombre como quedó registrado, no como lo escribió el cliente: así sale en el historial.
        if (await bloqueo.ExecuteScalarAsync() is not string nombre)
            return (null, false);
        if (await DisponiblesAsync(conexion, transaccion, nombre) <= 0)
            return (null, true);

        DateTime ahora = DateTime.Now;
        await using var alta = new MySqlCommand(
            "INSERT INTO reservas (usuario, modelo, precio, estado, fecha_creacion, ultima_actualizacion) " +
            "SELECT @usuario, nombre, precio, 'Pendiente', @ahora, @ahora FROM modelos WHERE nombre = @modelo",
            conexion, transaccion);
        alta.Parameters.AddWithValue("@usuario", usuario);
        alta.Parameters.AddWithValue("@modelo", nombre);
        alta.Parameters.AddWithValue("@ahora", ahora);
        await alta.ExecuteNonQueryAsync();
        await transaccion.CommitAsync();
        return (new Reserva((int)alta.LastInsertedId, usuario, nombre), true);
    }

    // CR9. En orden de creación.
    public async Task<List<(int Id, string Modelo, EstadoReserva Estado, DateTime Creada, DateTime Actualizada)>>
        ListarReservasDeAsync(string usuario)
    {
        await using MySqlConnection conexion = await _baseDatos.AbrirAsync();
        await using var comando = new MySqlCommand(
            "SELECT id, modelo, estado, fecha_creacion, ultima_actualizacion FROM reservas " +
            "WHERE usuario = @usuario ORDER BY id", conexion);
        comando.Parameters.AddWithValue("@usuario", usuario);

        var reservas = new List<(int, string, EstadoReserva, DateTime, DateTime)>();
        await using MySqlDataReader lector = await comando.ExecuteReaderAsync();
        while (await lector.ReadAsync())
            reservas.Add((lector.GetInt32(0), lector.GetString(1), Enum.Parse<EstadoReserva>(lector.GetString(2)),
                lector.GetDateTime(3), lector.GetDateTime(4)));
        return reservas;
    }

    // §6.4. Las que siguen pendientes al arrancar, con su creación para calcular lo que les falta.
    public async Task<List<(Reserva Reserva, DateTime Creada)>> ListarPendientesAsync()
    {
        await using MySqlConnection conexion = await _baseDatos.AbrirAsync();
        await using var consulta = new MySqlCommand(
            "SELECT id, usuario, modelo, fecha_creacion FROM reservas WHERE estado = 'Pendiente' ORDER BY id",
            conexion);
        var pendientes = new List<(Reserva, DateTime)>();
        await using MySqlDataReader lector = await consulta.ExecuteReaderAsync();
        while (await lector.ReadAsync())
            pendientes.Add((new Reserva(lector.GetInt32(0), lector.GetString(1), lector.GetString(2)),
                lector.GetDateTime(3)));
        return pendientes;
    }

    // CR5. La tarea de una reserva, cuando vence su espera.
    public async Task<Comprobante?> ProcesarAsync(Reserva reserva)
    {
        await using MySqlConnection conexion = await _baseDatos.AbrirAsync();
        return await ProcesarAsync(conexion, reserva);
    }

    // El comprobante si la confirmó; null si la rechazó o si una cancelación le ganó.
    private static async Task<Comprobante?> ProcesarAsync(MySqlConnection conexion, Reserva reserva)
    {
        await using MySqlTransaction transaccion = await conexion.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        await using var bloqueo = new MySqlCommand(
            "SELECT nombre FROM modelos WHERE nombre = @nombre FOR UPDATE", conexion, transaccion);
        bloqueo.Parameters.AddWithValue("@nombre", reserva.Modelo);
        bool confirmar = await bloqueo.ExecuteScalarAsync() is not null &&
                         await DisponiblesAsync(conexion, transaccion, reserva.Modelo) > 0;

        await using var cambio = new MySqlCommand(
            "UPDATE reservas SET estado = @estado, ultima_actualizacion = @ahora " +
            "WHERE id = @id AND estado = 'Pendiente'", conexion, transaccion);
        cambio.Parameters.AddWithValue("@estado",
            (confirmar ? EstadoReserva.Confirmada : EstadoReserva.Rechazada).ToString());
        cambio.Parameters.AddWithValue("@ahora", DateTime.Now);
        cambio.Parameters.AddWithValue("@id", reserva.Id);
        int cambiadas = await cambio.ExecuteNonQueryAsync();

        Comprobante? comprobante = null;
        if (confirmar && cambiadas == 1)
        {
            // El precio es el congelado al reservar (SP1); la entrega, la del modelo con su fila todavía
            // bloqueada. Las fechas salen de la base porque DATETIME redondea los milisegundos de DateTime.Now.
            await using var datos = new MySqlCommand(
                "SELECT r.precio, m.fecha_entrega, r.fecha_creacion, r.ultima_actualizacion FROM reservas r " +
                "JOIN modelos m ON m.nombre = r.modelo WHERE r.id = @id", conexion, transaccion);
            datos.Parameters.AddWithValue("@id", reserva.Id);
            await using MySqlDataReader lector = await datos.ExecuteReaderAsync();
            await lector.ReadAsync();
            comprobante = new Comprobante(reserva.Id, reserva.Usuario, reserva.Modelo, lector.GetInt32(0),
                lector.GetDateTime(1), lector.GetDateTime(2), lector.GetDateTime(3));
        }
        await transaccion.CommitAsync();
        return comprobante;
    }

    // CR6. El UPDATE exige que siga activa y sin pago asociado (SP1): si su tarea la rechazó o se le asoció
    // un pago entre la consulta y el cambio, afecta 0 filas y la carrera la decide la base (§7.3).
    // Cancelar una confirmada libera la unidad sola, porque los disponibles cuentan las confirmadas y las
    // vendidas; una vendida no se cancela. En Modelo y Precio (el congelado) quedan los datos para el
    // historial y el evento reserva.cancelada.
    public async Task<(ResultadoCancelacion Resultado, string? Modelo, int Precio)> CancelarAsync(int id, string usuario)
    {
        await using MySqlConnection conexion = await _baseDatos.AbrirAsync();
        string duenio, modelo;
        int precio;
        await using (var consulta = new MySqlCommand(
            "SELECT usuario, modelo, precio FROM reservas WHERE id = @id", conexion))
        {
            consulta.Parameters.AddWithValue("@id", id);
            await using MySqlDataReader lector = await consulta.ExecuteReaderAsync();
            if (!await lector.ReadAsync())
                return (ResultadoCancelacion.NoExiste, null, 0);
            duenio = lector.GetString(0);
            modelo = lector.GetString(1);
            precio = lector.GetInt32(2);
        }
        if (duenio != usuario)
            return (ResultadoCancelacion.NoEsDuenio, null, 0);

        await using var cambio = new MySqlCommand(
            "UPDATE reservas SET estado = 'Cancelada', ultima_actualizacion = @ahora " +
            "WHERE id = @id AND estado IN ('Pendiente', 'Confirmada') AND pago_id IS NULL", conexion);
        cambio.Parameters.AddWithValue("@ahora", DateTime.Now);
        cambio.Parameters.AddWithValue("@id", id);
        if (await cambio.ExecuteNonQueryAsync() == 1)
            return (ResultadoCancelacion.Ok, modelo, precio);

        // Solo para elegir el error: una vendida también tiene pago, pero esa ya no es cancelable.
        await using var conPago = new MySqlCommand(
            "SELECT COUNT(*) FROM reservas WHERE id = @id AND estado = 'Confirmada' AND pago_id IS NOT NULL",
            conexion);
        conPago.Parameters.AddWithValue("@id", id);
        return ((long)(await conPago.ExecuteScalarAsync())! > 0
            ? ResultadoCancelacion.TienePago : ResultadoCancelacion.NoCancelable, null, 0);
    }

    // gRPC ReservasConfirmadas: las que el usuario puede pagar o ya tiene en pago, con el precio congelado.
    public async Task<List<(int Id, string Modelo, int Precio, bool TienePago)>> ListarConfirmadasDeAsync(
        string usuario)
    {
        await using MySqlConnection conexion = await _baseDatos.AbrirAsync();
        await using var comando = new MySqlCommand(
            "SELECT id, modelo, precio, pago_id IS NOT NULL FROM reservas " +
            "WHERE usuario = @usuario AND estado = 'Confirmada' ORDER BY id", conexion);
        comando.Parameters.AddWithValue("@usuario", usuario);

        var reservas = new List<(int, string, int, bool)>();
        await using MySqlDataReader lector = await comando.ExecuteReaderAsync();
        while (await lector.ReadAsync())
            reservas.Add((lector.GetInt32(0), lector.GetString(1), lector.GetInt32(2), lector.GetBoolean(3)));
        return reservas;
    }

    // gRPC ExisteReserva (SGP3): GET /reservas/{id}/pagos devuelve 404 si la reserva no existe. Las
    // reservas no se borran, así que la fila está o el id nunca existió. No mira el estado: una
    // cancelada o rechazada también existe y puede tener pagos (un pago rechazado libera la reserva).
    public async Task<bool> ExisteReservaAsync(int reservaId)
    {
        await using MySqlConnection conexion = await _baseDatos.AbrirAsync();
        await using var comando = new MySqlCommand("SELECT 1 FROM reservas WHERE id = @id", conexion);
        comando.Parameters.AddWithValue("@id", reservaId);
        return await comando.ExecuteScalarAsync() is not null;
    }

    // SGP1, SP1 y CWP4 en un solo UPDATE (§7.3): la carrera con CancelarAsync la decide la base, porque
    // los dos exigen pago_id IS NULL. Si no cambió nada, el SELECT solo elige el error. En Monto, el
    // precio congelado.
    public async Task<(ResultadoAsociacion Resultado, int Monto)> AsociarPagoAsync(int reservaId, string usuario,
        int pagoId)
    {
        await using MySqlConnection conexion = await _baseDatos.AbrirAsync();
        await using var cambio = new MySqlCommand(
            "UPDATE reservas SET pago_id = @pago WHERE id = @id AND usuario = @usuario " +
            "AND estado = 'Confirmada' AND pago_id IS NULL", conexion);
        cambio.Parameters.AddWithValue("@pago", pagoId);
        cambio.Parameters.AddWithValue("@id", reservaId);
        cambio.Parameters.AddWithValue("@usuario", usuario);
        int cambiadas = await cambio.ExecuteNonQueryAsync();

        // El precio no cambia después de reservar, así que leerlo aparte no compite con nadie.
        await using var precio = new MySqlCommand(
            "SELECT precio FROM reservas WHERE id = @id AND usuario = @usuario", conexion);
        precio.Parameters.AddWithValue("@id", reservaId);
        precio.Parameters.AddWithValue("@usuario", usuario);
        if (await precio.ExecuteScalarAsync() is not int monto)
            return (ResultadoAsociacion.NoExiste, 0);
        return (cambiadas == 1 ? ResultadoAsociacion.Ok : ResultadoAsociacion.NoAsociable, monto);
    }

    // Pago rechazado (§7.3): la reserva vuelve a poder pagarse o cancelarse. Solo si sigue asociada a
    // ese pago: false si es de otro pago, si ya no tenía o si ya se vendió.
    public async Task<bool> LiberarPagoAsync(int reservaId, int pagoId)
    {
        await using MySqlConnection conexion = await _baseDatos.AbrirAsync();
        await using var cambio = new MySqlCommand(
            "UPDATE reservas SET pago_id = NULL WHERE id = @id AND pago_id = @pago AND estado = 'Confirmada'",
            conexion);
        cambio.Parameters.AddWithValue("@id", reservaId);
        cambio.Parameters.AddWithValue("@pago", pagoId);
        return await cambio.ExecuteNonQueryAsync() == 1;
    }

    // SP3 (§7.4). La reserva confirmada con ese pago pasa a Vendida y se registra su venta, en una
    // transacción. Con un pago repetido (at-least-once) el UPDATE ya no cambia nada y se devuelve la venta
    // que estaba, para volver a publicarla: así no se pierde si el servidor cayó entre el commit y la
    // publicación, y los consumidores toleran duplicados. null si la reserva no tiene ese pago.
    public async Task<Venta?> RegistrarVentaAsync(int reservaId, int pagoId)
    {
        await using MySqlConnection conexion = await _baseDatos.AbrirAsync();
        DateTime ahora = DateTime.Now;
        await using (MySqlTransaction transaccion = await conexion.BeginTransactionAsync(IsolationLevel.ReadCommitted))
        {
            await using var vender = new MySqlCommand(
                "UPDATE reservas SET estado = 'Vendida', ultima_actualizacion = @ahora " +
                "WHERE id = @reserva AND pago_id = @pago AND estado = 'Confirmada'", conexion, transaccion);
            vender.Parameters.AddWithValue("@ahora", ahora);
            vender.Parameters.AddWithValue("@reserva", reservaId);
            vender.Parameters.AddWithValue("@pago", pagoId);
            if (await vender.ExecuteNonQueryAsync() == 1)
            {
                // El monto es el precio congelado al reservar (SP1), el mismo que cobró pagos.
                await using var venta = new MySqlCommand(
                    "INSERT INTO ventas (reserva_id, pago_id, monto, fecha) " +
                    "SELECT id, pago_id, precio, @ahora FROM reservas WHERE id = @reserva", conexion, transaccion);
                venta.Parameters.AddWithValue("@ahora", ahora);
                venta.Parameters.AddWithValue("@reserva", reservaId);
                await venta.ExecuteNonQueryAsync();
                await transaccion.CommitAsync();
            }
        }

        // El modelo sigue estando: una vendida cuenta como activa, y con activas no hay baja.
        await using var consulta = new MySqlCommand(
            "SELECT v.id, r.usuario, r.modelo, m.descripcion, m.fecha_entrega, v.monto, v.fecha FROM ventas v " +
            "JOIN reservas r ON r.id = v.reserva_id JOIN modelos m ON m.nombre = r.modelo " +
            "WHERE v.reserva_id = @reserva AND v.pago_id = @pago", conexion);
        consulta.Parameters.AddWithValue("@reserva", reservaId);
        consulta.Parameters.AddWithValue("@pago", pagoId);
        await using MySqlDataReader lector = await consulta.ExecuteReaderAsync();
        if (!await lector.ReadAsync())
            return null;
        return new Venta(lector.GetInt32(0), reservaId, pagoId, lector.GetString(1), lector.GetString(2),
            lector.GetString(3), lector.GetDateTime(4), lector.GetInt64(5), lector.GetDateTime(6));
    }

    // Bloquea la fila del modelo si es de creador y devuelve sus cuentas; null si no está o es de otro.
    // El FOR UPDATE va primero, antes de contar.
    private static async Task<(int Disponibles, int Activas)?> BloquearAsync(MySqlConnection conexion,
        MySqlTransaction transaccion, string nombre, string creador)
    {
        await using var bloqueo = new MySqlCommand(
            "SELECT creador FROM modelos WHERE nombre = @nombre FOR UPDATE", conexion, transaccion);
        bloqueo.Parameters.AddWithValue("@nombre", nombre);
        // Exacto, como antes: el creador guardado es el nombre de la sesión que lo dio de alta.
        if (await bloqueo.ExecuteScalarAsync() is not string duenio || duenio != creador)
            return null;

        await using var cuentas = new MySqlCommand(
            $"SELECT {Disponibles}, {Activas} FROM modelos m WHERE m.nombre = @nombre", conexion, transaccion);
        cuentas.Parameters.AddWithValue("@nombre", nombre);
        await using MySqlDataReader lector = await cuentas.ExecuteReaderAsync();
        await lector.ReadAsync();
        return (lector.GetInt32(0), lector.GetInt32(1));
    }

    private static async Task<int> DisponiblesAsync(MySqlConnection conexion, MySqlTransaction transaccion,
        string nombre)
    {
        await using var comando = new MySqlCommand(
            $"SELECT {Disponibles} FROM modelos m WHERE m.nombre = @nombre", conexion, transaccion);
        comando.Parameters.AddWithValue("@nombre", nombre);
        return Convert.ToInt32(await comando.ExecuteScalarAsync());
    }

    private static Modelo LeerModelo(MySqlDataReader lector) =>
        new(lector.GetString(0), lector.GetString(1), lector.GetInt32(2), lector.GetDateTime(3), lector.GetInt32(4),
            lector.GetString(5)) { Imagen = lector.IsDBNull(6) ? null : lector.GetString(6) };
}

public enum ResultadoModificacion { Ok, NoExiste, SinDisponibles, StockMenorAReservas }

public enum ResultadoCancelacion { Ok, NoExiste, NoEsDuenio, NoCancelable, TienePago }

public enum ResultadoAsociacion { Ok, NoExiste, NoAsociable }
