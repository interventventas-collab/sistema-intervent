using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Api.Data;
using Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Api.Services;

/// <summary>21/12/2026 — grupo de PEDIDOS de WhatsApp ("Imprimir pedidos de Osmar"), leído con el celu de los grupos (el
/// mismo que lee gastos y Voladoras). Se ve en Nueva venta y en Depósito. 28/12/2026 (pedido del dueño, para que el Chrome de los
/// grupos se cierre y no gaste memoria): se lee UNA vez por hora, de 8 a 21, después de la lectura de gastos, haya o no
/// pantallas abiertas; y cuando alguien toca "Leer ahora". Al cargar la venta del pedido se le pone 💻 en el grupo. Desde el sistema nunca se escribe en el grupo: solo se lee y se reacciona.
/// En desarrollo no lee ni reacciona (salvo que se prenda "pedidos.grupo_auto" = 1), para no usar WhatsApp real.</summary>
public class PedidosGrupoService : BackgroundService
{
    public const string KeyGrupo = "pedidos.grupo";
    public const string GrupoDefault = "Imprimir pedidos de Osmar";
    public const string KeyAuto = "pedidos.grupo_auto";
    private const string KeySeparado = "pedidos.grupo_separado";
    public const string EmojiCargado = "💻";
    /// <summary>28/12/2026: los que se pueden poner a mano en un pedido sin cargar. Cada uno necesita sus palabras en Playwright/grupo.js.</summary>
    public static readonly string[] EmojisSueltos = { "❌", "⏳" };   // no se puede / queda para después
    public const int DiasQueSeVen = 4;
    public const int HoraDesde = 8, HoraHasta = 21;
    /// <summary>28/12/2026: si un 💻 falla se prueba de nuevo en la lectura siguiente (el WhatsApp ya está abierto), hasta 3 veces.</summary>
    public const int MaxReintentos = 3, DiasParaReaccionar = 10;
    private const int MinutoDeLaHora = 2;      // primero arranca gastos: así WhatsApp se abre una sola vez
    private const int MaxPorHora = 3;          // si falla, reintenta cada 10 min hasta 3 veces en esa hora
    private static readonly TimeSpan EntreIntentos = TimeSpan.FromMinutes(10);

    private readonly IServiceScopeFactory _scopes;
    private readonly IHttpClientFactory _http;
    private readonly IHostEnvironment _env;
    private readonly GastosGrupoService _gastos;
    private readonly ILogger<PedidosGrupoService> _log;
    private readonly SemaphoreSlim _turno = new(1, 1);
    private int _leyendo;
    private DateTime _intentoAt = DateTime.MinValue, _horaIntentos = DateTime.MinValue;
    private int _intentos;

    public PedidosGrupoService(IServiceScopeFactory scopes, IHttpClientFactory http, IHostEnvironment env, GastosGrupoService gastos, ILogger<PedidosGrupoService> log)
    { _scopes = scopes; _http = http; _env = env; _gastos = gastos; _log = log; }

    public bool Leyendo => Volatile.Read(ref _leyendo) == 1;
    public DateTime? LeidoAt { get; private set; }
    public string? Error { get; private set; }

    public static async Task<string> GrupoAsync(AppDbContext db)
        => (await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == KeyGrupo))?.Value is { Length: > 0 } g ? g.Trim() : GrupoDefault;

    public async Task<bool> ActivoAsync(AppDbContext db)
        => (await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == KeyAuto))?.Value is { } v ? v == "1" : _env.IsProduction();

    /// <summary>Lee de fondo. false si ya había una lectura en curso.</summary>
    public bool Leer()
    {
        if (Interlocked.CompareExchange(ref _leyendo, 1, 0) != 0) return false;
        _intentoAt = DateTime.UtcNow;
        _ = Task.Run(async () =>
        {
            await _turno.WaitAsync();
            try { await LeerAsync(); }
            catch (Exception ex) { _log.LogWarning(ex, "[pedidos grupo] leer"); Error = "No se pudo leer el grupo. Se reintenta solo, o tocá Leer ahora"; }
            finally { _turno.Release(); Volatile.Write(ref _leyendo, 0); }
        });
        return true;
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        try { await SepararLoViejoAsync(); } catch (Exception ex) { _log.LogWarning(ex, "[pedidos grupo] separar lo viejo"); }
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(2), stop);   // que el robot de WhatsApp Web termine de arrancar
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    var ahora = DateTime.UtcNow; var ar = ahora.AddHours(-3);
                    var hora = ar.Date.AddHours(ar.Hour + 3);   // la hora en punto que corre, en UTC
                    if (_horaIntentos != hora) { _horaIntentos = hora; _intentos = 0; }
                    // LeidoAt también cuenta si la leyó alguien con el botón dentro de esta hora.
                    var toca = ar.Hour is >= HoraDesde and <= HoraHasta && ar.Minute >= MinutoDeLaHora
                        && !(LeidoAt >= hora) && _intentos < MaxPorHora && (_intentos == 0 || ahora - _intentoAt >= EntreIntentos)
                        && !Leyendo && !_gastos.Leyendo;
                    if (toca)
                    {
                        _intentos++;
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
        if ((int)resp.StatusCode == 429) { _log.LogInformation("[pedidos grupo] celu ocupado, se reintenta"); return; }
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
        var limite = DateTime.UtcNow.AddDays(-DiasParaReaccionar);
        await db.PedidosGrupo.Where(m => m.Grupo == grupo && (m.Estado == "CARGADA" || m.ReaccionEmoji != null) && m.Reaccion == "FALLO" && m.ReaccionIntentos <= MaxReintentos && m.Cuando >= limite)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.Reaccion, "PENDIENTE"));
        await ReaccionarPendientesAsync(db, robot, grupo);
    }

    /// <summary>Marca el 💻 para mandar y lo manda de fondo. Si falla, la marca en el sistema queda igual.</summary>
    public void MandarReacciones() => _ = Task.Run(async () =>
    {
        // Si el celu está ocupado se prueba de nuevo al minuto: la próxima lectura puede faltar casi una hora.
        for (var i = 0; i < 4; i++)
        {
            if (i > 0) await Task.Delay(TimeSpan.FromMinutes(1));
            await _turno.WaitAsync();
            try
            {
                using var scope = _scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                if (!await ActivoAsync(db)) return;
                using var robot = Robot();
                if (await ReaccionarPendientesAsync(db, robot, await GrupoAsync(db))) return;
            }
            catch (Exception ex) { _log.LogWarning(ex, "[pedidos grupo] reacciones"); return; }
            finally { _turno.Release(); }
        }
    });

    /// <summary>false = el celu estaba ocupado y quedaron PENDIENTES.</summary>
    private async Task<bool> ReaccionarPendientesAsync(AppDbContext db, HttpClient robot, string grupo)
    {
        var pend = await db.PedidosGrupo.Where(m => m.Grupo == grupo && m.Reaccion == "PENDIENTE").OrderBy(m => m.Cuando).Take(20).ToListAsync();
        foreach (var g in pend.GroupBy(m => m.ReaccionEmoji))
            if (!await ReaccionarConAsync(db, robot, grupo, g.Key, g.ToList())) return false;
        return true;
    }

    private async Task<bool> ReaccionarConAsync(AppDbContext db, HttpClient robot, string grupo, string? emoji, List<PedidoGrupoMensaje> pend)
    {
        List<RReaccion> res = new(); string? error = null;
        try
        {
            var r = await robot.PostAsJsonAsync("/whatsapp/grupo/reaccionar", new { nombre = grupo, ids = pend.Select(m => m.Clave), emoji = emoji ?? EmojiCargado });
            if ((int)r.StatusCode == 429) return false;   // ocupado: queda PENDIENTE
            if (r.IsSuccessStatusCode) res = (await r.Content.ReadFromJsonAsync<RReacciones>())?.Resultados ?? new();
            else error = await ErrorDeAsync(r);
        }
        catch (Exception ex) { _log.LogWarning(ex, "[pedidos grupo] reaccionar"); error = "WhatsApp Web no respondió"; }
        foreach (var m in pend)
        {
            var x = res.FirstOrDefault(y => y.Id == m.Clave);
            var ok = x?.Ok == true;
            var detalle = ok ? null : Recortar(x?.Detalle ?? error ?? "sin respuesta", 200);
            // Solo si sigue pidiendo ESE emoji: mientras el robot trabajaba pudieron cargar la venta o elegir otro.
            await db.PedidosGrupo.Where(y => y.Id == m.Id && y.Reaccion == "PENDIENTE" && y.ReaccionEmoji == emoji).ExecuteUpdateAsync(s => s
                .SetProperty(y => y.Reaccion, ok ? "OK" : "FALLO").SetProperty(y => y.ReaccionDetalle, detalle)
                .SetProperty(y => y.ReaccionIntentos, y => y.ReaccionIntentos + (ok ? 0 : 1)));
        }
        return true;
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

    // ---------- Un cuadro por mensaje (22/12/2026) ----------
    // Cada mensaje del grupo va separado: el que carga tilda los que son de la misma venta. Si no trae "Xxxx" ni "####" y
    // es del mismo autor, enseguida de otro, se avisa que "parece seguir" a ese (la dirección, "sumale 1 kilo"…).

    private static bool ParecenSeguidos(PedidoGrupoMensaje ant, PedidoGrupoMensaje m)
        => !PedidoGrupoLector.Arranca(m.Texto) && (m.Autor ?? "") == (ant.Autor ?? "") && m.Mio == ant.Mio
           && m.Cuando - ant.Cuando <= TimeSpan.FromMinutes(40);

    /// <summary>Los mensajes en orden; SigueA = el id del mensaje que arranca el pedido al que parece pertenecer.</summary>
    public static List<(PedidoGrupoMensaje M, int? SigueA)> Ordenar(IEnumerable<PedidoGrupoMensaje> mensajes)
    {
        var res = new List<(PedidoGrupoMensaje, int?)>();
        PedidoGrupoMensaje? ant = null; var cabeza = 0;
        foreach (var m in mensajes.OrderBy(x => x.Cuando).ThenBy(x => x.Id))
        {
            var sigue = ant is not null && ParecenSeguidos(ant, m);
            if (!sigue) cabeza = m.Id;
            res.Add((m, sigue ? cabeza : null));
            ant = m;
        }
        return res;
    }

    /// <summary>Una sola vez: antes la marca iba solo en el primer mensaje del pedido. Los que venían pegados a uno ya marcado
    /// quedan igual que ese, para que no aparezcan todos de golpe como "sin cargar".</summary>
    private async Task SepararLoViejoAsync()
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (await db.AppSettings.AnyAsync(s => s.Key == KeySeparado)) return;
        var desde = DateTime.UtcNow.AddDays(-DiasQueSeVen - 2);
        var ms = await db.PedidosGrupo.Where(m => m.Cuando >= desde).ToListAsync();
        foreach (var g in ms.GroupBy(m => m.Grupo))
        {
            var porId = g.ToDictionary(m => m.Id);
            foreach (var (m, sigueA) in Ordenar(g))
            {
                if (m.Estado is not null || sigueA is not int c || porId[c].Estado is null) continue;
                var x = porId[c];
                m.Estado = x.Estado; m.VentaId = x.VentaId; m.MarcadoPor = x.MarcadoPor; m.MarcadoAt = x.MarcadoAt;
            }
        }
        db.AppSettings.Add(new AppSetting { Key = KeySeparado, Value = "1" });
        await db.SaveChangesAsync();
    }

    // ---------- Cliente sugerido ----------
    private readonly SemaphoreSlim _turnoFichas = new(1, 1);
    private List<PedidoGrupoLector.Ficha> _fichas = new();
    private DateTime _fichasAt = DateTime.MinValue;
    private System.Collections.Concurrent.ConcurrentDictionary<int, PedidoGrupoLector.Resultado> _sugeridos = new();

    /// <summary>Clientes que pueden ser, por mensaje. Las fichas se releen cada 5 min; lo ya buscado queda guardado.</summary>
    public async Task<Dictionary<int, PedidoGrupoLector.Resultado>> SugerirClientesAsync(AppDbContext db, IEnumerable<PedidoGrupoMensaje> mensajes)
    {
        await _turnoFichas.WaitAsync();
        try
        {
            if (DateTime.UtcNow - _fichasAt > TimeSpan.FromMinutes(5))
            {
                var hace = DateTime.UtcNow.AddDays(-120);
                var compran = (await db.CafeVentas.AsNoTracking().Where(v => v.ClienteId != null && v.Fecha >= hace)
                    .Select(v => v.ClienteId!.Value).Distinct().ToListAsync()).ToHashSet();
                var cs = await db.CafeClientes.AsNoTracking().Where(c => c.IsActive)
                    .Select(c => new { c.Id, c.Nombre, c.RazonSocial, c.DomicilioEntrega, c.Direccion, c.Telefono, c.Telefono2, c.Cuit }).ToListAsync();
                _fichas = cs.Where(c => !Controllers.CafeVentasController.EsClienteConsumidorFinal(c.Nombre))
                    .Select(c => PedidoGrupoLector.Preparar(c.Id, c.Nombre, c.RazonSocial, c.DomicilioEntrega, c.Direccion, c.Telefono, c.Telefono2, c.Cuit, compran.Contains(c.Id)))
                    .ToList();
                _sugeridos = new(); _fichasAt = DateTime.UtcNow;
            }
            var fichas = _fichas; var ya = _sugeridos;
            return mensajes.ToDictionary(m => m.Id, m => ya.GetOrAdd(m.Id, _ => PedidoGrupoLector.Buscar(m.Texto, fichas)));
        }
        finally { _turnoFichas.Release(); }
    }
}
