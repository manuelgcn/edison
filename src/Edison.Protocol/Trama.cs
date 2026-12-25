namespace Edison.Protocol;

public sealed class Trama
{
    public int Comando { get; }
    public byte[] Datos { get; }

    public Trama(int comando, byte[] datos)
    {
        ArgumentNullException.ThrowIfNull(datos);

        if (comando < 0 || comando > Constantes.MaxComando)
            throw new ArgumentOutOfRangeException(nameof(comando),
                $"El comando {comando} no entra en {Constantes.DigitosComando} dígitos");

        if (datos.Length > Constantes.MaxDatos)
            throw new ArgumentOutOfRangeException(nameof(datos),
                $"DATOS mide {datos.Length} bytes y el máximo es {Constantes.MaxDatos}");

        Comando = comando;
        Datos = datos;
    }

    public Trama(int comando, EscritorDatos datos)
        : this(comando, (datos ?? throw new ArgumentNullException(nameof(datos))).ToArray())
    {
    }

    public static Trama SinDatos(int comando) => new(comando, Array.Empty<byte>());

    public LectorDatos Lector() => new(Datos);
}
