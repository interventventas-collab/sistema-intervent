using System.Text.Json;
using Api.Data;
using Api.Models;
using Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Api.Controllers;

/// <summary>
/// 2026-11-29: Tienda web (frikaf.com.ar) manejada desde el sistema: precios automáticos, ajustes por
/// producto (ocultar / destacar / precio propio / oferta), 🔥 Remate, textos de la portada y colores.
/// GET /api/tienda/web es PÚBLICO: lo lee la web (Caddy manda /api/* de frikaf.com.ar a api-prod).
/// Todo lo demás es solo admin.
/// </summary>
[ApiController]
[Route("api/tienda")]
public class TiendaWebController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly TiendaWebService _svc;
    public TiendaWebController(AppDbContext db, TiendaWebService svc) { _db = db; _svc = svc; }
    private string Usuario => User.Identity?.Name ?? "?";

    /// <summary>Textos de la portada que se pueden cambiar. Vacío = queda el texto de siempre de la web.</summary>
    public static readonly string[] CamposPortada =
        { "eyebrow", "titulo", "texto", "foto", "recuadro", "franja", "b1t", "b1s", "b2t", "b2s", "b3t", "b3s" };
    public static readonly string[] Paletas = { "negro-amarillo", "cafe-crema", "verde-lima", "negro-naranja", "navidad" };
    private static string K(string campo) => "portada." + campo;
    private const string K_PALETA = "paleta";

    // ================= PÚBLICO =================

    [HttpGet("web")]
    [AllowAnonymous]
    public async Task<IActionResult> Web()
    {
        Response.Headers.CacheControl = "no-cache";
        var aj = await _svc.AjustesAsync(CamposPortada.Select(K).Append(K_PALETA));
        var portada = CamposPortada.Where(c => aj.ContainsKey(K(c))).ToDictionary(c => c, c => aj[K(c)]);

        var prods = await _db.TiendaProductos.AsNoTracking()
            .Select(t => new { id = t.ProductoId, o = t.Oculto, d = t.Destacado, p = t.PrecioPropio, of = t.Oferta })
            .ToListAsync();

        var hoy = PanoramaService.AhoraAr().Date;
        var rem = await _db.TiendaRemates.AsNoTracking()
            .Where(r => r.Visible && (r.Hasta == null || r.Hasta >= hoy))
            .OrderBy(r => r.Orden).ThenByDescending(r => r.Id).ToListAsync();
        var resueltos = await ResolverAsync(rem.SelectMany(r => TiendaWebService.PartirCodigos(r.Codigos)));
        var remate = rem.Select(r =>
        {
            var ps = TiendaWebService.PartirCodigos(r.Codigos).Select(c => resueltos.GetValueOrDefault(c.ToUpperInvariant())).Where(x => x is not null).ToList();
            if (ps.Count == 0) return null;
            return new
            {
                id = r.Id,
                titulo = string.IsNullOrWhiteSpace(r.Titulo) ? string.Join(" + ", ps.Select(p => p!.Nombre)) : r.Titulo,
                frase = r.Frase,
                precio = r.Precio,
                antes = r.PrecioAntes,
                quedan = r.Quedan,
                total = r.Total,
                hasta = r.Hasta?.ToString("yyyy-MM-dd"),
                fotos = Fotos(r.Fotos),
                prods = ps.Select(p => p!.Id).ToList(),
            };
        }).Where(x => x is not null).ToList();

        return Ok(new { paleta = aj.GetValueOrDefault(K_PALETA), portada, ajustes = prods, remate });
    }

    // ================= ADMIN: estado y precios =================

    [HttpGet("estado")]
    [Authorize(Roles = "admin")]
    public async Task<IActionResult> Estado()
    {
        var aj = await _svc.AjustesAsync(new[] { TiendaWebService.K_GENERADO, TiendaWebService.K_AUTO, TiendaWebService.K_RESUMEN, K_PALETA }
            .Concat(CamposPortada.Select(K)));
        int total = 0, sinPrecio = 0;
        if (aj.TryGetValue(TiendaWebService.K_RESUMEN, out var res))
        {
            try { using var d = JsonDocument.Parse(res); total = d.RootElement.GetProperty("total").GetInt32(); sinPrecio = d.RootElement.GetProperty("sinPrecio").GetInt32(); } catch { }
        }
        if (total == 0)
        {
            var cat = await TiendaWebService.LeerCatalogoAsync();
            total = cat.Count; sinPrecio = cat.Count(p => p.p is null);
        }
        return Ok(new
        {
            generado = aj.GetValueOrDefault(TiendaWebService.K_GENERADO) ?? "2026-09-29 08:29",
            auto = aj.GetValueOrDefault(TiendaWebService.K_AUTO) != "0",
            total, sinPrecio,
            paleta = aj.GetValueOrDefault(K_PALETA) ?? "negro-amarillo",
            portada = CamposPortada.ToDictionary(c => c, c => aj.GetValueOrDefault(K(c)) ?? ""),
        });
    }

    [HttpPost("actualizar")]
    [Authorize(Roles = "admin")]
    public async Task<IActionResult> Actualizar(CancellationToken ct)
    {
        try { return Ok(await _svc.GenerarAsync(Usuario, ct)); }
        catch (Exception ex) { return BadRequest(new { error = "No se pudieron actualizar los precios: " + ex.Message }); }
    }

    public record AutoReq(bool Activo);
    [HttpPut("auto")]
    [Authorize(Roles = "admin")]
    public async Task<IActionResult> Auto([FromBody] AutoReq r)
    {
        await _svc.GuardarAjusteAsync(TiendaWebService.K_AUTO, r.Activo ? "1" : "0", Usuario);
        await _db.SaveChangesAsync();
        return Ok();
    }

    [HttpGet("productos")]
    [Authorize(Roles = "admin")]
    public async Task<IActionResult> Productos()
    {
        var cat = await TiendaWebService.LeerCatalogoAsync();
        var det = (await _svc.DetalleAsync()).ToDictionary(d => d.id);
        var aj = await _db.TiendaProductos.AsNoTracking().ToDictionaryAsync(t => t.ProductoId);
        var ivas = await IvasAsync();
        return Ok(cat.Select(p =>
        {
            det.TryGetValue(p.id, out var d); aj.TryGetValue(p.id, out var a);
            return new
            {
                p.id, p.sku, p.n, p.m, p.img, p.p, p.v,
                origen = d?.o, cc = d?.cc, iva = ivas.GetValueOrDefault(p.id, 21m),
                oculto = a?.Oculto ?? false, destacado = a?.Destacado ?? false,
                precioPropio = a?.PrecioPropio, oferta = a?.Oferta ?? false,
            };
        }).OrderByDescending(x => x.v));
    }

    public record ProductoReq(bool Oculto, bool Destacado, decimal? PrecioPropio, bool Oferta);
    [HttpPut("productos/{id:int}")]
    [Authorize(Roles = "admin")]
    public async Task<IActionResult> GuardarProducto(int id, [FromBody] ProductoReq r)
    {
        if (r.PrecioPropio is <= 0) return BadRequest(new { error = "El precio tiene que ser mayor a cero" });
        var t = await _db.TiendaProductos.FindAsync(id);
        var vacio = !r.Oculto && !r.Destacado && r.PrecioPropio is null && !r.Oferta;
        if (vacio) { if (t is not null) _db.TiendaProductos.Remove(t); }
        else
        {
            if (t is null) { t = new TiendaProducto { ProductoId = id }; _db.TiendaProductos.Add(t); }
            t.Oculto = r.Oculto; t.Destacado = r.Destacado; t.PrecioPropio = r.PrecioPropio;
            t.Oferta = r.Oferta && r.PrecioPropio is not null; t.UpdatedAt = DateTime.UtcNow; t.Por = Usuario;
        }
        await _db.SaveChangesAsync();
        return Ok();
    }

    // ================= ADMIN: portada y colores =================

    [HttpPut("portada")]
    [Authorize(Roles = "admin")]
    public async Task<IActionResult> Portada([FromBody] Dictionary<string, string?> r)
    {
        foreach (var c in CamposPortada)
            if (r.TryGetValue(c, out var v)) await _svc.GuardarAjusteAsync(K(c), v?.Trim(), Usuario);
        if (r.TryGetValue("paleta", out var pal))
        {
            if (pal is not null && !Paletas.Contains(pal)) return BadRequest(new { error = "Combinación de colores desconocida" });
            await _svc.GuardarAjusteAsync(K_PALETA, pal == "negro-amarillo" ? null : pal, Usuario);
        }
        await _db.SaveChangesAsync();
        return Ok();
    }

    // ================= ADMIN: remate =================

    [HttpGet("buscar")]
    [Authorize(Roles = "admin")]
    public async Task<IActionResult> Buscar([FromQuery] string? q)
    {
        q = (q ?? "").Trim().ToLowerInvariant();
        if (q.Length < 2) return Ok(Array.Empty<object>());
        var ws = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var cat = await TiendaWebService.LeerCatalogoAsync();
        var det = (await _svc.DetalleAsync()).ToDictionary(d => d.id);
        var ivas = await IvasAsync();
        var res = cat.Where(p => p.sku.ToLowerInvariant() == q || ws.All(w => (p.n + " " + p.m + " " + p.sku).ToLowerInvariant().Contains(w)))
            .OrderByDescending(p => p.sku.ToLowerInvariant() == q).ThenByDescending(p => p.v).Take(15)
            .Select(p => new { p.id, p.sku, p.n, p.m, p.img, p.p, cc = det.GetValueOrDefault(p.id)?.cc, iva = ivas.GetValueOrDefault(p.id, 21m) });
        return Ok(res);
    }

    [HttpGet("remate")]
    [Authorize(Roles = "admin")]
    public async Task<IActionResult> Remates()
    {
        var rem = await _db.TiendaRemates.AsNoTracking().OrderBy(r => r.Orden).ThenByDescending(r => r.Id).ToListAsync();
        var res = await ResolverAsync(rem.SelectMany(r => TiendaWebService.PartirCodigos(r.Codigos)));
        var cat = (await TiendaWebService.LeerCatalogoAsync()).ToDictionary(p => p.id);
        var det = (await _svc.DetalleAsync()).ToDictionary(d => d.id);
        var hoy = PanoramaService.AhoraAr().Date;
        var ivas = await IvasAsync();
        return Ok(rem.Select(r =>
        {
            var cods = TiendaWebService.PartirCodigos(r.Codigos);
            var ps = cods.Select(c => res.GetValueOrDefault(c.ToUpperInvariant())).Where(x => x is not null).Select(x => new
            {
                x!.Id, sku = x.Sku, n = x.Nombre,
                img = cat.GetValueOrDefault(x.Id)?.img, p = cat.GetValueOrDefault(x.Id)?.p, cc = det.GetValueOrDefault(x.Id)?.cc,
                iva = ivas.GetValueOrDefault(x.Id, 21m),
            }).ToList();
            return new
            {
                r.Id, r.Codigos, r.Titulo, r.Frase, r.Precio, r.PrecioAntes, r.Quedan, r.Total,
                hasta = r.Hasta?.ToString("yyyy-MM-dd"), r.Visible, fotos = Fotos(r.Fotos), r.Orden,
                vencido = r.Hasta != null && r.Hasta < hoy,
                prods = ps,
                faltan = cods.Where(c => !res.ContainsKey(c.ToUpperInvariant())).ToList(),
            };
        }));
    }

    public record RemateReq(string Codigos, string? Titulo, string? Frase, decimal Precio, decimal? PrecioAntes,
        int? Quedan, int? Total, DateTime? Hasta, bool Visible, List<string>? Fotos);

    [HttpPost("remate")]
    [Authorize(Roles = "admin")]
    public Task<IActionResult> CrearRemate([FromBody] RemateReq r) => GuardarRemate(null, r);

    [HttpPut("remate/{id:int}")]
    [Authorize(Roles = "admin")]
    public Task<IActionResult> EditarRemate(int id, [FromBody] RemateReq r) => GuardarRemate(id, r);

    private async Task<IActionResult> GuardarRemate(int? id, RemateReq r)
    {
        var cods = TiendaWebService.PartirCodigos(r.Codigos);
        if (cods.Count == 0) return BadRequest(new { error = "Poné al menos un código de producto" });
        var res = await ResolverAsync(cods);
        var faltan = cods.Where(c => !res.ContainsKey(c.ToUpperInvariant())).ToList();
        if (faltan.Count > 0) return BadRequest(new { error = "No encuentro " + (faltan.Count == 1 ? "el código " : "los códigos ") + string.Join(", ", faltan) });
        if (r.Precio <= 0) return BadRequest(new { error = "Poné el precio de remate" });
        if (r.Quedan is < 0 || r.Total is < 0) return BadRequest(new { error = "Las unidades no pueden ser negativas" });

        TiendaRemate t;
        if (id is null)
        {
            t = new TiendaRemate { Por = Usuario, Orden = 0 };
            _db.TiendaRemates.Add(t);
        }
        else
        {
            t = await _db.TiendaRemates.FindAsync(id.Value) ?? throw new KeyNotFoundException();
        }
        t.Codigos = string.Join(", ", cods.Select(c => res[c.ToUpperInvariant()].Sku ?? c));
        t.Titulo = string.IsNullOrWhiteSpace(r.Titulo) ? null : r.Titulo.Trim();
        t.Frase = string.IsNullOrWhiteSpace(r.Frase) ? null : r.Frase.Trim();
        t.Precio = r.Precio; t.PrecioAntes = r.PrecioAntes is > 0 ? r.PrecioAntes : null;
        t.Quedan = r.Quedan;
        t.Total = r.Total ?? (id is null ? r.Quedan : t.Total);
        if (t.Total is not null && t.Quedan is not null && t.Quedan > t.Total) t.Total = t.Quedan;
        t.Hasta = r.Hasta?.Date; t.Visible = r.Visible;
        var fotos = (r.Fotos ?? new()).Select(f => f.Trim()).Where(f => f.Length > 0).ToList();
        t.Fotos = fotos.Count == 0 ? null : string.Join("\n", fotos);
        t.UpdatedAt = DateTime.UtcNow; t.Por = Usuario;
        await _db.SaveChangesAsync();
        return Ok(new { t.Id });
    }

    [HttpDelete("remate/{id:int}")]
    [Authorize(Roles = "admin")]
    public async Task<IActionResult> BorrarRemate(int id)
    {
        var t = await _db.TiendaRemates.FindAsync(id);
        if (t is null) return NotFound();
        _db.TiendaRemates.Remove(t);
        await _db.SaveChangesAsync();
        return Ok();
    }

    // ================= helpers =================

    public record ProdMin(int Id, string? Sku, string Nombre);

    /// <summary>Código (SKU, o código de barras si no hay SKU igual) → producto activo. Clave en mayúsculas.</summary>
    private async Task<Dictionary<string, ProdMin>> ResolverAsync(IEnumerable<string> codigos)
    {
        var cs = codigos.Select(c => c.Trim()).Where(c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var dict = new Dictionary<string, ProdMin>();
        if (cs.Count == 0) return dict;
        var rows = await _db.CafeProductos.AsNoTracking()
            .Where(p => p.IsActive && ((p.Sku != null && cs.Contains(p.Sku)) || (p.Barcode != null && cs.Contains(p.Barcode))))
            .Select(p => new { p.Id, p.Sku, p.Barcode, p.Nombre }).ToListAsync();
        foreach (var c in cs)
        {
            var x = rows.FirstOrDefault(p => string.Equals(p.Sku, c, StringComparison.OrdinalIgnoreCase))
                    ?? rows.FirstOrDefault(p => string.Equals(p.Barcode, c, StringComparison.OrdinalIgnoreCase));
            if (x is not null) dict[c.ToUpperInvariant()] = new ProdMin(x.Id, x.Sku, TiendaWebService.Lindo(x.Nombre));
        }
        return dict;
    }

    /// <summary>IVA de cada producto (21 si no tiene), para que el dueño pueda escribir precios sin IVA.</summary>
    private async Task<Dictionary<int, decimal>> IvasAsync() =>
        await _db.CafeProductos.AsNoTracking().Select(p => new { p.Id, p.IvaPct })
            .ToDictionaryAsync(p => p.Id, p => p.IvaPct > 0 ? p.IvaPct : 21m);

    private static List<string> Fotos(string? s) =>
        (s ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
}
