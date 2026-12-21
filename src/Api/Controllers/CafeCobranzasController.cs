using Api.Data;
using Api.Models;
using Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Api.Controllers;

/// <summary>
/// Cobranzas (Café → Tesorería → Cobranzas).
/// Espejo del flujo Contabilium: elegir cliente, ver sus comprobantes pendientes,
/// definir cuanto cobrar de cada uno (parcial / total / a cuenta), forma de pago combinada.
/// </summary>
[ApiController]
[Route("api/cafe/cobranzas")]
[Authorize]
public class CafeCobranzasController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly AuditLogService _audit;
    private readonly CafeReciboCobranzaPdfService _pdfService;
    private readonly FileStorageService _files;
    private readonly ProveedorCtaCteService _ctacte;

    // 2026-06-25: Tipos validos de adjuntos (comprobante de retencion, de transferencia, etc.)
    private static readonly string[] AdjuntoTiposValidos = { "RETENCION", "TRANSFERENCIA", "OTRO" };
    // Extensiones permitidas (PDFs + imagenes comunes)
    private static readonly HashSet<string> AdjuntoExtensionesValidas = new(StringComparer.OrdinalIgnoreCase)
        { ".pdf", ".jpg", ".jpeg", ".png", ".webp", ".heic" };
    private const long AdjuntoMaxBytes = 10L * 1024 * 1024;  // 10 MB

    public CafeCobranzasController(AppDbContext db, AuditLogService audit,
        CafeReciboCobranzaPdfService pdfService, FileStorageService files, ProveedorCtaCteService ctacte)
    {
        _db = db; _audit = audit; _pdfService = pdfService; _files = files; _ctacte = ctacte;
    }

    /// <summary>Genera el PDF del recibo de cobranza.</summary>
    [HttpGet("{id:int}/pdf")]
    public async Task<IActionResult> DescargarPdf(int id)
    {
        var (bytes, filename, error) = await GenerarPdfBytesAsync(id);
        if (bytes is null) return error is null ? NotFound() : BadRequest(new { error });
        return File(bytes, "application/pdf", filename);
    }

    /// <summary>30/09/2026: bytes del PDF del recibo (el mismo del botón Descargar), para que el robot
    /// de respaldo en Drive lo pueda subir. (null, "", null) si no existe; error si falta el cliente.</summary>
    [NonAction]
    public async Task<(byte[]? bytes, string filename, string? error)> GenerarPdfBytesAsync(int id)
    {
        var c = await _db.CafeCobranzas
            .Include(x => x.Cliente)
            .Include(x => x.Comprobantes).ThenInclude(cc => cc.Venta)
            .Include(x => x.Medios).ThenInclude(m => m.Caja)
            .Include(x => x.Medios).ThenInclude(m => m.Cheque)
            .FirstOrDefaultAsync(x => x.Id == id);
        if (c is null) return (null, "", null);
        if (c.Cliente is null) return (null, "", "Cliente no encontrado");

        var settings = await _db.CafeSettings.FindAsync(1);
        var comps = await CafeReciboCobranzaPdfService.LineasAsync(_db, c);
        var medios = c.Medios.Select(m => (
            cajaNombre: m.Caja?.Nombre ?? "—",
            importe: m.Importe,
            referencia: CafeReciboCobranzaPdfService.ReferenciaMedio(m),   // 2026-10-06: + los dólares si fue en USD
            chequeInfo: m.Cheque is null ? null : $"Cheque {m.Cheque.Banco} N° {m.Cheque.Numero}"
        )).ToList();

        var bytes = _pdfService.GenerarPdfBytes(c, c.Cliente, comps, medios, settings);
        return (bytes, $"Recibo-{c.Numero}.pdf", null);
    }

    public record ComprobantePendienteDto(
        int VentaId, string Numero, DateTime Fecha, decimal Total, decimal Pagado, decimal Saldo,
        // Cuando se agrupan comprobantes de varias sucursales con mismo CUIT, indicamos
        // de que cliente proviene cada uno para que el operador no se confunda.
        int? ClienteId = null, string? ClienteNombre = null,
        // 2026-06-16: tipo del comprobante (FA/FB/FC/NCA/NCB/NCC/X) — para el front render NCs en otro color y signo.
        string? TipoComprobante = null,
        // 2026-06-16: numero oficial ARCA (PtoVta + CbteNro). Si esta seteado, el front lo muestra abajo del numero interno.
        int? ArcaPtoVta = null, int? ArcaCbteNro = null,
        // 2026-08-27: si viene seteado, la linea NO es una venta sino una RESERVA DE ALQUILER
        // facturada (VentaId va en 0). El front la muestra con su etiqueta y la manda igual al cobrar.
        int? ReservaId = null,
        // 21/10/2026: ventas al cliente CONSUMIDOR FINAL: quién compró ("Juan Pérez · 11 5555-1234 · dirección").
        string? Quien = null);

    public record SucursalMismoCuitDto(int Id, string Nombre, string? Cuit);

    // 2026-06-06: ClienteId nullable + ClienteNombre puede venir del snapshot de la venta
    // cuando la cobranza es de una venta "ocasional" (sin cliente del catalogo).
    public record CobranzaListDto(
        int Id, string Numero, DateTime Fecha, int? ClienteId, string ClienteNombre,
        decimal Total, decimal Retenciones, string Estado,
        // 2026-06-19: numeros de venta imputados, para mostrar chips en el listado.
        List<string>? Comprobantes = null,
        // 2026-06-22: datos enriquecidos del cliente para el listado tipo "ficha".
        int? ClienteCodigo = null,
        string? ClienteFantasia = null,
        string? ClienteEntrega = null,
        // 2026-06-22: forma de pago resumida. Si hay 1 sola caja, el tipo de esa caja.
        // Si hay varias cajas distintas → "MIXTO". Si no hay medios → null.
        string? FormaPago = null,
        // Detalle textual para el tooltip cuando es MIXTO (ej: "Efectivo $50.000 · Transferencia $238.000").
        string? FormaPagoDetalle = null,
        // 2026-07-03: chips ricos de comprobantes (numero interno + numero de factura ARCA cuando aplica).
        List<CobranzaComprobanteChip>? ComprobantesInfo = null,
        // 2026-07-03: trazabilidad — quien creo la cobranza (desde audit).
        string? CargoPorNombre = null,
        // Si vino de una pendiente cargada por repartidor, quien la cargo + cuando + quien y cuando aprobo.
        string? RepartidorNombre = null,
        DateTime? RepartidorCobroAt = null,
        string? AproboPorNombre = null,
        DateTime? AproboAt = null,
        // 23/09/2026: en los cobros REDIRIGIDOS, a quién fue la plata (ej "Walter Ignacion Carrizo · viajes").
        // Antes el listado sólo decía "V_privado" y no se sabía a quién se había pasado.
        string? RedirigidoA = null,
        // 01/10/2026: si el cheque de esta cobranza se endoso a un proveedor, a quien y con que pago
        // (ej "COLOMBRARO HERMANOS S.A. · OP-00000032").
        string? EndosadoA = null,
        // 2026-10-06: a qué se aplicó lo que NO es venta (antes el listado sólo mostraba ventas y un
        // cobro de máquina o de alquiler parecía "a cuenta"). Ej "☕ Cuota de máquina: … · le falta $656.000".
        List<string>? Aplicaciones = null,
        // Qué se cobró, para el filtro: "MERCADERIA", "ALQUILER", "MAQUINA" separados por coma.
        string? QueSeCobro = null,
        // 24/10/2026: lo que escribieron en el comentario de la redirigida (ej "GF", "a Nacho"). Sobre
        // todo cuando va "a nadie · queda en la privada", es lo único que dice para qué fue esa plata.
        string? RedirigidoComentario = null,
        // 30/11/2026: lo que entró a la caja de dólares, en USD (y a qué dólar se anotó). Si TODO fue en
        // dólares, la lista muestra "USD 2.200" en vez de los pesos.
        decimal? TotalUsd = null,
        decimal? CotizacionUsd = null,
        bool SoloDolares = false,
        // 21/12/2026: cómo entró la cobranza: QR (repartidor, venta), ALQUILER (repartidor, alquiler),
        // REDI (redirigida por WhatsApp), BANCO (transferencia o e-cheq tomados del banco) o MANO.
        string? Origen = null,
        string? OrigenDetalle = null);

    public record CobranzaComprobanteChip(
        string Numero,               // ej "CAFE-2026-0888"
        string? TipoComprobante,     // FA/FB/FC/X/PRO/NCA/NCB/NCC
        int? ArcaPtoVta,             // ej 2
        int? ArcaCbteNro             // ej 3421
    );

    public record CobranzaDetalleDto(
        int Id, string Numero, DateTime Fecha, int? ClienteId, string ClienteNombre,
        decimal Total, decimal Retenciones, string Estado, string? Operador, string? Observaciones,
        List<CobranzaComprobanteDto> Comprobantes, List<CobranzaMedioDto> Medios);

    public record CobranzaComprobanteDto(int Id, int? VentaId, string? VentaNumero, decimal Importe, int? ReservaId = null,
        // 2026-10-06: cuota de máquina financiada (VentaNumero trae "Máquina Marca Modelo").
        int? ComodatoId = null, decimal? ImporteUsd = null, bool NosLoQuedamos = false);
    public record CobranzaMedioDto(int Id, int CajaId, string CajaNombre, decimal Importe, string? Referencia, int? ChequeId,
        // 2026-10-06: caja "Dólares (efectivo)": los USD que entraron y el dólar del día (Importe va en pesos).
        decimal? ImporteUsd = null, decimal? CotizacionUsd = null);

    public record CrearCobranzaRequest(
        // 2026-06-06: ClienteId nullable para permitir cobrar "ventas ocasionales" (sin
        // cliente del catálogo). En ese caso debe venir al menos un comprobante con VentaId
        // y la venta apuntada tampoco debe tener ClienteId.
        int? ClienteId,
        decimal Retenciones,
        string? Operador,
        string? Observaciones,
        List<CrearComprobanteItem> Comprobantes,
        List<CrearMedioItem> Medios,
        // 2026-09-28: si viene de una redirigida por WhatsApp, se engancha en el MISMO paso que se crea la
        // cobranza (antes era una llamada aparte y un corte en el medio la dejaba pendiente).
        int? RediPendienteId = null,
        // 2026-09-30: fecha del cobro ("yyyy-MM-dd", día argentino) cuando se carga otro día que el
        // del pago (se acumulan). null o hoy = ahora, como siempre.
        string? Fecha = null,
        // 16/12/2026: true = si parece repetido no la crea y devuelve { aviso } para que la pantalla pregunte.
        bool PideAviso = false);

    // 2026-10-06: ComodatoId = cuota de una MÁQUINA FINANCIADA. Importe siempre en pesos; si la máquina es en
    // dólares viene además ImporteUsd (los USD que se le descuentan) y Importe = ImporteUsd × dólar del día.
    public record CrearComprobanteItem(int? VentaId, decimal Importe, int? ReservaId = null,
        int? ComodatoId = null, decimal? ImporteUsd = null,
        // 16/12/2026: lo que sobró y nos quedamos nosotros (sin venta, alquiler ni máquina).
        // Un renglón sin nada de eso y en NEGATIVO = usa lo que el cliente tenía a favor "a cuenta".
        bool NosLoQuedamos = false);

    public record CrearMedioItem(
        int CajaId, decimal Importe, string? Referencia,
        // Datos del cheque si es medio cheque (CajaId apunta a una caja tipo CHEQUES_CARTERA)
        CrearChequeItem? Cheque,
        // Cobro REDIRIGIDO (05/09/2026): la plata se la queda un empleado y le cuenta como pago.
        // Solo aplica cuando la caja es la de paso (tipo V_PRIVADO).
        int? RedirigidoEmpleadoId = null,
        string? RedirigidoDestino = null,
        // 09/09/2026: el destinatario también puede ser un PROVEEDOR.
        // RedirigidoCompraId null = "a cuenta" (el caso normal hoy, sin compras cargadas).
        int? RedirigidoProveedorId = null,
        int? RedirigidoCompraId = null,
        // 17/09/2026: contra qué documento de su cuenta corriente ("AFIP:..." o "DEU:..."). null = a cuenta.
        // RedirigidoCompraId quedó de antes (Cafe_Compras) y ya no se manda.
        string? RedirigidoDocClave = null,
        // 2026-10-06: caja "Dólares (efectivo)" (tipo EFECTIVO_USD): los USD que entraron y el dólar del día.
        // Importe (pesos) lo recalcula el servidor = ImporteUsd × CotizacionUsd.
        decimal? ImporteUsd = null, decimal? CotizacionUsd = null,
        // 19/12/2026: si es más de lo que se le debe de sueldo: "otros" (otra cosa que se le deba) o "a_cuenta".
        string? RedirigidoSobrante = null);

    public record CrearChequeItem(
        string Numero, string Banco, string? Emisor, decimal Importe,
        DateTime? FechaCobro, DateTime? FechaVencimiento, string? Observaciones);

    // 2026-06-22: traduccion del Tipo de caja a label corto para el chip.
    private static string TipoToLabel(string tipo) => tipo?.ToUpperInvariant() switch
    {
        "EFECTIVO" => "Efectivo",
        "TRANSFERENCIA" => "Transfer.",
        "MERCADO_PAGO" or "MERCADOPAGO" or "MP" => "MercadoPago",
        "CHEQUES_CARTERA" or "CHEQUES" or "CHEQUE" => "Cheque",
        "TARJETA" or "TARJETA_CREDITO" or "DEBITO" or "CREDITO" => "Tarjeta",
        "BANCO" => "Banco",
        "V_PRIVADO" => "Redirigido",
        "EFECTIVO_USD" => "Dólares",
        _ => string.IsNullOrWhiteSpace(tipo) ? "Otro" : char.ToUpper(tipo[0]) + tipo[1..].ToLower()
    };

    /// <summary>
    /// Devuelve los comprobantes (ventas) del cliente con saldo pendiente.
    /// Saldo = Total venta − suma de Importes en CobranzasComprobantes que apunten a esta venta.
    /// Si incluirMismoCuit=true, ademas trae los comprobantes de OTROS clientes que comparten
    /// el mismo CUIT (caso tipico: cliente con varias sucursales que paga global).
    /// </summary>
    /// <summary>
    /// 2026-08-27 — RESERVAS DE ALQUILER que se pueden cobrar. Hasta hoy los alquileres se cobraban
    /// aparte (solo el repartidor con el QR) y no figuraban en la cuenta corriente del cliente; ahora
    /// entran al mismo recibo que las ventas.
    /// Cobrable = cualquier reserva no cancelada con saldo, ESTE O NO FACTURADA (Osmar 28/08: al
    /// principio se habia puesto "solo facturadas", pero 23 reservas por $4M quedaban afuera y no se
    /// le podia cobrar a nadie que no pidiera factura. Ahora funciona igual que las cotizaciones de
    /// Ventas, que tambien se cobran sin factura).
    /// </summary>
    private async Task<List<ReservaCobrableRow>> ReservasCobrablesAsync(List<int> clienteIds) =>
        await _db.AlqReservas
            .Where(r => clienteIds.Contains(r.ClienteId) && r.Estado != "cancelado")
            .Select(r => new ReservaCobrableRow(r.Id, r.Numero, r.FechaEntrega, r.ArcaImpTotal, r.MontoTotal,
                                                r.Sena, r.MontoCobrado, r.ClienteId, r.TipoComprobante,
                                                r.ArcaPtoVta, r.ArcaCbteNro))
            .ToListAsync();

    public record ReservaCobrableRow(int Id, string Numero, DateTime Fecha, decimal? ArcaImpTotal,
        decimal MontoTotal, decimal Sena, decimal MontoCobrado, int ClienteId, string? TipoComprobante,
        int? ArcaPtoVta, int? ArcaCbteNro);

    /// <summary>Pasa las reservas cobrables al mismo formato que los comprobantes de venta.
    /// Pagado = seña + lo ya cobrado: ahi entra tanto lo del repartidor como lo imputado desde
    /// Tesoreria (al cobrar sumamos a MontoCobrado), asi que NO se descuenta dos veces.</summary>
    private static List<ComprobantePendienteDto> LineasDeAlquiler(List<ReservaCobrableRow> reservas,
        bool incluirMismoCuit, Dictionary<int, string> clienteNombres) =>
        reservas
            .Select(r =>
            {
                var monto = (r.ArcaImpTotal.HasValue && r.ArcaImpTotal.Value > 0m) ? r.ArcaImpTotal.Value : r.MontoTotal;
                var pagado = r.Sena + r.MontoCobrado;
                var clienteNom = incluirMismoCuit && clienteNombres.TryGetValue(r.ClienteId, out var nm) ? nm : null;
                return new ComprobantePendienteDto(
                    0, r.Numero, r.Fecha, monto, pagado, monto - pagado,
                    r.ClienteId, clienteNom, r.TipoComprobante, r.ArcaPtoVta, r.ArcaCbteNro, r.Id);
            })
            .Where(x => Math.Abs(x.Saldo) > 0.01m)
            .ToList();

    [HttpGet("comprobantes-pendientes/{clienteId:int}")]
    public async Task<IActionResult> ComprobantesPendientes(int clienteId, [FromQuery] bool incluirMismoCuit = false)
    {
        // Determinar el set de clientes cuyos comprobantes vamos a traer.
        var clienteIds = new List<int> { clienteId };
        Dictionary<int, string> clienteNombres = new();
        if (incluirMismoCuit)
        {
            var clienteBase = await _db.CafeClientes
                .Where(c => c.Id == clienteId)
                .Select(c => new { c.Id, c.Nombre, c.Cuit })
                .FirstOrDefaultAsync();
            if (clienteBase is not null && !string.IsNullOrWhiteSpace(clienteBase.Cuit) && clienteBase.Cuit.Length >= 8)
            {
                var otrosIds = await _db.CafeClientes
                    .Where(c => c.Cuit == clienteBase.Cuit && c.Id != clienteId && c.IsActive)
                    .Select(c => new { c.Id, c.Nombre })
                    .ToListAsync();
                clienteIds.AddRange(otrosIds.Select(o => o.Id));
                foreach (var o in otrosIds) clienteNombres[o.Id] = o.Nombre;
            }
            // Para que aparezca el nombre del cliente base tambien al sortear/filtrar
            if (clienteBase is not null) clienteNombres[clienteBase.Id] = clienteBase.Nombre;
        }

        // Ventas del cliente (o los multiples con mismo CUIT). Traemos los campos para calcular
        // MontoCobrable (Total + ArcaImpTotal). Tambien traemos TipoComprobante para detectar NCs
        // (Notas de Credito) que van con signo negativo — el operador las imputa junto con la FA para compensar.
        var ventas = await _db.CafeVentas
            // 2026-07-14: los PRESUPUESTOS (PRO) no se pueden cobrar — son solo un precio, no una venta real.
            .Where(v => v.ClienteId != null && clienteIds.Contains(v.ClienteId!.Value) && v.Estado != "anulado"
                     && v.TipoComprobante != "PRO"
                     // 2026-10-06: la cotización ya facturada no se cobra: se cobra su factura.
                     && v.FacturadaComoVentaId == null)
            .Select(v => new { v.Id, v.Numero, v.Fecha, v.Total, v.ArcaImpTotal, v.ClienteId, v.TipoComprobante, v.ArcaPtoVta, v.ArcaCbteNro, v.VentaOrigenNcId,
                v.ClienteNombreSnapshot, v.ClienteRazonSocialSnapshot, v.ClienteTelefonoSnapshot, v.ClienteDireccionSnapshot })
            .ToListAsync();

        // 2026-08-27: aunque no tenga ventas, el cliente puede tener alquileres facturados.
        if (ventas.Count == 0)
            return Ok(LineasDeAlquiler(await ReservasCobrablesAsync(clienteIds), incluirMismoCuit, clienteNombres));

        var ventaIds = ventas.Select(v => v.Id).ToList();
        // IMPORTANTE: solo contamos comprobantes de cobranzas VIGENTES. Si la cobranza
        // fue ANULADA, sus imputaciones NO deben sumar como pago — por eso el venta
        // tiene que volver a aparecer como pendiente.
        var pagadoPorVenta = await _db.CafeCobranzasComprobantes
            .Where(c => c.VentaId != null && ventaIds.Contains(c.VentaId!.Value)
                && c.Cobranza!.Estado == "VIGENTE")
            .GroupBy(c => c.VentaId!.Value)
            .Select(g => new { VentaId = g.Key, Total = g.Sum(x => x.Importe) })
            .ToListAsync();
        var dict = pagadoPorVenta.ToDictionary(p => p.VentaId, p => p.Total);

        var result = ventas
            .Select(v =>
            {
                // Monto real cobrable: ArcaImpTotal si la venta tiene CAE de ARCA, sino Total.
                var monto = (v.ArcaImpTotal.HasValue && v.ArcaImpTotal.Value > 0m)
                    ? v.ArcaImpTotal.Value : v.Total;
                // 2026-06-16: Las Notas de Credito van con signo NEGATIVO. Asi cuando el operador
                // tildea FA + NC en el mismo recibo, el total imputado da 0 y se compensan.
                var esNC = v.TipoComprobante is not null && v.TipoComprobante.StartsWith("NC", StringComparison.OrdinalIgnoreCase);
                var totalCobrar = esNC ? -monto : monto;
                var pagado = dict.TryGetValue(v.Id, out var p) ? p : 0m;
                var clienteNom = incluirMismoCuit && v.ClienteId.HasValue && clienteNombres.TryGetValue(v.ClienteId.Value, out var nm) ? nm : null;
                return new ComprobantePendienteDto(
                    v.Id, v.Numero ?? $"#{v.Id}", v.Fecha, totalCobrar, pagado, totalCobrar - pagado,
                    v.ClienteId, clienteNom, v.TipoComprobante, v.ArcaPtoVta, v.ArcaCbteNro,
                    Quien: CafeVentasController.EsClienteConsumidorFinal(v.ClienteRazonSocialSnapshot)
                           && !CafeVentasController.EsClienteConsumidorFinal(v.ClienteNombreSnapshot)
                        ? string.Join(" · ", new[] { v.ClienteNombreSnapshot, v.ClienteTelefonoSnapshot, v.ClienteDireccionSnapshot }
                            .Where(x => !string.IsNullOrWhiteSpace(x)))
                        : null);
            })
            .ToList();

        // 09/10/2026: una NC que ANULA una factura (VentaOrigenNcId) y esa factura se cancelan
        // entre si: no hay nada que cobrar ni plata a favor. Antes la factura salia en la lista
        // y la NC en el cuadro verde "a favor" (caso Dulce Lugar FC 2040 / NC 2085). Se ocultan
        // las dos solo si juntas dan cero; si la factura tenia algo pagado antes de anularla,
        // esa diferencia sigue a la vista.
        var saldoPorId = result.ToDictionary(x => x.VentaId, x => x.Saldo);
        var ocultar = new HashSet<int>();
        foreach (var nc in ventas.Where(v => v.VentaOrigenNcId.HasValue))
        {
            var faId = nc.VentaOrigenNcId!.Value;
            if (saldoPorId.TryGetValue(nc.Id, out var sNc) && saldoPorId.TryGetValue(faId, out var sFa)
                && Math.Abs(sNc + sFa) <= 0.01m)
            {
                ocultar.Add(nc.Id);
                ocultar.Add(faId);
            }
        }
        // 2026-06-16: |Saldo| > 0.01 — antes filtraba solo positivos y se perdian las NC con saldo negativo (a compensar).
        result = result.Where(x => Math.Abs(x.Saldo) > 0.01m && !ocultar.Contains(x.VentaId)).ToList();

        result.AddRange(LineasDeAlquiler(await ReservasCobrablesAsync(clienteIds), incluirMismoCuit, clienteNombres));
        result = result.OrderBy(x => x.Fecha).ToList();

        return Ok(result);
    }

    public record AFavorDto(decimal Total, decimal ACuenta, DateTime? ACuentaDesde, List<int> VentasQueDescuentan,
        // Lo que se puede descontar en una venta NUEVA: lo a favor menos lo que todavía debe de otras.
        decimal ParaVenta = 0m);

    /// <summary>16/12/2026: plata A FAVOR de un cliente: lo que dejó "a cuenta" + facturas pagadas de más y
    /// notas de crédito sin usar (los mismos saldos negativos que muestra Nueva cobranza en verde).
    /// VentasQueDescuentan = ventas impagas en las que, al cargarlas, se tildó "Descontar a favor".</summary>
    [HttpGet("a-favor/{clienteId:int}")]
    public async Task<IActionResult> AFavor(int clienteId, [FromServices] CafeSaldosService saldos, [FromQuery] int? exceptoVentaId = null)
    {
        // CONSUMIDOR FINAL junta a mucha gente distinta: la plata a favor de uno no es del otro.
        var nombre = await _db.CafeClientes.Where(x => x.Id == clienteId).Select(x => x.Nombre).FirstOrDefaultAsync();
        if (CafeVentasController.EsClienteConsumidorFinal(nombre)) return Ok(new AFavorDto(0m, 0m, null, new()));
        var (aCuenta, desde) = await saldos.GetACuentaClienteAsync(clienteId);
        var pend = (await ComprobantesPendientes(clienteId) as OkObjectResult)?.Value as List<ComprobantePendienteDto> ?? new();
        var deMas = -pend.Where(p => p.Saldo < -0.01m).Sum(p => p.Saldo);
        var ids = pend.Where(p => p.Saldo > 0.01m && p.VentaId > 0).Select(p => p.VentaId).ToList();
        var descuentan = await _db.CafeVentas.AsNoTracking()
            .Where(v => ids.Contains(v.Id) && v.Observaciones != null && v.Observaciones.Contains("Saldo a favor: -$"))
            .Select(v => v.Id).ToListAsync();
        var debeNeto = (await saldos.GetMovimientosClienteAsync(clienteId)).Sum(m => m.Debe - m.Haber);
        if (exceptoVentaId is > 0) debeNeto -= pend.Where(p => p.VentaId == exceptoVentaId && p.Saldo > 0m).Sum(p => p.Saldo);
        var total = aCuenta + deMas;
        return Ok(new AFavorDto(total, aCuenta, desde, descuentan, Math.Max(0m, Math.Min(total, -debeNeto))));
    }

    public record DiferenciaDto(int CobranzaId, string Numero, DateTime Fecha, string Cliente, decimal Importe, string? Operador);

    /// <summary>16/12/2026: lo que los clientes pagaron de más y nos quedamos, para saber cuánto se juntó y de quién.</summary>
    [HttpGet("diferencias")]
    public async Task<IActionResult> Diferencias() => Ok(await _db.CafeCobranzasComprobantes.AsNoTracking()
        .Where(x => x.NosLoQuedamos && x.Cobranza!.Estado == "VIGENTE")
        .OrderByDescending(x => x.Cobranza!.Fecha)
        .Select(x => new DiferenciaDto(x.CobranzaId, x.Cobranza!.Numero, x.Cobranza.Fecha,
            x.Cobranza.Cliente != null ? x.Cobranza.Cliente.Nombre : "—", x.Importe, x.Cobranza.Operador))
        .ToListAsync());

    public record RevisarRepetidoRequest(int ClienteId, decimal Total, List<CrearComprobanteItem> Comprobantes);

    /// <summary>16/12/2026: lo mismo que el aviso de Crear, para los cobros que nacen de un cheque.</summary>
    [HttpPost("revisar-repetido")]
    public async Task<IActionResult> RevisarRepetido([FromBody] RevisarRepetidoRequest req, [FromServices] RepetidosService rep)
    {
        var comps = req.Comprobantes ?? new();
        return Ok(new { aviso = await rep.RevisarCobroAsync(req.ClienteId, req.Total, DateTime.UtcNow,
            comps.Any(c => c.VentaId is null && c.ReservaId is not > 0),
            comps.Where(c => c.VentaId is > 0).Select(c => c.VentaId!.Value).ToList(),
            comps.Where(c => c.ReservaId is > 0).Select(c => c.ReservaId!.Value).ToList()) });
    }

    /// <summary>16/12/2026: revisa "nos lo quedamos" y el uso del saldo a favor. null = está bien.</summary>
    private async Task<string?> ValidarSobrantesAsync(List<CrearComprobanteItem> comps, int? clienteId)
    {
        var sueltos = comps.Where(c => c.VentaId is null && c.ReservaId is not > 0 && c.ComodatoId is not > 0).ToList();
        if (comps.Any(c => c.NosLoQuedamos && !sueltos.Contains(c)))
            return "\"Nos lo quedamos\" es solo para lo que sobra, no para una factura.";
        if (sueltos.Any(c => c.NosLoQuedamos))
        {
            if (sueltos.Any(c => c.NosLoQuedamos && c.Importe <= 0m)) return "Lo que nos quedamos tiene que ser mayor a cero.";
            if (comps.All(c => sueltos.Contains(c))) return "Para quedarnos con lo que sobra, la cobranza tiene que pagar al menos un comprobante.";
        }
        var usa = -sueltos.Where(c => !c.NosLoQuedamos && c.Importe < 0m).Sum(c => c.Importe);
        if (usa > 0.01m)
        {
            if (clienteId is null) return "Para usar saldo a favor hay que elegir el cliente.";
            var (disponible, _) = await HttpContext.RequestServices.GetRequiredService<CafeSaldosService>().GetACuentaClienteAsync(clienteId.Value);
            if (usa > disponible + 0.01m) return $"El cliente tiene ${Ar(disponible)} a favor, no se le pueden descontar ${Ar(usa)}.";
        }
        return null;
    }

    public record MaquinaPendienteDto(int ComodatoId, string Nombre, string Moneda, decimal Precio, decimal Pagado,
        decimal Saldo, decimal? ValorCuota);

    /// <summary>2026-10-06: MÁQUINAS FINANCIADAS del cliente que todavía deben (en el cliente, saldo > 0),
    /// para cobrar la cuota en la misma Nueva cobranza que las facturas de café. Va aparte de
    /// comprobantes-pendientes (que usan otras pantallas) porque la máquina puede ser en dólares.
    /// Saldo en la moneda de la máquina, con la misma cuenta que CafeComodatoSaldoService.</summary>
    [HttpGet("maquinas-pendientes/{clienteId:int}")]
    public async Task<IActionResult> MaquinasPendientes(int clienteId)
    {
        var maquinas = await _db.CafeComodatos.AsNoTracking()
            .Where(c => c.ClienteId == clienteId && c.Modalidad == "FINANCIADA" && c.Estado == "EN_CLIENTE")
            .OrderBy(c => c.FechaEntrega).ThenBy(c => c.Id)
            .Select(c => new { c.Id, c.Marca, c.Modelo, c.Moneda, c.PrecioVenta, c.ValorCuota })
            .ToListAsync();
        if (maquinas.Count == 0) return Ok(new List<MaquinaPendienteDto>());
        var pagado = await CafeComodatoSaldoService.PagadoAsync(_db, maquinas.Select(m => m.Id));
        var res = maquinas.Select(m =>
            {
                var pg = pagado.TryGetValue(m.Id, out var p) ? p : 0m;
                var precio = m.PrecioVenta ?? 0m;
                return new MaquinaPendienteDto(m.Id, CafeComodatoSaldoService.Nombre(m.Marca, m.Modelo),
                    m.Moneda == "USD" ? "USD" : "ARS", precio, pg, precio - pg, m.ValorCuota);
            })
            .Where(m => m.Saldo > 0.01m)
            .ToList();
        return Ok(res);
    }

    public record MaquinaDeudorDto(int ClienteId, int ComodatoId, string Nombre, string Moneda, decimal Saldo,
        decimal? ValorCuota, int? CuotasTotales, int? CuotaActual);

    /// <summary>25/11/2026 (pedido del dueño): TODAS las máquinas financiadas que todavía deben, de todos los
    /// clientes, para el botón "Máquinas" de Nueva cobranza (al lado de Ventas / Alquileres). Misma cuenta
    /// que maquinas-pendientes. CuotaActual = cuotas enteras ya pagadas + 1 (null si no tiene plan de cuotas).</summary>
    /// <summary>30/11/2026: el último dólar del día que se usó en una cobranza vigente (caja de dólares o
    /// cuota de máquina en USD). Lo usa Nueva cobranza para completarlo solo: si pagan en dólares billete
    /// una cuota en dólares, dólares contra dólares cuadra sin que nadie tenga que poner la cotización.</summary>
    [HttpGet("ultimo-dolar")]
    public async Task<IActionResult> UltimoDolar([FromServices] QuotesService quotes)
    {
        var medio = await _db.CafeCobranzasMedios.AsNoTracking()
            .Where(m => m.CotizacionUsd > 0m && m.Cobranza!.Estado == "VIGENTE")
            .OrderByDescending(m => m.CobranzaId).ThenByDescending(m => m.Id)
            .Select(m => new { m.CobranzaId, m.Cobranza!.Fecha, Cotiz = m.CotizacionUsd!.Value })
            .FirstOrDefaultAsync();
        var maq = await _db.CafeCobranzasComprobantes.AsNoTracking()
            .Where(c => c.ComodatoId != null && c.ImporteUsd > 0m && c.Importe > 0m && c.Cobranza!.Estado == "VIGENTE")
            .OrderByDescending(c => c.CobranzaId).ThenByDescending(c => c.Id)
            .Select(c => new { c.CobranzaId, c.Cobranza!.Fecha, c.Importe, Usd = c.ImporteUsd!.Value })
            .FirstOrDefaultAsync();
        decimal? ultimo = null; DateTime? fecha = null;
        if (medio is not null && (maq is null || medio.CobranzaId >= maq.CobranzaId)) { ultimo = medio.Cotiz; fecha = medio.Fecha; }
        else if (maq is not null) { ultimo = Math.Round(maq.Importe / maq.Usd, 2); fecha = maq.Fecha; }

        // Si el último es de esta semana, ese. Si no (o nunca se usó), el dólar BNA de hoy (venta).
        if (ultimo is > 0m && fecha >= DateTime.UtcNow.AddDays(-7)) return Ok(new { dolar = ultimo, origen = "ultimo" });
        try
        {
            var bna = await quotes.GetDolarBnaAsync();
            if (bna.Venta is > 0m) return Ok(new { dolar = (decimal?)Math.Round(bna.Venta.Value, 2), origen = "bna" });
        }
        catch { /* sin internet: queda el último que haya */ }
        return Ok(new { dolar = ultimo, origen = ultimo is > 0m ? "ultimo" : null });
    }

    [HttpGet("maquinas-deudores")]
    public async Task<IActionResult> MaquinasDeudores()
    {
        var maquinas = await _db.CafeComodatos.AsNoTracking()
            .Where(c => c.Modalidad == "FINANCIADA" && c.Estado == "EN_CLIENTE")
            .Select(c => new { c.Id, c.ClienteId, c.Marca, c.Modelo, c.Moneda, c.PrecioVenta, c.ValorCuota, c.CuotasTotales })
            .ToListAsync();
        if (maquinas.Count == 0) return Ok(new List<MaquinaDeudorDto>());
        var pagado = await CafeComodatoSaldoService.PagadoAsync(_db, maquinas.Select(m => m.Id));
        var res = maquinas.Select(m =>
            {
                var pg = pagado.TryGetValue(m.Id, out var p) ? p : 0m;
                var saldo = (m.PrecioVenta ?? 0m) - pg;
                int? cuota = null;
                if (m.ValorCuota is > 0m)
                {
                    var n = (int)Math.Floor((pg + 0.01m) / m.ValorCuota.Value) + 1;
                    cuota = m.CuotasTotales is > 0 ? Math.Min(n, m.CuotasTotales.Value) : n;
                }
                return new MaquinaDeudorDto(m.ClienteId, m.Id, CafeComodatoSaldoService.Nombre(m.Marca, m.Modelo),
                    m.Moneda == "USD" ? "USD" : "ARS", saldo, m.ValorCuota, m.CuotasTotales, cuota);
            })
            .Where(m => m.Saldo > 0.01m)
            .ToList();
        return Ok(res);
    }

    /// <summary>Devuelve las OTRAS sucursales/clientes que comparten el mismo CUIT que el
    /// cliente dado. Vacio si el cliente no tiene CUIT o si nadie mas comparte ese CUIT.
    /// Sirve para que el modal de Cobranza muestre el checkbox "Incluir tambien las otras X sucursales".</summary>
    [HttpGet("sucursales-mismo-cuit/{clienteId:int}")]
    public async Task<IActionResult> SucursalesMismoCuit(int clienteId)
    {
        var cliente = await _db.CafeClientes
            .Where(c => c.Id == clienteId)
            .Select(c => new { c.Cuit })
            .FirstOrDefaultAsync();
        if (cliente is null || string.IsNullOrWhiteSpace(cliente.Cuit) || cliente.Cuit.Length < 8)
            return Ok(new List<SucursalMismoCuitDto>());
        var otras = await _db.CafeClientes
            .Where(c => c.Cuit == cliente.Cuit && c.Id != clienteId && c.IsActive)
            .OrderBy(c => c.Nombre)
            .Select(c => new SucursalMismoCuitDto(c.Id, c.Nombre, c.Cuit))
            .ToListAsync();
        return Ok(otras);
    }

    /// <summary>Lista cobranzas con filtros opcionales por cliente y rango de fechas.
    /// 2026-06-06: agregado parámetro `search` que filtra por nombre de cliente, snapshot
    /// de la venta o número de recibo. Cuando viene search, el take se eleva para evitar
    /// que cobranzas viejas queden fuera del corte de 200.</summary>
    // 20/10/2026: link del repartidor → Oficina → 💵 Cobranzas. Lo MISMO que la compu (mismo listado,
    // mismo buscador y fechas; los botones de Tipo y "Qué se cobró" filtran en el celu como en la compu).
    // Solo si su ficha tiene el tilde "cobranzas" (Services/RepartidorOficina.cs).
    [AllowAnonymous]
    [HttpGet("repartidor/{token}")]
    public async Task<IActionResult> ListParaRepartidor(string token, [FromQuery] DateTime? desde, [FromQuery] DateTime? hasta,
        [FromQuery] string? search = null, [FromQuery] int take = 200)
    {
        if (await RepartidorOficina.ConPermisoAsync(_db, token, RepartidorOficina.Cobranzas) is null) return NotFound(new { error = "No tenés habilitado ver esto" });
        return await List(null, desde, hasta, search, Math.Clamp(take, 1, 2000));
    }

    [AllowAnonymous]
    [HttpGet("repartidor/{token}/{id:int}/pdf")]
    public async Task<IActionResult> PdfParaRepartidor(string token, int id)
    {
        if (await RepartidorOficina.ConPermisoAsync(_db, token, RepartidorOficina.Cobranzas) is null) return NotFound(new { error = "No tenés habilitado ver esto" });
        return await DescargarPdf(id);
    }

    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] int? clienteId,
        [FromQuery] DateTime? desde,
        [FromQuery] DateTime? hasta,
        [FromQuery] string? search = null,
        [FromQuery] int take = 200)
    {
        var q = _db.CafeCobranzas
            .Include(c => c.Cliente)
            .Include(c => c.Comprobantes).ThenInclude(cc => cc.Venta)
            .Include(c => c.Medios).ThenInclude(m => m.Caja)
            .AsQueryable();
        if (clienteId.HasValue) q = q.Where(c => c.ClienteId == clienteId.Value);
        if (desde.HasValue) q = q.Where(c => c.Fecha >= desde.Value);
        if (hasta.HasValue) q = q.Where(c => c.Fecha <= hasta.Value);
        // 2026-06-06: búsqueda libre por texto — busca en nombre cliente del catálogo,
        // snapshot del nombre en la venta del primer comprobante, o número de recibo.
        // 2026-06-22: tambien busca en razon social, domicilio de entrega, codigo interno,
        // direccion (fiscal), CUIT, telefono y numeros de las ventas imputadas.
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            // Si es un numero puro, lo comparamos tambien contra CodigoInterno (int).
            int? sAsInt = int.TryParse(s, out var n) ? n : null;
            q = q.Where(c =>
                c.Numero.Contains(s)
                || (c.Cliente != null && (
                    c.Cliente.Nombre.Contains(s)
                    || (c.Cliente.RazonSocial != null && c.Cliente.RazonSocial.Contains(s))
                    || (c.Cliente.DomicilioEntrega != null && c.Cliente.DomicilioEntrega.Contains(s))
                    || (c.Cliente.Direccion != null && c.Cliente.Direccion.Contains(s))
                    || (c.Cliente.Cuit != null && c.Cliente.Cuit.Contains(s))
                    || (c.Cliente.Telefono != null && c.Cliente.Telefono.Contains(s))
                    || (sAsInt.HasValue && c.Cliente.CodigoInterno == sAsInt.Value)))
                || c.Comprobantes.Any(cc => cc.Venta != null && (
                    (cc.Venta.ClienteNombreSnapshot != null && cc.Venta.ClienteNombreSnapshot.Contains(s))
                    || cc.Venta.Numero.Contains(s))));
            // Cuando hay búsqueda, abrimos el corte para que cobranzas viejas no se pierdan.
            if (take < 2000) take = 2000;
        }

        var rows = await q.OrderByDescending(c => c.Fecha).Take(take)
            .Select(c => new
            {
                c.Id, c.Numero, c.Fecha, c.ClienteId,
                ClienteNombreReal = c.Cliente != null ? c.Cliente.Nombre : null,
                ClienteCodigo = c.Cliente != null ? c.Cliente.CodigoInterno : null,
                ClienteFantasia = c.Cliente != null ? c.Cliente.RazonSocial : null,
                ClienteEntrega = c.Cliente != null ? c.Cliente.DomicilioEntrega : null,
                // 2026-06-06: si no hay cliente, tomamos el snapshot de la venta del primer comprobante.
                VentaSnapshot = c.Comprobantes
                    .Where(cc => cc.Venta != null)
                    .Select(cc => cc.Venta!.ClienteNombreSnapshot)
                    .FirstOrDefault(),
                // 2026-06-19: numeros de venta imputados (para chips en el listado).
                NumerosImputados = c.Comprobantes
                    .Where(cc => cc.Venta != null)
                    .Select(cc => cc.Venta!.Numero)
                    .ToList(),
                // 2026-10-06: alquileres y cuotas de máquina cobrados (no son ventas).
                AlquileresAplicados = c.Comprobantes
                    .Where(cc => cc.Reserva != null)
                    .Select(cc => cc.Reserva!.Numero)
                    .ToList(),
                MaquinasAplicadas = c.Comprobantes
                    .Where(cc => cc.Comodato != null)
                    .Select(cc => new { cc.Comodato!.Marca, cc.Comodato.Modelo, cc.Comodato.Moneda,
                                        cc.Importe, cc.ImporteUsd, cc.Comodato.SaldoFinanciamiento })
                    .ToList(),
                TieneVenta = c.Comprobantes.Any(cc => cc.VentaId != null),
                // 2026-07-03: info rica de cada comprobante (numero interno + factura ARCA cuando aplica).
                ComprobantesRich = c.Comprobantes
                    .Where(cc => cc.Venta != null)
                    .Select(cc => new {
                        Numero = cc.Venta!.Numero,
                        TipoComprobante = cc.Venta.TipoComprobante,
                        ArcaPtoVta = cc.Venta.ArcaPtoVta,
                        ArcaCbteNro = cc.Venta.ArcaCbteNro
                    })
                    .ToList(),
                // 2026-06-22: medios para calcular forma de pago resumida.
                Medios = c.Medios.Select(m => new {
                    Tipo = m.Caja != null ? m.Caja.Tipo : "OTRO",
                    CajaNombre = m.Caja != null ? m.Caja.Nombre : "—",
                    m.Importe, m.Referencia,
                    m.RedirigidoDestino, m.RedirigidoEmpleadoId, m.RedirigidoProveedorId, m.RedirigidoPagoId, m.ChequeId,
                    m.ImporteUsd, m.CotizacionUsd   // 30/11/2026: lo cobrado en dólares se muestra en dólares
                }).ToList(),
                c.Total, c.Retenciones, c.Estado, c.Operador
            })
            .ToListAsync();

        // 2026-07-03: trazabilidad — quien cargo/aprobo cada cobranza.
        // Dos fuentes: (a) AuditLogs para "CargoPor" (siempre presente),
        //             (b) Cafe_CobranzasPendientes para el par repartidor+admin cuando la cobranza vino del flujo mobile.
        var cobIds = rows.Select(r => r.Id).ToList();
        var cobIdStr = cobIds.Select(id => id.ToString()).ToList();
        // 28/09/2026: se traen las filas planas y se agrupa en memoria. El GroupBy con "el primero de
        // cada grupo" en SQL armaba una subconsulta por grupo sobre AuditLogs (565k filas) y tardaba
        // ~30 s: la pantalla de Cobranzas quedaba en "Cargando...".
        var auditCreadas = await _db.AuditLogs
            .Where(a => a.EntityType == "CafeCobranza" && a.Action == "CREATE" && cobIdStr.Contains(a.EntityId))
            .Select(a => new { a.EntityId, a.UserName, a.CreatedAt })
            .ToListAsync();
        var creadaMap = auditCreadas
            .GroupBy(a => a.EntityId)
            .ToDictionary(g => g.Key, g => g.OrderBy(a => a.CreatedAt).Select(a => a.UserName).FirstOrDefault());

        var pendientesLink = await _db.CafeCobranzasPendientes
            .Include(p => p.Repartidor)
            .Where(p => p.CobranzaCreadaId != null && cobIds.Contains(p.CobranzaCreadaId!.Value))
            .Select(p => new {
                CobranzaId = p.CobranzaCreadaId!.Value,
                RepartidorNombre = p.Repartidor != null ? p.Repartidor.Nombre : null,
                p.CreatedAt,
                p.RevisadaPor,
                p.RevisadaAt,
                Tipo = "QR"
            })
            .ToListAsync();
        // 2026-09-14: los cobros de alquiler del repartidor también se procesan con recibo.
        var pendientesAlq = await _db.AlqCobranzasPendientes
            .Include(p => p.Repartidor)
            .Where(p => p.CobranzaCreadaId != null && cobIds.Contains(p.CobranzaCreadaId!.Value))
            .Select(p => new {
                CobranzaId = p.CobranzaCreadaId!.Value,
                RepartidorNombre = p.Repartidor != null ? p.Repartidor.Nombre : null,
                p.CreatedAt,
                p.RevisadaPor,
                p.RevisadaAt,
                Tipo = "ALQUILER"
            })
            .ToListAsync();
        var pendMap = pendientesLink.Concat(pendientesAlq)
            .GroupBy(x => x.CobranzaId)
            .ToDictionary(g => g.Key, g => g.OrderBy(x => x.CreatedAt).First());

        // 21/12/2026: cómo entró — redirigidas de WhatsApp y lo tomado del banco (transferencia / e-cheq).
        var rediMap = (await _db.CafeRedirigidasPendientes.AsNoTracking()
                .Where(p => p.CobranzaCreadaId != null && cobIds.Contains(p.CobranzaCreadaId!.Value))
                .Select(p => new { CobranzaId = p.CobranzaCreadaId!.Value, p.Mensaje, p.EnviadoPor, p.CreatedAt, p.RevisadaPor })
                .ToListAsync())
            .GroupBy(x => x.CobranzaId).ToDictionary(g => g.Key, g => g.First());
        var bancoMov = (await _db.CafeExtractoMovimientos.AsNoTracking()
                .Where(m => m.CobranzaUsadaId != null && cobIds.Contains(m.CobranzaUsadaId!.Value))
                .Select(m => new { CobranzaId = m.CobranzaUsadaId!.Value, m.Fecha })
                .ToListAsync())
            .GroupBy(x => x.CobranzaId).ToDictionary(g => g.Key, g => g.First().Fecha);
        var bancoEcheq = (await _db.CafeChequesBanco.AsNoTracking()
                .Where(e => e.CobranzaId != null && cobIds.Contains(e.CobranzaId!.Value))
                .Select(e => e.CobranzaId!.Value)
                .ToListAsync()).ToHashSet();

        // 23/09/2026: nombres de a quién se redirigió la plata (empleado o proveedor).
        var redirEmpIds = rows.SelectMany(r => r.Medios).Where(m => m.RedirigidoEmpleadoId != null)
            .Select(m => m.RedirigidoEmpleadoId!.Value).Distinct().ToList();
        var redirProvIds = rows.SelectMany(r => r.Medios).Where(m => m.RedirigidoProveedorId != null)
            .Select(m => m.RedirigidoProveedorId!.Value).Distinct().ToList();
        var redirEmp = redirEmpIds.Count == 0 ? new Dictionary<int, string>()
            : await _db.NomEmpleados.Where(e => redirEmpIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.Nombre);
        var redirProv = redirProvIds.Count == 0 ? new Dictionary<int, string>()
            : await _db.CafeProveedores.Where(p => redirProvIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Nombre);

        // 10/10/2026: a qué comprobante del proveedor fue cada redirigida y si es la parte oficial
        // (factura de AFIP / saldo inicial oficial) o la no oficial (cotización), o "a cuenta".
        var redirPagoIds = rows.SelectMany(r => r.Medios)
            .Where(m => m.RedirigidoProveedorId != null && m.RedirigidoPagoId != null)
            .Select(m => m.RedirigidoPagoId!.Value).Distinct().ToList();
        var redirImput = new Dictionary<int, string>();
        if (redirPagoIds.Count > 0)
        {
            var renglones = await _db.CafePagosProveedorComprobantes.AsNoTracking()
                .Where(x => redirPagoIds.Contains(x.PagoId))
                .Select(x => new { x.PagoId, x.AfipIdComprobante, x.DeudaId })
                .ToListAsync();
            var ctas = await _ctacte.CalcularAsync(redirProvIds);
            var docs = ctas.Values.SelectMany(c => c.Docs)
                .GroupBy(d => d.Clave).ToDictionary(g => g.Key, g => g.First());
            foreach (var g in renglones.GroupBy(x => x.PagoId))
            {
                redirImput[g.Key] = string.Join(" + ", g.Select(x =>
                {
                    var clave = x.AfipIdComprobante != null ? ProveedorCtaCteService.ClaveAfip(x.AfipIdComprobante)
                              : x.DeudaId is int did ? ProveedorCtaCteService.ClaveDeuda(did) : null;
                    if (clave is null) return "a cuenta, sin comprobante";
                    if (docs.TryGetValue(clave, out var d))
                        return $"{(d.Oficial ? "oficial" : "no oficial")} · {d.Etiqueta}";
                    return x.AfipIdComprobante != null ? "oficial · factura AFIP" : "no oficial · cotización";
                }).Distinct());
            }
        }

        // 01/10/2026: cheques de estas cobranzas que despues se endosaron a un proveedor.
        var chequeIds = rows.SelectMany(r => r.Medios).Where(m => m.ChequeId != null)
            .Select(m => m.ChequeId!.Value).Distinct().ToList();
        var endosos = chequeIds.Count == 0 ? new Dictionary<int, string>()
            : (await (from ch in _db.CafeCheques.AsNoTracking()
                      where chequeIds.Contains(ch.Id) && ch.Estado == "ENDOSADO"
                      join pr in _db.CafeProveedores on ch.ProveedorEndosoId equals pr.Id into prs
                      from pr in prs.DefaultIfEmpty()
                      join pg in _db.CafePagosProveedor on ch.PagoOrigenId equals pg.Id into pgs
                      from pg in pgs.DefaultIfEmpty()
                      select new { ch.Id, ch.Observaciones, Prov = pr != null ? pr.Nombre : null, Pago = pg != null ? pg.Numero : null })
                     .ToListAsync())
              .ToDictionary(x => x.Id, x => x.Prov is not null
                  ? (x.Pago is not null ? $"{x.Prov} · {x.Pago}" : x.Prov)
                  : "un proveedor (sin anotar a quién)");

        var list = rows.Select(r =>
        {
            var redirTxt = r.Medios.Where(m => m.Tipo == "V_PRIVADO").Select(m =>
                m.RedirigidoEmpleadoId is int eid
                    ? $"{(redirEmp.TryGetValue(eid, out var en) ? en : "empleado #" + eid)} · {m.RedirigidoDestino}"
                : m.RedirigidoProveedorId is int pid
                    ? $"{(redirProv.TryGetValue(pid, out var pn) ? pn : "proveedor #" + pid)} · proveedor"
                      + (m.RedirigidoPagoId is int ppid && redirImput.TryGetValue(ppid, out var imp) ? $" ({imp})" : "")
                : m.RedirigidoDestino == "privada" ? "queda en la privada"
                : "sin decir a quién").Distinct().ToList();
            var redirComent = r.Medios.Where(m => m.Tipo == "V_PRIVADO" && !string.IsNullOrWhiteSpace(m.Referencia))
                .Select(m => m.Referencia!.Trim()).Distinct().ToList();

            // Calcular forma de pago resumida: 1 tipo → ese tipo, varios → MIXTO.
            string? formaPago = null;
            string? formaDetalle = null;
            if (r.Medios.Count > 0)
            {
                var tiposDistintos = r.Medios.Select(m => m.Tipo).Distinct().ToList();
                if (tiposDistintos.Count == 1)
                {
                    formaPago = TipoToLabel(tiposDistintos[0]);
                }
                else
                {
                    formaPago = "MIXTO";
                    formaDetalle = string.Join(" · ", r.Medios.Select(m =>
                        $"{TipoToLabel(m.Tipo)} ${m.Importe:N0}"));
                }
            }
            // Chips ricos: agrupamos por numero de venta y quedamos con el TipoComprobante mas informativo.
            var chips = r.ComprobantesRich
                .GroupBy(x => x.Numero)
                .Select(g => {
                    var first = g.First();
                    return new CobranzaComprobanteChip(first.Numero, first.TipoComprobante, first.ArcaPtoVta, first.ArcaCbteNro);
                })
                .OrderBy(x => x.Numero)
                .ToList();

            creadaMap.TryGetValue(r.Id.ToString(), out var cargoPor);
            // 01/10/2026: las cobranzas hechas desde un cheque (Cheques -> cobrar al cliente) no
            // dejan registro de cambios, pero si guardan el Operador: antes salian "sin trazabilidad".
            if (string.IsNullOrWhiteSpace(cargoPor) && !string.IsNullOrWhiteSpace(r.Operador)) cargoPor = r.Operador;
            var endTxt = r.Medios.Where(m => m.ChequeId is int cid && endosos.ContainsKey(cid))
                .Select(m => endosos[m.ChequeId!.Value]).Distinct().ToList();
            pendMap.TryGetValue(r.Id, out var pend);
            string origen; string? origenDet = null;
            if (rediMap.TryGetValue(r.Id, out var redi))
            {
                origen = "REDI";
                var msg = string.IsNullOrWhiteSpace(redi.Mensaje) ? null : "«" + (redi.Mensaje!.Length > 80 ? redi.Mensaje[..80] + "…" : redi.Mensaje) + "»";
                var quien = string.IsNullOrWhiteSpace(redi.EnviadoPor) ? null : $"la mandó {redi.EnviadoPor} {redi.CreatedAt.AddHours(-3):dd/MM HH:mm}";
                var aprobo = string.IsNullOrWhiteSpace(redi.RevisadaPor) ? null : $"aprobó {redi.RevisadaPor}";
                origenDet = string.Join(" · ", new[] { msg, quien, aprobo }.Where(x => x is not null));
            }
            else if (pend is not null) origen = pend.Tipo;
            else if (bancoMov.TryGetValue(r.Id, out var fMov)) { origen = "BANCO"; origenDet = $"transferencia del {fMov:dd/MM}"; }
            else if (bancoEcheq.Contains(r.Id)) { origen = "BANCO"; origenDet = "e-cheq"; }
            else origen = "MANO";

            // 2026-10-06: renglones de lo cobrado que no es mercadería. El "le falta" es el saldo de HOY de la máquina.
            var ar = System.Globalization.CultureInfo.GetCultureInfo("es-AR");
            var aplicaciones = r.AlquileresAplicados.Distinct().Select(n => $"🎪 Alquiler {n}")
                .Concat(r.MaquinasAplicadas.Select(m =>
                {
                    var usd = string.Equals(m.Moneda, "USD", StringComparison.OrdinalIgnoreCase);
                    var importe = usd && m.ImporteUsd is decimal u ? $"USD {u.ToString("N0", ar)}" : $"${m.Importe.ToString("N0", ar)}";
                    var falta = (m.SaldoFinanciamiento ?? 0m) <= 0.01m ? "ya la terminó de pagar"
                        : usd ? $"hoy le falta USD {(m.SaldoFinanciamiento ?? 0m).ToString("N0", ar)}"
                              : $"hoy le falta ${(m.SaldoFinanciamiento ?? 0m).ToString("N0", ar)}";
                    var nombre = CafeComodatoSaldoService.Nombre(m.Marca, m.Modelo);
                    if (nombre.StartsWith("Máquina ")) nombre = nombre["Máquina ".Length..];
                    return $"☕ Cuota de máquina: {nombre} · {importe} · {falta}";
                })).ToList();
            var queSeCobro = string.Join(",", new[]
            {
                r.TieneVenta ? "MERCADERIA" : null,
                r.AlquileresAplicados.Count > 0 ? "ALQUILER" : null,
                r.MaquinasAplicadas.Count > 0 ? "MAQUINA" : null,
            }.Where(x => x is not null));

            return new CobranzaListDto(
                r.Id, r.Numero, r.Fecha, r.ClienteId,
                r.ClienteNombreReal ?? (!string.IsNullOrWhiteSpace(r.VentaSnapshot) ? r.VentaSnapshot + " (ocasional)" : "—"),
                r.Total, r.Retenciones, r.Estado,
                r.NumerosImputados.Distinct().OrderBy(n => n).ToList(),
                r.ClienteCodigo,
                string.IsNullOrWhiteSpace(r.ClienteFantasia) ? null : r.ClienteFantasia,
                string.IsNullOrWhiteSpace(r.ClienteEntrega) ? null : r.ClienteEntrega,
                formaPago,
                formaDetalle,
                chips,
                cargoPor,
                pend?.RepartidorNombre,
                pend?.CreatedAt,
                pend?.RevisadaPor,
                pend?.RevisadaAt,
                redirTxt.Count > 0 ? string.Join(" / ", redirTxt) : null,
                endTxt.Count > 0 ? string.Join(" / ", endTxt) : null,
                aplicaciones.Count > 0 ? aplicaciones : null,
                queSeCobro.Length > 0 ? queSeCobro : null,
                redirComent.Count > 0 ? string.Join(" / ", redirComent) : null,
                r.Medios.Any(m => m.Tipo == TipoCajaUsd) ? r.Medios.Where(m => m.Tipo == TipoCajaUsd).Sum(m => m.ImporteUsd ?? 0m) : null,
                r.Medios.Where(m => m.Tipo == TipoCajaUsd && m.CotizacionUsd > 0m).Select(m => m.CotizacionUsd).FirstOrDefault(),
                r.Medios.Count > 0 && r.Medios.All(m => m.Tipo == TipoCajaUsd) && r.Retenciones <= 0m,
                origen, string.IsNullOrWhiteSpace(origenDet) ? null : origenDet);
        }).ToList();
        return Ok(list);
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(int id)
    {
        var c = await _db.CafeCobranzas
            .Include(x => x.Cliente)
            .Include(x => x.Comprobantes).ThenInclude(cc => cc.Venta)
            .Include(x => x.Comprobantes).ThenInclude(cc => cc.Reserva) // 2026-08-27: alquileres cobrados
            .Include(x => x.Comprobantes).ThenInclude(cc => cc.Comodato) // 2026-10-06: cuotas de máquina
            .Include(x => x.Medios).ThenInclude(m => m.Caja)
            .FirstOrDefaultAsync(x => x.Id == id);
        if (c is null) return NotFound();

        var dto = new CobranzaDetalleDto(
            c.Id, c.Numero, c.Fecha, c.ClienteId,
            c.Cliente?.Nombre ?? "—",
            c.Total, c.Retenciones, c.Estado, c.Operador, c.Observaciones,
            c.Comprobantes.Select(x => new CobranzaComprobanteDto(
                x.Id, x.VentaId,
                x.Venta?.Numero ?? x.Reserva?.Numero
                    ?? (x.Comodato is not null ? CafeComodatoSaldoService.Nombre(x.Comodato.Marca, x.Comodato.Modelo) : null),
                x.Importe, x.ReservaId, x.ComodatoId, x.ImporteUsd, x.NosLoQuedamos)).ToList(),
            c.Medios.Select(x => new CobranzaMedioDto(
                x.Id, x.CajaId, x.Caja?.Nombre ?? "—", x.Importe, x.Referencia, x.ChequeId, x.ImporteUsd, x.CotizacionUsd)).ToList());
        return Ok(dto);
    }

    /// <summary>Crea una cobranza nueva. Valida coherencia: suma de medios + retenciones = suma de comprobantes.
    /// 2026-06-06: ClienteId puede ser null si la cobranza es de una venta ocasional (sin cliente del catalogo).</summary>
    [HttpPost]
    public Task<IActionResult> Crear([FromBody] CrearCobranzaRequest req)
        => _db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            // 24/10/2026: todo o nada. La 0100-00004402 (23/10, redirigida a proveedor) falló en el
            // último paso y quedó grabada a medias: cobranza y medio "Redirigido" sin decir a quién,
            // y sin el registro de quién la cargó. Si algo devuelve error, no queda nada grabado.
            _db.ChangeTracker.Clear();   // por si la estrategia reintenta después de un corte
            await using var tx = await _db.Database.BeginTransactionAsync();
            var r = await CrearCore(req);
            if (r is OkObjectResult)
            {
                await tx.CommitAsync();
                // 18/12/2026: 💰 en el grupo de WhatsApp Web, recién con la cobranza grabada. Si falla, la cobranza queda igual.
                if (req.RediPendienteId is int rid)
                    try { await HttpContext.RequestServices.GetRequiredService<GastosGrupoService>().ReaccionarRediAsync(_db, rid); } catch { }
            }
            else _db.ChangeTracker.Clear();
            return r;
        });

    // La conexión tiene reintentos automáticos (EnableRetryOnFailure): EF sólo acepta una
    // transacción a mano dentro de su "execution strategy" (ver CafeChequesBancoController).
    private async Task<IActionResult> CrearCore(CrearCobranzaRequest req)
    {
        // 2026-09-28: una redirigida se vuelca UNA sola vez. Si ya está en otra cobranza, no se crea
        // otra (también evita la cobranza repetida si alguien reintenta después de un corte).
        CafeRedirigidaPendiente? redi = null;
        if (req.RediPendienteId is int rediId)
        {
            redi = await _db.CafeRedirigidasPendientes.Include(x => x.Adjuntos).FirstOrDefaultAsync(x => x.Id == rediId);
            if (redi is null) return BadRequest(new { error = "No encontré esa redirigida" });
            if (redi.Estado != "PENDIENTE")
            {
                var nro = redi.CobranzaCreadaId is int cid
                    ? await _db.CafeCobranzas.Where(c => c.Id == cid).Select(c => c.Numero).FirstOrDefaultAsync() : null;
                return BadRequest(new { error = nro is null
                    ? $"Esa redirigida ya está {redi.Estado.ToLower()}."
                    : $"Esa redirigida ya se cargó en la cobranza {nro}. No hace falta volver a cargarla." });
            }
        }

        // Validaciones basicas
        CafeCliente? cliente = null;
        if (req.ClienteId.HasValue && req.ClienteId.Value > 0)
        {
            cliente = await _db.CafeClientes.FindAsync(req.ClienteId.Value);
            if (cliente is null) return BadRequest(new { error = "Cliente no encontrado" });
        }
        else
        {
            // Sin cliente: tiene que haber al menos un comprobante con VentaId, y esa venta
            // tampoco debe tener cliente (es decir, una venta "ocasional"). No permitimos
            // cobranzas "a cuenta" sin cliente porque no habria a quien acreditar el saldo.
            var ventaIdsRef = (req.Comprobantes ?? new()).Where(c => c.VentaId.HasValue).Select(c => c.VentaId!.Value).Distinct().ToList();
            if (ventaIdsRef.Count == 0)
                return BadRequest(new { error = "Una cobranza sin cliente debe estar asociada a una venta puntual." });
            var ventasRef = await _db.CafeVentas.Where(v => ventaIdsRef.Contains(v.Id))
                .Select(v => new { v.Id, v.ClienteId, v.ClienteNombreSnapshot })
                .ToListAsync();
            var alguna = ventasRef.FirstOrDefault(v => v.ClienteId.HasValue);
            if (alguna is not null)
                return BadRequest(new { error = $"La venta #{alguna.Id} ya tiene cliente asignado — usá ese cliente para cobrar." });
        }
        if (req.Comprobantes == null || req.Comprobantes.Count == 0)
            return BadRequest(new { error = "Hay que cobrar al menos un comprobante (o agregar como 'a cuenta')" });

        // 14/09/2026: desde la huella del celular sólo se carga lo que ofrece el chat — efectivo o
        // redirigido, con cliente, sin cheques ni retenciones. Banco, Mercado Pago y cheques siguen
        // cargándose en la compu (las transferencias al Galicia entran por el extracto).
        if (EsSesionDeHuella())
        {
            if (cliente is null) return BadRequest(new { error = "Desde el celular la cobranza tiene que tener cliente." });
            if (req.Retenciones > 0m || (req.Medios ?? new()).Any(m => m.Cheque is not null))
                return BadRequest(new { error = "Retenciones y cheques se cargan desde la compu." });
            var cajaIdsReq = (req.Medios ?? new()).Select(m => m.CajaId).Distinct().ToList();
            var tiposReq = await _db.CafeCajas.Where(c => cajaIdsReq.Contains(c.Id)).Select(c => c.Tipo).ToListAsync();
            if (tiposReq.Count != cajaIdsReq.Count || tiposReq.Any(t => t != "EFECTIVO" && t != "V_PRIVADO"))
                return BadRequest(new { error = "Desde el celular sólo se cargan pagos en efectivo o redirigidos." });
        }

        // 2026-10-06: DÓLARES. Se revisa y se pasa a pesos ACÁ, antes de sumar y de crear nada (ver el
        // comentario del 07/09 más abajo). Los pesos los calcula el servidor (USD × dólar) para que la
        // pantalla y el recibo no difieran por redondeo.
        var errUsd = await NormalizarDolaresYMaquinasAsync(req, cliente);
        if (errUsd is not null) return BadRequest(new { error = errUsd });
        req = req with
        {
            Comprobantes = _normComps ?? req.Comprobantes,
            Medios = (_normMedios ?? req.Medios)!   // puede venir null (cobranza de solo retención)
        };

        var errFavor = await ValidarSobrantesAsync(req.Comprobantes, cliente?.Id);
        if (errFavor is not null) return BadRequest(new { error = errFavor });

        var sumComprobantes = req.Comprobantes.Sum(c => c.Importe);
        var sumMedios = (req.Medios ?? new()).Sum(m => m.Importe);
        var retenciones = Math.Max(0m, req.Retenciones);

        // 2026-06-16: si la suma de comprobantes da 0 (caso tipico: FA + NC que se compensan),
        // permitimos guardar sin forma de cobro porque no entra plata a caja, solo se imputan los comprobantes entre si.
        // 2026-08-18: mismo criterio cuando lo imputado se cubre ENTERO con retenciones (cobranza de solo retencion).
        // Caso real: el pago entro por un cheque y el faltante de la factura eran retenciones; se carga aparte,
        // no entra plata a ninguna caja pero cancela saldo del cliente. Antes esto se rechazaba pidiendo medio de pago.
        if (Math.Abs(sumComprobantes) > 0.01m
            && Math.Abs(sumComprobantes - retenciones) > 0.01m
            && (req.Medios == null || req.Medios.Count == 0))
            return BadRequest(new { error = "Hay que especificar al menos una forma de cobro (o cubrir todo con retenciones)" });

        // Regla: la suma de los medios + retenciones tiene que igualar el total imputado en comprobantes
        if (Math.Abs(sumComprobantes - (sumMedios + retenciones)) > 0.01m)
            return BadRequest(new { error = $"No cuadra: imputado a comprobantes ${sumComprobantes:N2} vs medios+retenciones ${(sumMedios+retenciones):N2}" });

        // 16/12/2026: ¿ya estará cargado? Va en este mismo pedido (y no en otra dirección) para que también
        // ande desde el celular con huella sin abrirle nada más a esa sesión.
        if (req.PideAviso && cliente is not null)
        {
            var diaCobro = DateTime.TryParseExact(req.Fecha, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var dc)
                ? dc.AddHours(15) : DateTime.UtcNow;
            var aviso = await HttpContext.RequestServices.GetRequiredService<RepetidosService>().RevisarCobroAsync(
                cliente.Id, sumMedios + retenciones, diaCobro,
                req.Comprobantes.Any(c => c.VentaId is null && c.ReservaId is not > 0 && c.ComodatoId is not > 0 && !c.NosLoQuedamos && c.Importe > 0m),
                req.Comprobantes.Where(c => c.VentaId is > 0).Select(c => c.VentaId!.Value).ToList(),
                req.Comprobantes.Where(c => c.ReservaId is > 0).Select(c => c.ReservaId!.Value).ToList());
            if (aviso is not null) return Ok(new { aviso });
        }

        // 07/09/2026 — TODO lo que se pueda rechazar de las formas de cobro se revisa ACA, antes de
        // crear nada. Crear no corre dentro de una transaccion: si rechazamos mas abajo, la cabecera
        // de la cobranza ya quedo guardada sin medios y igual le acredita saldo al cliente (paso en
        // dev con la cobranza 0100-00000010).
        foreach (var med in req.Medios ?? new())
        {
            var cajaChk = await _db.CafeCajas.FindAsync(med.CajaId);
            if (cajaChk is null)
                return BadRequest(new { error = $"Caja {med.CajaId} no existe" });
            if (cajaChk.Tipo != "V_PRIVADO") continue;

            // Destino "privada" = el uso de siempre de esta caja (no se lo queda ningun empleado):
            // es una respuesta valida. Lo que no se puede es no contestar nada.
            var privada = string.Equals(med.RedirigidoDestino, "privada", StringComparison.OrdinalIgnoreCase);
            // 09/09/2026: elegir un PROVEEDOR también contesta la pregunta "¿a quién se le pasa?".
            var aProveedor = med.RedirigidoProveedorId is > 0;
            if (aProveedor && med.RedirigidoEmpleadoId is > 0)
                return BadRequest(new { error = "Elegí una sola cosa: o un empleado o un proveedor." });
            if (aProveedor)
            {
                var prov = await _db.CafeProveedores.FindAsync(med.RedirigidoProveedorId!.Value);
                if (prov is null) return BadRequest(new { error = "El proveedor al que se redirige no existe" });
                // El tilde de la ficha no es sólo para acortar la lista: es el control de a quién
                // se le puede mandar plata. Si no está habilitado, no pasa.
                if (!prov.AceptaRedirigido)
                    return BadRequest(new { error = $"{prov.Nombre} no está habilitado para recibir cobros redirigidos. Tildalo en su ficha primero." });
                if (!string.IsNullOrWhiteSpace(med.RedirigidoDocClave))
                {
                    var errDoc = await _ctacte.ValidarClavesAsync(prov.Id, new() { (med.RedirigidoDocClave, med.Importe) });
                    if (errDoc is not null) return BadRequest(new { error = errDoc });
                }
            }
            if (!(med.RedirigidoEmpleadoId is > 0) && !aProveedor && !privada)
                return BadRequest(new { error = "Elegiste Redirigido pero no dijiste a quién se le pasa la plata." });
            // Sin decir "viajes o sueldo" se iba callado al sueldo: paso con $75.000 el 07/09.
            if (med.RedirigidoEmpleadoId is > 0 && string.IsNullOrWhiteSpace(med.RedirigidoDestino)
                && await _db.ViajesEmpleados.AnyAsync(v => v.NomEmpleadoId == med.RedirigidoEmpleadoId && v.IsActive))
                return BadRequest(new { error = "Falta decir de qué se lo descontás: viajes o sueldo." });
        }

        // 2026-09-30: fecha del cobro elegida a mano (Osmar carga las cobranzas días después del pago).
        // Se revisa acá, antes de crear nada (ver el comentario del 07/09 más arriba).
        var fechaCobro = DateTime.UtcNow;
        string? fechaElegida = null;   // para la auditoría: sólo si quedó otro día que hoy
        if (!string.IsNullOrWhiteSpace(req.Fecha))
        {
            if (!DateTime.TryParseExact(req.Fecha.Trim(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var fechaAr))
                return BadRequest(new { error = "La fecha del cobro no se entiende." });
            var hoyAr = DateTime.UtcNow.AddHours(-3).Date;
            if (fechaAr > hoyAr)
                return BadRequest(new { error = "La fecha del cobro no puede ser posterior a hoy." });
            if (fechaAr < hoyAr)
            {
                // Una caja ya contada (arqueo) no puede recibir plata de antes del conteo: esa plata
                // ya estaba en lo que se contó, y el saldo quedaría inflado.
                var cajaIdsMedios = (req.Medios ?? new()).Select(m => m.CajaId).Distinct().ToList();
                var arqueo = await _db.CafeCajaMovimientos
                    .Where(m => cajaIdsMedios.Contains(m.CajaId) && m.Tipo == "ARQUEO" && m.AnuladoAt == null && m.Fecha > fechaAr)
                    .OrderByDescending(m => m.Fecha)
                    .Select(m => new { m.Fecha, Caja = m.Caja != null ? m.Caja.Nombre : null })
                    .FirstOrDefaultAsync();
                if (arqueo is not null)
                    return BadRequest(new { error = $"La caja {arqueo.Caja} se contó el {arqueo.Fecha:dd/MM/yyyy}. No se puede cargar una cobranza de antes de ese día." });
                fechaCobro = fechaAr.AddHours(15);   // mediodía argentino, guardado en UTC como el resto
                fechaElegida = fechaAr.ToString("dd/MM/yyyy");
            }
        }

        // Generar numero correlativo
        var ultimoNum = await _db.CafeCobranzas
            .Select(c => c.Numero)
            .ToListAsync();
        var maxSec = 0;
        foreach (var num in ultimoNum)
        {
            var parts = (num ?? "").Split('-');
            if (parts.Length >= 2 && int.TryParse(parts[^1], out var n) && n > maxSec) maxSec = n;
        }
        var numero = $"0100-{(maxSec + 1):D8}";

        var cobranza = new CafeCobranza
        {
            Numero = numero,
            Fecha = fechaCobro,
            // 2026-06-06: ClienteId puede quedar null para cobranzas ocasionales (venta sin cliente)
            ClienteId = (req.ClienteId.HasValue && req.ClienteId.Value > 0) ? req.ClienteId.Value : null,
            Total = sumMedios,         // lo que efectivamente entro a las cajas
            Retenciones = retenciones,
            // 24/10/2026: la pantalla de Cobranzas no mandaba el operador y quedaban "sin trazabilidad".
            // Si no viene, el operador elegido arriba (o, sin operador, el usuario con el que se entró).
            Operador = !string.IsNullOrWhiteSpace(req.Operador) ? req.Operador : QuienCarga(),
            Observaciones = req.Observaciones,
            Estado = "VIGENTE"
        };
        _db.CafeCobranzas.Add(cobranza);
        await _db.SaveChangesAsync();  // necesito el Id para los hijos

        foreach (var comp in req.Comprobantes)
        {
            _db.CafeCobranzasComprobantes.Add(new CafeCobranzaComprobante
            {
                CobranzaId = cobranza.Id,
                VentaId = comp.VentaId,  // null = a cuenta (si tampoco hay reserva ni máquina)
                ReservaId = comp.ReservaId, // 2026-08-27: o una reserva de alquiler facturada
                ComodatoId = comp.ComodatoId is > 0 ? comp.ComodatoId : null, // 2026-10-06: o la cuota de una máquina
                ImporteUsd = comp.ComodatoId is > 0 ? comp.ImporteUsd : null,
                Importe = comp.Importe,
                NosLoQuedamos = comp.NosLoQuedamos   // 16/12/2026
            });

            // 2026-08-27: si la imputacion es a un ALQUILER, le sumamos lo cobrado a la reserva.
            // Asi el saldo que se ve en la pantalla de Reservas queda al dia solo, igual que
            // cuando cobra el repartidor con el QR. Al anular la cobranza se resta (ver Anular).
            if (comp.ReservaId is > 0)
            {
                var reserva = await _db.AlqReservas.FindAsync(comp.ReservaId!.Value);
                if (reserva is null)
                    return BadRequest(new { error = $"La reserva {comp.ReservaId} no existe" });
                if (reserva.Estado == "cancelado")
                    return BadRequest(new { error = $"La reserva {reserva.Numero} está cancelada — no se puede cobrar." });
                reserva.MontoCobrado += comp.Importe;
                reserva.UpdatedAt = DateTime.UtcNow;
            }
        }

        // 2026-08-18: puede venir null/vacio (cobranza de solo retencion o compensacion FA+NC).
        foreach (var med in req.Medios ?? new())
        {
            var caja = await _db.CafeCajas.FindAsync(med.CajaId);
            if (caja is null)
                return BadRequest(new { error = $"Caja {med.CajaId} no existe" });

            int? chequeId = null;
            // Si la caja es CHEQUES_CARTERA y vino info de cheque, lo creamos
            if (caja.Tipo == "CHEQUES_CARTERA" && med.Cheque is not null)
            {
                var ch = new CafeCheque
                {
                    Numero = med.Cheque.Numero,
                    Banco = med.Cheque.Banco,
                    Emisor = med.Cheque.Emisor,
                    Importe = med.Cheque.Importe,
                    FechaCobro = med.Cheque.FechaCobro,
                    FechaVencimiento = med.Cheque.FechaVencimiento,
                    Observaciones = med.Cheque.Observaciones,
                    ClienteOrigenId = req.ClienteId,
                    Estado = "EN_CARTERA",
                    CobranzaOrigenId = cobranza.Id
                };
                _db.CafeCheques.Add(ch);
                await _db.SaveChangesAsync();
                chequeId = ch.Id;
            }

            var medio = new CafeCobranzaMedio
            {
                CobranzaId = cobranza.Id,
                CajaId = med.CajaId,
                Importe = med.Importe,
                Referencia = med.Referencia,
                ChequeId = chequeId,
                // 2026-10-06: sólo la caja de dólares (ya validado y pasado a pesos arriba).
                ImporteUsd = caja.Tipo == TipoCajaUsd ? med.ImporteUsd : null,
                CotizacionUsd = caja.Tipo == TipoCajaUsd ? med.CotizacionUsd : null
            };
            _db.CafeCobranzasMedios.Add(medio);

            // Cobro REDIRIGIDO: la plata nunca pasa por ninguna caja nuestra, se la queda el
            // empleado y le cuenta como pago. Se cargan las dos patas de una sola vez.
            // "A nadie · queda en la privada": no genera pago ni movimiento, pero se guarda para que
            // quede dicho a proposito y no parezca una mitad sin cerrar. Ya se valido mas arriba.
            if (caja.Tipo == "V_PRIVADO"
                && string.Equals(med.RedirigidoDestino, "privada", StringComparison.OrdinalIgnoreCase))
                medio.RedirigidoDestino = "privada";

            if (caja.Tipo == "V_PRIVADO" && med.RedirigidoEmpleadoId is > 0)
            {
                await _db.SaveChangesAsync();   // necesito el Id del medio
                var (error, pagoId, movId) = await RedirigirAsync(
                    medio, caja, med.RedirigidoEmpleadoId.Value, med.RedirigidoDestino,
                    cobranza.Fecha, cliente?.Nombre, med.RedirigidoSobrante);
                if (error is not null) return BadRequest(new { error });
                medio.RedirigidoEmpleadoId = med.RedirigidoEmpleadoId;
                medio.RedirigidoDestino = med.RedirigidoDestino;
                medio.RedirigidoPagoId = pagoId;
                medio.RedirigidoMovimientoId = movId;
            }

            // 09/09/2026: misma jugada pero el que se queda con la plata es un PROVEEDOR.
            if (caja.Tipo == "V_PRIVADO" && med.RedirigidoProveedorId is > 0)
            {
                await _db.SaveChangesAsync();   // necesito el Id del medio
                var (error, pagoId, movId) = await RedirigirAProveedorAsync(
                    medio, caja, med.RedirigidoProveedorId.Value, med.RedirigidoDocClave,
                    cobranza.Fecha, cliente?.Nombre);
                if (error is not null) return BadRequest(new { error });
                medio.RedirigidoProveedorId = med.RedirigidoProveedorId;
                medio.RedirigidoDestino = "proveedor";
                medio.RedirigidoPagoId = pagoId;
                medio.RedirigidoMovimientoId = movId;
            }
        }
        await _db.SaveChangesAsync();

        // 2026-06-06: cliente puede ser null (venta ocasional). Usamos el snapshot de la venta para el audit log.
        var clienteAudit = cliente?.Nombre;
        if (clienteAudit is null)
        {
            var ventaIdRef = req.Comprobantes.FirstOrDefault(c => c.VentaId.HasValue)?.VentaId;
            if (ventaIdRef.HasValue)
            {
                var snap = await _db.CafeVentas.Where(v => v.Id == ventaIdRef.Value)
                    .Select(v => v.ClienteNombreSnapshot).FirstOrDefaultAsync();
                clienteAudit = string.IsNullOrWhiteSpace(snap) ? "(ocasional sin nombre)" : $"{snap} (ocasional)";
            }
            else clienteAudit = "(ocasional)";
        }
        await _audit.LogAsync("CafeCobranza", cobranza.Id.ToString(), "CREATE",
            $"Cobranza {numero} para cliente {clienteAudit}, total ${sumMedios:N2}"
            + (fechaElegida is null ? "" : $", fecha del cobro {fechaElegida}"));

        if (redi is not null)
        {
            var operadorHdr = Request.Headers["X-Operator-Name"].ToString();
            CafeRedirigidasPendientesController.MarcarVolcada(_db, _files, redi, cobranza.Id,
                !string.IsNullOrWhiteSpace(req.Operador) ? req.Operador
                : !string.IsNullOrWhiteSpace(operadorHdr) ? Uri.UnescapeDataString(operadorHdr) : User?.Identity?.Name);
            await _db.SaveChangesAsync();
            await _audit.LogAsync("CafeRedirigidaPendiente", redi.Id.ToString(), "VINCULAR",
                $"Redirigida por WhatsApp de {redi.EnviadoPor} volcada en la cobranza {numero} ({redi.Adjuntos.Count} adjuntos)");
            // 01/12/2026: ✅ en el WhatsApp de quien la mandó ("red ..." al fijo).
            await GastoWhatsAppService.ReaccionarAsync(_db, HttpContext.RequestServices.GetService<MetaWhatsAppService>(),
                HttpContext.RequestServices.GetRequiredService<ILogger<CafeCobranzasController>>(), redi.MensajeWaId, GastoWhatsAppService.EmojiCargado);
        }

        // Sincronizar flag IsPaid de las ventas imputadas (TRUE si saldo <= 0)
        await SincronizarIsPaidAsync(req.Comprobantes.Where(c => c.VentaId.HasValue).Select(c => c.VentaId!.Value).ToList());
        // 2026-10-06: la máquina baja su saldo (y queda PAGADA si llegó a cero).
        await CafeComodatoSaldoService.RecalcularAsync(_db,
            req.Comprobantes.Where(c => c.ComodatoId is > 0).Select(c => c.ComodatoId!.Value));

        return Ok(new { id = cobranza.Id, numero });
    }

    /// <summary>2026-10-06: tipo de la caja "Dólares (efectivo)".</summary>
    private const string TipoCajaUsd = "EFECTIVO_USD";
    /// <summary>Plata a la argentina (1.234,50): el contenedor corre en formato invariante.</summary>
    private static string Ar(decimal v) => v.ToString("N2", new System.Globalization.CultureInfo("es-AR"));

    // Resultado de NormalizarDolaresYMaquinasAsync (listas con los pesos ya calculados). Se usan una
    // sola vez por request (el controller se crea por pedido).
    private List<CrearComprobanteItem>? _normComps;
    private List<CrearMedioItem>? _normMedios;

    /// <summary>
    /// 2026-10-06: revisa las cuotas de MÁQUINA y la caja de DÓLARES de una cobranza nueva, antes de
    /// crear nada. Devuelve el error para el operador, o null si está todo bien.
    ///  - Máquina: tiene que existir, ser FINANCIADA, estar en el cliente, ser de este cliente (o de una
    ///    sucursal con su mismo CUIT) y no se le puede cobrar más de lo que le falta.
    ///  - Máquina en dólares: hace falta ImporteUsd; Importe (pesos) se respeta tal cual lo mandó la
    ///    pantalla, que lo calcula con el "Dólar del día" (es lo que el operador vio en su cuenta).
    ///  - Caja de dólares: hacen falta USD y dólar del día; Importe = USD × dólar (redondeado a centavos).
    /// Una máquina por renglón y una vez por cobranza.
    /// </summary>
    private async Task<string?> NormalizarDolaresYMaquinasAsync(CrearCobranzaRequest req, CafeCliente? cliente)
    {
        _normComps = null; _normMedios = null;
        var comps = req.Comprobantes ?? new();
        var maqItems = comps.Where(c => c.ComodatoId is > 0).ToList();
        if (maqItems.Count > 0)
        {
            if (cliente is null) return "Para cobrar la cuota de una máquina hay que elegir el cliente.";
            if (maqItems.Any(c => c.VentaId.HasValue || c.ReservaId is > 0))
                return "Un renglón es de una máquina o de un comprobante, no de los dos.";
            if (maqItems.GroupBy(c => c.ComodatoId).Any(g => g.Count() > 1))
                return "La misma máquina vino dos veces en la cobranza.";
            var ids = maqItems.Select(c => c.ComodatoId!.Value).ToList();
            var maquinas = await _db.CafeComodatos.AsNoTracking().Where(m => ids.Contains(m.Id)).ToDictionaryAsync(m => m.Id);
            var clientesValidos = new List<int> { cliente.Id };
            if (!string.IsNullOrWhiteSpace(cliente.Cuit) && cliente.Cuit.Length >= 8)
                clientesValidos = await _db.CafeClientes.Where(cl => cl.Cuit == cliente.Cuit).Select(cl => cl.Id).ToListAsync();
            var pagado = await CafeComodatoSaldoService.PagadoAsync(_db, ids);
            foreach (var it in maqItems)
            {
                if (!maquinas.TryGetValue(it.ComodatoId!.Value, out var m)) return $"La máquina {it.ComodatoId} no existe.";
                var nombre = CafeComodatoSaldoService.Nombre(m.Marca, m.Modelo);
                if (m.Modalidad != "FINANCIADA") return $"{nombre} no es financiada: no tiene cuotas para cobrar.";
                if (m.Estado != "EN_CLIENTE") return $"{nombre} no está en el cliente (está {m.Estado.ToLower()}): no se le puede cobrar.";
                if (!clientesValidos.Contains(m.ClienteId)) return $"{nombre} es de otro cliente.";
                if (it.Importe <= 0m) return $"Poné cuánto se paga de {nombre}.";
                var falta = (m.PrecioVenta ?? 0m) - (pagado.TryGetValue(m.Id, out var pg) ? pg : 0m);
                if (m.Moneda == "USD")
                {
                    if (it.ImporteUsd is not > 0m) return $"{nombre} es en dólares: poné cuántos dólares se pagan y el dólar del día.";
                    if (it.ImporteUsd.Value > falta + 0.01m) return $"A {nombre} le faltan USD {Ar(falta)}: no se le puede cobrar USD {Ar(it.ImporteUsd.Value)}.";
                }
                else
                {
                    if (it.ImporteUsd is > 0m) return $"{nombre} es en pesos: no lleva dólares.";
                    if (it.Importe > falta + 0.01m) return $"A {nombre} le faltan ${Ar(falta)}: no se le puede cobrar ${Ar(it.Importe)}.";
                }
            }
            _normComps = comps.Select(c => c.ComodatoId is > 0 ? c with { Importe = Math.Round(c.Importe, 2) } : c).ToList();
        }

        var medios = req.Medios ?? new();
        if (medios.Count > 0)
        {
            var cajaIds = medios.Select(m => m.CajaId).Distinct().ToList();
            var tipos = await _db.CafeCajas.AsNoTracking().Where(c => cajaIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Tipo);
            if (medios.Any(m => tipos.TryGetValue(m.CajaId, out var t) && t == TipoCajaUsd))
            {
                var nuevos = new List<CrearMedioItem>();
                foreach (var m in medios)
                {
                    if (!tipos.TryGetValue(m.CajaId, out var t) || t != TipoCajaUsd) { nuevos.Add(m with { ImporteUsd = null, CotizacionUsd = null }); continue; }
                    if (m.ImporteUsd is not > 0m) return "En la caja de dólares poné cuántos dólares entraron.";
                    if (m.CotizacionUsd is not > 0m) return "En la caja de dólares poné el dólar del día.";
                    if (m.Cheque is not null) return "La caja de dólares es sólo efectivo.";
                    nuevos.Add(m with { Importe = Math.Round(m.ImporteUsd.Value * m.CotizacionUsd.Value, 2) });
                }
                _normMedios = nuevos;
            }
            else if (medios.Any(m => m.ImporteUsd.HasValue || m.CotizacionUsd.HasValue))
                _normMedios = medios.Select(m => m with { ImporteUsd = null, CotizacionUsd = null }).ToList();
        }
        return null;
    }

    /// <summary>
    /// Recalcula el flag IsPaid de cada venta tras un cambio de cobranza.
    /// Una venta esta pagada si la suma de cobranzas aplicadas a ella (de cobranzas VIGENTES) >= Total.
    /// </summary>
    private async Task SincronizarIsPaidAsync(List<int> ventaIds)
    {
        if (ventaIds == null || ventaIds.Count == 0) return;
        var ventas = await _db.CafeVentas.Where(v => ventaIds.Contains(v.Id)).ToListAsync();
        if (ventas.Count == 0) return;
        var pagadoPorVenta = await _db.CafeCobranzasComprobantes
            .Where(c => c.VentaId != null && ventaIds.Contains(c.VentaId!.Value)
                && c.Cobranza!.Estado == "VIGENTE")
            .GroupBy(c => c.VentaId!.Value)
            .Select(g => new { VentaId = g.Key, Total = g.Sum(x => x.Importe) })
            .ToListAsync();
        var dict = pagadoPorVenta.ToDictionary(p => p.VentaId, p => p.Total);
        foreach (var v in ventas)
        {
            var pagado = dict.TryGetValue(v.Id, out var p) ? p : 0m;
            // Usamos MontoCobrable (Total con IVA si es factura ARCA) para que IsPaid sea correcto.
            var totalCobrar = (v.ArcaImpTotal.HasValue && v.ArcaImpTotal.Value > 0m) ? v.ArcaImpTotal.Value : v.Total;
            v.IsPaid = pagado >= totalCobrar - 0.01m;
        }
        await _db.SaveChangesAsync();
    }

    public record EliminarCobranzaRequest(string Password);

    /// <summary>
    /// Elimina FISICAMENTE una cobranza ANULADA. Requiere la clave del usuario actual
    /// como confirmacion porque borra registros historicos. Solo aplica a cobranzas
    /// que ya estan en estado ANULADA — las VIGENTES hay que anularlas primero.
    /// Borra los comprobantes/medios linkeados (FK cascade), no toca los cheques ya
    /// rechazados (esos quedan en la chequera como historial).
    /// </summary>
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Eliminar(int id, [FromBody] EliminarCobranzaRequest req)
    {
        // 1) Verificar clave del usuario actual
        var userIdClaim = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                       ?? User.FindFirst("sub")?.Value;
        if (!int.TryParse(userIdClaim, out var userId))
            return Unauthorized(new { error = "Sesion invalida" });
        var user = await _db.Users.FindAsync(userId);
        if (user is null) return Unauthorized(new { error = "Usuario no encontrado" });
        if (string.IsNullOrEmpty(req?.Password) || !BCrypt.Net.BCrypt.Verify(req.Password, user.PasswordHash))
            return BadRequest(new { error = "Clave incorrecta" });

        // 2) La cobranza debe existir y estar ANULADA
        var c = await _db.CafeCobranzas
            .Include(x => x.Medios)
            .Include(x => x.Comprobantes)
            .FirstOrDefaultAsync(x => x.Id == id);
        if (c is null) return NotFound();
        if (c.Estado != "ANULADA")
            return BadRequest(new { error = "Solo se pueden eliminar cobranzas ANULADAS. Anula la cobranza primero." });

        // 3) Borrar comprobantes y medios linkeados, despues la cobranza
        // 2026-08-24: antes de borrarla, soltar los movimientos del banco que la apuntaban
        // (quedarian colgados de un id que ya no existe).
        var movsBancoDel = await _db.CafeExtractoMovimientos.Where(m => m.CobranzaUsadaId == id).ToListAsync();
        foreach (var mb in movsBancoDel) mb.CobranzaUsadaId = null;
        // 2026-10-13: los cobros de Mercado Pago asociados a esta cobranza vuelven a quedar libres.
        foreach (var mp in await _db.MpPagos.Where(p => p.CobranzaUsadaId == id).ToListAsync())
        { mp.CobranzaUsadaId = null; mp.VentaIdAsociada = null; }
        if (c.Comprobantes.Count > 0) _db.CafeCobranzasComprobantes.RemoveRange(c.Comprobantes);
        if (c.Medios.Count > 0) _db.CafeCobranzasMedios.RemoveRange(c.Medios);
        _db.CafeCobranzas.Remove(c);
        await _db.SaveChangesAsync();
        await _audit.LogAsync("CafeCobranza", id.ToString(), "ELIMINAR", $"Cobranza {c.Numero} eliminada fisicamente (clave OK)", user.Email);
        return Ok(new { ok = true });
    }

    // ─── 2026-08-24: mandarle al cliente el comprobante del pago + como le queda la cuenta ───
    public record EnviarReciboRequest(bool Email, bool Whatsapp, string? EmailDestino = null,
        string? WhatsappDestino = null, string? LineaPhoneId = null);

    /// <summary>Manda el recibo de la cobranza (PDF) al cliente por mail y/o WhatsApp, junto con
    /// el resumen de lo que le queda debiendo. Devuelve el resultado de cada canal por separado:
    /// si uno falla, el otro puede haber salido igual.</summary>
    [HttpPost("{id:int}/enviar")]
    public async Task<IActionResult> EnviarRecibo(int id, [FromBody] EnviarReciboRequest req,
        [FromServices] EnvioReciboCobranzaService envio)
    {
        if (!req.Email && !req.Whatsapp) return BadRequest(new { error = "Elegí al menos un canal" });
        var r = await envio.EnviarAsync(id, req.Email, req.Whatsapp,
            req.EmailDestino, req.WhatsappDestino, req.LineaPhoneId);
        return Ok(r);
    }

    /// <summary>Vista previa del texto que se le va a mandar al cliente (sin mandarlo).</summary>
    [HttpGet("{id:int}/enviar/preview")]
    public async Task<IActionResult> PreviewRecibo(int id, [FromServices] EnvioReciboCobranzaService envio)
    {
        var c = await _db.CafeCobranzas
            .Include(x => x.Cliente)
            .Include(x => x.Comprobantes).ThenInclude(cc => cc.Venta)
            .FirstOrDefaultAsync(x => x.Id == id);
        if (c is null) return NotFound();
        return Ok(new { resumen = await envio.ArmarResumenAsync(c) });
    }

    [HttpPost("{id:int}/anular")]
    public async Task<IActionResult> Anular(int id)
    {
        var c = await _db.CafeCobranzas
            .Include(x => x.Medios)
            .Include(x => x.Comprobantes)
            .FirstOrDefaultAsync(x => x.Id == id);
        if (c is null) return NotFound();
        if (c.Estado == "ANULADA") return BadRequest(new { error = "Ya esta anulada" });
        c.Estado = "ANULADA";
        c.UpdatedAt = DateTime.UtcNow;

        // 2026-08-27: devolver el saldo de las RESERVAS DE ALQUILER que pagaba este recibo.
        // Las ventas no necesitan esto (su saldo se calcula sumando las imputaciones vigentes),
        // pero la reserva guarda el acumulado en MontoCobrado, asi que hay que restarlo a mano.
        foreach (var comp in c.Comprobantes.Where(x => x.ReservaId is > 0))
        {
            var reserva = await _db.AlqReservas.FindAsync(comp.ReservaId!.Value);
            if (reserva is null) continue;
            reserva.MontoCobrado = Math.Max(0m, reserva.MontoCobrado - comp.Importe);
            reserva.UpdatedAt = DateTime.UtcNow;
        }
        // 2026-08-24: soltar los movimientos del banco que se habian usado como forma de cobro.
        // Si no, la transferencia queda con el sello de "ya la use" apuntando a un recibo que ya no
        // existe: deja de ofrecerse como forma de cobro, la precarga desde el extracto no encuentra
        // nada (y no avisa), y en el listado del banco figura como cobrada. Caso real: $2.000.000
        // de Dulce Lugar del 21/08, mas otros 5 movimientos trabados desde mayo.
        var movsBanco = await _db.CafeExtractoMovimientos.Where(m => m.CobranzaUsadaId == id).ToListAsync();
        foreach (var mb in movsBanco) mb.CobranzaUsadaId = null;
        foreach (var mp in await _db.MpPagos.Where(p => p.CobranzaUsadaId == id).ToListAsync())
        { mp.CobranzaUsadaId = null; mp.VentaIdAsociada = null; }
        // Cobro redirigido: se borra el pago que se le habia hecho al empleado (le vuelve a quedar
        // la deuda) y se anula el renglon que cerraba la caja de paso.
        foreach (var m in c.Medios.Where(m => m.RedirigidoPagoId.HasValue || m.RedirigidoMovimientoId.HasValue))
            await DeshacerRedireccionAsync(m);

        // Si algun medio creo un cheque EN_CARTERA, lo marcamos como rechazado (cobranza revertida)
        foreach (var m in c.Medios.Where(m => m.ChequeId.HasValue))
        {
            var ch = await _db.CafeCheques.FindAsync(m.ChequeId!.Value);
            if (ch is not null && ch.Estado == "EN_CARTERA")
            {
                ch.Estado = "RECHAZADO";
                ch.FechaCambioEstado = DateTime.UtcNow;
                ch.Observaciones = (ch.Observaciones ?? "") + " · Cobranza anulada";
            }
        }
        await _db.SaveChangesAsync();
        // Re-sincronizar IsPaid de las ventas afectadas (que ahora vuelven a "no pagadas")
        await SincronizarIsPaidAsync(c.Comprobantes.Where(cc => cc.VentaId.HasValue).Select(cc => cc.VentaId!.Value).ToList());
        // 2026-10-06: la máquina recupera el saldo (si estaba PAGADA vuelve a "en cliente").
        await CafeComodatoSaldoService.RecalcularAsync(_db,
            c.Comprobantes.Where(cc => cc.ComodatoId is > 0).Select(cc => cc.ComodatoId!.Value));
        await _audit.LogAsync("CafeCobranza", id.ToString(), "ANULAR", $"Cobranza {c.Numero} anulada");
        return Ok(new { ok = true });
    }

    // 2026-08-18: Retenciones opcional. Si viene, se corrige el monto de retenciones de la cobranza
    // (null = dejar el que tenia). Sirve para el caso "el pago entro por cheque y el faltante era retencion".
    public record EditarImputacionesRequest(List<CrearComprobanteItem> Comprobantes, decimal? Retenciones = null);

    /// <summary>
    /// Re-imputa una cobranza VIGENTE: borra todas las filas de Cafe_CobranzasComprobantes
    /// y las re-crea con los nuevos importes. NO toca medios de cobro, cheques, cliente ni total.
    /// La suma de los nuevos importes debe igualar c.Total + retenciones (lo mismo que valida el Crear).
    /// 2026-08-18: ademas permite corregir el monto de RETENCIONES de la cobranza (req.Retenciones).
    /// No mueve plata: el total cobrado en cajas (c.Total) queda intacto, solo cambia cuanto saldo del
    /// cliente cancela la cobranza. Caso de uso: la cobranza nacio de un e-cheq y despues se supo que
    /// el faltante de la factura eran retenciones.
    /// Sincroniza IsPaid de las ventas afectadas (las viejas y las nuevas).
    /// Caso de uso: corregir una imputacion mal hecha (ej. monto que quedo "a cuenta" cuando debio
    /// ir a una factura, o viceversa) sin tener que anular y rehacer todo.
    /// </summary>
    [HttpPut("{id:int}/imputaciones")]
    public async Task<IActionResult> EditarImputaciones(int id, [FromBody] EditarImputacionesRequest req)
    {
        var c = await _db.CafeCobranzas
            .Include(x => x.Comprobantes)
            .FirstOrDefaultAsync(x => x.Id == id);
        if (c is null) return NotFound();
        if (c.Estado != "VIGENTE")
            return BadRequest(new { error = "Solo se pueden editar cobranzas VIGENTES" });
        if (req.Comprobantes == null || req.Comprobantes.Count == 0)
            return BadRequest(new { error = "Tiene que haber al menos una imputacion" });

        // 2026-08-18: si vino Retenciones, ese es el nuevo valor; si no, se mantiene el actual.
        var retencionesViejas = c.Retenciones;
        var retencionesNuevas = req.Retenciones.HasValue ? Math.Round(req.Retenciones.Value, 2) : retencionesViejas;
        if (retencionesNuevas < 0)
            return BadRequest(new { error = "Las retenciones no pueden ser negativas" });

        // 2026-08-27: las imputaciones a RESERVAS DE ALQUILER no se editan desde esta pantalla
        // (se maneja el saldo con MontoCobrado). Se conservan tal cual y su importe cuenta para
        // que el total siga cuadrando; si se borraran, la reserva quedaria cobrada de mas.
        // 2026-10-06: lo mismo con las cuotas de MÁQUINA (ComodatoId): quedan como están.
        // 16/12/2026: y lo que usó de su saldo a favor (renglón sin venta, en negativo) tampoco se toca.
        static bool QuedaFijo(CafeCobranzaComprobante cc) => cc.ReservaId is > 0 || cc.ComodatoId is > 0
            || (cc.VentaId is null && cc.Importe < 0m);
        var impAlquiler = c.Comprobantes.Where(QuedaFijo).ToList();
        if (req.Comprobantes.Any(x => x.VentaId is null && x.ReservaId is not > 0 && x.ComodatoId is not > 0 && x.Importe < 0m))
            return BadRequest(new { error = "Lo que queda a favor no puede ser negativo." });
        var errSobra = await ValidarSobrantesAsync(req.Comprobantes, c.ClienteId);
        if (errSobra is not null) return BadRequest(new { error = errSobra });
        // Si lo que había quedado a favor ya se descontó en otra cobranza, no se puede sacar de acá.
        if (c.ClienteId is int cliFavor)
        {
            var favorViejo = c.Comprobantes.Where(x => x.VentaId is null && !QuedaFijo(x) && !x.NosLoQuedamos).Sum(x => x.Importe);
            var favorNuevo = req.Comprobantes.Where(x => x.VentaId is null && x.ReservaId is not > 0 && x.ComodatoId is not > 0 && !x.NosLoQuedamos).Sum(x => x.Importe);
            if (favorNuevo < favorViejo - 0.01m)
            {
                var (sinUsar, _) = await HttpContext.RequestServices.GetRequiredService<CafeSaldosService>().GetACuentaClienteAsync(cliFavor);
                if (sinUsar + favorNuevo - favorViejo < -0.01m)
                    return BadRequest(new { error = "Esa plata a favor ya se usó en otra cobranza de este cliente: no se puede cambiar." });
            }
        }
        var montoAlquiler = impAlquiler.Sum(cc => cc.Importe);

        var sumNuevo = req.Comprobantes.Sum(x => x.Importe) + montoAlquiler;
        var esperado = c.Total + retencionesNuevas;
        if (Math.Abs(sumNuevo - esperado) > 0.01m)
            return BadRequest(new { error = $"No cuadra: imputado ${sumNuevo:N2} vs total+retenciones ${esperado:N2}" });

        // Validar ventas referenciadas: existan y pertenezcan al cliente de la cobranza (o a sucursales con mismo CUIT).
        var ventaIdsNuevas = req.Comprobantes.Where(x => x.VentaId.HasValue).Select(x => x.VentaId!.Value).Distinct().ToList();
        if (ventaIdsNuevas.Count > 0)
        {
            var ventas = await _db.CafeVentas.Where(v => ventaIdsNuevas.Contains(v.Id))
                .Select(v => new { v.Id, v.ClienteId }).ToListAsync();
            if (ventas.Count != ventaIdsNuevas.Count)
                return BadRequest(new { error = "Alguna venta referenciada no existe" });
            if (c.ClienteId.HasValue)
            {
                var cuitBase = await _db.CafeClientes.Where(cl => cl.Id == c.ClienteId.Value)
                    .Select(cl => cl.Cuit).FirstOrDefaultAsync();
                List<int> clientesValidos = new() { c.ClienteId.Value };
                if (!string.IsNullOrWhiteSpace(cuitBase))
                    clientesValidos = await _db.CafeClientes
                        .Where(cl => cl.Cuit == cuitBase).Select(cl => cl.Id).ToListAsync();
                var noPertenece = ventas.FirstOrDefault(v => !v.ClienteId.HasValue || !clientesValidos.Contains(v.ClienteId.Value));
                if (noPertenece is not null)
                    return BadRequest(new { error = $"La venta #{noPertenece.Id} no pertenece a este cliente" });
            }
        }

        // Ventas afectadas: las que tenia antes + las nuevas (para resincronizar IsPaid en ambas)
        var ventaIdsViejas = c.Comprobantes.Where(cc => cc.VentaId.HasValue).Select(cc => cc.VentaId!.Value).Distinct().ToList();
        var todasLasVentas = ventaIdsViejas.Concat(ventaIdsNuevas).Distinct().ToList();

        // Se borran solo las de ventas: las de alquiler quedan intactas (ver arriba).
        _db.CafeCobranzasComprobantes.RemoveRange(c.Comprobantes.Where(cc => !QuedaFijo(cc)));
        foreach (var comp in req.Comprobantes)
        {
            // 2026-10-06: acá sólo se re-imputan ventas y "a cuenta". Una máquina o un alquiler que viniera
            // en la lista se ignora: los de esta cobranza ya quedaron intactos (ver arriba).
            if (comp.ReservaId is > 0 || comp.ComodatoId is > 0) continue;
            _db.CafeCobranzasComprobantes.Add(new CafeCobranzaComprobante
            {
                CobranzaId = c.Id,
                VentaId = comp.VentaId,
                Importe = comp.Importe,
                NosLoQuedamos = comp.NosLoQuedamos
            });
        }
        c.Retenciones = retencionesNuevas;
        c.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        await SincronizarIsPaidAsync(todasLasVentas);

        var detalleRet = retencionesNuevas != retencionesViejas
            ? $", retenciones ${retencionesViejas:N2} -> ${retencionesNuevas:N2}"
            : "";
        await _audit.LogAsync("CafeCobranza", id.ToString(), "EDIT_IMPUTACIONES",
            $"Cobranza {c.Numero}: re-imputada en {req.Comprobantes.Count} items, suma ${sumNuevo:N2}{detalleRet}");
        return Ok(new { ok = true });
    }

    // ============================================================
    // 2026-06-25: Adjuntos (comprobante de retencion, de transferencia)
    // ============================================================

    public record CobranzaAdjuntoDto(int Id, int CobranzaId, string Tipo, string NombreOriginal,
        string? MimeType, long Tamano, DateTime CreatedAt);

    private static CobranzaAdjuntoDto MapAdjunto(CafeCobranzaAdjunto a) =>
        new(a.Id, a.CobranzaId, a.Tipo, a.NombreOriginal, a.MimeType, a.Tamano, a.CreatedAt);

    /// <summary>Lista los adjuntos de una cobranza.</summary>
    [HttpGet("{cobranzaId:int}/adjuntos")]
    public async Task<IActionResult> ListarAdjuntos(int cobranzaId)
    {
        var existe = await _db.CafeCobranzas.AnyAsync(c => c.Id == cobranzaId);
        if (!existe) return NotFound(new { error = "Cobranza no encontrada" });
        var adj = await _db.CafeCobranzaAdjuntos
            .Where(a => a.CobranzaId == cobranzaId)
            .OrderBy(a => a.CreatedAt)
            .ToListAsync();
        return Ok(adj.Select(MapAdjunto).ToList());
    }

    /// <summary>Sube un archivo adjunto a una cobranza. multipart/form-data con: file, tipo.</summary>
    [HttpPost("{cobranzaId:int}/adjuntos")]
    [RequestSizeLimit(AdjuntoMaxBytes + 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = AdjuntoMaxBytes + 1024)]
    public async Task<IActionResult> SubirAdjunto(int cobranzaId, [FromForm] IFormFile file, [FromForm] string tipo)
    {
        var c = await _db.CafeCobranzas.FirstOrDefaultAsync(x => x.Id == cobranzaId);
        if (c is null) return NotFound(new { error = "Cobranza no encontrada" });
        if (c.Estado == "ANULADA") return BadRequest(new { error = "Cobranza anulada — no se pueden agregar adjuntos" });
        if (file is null || file.Length == 0) return BadRequest(new { error = "No se envio ningun archivo" });
        if (file.Length > AdjuntoMaxBytes)
            return BadRequest(new { error = $"Archivo demasiado grande (max {AdjuntoMaxBytes / 1024 / 1024} MB)" });

        var tipoNorm = (tipo ?? "OTRO").ToUpperInvariant();
        if (!AdjuntoTiposValidos.Contains(tipoNorm))
            return BadRequest(new { error = $"Tipo invalido. Usa: {string.Join(", ", AdjuntoTiposValidos)}" });

        var ext = Path.GetExtension(file.FileName)?.ToLowerInvariant() ?? "";
        if (!AdjuntoExtensionesValidas.Contains(ext))
            return BadRequest(new { error = $"Formato no permitido. Usa: {string.Join(", ", AdjuntoExtensionesValidas)}" });

        var relativeDir = $"cobranzas/{cobranzaId}";
        var absDir = _files.ResolveSafe(relativeDir);
        Directory.CreateDirectory(absDir);
        var fileName = $"{Guid.NewGuid():N}{ext}";
        var absPath = Path.Combine(absDir, fileName);
        await using (var fs = System.IO.File.Create(absPath))
        {
            await file.CopyToAsync(fs);
        }

        var adjunto = new CafeCobranzaAdjunto
        {
            CobranzaId = cobranzaId,
            Tipo = tipoNorm,
            FilePath = $"{relativeDir}/{fileName}",
            NombreOriginal = file.FileName ?? "archivo",
            MimeType = file.ContentType,
            Tamano = file.Length,
            CreatedAt = DateTime.UtcNow
        };
        _db.CafeCobranzaAdjuntos.Add(adjunto);
        await _db.SaveChangesAsync();

        await _audit.LogAsync("CafeCobranza", cobranzaId.ToString(), "ADJUNTO_UPLOAD",
            $"{tipoNorm}: {adjunto.NombreOriginal} ({adjunto.Tamano} bytes)");
        return Ok(MapAdjunto(adjunto));
    }

    /// <summary>Descarga el archivo adjunto.</summary>
    [HttpGet("adjuntos/{adjuntoId:int}/download")]
    public async Task<IActionResult> DescargarAdjunto(int adjuntoId)
    {
        var a = await _db.CafeCobranzaAdjuntos.FirstOrDefaultAsync(x => x.Id == adjuntoId);
        if (a is null) return NotFound(new { error = "Adjunto no encontrado" });

        string absPath;
        try { absPath = _files.ResolveSafe(a.FilePath); }
        catch { return NotFound(new { error = "Path invalido" }); }
        if (!System.IO.File.Exists(absPath))
            return NotFound(new { error = "Archivo no encontrado en disco" });

        var mime = string.IsNullOrEmpty(a.MimeType) ? "application/octet-stream" : a.MimeType;
        return PhysicalFile(absPath, mime, a.NombreOriginal);
    }

    /// <summary>Borra un adjunto (archivo + registro).</summary>
    [HttpDelete("adjuntos/{adjuntoId:int}")]
    public async Task<IActionResult> BorrarAdjunto(int adjuntoId)
    {
        var a = await _db.CafeCobranzaAdjuntos.FirstOrDefaultAsync(x => x.Id == adjuntoId);
        if (a is null) return NotFound(new { error = "Adjunto no encontrado" });

        try
        {
            var absPath = _files.ResolveSafe(a.FilePath);
            if (System.IO.File.Exists(absPath)) System.IO.File.Delete(absPath);
        }
        catch { /* el registro se borra igual */ }

        _db.CafeCobranzaAdjuntos.Remove(a);
        await _db.SaveChangesAsync();

        await _audit.LogAsync("CafeCobranza", a.CobranzaId.ToString(), "ADJUNTO_DELETE",
            $"{a.Tipo}: {a.NombreOriginal}");
        return Ok(new { ok = true });
    }

    // ─────────────────────────────────────────────────────────────────────────────────────
    //  14/09/2026 — COBRANZA DESDE EL CHAT DE WHATSAPP.
    //  El cliente manda la foto del pago y la cobranza se carga ahí mismo: la foto queda adjunta
    //  sin bajarla ni volverla a subir. (Sin IA: el dueño no la quiere, 14/09.)
    // ─────────────────────────────────────────────────────────────────────────────────────

    public record DesdeWhatsappRequest(string? MediaUrl, string? Tipo = null);
    public record CajaChatDto(int Id, string Nombre, string Tipo);

    /// <summary>Las cajas en las que se puede cargar un pago desde el chat: efectivo y la de paso del
    /// redirigido. Sin saldos — el listado de Tesorería → Cajas los trae y el celular no los tiene que ver.</summary>
    [HttpGet("cajas-chat")]
    public async Task<IActionResult> CajasChat()
        => Ok(await _db.CafeCajas
            .Where(c => c.IsActive && (c.Tipo == "EFECTIVO" || c.Tipo == "V_PRIVADO"))
            .OrderBy(c => c.Orden).ThenBy(c => c.Nombre)
            .Select(c => new CajaChatDto(c.Id, c.Nombre, c.Tipo))
            .ToListAsync());

    /// <summary>La sesión nació de la huella del WhatsApp del celular (ver WaMovilScopeMiddleware).</summary>
    private bool EsSesionDeHuella()
        => User.FindFirst(Api.Middleware.WaMovilScopeMiddleware.ClaimScope)?.Value == Api.Middleware.WaMovilScopeMiddleware.ScopeWaMovil;

    /// <summary>
    /// Busca el archivo del chat a partir de su URL (".../api/whatsapp/twilio/files/{token}.jpg").
    /// Sólo se acepta un token de la tabla de adjuntos: nunca se arma una ruta con lo que manda el navegador.
    /// </summary>
    private async Task<(WhatsAppTwilioUpload? up, string? path)> ResolverAdjuntoWhatsappAsync(string? mediaUrl)
    {
        if (string.IsNullOrWhiteSpace(mediaUrl)) return (null, null);
        var i = mediaUrl.IndexOf("/files/", StringComparison.OrdinalIgnoreCase);
        if (i < 0) return (null, null);
        var token = Path.GetFileNameWithoutExtension(mediaUrl[(i + "/files/".Length)..].Split('?', '#')[0]);
        if (string.IsNullOrWhiteSpace(token)) return (null, null);

        var up = await _db.WhatsAppTwilioUploads.AsNoTracking().FirstOrDefaultAsync(u => u.Token == token);
        if (up is null) return (null, null);
        var path = Path.Combine("/data/whatsapp-uploads", Path.GetFileName(up.StoredFilename));
        return System.IO.File.Exists(path) ? (up, path) : (up, null);
    }

    /// <summary>Copia a la cobranza el archivo que el cliente mandó por WhatsApp.</summary>
    [HttpPost("{cobranzaId:int}/adjuntos/desde-whatsapp")]
    public async Task<IActionResult> AdjuntarDesdeWhatsapp(int cobranzaId, [FromBody] DesdeWhatsappRequest req)
    {
        var c = await _db.CafeCobranzas.FirstOrDefaultAsync(x => x.Id == cobranzaId);
        if (c is null) return NotFound(new { error = "Cobranza no encontrada" });
        if (c.Estado == "ANULADA") return BadRequest(new { error = "Cobranza anulada — no se pueden agregar adjuntos" });

        var (up, origen) = await ResolverAdjuntoWhatsappAsync(req.MediaUrl);
        if (up is null || origen is null) return NotFound(new { error = "No encontré el archivo del chat" });

        var tipoNorm = (req.Tipo ?? "OTRO").ToUpperInvariant();
        if (!AdjuntoTiposValidos.Contains(tipoNorm)) tipoNorm = "OTRO";
        var ext = Path.GetExtension(up.StoredFilename).ToLowerInvariant();
        if (!AdjuntoExtensionesValidas.Contains(ext))
            return BadRequest(new { error = $"Formato no permitido. Usa: {string.Join(", ", AdjuntoExtensionesValidas)}" });
        var tamano = new FileInfo(origen).Length;
        if (tamano > AdjuntoMaxBytes)
            return BadRequest(new { error = $"Archivo demasiado grande (max {AdjuntoMaxBytes / 1024 / 1024} MB)" });

        var relativeDir = $"cobranzas/{cobranzaId}";
        var absDir = _files.ResolveSafe(relativeDir);
        Directory.CreateDirectory(absDir);
        var fileName = $"{Guid.NewGuid():N}{ext}";
        System.IO.File.Copy(origen, Path.Combine(absDir, fileName));

        var adjunto = new CafeCobranzaAdjunto
        {
            CobranzaId = cobranzaId,
            Tipo = tipoNorm,
            FilePath = $"{relativeDir}/{fileName}",
            NombreOriginal = string.IsNullOrWhiteSpace(up.OriginalFilename) ? $"comprobante{ext}" : up.OriginalFilename,
            MimeType = up.ContentType,
            Tamano = tamano,
            CreatedAt = DateTime.UtcNow
        };
        _db.CafeCobranzaAdjuntos.Add(adjunto);
        await _db.SaveChangesAsync();

        await _audit.LogAsync("CafeCobranza", cobranzaId.ToString(), "ADJUNTO_UPLOAD",
            $"{tipoNorm} desde WhatsApp: {adjunto.NombreOriginal} ({adjunto.Tamano} bytes)");
        return Ok(MapAdjunto(adjunto));
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════
    // COBRO REDIRIGIDO (05/09/2026)
    //
    // El cliente paga una venta nuestra pero la plata se la queda un empleado, y eso le cuenta
    // como pago de lo que le debemos. Es UNA sola operación: entra la cobranza y sale el pago al
    // mismo tiempo, sin que la plata pase por ninguna caja nuestra.
    //
    // Antes esto se cargaba por la mitad — sólo la entrada — y por eso la caja de paso habia
    // juntado $27.316.100 en 252 cobranzas que no eran plata de nadie.
    // ═════════════════════════════════════════════════════════════════════════════════════════

    public record DestinatarioDto(
        int EmpleadoId, string Nombre, bool TieneViajes, int? ViajesEmpleadoId,
        decimal DeudaViajes, decimal DeudaSueldo, List<OtraDeudaDto> OtrasDeudas);
    /// <summary>19/12/2026: lo que se le debe además del sueldo (aguinaldo, horas extras…).</summary>
    public record OtraDeudaDto(string Tipo, int Mes, decimal Debe);

    /// <summary>
    /// A quién se le puede redirigir una cobranza: los empleados activos. Los que además cobran
    /// por entrega (hoy sólo Nacho) vienen con las dos deudas, para que la pantalla pregunte
    /// contra cuál se imputa.
    /// </summary>
    [HttpGet("destinatarios")]
    public async Task<IActionResult> Destinatarios()
    {
        var empleados = await _db.NomEmpleados.Where(e => e.IsActive)
            .OrderBy(e => e.Nombre).ToListAsync();
        var fichasViajes = await _db.ViajesEmpleados
            .Where(v => v.IsActive && v.NomEmpleadoId != null).ToListAsync();

        var salida = new List<DestinatarioDto>();
        foreach (var e in empleados)
        {
            var ficha = fichasViajes.FirstOrDefault(v => v.NomEmpleadoId == e.Id);

            decimal deudaViajes = 0m;
            if (ficha is not null)
            {
                var ganado = await _db.ViajesEntregas.Where(x => x.EmpleadoId == ficha.Id).SumAsync(x => (decimal?)x.Tarifa) ?? 0m;
                var regs = await _db.ViajesRegistros.Where(r => r.EmpleadoId == ficha.Id)
                    .SumAsync(r => (decimal?)((decimal)r.CantidadCABA * r.TarifaCABA + (decimal)r.CantidadPCIA * r.TarifaPCIA)) ?? 0m;
                var pagado = await _db.ViajesPagos.Where(x => x.EmpleadoId == ficha.Id).SumAsync(x => (decimal?)x.Importe) ?? 0m;
                deudaViajes = ganado + regs - pagado;
            }

            // 19/12/2026: sólo el SUELDO (antes venía mezclado con el aguinaldo y las horas extras).
            var deudas = await Services.SueldoReparto.DeudasAsync(_db, e.Id);
            salida.Add(new DestinatarioDto(e.Id, e.Nombre, ficha is not null, ficha?.Id, deudaViajes,
                deudas.Where(d => d.Tipo == "sueldo").Sum(d => d.Debe),
                deudas.Where(d => d.Tipo != "sueldo").GroupBy(d => new { d.Tipo, d.Anio, d.Mes })
                    .Select(g => new OtraDeudaDto(g.Key.Tipo, g.Key.Mes, g.Sum(d => d.Debe))).ToList()));
        }
        // 14/09/2026: con la huella del celu carga cobranzas cualquiera del equipo. Lo que se le debe
        // de sueldo y viajes a cada empleado NO es para que lo vea todo el mundo: va en cero.
        if (EsSesionDeHuella())
            salida = salida.Select(d => d with { DeudaViajes = 0m, DeudaSueldo = 0m, OtrasDeudas = new() }).ToList();
        return Ok(salida);
    }

    // ─────────────────────────────────────────────────────────────────────────────────────
    //  09/09/2026 — Proveedores que pueden recibir un cobro redirigido.
    //  Sólo los tildados en su ficha: hay 560 activos y una lista así es un dedazo asegurado.
    // ─────────────────────────────────────────────────────────────────────────────────────

    public record ProveedorRedirDto(int Id, string Nombre, decimal Saldo, int FacturasPendientes);
    /// <summary>17/09/2026: Clave = documento de la cuenta corriente (factura de AFIP o cotización).
    /// Id quedó en 0: antes era el Id de Cafe_Compras.</summary>
    public record FacturaProvDto(int Id, string Numero, DateTime Fecha, decimal Total, decimal Saldo, string? Comprobante, string Clave = "");

    [HttpGet("destinatarios-proveedores")]
    public async Task<IActionResult> DestinatariosProveedores()
    {
        var provs = await _db.CafeProveedores
            .Where(p => p.IsActive && p.AceptaRedirigido)
            .OrderBy(p => p.Nombre)
            .Select(p => new { p.Id, p.Nombre })
            .ToListAsync();
        if (provs.Count == 0) return Ok(new List<ProveedorRedirDto>());

        // 17/09/2026: saldo y pendientes salen de la cuenta corriente (facturas de AFIP + cotizaciones).
        // Los que no llevan cuenta corriente dan 0 y el cobro va a cuenta.
        var cuentas = await _ctacte.CalcularAsync(provs.Select(p => p.Id).ToList());
        var salida = provs.Select(p =>
        {
            var c = cuentas.GetValueOrDefault(p.Id);
            return new ProveedorRedirDto(p.Id, p.Nombre, c?.Total ?? 0m, c?.Pendientes.Count ?? 0);
        }).ToList();
        if (EsSesionDeHuella()) salida = salida.Select(x => x with { Saldo = 0m }).ToList();

        return Ok(salida);
    }

    /// <summary>Lo que ese proveedor tiene pendiente en su cuenta corriente. Si devuelve vacío, la
    /// cobranza va "a cuenta".</summary>
    [HttpGet("proveedor/{proveedorId:int}/facturas-pendientes")]
    public async Task<IActionResult> FacturasPendientes(int proveedorId)
    {
        var c = await _ctacte.GetCuentaAsync(proveedorId);
        if (c is null) return Ok(new List<FacturaProvDto>());
        return Ok(c.Pendientes.Select(d => new FacturaProvDto(0, d.Numero, d.Fecha, d.Total, d.Saldo, d.Etiqueta, d.Clave)).ToList());
    }

    /// <summary>
    /// Le imputa la plata al empleado. Devuelve el error (si algo no cierra), el id del pago que
    /// generó y el del renglón que deja la caja de paso en cero.
    /// </summary>
    private async Task<(string? error, int? pagoId, int? movId)> RedirigirAsync(
        CafeCobranzaMedio medio, Models.CafeCaja caja, int nomEmpleadoId, string? destino,
        DateTime fecha, string? clienteNombre, string? sobrante)
    {
        var emp = await _db.NomEmpleados.FindAsync(nomEmpleadoId);
        if (emp is null) return ("El empleado al que se redirige no existe", null, null);

        var deQuien = string.IsNullOrWhiteSpace(clienteNombre) ? "" : $" de {clienteNombre}";
        var esViajes = string.Equals(destino, "viajes", StringComparison.OrdinalIgnoreCase);
        int? pagoId;

        if (esViajes)
        {
            var ficha = await _db.ViajesEmpleados
                .FirstOrDefaultAsync(v => v.NomEmpleadoId == nomEmpleadoId && v.IsActive);
            if (ficha is null) return ($"{emp.Nombre} no cobra por entrega, elegí el sueldo", null, null);

            // Si es más de lo que se le debe queda a favor: el saldo de viajes se va en negativo y
            // se descuenta solo de los viajes que vaya haciendo (decisión del dueño, 05/09).
            var pago = new Models.ViajesPago
            {
                EmpleadoId = ficha.Id,
                Fecha = fecha.Date,
                Descripcion = $"Cobranza redirigida{deQuien}",
                Importe = medio.Importe,
                // 08/09/2026: quien lo cargo, para que se vea en la cuenta del repartidor.
                CargadoPor = QuienCarga(),
                // Y que el repartidor confirme si esa plata le llegó: es justo el caso donde la
                // plata nunca pasa por nosotros, asi que nadie mas puede chequearlo.
                PideConfirmacion = true
            };
            _db.ViajesPagos.Add(pago);
            await _db.SaveChangesAsync();
            pagoId = pago.Id;
        }
        else
        {
            // 19/12/2026: hasta lo que se le debe de SUELDO (del mes más viejo al más nuevo). Lo que sobra va a otra
            // cosa que se le deba o queda a cuenta, según lo que eligió quien carga; sin elegir no se guarda.
            var detalle = $"Cobranza redirigida{deQuien}";
            var (error, pagos, _) = await Services.SueldoReparto.RepartirAsync(_db, new Services.SueldoReparto.Plata
            {
                EmpleadoId = emp.Id, Monto = medio.Importe, Metodo = "redirigido", Fecha = fecha,
                Detalle = detalle.Length > 500 ? detalle[..500] : detalle,
                CajaId = null,   // no sale de ninguna caja: la plata nunca fue nuestra
                CobranzaMedioId = medio.Id, Quien = QuienCarga()
            }, d => d.Tipo == "sueldo", sobrante);
            if (error is not null) return (error, null, null);
            pagoId = pagos.FirstOrDefault()?.Id;
        }

        // La caja de paso tiene que quedar en cero: la cobranza la sube, este renglón la baja.
        // Si algún día no cierra, ese saldo es el aviso de que quedó una mitad sin imputar.
        var mov = new Models.CafeCajaMovimiento
        {
            CajaId = caja.Id,
            Fecha = fecha.Date,
            Tipo = "REDIRIGIDO",
            Importe = -Math.Abs(medio.Importe),
            Motivo = $"Redirigido a {emp.Nombre} ({(esViajes ? "viajes" : "sueldo")}){deQuien}",
            CargadoPor = User?.Identity?.Name
        };
        _db.CafeCajaMovimientos.Add(mov);
        await _db.SaveChangesAsync();

        return (null, pagoId, mov.Id);
    }

    /// <summary>
    /// 09/09/2026 — Le imputa la plata a un PROVEEDOR: genera el pago (el mismo que se carga a mano
    /// en "Pagos a proveedores") y el renglón que deja la caja de paso en cero.
    ///
    /// ⚠ El pago se crea SIN medio de pago a propósito. El saldo de las cajas ya resta los
    /// Cafe_PagosProveedorMedios (ver CafeCajasController): si le pusiera un medio contra la caja
    /// Redirigido, esa plata se restaría DOS veces —una por el medio y otra por el movimiento— y la
    /// caja quedaría en negativo. Como acá la plata nunca fue nuestra, no hay medio: igual que el
    /// pago de sueldo redirigido, que va con CajaId = null.
    /// Por eso Total se setea a mano: el estado de cuenta del proveedor usa ese campo.
    /// </summary>
    private async Task<(string? error, int? pagoId, int? movId)> RedirigirAProveedorAsync(
        CafeCobranzaMedio medio, Models.CafeCaja caja, int proveedorId, string? docClave,
        DateTime fecha, string? clienteNombre)
    {
        var prov = await _db.CafeProveedores.FindAsync(proveedorId);
        if (prov is null) return ("El proveedor al que se redirige no existe", null, null);

        var deQuien = string.IsNullOrWhiteSpace(clienteNombre) ? "" : $" de {clienteNombre}";

        var pago = new Models.CafePagoProveedor
        {
            Numero = await _ctacte.SiguienteNumeroAsync(),
            Fecha = fecha.Date,
            ProveedorId = proveedorId,
            Total = medio.Importe,
            Retenciones = 0m,
            Operador = QuienCarga(),
            Observaciones = $"Cobranza redirigida{deQuien}",
            Estado = "VIGENTE"
        };
        _db.CafePagosProveedor.Add(pago);
        await _db.SaveChangesAsync();

        // Contra qué va: una factura de AFIP o una cotización de su cuenta corriente. Sin documento
        // queda "a cuenta": el saldo del proveedor sale bien igual porque se lleva por totales.
        var renglon = new Models.CafePagoProveedorComprobante { PagoId = pago.Id, Importe = medio.Importe };
        ProveedorCtaCteService.AplicarClave(renglon, docClave);
        _db.CafePagosProveedorComprobantes.Add(renglon);
        await _db.SaveChangesAsync();

        var mov = new Models.CafeCajaMovimiento
        {
            CajaId = caja.Id,
            Fecha = fecha.Date,
            Tipo = "REDIRIGIDO",
            Importe = -Math.Abs(medio.Importe),
            Motivo = $"Redirigido a {prov.Nombre} (proveedor){deQuien}",
            CargadoPor = User?.Identity?.Name
        };
        _db.CafeCajaMovimientos.Add(mov);
        await _db.SaveChangesAsync();

        return (null, pago.Id, mov.Id);
    }

    /// <summary>Quién está cargando esto: el operador elegido en la pantalla (OSMAR / GABRIEL /
    /// GERMÁN), que es lo mismo que guarda la auditoría. El login es "admin" para todos.</summary>
    private string? QuienCarga()
    {
        var op = Request?.Headers["X-Operator-Name"].FirstOrDefault();
        return string.IsNullOrWhiteSpace(op) ? User?.Identity?.Name : op.Trim();
    }

    /// <summary>Deshace la redirección: al empleado le vuelve a quedar la deuda.</summary>
    private async Task DeshacerRedireccionAsync(CafeCobranzaMedio medio)
    {
        // 19/12/2026: al sueldo. Puede tener varias partes (o estar toda a cuenta, sin pago): se van juntas.
        if (medio.RedirigidoEmpleadoId is > 0 && !string.Equals(medio.RedirigidoDestino, "viajes", StringComparison.OrdinalIgnoreCase))
        {
            await Services.SueldoReparto.DeshacerRedirigidaAsync(_db, medio.Id, medio.RedirigidoPagoId);
            medio.RedirigidoPagoId = null;
        }
        if (medio.RedirigidoPagoId.HasValue)
        {
            // 09/09/2026: si fue a un PROVEEDOR, el pago se anula (no se borra) para que quede el
            // rastro, igual que cualquier otro pago a proveedor anulado. Con Estado != VIGENTE deja
            // de contar en su cuenta corriente y la deuda le vuelve sola.
            if (string.Equals(medio.RedirigidoDestino, "proveedor", StringComparison.OrdinalIgnoreCase))
            {
                var pp = await _db.CafePagosProveedor.FindAsync(medio.RedirigidoPagoId.Value);
                if (pp is not null && pp.Estado == "VIGENTE")
                {
                    pp.Estado = "ANULADA";   // así lo escribe el resto del sistema (CafePagosProveedorController)
                    pp.UpdatedAt = DateTime.UtcNow;
                }
            }
            else if (string.Equals(medio.RedirigidoDestino, "viajes", StringComparison.OrdinalIgnoreCase))
            {
                var pv = await _db.ViajesPagos.FindAsync(medio.RedirigidoPagoId.Value);
                if (pv is not null)
                {
                    // Los viajes que ese pago habia cerrado vuelven a quedar pendientes.
                    var entregas = await _db.ViajesEntregas.Where(x => x.LiquidadoPagoId == pv.Id).ToListAsync();
                    foreach (var en in entregas) en.LiquidadoPagoId = null;
                    _db.ViajesPagos.Remove(pv);
                }
            }
            else
            {
                var pn = await _db.NomPagos.FindAsync(medio.RedirigidoPagoId.Value);
                if (pn is not null)
                {
                    var liq = await _db.NomLiquidaciones.FindAsync(pn.LiquidacionId);
                    if (liq is not null && liq.Estado == "pagado") liq.Estado = "pendiente";
                    _db.NomPagos.Remove(pn);
                }
            }
            medio.RedirigidoPagoId = null;
        }

        if (medio.RedirigidoMovimientoId.HasValue)
        {
            var mov = await _db.CafeCajaMovimientos.FindAsync(medio.RedirigidoMovimientoId.Value);
            if (mov is not null && mov.AnuladoAt == null)
            {
                mov.AnuladoAt = DateTime.UtcNow;
                mov.AnuladoPor = User?.Identity?.Name;
            }
            medio.RedirigidoMovimientoId = null;
        }
        await _db.SaveChangesAsync();
    }
}
