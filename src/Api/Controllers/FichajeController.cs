using Api.Data;
using Api.Models;
using Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Api.Controllers;

/// <summary>23/12/2026: salidas olvidadas, fichajes excepcionales (lejos o sin conexión) y su aprobación.
/// Lo público se identifica con PIN o con el ticket que da el fichador después de fichar.</summary>
[ApiController]
[Route("api/fichaje")]
public class FichajeController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly IMemoryCache _cache;
    public FichajeController(AppDbContext db, IMemoryCache cache) { _db = db; _cache = cache; }

    private static DateTime HoyAr => DateTime.UtcNow.AddHours(-3).Date;
    private static string? Cortar(string? s, int n) => string.IsNullOrWhiteSpace(s) ? null : s.Trim() is var t && t.Length > n ? t[..n] : s.Trim();
    private static TimeSpan? Hora(string? s) => TimeSpan.TryParseExact(s, new[] { @"hh\:mm", @"hh\:mm\:ss" }, null, out var t) && t < TimeSpan.FromDays(1) ? t : null;

    public record Respuesta(bool Ok, string? Mensaje = null, bool Confirmar = false, SiguienteDto? Siguiente = null);
    public record SiguienteDto(DateTime Fecha, string HoraEntrada);

    // ───────────── Público: después de fichar ─────────────

    public record SalidaOlvidadaReq(string Ticket, DateTime Fecha, string Hora, string? Motivo, string? Comentario, bool Confirmada = false);

    [HttpPost("salida-olvidada"), AllowAnonymous]
    public async Task<IActionResult> SalidaOlvidada([FromBody] SalidaOlvidadaReq req)
    {
        if (!_cache.TryGetValue<int>($"fichaje:ticket:{req.Ticket}", out var empId))
            return Ok(new Respuesta(false, "Pasó mucho tiempo. La próxima vez que fiches te lo vuelve a pedir."));
        if (Hora(req.Hora) is not { } hora) return Ok(new Respuesta(false, "Poné a qué hora te fuiste."));
        if (string.IsNullOrWhiteSpace(req.Motivo)) return Ok(new Respuesta(false, "Elegí qué pasó."));
        var reg = await FichajeReglas.SalidaFaltanteAsync(_db, empId, HoyAr);
        if (reg is null || reg.Fecha != req.Fecha.Date) return Ok(new Respuesta(true, "Ese día ya estaba cargado.", Siguiente: Sig(reg)));
        var entro = reg.EntradaReal ?? reg.HoraEntrada!.Value;
        if (hora <= entro) return Ok(new Respuesta(false, $"Ese día entraste a las {FichajeReglas.Hhmm(entro)}. La salida tiene que ser más tarde."));
        if (!req.Confirmada && (hora - entro).TotalHours > 14)
            return Ok(new Respuesta(false, $"Serían más de 14 horas trabajadas. ¿Seguro que te fuiste a las {FichajeReglas.Hhmm(hora)}?", Confirmar: true));
        _db.HorasExtrasPendientes.Add(new HorasExtrasPendiente
        {
            EmpleadoId = empId, Fecha = reg.Fecha, Tipo = "SALIDA", Hora = hora, Origen = "OLVIDO",
            Motivo = Cortar(req.Motivo, 80), Comentario = Cortar(req.Comentario, 400)
        });
        await _db.SaveChangesAsync();
        return Ok(new Respuesta(true, "Guardada. Falta que la aprueben.", Siguiente: Sig(await FichajeReglas.SalidaFaltanteAsync(_db, empId, HoyAr))));
    }

    private static SiguienteDto? Sig(HorasExtrasRegistro? r) => r is null ? null : new(r.Fecha, FichajeReglas.Hhmm(r.EntradaReal ?? r.HoraEntrada!.Value));

    public record LlegueAntesReq(string Ticket, string? QuienPidio);

    /// <summary>"Sí, me pidieron venir antes": cuenta la hora fija hasta que lo aprueben.</summary>
    [HttpPost("llegue-antes"), AllowAnonymous]
    public async Task<IActionResult> LlegueAntes([FromBody] LlegueAntesReq req)
    {
        if (!_cache.TryGetValue<int>($"fichaje:ticket:{req.Ticket}", out var empId)) return Ok(new Respuesta(false, "Pasó mucho tiempo. Avisá en la oficina."));
        if (string.IsNullOrWhiteSpace(req.QuienPidio)) return Ok(new Respuesta(false, "Poné quién te lo pidió."));
        var hoy = HoyAr;
        var reg = await _db.HorasExtrasRegistros.AsNoTracking().FirstOrDefaultAsync(r => r.EmpleadoId == empId && r.Fecha == hoy);
        if (reg?.EntradaReal is not { } real) return Ok(new Respuesta(false, "No encuentro tu entrada de hoy."));
        if (!await _db.HorasExtrasPendientes.AnyAsync(p => p.EmpleadoId == empId && p.Fecha == hoy && p.Tipo == "ENTRADA_ANTES"))
        {
            _db.HorasExtrasPendientes.Add(new HorasExtrasPendiente
            {
                EmpleadoId = empId, Fecha = hoy, Tipo = "ENTRADA_ANTES", Hora = real, Origen = "ANTES",
                Motivo = "Le pidieron venir antes", Comentario = Cortar("Se lo pidió: " + req.QuienPidio!.Trim(), 400)
            });
            await _db.SaveChangesAsync();
        }
        return Ok(new Respuesta(true, "Listo. Falta que lo aprueben."));
    }

    // ───────────── Público: excepcional (lejos o sin conexión) ─────────────

    /// <param name="HoraMs">Reloj del celular al fichar. EnviadoMs = reloj del mismo celular al mandar: con la
    /// diferencia contra el servidor se corrige un reloj mal puesto.</param>
    public record ExcepcionalReq(string ClienteId, int? EmpleadoId, string? Slug, string Pin, string Tipo, long HoraMs, long EnviadoMs,
        decimal? Lat, decimal? Lon, string? Motivo, string? Comentario);

    [HttpPost("excepcional"), AllowAnonymous]
    public async Task<IActionResult> Excepcional([FromBody] ExcepcionalReq req)
    {
        var pin = (req.Pin ?? "").Trim();
        if (pin.Length != 3 || string.IsNullOrWhiteSpace(req.ClienteId)) return Ok(new Respuesta(false, "PIN incorrecto"));
        var candidatos = await _db.HorasExtrasEmpleados.Where(e => e.IsActive && e.DniUltimos3 == pin).ToListAsync();
        var desdeLink = !string.IsNullOrWhiteSpace(req.Slug);
        var emp = desdeLink ? candidatos.FirstOrDefault(e => HorasExtrasController.Slugify(e.Nombre) == HorasExtrasController.Slugify(req.Slug!))
                            : candidatos.FirstOrDefault(e => e.Id == req.EmpleadoId);
        if (emp is null) return Ok(new Respuesta(false, "PIN incorrecto"));
        if (desdeLink ? !emp.FicharRemoto : !emp.MostrarEnFichador) return Ok(new Respuesta(false, "No tenés habilitado fichar desde acá. Avisá en la oficina."));
        var tipo = req.Tipo == "ENTRADA" ? "ENTRADA" : "SALIDA";
        if (desdeLink && tipo == "ENTRADA") return Ok(new Respuesta(false, "La entrada se ficha solo en el depósito."));
        if (string.IsNullOrWhiteSpace(req.Motivo) || (req.Comentario?.Trim().Length ?? 0) < 5)
            return Ok(new Respuesta(false, "Faltan el motivo y contar qué pasó."));
        if (await _db.HorasExtrasPendientes.AnyAsync(p => p.ClienteId == req.ClienteId)) return Ok(new Respuesta(true, "Ya estaba mandado."));

        var atrasoMs = req.EnviadoMs - req.HoraMs;   // cuánto esperó en el celular
        if (atrasoMs < -60_000 || atrasoMs > 7L * 24 * 3600_000) return Ok(new Respuesta(false, "La hora de ese fichaje no es válida. Avisá en la oficina."));
        var cuando = DateTime.UtcNow.AddMilliseconds(-Math.Max(0, atrasoMs)).AddHours(-3);
        var fecha = cuando.Date;
        var hora = new TimeSpan(cuando.Hour, cuando.Minute, 0);

        // El fichaje normal SÍ había entrado y solo se perdió la respuesta: no duplicar.
        var reg = await _db.HorasExtrasRegistros.AsNoTracking().FirstOrDefaultAsync(r => r.EmpleadoId == emp.Id && r.Fecha == fecha);
        var ya = tipo == "SALIDA" ? reg?.SalidaReal : reg?.EntradaReal;
        if (ya is { } y && Math.Abs((y - hora).TotalMinutes) <= 5) return Ok(new Respuesta(true, "Ya estaba fichado."));

        // Mandar otra del mismo día reemplaza la anterior sin aprobar.
        await FichajeReglas.CerrarPendientesAsync(_db, emp.Id, fecha, "otro fichaje", tipo);
        int? dist = null;
        var cfg = await _db.HorasExtrasConfigFichadas.AsNoTracking().FirstOrDefaultAsync(c => c.Id == 1);
        if (req.Lat is { } la && req.Lon is { } lo && cfg?.NegocioLat is { } nla && cfg.NegocioLon is { } nlo)
            dist = (int)Math.Min(20_000_000, HorasExtrasController.DistanciaMetros(nla, nlo, la, lo));
        _db.HorasExtrasPendientes.Add(new HorasExtrasPendiente
        {
            EmpleadoId = emp.Id, Fecha = fecha, Tipo = tipo, Hora = hora, Origen = desdeLink && atrasoMs < 120_000 ? "LEJOS" : "SINCONEXION",
            Motivo = Cortar(req.Motivo, 80), Comentario = Cortar(req.Comentario, 400),
            Lat = req.Lat, Lon = req.Lon, DistanciaM = dist, ClienteId = Cortar(req.ClienteId, 64)
        });
        await _db.SaveChangesAsync();
        return Ok(new Respuesta(true, $"{(tipo == "SALIDA" ? "Salida" : "Entrada")} de las {FichajeReglas.Hhmm(hora)} mandada. Falta que la aprueben."));
    }

    // ───────────── Admin y oficina ─────────────

    private string Quien() => Request.Headers["X-Operator-Name"].FirstOrDefault() is { Length: > 0 } op ? op.Trim() : (User.Identity?.Name ?? "?");

    private async Task<bool> PuedeAprobarAsync()
    {
        if (User.IsInRole("admin")) return true;
        if (!int.TryParse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var uid)) return false;
        var rol = await _db.Users.AsNoTracking().Where(u => u.Id == uid && u.IsActive).Select(u => (int?)u.RoleId).FirstOrDefaultAsync();
        return rol is not null && await _db.RolePermissions.AsNoTracking().AnyAsync(rp => rp.RoleId == rol && rp.MenuKey == "oficina");
    }

    private bool EsPropio(string nombreEmpleado)
    {
        static string P(string s) => HorasExtrasController.Slugify(s).Split('-')[0];
        return P(Quien()) is { Length: > 0 } q && q == P(nombreEmpleado);
    }

    public record PendienteDto(int Id, int EmpleadoId, int? NomEmpleadoId, string Nombre, DateTime Fecha, string Tipo, string Hora, string? HoraEntrada,
        string? HoraFija, string Origen, string? Motivo, string? Comentario, int? DistanciaM, int VecesEnElMes, bool EsPropio, DateTime CreatedAt);

    [HttpGet("pendientes"), Authorize]
    public async Task<IActionResult> Pendientes()
    {
        if (!await PuedeAprobarAsync()) return Ok(new List<PendienteDto>());
        var pend = await _db.HorasExtrasPendientes.AsNoTracking().Include(p => p.Empleado).Where(p => p.Estado == "PENDIENTE")
            .OrderBy(p => p.Fecha).ThenBy(p => p.Id).ToListAsync();
        if (pend.Count == 0) return Ok(new List<PendienteDto>());
        var ids = pend.Select(p => p.EmpleadoId).Distinct().ToList();
        var desde = pend.Min(p => p.Fecha); desde = new DateTime(desde.Year, desde.Month, 1);
        var regs = await _db.HorasExtrasRegistros.AsNoTracking().Where(r => ids.Contains(r.EmpleadoId) && r.Fecha >= desde).ToListAsync();
        var todos = await _db.HorasExtrasPendientes.AsNoTracking()
            .Where(p => ids.Contains(p.EmpleadoId) && p.Fecha >= desde && p.Estado != "REEMPLAZADA").Select(p => new { p.EmpleadoId, p.Fecha, p.Tipo }).ToListAsync();
        return Ok(pend.Select(p =>
        {
            var r = regs.FirstOrDefault(x => x.EmpleadoId == p.EmpleadoId && x.Fecha == p.Fecha);
            var ent = r?.EntradaReal ?? r?.HoraEntrada;
            return new PendienteDto(p.Id, p.EmpleadoId, p.Empleado!.NomEmpleadoId, p.Empleado.Nombre, p.Fecha, p.Tipo, FichajeReglas.Hhmm(p.Hora),
                ent is { } e ? FichajeReglas.Hhmm(e) : null,
                p.Tipo == "ENTRADA_ANTES" && FichajeReglas.EntradaFija(p.Empleado, p.Fecha) is { } f ? FichajeReglas.Hhmm(f) : null,
                p.Origen, p.Motivo, p.Comentario, p.DistanciaM,
                todos.Count(t => t.EmpleadoId == p.EmpleadoId && t.Tipo == p.Tipo && t.Fecha.Year == p.Fecha.Year && t.Fecha.Month == p.Fecha.Month),
                EsPropio(p.Empleado.Nombre), p.CreatedAt);
        }).ToList());
    }

    /// <param name="Accion">aprobar · corregir (con Hora) · rechazar (solo "vino antes": queda la hora fija)</param>
    public record ResolverReq(string Accion, string? Hora = null);

    [HttpPost("pendientes/{id:int}/resolver"), Authorize]
    public async Task<IActionResult> Resolver(int id, [FromBody] ResolverReq req)
    {
        if (!await PuedeAprobarAsync()) return Forbid();
        var p = await _db.HorasExtrasPendientes.Include(x => x.Empleado).FirstOrDefaultAsync(x => x.Id == id);
        if (p is null) return NotFound(new { error = "No existe" });
        if (p.Estado != "PENDIENTE") return BadRequest(new { error = $"Ya lo resolvió {p.ResueltoPor}." });
        if (EsPropio(p.Empleado!.Nombre)) return BadRequest(new { error = "No podés aprobar tus propias horas. Que lo haga otra persona." });

        var corrige = req.Accion == "corregir";
        TimeSpan hora = p.Hora;
        if (corrige)
        {
            if (Hora(req.Hora) is not { } h) return BadRequest(new { error = "Poné la hora correcta." });
            hora = h;
        }
        else if (req.Accion == "rechazar")
        {
            if (p.Tipo != "ENTRADA_ANTES") return BadRequest(new { error = "Una salida se aprueba o se corrige: si no, el día queda sin horas." });
        }
        else if (req.Accion != "aprobar") return BadRequest(new { error = "Acción inválida" });

        if (req.Accion != "rechazar")
        {
            var reg = await _db.HorasExtrasRegistros.FirstOrDefaultAsync(r => r.EmpleadoId == p.EmpleadoId && r.Fecha == p.Fecha);
            if (reg is null)
            {
                reg = new HorasExtrasRegistro { EmpleadoId = p.EmpleadoId, Fecha = p.Fecha, Cantidad = 0m };
                _db.HorasExtrasRegistros.Add(reg);
            }
            else reg.UpdatedAt = DateTime.UtcNow;
            if (p.Tipo == "SALIDA")
            {
                if (reg.HoraEntrada is { } he && hora <= (reg.EntradaReal ?? he)) return BadRequest(new { error = $"Ese día entró a las {FichajeReglas.Hhmm(reg.EntradaReal ?? he)}. La salida tiene que ser más tarde." });
                // La hora que declaró el celular en el momento es la real; una olvidada es de memoria y no se guarda como fichada.
                if (corrige) { reg.HoraSalida = hora; if (p.Origen != "OLVIDO") reg.SalidaReal = p.Hora; }
                else { FichajeReglas.PonerSalida(reg, p.Empleado, hora); if (p.Origen == "OLVIDO") reg.SalidaReal = null; }
            }
            else if (p.Tipo == "ENTRADA")
            {
                if (corrige) { reg.HoraEntrada = hora; reg.EntradaReal = p.Hora; }
                else FichajeReglas.PonerEntrada(reg, p.Empleado, hora);
            }
            else reg.HoraEntrada = hora;   // ENTRADA_ANTES: cuenta desde que llegó
        }
        p.Estado = req.Accion == "rechazar" ? "RECHAZADA" : corrige ? "CORREGIDA" : "APROBADA";
        p.HoraFinal = hora; p.ResueltoPor = Cortar(Quien(), 120); p.ResueltoAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return Ok(new { ok = true });
    }

    public record ConfigDto(string? EntradaFija, string? SalidaFija, string? EntradaFijaSabado, string? SalidaFijaSabado,
        int ToleranciaSalidaMin, int AvisoAntesMin, DateTime? HorasFijasDesde, int? DiasVisibles, bool FicharRemoto);

    [HttpGet("config/{id:int}"), Authorize(Roles = "admin")]
    public async Task<IActionResult> GetConfig(int id)
    {
        var e = await _db.HorasExtrasEmpleados.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
        if (e is null) return NotFound();
        static string? T(TimeSpan? t) => t is { } v ? FichajeReglas.Hhmm(v) : null;
        return Ok(new ConfigDto(T(e.EntradaFija), T(e.SalidaFija), T(e.EntradaFijaSabado), T(e.SalidaFijaSabado),
            e.ToleranciaSalidaMin, e.AvisoAntesMin, e.HorasFijasDesde, e.DiasVisibles, e.FicharRemoto));
    }

    [HttpPut("config/{id:int}"), Authorize(Roles = "admin")]
    public async Task<IActionResult> PutConfig(int id, [FromBody] ConfigDto d)
    {
        var e = await _db.HorasExtrasEmpleados.FindAsync(id);
        if (e is null) return NotFound();
        e.EntradaFija = Hora(d.EntradaFija); e.SalidaFija = Hora(d.SalidaFija);
        e.EntradaFijaSabado = Hora(d.EntradaFijaSabado); e.SalidaFijaSabado = Hora(d.SalidaFijaSabado);
        e.ToleranciaSalidaMin = Math.Clamp(d.ToleranciaSalidaMin, 0, 240);
        e.AvisoAntesMin = Math.Clamp(d.AvisoAntesMin, 0, 600);
        var hayFijas = e.EntradaFija.HasValue || e.SalidaFija.HasValue || e.EntradaFijaSabado.HasValue || e.SalidaFijaSabado.HasValue;
        if (hayFijas && d.HorasFijasDesde is null) return BadRequest(new { error = "Poné desde qué día cuentan las horas fijas." });
        e.HorasFijasDesde = d.HorasFijasDesde?.Date;
        e.DiasVisibles = d.DiasVisibles is { } n ? Math.Clamp(n, -1, 60) : null;
        e.FicharRemoto = d.FicharRemoto;
        e.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return Ok(new { ok = true });
    }
}
