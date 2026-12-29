using InfinityLedger.Api.Data;
using InfinityLedger.Api.Data.Entities;

namespace InfinityLedger.Api.Tests.Facturas;

/// <summary>Cuentas de clientes, proveedores e IVA y tipos de comprobante que necesita la facturación (empresa 1).</summary>
public static class DatosFacturacion
{
    public const int Clientes = 203;
    public const int Proveedores = 206;
    public const int IvaGenerado = 209;
    public const int IvaDescontable = 210;

    public static void Cargar(CodeLedgerContext db, bool conIva = true)
    {
        db.PlanCuentas.AddRange(
            Cuenta(201, "13", null, 2, "ACTIVO", "DEBITO"),
            Cuenta(202, "1305", 201, 3, "ACTIVO", "DEBITO"),
            Cuenta(Clientes, "130505", 202, 4, "ACTIVO", "DEBITO"),
            Cuenta(204, "22", null, 2, "PASIVO", "CREDITO"),
            Cuenta(205, "2205", 204, 3, "PASIVO", "CREDITO"),
            Cuenta(Proveedores, "220505", 205, 4, "PASIVO", "CREDITO"));

        if (conIva)
        {
            db.PlanCuentas.AddRange(
                Cuenta(207, "24", null, 2, "PASIVO", "CREDITO"),
                Cuenta(208, "2408", 207, 3, "PASIVO", "CREDITO"),
                Cuenta(IvaGenerado, "240805", 208, 4, "PASIVO", "CREDITO"),
                Cuenta(IvaDescontable, "240810", 208, 4, "PASIVO", "DEBITO"));
        }

        db.ComprobantesTipos.AddRange(
            new TipoComprobante { IdTipoComprobante = 201, IdEmpresa = 1, Codigo = "FACT", Nombre = "Factura de venta", ConsecutivoActual = 1 },
            new TipoComprobante { IdTipoComprobante = 202, IdEmpresa = 1, Codigo = "COMP", Nombre = "Factura de compra", ConsecutivoActual = 1 },
            new TipoComprobante { IdTipoComprobante = 203, IdEmpresa = 1, Codigo = "EGR", Nombre = "Egreso", ConsecutivoActual = 1 });

        db.SaveChanges();
    }

    private static PlanCuenta Cuenta(int id, string codigo, int? padre, int nivel, string tipo, string naturaleza) => new()
    {
        IdCuenta = id,
        IdEmpresa = 1,
        Codigo = codigo,
        NombreCuenta = $"Cuenta {codigo}",
        IdCuentaPadre = padre,
        Nivel = nivel,
        TipoCuenta = tipo,
        Naturaleza = naturaleza,
        EsMovimiento = nivel == 4,
        PideTercero = nivel == 4,
        PideCentroCosto = false,
        Activo = true,
    };
}
