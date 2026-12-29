using System.ComponentModel.DataAnnotations;
using InfinityLedger.Api.Comun;
using InfinityLedger.Api.Facturas;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace InfinityLedger.Api.Controllers;

/// <summary>
/// Facturas de venta y compra, sus pagos y la cartera. Todos los roles consultan; ADMIN, CONTADOR y AUXILIAR
/// registran facturas y pagos; solo ADMIN y CONTADOR anulan.
/// </summary>
[ApiController]
[Route("api/facturas")]
[Authorize]
public class FacturasController : ControllerBase
{
    private readonly IServicioFacturas _servicio;

    public FacturasController(IServicioFacturas servicio)
    {
        _servicio = servicio;
    }

    [HttpGet]
    [ProducesResponseType<IReadOnlyList<FacturaResumenDto>>(StatusCodes.Status200OK)]
    public async Task<IReadOnlyList<FacturaResumenDto>> Listar([FromQuery] FiltroFacturas filtro, CancellationToken cancellationToken)
    {
        return await _servicio.ListarAsync(Usuario.IdEmpresa, filtro, cancellationToken);
    }

    [HttpGet("{idFactura:int}")]
    [ProducesResponseType<FacturaDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<FacturaDto>> Obtener(int idFactura, CancellationToken cancellationToken)
    {
        var factura = await _servicio.ObtenerAsync(Usuario.IdEmpresa, idFactura, cancellationToken);
        return factura is null ? NotFound(new { message = "La factura no existe." }) : factura;
    }

    /// <summary>Cartera por edades: tipo VENTA (por cobrar a clientes) o COMPRA (por pagar a proveedores).</summary>
    [HttpGet("cartera")]
    [ProducesResponseType<CarteraDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Cartera([FromQuery, Required] string tipo, [FromQuery] DateOnly? fechaCorte, CancellationToken cancellationToken)
    {
        var resultado = await _servicio.CarteraAsync(Usuario.IdEmpresa, tipo, fechaCorte, cancellationToken);
        return resultado.EsExito ? Ok(resultado.Valor) : this.Error(resultado);
    }

    /// <summary>Registra la factura y publica su asiento contable.</summary>
    [HttpPost]
    [Authorize(Roles = Roles.AdminContadorAuxiliar)]
    [ProducesResponseType<FacturaDto>(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Crear(CrearFacturaRequest request, CancellationToken cancellationToken)
    {
        var resultado = await _servicio.CrearAsync(Usuario, request, cancellationToken);
        return resultado.EsExito
            ? CreatedAtAction(nameof(Obtener), new { idFactura = resultado.Valor!.Factura.IdFactura }, resultado.Valor)
            : this.Error(resultado);
    }

    /// <summary>Anula la factura y su asiento. No se permite si tiene pagos vigentes.</summary>
    [HttpPost("{idFactura:int}/anular")]
    [Authorize(Roles = Roles.AdminOContador)]
    [ProducesResponseType<FacturaDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Anular(int idFactura, CancellationToken cancellationToken)
    {
        var resultado = await _servicio.AnularAsync(Usuario, idFactura, cancellationToken);
        return resultado.EsExito ? Ok(resultado.Valor) : this.Error(resultado);
    }

    /// <summary>Registra un abono o pago total y publica su asiento.</summary>
    [HttpPost("{idFactura:int}/pagos")]
    [Authorize(Roles = Roles.AdminContadorAuxiliar)]
    [ProducesResponseType<FacturaDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> RegistrarPago(int idFactura, RegistrarPagoRequest request, CancellationToken cancellationToken)
    {
        var resultado = await _servicio.RegistrarPagoAsync(Usuario, idFactura, request, cancellationToken);
        return resultado.EsExito ? Ok(resultado.Valor) : this.Error(resultado);
    }

    /// <summary>Anula un pago y su asiento, y devuelve el valor al saldo de la factura.</summary>
    [HttpPost("{idFactura:int}/pagos/{idMovimiento:int}/anular")]
    [Authorize(Roles = Roles.AdminOContador)]
    [ProducesResponseType<FacturaDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> AnularPago(int idFactura, int idMovimiento, CancellationToken cancellationToken)
    {
        var resultado = await _servicio.AnularPagoAsync(Usuario, idFactura, idMovimiento, cancellationToken);
        return resultado.EsExito ? Ok(resultado.Valor) : this.Error(resultado);
    }

    private UsuarioActual Usuario => UsuarioActual.Desde(User, HttpContext);
}
