using System.Text.Json;
using System.Text.RegularExpressions;
using Api.Models;
using Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Api.Controllers;

/// <summary>
/// 01/12/2026 — pedido del dueño ("poder configurar más palabras y autorizar más teléfonos desde ahí, y revisar
/// el chat y que marque lo ya cargado para tener mejor control"). Maqueta aprobada:
/// scratchpad/Gastos_palabras_telefonos_chat_PROPUESTA.png
///   · ⚙ Palabras y teléfonos: palabras de gasto / redirigida, teléfonos con nombre, reacciones 👀/✅ prendidas
///     o apagadas, y lo que Meta contó y cobró en el mes (para decidir si las reacciones siguen).
///   · Marcas del chat: a qué gasto/redirigida fue cada mensaje y cuáles quedaron sin cargar.
///   · Cargar como gasto / redirigida desde un mensaje suelto, o "No es nada".
/// </summary>
public partial class GastosWhatsAppController
{
    private Task ReaccionarAsync(GastoWhatsApp g, string emoji)
        => GastoWhatsAppService.ReaccionarAsync(_db, HttpContext.RequestServices.GetService<MetaWhatsAppService>(),
            HttpContext.RequestServices.GetRequiredService<ILogger<GastosWhatsAppController>>(), g.MensajeId, emoji);

    private static string Recortar(string s, int max) => s.Length > max ? s[..max] : s;

    // ---------- Configuración ----------
    public record ConfigDto(List<string> PalabrasGasto, List<string> PalabrasRedi, List<GastoWhatsAppService.Telefono> Telefonos,
        bool UsaAlertas, List<PersonaNumeroDto> DeAlertas, bool Reacciones);

    [HttpGet("config")]
    public async Task<IActionResult> Config()
    {
        var (g, r) = await GastoWhatsAppService.PalabrasAsync(_db);
        var tels = await GastoWhatsAppService.TelefonosAsync(_db);
        var ps = await _db.AutoPersonas.AsNoTracking()
            .Where(p => p.Activo && p.WhatsAppNumero != null && p.WhatsAppNumero != "")
            .OrderBy(p => p.Nombre).Select(p => new PersonaNumeroDto(p.Nombre, p.WhatsAppNumero!)).ToListAsync();
        var reac = (await _db.AppSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == GastoWhatsAppService.KeyReacciones))?.Value != "0";
        return Ok(new ConfigDto(g, r, tels, tels.Count == 0, ps, reac));
    }

    private async Task GuardarSettingAsync(string key, string value)
    {
        var s = await _db.AppSettings.FirstOrDefaultAsync(x => x.Key == key);
        if (s is null) _db.AppSettings.Add(s = new AppSetting { Key = key });
        s.Value = value;
        s.UpdatedAt = DateTime.UtcNow;
    }

    public record PalabrasRequest(List<string> Gasto, List<string> Redi);
    [HttpPut("config/palabras")]
    public async Task<IActionResult> GuardarPalabras([FromBody] PalabrasRequest r)
    {
        static List<string> Limpiar(List<string>? l) => (l ?? new()).Select(x => (x ?? "").Trim().TrimStart('#').Trim().ToLowerInvariant())
            .Where(x => x.Length > 0).Distinct().ToList();
        var g = Limpiar(r.Gasto);
        var re = Limpiar(r.Redi);
        if (g.Count == 0) return BadRequest(new { message = "Tiene que quedar al menos una palabra para gasto" });
        if (re.Count == 0) return BadRequest(new { message = "Tiene que quedar al menos una palabra para redirigida" });
        foreach (var p in g.Concat(re))
            if (GastoWhatsAppService.ValidarPalabra(p) is string err) return BadRequest(new { message = err });
        var repetida = g.Intersect(re).FirstOrDefault();
        if (repetida is not null) return BadRequest(new { message = $"\"{repetida}\" está en las dos listas: dejala en una sola" });
        await GuardarSettingAsync(GastoWhatsAppService.KeyPalabrasGasto, string.Join(",", g));
        await GuardarSettingAsync(GastoWhatsAppService.KeyPalabrasRedi, string.Join(",", re));
        await _db.SaveChangesAsync();
        await GastoWhatsAppService.RefrescarPalabrasAsync(_db, forzar: true);
        return Ok();
    }

    public record TelefonosRequest(List<GastoWhatsAppService.Telefono> Telefonos);
    [HttpPut("config/telefonos")]
    public async Task<IActionResult> GuardarTelefonos([FromBody] TelefonosRequest r)
    {
        var lista = new List<GastoWhatsAppService.Telefono>();
        foreach (var t in r.Telefonos ?? new())
        {
            var num = (t.Numero ?? "").Trim();
            if (GastoWhatsAppService.Clave(num).Length < 8) return BadRequest(new { message = $"El teléfono \"{num}\" está incompleto" });
            if (lista.Any(x => GastoWhatsAppService.Clave(x.Numero) == GastoWhatsAppService.Clave(num))) continue;
            var nom = (t.Nombre ?? "").Trim();
            lista.Add(new(nom.Length > 60 ? nom[..60] : nom, num));
        }
        await GuardarSettingAsync(GastoWhatsAppService.KeyTelefonos, JsonSerializer.Serialize(lista));
        // La lista vieja también, por si algo la sigue leyendo.
        await GuardarSettingAsync(GastoWhatsAppService.KeyNumeros, string.Join(",", lista.Select(x => x.Numero)));
        await _db.SaveChangesAsync();
        return Ok();
    }

    public record ReaccionesRequest(bool Prendidas);
    [HttpPut("config/reacciones")]
    public async Task<IActionResult> GuardarReacciones([FromBody] ReaccionesRequest r)
    {
        await GuardarSettingAsync(GastoWhatsAppService.KeyReacciones, r.Prendidas ? "1" : "0");
        await _db.SaveChangesAsync();
        return Ok();
    }

    // ---------- Lo que cobra Meta ----------
    public record ConsumoMesDto(int Anio, int Mes, long Mensajes, long Cobrados, decimal Costo);
    /// <summary>Últimos meses según Meta (todas las líneas de la cuenta). "Cobrados" = los que no son gratis.</summary>
    [HttpGet("consumo-meta")]
    public async Task<IActionResult> ConsumoMeta([FromServices] MetaWhatsAppService meta, [FromQuery] int meses = 3)
    {
        var hoyAr = DateTime.UtcNow.AddHours(-3);
        var desde = new DateTime(hoyAr.Year, hoyAr.Month, 1).AddMonths(-Math.Clamp(meses, 1, 12) + 1).AddHours(3);
        var datos = await meta.GetConsumoAsync(desde, DateTime.UtcNow.AddDays(1));
        if (datos is null) return Ok(new { ok = false, meses = new List<ConsumoMesDto>() });
        var lista = datos.GroupBy(d => (d.Anio, d.Mes)).OrderByDescending(x => x.Key)
            .Select(x => new ConsumoMesDto(x.Key.Anio, x.Key.Mes, x.Sum(d => d.Mensajes),
                x.Where(d => !d.Tipo.StartsWith("FREE", StringComparison.OrdinalIgnoreCase)).Sum(d => d.Mensajes), x.Sum(d => d.Costo)))
            .ToList();
        // El mes actual aunque todavía no haya nada.
        if (!lista.Any(x => x.Anio == hoyAr.Year && x.Mes == hoyAr.Month)) lista.Insert(0, new(hoyAr.Year, hoyAr.Month, 0, 0, 0));
        return Ok(new { ok = true, meses = lista });
    }

    // ---------- Marcas del chat y "sin cargar" ----------
    public record MarcaDto(int MensajeId, string Tipo, int? RefId, string Leyenda, bool Palabra);
    public record SueltoDto(int MensajeId, string Numero, string? Quien, string? Cuerpo, string? MediaUrl, string? MediaFilename, DateTime CreatedAt);
    public record MarcasChatDto(List<MarcaDto> Marcas, List<int> SinCargar);

    private const int DiasSinCargar = 15;
    private static readonly Regex HayImporte = new(@"\d{1,3}(?:\.\d{3})+|\d{4,}|\d+\s*(?:mil|k|lucas?)\b", RegexOptions.IgnoreCase);

    /// <summary>A qué gasto/redirigida fue cada mensaje (de la tabla nueva y de lo que se cargó antes de que existiera).</summary>
    private async Task<Dictionary<int, MarcaDto>> MarcasAsync(List<int> ids)
    {
        var res = new Dictionary<int, MarcaDto>();
        if (ids.Count == 0) return res;
        var cargados = await _db.WhatsAppMensajesCargados.AsNoTracking().Where(c => ids.Contains(c.MensajeId)).ToListAsync();
        var gastosPorMsg = await _db.GastosWhatsApp.AsNoTracking().Where(g => g.MensajeId != null && ids.Contains(g.MensajeId.Value))
            .Select(g => new { g.Id, MensajeId = g.MensajeId!.Value }).ToListAsync();
        var adjPorMsg = await _db.GastosWhatsAppAdjuntos.AsNoTracking().Where(a => a.MensajeId != null && ids.Contains(a.MensajeId.Value))
            .Select(a => new { a.GastoId, MensajeId = a.MensajeId!.Value }).ToListAsync();
        var rediPorMsg = await _db.CafeRedirigidasPendientes.AsNoTracking().Where(r => r.MensajeWaId != null && ids.Contains(r.MensajeWaId.Value))
            .Select(r => new { r.Id, MensajeId = r.MensajeWaId!.Value }).ToListAsync();

        var refs = new List<(int Msg, string Tipo, int? Ref, bool Palabra)>();
        refs.AddRange(gastosPorMsg.Select(x => (x.MensajeId, "GASTO", (int?)x.Id, true)));
        refs.AddRange(rediPorMsg.Select(x => (x.MensajeId, "REDI", (int?)x.Id, true)));
        refs.AddRange(adjPorMsg.Select(x => (x.MensajeId, "GASTO", (int?)x.GastoId, false)));
        refs.AddRange(cargados.Select(c => (c.MensajeId, c.Tipo, c.RefId, false)));

        var gIds = refs.Where(x => x.Tipo == "GASTO" && x.Ref != null).Select(x => x.Ref!.Value).Distinct().ToList();
        var rIds = refs.Where(x => x.Tipo == "REDI" && x.Ref != null).Select(x => x.Ref!.Value).Distinct().ToList();
        var gastos = await _db.GastosWhatsApp.AsNoTracking().Where(g => gIds.Contains(g.Id))
            .ToDictionaryAsync(g => g.Id, g => new { g.Estado, g.Concepto, g.PagoNumero, g.MensajeId });
        var redis = await _db.CafeRedirigidasPendientes.AsNoTracking().Where(r => rIds.Contains(r.Id))
            .ToDictionaryAsync(r => r.Id, r => new { r.Estado, r.CobranzaCreadaId, r.MensajeWaId });
        var cobIds = redis.Values.Where(r => r.CobranzaCreadaId != null).Select(r => r.CobranzaCreadaId!.Value).ToList();
        var cobNums = await _db.CafeCobranzas.AsNoTracking().Where(c => cobIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Numero);

        foreach (var (msg, tipo, rf, _) in refs)
        {
            if (res.ContainsKey(msg)) continue;
            string leyenda;
            var esPalabra = false;
            if (tipo == "GASTO" && rf is int gid && gastos.TryGetValue(gid, out var g))
            {
                esPalabra = g.MensajeId == msg;
                var est = g.Estado switch
                {
                    "PENDIENTE" => "para aprobar",
                    "APROBADO" => "aprobado" + (string.IsNullOrEmpty(g.Concepto) ? "" : " · " + g.Concepto),
                    "APLICADO" => "pago " + g.PagoNumero,
                    "ASOCIADO" => "ya estaba cargado",
                    _ => "ignorado",
                };
                leyenda = esPalabra ? $"Gasto N°{gid} · {est}" : $"pegado al gasto N°{gid} · {est}";
            }
            else if (tipo == "REDI" && rf is int rid && redis.TryGetValue(rid, out var r))
            {
                esPalabra = r.MensajeWaId == msg;
                var est = r.Estado switch
                {
                    "PENDIENTE" => "para cargar",
                    "APROBADA" => r.CobranzaCreadaId is int cid && cobNums.TryGetValue(cid, out var n) ? $"cobranza {n}" : "cargada",
                    _ => "rechazada",
                };
                leyenda = esPalabra ? $"Redirigida {rid} · {est}" : $"pegado a la redirigida {rid} · {est}";
            }
            else if (tipo == "NADA") leyenda = "marcado como que no es nada";
            else continue;
            res[msg] = new MarcaDto(msg, tipo, rf, leyenda, esPalabra);
        }
        return res;
    }

    /// <summary>Mensajes de los teléfonos habilitados al fijo, de los últimos días, que parecen un comprobante
    /// (foto/PDF, o un texto con un importe) y no fueron a ningún gasto ni redirigida.</summary>
    private async Task<List<WhatsAppTwilioMensaje>> SueltosAsync(string? numero)
    {
        await GastoWhatsAppService.RefrescarPalabrasAsync(_db);
        var (hab, _) = await GastoWhatsAppService.HabilitadosAsync(_db);
        var desde = DateTime.UtcNow.AddDays(-DiasSinCargar);
        var fijoApagado = await GastoWhatsAppService.FijoApagadoAsync(_db);   // 17/12/2026: los "gas" y "red" que no entraron solos se ven acá
        var q = _db.WhatsAppTwilioMensajes.AsNoTracking().Where(m => m.Direccion == "INCOMING" && m.LineaPhoneId == GastoWhatsAppService.LineaFijo
            && m.CreatedAt >= desde && m.AnuladoAt == null);
        if (numero is not null) q = q.Where(m => m.Numero == numero);
        var msgs = (await q.OrderByDescending(m => m.Id).Take(2000).ToListAsync())
            .Where(m => hab.Contains(GastoWhatsAppService.Clave(m.Numero)))
            .Where(m => GastoWhatsAppService.Disparo(m.Cuerpo, m.LineaPhoneId) is null || fijoApagado)
            .Where(m => !string.IsNullOrEmpty(m.MediaUrl) || (!string.IsNullOrWhiteSpace(m.Cuerpo) && !m.Cuerpo!.StartsWith("[") && HayImporte.IsMatch(m.Cuerpo)))
            .ToList();
        if (msgs.Count == 0) return msgs;
        var marcas = await MarcasAsync(msgs.Select(m => m.Id).ToList());
        // Lo cargado antes del 01/12 sin anotar el mensaje: la misma foto ya está en un gasto o en una redirigida.
        var urls = msgs.Where(m => m.MediaUrl != null).Select(m => m.MediaUrl!).ToList();
        var usadas = (await _db.GastosWhatsApp.AsNoTracking().Where(g => g.MediaUrl != null && urls.Contains(g.MediaUrl)).Select(g => g.MediaUrl!).ToListAsync())
            .Concat(await _db.GastosWhatsAppAdjuntos.AsNoTracking().Where(a => urls.Contains(a.MediaUrl)).Select(a => a.MediaUrl).ToListAsync())
            .ToHashSet();
        var archivos = urls.Select(u => Path.GetFileName(u.Split('?')[0])).ToList();
        var archivosRedi = (await _db.CafeRedirigidasPendientesAdjuntos.AsNoTracking().Where(a => archivos.Contains(a.StoredFilename))
            .Select(a => a.StoredFilename).ToListAsync()).ToHashSet();
        return msgs.Where(m => !marcas.ContainsKey(m.Id)
            && !(m.MediaUrl != null && (usadas.Contains(m.MediaUrl) || archivosRedi.Contains(Path.GetFileName(m.MediaUrl.Split('?')[0])))))
            .ToList();
    }

    /// <summary>Para el chat: marca de cada mensaje de esa charla + los que quedaron sin cargar.</summary>
    [HttpGet("marcas")]
    public async Task<IActionResult> Marcas([FromQuery] string numero, [FromQuery] int take = 300)
    {
        if (string.IsNullOrWhiteSpace(numero)) return Ok(new MarcasChatDto(new(), new()));
        var ids = await _db.WhatsAppTwilioMensajes.AsNoTracking().Where(m => m.Numero == numero)
            .OrderByDescending(m => m.Id).Take(Math.Clamp(take, 1, 2000)).Select(m => m.Id).ToListAsync();
        var marcas = await MarcasAsync(ids);
        var sueltos = await SueltosAsync(numero);
        return Ok(new MarcasChatDto(marcas.Values.ToList(), sueltos.Select(m => m.Id).ToList()));
    }

    /// <summary>Gastos.com → "Sin cargar": todo lo suelto de los últimos días, lo más nuevo arriba.</summary>
    [HttpGet("sin-cargar")]
    public async Task<IActionResult> SinCargar()
    {
        var sueltos = await SueltosAsync(null);
        var nombres = await NombresAsync();
        var tels = await GastoWhatsAppService.TelefonosAsync(_db);
        string? QuienEs(string n)
        {
            var c = GastoWhatsAppService.Clave(n);
            var t = tels.FirstOrDefault(x => GastoWhatsAppService.Clave(x.Numero) == c && x.Nombre != "");
            return t?.Nombre ?? (nombres.TryGetValue(c, out var nom) ? nom : null);
        }
        return Ok(sueltos.Select(m => new SueltoDto(m.Id, m.Numero, QuienEs(m.Numero) ?? m.NombrePerfil, m.Cuerpo, m.MediaUrl, m.MediaFilename, m.CreatedAt)).ToList());
    }

    public record DesdeMensajeRequest(int MensajeId, string Tipo);
    /// <summary>"Cargar como gasto / redirigida" desde un mensaje suelto: queda igual que si hubieran escrito la
    /// palabra (gasto para aprobar en Gastos.com, o redirigida en la bolsita), con la foto y el texto.</summary>
    [HttpPost("desde-mensaje")]
    public async Task<IActionResult> DesdeMensaje([FromBody] DesdeMensajeRequest r)
    {
        var msg = await _db.WhatsAppTwilioMensajes.AsNoTracking().FirstOrDefaultAsync(m => m.Id == r.MensajeId);
        if (msg is null) return NotFound();
        if (await _db.WhatsAppMensajesCargados.AnyAsync(c => c.MensajeId == msg.Id && c.Tipo != "NADA")
            || await _db.GastosWhatsApp.AnyAsync(g => g.MensajeId == msg.Id)
            || await _db.CafeRedirigidasPendientes.AnyAsync(x => x.MensajeWaId == msg.Id))
            return BadRequest(new { message = "Ese mensaje ya está cargado" });
        // Si estaba como "no es nada", deja de estarlo.
        var nada = await _db.WhatsAppMensajesCargados.Where(c => c.MensajeId == msg.Id).ToListAsync();
        _db.WhatsAppMensajesCargados.RemoveRange(nada);
        await _db.SaveChangesAsync();

        var texto = (msg.Cuerpo ?? "").Trim();
        if (texto.StartsWith("[")) texto = "";
        if (texto.Length > 1000) texto = texto[..1000];
        var log = HttpContext.RequestServices.GetRequiredService<ILogger<GastosWhatsAppController>>();
        var meta = HttpContext.RequestServices.GetService<MetaWhatsAppService>();
        if (r.Tipo == "REDI")
        {
            var tels = await GastoWhatsAppService.TelefonosAsync(_db);
            var nombres = await NombresAsync();
            var clave = GastoWhatsAppService.Clave(msg.Numero);
            var quien = tels.FirstOrDefault(x => GastoWhatsAppService.Clave(x.Numero) == clave && x.Nombre != "")?.Nombre
                ?? (nombres.TryGetValue(clave, out var nn) ? nn : null) ?? msg.NombrePerfil ?? msg.Numero;
            var red = new CafeRedirigidaPendiente
            {
                Estado = "PENDIENTE", MensajeWaId = msg.Id,
                EnviadoPor = quien.Length > 80 ? quien[..80] : quien, EnviadoNumero = msg.Numero,
                Mensaje = texto.Length == 0 ? null : texto,
                Importe = GastoWhatsAppService.LeerImporte(texto) ?? 0m,
                CreatedAt = msg.CreatedAt, UpdatedAt = DateTime.UtcNow,
            };
            _db.CafeRedirigidasPendientes.Add(red);
            await _db.SaveChangesAsync();
            if (!string.IsNullOrEmpty(msg.MediaUrl))
            {
                var token = Path.GetFileNameWithoutExtension(msg.MediaUrl.Split('?')[0]);
                var up = await _db.WhatsAppTwilioUploads.AsNoTracking().FirstOrDefaultAsync(u => u.Token == token);
                if (up is not null)
                    _db.CafeRedirigidasPendientesAdjuntos.Add(new CafeRedirigidaPendienteAdjunto
                    {
                        PendienteId = red.Id, StoredFilename = up.StoredFilename,
                        NombreOriginal = Recortar(msg.MediaFilename ?? up.OriginalFilename, 260),
                        MimeType = up.ContentType, Tamano = up.SizeBytes,
                    });
            }
            GastoWhatsAppService.Marcar(_db, msg.Id, "REDI", red.Id, Quien());
            await _db.SaveChangesAsync();
            await GastoWhatsAppService.ReaccionarAsync(_db, meta, log, msg.Id, GastoWhatsAppService.EmojiRecibido);
            return Ok(new { tipo = "REDI", id = red.Id });
        }

        texto = GastoWhatsAppService.SinPalabraDeGasto(texto);
        var gasto = new GastoWhatsApp
        {
            MensajeId = msg.Id, Numero = msg.Numero, NombrePerfil = msg.NombrePerfil,
            Texto = texto, MediaUrl = msg.MediaUrl, MediaFilename = msg.MediaFilename,
            Importe = GastoWhatsAppService.LeerImporte(texto), Medio = GastoWhatsAppService.LeerMedio(texto),
            Estado = "PENDIENTE", CreatedAt = msg.CreatedAt,
        };
        _db.GastosWhatsApp.Add(gasto);
        await _db.SaveChangesAsync();
        GastoWhatsAppService.Marcar(_db, msg.Id, "GASTO", gasto.Id, Quien());
        await _db.SaveChangesAsync();
        await GastoWhatsAppService.ReaccionarAsync(_db, meta, log, msg.Id, GastoWhatsAppService.EmojiRecibido);
        return Ok(new { tipo = "GASTO", id = gasto.Id });
    }

    /// <summary>"No es nada": sale de la lista de sin cargar. Con deshacer = true vuelve.</summary>
    [HttpPost("no-es-nada/{mensajeId:int}")]
    public async Task<IActionResult> NoEsNada(int mensajeId, [FromQuery] bool deshacer = false)
    {
        var existentes = await _db.WhatsAppMensajesCargados.Where(c => c.MensajeId == mensajeId).ToListAsync();
        if (deshacer)
        {
            _db.WhatsAppMensajesCargados.RemoveRange(existentes.Where(c => c.Tipo == "NADA"));
        }
        else
        {
            if (existentes.Count > 0) return BadRequest(new { message = "Ese mensaje ya está cargado" });
            GastoWhatsAppService.Marcar(_db, mensajeId, "NADA", null, Quien());
        }
        await _db.SaveChangesAsync();
        return Ok();
    }
}
