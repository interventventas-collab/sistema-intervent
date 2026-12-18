using System.Globalization;
using Api.Data;
using Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Api.Services;

/// <summary>17/12/2026 — pedido del dueño: que el grupo de gastos se lea solo cada 1 hora (en punto, de 8 a 21, hora
/// argentina). Si no puede, reintenta a los 10 minutos; después de varias seguidas avisa en Alertas (GRUPO_GASTOS) y el
/// aviso se apaga solo cuando vuelve a leer. Se prende y apaga en Gastos.com → ⚙.</summary>
public class GastosGrupoAutoService : BackgroundService
{
    public const int HoraDesde = 8, HoraHasta = 21;
    private const string KeyVuelta = "gasto.grupo_auto_at";
    private const int MaxPorHora = 4;

    private readonly IServiceScopeFactory _scopes;
    private readonly GastosGrupoService _grupo;
    private readonly IHostEnvironment _env;
    private readonly ILogger<GastosGrupoAutoService> _log;
    private int _intentos, _seguidas;
    private DateTime _proximoIntento = DateTime.MinValue;

    public GastosGrupoAutoService(IServiceScopeFactory scopes, GastosGrupoService grupo, IHostEnvironment env, ILogger<GastosGrupoAutoService> log)
    { _scopes = scopes; _grupo = grupo; _env = env; _log = log; }

    public static async Task<bool> PrendidaAsync(AppDbContext db, IHostEnvironment env)
        => (await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == GastosGrupoService.KeyAuto))?.Value is { } v ? v == "1" : env.IsProduction();

    /// <summary>Cuándo le toca la próxima (UTC), a partir de ahora.</summary>
    public static DateTime Proxima(DateTime utc)
    {
        var ar = utc.AddHours(-3); var p = ar.Date.AddHours(ar.Hour + 1);
        if (p.Date == ar.Date && p.Hour < HoraDesde) p = ar.Date.AddHours(HoraDesde);
        else if (p.Hour > HoraHasta || p.Date > ar.Date) p = ar.Date.AddDays(1).AddHours(HoraDesde);
        return p.AddHours(3);
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(2), stop);   // que el robot de WhatsApp Web termine de arrancar
            while (!stop.IsCancellationRequested)
            {
                try { await VueltaAsync(stop); }
                catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogWarning(ex, "[gastos grupo auto] vuelta"); }
                await Task.Delay(TimeSpan.FromMinutes(1), stop);
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task VueltaAsync(CancellationToken stop)
    {
        var ahora = DateTime.UtcNow; var ar = ahora.AddHours(-3);
        if (ar.Hour is < HoraDesde or > HoraHasta || ahora < _proximoIntento) return;
        var hora = ar.Date.AddHours(ar.Hour + 3);   // la hora en punto que toca, en UTC
        using (var scope = _scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            if (!await PrendidaAsync(db, _env) || ((await GastosGrupoService.GruposAsync(db)).Count == 0 && (await GastosGrupoService.GruposRediAsync(db)).Count == 0)) return;
            var s = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == KeyVuelta, stop);
            if (DateTime.TryParse(s?.Value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var u) && u >= hora) { _intentos = 0; return; }
            if (!_grupo.Traer()) return;
        }
        while (_grupo.Leyendo) await Task.Delay(1000, stop);

        using var sc = _scopes.CreateScope();
        var db2 = sc.ServiceProvider.GetRequiredService<AppDbContext>();
        _intentos++;
        if (_grupo.Fallo) _seguidas++; else _seguidas = 0;
        _log.LogInformation("[gastos grupo auto] {Res}", _grupo.Aviso);
        if (!_grupo.Fallo || _intentos >= MaxPorHora)
        {
            _intentos = 0; _proximoIntento = DateTime.MinValue;
            var s = await db2.AppSettings.FirstOrDefaultAsync(x => x.Key == KeyVuelta, stop);
            if (s is null) db2.AppSettings.Add(s = new AppSetting { Key = KeyVuelta });
            s.Value = ahora.ToString("o"); s.UpdatedAt = DateTime.UtcNow;
            await db2.SaveChangesAsync(stop);
        }
        else _proximoIntento = DateTime.UtcNow.AddMinutes(10);

        if (_grupo.PuedeFaltar || _seguidas >= 3) await AvisarAsync(sc.ServiceProvider, db2, _grupo.Aviso ?? "No contestó");
        else if (!_grupo.Fallo) await ApagarAvisoAsync(db2);
    }

    private static async Task ApagarAvisoAsync(AppDbContext db)
    {
        var a = await db.MisAlertas.FirstOrDefaultAsync(x => x.Tipo == "GRUPO_GASTOS");
        if (a is null || a.DisparadaAt is null) return;
        a.EstaDisparada = false; a.Vista = false; a.DisparadaAt = null; a.UltimoDetalle = null; a.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
    }

    /// <summary>Una vez por problema: mientras siga igual no repite (DisparadaAt es la marca).</summary>
    private async Task AvisarAsync(IServiceProvider sp, AppDbContext db, string detalle)
    {
        var a = await db.MisAlertas.FirstOrDefaultAsync(x => x.Tipo == "GRUPO_GASTOS");
        if (a is null || !a.Activa || a.DisparadaAt is not null || (!a.CanalCampanita && !a.CanalTelegram)) return;
        if (detalle.Length > 250) detalle = detalle[..250];
        var enviado = false;
        if (a.CanalTelegram)
            try { enviado = (await sp.GetRequiredService<TelegramService>().SendMessageAsync("👥 <b>No se puede leer el grupo de gastos</b>\n" + System.Net.WebUtility.HtmlEncode(detalle), categoria: "ALERTAS")).Item1; }
            catch (Exception ex) { _log.LogWarning(ex, "[gastos grupo auto] telegram"); }
        if (a.CanalCampanita) { a.EstaDisparada = true; a.Vista = false; }
        a.DisparadaAt = DateTime.UtcNow; a.UltimoDetalle = detalle; a.UpdatedAt = DateTime.UtcNow;
        db.MisAlertasHistorial.Add(new MisAlertaHistorial
        {
            AlertaId = a.Id, Tipo = a.Tipo, Mensaje = a.Mensaje, Detalle = detalle,
            Alcance = string.IsNullOrWhiteSpace(a.Alcance) ? "admin,oficina" : a.Alcance, PorTelegram = a.CanalTelegram, EnviadoTelegram = enviado,
        });
        await db.SaveChangesAsync();
    }
}
