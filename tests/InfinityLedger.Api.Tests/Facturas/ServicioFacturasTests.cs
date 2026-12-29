using InfinityLedger.Api.Asientos;
using InfinityLedger.Api.Comun;
using InfinityLedger.Api.Data;
using InfinityLedger.Api.Data.Entities;
using InfinityLedger.Api.Facturas;
using InfinityLedger.Api.Tests.Infraestructura;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace InfinityLedger.Api.Tests.Facturas;

public class ServicioFacturasTests
{
    private static readonly UsuarioActual Admin = new(1, 1, null);
    private static readonly DateOnly Emision = new(2026, 9, 10);

    [Fact]
    public async Task Venta_con_iva_genera_su_asiento_cuadrado_y_publicado()
    {
        await using var db = CrearBase();

        var resultado = await Servicio(db).CrearAsync(Admin, Venta("fv-1", 1_000_000, 190_000), default);

        Assert.True(resultado.EsExito, resultado.Mensaje);
        var factura = resultado.Valor!;
        Assert.Equal(("FV-1", "PENDIENTE", 1_190_000m, 1_190_000m), (factura.Factura.NumeroFactura, factura.Factura.Estado, factura.Factura.Total, factura.Factura.SaldoPendiente));
        Assert.Equal("FACT-0001", factura.Comprobante);
        Assert.Equal(
            [(DatosDePrueba.Ventas, 0m, 1_000_000m), (DatosFacturacion.IvaGenerado, 0m, 190_000m), (DatosFacturacion.Clientes, 1_190_000m, 0m)],
            Lineas(db, factura.IdAsiento!.Value));
        Assert.Equal("PUBLICADO", db.AsientosEncabezados.Single(a => a.IdAsiento == factura.IdAsiento).Estado);
    }

    [Fact]
    public async Task Compra_con_iva_debita_gasto_e_iva_descontable_y_acredita_proveedores()
    {
        await using var db = CrearBase();

        var resultado = await Servicio(db).CrearAsync(Admin, Compra("A-55", 200_000, 38_000), default);

        Assert.True(resultado.EsExito, resultado.Mensaje);
        Assert.Equal("COMP-0001", resultado.Valor!.Comprobante);
        Assert.Equal(
            [(DatosDePrueba.Servicios, 200_000m, 0m), (DatosFacturacion.IvaDescontable, 38_000m, 0m), (DatosFacturacion.Proveedores, 0m, 238_000m)],
            Lineas(db, resultado.Valor.IdAsiento!.Value));
    }

    [Fact]
    public async Task Abonos_parciales_bajan_el_saldo_hasta_pagar_la_factura()
    {
        await using var db = CrearBase();
        var servicio = Servicio(db);
        var id = await CrearVenta(servicio);

        var abono = await servicio.RegistrarPagoAsync(Admin, id, Pago(400_000), default);
        var resto = await servicio.RegistrarPagoAsync(Admin, id, Pago(600_000), default);

        Assert.True(abono.EsExito, abono.Mensaje);
        Assert.Equal(("PAGADA_PARCIAL", 600_000m), (abono.Valor!.Factura.Estado, abono.Valor.Factura.SaldoPendiente));
        Assert.Equal(("PAGADA_TOTAL", 0m), (resto.Valor!.Factura.Estado, resto.Valor.Factura.SaldoPendiente));
        Assert.Equal(["ING-0005", "ING-0006"], resto.Valor.Pagos.Select(p => p.Comprobante));
        Assert.Equal([(DatosDePrueba.CajaGeneral, 400_000m, 0m), (DatosFacturacion.Clientes, 0m, 400_000m)], Lineas(db, abono.Valor.Pagos[0].IdAsiento));
    }

    [Fact]
    public async Task Pago_de_una_compra_sale_de_caja_con_comprobante_de_egreso()
    {
        await using var db = CrearBase();
        var servicio = Servicio(db);
        var id = (await servicio.CrearAsync(Admin, Compra("A-1", 200_000), default)).Valor!.Factura.IdFactura;

        var pago = await servicio.RegistrarPagoAsync(Admin, id, Pago(200_000), default);

        Assert.True(pago.EsExito, pago.Mensaje);
        Assert.Equal("EGR-0001", pago.Valor!.Pagos.Single().Comprobante);
        Assert.Equal([(DatosDePrueba.CajaGeneral, 0m, 200_000m), (DatosFacturacion.Proveedores, 200_000m, 0m)], Lineas(db, pago.Valor.Pagos[0].IdAsiento));
    }

    [Fact]
    public async Task Un_pago_mayor_al_saldo_no_deja_rastro_ni_gasta_consecutivo()
    {
        await using var db = CrearBase();
        var servicio = Servicio(db);
        var id = await CrearVenta(servicio);

        var pago = await servicio.RegistrarPagoAsync(Admin, id, Pago(1_000_001), default);

        Assert.Contains("supera el saldo pendiente (1.000.000,00)", pago.Mensaje);
        Assert.Empty(db.CarteraMovimientos);
        Assert.Equal(5, db.ComprobantesTipos.AsNoTracking().Single(t => t.IdTipoComprobante == DatosDePrueba.TipoIngreso).ConsecutivoActual);
    }

    [Fact]
    public async Task Dos_abonos_simultaneos_no_pueden_superar_el_saldo()
    {
        var nombre = Guid.NewGuid().ToString();
        await using var db1 = CrearBase(nombre);
        await using var db2 = Contexto(nombre);
        var id = await CrearVenta(Servicio(db1));
        db1.ChangeTracker.Clear();

        // db1 conserva en memoria el saldo de 1.000.000 mientras otro usuario abona 700.000.
        _ = db1.Facturas.Single(f => f.IdFactura == id);
        var otro = await Servicio(db2).RegistrarPagoAsync(Admin, id, Pago(700_000), default);
        var mio = await Servicio(db1).RegistrarPagoAsync(Admin, id, Pago(700_000), default);

        Assert.True(otro.EsExito, otro.Mensaje);
        Assert.Contains("supera el saldo pendiente (300.000,00)", mio.Mensaje);
        await using var db3 = Contexto(nombre);
        Assert.Equal(300_000m, db3.Facturas.Single(f => f.IdFactura == id).SaldoPendiente);
        // La base en memoria no revierte lo guardado a medias (MariaDB sí, con su transacción),
        // así que aquí no se puede comprobar que el segundo pago no dejó filas.
    }

    [Fact]
    public async Task Anular_un_pago_devuelve_el_saldo_y_no_se_puede_repetir()
    {
        await using var db = CrearBase();
        var servicio = Servicio(db);
        var id = await CrearVenta(servicio);
        var pago = (await servicio.RegistrarPagoAsync(Admin, id, Pago(400_000), default)).Valor!.Pagos.Single();

        var primera = await servicio.AnularPagoAsync(Admin, id, pago.IdMovimiento, default);
        var segunda = await servicio.AnularPagoAsync(Admin, id, pago.IdMovimiento, default);

        Assert.Equal(("PENDIENTE", 1_000_000m, true), (primera.Valor!.Factura.Estado, primera.Valor.Factura.SaldoPendiente, primera.Valor.Pagos.Single().Anulado));
        Assert.Contains("ya está anulado", segunda.Mensaje);
        Assert.Equal(1_000_000m, db.Facturas.AsNoTracking().Single(f => f.IdFactura == id).SaldoPendiente);
    }

    [Fact]
    public async Task Una_factura_solo_se_anula_sin_pagos_vigentes_y_arrastra_su_asiento()
    {
        await using var db = CrearBase();
        var servicio = Servicio(db);
        var id = await CrearVenta(servicio);
        var pago = (await servicio.RegistrarPagoAsync(Admin, id, Pago(400_000), default)).Valor!.Pagos.Single();

        var conPago = await servicio.AnularAsync(Admin, id, default);
        await servicio.AnularPagoAsync(Admin, id, pago.IdMovimiento, default);
        var anulada = await servicio.AnularAsync(Admin, id, default);
        var pagoTardio = await servicio.RegistrarPagoAsync(Admin, id, Pago(1), default);

        Assert.Contains("anule primero los pagos", conPago.Mensaje);
        Assert.Equal(("ANULADA", 0m), (anulada.Valor!.Factura.Estado, anulada.Valor.Factura.SaldoPendiente));
        Assert.Equal("ANULADO", db.AsientosEncabezados.AsNoTracking().Single(a => a.IdAsiento == anulada.Valor.IdAsiento).Estado);
        Assert.Contains("está anulada", pagoTardio.Mensaje);
    }

    [Fact]
    public async Task Los_asientos_de_facturas_y_pagos_no_se_anulan_por_separado()
    {
        await using var db = CrearBase();
        var servicio = Servicio(db);
        var id = await CrearVenta(servicio);
        var factura = (await servicio.RegistrarPagoAsync(Admin, id, Pago(400_000), default)).Valor!;
        var asientos = new ServicioAsientos(db);

        var deFactura = await asientos.AnularAsync(Admin, factura.IdAsiento!.Value, default);
        var dePago = await asientos.AnularAsync(Admin, factura.Pagos[0].IdAsiento, default);

        Assert.Contains("anule la factura", deFactura.Mensaje);
        Assert.Contains("anule el pago", dePago.Mensaje);
    }

    [Fact]
    public async Task Reglas_al_crear()
    {
        await using var db = CrearBase();
        var servicio = Servicio(db);
        await CrearVenta(servicio);

        async Task<string?> Error(CrearFacturaRequest r) => (await servicio.CrearAsync(Admin, r, default)).Mensaje;

        Assert.Contains("Ya existe la factura de venta FV-1", await Error(Venta("FV-1", 10)));
        Assert.Contains("vencimiento", await Error(Venta("X", 10) with { FechaVencimiento = Emision.AddDays(-1) }));
        Assert.Contains("no está marcado como cliente", await Error(Venta("X", 10) with { IdTercero = DatosDePrueba.ProveedorDemo }));
        Assert.Contains("El tercero no existe", await Error(Venta("X", 10) with { IdTercero = DatosDePrueba.TerceroEmpresa2 }));
        Assert.Contains("use una cuenta de ingresos", await Error(Venta("X", 10) with { Lineas = [new() { IdCuenta = DatosDePrueba.CajaGeneral, Valor = 10 }] }));
        Assert.Contains("agosto 2026 está cerrado", await Error(Venta("X", 10) with { FechaEmision = new(2026, 8, 5) }));
        Assert.Single(db.Facturas.AsNoTracking());
    }

    [Fact]
    public async Task Sin_cuenta_de_iva_se_explica_que_falta_y_se_puede_facturar_sin_iva()
    {
        await using var db = CrearBase(conIva: false);
        var servicio = Servicio(db);

        var conIva = await servicio.CrearAsync(Admin, Venta("FV-1", 100, 19), default);
        var sinIva = await servicio.CrearAsync(Admin, Venta("FV-1", 100), default);

        Assert.Contains("Falta la cuenta 240805 (IVA generado)", conIva.Mensaje);
        Assert.True(sinIva.EsExito, sinIva.Mensaje);
    }

    [Fact]
    public async Task Reglas_del_pago()
    {
        await using var db = CrearBase();
        var servicio = Servicio(db);
        var id = await CrearVenta(servicio);

        async Task<string?> Error(RegistrarPagoRequest r) => (await servicio.RegistrarPagoAsync(Admin, id, r, default)).Mensaje;

        Assert.Contains("caja o bancos", await Error(Pago(1) with { IdCuenta = DatosDePrueba.Ventas }));
        Assert.Contains("anterior a la emisión", await Error(Pago(1) with { FechaPago = Emision.AddDays(-1) }));
        Assert.Contains("Método de pago", await Error(Pago(1) with { MetodoPago = "TRUEQUE" }));
        Assert.Contains("máximo 2 decimales", await Error(Pago(1.005m)));
        Assert.Equal(TipoError.NoEncontrado, (await servicio.RegistrarPagoAsync(new(3, 2, null), id, Pago(1), default)).Error);
    }

    [Fact]
    public async Task Cartera_por_edades_a_una_fecha_de_corte_coincide_con_la_contabilidad()
    {
        await using var db = CrearBase();
        var servicio = Servicio(db);
        // Vencimientos: 10-oct (21 días al corte del 31-oct), 1-sep (60 días) y 30-nov (por vencer).
        var a = await CrearVenta(servicio);
        await servicio.CrearAsync(Admin, Venta("FV-2", 500_000) with { FechaEmision = new(2026, 9, 1), FechaVencimiento = new(2026, 9, 1) }, default);
        await servicio.CrearAsync(Admin, Venta("FV-3", 300_000) with { FechaVencimiento = new(2026, 11, 30) }, default);
        await servicio.RegistrarPagoAsync(Admin, a, Pago(400_000) with { FechaPago = new(2026, 10, 20) }, default);

        var octubre = (await servicio.CarteraAsync(1, "venta", new(2026, 10, 31), default)).Valor!;
        var antesDelPago = (await servicio.CarteraAsync(1, "VENTA", new(2026, 10, 15), default)).Valor!;

        Assert.Equal(new EdadesDto(300_000, 600_000, 500_000, 0, 0), octubre.Totales);
        Assert.Equal((1_400_000m, 0m), (octubre.SaldoContable, octubre.Diferencia));
        Assert.Equal(("900123456-8", 3), (octubre.Terceros.Single().Documento, octubre.Terceros[0].Facturas.Count));
        Assert.Equal((1_800_000m, 0m), (antesDelPago.Totales.Total, antesDelPago.Diferencia));
    }

    [Fact]
    public async Task Cartera_omite_pagadas_y_anuladas_y_avisa_de_asientos_manuales()
    {
        await using var db = CrearBase();
        var servicio = Servicio(db);
        var pagada = await CrearVenta(servicio);
        await servicio.RegistrarPagoAsync(Admin, pagada, Pago(1_000_000), default);
        var anulada = (await servicio.CrearAsync(Admin, Venta("FV-2", 50), default)).Valor!.Factura.IdFactura;
        await servicio.AnularAsync(Admin, anulada, default);
        await new ServicioAsientos(db).CrearAsync(Admin, new GuardarAsientoRequest
        {
            IdTipoComprobante = DatosDePrueba.TipoNota, FechaAsiento = Emision, ConceptoGeneral = "Ajuste manual", Publicar = true,
            Lineas =
            [
                new() { IdCuenta = DatosFacturacion.Clientes, Debe = 700, IdTercero = DatosDePrueba.ClienteDemo },
                new() { IdCuenta = DatosDePrueba.CajaGeneral, Haber = 700 },
            ],
        }, default);

        var cartera = (await servicio.CarteraAsync(1, "VENTA", new(2026, 10, 31), default)).Valor!;

        Assert.Empty(cartera.Terceros);
        Assert.Equal((700m, 700m), (cartera.SaldoContable, cartera.Diferencia));
    }

    private static async Task<int> CrearVenta(ServicioFacturas servicio)
    {
        var resultado = await servicio.CrearAsync(Admin, Venta("FV-1", 1_000_000), default);
        Assert.True(resultado.EsExito, resultado.Mensaje);
        return resultado.Valor!.Factura.IdFactura;
    }

    private static CrearFacturaRequest Venta(string numero, decimal valor, decimal iva = 0) => new()
    {
        TipoFactura = "VENTA", NumeroFactura = numero, IdTercero = DatosDePrueba.ClienteDemo, FechaEmision = Emision,
        FechaVencimiento = new(2026, 10, 10), Concepto = "Desarrollo de software", Impuestos = iva,
        Lineas = [new() { IdCuenta = DatosDePrueba.Ventas, Valor = valor }],
    };

    private static CrearFacturaRequest Compra(string numero, decimal valor, decimal iva = 0) => Venta(numero, valor, iva) with
    {
        TipoFactura = "COMPRA", IdTercero = DatosDePrueba.ProveedorDemo, Concepto = "Internet",
        Lineas = [new() { IdCuenta = DatosDePrueba.Servicios, IdCentroCosto = DatosDePrueba.CentroAdministracion, Valor = valor }],
    };

    private static RegistrarPagoRequest Pago(decimal monto) => new()
    {
        FechaPago = new(2026, 9, 20), Monto = monto, MetodoPago = "transferencia", IdCuenta = DatosDePrueba.CajaGeneral,
    };

    private static (int, decimal, decimal)[] Lineas(CodeLedgerContext db, int idAsiento) => db.AsientosDetalles.AsNoTracking()
        .Where(d => d.IdAsiento == idAsiento).OrderBy(d => d.IdAsientoDetalle).AsEnumerable()
        .Select(d => (d.IdCuenta, d.Debe ?? 0, d.Haber ?? 0)).ToArray();

    private static ServicioFacturas Servicio(CodeLedgerContext db) =>
        new(db, new ServicioAsientos(db), Options.Create(new FacturacionOpciones()), TimeProvider.System);

    private static CodeLedgerContext CrearBase(string? nombre = null, bool conIva = true)
    {
        var db = Contexto(nombre ?? Guid.NewGuid().ToString());
        DatosDePrueba.Cargar(db);
        DatosFacturacion.Cargar(db, conIva);
        return db;
    }

    private static CodeLedgerContext Contexto(string nombre) =>
        new(new DbContextOptionsBuilder<CodeLedgerContext>().UseInMemoryDatabase(nombre).Options);
}
