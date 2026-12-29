using System.ComponentModel.DataAnnotations;

namespace InfinityLedger.Api.Facturas;

/// <param name="DiasVencida">Días de mora a hoy; 0 si no está vencida o ya no tiene saldo.</param>
public record FacturaResumenDto(
    int IdFactura,
    string TipoFactura,
    string NumeroFactura,
    int IdTercero,
    string NombreTercero,
    DateOnly FechaEmision,
    DateOnly FechaVencimiento,
    decimal Subtotal,
    decimal Impuestos,
    decimal Total,
    decimal SaldoPendiente,
    string Estado,
    int DiasVencida);

/// <param name="Anulado">El pago está anulado cuando lo está su asiento.</param>
public record PagoDto(
    int IdMovimiento,
    DateOnly FechaPago,
    decimal MontoPagado,
    string MetodoPago,
    string? Observaciones,
    int IdAsiento,
    string Comprobante,
    bool Anulado);

public record FacturaDto(FacturaResumenDto Factura, int? IdAsiento, string? Comprobante, string? Concepto, IReadOnlyList<PagoDto> Pagos);

/// <summary>Qué se vende o se compra: una cuenta de ingreso (venta) o de gasto, costo o activo (compra).</summary>
public record LineaFacturaRequest
{
    [Range(1, int.MaxValue)]
    public int IdCuenta { get; init; }

    public int? IdCentroCosto { get; init; }

    [MaxLength(255)]
    public string? Concepto { get; init; }

    [Range(typeof(decimal), "0.01", "9999999999999.99", ParseLimitsInInvariantCulture = true, ConvertValueInInvariantCulture = true)]
    public decimal Valor { get; init; }
}

public record CrearFacturaRequest
{
    [Required]
    public string TipoFactura { get; init; } = "";

    [Required, MaxLength(50)]
    public string NumeroFactura { get; init; } = "";

    [Range(1, int.MaxValue)]
    public int IdTercero { get; init; }

    public DateOnly FechaEmision { get; init; }

    public DateOnly FechaVencimiento { get; init; }

    [Required, MinLength(3), MaxLength(900)]
    public string Concepto { get; init; } = "";

    [Required, MinLength(1), MaxLength(200)]
    public IReadOnlyList<LineaFacturaRequest> Lineas { get; init; } = [];

    /// <summary>Valor del IVA; 0 si la factura no lo lleva.</summary>
    [Range(typeof(decimal), "0", "9999999999999.99", ParseLimitsInInvariantCulture = true, ConvertValueInInvariantCulture = true)]
    public decimal Impuestos { get; init; }
}

public record RegistrarPagoRequest
{
    public DateOnly FechaPago { get; init; }

    [Range(typeof(decimal), "0.01", "9999999999999.99", ParseLimitsInInvariantCulture = true, ConvertValueInInvariantCulture = true)]
    public decimal Monto { get; init; }

    [Required]
    public string MetodoPago { get; init; } = "";

    /// <summary>Caja o banco por donde entra o sale el dinero.</summary>
    [Range(1, int.MaxValue)]
    public int IdCuenta { get; init; }

    [MaxLength(255)]
    public string? Observaciones { get; init; }
}

public record FiltroFacturas
{
    public string? Tipo { get; init; }

    public string? Estado { get; init; }

    /// <summary>Texto en el número de la factura o el nombre del tercero.</summary>
    public string? Buscar { get; init; }
}

// ----- Reporte de cartera -----

/// <summary>Saldos repartidos por antigüedad a la fecha de corte.</summary>
public record EdadesDto(decimal PorVencer, decimal De1A30, decimal De31A60, decimal De61A90, decimal MasDe90)
{
    public decimal Total => PorVencer + De1A30 + De31A60 + De61A90 + MasDe90;
}

public record FacturaCarteraDto(int IdFactura, string NumeroFactura, DateOnly FechaEmision, DateOnly FechaVencimiento, decimal Total, decimal Saldo, int DiasVencida);

public record CarteraTerceroDto(int IdTercero, string Documento, string NombreTercero, EdadesDto Edades, IReadOnlyList<FacturaCarteraDto> Facturas);

/// <param name="SaldoContable">Saldo de la cuenta de clientes o proveedores según los asientos publicados.</param>
/// <param name="Diferencia">Saldo contable menos cartera: distinta de cero si hay asientos manuales en esa cuenta.</param>
public record CarteraDto(
    string Tipo,
    DateOnly FechaCorte,
    IReadOnlyList<CarteraTerceroDto> Terceros,
    EdadesDto Totales,
    decimal SaldoContable,
    decimal Diferencia);
