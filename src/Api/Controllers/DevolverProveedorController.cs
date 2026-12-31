using Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using static Api.Services.DevolucionProveedorService;

namespace Api.Controllers;

/// <summary>2026-12-30: "Devolver a Colombraro". Las mismas acciones por dos puertas: con usuario
/// (/api/stock/devolver) y desde el celu del depósito con la clave del día (/api/public/depo-devolver).
/// Sin precios ni costos.</summary>
public abstract class DevolverProveedorBase : ControllerBase
{
    private readonly DevolucionProveedorService _svc;
    protected DevolverProveedorBase(DevolucionProveedorService svc) => _svc = svc;
    protected abstract string Quien { get; }

    [HttpGet("resumen")] public async Task<IActionResult> Resumen(CancellationToken ct) => Ok(await _svc.ResumenAsync(ct));
    [HttpGet("abierta")] public async Task<IActionResult> Abierta(CancellationToken ct) => Ok(await _svc.AbiertaAsync(ct));
    [HttpGet("cerradas")] public async Task<IActionResult> Cerradas(CancellationToken ct) => Ok(await _svc.CerradasAsync(ct));
    [HttpGet("buscar")] public async Task<IActionResult> Buscar([FromQuery] string? q, CancellationToken ct) => Ok(await _svc.BuscarAsync(q, ct));

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Ver(int id, CancellationToken ct)
        => await _svc.VerAsync(id, ct) is { } d ? Ok(d) : NotFound(new { error = "No encontré esa devolución." });

    [HttpPost("items")]
    public Task<IActionResult> Agregar([FromBody] AgregarReq r, CancellationToken ct)
        => Hacer(async () => { var a = await _svc.AgregarAsync(r, Quien, ct); return Ok(await _svc.AbiertaAsync(ct) with { Agregado = a }); });

    [HttpPut("items/{id:int}")]
    public Task<IActionResult> Cambiar(int id, [FromBody] CambiarReq r, CancellationToken ct)
        => Hacer(async () => { await _svc.CambiarAsync(id, r, Quien, ct); return Ok(await _svc.AbiertaAsync(ct)); });

    [HttpDelete("items/{id:int}")]
    public Task<IActionResult> Borrar(int id, CancellationToken ct)
        => Hacer(async () => { await _svc.BorrarAsync(id, Quien, ct); return Ok(await _svc.AbiertaAsync(ct)); });

    [HttpPost("{id:int}/cerrar")]
    public Task<IActionResult> Cerrar(int id, CancellationToken ct)
        => Hacer(async () => { await _svc.CerrarAsync(id, Quien, ct); return Ok(await _svc.AbiertaAsync(ct)); });

    public record NotaCreditoReq(bool Recibida);
    [HttpPost("{id:int}/nota-credito")]
    public Task<IActionResult> NotaCredito(int id, [FromBody] NotaCreditoReq r, CancellationToken ct)
        => Hacer(async () => { await _svc.NotaCreditoAsync(id, r.Recibida, Quien, ct); return Ok(await _svc.CerradasAsync(ct)); });

    // Los archivos van en base64 adentro del JSON: el celu manda la clave en un encabezado y no puede abrir un link directo.
    [HttpGet("{id:int}/excel")]
    public Task<IActionResult> Excel(int id, CancellationToken ct)
        => Hacer(async () => { var (b, n) = await _svc.ExcelAsync(id, ct); return Ok(new { nombre = n, base64 = Convert.ToBase64String(b) }); });

    [HttpGet("{id:int}/hoja")]
    public Task<IActionResult> Hoja(int id, CancellationToken ct)
        => Hacer(async () => { var (b, n) = await _svc.HojaAsync(id, ct); return Ok(new { nombre = n, base64 = Convert.ToBase64String(b) }); });

    private async Task<IActionResult> Hacer(Func<Task<IActionResult>> f)
    {
        try { return await f(); }
        catch (AvisoException ex) { return BadRequest(new { error = ex.Message }); }
    }
}

[ApiController, Route("api/stock/devolver"), Authorize]
public class DevolverProveedorController : DevolverProveedorBase
{
    public DevolverProveedorController(DevolucionProveedorService svc) : base(svc) { }
    protected override string Quien => User?.Identity?.Name ?? User?.FindFirst("name")?.Value ?? "admin";
}

[ApiController, Route("api/public/depo-devolver"), AllowAnonymous]
public class DepoDevolverProveedorController : DevolverProveedorBase, IActionFilter
{
    private readonly ClaveDiaCeluService _clave;
    public DepoDevolverProveedorController(DevolucionProveedorService svc, ClaveDiaCeluService clave) : base(svc) => _clave = clave;
    protected override string Quien => "Celu depósito";

    [NonAction]
    public void OnActionExecuting(ActionExecutingContext c)
    {
        if (!_clave.PaseValido(Request)) c.Result = StatusCode(403, new { error = "La clave cambió. Pedí la de hoy." });
    }
    [NonAction] public void OnActionExecuted(ActionExecutedContext c) { }
}
