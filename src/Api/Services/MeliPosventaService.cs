using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Api.Data;
using Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Api.Services;

/// <summary>
/// 2026-12-31: "Posventa MeLi" (pedido del dueño: "que me redirija a MeLi para responder, pero que al menos me avise").
/// Junta los mensajes de compradores sin responder y los reclamos abiertos de todas las cuentas.
/// Solo LEE de MeLi: no contesta ni marca mensajes como leídos (mark_as_read=false).
///
/// MeLi lista los NO LEÍDOS, no los no respondidos. Por eso un mensaje que ya entró se sigue mirando hasta que haya
/// una respuesta nuestra después: si alguien lo abre en MeLi y no contesta, sigue en la lista.
/// Si MeLi no contesta, no se cierra nada: queda lo último que se supo y la pantalla lo dice.
/// </summary>
public class MeliPosventaService
{
    private const string Base = "https://api.mercadolibre.com";
    private readonly AppDbContext _db;
    private readonly MeliAccountService _accounts;
    private readonly IHttpClientFactory _httpFactory;
    private readonly ILogger<MeliPosventaService> _log;

    public record EstadoCuenta(DateTime? LeidaAt, string? Error);
    /// <summary>Última lectura de cada cuenta (en memoria: al reiniciar se vuelve a leer enseguida).</summary>
    public static readonly ConcurrentDictionary<int, EstadoCuenta> Cuentas = new();
    private static readonly SemaphoreSlim _uno = new(1, 1);

    public MeliPosventaService(AppDbContext db, MeliAccountService accounts, IHttpClientFactory httpFactory, ILogger<MeliPosventaService> log)
    {
        _db = db; _accounts = accounts; _httpFactory = httpFactory; _log = log;
    }

    private sealed class MeliNoContestoException(string msg) : Exception(msg);

    /// <summary>Lee todas las cuentas. Si ya hay una lectura en curso, espera a que termine y no repite.</summary>
    public async Task SincronizarAsync(CancellationToken ct = default)
    {
        if (!await _uno.WaitAsync(0, ct))
        {
            await _uno.WaitAsync(ct);
            _uno.Release();
            return;
        }
        try
        {
            foreach (var acc in await _db.MeliAccounts.ToListAsync(ct))
            {
                var antes = Cuentas.GetValueOrDefault(acc.Id)?.LeidaAt;
                try
                {
                    var token = await _accounts.GetValidTokenAsync(acc)
                        ?? throw new MeliNoContestoException("la conexión con MercadoLibre está vencida");
                    var http = _httpFactory.CreateClient();
                    http.Timeout = TimeSpan.FromSeconds(25);
                    http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

                    // Primero los reclamos (lo urgente); si fallan los mensajes, los reclamos ya quedaron guardados.
                    await ReclamosAsync(http, acc, ct);
                    await MensajesAsync(http, acc, ct);
                    Cuentas[acc.Id] = new(DateTime.UtcNow, null);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    _db.ChangeTracker.Clear();
                    var motivo = ex is MeliNoContestoException ? ex.Message : "MercadoLibre no contestó";
                    Cuentas[acc.Id] = new(antes, motivo);
                    _log.LogWarning("[Posventa] {Cuenta}: {Motivo} ({Detalle})", acc.Nickname, motivo, ex.Message);
                }
            }
        }
        finally { _uno.Release(); }
    }

    // ───────────────────────── Reclamos ─────────────────────────

    private async Task ReclamosAsync(HttpClient http, MeliAccount acc, CancellationToken ct)
    {
        var vistos = new Dictionary<long, JsonElement>();
        for (var offset = 0; ; offset += 50)
        {
            var r = await GetAsync(http, $"{Base}/post-purchase/v1/claims/search?status=opened&players.role=respondent&players.user_id={acc.MeliUserId}&limit=50&offset={offset}", ct);
            if (!r.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                throw new MeliNoContestoException("MercadoLibre no mandó la lista de reclamos");
            foreach (var c in data.EnumerateArray()) vistos[c.GetProperty("id").GetInt64()] = c;
            var total = r.TryGetProperty("paging", out var p) && p.TryGetProperty("total", out var t) ? t.GetInt32() : 0;
            if (data.GetArrayLength() == 0 || offset + 50 >= total) break;
        }

        var ids = vistos.Keys.ToList();
        var filas = await _db.MeliPosventas.Where(x => x.MeliAccountId == acc.Id && x.Tipo == "RECLAMO"
            && (x.Abierto || ids.Contains(x.Clave))).ToListAsync(ct);
        foreach (var f in filas.Where(f => f.Abierto && !vistos.ContainsKey(f.Clave))) { f.Abierto = false; f.UpdatedAt = DateTime.UtcNow; }

        foreach (var (id, c) in vistos)
        {
            var d = await GetAsync(http, $"{Base}/post-purchase/v1/claims/{id}/detail", ct);
            var f = filas.FirstOrDefault(x => x.Clave == id);
            if (f is null) _db.MeliPosventas.Add(f = new MeliPosventa { MeliAccountId = acc.Id, Tipo = "RECLAMO", Clave = id });
            f.Abierto = true;
            f.Desde = Fecha(c, "date_created") ?? DateTime.UtcNow;
            f.UltimoAt = Fecha(c, "last_updated");
            if (Str(c, "resource") == "order" && c.TryGetProperty("resource_id", out var rid) && rid.TryGetInt64(out var orden)) f.VentaId = orden;
            f.Situacion = Corto(Str(d, "title"), 200);
            f.Texto = Corto(Str(d, "problem") ?? f.Situacion ?? "Reclamo abierto", 1000)!;
            f.Responsable = Str(d, "action_responsible");
            f.VenceAt = Fecha(d, "due_date");
            // MeLi dice complainant (comprador), respondent (nosotros) o mediator. Si no lo dice, mejor avisar.
            f.NosToca = f.Responsable is not ("complainant" or "buyer" or "mediator") || AccionObligatoria(c);
            f.UpdatedAt = DateTime.UtcNow;
            await Task.Delay(300, ct);
        }
        await _db.SaveChangesAsync(ct);
    }

    private static bool AccionObligatoria(JsonElement c) =>
        c.TryGetProperty("players", out var ps) && ps.ValueKind == JsonValueKind.Array
        && ps.EnumerateArray().Any(p => Str(p, "type") == "seller"
            && p.TryGetProperty("available_actions", out var aa) && aa.ValueKind == JsonValueKind.Array
            && aa.EnumerateArray().Any(a => a.TryGetProperty("mandatory", out var m) && m.ValueKind == JsonValueKind.True));

    // ───────────────────────── Mensajes ─────────────────────────

    private async Task MensajesAsync(HttpClient http, MeliAccount acc, CancellationToken ct)
    {
        var r = await GetAsync(http, $"{Base}/messages/unread?role=seller&tag=post_sale", ct);
        if (!r.TryGetProperty("results", out var res) || res.ValueKind != JsonValueKind.Array)
            throw new MeliNoContestoException("MercadoLibre no mandó la lista de mensajes");
        var packs = res.EnumerateArray()
            .Select(x => Regex.Match(Str(x, "resource") ?? "", @"/packs/(\d+)/"))
            .Where(m => m.Success).Select(m => long.Parse(m.Groups[1].Value)).ToHashSet();

        var filas = await _db.MeliPosventas.Where(x => x.MeliAccountId == acc.Id && x.Tipo == "MENSAJE"
            && (x.Abierto || packs.Contains(x.Clave))).ToListAsync(ct);
        packs.UnionWith(filas.Where(f => f.Abierto).Select(f => f.Clave));

        foreach (var pack in packs)
        {
            var charla = await GetAsync(http, $"{Base}/messages/packs/{pack}/sellers/{acc.MeliUserId}?tag=post_sale&mark_as_read=false&limit=50&offset=0", ct);
            var f = filas.FirstOrDefault(x => x.Clave == pack);
            var pend = Pendientes(charla, acc.MeliUserId);
            if (pend.Count == 0)
            {
                if (f is { Abierto: true }) { f.Abierto = false; f.UpdatedAt = DateTime.UtcNow; }
            }
            else
            {
                if (f is null) _db.MeliPosventas.Add(f = new MeliPosventa { MeliAccountId = acc.Id, Tipo = "MENSAJE", Clave = pack, VentaId = pack });
                f.Abierto = true;
                f.Desde = pend[0].Cuando;
                f.UltimoAt = pend[^1].Cuando;
                f.Texto = Corto(string.Join(" / ", pend.Select(p => p.Texto)), 1000)!;
                f.UpdatedAt = DateTime.UtcNow;
            }
            await Task.Delay(300, ct);
        }
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>Lo que escribió el comprador después de nuestra última respuesta (vacío = no hay nada que contestar,
    /// o MeLi cerró la charla y ya no deja escribir).</summary>
    private static List<(DateTime Cuando, string Texto)> Pendientes(JsonElement charla, long vendedor)
    {
        var l = new List<(DateTime Cuando, string Texto)>();
        if (charla.TryGetProperty("conversation_status", out var cs) && Str(cs, "status") == "blocked") return l;
        if (!charla.TryGetProperty("messages", out var ms) || ms.ValueKind != JsonValueKind.Array)
            throw new MeliNoContestoException("MercadoLibre no mandó los mensajes de una venta");
        var todos = ms.EnumerateArray()
            .Where(m => !(m.TryGetProperty("message_moderation", out var mm) && Str(mm, "status") == "rejected"))
            .Select(m => (
                Nuestro: m.TryGetProperty("from", out var fr) && fr.TryGetProperty("user_id", out var u) && u.ToString() == vendedor.ToString(),
                Cuando: (m.TryGetProperty("message_date", out var md) ? Fecha(md, "created") : null) ?? DateTime.MinValue,
                Texto: Str(m, "text")))
            .OrderBy(m => m.Cuando);
        foreach (var m in todos)
        {
            if (m.Nuestro) l.Clear();
            else l.Add((m.Cuando, string.IsNullOrWhiteSpace(m.Texto) ? "📎 Mandó un archivo" : m.Texto.Trim()));
        }
        return l;
    }

    // ───────────────────────── Auxiliares ─────────────────────────

    private static async Task<JsonElement> GetAsync(HttpClient http, string url, CancellationToken ct)
    {
        using var resp = await http.GetAsync(url, ct);
        if (resp.StatusCode == HttpStatusCode.TooManyRequests) throw new MeliNoContestoException("MercadoLibre pidió esperar un rato");
        if (!resp.IsSuccessStatusCode) throw new MeliNoContestoException($"MercadoLibre no contestó (código {(int)resp.StatusCode})");
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        return doc.RootElement.Clone();
    }

    private static string? Str(JsonElement e, string prop) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static DateTime? Fecha(JsonElement e, string prop) =>
        DateTimeOffset.TryParse(Str(e, prop), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d.UtcDateTime : null;

    private static string? Corto(string? s, int max) => s is null || s.Length <= max ? s : s[..(max - 1)] + "…";
}

/// <summary>Lee la posventa de MeLi cada 3 minutos.</summary>
public class MeliPosventaBackgroundService(IServiceScopeFactory scopeFactory, ILogger<MeliPosventaBackgroundService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(75), stoppingToken);
            while (true)
            {
                try
                {
                    using var scope = scopeFactory.CreateScope();
                    await scope.ServiceProvider.GetRequiredService<MeliPosventaService>().SincronizarAsync(stoppingToken);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested) { log.LogError(ex, "[Posventa] Error en el robot"); }
                await Task.Delay(TimeSpan.FromMinutes(3), stoppingToken);
            }
        }
        catch (OperationCanceledException) { }
    }
}
