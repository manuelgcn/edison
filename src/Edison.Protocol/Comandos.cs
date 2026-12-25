namespace Edison.Protocol;

/// <summary>
/// Códigos de comando del protocolo EDISON. Viajan como número; el relleno a 2 dígitos lo hace
/// el escritor de trama.
/// </summary>
public static class Comandos
{
    // Autenticación — Juan Martín
    public const int Registro = 1;
    public const int Login = 2;
    public const int Logout = 3;

    // Modelos — Juan Manuel (SubirImagen: Manuel)
    public const int AltaModelo = 10;
    public const int ModificarModelo = 11;
    public const int BajaModelo = 12;
    public const int SubirImagen = 13;

    // Consulta — Juan Manuel (DetalleModelo y DescargarImagen: Manuel)
    public const int ListarModelos = 20;
    public const int DetalleModelo = 21;
    public const int DescargarImagen = 22;

    // Reservas — Juan Martín
    public const int CrearReserva = 30;
    public const int ListarReservas = 31;
    public const int CancelarReserva = 32;

    // Historial — Manuel
    public const int Historial = 40;

    // Protocolo
    public const int Cerrar = 99;

    /// <summary>
    /// Indica si el número corresponde a un comando del protocolo. Si devuelve false, el
    /// dispatcher responde <see cref="CodigosError.ComandoDesconocido"/>.
    /// </summary>
    public static bool EsValido(int comando) => comando switch
    {
        Registro or Login or Logout => true,
        AltaModelo or ModificarModelo or BajaModelo or SubirImagen => true,
        ListarModelos or DetalleModelo or DescargarImagen => true,
        CrearReserva or ListarReservas or CancelarReserva => true,
        Historial => true,
        Cerrar => true,
        _ => false
    };

    /// <summary>
    /// Indica si el comando exige que la conexión haya hecho login. Si devuelve true y no hay
    /// sesión, el servidor responde <see cref="CodigosError.NoAutenticado"/>.
    /// Solo Registro, Login y Cerrar se atienden sin sesión: Logout sí la requiere.
    ///
    /// Un número que no es comando también da true, así que el dispatcher pregunta primero por
    /// <see cref="EsValido"/>: al revés, un CMD inexistente sin login contestaría NoAutenticado
    /// en lugar de ComandoDesconocido.
    /// </summary>
    public static bool RequiereSesion(int comando) => comando switch
    {
        Registro or Login or Cerrar => false,
        _ => true
    };
}
