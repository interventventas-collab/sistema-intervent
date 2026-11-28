using System.Net.WebSockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Api.Controllers;

/// <summary>
/// Cámaras vistas por el TÚNEL PROPIO (sin EZVIZ), 2026-11-28. La PC de cada local lee sus
/// cámaras por RTSP y las manda por WireGuard al contenedor aiml-camaras-tunel (go2rtc).
/// go2rtc NO tiene login, así que nunca se expone: el navegador solo habla con esta API
/// (que exige estar logueado) y la API le pide a go2rtc por la red interna de docker.
///
/// Nombres: "arriba38" = calidad alta; "arriba38_sub" (si existe) = calidad baja para la grilla.
/// </summary>
[ApiController]
[Authorize]
public class CamarasTunelController : ControllerBase
{
    private static readonly Regex NombreOk = new("^[a-z0-9_]{1,40}$", RegexOptions.Compiled);
    private readonly IHttpClientFactory _http;
    private readonly string _go2rtc;
    private readonly ILogger<CamarasTunelController> _log;

    public CamarasTunelController(IHttpClientFactory http, IConfiguration cfg, ILogger<CamarasTunelController> log)
    {
        _http = http;
        _go2rtc = (cfg["CAMARAS_GO2RTC_URL"] ?? "http://aiml-camaras-tunel:1984").TrimEnd('/');
        _log = log;
    }

    public record CamaraTunelDto(string Nombre, bool TieneBaja);

    private async Task<List<string>?> NombresAsync(CancellationToken ct)
    {
        try
        {
            var c = _http.CreateClient();
            c.Timeout = TimeSpan.FromSeconds(5);
            using var doc = JsonDocument.Parse(await c.GetStringAsync($"{_go2rtc}/api/streams", ct));
            return doc.RootElement.EnumerateObject().Select(p => p.Name).Where(n => NombreOk.IsMatch(n)).ToList();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "go2rtc no responde");
            return null;
        }
    }

    /// <summary>Cámaras del túnel (las que están configuradas en camaras/conf/go2rtc.yaml).</summary>
    [HttpGet("api/camaras-tunel")]
    public async Task<IActionResult> Lista(CancellationToken ct)
    {
        var nombres = await NombresAsync(ct);
        if (nombres is null) return Ok(new List<CamaraTunelDto>());
        var set = nombres.ToHashSet();
        var lista = nombres.Where(n => !n.EndsWith("_sub"))
            .OrderBy(n => n)
            .Select(n => new CamaraTunelDto(n, set.Contains(n + "_sub")))
            .ToList();
        return Ok(lista);
    }

    /// <summary>Foto del momento de una cámara del túnel (jpg).</summary>
    [HttpGet("api/camaras-tunel/foto")]
    public async Task<IActionResult> Foto([FromQuery] string nombre, CancellationToken ct)
    {
        var nombres = await NombresAsync(ct);
        if (nombres is null || !nombres.Contains(nombre)) return NotFound();
        var c = _http.CreateClient();
        c.Timeout = TimeSpan.FromSeconds(25);
        try
        {
            var bytes = await c.GetByteArrayAsync($"{_go2rtc}/api/frame.jpeg?src={Uri.EscapeDataString(nombre)}", ct);
            if (bytes.Length == 0) return StatusCode(502);
            Response.Headers.CacheControl = "no-store";
            return File(bytes, "image/jpeg");
        }
        catch (Exception ex)
        {
            _log.LogInformation("Foto de {Cam} falló: {Msg}", nombre, ex.Message);
            return StatusCode(502);
        }
    }

    /// <summary>
    /// Video en vivo: puente WebSocket navegador ↔ go2rtc (protocolo MSE de go2rtc, video mp4
    /// por pedacitos, sin re-codificar). Va bajo /api/hubs/ porque esa ruta de nginx ya deja
    /// pasar WebSocket (dev y prod), así no hay que tocar nginx.
    /// </summary>
    [HttpGet("api/hubs/camaras/ws")]
    public async Task Vivo([FromQuery] string nombre)
    {
        if (!HttpContext.WebSockets.IsWebSocketRequest) { Response.StatusCode = 400; return; }
        var ct = HttpContext.RequestAborted;
        var nombres = await NombresAsync(ct);
        if (nombres is null || !nombres.Contains(nombre)) { Response.StatusCode = 404; return; }

        using var back = new ClientWebSocket();
        try
        {
            var wsUrl = _go2rtc.Replace("http://", "ws://").Replace("https://", "wss://");
            await back.ConnectAsync(new Uri($"{wsUrl}/api/ws?src={Uri.EscapeDataString(nombre)}"), ct);
        }
        catch (Exception ex)
        {
            _log.LogWarning("No se pudo abrir el video de {Cam}: {Msg}", nombre, ex.Message);
            Response.StatusCode = 502;
            return;
        }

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
        var buf = new byte[64 * 1024];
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
