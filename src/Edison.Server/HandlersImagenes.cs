using Edison.Domain;
using Edison.Protocol;

namespace Edison.Server;

// Imágenes y consulta de un modelo — Manuel
public partial class ManejadorCliente
{
    // CR2 y CR3; altaAnterior dice cuál de los dos es (ver _altaAnterior). Contesta él mismo el OK de los metadatos; el de cada chunk lo manda RecibirArchivoAsync, salvo el del último, que es la respuesta de este handler.
    // Si un chunk falla, la excepción sube a AtenderAsync, que le responde el ERR a ese chunk.
    private async Task<Trama?> SubirImagenAsync(LectorDatos datos, string? altaAnterior,
        CancellationToken token)
    {
        string nombre = datos.LeerString();
        (string archivo, int tamanio) = TransferenciaArchivos.LeerMetadatos(datos);

        (Modelo? modelo, int disponibles, _) = await _servidor.Modelos.ObtenerCopiaAsync(nombre);
        if (modelo is null)
            return Respuestas.Error(Comandos.SubirImagen, CodigosError.ModeloNoExiste,
                $"No existe un modelo llamado '{nombre}'");
        if (modelo.Creador != _usuario)
            return Respuestas.Error(Comandos.SubirImagen, CodigosError.NoEsDuenio,
                "Solo el creador del modelo puede cambiarle la imagen");

        // Fuera del alta es una modificación, y CR3 la permite solo mientras queden disponibles. Se
        // mira antes del OK: rechazarla después de recibir los chunks no le llegaría al cliente.
        bool esAlta = modelo.Nombre == altaAnterior;
        if (!esAlta && disponibles <= 0)
            return Respuestas.Error(Comandos.SubirImagen, CodigosError.SinUnidadesDisponibles,
                "El modelo no tiene unidades disponibles");
        if (tamanio == 0)
            return Respuestas.Error(Comandos.SubirImagen, CodigosError.DatosInvalidos, "El archivo está vacío");
        if (tamanio > _servidor.TamanioMaximoImagen)
            return Respuestas.Error(Comandos.SubirImagen, CodigosError.ArchivoDemasiadoGrande,
                $"La imagen supera el máximo de {_servidor.TamanioMaximoImagen / (1024 * 1024)} MB");

        await _protocolo.EnviarTramaAsync(Respuestas.Ok(Comandos.SubirImagen), token);

        // Nombre único en disco: dos modelos pueden subir "foto.jpg", y al reemplazar, la imagen
        // anterior sigue intacta hasta que la nueva llegó entera. Si la subida se corta, el modelo
        // queda como estaba.
        string imagen = Guid.NewGuid().ToString("N") + Path.GetExtension(archivo);
        await new TransferenciaArchivos(_protocolo).RecibirArchivoAsync(Comandos.SubirImagen,
            Path.Combine(_servidor.CarpetaImagenes, imagen), tamanio, responderOk: true, token);

        // El OK del último chunk sale recién con la imagen guardada en la base: si MySQL falla, la
        // excepción sube a AtenderAsync y el cliente recibe el ERR en lugar de un éxito falso.
        bool cambiada;
        string? anterior;
        try
        {
            (cambiada, anterior) = await _servidor.Modelos.CambiarImagenAsync(nombre, _usuario!, imagen);
        }
        catch
        {
            BorrarImagen(imagen);
            throw;
        }
        if (!cambiada)
        {
            BorrarImagen(imagen);  // Lo dieron de baja durante la subida: no dejar la imagen huérfana.
            return Respuestas.Error(Comandos.SubirImagen, CodigosError.ModeloNoExiste,
                $"No existe un modelo llamado '{nombre}'");
        }

        if (anterior is not null)
            BorrarImagen(anterior);
        await _servidor.PublicarModeloAsync(modelo.Nombre);
        if (!esAlta)
            await RegistrarActividadAsync(TipoActividad.ModeloModificacion, modelo.Nombre);

        return Respuestas.Ok(Comandos.SubirImagen);
    }

    // CR8.
    private async Task<Trama?> DetalleModeloAsync(LectorDatos datos)
    {
        string nombre = datos.LeerString();

        (Modelo? modelo, int disponibles, int reservadas) = await _servidor.Modelos.ObtenerCopiaAsync(nombre);
        if (modelo is null)
            return Respuestas.Error(Comandos.DetalleModelo, CodigosError.ModeloNoExiste,
                $"No existe un modelo llamado '{nombre}'");

        return Respuestas.Ok(Comandos.DetalleModelo, new EscritorDatos()
            .EscribirString(modelo.Nombre)
            .EscribirString(modelo.Descripcion)
            .EscribirInt(modelo.Precio)
            .EscribirFecha(modelo.FechaEntrega)
            .EscribirInt(modelo.Stock)
            .EscribirInt(disponibles)
            .EscribirInt(reservadas)
            .EscribirString(modelo.Creador)
            .EscribirBool(modelo.Imagen is not null));
    }

    // CR8. Contesta él mismo: el OK con los metadatos y después los chunks seguidos, sin esperar
    // respuesta del cliente.
    private async Task<Trama?> DescargarImagenAsync(LectorDatos datos, CancellationToken token)
    {
        string nombre = datos.LeerString();

        (Modelo? modelo, _, _) = await _servidor.Modelos.ObtenerCopiaAsync(nombre);
        if (modelo is null)
            return Respuestas.Error(Comandos.DescargarImagen, CodigosError.ModeloNoExiste,
                $"No existe un modelo llamado '{nombre}'");
        if (modelo.Imagen is null)
            return Respuestas.Error(Comandos.DescargarImagen, CodigosError.ModeloSinImagen,
                $"El modelo '{nombre}' no tiene imagen");

        // En disco se llama por un Guid; al cliente le llega con el nombre del modelo, sin los
        // caracteres que su LeerMetadatos rechazaría como nombre de archivo. Con las reglas de Windows y
        // no las del servidor (Linux en Docker, que solo prohíbe '/' y '\0'), y también en la extensión,
        // que viene del archivo que subió otro cliente.
        string archivo = string.Concat((modelo.Nombre + Path.GetExtension(modelo.Imagen)).Select(c =>
            c < ' ' || "<>:\"/\\|?*".Contains(c) ? '_' : c));
        string ruta = Path.Combine(_servidor.CarpetaImagenes, modelo.Imagen);

        // Si la reemplazaron o la borraron desde ObtenerCopiaAsync, EscribirMetadatos tira antes del OK y
        // AtenderAsync contesta un ERR normal.
        await _protocolo.EnviarTramaAsync(Respuestas.Ok(Comandos.DescargarImagen,
            TransferenciaArchivos.EscribirMetadatos(new EscritorDatos(), ruta, archivo)), token);
        await new TransferenciaArchivos(_protocolo).EnviarArchivoAsync(Comandos.DescargarImagen, ruta,
            esperarOk: false, token);

        return null;
    }

    // SR3, también desde la baja de modelo. Borra aunque otro cliente la esté descargando, porque
    // EnviarArchivoAsync abre con FileShare.Delete.
    private void BorrarImagen(string imagen)
    {
        try { File.Delete(Path.Combine(_servidor.CarpetaImagenes, imagen)); }
        catch (IOException) { }
    }
}
