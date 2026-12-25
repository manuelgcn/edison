namespace Edison.Protocol;

/// <summary>
/// Códigos de error del protocolo EDISON. Viajan en el segundo campo de una respuesta ERR,
/// como entero en texto.
///
/// Cada rango tiene un dueño: el que necesite un código nuevo lo agrega dentro de su rango y
/// no pisa a nadie.
///
///   10–19  autenticación   Juan Martín
///   20–39  modelos         Juan Manuel
///   40–59  reservas        Juan Martín
///   60–69  imágenes        Manuel
///   70–79  historial       Manuel
///   90–99  protocolo       Manuel
/// </summary>
public static class CodigosError
{
    // 10–19 · Autenticación — Juan Martín
    public const int CredencialesInvalidas = 10;
    public const int UsuarioYaExiste = 11;

    /// <summary>
    /// Único código compartido a propósito: lo devuelve todo comando de sesión, de los tres
    /// dueños, cuando la conexión no hizo login.
    /// </summary>
    public const int NoAutenticado = 12;

    public const int SesionYaIniciada = 13;

    // 20–39 · Modelos — Juan Manuel
    public const int ModeloNoExiste = 20;
    public const int ModeloYaExiste = 21;

    /// <summary>El usuario de la sesión no creó el modelo. Para reservas va <see cref="NoEsDuenioReserva"/>.</summary>
    public const int NoEsDuenio = 22;

    public const int SinUnidadesDisponibles = 23;

    /// <summary>
    /// El stock nuevo no supera a las reservas activas. La regla es estricta —el nuevo stock
    /// tiene que ser mayor, no igual—, así que stock 5 con 5 reservas activas también se rechaza,
    /// aunque el nombre del código suene a que solo cubre el caso menor.
    /// </summary>
    public const int StockMenorAReservas = 24;
    public const int TieneReservasActivas = 25;
    public const int FiltroInvalido = 26;

    // 40–59 · Reservas — Juan Martín
    public const int ReservaNoExiste = 40;
    public const int ReservaNoCancelable = 41;

    /// <summary>La reserva no es del usuario de la sesión. Es distinto de <see cref="NoEsDuenio"/>, que es de modelos.</summary>
    public const int NoEsDuenioReserva = 42;

    /// <summary>Ob3 (SP1): la reserva confirmada tiene un pago registrado y no rechazado.</summary>
    public const int ReservaConPago = 43;

    // 60–69 · Imágenes — Manuel
    public const int ModeloSinImagen = 60;
    public const int ArchivoDemasiadoGrande = 61;
    public const int TransferenciaIncompleta = 62;

    // 70–79 · Historial — Manuel
    // Reservado: hoy el historial solo falla por NoAutenticado. El rango queda libre para su dueño.

    // 90–99 · Protocolo — Manuel
    public const int ComandoDesconocido = 90;
    public const int TramaMalFormada = 91;

    /// <summary>
    /// Validación de los valores de la petición (campos vacíos, una fecha pasada). Es de protocolo
    /// y no de modelos: no depende de ninguna regla del catálogo.
    /// </summary>
    public const int DatosInvalidos = 92;

    public const int ErrorInterno = 99;
}
