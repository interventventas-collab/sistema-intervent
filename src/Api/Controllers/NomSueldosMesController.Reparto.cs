using Api.Models;
using Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Api.Controllers;

/// <summary>
/// 19/12/2026 — Pagos que se reparten solos entre conceptos, descuentos (compras que le pagó el negocio)
/// y plata a cuenta del empleado. Las cuentas están en SueldoReparto.
/// </summary>
public partial class NomSueldosMesController
{
    public record DeudaEmpleadoDto(int Anio, int Mes, string Tipo, decimal Debe);
    public record DeudasEmpleadoDto(List<DeudaEmpleadoDto> Deudas, decimal ACuenta);
    public record MovParteDto(string Tipo, int Mes, decimal Monto);
    /// <summary>Un renglón de "Lo que ya recibió". Monto = lo que cuenta en ESTE mes; Total = la plata entera.</summary>
    public record MovSueldoDto(DateTime Fecha, string Metodo, string? Detalle, decimal Monto, decimal Total, List<MovParteDto> Partes);
    public record ACuentaDto(int Id, DateTime Fecha, decimal Monto, decimal Queda, string? Detalle, bool SePuedeBorrar);

    [HttpGet("empleados/{id:int}/deudas")]
    public async Task<IActionResult> Deudas(int id)
    {
        var ds = await SueldoReparto.DeudasAsync(_db, id);
        return Ok(new DeudasEmpleadoDto(
            ds.GroupBy(d => new { d.Anio, d.Mes, d.Tipo }).Select(g => new DeudaEmpleadoDto(g.Key.Anio, g.Key.Mes, g.Key.Tipo, g.Sum(d => d.Debe))).ToList(),
            (await SueldoReparto.ACuentaPorEmpleadoAsync(_db)).GetValueOrDefault(id)));
    }

    public class PagoRepartidoRequest
    {
        public int EmpleadoId { get; set; }
        public int Anio { get; set; }
        public int Mes { get; set; }
        public string Concepto { get; set; } = "sueldo";
        public decimal Monto { get; set; }
        public string Metodo { get; set; } = "efectivo";
        public string? FechaPagoStr { get; set; }
        public int? CajaId { get; set; }
        public string? Detalle { get; set; }
        /// <summary>"otros" | "a_cuenta" | null (no sobra nada).</summary>
        public string? Sobrante { get; set; }
        /// <summary>Compra que le pagó el negocio: cuenta como recibido y no mueve ninguna caja.</summary>
        public bool Descuento { get; set; }
    }

    [HttpPost("pagos/repartido")]
    public Task<IActionResult> PagoRepartido([FromBody] PagoRepartidoRequest req)
        => _db.Database.CreateExecutionStrategy().ExecuteAsync<IActionResult>(async () =>
        {
            if (req.Concepto != "sueldo" && !NomExtrasController.Tipos.Contains(req.Concepto)) return BadRequest(new { error = "Concepto inválido" });
            if (req.Descuento && string.IsNullOrWhiteSpace(req.Detalle)) return BadRequest(new { error = "Poné qué se le descuenta" });
            if (!req.Descuento && string.IsNullOrWhiteSpace(req.Metodo)) return BadRequest(new { error = "Indicá un método de pago" });
            if ((req.Detalle?.Trim().Length ?? 0) > 450) return BadRequest(new { error = "El detalle es muy largo" });
            if (!DateTime.TryParseExact((req.FechaPagoStr ?? "").Trim(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var fecha)) fecha = HoyAr();
            _db.ChangeTracker.Clear();
            await using var tx = await _db.Database.BeginTransactionAsync();
            var (error, pagos, queda) = await SueldoReparto.RepartirAsync(_db, new SueldoReparto.Plata
            {
                EmpleadoId = req.EmpleadoId, Monto = req.Monto, Fecha = fecha,
                Metodo = req.Descuento ? "descuento" : req.Metodo.Trim().ToLowerInvariant(),
                Detalle = string.IsNullOrWhiteSpace(req.Detalle) ? null : req.Detalle.Trim(),
                CajaId = req.Descuento || req.CajaId is not > 0 ? null : req.CajaId,
                Quien = User?.Identity?.Name
            }, d => d.Anio == req.Anio && d.Mes == req.Mes && d.Tipo == req.Concepto, req.Sobrante);
            if (error is not null) return BadRequest(new { error });
            await tx.CommitAsync();
            return Ok(new { ok = true, pagoId = pagos.FirstOrDefault()?.Id ?? 0, liquidacionId = pagos.FirstOrDefault()?.LiquidacionId ?? 0, quedaACuenta = queda?.Monto ?? 0m });
        });

    public class UsarACuentaRequest { public int EmpleadoId { get; set; } public int Anio { get; set; } public int Mes { get; set; } }

    [HttpPost("a-cuenta/usar")]
    public Task<IActionResult> UsarACuenta([FromBody] UsarACuentaRequest req)
        => _db.Database.CreateExecutionStrategy().ExecuteAsync<IActionResult>(async () =>
        {
            _db.ChangeTracker.Clear();
            await using var tx = await _db.Database.BeginTransactionAsync();
            var (error, usado) = await SueldoReparto.UsarACuentaAsync(_db, req.EmpleadoId, req.Anio, req.Mes);
            if (error is not null) return BadRequest(new { error });
            await tx.CommitAsync();
            return Ok(new { ok = true, usado });
        });

    /// <summary>Cargada por error: se borra si todavía no se usó nada. La plata vuelve a la caja de donde salió.</summary>
    [HttpDelete("a-cuenta/{id:int}")]
    public async Task<IActionResult> BorrarACuenta(int id)
    {
        var a = await _db.NomACuentas.FindAsync(id);
        if (a is null) return NotFound(new { error = "No encontrada" });
        if (a.CobranzaMedioId != null) return BadRequest(new { error = "Vino de una cobranza redirigida: se deshace anulando esa cobranza" });
        if (await _db.NomPagos.AnyAsync(p => p.ACuentaId == id)) return BadRequest(new { error = "Ya se usó una parte. Borrá primero ese pago desde la liquidación" });
        if (a.CajaMovimientoId is int mid && await _db.CafeCajaMovimientos.FindAsync(mid) is { AnuladoAt: null } mov)
        {
            mov.AnuladoAt = mov.UpdatedAt = DateTime.UtcNow;
            mov.AnuladoPor = User?.Identity?.Name;
        }
        _db.NomACuentas.Remove(a);
        await _db.SaveChangesAsync();
        return Ok(new { deleted = true });
    }

    private static List<MovSueldoDto> Movimientos(int liqId, List<NomPago> pagos, List<NomPago> deGrupos, List<NomACuenta> creditos, Dictionary<int, int> mesDeLiq)
        => pagos.Where(p => p.LiquidacionId == liqId)
            .GroupBy(p => p.Grupo?.ToString() ?? "p" + p.Id)
            .Select(g =>
            {
                var p = g.First();
                var todas = p.Grupo is null ? g.ToList() : deGrupos.Where(x => x.Grupo == p.Grupo).ToList();
                var partes = todas.Select(x => new MovParteDto(x.Concepto, mesDeLiq.GetValueOrDefault(x.LiquidacionId), x.Monto)).ToList();
                if (p.Grupo is not null)
                    partes.AddRange(creditos.Where(c => c.Grupo == p.Grupo).Select(c => new MovParteDto("a_cuenta", 0, c.Monto)));
                return (p.Id, Dto: new MovSueldoDto(p.FechaPago, p.Metodo, p.Detalle, g.Sum(x => x.Monto), partes.Sum(x => x.Monto), partes));
            })
            .OrderByDescending(x => x.Dto.Fecha).ThenByDescending(x => x.Id).Select(x => x.Dto).ToList();
}
