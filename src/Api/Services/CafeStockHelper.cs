using Api.Data;
using Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Api.Services;

/// <summary>
/// Helper centralizado para mantener consistencia entre las dos tablas de stock:
///   - Cafe_Productos.StockUnidades / StockGramos (vista "general")
///   - Cafe_StockPorDeposito (vista por depósito, una fila por (producto, depósito))
///
/// Hoy (2026-05-25) hay un bug que el StockPorDeposito se desincroniza con el general
/// cuando algunas operaciones (venta, anular, stock móvil, sync MeLi) tocan solo el general.
/// Este helper es un parche para que todos los puntos puedan sincronizar las dos tablas
/// llamando a un solo método. Un refactor más profundo (servicio único de stock) queda
/// pendiente.
/// </summary>
public static class CafeStockHelper
{
    /// <summary>2026-12-22: cambia stock "tomando turno". Bloquea las filas de los productos, relee el stock
    /// REAL de la base, ejecuta el cambio y guarda, todo en una transacción. Si dos ventas del mismo producto
    /// entran juntas, la segunda espera a la primera y descuenta sobre el número ya actualizado.
    /// (Antes las dos leían el mismo stock y una pisaba a la otra: 21/12, 3 ventas de 6 cajas descontaron 12.)
    /// El cambio puede ejecutarse más de una vez si la base pide reintentar: no contar cosas adentro.</summary>
    public static async Task CambiarStockEnTurnoAsync(AppDbContext db, IEnumerable<CafeProducto> productos,
        Func<Task> cambio, CancellationToken ct = default)
    {
        // Siempre en el mismo orden, para que dos ventas con los mismos productos no se traben entre sí.
        var prods = productos.GroupBy(p => p.Id).Select(g => g.First()).OrderBy(p => p.Id).ToList();
        try
        {
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                DescartarCambiosDeStock(db);   // si es un reintento, no arrastrar lo del intento anterior
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                foreach (var p in prods)
                {
                    await db.Database.ExecuteSqlInterpolatedAsync(
                        $"SELECT Id FROM Cafe_Productos WITH (UPDLOCK, ROWLOCK) WHERE Id = {p.Id}", ct);
                    await db.Entry(p).ReloadAsync(ct);
                    foreach (var dep in db.ChangeTracker.Entries<CafeStockPorDeposito>().Where(e => e.Entity.ProductoId == p.Id).ToList())
                        await dep.ReloadAsync(ct);
                }
                await cambio();
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            });
        }
        catch
        {
            DescartarCambiosDeStock(db);       // que un cambio fallido no se cuele en el próximo guardado
            throw;
        }
    }

    private static void DescartarCambiosDeStock(AppDbContext db)
    {
        foreach (var e in db.ChangeTracker.Entries()
                     .Where(e => e.Entity is CafeProducto or CafeStockPorDeposito or StockMovimiento).ToList())
        {
            if (e.State == EntityState.Added) e.State = EntityState.Detached;
            else if (e.State == EntityState.Modified)
            {
                e.CurrentValues.SetValues(e.OriginalValues);
                e.State = EntityState.Unchanged;
            }
        }
    }

    /// <summary>Sincroniza Cafe_StockPorDeposito[producto, depDefault] con los valores actuales
    /// de Cafe_Productos.StockUnidades / StockGramos. Si no existe la fila, la crea.
    /// El caller es responsable de llamar SaveChangesAsync después.
    ///
    /// IMPORTANTE: este patch asume modelo "1 depósito default". Cuando el sistema soporte
    /// multi-depósito real, hay que rediseñar (probablemente con servicio unificado).</summary>
    public static async Task SyncStockPorDepositoAsync(AppDbContext db, CafeProducto prod, CancellationToken ct = default)
    {
        if (prod is null) return;
        // Tomar depósito default (IsDefault + IsActive). Fallback al primero por Id.
        var depId = await db.CafeDepositos
            .Where(d => d.IsDefault && d.IsActive)
            .Select(d => (int?)d.Id)
            .FirstOrDefaultAsync(ct);
        depId ??= await db.CafeDepositos.OrderBy(d => d.Id).Select(d => (int?)d.Id).FirstOrDefaultAsync(ct);
        if (!depId.HasValue) return; // no hay depósitos creados

        var spd = await db.CafeStockPorDeposito
            .FirstOrDefaultAsync(s => s.ProductoId == prod.Id && s.DepositoId == depId.Value, ct);
        var now = DateTime.UtcNow;
        if (spd is null)
        {
            db.CafeStockPorDeposito.Add(new CafeStockPorDeposito
            {
                ProductoId = prod.Id,
                DepositoId = depId.Value,
                StockUnidades = prod.StockUnidades,
                StockGramos = prod.StockGramos,
                UpdatedAt = now
            });
        }
        else
        {
            spd.StockUnidades = prod.StockUnidades;
            spd.StockGramos = prod.StockGramos;
            spd.UpdatedAt = now;
        }
    }

    /// <summary>Versión bulk para sincronizar muchos productos a la vez (ej. después de procesar
    /// una venta con varios items). Más eficiente que llamar el método singular en un loop.</summary>
    public static async Task SyncStockPorDepositoBulkAsync(AppDbContext db, IEnumerable<CafeProducto> prods, CancellationToken ct = default)
    {
        foreach (var p in prods)
        {
            if (p is null) continue;
            await SyncStockPorDepositoAsync(db, p, ct);
        }
    }
}
