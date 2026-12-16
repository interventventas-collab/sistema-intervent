using System.Globalization;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Api.Data;
using Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Api.Services;

/// <summary>
/// 16/12/2026 — pedido del dueño: traer a Gastos.com lo que mandan al GRUPO de gastos, que está en la línea de
/// WhatsApp Web (la API de Meta no entra a grupos). Maqueta: scratchpad/Gastos_del_grupo_WhatsApp_PROPUESTA.png
///   · "Traer del grupo": el robot (src/Playwright/grupo.js) lee y baja las fotos; acá se guardan los mensajes.
///   · Al volcar, una reacción ✅ por gasto, de a una. NUNCA escribe mensajes en el grupo.
/// Corre de fondo (leer con fotos tarda) y de a una tarea: la pantalla de WhatsApp Web es una sola.
/// </summary>
public class GastosGrupoService
{
    public const string KeyGrupos = "gasto.grupos";
    public const string KeyReaccionar = "gasto.grupo_reacciones";
    public const string UploadsDir = "/data/whatsapp-uploads";
    public static readonly string[] GruposDefault = { "Gastos. Importe y M.Dpago" };

    private readonly IServiceScopeFactory _scopes;
    private readonly IHttpClientFactory _http;
    private readonly ILogger<GastosGrupoService> _log;
    private readonly SemaphoreSlim _turno = new(1, 1);
    private int _leyendo;

    public GastosGrupoService(IServiceScopeFactory scopes, IHttpClientFactory http, ILogger<GastosGrupoService> log)
    { _scopes = scopes; _http = http; _log = log; }

    public bool Leyendo => Volatile.Read(ref _leyendo) == 1;
    /// <summary>Cómo salió la última lectura (para mostrar en pantalla).</summary>
    public string? Aviso { get; private set; }
    public bool AvisoEsError { get; private set; }
    public DateTime? LeidoAt { get; private set; }

    public static async Task<List<string>> GruposAsync(AppDbContext db)
    {
        var v = (await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == KeyGrupos))?.Value;
        if (v is null) return GruposDefault.ToList();
        try { return JsonSerializer.Deserialize<List<string>>(v) ?? new(); } catch { return new(); }
    }

    /// <summary>Arranca la lectura. false si ya había una en curso.</summary>
    public bool Traer()
    {
        if (Interlocked.CompareExchange(ref _leyendo, 1, 0) != 0) return false;
        Aviso = null; AvisoEsError = false;
        _ = Task.Run(async () =>
        {
            await _turno.WaitAsync();
            try { await LeerTodosAsync(); }
            catch (Exception ex) { _log.LogError(ex, "[gastos grupo] leer"); Aviso = "No se pudo leer el grupo. Probá de nuevo"; AvisoEsError = true; }
            finally { _turno.Release(); Volatile.Write(ref _leyendo, 0); }
        });
        return true;
    }

    private HttpClient Robot()
    {
        var c = _http.CreateClient();
        c.BaseAddress = new Uri(Environment.GetEnvironmentVariable("PLAYWRIGHT_URL") ?? "http://playwright:3001");
        c.Timeout = TimeSpan.FromMinutes(12);
        return c;
    }

    private record RFoto(string Mime, string Base64);
    private record RMensaje(string Id, string? Texto, string? Autor, bool Mio, DateTime Cuando, string? Documento, bool EsVideo, bool SinFoto, List<RFoto>? Fotos);
    private record RLectura(bool Completo, List<RMensaje> Mensajes);
    private record RReaccion(string Id, bool Ok, string? Detalle);
    private record RReacciones(List<RReaccion> Resultados);

    private static async Task<string> ErrorDeAsync(HttpResponseMessage r)
    {
        try { var j = await r.Content.ReadFromJsonAsync<JsonElement>(); if (j.TryGetProperty("error", out var e)) return e.GetString() ?? "Error"; } catch { }
        return "WhatsApp Web no respondió (" + (int)r.StatusCode + ")";
    }

    private async Task LeerTodosAsync()
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var grupos = await GruposAsync(db);
        if (grupos.Count == 0) { Aviso = "Agregá el nombre del grupo"; AvisoEsError = true; return; }
        var partes = new List<string>(); var error = false; var nuevos = 0;
        foreach (var g in grupos)
        {
            try { var (n, ojo) = await LeerGrupoAsync(db, g); nuevos += n; if (ojo is not null) { partes.Add(ojo); error = true; } }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "[gastos grupo] {Grupo}", g);
                partes.Add(ex is InvalidOperationException ? ex.Message : $"No se pudo leer \"{g}\": WhatsApp Web no respondió");
                error = true;
            }
        }
        if (!error) LeidoAt = DateTime.UtcNow;
        partes.Insert(0, nuevos == 0 ? "No hay mensajes nuevos" : nuevos == 1 ? "1 mensaje nuevo" : $"{nuevos} mensajes nuevos");
        Aviso = string.Join(" · ", error && nuevos == 0 ? partes.Skip(1) : partes);
        AvisoEsError = error;
    }

    private async Task<(int Nuevos, string? Ojo)> LeerGrupoAsync(AppDbContext db, string grupo)
    {
        var ahora = DateTime.UtcNow;
        // La primera vez, una semana. Después, desde un día antes de lo último (por si algo quedó en el medio).
        var ultimo = await db.GastosGrupoMensajes.Where(m => m.Grupo == grupo).MaxAsync(m => (DateTime?)m.Cuando);
        var desde = ultimo is DateTime u ? u.AddDays(-1) : ahora.AddDays(-7);
        if (desde < ahora.AddDays(-31)) desde = ahora.AddDays(-31);
        var ya = await db.GastosGrupoMensajes.Where(m => m.Grupo == grupo && m.Cuando >= desde.AddDays(-1)).ToDictionaryAsync(m => m.Clave);

        using var robot = Robot();
        var resp = await robot.PostAsJsonAsync("/whatsapp/grupo/leer", new
        {
            nombre = grupo, desde = DateTime.SpecifyKind(desde, DateTimeKind.Utc).ToString("o"),
            conocidos = ya.Values.Where(m => !m.SinFoto).Select(m => m.Clave).ToList(),
        });
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException(await ErrorDeAsync(resp));
        var r = await resp.Content.ReadFromJsonAsync<RLectura>() ?? throw new InvalidOperationException("WhatsApp Web devolvió algo vacío");

        var nuevos = 0;
        foreach (var m in r.Mensajes)
        {
            if (string.IsNullOrEmpty(m.Id) || m.Id.Length > 200) continue;
            if (ya.TryGetValue(m.Id, out var v))
            {
                // Solo se completa la foto que antes no había bajado.
                if (v.SinFoto && m.Fotos is { Count: > 0 } && v.Estado == "NUEVO") { v.Fotos = await GuardarFotosAsync(db, m); v.SinFoto = false; }
                continue;
            }
            var n = new GastoGrupoMensaje
            {
                Grupo = grupo, Clave = m.Id, Autor = Recortar(m.Autor, 120), Mio = m.Mio, Texto = Recortar(m.Texto, 1000) ?? "",
                Cuando = m.Cuando.ToUniversalTime(), SinFoto = m.SinFoto, Documento = Recortar(m.Documento, 200),
                Fotos = m.Fotos is { Count: > 0 } ? await GuardarFotosAsync(db, m) : null, CreatedAt = ahora,
            };
            db.GastosGrupoMensajes.Add(n); ya[m.Id] = n; nuevos++;
        }
        await db.SaveChangesAsync();
        _log.LogInformation("[gastos grupo] {Grupo}: {N} nuevos de {T}, completo={C}", grupo, nuevos, r.Mensajes.Count, r.Completo);
        // Grupo nuevo o con poca charla: llegar al principio sin alcanzar la fecha no es un problema la primera vez.
        return (nuevos, r.Completo || ultimo is null ? null : "Ojo: no se pudo subir hasta lo último que se había leído, puede faltar algo del medio");
    }

    private static async Task<string> GuardarFotosAsync(AppDbContext db, RMensaje m)
    {
        Directory.CreateDirectory(UploadsDir);
        var urls = new List<string>();
        foreach (var f in m.Fotos!)
        {
            var ext = f.Mime switch { "image/png" => ".png", "image/webp" => ".webp", _ => ".jpg" };
            var datos = Convert.FromBase64String(f.Base64);
            var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
            await File.WriteAllBytesAsync(Path.Combine(UploadsDir, token + ext), datos);
            db.WhatsAppTwilioUploads.Add(new WhatsAppTwilioUpload
            {
                Token = token, StoredFilename = token + ext, OriginalFilename = "grupo-" + m.Cuando.ToUniversalTime().AddHours(-3).ToString("yyyyMMdd-HHmm") + ext,
                ContentType = ext == ".png" ? "image/png" : ext == ".webp" ? "image/webp" : "image/jpeg",
                SizeBytes = datos.Length, CreatedAt = DateTime.UtcNow, ExpiresAt = DateTime.UtcNow.AddYears(50),
            });
            urls.Add($"/api/whatsapp/twilio/files/{token}{ext}");
        }
        return JsonSerializer.Serialize(urls);
    }

    public static List<string> FotosDe(GastoGrupoMensaje m)
    { try { return string.IsNullOrEmpty(m.Fotos) ? new() : JsonSerializer.Deserialize<List<string>>(m.Fotos) ?? new(); } catch { return new(); } }

    private static string? Recortar(string? s, int max) => s is null || s.Length <= max ? s : s[..max];

    /// <summary>Manda de fondo las reacciones ✅ que estén PENDIENTE. Si falla, el gasto queda cargado igual.</summary>
    public void MandarReacciones() => _ = Task.Run(async () =>
    {
        await _turno.WaitAsync();
        try
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var pend = await db.GastosGrupoMensajes.Where(m => m.Reaccion == "PENDIENTE").OrderBy(m => m.Cuando).ToListAsync();
            foreach (var tanda in pend.GroupBy(m => m.Grupo).SelectMany(g => g.Chunk(20)))
            {
                List<RReaccion> res = new(); string? error = null;
                try
                {
                    using var robot = Robot();
                    var r = await robot.PostAsJsonAsync("/whatsapp/grupo/reaccionar", new { nombre = tanda[0].Grupo, ids = tanda.Select(m => m.Clave), emoji = "✅" });
                    if (r.IsSuccessStatusCode) res = (await r.Content.ReadFromJsonAsync<RReacciones>())?.Resultados ?? new();
                    else error = await ErrorDeAsync(r);
                }
                catch (Exception ex) { _log.LogWarning(ex, "[gastos grupo] reaccionar"); error = "WhatsApp Web no respondió"; }
                foreach (var m in tanda)
                {
                    var x = res.FirstOrDefault(y => y.Id == m.Clave);
                    m.Reaccion = x?.Ok == true ? "OK" : "FALLO";
                    m.ReaccionDetalle = m.Reaccion == "OK" ? null : Recortar(x?.Detalle ?? error ?? "sin respuesta", 200);
                }
                await db.SaveChangesAsync();
            }
        }
        catch (Exception ex) { _log.LogError(ex, "[gastos grupo] reacciones"); }
        finally { _turno.Release(); }
    });

    // ---------- Armar los gastos a partir de los mensajes ----------
    public record Fila(GastoGrupoMensaje Principal, List<GastoGrupoMensaje> Pegadas, string? Tipo, decimal? Importe, bool VariosNumeros);

    private static string Persona(GastoGrupoMensaje m) => m.Mio ? "\u0001yo" : (m.Autor ?? "");
    private static bool EsComprobanteSolo(GastoGrupoMensaje m)
        => string.IsNullOrWhiteSpace(m.Texto) && (m.Fotos is not null || m.SinFoto || m.Documento is not null);

    /// <summary>Una fila por gasto posible. La foto suelta se une al texto más cercano (10 minutos) de la misma
    /// persona, salvo que la hayan movido a mano. `Charla` = mensajes sin importe ni palabra de gasto.</summary>
    public static (List<Fila> Filas, List<GastoGrupoMensaje> Charla) Armar(IEnumerable<GastoGrupoMensaje> nuevos)
    {
        var filas = new List<(GastoGrupoMensaje M, List<GastoGrupoMensaje> P, string? Tipo, decimal? Imp, bool Varios)>();
        var charla = new List<GastoGrupoMensaje>(); var sueltas = new List<GastoGrupoMensaje>();
        foreach (var m in nuevos.OrderBy(m => m.Cuando).ThenBy(m => m.Id))
        {
            if (EsComprobanteSolo(m)) { sueltas.Add(m); continue; }
            var tipo = GastoWhatsAppService.Disparo(m.Texto, null);
            var imps = GastoWhatsAppService.LeerImportes(m.Texto).Where(v => v >= 100).Distinct().ToList();
            if (tipo is null && imps.Count == 0 && m.Fotos is null && !m.SinFoto) { charla.Add(m); continue; }
            filas.Add((m, new(), tipo, imps.Count == 0 ? null : imps.Max(), imps.Count > 1));
        }
        foreach (var f in sueltas)
        {
            var a = f.UnidoA is > 0 ? filas.FirstOrDefault(x => x.M.Id == f.UnidoA && x.M.Grupo == f.Grupo)
                : f.UnidoA is null ? filas.Where(x => !EsComprobanteSolo(x.M) && x.M.Grupo == f.Grupo && Persona(x.M) == Persona(f)
                        && Math.Abs((x.M.Cuando - f.Cuando).TotalMinutes) <= 10)
                    .OrderBy(x => Math.Abs((x.M.Cuando - f.Cuando).TotalMinutes)).ThenByDescending(x => x.M.Cuando).ThenBy(x => x.M.Id).FirstOrDefault()
                : default;
            if (a.M is not null) a.P.Add(f);
            else filas.Add((f, new(), null, null, false));
        }
        return (filas.OrderByDescending(x => x.M.Cuando).ThenByDescending(x => x.M.Id)
            .Select(x => new Fila(x.M, x.P, x.Tipo, x.Imp, x.Varios)).ToList(), charla);
    }

    private static readonly HashSet<string> NoDicen = new() { "gasto", "gastos", "pago", "pague", "parte", "cash", "efectivo", "transferencia", "para", "pesos" };
    private static HashSet<string> Palabras(string s)
    {
        var sb = new StringBuilder();
        foreach (var c in s.ToLowerInvariant().Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        return Regex.Matches(sb.ToString(), "[a-z]{4,}").Select(m => m.Value).Where(w => !NoDicen.Contains(w)).ToHashSet();
    }
    /// <summary>Mismo importe: ¿además hablan de lo mismo? Si alguno no dice nada, se toma como que sí.</summary>
    public static bool MismoDetalle(string a, string b)
    {
        var x = Palabras(a); var y = Palabras(b);
        return x.Count == 0 || y.Count == 0 || x.Overlaps(y);
    }
}
