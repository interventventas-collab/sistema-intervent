using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Api.Data;
using Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Api.Services;

/// <summary>21/12/2026 — grupo de PEDIDOS de WhatsApp ("Imprimir pedidos de Osmar"), leído con el celu de los grupos (el
/// mismo que lee gastos y Voladoras). Se ve casi en vivo en Nueva venta y en Depósito: mientras alguien tiene la ventanita
/// abierta se lee cada ~30 s; si nadie mira, cada 10 min de 8 a 21. Al cargar la venta del pedido se le pone 🧾 en el
/// grupo. Desde el sistema nunca se escribe en el grupo: solo se lee y se reacciona.
/// En desarrollo no lee ni reacciona (salvo que se prenda "pedidos.grupo_auto" = 1), para no usar WhatsApp real.</summary>
public partial class PedidosGrupoService : BackgroundService
{
    public const string KeyGrupo = "pedidos.grupo";
    public const string GrupoDefault = "Imprimir pedidos de Osmar";
    public const string KeyAuto = "pedidos.grupo_auto";
    public const string EmojiCargado = "🧾";
    public const int DiasQueSeVen = 4;
    private static readonly TimeSpan CadaMirando = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan CadaSinMirar = TimeSpan.FromMinutes(10);

    private readonly IServiceScopeFactory _scopes;
    private readonly IHttpClientFactory _http;
    private readonly IHostEnvironment _env;
    private readonly ILogger<PedidosGrupoService> _log;
    private readonly SemaphoreSlim _turno = new(1, 1);
    private int _leyendo;
    private DateTime _miradoAt = DateTime.MinValue, _intentoAt = DateTime.MinValue;

    public PedidosGrupoService(IServiceScopeFactory scopes, IHttpClientFactory http, IHostEnvironment env, ILogger<PedidosGrupoService> log)
    { _scopes = scopes; _http = http; _env = env; _log = log; }

    public bool Leyendo => Volatile.Read(ref _leyendo) == 1;
    public DateTime? LeidoAt { get; private set; }
    public string? Error { get; private set; }

    public static async Task<string> GrupoAsync(AppDbContext db)
        => (await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == KeyGrupo))?.Value is { Length: > 0 } g ? g.Trim() : GrupoDefault;

    public async Task<bool> ActivoAsync(AppDbContext db)
        => (await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == KeyAuto))?.Value is { } v ? v == "1" : _env.IsProduction();

    /// <summary>Alguien tiene la ventanita abierta: si hace más de 30 s que no se lee, se lee ya.</summary>
    public void Mirado()
    {
        _miradoAt = DateTime.UtcNow;
        if (DateTime.UtcNow - _intentoAt >= CadaMirando) Leer();
    }

    /// <summary>Lee de fondo. false si ya había una lectura en curso.</summary>
    public bool Leer()
    {
        if (Interlocked.CompareExchange(ref _leyendo, 1, 0) != 0) return false;
        _intentoAt = DateTime.UtcNow;
        _ = Task.Run(async () =>
        {
            await _turno.WaitAsync();
            try { await LeerAsync(); }
            catch (Exception ex) { _log.LogWarning(ex, "[pedidos grupo] leer"); Error = "No se pudo leer el grupo. Se reintenta solo"; }
            finally { _turno.Release(); Volatile.Write(ref _leyendo, 0); }
        });
        return true;
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(2), stop);   // que el robot de WhatsApp Web termine de arrancar
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    var ahora = DateTime.UtcNow; var hora = ahora.AddHours(-3).Hour;
                    var mirando = ahora - _miradoAt < TimeSpan.FromMinutes(2);
                    var toca = mirando ? ahora - _intentoAt >= CadaMirando : hora is >= 8 and <= 21 && ahora - _intentoAt >= CadaSinMirar;
                    if (toca)
                    {
                        using var scope = _scopes.CreateScope();
                        if (await ActivoAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>())) Leer();
                        else _intentoAt = ahora;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogWarning(ex, "[pedidos grupo] vuelta"); }
                await Task.Delay(TimeSpan.FromSeconds(10), stop);
            }
        }
        catch (OperationCanceledException) { }
    }

    private HttpClient Robot()
    {
        var c = _http.CreateClient();
        c.BaseAddress = new Uri(Environment.GetEnvironmentVariable("PLAYWRIGHT_URL") ?? "http://playwright:3001");
        c.Timeout = TimeSpan.FromMinutes(4);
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

    private async Task LeerAsync()
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (!await ActivoAsync(db)) return;
        var grupo = await GrupoAsync(db);
        var ahora = DateTime.UtcNow;
        // La primera vez, los últimos días. Después, desde un rato antes de lo último que se vio: casi siempre es una pantalla.
        var ultimo = await db.PedidosGrupo.Where(m => m.Grupo == grupo).MaxAsync(m => (DateTime?)m.Cuando);
        var desde = ultimo is DateTime u ? u.AddMinutes(-10) : ahora.AddDays(-DiasQueSeVen);
        if (desde < ahora.AddDays(-DiasQueSeVen)) desde = ahora.AddDays(-DiasQueSeVen);
        var ya = await db.PedidosGrupo.Where(m => m.Grupo == grupo && m.Cuando >= desde.AddDays(-1)).ToDictionaryAsync(m => m.Clave);

        using var robot = Robot();
        var resp = await robot.PostAsJsonAsync("/whatsapp/grupo/leer", new
        {
            nombre = grupo, desde = DateTime.SpecifyKind(desde, DateTimeKind.Utc).ToString("o"),
            conocidos = ya.Values.Where(m => !m.SinFoto).Select(m => m.Clave).ToList(),
        });
        if ((int)resp.StatusCode == 429) { _log.LogInformation("[pedidos grupo] celu ocupado, va en la próxima"); return; }
        if (!resp.IsSuccessStatusCode) { Error = await ErrorDeAsync(resp); _log.LogWarning("[pedidos grupo] {E}", Error); return; }
        var r = await resp.Content.ReadFromJsonAsync<RLectura>() ?? throw new InvalidOperationException("vacío");

        var nuevos = 0;
        foreach (var m in r.Mensajes)
        {
            if (string.IsNullOrEmpty(m.Id) || m.Id.Length > 200 || m.Cuando.ToUniversalTime() < desde) continue;
            if (ya.TryGetValue(m.Id, out var v))
            {
                if (v.SinFoto && m.Fotos is { Count: > 0 }) { v.Fotos = await GuardarFotosAsync(db, m); v.SinFoto = false; }
                continue;
            }
            var n = new PedidoGrupoMensaje
            {
                Grupo = grupo, Clave = m.Id, Autor = Recortar(m.Autor, 120), Mio = m.Mio, Texto = Recortar(m.Texto, 2000) ?? "",
                Cuando = m.Cuando.ToUniversalTime(), SinFoto = m.SinFoto, Documento = Recortar(m.Documento, 200),
                Fotos = m.Fotos is { Count: > 0 } ? await GuardarFotosAsync(db, m) : null, CreatedAt = ahora,
            };
            db.PedidosGrupo.Add(n); ya[m.Id] = n; nuevos++;
        }
        await db.SaveChangesAsync();
        LeidoAt = DateTime.UtcNow; Error = null;
        if (nuevos > 0) _log.LogInformation("[pedidos grupo] {N} nuevos de {T}", nuevos, r.Mensajes.Count);
        await ReaccionarPendientesAsync(db, robot, grupo);
    }

    /// <summary>Marca el 🧾 para mandar y lo manda de fondo. Si falla, la marca en el sistema queda igual.</summary>
    public void MandarReacciones() => _ = Task.Run(async () =>
    {
        await _turno.WaitAsync();
        try
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            if (!await ActivoAsync(db)) return;
            using var robot = Robot();
            await ReaccionarPendientesAsync(db, robot, await GrupoAsync(db));
        }
        catch (Exception ex) { _log.LogWarning(ex, "[pedidos grupo] reacciones"); }
        finally { _turno.Release(); }
    });

    private async Task ReaccionarPendientesAsync(AppDbContext db, HttpClient robot, string grupo)
    {
        var pend = await db.PedidosGrupo.Where(m => m.Grupo == grupo && m.Reaccion == "PENDIENTE").OrderBy(m => m.Cuando).Take(20).ToListAsync();
        if (pend.Count == 0) return;
        List<RReaccion> res = new(); string? error = null;
        try
        {
            var r = await robot.PostAsJsonAsync("/whatsapp/grupo/reaccionar", new { nombre = grupo, ids = pend.Select(m => m.Clave), emoji = EmojiCargado });
            if ((int)r.StatusCode == 429) return;   // ocupado: queda PENDIENTE para la próxima vuelta
            if (r.IsSuccessStatusCode) res = (await r.Content.ReadFromJsonAsync<RReacciones>())?.Resultados ?? new();
            else error = await ErrorDeAsync(r);
        }
        catch (Exception ex) { _log.LogWarning(ex, "[pedidos grupo] reaccionar"); error = "WhatsApp Web no respondió"; }
        foreach (var m in pend)
        {
            var x = res.FirstOrDefault(y => y.Id == m.Clave);
            m.Reaccion = x?.Ok == true ? "OK" : "FALLO";
            m.ReaccionDetalle = m.Reaccion == "OK" ? null : Recortar(x?.Detalle ?? error ?? "sin respuesta", 200);
        }
        await db.SaveChangesAsync();
    }

    private static async Task<string> GuardarFotosAsync(AppDbContext db, RMensaje m)
    {
        Directory.CreateDirectory(GastosGrupoService.UploadsDir);
        var urls = new List<string>();
        foreach (var f in m.Fotos!)
        {
            var ext = f.Mime switch { "image/png" => ".png", "image/webp" => ".webp", _ => ".jpg" };
            var datos = Convert.FromBase64String(f.Base64);
            var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
            await File.WriteAllBytesAsync(Path.Combine(GastosGrupoService.UploadsDir, token + ext), datos);
            db.WhatsAppTwilioUploads.Add(new WhatsAppTwilioUpload
            {
                Token = token, StoredFilename = token + ext, OriginalFilename = "pedido-" + m.Cuando.ToUniversalTime().AddHours(-3).ToString("yyyyMMdd-HHmm") + ext,
                ContentType = ext == ".png" ? "image/png" : ext == ".webp" ? "image/webp" : "image/jpeg",
                SizeBytes = datos.Length, CreatedAt = DateTime.UtcNow, ExpiresAt = DateTime.UtcNow.AddYears(50),
            });
            urls.Add($"/api/whatsapp/twilio/files/{token}{ext}");
        }
        return JsonSerializer.Serialize(urls);
    }

    public static List<string> FotosDe(PedidoGrupoMensaje m)
    { try { return string.IsNullOrEmpty(m.Fotos) ? new() : JsonSerializer.Deserialize<List<string>>(m.Fotos) ?? new(); } catch { return new(); } }

    private static string? Recortar(string? s, int max) => s is null || s.Length <= max ? s : s[..max];

    // ---------- Juntar los mensajes en pedidos ----------
    // En el grupo cada pedido arranca con una línea "Xxxx" o "####"; lo que el mismo manda enseguida sin esa línea
    // (la dirección, el mail, "muy importante…") es parte del mismo pedido.
    [GeneratedRegex(@"^\s*(x{2,}|#{2,})\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Marca();

    private static bool Arranca(string texto)
    {
        var primera = texto.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l != "") ?? "";
        return Marca().IsMatch(primera);
    }

    public static List<List<PedidoGrupoMensaje>> Juntar(IEnumerable<PedidoGrupoMensaje> mensajes)
    {
        var res = new List<List<PedidoGrupoMensaje>>();
        PedidoGrupoMensaje? ant = null;
        foreach (var m in mensajes.OrderBy(x => x.Cuando).ThenBy(x => x.Id))
        {
            var sigue = ant is not null && res.Count > 0 && !Arranca(m.Texto) && (m.Autor ?? "") == (ant.Autor ?? "") && m.Mio == ant.Mio
                        && m.Cuando - ant.Cuando <= TimeSpan.FromMinutes(40) && m.Estado is null;
            if (sigue) res[^1].Add(m); else res.Add(new() { m });
            ant = m;
        }
        return res;
    }
}
