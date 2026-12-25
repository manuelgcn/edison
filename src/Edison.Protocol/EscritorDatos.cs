using System.Globalization;

namespace Edison.Protocol;

// Cada campo va con su largo adelante (4 dígitos) y después el contenido.
// Sin separador ni escape: los strings pueden tener cualquier carácter.
public class EscritorDatos
{
    private readonly MemoryStream _ms = new();

    public int Largo => (int)_ms.Length;

    public EscritorDatos EscribirString(string valor)
    {
        ArgumentNullException.ThrowIfNull(valor);

        // El largo se mide en bytes UTF-8, no en caracteres: "contraseña" son 10 caracteres y 11
        // bytes, y un largo mal medido desfasa al lector para siempre.
        return EscribirBytes(Constantes.Codificacion.GetBytes(valor));
    }

    // Los bytes van tal cual, sin pasar por Encoding. Es el campo del chunk de un archivo, el único
    // que no es texto UTF-8.
    public EscritorDatos EscribirBytes(byte[] valor)
    {
        ArgumentNullException.ThrowIfNull(valor);

        if (valor.Length > Constantes.MaxCampo)
            throw new ArgumentOutOfRangeException(nameof(valor),
                $"El campo mide {valor.Length} bytes y el máximo es {Constantes.MaxCampo}");

        byte[] largo = Constantes.Codificacion.GetBytes(
            Digitos.Formatear(valor.Length, Constantes.DigitosCampo));

        _ms.Write(largo, 0, largo.Length);
        _ms.Write(valor, 0, valor.Length);
        return this;
    }

    public EscritorDatos EscribirInt(int valor)
    {
        if (valor < 0)
            throw new ArgumentOutOfRangeException(nameof(valor),
                "Los enteros del protocolo van sin signo");

        return EscribirString(valor.ToString(CultureInfo.InvariantCulture));
    }

    // null viaja como campo vacío: "sin valor" para LectorDatos.LeerIntOpcional.
    public EscritorDatos EscribirIntOpcional(int? valor) =>
        valor is null ? EscribirString("") : EscribirInt(valor.Value);

    public EscritorDatos EscribirBool(bool valor) => EscribirString(valor ? "1" : "0");

    public EscritorDatos EscribirFecha(DateTime valor) =>
        EscribirString(valor.ToString(Constantes.FormatoFecha, CultureInfo.InvariantCulture));

    public EscritorDatos EscribirFechaOpcional(DateTime? valor) =>
        valor is null ? EscribirString("") : EscribirFecha(valor.Value);

    public EscritorDatos EscribirMarca(DateTime valor) =>
        EscribirString(valor.ToString(Constantes.FormatoMarca, CultureInfo.InvariantCulture));

    public byte[] ToArray() => _ms.ToArray();
}
