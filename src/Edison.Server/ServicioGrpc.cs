using Edison.Contratos;
using Edison.Domain;
using Grpc.Core;
using static Edison.Contratos.Edison;

namespace Edison.Server;

// edison.proto (§7.3). Lo llaman pagos y el backend web; comparte los repositorios con el listener TCP.
public class ServicioGrpc : EdisonBase
{
    private readonly RepositorioModelos _modelos;
    private readonly RepositorioUsuarios _usuarios;

    public ServicioGrpc(RepositorioModelos modelos, RepositorioUsuarios usuarios)
    {
        _modelos = modelos;
        _usuarios = usuarios;
    }

    // Contraseñas en texto plano, como en el Ob2 (§6.7).
    public override async Task<LoginRespuesta> Login(LoginPedido pedido, ServerCallContext contexto)
    {
        if (await _usuarios.ValidarAsync(pedido.Usuario.Trim(), pedido.Password) is null)
            throw new RpcException(new Status(StatusCode.Unauthenticated, "Usuario o contraseña incorrectos"));
        return new LoginRespuesta();
    }

    public override async Task<CatalogoRespuesta> Catalogo(CatalogoPedido pedido, ServerCallContext contexto)
    {
        var respuesta = new CatalogoRespuesta();
        foreach ((Modelo modelo, int disponibles) in (await _modelos.ListarAsync()).OrderBy(m => m.Modelo.Nombre))
            respuesta.Modelos.Add(new ModeloCatalogo
            {
                // CWP2: el nombre es el id del catálogo (§7.3).
                Id = modelo.Nombre, Nombre = modelo.Nombre,
                Precio = modelo.Precio, Disponibles = disponibles
            });
        return respuesta;
    }

    public override async Task<ReservasConfirmadasRespuesta> ReservasConfirmadas(ReservasConfirmadasPedido pedido,
        ServerCallContext contexto)
    {
        var respuesta = new ReservasConfirmadasRespuesta();
        foreach ((int id, string modelo, int precio, bool tienePago) in
                 await _modelos.ListarConfirmadasDeAsync(pedido.Usuario))
            respuesta.Reservas.Add(new ReservaDeUsuario
            {
                ReservaId = id, Modelo = modelo, Precio = precio, TienePago = tienePago
            });
        return respuesta;
    }

    public override async Task<AsociarPagoRespuesta> AsociarPago(AsociarPagoPedido pedido, ServerCallContext contexto)
    {
        (ResultadoAsociacion resultado, int monto) =
            await _modelos.AsociarPagoAsync(pedido.ReservaId, pedido.Usuario, pedido.PagoId);
        return resultado switch
        {
            ResultadoAsociacion.Ok => new AsociarPagoRespuesta { Monto = monto },
            // Sin decir si no existe o es de otro usuario (§7.3).
            ResultadoAsociacion.NoExiste => throw new RpcException(new Status(StatusCode.NotFound,
                $"El usuario no tiene una reserva {pedido.ReservaId}")),
            _ => throw new RpcException(new Status(StatusCode.FailedPrecondition,
                $"La reserva {pedido.ReservaId} no está confirmada o ya tiene un pago asociado"))
        };
    }

    public override async Task<LiberarPagoRespuesta> LiberarPago(LiberarPagoPedido pedido, ServerCallContext contexto)
    {
        if (!await _modelos.LiberarPagoAsync(pedido.ReservaId, pedido.PagoId))
            throw new RpcException(new Status(StatusCode.FailedPrecondition,
                $"La reserva {pedido.ReservaId} no está confirmada con el pago {pedido.PagoId}"));
        return new LiberarPagoRespuesta();
    }

    // SGP3: la existencia de la reserva la contesta el dueño de la base, porque pagos solo tiene
    // edison_pagos (§7.6). NotFound es el único error esperado; el cliente lo traduce a 404.
    public override async Task<ExisteReservaRespuesta> ExisteReserva(ExisteReservaPedido pedido,
        ServerCallContext contexto)
    {
        if (!await _modelos.ExisteReservaAsync(pedido.ReservaId))
            throw new RpcException(new Status(StatusCode.NotFound, $"No existe la reserva {pedido.ReservaId}"));
        return new ExisteReservaRespuesta();
    }
}
