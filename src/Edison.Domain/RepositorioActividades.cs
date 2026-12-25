using MySqlConnector;

namespace Edison.Domain;

// Tabla actividades de init.sql. El tipo se guarda con el nombre del enum.
public class RepositorioActividades
{
    private readonly BaseDatos _baseDatos;

    public RepositorioActividades(BaseDatos baseDatos)
    {
        _baseDatos = baseDatos;
    }

    public async Task RegistrarAsync(string usuario, TipoActividad tipo, string detalle)
    {
        ArgumentNullException.ThrowIfNull(usuario);
        ArgumentNullException.ThrowIfNull(detalle);

        await using MySqlConnection conexion = await _baseDatos.AbrirAsync();
        await using var comando = new MySqlCommand(
            "INSERT INTO actividades (usuario, tipo, detalle, momento) " +
            "VALUES (@usuario, @tipo, @detalle, @momento)", conexion);
        comando.Parameters.AddWithValue("@usuario", usuario);
        comando.Parameters.AddWithValue("@tipo", tipo.ToString());
        comando.Parameters.AddWithValue("@detalle", detalle);
        // La hora del servidor (TZ del contenedor), como en el Ob1.
        comando.Parameters.AddWithValue("@momento", DateTime.Now);
        await comando.ExecuteNonQueryAsync();
    }

    // Orden cronológico por id: dos actividades del mismo segundo empatan en momento.
    public async Task<List<Actividad>> ListarDeAsync(string usuario)
    {
        await using MySqlConnection conexion = await _baseDatos.AbrirAsync();
        await using var comando = new MySqlCommand(
            "SELECT usuario, tipo, detalle, momento FROM actividades WHERE usuario = @usuario ORDER BY id",
            conexion);
        comando.Parameters.AddWithValue("@usuario", usuario);

        var actividades = new List<Actividad>();
        await using MySqlDataReader lector = await comando.ExecuteReaderAsync();
        while (await lector.ReadAsync())
            actividades.Add(new Actividad(lector.GetString(0), Enum.Parse<TipoActividad>(lector.GetString(1)),
                lector.GetString(2), lector.GetDateTime(3)));
        return actividades;
    }
}
