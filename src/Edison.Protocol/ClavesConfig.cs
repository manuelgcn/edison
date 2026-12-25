namespace Edison.Protocol;

// Los nombres de las variables de entorno viven acá para que Server, Client y Pagos no escriban la
// misma clave distinto.
public static class ClavesConfig
{
    public const string ServidorIp = "SERVIDOR_IP";
    public const string ServidorHost = "SERVIDOR_HOST";
    public const string ServidorPuerto = "SERVIDOR_PUERTO";
    public const string EstadisticasUrl = "ESTADISTICAS_URL";
    public const string CarpetaImagenes = "CARPETA_IMAGENES";
    public const string CarpetaComprobantes = "CARPETA_COMPROBANTES";
    public const string CarpetaDescargas = "CARPETA_DESCARGAS";
    public const string SegundosProcesamientoReservas = "SEGUNDOS_PROCESAMIENTO_RESERVAS";
    public const string TamanioMaximoImagenMb = "TAMANIO_MAXIMO_IMAGEN_MB";
    public const string DbConexion = "DB_CONEXION";
    public const string GrpcPuerto = "GRPC_PUERTO";
    public const string RabbitmqHost = "RABBITMQ_HOST";
    public const string RabbitmqUsuario = "RABBITMQ_USUARIO";
    public const string RabbitmqPassword = "RABBITMQ_PASSWORD";
    public const string CarpetaComprobantesVenta = "CARPETA_COMPROBANTES_VENTA";
    public const string SegundosGeneracionComprobante = "SEGUNDOS_GENERACION_COMPROBANTE";
    public const string ServidorGrpcUrl = "SERVIDOR_GRPC_URL";
    public const string PagosUrl = "PAGOS_URL";
    public const string JwtClave = "JWT_CLAVE";
    public const string JwtMinutos = "JWT_MINUTOS";
    public const string NotificarPagosAcreditados = "NOTIFICAR_PAGOS_ACREDITADOS";
    public const string SegundosProcesamientoPago = "SEGUNDOS_PROCESAMIENTO_PAGO";
}
