using Edison.Domain;
using Edison.Protocol;

namespace Edison.Server;

// Modelos — Juan Manuel
public partial class ManejadorCliente
{
    // CR2. Precio y stock negativos no llegan acá: LeerInt no acepta signo y tira TramaMalFormada.
    private async Task<Trama?> AltaModeloAsync(LectorDatos datos)
    {
        string nombre = datos.LeerString().Trim();
        string descripcion = datos.LeerString();
        int precio = datos.LeerInt();
        DateTime entrega = datos.LeerFecha();
        int stock = datos.LeerInt();

        if (nombre.Length == 0)
            return Respuestas.Error(Comandos.AltaModelo, CodigosError.DatosInvalidos, "El nombre no puede ser vacío");
        if (nombre.Length > RepositorioModelos.LargoMaximoNombre)
            return Respuestas.Error(Comandos.AltaModelo, CodigosError.DatosInvalidos,
                $"El nombre no puede pasar de {RepositorioModelos.LargoMaximoNombre} caracteres");
        if (DescripcionDemasiadoLarga(descripcion))
            return Respuestas.Error(Comandos.AltaModelo, CodigosError.DatosInvalidos,
                $"La descripción no puede pasar de {RepositorioModelos.BytesMaximoDescripcion} bytes");
        if (entrega < DateTime.Today)
            return Respuestas.Error(Comandos.AltaModelo, CodigosError.DatosInvalidos,
                "La fecha de entrega no puede ser anterior a hoy");

        // RequiereSesion ya garantizó que hay usuario.
        var modelo = new Modelo(nombre, descripcion, precio, entrega, stock, _usuario!);
        if (!await _servidor.Modelos.AgregarAsync(modelo))
            return Respuestas.Error(Comandos.AltaModelo, CodigosError.ModeloYaExiste,
                $"Ya existe un modelo llamado '{nombre}'");

        await _servidor.PublicarModeloAsync(nombre);
        await RegistrarActividadAsync(TipoActividad.ModeloAlta, nombre);
        _altaAnterior = nombre;
        return Respuestas.Ok(Comandos.AltaModelo);
    }

    // CR3. Un campo vacío no se cambia. La imagen se cambia aparte, con SubirImagen.
    private async Task<Trama?> ModificarModeloAsync(LectorDatos datos)
    {
        string nombre = datos.LeerString().Trim();
        string descripcion = datos.LeerString();
        int? precio = datos.LeerIntOpcional();
        DateTime? entrega = datos.LeerFechaOpcional();
        int? stock = datos.LeerIntOpcional();

        if (DescripcionDemasiadoLarga(descripcion))
            return Respuestas.Error(Comandos.ModificarModelo, CodigosError.DatosInvalidos,
                $"La descripción no puede pasar de {RepositorioModelos.BytesMaximoDescripcion} bytes");
        if (entrega < DateTime.Today)
            return Respuestas.Error(Comandos.ModificarModelo, CodigosError.DatosInvalidos,
                "La fecha de entrega no puede ser anterior a hoy");

        (Modelo? modelo, _, _) = await _servidor.Modelos.ObtenerCopiaAsync(nombre);
        if (modelo is null)
            return Respuestas.Error(Comandos.ModificarModelo, CodigosError.ModeloNoExiste,
                $"No existe un modelo llamado '{nombre}'");
        if (modelo.Creador != _usuario)
            return Respuestas.Error(Comandos.ModificarModelo, CodigosError.NoEsDuenio,
                "Solo el creador del modelo puede modificarlo");

        switch (await _servidor.Modelos.ModificarAsync(modelo.Nombre, _usuario!,
                    descripcion.Length == 0 ? null : descripcion, precio, entrega, stock))
        {
            case ResultadoModificacion.NoExiste:
                return Respuestas.Error(Comandos.ModificarModelo, CodigosError.ModeloNoExiste,
                    $"No existe un modelo llamado '{nombre}'");
            case ResultadoModificacion.SinDisponibles:
                return Respuestas.Error(Comandos.ModificarModelo, CodigosError.SinUnidadesDisponibles,
                    "El modelo no tiene unidades disponibles");
            case ResultadoModificacion.StockMenorAReservas:
                return Respuestas.Error(Comandos.ModificarModelo, CodigosError.StockMenorAReservas,
                    "El stock nuevo tiene que ser mayor que las reservas pendientes, confirmadas y vendidas");
        }

        await _servidor.PublicarModeloAsync(modelo.Nombre);
        await RegistrarActividadAsync(TipoActividad.ModeloModificacion, modelo.Nombre);
        return Respuestas.Ok(Comandos.ModificarModelo);
    }

    // CR4. El creador no cambia, así que se puede chequear sobre la copia; si otro lo quitó en el medio,
    // QuitarAsync lo vuelve a mirar y no quita nada.
    private async Task<Trama?> BajaModeloAsync(LectorDatos datos)
    {
        string nombre = datos.LeerString().Trim();

        (Modelo? modelo, _, _) = await _servidor.Modelos.ObtenerCopiaAsync(nombre);
        if (modelo is null)
            return Respuestas.Error(Comandos.BajaModelo, CodigosError.ModeloNoExiste,
                $"No existe un modelo llamado '{nombre}'");
        if (modelo.Creador != _usuario)
            return Respuestas.Error(Comandos.BajaModelo, CodigosError.NoEsDuenio,
                "Solo el creador del modelo puede darlo de baja");
        (bool quitado, string? imagen, bool tieneReservasActivas) =
            await _servidor.Modelos.QuitarAsync(modelo.Nombre, _usuario!);
        if (!quitado)
            return tieneReservasActivas
                ? Respuestas.Error(Comandos.BajaModelo, CodigosError.TieneReservasActivas,
                    "El modelo tiene reservas pendientes, confirmadas o vendidas")
                : Respuestas.Error(Comandos.BajaModelo, CodigosError.ModeloNoExiste,
                    $"No existe un modelo llamado '{nombre}'");

        if (imagen is not null)
            BorrarImagen(imagen);  // SR3

        await _servidor.PublicarModeloAsync(modelo.Nombre);
        await RegistrarActividadAsync(TipoActividad.ModeloBaja, modelo.Nombre);
        return Respuestas.Ok(Comandos.BajaModelo);
    }

    // Pasado el tope, la respuesta de DetalleModelo podría no entrar en una trama y el modelo quedaría ilegible.
    private static bool DescripcionDemasiadoLarga(string descripcion) =>
        Constantes.Codificacion.GetByteCount(descripcion) > RepositorioModelos.BytesMaximoDescripcion;

    // CR7. Filtros combinables; un campo vacío no filtra. Un listado contesta él mismo con
    // Listados.EnviarAsync y devuelve null. Se listan también los agotados: min_disponibles los saca.
    private async Task<Trama?> ListarModelosAsync(LectorDatos datos, CancellationToken token)
    {
        string nombre = datos.LeerString().Trim();
        int? precioMin = datos.LeerIntOpcional();
        int? precioMax = datos.LeerIntOpcional();
        int? minDisponibles = datos.LeerIntOpcional();
        DateTime? entregaHasta = datos.LeerFechaOpcional();

        if (precioMin > precioMax)
            return Respuestas.Error(Comandos.ListarModelos, CodigosError.FiltroInvalido,
                "El precio mínimo no puede superar al máximo");

        await new Listados(_protocolo).EnviarAsync(Comandos.ListarModelos,
            (await _servidor.Modelos.ListarAsync())
                .Where(x => x.Modelo.Nombre.Contains(nombre, StringComparison.OrdinalIgnoreCase)
                    && (precioMin is null || x.Modelo.Precio >= precioMin)
                    && (precioMax is null || x.Modelo.Precio <= precioMax)
                    && (minDisponibles is null || x.Disponibles >= minDisponibles)
                    && (entregaHasta is null || x.Modelo.FechaEntrega <= entregaHasta))
                .OrderBy(x => x.Modelo.Nombre, StringComparer.OrdinalIgnoreCase)
                .Select(x => new EscritorDatos()
                    .EscribirString(x.Modelo.Nombre)
                    .EscribirInt(x.Modelo.Precio)
                    .EscribirFecha(x.Modelo.FechaEntrega)
                    .EscribirInt(x.Disponibles)
                    .EscribirBool(x.Modelo.Imagen is not null)), token);
        return null;
    }
}
