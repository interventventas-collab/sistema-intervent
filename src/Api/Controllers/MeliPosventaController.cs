using Api.Data;
using Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Api.Controllers;

/// <summary>2026-12-31: Posventa MeLi (ver MeliPosventaService). Solo avisa; se responde en MercadoLibre. Fechas en UTC.</summary>
[ApiController]
[Route("api/meli/posventa")]
[Authorize]
public class MeliPosventaController(AppDbContext db, MeliPosventaService svc) : ControllerBase
{
    /// <param name="Tipo">RECLAMO | MENSAJE | DEVOLUCION</param>
    /// <param name="VentaDia">dd/MM, hora argentina.</param>
    public record FilaDto(int Id, string Tipo, string Cuenta, string Texto, string? Situacion, bool NosToca, string? Responsable,
        DateTime Desde, DateTime? VenceAt, string? Producto, string? Foto, string? Comprador, string? VentaDia, string? Url);
    public record CuentaDto(string Nombre, DateTime? LeidaAt, string? Error);
    public record PosventaDto(List<FilaDto> Filas, List<CuentaDto> Cuentas);
    public record DescartarRequest(bool Descartar);

    [HttpGet]
    public async Task<PosventaDto> Get(CancellationToken ct)
    {
        var cuentas = await db.MeliAccounts.AsNoTracking().OrderBy(a => a.Id).Select(a => new { a.Id, a.Nickname }).ToListAsync(ct);
        var nombre = cuentas.ToDictionary(c => c.Id, c => c.Nickname.Replace("TIENDA ", ""));
        var casos = await db.MeliPosventas.AsNoTracking()
            .Where(x => x.Abierto && (x.DescartadoHasta == null || x.UltimoAt > x.DescartadoHasta)).ToListAsync(ct);
        var vueltas = await db.MeliDevoluciones.AsNoTracking()
            .Where(d => d.Estado == "POR_RECIBIR" && (d.VueltaSalioAt != null || d.VueltaLlegoAt != null)).ToListAsync(ct);

        var claves = casos.Where(c => c.VentaId != null).Select(c => c.VentaId!.Value).Distinct().ToList();
        var ventas = await db.MeliOrders.AsNoTracking()
            .Where(o => claves.Contains(o.MeliOrderId) || (o.PackId != null && claves.Contains(o.PackId.Value)))
            .Select(o => new { o.MeliOrderId, o.PackId, o.ItemId, o.ItemTitle, o.BuyerNickname, o.DateCreated }).ToListAsync(ct);
        var items = ventas.Select(v => v.ItemId).Concat(vueltas.Select(v => v.ItemId)).Distinct().ToList();
        var fotos = (await db.MeliItems.AsNoTracking().Where(i => items.Contains(i.MeliItemId) && i.Thumbnail != null)
            .Select(i => new { i.MeliItemId, i.Thumbnail }).ToListAsync(ct))
            .GroupBy(i => i.MeliItemId).ToDictionary(g => g.Key, g => g.First().Thumbnail!.Replace("http://", "https://"));

        var filas = new List<FilaDto>();
        foreach (var c in casos)
        {
            var vs = ventas.Where(v => c.VentaId != null && (v.MeliOrderId == c.VentaId || v.PackId == c.VentaId)).ToList();
            var v = vs.FirstOrDefault();
            var titulos = vs.Select(x => x.ItemTitle).Distinct().Count();
            var link = v?.PackId ?? c.VentaId;
            filas.Add(new(c.Id, c.Tipo, nombre.GetValueOrDefault(c.MeliAccountId, "?"), c.Texto, c.Situacion, c.NosToca, c.Responsable,
                c.Desde, c.VenceAt, v is null ? null : titulos > 1 ? $"{v.ItemTitle} y {titulos - 1} más" : v.ItemTitle,
                v is null ? null : fotos.GetValueOrDefault(v.ItemId), v?.BuyerNickname, v?.DateCreated.ToString("dd/MM"),
                link is null ? null : $"https://vendedores.mercadolibre.com.ar/ventas/{link}/detalle"));
        }
        // La que ya está arriba como reclamo no se repite abajo.
        var enReclamo = casos.Where(c => c.Tipo == "RECLAMO").Select(c => c.VentaId).ToHashSet();
        foreach (var d in vueltas.Where(d => !enReclamo.Contains(d.MeliOrderId)))
            filas.Add(new(d.Id, "DEVOLUCION", nombre.GetValueOrDefault(d.MeliAccountId, "?"),
                d.VueltaLlegoAt != null ? "Ya llegó: falta revisarla" : "En camino al depósito", d.ReasonTexto, false, null,
                d.VueltaLlegoAt ?? d.VueltaSalioAt!.Value, null, d.ItemTitle, fotos.GetValueOrDefault(d.ItemId), d.BuyerNickname,
                d.VentaFecha.ToString("dd/MM"), "/stock/devoluciones"));

        return new(filas, cuentas.Select(c =>
        {
            var e = MeliPosventaService.Cuentas.GetValueOrDefault(c.Id);
            return new CuentaDto(nombre[c.Id], e?.LeidaAt, e?.Error);
        }).ToList());
    }

    [HttpPost("actualizar")]
    public async Task<PosventaDto> Actualizar(CancellationToken ct)
    {
        await svc.SincronizarAsync(ct);
        return await Get(ct);
    }

    /// <summary>"No hace falta responder" (un "gracias", por ejemplo). Si el comprador vuelve a escribir, aparece otra vez.</summary>
    [HttpPost("{id:int}/descartar")]
    public async Task<IActionResult> Descartar(int id, DescartarRequest req, CancellationToken ct)
    {
        var f = await db.MeliPosventas.FirstOrDefaultAsync(x => x.Id == id && x.Tipo == "MENSAJE", ct);
        if (f is null) return NotFound(new { error = "Ese mensaje ya no está en la lista" });
        f.DescartadoHasta = req.Descartar ? f.UltimoAt ?? DateTime.UtcNow : null;
        f.DescartadoPor = req.Descartar ? User.Identity?.Name : null;
        f.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return Ok(new { ok = true });
    }
}
