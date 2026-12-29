using System.Globalization;
using InfinityLedger.Api.Asientos;
using InfinityLedger.Api.Comun;
using InfinityLedger.Api.Data;
using InfinityLedger.Api.Data.Entities;
using InfinityLedger.Api.Reportes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace InfinityLedger.Api.Facturas;

public interface IServicioFacturas
{
    Task<IReadOnlyList<FacturaResumenDto>> ListarAsync(int idEmpresa, FiltroFacturas filtro, CancellationToken cancellationToken);

    Task<FacturaDto?> ObtenerAsync(int idEmpresa, int idFactura, CancellationToken cancellationToken);

    Task<Resultado<FacturaDto>> CrearAsync(UsuarioActual usuario, CrearFacturaRequest request, CancellationToken cancellationToken);

    Task<Resultado<FacturaDto>> AnularAsync(UsuarioActual usuario, int idFactura, CancellationToken cancellationToken);

    Task<Resultado<FacturaDto>> RegistrarPagoAsync(UsuarioActual usuario, int idFactura, RegistrarPagoRequest request, CancellationToken cancellationToken);

    Task<Resultado<FacturaDto>> AnularPagoAsync(UsuarioActual usuario, int idFactura, int idMovimiento, CancellationToken cancellationToken);

    Task<Resultado<CarteraDto>> CarteraAsync(int idEmpresa, string tipo, DateOnly? fechaCorte, CancellationToken cancellationToken);
}

/// <summary>
/// Facturas de venta y compra con sus pagos. Cada documento se guarda junto con su asiento publicado,
/// en la misma transacción; al anularlo se anula también el asiento.
/// </summary>
public class ServicioFacturas : IServicioFacturas
{
    public const string Venta = "VENTA";
    public const string Compra = "COMPRA";

    public const string Pendiente = "PENDIENTE";
    public const string PagadaParcial = "PAGADA_PARCIAL";
    public const string PagadaTotal = "PAGADA_TOTAL";
    public const string Anulada = "ANULADA";

    private static readonly HashSet<string> MetodosPago = ["EFECTIVO", "TRANSFERENCIA", "CHEQUE", "TARJETA"];
    private static readonly HashSet<string> TiposCuentaVenta = ["INGRESO"];
    private static readonly HashSet<string> TiposCuentaCompra = ["GASTO", "COSTO_VENTAS", "COSTO_PRODUCCION", "ACTIVO"];
    private static readonly CultureInfo Colombia = CultureInfo.GetCultureInfo("es-CO");

    private readonly CodeLedgerContext _db;
    private readonly IServicioAsientos _asientos;
    private readonly FacturacionOpciones _opciones;
    private readonly TimeProvider _reloj;

    public ServicioFacturas(CodeLedgerContext db, IServicioAsientos asientos, IOptions<FacturacionOpciones> opciones, TimeProvider reloj)
    {
        _db = db;
        _asientos = asientos;
        _opciones = opciones.Value;
        _reloj = reloj;
    }

    private DateOnly Hoy => DateOnly.FromDateTime(_reloj.GetLocalNow().DateTime);

    public async Task<IReadOnlyList<FacturaResumenDto>> ListarAsync(int idEmpresa, FiltroFacturas filtro, CancellationToken cancellationToken)
    {
        var consulta = _db.Facturas.AsNoTracking().Include(f => f.IdTerceroNavigation).Where(f => f.IdEmpresa == idEmpresa);

        if (!string.IsNullOrWhiteSpace(filtro.Tipo))
        {
            var tipo = filtro.Tipo.Trim().ToUpperInvariant();
            consulta = consulta.Where(f => f.TipoFactura == tipo);
        }

        if (!string.IsNullOrWhiteSpace(filtro.Estado))
        {
            var estado = filtro.Estado.Trim().ToUpperInvariant();
            consulta = consulta.Where(f => f.Estado == estado);
        }

        if (!string.IsNullOrWhiteSpace(filtro.Buscar))
        {
            var texto = filtro.Buscar.Trim();
            consulta = consulta.Where(f => f.NumeroFactura.Contains(texto) || f.IdTerceroNavigation.NombreRazonSocial.Contains(texto));
        }

        var facturas = await consulta
            .OrderByDescending(f => f.FechaEmision).ThenByDescending(f => f.IdFactura)
            .ToListAsync(cancellationToken);

        return facturas.Select(AResumen).ToList();
    }

    public async Task<FacturaDto?> ObtenerAsync(int idEmpresa, int idFactura, CancellationToken cancellationToken)
    {
        var factura = await _db.Facturas
            .AsNoTracking()
            .Include(f => f.IdTerceroNavigation)
            .Include(f => f.IdAsientoNavigation).ThenInclude(a => a!.IdTipoComprobanteNavigation)
            .Include(f => f.CarteraMovimientos).ThenInclude(m => m.IdAsientoNavigation).ThenInclude(a => a.IdTipoComprobanteNavigation)
            .FirstOrDefaultAsync(f => f.IdEmpresa == idEmpresa && f.IdFactura == idFactura, cancellationToken);

        if (factura is null)
        {
            return null;
        }

        var pagos = factura.CarteraMovimientos
            .OrderBy(m => m.FechaPago).ThenBy(m => m.IdMovimiento)
            .Select(m => new PagoDto(m.IdMovimiento, m.FechaPago, m.MontoPagado, m.MetodoPago, m.Observaciones, m.IdAsiento,
                Comprobante(m.IdAsientoNavigation), m.IdAsientoNavigation.Estado == ServicioAsientos.Anulado))
            .ToList();

        return new FacturaDto(
            AResumen(factura),
            factura.IdAsiento,
            factura.IdAsientoNavigation is null ? null : Comprobante(factura.IdAsientoNavigation),
            factura.IdAsientoNavigation?.ConceptoGeneral,
            pagos);
    }

    public async Task<Resultado<FacturaDto>> CrearAsync(UsuarioActual usuario, CrearFacturaRequest request, CancellationToken cancellationToken)
    {
        var tipo = request.TipoFactura.Trim().ToUpperInvariant();
        if (tipo is not (Venta or Compra))
        {
            return Invalido("El tipo de factura debe ser VENTA o COMPRA.");
        }

        if (request.FechaVencimiento < request.FechaEmision)
        {
            return Invalido("La fecha de vencimiento no puede ser anterior a la de emisión.");
        }

        if (request.Lineas.Any(l => l.Valor <= 0 || decimal.Round(l.Valor, 2) != l.Valor) || decimal.Round(request.Impuestos, 2) != request.Impuestos)
        {
            return Invalido("Los valores deben ser mayores que cero y tener máximo 2 decimales.");
        }

        var numero = request.NumeroFactura.Trim().ToUpperInvariant();
        if (await _db.Facturas.AnyAsync(f => f.IdEmpresa == usuario.IdEmpresa && f.TipoFactura == tipo && f.NumeroFactura == numero, cancellationToken))
        {
            return Resultado<FacturaDto>.Fallo(TipoError.Conflicto, $"Ya existe la factura de {tipo.ToLowerInvariant()} {numero}.");
        }

        var tercero = await _db.Terceros.AsNoTracking()
            .FirstOrDefaultAsync(t => t.IdEmpresa == usuario.IdEmpresa && t.IdTercero == request.IdTercero, cancellationToken);
        if (tercero is null)
        {
            return Invalido("El tercero no existe.");
        }

        var tipoTercero = tipo == Venta ? "CLIENTE" : "PROVEEDOR";
        if (!tercero.TipoTercero.Split(',').Contains(tipoTercero))
        {
            return Invalido($"{tercero.NombreRazonSocial} no está marcado como {tipoTercero.ToLowerInvariant()}; edítelo en Terceros.");
        }

        var errorCuentas = await ValidarCuentasAsync(usuario.IdEmpresa, tipo, request.Lineas, cancellationToken);
        if (errorCuentas is not null)
        {
            return Invalido(errorCuentas);
        }

        var cuentaCartera = await CuentaAsync(usuario.IdEmpresa, CodigoCartera(tipo), cancellationToken);
        if (cuentaCartera is null)
        {
            return FaltaCuenta(CodigoCartera(tipo), tipo == Venta ? "clientes" : "proveedores");
        }

        PlanCuenta? cuentaIva = null;
        if (request.Impuestos > 0)
        {
            var codigoIva = tipo == Venta ? _opciones.CuentaIvaGenerado : _opciones.CuentaIvaDescontable;
            cuentaIva = await CuentaAsync(usuario.IdEmpresa, codigoIva, cancellationToken);
            if (cuentaIva is null)
            {
                return FaltaCuenta(codigoIva, tipo == Venta ? "IVA generado" : "IVA descontable");
            }
        }

        var comprobante = await ComprobanteAsync(usuario.IdEmpresa, tipo == Venta ? _opciones.ComprobanteVenta : _opciones.ComprobanteCompra, cancellationToken);
        if (comprobante.Error is not null)
        {
            return Invalido(comprobante.Error);
        }

        var subtotal = request.Lineas.Sum(l => l.Valor);
        var total = subtotal + request.Impuestos;

        // Primero las líneas de la factura: así "Línea 2" en un error del asiento es la línea 2 del formulario.
        LineaAsientoRequest Linea(int idCuenta, decimal valor, bool debito, string? concepto = null, int? centro = null) => new()
        {
            IdCuenta = idCuenta,
            IdTercero = tercero.IdTercero,
            IdCentroCosto = centro,
            Concepto = concepto,
            Debe = debito ? valor : 0,
            Haber = debito ? 0 : valor,
        };

        var esVenta = tipo == Venta;
        var lineas = request.Lineas.Select(l => Linea(l.IdCuenta, l.Valor, !esVenta, l.Concepto, l.IdCentroCosto)).ToList();
        if (cuentaIva is not null)
        {
            lineas.Add(Linea(cuentaIva.IdCuenta, request.Impuestos, !esVenta, "IVA"));
        }

        lineas.Add(Linea(cuentaCartera.IdCuenta, total, esVenta));

        Factura? factura = null;
        var asiento = await _asientos.CrearParaDocumentoAsync(
            usuario,
            new GuardarAsientoRequest
            {
                IdTipoComprobante = comprobante.Id,
                FechaAsiento = request.FechaEmision,
                ConceptoGeneral = $"Factura de {tipo.ToLowerInvariant()} {numero}: {request.Concepto.Trim()}",
                Lineas = lineas,
                Publicar = true,
            },
            (encabezado, _) =>
            {
                factura = new Factura
                {
                    IdEmpresa = usuario.IdEmpresa,
                    IdTercero = tercero.IdTercero,
                    IdAsientoNavigation = encabezado,
                    TipoFactura = tipo,
                    NumeroFactura = numero,
                    FechaEmision = request.FechaEmision,
                    FechaVencimiento = request.FechaVencimiento,
                    Subtotal = subtotal,
                    Impuestos = request.Impuestos,
                    Total = total,
                    SaldoPendiente = total,
                    Estado = Pendiente,
                };
                _db.Facturas.Add(factura);
                Auditar(usuario, "CREAR", "facturas", $"{tipo} {numero} por {Dinero(total)}");
                return Task.FromResult<string?>(null);
            },
            cancellationToken);

        return asiento.EsExito ? await OkAsync(usuario, factura!.IdFactura, cancellationToken) : Trasladar(asiento);
    }

    public async Task<Resultado<FacturaDto>> AnularAsync(UsuarioActual usuario, int idFactura, CancellationToken cancellationToken)
    {
        var factura = await BuscarAsync(usuario.IdEmpresa, idFactura, cancellationToken);
        if (factura is null)
        {
            return NoEncontrada();
        }

        if (factura.Estado == Anulada)
        {
            return Invalido("La factura ya está anulada.");
        }

        if (factura.IdAsiento is null)
        {
            return Invalido("La factura no tiene asiento contable asociado.");
        }

        var asiento = await _asientos.AnularDeDocumentoAsync(
            usuario,
            factura.IdAsiento.Value,
            async ct =>
            {
                if (await _db.CarteraMovimientos.AnyAsync(m => m.IdFactura == idFactura && m.IdAsientoNavigation.Estado != ServicioAsientos.Anulado, ct))
                {
                    return "La factura tiene pagos registrados: anule primero los pagos.";
                }

                factura.Estado = Anulada;
                factura.SaldoPendiente = 0;
                Auditar(usuario, "ANULAR", "facturas", $"{factura.TipoFactura} {factura.NumeroFactura}");
                return null;
            },
            cancellationToken);

        return asiento.EsExito ? await OkAsync(usuario, idFactura, cancellationToken) : Trasladar(asiento);
    }

    public async Task<Resultado<FacturaDto>> RegistrarPagoAsync(UsuarioActual usuario, int idFactura, RegistrarPagoRequest request, CancellationToken cancellationToken)
    {
        var datos = await _db.Facturas.AsNoTracking()
            .FirstOrDefaultAsync(f => f.IdEmpresa == usuario.IdEmpresa && f.IdFactura == idFactura, cancellationToken);
        if (datos is null)
        {
            return NoEncontrada();
        }

        var metodo = request.MetodoPago.Trim().ToUpperInvariant();
        if (!MetodosPago.Contains(metodo))
        {
            return Invalido($"Método de pago no válido: {request.MetodoPago}.");
        }

        if (request.Monto <= 0 || decimal.Round(request.Monto, 2) != request.Monto)
        {
            return Invalido("El monto debe ser mayor que cero y tener máximo 2 decimales.");
        }

        if (request.FechaPago < datos.FechaEmision)
        {
            return Invalido("La fecha del pago no puede ser anterior a la emisión de la factura.");
        }

        var cuentaPago = await _db.PlanCuentas.AsNoTracking()
            .FirstOrDefaultAsync(c => c.IdEmpresa == usuario.IdEmpresa && c.IdCuenta == request.IdCuenta, cancellationToken);
        if (cuentaPago is null || !cuentaPago.Codigo.StartsWith(_opciones.GrupoDisponible, StringComparison.Ordinal))
        {
            return Invalido($"Elija una cuenta de caja o bancos (grupo {_opciones.GrupoDisponible}).");
        }

        var cuentaCartera = await CuentaAsync(usuario.IdEmpresa, CodigoCartera(datos.TipoFactura), cancellationToken);
        if (cuentaCartera is null)
        {
            return FaltaCuenta(CodigoCartera(datos.TipoFactura), datos.TipoFactura == Venta ? "clientes" : "proveedores");
        }

        var esVenta = datos.TipoFactura == Venta;
        var comprobante = await ComprobanteAsync(usuario.IdEmpresa, esVenta ? _opciones.ComprobanteRecaudo : _opciones.ComprobantePago, cancellationToken);
        if (comprobante.Error is not null)
        {
            return Invalido(comprobante.Error);
        }

        var asiento = await _asientos.CrearParaDocumentoAsync(
            usuario,
            new GuardarAsientoRequest
            {
                IdTipoComprobante = comprobante.Id,
                FechaAsiento = request.FechaPago,
                ConceptoGeneral = $"{(esVenta ? "Recaudo" : "Pago")} factura de {datos.TipoFactura.ToLowerInvariant()} {datos.NumeroFactura}",
                Publicar = true,
                Lineas =
                [
                    new LineaAsientoRequest { IdCuenta = cuentaPago.IdCuenta, IdTercero = datos.IdTercero, Debe = esVenta ? request.Monto : 0, Haber = esVenta ? 0 : request.Monto },
                    new LineaAsientoRequest { IdCuenta = cuentaCartera.IdCuenta, IdTercero = datos.IdTercero, Debe = esVenta ? 0 : request.Monto, Haber = esVenta ? request.Monto : 0 },
                ],
            },
            async (encabezado, ct) =>
            {
                // Se relee en cada intento: el saldo pudo cambiar por otro pago simultáneo.
                var factura = (await BuscarAsync(usuario.IdEmpresa, idFactura, ct))!;
                if (factura.Estado == Anulada)
                {
                    return "La factura está anulada.";
                }

                if (request.Monto > factura.SaldoPendiente)
                {
                    return $"El pago ({Dinero(request.Monto)}) supera el saldo pendiente ({Dinero(factura.SaldoPendiente)}).";
                }

                CambiarSaldo(factura, factura.SaldoPendiente - request.Monto);
                _db.CarteraMovimientos.Add(new CarteraMovimiento
                {
                    IdFactura = factura.IdFactura,
                    IdAsientoNavigation = encabezado,
                    FechaPago = request.FechaPago,
                    MontoPagado = request.Monto,
                    MetodoPago = metodo,
                    Observaciones = string.IsNullOrWhiteSpace(request.Observaciones) ? null : request.Observaciones.Trim(),
                });
                Auditar(usuario, "PAGO", "cartera_movimientos", $"{factura.TipoFactura} {factura.NumeroFactura}: {Dinero(request.Monto)}");
                return null;
            },
            cancellationToken);

        return asiento.EsExito ? await OkAsync(usuario, idFactura, cancellationToken) : Trasladar(asiento);
    }

    public async Task<Resultado<FacturaDto>> AnularPagoAsync(UsuarioActual usuario, int idFactura, int idMovimiento, CancellationToken cancellationToken)
    {
        var factura = await BuscarAsync(usuario.IdEmpresa, idFactura, cancellationToken);
        if (factura is null)
        {
            return NoEncontrada();
        }

        var pago = await _db.CarteraMovimientos
            .FirstOrDefaultAsync(m => m.IdFactura == idFactura && m.IdMovimiento == idMovimiento, cancellationToken);
        if (pago is null)
        {
            return Resultado<FacturaDto>.Fallo(TipoError.NoEncontrado, "El pago no existe.");
        }

        // Si ya estaba anulado, AnularDeDocumentoAsync lo rechaza antes de tocar el saldo.
        var asiento = await _asientos.AnularDeDocumentoAsync(
            usuario,
            pago.IdAsiento,
            _ =>
            {
                CambiarSaldo(factura, factura.SaldoPendiente + pago.MontoPagado);
                Auditar(usuario, "ANULAR_PAGO", "cartera_movimientos", $"{factura.TipoFactura} {factura.NumeroFactura}: {Dinero(pago.MontoPagado)}");
                return Task.FromResult<string?>(null);
            },
            cancellationToken);

        return asiento.EsExito ? await OkAsync(usuario, idFactura, cancellationToken) : Trasladar(asiento);
    }

    public async Task<Resultado<CarteraDto>> CarteraAsync(int idEmpresa, string tipo, DateOnly? fechaCorte, CancellationToken cancellationToken)
    {
        var tipoFactura = tipo.Trim().ToUpperInvariant();
        if (tipoFactura is not (Venta or Compra))
        {
            return Resultado<CarteraDto>.Fallo(TipoError.Validacion, "El tipo debe ser VENTA o COMPRA.");
        }

        var corte = fechaCorte ?? Hoy;

        var facturas = await _db.Facturas.AsNoTracking()
            .Where(f => f.IdEmpresa == idEmpresa && f.TipoFactura == tipoFactura && f.Estado != Anulada && f.FechaEmision <= corte)
            .Include(f => f.IdTerceroNavigation)
            .Include(f => f.CarteraMovimientos).ThenInclude(m => m.IdAsientoNavigation)
            .OrderBy(f => f.FechaVencimiento).ThenBy(f => f.NumeroFactura)
            .ToListAsync(cancellationToken);

        var terceros = facturas
            .Select(f =>
            {
                // Saldo a la fecha de corte: los pagos posteriores todavía no se habían hecho.
                var pagado = f.CarteraMovimientos
                    .Where(m => m.FechaPago <= corte && m.IdAsientoNavigation.Estado != ServicioAsientos.Anulado)
                    .Sum(m => m.MontoPagado);
                var dias = Math.Max(0, corte.DayNumber - f.FechaVencimiento.DayNumber);
                return (Factura: f, Fila: new FacturaCarteraDto(f.IdFactura, f.NumeroFactura, f.FechaEmision, f.FechaVencimiento, f.Total, f.Total - pagado, dias));
            })
            .Where(x => x.Fila.Saldo != 0)
            .GroupBy(x => x.Factura.IdTercero)
            .Select(g =>
            {
                var tercero = g.First().Factura.IdTerceroNavigation;
                var documento = tercero.DigitoVerificacion is null ? tercero.NumeroDocumento : $"{tercero.NumeroDocumento}-{tercero.DigitoVerificacion}";
                var filas = g.Select(x => x.Fila).ToList();
                return new CarteraTerceroDto(tercero.IdTercero, documento, tercero.NombreRazonSocial, Edades(filas), filas);
            })
            .OrderBy(t => t.NombreTercero)
            .ToList();

        var totales = Edades(terceros.SelectMany(t => t.Facturas));

        var saldos = await new CalculadoraSaldos(_db).SaldosAsync(idEmpresa, null, corte, cancellationToken);
        var saldoContable = saldos.FirstOrDefault(s => s.Cuenta.Codigo == CodigoCartera(tipoFactura))?.SaldoFinal ?? 0;

        return Resultado<CarteraDto>.Ok(new CarteraDto(tipoFactura, corte, terceros, totales, saldoContable, saldoContable - totales.Total));
    }

    private static EdadesDto Edades(IEnumerable<FacturaCarteraDto> facturas)
    {
        decimal porVencer = 0, de30 = 0, de60 = 0, de90 = 0, mas90 = 0;
        foreach (var f in facturas)
        {
            switch (f.DiasVencida)
            {
                case 0: porVencer += f.Saldo; break;
                case <= 30: de30 += f.Saldo; break;
                case <= 60: de60 += f.Saldo; break;
                case <= 90: de90 += f.Saldo; break;
                default: mas90 += f.Saldo; break;
            }
        }

        return new EdadesDto(porVencer, de30, de60, de90, mas90);
    }

    private static void CambiarSaldo(Factura factura, decimal saldo)
    {
        factura.SaldoPendiente = saldo;
        factura.Estado = saldo == 0 ? PagadaTotal : saldo == factura.Total ? Pendiente : PagadaParcial;
    }

    private async Task<string?> ValidarCuentasAsync(int idEmpresa, string tipo, IReadOnlyList<LineaFacturaRequest> lineas, CancellationToken cancellationToken)
    {
        var ids = lineas.Select(l => l.IdCuenta).Distinct().ToList();
        var cuentas = await _db.PlanCuentas.AsNoTracking()
            .Where(c => c.IdEmpresa == idEmpresa && ids.Contains(c.IdCuenta))
            .ToDictionaryAsync(c => c.IdCuenta, cancellationToken);
        var permitidos = tipo == Venta ? TiposCuentaVenta : TiposCuentaCompra;

        for (var i = 0; i < lineas.Count; i++)
        {
            // Si la cuenta no existe o no es auxiliar, lo informa la validación del asiento.
            if (cuentas.TryGetValue(lineas[i].IdCuenta, out var cuenta) && !permitidos.Contains(cuenta.TipoCuenta))
            {
                return $"Línea {i + 1}: en una factura de {tipo.ToLowerInvariant()} use una cuenta de {(tipo == Venta ? "ingresos" : "gastos, costos o activos")}, no la {cuenta.Codigo}.";
            }
        }

        return null;
    }

    private string CodigoCartera(string tipo) => tipo == Venta ? _opciones.CuentaClientes : _opciones.CuentaProveedores;

    private Task<PlanCuenta?> CuentaAsync(int idEmpresa, string codigo, CancellationToken cancellationToken) =>
        _db.PlanCuentas.AsNoTracking().FirstOrDefaultAsync(c => c.IdEmpresa == idEmpresa && c.Codigo == codigo, cancellationToken);

    private async Task<(int Id, string? Error)> ComprobanteAsync(int idEmpresa, string codigo, CancellationToken cancellationToken)
    {
        var id = await _db.ComprobantesTipos.Where(t => t.IdEmpresa == idEmpresa && t.Codigo == codigo)
            .Select(t => (int?)t.IdTipoComprobante).FirstOrDefaultAsync(cancellationToken);
        return id is null ? (0, $"Falta el tipo de comprobante {codigo}; créelo en Tipos de Comprobante.") : (id.Value, null);
    }

    private Task<Factura?> BuscarAsync(int idEmpresa, int idFactura, CancellationToken cancellationToken) =>
        _db.Facturas.FirstOrDefaultAsync(f => f.IdEmpresa == idEmpresa && f.IdFactura == idFactura, cancellationToken);

    private void Auditar(UsuarioActual usuario, string accion, string tabla, string detalle)
    {
        _db.AuditoriaLogs.Add(new AuditoriaLog
        {
            IdEmpresa = usuario.IdEmpresa,
            IdUsuario = usuario.IdUsuario,
            Accion = accion,
            TablaAfectada = tabla,
            Detalle = detalle,
            IpOrigen = usuario.Ip,
        });
    }

    private async Task<Resultado<FacturaDto>> OkAsync(UsuarioActual usuario, int idFactura, CancellationToken cancellationToken) =>
        Resultado<FacturaDto>.Ok((await ObtenerAsync(usuario.IdEmpresa, idFactura, cancellationToken))!);

    private static Resultado<FacturaDto> Trasladar(Resultado<AsientoDto> asiento) =>
        Resultado<FacturaDto>.Fallo(asiento.Error!.Value, asiento.Mensaje!);

    private static Resultado<FacturaDto> Invalido(string mensaje) => Resultado<FacturaDto>.Fallo(TipoError.Validacion, mensaje);

    private static Resultado<FacturaDto> NoEncontrada() => Resultado<FacturaDto>.Fallo(TipoError.NoEncontrado, "La factura no existe.");

    private static Resultado<FacturaDto> FaltaCuenta(string codigo, string nombre) =>
        Invalido($"Falta la cuenta {codigo} ({nombre}); créela en Plan de Cuentas.");

    private static string Dinero(decimal valor) => valor.ToString("N2", Colombia);

    private static string Comprobante(AsientoEncabezado a) => ServicioAsientos.Comprobante(a.IdTipoComprobanteNavigation.Codigo, a.NumeroComprobante);

    private FacturaResumenDto AResumen(Factura f) => new(
        f.IdFactura, f.TipoFactura, f.NumeroFactura, f.IdTercero, f.IdTerceroNavigation.NombreRazonSocial,
        f.FechaEmision, f.FechaVencimiento, f.Subtotal, f.Impuestos ?? 0, f.Total, f.SaldoPendiente, f.Estado ?? Pendiente,
        f.SaldoPendiente > 0 ? Math.Max(0, Hoy.DayNumber - f.FechaVencimiento.DayNumber) : 0);
}
