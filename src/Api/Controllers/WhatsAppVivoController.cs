using System.Net.WebSockets;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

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

    public WhatsAppVivoController(IConfiguration cfg, ILogger<WhatsAppVivoController> log)
    {
        _robot = (Environment.GetEnvironmentVariable("PLAYWRIGHT_URL") ?? cfg["PlaywrightUrl"] ?? "http://playwright:3001").TrimEnd('/');
        _log = log;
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
