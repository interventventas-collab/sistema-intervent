using System.Text.Json;
using Api.Models;
using Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Api.Controllers;

/// <summary>16/12/2026 — Gastos.com → "Del grupo": lo leído del grupo de WhatsApp Web, para tildar y volcar a
/// "Para aprobar" con su comprobante (ver Services/GastosGrupoService.cs).</summary>
public partial class GastosWhatsAppController
{
    private GastosGrupoService Grupo => HttpContext.RequestServices.GetRequiredService<GastosGrupoService>();

    public record GrupoFotoDto(int MensajeId, string? Url, string? Documento, bool SinBajar, bool Propia);
    public record GrupoFilaDto(int Id, string Grupo, string Texto, string Quien, DateTime Cuando, decimal? Importe, bool Tildado,
        string? Aviso, List<GrupoFotoDto> Fotos, bool EsSoloFoto);
    public record GrupoDestinoDto(int Id, string Leyenda);
    public record GrupoCharlaDto(int Id, string Texto, string Quien, DateTime Cuando, bool Descartado);
    public record GrupoDto(List<string> Grupos, bool Reaccionar, bool Leyendo, string? Aviso, bool AvisoEsError, DateTime? LeidoAt,
        List<GrupoFilaDto> Filas, List<GrupoDestinoDto> YaVolcados, List<GrupoCharlaDto> Otros, int ReaccionesPendientes, int ReaccionesFalladas, string? ReaccionError);

    private static string QuienGrupo(GastoGrupoMensaje m) => m.Mio ? "Esta línea" : string.IsNullOrWhiteSpace(m.Autor) ? "?" : m.Autor!;
    private static List<GrupoFotoDto> FotosDto(GastoGrupoMensaje m, bool propia)
    {
        var l = GastosGrupoService.FotosDe(m).Select(u => new GrupoFotoDto(m.Id, u, null, false, propia)).ToList();
        if (m.Documento is not null) l.Add(new(m.Id, null, m.Documento, true, propia));
        else if (m.SinFoto && l.Count == 0) l.Add(new(m.Id, null, null, true, propia));
        return l;
    }

    [HttpGet("grupo")]
    public async Task<IActionResult> GrupoVer()
    {
        await GastoWhatsAppService.RefrescarPalabrasAsync(_db);
        var grupos = await GastosGrupoService.GruposAsync(_db);
        var reac = (await _db.AppSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == GastosGrupoService.KeyReaccionar))?.Value != "0";
        var nuevos = await _db.GastosGrupoMensajes.AsNoTracking().Where(m => m.Estado == "NUEVO").ToListAsync();
        var (filas, charla) = GastosGrupoService.Armar(nuevos);

        // ¿Ya está cargado? Mismo importe, 3 días para cada lado (por la línea fija, a mano o por el grupo).
        var imps = filas.Where(f => f.Importe != null).Select(f => f.Importe!.Value).Distinct().ToList();
        var cargados = new List<(int Id, decimal Importe, string Texto, DateTime Cuando, string? Origen)>();
        if (imps.Count > 0)
        {
            var d1 = filas.Min(f => f.Principal.Cuando).AddDays(-3); var d2 = filas.Max(f => f.Principal.Cuando).AddDays(3);
            cargados = (await _db.GastosWhatsApp.AsNoTracking()
                .Where(g => g.Importe != null && imps.Contains(g.Importe.Value) && g.CreatedAt >= d1 && g.CreatedAt <= d2)
                .Select(g => new { g.Id, g.Importe, g.Texto, g.CreatedAt, g.Origen }).ToListAsync())
                .Select(g => (g.Id, g.Importe!.Value, g.Texto, g.CreatedAt, g.Origen)).ToList();
        }

        var res = new List<GrupoFilaDto>();
        foreach (var f in filas)
        {
            var m = f.Principal; string? aviso = null; var tildado = f.Tipo == "GASTO" && f.Importe is not null;
            var iguales = cargados.Where(c => c.Importe == f.Importe && Math.Abs((c.Cuando - m.Cuando).TotalDays) <= 3)
                .OrderByDescending(c => GastosGrupoService.MismoDetalle(c.Texto, m.Texto)).ToList();
            var gemelo = f.Importe is null ? null : filas.FirstOrDefault(o => o != f && o.Importe == f.Importe
                && (o.Principal.Cuando, o.Principal.Id).CompareTo((m.Cuando, m.Id)) < 0
                && (m.Cuando - o.Principal.Cuando).TotalDays <= 3 && GastosGrupoService.MismoDetalle(o.Principal.Texto, m.Texto));
            if (iguales.Count > 0)
            {
                var c = iguales[0]; tildado = false;
                var por = c.Origen switch { "MANUAL" => "lo cargaron a mano", "GRUPO" => "ya vino del grupo", _ => "llegó por la línea fija" };
                aviso = GastosGrupoService.MismoDetalle(c.Texto, m.Texto) ? $"Ya está cargado: {por}" : $"Hay otro gasto por el mismo importe: {Recortar(c.Texto, 40)}";
            }
            else if (gemelo is not null) { tildado = false; aviso = "Está dos veces en el grupo"; }
            else if (f.Tipo == "REDI") aviso = "Dice \"red\": parece una redirigida, no un gasto";
            else if (f.Importe is null) aviso = GastoVacio(m) ? "Comprobante sin texto: poné el importe" : "No tiene importe: ponelo vos";
            else if (f.Tipo is null) aviso = "No dice \"gas\": tildalo si es un gasto";
            else if (f.VariosNumeros) aviso = "Hay más de un número: revisá el importe";
            res.Add(new(m.Id, m.Grupo, m.Texto, QuienGrupo(m), m.Cuando, f.Importe, tildado, aviso,
                FotosDto(m, true).Concat(f.Pegadas.SelectMany(p => FotosDto(p, false))).ToList(), GastoVacio(m)));
        }

        var hace3 = DateTime.UtcNow.AddDays(-3);
        var ya = await _db.GastosGrupoMensajes.AsNoTracking().Where(m => m.Estado == "VOLCADO" && m.GastoId != null && m.Texto != "" && m.Cuando >= hace3)
            .OrderByDescending(m => m.Cuando).Take(30).ToListAsync();
        var desc = await _db.GastosGrupoMensajes.AsNoTracking().Where(m => m.Estado == "DESCARTADO").OrderByDescending(m => m.Cuando).Take(50).ToListAsync();
        var otros = charla.OrderByDescending(m => m.Cuando).Take(50).Select(m => new GrupoCharlaDto(m.Id, m.Texto, QuienGrupo(m), m.Cuando, false))
            .Concat(desc.Select(m => new GrupoCharlaDto(m.Id, m.Texto == "" ? "(foto)" : m.Texto, QuienGrupo(m), m.Cuando, true))).ToList();
        var fallo = await _db.GastosGrupoMensajes.AsNoTracking().Where(m => m.Reaccion == "FALLO").OrderByDescending(m => m.Id).Select(m => m.ReaccionDetalle).ToListAsync();
        var s = Grupo;
        return Ok(new GrupoDto(grupos, reac, s.Leyendo, s.Aviso, s.AvisoEsError,
            s.LeidoAt ?? await _db.GastosGrupoMensajes.MaxAsync(m => (DateTime?)m.CreatedAt), res,
            ya.Select(m => new GrupoDestinoDto(m.Id, Recortar(m.Texto, 50))).ToList(), otros,
            await _db.GastosGrupoMensajes.CountAsync(m => m.Reaccion == "PENDIENTE"), fallo.Count, fallo.FirstOrDefault()));
    }

    private static bool GastoVacio(GastoGrupoMensaje m) => string.IsNullOrWhiteSpace(m.Texto);

    [HttpGet("grupo/estado")]
    public IActionResult GrupoEstado() => Ok(new { leyendo = Grupo.Leyendo });

    [HttpPost("grupo/traer")]
    public IActionResult GrupoTraer() { Grupo.Traer(); return Ok(); }   // si ya estaba leyendo, la pantalla espera a esa

    public record GrupoConfigRequest(List<string>? Grupos, bool? Reaccionar);
    [HttpPut("grupo/config")]
    public async Task<IActionResult> GrupoConfig([FromBody] GrupoConfigRequest r)
    {
        if (r.Grupos is not null)
            await GuardarSettingAsync(GastosGrupoService.KeyGrupos, JsonSerializer.Serialize(
                r.Grupos.Select(g => (g ?? "").Trim()).Where(g => g.Length is > 0 and <= 120).Distinct().ToList()));
        if (r.Reaccionar is bool b) await GuardarSettingAsync(GastosGrupoService.KeyReaccionar, b ? "1" : "0");
        await _db.SaveChangesAsync();
        return Ok();
    }

    public record GrupoVolcarItem(int Id, decimal Importe);
    public record GrupoVolcarRequest(List<GrupoVolcarItem> Items, bool Reaccionar);

    /// <summary>Crea los gastos en "Para aprobar" con sus comprobantes. Todo o nada.</summary>
    [HttpPost("grupo/volcar")]
    public async Task<IActionResult> GrupoVolcar([FromBody] GrupoVolcarRequest r)
    {
        var items = (r.Items ?? new()).GroupBy(i => i.Id).ToDictionary(g => g.Key, g => g.First().Importe);
        if (items.Count == 0) return BadRequest(new { message = "Tildá al menos un gasto" });
        if (items.Values.Any(v => v <= 0)) return BadRequest(new { message = "Hay un gasto tildado sin importe" });
        await GastoWhatsAppService.RefrescarPalabrasAsync(_db);
        string? error = null;
        var quien = Quien();
        await _db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            error = null; _db.ChangeTracker.Clear();
            await using var tx = await _db.Database.BeginTransactionAsync();
            var nuevos = await _db.GastosGrupoMensajes.Where(m => m.Estado == "NUEVO").ToListAsync();
            var filas = GastosGrupoService.Armar(nuevos).Filas.Where(f => items.ContainsKey(f.Principal.Id)).ToList();
            if (filas.Count != items.Count) { error = "Alguno ya lo volcó otra persona. Actualicé la lista: revisala"; return; }
            foreach (var f in filas)
            {
                // El candado contra el doble volcado (dos personas o doble click): solo gana uno.
                var ids = f.Pegadas.Select(p => p.Id).Append(f.Principal.Id).ToList();
                if (await _db.GastosGrupoMensajes.Where(m => ids.Contains(m.Id) && m.Estado == "NUEVO")
                        .ExecuteUpdateAsync(s => s.SetProperty(m => m.Estado, "VOLCADO")) != ids.Count)
                { error = "Alguno ya lo volcó otra persona. Actualicé la lista: revisala"; return; }
                var m0 = f.Principal;
                var texto = GastoWhatsAppService.SinPalabraDeGasto(m0.Texto);
                var fotos = f.Pegadas.Prepend(m0).SelectMany(GastosGrupoService.FotosDe).ToList();
                var g = new GastoWhatsApp
                {
                    Numero = "", NombrePerfil = QuienGrupo(m0), Texto = texto.Length == 0 ? "Comprobante del grupo" : texto,
                    Importe = items[m0.Id], Medio = GastoWhatsAppService.LeerMedio(m0.Texto), Estado = "PENDIENTE", Origen = "GRUPO",
                    MediaUrl = fotos.FirstOrDefault(), MediaFilename = fotos.Count == 0 ? null : "comprobante" + Path.GetExtension(fotos[0]),
                    CreatedAt = m0.Cuando,
                };
                _db.GastosWhatsApp.Add(g);
                await _db.SaveChangesAsync();
                AgregarAdjuntos(g.Id, fotos.Skip(1));
                foreach (var m in f.Pegadas.Append(m0)) { m.Estado = "VOLCADO"; m.GastoId = g.Id; m.Usuario = quien; }
                if (r.Reaccionar) m0.Reaccion = "PENDIENTE";
            }
            await _db.SaveChangesAsync();
            await tx.CommitAsync();
        });
        if (error is not null) return Conflict(new { message = error });
        if (r.Reaccionar) Grupo.MandarReacciones();
        return Ok();
    }

    private void AgregarAdjuntos(int gastoId, IEnumerable<string> urls)
    {
        foreach (var u in urls)
            _db.GastosWhatsAppAdjuntos.Add(new GastoWhatsAppAdjunto { GastoId = gastoId, MediaUrl = u, MediaFilename = "comprobante" + Path.GetExtension(u) });
    }

    public record GrupoUnirRequest(int A);
    /// <summary>Mover una foto: A = 0 la deja suelta; si no, la pega a ese mensaje (aunque ya esté volcado).</summary>
    [HttpPost("grupo/{id:int}/unir")]
    public async Task<IActionResult> GrupoUnir(int id, [FromBody] GrupoUnirRequest r)
    {
        var m = await _db.GastosGrupoMensajes.FirstOrDefaultAsync(x => x.Id == id && x.Estado == "NUEVO" && x.Texto == "");
        if (m is null) return BadRequest(new { message = "Esa foto ya no está para mover" });
        m.UnidoA = r.A;
        if (r.A > 0)
        {
            var a = await _db.GastosGrupoMensajes.AsNoTracking().FirstOrDefaultAsync(x => x.Id == r.A && x.Grupo == m.Grupo && x.Estado != "DESCARTADO");
            if (a is null || a.Id == m.Id) return BadRequest(new { message = "No encontré ese gasto" });
            if (a is { Estado: "VOLCADO", GastoId: int gid })
            {
                var g = await _db.GastosWhatsApp.FirstOrDefaultAsync(x => x.Id == gid);
                if (g is null) return BadRequest(new { message = "Ese gasto ya no existe" });
                var fotos = GastosGrupoService.FotosDe(m);
                if (fotos.Count == 0) return BadRequest(new { message = "Esa foto todavía no se pudo bajar" });
                if (g.MediaUrl is null) { g.MediaUrl = fotos[0]; g.MediaFilename = "comprobante" + Path.GetExtension(fotos[0]); fotos.RemoveAt(0); }
                AgregarAdjuntos(gid, fotos);
                m.Estado = "VOLCADO"; m.GastoId = gid; m.Usuario = Quien();
            }
        }
        await _db.SaveChangesAsync();
        return Ok();
    }

    /// <summary>"No es nada": sale de la lista con sus fotos. deshacer=true lo vuelve a poner.</summary>
    [HttpPost("grupo/{id:int}/descartar")]
    public async Task<IActionResult> GrupoDescartar(int id, [FromQuery] bool deshacer = false)
    {
        var m = await _db.GastosGrupoMensajes.FirstOrDefaultAsync(x => x.Id == id);
        if (m is null || m.Estado != (deshacer ? "DESCARTADO" : "NUEVO")) return BadRequest(new { message = "Ya no está en la lista" });
        var todos = new List<GastoGrupoMensaje> { m };
        if (!deshacer)
        {
            var nuevos = await _db.GastosGrupoMensajes.Where(x => x.Estado == "NUEVO").ToListAsync();
            todos.AddRange(GastosGrupoService.Armar(nuevos).Filas.FirstOrDefault(f => f.Principal.Id == id)?.Pegadas ?? new());
        }
        foreach (var x in todos) { x.Estado = deshacer ? "NUEVO" : "DESCARTADO"; x.Usuario = Quien(); }
        await _db.SaveChangesAsync();
        return Ok();
    }

    /// <summary>Reacciones que fallaron: reintentar, o olvidarlas (el gasto ya está cargado).</summary>
    [HttpPost("grupo/reacciones")]
    public async Task<IActionResult> GrupoReacciones([FromQuery] bool olvidar = false)
    {
        await _db.GastosGrupoMensajes.Where(m => m.Reaccion == "FALLO")
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.Reaccion, olvidar ? null : "PENDIENTE"));
        if (!olvidar) Grupo.MandarReacciones();
        return Ok();
    }
}
