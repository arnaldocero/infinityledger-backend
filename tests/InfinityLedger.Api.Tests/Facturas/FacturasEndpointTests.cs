using System.Net;
using System.Net.Http.Json;
using InfinityLedger.Api.Facturas;
using InfinityLedger.Api.Tests.Infraestructura;

namespace InfinityLedger.Api.Tests.Facturas;

public class FacturasEndpointTests : IClassFixture<FacturasEndpointTests.ApiConFacturacion>
{
    private readonly ApiConFacturacion _api;

    public FacturasEndpointTests(ApiConFacturacion api)
    {
        _api = api;
    }

    [Fact]
    public async Task Auxiliar_factura_y_recibe_pagos_pero_no_anula()
    {
        var cliente = await _api.ClienteComoAsync(DatosDePrueba.AuxiliarEmpresa1);

        var crear = await cliente.PostAsJsonAsync("/api/facturas", Factura("AUX-1"));
        var creada = (await crear.Content.ReadFromJsonAsync<FacturaDto>())!;
        var id = creada.Factura.IdFactura;
        var pago = await cliente.PostAsJsonAsync($"/api/facturas/{id}/pagos", new RegistrarPagoRequest
        {
            FechaPago = new(2026, 10, 6), Monto = 40, MetodoPago = "EFECTIVO", IdCuenta = DatosDePrueba.CajaGeneral,
        });
        var conPago = (await pago.Content.ReadFromJsonAsync<FacturaDto>())!;
        var anular = await cliente.PostAsync($"/api/facturas/{id}/anular", null);
        var anularPago = await cliente.PostAsync($"/api/facturas/{id}/pagos/{conPago.Pagos[0].IdMovimiento}/anular", null);

        Assert.Equal(HttpStatusCode.Created, crear.StatusCode);
        Assert.Equal(60m, conPago.Factura.SaldoPendiente);
        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden), (anular.StatusCode, anularPago.StatusCode));
    }

    [Fact]
    public async Task Auditor_consulta_facturas_y_cartera_pero_no_registra()
    {
        var cliente = await _api.ClienteComoAsync(DatosDePrueba.AuditorEmpresa1);

        Assert.Equal(HttpStatusCode.OK, (await cliente.GetAsync("/api/facturas?tipo=VENTA")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await cliente.GetAsync("/api/facturas/cartera?tipo=COMPRA&fechaCorte=2026-10-31")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await cliente.PostAsJsonAsync("/api/facturas", Factura("AUD-1"))).StatusCode);
    }

    [Fact]
    public async Task Contador_anula_y_otra_empresa_no_ve_la_factura()
    {
        var contador = await _api.ClienteComoAsync(DatosDePrueba.ContadorEmpresa1);
        var ajeno = await _api.ClienteComoAsync(DatosDePrueba.AdminEmpresa2);
        var creada = (await (await contador.PostAsJsonAsync("/api/facturas", Factura("CON-1"))).Content.ReadFromJsonAsync<FacturaDto>())!;
        var url = $"/api/facturas/{creada.Factura.IdFactura}";

        Assert.Equal(HttpStatusCode.NotFound, (await ajeno.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ajeno.PostAsync($"{url}/anular", null)).StatusCode);
        var anulada = await (await contador.PostAsync($"{url}/anular", null)).Content.ReadFromJsonAsync<FacturaDto>();
        Assert.Equal("ANULADA", anulada!.Factura.Estado);
    }

    [Fact]
    public async Task Datos_invalidos_y_numero_repetido()
    {
        var cliente = await _api.ClienteComoAsync(DatosDePrueba.ContadorEmpresa1);
        await cliente.PostAsJsonAsync("/api/facturas", Factura("REP-1"));

        Assert.Equal(HttpStatusCode.Conflict, (await cliente.PostAsJsonAsync("/api/facturas", Factura("rep-1"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await cliente.PostAsJsonAsync("/api/facturas", Factura("X") with { Lineas = [] })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await cliente.GetAsync("/api/facturas/cartera?tipo=OTRA")).StatusCode);
    }

    private static CrearFacturaRequest Factura(string numero) => new()
    {
        TipoFactura = "VENTA", NumeroFactura = numero, IdTercero = DatosDePrueba.ClienteDemo, FechaEmision = new(2026, 10, 5),
        FechaVencimiento = new(2026, 11, 5), Concepto = "Servicio", Lineas = [new() { IdCuenta = DatosDePrueba.Ventas, Valor = 100 }],
    };

    public class ApiConFacturacion : ApiDePrueba
    {
        public ApiConFacturacion()
        {
            _ = Server; // arranca la API, que carga los datos básicos
            using var db = CrearContexto();
            DatosFacturacion.Cargar(db);
        }
    }
}
