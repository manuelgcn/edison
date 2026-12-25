using Edison.Contratos;
using Edison.Domain;
using MySqlConnector;

namespace Edison.Pagos;

// Tabla pagos de edison_pagos (§7.6), con SQL parametrizado y sin ORM (§6.1). Como en los repositorios
// del servidor, cada operación abre su conexión del pool y la cierra.
public class RepositorioPagos
{
    private const string Columnas =
        "SELECT id, reserva_id, usuario, monto, estado, webhook_url, fecha_creacion, fecha_procesado FROM pagos";

    private readonly BaseDatos _baseDatos;

    public RepositorioPagos(BaseDatos baseDatos)
    {
        _baseDatos = baseDatos;
    }

    // SGP1. Queda pendiente y sin monto: el id hace falta para pedirle al servidor que lo asocie a la
    // reserva. Devuelve el pago con la misma fecha que guarda MySQL, así el controller no hace otro SELECT.
    // fecha_creacion es DATETIME sin fracción: se trunca al segundo y el constructor con ticks deja
    // Kind = Unspecified, para que el 201 no lleve offset y coincida con lo que devuelve un GET.
    public async Task<Pago> AgregarAsync(int reservaId, string usuario, string? webhookUrl)
    {
        DateTime ahora = new(DateTime.Now.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond);
        await using MySqlConnection conexion = await _baseDatos.AbrirAsync();
        await using var comando = new MySqlCommand(
            "INSERT INTO pagos (reserva_id, usuario, estado, webhook_url, fecha_creacion) " +
            "VALUES (@reserva, @usuario, 'Pendiente', @webhook, @ahora)", conexion);
        comando.Parameters.AddWithValue("@reserva", reservaId);
        comando.Parameters.AddWithValue("@usuario", usuario);
        comando.Parameters.AddWithValue("@webhook", webhookUrl);
        comando.Parameters.AddWithValue("@ahora", ahora);
        await comando.ExecuteNonQueryAsync();
        int id = (int)comando.LastInsertedId;
        return new Pago(id, reservaId, usuario, null, EstadoPago.Pendiente, webhookUrl, ahora, null);
    }

    // SGP1. El precio congelado que devolvió AsociarPago. false si el pago ya no existe.
    public async Task<bool> FijarMontoAsync(int id, long monto)
    {
        await using MySqlConnection conexion = await _baseDatos.AbrirAsync();
        await using var comando = new MySqlCommand("UPDATE pagos SET monto = @monto WHERE id = @id", conexion);
        comando.Parameters.AddWithValue("@monto", monto);
        comando.Parameters.AddWithValue("@id", id);
        return await comando.ExecuteNonQueryAsync() == 1;
    }

    // SGP1. El servidor no lo asoció (reserva inexistente, ajena, sin confirmar o ya con pago): no fue un pago.
    public async Task EliminarAsync(int id)
    {
        await using MySqlConnection conexion = await _baseDatos.AbrirAsync();
        await using var comando = new MySqlCommand("DELETE FROM pagos WHERE id = @id", conexion);
        comando.Parameters.AddWithValue("@id", id);
        await comando.ExecuteNonQueryAsync();
    }

    // SGP3.
    public async Task<Pago?> ObtenerAsync(int id)
    {
        List<Pago> pagos = await ListarAsync("id = @valor", id);
        return pagos.Count == 0 ? null : pagos[0];
    }

    // SGP3.
    public Task<List<Pago>> ListarPorReservaAsync(int reservaId) => ListarAsync("reserva_id = @valor", reservaId);

    // CWP4: los pagos del usuario autenticado en la web.
    public Task<List<Pago>> ListarPorUsuarioAsync(string usuario) => ListarAsync("usuario = @valor", usuario);

    // SGP3: sin filtro, toda la colección. El filtro del query string es opcional, como los de
    // estadísticas.
    public Task<List<Pago>> ListarTodosAsync() => ListarAsync(null, null);

    // SGP2. Un solo UPDATE condicionado, como la confirmación de reservas (§6.4): si llegan dos
    // procesamientos del mismo pago, la base deja pasar uno. false si no existe, ya se procesó o
    // todavía no tiene monto (el servidor no terminó de asociarlo). ahora lo pasa el controller, así la
    // respuesta lleva la misma fecha_procesado que un GET posterior.
    public async Task<bool> ProcesarAsync(int id, EstadoPago resultado, DateTime ahora)
    {
        if (resultado == EstadoPago.Pendiente)
            throw new ArgumentException("Un pago se procesa como acreditado o rechazado", nameof(resultado));

        await using MySqlConnection conexion = await _baseDatos.AbrirAsync();
        await using var comando = new MySqlCommand(
            "UPDATE pagos SET estado = @estado, fecha_procesado = @ahora " +
            "WHERE id = @id AND estado = 'Pendiente' AND monto IS NOT NULL", conexion);
        comando.Parameters.AddWithValue("@estado", resultado.ToString());
        comando.Parameters.AddWithValue("@ahora", ahora);
        comando.Parameters.AddWithValue("@id", id);
        return await comando.ExecuteNonQueryAsync() == 1;
    }

    // filtro es siempre una constante de esta clase o null; el valor va como parámetro. Sin filtro no
    // se agrega WHERE y se listan todos los pagos.
    private async Task<List<Pago>> ListarAsync(string? filtro, object? valor)
    {
        await using MySqlConnection conexion = await _baseDatos.AbrirAsync();
        string where = filtro is null ? "" : $" WHERE {filtro}";
        await using var comando = new MySqlCommand($"{Columnas}{where} ORDER BY id", conexion);
        if (filtro is not null)
            comando.Parameters.AddWithValue("@valor", valor!);
        var pagos = new List<Pago>();
        await using MySqlDataReader lector = await comando.ExecuteReaderAsync();
        while (await lector.ReadAsync())
            pagos.Add(new Pago(lector.GetInt32(0), lector.GetInt32(1), lector.GetString(2),
                lector.IsDBNull(3) ? null : lector.GetInt64(3), Enum.Parse<EstadoPago>(lector.GetString(4)),
                lector.IsDBNull(5) ? null : lector.GetString(5), lector.GetDateTime(6),
                lector.IsDBNull(7) ? null : lector.GetDateTime(7)));
        return pagos;
    }
}
