using System.Globalization;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Api.Data;
using Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Api.Services;

/// <summary>
/// 16/12/2026 — pedido del dueño: traer a Gastos.com lo que mandan al GRUPO de gastos, que está en la línea de
/// WhatsApp Web (la API de Meta no entra a grupos). Maqueta: scratchpad/Gastos_del_grupo_WhatsApp_PROPUESTA.png
///   · El robot (src/Playwright/grupo.js) lee y baja las fotos; acá se guardan los mensajes.
///   · 17/12/2026: lo leído entra DIRECTO a "Para aprobar" (EntrarAsync), sin la palabra "gas" y sin volcar a mano.
///     Cada 1 hora solo (GastosGrupoAutoService) o con "Traer ahora".
///     Maqueta: scratchpad/Gastos_una_sola_lista_PROPUESTA.png
///   · Una reacción 💰 por gasto recién cuando se APRUEBA (19/12/2026; antes, al entrar), de a una. NUNCA escribe mensajes en el grupo.
/// Corre de fondo (leer con fotos tarda) y de a una tarea: la pantalla de WhatsApp Web es una sola.
/// </summary>
public class GastosGrupoService
{
    public const string KeyGrupos = "gasto.grupos";
    /// <summary>18/12/2026: grupos cuyos mensajes son REDIRIGIDAS (ver RedirigidasGrupoService), no gastos.</summary>
    public const string KeyGruposRedi = "gasto.grupos_redi";
    public static readonly string[] GruposRediDefault = { "Voladoras varias a proveedores y varios" };
    /// <summary>19/12/2026: lo que pone el sistema en los grupos. Antes era ✅, que también lo pone la gente.</summary>
    public const string EmojiCargado = "💰";
    public const string KeyReaccionar = "gasto.grupo_reacciones";
    /// <summary>Lectura cada 1 hora: "1" / "0". Sin fila: prendida en producción, apagada en la versión de prueba
    /// (para que la de prueba no ande tocando el grupo de verdad).</summary>
    public const string KeyAuto = "gasto.grupo_auto";
    public const string KeyLeidoAt = "gasto.grupo_leido_at";
    public const string TextoSoloFoto = "Comprobante del grupo";
    public const string UploadsDir = "/data/whatsapp-uploads";
    public static readonly string[] GruposDefault = { "Gastos. Importe y M.Dpago" };

    private readonly IServiceScopeFactory _scopes;
    private readonly IHttpClientFactory _http;
    private readonly ILogger<GastosGrupoService> _log;
    private readonly SemaphoreSlim _turno = new(1, 1);
    private int _leyendo;

    public GastosGrupoService(IServiceScopeFactory scopes, IHttpClientFactory http, ILogger<GastosGrupoService> log)
    { _scopes = scopes; _http = http; _log = log; }

    public bool Leyendo => Volatile.Read(ref _leyendo) == 1;
    /// <summary>Cómo salió la última lectura (para mostrar en pantalla).</summary>
    public string? Aviso { get; private set; }
    public bool AvisoEsError { get; private set; }
    public DateTime? LeidoAt { get; private set; }
    /// <summary>La última lectura no se pudo hacer (distinto de "leyó pero puede faltar algo").</summary>
    public bool Fallo { get; private set; }
    public bool PuedeFaltar { get; private set; }

    public static async Task<List<string>> GruposAsync(AppDbContext db)
    {
        var v = (await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == KeyGrupos))?.Value;
        if (v is null) return GruposDefault.ToList();
        try { return JsonSerializer.Deserialize<List<string>>(v) ?? new(); } catch { return new(); }
    }

    public static async Task<List<string>> GruposRediAsync(AppDbContext db)
    {
        var v = (await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == KeyGruposRedi))?.Value;
        if (v is null) return GruposRediDefault.ToList();
        try { return JsonSerializer.Deserialize<List<string>>(v) ?? new(); } catch { return new(); }
    }

    /// <summary>Lee el texto de una foto con el lector del robot (corre en este servidor: el comprobante no sale de acá).
    /// null si no se pudo: la redirigida entra igual, sin importe.</summary>
    private async Task<string?> LeerFotoAsync(string url)
    {
        try
        {
            var path = Path.Combine(UploadsDir, Path.GetFileName(url));
            if (!File.Exists(path)) return null;
            using var robot = Robot();
            robot.Timeout = TimeSpan.FromSeconds(40);
            var r = await robot.PostAsJsonAsync("/ocr", new { base64 = Convert.ToBase64String(await File.ReadAllBytesAsync(path)) });
            return r.IsSuccessStatusCode ? (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("texto").GetString() : null;
        }
        catch (Exception ex) { _log.LogWarning(ex, "[redi grupo] leer foto"); return null; }
    }

    /// <summary>Arranca la lectura. false si ya había una en curso.</summary>
    public bool Traer()
    {
        if (Interlocked.CompareExchange(ref _leyendo, 1, 0) != 0) return false;
        Aviso = null; AvisoEsError = false; Fallo = false; PuedeFaltar = false;
        _ = Task.Run(async () =>
        {
            await _turno.WaitAsync();
            try { await LeerTodosAsync(); }
            catch (Exception ex) { _log.LogError(ex, "[gastos grupo] leer"); Aviso = "No se pudo leer el grupo. Probá de nuevo"; AvisoEsError = true; Fallo = true; }
            finally { _turno.Release(); Volatile.Write(ref _leyendo, 0); }
        });
        return true;
    }

    private HttpClient Robot()
    {
        var c = _http.CreateClient();
        c.BaseAddress = new Uri(Environment.GetEnvironmentVariable("PLAYWRIGHT_URL") ?? "http://playwright:3001");
        c.Timeout = TimeSpan.FromMinutes(12);
        return c;
    }

    private record RFoto(string Mime, string Base64);
    private record RMensaje(string Id, string? Texto, string? Autor, bool Mio, DateTime Cuando, string? Documento, bool EsVideo, bool SinFoto, List<RFoto>? Fotos);
    private record RLectura(bool Completo, List<RMensaje> Mensajes);
    private record RReaccion(string Id, bool Ok, string? Detalle);
    private record RReacciones(List<RReaccion> Resultados);

    private static async Task<string> ErrorDeAsync(HttpResponseMessage r)
    {
        try { var j = await r.Content.ReadFromJsonAsync<JsonElement>(); if (j.TryGetProperty("error", out var e)) return e.GetString() ?? "Error"; } catch { }
        return "WhatsApp Web no respondió (" + (int)r.StatusCode + ")";
    }

    private async Task LeerTodosAsync()
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var deRedi = await GruposRediAsync(db);
        var grupos = (await GruposAsync(db)).Concat(deRedi).Distinct().ToList();
        if (grupos.Count == 0) { Aviso = "Agregá el nombre del grupo"; AvisoEsError = true; return; }
        var partes = new List<string>(); var error = false; var nuevos = 0;
        foreach (var g in grupos)
        {
            try { var (n, ojo) = await LeerGrupoAsync(db, g); nuevos += n; if (ojo is not null) { partes.Add(ojo); PuedeFaltar = true; } }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "[gastos grupo] {Grupo}", g);
                partes.Add(ex is InvalidOperationException ? ex.Message : $"No se pudo leer \"{g}\": WhatsApp Web no respondió");
                error = true;
                db.ChangeTracker.Clear();
            }
        }
        // Lo que se haya podido leer entra igual, aunque un grupo haya fallado.
        var e = await EntrarAsync(db, deRedi);
        var redis = await RedirigidasGrupoService.EntrarAsync(db, deRedi, LeerFotoAsync);
        if (!error)
        {
            LeidoAt = DateTime.UtcNow;
            var s = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == KeyLeidoAt);
            if (s is null) db.AppSettings.Add(s = new AppSetting { Key = KeyLeidoAt });
            s.Value = LeidoAt.Value.ToString("o"); s.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }
        if (e.Entraron > 0) partes.Insert(0, e.Entraron == 1 ? "Entró 1 gasto" : $"Entraron {e.Entraron} gastos");
        if (redis > 0) partes.Insert(0, redis == 1 ? "Entró 1 redirigida" : $"Entraron {redis} redirigidas");
        if (e.Entraron == 0 && redis == 0 && !error) partes.Insert(0, "No hay nada nuevo");
        if (e.Juntados > 0) partes.Add(e.Juntados == 1 ? "1 ya había llegado por la línea fija" : $"{e.Juntados} ya habían llegado por la línea fija");
        if (e.Esperan > 0) partes.Add("hay una foto recién mandada sin texto: entra en la próxima lectura");
        Aviso = string.Join(" · ", partes);
        Fallo = error;
        AvisoEsError = error || PuedeFaltar;
        MandarReacciones();
    }

    private async Task<(int Nuevos, string? Ojo)> LeerGrupoAsync(AppDbContext db, string grupo)
    {
        var ahora = DateTime.UtcNow;
        // La primera vez, una semana. Después, desde un día antes de lo último (por si algo quedó en el medio).
        var ultimo = await db.GastosGrupoMensajes.Where(m => m.Grupo == grupo).MaxAsync(m => (DateTime?)m.Cuando);
        var desde = ultimo is DateTime u ? u.AddDays(-1) : ahora.AddDays(-7);
        if (desde < ahora.AddDays(-31)) desde = ahora.AddDays(-31);
        var ya = await db.GastosGrupoMensajes.Where(m => m.Grupo == grupo && m.Cuando >= desde.AddDays(-1)).ToDictionaryAsync(m => m.Clave);

        using var robot = Robot();
        var resp = await robot.PostAsJsonAsync("/whatsapp/grupo/leer", new
        {
            nombre = grupo, desde = DateTime.SpecifyKind(desde, DateTimeKind.Utc).ToString("o"),
            conocidos = ya.Values.Where(m => !m.SinFoto).Select(m => m.Clave).ToList(),
        });
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException(await ErrorDeAsync(resp));
        var r = await resp.Content.ReadFromJsonAsync<RLectura>() ?? throw new InvalidOperationException("WhatsApp Web devolvió algo vacío");

        var nuevos = 0;
        foreach (var m in r.Mensajes)
        {
            if (string.IsNullOrEmpty(m.Id) || m.Id.Length > 200) continue;
            if (ya.TryGetValue(m.Id, out var v))
            {
                // Solo se completa la foto que antes no había bajado.
                if (v.SinFoto && m.Fotos is { Count: > 0 })
                {
                    v.Fotos = await GuardarFotosAsync(db, m); v.SinFoto = false;
                    if (v.GastoId is int gid && await db.GastosWhatsApp.FirstOrDefaultAsync(g => g.Id == gid) is { } gasto)
                        await PegarFotosAsync(db, gasto, FotosDe(v));
                    if (v.RediId is int rid) await RedirigidasGrupoService.CompletarFotoAsync(db, rid, FotosDe(v), LeerFotoAsync);
                }
                continue;
            }
            var n = new GastoGrupoMensaje
            {
                Grupo = grupo, Clave = m.Id, Autor = Recortar(m.Autor, 120), Mio = m.Mio, Texto = Recortar(m.Texto, 1000) ?? "",
                Cuando = m.Cuando.ToUniversalTime(), SinFoto = m.SinFoto, Documento = Recortar(m.Documento, 200),
                Fotos = m.Fotos is { Count: > 0 } ? await GuardarFotosAsync(db, m) : null, CreatedAt = ahora,
            };
            db.GastosGrupoMensajes.Add(n); ya[m.Id] = n; nuevos++;
        }
        await db.SaveChangesAsync();
        _log.LogInformation("[gastos grupo] {Grupo}: {N} nuevos de {T}, completo={C}", grupo, nuevos, r.Mensajes.Count, r.Completo);
        // Grupo nuevo o con poca charla: llegar al principio sin alcanzar la fecha no es un problema la primera vez.
        return (nuevos, r.Completo || ultimo is null ? null : "Ojo: no se pudo subir hasta lo último que se había leído, puede faltar algo del medio");
    }

    private static async Task<string> GuardarFotosAsync(AppDbContext db, RMensaje m)
    {
        Directory.CreateDirectory(UploadsDir);
        var urls = new List<string>();
        foreach (var f in m.Fotos!)
        {
            var ext = f.Mime switch { "image/png" => ".png", "image/webp" => ".webp", _ => ".jpg" };
            var datos = Convert.FromBase64String(f.Base64);
            var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
            await File.WriteAllBytesAsync(Path.Combine(UploadsDir, token + ext), datos);
            db.WhatsAppTwilioUploads.Add(new WhatsAppTwilioUpload
            {
                Token = token, StoredFilename = token + ext, OriginalFilename = "grupo-" + m.Cuando.ToUniversalTime().AddHours(-3).ToString("yyyyMMdd-HHmm") + ext,
                ContentType = ext == ".png" ? "image/png" : ext == ".webp" ? "image/webp" : "image/jpeg",
                SizeBytes = datos.Length, CreatedAt = DateTime.UtcNow, ExpiresAt = DateTime.UtcNow.AddYears(50),
            });
            urls.Add($"/api/whatsapp/twilio/files/{token}{ext}");
        }
        return JsonSerializer.Serialize(urls);
    }

    public static List<string> FotosDe(GastoGrupoMensaje m)
    { try { return string.IsNullOrEmpty(m.Fotos) ? new() : JsonSerializer.Deserialize<List<string>>(m.Fotos) ?? new(); } catch { return new(); } }

    private static string? Recortar(string? s, int max) => s is null || s.Length <= max ? s : s[..max];

    // ---------- Entrar a "Para aprobar" ----------
    public record Entrada(int Entraron, int Juntados, int Esperan);

    public static async Task PegarFotosAsync(AppDbContext db, GastoWhatsApp g, IEnumerable<string> urls)
    {
        foreach (var u in urls)
        {
            if (g.MediaUrl == u) continue;
            if (g.MediaUrl is null) { g.MediaUrl = u; g.MediaFilename = "comprobante" + Path.GetExtension(u); }
            else if (!await db.GastosWhatsAppAdjuntos.AnyAsync(a => a.GastoId == g.Id && a.MediaUrl == u))
                db.GastosWhatsAppAdjuntos.Add(new GastoWhatsAppAdjunto { GastoId = g.Id, MediaUrl = u, MediaFilename = "comprobante" + Path.GetExtension(u) });
        }
    }

    private static string Parejo(string s)
    {
        s = GastoWhatsAppService.SinPalabraDeGasto(s).ToLowerInvariant().Normalize(NormalizationForm.FormD);
        return new string(s.Where(char.IsLetterOrDigit).ToArray());
    }
    /// <summary>Mismo importe, pocas horas y hablan de lo mismo con palabras: es el mismo gasto mandado a los dos lados.</summary>
    private static bool EsElMismoSeguro(string a, DateTime ca, string b, DateTime cb)
        => Math.Abs((ca - cb).TotalHours) <= 6 && (Parejo(a) == Parejo(b) || Palabras(a).Overlaps(Palabras(b)));
    public static string Repetido(GastoWhatsApp o)
    {
        var t = Regex.Replace(o.Texto, @"\s+", " ");
        var por = o.Origen switch { "MANUAL" => "cargado a mano", "GRUPO" => "del grupo", _ => "de la línea fija" };
        var est = o.Estado switch { "APROBADO" => ", ya aprobado", "APLICADO" => ", ya pagado", "ASOCIADO" => ", ya estaba cargado", "PENDIENTE" => "", _ => ", ignorado" };
        return $"Puede ser el mismo que \"{Recortar(t, 60)}\" ({por} el {o.CreatedAt.AddHours(-3):dd/MM}{est})";
    }

    /// <summary>¿Un número suelto en una charla o un importe? Sin "gas", sin $ ni puntos y sin empezar por el número,
    /// uno de 4 cifras suele ser otra cosa ("Cuelgue moreno 6134"). Los de muchas cifras, un teléfono.</summary>
    private static bool ParecePeroNo(string texto, decimal importe)
    {
        if (importe >= 100_000_000m) return true;
        if (importe >= 10_000m || texto.Contains('$')) return false;
        return !char.IsDigit(texto.TrimStart()[0]) && !Regex.IsMatch(texto, @"\d\.\d{3}|\d\s*(mil|k|lucas?)\b", RegexOptions.IgnoreCase);
    }

    /// <summary>Pasa a "Para aprobar" todo lo leído y todavía no pasado. Uno por uno: si algo falla, lo demás ya quedó.</summary>
    public static async Task<Entrada> EntrarAsync(AppDbContext db, List<string>? menos = null)
    {
        menos ??= await GruposRediAsync(db);
        await GastoWhatsAppService.RefrescarPalabrasAsync(db);
        var reaccionar = (await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == KeyReaccionar))?.Value != "0";
        var ahora = DateTime.UtcNow;
        var nuevos = await db.GastosGrupoMensajes.Where(m => m.Estado == "NUEVO" && !menos.Contains(m.Grupo)).ToListAsync();
        if (nuevos.Count == 0) return new(0, 0, 0);

        // Foto suelta que llegó después de la lectura anterior: su texto ya es un gasto. Se pega si es el más cercano.
        var desde = nuevos.Min(m => m.Cuando).AddMinutes(-10); var hasta = nuevos.Max(m => m.Cuando).AddMinutes(10);
        var pasados = await db.GastosGrupoMensajes.AsNoTracking()
            .Where(m => m.Estado == "VOLCADO" && m.GastoId != null && m.Texto != "" && m.Cuando >= desde && m.Cuando <= hasta).ToListAsync();
        var distancia = Armar(nuevos).Filas.SelectMany(f => f.Pegadas.Select(p => (p.Id, D: Math.Abs((p.Cuando - f.Principal.Cuando).TotalMinutes))))
            .ToDictionary(x => x.Id, x => x.D);
        foreach (var f in nuevos.Where(EsComprobanteSolo).ToList())
        {
            var a = pasados.Where(p => p.Grupo == f.Grupo && Persona(p) == Persona(f) && Math.Abs((p.Cuando - f.Cuando).TotalMinutes) <= 10)
                .OrderBy(p => Math.Abs((p.Cuando - f.Cuando).TotalMinutes)).FirstOrDefault();
            if (a is null || Math.Abs((a.Cuando - f.Cuando).TotalMinutes) >= distancia.GetValueOrDefault(f.Id, double.MaxValue)) continue;
            if (await db.GastosWhatsApp.FirstOrDefaultAsync(g => g.Id == a.GastoId) is not { } gasto) continue;
            await PegarFotosAsync(db, gasto, FotosDe(f));
            f.Estado = "VOLCADO"; f.GastoId = gasto.Id;
            await db.SaveChangesAsync();
            nuevos.Remove(f);
        }

        var (filas, charla) = Armar(nuevos);
        foreach (var c in charla) c.Estado = "CHARLA";
        await db.SaveChangesAsync();

        int entraron = 0, juntados = 0, esperan = 0;
        foreach (var f in Enumerable.Reverse(filas))
        {
            var m = f.Principal; var solo = EsComprobanteSolo(m);
            // Recién mandada: el texto puede venir atrás. Se espera a la próxima lectura.
            if (solo && m.Cuando > ahora.AddMinutes(-12)) { esperan++; continue; }
            var msgs = f.Pegadas.Prepend(m).ToList();
            var fotos = msgs.SelectMany(FotosDe).ToList();
            string? duda = null; GastoWhatsApp? mismo = null;
            if (f.Importe is decimal imp)
            {
                var d1 = m.Cuando.AddDays(-3); var d2 = m.Cuando.AddDays(3);
                var iguales = (await db.GastosWhatsApp.Where(g => g.Importe == imp && g.CreatedAt >= d1 && g.CreatedAt <= d2).ToListAsync())
                    .OrderBy(g => Math.Abs((g.CreatedAt - m.Cuando).TotalMinutes)).ToList();
                mismo = iguales.FirstOrDefault(g => g.Origen is null && g.TambienEn is null && EsElMismoSeguro(m.Texto, m.Cuando, g.Texto, g.CreatedAt));
                if (mismo is null && iguales.FirstOrDefault(g => MismoDetalle(g.Texto, m.Texto)) is { } otro) duda = Repetido(otro);
                else if (f.Tipo is null && ParecePeroNo(m.Texto, imp)) duda = "¿Es un gasto?";
            }
            if (f.Tipo == "REDI") duda = "Dice \"red\": ¿es una redirigida o un gasto?";

            // Primero el gasto y después el mensaje: si se corta en el medio, la próxima lectura lo trae de nuevo pero
            // avisado como repetido (al revés se perdería).
            var g = mismo;
            if (g is null)
            {
                var texto = GastoWhatsAppService.SinPalabraDeGasto(m.Texto);
                g = new GastoWhatsApp
                {
                    Numero = "", NombrePerfil = m.Mio ? "Esta línea" : string.IsNullOrWhiteSpace(m.Autor) ? "?" : m.Autor,
                    Texto = texto.Length > 0 ? texto : solo ? TextoSoloFoto : m.Texto, Importe = f.Importe,
                    Medio = GastoWhatsAppService.LeerMedio(m.Texto), Estado = "PENDIENTE", Origen = "GRUPO", Duda = duda, CreatedAt = m.Cuando,
                };
                db.GastosWhatsApp.Add(g);
                await db.SaveChangesAsync();
            }
            else g.TambienEn = "GRUPO";
            await PegarFotosAsync(db, g, fotos);
            foreach (var x in msgs) { x.Estado = "VOLCADO"; x.GastoId = g.Id; }
            // 19/12/2026: la 💰 va al aprobarlo. Acá solo si ya estaba aprobado (había llegado por la línea fija).
            // A lo de hace días no se le pone sola: sería un montón de golpe.
            if (reaccionar && mismo is { Estado: "APROBADO" or "APLICADO" or "ASOCIADO" } && m.Cuando > ahora.AddDays(-2)) m.Reaccion = "PENDIENTE";
            await db.SaveChangesAsync();
            if (mismo is null) entraron++; else juntados++;
        }
        return new(entraron, juntados, esperan);
    }

    /// <summary>Al revés: llegó por la línea fija un gasto que ya había entrado por el grupo. Si es seguro el mismo,
    /// devuelve el del grupo (para quedarse con uno solo); si es dudoso, deja la duda anotada en el nuevo.</summary>
    public static async Task<GastoWhatsApp?> YaVinoDelGrupoAsync(AppDbContext db, GastoWhatsApp nuevo)
    {
        if (nuevo.Importe is not decimal imp || nuevo.TambienEn is not null) return null;
        var d1 = nuevo.CreatedAt.AddDays(-3);
        var iguales = (await db.GastosWhatsApp.Where(g => g.Id != nuevo.Id && g.Origen == "GRUPO" && g.Importe == imp && g.CreatedAt >= d1).ToListAsync())
            .OrderBy(g => Math.Abs((g.CreatedAt - nuevo.CreatedAt).TotalMinutes)).ToList();
        var mismo = iguales.FirstOrDefault(g => g.TambienEn is null && EsElMismoSeguro(nuevo.Texto, nuevo.CreatedAt, g.Texto, g.CreatedAt));
        if (mismo is null && iguales.FirstOrDefault(g => MismoDetalle(g.Texto, nuevo.Texto)) is { } otro) nuevo.Duda = Repetido(otro);
        return mismo;
    }

    /// <summary>💰 a los mensajes del grupo de un gasto recién cuando queda aprobado o pagado. Más viejo que 10 días no se toca.</summary>
    public async Task ReaccionarGastoAsync(AppDbContext db, int gastoId)
    {
        if ((await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == KeyReaccionar))?.Value == "0") return;
        var desde = DateTime.UtcNow.AddDays(-10);
        var ms = await db.GastosGrupoMensajes.Where(m => m.GastoId == gastoId && m.Reaccion == null && m.Cuando >= desde).ToListAsync();
        if (ms.Count == 0 || await db.GastosGrupoMensajes.AnyAsync(m => m.GastoId == gastoId && m.Reaccion != null)) return;
        (ms.FirstOrDefault(m => m.Texto != "") ?? ms[0]).Reaccion = "PENDIENTE";
        await db.SaveChangesAsync();
        MandarReacciones();
    }

    /// <summary>18/12/2026: 💰 a la redirigida del grupo cuando su cobranza ya quedó cargada.</summary>
    public async Task ReaccionarRediAsync(AppDbContext db, int rediId)
    {
        if ((await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == KeyReaccionar))?.Value == "0") return;
        var ms = await db.GastosGrupoMensajes.Where(m => m.RediId == rediId).OrderBy(m => m.Cuando).ToListAsync();
        if (ms.Count == 0 || ms.Any(m => m.Reaccion != null)) return;
        // El que dice de quién es; si no hay, el primero. Más viejo que 10 días no se toca: habría que subir mucho la charla.
        var m = ms.FirstOrDefault(x => RedirigidasGrupoService.Partir(x.Texto).Recibe is not null) ?? ms[0];
        if (m.Cuando < DateTime.UtcNow.AddDays(-10)) return;
        m.Reaccion = "PENDIENTE";
        await db.SaveChangesAsync();
        MandarReacciones();
    }

    /// <summary>Manda de fondo las reacciones 💰 que estén PENDIENTE. Si falla, el gasto queda cargado igual.</summary>
    public void MandarReacciones() => _ = Task.Run(async () =>
    {
        await _turno.WaitAsync();
        try
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var pend = await db.GastosGrupoMensajes.Where(m => m.Reaccion == "PENDIENTE").OrderBy(m => m.Cuando).ToListAsync();
            foreach (var tanda in pend.GroupBy(m => m.Grupo).SelectMany(g => g.Chunk(20)))
            {
                List<RReaccion> res = new(); string? error = null;
                try
                {
                    using var robot = Robot();
                    var r = await robot.PostAsJsonAsync("/whatsapp/grupo/reaccionar", new { nombre = tanda[0].Grupo, ids = tanda.Select(m => m.Clave), emoji = EmojiCargado });
                    if (r.IsSuccessStatusCode) res = (await r.Content.ReadFromJsonAsync<RReacciones>())?.Resultados ?? new();
                    else error = await ErrorDeAsync(r);
                }
                catch (Exception ex) { _log.LogWarning(ex, "[gastos grupo] reaccionar"); error = "WhatsApp Web no respondió"; }
                foreach (var m in tanda)
                {
                    var x = res.FirstOrDefault(y => y.Id == m.Clave);
                    m.Reaccion = x?.Ok == true ? "OK" : "FALLO";
                    m.ReaccionDetalle = m.Reaccion == "OK" ? null : Recortar(x?.Detalle ?? error ?? "sin respuesta", 200);
                }
                await db.SaveChangesAsync();
            }
        }
        catch (Exception ex) { _log.LogError(ex, "[gastos grupo] reacciones"); }
        finally { _turno.Release(); }
    });

    // ---------- Armar los gastos a partir de los mensajes ----------
    public record Fila(GastoGrupoMensaje Principal, List<GastoGrupoMensaje> Pegadas, string? Tipo, decimal? Importe, bool VariosNumeros);

    private static string Persona(GastoGrupoMensaje m) => m.Mio ? "\u0001yo" : (m.Autor ?? "");
    private static bool EsComprobanteSolo(GastoGrupoMensaje m)
        => string.IsNullOrWhiteSpace(m.Texto) && (m.Fotos is not null || m.SinFoto || m.Documento is not null);

    /// <summary>Una fila por gasto posible. La foto suelta se une al texto más cercano (10 minutos) de la misma
    /// persona, salvo que la hayan movido a mano. `Charla` = mensajes sin importe ni palabra de gasto.</summary>
    public static (List<Fila> Filas, List<GastoGrupoMensaje> Charla) Armar(IEnumerable<GastoGrupoMensaje> nuevos)
    {
        var filas = new List<(GastoGrupoMensaje M, List<GastoGrupoMensaje> P, string? Tipo, decimal? Imp, bool Varios)>();
        var charla = new List<GastoGrupoMensaje>(); var sueltas = new List<GastoGrupoMensaje>();
        foreach (var m in nuevos.OrderBy(m => m.Cuando).ThenBy(m => m.Id))
        {
            if (EsComprobanteSolo(m)) { sueltas.Add(m); continue; }
            var tipo = GastoWhatsAppService.Disparo(m.Texto, null);
            var imps = GastoWhatsAppService.LeerImportes(m.Texto).Where(v => v >= 100).Distinct().ToList();
            if (tipo is null && imps.Count == 0 && m.Fotos is null && !m.SinFoto) { charla.Add(m); continue; }
            filas.Add((m, new(), tipo, imps.Count == 0 ? null : imps.Max(), imps.Count > 1));
        }
        foreach (var f in sueltas)
        {
            var a = f.UnidoA is > 0 ? filas.FirstOrDefault(x => x.M.Id == f.UnidoA && x.M.Grupo == f.Grupo)
                : f.UnidoA is null ? filas.Where(x => !EsComprobanteSolo(x.M) && x.M.Grupo == f.Grupo && Persona(x.M) == Persona(f)
                        && Math.Abs((x.M.Cuando - f.Cuando).TotalMinutes) <= 10)
                    .OrderBy(x => Math.Abs((x.M.Cuando - f.Cuando).TotalMinutes)).ThenByDescending(x => x.M.Cuando).ThenBy(x => x.M.Id).FirstOrDefault()
                : default;
            if (a.M is not null) a.P.Add(f);
            else filas.Add((f, new(), null, null, false));
        }
        return (filas.OrderByDescending(x => x.M.Cuando).ThenByDescending(x => x.M.Id)
            .Select(x => new Fila(x.M, x.P, x.Tipo, x.Imp, x.Varios)).ToList(), charla);
    }

    private static readonly HashSet<string> NoDicen = new() { "gasto", "gastos", "pago", "pague", "parte", "cash", "efectivo", "transferencia", "para", "pesos" };
    private static HashSet<string> Palabras(string s)
    {
        var sb = new StringBuilder();
        foreach (var c in s.ToLowerInvariant().Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        return Regex.Matches(sb.ToString(), "[a-z]{4,}").Select(m => m.Value).Where(w => !NoDicen.Contains(w)).ToHashSet();
    }
    /// <summary>Mismo importe: ¿además hablan de lo mismo? Si alguno no dice nada, se toma como que sí.</summary>
    public static bool MismoDetalle(string a, string b)
    {
        var x = Palabras(a); var y = Palabras(b);
        return x.Count == 0 || y.Count == 0 || x.Overlaps(y);
    }
}
