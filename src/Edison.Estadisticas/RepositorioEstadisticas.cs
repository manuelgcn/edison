using System.Data;
using Edison.Contratos;
using Edison.Domain;
using MySqlConnector;

namespace Edison.Estadisticas;

// Base edison_estadisticas (decisiones §7.6), con SQL parametrizado y sin ORM (§6.1). No guarda contadores:
// guarda cada reserva y cada venta que contó, y las cuentas salen de un COUNT. Así un evento repetido
// (RabbitMQ entrega at-least-once) choca con la PK y no suma dos veces.
public class RepositorioEstadisticas
{
    private readonly BaseDatos _baseDatos;

    public RepositorioEstadisticas(BaseDatos baseDatos)
    {
        _baseDatos = baseDatos;
    }

    // reserva.confirmada. Si ya estaba (evento repetido, o una cancelación que llegó antes), no cambia nada. Con
    // ON DUPLICATE KEY UPDATE y no INSERT IGNORE: IGNORE también se tragaría un dato truncado o un CHECK que
    // falla; así solo se ignora la PK repetida. Una reserva cancelada nunca vuelve a confirmarse, así que no hay que "descancelarla".
    public async Task RegistrarConfirmadaAsync(ReservaConfirmada evento)
    {
        await using MySqlConnection conexion = await _baseDatos.AbrirAsync();
        await using var comando = new MySqlCommand(
            "INSERT INTO reservas (reserva_id, modelo, cancelada) VALUES (@reserva, @modelo, FALSE) " +
            "ON DUPLICATE KEY UPDATE reserva_id = reserva_id",
            conexion);
        comando.Parameters.AddWithValue("@reserva", evento.ReservaId);
        comando.Parameters.AddWithValue("@modelo", evento.Modelo);
        await comando.ExecuteNonQueryAsync();
    }

    // reserva.cancelada. La fila queda marcada en vez de borrarse: si después llega repetido el
    // reserva.confirmada de esa misma reserva (un reintento), el insert de la confirmación no la vuelve a contar.
    // Si nunca había contado (confirmada antes del Ob3, §7.2), queda la marca y no resta nada.
    public async Task RegistrarCanceladaAsync(ReservaCancelada evento)
    {
        await using MySqlConnection conexion = await _baseDatos.AbrirAsync();
        await using var comando = new MySqlCommand(
            "INSERT INTO reservas (reserva_id, modelo, cancelada) VALUES (@reserva, @modelo, TRUE) " +
            "ON DUPLICATE KEY UPDATE cancelada = TRUE", conexion);
        comando.Parameters.AddWithValue("@reserva", evento.ReservaId);
        comando.Parameters.AddWithValue("@modelo", evento.Modelo);
        await comando.ExecuteNonQueryAsync();
    }

    // venta.registrada. La PK venta_id hace que el reenvío de la misma venta (SP3 la republica si el
    // servidor cayó antes del ack) no la cuente dos veces.
    public async Task RegistrarVentaAsync(VentaRegistrada evento)
    {
        await using MySqlConnection conexion = await _baseDatos.AbrirAsync();
        await using var comando = new MySqlCommand(
            "INSERT INTO ventas (venta_id, reserva_id, modelo, monto, fecha) " +
            "VALUES (@venta, @reserva, @modelo, @monto, @fecha) ON DUPLICATE KEY UPDATE venta_id = venta_id",
            conexion);
        comando.Parameters.AddWithValue("@venta", evento.VentaId);
        comando.Parameters.AddWithValue("@reserva", evento.ReservaId);
        comando.Parameters.AddWithValue("@modelo", evento.Modelo);
        comando.Parameters.AddWithValue("@monto", evento.Monto);
        comando.Parameters.AddWithValue("@fecha", evento.Fecha);
        await comando.ExecuteNonQueryAsync();
    }

    // SUM de un BIGINT da DECIMAL en MySQL: los CAST AS SIGNED lo vuelven a entero para leerlo con GetInt64.

    // SEC1. Un modelo sin eventos da todo en cero: estadísticas no conoce el catálogo, solo lo que le llegó.
    public async Task<EstadisticasModelo> ObtenerModeloAsync(string modelo)
    {
        await using MySqlConnection conexion = await _baseDatos.AbrirAsync();
        await using var comando = new MySqlCommand(
            "SELECT (SELECT COUNT(*) FROM reservas WHERE modelo = @modelo AND NOT cancelada), " +
            "COUNT(*), CAST(COALESCE(SUM(monto), 0) AS SIGNED), " +
            "COALESCE(MAX(modelo), (SELECT MAX(modelo) FROM reservas WHERE modelo = @modelo)) " +
            "FROM ventas WHERE modelo = @modelo", conexion);
        comando.Parameters.AddWithValue("@modelo", modelo);
        await using MySqlDataReader lector = await comando.ExecuteReaderAsync();
        await lector.ReadAsync();
        // El nombre como lo guardó el evento ("Aurora GT" aunque se pida "aurora gt"); si no hay nada, el pedido.
        string nombre = lector.IsDBNull(3) ? modelo : lector.GetString(3);
        return new EstadisticasModelo(nombre, (int)lector.GetInt64(0), (int)lector.GetInt64(1),
            lector.GetInt64(2));
    }

    // SEC2 y CA2. Los tres filtros son opcionales: desde y hasta por la fecha de la venta (los dos
    // inclusive), top para cortar el ranking. Sin filtros, todo.
    public async Task<EstadisticasGenerales> ObtenerGeneralesAsync(DateOnly? desde, DateOnly? hasta, int? top)
    {
        // Siempre los mismos dos parámetros: NULL deja pasar todo. hasta se compara con < el día siguiente
        // para incluir las ventas de ese día a cualquier hora.
        const string filtro = "(@desde IS NULL OR fecha >= @desde) AND (@hasta IS NULL OR fecha < @hasta)";
        object? valorDesde = desde?.ToDateTime(TimeOnly.MinValue);
        object? valorHasta = hasta?.AddDays(1).ToDateTime(TimeOnly.MinValue);

        await using MySqlConnection conexion = await _baseDatos.AbrirAsync();
        // REPEATABLE READ: las dos consultas leen la misma foto de ventas. Sin la transacción, una venta que
        // ConsumidorEventos inserta entre una y otra entraría en el ranking y no en los totales.
        await using MySqlTransaction transaccion = await conexion.BeginTransactionAsync(IsolationLevel.RepeatableRead);

        int totalVentas;
        long facturacion;
        await using (var totales = new MySqlCommand(
                         $"SELECT COUNT(*), CAST(COALESCE(SUM(monto), 0) AS SIGNED) FROM ventas WHERE {filtro}",
                         conexion, transaccion))
        {
            totales.Parameters.AddWithValue("@desde", valorDesde);
            totales.Parameters.AddWithValue("@hasta", valorHasta);
            await using MySqlDataReader lector = await totales.ExecuteReaderAsync();
            await lector.ReadAsync();
            totalVentas = (int)lector.GetInt64(0);
            facturacion = lector.GetInt64(1);
        }

        // LIMIT no acepta NULL: sin top va el máximo de un BIGINT sin signo, que es "sin límite" en MySQL.
        var ranking = new List<PosicionRanking>();
        await using (var consulta = new MySqlCommand(
                         "SELECT modelo, COUNT(*) AS cantidad, CAST(SUM(monto) AS SIGNED) AS facturado FROM ventas " +
                         $"WHERE {filtro} GROUP BY modelo ORDER BY cantidad DESC, facturado DESC, modelo " +
                         "LIMIT @top", conexion, transaccion))
        {
            consulta.Parameters.AddWithValue("@desde", valorDesde);
            consulta.Parameters.AddWithValue("@hasta", valorHasta);
            consulta.Parameters.AddWithValue("@top", top is int t ? (ulong)t : ulong.MaxValue);
            await using MySqlDataReader lector = await consulta.ExecuteReaderAsync();
            while (await lector.ReadAsync())
                ranking.Add(new PosicionRanking(ranking.Count + 1, lector.GetString(0), (int)lector.GetInt64(1),
                    lector.GetInt64(2)));
        }

        await transaccion.CommitAsync();
        return new EstadisticasGenerales(totalVentas, facturacion, ranking, desde, hasta, top);
    }
}
