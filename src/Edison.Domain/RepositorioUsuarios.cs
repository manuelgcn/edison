using MySqlConnector;

namespace Edison.Domain;

// Tabla usuarios de init.sql. La collation de nombre hace que "Ana" y "ana" sean el mismo usuario, y
// la de password que la contraseña se compare exacta.
public class RepositorioUsuarios
{
    // VARCHAR(255) de nombre y password en init.sql.
    public const int LargoMaximo = 255;

    private readonly BaseDatos _baseDatos;

    public RepositorioUsuarios(BaseDatos baseDatos)
    {
        _baseDatos = baseDatos;
    }

    // La clave primaria resuelve dos registros simultáneos del mismo nombre: el segundo INSERT falla.
    public async Task<bool> AgregarAsync(Usuario usuario)
    {
        ArgumentNullException.ThrowIfNull(usuario);

        await using MySqlConnection conexion = await _baseDatos.AbrirAsync();
        await using var comando = new MySqlCommand(
            "INSERT INTO usuarios (nombre, password) VALUES (@nombre, @password)", conexion);
        comando.Parameters.AddWithValue("@nombre", usuario.Nombre);
        comando.Parameters.AddWithValue("@password", usuario.Password);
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

    // Devuelve el nombre como quedó registrado, no como lo escribió el cliente.
    public async Task<string?> ValidarAsync(string nombre, string password)
    {
        await using MySqlConnection conexion = await _baseDatos.AbrirAsync();
        await using var comando = new MySqlCommand(
            "SELECT nombre FROM usuarios WHERE nombre = @nombre AND password = @password", conexion);
        comando.Parameters.AddWithValue("@nombre", nombre);
        comando.Parameters.AddWithValue("@password", password);
        return (string?)await comando.ExecuteScalarAsync();
    }
}
