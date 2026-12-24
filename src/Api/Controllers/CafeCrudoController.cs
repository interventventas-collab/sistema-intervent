using Api.Data;
using Api.Models;
using Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Api.Controllers;

/// <summary>2026-12-16: bolsas de café crudo (solapa "Crudo" de /cafe/stock-cafe). Ver CafeCrudo; los estantes, en CrudoLugares.</summary>
[ApiController]
[Route("api/cafe/crudo")]
[Authorize]
public class CafeCrudoController : ControllerBase
{
    private const decimal MaxBolsas = 10000m;
    private readonly AppDbContext _db;
    private readonly AuditLogService _audit;

    public CafeCrudoController(AppDbContext db, AuditLogService audit) { _db = db; _audit = audit; }

    public record LugarDto(int Id, string Codigo, string Desglose, decimal Bolsas);
    public record CrudoDto(int Id, string Nombre, decimal KgBolsa, decimal Bolsas, DateTime? UltimoMovimiento, string? Tono,
        int? ProveedorId, string? Proveedor, List<LugarDto> Lugares, int Comentarios, int Archivos, bool Elaborado);
    public record MovimientoDto(int Id, string Crudo, string Tipo, decimal Antes, decimal Despues, Guid Grupo, string? Usuario, DateTime Fecha, string? Detalle, bool Elaborado);
    public record GuardarReq(string? Nombre, decimal KgBolsa, decimal? Bolsas, string? Tono = null, bool Elaborado = false);
    /// <summary>LugarId (Tosté): de qué estante salen; 0 = de las sin ubicar; null = solo. Estante (Compré): dónde se guardan; null = sin ubicar.</summary>
    public record ItemReq(int Id, decimal Bolsas, int? LugarId = null, string? Estante = null);
    public record MoverReq(string? Tipo, List<ItemReq>? Items, int? ProveedorId = null);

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
    {
        var cs = await _db.CafeCrudos.AsNoTracking().Where(c => c.IsActive).OrderBy(c => c.Nombre)
            .Select(c => new
            {
                c, Prov = _db.CafeProveedores.Where(p => p.Id == c.ProveedorId).Select(p => p.Nombre).FirstOrDefault(),
                Com = _db.CafeCrudoComentarios.Count(x => x.CrudoId == c.Id), Arc = _db.CafeCrudoArchivos.Count(x => x.CrudoId == c.Id),
            }).ToListAsync();
        var ls = await _db.CafeCrudoUbicaciones.AsNoTracking().Include(u => u.Elemento).OrderBy(u => u.Id).ToListAsync();
        return Ok(cs.Select(x => new CrudoDto(x.c.Id, x.c.Nombre, x.c.KgBolsa, x.c.Bolsas, x.c.UltimoMovimientoAt, x.c.Tono, x.c.ProveedorId, NombreCorto(x.Prov),
            ls.Where(l => l.CrudoId == x.c.Id).Select(l => new LugarDto(l.Id, CrudoLugares.CodigoDe(l),
                DepositoPlanoController.DesgloseEstante(l.Elemento!, l.Cara, l.Posicion, l.Nivel), l.Bolsas)).ToList(), x.Com, x.Arc, x.c.Elaborado)));
    }

    [HttpGet("historial")]
    public async Task<IActionResult> Historial()
        => Ok(await (from m in _db.CafeCrudoMovimientos.AsNoTracking()
                     join c in _db.CafeCrudos.AsNoTracking() on m.CrudoId equals c.Id
                     orderby m.Id descending
                     select new MovimientoDto(m.Id, c.Nombre, m.Tipo, m.Antes, m.Despues, m.Grupo, m.Usuario, m.CreatedAt, m.Detalle, c.Elaborado))
            .Take(150).ToListAsync());

    /// <summary>Crea una variedad. Si existía y estaba quitada, vuelve (con su historial).</summary>
    [HttpPost]
    public async Task<IActionResult> Crear([FromBody] GuardarReq req)
    {
        var nombre = Limpio(req.Nombre);
        if (Validar(nombre, req.KgBolsa) is { } err) return BadRequest(new { error = err });
        // el elaborado puede llamarse como su crudo y repetirse con otro peso de bolsa
        var c = await _db.CafeCrudos.Where(x => x.Nombre == nombre && x.Elaborado == req.Elaborado && (!req.Elaborado || x.KgBolsa == req.KgBolsa))
            .OrderByDescending(x => x.IsActive).FirstOrDefaultAsync();
        if (c is { IsActive: true }) return BadRequest(new { error = req.Elaborado ? $"Ya existe {c.Nombre} elaborado en bolsa de {c.KgBolsa:0.##} kg" : $"Ya existe el crudo {c.Nombre}" });
        if (c is null)
        {
            _db.CafeCrudos.Add(c = new CafeCrudo { Elaborado = req.Elaborado });
            if (req.Elaborado) c.ProveedorId = await _db.CafeProveedores.Where(p => p.IsActive && p.Nombre.StartsWith("CARTUJANO")).Select(p => (int?)p.Id).FirstOrDefaultAsync();
        }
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
        if (await _db.CafeCrudos.AnyAsync(x => x.Id != id && x.Nombre == nombre && x.Elaborado == c.Elaborado && (!c.Elaborado || x.KgBolsa == req.KgBolsa)))
            return BadRequest(new { error = $"Ya hay otro llamado {nombre}" });

        var antes = $"{c.Nombre} · {c.KgBolsa:0.##} kg · {c.Bolsas:0.##} bolsas";
        c.Nombre = nombre; c.KgBolsa = req.KgBolsa;
        // sin Tono en el pedido (pantalla vieja abierta) = no se toca
        if (req.Tono is not null) c.Tono = TonoLimpio(req.Tono);
        if (req.Bolsas is { } nuevas && nuevas != c.Bolsas)
        {
            var lugares = await CrudoLugares.DeAsync(_db, c.Id);
            var deltas = new List<CrudoLugares.Delta>();
            var sobra = lugares.Sum(l => l.Bolsas) - nuevas;   // hay menos de las que figuran en los estantes
            if (sobra > 0)
            {
                if (lugares.Count > 1) return BadRequest(new { error = $"En los racks figuran {CrudoLugares.Bol(lugares.Sum(l => l.Bolsas))}. Tocá la bolsa y sacá las que faltan del rack que corresponde; después corregí el total." });
                CrudoLugares.Cambiar(_db, c, lugares, CrudoLugares.De(lugares[0]), -sobra, deltas);
            }
            CrudoLugares.Anotar(_db, c, "CORRECCION", nuevas, Guid.NewGuid(), Operador, null, deltas);
        }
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
        if (await _db.CafeCrudoEnvios.AnyAsync(e => e.CrudoId == id && e.Pendientes > 0))
            return BadRequest(new { error = $"{c.Nombre} tiene bolsas afuera, elaborándose. Marcá primero que volvieron." });
        c.IsActive = false;
        if (await GuardarAsync() is { } choque) return choque;
        await _audit.LogAsync("CafeCrudo", id.ToString(), "QUITAR", c.Nombre);
        return Ok(new { id });
    }

    /// <summary>ENVIO (resta, solo crudo) lo manda a elaborar a ProveedorId: queda en Cafe_CrudoEnvios hasta que vuelve.
    /// "Compré" (COMPRA, suma) o "Tosté" (TUESTE, resta) uno o varios crudos juntos: o entra todo o nada.</summary>
    [HttpPost("mover")]
    public async Task<IActionResult> Mover([FromBody] MoverReq req)
    {
        if (req.Tipo is not ("COMPRA" or "TUESTE" or "ENVIO")) return BadRequest(new { error = "Elegí Compré o Tosté" });
        var items = req.Items ?? new();
        if (items.Count == 0) return BadRequest(new { error = "Marcá cuántas bolsas" });
        if (items.Any(i => i.Bolsas <= 0 || i.Bolsas > 2000 || !EsMedia(i.Bolsas)))
            return BadRequest(new { error = "Las bolsas van enteras o con media (por ejemplo 3 o 3,5)" });
        var ids = items.Select(i => i.Id).ToList();
        if (ids.Distinct().Count() != ids.Count) return BadRequest(new { error = "Hay un crudo repetido" });
        var crudos = await _db.CafeCrudos.Where(c => ids.Contains(c.Id) && c.IsActive).ToDictionaryAsync(c => c.Id);
        if (crudos.Count != ids.Count) return BadRequest(new { error = "Uno de los crudos ya no existe, actualizá la pantalla" });

        string? prov = null;
        if (req.Tipo == "ENVIO")
        {
            if (crudos.Values.Any(c => c.Elaborado)) return BadRequest(new { error = "Ese café ya está elaborado" });
            prov = NombreCorto(await _db.CafeProveedores.Where(p => p.Id == req.ProveedorId && p.IsActive).Select(p => p.Nombre).FirstOrDefaultAsync());
            if (prov is null) return BadRequest(new { error = "Elegí a quién se lo mandás" });
        }

        var grupo = Guid.NewGuid();
        try
        {
            foreach (var i in items)
            {
                var c = crudos[i.Id];
                var queda = req.Tipo == "COMPRA" ? c.Bolsas + i.Bolsas : c.Bolsas - i.Bolsas;
                if (queda < 0) return BadRequest(new { error = $"De {c.Nombre} no alcanza: hay {CrudoLugares.N(c.Bolsas)}" });
                if (queda > MaxBolsas) return BadRequest(new { error = "Son demasiadas bolsas, revisá el número" });
                var lugares = await CrudoLugares.DeAsync(_db, c.Id);
                var deltas = new List<CrudoLugares.Delta>();
                string? detalle = null;
                if (req.Tipo != "COMPRA")
                {
                    var de = CrudoLugares.Sacar(_db, c, lugares, i.Bolsas, i.LugarId, deltas);
                    if (deltas.Count > 0) detalle = "de " + de;
                }
                else if (!string.IsNullOrWhiteSpace(i.Estante))
                {
                    var e = await CrudoLugares.EstanteAsync(_db, i.Estante);
                    CrudoLugares.Cambiar(_db, c, lugares, e, i.Bolsas, deltas);
                    detalle = "a " + e.Codigo;
                }
                if (prov is not null)
                {
                    detalle = $"a {prov}" + (detalle is null ? "" : ", " + detalle);
                    _db.CafeCrudoEnvios.Add(new CafeCrudoEnvio { CrudoId = c.Id, ProveedorId = req.ProveedorId!.Value, Bolsas = i.Bolsas, Pendientes = i.Bolsas,
                        KgBolsa = c.KgBolsa, Grupo = grupo, Usuario = Operador });
                }
                CrudoLugares.Anotar(_db, c, req.Tipo, queda, grupo, Operador, detalle, deltas);
            }
        }
        catch (CrudoLugares.ErrorCrudo ex) { return BadRequest(new { error = ex.Message }); }
        if (await GuardarAsync() is { } choque) return choque;
        return Ok(new { grupo });
    }

    /// <summary>Botón "Deshacer": da vuelta un Compré o Tosté entero. Queda anotado como DESHECHO con el mismo Grupo.</summary>
    [HttpPost("deshacer/{grupo:guid}")]
    public async Task<IActionResult> Deshacer(Guid grupo)
    {
        var movs = await _db.CafeCrudoMovimientos.AsNoTracking().Where(m => m.Grupo == grupo).ToListAsync();
        if (movs.Any(m => m.Tipo == "DESHECHO")) return BadRequest(new { error = "Esa carga ya estaba deshecha" });
        if (movs.Count == 0 || movs.Any(m => m.Tipo is not ("COMPRA" or "TUESTE" or "ENVIO" or "VUELTA"))) return NotFound(new { error = "No encontré esa carga" });
        var ids = movs.Select(m => m.CrudoId).ToList();
        var crudos = await _db.CafeCrudos.Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id);
        foreach (var e in await _db.CafeCrudoEnvios.Where(e => e.Grupo == grupo).ToListAsync())
        {
            if (e.Pendientes != e.Bolsas) return BadRequest(new { error = "Ya volvió una parte de ese envío, no se puede anular." });
            e.Pendientes = 0;
        }
        foreach (var m in movs.Where(m => m.EnvioId is not null))
        {
            var e = await _db.CafeCrudoEnvios.FirstAsync(x => x.Id == m.EnvioId);
            e.Pendientes += m.EnvioBolsas ?? 0;
        }
        foreach (var m in movs)
        {
            var c = crudos[m.CrudoId];
            var no = BadRequest(new { error = $"No se puede deshacer: {c.Nombre} cambió después. Corregila con “editar”." });
            // por diferencia, no volviendo al número viejo: en el medio pudo cargar otra persona
            var queda = c.Bolsas - (m.Despues - m.Antes);
            if (!c.IsActive || queda < 0 || queda > MaxBolsas) return no;
            var lugares = await CrudoLugares.DeAsync(_db, c.Id);
            var deltas = new List<CrudoLugares.Delta>();
            try
            {
                foreach (var d in System.Text.Json.JsonSerializer.Deserialize<List<CrudoLugares.Delta>>(m.Lugares ?? "[]")!)
                {
                    var rack = await _db.DepositoPlanoElementos.FirstOrDefaultAsync(e => e.Id == d.E);
                    if (rack is not null) CrudoLugares.Cambiar(_db, c, lugares, new CrudoLugares.Estante(rack, d.C, d.P, d.N), -d.D, deltas);
                }
            }
            catch (CrudoLugares.ErrorCrudo) { return no; }
            if (lugares.Sum(l => l.Bolsas) > queda) return no;
            CrudoLugares.Anotar(_db, c, "DESHECHO", queda, grupo, Operador, null, deltas);
        }
        if (await GuardarAsync() is { } choque) return choque;
        return Ok(new { grupo });
    }

    // ───────────── 24/12: afuera, elaborándose ─────────────

    /// <summary>Lo que está en otro tostadero y todavía no volvió.</summary>
    [HttpGet("envios")]
    public async Task<IActionResult> Envios()
    {
        var l = await (from e in _db.CafeCrudoEnvios.AsNoTracking()
                       join c in _db.CafeCrudos on e.CrudoId equals c.Id
                       join p in _db.CafeProveedores on e.ProveedorId equals p.Id
                       where e.Pendientes > 0
                       orderby e.Id
                       select new { e.Id, Crudo = c.Nombre, e.Pendientes, e.Bolsas, e.KgBolsa, Prov = p.Nombre, e.Grupo, Fecha = e.CreatedAt }).ToListAsync();
        return Ok(l.Select(e => new { e.Id, e.Crudo, e.Pendientes, e.Bolsas, e.KgBolsa, Proveedor = NombreCorto(e.Prov), e.Grupo, e.Fecha }));
    }

    /// <summary>Mandadas: cuántas de las que salieron se dan por vueltas. Bolsas y KgBolsa: lo que llegó de verdad.</summary>
    public record VueltaReq(decimal Mandadas, decimal Bolsas, decimal KgBolsa, string? Estante);

    [HttpPost("envios/{eid:int}/vuelta")]
    public async Task<IActionResult> Vuelta(int eid, [FromBody] VueltaReq req)
    {
        var e = await _db.CafeCrudoEnvios.FirstOrDefaultAsync(x => x.Id == eid);
        if (e is null || e.Pendientes <= 0) return BadRequest(new { error = "Ese envío ya está cerrado, actualizá la pantalla" });
        if (req.Mandadas <= 0 || !EsMedia(req.Mandadas) || req.Mandadas > e.Pendientes) return BadRequest(new { error = $"Afuera quedan {CrudoLugares.Bol(e.Pendientes)}" });
        if (req.Bolsas <= 0 || req.Bolsas > 2000 || !EsMedia(req.Bolsas)) return BadRequest(new { error = "Las bolsas van enteras o con media (por ejemplo 3 o 3,5)" });
        if (req.KgBolsa < 1 || req.KgBolsa > 1000 || decimal.Round(req.KgBolsa, 2) != req.KgBolsa) return BadRequest(new { error = "Poné los kilos por bolsa" });
        var salieron = req.Mandadas * e.KgBolsa;
        var llegaron = req.Bolsas * req.KgBolsa;
        if (llegaron > salieron) return BadRequest(new { error = $"No pueden volver más kilos de los que mandaste ({CrudoLugares.N(salieron)} kg)" });

        var crudo = await _db.CafeCrudos.AsNoTracking().FirstAsync(x => x.Id == e.CrudoId);
        var prov = NombreCorto(await _db.CafeProveedores.Where(p => p.Id == e.ProveedorId).Select(p => p.Nombre).FirstOrDefaultAsync());
        var c = await _db.CafeCrudos.FirstOrDefaultAsync(x => x.Elaborado && x.Nombre == crudo.Nombre && x.KgBolsa == req.KgBolsa);
        var grupo = Guid.NewGuid();
        try
        {
            var estante = string.IsNullOrWhiteSpace(req.Estante) ? null : await CrudoLugares.EstanteAsync(_db, req.Estante);
            if (c is null)
            {
                _db.CafeCrudos.Add(c = new CafeCrudo { Elaborado = true, Nombre = crudo.Nombre, KgBolsa = req.KgBolsa, Tono = crudo.Tono, ProveedorId = e.ProveedorId });
                if (await GuardarAsync() is { } ch) return ch;   // hace falta el Id para el estante
            }
            if (!c.IsActive) c.Tono = crudo.Tono;   // estaba quitada: vuelve con el color que tiene hoy su crudo
            c.IsActive = true;
            var deltas = new List<CrudoLugares.Delta>();
            if (estante is not null) CrudoLugares.Cambiar(_db, c, await CrudoLugares.DeAsync(_db, c.Id), estante, req.Bolsas, deltas);
            e.Pendientes -= req.Mandadas;
            var merma = salieron - llegaron;
            CrudoLugares.Anotar(_db, c, "VUELTA", c.Bolsas + req.Bolsas, grupo, Operador,
                $"de {prov}{(estante is null ? "" : ", a " + estante.Codigo)} · salieron {CrudoLugares.N(salieron)} kg, llegaron {CrudoLugares.N(llegaron)} kg, merma {CrudoLugares.N(Math.Round(merma / salieron * 100, 1))}%", deltas);
            var m = _db.CafeCrudoMovimientos.Local.First(x => x.Grupo == grupo);
            m.EnvioId = e.Id; m.EnvioBolsas = req.Mandadas;
        }
        catch (CrudoLugares.ErrorCrudo ex) { return BadRequest(new { error = ex.Message }); }
        return await GuardarAsync() ?? Ok(new { grupo });
    }

    /// <summary>CrudoId: qué café de los crudos es; null = otro, que se escribe en Nombre.
    /// BajanCrudo: cuántas bolsas de ese crudo se descuentan (null = ninguna) y LugarId de dónde salen, igual que en Tosté.</summary>
    public record CargarElaboradoReq(int? CrudoId, string? Nombre, decimal Bolsas, decimal KgBolsa, string? Estante, decimal? BajanCrudo, int? LugarId);

    /// <summary>"Cargar elaborado": café que ya está elaborado y no pasó por la tostadora de la pantalla. Se deshace entero con su Grupo.</summary>
    [HttpPost("elaborado")]
    public async Task<IActionResult> CargarElaborado([FromBody] CargarElaboradoReq req)
    {
        if (req.Bolsas <= 0 || req.Bolsas > 2000 || !EsMedia(req.Bolsas)) return BadRequest(new { error = "Las bolsas van enteras o con media (por ejemplo 3 o 3,5)" });
        CafeCrudo? crudo = null;
        if (req.CrudoId is { } cid)
        {
            crudo = await _db.CafeCrudos.FirstOrDefaultAsync(x => x.Id == cid && x.IsActive && !x.Elaborado);
            if (crudo is null) return BadRequest(new { error = "Ese crudo ya no existe, actualizá la pantalla" });
        }
        var nombre = crudo?.Nombre ?? Limpio(req.Nombre);
        if (Validar(nombre, req.KgBolsa) is { } err) return BadRequest(new { error = err });
        if (req.BajanCrudo is { } b)
        {
            if (crudo is null) return BadRequest(new { error = "Elegí de qué crudo se descuentan" });
            if (b <= 0 || !EsMedia(b)) return BadRequest(new { error = "Las bolsas van enteras o con media (por ejemplo 3 o 3,5)" });
            if (b > crudo.Bolsas) return BadRequest(new { error = $"De {crudo.Nombre} crudo no alcanza: hay {CrudoLugares.N(crudo.Bolsas)}" });
            if (req.Bolsas * req.KgBolsa > b * crudo.KgBolsa) return BadRequest(new { error = $"No puede haber más kilos elaborados que los que salieron de crudo ({CrudoLugares.N(b * crudo.KgBolsa)} kg)" });
        }

        var grupo = Guid.NewGuid();
        try
        {
            var estante = string.IsNullOrWhiteSpace(req.Estante) ? null : await CrudoLugares.EstanteAsync(_db, req.Estante);
            var c = await _db.CafeCrudos.FirstOrDefaultAsync(x => x.Elaborado && x.Nombre == nombre && x.KgBolsa == req.KgBolsa);
            if (c is null)
            {
                _db.CafeCrudos.Add(c = new CafeCrudo
                {
                    // el estante necesita su Id: se guarda apagada y se prende con la carga, así si algo falla no aparece vacía
                    IsActive = false, Elaborado = true, Nombre = nombre, KgBolsa = req.KgBolsa,
                    Tono = crudo?.Tono ?? await _db.CafeCrudos.Where(x => x.Nombre == nombre && x.IsActive).Select(x => x.Tono).FirstOrDefaultAsync(),
                    ProveedorId = await _db.CafeProveedores.Where(p => p.IsActive && p.Nombre.StartsWith("CARTUJANO")).Select(p => (int?)p.Id).FirstOrDefaultAsync(),
                });
                if (await GuardarAsync() is { } ch) return ch;
            }
            if (c.Bolsas + req.Bolsas > MaxBolsas) return BadRequest(new { error = "Son demasiadas bolsas, revisá el número" });
            if (!c.IsActive && crudo is not null) c.Tono = crudo.Tono;
            c.IsActive = true;
            if (crudo is not null && req.BajanCrudo is { } bajan)
            {
                var dc = new List<CrudoLugares.Delta>();
                var de = CrudoLugares.Sacar(_db, crudo, await CrudoLugares.DeAsync(_db, crudo.Id), bajan, req.LugarId, dc);
                CrudoLugares.Anotar(_db, crudo, "ENVIO", crudo.Bolsas - bajan, grupo, Operador, "ya elaborado" + (dc.Count > 0 ? ", de " + de : ""), dc);
            }
            var deltas = new List<CrudoLugares.Delta>();
            if (estante is not null) CrudoLugares.Cambiar(_db, c, await CrudoLugares.DeAsync(_db, c.Id), estante, req.Bolsas, deltas);
            CrudoLugares.Anotar(_db, c, "COMPRA", c.Bolsas + req.Bolsas, grupo, Operador, estante is null ? null : "a " + estante.Codigo, deltas);
        }
        catch (CrudoLugares.ErrorCrudo ex) { return BadRequest(new { error = ex.Message }); }
        if (await GuardarAsync() is { } choque) return choque;
        return Ok(new { grupo });
    }

    // ───────────── 24/12: dónde está ─────────────

    public record MudarReq(int DesdeLugarId, string? Estante, decimal Bolsas);

    /// <summary>Pasa bolsas de un lugar a otro. DesdeLugarId 0 = las sin ubicar; Estante vacío = quedan sin ubicar.</summary>
    [HttpPost("{id:int}/mudar")]
    public async Task<IActionResult> Mudar(int id, [FromBody] MudarReq req)
    {
        var c = await _db.CafeCrudos.FirstOrDefaultAsync(x => x.Id == id && x.IsActive);
        if (c is null) return NotFound(new { error = "Ese crudo ya no existe" });
        try
        {
            var hacia = string.IsNullOrWhiteSpace(req.Estante) ? null : await CrudoLugares.EstanteAsync(_db, req.Estante);
            CrudoLugares.Mudar(_db, c, await CrudoLugares.DeAsync(_db, id), req.Bolsas, req.DesdeLugarId, hacia, Operador);
        }
        catch (CrudoLugares.ErrorCrudo ex) { return BadRequest(new { error = ex.Message }); }
        return await GuardarAsync() ?? Ok(new { id });
    }

    /// <summary>La bolsita con su tono, para el plano y el 3D (sin login: la ve también el celu que entra con PIN; no dice nada más).</summary>
    [HttpGet("bolsa/{tono}.svg")]
    [AllowAnonymous]
    public IActionResult BolsaSvg(string tono)
    {
        var elab = tono.EndsWith("-E");   // con la franja de elaborado
        if (!CrudoLugares.Colores.TryGetValue(elab ? tono[..^2] : tono, out var k)) return NotFound();
        var faja = elab ? "<path d=\"M14.5 38Q60 46 105.5 38L107 62Q60 69 13 62Z\" fill=\"#8c2f1b\"/>" : "";
        Response.Headers.CacheControl = "public, max-age=604800";
        return Content($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 120 140\" width=\"120\" height=\"140\"><path d=\"M23 21Q15 8 8 13Q6 23 17 31Q8 76 14 123Q16 133 29 132Q60 137 91 132Q104 133 106 123Q112 76 103 31Q114 23 112 13Q105 8 97 21Q60 28 23 21Z\" fill=\"{k.Tela}\" stroke=\"{k.Borde}\" stroke-width=\"3\"/><path d=\"M19 30Q60 38 101 30\" fill=\"none\" stroke=\"#f7ecd5\" stroke-width=\"4\" stroke-dasharray=\"8 5\"/>{faja}<g transform=\"translate(60 84) scale(1.7)\" fill=\"{k.Borde}\"><ellipse cx=\"-8\" rx=\"6\" ry=\"9\" transform=\"rotate(-25 -8 0)\"/><ellipse cx=\"8\" rx=\"6\" ry=\"9\" transform=\"rotate(25 8 0)\"/></g></svg>", "image/svg+xml");
    }

    // ───────────── 24/12: proveedor, comentarios y documentos ─────────────

    /// <summary>"CURITIBA SOCIEDAD DE RESPONSABILIDAD LIMITADA" → "CURITIBA".</summary>
    private static string? NombreCorto(string? n)
        => n is null ? null : System.Text.RegularExpressions.Regex.Replace(n.Trim(), @"[\s,]+(SOCIEDAD (DE RESPONSABILIDAD LIMITADA|ANONIMA)|S\.? ?R\.? ?L\.?|S\.? ?A\.?)$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>Solo id y nombre (Depósito no ve deudas ni datos). Sin búsqueda: los que ya venden crudo, con Nipper y Curitiba de entrada; para elaborar, Cartujano.</summary>
    [HttpGet("proveedores")]
    public async Task<IActionResult> Proveedores([FromQuery] string? q, [FromQuery] bool elaborado = false)
    {
        var qy = _db.CafeProveedores.AsNoTracking().Where(p => p.IsActive);
        var t = (q ?? "").Trim();
        qy = t.Length == 0
            ? elaborado ? qy.Where(p => p.Nombre.StartsWith("CARTUJANO") || _db.CafeCrudoEnvios.Any(e => e.ProveedorId == p.Id) || _db.CafeCrudos.Any(c => c.IsActive && c.Elaborado && c.ProveedorId == p.Id))
            : qy.Where(p => p.Nombre.StartsWith("NIPPER") || p.Nombre.StartsWith("CURITIBA") || _db.CafeCrudos.Any(c => c.IsActive && !c.Elaborado && c.ProveedorId == p.Id))
            : qy.Where(p => p.Nombre.Contains(t));
        var l = await qy.OrderBy(p => p.Nombre).Take(20).Select(p => new { p.Id, p.Nombre }).ToListAsync();
        return Ok(l.Select(p => new { p.Id, Nombre = NombreCorto(p.Nombre) }));
    }

    public record ProveedorReq(int? ProveedorId);
    [HttpPut("{id:int}/proveedor")]
    public async Task<IActionResult> CambiarProveedor(int id, [FromBody] ProveedorReq req)
    {
        var c = await _db.CafeCrudos.FirstOrDefaultAsync(x => x.Id == id && x.IsActive);
        if (c is null) return NotFound(new { error = "Ese crudo ya no existe" });
        if (req.ProveedorId is { } pid && !await _db.CafeProveedores.AnyAsync(p => p.Id == pid && p.IsActive)) return BadRequest(new { error = "Ese proveedor no existe" });
        c.ProveedorId = req.ProveedorId;
        return await GuardarAsync() ?? Ok(new { id });
    }

    [HttpGet("{id:int}/ficha")]
    public async Task<IActionResult> Ficha(int id) => Ok(new
    {
        comentarios = await _db.CafeCrudoComentarios.AsNoTracking().Where(x => x.CrudoId == id).OrderByDescending(x => x.Id)
            .Select(x => new { x.Id, x.Texto, x.Usuario, Fecha = x.CreatedAt }).ToListAsync(),
        archivos = await _db.CafeCrudoArchivos.AsNoTracking().Where(x => x.CrudoId == id).OrderByDescending(x => x.Id)
            .Select(x => new { x.Id, x.Nombre, x.Tamano, x.Usuario, Fecha = x.CreatedAt }).ToListAsync(),
    });

    public record ComentarioReq(string? Texto);
    [HttpPost("{id:int}/comentarios")]
    public async Task<IActionResult> Comentar(int id, [FromBody] ComentarioReq req)
    {
        var t = (req.Texto ?? "").Trim();
        if (t.Length == 0) return BadRequest(new { error = "Escribí el comentario" });
        if (t.Length > 500) return BadRequest(new { error = "El comentario es muy largo (hasta 500 letras)" });
        if (!await _db.CafeCrudos.AnyAsync(x => x.Id == id && x.IsActive)) return NotFound(new { error = "Ese crudo ya no existe" });
        _db.CafeCrudoComentarios.Add(new CafeCrudoComentario { CrudoId = id, Texto = t, Usuario = Operador });
        await _db.SaveChangesAsync();
        return Ok(new { id });
    }

    [HttpDelete("comentarios/{cid:int}")]
    public async Task<IActionResult> BorrarComentario(int cid)
    {
        var x = await _db.CafeCrudoComentarios.FirstOrDefaultAsync(x => x.Id == cid);
        if (x is null) return NotFound(new { error = "Ese comentario ya no estaba" });
        _db.CafeCrudoComentarios.Remove(x);
        await _db.SaveChangesAsync();
        await _audit.LogAsync("CafeCrudo", x.CrudoId.ToString(), "BORRAR COMENTARIO", $"{x.Usuario}: {x.Texto}");
        return Ok(new { id = cid });
    }

    private const string DirArchivos = "/data/files/crudo";
    private static readonly Dictionary<string, string> TiposArchivo = new()
    {
        [".pdf"] = "application/pdf", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".png"] = "image/png", [".webp"] = "image/webp", [".heic"] = "image/heic",
        [".doc"] = "application/msword", [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".xls"] = "application/vnd.ms-excel", [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
    };

    [HttpPost("{id:int}/archivos")]
    [RequestSizeLimit(26 * 1024 * 1024)]
    public async Task<IActionResult> Adjuntar(int id, IFormFile? file)
    {
        if (file is null || file.Length == 0) return BadRequest(new { error = "No llegó ningún archivo" });
        if (file.Length > 25 * 1024 * 1024) return BadRequest(new { error = "El archivo es muy grande (máximo 25 MB)" });
        var nombre = Path.GetFileName((file.FileName ?? "").Replace('\\', '/'));
        var ext = Path.GetExtension(nombre).ToLowerInvariant();
        if (!TiposArchivo.ContainsKey(ext)) return BadRequest(new { error = "Se puede adjuntar un PDF, una foto, un Word o un Excel" });
        if (nombre.Length > 200) nombre = nombre[..(200 - ext.Length)] + ext;
        if (!await _db.CafeCrudos.AnyAsync(x => x.Id == id && x.IsActive)) return NotFound(new { error = "Ese crudo ya no existe" });
        Directory.CreateDirectory(DirArchivos);
        var guardado = $"{Guid.NewGuid():N}{ext}";
        await using (var fs = System.IO.File.Create(Path.Combine(DirArchivos, guardado))) await file.CopyToAsync(fs);
        _db.CafeCrudoArchivos.Add(new CafeCrudoArchivo { CrudoId = id, Nombre = nombre, Archivo = guardado, Tamano = file.Length, Usuario = Operador });
        await _db.SaveChangesAsync();
        return Ok(new { id });
    }

    [HttpGet("archivos/{aid:int}")]
    public async Task<IActionResult> VerArchivo(int aid)
    {
        var a = await _db.CafeCrudoArchivos.AsNoTracking().FirstOrDefaultAsync(x => x.Id == aid);
        var ruta = a is null ? null : Path.Combine(DirArchivos, a.Archivo);
        if (ruta is null || !System.IO.File.Exists(ruta)) return NotFound(new { error = "Ese archivo ya no está" });
        var tipo = TiposArchivo[Path.GetExtension(a!.Archivo)];
        Response.Headers.XContentTypeOptions = "nosniff";
        // PDF y fotos se ven en el navegador; Word y Excel se bajan
        if (tipo == "application/pdf" || (tipo.StartsWith("image/") && tipo != "image/heic")) return PhysicalFile(ruta, tipo);
        return PhysicalFile(ruta, tipo, a.Nombre);
    }

    [HttpDelete("archivos/{aid:int}")]
    public async Task<IActionResult> BorrarArchivo(int aid)
    {
        var a = await _db.CafeCrudoArchivos.FirstOrDefaultAsync(x => x.Id == aid);
        if (a is null) return NotFound(new { error = "Ese archivo ya no estaba" });
        _db.CafeCrudoArchivos.Remove(a);
        await _db.SaveChangesAsync();
        try { System.IO.File.Delete(Path.Combine(DirArchivos, a.Archivo)); } catch { }
        await _audit.LogAsync("CafeCrudo", a.CrudoId.ToString(), "BORRAR ARCHIVO", a.Nombre);
        return Ok(new { id = aid });
    }

    private async Task<IActionResult?> GuardarAsync()
    {
        try { await _db.SaveChangesAsync(); return null; }
        catch (DbUpdateConcurrencyException)
        { return Conflict(new { error = "Otra persona cargó bolsas recién. Fijate cuánto hay ahora y probá de nuevo." }); }
        catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 })
        { return Conflict(new { error = ex.InnerException.Message.Contains("UX_CafeCrudoUbi") ? "Otra persona movió bolsas recién. Fijate cómo quedó y probá de nuevo." : "Ya existe otro con ese nombre" }); }
    }

    private static string Limpio(string? s) => string.Join(' ', (s ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    private static string? Validar(string nombre, decimal kg)
        => nombre.Length == 0 ? "Poné el nombre de la variedad"
         : nombre.Length > 30 ? "El nombre es muy largo (hasta 30 letras)"
         : kg < 1 || kg > 1000 ? "Poné los kilos por bolsa"
         : null;
}
