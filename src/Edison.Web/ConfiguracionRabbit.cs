namespace Edison.Web;

// Datos del broker para consumir la cola web.catalogo (CWP3, §7.4).
public record ConfiguracionRabbit(string Host, string Usuario, string Password);
