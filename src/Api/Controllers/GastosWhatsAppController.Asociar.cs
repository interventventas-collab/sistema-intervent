using System.Globalization;
using System.Text.RegularExpressions;
using Api.Models;
using Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Api.Controllers;

/// <summary>
/// 19/12/2026: "Ya está cargado". Pedido del dueño: si el gasto del grupo ya lo volcaron por otro lado, poder asociarlo
/// a ese sin duplicar. Queda ASOCIADO: no crea salida de caja ni suma en el mes (el resumen solo cuenta APROBADO).
/// Se puede atar a otro gasto, a un pago a proveedor o a una salida de caja (ahí entran los sueldos).
/// Nunca asocia solo: hay muchos pagos distintos con el mismo importe. Maqueta: scratchpad/Gastos_ya_esta_cargado_PROPUESTA.png
/// </summary>
public partial class GastosWhatsAppController
{
    public record AsociableDto(string Tipo, int Id, string Titulo, string? Texto, decimal Importe, DateTime Fecha);

    private record Posible(AsociableDto Dto, HashSet<string> Palabras, string Buscable, int? ProveedorId);

    private static string Una(string? s, int max) { var t = Regex.Replace(s ?? "", @"\s+", " ").Trim(); return t.Length <= max ? t : t[..max].TrimEnd() + "…"; }
    private static string Pesos(decimal v) => "$" + v.ToString(v == Math.Truncate(v) ? "N0" : "N2", CultureInfo.GetCultureInfo("es-AR"));

    /// <summary>Todo lo que ya sacó plata desde esa fecha. Cada cosa una sola vez: la salida de un gasto o de un pago
    /// redirigido a proveedor no se repite como salida de caja.</summary>
    private async Task<List<Posible>> PosiblesAsync(DateTime desde)
    {
        var res = new List<Posible>();
        void Sumar(AsociableDto d, string palabras, int? prov)
            => res.Add(new(d, PalabrasDe(palabras).ToHashSet(), SinAcentos($"{d.Titulo} {d.Texto} {palabras}"), prov));

        var provs = await _db.CafeProveedores.AsNoTracking().Select(p => new { p.Id, p.Nombre }).ToDictionaryAsync(p => p.Id, p => p.Nombre);
        var gastos = await _db.GastosWhatsApp.AsNoTracking()
            .Where(g => (g.Estado == "APROBADO" || g.Estado == "APLICADO") && g.Importe != null && g.CreatedAt >= desde).ToListAsync();
        foreach (var g in gastos)
        {
            var prov = g.ProveedorId is int p && provs.TryGetValue(p, out var n) ? n : null;
            var titulo = string.Join(" · ", new[] { "Gasto " + (g.Estado == "APLICADO" ? "con pago " + g.PagoNumero : "aprobado"), g.Concepto, prov }.Where(x => !string.IsNullOrEmpty(x)));
            Sumar(new("GASTO", g.Id, titulo, Una(g.Texto, 90), g.Importe!.Value, g.CreatedAt.AddHours(-3).Date), $"{g.Texto} {prov}", g.ProveedorId);
        }
        var pagosDeGastos = gastos.Where(g => g.PagoId != null).Select(g => g.PagoId!.Value).ToHashSet();
        var movsDeGastos = gastos.Where(g => g.CajaMovimientoId != null).Select(g => g.CajaMovimientoId!.Value).ToHashSet();

        foreach (var p in await _db.CafePagosProveedor.AsNoTracking().Where(p => p.Estado != "ANULADA" && p.Fecha >= desde)
            .Select(p => new { p.Id, p.Numero, p.Fecha, p.ProveedorId, p.Total, p.Observaciones }).ToListAsync())
        {
            if (pagosDeGastos.Contains(p.Id)) continue;
            var prov = provs.GetValueOrDefault(p.ProveedorId, "?");
            // Lo que dice de qué cliente vino una redirigida no habla del gasto: se muestra y se busca, pero no cuenta como parecido.
            Sumar(new("PAGO", p.Id, $"Pago a {prov}", Una($"{p.Numero} {p.Observaciones}", 90), p.Total, p.Fecha.Date), prov, p.ProveedorId);
        }
        foreach (var m in await _db.CafeCajaMovimientos.AsNoTracking().Include(m => m.Caja)
            .Where(m => m.Tipo == "SALIDA" && m.Importe < 0 && m.AnuladoAt == null && m.TransferenciaGrupoId == null && m.Fecha >= desde).ToListAsync())
        {
            if (movsDeGastos.Contains(m.Id) || Regex.IsMatch(m.Motivo, @"^Redirigido a .*\(proveedor\)")) continue;
            var sueldo = m.Motivo.StartsWith("Sueldo");
            Sumar(new("CAJA", m.Id, sueldo ? Una(m.Motivo, 90) : $"Salida de {m.Caja?.Nombre ?? "caja"}", sueldo ? m.Caja?.Nombre : Una(m.Motivo, 90), -m.Importe, m.Fecha.Date),
                m.Motivo.StartsWith("Redirigido") ? m.Motivo.Split(" de ")[0] : m.Motivo, null);
        }
        return res;
    }

    private static decimal Dif(decimal a, decimal b) => b == 0 ? 1 : Math.Abs(a - b) / b;
    private static bool HablanDeLoMismo(HashSet<string> palabras, int? prov, Posible p) => (prov is not null && prov == p.ProveedorId) || p.Palabras.Overlaps(palabras);

    /// <summary>Para cada pendiente, el que casi seguro es el mismo (si hay): mismo importe, pocos días y hablan de lo
    /// mismo; o un gasto de importe grande, que raro se repite. La pantalla pregunta "¿Es este?".</summary>
    [HttpGet("asociables/sugeridos")]
    public async Task<IActionResult> Sugeridos()
    {
        var pend = await _db.GastosWhatsApp.AsNoTracking().Where(g => g.Estado == "PENDIENTE" && !g.NoEsRepetido && g.Importe != null).ToListAsync();
        var res = new Dictionary<int, AsociableDto>();
        if (pend.Count == 0) return Ok(res);
        var posibles = await PosiblesAsync(pend.Min(g => g.CreatedAt).AddDays(-6));
        var provs = (await SugerenciasAsync(pend)).Proveedor;
        foreach (var g in pend)
        {
            var dia = g.CreatedAt.AddHours(-3).Date; var imp = g.Importe!.Value; var palabras = PalabrasDe(g.Texto).ToHashSet();
            int? prov = provs.TryGetValue(g.Id, out var pv) ? pv : null;
            var mejor = posibles.Where(p => Dif(p.Dto.Importe, imp) <= 0.0005m && Math.Abs((p.Dto.Fecha - dia).TotalDays) <= 4)
                .Select(p => (P: p, Igual: HablanDeLoMismo(palabras, prov, p)))
                .Where(x => x.Igual || (x.P.Dto.Tipo == "GASTO" && imp >= 50000m))
                .OrderByDescending(x => x.Igual).ThenBy(x => Math.Abs(x.P.Dto.Importe - imp)).ThenBy(x => Math.Abs((x.P.Dto.Fecha - dia).TotalDays)).FirstOrDefault();
            if (mejor.P is not null) res[g.Id] = mejor.P.Dto;
        }
        return Ok(res);
    }

    /// <summary>"¿Cuál es?": sin buscar, los más parecidos; con algo escrito, por importe o palabras en los últimos 4 meses.</summary>
    [HttpGet("{id:int}/asociables")]
    public async Task<IActionResult> Asociables(int id, [FromQuery] string? q = null, [FromQuery] decimal? importe = null)
    {
        var g = await _db.GastosWhatsApp.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
        if (g is null) return NotFound();
        var dia = g.CreatedAt.AddHours(-3).Date; var imp = importe ?? g.Importe; var palabras = PalabrasDe(g.Texto).ToHashSet();
        int? prov = (await SugerenciasAsync(new() { g })).Proveedor.TryGetValue(g.Id, out var pv) ? pv : null;
        var buscando = !string.IsNullOrWhiteSpace(q);
        var posibles = (await PosiblesAsync(dia.AddDays(buscando ? -120 : -20))).Where(p => !(p.Dto.Tipo == "GASTO" && p.Dto.Id == id));

        if (buscando)
            foreach (var parte in Regex.Split(SinAcentos(q!.Trim()), @"\s+"))
            {
                // "2.367.900", "$6000" o "6000,50": se compara con el importe sin centavos; lo demás, con el texto.
                var num = Regex.IsMatch(parte, @"^\$?\d[\d.]*(,\d{1,2})?$") ? parte.TrimStart('$').Split(',')[0].Replace(".", "") : null;
                posibles = posibles.Where(p => p.Buscable.Contains(parte) || (num is not null && Math.Truncate(p.Dto.Importe).ToString(CultureInfo.InvariantCulture).StartsWith(num)));
            }
        double Puntos(Posible p)
        {
            var d = imp is decimal i ? Dif(p.Dto.Importe, i) : 1m;
            return (HablanDeLoMismo(palabras, prov, p) ? 3 : 0) + (d <= 0.0005m ? 3 : d <= 0.01m ? 2 : d <= 0.1m ? 1 : 0) - Math.Abs((p.Dto.Fecha - dia).TotalDays) * 0.1;
        }
        if (!buscando)
            posibles = posibles.Where(p => Math.Abs((p.Dto.Fecha - dia).TotalDays) <= 20 && (imp is not decimal i ? HablanDeLoMismo(palabras, prov, p)
                : Dif(p.Dto.Importe, i) <= 0.01m || (Dif(p.Dto.Importe, i) <= 0.1m && HablanDeLoMismo(palabras, prov, p))));
        return Ok(posibles.OrderByDescending(Puntos).ThenByDescending(p => p.Dto.Fecha).Take(buscando ? 20 : 6).Select(p => p.Dto).ToList());
    }

    /// <summary>Tipo null = "ya está cargado, pero no lo encuentro".</summary>
    public record AsociarRequest(string? Tipo, int? Id);
    [HttpPost("{id:int}/asociar")]
    public async Task<IActionResult> Asociar(int id, [FromBody] AsociarRequest r)
    {
        var g = await _db.GastosWhatsApp.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
        if (g is null) return NotFound();
        string detalle = "sin indicar cuál";
        if (r.Tipo is not null)
        {
            var fecha = r.Tipo switch
            {
                "GASTO" => await _db.GastosWhatsApp.Where(x => x.Id == r.Id && x.Id != id).Select(x => (DateTime?)x.CreatedAt).FirstOrDefaultAsync(),
                "PAGO" => await _db.CafePagosProveedor.Where(x => x.Id == r.Id).Select(x => (DateTime?)x.Fecha).FirstOrDefaultAsync(),
                "CAJA" => await _db.CafeCajaMovimientos.Where(x => x.Id == r.Id).Select(x => (DateTime?)x.Fecha).FirstOrDefaultAsync(),
                _ => null
            };
            var a = fecha is DateTime f ? (await PosiblesAsync(f.AddDays(-1))).FirstOrDefault(p => p.Dto.Tipo == r.Tipo && p.Dto.Id == r.Id)?.Dto : null;
            if (a is null) return BadRequest(new { message = "Ese ya no está: buscá de nuevo" });
            detalle = $"{a.Titulo}{(string.IsNullOrEmpty(a.Texto) ? "" : " · " + Una(a.Texto, 60))} · {Pesos(a.Importe)} del {a.Fecha:dd/MM}";
        }
        detalle = Una(detalle, 198);
        var quien = Quien();
        // Solo uno gana: si otro lo aprobó recién, no se toca.
        var ok = await _db.GastosWhatsApp.Where(x => x.Id == id && x.Estado == "PENDIENTE").ExecuteUpdateAsync(u => u
            .SetProperty(x => x.Estado, "ASOCIADO").SetProperty(x => x.AsociadoTipo, r.Tipo).SetProperty(x => x.AsociadoId, r.Tipo == null ? null : r.Id)
            .SetProperty(x => x.AsociadoDetalle, detalle).SetProperty(x => x.Duda, (string?)null)
            .SetProperty(x => x.ResueltoPor, quien).SetProperty(x => x.ResueltoAt, (DateTime?)DateTime.UtcNow)) == 1;
        if (!ok) return BadRequest(new { message = "Este gasto ya no está para aprobar" });
        await PasarFotosAsync(g, r.Tipo, r.Id);
        await ReaccionarAsync(g, GastoWhatsAppService.EmojiCargado);
        await Grupo.ReaccionarGastoAsync(_db, id);
        return Ok();
    }

    /// <summary>"No, es otro gasto": no vuelve a preguntar por este.</summary>
    [HttpPost("{id:int}/no-es-repetido")]
    public async Task<IActionResult> NoEsRepetido(int id)
    {
        var g = await _db.GastosWhatsApp.FirstOrDefaultAsync(x => x.Id == id && x.Estado == "PENDIENTE");
        if (g is null) return BadRequest(new { message = "Ese gasto ya no está para aprobar" });
        g.NoEsRepetido = true;
        if (g.Duda?.StartsWith("Puede ser el mismo") == true) g.Duda = null;
        await _db.SaveChangesAsync();
        return Ok();
    }

    private async Task<List<string>> FotosDelGastoAsync(GastoWhatsApp g)
    {
        var l = await _db.GastosWhatsAppAdjuntos.AsNoTracking().Where(x => x.GastoId == g.Id).OrderBy(x => x.Id).Select(x => x.MediaUrl).ToListAsync();
        if (g.MediaUrl is not null) l.Insert(0, g.MediaUrl);
        return l;
    }

    /// <summary>El ticket se suma al que ya estaba (a otro gasto o a un pago; una salida de caja no lleva archivos).
    /// El gasto asociado también se lo queda. Si falla, la asociación vale igual.</summary>
    private async Task PasarFotosAsync(GastoWhatsApp g, string? tipo, int? a)
    {
        try
        {
            var fotos = await FotosDelGastoAsync(g);
            if (fotos.Count == 0) return;
            if (tipo == "GASTO" && await _db.GastosWhatsApp.FirstOrDefaultAsync(x => x.Id == a) is { } o) await GastosGrupoService.PegarFotosAsync(_db, o, fotos);
            else if (tipo == "PAGO" && a is int pid)
                foreach (var (url, i) in fotos.Select((u, i) => (u, i)))
                {
                    var nombre = Path.GetFileName(url.Split('?')[0]); var ruta = Path.Combine(GastosGrupoService.UploadsDir, nombre);
                    if (!System.IO.File.Exists(ruta)) continue;
                    var datos = await System.IO.File.ReadAllBytesAsync(ruta); var ext = Path.GetExtension(nombre).ToLowerInvariant();
                    _db.CafePagoProveedorArchivos.Add(new CafePagoProveedorArchivo
                    {
                        PagoId = pid, FileName = $"{ArchivoDe(g.Id)}{i + 1}{ext}", FileSize = datos.Length, Contenido = datos, UploadedBy = Quien(), UploadedAt = DateTime.UtcNow,
                        ContentType = ext switch { ".pdf" => "application/pdf", ".png" => "image/png", ".webp" => "image/webp", _ => "image/jpeg" },
                    });
                }
            await _db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            _db.ChangeTracker.Clear();
            HttpContext.RequestServices.GetRequiredService<ILogger<GastosWhatsAppController>>().LogWarning(ex, "[gastos] pasar fotos del {Id}", g.Id);
        }
    }
    private static string ArchivoDe(int gastoId) => $"gasto-com-{gastoId}-";

    /// <summary>Al deshacer: se sacan del otro las fotos que había llevado este, y se suelta.</summary>
    private async Task DesasociarAsync(GastoWhatsApp g)
    {
        if (g.Estado != "ASOCIADO") return;
        if (g.AsociadoTipo == "GASTO" && await _db.GastosWhatsApp.FirstOrDefaultAsync(x => x.Id == g.AsociadoId) is { } o)
        {
            var mias = await FotosDelGastoAsync(g);
            var adj = await _db.GastosWhatsAppAdjuntos.Where(x => x.GastoId == o.Id).OrderBy(x => x.Id).ToListAsync();
            _db.GastosWhatsAppAdjuntos.RemoveRange(adj.Where(x => mias.Contains(x.MediaUrl)));
            if (o.MediaUrl is not null && mias.Contains(o.MediaUrl))
            {
                var otra = adj.FirstOrDefault(x => !mias.Contains(x.MediaUrl));
                o.MediaUrl = otra?.MediaUrl; o.MediaFilename = otra?.MediaFilename;
                if (otra is not null) _db.GastosWhatsAppAdjuntos.Remove(otra);
            }
        }
        else if (g.AsociadoTipo == "PAGO")
        {
            var nombre = ArchivoDe(g.Id);
            await _db.CafePagoProveedorArchivos.Where(x => x.PagoId == g.AsociadoId && x.FileName.StartsWith(nombre)).ExecuteDeleteAsync();
        }
        g.AsociadoTipo = null; g.AsociadoId = null; g.AsociadoDetalle = null;
    }

    /// <summary>Si después anularon o ignoraron aquel al que estaba atado, la plata dejó de estar cargada:
    /// el gasto vuelve solo a "Para aprobar", avisando.</summary>
    private async Task SoltarHuerfanosAsync()
    {
        var ids = await _db.GastosWhatsApp.Where(g => g.Estado == "ASOCIADO" && (
                (g.AsociadoTipo == "GASTO" && !_db.GastosWhatsApp.Any(x => x.Id == g.AsociadoId && x.Estado != "IGNORADO" && x.Estado != "RECHAZADO"))
                || (g.AsociadoTipo == "PAGO" && !_db.CafePagosProveedor.Any(x => x.Id == g.AsociadoId && x.Estado != "ANULADA"))
                || (g.AsociadoTipo == "CAJA" && !_db.CafeCajaMovimientos.Any(x => x.Id == g.AsociadoId && x.AnuladoAt == null))))
            .ToListAsync();
        if (ids.Count == 0) return;
        foreach (var g in ids)
        {
            g.Duda = Una($"El que ya estaba cargado se anuló: {g.AsociadoDetalle}", 198);
            await DesasociarAsync(g);
            g.Estado = "PENDIENTE"; g.ResueltoPor = null; g.ResueltoAt = null;
        }
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
    }
}
