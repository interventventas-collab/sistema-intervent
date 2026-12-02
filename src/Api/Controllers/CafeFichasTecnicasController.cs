using Api.Data;
using Api.Models;
using Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace Api.Controllers;

/// <summary>
/// 2026-10-30: fichas técnicas de café. Una ficha por café (o suelta, sin producto), con fotos del
/// café y de la etiqueta, datos de origen, rueda de sabores, balance y, en los blends, cada parte
/// con sus propios datos. La pantalla /cafe/fichas-tecnicas y la ficha del producto usan esto mismo.
/// </summary>
[ApiController]
[Route("api/cafe/fichas-tecnicas")]
[Authorize]
public class CafeFichasTecnicasController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly CafeFichaTecnicaPdfService _pdf;
    public CafeFichasTecnicasController(AppDbContext db, CafeFichaTecnicaPdfService pdf) { _db = db; _pdf = pdf; }

    // Mismo lugar que las fotos propias de productos: así las sirve /api/public/producto-foto/img/.
    public const string FotosDir = "/data/files/producto-fotos";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public record ComponenteDto(string? Pais, decimal? Pct, string? Region, string? Variedad,
        string? Proceso, string? Finca, string? Altura, string? Malla = null);

    public record FichaTecnicaDto(
        int Id, int? CafeProductoId, string? ProductoNombre, string? ProductoSku,
        string Nombre, string Tipo, string? Especie, string? Perfil,
        string? Pais, string? Region, string? Finca, string? Altura, string? Variedad, string? Proceso,
        string? Tueste, string? IdealPara, string? Puntaje,
        string? Descripcion, string? FraganciaAroma, string? Sabor, string? Retrogusto,
        List<string> Rueda, decimal? Cuerpo, decimal? Acidez, decimal? Dulzor,
        List<ComponenteDto> Componentes, List<string> NoAplica,
        string? FotoCafeUrl, string? FotoEtiquetaUrl, string? UpdatedBy, DateTime UpdatedAt,
        string? FotoEmpaqueUrl, bool ContieneAzucar, int? Intensidad, List<string> Sabores, string? Malla);

    public record GuardarFichaRequest(
        int? CafeProductoId, string? Nombre, string? Tipo, string? Especie, string? Perfil,
        string? Pais, string? Region, string? Finca, string? Altura, string? Variedad, string? Proceso,
        string? Tueste, string? IdealPara, string? Puntaje,
        string? Descripcion, string? FraganciaAroma, string? Sabor, string? Retrogusto,
        List<string>? Rueda, decimal? Cuerpo, decimal? Acidez, decimal? Dulzor,
        List<ComponenteDto>? Componentes, List<string>? NoAplica, bool ContieneAzucar = false, int? Intensidad = null,
        List<string>? Sabores = null, string? Malla = null);

    public record CrearFichaRequest(int? CafeProductoId, string? Nombre, int? DuplicarDeId);

    public record ProductoCafeDto(int Id, string Nombre, string? Sku, int? FichaId);

    private static string? Img(string? archivo) =>
        string.IsNullOrEmpty(archivo) ? null : $"/api/public/producto-foto/img/{archivo}";

    private static List<string> Lista(string? csv) =>
        string.IsNullOrWhiteSpace(csv) ? new() : csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    /// <summary>Sabores marcados de una ficha: ["cacao:Avellana", ...] (familia:sabor).</summary>
    public static List<string> LeerSabores(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new();
        try { return JsonSerializer.Deserialize<List<string>>(json, Json) ?? new(); }
        catch { return new(); }
    }

    public static List<ComponenteDto> LeerComponentes(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new();
        try { return JsonSerializer.Deserialize<List<ComponenteDto>>(json, Json) ?? new(); }
        catch { return new(); }
    }

    /// <summary>2026-12-02 ficha corta: un blend se completa igual que un origen (sin partes). Si la ficha
    /// todavía tiene los datos en las partes viejas y no en la ficha, se juntan acá ("Brasil y Colombia").
    /// Las partes quedan guardadas tal cual (ComponentesJson no se borra).</summary>
    public static (string? Pais, string? Region, string? Altura, string? Proceso, string? Malla, string? Variedad) Origen(CafeFichaTecnica f)
    {
        var partes = LeerComponentes(f.ComponentesJson);
        string? Juntar(Func<ComponenteDto, string?> sel)
        {
            var v = partes.Select(sel).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return v.Count == 0 ? null : v.Count == 1 ? v[0] : string.Join(", ", v.Take(v.Count - 1)) + " y " + v[^1];
        }
        string? Primero(Func<ComponenteDto, string?> sel) => partes.Select(sel).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x))?.Trim();
        string? Uno(Func<ComponenteDto, string?> sel)
        {
            var v = partes.Select(sel).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return v.Count == 1 ? v[0] : null; // procesos distintos: no se inventa uno
        }
        static string? N(string? x) => string.IsNullOrWhiteSpace(x) ? null : x;
        return (N(f.Pais) ?? Juntar(c => c.Pais), N(f.Region) ?? Juntar(c => c.Region), N(f.Altura) ?? Primero(c => c.Altura),
                N(f.Proceso) ?? Uno(c => c.Proceso), N(f.Malla) ?? Primero(c => c.Malla), N(f.Variedad) ?? Juntar(c => c.Variedad));
    }

    private static FichaTecnicaDto ToDto(CafeFichaTecnica f, CafeProducto? p)
    {
        var o = Origen(f);
        return new(
        f.Id, f.CafeProductoId, p?.Nombre, p?.Sku,
        f.Nombre, f.Tipo, f.Especie, f.Perfil,
        o.Pais, o.Region, f.Finca, o.Altura, o.Variedad, o.Proceso,
        f.Tueste, f.IdealPara, f.Puntaje,
        f.Descripcion, f.FraganciaAroma, f.Sabor, f.Retrogusto,
        Lista(f.Rueda), f.Cuerpo, f.Acidez, f.Dulzor,
        LeerComponentes(f.ComponentesJson), Lista(f.NoAplica),
        Img(f.FotoCafeArchivo), Img(f.FotoEtiquetaArchivo), f.UpdatedBy, f.UpdatedAt,
        Img(f.FotoEmpaqueArchivo), f.ContieneAzucar, f.Intensidad, LeerSabores(f.Sabores), o.Malla);
    }

    private async Task<FichaTecnicaDto> DtoAsync(CafeFichaTecnica f)
    {
        var p = f.CafeProductoId is int pid ? await _db.CafeProductos.AsNoTracking().FirstOrDefaultAsync(x => x.Id == pid) : null;
        return ToDto(f, p);
    }

    /// <summary>Todas las fichas activas, ordenadas por nombre.</summary>
    [HttpGet]
    public async Task<IActionResult> Listar()
    {
        var fichas = await _db.CafeFichasTecnicas.AsNoTracking().Where(f => f.IsActive).OrderBy(f => f.Nombre).ToListAsync();
        var ids = fichas.Where(f => f.CafeProductoId.HasValue).Select(f => f.CafeProductoId!.Value).ToList();
        var prods = await _db.CafeProductos.AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id);
        return Ok(fichas.Select(f => ToDto(f, f.CafeProductoId is int pid && prods.TryGetValue(pid, out var p) ? p : null)));
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Obtener(int id)
    {
        var f = await _db.CafeFichasTecnicas.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.IsActive);
        return f is null ? NotFound(new { error = "La ficha no existe." }) : Ok(await DtoAsync(f));
    }

    /// <summary>La ficha de un producto (204 si todavía no tiene).</summary>
    [HttpGet("por-producto/{productoId:int}")]
    public async Task<IActionResult> PorProducto(int productoId)
    {
        var f = await _db.CafeFichasTecnicas.AsNoTracking().FirstOrDefaultAsync(x => x.CafeProductoId == productoId && x.IsActive);
        return f is null ? NoContent() : Ok(await DtoAsync(f));
    }

    /// <summary>Cafés activos del sistema, para enlazar una ficha a su producto.</summary>
    [HttpGet("productos")]
    public async Task<IActionResult> Productos()
    {
        var fichas = await _db.CafeFichasTecnicas.AsNoTracking().Where(f => f.IsActive && f.CafeProductoId != null)
            .Select(f => new { f.Id, P = f.CafeProductoId!.Value }).ToListAsync();
        var porProd = fichas.GroupBy(x => x.P).ToDictionary(g => g.Key, g => g.First().Id);
        var prods = await _db.CafeProductos.AsNoTracking().Where(p => p.IsActive && p.Categoria == "CAFE")
            .OrderBy(p => p.Nombre).Select(p => new { p.Id, p.Nombre, p.Sku }).ToListAsync();
        return Ok(prods.Select(p => new ProductoCafeDto(p.Id, p.Nombre, p.Sku, porProd.TryGetValue(p.Id, out var fid) ? fid : null)));
    }

    /// <summary>Crea una ficha nueva: vacía, para un producto (trae su nombre) o copiando otra como base.</summary>
    [HttpPost]
    public async Task<IActionResult> Crear([FromBody] CrearFichaRequest req)
    {
        CafeProducto? prod = null;
        if (req.CafeProductoId is int pid)
        {
            prod = await _db.CafeProductos.AsNoTracking().FirstOrDefaultAsync(p => p.Id == pid);
            if (prod is null) return BadRequest(new { error = "El producto no existe." });
            var ya = await _db.CafeFichasTecnicas.AsNoTracking().FirstOrDefaultAsync(f => f.CafeProductoId == pid && f.IsActive);
            if (ya is not null) return Ok(await DtoAsync(ya)); // ya tenía: se abre esa
        }

        var f = new CafeFichaTecnica();
        if (req.DuplicarDeId is int dup)
        {
            var b = await _db.CafeFichasTecnicas.AsNoTracking().FirstOrDefaultAsync(x => x.Id == dup);
            if (b is null) return BadRequest(new { error = "La ficha base no existe." });
            f = new CafeFichaTecnica
            {
                Tipo = b.Tipo, Especie = b.Especie, Perfil = b.Perfil, Pais = b.Pais, Region = b.Region, Finca = b.Finca,
                Altura = b.Altura, Variedad = b.Variedad, Proceso = b.Proceso, Tueste = b.Tueste, IdealPara = b.IdealPara,
                Puntaje = b.Puntaje, Descripcion = b.Descripcion, FraganciaAroma = b.FraganciaAroma, Sabor = b.Sabor,
                Retrogusto = b.Retrogusto, Rueda = b.Rueda, Cuerpo = b.Cuerpo, Acidez = b.Acidez, Dulzor = b.Dulzor,
                ComponentesJson = b.ComponentesJson, NoAplica = b.NoAplica, ContieneAzucar = b.ContieneAzucar, Intensidad = b.Intensidad,
                Sabores = b.Sabores, Malla = b.Malla,
                // Las fotos no se copian: cada café tiene las suyas.
            };
            f.Nombre = $"{b.Nombre} (copia)";
        }
        if (prod is not null) { f.CafeProductoId = prod.Id; f.Nombre = prod.Nombre; }
        if (!string.IsNullOrWhiteSpace(req.Nombre)) f.Nombre = req.Nombre.Trim();
        if (string.IsNullOrWhiteSpace(f.Nombre)) f.Nombre = "Café nuevo";
        f.UpdatedBy = User?.Identity?.Name;
        _db.CafeFichasTecnicas.Add(f);
        await _db.SaveChangesAsync();
        return Ok(await DtoAsync(f));
    }

    private static string? T(string? s, int max)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim();
        return s.Length > max ? s[..max] : s;
    }

    /// <summary>Balance: número de la opción elegida (1 = la primera); cualquier otro valor se borra.</summary>
    private static decimal? Bal(decimal? v, int cantidad) => v is decimal d && d % 1 == 0 && d >= 1 && d <= cantidad ? d : null;

    /// <summary>Guarda la ficha completa (la pantalla la manda entera en cada cambio: se guarda sola).</summary>
    [HttpPut("{id:int}")]
    public async Task<IActionResult> Guardar(int id, [FromBody] GuardarFichaRequest r)
    {
        var f = await _db.CafeFichasTecnicas.FirstOrDefaultAsync(x => x.Id == id && x.IsActive);
        if (f is null) return NotFound(new { error = "La ficha no existe." });

        if (r.CafeProductoId != f.CafeProductoId)
        {
            if (r.CafeProductoId is int pid)
            {
                if (!await _db.CafeProductos.AnyAsync(p => p.Id == pid)) return BadRequest(new { error = "El producto no existe." });
                var otra = await _db.CafeFichasTecnicas.AsNoTracking().FirstOrDefaultAsync(x => x.CafeProductoId == pid && x.IsActive && x.Id != id);
                if (otra is not null) return BadRequest(new { error = $"Ese producto ya tiene su ficha (\"{otra.Nombre}\")." });
            }
            f.CafeProductoId = r.CafeProductoId;
        }

        f.Nombre = T(r.Nombre, 150) ?? f.Nombre;
        f.Tipo = r.Tipo == "BLEND" ? "BLEND" : "ORIGEN";
        f.Especie = T(r.Especie, 30);
        f.Perfil = T(r.Perfil, 30)?.ToUpperInvariant();
        f.Pais = T(r.Pais, 80); f.Region = T(r.Region, 150); f.Finca = T(r.Finca, 150);
        f.Altura = T(r.Altura, 80); f.Malla = T(r.Malla, 30); f.Variedad = T(r.Variedad, 150); f.Proceso = T(r.Proceso, 150);
        f.Tueste = T(r.Tueste, 60); f.IdealPara = T(r.IdealPara, 150); f.Puntaje = T(r.Puntaje, 20);
        f.Descripcion = T(r.Descripcion, 2000); f.FraganciaAroma = T(r.FraganciaAroma, 300);
        f.Sabor = T(r.Sabor, 300); f.Retrogusto = T(r.Retrogusto, 300);
        f.Rueda = r.Rueda is { Count: > 0 } ? T(string.Join(",", r.Rueda.Distinct()), 300) : null;
        f.Cuerpo = Bal(r.Cuerpo, 4); f.Acidez = Bal(r.Acidez, 3); f.Dulzor = Bal(r.Dulzor, 3);
        f.ComponentesJson = r.Componentes is { Count: > 0 } ? JsonSerializer.Serialize(r.Componentes, Json) : null;
        f.NoAplica = r.NoAplica is { Count: > 0 } ? T(string.Join(",", r.NoAplica.Distinct()), 400) : null;
        f.ContieneAzucar = r.ContieneAzucar;
        f.Intensidad = r.Intensidad is int i ? Math.Clamp(i, 1, 10) : null;
        var sabores = (r.Sabores ?? new()).Select(x => T(x, 80)).Where(x => x is not null && x.Contains(':'))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        f.Sabores = sabores.Count > 0 ? T(JsonSerializer.Serialize(sabores, Json), 2000) : null;
        f.UpdatedBy = User?.Identity?.Name;
        f.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return Ok(await DtoAsync(f));
    }

    /// <summary>Borra la ficha (queda guardada como inactiva, no se pierde).</summary>
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Borrar(int id)
    {
        var f = await _db.CafeFichasTecnicas.FirstOrDefaultAsync(x => x.Id == id && x.IsActive);
        if (f is null) return NotFound(new { error = "La ficha no existe." });
        f.IsActive = false;
        f.UpdatedBy = User?.Identity?.Name;
        f.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return Ok(new { ok = true });
    }

    /// <summary>Sube (o cambia) una foto. tipo = "cafe" (granos, izquierda) | "empaque" (medio) | "etiqueta" (derecha).</summary>
    [HttpPost("{id:int}/foto/{tipo}")]
    [RequestSizeLimit(15 * 1024 * 1024)]
    public async Task<IActionResult> SubirFoto(int id, string tipo, IFormFile file)
    {
        if (tipo is not ("cafe" or "empaque" or "etiqueta")) return BadRequest(new { error = "Tipo de foto inválido." });
        var f = await _db.CafeFichasTecnicas.FirstOrDefaultAsync(x => x.Id == id && x.IsActive);
        if (f is null) return NotFound(new { error = "La ficha no existe." });
        if (file is null || file.Length == 0) return BadRequest(new { error = "No se recibió ninguna imagen." });
        if (file.Length > 15 * 1024 * 1024) return BadRequest(new { error = "La imagen es muy grande (máx 15 MB)." });
        if (!file.ContentType.StartsWith("image/")) return BadRequest(new { error = "El archivo tiene que ser una imagen." });

        using var ms = new MemoryStream();
        await file.CopyToAsync(ms);
        return Ok(await GuardarFotoAsync(f, tipo, ms.ToArray(), Path.GetExtension(file.FileName)));
    }

    public record DesdeUrlRequest(string? Url);

    /// <summary>Pone la foto bajándola de un ENLACE pegado. Acepta también el link de Google Imágenes
    /// (imgres?imgurl=…) y la imagen copiada como "data:image/…;base64,…".</summary>
    [HttpPost("{id:int}/foto/{tipo}/desde-url")]
    public async Task<IActionResult> FotoDesdeUrl(int id, string tipo, [FromBody] DesdeUrlRequest req)
    {
        if (tipo is not ("cafe" or "empaque" or "etiqueta")) return BadRequest(new { error = "Tipo de foto inválido." });
        var f = await _db.CafeFichasTecnicas.FirstOrDefaultAsync(x => x.Id == id && x.IsActive);
        if (f is null) return NotFound(new { error = "La ficha no existe." });

        var url = (req?.Url ?? "").Trim();
        byte[]? bytes; string? ext; string? error = null;
        if (url.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
        {
            // "Copiar dirección de imagen" en Google a veces da la imagen misma, en texto.
            var coma = url.IndexOf(',');
            ext = url.StartsWith("data:image/png", StringComparison.OrdinalIgnoreCase) ? ".png"
                : url.StartsWith("data:image/webp", StringComparison.OrdinalIgnoreCase) ? ".webp" : ".jpg";
            try { bytes = coma > 0 ? Convert.FromBase64String(url[(coma + 1)..]) : null; }
            catch { bytes = null; }
            if (bytes is null || bytes.Length == 0) error = "No pude leer esa imagen.";
            else if (bytes.Length < 8 * 1024) error = "Esa imagen es la miniatura chiquita de Google: abrí la foto grande y copiá esa dirección.";
        }
        else
        {
            // Link de Google Imágenes: la foto real viene en el parámetro imgurl.
            if (Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Query.Contains("imgurl=", StringComparison.OrdinalIgnoreCase))
            {
                var q = System.Web.HttpUtility.ParseQueryString(u.Query);
                if (!string.IsNullOrWhiteSpace(q["imgurl"])) url = q["imgurl"]!;
            }
            (bytes, ext, error) = await CafeProductoFotoController.BajarImagenAsync(url);
        }
        if (error is not null) return BadRequest(new { error });
        return Ok(await GuardarFotoAsync(f, tipo, bytes!, ext));
    }

    private async Task<FichaTecnicaDto> GuardarFotoAsync(CafeFichaTecnica f, string tipo, byte[] bytes, string? ext)
    {
        Directory.CreateDirectory(FotosDir);
        ext = (ext ?? "").ToLowerInvariant();
        if (ext is not (".jpg" or ".jpeg" or ".png" or ".webp" or ".gif")) ext = ".jpg";
        var nombre = $"ficha-{f.Id}-{tipo}-{Guid.NewGuid():N}{ext}";
        await System.IO.File.WriteAllBytesAsync(Path.Combine(FotosDir, nombre), bytes);

        var viejo = GetFoto(f, tipo);
        SetFoto(f, tipo, nombre);
        f.UpdatedBy = User?.Identity?.Name;
        f.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        BorrarArchivo(viejo);
        return await DtoAsync(f);
    }

    [HttpDelete("{id:int}/foto/{tipo}")]
    public async Task<IActionResult> QuitarFoto(int id, string tipo)
    {
        if (tipo is not ("cafe" or "empaque" or "etiqueta")) return BadRequest(new { error = "Tipo de foto inválido." });
        var f = await _db.CafeFichasTecnicas.FirstOrDefaultAsync(x => x.Id == id && x.IsActive);
        if (f is null) return NotFound(new { error = "La ficha no existe." });
        var viejo = GetFoto(f, tipo);
        SetFoto(f, tipo, null);
        f.UpdatedBy = User?.Identity?.Name;
        f.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        BorrarArchivo(viejo);
        return Ok(await DtoAsync(f));
    }

    private static string? GetFoto(CafeFichaTecnica f, string tipo) =>
        tipo == "cafe" ? f.FotoCafeArchivo : tipo == "empaque" ? f.FotoEmpaqueArchivo : f.FotoEtiquetaArchivo;

    private static void SetFoto(CafeFichaTecnica f, string tipo, string? archivo)
    {
        if (tipo == "cafe") f.FotoCafeArchivo = archivo;
        else if (tipo == "empaque") f.FotoEmpaqueArchivo = archivo;
        else f.FotoEtiquetaArchivo = archivo;
    }

    // ───────────── Lista de sabores para elegir (una para todas las fichas) ─────────────
    public const string SaboresKey = "fichas.sabores";

    /// <summary>Con lo que arranca la lista: los sabores de las notas de cata de la lista de precios.</summary>
    private static readonly Dictionary<string, List<string>> SaboresIniciales = new()
    {
        ["floral"] = new() { "Floral", "Té negro" },
        ["afrutado"] = new() { "Frutal", "Frutos rojos", "Frutas tropicales", "Ananá" },
        ["acido"] = new() { "Cítrico", "Limón" },
        ["verde"] = new() { "Herbal" },
        ["otros"] = new() { "Terroso", "Madera" },
        ["tostado"] = new() { "Tostado", "Humo" },
        ["especiado"] = new() { "Canela", "Especias" },
        ["cacao"] = new() { "Avellana", "Nuez", "Almendras", "Frutos secos", "Chocolate", "Chocolate negro", "Cacao" },
        ["dulce"] = new() { "Miel", "Caramelo", "Dulce" },
    };

    [HttpGet("sabores")]
    public async Task<IActionResult> GetSabores()
    {
        var s = await _db.AppSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Key == SaboresKey);
        if (s is null) return Ok(SaboresIniciales);
        try { return Ok(JsonSerializer.Deserialize<Dictionary<string, List<string>>>(s.Value, Json) ?? SaboresIniciales); }
        catch { return Ok(SaboresIniciales); }
    }

    /// <summary>Guarda la lista entera (se manda al agregar o sacar un sabor).</summary>
    [HttpPut("sabores")]
    public async Task<IActionResult> GuardarSabores([FromBody] Dictionary<string, List<string>> lista)
    {
        var limpia = (lista ?? new()).ToDictionary(
            kv => kv.Key,
            kv => (kv.Value ?? new()).Select(x => T(x?.Replace(":", " ").Replace(",", " "), 40)).Where(x => x is not null)
                .Select(x => x!).Distinct(StringComparer.OrdinalIgnoreCase).ToList());
        var s = await _db.AppSettings.FirstOrDefaultAsync(x => x.Key == SaboresKey);
        if (s is null) _db.AppSettings.Add(s = new AppSetting { Key = SaboresKey });
        s.Value = JsonSerializer.Serialize(limpia, Json);
        s.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return Ok(limpia);
    }

    // ───────────── Logo de arriba de las fichas (uno para todas) ─────────────
    public const string LogoKey = "fichas.logo";
    /// <summary>Tamaño del logo en % (100 = normal), lo cambian con los botones − / +.</summary>
    public const string LogoTamanoKey = "fichas.logo.tamano";
    public const int LogoTamanoMin = 40, LogoTamanoMax = 200;
    public record LogoDto(string? Url, int Tamano = 100);
    public record LogoTamanoRequest(int Tamano);

    [HttpGet("logo")]
    public async Task<IActionResult> GetLogo()
    {
        var s = await _db.AppSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Key == LogoKey);
        return Ok(new LogoDto(Img(s?.Value), await LeerLogoTamanoAsync()));
    }

    [HttpPut("logo/tamano")]
    public async Task<IActionResult> GuardarLogoTamano([FromBody] LogoTamanoRequest req)
    {
        var tam = Math.Clamp(req?.Tamano ?? 100, LogoTamanoMin, LogoTamanoMax);
        var s = await _db.AppSettings.FirstOrDefaultAsync(x => x.Key == LogoTamanoKey);
        if (s is null) _db.AppSettings.Add(s = new AppSetting { Key = LogoTamanoKey });
        s.Value = tam.ToString();
        s.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        var logo = await _db.AppSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Key == LogoKey);
        return Ok(new LogoDto(Img(logo?.Value), tam));
    }

    private async Task<int> LeerLogoTamanoAsync()
    {
        var v = (await _db.AppSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Key == LogoTamanoKey))?.Value;
        return int.TryParse(v, out var t) ? Math.Clamp(t, LogoTamanoMin, LogoTamanoMax) : 100;
    }

    [HttpPost("logo")]
    [RequestSizeLimit(15 * 1024 * 1024)]
    public async Task<IActionResult> SubirLogo(IFormFile file)
    {
        if (file is null || file.Length == 0) return BadRequest(new { error = "No se recibió ninguna imagen." });
        if (!file.ContentType.StartsWith("image/")) return BadRequest(new { error = "El archivo tiene que ser una imagen." });
        using var ms = new MemoryStream();
        await file.CopyToAsync(ms);
        return Ok(await GuardarLogoAsync(ms.ToArray(), Path.GetExtension(file.FileName)));
    }

    [HttpPost("logo/desde-url")]
    public async Task<IActionResult> LogoDesdeUrl([FromBody] DesdeUrlRequest req)
    {
        var (bytes, ext, error) = await CafeProductoFotoController.BajarImagenAsync(req?.Url);
        if (error is not null) return BadRequest(new { error });
        return Ok(await GuardarLogoAsync(bytes!, ext));
    }

    [HttpDelete("logo")]
    public async Task<IActionResult> QuitarLogo()
    {
        var s = await _db.AppSettings.FirstOrDefaultAsync(x => x.Key == LogoKey);
        if (s is not null) { BorrarArchivo(s.Value); _db.AppSettings.Remove(s); await _db.SaveChangesAsync(); }
        return Ok(new LogoDto(null, await LeerLogoTamanoAsync()));
    }

    private async Task<LogoDto> GuardarLogoAsync(byte[] bytes, string? ext)
    {
        Directory.CreateDirectory(FotosDir);
        ext = (ext ?? "").ToLowerInvariant();
        if (ext is not (".jpg" or ".jpeg" or ".png" or ".webp" or ".gif")) ext = ".png";
        var nombre = $"ficha-logo-{Guid.NewGuid():N}{ext}";
        await System.IO.File.WriteAllBytesAsync(Path.Combine(FotosDir, nombre), bytes);
        var s = await _db.AppSettings.FirstOrDefaultAsync(x => x.Key == LogoKey);
        if (s is null) _db.AppSettings.Add(s = new AppSetting { Key = LogoKey });
        var viejo = s.Value;
        s.Value = nombre;
        s.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        BorrarArchivo(viejo);
        return new LogoDto(Img(nombre), await LeerLogoTamanoAsync());
    }

    private static void BorrarArchivo(string? archivo)
    {
        if (string.IsNullOrEmpty(archivo)) return;
        try { var p = Path.Combine(FotosDir, archivo); if (System.IO.File.Exists(p)) System.IO.File.Delete(p); }
        catch { /* best-effort */ }
    }

    /// <summary>PDF de la ficha (A4, siempre el mismo diseño). ?descargar=1 lo baja en vez de abrirlo.</summary>
    [HttpGet("{id:int}/pdf")]
    public async Task<IActionResult> Pdf(int id, [FromQuery] int? descargar)
    {
        var f = await _db.CafeFichasTecnicas.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.IsActive);
        if (f is null) return NotFound(new { error = "La ficha no existe." });
        var logo = (await _db.AppSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Key == LogoKey))?.Value;
        var bytes = _pdf.Generar(f, logo, await LeerLogoTamanoAsync());
        var nombre = $"Ficha tecnica - {string.Concat(f.Nombre.Split(Path.GetInvalidFileNameChars()))}.pdf";
        return descargar == 1 ? File(bytes, "application/pdf", nombre) : File(bytes, "application/pdf");
    }
}
