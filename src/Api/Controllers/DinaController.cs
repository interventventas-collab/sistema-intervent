using Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers;

/// <summary>30/11/2026 — DINA: ahorro (Green / Argentos) cifrado con la clave de Nitro.
/// Igual que Nitro: el token va en el header X-Vault-Token y NUNCA se responde 401 por la bóveda
/// (el cliente trata 401 como sesión vencida y manda al login): "cerrada" vuelve como 423.</summary>
[ApiController]
[Route("api/dina")]
[Authorize]
public class DinaController : ControllerBase
{
    private readonly VaultService _vault;
    public DinaController(VaultService vault) { _vault = vault; }

    private string? Token => Request.Headers.TryGetValue("X-Vault-Token", out var v) ? v.ToString() : null;
    private IActionResult Cerrada() => StatusCode(423, new { error = "DINA está cerrada: poné la clave de Nitro." });

    public record DinaReq(string Fecha, string Mov, string Que, decimal Cantidad, string Ubicacion, string? Nota);

    [HttpGet]
    public async Task<IActionResult> Listar()
    {
        try { return Ok(await _vault.DinaListarAsync(Token ?? "")); }
        catch (UnauthorizedAccessException) { return Cerrada(); }
    }

    [HttpPost]
    public async Task<IActionResult> Crear([FromBody] DinaReq r)
    {
        try
        {
            var (id, err) = await _vault.DinaCrearAsync(Token ?? "", new VaultService.DinaDatos(r.Fecha, r.Mov, r.Que, r.Cantidad, r.Ubicacion ?? "", r.Nota), User?.Identity?.Name);
            return err is null ? Ok(new { id }) : BadRequest(new { error = err });
        }
        catch (UnauthorizedAccessException) { return Cerrada(); }
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Editar(int id, [FromBody] DinaReq r)
    {
        try
        {
            var err = await _vault.DinaEditarAsync(Token ?? "", id, new VaultService.DinaDatos(r.Fecha, r.Mov, r.Que, r.Cantidad, r.Ubicacion ?? "", r.Nota));
            return err is null ? Ok(new { ok = true }) : BadRequest(new { error = err });
        }
        catch (UnauthorizedAccessException) { return Cerrada(); }
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Borrar(int id)
    {
        try { return await _vault.DinaBorrarAsync(Token ?? "", id) ? Ok(new { ok = true }) : NotFound(new { error = "No existe" }); }
        catch (UnauthorizedAccessException) { return Cerrada(); }
    }
}
