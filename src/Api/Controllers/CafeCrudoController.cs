using Api.Data;
using Api.Models;
using Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Api.Controllers;

/// <summary>2026-12-16: bolsas de café crudo (solapa "Crudo" de /cafe/stock-cafe). Ver CafeCrudo.</summary>
[ApiController]
[Route("api/cafe/crudo")]
[Authorize]
public class CafeCrudoController : ControllerBase
{
    private const decimal MaxBolsas = 10000m;
    private readonly AppDbContext _db;
    private readonly AuditLogService _audit;

    public CafeCrudoController(AppDbContext db, AuditLogService audit) { _db = db; _audit = audit; }

    public record CrudoDto(int Id, string Nombre, decimal KgBolsa, decimal Bolsas, DateTime? UltimoMovimiento, string? Tono);
    public record MovimientoDto(int Id, string Crudo, string Tipo, decimal Antes, decimal Despues, Guid Grupo, string? Usuario, DateTime Fecha);
    public record GuardarReq(string? Nombre, decimal KgBolsa, decimal? Bolsas, string? Tono = null);
    public record ItemReq(int Id, decimal Bolsas);
    public record MoverReq(string? Tipo, List<ItemReq>? Items);

    /// <summary>La persona elegida en la pantalla (X-Operator-Name, igual que AuditLogService); si no, el usuario.</summary>
    private string Operador
    {
        get
        {
            var op = Request.Headers["X-Operator-Name"].ToString();
            if (string.IsNullOrWhiteSpace(op)) op = User?.Identity?.Name ?? "admin";
            return op.Length > 100 ? op[..100] : op;
        }
    }
    /// <summary>Tonos de bolsa que sabe dibujar la pantalla (CafeCrudoBolsas.razor). NATURAL se guarda como null.</summary>
    private static readonly string[] Tonos = { "CLARO", "TOSTADO", "OSCURO", "ROJIZO", "VERDE", "AZUL", "GRIS" };
    private static string? TonoLimpio(string? t) => Tonos.FirstOrDefault(x => x == t);

    private static bool EsMedia(decimal b) => b * 2 == Math.Truncate(b * 2);

    [HttpGet]
    public async Task<IActionResult> Listar()
        => Ok(await _db.CafeCrudos.AsNoTracking().Where(c => c.IsActive).OrderBy(c => c.Nombre)
            .Select(c => new CrudoDto(c.Id, c.Nombre, c.KgBolsa, c.Bolsas, c.UltimoMovimientoAt, c.Tono)).ToListAsync());

    [HttpGet("historial")]
    public async Task<IActionResult> Historial()
        => Ok(await (from m in _db.CafeCrudoMovimientos.AsNoTracking()
                     join c in _db.CafeCrudos.AsNoTracking() on m.CrudoId equals c.Id
                     orderby m.Id descending
                     select new MovimientoDto(m.Id, c.Nombre, m.Tipo, m.Antes, m.Despues, m.Grupo, m.Usuario, m.CreatedAt))
            .Take(150).ToListAsync());

    /// <summary>Crea una variedad. Si existía y estaba quitada, vuelve (con su historial).</summary>
    [HttpPost]
    public async Task<IActionResult> Crear([FromBody] GuardarReq req)
    {
        var nombre = Limpio(req.Nombre);
        if (Validar(nombre, req.KgBolsa) is { } err) return BadRequest(new { error = err });
        var c = await _db.CafeCrudos.FirstOrDefaultAsync(x => x.Nombre == nombre);
        if (c is { IsActive: true }) return BadRequest(new { error = $"Ya existe el crudo {c.Nombre}" });
        if (c is null) _db.CafeCrudos.Add(c = new CafeCrudo());
        c.Nombre = nombre; c.KgBolsa = req.KgBolsa; c.Tono = TonoLimpio(req.Tono); c.IsActive = true;
        if (await GuardarAsync() is { } choque) return choque;
        await _audit.LogAsync("CafeCrudo", c.Id.ToString(), "CREAR", $"{c.Nombre} · bolsa de {c.KgBolsa:0.##} kg");
        return Ok(new { id = c.Id });
    }

    /// <summary>Cambia nombre / kilos por bolsa / tono y, si viene Bolsas, corrige la cantidad (conteo).</summary>
    [HttpPut("{id:int}")]
    public async Task<IActionResult> Editar(int id, [FromBody] GuardarReq req)
    {
        var nombre = Limpio(req.Nombre);
        if (Validar(nombre, req.KgBolsa) is { } err) return BadRequest(new { error = err });
        if (req.Bolsas is { } b && (b < 0 || b > MaxBolsas || !EsMedia(b)))
            return BadRequest(new { error = "Las bolsas van enteras o con media (por ejemplo 3 o 3,5)" });
        var c = await _db.CafeCrudos.FirstOrDefaultAsync(x => x.Id == id && x.IsActive);
        if (c is null) return NotFound(new { error = "Ese crudo ya no existe" });
        if (await _db.CafeCrudos.AnyAsync(x => x.Id != id && x.Nombre == nombre))
            return BadRequest(new { error = $"Ya hay otro crudo llamado {nombre}" });

        var antes = $"{c.Nombre} · {c.KgBolsa:0.##} kg · {c.Bolsas:0.##} bolsas";
        c.Nombre = nombre; c.KgBolsa = req.KgBolsa;
        // sin Tono en el pedido (pantalla vieja abierta) = no se toca
        if (req.Tono is not null) c.Tono = TonoLimpio(req.Tono);
        if (req.Bolsas is { } nuevas && nuevas != c.Bolsas) Anotar(c, "CORRECCION", nuevas, Guid.NewGuid());
        if (await GuardarAsync() is { } choque) return choque;
        await _audit.LogAsync("CafeCrudo", id.ToString(), "EDITAR", $"{antes} → {c.Nombre} · {c.KgBolsa:0.##} kg · {c.Bolsas:0.##} bolsas");
        return Ok(new { id });
    }

    /// <summary>La saca de la pantalla; el historial queda. Solo si no tiene bolsas.</summary>
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Quitar(int id)
    {
        var c = await _db.CafeCrudos.FirstOrDefaultAsync(x => x.Id == id && x.IsActive);
        if (c is null) return NotFound(new { error = "Ese crudo ya no existe" });
        if (c.Bolsas > 0) return BadRequest(new { error = $"{c.Nombre} todavía tiene bolsas. Corregilo a 0 antes de quitarlo." });
        c.IsActive = false;
        if (await GuardarAsync() is { } choque) return choque;
        await _audit.LogAsync("CafeCrudo", id.ToString(), "QUITAR", c.Nombre);
        return Ok(new { id });
    }

    /// <summary>"Compré" (COMPRA, suma) o "Tosté" (TUESTE, resta) uno o varios crudos juntos: o entra todo o nada.</summary>
    [HttpPost("mover")]
    public async Task<IActionResult> Mover([FromBody] MoverReq req)
    {
        if (req.Tipo is not ("COMPRA" or "TUESTE")) return BadRequest(new { error = "Elegí Compré o Tosté" });
        var items = req.Items ?? new();
        if (items.Count == 0) return BadRequest(new { error = "Marcá cuántas bolsas" });
        if (items.Any(i => i.Bolsas <= 0 || i.Bolsas > 2000 || !EsMedia(i.Bolsas)))
            return BadRequest(new { error = "Las bolsas van enteras o con media (por ejemplo 3 o 3,5)" });
        var ids = items.Select(i => i.Id).ToList();
        if (ids.Distinct().Count() != ids.Count) return BadRequest(new { error = "Hay un crudo repetido" });
        var crudos = await _db.CafeCrudos.Where(c => ids.Contains(c.Id) && c.IsActive).ToDictionaryAsync(c => c.Id);
        if (crudos.Count != ids.Count) return BadRequest(new { error = "Uno de los crudos ya no existe, actualizá la pantalla" });

        var grupo = Guid.NewGuid();
        foreach (var i in items)
        {
            var c = crudos[i.Id];
            var queda = req.Tipo == "COMPRA" ? c.Bolsas + i.Bolsas : c.Bolsas - i.Bolsas;
            if (queda < 0) return BadRequest(new { error = $"De {c.Nombre} no alcanza: hay {c.Bolsas.ToString("0.##").Replace('.', ',')}" });
            if (queda > MaxBolsas) return BadRequest(new { error = "Son demasiadas bolsas, revisá el número" });
            Anotar(c, req.Tipo, queda, grupo);
        }
        if (await GuardarAsync() is { } choque) return choque;
        return Ok(new { grupo });
    }

    /// <summary>Botón "Deshacer": da vuelta un Compré o Tosté entero. Queda anotado como DESHECHO con el mismo Grupo.</summary>
    [HttpPost("deshacer/{grupo:guid}")]
    public async Task<IActionResult> Deshacer(Guid grupo)
    {
        var movs = await _db.CafeCrudoMovimientos.AsNoTracking().Where(m => m.Grupo == grupo).ToListAsync();
        if (movs.Count == 0 || movs.Any(m => m.Tipo == "CORRECCION")) return NotFound(new { error = "No encontré esa carga" });
        if (movs.Any(m => m.Tipo == "DESHECHO")) return BadRequest(new { error = "Esa carga ya estaba deshecha" });
        var ids = movs.Select(m => m.CrudoId).ToList();
        var crudos = await _db.CafeCrudos.Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id);
        foreach (var m in movs)
        {
            var c = crudos[m.CrudoId];
            // por diferencia, no volviendo al número viejo: en el medio pudo cargar otra persona
            var queda = c.Bolsas - (m.Despues - m.Antes);
            if (!c.IsActive || queda < 0 || queda > MaxBolsas)
                return BadRequest(new { error = $"No se puede deshacer: {c.Nombre} cambió después. Corregila con “editar”." });
            Anotar(c, "DESHECHO", queda, grupo);
        }
        if (await GuardarAsync() is { } choque) return choque;
        return Ok(new { grupo });
    }

    private void Anotar(CafeCrudo c, string tipo, decimal queda, Guid grupo)
    {
        var ahora = DateTime.UtcNow;
        _db.CafeCrudoMovimientos.Add(new CafeCrudoMovimiento
        { CrudoId = c.Id, Tipo = tipo, Antes = c.Bolsas, Despues = queda, Grupo = grupo, Usuario = Operador, CreatedAt = ahora });
        c.Bolsas = queda;
        c.UltimoMovimientoAt = ahora;
    }

    private async Task<IActionResult?> GuardarAsync()
    {
        try { await _db.SaveChangesAsync(); return null; }
        catch (DbUpdateConcurrencyException)
        { return Conflict(new { error = "Otra persona cargó bolsas recién. Fijate cuánto hay ahora y probá de nuevo." }); }
        catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 })
        { return Conflict(new { error = "Ya existe un crudo con ese nombre" }); }
    }

    private static string Limpio(string? s) => string.Join(' ', (s ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    private static string? Validar(string nombre, decimal kg)
        => nombre.Length == 0 ? "Poné el nombre de la variedad"
         : nombre.Length > 30 ? "El nombre es muy largo (hasta 30 letras)"
         : kg < 1 || kg > 1000 ? "Poné los kilos por bolsa"
         : null;
}
