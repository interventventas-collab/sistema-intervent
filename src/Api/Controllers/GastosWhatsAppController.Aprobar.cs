using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Api.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Api.Controllers;

/// <summary>
/// 30/11/2026: pedido del dueño: "estos gastos son servicios, mantenimiento, comida… el 90 % sin factura.
/// Necesito aprobarlos, clasificarlos fácil y que me vayan haciendo una suma mensual por concepto".
/// - Aprobar = un toque: elige concepto ("Grupo › Detalle") y caja; crea una SALIDA en esa caja
///   (Cafe_CajaMovimientos) y el gasto queda APROBADO. Deshacer anula esa salida (no se borra).
/// - El concepto lo sugiere el sistema: primero por lo que ya se aprobó con palabras parecidas,
///   si no por palabras fijas (ferretería, service, logística…).
/// - La caja: la que dijo el texto (efectivo / MP / transferencia), si no la última que usó esa
///   persona, si no la de efectivo.
/// - Resumen del mes: SOLO lo APROBADO, por la fecha en que llegó el mensaje (hora argentina).
/// </summary>
public partial class GastosWhatsAppController
{
    /// <summary>Conceptos que salen siempre (además se suman los que se fueron creando con "otro…").</summary>
    public static readonly string[] ConceptosBase =
    {
        "Mantenimiento › Ferretería", "Service cafeteras", "Comida",
        "Mercadería", "Intereventos",
        "Fletes y logística", "Mantenimiento vehículos", "Limpieza", "Librería y oficina", "Varios",
    };

    private static readonly (string Regex, string Concepto)[] Palabras =
    {
        (@"mercader", "Mercadería"),
        (@"intereven|inter\s+eventos", "Intereventos"),
        (@"ferreter|tornill|bulon|pintur|cinta|candado|cerradur", "Mantenimiento › Ferretería"),
        (@"nafta|combustib|gasoil|diesel|\bypf\b|\bshell\b|axion|\bgnc\b|mecanic|gomer|cubierta|neumatic|\bvtv\b|camioneta|vehicul|\bauto\b|aceite", "Mantenimiento vehículos"),
        (@"service|repar|arregl|tecnic|plomer|electric|gasista|pulid|caldera|presostato|sensor|mantenim|cafetera", "Service cafeteras"),
        (@"comida|almuerz|cena|pizza|empanad|sandwich|sanguch|asado|milanes|gaseosa|\bcoca\b|galletit|medialun|panaderia|desayun|vianda", "Comida"),
        (@"flete|logistic|envio|cadete|\bmoto\b|uber|remis|taxi|peaje|estacionam", "Fletes y logística"),
        (@"limpiez|lavandin|detergent|trapo|escoba|desinfect", "Limpieza"),
        (@"librer|resma|papel|tinta|toner|birome|fotocop", "Librería y oficina"),
    };

    private static readonly HashSet<string> NoCuentan = new()
    {
        "total", "semana", "anterior", "lista", "para", "retirar", "pago", "pague", "gasto", "gastos",
        "pesos", "efectivo", "transferencia", "mercado", "hoy", "ayer", "anteayer", "con", "del", "los", "las",
    };

    private static string SinAcentos(string s)
    {
        var n = s.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();
        foreach (var c in n) if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        return sb.ToString();
    }

    private static IEnumerable<string> PalabrasDe(string texto) =>
        Regex.Matches(SinAcentos(texto), @"[a-zñ]{4,}").Select(m => m.Value).Where(w => !NoCuentan.Contains(w)).Distinct();

    private record Sugs(Dictionary<int, string> Concepto, Dictionary<int, int> Caja, Dictionary<int, string> Cajas);

    private async Task<Sugs> SugerenciasAsync(List<GastoWhatsApp> gs)
    {
        var cajas = await _db.CafeCajas.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c);
        var nombres = cajas.ToDictionary(k => k.Key, v => v.Value.Nombre);
        var res = new Sugs(new(), new(), nombres);
        var pend = gs.Where(g => g.Estado == "PENDIENTE").ToList();
        if (pend.Count == 0) return res;

        // Lo ya aprobado enseña: palabra → concepto (cuántas veces) y número → última caja.
        var hechos = await _db.GastosWhatsApp.AsNoTracking().Where(g => g.Estado == "APROBADO" && g.Concepto != null)
            .OrderByDescending(g => g.Id).Take(2000).Select(g => new { g.Texto, g.Concepto, g.Numero, g.CajaId }).ToListAsync();
        var aprendido = new Dictionary<string, Dictionary<string, int>>();
        foreach (var h in hechos)
            foreach (var w in PalabrasDe(h.Texto))
            {
                if (!aprendido.TryGetValue(w, out var d)) aprendido[w] = d = new();
                d[h.Concepto!] = d.GetValueOrDefault(h.Concepto!) + 1;
            }
        var ultimaCaja = new Dictionary<string, int>();
        foreach (var h in hechos) if (h.CajaId is int c) ultimaCaja.TryAdd(Services.GastoWhatsAppService.Clave(h.Numero), c);

        var activas = cajas.Values.Where(c => c.IsActive).OrderBy(c => c.Orden).ThenBy(c => c.Id).ToList();
        int? Primera(Func<CafeCaja, bool> f) => activas.FirstOrDefault(f)?.Id;
        var efectivo = Primera(c => c.Tipo == "EFECTIVO");

        foreach (var g in pend)
        {
            // Concepto: lo aprendido gana; si no, palabras fijas.
            var votos = new Dictionary<string, int>();
            foreach (var w in PalabrasDe(g.Texto))
                if (aprendido.TryGetValue(w, out var d)) foreach (var kv in d) votos[kv.Key] = votos.GetValueOrDefault(kv.Key) + kv.Value;
            string? con = votos.Count > 0 ? votos.OrderByDescending(kv => kv.Value).First().Key : null;
            if (con is null)
            {
                var t = SinAcentos(g.Texto);
                con = Palabras.FirstOrDefault(p => Regex.IsMatch(t, p.Regex)).Concepto;
            }
            if (con is not null) res.Concepto[g.Id] = con;

            int? caja = g.Medio switch
            {
                "EFECTIVO" => efectivo,
                "MERCADOPAGO" => Primera(c => c.Tipo == "BILLETERA_VIRTUAL" && SinAcentos(c.Nombre).Contains("mercado")) ?? Primera(c => c.Tipo == "BILLETERA_VIRTUAL"),
                "TRANSFERENCIA" => Primera(c => c.Tipo == "BANCO"),
                _ => null
            };
            if (caja is null && ultimaCaja.TryGetValue(Services.GastoWhatsAppService.Clave(g.Numero), out var uc) && cajas.TryGetValue(uc, out var ucj) && ucj.IsActive) caja = uc;
            caja ??= efectivo;
            if (caja is int cj) res.Caja[g.Id] = cj;
        }
        return res;
    }

    private async Task AnularMovimientoCajaAsync(GastoWhatsApp g)
    {
        if (g.CajaMovimientoId is int mid)
        {
            var mov = await _db.CafeCajaMovimientos.FirstOrDefaultAsync(m => m.Id == mid);
            if (mov is not null && mov.AnuladoAt is null) { mov.AnuladoAt = DateTime.UtcNow; mov.AnuladoPor = Quien(); mov.UpdatedAt = DateTime.UtcNow; }
        }
        g.CajaMovimientoId = null; g.CajaId = null; g.Concepto = null;
    }

    public record CajaOpcionDto(int Id, string Nombre, string Tipo);
    public record OpcionesDto(List<string> Conceptos, List<CajaOpcionDto> Cajas);

    /// <summary>Conceptos (los fijos + los creados) y cajas activas (solo nombres, sin saldos).</summary>
    [HttpGet("opciones")]
    public async Task<IActionResult> Opciones()
    {
        var usados = await _db.GastosWhatsApp.AsNoTracking().Where(g => g.Concepto != null)
            .Select(g => g.Concepto!).Distinct().ToListAsync();
        var conceptos = ConceptosBase.Concat(usados.Where(u => !ConceptosBase.Contains(u)).OrderBy(u => u)).ToList();
        var cajas = await _db.CafeCajas.AsNoTracking().Where(c => c.IsActive && c.Tipo != "EFECTIVO_USD" && c.Tipo != "CHEQUES_CARTERA")
            .OrderBy(c => c.Orden).ThenBy(c => c.Id).Select(c => new CajaOpcionDto(c.Id, c.Nombre, c.Tipo)).ToListAsync();
        return Ok(new OpcionesDto(conceptos, cajas));
    }

    private static string? LimpiarConcepto(string? c)
    {
        var t = Regex.Replace((c ?? "").Trim(), @"\s+", " ");
        t = Regex.Replace(t, @"\s*(›|>)\s*", " › ");
        if (t.Length == 0) return null;
        return t.Length > 100 ? t[..100] : t;
    }

    public record AprobarRequest(string Concepto, int CajaId, decimal? Importe);

    /// <summary>Aprueba un gasto sin factura: concepto + salida de la caja elegida.</summary>
    [HttpPost("{id:int}/aprobar")]
    public async Task<IActionResult> Aprobar(int id, [FromBody] AprobarRequest r)
    {
        var g = await _db.GastosWhatsApp.FirstOrDefaultAsync(x => x.Id == id);
        if (g is null) return NotFound();
        if (g.Estado != "PENDIENTE") return BadRequest(new { message = "Este gasto ya no está pendiente" });
        var concepto = LimpiarConcepto(r.Concepto);
        if (concepto is null) return BadRequest(new { message = "Elegí un concepto" });
        var importe = r.Importe ?? g.Importe;
        if (importe is not decimal imp || imp <= 0) return BadRequest(new { message = "Poné el importe" });
        var caja = await _db.CafeCajas.FirstOrDefaultAsync(c => c.Id == r.CajaId && c.IsActive);
        if (caja is null) return BadRequest(new { message = "Elegí de qué caja salió" });

        var texto = Regex.Replace(g.Texto ?? "", @"\s+", " ").Trim();
        var motivo = $"Gasto WhatsApp #{g.Id} · {concepto} · {texto}";
        var mov = new CafeCajaMovimiento
        {
            CajaId = caja.Id,
            Fecha = g.CreatedAt.AddHours(-3).Date,   // el día que llegó el mensaje (hora argentina)
            Tipo = "SALIDA",
            Importe = -Math.Abs(imp),
            Motivo = motivo.Length > 300 ? motivo[..300] : motivo,
            CargadoPor = Quien(),
        };
        _db.CafeCajaMovimientos.Add(mov);
        await _db.SaveChangesAsync();

        g.Estado = "APROBADO"; g.Concepto = concepto; g.CajaId = caja.Id; g.CajaMovimientoId = mov.Id;
        g.Importe = imp; g.MotivoRechazo = null; g.ResueltoPor = Quien(); g.ResueltoAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return Ok();
    }

    public record ConceptoRequest(string Concepto);

    /// <summary>Cambia el concepto de un gasto ya aprobado (la caja no se toca).</summary>
    [HttpPut("{id:int}/concepto")]
    public async Task<IActionResult> CambiarConcepto(int id, [FromBody] ConceptoRequest r)
    {
        var g = await _db.GastosWhatsApp.FirstOrDefaultAsync(x => x.Id == id);
        if (g is null) return NotFound();
        if (g.Estado != "APROBADO") return BadRequest(new { message = "Solo se cambia en un gasto aprobado" });
        var concepto = LimpiarConcepto(r.Concepto);
        if (concepto is null) return BadRequest(new { message = "Elegí un concepto" });
        g.Concepto = concepto;
        if (g.CajaMovimientoId is int mid && await _db.CafeCajaMovimientos.FirstOrDefaultAsync(m => m.Id == mid) is { } mov)
        {
            var texto = Regex.Replace(g.Texto ?? "", @"\s+", " ").Trim();
            var motivo = $"Gasto WhatsApp #{g.Id} · {concepto} · {texto}";
            mov.Motivo = motivo.Length > 300 ? motivo[..300] : motivo; mov.UpdatedAt = DateTime.UtcNow;
        }
        await _db.SaveChangesAsync();
        return Ok();
    }

    public record ResumenItemDto(int Id, string Texto, decimal Importe, DateTime CreatedAt, string? Quien);
    public record ResumenConceptoDto(string Concepto, decimal Total, int Cantidad, List<ResumenItemDto> Items);
    public record ResumenDto(int Anio, int Mes, decimal Total, decimal TotalMesAnterior,
        List<ResumenConceptoDto> Conceptos, int PendientesCant, decimal PendientesTotal);

    /// <summary>Suma del mes por concepto (solo APROBADO, por el día en que llegó el mensaje, hora argentina).</summary>
    [HttpGet("resumen")]
    public async Task<IActionResult> Resumen([FromQuery] int? anio = null, [FromQuery] int? mes = null)
    {
        var hoy = DateTime.UtcNow.AddHours(-3);
        var a = anio ?? hoy.Year; var m = mes is >= 1 and <= 12 ? mes.Value : hoy.Month;
        var desdeAr = new DateTime(a, m, 1);
        var desde = desdeAr.AddHours(3); var hasta = desdeAr.AddMonths(1).AddHours(3); var antes = desdeAr.AddMonths(-1).AddHours(3);

        var gs = await _db.GastosWhatsApp.AsNoTracking()
            .Where(g => g.Estado == "APROBADO" && g.CreatedAt >= desde && g.CreatedAt < hasta).ToListAsync();
        var anterior = await _db.GastosWhatsApp.AsNoTracking()
            .Where(g => g.Estado == "APROBADO" && g.CreatedAt >= antes && g.CreatedAt < desde).SumAsync(g => g.Importe ?? 0);
        var pend = await _db.GastosWhatsApp.AsNoTracking().Where(g => g.Estado == "PENDIENTE")
            .Select(g => g.Importe ?? 0).ToListAsync();
        var nombres = await NombresAsync();

        var conceptos = gs.GroupBy(g => g.Concepto ?? "Sin concepto")
            .Select(x => new ResumenConceptoDto(x.Key, x.Sum(g => g.Importe ?? 0), x.Count(),
                x.OrderByDescending(g => g.CreatedAt).Select(g => new ResumenItemDto(g.Id, g.Texto, g.Importe ?? 0, g.CreatedAt,
                    nombres.TryGetValue(Services.GastoWhatsAppService.Clave(g.Numero), out var n) ? n : g.NombrePerfil)).ToList()))
            .OrderByDescending(c => c.Total).ToList();
        return Ok(new ResumenDto(a, m, conceptos.Sum(c => c.Total), anterior, conceptos, pend.Count, pend.Sum()));
    }
}
