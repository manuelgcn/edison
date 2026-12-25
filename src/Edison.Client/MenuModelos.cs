using System.Globalization;
using Edison.Protocol;

namespace Edison.Client;

// CR2–CR4 y CR7 — Juan Manuel. SubirImagen, DetalleModelo y DescargarImagen (CR8) — Manuel.
public sealed class MenuModelos
{
    private readonly Cliente _cliente;
    private readonly string _carpetaDescargas;

    public MenuModelos(Cliente cliente, string carpetaDescargas)
    {
        _cliente = cliente;
        _carpetaDescargas = carpetaDescargas;
    }

    public Task MostrarAsync() => Menu.MostrarAsync("Modelos", "Volver",
        ("Alta de modelo", AltaModeloAsync),
        ("Modificar modelo", ModificarModeloAsync),
        ("Baja de modelo", BajaModeloAsync),
        ("Subir imagen de un modelo", SubirImagenAsync),
        ("Buscar modelos", ListarModelosAsync),
        ("Ver detalle de un modelo", DetalleModeloAsync),
        ("Descargar imagen de un modelo", DescargarImagenAsync));

    // Un dato mal escrito cancela el alta en vez de volver a pedirlo: así un Ctrl+Z (ReadLine null)
    // no deja el menú preguntando para siempre.
    private async Task AltaModeloAsync()
    {
        string nombre = Leer("Nombre");
        string descripcion = Leer("Descripción");

        if (!TryPrecio(Leer("Precio en USD (ej. 45000,50)"), out int precio))
        {
            Console.WriteLine("Precio inválido.");
            return;
        }

        if (!DateTime.TryParseExact(Leer("Fecha de entrega (dd/mm/aaaa)"), "dd/MM/yyyy",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime entrega))
        {
            Console.WriteLine("Fecha inválida.");
            return;
        }

        if (!int.TryParse(Leer("Stock inicial"), NumberStyles.None, CultureInfo.InvariantCulture, out int stock))
        {
            Console.WriteLine("Stock inválido.");
            return;
        }

        try
        {
            await _cliente.EnviarAsync(Comandos.AltaModelo, new EscritorDatos()
                .EscribirString(nombre)
                .EscribirString(descripcion)
                .EscribirInt(precio)
                .EscribirFecha(entrega)
                .EscribirInt(stock), CancellationToken.None);
        }
        catch (ArgumentOutOfRangeException)
        {
            // La trama se arma entera antes de escribir en el socket, así que la conexión sigue sana.
            Console.WriteLine("Los datos no entran en una trama: acortá la descripción.");
            return;
        }

        Console.WriteLine($"Modelo '{nombre}' dado de alta.");

        string ruta = Leer("Ruta de la imagen (vacío para no subir)");
        if (ruta.Length > 0)
            await SubirImagenAsync(nombre, ruta);
    }

    private static string Leer(string etiqueta)
    {
        Console.Write($"{etiqueta}: ");
        return Console.ReadLine()?.Trim() ?? "";
    }

    // El precio viaja en centavos. Acepta coma o punto decimal, sin signo y con hasta dos decimales.
    private static bool TryPrecio(string texto, out int centavos)
    {
        centavos = 0;
        if (!decimal.TryParse(texto.Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out decimal dolares))
            return false;

        // Antes de multiplicar: cerca de decimal.MaxValue, "* 100" tira OverflowException.
        if (dolares > int.MaxValue / 100m)
            return false;

        decimal enCentavos = dolares * 100;
        if (enCentavos != decimal.Truncate(enCentavos) || enCentavos > int.MaxValue)
            return false;

        centavos = (int)enCentavos;
        return true;
    }

    // Lo que se deja vacío viaja vacío y el servidor no lo cambia. El nombre no se modifica.
    private async Task ModificarModeloAsync()
    {
        string nombre = Leer("Modelo");
        Console.WriteLine("Dejá vacío lo que no quieras cambiar.");
        string descripcion = Leer("Descripción");

        int? precio = null;
        string texto = Leer("Precio en USD (ej. 45000,50)");
        if (texto.Length > 0)
        {
            if (!TryPrecio(texto, out int valor))
            {
                Console.WriteLine("Precio inválido.");
                return;
            }
            precio = valor;
        }

        DateTime? entrega = null;
        texto = Leer("Fecha de entrega (dd/mm/aaaa)");
        if (texto.Length > 0)
        {
            if (!DateTime.TryParseExact(texto, "dd/MM/yyyy", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out DateTime valor))
            {
                Console.WriteLine("Fecha inválida.");
                return;
            }
            entrega = valor;
        }

        int? stock = null;
        texto = Leer("Stock");
        if (texto.Length > 0)
        {
            if (!int.TryParse(texto, NumberStyles.None, CultureInfo.InvariantCulture, out int valor))
            {
                Console.WriteLine("Stock inválido.");
                return;
            }
            stock = valor;
        }

        try
        {
            await _cliente.EnviarAsync(Comandos.ModificarModelo, new EscritorDatos()
                .EscribirString(nombre)
                .EscribirString(descripcion)
                .EscribirIntOpcional(precio)
                .EscribirFechaOpcional(entrega)
                .EscribirIntOpcional(stock), CancellationToken.None);
        }
        catch (ArgumentOutOfRangeException)
        {
            Console.WriteLine("Los datos no entran en una trama: acortá la descripción.");
            return;
        }

        Console.WriteLine($"Modelo '{nombre}' modificado.");

        string ruta = Leer("Ruta de la nueva imagen (vacío para no cambiarla)");
        if (ruta.Length > 0)
            await SubirImagenAsync(nombre, ruta);
    }

    private async Task BajaModeloAsync()
    {
        string nombre = Leer("Modelo");
        if (!Leer($"¿Dar de baja '{nombre}'? No se puede deshacer (s/n)").Equals("s", StringComparison.OrdinalIgnoreCase))
            return;

        await _cliente.EnviarAsync(Comandos.BajaModelo, new EscritorDatos().EscribirString(nombre), CancellationToken.None);
        Console.WriteLine($"Modelo '{nombre}' dado de baja.");
    }

    // También reemplaza la imagen de un modelo que ya tiene (CR3).
    private Task SubirImagenAsync() => SubirImagenAsync(Leer("Modelo"), Leer("Ruta de la imagen"));

    private async Task SubirImagenAsync(string modelo, string ruta)
    {
        // Pegada desde el Explorador, la ruta viene entre comillas.
        ruta = ruta.Trim('"');
        if (!File.Exists(ruta))
        {
            Console.WriteLine("No existe el archivo.");
            return;
        }

        // El tamaño viaja como int: sin este chequeo EscribirMetadatos tira OverflowException.
        if (new FileInfo(ruta).Length > int.MaxValue)
        {
            Console.WriteLine("El archivo es demasiado grande: pesa 2 GB o más.");
            return;
        }

        await _cliente.SubirArchivoAsync(Comandos.SubirImagen, TransferenciaArchivos.EscribirMetadatos(
            new EscritorDatos().EscribirString(modelo), ruta), ruta, CancellationToken.None);
        Console.WriteLine($"Imagen de '{modelo}' subida.");
    }

    // CR7. Como en ModificarModelo, lo que se deja vacío viaja vacío y no filtra.
    private async Task ListarModelosAsync()
    {
        Console.WriteLine("Dejá vacío el filtro que no quieras usar.");
        string nombre = Leer("Nombre contiene");

        int? precioMin = null, precioMax = null, minDisponibles = null;
        DateTime? entregaHasta = null;

        string texto = Leer("Precio mínimo en USD");
        if (texto.Length > 0)
        {
            if (!TryPrecio(texto, out int valor))
            {
                Console.WriteLine("Precio inválido.");
                return;
            }
            precioMin = valor;
        }

        texto = Leer("Precio máximo en USD");
        if (texto.Length > 0)
        {
            if (!TryPrecio(texto, out int valor))
            {
                Console.WriteLine("Precio inválido.");
                return;
            }
            precioMax = valor;
        }

        texto = Leer("Mínimo de unidades disponibles");
        if (texto.Length > 0)
        {
            if (!int.TryParse(texto, NumberStyles.None, CultureInfo.InvariantCulture, out int valor))
            {
                Console.WriteLine("Cantidad inválida.");
                return;
            }
            minDisponibles = valor;
        }

        texto = Leer("Entrega hasta (dd/mm/aaaa)");
        if (texto.Length > 0)
        {
            if (!DateTime.TryParseExact(texto, "dd/MM/yyyy", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out DateTime valor))
            {
                Console.WriteLine("Fecha inválida.");
                return;
            }
            entregaHasta = valor;
        }

        List<LectorDatos> modelos = await _cliente.EnviarListadoAsync(Comandos.ListarModelos, new EscritorDatos()
            .EscribirString(nombre)
            .EscribirIntOpcional(precioMin)
            .EscribirIntOpcional(precioMax)
            .EscribirIntOpcional(minDisponibles)
            .EscribirFechaOpcional(entregaHasta), CancellationToken.None);

        if (modelos.Count == 0)
        {
            Console.WriteLine("No hay modelos que cumplan los filtros.");
            return;
        }

        Console.WriteLine();
        Console.WriteLine($"{"Modelo",-25} {"Precio (USD)",15} {"Entrega",-10} {"Disp.",6}  Imagen");
        foreach (LectorDatos datos in modelos)
        {
            string modelo = datos.LeerString();
            decimal precio = datos.LeerInt() / 100m;
            DateTime entrega = datos.LeerFecha();
            int disponibles = datos.LeerInt();
            bool tieneImagen = datos.LeerBool();
            Console.WriteLine($"{modelo,-25} {precio,15:N2} {entrega:dd/MM/yyyy} {disponibles,6}  {(tieneImagen ? "sí" : "no")}");
        }
    }

    private async Task DetalleModeloAsync()
    {
        LectorDatos datos = await _cliente.EnviarAsync(Comandos.DetalleModelo,
            new EscritorDatos().EscribirString(Leer("Modelo")), CancellationToken.None);

        string nombre = datos.LeerString();
        Console.WriteLine();
        Console.WriteLine($"Modelo:       {nombre}");
        Console.WriteLine($"Descripción:  {datos.LeerString()}");
        Console.WriteLine($"Precio:       USD {datos.LeerInt() / 100m:N2}");
        Console.WriteLine($"Entrega:      {datos.LeerFecha():dd/MM/yyyy}");
        Console.WriteLine($"Stock:        {datos.LeerInt()}");
        Console.WriteLine($"Disponibles:  {datos.LeerInt()}");
        Console.WriteLine($"Reservadas:   {datos.LeerInt()}");
        Console.WriteLine($"Creador:      {datos.LeerString()}");
        bool tieneImagen = datos.LeerBool();
        Console.WriteLine($"Imagen:       {(tieneImagen ? "sí" : "no")}");

        if (tieneImagen && Leer("¿Descargar la imagen? (s/n)").Equals("s", StringComparison.OrdinalIgnoreCase))
            await DescargarImagenAsync(nombre);
    }

    private Task DescargarImagenAsync() => DescargarImagenAsync(Leer("Modelo"));

    private async Task DescargarImagenAsync(string modelo)
    {
        // Si ya hay una descarga con el mismo nombre, se pisa: es la imagen más nueva del modelo.
        string ruta = await _cliente.DescargarArchivoAsync(Comandos.DescargarImagen,
            new EscritorDatos().EscribirString(modelo), _carpetaDescargas, CancellationToken.None);
        Console.WriteLine($"Imagen guardada en {ruta}.");
    }
}
