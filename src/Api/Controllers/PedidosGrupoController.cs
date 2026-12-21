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
    public PedidosGrupoController(AppDbContext db, PedidosGrupoService svc) { _db = db; _svc = svc; }

    private string Quien() => Request.Headers["X-Operator-Name"].FirstOrDefault() is { Length: > 0 } op ? op.Trim() : (User.Identity?.Name ?? "?");

    public record ParteDto(int Id, string Texto, List<string> Fotos, string? Documento, bool SinFoto, DateTime Cuando);
    public record PedidoDto(int Id, string? Autor, bool Mio, DateTime Cuando, List<ParteDto> Partes, string? Estado,
        int? VentaId, string? VentaNumero, string? VentaCliente, string? MarcadoPor, DateTime? MarcadoAt, string? Reaccion, string? ReaccionDetalle);
    public record EstadoDto(string Grupo, bool Activo, bool Leyendo, DateTime? LeidoAt, string? Error, int SinCargar, List<PedidoDto> Pedidos);
    public record MarcarRequest(int VentaId);

    /// <summary>Lo que se ve en la ventanita. Llamarlo = "alguien está mirando": el grupo se lee cada ~30 s.</summary>
    [HttpGet]
    public async Task<IActionResult> Ver()
    {
        var activo = await _svc.ActivoAsync(_db);
        if (activo) _svc.Mirado();
        var grupo = await PedidosGrupoService.GrupoAsync(_db);
        var desde = DateTime.UtcNow.AddDays(-PedidosGrupoService.DiasQueSeVen);
        var ms = await _db.PedidosGrupo.AsNoTracking().Where(m => m.Grupo == grupo && m.Cuando >= desde).ToListAsync();
        var pedidos = PedidosGrupoService.Juntar(ms);
        var ventaIds = pedidos.Select(p => p[0].VentaId).OfType<int>().Distinct().ToList();
        var ventas = await _db.CafeVentas.AsNoTracking().Where(v => ventaIds.Contains(v.Id))
            .Select(v => new { v.Id, v.Numero, v.ClienteNombreSnapshot }).ToDictionaryAsync(v => v.Id);
        var lista = pedidos.Select(p =>
        {
            var c = p[0];
            var v = c.VentaId is int vid && ventas.TryGetValue(vid, out var x) ? x : null;
            return new PedidoDto(c.Id, c.Autor, c.Mio, c.Cuando,
                p.Select(m => new ParteDto(m.Id, m.Texto, PedidosGrupoService.FotosDe(m), m.Documento, m.SinFoto, m.Cuando)).ToList(),
                c.Estado, c.VentaId, v?.Numero, v?.ClienteNombreSnapshot, c.MarcadoPor, c.MarcadoAt, c.Reaccion, c.ReaccionDetalle);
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

    /// <summary>El pedido quedó cargado en esta venta: se anota y se le pone 💻 en el grupo.</summary>
    [HttpPost("{id:int}/cargada")]
    public async Task<IActionResult> Cargada(int id, [FromBody] MarcarRequest r)
    {
        var m = await _db.PedidosGrupo.FirstOrDefaultAsync(x => x.Id == id);
        if (m is null) return NotFound(new { error = "No encontré ese pedido" });
        var v = await _db.CafeVentas.AsNoTracking().Where(x => x.Id == r.VentaId).Select(x => new { x.Id, x.Numero }).FirstOrDefaultAsync();
        if (v is null) return BadRequest(new { error = "No encontré esa venta" });
        m.Estado = "CARGADA"; m.VentaId = v.Id; m.MarcadoPor = Quien(); m.MarcadoAt = DateTime.UtcNow;
        // El 💻 se pone una sola vez y solo a lo reciente (más viejo habría que subir mucho la charla).
        var reaccionar = m.Reaccion is null or "FALLO" && m.Cuando >= DateTime.UtcNow.AddDays(-10);
        if (reaccionar) { m.Reaccion = "PENDIENTE"; m.ReaccionDetalle = null; }
        await _db.SaveChangesAsync();
        if (reaccionar) _svc.MandarReacciones();
        return Ok(new { numero = v.Numero });
    }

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
}
