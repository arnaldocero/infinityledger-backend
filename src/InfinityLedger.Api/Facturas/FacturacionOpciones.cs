namespace InfinityLedger.Api.Facturas;

/// <summary>
/// Sección "Facturacion" de la configuración: cuentas y tipos de comprobante de los asientos automáticos.
/// Los valores por defecto son los códigos del PUC colombiano y los tipos de comprobante del seed.
/// </summary>
public class FacturacionOpciones
{
    public const string Seccion = "Facturacion";

    public string CuentaClientes { get; set; } = "130505";

    public string CuentaProveedores { get; set; } = "220505";

    public string CuentaIvaGenerado { get; set; } = "240805";

    public string CuentaIvaDescontable { get; set; } = "240810";

    /// <summary>Grupo del PUC de caja y bancos: los pagos solo pueden usar auxiliares de este grupo.</summary>
    public string GrupoDisponible { get; set; } = "11";

    public string ComprobanteVenta { get; set; } = "FACT";

    public string ComprobanteCompra { get; set; } = "COMP";

    /// <summary>Recaudo de una factura de venta.</summary>
    public string ComprobanteRecaudo { get; set; } = "ING";

    /// <summary>Pago de una factura de compra.</summary>
    public string ComprobantePago { get; set; } = "EGR";
}
