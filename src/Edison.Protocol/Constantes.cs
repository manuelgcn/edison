using System.Text;

namespace Edison.Protocol;

// Trama: CMD(2) | LARGO(4) | DATOS(LARGO). Todo texto, alineado a la derecha con relleno '0'.
public static class Constantes
{
    public const string EstadoOk = "OK";
    public const string EstadoError = "ERR";

    public const int DigitosComando = 2;
    public const int DigitosLargo = 4;
    public const int LargoCabecera = DigitosComando + DigitosLargo;
    public const int MaxComando = 99;

    // Cada campo dentro de DATOS: su largo en 4 dígitos + el contenido.
    public const int DigitosCampo = 4;
    public const int MaxDatos = 9999;

    // Un campo de 9999 más su prefijo necesitaría 10003 bytes de DATOS, que LARGO no puede
    // expresar. Validar contra esto y no contra MaxDatos.
    public const int MaxCampo = MaxDatos - DigitosCampo;

    // La trama de chunk lleva solo el chunk: 8192 + 4 de su largo = 8196 de los 9999 de DATOS.
    public const int TamanioChunk = 8192;

    public const string FormatoFecha = "yyyyMMdd";
    public const string FormatoMarca = "yyyyMMddHHmmss";

    public static readonly Encoding Codificacion = Encoding.UTF8;
}
