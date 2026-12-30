using System.Security.Claims;
using Api.Data;
using Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Api.Controllers;

/// <summary>30/12/2026: cartel de factura y botón Facturar de Órdenes. Solo con permiso de "ordenes".</summary>
[ApiController]
[Route("api/meli/orders/facturas")]
[Authorize]
public class MeliFacturacionPropiaController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly RoleService _roles;
    private readonly MeliFacturacionPropiaService _svc;

    public MeliFacturacionPropiaController(AppDbContext db, RoleService roles, MeliFacturacionPropiaService svc)
    {
        _db = db; _roles = roles; _svc = svc;
    }

    [HttpGet]
    public async Task<IActionResult> Estados([FromQuery] DateTime from, [FromQuery] DateTime to, CancellationToken ct, [FromQuery] string? buscar = null)
        => await PuedeAsync() ? Ok(await _svc.EstadosAsync(from, to, buscar, ct)) : Forbid();

    [HttpGet("borrador/{orderId:long}")]
    public async Task<IActionResult> Borrador(long orderId)
    {
        if (!await PuedeAsync()) return Forbid();
        var (dto, error) = await _svc.BorradorAsync(orderId);
        return dto is null ? BadRequest(new { error }) : Ok(dto);
    }

    [HttpPost("emitir/{orderId:long}")]
    public async Task<IActionResult> Emitir(long orderId, [FromBody] MeliFacturaEmitirRequest req)
        => await PuedeAsync() ? Ok(await _svc.EmitirAsync(orderId, req, User.Identity?.Name)) : Forbid();

    /// <summary>Adjunta (o reintenta adjuntar) el PDF a la venta en MercadoLibre.</summary>
    [HttpPost("{id:int}/subir")]
    public async Task<IActionResult> Subir(int id)
        => await PuedeAsync() ? Ok(await _svc.SubirAMeliAsync(id)) : Forbid();

    /// <summary>Le manda el PDF al comprador por los mensajes de la venta.</summary>
    [HttpPost("{id:int}/mensaje")]
    public async Task<IActionResult> Mensaje(int id)
        => await PuedeAsync() ? Ok(await _svc.MandarAlCompradorAsync(id)) : Forbid();

    [HttpGet("{id:int}/pdf")]
    public async Task<IActionResult> Pdf(int id, [FromQuery] bool bajar = false)
    {
        if (!await PuedeAsync()) return Forbid();
        var r = await _svc.PdfAsync(id);
        if (r is null) return NotFound();
        Response.Headers.ContentDisposition = $"{(bajar ? "attachment" : "inline")}; filename=\"{r.Value.Nombre}\"";
        return File(r.Value.Bytes, "application/pdf");
    }

    private async Task<bool> PuedeAsync()
    {
        if (User.FindFirst(ClaimTypes.Role)?.Value == "admin") return true;
        if (!int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var userId)) return false;
        var roleId = await _db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => (int?)u.RoleId).FirstOrDefaultAsync();
        if (roleId is null) return false;
        return (await _roles.GetPermissionsByRoleIdAsync(roleId.Value)).Contains("ordenes");
    }
}
