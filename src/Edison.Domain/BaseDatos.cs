using MySqlConnector;

namespace Edison.Domain;

// Acceso a MySQL (§6.1). Guarda solo la cadena: cada operación abre su conexión con AbrirAsync y la
// cierra con await using. Una MySqlConnection no admite dos comandos a la vez, así que no se comparte
// entre clientes; el pool de MySqlConnector hace que abrir una por operación sea barato.
public class BaseDatos
{
    // ~90 s, como el healthcheck del compose: con el volumen vacío MySQL corre init.sql sin red y
    // recién después acepta conexiones por TCP.
    private const int Intentos = 30;
    private static readonly TimeSpan EsperaEntreIntentos = TimeSpan.FromSeconds(3);

    private readonly string _cadenaConexion;

    public BaseDatos(string cadenaConexion)
    {
        _cadenaConexion = cadenaConexion;
    }

    public async Task<MySqlConnection> AbrirAsync()
    {
        var conexion = new MySqlConnection(_cadenaConexion);
        await conexion.OpenAsync();
        return conexion;
    }

    // El servidor puede arrancar antes de que MySQL acepte conexiones (docker run suelto, o la base
    // reiniciándose). Solo se reintenta si no se llega al host: una contraseña o una base mal puestas
    // fallan enseguida en vez de parecer una base lenta.
    public async Task EsperarAsync()
    {
        // Sin catch en el último intento: si tampoco llega al host, la excepción corta el arranque.
        bool conectado = false;
        for (int intento = 1; !conectado; intento++)
        {
            try
            {
                await using MySqlConnection conexion = await AbrirAsync();
                conectado = true;
            }
            catch (MySqlException ex) when (ex.ErrorCode == MySqlErrorCode.UnableToConnectToHost &&
                                            intento < Intentos)
            {
                Console.WriteLine($"MySQL todavía no acepta conexiones; nuevo intento en " +
                                  $"{EsperaEntreIntentos.TotalSeconds} s ({intento}/{Intentos}).");
                await Task.Delay(EsperaEntreIntentos);
            }
        }
    }
}
