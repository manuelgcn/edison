using System.Globalization;

namespace Edison.Protocol;

// Sin valores por defecto: si falta una variable, el proceso no arranca y dice cuál (§6.2).
public static class Configuracion
{
    public static string Texto(string clave)
    {
        string? valor = Environment.GetEnvironmentVariable(clave);
        // Vacía cuenta como faltante: `docker run -e CLAVE=` la define sin valor.
        if (string.IsNullOrEmpty(valor))
            throw new InvalidOperationException($"Falta la variable de entorno '{clave}'");

        return valor;
    }

    public static int Entero(string clave)
    {
        string texto = Texto(clave);
        if (!int.TryParse(texto, NumberStyles.Integer, CultureInfo.InvariantCulture, out int valor))
            throw new InvalidOperationException(
                $"La variable de entorno '{clave}' vale '{texto}' y se esperaba un número");

        return valor;
    }

    public static bool Booleano(string clave)
    {
        string texto = Texto(clave);
        if (!bool.TryParse(texto, out bool valor))
            throw new InvalidOperationException(
                $"La variable de entorno '{clave}' vale '{texto}' y se esperaba true o false");

        return valor;
    }
}
