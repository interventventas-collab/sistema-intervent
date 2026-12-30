using System.Net.Http.Headers;
using System.Text.Json;
using Api.Data;
using Api.DTOs;
using Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Api.Services;

public record MeliFacturaRenglon(string Descripcion, decimal Cantidad, decimal PrecioConIva);

/// <summary>Estado: MELI | PROPIA | PROCESO | SIN | REVISAR.</summary>
public record MeliFacturaEstadoDto(long MeliOrderId, string Estado, string? Numero, int? PropiaId, string? Aviso,
    bool FaltaSubir = false, string? SubidaError = null, DateTime? MensajeAt = null, string? MensajeError = null, bool PuedeMandar = false);

public class MeliFacturaBorradorDto
{
    public long SaleKey { get; set; }
    public string Empresa { get; set; } = "";
    public string EmpresaCuit { get; set; } = "";
    public string Comprador { get; set; } = "";
    public string Nombre { get; set; } = "";
    public string? Domicilio { get; set; }
    public int DocTipo { get; set; } = 99;
    public string DocNro { get; set; } = "";
    public int CondicionIvaId { get; set; } = 5;
    public List<MeliFacturaRenglon> Items { get; set; } = new();
    public decimal Total { get; set; }
    /// <summary>ME1: envío que pagó el comprador y cobramos nosotros. No está sumado.</summary>
    public decimal EnvioCobrado { get; set; }
    public string? Aviso { get; set; }
    /// <summary>True si nombre y domicilio salieron de ARCA.</summary>
    public bool DeArca { get; set; }
    /// <summary>True en desarrollo: no se emite nada real.</summary>
    public bool ModoPrueba { get; set; }
}

public class MeliFacturaEmitirRequest
{
    public string Nombre { get; set; } = "";
    public string? Domicilio { get; set; }
    public int DocTipo { get; set; }
    public string? DocNro { get; set; }
    public int CondicionIvaId { get; set; }
    /// <summary>Total que la persona vio en pantalla: si cambió, no se emite.</summary>
    public decimal TotalVisto { get; set; }
}

public record MeliFacturaResultadoDto(bool Ok, string Mensaje, int? PropiaId = null);

/// <summary>
/// 30/12/2026: factura desde Órdenes las ventas de MercadoLibre que MeLi no facturó.
/// No crea venta, no toca stock ni deudas. Ver MeliFacturaPropia.
/// </summary>
public class MeliFacturacionPropiaService
{
    private readonly AppDbContext _db;
    private readonly ContadoraService _contadora;
    private readonly MeliAccountService _cuentas;
    private readonly ArcaInvoiceService _arca;
    private readonly ArcaWsService _ws;
    private readonly ArcaInvoicePdfService _pdf;
    private readonly ArcaEmisorService _emisores;
    private readonly ArcaPadronService _padron;
    private readonly IHttpClientFactory _http;
    private readonly IHostEnvironment _env;
    private readonly ILogger<MeliFacturacionPropiaService> _log;

    public MeliFacturacionPropiaService(AppDbContext db, ContadoraService contadora, MeliAccountService cuentas,
        ArcaInvoiceService arca, ArcaWsService ws, ArcaInvoicePdfService pdf, ArcaEmisorService emisores, ArcaPadronService padron,
        IHttpClientFactory http, IHostEnvironment env, ILogger<MeliFacturacionPropiaService> log)
    {
        _db = db; _contadora = contadora; _cuentas = cuentas; _arca = arca; _ws = ws; _pdf = pdf;
        _emisores = emisores; _padron = padron; _http = http; _env = env; _log = log;
    }

    public static string NombreCondicion(int id) => id switch
    {
        1 => "IVA Responsable Inscripto", 4 => "IVA Exento", 6 => "Monotributo",
        7 => "Sujeto No Categorizado", 15 => "IVA No Alcanzado", _ => "Consumidor Final"
    };

    private static int CondicionDeMeli(string? t)
    {
        var s = (t ?? "").ToUpperInvariant();
        if (s.Contains("INSCRIPTO")) return 1;
        if (s.Contains("EXENTO")) return 4;
        if (s.Contains("MONOTRIBUT")) return 6;
        if (s.Contains("NO CATEGORIZADO")) return 7;
        if (s.Contains("NO ALCANZADO")) return 15;
        return 5;
    }

    /// <summary>A para inscriptos y monotributistas, B para el resto.</summary>
    private static int CbteTipoDe(int cond) => cond is 1 or 6 ? 1 : 6;
    private static string Numero(int cbteTipo, int pto, int? nro) => $"{(cbteTipo == 1 ? "A" : "B")} {pto:0000}-{nro:00000000}";
    private static bool MeliLaFacturo(MeliFactura? f) => f?.Status == "authorized";

    /// <summary>Recién se da por "sin facturar" si MeLi contestó que no la tiene pasadas 48 h de la venta
    /// (DateCreated en hora argentina, SyncedAt en UTC). El 99,9% sale antes de las 24 h.</summary>
    private static bool ConfirmadaSinFactura(MeliFactura? f, DateTime ventaAr)
        => f != null && f.Status != "authorized" && f.Status != "pending_authorization" && f.SyncedAt >= ventaAr.AddHours(51);

    // ── Listado ─────────────────────────────────────────────────────────────
    public async Task<List<MeliFacturaEstadoDto>> EstadosAsync(DateTime desde, DateTime hasta, string? buscar, CancellationToken ct)
    {
        var ids = string.IsNullOrWhiteSpace(buscar) ? null : await MeliOrderBusqueda.IdsAsync(_db, buscar, ct);
        var filas = await (from o in _db.MeliOrders.AsNoTracking()
                           where ids != null ? ids.Contains(o.MeliOrderId) : o.DateCreated >= desde && o.DateCreated <= hasta
                           join f in _db.MeliFacturas.AsNoTracking() on o.MeliOrderId equals f.MeliOrderId into fs
                           from f in fs.DefaultIfEmpty()
                           select new { o.MeliOrderId, o.PackId, o.Status, o.DateCreated, F = f }).ToListAsync(ct);
        var propias = new Dictionary<long, MeliFacturaPropia>();
        foreach (var p in await _db.MeliFacturasPropias.AsNoTracking().ToListAsync(ct))
            foreach (var id in p.OrderIds.Split(',', StringSplitOptions.RemoveEmptyEntries))
                if (long.TryParse(id, out var l)) propias[l] = p;

        var res = new List<MeliFacturaEstadoDto>();
        foreach (var x in filas)
        {
            propias.TryGetValue(x.MeliOrderId, out var p);
            if (p is { Estado: "AUTORIZADA" })
            {
                var aviso = x.Status == "cancelled" ? "Venta cancelada: hay que hacer la nota de crédito"
                    : MeliLaFacturo(x.F) ? "Ojo: MercadoLibre también la facturó" : null;
                res.Add(new(x.MeliOrderId, "PROPIA", Numero(p.CbteTipo, p.PtoVta, p.CbteNro), p.Id, aviso,
                    p.MeliSubidaAt is null && x.Status != "cancelled", p.MeliSubidaError,
                    p.MensajeEnviadoAt, p.MensajeError, p.MensajeEnviadoAt is null && x.Status != "cancelled"));
                continue;
            }
            if (x.Status != "paid") continue;
            if (p is not null) { res.Add(new(x.MeliOrderId, "REVISAR", null, p.Id, "Quedó a medias: tocá para verificarla en ARCA")); continue; }
            if (MeliLaFacturo(x.F))
                res.Add(new(x.MeliOrderId, "MELI", x.F!.NumeroComprobante is null ? null
                    : $"{x.F.Letra} {x.F.PuntoVenta:0000}-{x.F.NumeroComprobante:00000000}", null, null));
            else
                res.Add(new(x.MeliOrderId, ConfirmadaSinFactura(x.F, x.DateCreated) ? "SIN" : "PROCESO", null, null, null));
        }
        return res;
    }

    // ── Datos para facturar ─────────────────────────────────────────────────
    private sealed record Contexto(long SaleKey, List<MeliOrder> Ordenes, ArcaWebserviceAccount Arca, List<MeliFacturaRenglon> Items);

    /// <summary>Órdenes pagas de la venta (el pack entero va en una sola factura, como hace MeLi) que nadie facturó.</summary>
    private async Task<(Contexto? Ctx, string? Error)> ArmarAsync(long orderId)
    {
        var o = await _db.MeliOrders.AsNoTracking().FirstOrDefaultAsync(x => x.MeliOrderId == orderId);
        if (o is null) return (null, "No encontré esa venta");
        var ordenes = o.PackId is long pk
            ? await _db.MeliOrders.AsNoTracking().Where(x => x.PackId == pk && x.MeliAccountId == o.MeliAccountId && x.Status == "paid").OrderBy(x => x.Id).ToListAsync()
            : new List<MeliOrder> { o };
        ordenes = ordenes.Where(x => x.Status == "paid").ToList();
        if (ordenes.Count == 0) return (null, "La venta no está paga o se canceló");

        // Se le pregunta a MeLi en el momento. En desarrollo la cuenta está desconectada: se usa lo guardado.
        var libres = new List<MeliOrder>();
        foreach (var x in ordenes)
        {
            MeliFactura? f;
            if (_env.IsDevelopment()) f = await _db.MeliFacturas.AsNoTracking().FirstOrDefaultAsync(y => y.MeliOrderId == x.MeliOrderId);
            else
            {
                try { f = await _contadora.ConsultarFacturaMeliAsync(x.MeliOrderId, x.MeliAccountId); }
                catch (Exception ex)
                {
                    _log.LogWarning(ex, "[FacturaMeli] no se pudo consultar la orden {O}", x.MeliOrderId);
                    return (null, "No pude preguntarle a MercadoLibre si ya la facturó. Probá de nuevo en un rato.");
                }
            }
            if (f?.Status == "pending_authorization") return (null, "MercadoLibre la está facturando en este momento");
            if (MeliLaFacturo(f)) continue;
            if (!ConfirmadaSinFactura(f, x.DateCreated)) return (null, "Es muy reciente: MercadoLibre todavía puede facturarla sola (esperamos 48 horas)");
            libres.Add(x);
        }
        if (libres.Count == 0) return (null, "MercadoLibre ya la facturó");

        // Misma empresa con la que MeLi factura esa cuenta.
        var cuit = await _db.MeliFacturas.AsNoTracking()
            .Where(f => f.MeliAccountId == o.MeliAccountId && f.Status == "authorized" && f.EmisorCuit != null)
            .OrderByDescending(f => f.FechaEmision).Select(f => f.EmisorCuit).FirstOrDefaultAsync();
        if (cuit is null) return (null, "No sé con qué empresa factura esta cuenta: no hay ninguna factura de MercadoLibre para comparar");
        var arca = await _db.ArcaWebserviceAccounts.AsNoTracking()
            .FirstOrDefaultAsync(a => a.Cuit == cuit && a.IsActive && a.Environment == "production");
        if (arca is null) return (null, $"No hay un certificado de ARCA activo para el CUIT {cuit}");

        var items = libres.Select(x => new MeliFacturaRenglon(x.ItemTitle, x.Quantity, x.UnitPrice)).ToList();
        return (new Contexto(o.PackId ?? o.MeliOrderId, libres, arca, items), null);
    }

    public async Task<(MeliFacturaBorradorDto? Dto, string? Error)> BorradorAsync(long orderId)
    {
        var (ctx, error) = await ArmarAsync(orderId);
        if (ctx is null) return (null, error);
        var emisor = await _emisores.GetEntityByCuitAsync(ctx.Arca.Cuit);
        var dto = new MeliFacturaBorradorDto
        {
            SaleKey = ctx.SaleKey,
            Empresa = emisor?.RazonSocial ?? ctx.Arca.Alias ?? ctx.Arca.Cuit,
            EmpresaCuit = ctx.Arca.Cuit,
            Comprador = ctx.Ordenes[0].BuyerNickname,
            Items = ctx.Items,
            Total = ctx.Items.Sum(i => i.Cantidad * i.PrecioConIva),
            ModoPrueba = _env.IsDevelopment()
        };
        try { await CompletarDesdeMeliAsync(dto, ctx.Ordenes); }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "[FacturaMeli] sin datos fiscales de la orden {O}", orderId);
            dto.Aviso = "No pude traer los datos fiscales del comprador. Poné el CUIT y los busco en ARCA.";
        }
        if (dto.DocTipo == 80) await CompletarDesdeArcaAsync(dto);
        return (dto, null);
    }

    /// <summary>Con CUIT manda lo que figura en ARCA: MeLi corta los nombres largos a 30 letras.
    /// La condición solo se pisa si ARCA dice inscripto, monotributo o exento: "CF" ahí quiere decir
    /// "sin IVA registrado", y en ese caso vale la que mandó MeLi (no categorizado, no alcanzado, etc.).</summary>
    private async Task CompletarDesdeArcaAsync(MeliFacturaBorradorDto dto)
    {
        try
        {
            var r = await _padron.ConsultarAsync(dto.DocNro);
            if (!r.Found) return;
            if (!string.IsNullOrWhiteSpace(r.RazonSocial)) { dto.Nombre = r.RazonSocial; dto.Aviso = null; }
            var dom = string.Join(", ", new[] { r.Direccion, r.Localidad, r.Provincia }.Where(x => !string.IsNullOrWhiteSpace(x)));
            if (dom != "") dto.Domicilio = dom;
            dto.CondicionIvaId = r.CondicionIva switch { "RI" => 1, "MO" => 6, "EX" => 4, _ => dto.CondicionIvaId };
            dto.DeArca = true;
        }
        catch (Exception ex) { _log.LogWarning(ex, "[FacturaMeli] ARCA no contestó el padrón"); }
    }

    private async Task CompletarDesdeMeliAsync(MeliFacturaBorradorDto dto, List<MeliOrder> ordenes)
    {
        var acc = (await _cuentas.GetAllAccountEntitiesAsync()).First(a => a.Id == ordenes[0].MeliAccountId);
        // En desarrollo NO se renueva la clave de MeLi (podría desconectar la de producción).
        var token = _env.IsDevelopment()
            ? (acc.TokenExpiresAt > DateTime.UtcNow ? acc.AccessToken : null)
            : await _cuentas.GetValidTokenAsync(acc);
        if (token is null) throw new Exception("cuenta desconectada");
        var http = _http.CreateClient();
        http.Timeout = TimeSpan.FromSeconds(20);
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using (var doc = JsonDocument.Parse(await http.GetStringAsync($"https://api.mercadolibre.com/orders/{ordenes[0].MeliOrderId}/billing_info")))
        {
            var d = new Dictionary<string, string>();
            if (doc.RootElement.TryGetProperty("billing_info", out var bi) && bi.TryGetProperty("additional_info", out var ai) && ai.ValueKind == JsonValueKind.Array)
                foreach (var e in ai.EnumerateArray())
                    if (e.TryGetProperty("type", out var t) && e.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String)
                        d[t.GetString() ?? ""] = (v.GetString() ?? "").Trim();
            string G(string k) => d.TryGetValue(k, out var v) ? v : "";
            dto.CondicionIvaId = CondicionDeMeli(G("TAXPAYER_TYPE_ID"));
            dto.Nombre = G("BUSINESS_NAME") is { Length: > 0 } rs ? rs : $"{G("FIRST_NAME")} {G("LAST_NAME")}".Trim();
            var nro = new string(G("DOC_NUMBER").Where(char.IsDigit).ToArray());
            dto.DocTipo = nro.Length == 11 ? 80 : nro.Length is 7 or 8 ? 96 : 99;
            dto.DocNro = dto.DocTipo == 99 ? "" : nro;
            dto.Domicilio = string.Join(", ", new[] { $"{G("STREET_NAME")} {G("STREET_NUMBER")}".Trim(), G("CITY_NAME"), G("STATE_NAME") }.Where(x => x != "").Distinct());
            if (dto.Nombre.Length >= 30)
                dto.Aviso = "MercadoLibre corta los nombres largos: revisá que esté completo.";
        }

        // ME1: el envío lo cobramos nosotros. En ME2/Flex lo factura MeLi.
        if (ordenes.Any(x => x.ShippingMode == "me1"))
            foreach (var x in ordenes)
            {
                using var doc = JsonDocument.Parse(await http.GetStringAsync($"https://api.mercadolibre.com/orders/{x.MeliOrderId}"));
                if (doc.RootElement.TryGetProperty("payments", out var ps) && ps.ValueKind == JsonValueKind.Array)
                    foreach (var p in ps.EnumerateArray())
                        if (p.TryGetProperty("status", out var st) && st.GetString() == "approved"
                            && p.TryGetProperty("shipping_cost", out var sc) && sc.ValueKind == JsonValueKind.Number)
                            dto.EnvioCobrado += sc.GetDecimal();
            }
    }

    // ── Emisión ─────────────────────────────────────────────────────────────
    public async Task<MeliFacturaResultadoDto> EmitirAsync(long orderId, MeliFacturaEmitirRequest r, string? usuario)
    {
        // Validaciones de los datos
        var doc = new string((r.DocNro ?? "").Where(char.IsDigit).ToArray());
        if (string.IsNullOrWhiteSpace(r.Nombre)) return new(false, "Falta el nombre del comprador");
        if (r.CondicionIvaId is not (1 or 4 or 5 or 6 or 7 or 15)) return new(false, "Elegí la condición de IVA");
        if (r.DocTipo == 80 && !CuitValido(doc)) return new(false, "El CUIT no es válido: revisá los números");
        if (r.DocTipo == 96 && doc.Length is not (7 or 8)) return new(false, "El DNI tiene que tener 7 u 8 números");
        if (r.DocTipo is not (80 or 96 or 99)) return new(false, "Elegí el tipo de documento");
        if (r.DocTipo == 99) doc = "0";
        if (r.CondicionIvaId != 5 && r.DocTipo != 80) return new(false, "Para esa condición de IVA hace falta el CUIT");

        var (ctx, error) = await ArmarAsync(orderId);
        if (ctx is null) return new(false, error!);
        var total = ctx.Items.Sum(i => i.Cantidad * i.PrecioConIva);
        if (Math.Abs(total - r.TotalVisto) > 0.01m) return new(false, "La venta cambió mientras la mirabas. Cerrá y abrila de nuevo.");

        // ¿Hay un intento anterior a medias? Se verifica en ARCA antes de hacer nada.
        var previa = await _db.MeliFacturasPropias.FirstOrDefaultAsync(f => f.SaleKey == ctx.SaleKey);
        if (previa is not null)
        {
            var v = await ResolverPendienteAsync(previa);
            if (v is not null) return v;
        }

        if (_env.IsDevelopment())
            return new(true, "Modo prueba: los datos están bien. Acá no se emite nada, en producción saldría la factura.");

        var tipo = CbteTipoDe(r.CondicionIvaId);
        var hoy = DateTime.UtcNow.AddHours(-3).Date;
        var fila = new MeliFacturaPropia
        {
            SaleKey = ctx.SaleKey,
            MeliAccountId = ctx.Ordenes[0].MeliAccountId,
            OrderIds = string.Join(",", ctx.Ordenes.Select(x => x.MeliOrderId)),
            ArcaWebserviceAccountId = ctx.Arca.Id,
            CbteTipo = tipo, PtoVta = ctx.Arca.PtoVta, Fecha = hoy,
            DocTipo = r.DocTipo, DocNro = doc,
            ReceptorNombre = Cortar(r.Nombre.Trim(), 200), ReceptorDomicilio = Cortar(r.Domicilio?.Trim(), 300),
            CondicionIvaId = r.CondicionIvaId, ImpTotal = total,
            ItemsJson = JsonSerializer.Serialize(ctx.Items), CreadoPor = Cortar(usuario, 100)
        };
        _db.MeliFacturasPropias.Add(fila);
        // El índice único por venta hace de candado: si dos personas aprietan a la vez, la segunda no pasa.
        try { await _db.SaveChangesAsync(); }
        catch (DbUpdateException) { return new(false, "Alguien más la está facturando en este momento"); }

        ComprobanteEmitidoDto res;
        try
        {
            res = await _arca.EmitirComprobanteAsync(ctx.Arca.Id, new EmitirComprobanteRequest
            {
                PtoVta = ctx.Arca.PtoVta, CbteTipo = tipo, Concepto = 1,
                DocTipo = r.DocTipo, DocNro = doc, ReceptorNombre = fila.ReceptorNombre, ReceptorDomicilio = fila.ReceptorDomicilio,
                CondicionIVAReceptorId = r.CondicionIvaId, Fecha = hoy,
                // MeLi publica con IVA incluido; el emisor espera el neto. Sin redondear, así el total da justo.
                Items = ctx.Items.Select(i => new EmitirComprobanteItemDto
                    { Descripcion = i.Descripcion, Cantidad = i.Cantidad, PrecioUnitario = i.PrecioConIva / 1.21m, AlicIvaId = 5 }).ToList()
            });
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "[FacturaMeli] error emitiendo la venta {K}", ctx.SaleKey);
            res = new ComprobanteEmitidoDto { Success = false, Error = "WSFEv1: " + ex.Message };
        }

        if (res.Success)
        {
            fila.Estado = "AUTORIZADA";
            fila.CbteNro = res.CbteNro; fila.Cae = res.Cae; fila.CaeVto = res.CaeVto;
            fila.ImpNeto = res.ImpNeto; fila.ImpIva = res.ImpIVA; fila.ImpTotal = res.ImpTotal;
            await _db.SaveChangesAsync();
            await PasarAlLibroAsync();
            return new(true, $"Factura {Numero(tipo, fila.PtoVta, fila.CbteNro)} emitida. {(await SubirAMeliAsync(fila.Id)).Mensaje}", fila.Id);
        }
        if ((res.Error ?? "").StartsWith("WSFEv1:") || (res.Error ?? "").StartsWith("ARCA no devolvió"))
        {
            // Se cortó DESPUÉS de mandarla: puede haber salido igual. No se reintenta a ciegas.
            fila.Estado = "DUDOSA";
            await _db.SaveChangesAsync();
            return new(false, "Se cortó la conexión con ARCA y no sé si la factura salió. Tocá Emitir de nuevo en unos minutos: primero reviso en ARCA y no la repito.");
        }
        _db.MeliFacturasPropias.Remove(fila);
        await _db.SaveChangesAsync();
        return new(false, res.Error ?? "ARCA rechazó la factura");
    }

    /// <summary>Resuelve un intento anterior. Devuelve null si seguro NO salió (la fila se borra y se puede emitir).</summary>
    private async Task<MeliFacturaResultadoDto?> ResolverPendienteAsync(MeliFacturaPropia f)
    {
        if (f.Estado == "AUTORIZADA") return new(false, $"Ya está facturada: {Numero(f.CbteTipo, f.PtoVta, f.CbteNro)}", f.Id);
        if (f.CreatedAt > DateTime.UtcNow.AddMinutes(-3)) return new(false, "Se está emitiendo. Esperá unos minutos y probá de nuevo.");
        if (_env.IsDevelopment()) return new(false, "Quedó un intento a medias (en desarrollo no se consulta ARCA)");

        const int N = 40;
        var r = await _ws.GetUltimosComprobantesAsync(f.ArcaWebserviceAccountId, f.PtoVta, f.CbteTipo, null, N);
        var l = r.Comprobantes;
        // La consulta saltea en silencio los que fallan: si falta alguno, no se puede asegurar nada.
        var completa = r.Success && l.Count > 0 && (l.Count == N || l.Count == l.Max(x => x.CbteNro));
        if (!completa) return new(false, "Todavía no pude verificar en ARCA si salió. Probá de nuevo en un rato.");

        var usados = await _db.CafeVentas.AsNoTracking()
            .Where(v => v.ArcaCbteNro != null && v.ArcaPtoVta == f.PtoVta && v.ArcaCbteTipoNum == f.CbteTipo
                && (v.ArcaWebserviceAccountId == f.ArcaWebserviceAccountId || v.ArcaWebserviceAccountId == null))
            .Select(v => v.ArcaCbteNro!.Value).ToListAsync();
        usados.AddRange(await _db.MeliFacturasPropias.AsNoTracking()
            .Where(x => x.CbteNro != null && x.PtoVta == f.PtoVta && x.CbteTipo == f.CbteTipo && x.ArcaWebserviceAccountId == f.ArcaWebserviceAccountId)
            .Select(x => x.CbteNro!.Value).ToListAsync());

        var fecha = f.Fecha.ToString("dd/MM/yyyy");
        var hallada = l.FirstOrDefault(x => !usados.Contains(x.CbteNro) && x.Fecha == fecha && x.DocNro.TrimStart('0') == f.DocNro.TrimStart('0')
            && Math.Abs((x.ImpTotal ?? 0) - f.ImpTotal) <= 0.05m && x.Cae != "");
        if (hallada is null)
        {
            if (l.Count == N && !l.Any(x => DateTime.TryParseExact(x.Fecha, "dd/MM/yyyy", null, System.Globalization.DateTimeStyles.None, out var d) && d < f.Fecha))
                return new(false, "Hubo muchas facturas desde ese intento y no puedo asegurar si salió. Avisame y la reviso a mano.");
            _db.MeliFacturasPropias.Remove(f);
            await _db.SaveChangesAsync();
            return null;
        }
        f.Estado = "AUTORIZADA";
        f.CbteNro = hallada.CbteNro; f.Cae = hallada.Cae;
        f.CaeVto = DateTime.TryParseExact(hallada.CaeVto, "dd/MM/yyyy", null, System.Globalization.DateTimeStyles.None, out var cv) ? cv.ToString("yyyyMMdd") : null;
        f.ImpNeto = hallada.ImpNeto ?? 0; f.ImpIva = hallada.ImpIVA ?? 0; f.ImpTotal = hallada.ImpTotal ?? f.ImpTotal;
        await _db.SaveChangesAsync();
        await PasarAlLibroAsync();
        return new(true, $"La factura había salido: {Numero(f.CbteTipo, f.PtoVta, f.CbteNro)}. {(await SubirAMeliAsync(f.Id)).Mensaje}", f.Id);
    }

    private async Task PasarAlLibroAsync()
    {
        // Si falla no importa: el robot de la contadora lo repite cada 4 horas.
        try { await _contadora.SincronizarSistemaAsync(); }
        catch (Exception ex) { _log.LogWarning(ex, "[FacturaMeli] no se pudo pasar al Libro IVA en el momento"); }
    }

    // ── Adjuntar a la venta en MercadoLibre ─────────────────────────────────
    /// <summary>Adjunta el PDF a la venta (MeLi admite uno por paquete, hasta 1 MB). Si falla, la factura sigue
    /// siendo válida: queda anotado el motivo y se reintenta con el botón. Nunca tira excepción.</summary>
    public async Task<MeliFacturaResultadoDto> SubirAMeliAsync(int id)
    {
        var f = await _db.MeliFacturasPropias.FirstOrDefaultAsync(x => x.Id == id && x.Estado == "AUTORIZADA");
        if (f is null) return new(false, "No encontré esa factura");
        if (f.MeliSubidaAt is not null) return new(true, "Ya estaba subida a MercadoLibre", id);
        if (_env.IsDevelopment()) return new(false, "Modo prueba: acá no se sube nada a MercadoLibre", id);
        string? error;
        try { error = await AdjuntarAsync(f); }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "[FacturaMeli] no se pudo adjuntar la factura {Id}", id);
            error = "MercadoLibre no contestó";
        }
        f.MeliSubidaAt = error is null ? DateTime.UtcNow : null;
        f.MeliSubidaError = error is null ? null : Cortar(error, 300);
        try { await _db.SaveChangesAsync(); }
        catch (Exception ex) { _log.LogWarning(ex, "[FacturaMeli] no se pudo anotar la subida de {Id}", id); }
        return error is null ? new(true, "Quedó subida a la venta en MercadoLibre", id)
            : new(false, $"Falta subirla a MercadoLibre: {error}", id);
    }

    /// <summary>Null si quedó adjunta; si no, el motivo.</summary>
    private async Task<string?> AdjuntarAsync(MeliFacturaPropia f)
    {
        var pdf = await PdfAsync(f.Id);
        if (pdf is null) return "no pude armar el PDF";
        if (pdf.Value.Bytes.Length > 1_000_000) return "el PDF pesa más de 1 MB";
        var acc = (await _cuentas.GetAllAccountEntitiesAsync()).FirstOrDefault(a => a.Id == f.MeliAccountId);
        var token = acc is null ? null : await _cuentas.GetValidTokenAsync(acc);
        if (token is null) return "la cuenta está desconectada";
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var http = _http.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Primero se mira si ya tiene una: un intento cortado pudo haber llegado igual.
        var pack = f.SaleKey;
        var (code, body) = await LeerAsync(http, $"https://api.mercadolibre.com/packs/{pack}/fiscal_documents", cts.Token);
        if (code == 400 && body.Contains("order_belong_pack"))
        {
            // La orden pertenece a un paquete que no teníamos anotado.
            using var o = JsonDocument.Parse(await http.GetStringAsync($"https://api.mercadolibre.com/orders/{f.OrderIds.Split(',')[0]}", cts.Token));
            if (!o.RootElement.TryGetProperty("pack_id", out var pk) || pk.ValueKind != JsonValueKind.Number) return "no encontré el número de venta";
            pack = pk.GetInt64();
            (code, body) = await LeerAsync(http, $"https://api.mercadolibre.com/packs/{pack}/fiscal_documents", cts.Token);
        }
        if (code == 200)
        {
            using var d = JsonDocument.Parse(body);
            if (d.RootElement.TryGetProperty("fiscal_documents", out var l) && l.ValueKind == JsonValueKind.Array && l.GetArrayLength() > 0) return null;
        }

        using var form = new MultipartFormDataContent();
        var archivo = new ByteArrayContent(pdf.Value.Bytes);
        archivo.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        archivo.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data")
            { Name = "\"fiscal_document\"", FileName = $"\"{pdf.Value.Nombre.Replace(' ', '-')}\"" };
        form.Add(archivo);
        // .NET pone el separador entre comillas y algunos servidores no lo entienden.
        var sep = form.Headers.ContentType!.Parameters.First(x => x.Name == "boundary");
        sep.Value = sep.Value!.Trim('"');
        using var resp = await http.PostAsync($"https://api.mercadolibre.com/packs/{pack}/fiscal_documents", form, cts.Token);
        if (resp.IsSuccessStatusCode) return null;
        var detalle = await resp.Content.ReadAsStringAsync(cts.Token);
        _log.LogWarning("[FacturaMeli] MeLi rechazó el adjunto de la venta {P}: {S} {B}", pack, (int)resp.StatusCode, detalle);
        return $"la rechazó (código {(int)resp.StatusCode})";
    }

    private static async Task<(int Code, string Body)> LeerAsync(HttpClient http, string url, CancellationToken ct)
    {
        using var r = await http.GetAsync(url, ct);
        return ((int)r.StatusCode, await r.Content.ReadAsStringAsync(ct));
    }

    // ── Mandársela al comprador por los mensajes de la venta ────────────────
    /// <summary>De a una por vez: dos toques seguidos no le mandan dos mensajes al comprador.</summary>
    private static readonly SemaphoreSlim _mensajes = new(1, 1);

    /// <summary>Manda el PDF al comprador por la mensajería de la venta. Nunca tira excepción.</summary>
    public async Task<MeliFacturaResultadoDto> MandarAlCompradorAsync(int id)
    {
        if (!await _mensajes.WaitAsync(TimeSpan.FromSeconds(45))) return new(false, "Se está mandando otra factura. Probá en un minuto", id);
        try
        {
            var f = await _db.MeliFacturasPropias.FirstOrDefaultAsync(x => x.Id == id && x.Estado == "AUTORIZADA");
            if (f is null) return new(false, "No encontré esa factura");
            if (f.MensajeEnviadoAt is not null) return new(true, "Ya se la habías mandado al comprador", id);
            if (_env.IsDevelopment()) return new(false, "Modo prueba: acá no se le manda nada al comprador", id);
            string? error;
            try { error = await MandarAsync(f); }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "[FacturaMeli] no se pudo mandar por mensaje la factura {Id}", id);
                error = "MercadoLibre no contestó";
            }
            f.MensajeEnviadoAt = error is null ? DateTime.UtcNow : null;
            f.MensajeError = error is null ? null : Cortar(error, 300);
            try { await _db.SaveChangesAsync(); }
            catch (Exception ex) { _log.LogWarning(ex, "[FacturaMeli] no se pudo anotar el mensaje de {Id}", id); }
            return error is null ? new(true, "Listo: el comprador ya la tiene en los mensajes de la venta", id)
                : new(false, $"No se mandó: {error}", id);
        }
        finally { _mensajes.Release(); }
    }

    private async Task<string?> MandarAsync(MeliFacturaPropia f)
    {
        var ordenes = f.OrderIds.Split(',').Select(long.Parse).ToList();
        if (await _db.MeliOrders.AsNoTracking().AnyAsync(o => ordenes.Contains(o.MeliOrderId) && o.Status == "cancelled"))
            return "la venta está cancelada";
        var pdf = await PdfAsync(f.Id);
        if (pdf is null) return "no pude armar el PDF";
        var acc = (await _cuentas.GetAllAccountEntitiesAsync()).FirstOrDefault(a => a.Id == f.MeliAccountId);
        var token = acc is null ? null : await _cuentas.GetValidTokenAsync(acc);
        if (token is null) return "la cuenta está desconectada";
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var http = _http.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await MeliMensajeAdjunto.EnviarAsync(http, acc!.MeliUserId, ordenes[0],
            "¡Hola! Te adjunto la factura de tu compra. ¡Gracias!", pdf.Value.Bytes, pdf.Value.Nombre.Replace(' ', '-'), cts.Token);
    }

    // ── PDF ─────────────────────────────────────────────────────────────────
    public async Task<(byte[] Bytes, string Nombre)?> PdfAsync(int id)
    {
        var f = await _db.MeliFacturasPropias.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.Estado == "AUTORIZADA");
        if (f is null) return null;
        var acc = await _db.ArcaWebserviceAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == f.ArcaWebserviceAccountId);
        if (acc is null) return null;
        var e = await _emisores.GetEntityByCuitAsync(acc.Cuit);
        var emisor = new PdfEmisor
        {
            Cuit = acc.Cuit, RazonSocial = e?.RazonSocial ?? acc.Alias ?? $"CUIT {acc.Cuit}",
            CondicionIva = e?.CondicionIva ?? "Responsable Inscripto", Domicilio = e?.Domicilio,
            IIBBTipo = e?.IIBBTipo, IIBBNumero = e?.IIBBNumero, InicioActividades = e?.InicioActividades,
            LogoBytes = _emisores.TryGetLogoBytes(e?.LogoPath), Telefono = e?.Telefono, Telefono2 = e?.Telefono2,
            Email = e?.Email, Web = e?.Web, Web2 = e?.Web2
        };
        var comp = new PdfComprobante
        {
            CbteTipoNro = f.CbteTipo, CbteTipoNombre = ArcaWsService.NombreCbte(f.CbteTipo), PtoVta = f.PtoVta, CbteNro = f.CbteNro ?? 0,
            Fecha = f.Fecha.ToString("yyyyMMdd"), Concepto = 1, ImpNeto = f.ImpNeto, ImpTotal = f.ImpTotal,
            Cae = f.Cae, CaeVto = f.CaeVto, NumeroInterno = "MercadoLibre " + f.SaleKey, OcultarBloqueEntrega = true,
            Items = (JsonSerializer.Deserialize<List<MeliFacturaRenglon>>(f.ItemsJson) ?? new())
                .Select(i => new PdfItem { Descripcion = i.Descripcion, Cantidad = i.Cantidad, PrecioUnitario = i.PrecioConIva / 1.21m, AlicPct = 21m }).ToList()
        };
        if (f.CbteTipo == 1) comp.IvasDesglosados.Add(new PdfIvaDesglose { Pct = 21m, Importe = f.ImpIva });
        var rec = new PdfReceptor { DocTipo = f.DocTipo, DocNro = f.DocNro, Nombre = f.ReceptorNombre, Domicilio = f.ReceptorDomicilio, CondicionIvaId = f.CondicionIvaId };
        return (_pdf.GenerarPdfBytes(emisor, comp, rec, false), $"Factura {Numero(f.CbteTipo, f.PtoVta, f.CbteNro)}.pdf");
    }

    private static string Cortar(string? s, int n) => s is null ? "" : s.Length <= n ? s : s[..n];

    private static bool CuitValido(string c)
    {
        if (c.Length != 11) return false;
        int[] m = { 5, 4, 3, 2, 7, 6, 5, 4, 3, 2 };
        var v = 11 - m.Select((x, i) => x * (c[i] - '0')).Sum() % 11;
        return (v == 11 ? 0 : v == 10 ? 9 : v) == c[10] - '0';
    }
}
