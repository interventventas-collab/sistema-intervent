using System.Text.Json;
using Api.Data;
using Api.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Api.Controllers;

/// <summary>2026-12-26: modelos del editor de etiquetas térmicas (/etiquetas). Los ve, usa y edita
/// cualquiera que entre al sistema (oficina y depósito). No tienen plata ni datos de clientes.</summary>
[ApiController]
[Route("api/etiquetas-modelos")]
[Authorize]
public class EtiquetasModelosController : ControllerBase
{
    private const int MaxDiseno = 3_000_000; // con fotos adentro
    private readonly AppDbContext _db;
    public EtiquetasModelosController(AppDbContext db) { _db = db; }

    public record GuardarRequest(string? Nombre, decimal Ancho, decimal Alto, decimal Troquel, string? Diseno, int Version);

    private string? Quien()
    {
        var op = Request.Headers["X-Operator-Name"].ToString().Trim();
        if (op.Length == 0) op = User.Identity?.Name ?? "";
        return op.Length == 0 ? null : op[..Math.Min(op.Length, 100)];
    }

    private static object Map(EtiquetaTermicaModelo m) => new
    {
        m.Id, m.Nombre, m.Ancho, m.Alto, m.Troquel, m.Diseno, m.Version, m.CreadoPor, m.EditadoPor, m.UpdatedAt
    };

    [HttpGet]
    public async Task<IActionResult> Lista()
        => Ok((await _db.EtiquetasModelos.AsNoTracking().Where(m => m.Activo).OrderBy(m => m.Nombre).ToListAsync()).Select(Map));

    [HttpPost]
    [RequestSizeLimit(8_000_000)]
    public async Task<IActionResult> Crear([FromBody] GuardarRequest r)
    {
        if (Error(r) is string e) return BadRequest(new { error = e });
        var m = new EtiquetaTermicaModelo { CreadoPor = Quien() };
        Copiar(r, m);
        _db.EtiquetasModelos.Add(m);
        await _db.SaveChangesAsync();
        return Ok(Map(m));
    }

    [HttpPut("{id:int}")]
    [RequestSizeLimit(8_000_000)]
    public async Task<IActionResult> Guardar(int id, [FromBody] GuardarRequest r)
    {
        if (Error(r) is string e) return BadRequest(new { error = e });
        var m = await _db.EtiquetasModelos.FirstOrDefaultAsync(x => x.Id == id && x.Activo);
        if (m is null) return NotFound(new { error = "Ese modelo ya no está: guardalo como nuevo." });
        if (m.Version != r.Version) return Pisado();
        Copiar(r, m);
        m.Version++;
        try { await _db.SaveChangesAsync(); }
        catch (DbUpdateConcurrencyException) { return Pisado(); }
        return Ok(Map(m));
    }

    /// <summary>No se borra de verdad: queda guardado y deja de aparecer.</summary>
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Borrar(int id)
    {
        var m = await _db.EtiquetasModelos.FirstOrDefaultAsync(x => x.Id == id && x.Activo);
        if (m is null) return Ok(new { ok = true });
        m.Activo = false;
        m.Version++;
        m.EditadoPor = Quien();
        m.UpdatedAt = DateTime.UtcNow;
        try { await _db.SaveChangesAsync(); }
        catch (DbUpdateConcurrencyException) { return Pisado(); }
        return Ok(new { ok = true });
    }

    private IActionResult Pisado()
        => Conflict(new { error = "Otra persona cambió este modelo mientras lo editabas. Guardalo como nuevo para no perder lo tuyo." });

    private void Copiar(GuardarRequest r, EtiquetaTermicaModelo m)
    {
        m.Nombre = r.Nombre!.Trim();
        m.Ancho = r.Ancho; m.Alto = r.Alto; m.Troquel = r.Troquel;
        m.Diseno = r.Diseno!;
        m.EditadoPor = Quien();
        m.UpdatedAt = DateTime.UtcNow;
    }

    private static string? Error(GuardarRequest r)
    {
        if (string.IsNullOrWhiteSpace(r.Nombre)) return "Ponele un nombre al modelo.";
        if (r.Nombre.Trim().Length > 100) return "El nombre es muy largo.";
        if (r.Ancho is < 15 or > 104 || r.Alto is < 10 or > 300) return "Esa medida no entra en la impresora térmica.";
        if (r.Troquel < 0 || r.Troquel >= r.Alto) return "El troquel no puede ser más alto que la etiqueta.";
        if (string.IsNullOrEmpty(r.Diseno) || r.Diseno.Length > MaxDiseno) return "La etiqueta pesa demasiado: usá una foto más chica.";
        try
        {
            using var d = JsonDocument.Parse(r.Diseno);
            if (d.RootElement.ValueKind != JsonValueKind.Array) return "No se pudo leer el diseño.";
        }
        catch (JsonException) { return "No se pudo leer el diseño."; }
        return null;
    }
}
