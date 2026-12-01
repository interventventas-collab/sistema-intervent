using Api.Data;
using Api.Models;
using Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Api.Controllers;

/// <summary>
/// Pagos a proveedores (Café → Tesorería → Pagos).
/// Espejo de Cobranzas: elegis proveedor, ves sus compras pendientes, definis cuanto pagas de cada una,
/// formas de pago combinadas (incluye endoso de cheques de cartera).
/// </summary>
[ApiController]
[Route("api/cafe/pagos-proveedor")]
[Authorize]
public class CafePagosProveedorController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly AuditLogService _audit;
    private readonly ProveedorCtaCteService _ctacte;

    public CafePagosProveedorController(AppDbContext db, AuditLogService audit, ProveedorCtaCteService ctacte)
    { _db = db; _audit = audit; _ctacte = ctacte; }

    /// <summary>17/09/2026: lo que se le puede pagar a un proveedor. Ya no son las Cafe_Compras
    /// (que mueven stock): son sus facturas de AFIP y sus cotizaciones, de la cuenta corriente.</summary>
    public record DocPendienteDto(string Clave, string Tipo, string Numero, bool Oficial, DateTime Fecha,
        decimal Total, decimal Pagado, decimal Saldo, bool TieneArchivo);
    public record PendientesProveedorDto(bool CuentaCorriente, DateTime? Desde, decimal Oficial, decimal NoOficial,
        decimal ACuenta, decimal Total, List<DocPendienteDto> Documentos);
    public record PagoListDto(int Id, string Numero, DateTime Fecha, int ProveedorId, string ProveedorNombre, decimal Total, decimal Retenciones, string Estado,
        string? SaleDe = null, List<PagoArchivoDto>? Archivos = null);
    /// <summary>30/11/2026: comprobante adjunto a un pago (sin el contenido).</summary>
    public record PagoArchivoDto(int Id, int PagoId, string FileName, string ContentType, long FileSize, DateTime UploadedAt, string? UploadedBy);
    public record SubirPagoArchivoRequest(string FileName, string ContentType, string Base64);
    public record PagoComprobanteDto(int Id, int? CompraId, string? CompraNumero, decimal Importe);
    public record PagoMedioDto(int Id, int CajaId, string CajaNombre, decimal Importe, string? Referencia, int? ChequeId);
    public record PagoDetalleDto(int Id, string Numero, DateTime Fecha, int ProveedorId, string ProveedorNombre, decimal Total, decimal Retenciones, string Estado, string? Operador, string? Observaciones, List<PagoComprobanteDto> Comprobantes, List<PagoMedioDto> Medios);

    public record CrearPagoRequest(
        int ProveedorId,
        decimal Retenciones,
        string? Operador,
        string? Observaciones,
        List<CrearComprobanteItem> Comprobantes,
        List<CrearMedioItem> Medios);
    /// <summary>Clave = "AFIP:..." o "DEU:..." (ver ProveedorCtaCteService). Sin clave ni compra = a cuenta.</summary>
    public record CrearComprobanteItem(int? CompraId, decimal Importe, string? Clave = null);
    /// <summary>Si el medio se hace con un cheque de cartera (endoso), pasar ChequeExistenteId. Si no, lo dejas null y va por caja normal.</summary>
    /// <summary>ChequeBancoId (20/10/2026): se paga con un e-cheq PROPIO (ver echeqs-propios).</summary>
    public record CrearMedioItem(int CajaId, decimal Importe, string? Referencia, int? ChequeExistenteId, int? ChequeBancoId = null);

    [HttpGet("pendientes/{proveedorId:int}")]
    public async Task<IActionResult> Pendientes(int proveedorId)
    {
        var c = await _ctacte.GetCuentaAsync(proveedorId);
        if (c is null) return NotFound();
        // 19/11/2026: sin cuenta corriente se ofrecen sus facturas de ARCA sin pagar (últimos 180 días).
        var docs = c.CuentaCorriente ? c.Pendientes : await _ctacte.FacturasSueltasAsync(proveedorId);
        return Ok(new PendientesProveedorDto(c.CuentaCorriente, c.Desde, c.Oficial, c.NoOficial, c.ACuenta, c.Total,
            docs.Select(d => new DocPendienteDto(d.Clave, d.Tipo, d.Numero, d.Oficial, d.Fecha, d.Total, d.Pagado, d.Saldo, d.TieneArchivo)).ToList()));
    }

    /// <summary>20/10/2026: e-cheq que le firmamos a este proveedor y todavía no se usaron en un pago.</summary>
    [HttpGet("echeqs-propios/{proveedorId:int}")]
    public async Task<IActionResult> EcheqsPropios(int proveedorId)
        => Ok(await _ctacte.EcheqsPropiosAsync(proveedorId));

    /// <summary>16/11/2026: ventana Banco Galicia → ✍ Cheques emitidos. Los que el banco todavía no pagó,
    /// con a qué factura están asociados (si lo están).</summary>
    [HttpGet("cheques-emitidos")]
    public async Task<IActionResult> ChequesEmitidos()
        => Ok(await _ctacte.EmitidosPendientesAsync());

    public record FacturasEmitidoDto(int? ProveedorId, string? ProveedorNombre, bool CuentaCorriente, decimal TotalDeuda,
        List<DocPendienteDto> Documentos);

    /// <summary>16/11/2026: las facturas que se le pueden pagar con este cheque emitido (las del proveedor por CUIT).</summary>
    [HttpGet("cheques-emitidos/{chequeBancoId:int}/facturas")]
    public async Task<IActionResult> FacturasParaEmitido(int chequeBancoId)
    {
        var (b, prov) = await _ctacte.EmitidoYProveedorAsync(chequeBancoId);
        if (b is null) return NotFound();
        if (prov is null || !prov.CuentaCorriente)
            return Ok(new FacturasEmitidoDto(prov?.Id, prov?.Nombre, false, 0, new()));
        var c = await _ctacte.GetCuentaAsync(prov.Id);
        return Ok(new FacturasEmitidoDto(prov.Id, prov.Nombre, true, c?.Total ?? 0,
            (c?.Pendientes ?? new()).Select(d => new DocPendienteDto(d.Clave, d.Tipo, d.Numero, d.Oficial, d.Fecha, d.Total, d.Pagado, d.Saldo, d.TieneArchivo)).ToList()));
    }

    public record AsociarEmitidoRequest(List<string> Claves, string? Operador);

    /// <summary>16/11/2026: asocia el cheque emitido a esas facturas (arma la OP con el e-cheq como medio).</summary>
    [HttpPost("cheques-emitidos/{chequeBancoId:int}/asociar")]
    public async Task<IActionResult> AsociarEmitido(int chequeBancoId, [FromBody] AsociarEmitidoRequest req)
    {
        var (error, id, numero) = await _ctacte.PagarConEmitidoAsync(chequeBancoId, req.Claves ?? new(), req.Operador);
        if (error is not null) return BadRequest(new { error });
        return Ok(new { id, numero });
    }

    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] int? proveedorId,
        [FromQuery] DateTime? desde,
        [FromQuery] DateTime? hasta,
        [FromQuery] int take = 200)
    {
        var q = _db.CafePagosProveedor.Include(p => p.Proveedor).AsQueryable();
        if (proveedorId.HasValue) q = q.Where(p => p.ProveedorId == proveedorId.Value);
        if (desde.HasValue) q = q.Where(p => p.Fecha >= desde.Value);
        if (hasta.HasValue) q = q.Where(p => p.Fecha <= hasta.Value);
        var list = await q.OrderByDescending(p => p.Fecha).Take(take)
            .Select(p => new PagoListDto(p.Id, p.Numero, p.Fecha, p.ProveedorId,
                p.Proveedor != null ? p.Proveedor.Nombre : "—",
                p.Total, p.Retenciones, p.Estado, null, null))
            .ToListAsync();
        // 30/11/2026: de dónde salió la plata y qué comprobantes tiene (para la lista unificada de Pagos).
        var ids = list.Select(p => p.Id).ToList();
        var medios = await _db.CafePagosProveedorMedios.AsNoTracking().Where(m => ids.Contains(m.PagoId))
            .Select(m => new { m.PagoId, Caja = m.Caja != null ? m.Caja.Nombre : null }).ToListAsync();
        var archivos = await _db.CafePagoProveedorArchivos.AsNoTracking().Where(a => ids.Contains(a.PagoId))
            .Select(a => new PagoArchivoDto(a.Id, a.PagoId, a.FileName, a.ContentType, a.FileSize, a.UploadedAt, a.UploadedBy))
            .ToListAsync();
        list = list.Select(p => p with
        {
            SaleDe = string.Join(" + ", medios.Where(m => m.PagoId == p.Id && !string.IsNullOrEmpty(m.Caja)).Select(m => m.Caja).Distinct()) is var sd && sd.Length > 0 ? sd : null,
            Archivos = archivos.Where(a => a.PagoId == p.Id).ToList()
        }).ToList();
        return Ok(list);
    }

    // ============================================================
    // 30/11/2026: COMPROBANTES del pago (transferencia, recibo...). Varios por pago. En la base (backups).
    // ============================================================
    private const long MaxArchivoBytes = 10 * 1024 * 1024;

    [HttpGet("{id:int}/archivos")]
    public async Task<IActionResult> GetArchivos(int id)
        => Ok(await _db.CafePagoProveedorArchivos.AsNoTracking().Where(a => a.PagoId == id).OrderByDescending(a => a.UploadedAt)
            .Select(a => new PagoArchivoDto(a.Id, a.PagoId, a.FileName, a.ContentType, a.FileSize, a.UploadedAt, a.UploadedBy))
            .ToListAsync());

    [HttpPost("{id:int}/archivos")]
    public async Task<IActionResult> SubirArchivo(int id, [FromBody] SubirPagoArchivoRequest req)
    {
        if (!await _db.CafePagosProveedor.AnyAsync(p => p.Id == id)) return NotFound(new { error = "Pago no encontrado" });
        if (string.IsNullOrWhiteSpace(req.Base64)) return BadRequest(new { error = "Archivo vacío" });
        byte[] bytes;
        try { bytes = Convert.FromBase64String(req.Base64); }
        catch { return BadRequest(new { error = "Archivo inválido" }); }
        if (bytes.Length == 0) return BadRequest(new { error = "Archivo vacío" });
        if (bytes.Length > MaxArchivoBytes) return BadRequest(new { error = "El archivo es muy grande (máximo 10 MB)" });
        var ct = (req.ContentType ?? "").Trim().ToLowerInvariant();
        var name = string.IsNullOrWhiteSpace(req.FileName) ? "comprobante" : System.IO.Path.GetFileName(req.FileName.Trim());
        var ext = System.IO.Path.GetExtension(name).ToLowerInvariant();
        var okType = ct is "application/pdf" or "image/jpeg" or "image/png" or "image/webp"
                  || ext is ".pdf" or ".jpg" or ".jpeg" or ".png" or ".webp";
        if (!okType) return BadRequest(new { error = "Solo se permiten PDF o imágenes (JPG, PNG)" });
        var a = new CafePagoProveedorArchivo
        {
            PagoId = id,
            FileName = name.Length > 255 ? name[..255] : name,
            ContentType = string.IsNullOrWhiteSpace(ct) ? "application/octet-stream" : ct,
            FileSize = bytes.Length,
            Contenido = bytes,
            UploadedAt = DateTime.UtcNow,
            UploadedBy = User?.Identity?.Name
        };
        _db.CafePagoProveedorArchivos.Add(a);
        await _db.SaveChangesAsync();
        return Ok(new PagoArchivoDto(a.Id, a.PagoId, a.FileName, a.ContentType, a.FileSize, a.UploadedAt, a.UploadedBy));
    }

    [HttpGet("{id:int}/archivos/{archivoId:int}/download")]
    public async Task<IActionResult> DescargarArchivo(int id, int archivoId)
    {
        var a = await _db.CafePagoProveedorArchivos.FirstOrDefaultAsync(x => x.Id == archivoId && x.PagoId == id);
        if (a is null) return NotFound(new { error = "Archivo no encontrado" });
        return File(a.Contenido, string.IsNullOrWhiteSpace(a.ContentType) ? "application/octet-stream" : a.ContentType, a.FileName);
    }

    [HttpDelete("{id:int}/archivos/{archivoId:int}")]
    public async Task<IActionResult> BorrarArchivo(int id, int archivoId)
    {
        var a = await _db.CafePagoProveedorArchivos.FirstOrDefaultAsync(x => x.Id == archivoId && x.PagoId == id);
        if (a is null) return NotFound(new { error = "Archivo no encontrado" });
        _db.CafePagoProveedorArchivos.Remove(a);
        await _db.SaveChangesAsync();
        return Ok(new { ok = true });
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(int id)
    {
        var p = await _db.CafePagosProveedor
            .Include(x => x.Proveedor)
            .Include(x => x.Comprobantes).ThenInclude(c => c.Compra)
            .Include(x => x.Medios).ThenInclude(m => m.Caja)
            .FirstOrDefaultAsync(x => x.Id == id);
        if (p is null) return NotFound();
        return Ok(new PagoDetalleDto(
            p.Id, p.Numero, p.Fecha, p.ProveedorId,
            p.Proveedor?.Nombre ?? "—",
            p.Total, p.Retenciones, p.Estado, p.Operador, p.Observaciones,
            p.Comprobantes.Select(x => new PagoComprobanteDto(x.Id, x.CompraId, x.Compra?.Numero, x.Importe)).ToList(),
            p.Medios.Select(x => new PagoMedioDto(x.Id, x.CajaId, x.Caja?.Nombre ?? "—", x.Importe, x.Referencia, x.ChequeId)).ToList()));
    }

    [HttpPost]
    public async Task<IActionResult> Crear([FromBody] CrearPagoRequest req)
    {
        var (error, id, numero) = await _ctacte.CrearPagoAsync(new ProveedorCtaCteService.NuevoPago(
            req.ProveedorId, req.Retenciones, req.Operador, req.Observaciones,
            (req.Comprobantes ?? new()).Select(c => new ProveedorCtaCteService.ItemPago(c.Clave, c.CompraId, c.Importe)).ToList(),
            (req.Medios ?? new()).Select(m => new ProveedorCtaCteService.MedioPago(m.CajaId, m.Importe, m.Referencia, m.ChequeExistenteId, m.ChequeBancoId)).ToList()));
        if (error is not null) return BadRequest(new { error });
        return Ok(new { id, numero });
    }

    [HttpPost("{id:int}/anular")]
    public async Task<IActionResult> Anular(int id)
    {
        var p = await _db.CafePagosProveedor.Include(x => x.Medios).FirstOrDefaultAsync(x => x.Id == id);
        if (p is null) return NotFound();
        if (p.Estado == "ANULADA") return BadRequest(new { error = "Ya esta anulada" });
        // 17/09/2026: un pago que salió de un COBRO REDIRIGIDO se deshace anulando la cobranza. Anular
        // solo el pago dejaba la cobranza viva y la caja de paso descontada: plata que no está en ningún lado.
        if (await _db.CafeCobranzasMedios.AnyAsync(m => m.RedirigidoPagoId == id && m.RedirigidoDestino == "proveedor"
                && m.Cobranza!.Estado == "VIGENTE"))
            return BadRequest(new { error = "Este pago salió de un cobro redirigido: se deshace anulando esa cobranza en Tesorería → Cobranzas." });
        p.Estado = "ANULADA";
        p.UpdatedAt = DateTime.UtcNow;
        // Revertir endosos: cheques endosados vuelven a cartera
        foreach (var m in p.Medios.Where(m => m.ChequeId.HasValue))
        {
            var ch = await _db.CafeCheques.FindAsync(m.ChequeId!.Value);
            if (ch is not null && ch.Estado == "ENDOSADO")
            {
                ch.Estado = "EN_CARTERA";
                ch.FechaCambioEstado = DateTime.UtcNow;
                ch.ProveedorEndosoId = null;
                ch.PagoOrigenId = null;
            }
        }
        // 17/11/2026: si el pago cumplía un pago PROGRAMADO, ese vuelve a quedar pendiente.
        foreach (var prog in await _db.CafePagosProgramados.Where(x => x.PagoId == id && x.Estado == "PAGADO").ToListAsync())
        {
            prog.Estado = "PENDIENTE";
            prog.PagoId = null;
            prog.UpdatedAt = DateTime.UtcNow;
        }
        // 18/11/2026: si el pago venía de un "#gasto" por WhatsApp, el gasto vuelve a "para cargar".
        // 01/12/2026: igual si era un gasto de Gastos.com aprobado "descontando de la cuenta corriente".
        foreach (var g in await _db.GastosWhatsApp.Where(x => x.PagoId == id && (x.Estado == "APLICADO" || x.Estado == "APROBADO")).ToListAsync())
        {
            g.Estado = "PENDIENTE"; g.PagoId = null; g.PagoNumero = null; g.ResueltoPor = null; g.ResueltoAt = null;
            g.Concepto = null; g.CajaId = null; g.CajaMovimientoId = null; g.ProveedorId = null;
        }
        await _db.SaveChangesAsync();
        await _audit.LogAsync("CafePagoProveedor", id.ToString(), "ANULAR", $"Pago {p.Numero} anulado");
        return Ok(new { ok = true });
    }
}
