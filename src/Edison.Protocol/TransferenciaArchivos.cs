namespace Edison.Protocol;

// Archivos por chunks de TamanioChunk bytes, uno por trama, con un FileStream abierto durante toda
// la transferencia: nunca se carga el archivo entero en memoria.
//
// Antes de los chunks va una trama de metadatos (archivo, tamaño, cantidad de chunks). La arma cada
// comando porque adelante lleva lo suyo: la subida (13) el modelo, la descarga (22) el OK.
public class TransferenciaArchivos
{
    private readonly Protocolo _protocolo;

    public TransferenciaArchivos(Protocolo protocolo)
    {
        _protocolo = protocolo ?? throw new ArgumentNullException(nameof(protocolo));
    }

    // nombre: con el que lo guarda el receptor; por defecto, el del archivo en disco.
    public static EscritorDatos EscribirMetadatos(EscritorDatos datos, string ruta, string? nombre = null)
    {
        // Los enteros del protocolo son int: un archivo de más de 2 GB tira OverflowException.
        int tamanio = checked((int)new FileInfo(ruta).Length);

        return datos.EscribirString(nombre ?? Path.GetFileName(ruta))
            .EscribirInt(tamanio)
            .EscribirInt(CantidadChunks(tamanio));
    }

    // El nombre lo manda el otro extremo: si trajera una ruta ("..\..\x.exe"), combinarlo con la
    // carpeta de destino escribiría fuera de ella. Por eso tiene que ser un nombre suelto.
    public static (string Archivo, int Tamanio) LeerMetadatos(LectorDatos datos)
    {
        string archivo = datos.LeerString();
        int tamanio = datos.LeerInt();
        int cantidad = datos.LeerInt();

        if (archivo is "" or "." or ".." || archivo.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ExcepcionProtocolo(
                $"'{archivo}' no es un nombre de archivo válido", CodigosError.DatosInvalidos);

        if (cantidad != CantidadChunks(tamanio))
            throw new ExcepcionProtocolo(
                $"{tamanio} bytes son {CantidadChunks(tamanio)} chunks y se declararon {cantidad}",
                CodigosError.DatosInvalidos);

        return (archivo, tamanio);
    }

    // En la subida (13) el receptor contesta cada chunk y hay que leer esa respuesta antes de mandar
    // el siguiente; en la descarga (22) los chunks van seguidos.
    //
    // FileShare.Delete: sin él, Windows no deja borrar un archivo abierto, y la baja o el reemplazo
    // de una imagen que otro cliente está descargando la dejaría huérfana en la carpeta. Con él se
    // borra igual y la descarga en curso termina de leerlo.
    // useAsync abre el archivo para E/S asincrónica real.
    public async Task EnviarArchivoAsync(int comando, string ruta, bool esperarOk, CancellationToken token)
    {
        await using var archivo = new FileStream(ruta, FileMode.Open, FileAccess.Read,
            FileShare.Read | FileShare.Delete, Constantes.TamanioChunk, useAsync: true);

        long restante = archivo.Length;
        while (restante > 0)
        {
            byte[] chunk = new byte[(int)Math.Min(Constantes.TamanioChunk, restante)];
            await archivo.ReadExactlyAsync(chunk, token);

            await _protocolo.EnviarTramaAsync(new Trama(comando, new EscritorDatos().EscribirBytes(chunk)), token);
            if (esperarOk)
                Respuestas.Leer(comando, await _protocolo.RecibirTramaAsync(token));

            restante -= chunk.Length;
        }
    }

    // Se escribe en un ".parcial" que recién al final se mueve a la ruta: si la transferencia se
    // corta, se borra el parcial y el archivo que ya hubiera en la ruta queda intacto.
    //
    // Con responderOk, cada OK sale cuando el chunk ya está escrito, salvo el del último: lo manda
    // quien llama cuando terminó de usar el archivo (la subida, después de guardarlo en la base). Así,
    // si algo falla, el chunk en curso queda sin contestar y quien llama le responde el ERR sin
    // desfasar al que envía.
    public async Task RecibirArchivoAsync(int comando, string ruta, int tamanio, bool responderOk,
        CancellationToken token)
    {
        string parcial = ruta + ".parcial";
        try
        {
            await using (var archivo = new FileStream(parcial, FileMode.Create, FileAccess.Write,
                             FileShare.None, Constantes.TamanioChunk, useAsync: true))
            {
                int recibidos = 0;
                while (recibidos < tamanio)
                {
                    Trama trama = await _protocolo.RecibirTramaAsync(token);
                    if (trama.Comando != comando)
                        throw new ExcepcionProtocolo(
                            $"Se esperaba un chunk del comando {comando} y llegó un {trama.Comando}");

                    byte[] chunk = trama.Lector().LeerBytes();
                    int esperado = Math.Min(Constantes.TamanioChunk, tamanio - recibidos);
                    if (chunk.Length != esperado)
                        throw new ExcepcionProtocolo(
                            $"Llegó un chunk de {chunk.Length} bytes y se esperaban {esperado}",
                            CodigosError.TransferenciaIncompleta);

                    await archivo.WriteAsync(chunk, token);
                    recibidos += chunk.Length;

                    if (responderOk && recibidos < tamanio)
                        await _protocolo.EnviarTramaAsync(Respuestas.Ok(comando), token);
                }
            }

            File.Move(parcial, ruta, overwrite: true);
        }
        catch
        {
            File.Delete(parcial);
            throw;
        }
    }

    private static int CantidadChunks(int tamanio) =>
        tamanio / Constantes.TamanioChunk + (tamanio % Constantes.TamanioChunk > 0 ? 1 : 0);
}
