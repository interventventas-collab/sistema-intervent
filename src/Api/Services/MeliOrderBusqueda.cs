using Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Api.Services;

/// <summary>30/12/2026: buscador de Órdenes. Por usuario o por número (el de la orden o el de venta/paquete que
/// muestra MercadoLibre), sin límite de fechas. Trae el paquete entero. Tope: las 300 más nuevas.</summary>
public static class MeliOrderBusqueda
{
    public static async Task<List<long>> IdsAsync(AppDbContext db, string buscar, CancellationToken ct = default)
    {
        var q = buscar.Trim().TrimStart('#').Trim();
        if (q.Length < 3) return new();
        var consulta = db.MeliOrders.AsNoTracking();
        consulta = q.All(char.IsDigit)
            ? consulta.Where(o => o.BuyerNickname.Contains(q) || o.MeliOrderId.ToString().Contains(q)
                || (o.PackId != null && o.PackId.Value.ToString().Contains(q)))
            : consulta.Where(o => o.BuyerNickname.Contains(q));
        var halladas = await consulta.OrderByDescending(o => o.DateCreated).Take(300)
            .Select(o => new { o.MeliOrderId, o.PackId }).ToListAsync(ct);
        var packs = halladas.Where(x => x.PackId != null).Select(x => x.PackId!.Value).Distinct().ToList();
        var delPack = await db.MeliOrders.AsNoTracking().Where(o => o.PackId != null && packs.Contains(o.PackId.Value))
            .Select(o => o.MeliOrderId).ToListAsync(ct);
        return halladas.Select(x => x.MeliOrderId).Concat(delPack).Distinct().ToList();
    }
}
