namespace Edison.Protocol;

// Un listado entero no entra en los 9999 bytes de una trama: va un OK con la cantidad y después
// una trama por ítem, con los campos del ítem directo, sin OK/ERR adelante.
//
// No sirve para la descarga (22): su primera trama lleva los metadatos del archivo y no la cantidad.
public class Listados
{
    private readonly Protocolo _protocolo;

    public Listados(Protocolo protocolo)
    {
        _protocolo = protocolo ?? throw new ArgumentNullException(nameof(protocolo));
    }

    // Las tramas se arman todas antes de mandar la cantidad: una vez que salió, ya no se puede
    // contestar ERR, así que un ítem que no entre en una trama tiene que saltar antes.
    public async Task EnviarAsync(int comando, IEnumerable<EscritorDatos> items, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(items);

        Trama[] tramas = items.Select(item => new Trama(comando, item)).ToArray();

        await _protocolo.EnviarTramaAsync(
            Respuestas.Ok(comando, new EscritorDatos().EscribirInt(tramas.Length)), token);
        foreach (Trama trama in tramas)
            await _protocolo.EnviarTramaAsync(trama, token);
    }

    // Lee todas las tramas antes de devolver: si quien llama falla parseando un ítem, el stream
    // igual queda parado en la próxima respuesta. Un ERR sale como ExcepcionProtocolo sin ítems.
    public async Task<List<LectorDatos>> RecibirAsync(int comando, CancellationToken token)
    {
        int cantidad = Respuestas.Leer(comando, await _protocolo.RecibirTramaAsync(token)).LeerInt();

        var items = new List<LectorDatos>();
        for (int i = 0; i < cantidad; i++)
        {
            Trama trama = await _protocolo.RecibirTramaAsync(token);
            if (trama.Comando != comando)
                throw new ExcepcionProtocolo(
                    $"Se esperaba un ítem del comando {comando} y llegó un {trama.Comando}");

            items.Add(trama.Lector());
        }

        return items;
    }
}
