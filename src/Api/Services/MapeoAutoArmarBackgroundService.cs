using Api.Data;
using Api.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Api.Services;

/// <summary>
/// 2026-09-03: arma solo el mapa de MAÑANA con los envíos de MercadoLibre que ellos prometen para
/// mañana. Pedido del usuario: "¿hay manera de que a medida que entran ventas se vaya armando el
/// mapa de mañana?".
///
/// Se puede porque MeLi nos dice para cuándo promete cada envío (EstimatedDeliveryLimit) y le
/// acierta: sobre 2.101 envíos entregados en 60 días, 1.963 llegaron exactamente el día prometido,
/// 82 un día antes y 42 uno después. O sea, 19 de cada 20.
///
/// 2026-12-23: SOLO FLEX (un ME1 en el mapa le avisa "En camino" a MeLi, y sería un día antes). Antes de
/// armar le pide a MeLi los Flex nuevos. No repone lo que alguien borró del mapa ni repite lo que ya está
/// en el de hoy. Trabaja de 8 a 24, hora argentina.
///
/// ⚠ ARRANCA APAGADO, A PROPÓSITO. Un robot que mete paradas solo es cómodo pero también es la
/// clase de cosa que a las 6 de la mañana te llena el mapa de algo que no esperabas. Se prende
/// en la ventana "Traer masivo" del Mapeo (clave 'mapeo.autoarmar.activo' en AppSettings).
///
/// Nunca toca el día de HOY: solo agrega en el mapa de mañana, y solo lo que falta. Si una parada ya
/// está, no la duplica; si el envío se cancela después, la parada queda marcada con la cruz roja
/// (eso lo resuelve MapeoEntregasService), nunca se borra en silencio.
/// </summary>
public class MapeoAutoArmarBackgroundService : BackgroundService
{
    public const string SettingKey = "mapeo.autoarmar.activo";
    /// <summary>Qué pasó en la última vuelta, para mostrarlo al lado del botón.</summary>
    public const string UltimaKey = "mapeo.autoarmar.ultima";
    /// <summary>"2026-12-24|id,id": envíos que ya estuvieron en ese mapa. Si alguien los borra, no vuelven.</summary>
    public const string VistosKey = "mapeo.autoarmar.vistos";

    private static readonly SemaphoreSlim _despertar = new(0, 1);
    /// <summary>Al prenderlo arranca en el acto, sin esperar la hora.</summary>
    public static void Despertar() { try { _despertar.Release(); } catch (SemaphoreFullException) { } }

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<MapeoAutoArmarBackgroundService> _logger;
    private static readonly TimeSpan Period = TimeSpan.FromHours(1);
    private static readonly TimeSpan FirstDelay = TimeSpan.FromMinutes(5);

    public MapeoAutoArmarBackgroundService(IServiceScopeFactory scopeFactory, ILogger<MapeoAutoArmarBackgroundService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(FirstDelay, stoppingToken); }
        catch (OperationCanceledException) { return; }

        var forzada = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            if (forzada || DateTime.UtcNow.AddHours(-3).Hour >= 8)
            {
                try { await UnaVueltaAsync(stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
                catch (Exception ex) { _logger.LogWarning(ex, "Mapeo auto-armar: falló una vuelta, reintento en la próxima"); }
            }

            try { forzada = await _despertar.WaitAsync(Period, stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task UnaVueltaAsync(CancellationToken ct)
    {
        using (var scope = _scopeFactory.CreateScope())
        {
            if (!await EstaPrendidoAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), ct)) return;
            // Los Flex nuevos no entran solos a la base: hay que pedirlos. Si MeLi no contesta, seguimos con lo guardado.
            try { await scope.ServiceProvider.GetRequiredService<MeliShipmentService>().SyncFlexAsync(daysBack: 3, maxOrdersPerAccount: 200); }
            catch (Exception ex) { _logger.LogWarning(ex, "Mapeo auto-armar: no pude preguntarle a MercadoLibre, sigo con lo guardado"); }
        }

        using var scope2 = _scopeFactory.CreateScope();
        var db = scope2.ServiceProvider.GetRequiredService<AppDbContext>();
        if (!await EstaPrendidoAsync(db, ct)) return;   // lo pudieron apagar mientras preguntaba
        var ahora = DateTime.UtcNow.AddHours(-3);
        var dia = ahora.Date.AddDays(1);
        var creadas = await ArmarDiaAsync(db, dia, reponerBorrados: false, ct);
        await GuardarAsync(db, UltimaKey, $"{ahora:dd/MM HH:mm} · " + (creadas == 0 ? "nada nuevo" : $"sumó {creadas} al {dia:dd/MM}"), ct);
        await db.SaveChangesAsync(ct);
        if (creadas > 0) _logger.LogInformation("Mapeo auto-armar: {N} paradas nuevas en el mapa de mañana", creadas);
    }

    public static async Task<bool> EstaPrendidoAsync(AppDbContext db, CancellationToken ct = default)
        => string.Equals(await db.AppSettings.AsNoTracking().Where(x => x.Key == SettingKey).Select(x => x.Value).FirstOrDefaultAsync(ct),
            "true", StringComparison.OrdinalIgnoreCase);

    public static async Task GuardarAsync(AppDbContext db, string key, string value, CancellationToken ct = default)
    {
        var st = await db.AppSettings.FindAsync(new object?[] { key }, ct);
        if (st is null) db.AppSettings.Add(new AppSetting { Key = key, Value = value, UpdatedAt = DateTime.UtcNow });
        else { st.Value = value; st.UpdatedAt = DateTime.UtcNow; }
    }

    /// <summary>
    /// Suma al mapa de ese día los Flex de MeLi prometidos para ese día que todavía no están.
    /// Devuelve cuántas paradas creó. Es idempotente: llamarlo dos veces no duplica nada.
    /// Con reponerBorrados = false, lo que ya estuvo en ese mapa y alguien sacó no vuelve.
    /// </summary>
    public static async Task<int> ArmarDiaAsync(AppDbContext db, DateTime dia, bool reponerBorrados = true, CancellationToken ct = default)
    {
        var d1 = dia.Date.AddHours(3);                 // 00:00 de ese día, en UTC
        var d2 = dia.Date.AddDays(1).AddHours(3);
        var hoy = DateTime.UtcNow.AddHours(-3).Date;

        var candidatos = await db.MeliShipments
            .Where(s => s.LogisticType == "self_service" && s.Latitude != null && s.Longitude != null
                     && s.Status != "delivered" && s.Status != "cancelled" && s.Status != "not_delivered"
                     && s.EstimatedDeliveryLimit != null
                     && s.EstimatedDeliveryLimit >= d1 && s.EstimatedDeliveryLimit < d2)
            .ToListAsync(ct);
        if (candidatos.Count == 0) return 0;

        var refs = candidatos.Select(s => s.MeliShipmentId.ToString()).ToList();
        // En ese día, o adelantado en el mapa de hoy.
        var enMapa = await db.MapeoStops
            .Where(s => s.Origin == "flex" && s.OriginRefId != null && refs.Contains(s.OriginRefId)
                     && (s.FechaReparto == dia.Date || s.FechaReparto == hoy))
            .Select(s => new { Ref = s.OriginRefId!, s.FechaReparto })
            .ToListAsync(ct);
        var noVan = enMapa.Select(x => x.Ref).ToHashSet();

        if (!reponerBorrados)
        {
            var marca = $"{dia:yyyy-MM-dd}|";
            var vistos = enMapa.Where(x => x.FechaReparto == dia.Date).Select(x => x.Ref).ToHashSet();
            var guardado = await db.AppSettings.AsNoTracking().Where(x => x.Key == VistosKey).Select(x => x.Value).FirstOrDefaultAsync(ct);
            if (guardado is not null && guardado.StartsWith(marca))
                vistos.UnionWith(guardado[marca.Length..].Split(',', StringSplitOptions.RemoveEmptyEntries));
            noVan.UnionWith(vistos);
            vistos.UnionWith(refs.Where(x => !noVan.Contains(x)));   // los que entran ahora
            await GuardarAsync(db, VistosKey, marca + string.Join(",", vistos), ct);
        }

        int creadas = 0;
        foreach (var sh in candidatos)
        {
            var refId = sh.MeliShipmentId.ToString();
            if (noVan.Contains(refId)) continue;
            db.MapeoStops.Add(new MapeoStop
            {
                Origin = "flex",
                OriginRefId = refId,
                Alias = sh.ReceiverName,
                Direccion = sh.AddressLine ?? $"{sh.City} CP {sh.ZipCode}",
                Localidad = string.IsNullOrWhiteSpace(sh.City) ? null : sh.City,
                Latitude = sh.Latitude!.Value,
                Longitude = sh.Longitude!.Value,
                ContactName = sh.ReceiverName,
                Telefono = sh.ReceiverPhone,
                Notas = sh.Comment,
                InternalStatus = "pending",
                FechaReparto = dia.Date,
                TraidaPor = reponerBorrados ? null : "el sistema · armado automático",
                CreatedAt = DateTime.UtcNow
            });
            creadas++;
        }
        await db.SaveChangesAsync(ct);
        return creadas;
    }
}
