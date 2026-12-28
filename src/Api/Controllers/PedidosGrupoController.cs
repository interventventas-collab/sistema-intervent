using Api.Data;
using Api.Models;
using Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Api.Controllers;

/// <summary>21/12/2026 — ventanita "Pedidos de Osmar" (Nueva venta y Depósito). Ver Services/PedidosGrupoService.cs.</summary>
[ApiController]
[Route("api/pedidos-grupo")]
[Authorize]
public class PedidosGrupoController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly PedidosGrupoService _svc;
    private readonly ILogger<PedidosGrupoController> _log;
    public PedidosGrupoController(AppDbContext db, PedidosGrupoService svc, ILogger<PedidosGrupoController> log) { _db = db; _svc = svc; _log = log; }

    private string Quien() => Request.Headers["X-Operator-Name"].FirstOrDefault() is { Length: > 0 } op ? op.Trim() : (User.Identity?.Name ?? "?");

    public record ParteDto(int Id, string Texto, List<string> Fotos, string? Documento, bool SinFoto, DateTime Cuando);
    public record PedidoDto(int Id, string? Autor, bool Mio, DateTime Cuando, List<ParteDto> Partes, string? Estado,
        int? VentaId, string? VentaNumero, string? VentaCliente, string? MarcadoPor, DateTime? MarcadoAt, string? Reaccion, string? ReaccionDetalle,
        string? Tipo, int? SigueA, List<PedidoGrupoLector.Sugerido> Clientes, bool ClienteSeguro, string? ReaccionEmoji);
    public record EstadoDto(string Grupo, bool Activo, bool Leyendo, DateTime? LeidoAt, string? Error, int SinCargar, List<PedidoDto> Pedidos);
    public record MarcarRequest(int VentaId);
    public record MarcarVariosRequest(List<int> Ids, int VentaId);

    /// <summary>Lo que se ve en la ventanita. Solo muestra lo ya leído: mirar NO hace leer el grupo (se lee cada 1 hora o con el botón).</summary>
    [HttpGet]
    public async Task<IActionResult> Ver()
    {
        var activo = await _svc.ActivoAsync(_db);
        var grupo = await PedidosGrupoService.GrupoAsync(_db);
        var desde = DateTime.UtcNow.AddDays(-PedidosGrupoService.DiasQueSeVen);
        var ms = await _db.PedidosGrupo.AsNoTracking().Where(m => m.Grupo == grupo && m.Cuando >= desde).ToListAsync();
        var pedidos = PedidosGrupoService.Ordenar(ms);
        // La sugerencia de cliente es una ayuda: si falla, los pedidos se ven igual.
        Dictionary<int, PedidoGrupoLector.Resultado> sug = new();
        try { sug = await _svc.SugerirClientesAsync(_db, ms.Where(m => m.Estado is null)); }
        catch (Exception ex) { _log.LogWarning(ex, "[pedidos grupo] sugerir cliente"); }
        var ventaIds = ms.Select(m => m.VentaId).OfType<int>().Distinct().ToList();
        var ventas = await _db.CafeVentas.AsNoTracking().Where(v => ventaIds.Contains(v.Id))
            .Select(v => new { v.Id, v.Numero, v.ClienteNombreSnapshot }).ToDictionaryAsync(v => v.Id);
        var lista = pedidos.Select(p =>
        {
            var c = p.M;
            var v = c.VentaId is int vid && ventas.TryGetValue(vid, out var x) ? x : null;
            var s = sug.GetValueOrDefault(c.Id, PedidoGrupoLector.Nada);
            return new PedidoDto(c.Id, c.Autor, c.Mio, c.Cuando,
                new() { new ParteDto(c.Id, c.Texto, PedidosGrupoService.FotosDe(c), c.Documento, c.SinFoto, c.Cuando) },
                c.Estado, c.VentaId, v?.Numero, v?.ClienteNombreSnapshot, c.MarcadoPor, c.MarcadoAt, c.Reaccion, c.ReaccionDetalle,
                PedidoGrupoLector.Tipo(c.Texto), p.SigueA, s.Clientes, s.Seguro, c.ReaccionEmoji);
        }).ToList();
        return Ok(new EstadoDto(grupo, activo, _svc.Leyendo, _svc.LeidoAt, _svc.Error, lista.Count(p => p.Estado is null), lista));
    }

    [HttpPost("leer")]
    public async Task<IActionResult> LeerYa()
    {
        if (!await _svc.ActivoAsync(_db)) return BadRequest(new { error = "La lectura del grupo está apagada en esta versión" });
        _svc.Leer();
        return Ok();
    }

    /// <summary>Estos mensajes quedaron cargados en esta venta: se anota y a cada uno se le pone 💻 en el grupo.</summary>
    [HttpPost("cargadas")]
    public async Task<IActionResult> Cargadas([FromBody] MarcarVariosRequest r)
    {
        var ids = (r.Ids ?? new()).Distinct().ToList();
        var ms = await _db.PedidosGrupo.Where(x => ids.Contains(x.Id)).ToListAsync();
        if (ids.Count == 0 || ms.Count != ids.Count) return NotFound(new { error = "No encontré ese pedido" });
        var v = await _db.CafeVentas.AsNoTracking().Where(x => x.Id == r.VentaId).Select(x => new { x.Id, x.Numero }).FirstOrDefaultAsync();
        if (v is null) return BadRequest(new { error = "No encontré esa venta" });
        var reaccionar = false;
        foreach (var m in ms)
        {
            m.Estado = "CARGADA"; m.VentaId = v.Id; m.MarcadoPor = Quien(); m.MarcadoAt = DateTime.UtcNow;
            // El 💻 se pone una sola vez y solo a lo reciente (más viejo habría que subir mucho la charla).
            if ((m.Reaccion is null or "FALLO" || m.ReaccionEmoji is not null) && m.Cuando >= DateTime.UtcNow.AddDays(-PedidosGrupoService.DiasParaReaccionar))
            { m.Reaccion = "PENDIENTE"; m.ReaccionDetalle = null; m.ReaccionIntentos = 0; m.ReaccionEmoji = null; reaccionar = true; }
        }
        await _db.SaveChangesAsync();
        if (reaccionar) _svc.MandarReacciones();
        return Ok(new { numero = v.Numero });
    }

    public record ReaccionarRequest(string? Emoji);

    /// <summary>28/12/2026: sin emoji = volver a intentar el que falló. Con emoji (❌ / ⏳) = ponerlo en un pedido sin cargar;
    /// no lo marca como cargado, y si después se carga la venta el 💻 lo reemplaza. Abre el WhatsApp en el momento.</summary>
    [HttpPost("{id:int}/reaccionar")]
    public async Task<IActionResult> Reaccionar(int id, [FromBody] ReaccionarRequest r)
    {
        if (!await _svc.ActivoAsync(_db)) return BadRequest(new { error = "El WhatsApp del grupo está apagado en esta versión" });
        var m = await _db.PedidosGrupo.FirstOrDefaultAsync(x => x.Id == id);
        if (m is null) return NotFound(new { error = "No encontré ese pedido" });
        if (string.IsNullOrEmpty(r.Emoji))
        {
            if (m.Reaccion != "FALLO") return Ok();   // ya lo tiene, o se está poniendo
        }
        else
        {
            if (!PedidosGrupoService.EmojisSueltos.Contains(r.Emoji)) return BadRequest(new { error = "Ese emoji no está en la lista" });
            if (m.Estado == "CARGADA") return BadRequest(new { error = "Ese pedido ya está cargado" });
            if (m.ReaccionEmoji == r.Emoji && m.Reaccion != "FALLO") return Ok();
            m.ReaccionEmoji = r.Emoji;
        }
        m.Reaccion = "PENDIENTE"; m.ReaccionDetalle = null; m.ReaccionIntentos = 0;
        await _db.SaveChangesAsync();
        _svc.MandarReacciones();
        return Ok();
    }

    /// <summary>Las pestañas que quedaron abiertas con la versión anterior marcan de a uno.</summary>
    [HttpPost("{id:int}/cargada")]
    public Task<IActionResult> Cargada(int id, [FromBody] MarcarRequest r) => Cargadas(new(new() { id }, r.VentaId));

    /// <summary>Un mensaje que no es un pedido (charla, "ok", etc.): deja de contar como "sin cargar".</summary>
    [HttpPost("{id:int}/no-es-pedido")]
    public async Task<IActionResult> NoEsPedido(int id)
    {
        var m = await _db.PedidosGrupo.FirstOrDefaultAsync(x => x.Id == id);
        if (m is null) return NotFound(new { error = "No encontré ese mensaje" });
        if (m.Estado == "CARGADA") return BadRequest(new { error = "Ya está marcado como cargado" });
        m.Estado = "NOPEDIDO"; m.MarcadoPor = Quien(); m.MarcadoAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return Ok();
    }

    /// <summary>Se equivocaron al marcar: vuelve a "sin cargar". El 💻 que ya se puso en el grupo queda.</summary>
    [HttpPost("{id:int}/deshacer")]
    public async Task<IActionResult> Deshacer(int id)
    {
        var m = await _db.PedidosGrupo.FirstOrDefaultAsync(x => x.Id == id);
        if (m is null) return NotFound(new { error = "No encontré ese pedido" });
        m.Estado = null; m.VentaId = null; m.MarcadoPor = null; m.MarcadoAt = null;
        if (m.Reaccion == "PENDIENTE") m.Reaccion = null;
        await _db.SaveChangesAsync();
        return Ok();
    }

    public record SugerirRequest(List<int> Ids, int ClienteId);
    public record AprenderRequest(string Texto, int ClienteId, int ProductoId, string Formato, string? Molienda);

    /// <summary>22/12/2026: renglones sugeridos para esos mensajes. No carga nada: se aceptan de a uno en Nueva venta.</summary>
    [HttpPost("sugerir")]
    public async Task<IActionResult> Sugerir([FromBody] SugerirRequest r, [FromServices] PedidoGrupoSugeridorService sug)
        => Ok(await sug.SugerirAsync((r.Ids ?? new()).Distinct().Take(20).ToList(), r.ClienteId, HttpContext.RequestAborted));

    [HttpPost("aprender")]
    public async Task<IActionResult> Aprender([FromBody] AprenderRequest r, [FromServices] PedidoGrupoSugeridorService sug)
    {
        await sug.AprenderAsync(r.Texto ?? "", r.ClienteId, r.ProductoId, r.Formato ?? "", r.Molienda);
        return Ok();
    }
}
