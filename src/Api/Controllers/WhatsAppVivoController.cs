using System.Net.WebSockets;
using Api.Data;
using Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Api.Controllers;

/// <summary>
/// 2026-11-29: WhatsApp EN VIVO. La pantalla /whatsapp-web del sistema muestra en vivo el Chrome
/// del robot (contenedor playwright), donde está abierto WhatsApp Web de verdad. El robot no tiene
/// login, así que nunca se expone: el navegador solo habla con esta API (que exige estar logueado)
/// y la API pasa los datos al robot por la red interna de docker.
/// Robot → navegador: fotos JPG de la pantalla + estado. Navegador → robot: mouse y teclado.
/// </summary>
[ApiController]
[Authorize]
public class WhatsAppVivoController : ControllerBase
{
    private readonly string _robot;
    private readonly ILogger<WhatsAppVivoController> _log;
    private readonly AppDbContext _db;
    private readonly WhatsAppService _wa;
    private const string UploadsDir = "/data/whatsapp-uploads";

    public WhatsAppVivoController(IConfiguration cfg, ILogger<WhatsAppVivoController> log, AppDbContext db, WhatsAppService wa)
    {
        _robot = (Environment.GetEnvironmentVariable("PLAYWRIGHT_URL") ?? cfg["PlaywrightUrl"] ?? "http://playwright:3001").TrimEnd('/');
        _log = log;
        _db = db;
        _wa = wa;
    }

    // ===== 2026-11-30: FRANJA DEL SISTEMA al costado de la ventana en vivo =====

    /// <summary>GET api/whatsapp-vivo/cliente?tel=5491147892210 — quién es en el sistema el
    /// teléfono de la charla abierta. Primero el cliente vinculado a ese número en el chat de la
    /// API (el mismo vínculo que usa la pantalla de WhatsApp); si no hay, uno cuyo teléfono
    /// coincida en los últimos 8 dígitos. Devuelve también el número en formato de la bandeja
    /// ("whatsapp:+549…") para vincular desde la franja.</summary>
    [HttpGet("api/whatsapp-vivo/cliente")]
    public async Task<IActionResult> Cliente([FromQuery] string tel = "")
    {
        var digits = new string((tel ?? "").Where(char.IsDigit).ToArray());
        if (digits.Length < 8) return Ok(new { numero = (string?)null, clienteId = (int?)null, vinculado = false });
        var numero = MetaWhatsAppService.ToInboxWhatsApp(digits);

        int? cid = await _db.WhatsAppContactoClientes.AsNoTracking()
            .Where(v => v.Numero == numero).OrderBy(v => v.Orden).Select(v => (int?)v.ClienteId).FirstOrDefaultAsync();
        cid ??= await _db.WhatsAppTwilioContactos.AsNoTracking()
            .Where(c => c.Numero == numero && c.ClienteId != null).Select(c => c.ClienteId).FirstOrDefaultAsync();
        if (cid != null) return Ok(new { numero, clienteId = cid, vinculado = true });

        var tail = digits.Substring(digits.Length - 8);
        var sug = await _db.CafeClientes.AsNoTracking()
            .Where(c => (c.Telefono != null && c.Telefono.Contains(tail)) || (c.Telefono2 != null && c.Telefono2.Contains(tail)))
            .OrderBy(c => c.Nombre).Select(c => (int?)c.Id).FirstOrDefaultAsync();
        return Ok(new { numero, clienteId = sug, vinculado = false });
    }

    public record EscribirRequest(string Texto);

    /// <summary>POST api/whatsapp-vivo/escribir — deja el texto escrito en la charla abierta (no lo manda).</summary>
    [HttpPost("api/whatsapp-vivo/escribir")]
    public async Task<IActionResult> Escribir([FromBody] EscribirRequest req)
    {
        if (string.IsNullOrWhiteSpace(req?.Texto)) return BadRequest(new { error = "Falta el texto" });
        var (ok, err) = await _wa.EscribirEnVivoAsync(req.Texto);
        return ok ? Ok(new { ok = true }) : StatusCode(409, new { error = err });
    }

    public record PrepararSubidoRequest(string MediaUrl, string? Caption);

    /// <summary>POST api/whatsapp-vivo/preparar-subido — deja en la charla abierta (sin mandar) un
    /// archivo que el sistema ya armó con "send-server-file" SoloPreparar (lista de precios,
    /// catálogo, recibo, venta…). Se identifica por el token de su dirección; el archivo se lee
    /// del disco, no se baja de internet.</summary>
    [HttpPost("api/whatsapp-vivo/preparar-subido")]
    public async Task<IActionResult> PrepararSubido([FromBody] PrepararSubidoRequest req)
    {
        var ultimo = (req?.MediaUrl ?? "").Split('?')[0].TrimEnd('/').Split('/').LastOrDefault() ?? "";
        var token = Path.GetFileNameWithoutExtension(ultimo);
        if (string.IsNullOrWhiteSpace(token)) return BadRequest(new { error = "Archivo inválido" });
        var up = await _db.WhatsAppTwilioUploads.AsNoTracking().FirstOrDefaultAsync(u => u.Token == token);
        if (up == null) return NotFound(new { error = "No encontré el archivo" });
        var path = Path.Combine(UploadsDir, Path.GetFileName(up.StoredFilename));
        if (!System.IO.File.Exists(path)) return NotFound(new { error = "El archivo no está en el servidor" });
        var bytes = await System.IO.File.ReadAllBytesAsync(path);
        var (ok, err) = await _wa.PrepararEnVivoAsync(null, bytes, up.OriginalFilename, up.ContentType, req!.Caption);
        return ok ? Ok(new { ok = true }) : StatusCode(409, new { error = err });
    }

    /// <summary>Puente WebSocket navegador ↔ robot. Va bajo /api/hubs/ porque esa ruta de nginx ya
    /// deja pasar WebSocket (dev y prod), igual que las cámaras.</summary>
    [HttpGet("api/hubs/wa-vivo/ws")]
    public async Task Vivo()
    {
        if (!HttpContext.WebSockets.IsWebSocketRequest) { Response.StatusCode = 400; return; }
        var ct = HttpContext.RequestAborted;

        using var back = new ClientWebSocket();
        try
        {
            var wsUrl = _robot.Replace("http://", "ws://").Replace("https://", "wss://");
            await back.ConnectAsync(new Uri($"{wsUrl}/whatsapp/vivo/ws"), ct);
        }
        catch (Exception ex)
        {
            _log.LogWarning("No se pudo abrir WhatsApp en vivo: {Msg}", ex.Message);
            Response.StatusCode = 502;
            return;
        }

        _log.LogInformation("WhatsApp en vivo abierto por {User}", User?.Identity?.Name);
        using var front = await HttpContext.WebSockets.AcceptWebSocketAsync();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var a = Pasar(front, back, cts.Token);
        var b = Pasar(back, front, cts.Token);
        await Task.WhenAny(a, b);
        cts.Cancel();
        foreach (var ws in new WebSocket[] { front, back })
        {
            try
            {
                if (ws.State == WebSocketState.Open)
                    await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None);
            }
            catch { }
        }
    }

    private static async Task Pasar(WebSocket desde, WebSocket hacia, CancellationToken ct)
    {
        var buf = new byte[128 * 1024];
        try
        {
            while (!ct.IsCancellationRequested && desde.State == WebSocketState.Open && hacia.State == WebSocketState.Open)
            {
                var r = await desde.ReceiveAsync(buf, ct);
                if (r.MessageType == WebSocketMessageType.Close) return;
                await hacia.SendAsync(new ArraySegment<byte>(buf, 0, r.Count), r.MessageType, r.EndOfMessage, ct);
            }
        }
        catch { }
    }
}
