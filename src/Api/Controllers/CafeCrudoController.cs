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
    public record MoverReq(string? Tipo, List<ItemReq>? Items, int? ProveedorId = null, decimal? KgTostados = null, string? Quien = null);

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
        var cs = await _db.CafeCrudos.AsNoTracking().Where(c => c.IsActive).OrderBy(c => c.Orden ?? int.MaxValue).ThenBy(c => c.Nombre)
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

    public record OrdenReq(List<int>? Ids);
    /// <summary>31/12: cómo se ven ordenadas las bolsas (el mismo orden para todos). Van todas las de la lista, en orden.</summary>
    [HttpPost("orden")]
    public async Task<IActionResult> Ordenar([FromBody] OrdenReq req)
    {
        var ids = req.Ids ?? new();
        if (ids.Count == 0 || ids.Count > 500 || ids.Distinct().Count() != ids.Count) return BadRequest(new { error = "No se entendió el orden, actualizá la pantalla" });
        foreach (var c in await _db.CafeCrudos.Where(c => ids.Contains(c.Id)).ToListAsync()) c.Orden = ids.IndexOf(c.Id);
        return await GuardarAsync() ?? Ok(new { ids.Count });
    }

    [HttpGet("historial")]
    public async Task<IActionResult> Historial()
        => Ok(await (from m in _db.CafeCrudoMovimientos.AsNoTracking()
                     join c in _db.CafeCrudos.AsNoTracking() on m.CrudoId equals c.Id
                     orderby m.Id descending
                     select new MovimientoDto(m.Id, c.Nombre, m.Tipo, m.Antes, m.Despues, m.Grupo, m.Usuario, m.CreatedAt, m.Detalle, c.Elaborado))
            .Take(150).ToListAsync());

    /// <summary>30/12: historial completo por café, en kilos, con la merma y el resumen que tiene que cerrar.</summary>
    [HttpGet("recorrido")]
    public async Task<IActionResult> Recorrido() => Ok(await CrudoHistorial.ArmarAsync(_db));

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
        if (await _db.CafeCrudos.AnyAsync(x => x.Id != id && x.Nombre == nombre && x.Elaborado == c.Elaborado && (!c.Elaborado || (x.KgBolsa == req.KgBolsa && x.ProveedorId == c.ProveedorId))))
            return BadRequest(new { error = $"Ya hay otro llamado {nombre}" });

        var antes = $"{c.Nombre} · {c.KgBolsa:0.##} kg · {c.Bolsas:0.##} bolsas";
        // el crudo y sus elaborados son el mismo café: cambian de nombre juntos, si no el historial se parte
        var familia = await _db.CafeCrudos.Where(x => x.Id != id && x.Nombre == c.Nombre && (x.Elaborado || c.Elaborado)).ToListAsync();
        if (c.Nombre != nombre && familia.Count > 0)
        {
            var ids = familia.Select(x => x.Id).Append(id).ToList();
            var otros = await _db.CafeCrudos.Where(x => x.IsActive && x.Nombre == nombre && !ids.Contains(x.Id)).ToListAsync();
            if (familia.Any(f => otros.Any(o => o.Elaborado == f.Elaborado && (!f.Elaborado || (o.KgBolsa == f.KgBolsa && o.ProveedorId == f.ProveedorId)))))
                return BadRequest(new { error = $"Ya hay otro llamado {nombre}" });
            foreach (var f in familia) f.Nombre = nombre;
        }
        var kgAntes = c.Bolsas * c.KgBolsa;
        var pesoAntes = c.KgBolsa;
        c.Nombre = nombre; c.KgBolsa = req.KgBolsa;
        var peso = pesoAntes == c.KgBolsa ? null : $"cada bolsa pasó de {CrudoLugares.N(pesoAntes)} a {CrudoLugares.N(c.KgBolsa)} kg";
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
            CrudoLugares.Anotar(_db, c, "CORRECCION", nuevas, Guid.NewGuid(), Operador, peso, deltas, nuevas * c.KgBolsa - kgAntes);
        }
        else if (peso is not null && c.Bolsas > 0)
            CrudoLugares.Anotar(_db, c, "CORRECCION", c.Bolsas, Guid.NewGuid(), Operador, peso, null, c.Bolsas * c.KgBolsa - kgAntes);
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
        if (await _db.CafeCrudoTostadas.AnyAsync(t => t.TerminadaAt == null && _db.CafeCrudoMovimientos.Any(m => m.Grupo == t.Grupo && m.CrudoId == id)))
            return BadRequest(new { error = $"{c.Nombre} se está tostando. Marcá primero que terminó." });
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

        // kilos que salieron de la tostadora: opcional. Si fue mezcla, la merma se reparte según lo que puso cada uno
        var kgCrudo = items.Sum(i => i.Bolsas * crudos[i.Id].KgBolsa);
        decimal? merma = null;
        if (req.KgTostados is { } kt && req.Tipo == "TUESTE")
        {
            if (crudos.Values.Any(c => c.Elaborado)) return BadRequest(new { error = "Ese café ya está elaborado" });
            if (kt <= 0 || decimal.Round(kt, 2) != kt) return BadRequest(new { error = "Revisá los kilos que salieron tostados" });
            if (kt > kgCrudo) return BadRequest(new { error = $"No pueden salir más kilos de los que pusiste ({CrudoLugares.N(kgCrudo)} kg)" });
            merma = kgCrudo - kt;
        }
        // con Quien queda en la tostadora hasta que avisen que terminó (pantallas viejas abiertas no lo mandan: se anota ya tostado)
        var quien = Limpio(req.Quien);
        if (quien.Length > 0)
        {
            if (req.Tipo != "TUESTE" || crudos.Values.Any(c => c.Elaborado)) return BadRequest(new { error = "Solo se tuesta café crudo" });
            if (quien.Length > 60) return BadRequest(new { error = "El nombre es muy largo" });
        }

        var grupo = Guid.NewGuid();
        var movs = new List<CafeCrudoMovimiento>();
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
                movs.Add(CrudoLugares.Anotar(_db, c, req.Tipo, queda, grupo, Operador, detalle, deltas));
            }
            if (merma is { } mt) RepartirMerma(movs, mt);
            if (quien.Length > 0)
                _db.CafeCrudoTostadas.Add(new CafeCrudoTostada { Grupo = grupo, Quien = quien, Usuario = Operador });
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
        if (movs.Count == 0 || movs.Any(m => m.Tipo is not ("COMPRA" or "TUESTE" or "ENVIO" or "VUELTA" or "TOSTADO"))) return NotFound(new { error = "No encontré esa carga" });
        var ids = movs.Select(m => m.CrudoId).ToList();
        var crudos = await _db.CafeCrudos.Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id);
        foreach (var e in await _db.CafeCrudoEnvios.Where(e => e.Grupo == grupo).ToListAsync())
        {
            if (e.Pendientes != e.Bolsas) return BadRequest(new { error = "Ya volvió una parte de ese envío, no se puede anular." });
            e.Pendientes = 0;
        }
        // si estaba en la tostadora, sale
        if (await _db.CafeCrudoTostadas.FirstOrDefaultAsync(t => t.Grupo == grupo) is { TerminadaAt: null } tos) tos.TerminadaAt = DateTime.UtcNow;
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

    /// <summary>La merma de una mezcla se reparte según los kilos que puso cada café.</summary>
    private static void RepartirMerma(List<CafeCrudoMovimiento> movs, decimal merma)
    {
        var total = movs.Sum(m => m.Kg ?? 0);
        var falta = merma;
        foreach (var m in movs)
        {
            m.Merma = m == movs[^1] ? falta : decimal.Round(merma * (m.Kg ?? 0) / total, 2);
            falta -= m.Merma.Value;
        }
    }

    // ───────────── 31/12: tostándose acá ─────────────
    // Todo lo de "tostadas" lo usa también la tablet del tostadero: es lo ÚNICO del crudo que su usuario puede pedir
    // (TostaderoScopeMiddleware). No agregar acá nada que muestre proveedores ni que toque otra cosa.

    /// <summary>Lo que está ahora en la tostadora propia.</summary>
    [HttpGet("tostadas")]
    public async Task<IActionResult> Tostadas()
    {
        var ts = await _db.CafeCrudoTostadas.AsNoTracking().Where(t => t.TerminadaAt == null).OrderBy(t => t.Id).ToListAsync();
        var gs = ts.Select(t => t.Grupo).ToList();
        var ms = await (from m in _db.CafeCrudoMovimientos.AsNoTracking()
                        join c in _db.CafeCrudos on m.CrudoId equals c.Id
                        where gs.Contains(m.Grupo) && m.Tipo == "TUESTE"
                        orderby m.Id
                        select new { m.Grupo, c.Nombre, c.Tono, Bolsas = m.Antes - m.Despues, Kg = -(m.Kg ?? 0) }).ToListAsync();
        return Ok(ts.Select(t => new { t.Id, t.Grupo, t.Quien, Fecha = t.CreatedAt,
            Cafes = ms.Where(m => m.Grupo == t.Grupo).Select(m => new { m.Nombre, m.Tono, m.Bolsas, m.Kg }) }));
    }

    /// <summary>Qué crudo hay para tostar (la tablet no ve proveedores ni documentos).</summary>
    [HttpGet("tostadas/crudos")]
    public async Task<IActionResult> CrudosParaTostar()
        => Ok(await _db.CafeCrudos.AsNoTracking().Where(c => c.IsActive && !c.Elaborado && c.Bolsas > 0).OrderBy(c => c.Orden ?? int.MaxValue).ThenBy(c => c.Nombre)
            .Select(c => new { c.Id, c.Nombre, c.Tono, c.KgBolsa, c.Bolsas }).ToListAsync());

    public record TostarReq(string? Quien, List<ItemReq>? Items);
    /// <summary>"Empecé a tostar": bajan las bolsas y queda en la tostadora.</summary>
    [HttpPost("tostadas")]
    public async Task<IActionResult> Tostar([FromBody] TostarReq req)
        => Limpio(req.Quien).Length == 0 ? BadRequest(new { error = "Elegí quién tuesta" })
         : await Mover(new MoverReq("TUESTE", req.Items, Quien: req.Quien));

    /// <summary>Lineas: las bolsas que salieron, un renglón por peso. Kg solo: pantalla vieja abierta, entra como una bolsa. Nada = no se pesó.</summary>
    public record TermineReq(decimal? Kg, string? Comentario = null, List<LineaReq>? Lineas = null);

    private const string Propio = CrudoHistorial.Propio;
    private async Task<int> ProveedorPropioAsync()
    {
        var p = await _db.CafeProveedores.Where(x => x.Nombre == Propio).OrderByDescending(x => x.IsActive).FirstOrDefaultAsync();
        if (p is null) { _db.CafeProveedores.Add(p = new CafeProveedor { Nombre = Propio }); await _db.SaveChangesAsync(); }
        return p.Id;
    }

    /// <summary>Cómo se llama lo que sale: el mismo café o, si fue mezcla, "MOKA + SANTOS 4" (siempre en el mismo orden, hasta 30 letras).</summary>
    internal static string NombreMezcla(IEnumerable<string> cafes)
    {
        var l = cafes.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        var junto = string.Join(" + ", l);
        if (junto.Length <= 30) return junto;
        var c = (30 - 3 * (l.Count - 1)) / l.Count;
        return c < 2 ? $"MEZCLA DE {l.Count} CAFES" : string.Join(" + ", l.Select(x => x.Length > c ? x[..c].Trim() : x));
    }

    /// <summary>"Terminé": las bolsas que salieron entran a Elaborado (de FRIKAF) y con sus kilos sale la merma. Sin pesar no entra nada.</summary>
    [HttpPost("tostadas/{tid:int}/termine")]
    public async Task<IActionResult> Termine(int tid, [FromBody] TermineReq req)
    {
        var t = await _db.CafeCrudoTostadas.FirstOrDefaultAsync(x => x.Id == tid);
        if (t is null || t.TerminadaAt is not null) return BadRequest(new { error = "Esa tostada ya estaba terminada, actualizá la pantalla" });
        var movs = await _db.CafeCrudoMovimientos.Where(m => m.Grupo == t.Grupo && m.Tipo == "TUESTE").OrderBy(m => m.Id).ToListAsync();
        var puso = -movs.Sum(m => m.Kg ?? 0);
        if (Nota(req.Comentario) is { Length: > 500 }) return BadRequest(new { error = "El comentario es muy largo (hasta 500 letras)" });
        var lineas = req.Lineas ?? (req.Kg is { } k ? new() { new(1, k, null) } : null);
        if (lineas is not null)
        {
            if (ProblemaLineas(lineas) is { } mal) return BadRequest(new { error = mal });
            var kg = lineas.Sum(l => l.Bolsas * l.KgBolsa);
            if (kg > puso) return BadRequest(new { error = $"No pueden salir más kilos de los que pusiste ({CrudoLugares.N(puso)} kg)" });
            var ids = movs.Select(m => m.CrudoId).ToList();
            var cafes = await _db.CafeCrudos.AsNoTracking().Where(c => ids.Contains(c.Id)).ToListAsync();
            try
            {
                var (_, fallo) = await EntrarElaboradoAsync(NombreMezcla(cafes.Select(c => c.Nombre)), cafes.First(c => c.Id == ids[0]).Tono, await ProveedorPropioAsync(), lineas, "TOSTADO", t.Grupo, null);
                if (fallo is not null) return fallo;
            }
            catch (CrudoLugares.ErrorCrudo ex) { return BadRequest(new { error = ex.Message }); }
            RepartirMerma(movs, puso - kg);
            t.KgTostados = kg;
        }
        if (movs.Count > 0) movs[0].Comentario = Nota(req.Comentario);
        t.TerminadaAt = DateTime.UtcNow;
        return await GuardarAsync() ?? Ok(new { id = tid });
    }

    /// <summary>Se equivocaron al terminar: vuelve a la tostadora, lo que entró a Elaborado sale y se borran los kilos y el comentario.</summary>
    [HttpPost("tostadas/{tid:int}/reabrir")]
    public async Task<IActionResult> Reabrir(int tid)
    {
        var t = await _db.CafeCrudoTostadas.FirstOrDefaultAsync(x => x.Id == tid);
        if (t?.TerminadaAt is null || t.TerminadaAt < DateTime.UtcNow.AddHours(-12)) return BadRequest(new { error = "Esa tostada ya no se puede reabrir" });
        var movs = await _db.CafeCrudoMovimientos.Where(m => m.Grupo == t.Grupo).ToListAsync();
        if (movs.Any(m => m.Tipo == "DESHECHO")) return BadRequest(new { error = "Esa tostada se anuló" });
        foreach (var m in movs.Where(m => m.Tipo == "TOSTADO"))
        {
            var c = await _db.CafeCrudos.FirstAsync(x => x.Id == m.CrudoId);
            var no = BadRequest(new { error = $"Ya se usaron o se movieron bolsas de {c.Nombre} elaborado. Corregilo en la oficina, con “editar”." });
            var queda = c.Bolsas - (m.Despues - m.Antes);
            var lugares = await CrudoLugares.DeAsync(_db, c.Id);
            try
            {
                foreach (var d in System.Text.Json.JsonSerializer.Deserialize<List<CrudoLugares.Delta>>(m.Lugares ?? "[]")!)
                    if (await _db.DepositoPlanoElementos.FirstOrDefaultAsync(e => e.Id == d.E) is { } rack)
                        CrudoLugares.Cambiar(_db, c, lugares, new CrudoLugares.Estante(rack, d.C, d.P, d.N), -d.D, new());
            }
            catch (CrudoLugares.ErrorCrudo) { return no; }
            if (queda < 0 || lugares.Sum(l => l.Bolsas) > queda) return no;
            c.Bolsas = queda;
            // la fila nació con esta carga: no queda una tarjeta vacía
            if (queda == 0 && !await _db.CafeCrudoMovimientos.AnyAsync(x => x.CrudoId == c.Id && x.Id != m.Id)) c.IsActive = false;
            _db.CafeCrudoMovimientos.Remove(m);
        }
        foreach (var m in movs.Where(m => m.Tipo != "TOSTADO")) { m.Merma = null; m.Comentario = null; }
        t.KgTostados = null; t.TerminadaAt = null;
        return await GuardarAsync() ?? Ok(new { id = tid });
    }

    /// <summary>Se marcó por error: las bolsas vuelven al crudo. Solo mientras está en la tostadora.</summary>
    [HttpPost("tostadas/{tid:int}/anular")]
    public async Task<IActionResult> AnularTostada(int tid)
    {
        var t = await _db.CafeCrudoTostadas.AsNoTracking().FirstOrDefaultAsync(x => x.Id == tid);
        return t is null || t.TerminadaAt is not null ? BadRequest(new { error = "Esa tostada ya estaba terminada, actualizá la pantalla" }) : await Deshacer(t.Grupo);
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

    /// <summary>Un renglón de bolsas iguales: cuántas, de cuántos kilos cada una y a qué estante van (null = sin ubicar).</summary>
    public record LineaReq(decimal Bolsas, decimal KgBolsa, string? Estante);

    /// <summary>Mandadas: cuántas de las que salieron se dan por vueltas. Lineas: lo que llegó de verdad, un renglón por peso.
    /// Bolsas / KgBolsa / Estante: pantalla vieja abierta, equivale a un solo renglón.</summary>
    public record VueltaReq(decimal Mandadas, decimal Bolsas = 0, decimal KgBolsa = 0, string? Estante = null, List<LineaReq>? Lineas = null, string? Comentario = null);

    private static string? ProblemaLineas(List<LineaReq> ls)
        => ls.Count == 0 || ls.Any(l => l.Bolsas <= 0 || l.Bolsas > 2000 || !EsMedia(l.Bolsas)) ? "Las bolsas van enteras o con media (por ejemplo 3 o 3,5)"
         : ls.Count > 100 ? "Son demasiados renglones"
         : ls.Any(l => l.KgBolsa < 1 || l.KgBolsa > 1000 || decimal.Round(l.KgBolsa, 2) != l.KgBolsa) ? "Poné los kilos de cada bolsa"
         : null;

    /// <summary>Entran bolsas elaboradas. Cada peso de cada tostadero es una fila de Cafe_Crudos (la pantalla las junta en una sola tarjeta).
    /// Devuelve los movimientos anotados; falta GuardarAsync. Puede tirar ErrorCrudo.</summary>
    private async Task<(List<CafeCrudoMovimiento> Movs, IActionResult? Error)> EntrarElaboradoAsync(string nombre, string? tono, int? proveedorId, List<LineaReq> lineas, string tipo, Guid grupo, string? de)
    {
        var movs = new List<CafeCrudoMovimiento>();
        // primero los estantes: si uno está mal, no se creó nada
        var estantes = new Dictionary<string, CrudoLugares.Estante>();
        foreach (var cod in lineas.Select(l => l.Estante).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct())
            estantes[cod!] = await CrudoLugares.EstanteAsync(_db, cod!);
        // segundo las filas de los pesos nuevos, todas juntas y apagadas (el estante necesita su Id): se prenden con la carga,
        // así si algo falla no queda nada a la vista ni media vuelta guardada
        var filas = new Dictionary<decimal, CafeCrudo>();
        foreach (var kg in lineas.Select(l => l.KgBolsa).Distinct())
        {
            var c = await _db.CafeCrudos.FirstOrDefaultAsync(x => x.Elaborado && x.Nombre == nombre && x.KgBolsa == kg && x.ProveedorId == proveedorId);
            if (c is null)
                _db.CafeCrudos.Add(c = new CafeCrudo { IsActive = false, Elaborado = true, Nombre = nombre, KgBolsa = kg, Tono = tono, ProveedorId = proveedorId });
            filas[kg] = c;
        }
        if (await GuardarAsync() is { } ch) return (movs, ch);
        foreach (var g in lineas.GroupBy(l => l.KgBolsa))
        {
            var c = filas[g.Key];
            var suma = g.Sum(l => l.Bolsas);
            if (c.Bolsas + suma > MaxBolsas) return (movs, BadRequest(new { error = "Son demasiadas bolsas, revisá el número" }));
            if (!c.IsActive) c.Tono = tono;   // estaba quitada: vuelve con el color que tiene hoy su crudo
            c.IsActive = true;
            var deltas = new List<CrudoLugares.Delta>();
            var lugares = await CrudoLugares.DeAsync(_db, c.Id);
            foreach (var l in g.Where(l => !string.IsNullOrWhiteSpace(l.Estante)))
                CrudoLugares.Cambiar(_db, c, lugares, estantes[l.Estante!], l.Bolsas, deltas);
            var a = string.Join(" + ", g.Where(l => !string.IsNullOrWhiteSpace(l.Estante)).Select(l => estantes[l.Estante!].Codigo).Distinct());
            var detalle = string.Join(", ", new[] { de, a.Length > 0 ? "a " + a : null }.Where(x => x is not null));
            movs.Add(CrudoLugares.Anotar(_db, c, tipo, c.Bolsas + suma, grupo, Operador, detalle.Length > 0 ? detalle : null, deltas));
        }
        return (movs, null);
    }

    [HttpPost("envios/{eid:int}/vuelta")]
    public async Task<IActionResult> Vuelta(int eid, [FromBody] VueltaReq req)
    {
        var lineas = req.Lineas ?? new() { new(req.Bolsas, req.KgBolsa, req.Estante) };
        if (ProblemaLineas(lineas) is { } mal) return BadRequest(new { error = mal });
        if (Nota(req.Comentario) is { Length: > 500 }) return BadRequest(new { error = "El comentario es muy largo (hasta 500 letras)" });
        var e = await _db.CafeCrudoEnvios.FirstOrDefaultAsync(x => x.Id == eid);
        if (e is null || e.Pendientes <= 0) return BadRequest(new { error = "Ese envío ya está cerrado, actualizá la pantalla" });
        if (req.Mandadas <= 0 || !EsMedia(req.Mandadas) || req.Mandadas > e.Pendientes) return BadRequest(new { error = $"Afuera quedan {CrudoLugares.Bol(e.Pendientes)}" });
        var salieron = req.Mandadas * e.KgBolsa;
        var llegaron = lineas.Sum(l => l.Bolsas * l.KgBolsa);
        if (llegaron > salieron) return BadRequest(new { error = $"No pueden volver más kilos de los que mandaste ({CrudoLugares.N(salieron)} kg)" });

        var crudo = await _db.CafeCrudos.AsNoTracking().FirstAsync(x => x.Id == e.CrudoId);
        var prov = NombreCorto(await _db.CafeProveedores.Where(p => p.Id == e.ProveedorId).Select(p => p.Nombre).FirstOrDefaultAsync());
        var grupo = Guid.NewGuid();
        try
        {
            var (movs, err) = await EntrarElaboradoAsync(crudo.Nombre, crudo.Tono, e.ProveedorId, lineas, "VUELTA", grupo, $"de {prov}");
            if (err is not null) return err;
            foreach (var m in movs) { m.EnvioId = e.Id; m.EnvioBolsas = 0; }
            // lo que cierra del envío y la merma van una sola vez, en el primer renglón
            movs[0].EnvioBolsas = req.Mandadas;
            movs[0].Merma = salieron - llegaron;
            movs[0].Comentario = Nota(req.Comentario);
            e.Pendientes -= req.Mandadas;
        }
        catch (CrudoLugares.ErrorCrudo ex) { return BadRequest(new { error = ex.Message }); }
        return await GuardarAsync() ?? Ok(new { grupo });
    }

    /// <summary>CrudoId: qué café de los crudos es; null = otro, que se escribe en Nombre. Lineas: un renglón por peso.
    /// BajanCrudo: cuántas bolsas de ese crudo se descuentan (null = ninguna) y LugarId de dónde salen, igual que en Tosté.</summary>
    public record CargarElaboradoReq(int? CrudoId, string? Nombre, decimal Bolsas = 0, decimal KgBolsa = 0, string? Estante = null, decimal? BajanCrudo = null, int? LugarId = null, List<LineaReq>? Lineas = null, int? ProveedorId = null);

    /// <summary>"Cargar elaborado": café que ya está elaborado y no pasó por la tostadora de la pantalla. Se deshace entero con su Grupo.</summary>
    [HttpPost("elaborado")]
    public async Task<IActionResult> CargarElaborado([FromBody] CargarElaboradoReq req)
    {
        var lineas = req.Lineas ?? new() { new(req.Bolsas, req.KgBolsa, req.Estante) };
        if (ProblemaLineas(lineas) is { } mal) return BadRequest(new { error = mal });
        CafeCrudo? crudo = null;
        if (req.CrudoId is { } cid)
        {
            crudo = await _db.CafeCrudos.FirstOrDefaultAsync(x => x.Id == cid && x.IsActive && !x.Elaborado);
            if (crudo is null) return BadRequest(new { error = "Ese crudo ya no existe, actualizá la pantalla" });
        }
        var nombre = crudo?.Nombre ?? Limpio(req.Nombre);
        if (Validar(nombre, lineas[0].KgBolsa) is { } err) return BadRequest(new { error = err });
        var kilos = lineas.Sum(l => l.Bolsas * l.KgBolsa);
        if (req.BajanCrudo is { } b)
        {
            if (crudo is null) return BadRequest(new { error = "Elegí de qué crudo se descuentan" });
            if (b <= 0 || !EsMedia(b)) return BadRequest(new { error = "Las bolsas van enteras o con media (por ejemplo 3 o 3,5)" });
            if (b > crudo.Bolsas) return BadRequest(new { error = $"De {crudo.Nombre} crudo no alcanza: hay {CrudoLugares.N(crudo.Bolsas)}" });
            if (kilos > b * crudo.KgBolsa) return BadRequest(new { error = $"No puede haber más kilos elaborados que los que salieron de crudo ({CrudoLugares.N(b * crudo.KgBolsa)} kg)" });
        }

        var grupo = Guid.NewGuid();
        try
        {
            var tono = crudo is not null ? crudo.Tono : await _db.CafeCrudos.Where(x => x.Nombre == nombre && x.IsActive).Select(x => x.Tono).FirstOrDefaultAsync();
            var prov = req.ProveedorId ?? await _db.CafeProveedores.Where(p => p.IsActive && p.Nombre.StartsWith("CARTUJANO")).Select(p => (int?)p.Id).FirstOrDefaultAsync();
            if (req.ProveedorId is not null && !await _db.CafeProveedores.AnyAsync(p => p.Id == prov && p.IsActive)) return BadRequest(new { error = "Ese tostadero no existe" });
            var (movs, fallo) = await EntrarElaboradoAsync(nombre, tono, prov, lineas, "COMPRA", grupo, null);
            if (fallo is not null) return fallo;
            if (crudo is not null && req.BajanCrudo is { } bajan)
            {
                var dc = new List<CrudoLugares.Delta>();
                var de = CrudoLugares.Sacar(_db, crudo, await CrudoLugares.DeAsync(_db, crudo.Id), bajan, req.LugarId, dc);
                CrudoLugares.Anotar(_db, crudo, "ENVIO", crudo.Bolsas - bajan, grupo, Operador, "ya elaborado" + (dc.Count > 0 ? ", de " + de : ""), dc);
                movs[0].Merma = bajan * crudo.KgBolsa - kilos;
            }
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
    internal static string? NombreCorto(string? n)
        => n is null ? null : System.Text.RegularExpressions.Regex.Replace(n.Trim(), @"[\s,]+(SOCIEDAD (DE RESPONSABILIDAD LIMITADA|ANONIMA)|S\.? ?R\.? ?L\.?|S\.? ?A\.?)$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>Solo id y nombre (Depósito no ve deudas ni datos). Sin búsqueda: los que ya venden crudo, con Nipper y Curitiba de entrada; para elaborar, Cartujano y Ariel.</summary>
    [HttpGet("proveedores")]
    public async Task<IActionResult> Proveedores([FromQuery] string? q, [FromQuery] bool elaborado = false)
    {
        var qy = _db.CafeProveedores.AsNoTracking().Where(p => p.IsActive);
        var t = (q ?? "").Trim();
        qy = t.Length == 0
            ? elaborado ? qy.Where(p => p.Nombre.StartsWith("CARTUJANO") || p.Nombre == "ARIEL" || _db.CafeCrudoEnvios.Any(e => e.ProveedorId == p.Id) || _db.CafeCrudos.Any(c => c.IsActive && c.Elaborado && c.ProveedorId == p.Id))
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
        if (c.Elaborado && await _db.CafeCrudos.AnyAsync(x => x.Id != id && x.Elaborado && x.Nombre == c.Nombre && x.KgBolsa == c.KgBolsa && x.ProveedorId == req.ProveedorId))
            return BadRequest(new { error = "Ya hay bolsas de ese café, con ese peso y de ese tostadero" });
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

    private static string? Nota(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    private static string Limpio(string? s) => string.Join(' ', (s ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    private static string? Validar(string nombre, decimal kg)
        => nombre.Length == 0 ? "Poné el nombre de la variedad"
         : nombre.Length > 30 ? "El nombre es muy largo (hasta 30 letras)"
         : kg < 1 || kg > 1000 ? "Poné los kilos por bolsa"
         : null;
}
