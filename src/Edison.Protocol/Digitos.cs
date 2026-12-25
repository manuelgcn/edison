using System.Globalization;

namespace Edison.Protocol;

// Los grupos de dígitos de la trama (CMD, LARGO y el largo de cada campo) se formatean y se
// parsean acá para que escritor y lector no puedan discrepar.
internal static class Digitos
{
    public static string Formatear(int valor, int ancho)
    {
        string texto = valor.ToString(CultureInfo.InvariantCulture).PadLeft(ancho, '0');
        if (texto.Length > ancho)
            throw new ArgumentOutOfRangeException(nameof(valor),
                $"El valor {valor} no entra en {ancho} dígitos");

        return texto;
    }

    // NumberStyles.None rechaza signo, espacios y separadores de miles: cualquiera de los tres
    // significa que el stream ya está desfasado.
    public static int Parsear(byte[] bytes, int desde, int ancho, string queEs)
    {
        string texto = Constantes.Codificacion.GetString(bytes, desde, ancho);
        if (!int.TryParse(texto, NumberStyles.None, CultureInfo.InvariantCulture, out int valor))
            throw new ExcepcionProtocolo($"{queEs} no es numérico: '{texto}'");

        return valor;
    }
}
