using Api.Data;
using Api.Models;
using Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Api.Controllers;

/// <summary>
/// 2026-11-30: ☁ Nube + 📤 Compartir.
/// - Nube: secciones (Programas, Para depósito…) con archivos que cualquiera logueado puede bajar.
///   Subir, borrar y armar secciones: solo admin / oficina.
/// - Compartir: la oficina le manda a uno o varios usuarios un archivo de la Nube, una venta o una
///   pantalla del sistema. Al otro le salta una tarjeta (la pide cada 20 s) y la oficina ve quién lo vio.
/// Archivos en el disco del FileStorageService, carpeta "Nube/{seccionId}/".
/// </summary>
[ApiController]
[Route("api/nube")]
[Authorize]
public class NubeController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly FileStorageService _storage;
    private const long MaxBytes = 2L * 1024 * 1024 * 1024; // 2 GB

    public NubeController(AppDbContext db, FileStorageService storage) { _db = db; _storage = storage; }

    private int? Yo()
    {
        var c = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
        return int.TryParse(c, out var id) ? id : null;
    }

    private static string NombreDe(User u)
    {
        var full = $"{u.FirstName} {u.LastName}".Trim();
        return string.IsNullOrWhiteSpace(full) ? u.Username : full;
    }

    /// <summary>admin u oficina: suben, borran, arman secciones y comparten.</summary>
    private async Task<bool> PuedeEditarAsync()
    {
        var uid = Yo();
        if (uid is null) return false;
        var u = await _db.Users.AsNoTracking().Include(x => x.RoleNav).FirstOrDefaultAsync(x => x.Id == uid);
        if (u is null) return false;
        var rol = u.RoleNav?.Name ?? u.Role;
        if (rol.Equals("admin", StringComparison.OrdinalIgnoreCase)) return true;
        return await _db.RolePermissions.AsNoTracking().AnyAsync(rp => rp.RoleId == u.RoleId && rp.MenuKey == "oficina");
    }

    // ───────────────────────── Nube: secciones ─────────────────────────
    public record SeccionDto(int Id, string Nombre, string? Emoji, int Orden, int Cantidad);
    public record NubeEstadoDto(bool PuedeEditar, List<SeccionDto> Secciones);

    [HttpGet("secciones")]
    public async Task<IActionResult> Secciones()
    {
        var cant = await _db.NubeArchivos.GroupBy(a => a.SeccionId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N);
        var secs = await _db.NubeSecciones.AsNoTracking().OrderBy(s => s.Orden).ThenBy(s => s.Id).ToListAsync();
        return Ok(new NubeEstadoDto(await PuedeEditarAsync(),
            secs.Select(s => new SeccionDto(s.Id, s.Nombre, s.Emoji, s.Orden, cant.TryGetValue(s.Id, out var n) ? n : 0)).ToList()));
    }

    public record SeccionReq(string Nombre, string? Emoji);

    [HttpPost("secciones")]
    public async Task<IActionResult> CrearSeccion([FromBody] SeccionReq r)
    {
        if (!await PuedeEditarAsync()) return Forbid();
        var nombre = (r.Nombre ?? "").Trim();
        if (nombre.Length == 0) return BadRequest(new { error = "Poné un nombre" });
        if (nombre.Length > 80) nombre = nombre[..80];
        var orden = (await _db.NubeSecciones.MaxAsync(s => (int?)s.Orden) ?? 0) + 1;
        var s = new NubeSeccion { Nombre = nombre, Emoji = LimpiarEmoji(r.Emoji), Orden = orden };
        _db.NubeSecciones.Add(s);
        await _db.SaveChangesAsync();
        return Ok(new SeccionDto(s.Id, s.Nombre, s.Emoji, s.Orden, 0));
    }

    [HttpPut("secciones/{id:int}")]
    public async Task<IActionResult> EditarSeccion(int id, [FromBody] SeccionReq r)
    {
        if (!await PuedeEditarAsync()) return Forbid();
        var s = await _db.NubeSecciones.FindAsync(id);
        if (s is null) return NotFound();
        var nombre = (r.Nombre ?? "").Trim();
        if (nombre.Length == 0) return BadRequest(new { error = "Poné un nombre" });
        s.Nombre = nombre.Length > 80 ? nombre[..80] : nombre;
        s.Emoji = LimpiarEmoji(r.Emoji);
        await _db.SaveChangesAsync();
        return Ok();
    }

    [HttpDelete("secciones/{id:int}")]
    public async Task<IActionResult> BorrarSeccion(int id)
    {
        if (!await PuedeEditarAsync()) return Forbid();
        var s = await _db.NubeSecciones.FindAsync(id);
        if (s is null) return NotFound();
        if (await _db.NubeArchivos.AnyAsync(a => a.SeccionId == id))
            return BadRequest(new { error = "La sección tiene archivos: borralos primero" });
        _db.NubeSecciones.Remove(s);
        await _db.SaveChangesAsync();
        return Ok();
    }

    private static string? LimpiarEmoji(string? e)
    {
        var t = (e ?? "").Trim();
        if (t.Length == 0) return null;
        return t.Length > 16 ? t[..16] : t;
    }

    // ───────────────────────── Nube: archivos ─────────────────────────
    public record ArchivoDto(int Id, int SeccionId, string Nombre, long Tamano, string? Nota, string? SubidoPor, DateTime SubidoAt, int Descargas);

    private static ArchivoDto Map(NubeArchivo a) =>
        new(a.Id, a.SeccionId, a.Nombre, a.Tamano, a.Nota, a.SubidoPor, DateTime.SpecifyKind(a.SubidoAt, DateTimeKind.Utc), a.Descargas);

    [HttpGet("archivos")]
    public async Task<IActionResult> Archivos([FromQuery] int seccionId)
    {
        var l = await _db.NubeArchivos.AsNoTracking().Where(a => a.SeccionId == seccionId)
            .OrderByDescending(a => a.SubidoAt).ToListAsync();
        return Ok(l.Select(Map).ToList());
    }

    [HttpPost("archivos")]
    [RequestSizeLimit(MaxBytes + 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxBytes + 1024 * 1024)]
    public async Task<IActionResult> Subir([FromForm] int seccionId, [FromForm] string? nota, [FromForm] string? por, IFormFile? archivo)
    {
        if (!await PuedeEditarAsync()) return Forbid();
        if (archivo is null || archivo.Length == 0) return BadRequest(new { error = "No llegó ningún archivo" });
        if (archivo.Length > MaxBytes) return BadRequest(new { error = "El archivo es muy grande (máximo 2 GB)" });
        if (!await _db.NubeSecciones.AnyAsync(s => s.Id == seccionId)) return BadRequest(new { error = "La sección no existe" });

        var nombre = Path.GetFileName((archivo.FileName ?? "").Replace('\\', '/'));
        if (string.IsNullOrWhiteSpace(nombre)) nombre = "archivo";
        if (nombre.Length > 200) nombre = nombre[^200..];
        // En disco con prefijo único (dos archivos con el mismo nombre no se pisan); se baja con el nombre original.
        var seguro = string.Concat(nombre.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
        var rel = $"Nube/{seccionId}/{Guid.NewGuid():N}_{seguro}";
        var full = _storage.ResolveSafe(rel);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        await using (var fs = System.IO.File.Create(full))
            await archivo.CopyToAsync(fs);

        var uid = Yo()!.Value;
        var u = await _db.Users.AsNoTracking().FirstAsync(x => x.Id == uid);
        var quien = string.IsNullOrWhiteSpace(por) ? NombreDe(u) : por.Trim();
        var a = new NubeArchivo
        {
            SeccionId = seccionId, Nombre = nombre, Archivo = rel, Tamano = archivo.Length,
            Nota = Recortar(nota, 1000), SubidoPor = Recortar(quien, 120), SubidoAt = DateTime.UtcNow
        };
        _db.NubeArchivos.Add(a);
        await _db.SaveChangesAsync();
        return Ok(Map(a));
    }

    public record NotaReq(string? Nota, string? Nombre, int? SeccionId);

    [HttpPut("archivos/{id:int}")]
    public async Task<IActionResult> EditarArchivo(int id, [FromBody] NotaReq r)
    {
        if (!await PuedeEditarAsync()) return Forbid();
        var a = await _db.NubeArchivos.FindAsync(id);
        if (a is null) return NotFound();
        a.Nota = Recortar(r.Nota, 1000);
        if (!string.IsNullOrWhiteSpace(r.Nombre)) a.Nombre = Recortar(r.Nombre.Trim(), 255)!;
        if (r.SeccionId is int sid && sid != a.SeccionId && await _db.NubeSecciones.AnyAsync(s => s.Id == sid))
            a.SeccionId = sid; // el archivo físico queda donde está: se lo encuentra por Archivo
        await _db.SaveChangesAsync();
        return Ok(Map(a));
    }

    [HttpDelete("archivos/{id:int}")]
    public async Task<IActionResult> BorrarArchivo(int id)
    {
        if (!await PuedeEditarAsync()) return Forbid();
        var a = await _db.NubeArchivos.FindAsync(id);
        if (a is null) return NotFound();
        try { var full = _storage.ResolveSafe(a.Archivo); if (System.IO.File.Exists(full)) System.IO.File.Delete(full); } catch { }
        _db.NubeArchivos.Remove(a);
        await _db.SaveChangesAsync();
        return Ok();
    }

    [HttpGet("archivos/{id:int}/bajar")]
    public async Task<IActionResult> Bajar(int id)
    {
        var a = await _db.NubeArchivos.FindAsync(id);
        if (a is null) return NotFound();
        string full;
        try { full = _storage.ResolveSafe(a.Archivo); } catch { return NotFound(); }
        if (!System.IO.File.Exists(full)) return NotFound(new { error = "El archivo ya no está" });
        a.Descargas++;
        await _db.SaveChangesAsync();
        return PhysicalFile(full, "application/octet-stream", a.Nombre, enableRangeProcessing: true);
    }

    /// <summary>30/11: para 🖨 Imprimir. Solo PDF y fotos se muestran en el navegador (nada de html/svg,
    /// que podría correr código); el resto baja igual que Descargar.</summary>
    [HttpGet("archivos/{id:int}/ver")]
    public async Task<IActionResult> Ver(int id)
    {
        var a = await _db.NubeArchivos.FindAsync(id);
        if (a is null) return NotFound();
        string full;
        try { full = _storage.ResolveSafe(a.Archivo); } catch { return NotFound(); }
        if (!System.IO.File.Exists(full)) return NotFound(new { error = "El archivo ya no está" });
        var tipo = Path.GetExtension(a.Nombre).ToLowerInvariant() switch
        {
            ".pdf" => "application/pdf", ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif", ".webp" => "image/webp", _ => null
        };
        a.Descargas++;
        await _db.SaveChangesAsync();
        if (tipo is null) return PhysicalFile(full, "application/octet-stream", a.Nombre, enableRangeProcessing: true);
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        Response.Headers["Content-Disposition"] = $"inline; filename*=UTF-8''{Uri.EscapeDataString(a.Nombre)}";
        return PhysicalFile(full, tipo, enableRangeProcessing: true);
    }

    private static string? Recortar(string? s, int max)
    {
        var t = (s ?? "").Trim();
        if (t.Length == 0) return null;
        return t.Length > max ? t[..max] : t;
    }

    // ───────────────────────── Compartir ─────────────────────────
    public record DestinatarioDto(int Id, string Nombre, bool EsDeposito);

    [HttpGet("destinatarios")]
    public async Task<IActionResult> Destinatarios()
    {
        var yo = Yo();
        var users = await _db.Users.AsNoTracking().Where(u => u.IsActive && u.Id != yo).OrderBy(u => u.Username).ToListAsync();
        var depoRoles = await _db.RolePermissions.AsNoTracking().GroupBy(rp => rp.RoleId)
            .Select(g => new { g.Key, Depo = g.Any(x => x.MenuKey == "deposito"), Ofi = g.Any(x => x.MenuKey == "oficina" || x.MenuKey == "cafe") })
            .ToDictionaryAsync(x => x.Key, x => x.Depo && !x.Ofi);
        return Ok(users
            .Where(u => !u.Username.StartsWith("PRUEBA", StringComparison.OrdinalIgnoreCase))
            .Select(u => new DestinatarioDto(u.Id, NombreDe(u), !string.Equals(u.Role, "admin", StringComparison.OrdinalIgnoreCase)
                                                                 && depoRoles.TryGetValue(u.RoleId, out var d) && d))
            .OrderByDescending(d => d.EsDeposito).ThenBy(d => d.Nombre).ToList());
    }

    public record CompartirReq(string Tipo, string? Titulo, string? Detalle, string? Url, int? ArchivoId, int? VentaId,
        string? Mensaje, bool Urgente, List<int> Para, string? DeNombre, string? Accion = null, int? Copias = null);

    [HttpPost("compartir")]
    public async Task<IActionResult> Compartir([FromBody] CompartirReq r)
    {
        if (!await PuedeEditarAsync()) return Forbid();
        var yo = Yo()!.Value;
        var para = (r.Para ?? new()).Distinct().Where(id => id != yo).ToList();
        para = await _db.Users.Where(u => para.Contains(u.Id) && u.IsActive).Select(u => u.Id).ToListAsync();
        if (para.Count == 0) return BadRequest(new { error = "Elegí a quién mandárselo" });

        var c = new Compartido
        {
            DeUserId = yo, Tipo = r.Tipo is "archivo" or "venta" ? r.Tipo : "pantalla",
            Mensaje = Recortar(r.Mensaje, 1000), Urgente = r.Urgente, CreatedAt = DateTime.UtcNow,
            Accion = r.Accion is "imprimir" or "instalar" ? r.Accion : "ver"
        };
        if (c.Accion == "imprimir") c.Copias = Math.Clamp(r.Copias ?? 1, 1, 99);
        var u = await _db.Users.AsNoTracking().FirstAsync(x => x.Id == yo);
        c.DeNombre = Recortar(r.DeNombre, 120) ?? NombreDe(u);

        switch (c.Tipo)
        {
            case "archivo":
                var a = r.ArchivoId is int aid ? await _db.NubeArchivos.AsNoTracking().FirstOrDefaultAsync(x => x.Id == aid) : null;
                if (a is null) return BadRequest(new { error = "El archivo no existe" });
                var sec = await _db.NubeSecciones.AsNoTracking().FirstOrDefaultAsync(s => s.Id == a.SeccionId);
                c.ArchivoId = a.Id;
                c.Titulo = Recortar(a.Nombre, 200)!;
                c.Detalle = Recortar($"{Tamano(a.Tamano)} · {sec?.Nombre ?? "Nube"}{(string.IsNullOrEmpty(a.Nota) ? "" : "\n" + a.Nota)}", 2000);
                c.Url = $"/api/nube/archivos/{a.Id}/bajar";
                break;
            case "venta":
                var v = r.VentaId is int vid
                    ? await _db.CafeVentas.AsNoTracking().Include(x => x.Items).FirstOrDefaultAsync(x => x.Id == vid) : null;
                if (v is null) return BadRequest(new { error = "La venta no existe" });
                c.VentaId = v.Id;
                c.Titulo = Recortar($"Venta {v.Numero}", 200)!;
                var cliente = v.ClienteNombreSnapshot ?? v.ClienteRazonSocialSnapshot ?? "Sin cliente";
                var entrega = v.Retira ? "Retira en local" : (v.ClienteDomicilioEntregaSnapshot ?? "");
                var items = string.Join(" · ", v.Items.Select(i =>
                    $"{i.Cantidad} × {i.ProductoNombreSnapshot}{(i.Categoria == "CAFE" && i.Formato != "UNIT" ? " " + FormatoTexto(i.Formato) : "")}"));
                c.Detalle = Recortar($"{cliente}{(entrega == "" ? "" : " · " + entrega)}\n{items}", 2000);
                c.Url = $"/deposito/plano?ventas={v.Id}";
                break;
            default:
                var url = (r.Url ?? "").Trim();
                if (!url.StartsWith('/') || url.StartsWith("//")) return BadRequest(new { error = "Pantalla inválida" });
                c.Url = Recortar(url, 500);
                c.Titulo = Recortar(r.Titulo, 200) ?? "Una pantalla del sistema";
                c.Detalle = Recortar(r.Detalle, 2000);
                break;
        }

        _db.Compartidos.Add(c);
        await _db.SaveChangesAsync();
        foreach (var pid in para) _db.CompartidosDestinos.Add(new CompartidoDestino { CompartidoId = c.Id, UserId = pid });
        await _db.SaveChangesAsync();
        return Ok(new { c.Id, Destinos = para.Count });
    }

    private static string FormatoTexto(string f) => f switch { "1KG" => "1 kg", "MEDIO" => "½ kg", "CUARTO" => "¼ kg", _ => f };

    private static string Tamano(long b) => b switch
    {
        >= 1024L * 1024 * 1024 => $"{b / 1024d / 1024 / 1024:0.#} GB",
        >= 1024L * 1024 => $"{b / 1024d / 1024:0.#} MB",
        >= 1024 => $"{b / 1024d:0} KB",
        _ => $"{b} bytes"
    };

    public record RecibidoDto(int Id, string DeNombre, string Tipo, string Titulo, string? Detalle, string? Url, int? ArchivoId,
        int? VentaId, string? Mensaje, bool Urgente, DateTime CreatedAt, DateTime? VistoAt,
        string Accion = "ver", int? Copias = null, DateTime? HechoAt = null);

    private IQueryable<RecibidoDto> RecibidosQuery(int yo, DateTime? sinVerDesde = null) =>
        from d in _db.CompartidosDestinos
        join c in _db.Compartidos on d.CompartidoId equals c.Id
        where d.UserId == yo && (sinVerDesde == null || (d.VistoAt == null && c.CreatedAt >= sinVerDesde))
        orderby c.CreatedAt descending
        select new RecibidoDto(c.Id, c.DeNombre, c.Tipo, c.Titulo, c.Detalle, c.Url, c.ArchivoId, c.VentaId, c.Mensaje, c.Urgente,
            c.CreatedAt, d.VistoAt, c.Accion, c.Copias, d.HechoAt);

    private static RecibidoDto Utc(RecibidoDto r) => r with
    {
        CreatedAt = DateTime.SpecifyKind(r.CreatedAt, DateTimeKind.Utc),
        VistoAt = r.VistoAt is DateTime v ? DateTime.SpecifyKind(v, DateTimeKind.Utc) : null,
        HechoAt = r.HechoAt is DateTime h ? DateTime.SpecifyKind(h, DateTimeKind.Utc) : null
    };

    /// <summary>30/11: lo que me mandaron para IMPRIMIR o INSTALAR y todavía no toqué ✓ Listo (últimos 30 días).
    /// Va arriba de "Pedidos para armar" del depósito, como una venta más.</summary>
    [HttpGet("compartir/parahacer")]
    public async Task<IActionResult> ParaHacer()
    {
        Response.Headers["Cache-Control"] = "no-store";
        var yo = Yo();
        if (yo is null) return Unauthorized();
        var desde = DateTime.UtcNow.AddDays(-30);
        var l = await (from d in _db.CompartidosDestinos
                       join c in _db.Compartidos on d.CompartidoId equals c.Id
                       where d.UserId == yo && d.HechoAt == null && c.Accion != "ver" && c.CreatedAt >= desde
                       orderby c.CreatedAt
                       select new RecibidoDto(c.Id, c.DeNombre, c.Tipo, c.Titulo, c.Detalle, c.Url, c.ArchivoId, c.VentaId,
                           c.Mensaje, c.Urgente, c.CreatedAt, d.VistoAt, c.Accion, c.Copias, d.HechoAt))
                      .Take(30).ToListAsync();
        return Ok(l.Select(Utc).ToList());
    }

    /// <summary>✓ Listo: lo saca de la lista. Si era para imprimir, con que uno lo imprima alcanza (se cierra
    /// para todos a los que se les mandó); si era para instalar, cada uno marca lo suyo (cada PC).</summary>
    [HttpPost("compartir/{id:int}/listo")]
    public async Task<IActionResult> Listo(int id, [FromBody] VistoReq? r)
    {
        var yo = Yo();
        if (yo is null) return Unauthorized();
        var c = await _db.Compartidos.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
        if (c is null) return NotFound();
        if (!await _db.CompartidosDestinos.AnyAsync(d => d.CompartidoId == id && d.UserId == yo)) return Forbid();
        var q = _db.CompartidosDestinos.Where(d => d.CompartidoId == id && d.HechoAt == null);
        if (c.Accion != "imprimir") q = q.Where(d => d.UserId == yo);
        var ahora = DateTime.UtcNow;
        var por = Recortar(r?.Por, 120);
        foreach (var d in await q.ToListAsync())
        {
            d.HechoAt = ahora; d.HechoPor = por;
            if (d.UserId == yo && d.VistoAt == null) { d.VistoAt = ahora; d.VistoPor = por; }
        }
        await _db.SaveChangesAsync();
        return Ok();
    }

    /// <summary>Lo que me mandaron y todavía no vi (últimos 7 días): la tarjeta que salta.</summary>
    [HttpGet("compartir/pendientes")]
    public async Task<IActionResult> Pendientes()
    {
        Response.Headers["Cache-Control"] = "no-store";
        var yo = Yo();
        if (yo is null) return Unauthorized();
        var desde = DateTime.UtcNow.AddDays(-7);
        var l = await RecibidosQuery(yo.Value, desde).Take(20).ToListAsync();
        return Ok(l.Select(Utc).Reverse().ToList()); // el más viejo primero
    }

    [HttpGet("compartir/conmigo")]
    public async Task<IActionResult> Conmigo()
    {
        var yo = Yo();
        if (yo is null) return Unauthorized();
        var l = await RecibidosQuery(yo.Value).Take(60).ToListAsync();
        return Ok(l.Select(Utc).ToList());
    }

    public record VistoReq(string? Por);

    [HttpPost("compartir/{id:int}/visto")]
    public async Task<IActionResult> Visto(int id, [FromBody] VistoReq? r)
    {
        var yo = Yo();
        if (yo is null) return Unauthorized();
        var ds = await _db.CompartidosDestinos.Where(d => d.CompartidoId == id && d.UserId == yo && d.VistoAt == null).ToListAsync();
        foreach (var d in ds) { d.VistoAt = DateTime.UtcNow; d.VistoPor = Recortar(r?.Por, 120); }
        await _db.SaveChangesAsync();
        return Ok();
    }

    public record DestinoEstadoDto(string Nombre, DateTime? VistoAt, string? VistoPor, DateTime? HechoAt = null, string? HechoPor = null);
    public record EnviadoDto(int Id, string DeNombre, string Tipo, string Titulo, string? Mensaje, bool Urgente, DateTime CreatedAt,
        List<DestinoEstadoDto> Destinos, string Accion = "ver", int? Copias = null);

    /// <summary>Lo que mandó la oficina (todos los admin/oficina lo ven) con quién lo vio y a qué hora.</summary>
    [HttpGet("compartir/enviados")]
    public async Task<IActionResult> Enviados()
    {
        if (!await PuedeEditarAsync()) return Forbid();
        var cs = await _db.Compartidos.AsNoTracking().OrderByDescending(c => c.CreatedAt).Take(60).ToListAsync();
        var ids = cs.Select(c => c.Id).ToList();
        var ds = await (from d in _db.CompartidosDestinos
                        join u in _db.Users on d.UserId equals u.Id
                        where ids.Contains(d.CompartidoId)
                        select new { d.CompartidoId, u.Username, u.FirstName, u.LastName, d.VistoAt, d.VistoPor, d.HechoAt, d.HechoPor }).ToListAsync();
        return Ok(cs.Select(c => new EnviadoDto(c.Id, c.DeNombre, c.Tipo, c.Titulo, c.Mensaje, c.Urgente,
            DateTime.SpecifyKind(c.CreatedAt, DateTimeKind.Utc),
            ds.Where(d => d.CompartidoId == c.Id).Select(d =>
            {
                var n = $"{d.FirstName} {d.LastName}".Trim();
                return new DestinoEstadoDto(n.Length == 0 ? d.Username : n,
                    d.VistoAt is DateTime v ? DateTime.SpecifyKind(v, DateTimeKind.Utc) : null, d.VistoPor,
                    d.HechoAt is DateTime h ? DateTime.SpecifyKind(h, DateTimeKind.Utc) : null, d.HechoPor);
            }).ToList(), c.Accion, c.Copias)).ToList());
    }
}
