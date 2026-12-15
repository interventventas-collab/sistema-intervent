using Api.Data;
using Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Api.Services;

/// <summary>15/12/2026: anota en Alq_RepartoHistorial a quién se asignó o se pasó un alquiler. Igual que
/// <see cref="VentaHistorialRecorder"/>: corre antes de cada guardado y nunca puede frenarlo.</summary>
public static class AlqRepartoRecorder
{
    private static bool _tablaOk;

    public static void Capturar(AppDbContext db, IHttpContextAccessor? http)
    {
        try
        {
            var entries = db.ChangeTracker.Entries<AlqQrEscaneo>()
                .Where(e => (e.State is EntityState.Added or EntityState.Deleted)
                    && (e.Entity.Accion is "cargado" or "cargado_retiro") && e.Entity.ReservaId > 0)
                .ToList();
            if (entries.Count == 0) return;
            var borradas = db.ChangeTracker.Entries<AlqReserva>().Where(e => e.State == EntityState.Deleted)
                .Select(e => e.Entity.Id).ToHashSet();
            entries.RemoveAll(e => borradas.Contains(e.Entity.ReservaId));
            if (entries.Count == 0) return;
            if (!_tablaOk)
                _tablaOk = db.Database.SqlQueryRaw<int>("SELECT CASE WHEN OBJECT_ID('Alq_RepartoHistorial') IS NULL THEN 0 ELSE 1 END AS Value")
                    .AsEnumerable().First() == 1;
            if (!_tablaOk) return;

            var (quien, desde) = VentaHistorialRecorder.Actor(db, http);
            var escaneo = VentaHistorialRecorder.EsEscaneo(http);
            var reps = db.CafeRepartidores.AsNoTracking().Select(r => new { r.Id, r.Nombre }).ToDictionary(r => r.Id, r => r.Nombre);
            string Rep(int id) => reps.TryGetValue(id, out var n) ? n : "otro repartidor";

            foreach (var g in entries.GroupBy(e => (e.Entity.ReservaId, e.Entity.Accion)))
            {
                var etapa = g.Key.Accion == "cargado_retiro" ? "el retiro" : "la entrega";
                // Quién lo tenía: el último cargado que hay guardado (todavía no se guardó lo nuevo).
                var antes = db.AlqQrEscaneos.AsNoTracking()
                    .Where(e => e.ReservaId == g.Key.ReservaId && e.Accion == g.Key.Accion)
                    .OrderByDescending(e => e.CreatedAt).ThenByDescending(e => e.Id)
                    .Select(e => (int?)e.RepartidorId).FirstOrDefault();
                var nuevo = g.Where(e => e.State == EntityState.Added).Select(e => (int?)e.Entity.RepartidorId).LastOrDefault();
                if (nuevo == antes) continue;

                string texto;
                if (nuevo is null) texto = $"le sacó {etapa} a {Rep(antes!.Value)}";
                else
                {
                    texto = escaneo ? $"escaneó el QR y se cargó {etapa}"
                        : desde == "celu" && Rep(nuevo.Value) == quien ? $"se cargó {etapa}"
                        : $"asignó {etapa} a {Rep(nuevo.Value)}";
                    if (antes.HasValue) texto += $" · antes {(g.Key.Accion == "cargado_retiro" ? "lo" : "la")} tenía {Rep(antes.Value)}";
                }
                db.Set<AlqRepartoHistorial>().Add(new AlqRepartoHistorial
                {
                    ReservaId = g.Key.ReservaId, Quien = quien.Length > 100 ? quien[..100] : quien,
                    Desde = desde, Detalle = texto, CreatedAt = DateTime.UtcNow
                });
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[historial alquiler] no se pudo anotar: {ex.GetType().Name}: {ex.Message}");
        }
    }
}
