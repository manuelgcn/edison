using System.Globalization;

namespace Edison.Protocol;

public class LectorDatos
{
    private readonly byte[] _datos;
    private int _pos;

    public LectorDatos(byte[] datos)
    {
        _datos = datos ?? throw new ArgumentNullException(nameof(datos));
        _pos = 0;
    }

    public bool HayMas => _pos < _datos.Length;

    public string LeerString()
    {
        int largo = LeerLargoCampo();
        return Constantes.Codificacion.GetString(_datos, Tomar(largo, "Un campo"), largo);
    }

    // El chunk de un archivo sale crudo. Nunca pasarlo por GetString: Encoding.UTF8 cambia en
    // silencio cada byte inválido (el 0xFF de un JPEG) por U+FFFD y el archivo llega corrupto.
    public byte[] LeerBytes()
    {
        int largo = LeerLargoCampo();
        int inicio = Tomar(largo, "Un campo");
        return _datos[inicio..(inicio + largo)];
    }

    public int LeerInt() => LeerIntOpcional() ?? throw new ExcepcionProtocolo("Se esperaba un entero y vino vacío");

    // Campo vacío = "sin valor": no cambiar (ModificarModelo) o no filtrar (ListarModelos).
    public int? LeerIntOpcional()
    {
        string texto = LeerString();
        if (texto.Length == 0)
            return null;
        if (!int.TryParse(texto, NumberStyles.None, CultureInfo.InvariantCulture, out int valor))
            throw new ExcepcionProtocolo($"Se esperaba un entero y vino '{texto}'");

        return valor;
    }

    public bool LeerBool()
    {
        string texto = LeerString();
        return texto switch
        {
            "1" => true,
            "0" => false,
            _ => throw new ExcepcionProtocolo($"Se esperaba un bool ('1' o '0') y vino '{texto}'")
        };
    }

    public DateTime LeerFecha() => LeerConFormato(Constantes.FormatoFecha, "una fecha")
        ?? throw new ExcepcionProtocolo("Se esperaba una fecha y vino vacío");

    public DateTime? LeerFechaOpcional() => LeerConFormato(Constantes.FormatoFecha, "una fecha");

    public DateTime LeerMarca() => LeerConFormato(Constantes.FormatoMarca, "una marca de tiempo")
        ?? throw new ExcepcionProtocolo("Se esperaba una marca de tiempo y vino vacío");

    private DateTime? LeerConFormato(string formato, string queEs)
    {
        string texto = LeerString();
        if (texto.Length == 0)
            return null;
        if (!DateTime.TryParseExact(texto, formato, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out DateTime valor))
            throw new ExcepcionProtocolo($"Se esperaba {queEs} '{formato}' y vino '{texto}'");

        return valor;
    }

    private int LeerLargoCampo()
    {
        int prefijo = Tomar(Constantes.DigitosCampo, "El largo de un campo");
        return Digitos.Parsear(_datos, prefijo, Constantes.DigitosCampo, "El largo de un campo");
    }

    // Devuelve la posición donde arranca la porción pedida y avanza el cursor.
    private int Tomar(int cantidad, string queEs)
    {
        if (cantidad < 0 || _pos + cantidad > _datos.Length)
            throw new ExcepcionProtocolo($"{queEs} se pasa del fin de los datos");

        int inicio = _pos;
        _pos += cantidad;
        return inicio;
    }
}
