using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Api.Data;
using Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Api.Services;

/// <summary>
/// 2026-12-02: "Vuelven al depósito" (Stock). Junta las ventas de MeLi que vuelven (devueltas por el comprador
/// después de despacharse, o que el correo no pudo entregar), trae de MeLi todo lo de la devolución
/// (reclamo, motivo, envío de vuelta, mensajes) y deja que el depósito confirme qué llegó.
///
/// ⚠ El stock se suma SOLO con "Llegó bien" (lo toca una persona): el paquete puede llegar roto o no volver
/// (MeLi a veces devuelve la plata y el comprador se queda el producto). Ver también
/// MeliStockSyncService.ReponerCanceladasAsync, que devuelve sola la cancelada ANTES de despachar.
///
/// Solo LEE de MeLi (los mensajes se piden con mark_as_read=false para no marcarlos leídos).
/// </summary>
public class MeliDevolucionesService
{
    private readonly AppDbContext _db;
    private readonly MeliAccountService _accounts;
    private readonly IHttpClientFactory _httpFactory;
    private readonly CafeStockLogger _stockLogger;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<MeliDevolucionesService> _log;

    /// <summary>Desde cuándo se juntan (lo de antes ya lo pudo haber contado el depósito).</summary>
    public static readonly DateTime Desde = new(2026, 11, 1);
    private static readonly string[] Despachadas = { "delivered", "shipped", "not_delivered" };
    private static readonly ConcurrentDictionary<string, string> _motivos = new();

    public MeliDevolucionesService(AppDbContext db, MeliAccountService accounts, IHttpClientFactory httpFactory,
        CafeStockLogger stockLogger, IServiceScopeFactory scopeFactory, ILogger<MeliDevolucionesService> log)
    {
        _db = db; _accounts = accounts; _httpFactory = httpFactory; _stockLogger = stockLogger;
        _scopeFactory = scopeFactory; _log = log;
    }

    // ───────────────────────── 1) Detectar las que vuelven ─────────────────────────

    /// <summary>Crea una fila por cada venta MeLi (no Full) cancelada después de despacharse o no entregada.</summary>
    public async Task<int> DetectarAsync(CancellationToken ct = default)
    {
        var candidatas = await _db.MeliOrders.AsNoTracking()
            .Where(o => o.DateCreated >= Desde
                        && (o.LogisticType == null || o.LogisticType != "fulfillment")
                        && ((o.Status == "cancelled" && o.ShippingStatus != null && Despachadas.Contains(o.ShippingStatus))
                            || o.ShippingStatus == "not_delivered"))
            .ToListAsync(ct);
        if (candidatas.Count == 0) return 0;

        var ids = candidatas.Select(o => o.MeliOrderId).Distinct().ToList();
        var ya = (await _db.MeliDevoluciones.AsNoTracking().Where(d => ids.Contains(d.MeliOrderId))
                .Select(d => new { d.MeliOrderId, d.ItemId }).ToListAsync(ct))
            .Select(x => (x.MeliOrderId, x.ItemId)).ToHashSet();

        var shipIds = candidatas.Where(o => o.ShippingId.HasValue).Select(o => o.ShippingId!.Value).Distinct().ToList();
        var entregas = await _db.MeliShipments.AsNoTracking()
            .Where(s => shipIds.Contains(s.MeliShipmentId) && s.DateDelivered != null)
            .Select(s => new { s.MeliShipmentId, s.DateDelivered })
            .ToListAsync(ct);
        var entregaPorEnvio = entregas.GroupBy(e => e.MeliShipmentId).ToDictionary(g => g.Key, g => g.First().DateDelivered);

        int nuevas = 0;
        foreach (var o in candidatas)
        {
            if (ya.Contains((o.MeliOrderId, o.ItemId))) continue;
            ya.Add((o.MeliOrderId, o.ItemId));
            DateTime? entregada = o.ShippingId.HasValue && entregaPorEnvio.TryGetValue(o.ShippingId.Value, out var de) ? de : null;
            _db.MeliDevoluciones.Add(new MeliDevolucion
            {
                MeliOrderId = o.MeliOrderId,
                MeliAccountId = o.MeliAccountId,
                ItemId = o.ItemId,
                ItemTitle = o.ItemTitle,
                Cantidad = o.Quantity,
                UnitPrice = o.UnitPrice,
                BuyerNickname = o.BuyerNickname,
                VentaFecha = o.DateCreated,
                PackId = o.PackId,
                ShippingId = o.ShippingId,
                Origen = o.ShippingStatus == "not_delivered" ? "NO_ENTREGADO" : "DEVOLUCION",
                // MeliShipments.DateDelivered está en hora AR → a UTC
                EntregadaCompradorAt = entregada?.AddHours(3),
            });
            nuevas++;
        }
        if (nuevas > 0) await _db.SaveChangesAsync(ct);
        return nuevas;
    }

    // ───────────────────────── 2) Traer de MeLi lo de cada devolución ─────────────────────────

    /// <summary>Actualiza con MeLi las que siguen por recibir (y las recién confirmadas, una vez más).
    /// Va despacio para no comerse el límite de MeLi (429).</summary>
    public async Task<int> SincronizarPendientesAsync(int max = 40, CancellationToken ct = default)
    {
        var hace = DateTime.UtcNow.AddMinutes(-25);
        var ids = await _db.MeliDevoluciones.AsNoTracking()
            .Where(d => d.Estado == "POR_RECIBIR" && (d.SyncAt == null || d.SyncAt < hace))
            .OrderBy(d => d.SyncAt).ThenByDescending(d => d.VentaFecha)
            .Select(d => d.Id).Take(max).ToListAsync(ct);
        int n = 0, limites = 0;
        foreach (var id in ids)
        {
            if (ct.IsCancellationRequested) break;
            var r = await SincronizarAsync(id, ct);
            // 2026-12-02: MeLi frena (429) sobre todo al arrancar, cuando varios robots consultan a la vez.
            // Esperar y reintentar la misma; si frena 3 veces en la vuelta, seguir en la próxima.
            while (r == SyncResultado.Limite && limites < 3)
            {
                limites++;
                await Task.Delay(TimeSpan.FromSeconds(20), ct);
                r = await SincronizarAsync(id, ct);
            }
            if (r == SyncResultado.Limite) break;
            if (r == SyncResultado.Ok) n++;
            await Task.Delay(1500, ct);
        }
        return n;
    }

    public enum SyncResultado { Ok, Error, Limite }

    public async Task<SyncResultado> SincronizarAsync(int id, CancellationToken ct = default)
    {
        var d = await _db.MeliDevoluciones.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return SyncResultado.Error;
        var acc = await _db.MeliAccounts.FirstOrDefaultAsync(a => a.Id == d.MeliAccountId, ct);
        if (acc is null) { d.SyncError = "Cuenta de MeLi no encontrada"; await _db.SaveChangesAsync(ct); return SyncResultado.Error; }
        var token = await _accounts.GetValidTokenAsync(acc);
        if (token is null) { d.SyncError = "Token de MeLi vencido"; await _db.SaveChangesAsync(ct); return SyncResultado.Error; }

        var http = _httpFactory.CreateClient();
        http.Timeout = TimeSpan.FromSeconds(25);
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

        try
        {
            // Reclamo de la venta (el más nuevo; preferimos el que tiene devolución)
            var busq = await GetJsonAsync(http, $"https://api.mercadolibre.com/post-purchase/v1/claims/search?resource_id={d.MeliOrderId}&resource=order", ct);
            JsonElement? claim = null;
            if (busq is JsonElement b && b.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            {
                foreach (var c in data.EnumerateArray())
                {
                    if (claim is null || Fecha(c, "date_created") > Fecha(claim.Value, "date_created")) claim = c;
                }
            }

            var mensajes = new List<MensajeGuardado>();

            if (claim is JsonElement cs)
            {
                d.ClaimId = cs.GetProperty("id").GetInt64();
                var full = await GetJsonAsync(http, $"https://api.mercadolibre.com/post-purchase/v1/claims/{d.ClaimId}", ct) ?? cs;
                d.ClaimTipo = Str(full, "type");
                d.ClaimEstado = Str(full, "status");
                d.ReasonId = Str(full, "reason_id");
                d.ReclamoAt = Fecha(full, "date_created");
                if (full.TryGetProperty("claimed_quantity", out var cq) && cq.ValueKind == JsonValueKind.Number) d.CantidadReclamada = cq.GetInt32();
                if (full.TryGetProperty("resolution", out var res) && res.ValueKind == JsonValueKind.Object)
                {
                    d.Resolucion = Str(res, "reason");
                    d.ResueltoPor = Str(res, "closed_by");
                    d.ResueltoAt = Fecha(res, "date_created");
                    if (res.TryGetProperty("applied_coverage", out var cov) && (cov.ValueKind == JsonValueKind.True || cov.ValueKind == JsonValueKind.False))
                        d.Cobertura = cov.GetBoolean();
                }
                d.ConDevolucion = full.TryGetProperty("related_entities", out var rel) && rel.ValueKind == JsonValueKind.Array
                                  && rel.EnumerateArray().Any(x => x.GetString() == "return");

                if (!string.IsNullOrEmpty(d.ReasonId)) d.ReasonTexto = await MotivoAsync(http, d.ReasonId, ct);

                if (d.ConDevolucion == true)
                {
                    var ret = await GetJsonAsync(http, $"https://api.mercadolibre.com/post-purchase/v2/claims/{d.ClaimId}/returns", ct);
                    if (ret is JsonElement r && r.TryGetProperty("id", out var rid))
                    {
                        d.ReturnId = rid.GetInt64();
                        d.ReturnEstado = Str(r, "status");
                        d.PlataEstado = Str(r, "status_money");
                        d.VueltaCreadaAt = Fecha(r, "date_created");
                        if (r.TryGetProperty("shipments", out var shs) && shs.ValueKind == JsonValueKind.Array)
                        {
                            var sh = shs.EnumerateArray().FirstOrDefault();
                            if (sh.ValueKind == JsonValueKind.Object)
                            {
                                if (sh.TryGetProperty("shipment_id", out var sid) && sid.ValueKind == JsonValueKind.Number) d.VueltaShipmentId = sid.GetInt64();
                                d.VueltaTracking = Str(sh, "tracking_number");
                                if (sh.TryGetProperty("destination", out var dest) && dest.TryGetProperty("shipping_address", out var sa))
                                    d.VueltaDestino = Str(sa, "address_line");
                            }
                        }
                    }
                }

                // Mensajes del reclamo (MeLi, comprador, nosotros)
                var cm = await GetJsonAsync(http, $"https://api.mercadolibre.com/post-purchase/v1/claims/{d.ClaimId}/messages", ct);
                if (cm is JsonElement arr && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var m in arr.EnumerateArray())
                    {
                        mensajes.Add(new MensajeGuardado(
                            Fecha(m, "date_created") ?? DateTime.MinValue,
                            Rol(Str(m, "sender_role")),
                            "reclamo",
                            LimpiarMarkdown(Str(m, "message") ?? ""),
                            Adjuntos(m, "attachments")));
                    }
                }
            }

            // Envío de vuelta: fechas de salida y llegada
            var envioVuelta = d.VueltaShipmentId ?? (d.Origen == "NO_ENTREGADO" ? d.ShippingId : null);
            if (envioVuelta is long ev)
            {
                var hist = await GetJsonAsync(http, $"https://api.mercadolibre.com/shipments/{ev}/history", ct);
                if (hist is JsonElement h && h.TryGetProperty("date_history", out var dh))
                {
                    if (d.VueltaShipmentId.HasValue)
                    {
                        d.VueltaSalioAt = Fecha(dh, "date_shipped");
                        d.VueltaLlegoAt = Fecha(dh, "date_delivered");
                        d.VueltaCreadaAt ??= Fecha(dh, "date_created");
                    }
                    else
                    {
                        // el correo no la entregó: vuelve el mismo envío
                        d.VueltaSalioAt = Fecha(dh, "date_not_delivered");
                        d.VueltaLlegoAt = Fecha(dh, "date_returned");
                    }
                }
            }

            // Mensajes de la venta con el comprador (sin marcarlos leídos)
            var packOrOrder = d.PackId ?? d.MeliOrderId;
            var pm = await GetJsonAsync(http, $"https://api.mercadolibre.com/messages/packs/{packOrOrder}/sellers/{acc.MeliUserId}?tag=post_sale&mark_as_read=false", ct);
            if (pm is JsonElement p && p.TryGetProperty("messages", out var msgs) && msgs.ValueKind == JsonValueKind.Array)
            {
                foreach (var m in msgs.EnumerateArray())
                {
                    DateTime cuando = DateTime.MinValue;
                    if (m.TryGetProperty("message_date", out var md)) cuando = Fecha(md, "created") ?? DateTime.MinValue;
                    long? from = null;
                    if (m.TryGetProperty("from", out var fr) && fr.TryGetProperty("user_id", out var fu) && fu.ValueKind == JsonValueKind.Number) from = fu.GetInt64();
                    mensajes.Add(new MensajeGuardado(cuando,
                        from == acc.MeliUserId ? "Nosotros" : "Comprador",
                        "venta",
                        Str(m, "text") ?? "",
                        Adjuntos(m, "message_attachments")));
                }
            }

            d.MensajesJson = JsonSerializer.Serialize(mensajes.OrderBy(m => m.Cuando).ToList());
            d.SyncAt = DateTime.UtcNow;
            d.SyncError = null;
            d.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return SyncResultado.Ok;
        }
        catch (LimiteMeliException)
        {
            _log.LogInformation("[Devoluciones] MeLi pidió esperar (429); sigue en la próxima vuelta");
            return SyncResultado.Limite;
        }
        catch (Exception ex)
        {
            d.SyncError = ex.Message.Length > 290 ? ex.Message[..290] : ex.Message;
            d.SyncAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            _log.LogWarning(ex, "[Devoluciones] error trayendo de MeLi la venta {Id}", d.MeliOrderId);
            return SyncResultado.Error;
        }
    }

    private async Task<string?> MotivoAsync(HttpClient http, string reasonId, CancellationToken ct)
    {
        if (_motivos.TryGetValue(reasonId, out var t)) return t;
        var r = await GetJsonAsync(http, $"https://api.mercadolibre.com/post-purchase/v1/claims/reasons/{reasonId}", ct);
        var texto = r is JsonElement e ? Str(e, "detail") : null;
        if (!string.IsNullOrWhiteSpace(texto)) _motivos[reasonId] = texto!;
        return texto;
    }

    /// <summary>Baja un adjunto de un mensaje (foto del comprador) para mostrarlo en la pantalla.</summary>
    public async Task<(byte[] bytes, string tipo)?> BajarAdjuntoAsync(int id, string origen, string archivo, CancellationToken ct)
    {
        var d = await _db.MeliDevoluciones.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return null;
        // Solo adjuntos que figuran en los mensajes guardados (no se pide cualquier cosa a MeLi).
        var lista = string.IsNullOrEmpty(d.MensajesJson) ? new() : JsonSerializer.Deserialize<List<MensajeGuardado>>(d.MensajesJson) ?? new();
        if (!lista.Any(m => m.Donde == origen && m.Adjuntos.Any(a => a.Archivo == archivo))) return null;
        var acc = await _db.MeliAccounts.FirstOrDefaultAsync(a => a.Id == d.MeliAccountId, ct);
        if (acc is null) return null;
        var token = await _accounts.GetValidTokenAsync(acc);
        if (token is null) return null;
        var http = _httpFactory.CreateClient();
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        var esc = Uri.EscapeDataString(archivo);
        var url = origen == "reclamo"
            ? $"https://api.mercadolibre.com/post-purchase/v1/claims/{d.ClaimId}/attachments/{esc}/download"
            : $"https://api.mercadolibre.com/messages/attachments/{esc}?tag=post_sale&site_id=MLA";
        var resp = await http.GetAsync(url, ct);
        if (!resp.IsSuccessStatusCode) return null;
        var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
        var tipo = resp.Content.Headers.ContentType?.MediaType ?? "application/octet-stream";
        return (bytes, tipo);
    }

    // ───────────────────────── 3) Lo que hace el depósito ─────────────────────────

    public record ResultadoAccion(bool Ok, string? Error, int UnidadesSumadas = 0);

    /// <summary>"Llegó bien": suma al stock lo que se había descontado por esa venta (proporcional a las que
    /// llegaron bien) y lo anota en el historial del producto. Si la venta no había descontado stock del
    /// sistema (producto sin vincular), solo queda anotada.</summary>
    public async Task<ResultadoAccion> LlegoBienAsync(int id, int cantidadOk, string? nota, string quien, CancellationToken ct = default)
    {
        var d = await _db.MeliDevoluciones.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return new(false, "No existe esa devolución");
        if (d.Estado != "POR_RECIBIR") return new(false, "Ya estaba confirmada");
        if (cantidadOk < 1 || cantidadOk > d.Cantidad) return new(false, $"La cantidad tiene que ser entre 1 y {d.Cantidad}");

        var prefijo = $"Orden MeLi #{d.MeliOrderId} ";
        var movs = await _db.StockMovimientos
            .Where(m => m.TipoMov == "VENTA_MELI" && !m.Reverted && m.Comentario != null && m.Comentario.StartsWith(prefijo))
            .ToListAsync(ct);

        int sumadas = 0;
        var tocados = new HashSet<int>();
        foreach (var mov in movs)
        {
            var prod = await _db.CafeProductos.FindAsync(new object[] { mov.ProductoId }, ct);
            if (prod is null) continue;
            var descontado = mov.StockAntes - mov.StockDespues;
            if (descontado <= 0) continue;
            var volver = (int)Math.Round(descontado * (decimal)cantidadOk / d.Cantidad);
            if (volver <= 0) continue;
            var esCafe = string.Equals(prod.Categoria, "CAFE", StringComparison.OrdinalIgnoreCase);
            int antes, despues;
            if (esCafe) { antes = (int)Math.Round(prod.StockGramos); prod.StockGramos += volver; despues = (int)Math.Round(prod.StockGramos); }
            else { antes = prod.StockUnidades; prod.StockUnidades += volver; despues = prod.StockUnidades; }
            prod.StockChangedAt = DateTime.UtcNow;
            await _stockLogger.LogAsync(prod.Id, "CANCELACION", antes, despues, operadorNombre: quien,
                comentario: $"↩ Devolución MeLi #{d.MeliOrderId} · llegó bien {cantidadOk} de {d.Cantidad} · +{volver}{(esCafe ? "g" : "u")}",
                saveChanges: false);
            await CafeStockHelper.SyncStockPorDepositoAsync(_db, prod, ct);
            // Si volvió todo, la venta deja de contar como vendida en los reportes.
            if (cantidadOk == d.Cantidad) mov.Reverted = true;
            tocados.Add(prod.Id);
            sumadas += volver;
        }

        d.Estado = "RECIBIDO";
        d.CantidadOk = cantidadOk;
        d.ConfirmadoPor = quien;
        d.ConfirmadoAt = DateTime.UtcNow;
        d.Nota = string.IsNullOrWhiteSpace(nota) ? null : nota.Trim();
        d.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        PushMeli(tocados);
        return new(true, null, sumadas);
    }

    public async Task<ResultadoAccion> MarcarAsync(int id, string estado, string? nota, string quien, CancellationToken ct = default)
    {
        var d = await _db.MeliDevoluciones.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return new(false, "No existe esa devolución");
        if (d.Estado != "POR_RECIBIR") return new(false, "Ya estaba confirmada");
        d.Estado = estado;
        d.CantidadOk = 0;
        d.ConfirmadoPor = quien;
        d.ConfirmadoAt = DateTime.UtcNow;
        d.Nota = string.IsNullOrWhiteSpace(nota) ? null : nota.Trim();
        d.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        return new(true, null);
    }

    /// <summary>Por si se tocó el botón equivocado: vuelve a "Por recibir" y, si se había sumado stock, lo resta.</summary>
    public async Task<ResultadoAccion> DeshacerAsync(int id, string quien, CancellationToken ct = default)
    {
        var d = await _db.MeliDevoluciones.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return new(false, "No existe esa devolución");
        if (d.Estado == "POR_RECIBIR") return new(false, "Ya está por recibir");

        var tocados = new HashSet<int>();
        if (d.Estado == "RECIBIDO")
        {
            var prefijo = $"↩ Devolución MeLi #{d.MeliOrderId} ";
            var sumas = await _db.StockMovimientos
                .Where(m => m.TipoMov == "CANCELACION" && !m.Reverted && m.Comentario != null && m.Comentario.StartsWith(prefijo))
                .ToListAsync(ct);
            foreach (var s in sumas)
            {
                var prod = await _db.CafeProductos.FindAsync(new object[] { s.ProductoId }, ct);
                if (prod is null) continue;
                var cant = s.StockDespues - s.StockAntes;
                var esCafe = string.Equals(prod.Categoria, "CAFE", StringComparison.OrdinalIgnoreCase);
                int antes, despues;
                if (esCafe) { antes = (int)Math.Round(prod.StockGramos); prod.StockGramos -= cant; despues = (int)Math.Round(prod.StockGramos); }
                else { antes = prod.StockUnidades; prod.StockUnidades -= cant; despues = prod.StockUnidades; }
                prod.StockChangedAt = DateTime.UtcNow;
                s.Reverted = true;
                await _stockLogger.LogAsync(prod.Id, "RESTA", antes, despues, operadorNombre: quien,
                    comentario: $"Deshecho: devolución MeLi #{d.MeliOrderId} vuelve a Por recibir", saveChanges: false);
                await CafeStockHelper.SyncStockPorDepositoAsync(_db, prod, ct);
                tocados.Add(prod.Id);
            }
            // la venta vuelve a contar como vendida
            var ventas = await _db.StockMovimientos
                .Where(m => m.TipoMov == "VENTA_MELI" && m.Reverted && m.Comentario != null && m.Comentario.StartsWith($"Orden MeLi #{d.MeliOrderId} "))
                .ToListAsync(ct);
            foreach (var v in ventas) v.Reverted = false;
        }

        d.Estado = "POR_RECIBIR";
        d.CantidadOk = null;
        d.ConfirmadoPor = null;
        d.ConfirmadoAt = null;
        d.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        PushMeli(tocados);
        return new(true, null);
    }

    private void PushMeli(HashSet<int> productos)
    {
        foreach (var pid in productos)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    using var scope = _scopeFactory.CreateScope();
                    var push = scope.ServiceProvider.GetRequiredService<MeliStockPushService>();
                    await push.PushStockForProductoAsync(pid);
                }
                catch (Exception ex) { _log.LogWarning(ex, "[Devoluciones] push de stock del producto {Id} falló", pid); }
            });
        }
    }

    // ───────────────────────── ayudas ─────────────────────────

    public record AdjuntoGuardado(string Archivo, string? Nombre);
    public record MensajeGuardado(DateTime Cuando, string De, string Donde, string Texto, List<AdjuntoGuardado> Adjuntos);

    private sealed class LimiteMeliException : Exception { }

    private static async Task<JsonElement?> GetJsonAsync(HttpClient http, string url, CancellationToken ct)
    {
        using var resp = await http.GetAsync(url, ct);
        if (resp.StatusCode == (HttpStatusCode)429) throw new LimiteMeliException();
        if (resp.StatusCode == HttpStatusCode.NotFound) return null;
        if (!resp.IsSuccessStatusCode) return null;
        var txt = await resp.Content.ReadAsStringAsync(ct);
        if (string.IsNullOrWhiteSpace(txt)) return null;
        using var doc = JsonDocument.Parse(txt);
        return doc.RootElement.Clone();
    }

    private static string? Str(JsonElement e, string prop) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static DateTime? Fecha(JsonElement e, string prop)
    {
        var s = Str(e, prop);
        if (string.IsNullOrWhiteSpace(s)) return null;
        return DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto)
            ? dto.UtcDateTime : null;
    }

    private static List<AdjuntoGuardado> Adjuntos(JsonElement m, string prop)
    {
        var l = new List<AdjuntoGuardado>();
        if (m.TryGetProperty(prop, out var a) && a.ValueKind == JsonValueKind.Array)
            foreach (var x in a.EnumerateArray())
            {
                var f = Str(x, "filename");
                if (!string.IsNullOrEmpty(f)) l.Add(new AdjuntoGuardado(f!, Str(x, "original_filename")));
            }
        return l;
    }

    private static string Rol(string? r) => r switch
    {
        "mediator" => "MercadoLibre",
        "complainant" => "Comprador",
        "respondent" => "Nosotros",
        _ => r ?? "?"
    };

    private static string LimpiarMarkdown(string s) => s.Replace("**", "").Trim();
}

/// <summary>2026-12-02: cada 30 minutos junta las ventas que vuelven y las actualiza con MeLi.</summary>
public class MeliDevolucionesBackgroundService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<MeliDevolucionesBackgroundService> _log;

    public MeliDevolucionesBackgroundService(IServiceScopeFactory scopeFactory, ILogger<MeliDevolucionesBackgroundService> log)
    {
        _scopeFactory = scopeFactory; _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(3), stoppingToken); }
        catch (OperationCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var svc = scope.ServiceProvider.GetRequiredService<MeliDevolucionesService>();
                var nuevas = await svc.DetectarAsync(stoppingToken);
                var act = await svc.SincronizarPendientesAsync(40, stoppingToken);
                if (nuevas > 0 || act > 0)
                    _log.LogInformation("[Devoluciones] {N} nuevas, {A} actualizadas con MeLi", nuevas, act);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { _log.LogError(ex, "[Devoluciones] Error en el job"); }

            try { await Task.Delay(TimeSpan.FromMinutes(30), stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }
}
