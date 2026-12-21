using System.Net.Http.Json;
using System.Globalization;
using System.Text.Json;
using Api.Models;
using Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Api.Controllers;

/// <summary>Gastos.com y el grupo de WhatsApp Web (ver Services/GastosGrupoService.cs).
/// 17/12/2026: lo del grupo entra directo a "Para aprobar"; acá queda traer ahora, la configuración, lo que no se tomó
/// como gasto y arreglar las dudas (confirmar, unir un comprobante suelto, sacar una foto que no era).</summary>
public partial class GastosWhatsAppController
{
    private GastosGrupoService Grupo => HttpContext.RequestServices.GetRequiredService<GastosGrupoService>();

    public record GrupoEstadoDto(List<string> Grupos, bool Reaccionar, bool Auto, bool FijoApagado, bool Leyendo, string? Aviso, bool AvisoEsError,
        DateTime? LeidoAt, DateTime? ProximaAt, int ReaccionesPendientes, int ReaccionesFalladas, string? ReaccionError, List<string>? GruposRedi = null);

    [HttpGet("grupo")]
    public async Task<IActionResult> GrupoVer([FromServices] IHostEnvironment env)
    {
        var sets = await _db.AppSettings.AsNoTracking().Where(s => s.Key == GastosGrupoService.KeyReaccionar || s.Key == GastosGrupoService.KeyLeidoAt)
            .ToDictionaryAsync(s => s.Key, s => s.Value);
        var auto = await GastosGrupoAutoService.PrendidaAsync(_db, env);
        DateTime? leido = DateTime.TryParse(sets.GetValueOrDefault(GastosGrupoService.KeyLeidoAt), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var l)
            ? l : await _db.GastosGrupoMensajes.MaxAsync(m => (DateTime?)m.CreatedAt);
        var fallo = await _db.GastosGrupoMensajes.AsNoTracking().Where(m => m.Reaccion == "FALLO").OrderByDescending(m => m.Id).Select(m => m.ReaccionDetalle).ToListAsync();
        var s = Grupo;
        return Ok(new GrupoEstadoDto(await GastosGrupoService.GruposAsync(_db), sets.GetValueOrDefault(GastosGrupoService.KeyReaccionar) != "0", auto,
            await GastoWhatsAppService.FijoApagadoAsync(_db), s.Leyendo, s.Aviso, s.AvisoEsError, leido,
            auto ? GastosGrupoAutoService.Proxima(DateTime.UtcNow) : null,
            await _db.GastosGrupoMensajes.CountAsync(m => m.Reaccion == "PENDIENTE"), fallo.Count, fallo.FirstOrDefault(), await GastosGrupoService.GruposRediAsync(_db)));
    }

    [HttpGet("grupo/estado")]
    public IActionResult GrupoEstado() => Ok(new { leyendo = Grupo.Leyendo });

    [HttpPost("grupo/traer")]
    public IActionResult GrupoTraer() { Grupo.Traer(); return Ok(); }   // si ya estaba leyendo, la pantalla espera a esa

    public record GrupoConfigRequest(List<string>? Grupos, bool? Reaccionar, bool? Auto = null, bool? FijoApagado = null, List<string>? GruposRedi = null);
    [HttpPut("grupo/config")]
    public async Task<IActionResult> GrupoConfig([FromBody] GrupoConfigRequest r)
    {
        static List<string> Limpios(List<string> l) => l.Select(g => (g ?? "").Trim()).Where(g => g.Length is > 0 and <= 120).Distinct().ToList();
        // Un grupo es de gastos o de redirigidas, nunca de los dos.
        if (r.Grupos is not null && Limpios(r.Grupos).Intersect(r.GruposRedi is { } gr ? Limpios(gr) : await GastosGrupoService.GruposRediAsync(_db)).Any()
            || r.Grupos is null && r.GruposRedi is not null && Limpios(r.GruposRedi).Intersect(await GastosGrupoService.GruposAsync(_db)).Any())
            return BadRequest(new { message = "Ese grupo ya está en la lista" });
        if (r.Grupos is not null) await GuardarSettingAsync(GastosGrupoService.KeyGrupos, JsonSerializer.Serialize(Limpios(r.Grupos)));
        if (r.GruposRedi is not null) await GuardarSettingAsync(GastosGrupoService.KeyGruposRedi, JsonSerializer.Serialize(Limpios(r.GruposRedi)));
        if (r.Reaccionar is bool b) await GuardarSettingAsync(GastosGrupoService.KeyReaccionar, b ? "1" : "0");
        if (r.Auto is bool a) await GuardarSettingAsync(GastosGrupoService.KeyAuto, a ? "1" : "0");
        if (r.FijoApagado is bool f) await GuardarSettingAsync(GastoWhatsAppService.KeyFijoApagado, f ? "1" : "0");
        await _db.SaveChangesAsync();
        return Ok();
    }

    // ---------- Lo que no se tomó como gasto ----------
    public record GrupoCharlaDto(int Id, string Texto, string Quien, DateTime Cuando);
    [HttpGet("grupo/no-tomados")]
    public async Task<IActionResult> GrupoNoTomados()
    {
        var redi = await GastosGrupoService.GruposRediAsync(_db);
        return Ok((await _db.GastosGrupoMensajes.AsNoTracking().Where(m => (m.Estado == "CHARLA" || m.Estado == "DESCARTADO") && !redi.Contains(m.Grupo))
                .OrderByDescending(m => m.Cuando).Take(60).ToListAsync())
            .Select(m => new GrupoCharlaDto(m.Id, m.Texto == "" ? "(foto)" : m.Texto, m.Mio ? "Esta línea" : m.Autor ?? "?", m.Cuando)).ToList());
    }

    [HttpPost("grupo/{id:int}/es-gasto")]
    public async Task<IActionResult> GrupoEsGasto(int id)
    {
        // Solo uno gana si lo tocan dos a la vez.
        if (await _db.GastosGrupoMensajes.Where(m => m.Id == id && (m.Estado == "CHARLA" || m.Estado == "DESCARTADO"))
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.Estado, "VOLCADO")) != 1) return BadRequest(new { message = "Ese mensaje ya está cargado" });
        var m = await _db.GastosGrupoMensajes.FirstAsync(x => x.Id == id);
        var g = new GastoWhatsApp
        {
            Numero = "", NombrePerfil = m.Mio ? "Esta línea" : m.Autor ?? "?", Texto = m.Texto == "" ? GastosGrupoService.TextoSoloFoto : m.Texto,
            Importe = GastoWhatsAppService.LeerImporte(m.Texto), Medio = GastoWhatsAppService.LeerMedio(m.Texto),
            Estado = "PENDIENTE", Origen = "GRUPO", CreatedAt = m.Cuando,
        };
        _db.GastosWhatsApp.Add(g);
        await GastosGrupoService.PegarFotosAsync(_db, g, GastosGrupoService.FotosDe(m).Take(1));
        await _db.SaveChangesAsync();
        await GastosGrupoService.PegarFotosAsync(_db, g, GastosGrupoService.FotosDe(m).Skip(1));
        m.GastoId = g.Id; m.Usuario = Quien();
        await _db.SaveChangesAsync();
        return Ok();
    }

    // ---------- Arreglar lo dudoso ----------
    /// <summary>"Sí, es": saca la duda y queda como uno más para aprobar.</summary>
    [HttpPost("{id:int}/confirmar")]
    public async Task<IActionResult> Confirmar(int id)
    {
        var g = await _db.GastosWhatsApp.FirstOrDefaultAsync(x => x.Id == id && x.Estado == "PENDIENTE");
        if (g is null) return BadRequest(new { message = "Ese gasto ya no está para aprobar" });
        g.Duda = null;
        await _db.SaveChangesAsync();
        return Ok();
    }

    public record UnirRequest(int A);
    /// <summary>"Es el comprobante de…": le pasa las fotos a otro gasto y este queda ignorado.</summary>
    [HttpPost("{id:int}/unir")]
    public async Task<IActionResult> Unir(int id, [FromBody] UnirRequest r)
    {
        var g = await _db.GastosWhatsApp.FirstOrDefaultAsync(x => x.Id == id && x.Estado == "PENDIENTE");
        var a = await _db.GastosWhatsApp.FirstOrDefaultAsync(x => x.Id == r.A && x.Id != id && x.Estado != "IGNORADO" && x.Estado != "RECHAZADO");
        if (g?.MediaUrl is null || a is null) return BadRequest(new { message = "Alguno de los dos ya no está" });
        var adj = await _db.GastosWhatsAppAdjuntos.Where(x => x.GastoId == id).Select(x => x.MediaUrl).ToListAsync();
        await GastosGrupoService.PegarFotosAsync(_db, a, adj.Prepend(g.MediaUrl));
        g.Estado = "IGNORADO"; g.Duda = null; g.MotivoRechazo = Recortar($"es el comprobante de \"{a.Texto}\"", 300);
        g.ResueltoPor = Quien(); g.ResueltoAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return Ok();
    }

    public record SoltarRequest(string Url);
    /// <summary>"Esta foto no es de este gasto": la saca y queda como un comprobante suelto para aprobar.</summary>
    [HttpPost("{id:int}/soltar-foto")]
    public async Task<IActionResult> SoltarFoto(int id, [FromBody] SoltarRequest r)
    {
        var g = await _db.GastosWhatsApp.FirstOrDefaultAsync(x => x.Id == id && x.Estado == "PENDIENTE");
        if (g is null) return BadRequest(new { message = "Ese gasto ya no está para aprobar" });
        var adj = await _db.GastosWhatsAppAdjuntos.Where(x => x.GastoId == id).OrderBy(x => x.Id).ToListAsync();
        string? nombre;
        if (g.MediaUrl == r.Url)
        {
            nombre = g.MediaFilename;
            var otro = adj.FirstOrDefault();
            g.MediaUrl = otro?.MediaUrl; g.MediaFilename = otro?.MediaFilename;
            if (otro is not null) _db.GastosWhatsAppAdjuntos.Remove(otro);
        }
        else if (adj.FirstOrDefault(x => x.MediaUrl == r.Url) is { } x) { nombre = x.MediaFilename; _db.GastosWhatsAppAdjuntos.Remove(x); }
        else return BadRequest(new { message = "Esa foto ya no está en este gasto" });
        _db.GastosWhatsApp.Add(new GastoWhatsApp
        {
            Numero = g.Numero, NombrePerfil = g.NombrePerfil, Texto = GastosGrupoService.TextoSoloFoto, MediaUrl = r.Url, MediaFilename = nombre,
            Estado = "PENDIENTE", Origen = "GRUPO", CreatedAt = g.CreatedAt,
        });
        await _db.SaveChangesAsync();
        return Ok();
    }

    /// <summary>Reacciones que fallaron: reintentar, o olvidarlas (el gasto ya está cargado).</summary>
    [HttpPost("grupo/reacciones")]
    public async Task<IActionResult> GrupoReacciones([FromQuery] bool olvidar = false)
    {
        await _db.GastosGrupoMensajes.Where(m => m.Reaccion == "FALLO")
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.Reaccion, olvidar ? "NO" : "PENDIENTE"));
        if (!olvidar) Grupo.MandarReacciones();
        return Ok();
    }

    // ---------- 21/12/2026: celu aparte que lee los grupos (ver src/Playwright/index.js, "CELU APARTE PARA LOS GRUPOS") ----------
    // Vinculado = los grupos se leen y reciben la 💰 desde ese celu; el teléfono de la empresa sigue con todo lo demás.
    public record CeluGruposDto(bool Activo, DateTime? VinculadoAt, bool Vinculando, string? Info, bool? Conectado);

    private HttpClient RobotCelu()
    {
        var c = HttpContext.RequestServices.GetRequiredService<IHttpClientFactory>().CreateClient();
        c.BaseAddress = new Uri(Environment.GetEnvironmentVariable("PLAYWRIGHT_URL") ?? "http://playwright:3001");
        c.Timeout = TimeSpan.FromSeconds(90);
        return c;
    }

    [HttpGet("grupo/celu")]
    public async Task<IActionResult> CeluVer()
    {
        try { return Ok(await RobotCelu().GetFromJsonAsync<CeluGruposDto>("/whatsapp-grupos/status")); }
        catch { return StatusCode(503, new { message = "El robot de WhatsApp no responde" }); }
    }

    [HttpPost("grupo/celu/vincular")]
    public async Task<IActionResult> CeluVincular()
    {
        try
        {
            var r = await RobotCelu().PostAsync("/whatsapp-grupos/link", null);
            if (r.IsSuccessStatusCode) return Ok();
            var j = await r.Content.ReadFromJsonAsync<JsonElement>();
            return BadRequest(new { message = j.TryGetProperty("error", out var e) ? e.GetString() : "No se pudo empezar" });
        }
        catch { return StatusCode(503, new { message = "El robot de WhatsApp no responde" }); }
    }

    [HttpGet("grupo/celu/qr")]
    public async Task<IActionResult> CeluQr()
    {
        try
        {
            var r = await RobotCelu().GetAsync("/whatsapp-grupos/qr");
            if (!r.IsSuccessStatusCode) return NotFound();
            Response.Headers["Cache-Control"] = "no-cache, no-store, must-revalidate";
            return File(await r.Content.ReadAsByteArrayAsync(), "image/png");
        }
        catch { return NotFound(); }
    }

    [HttpPost("grupo/celu/cancelar")]
    public async Task<IActionResult> CeluCancelar()
    {
        try { await RobotCelu().PostAsync("/whatsapp-grupos/cancel-link", null); return Ok(); }
        catch { return StatusCode(503, new { message = "El robot de WhatsApp no responde" }); }
    }

    [HttpPost("grupo/celu/desvincular")]
    public async Task<IActionResult> CeluDesvincular()
    {
        try { var r = await RobotCelu().PostAsync("/whatsapp-grupos/unlink", null); return r.IsSuccessStatusCode ? Ok() : StatusCode(502, new { message = "No se pudo desvincular" }); }
        catch { return StatusCode(503, new { message = "El robot de WhatsApp no responde" }); }
    }
}
