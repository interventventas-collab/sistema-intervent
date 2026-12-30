using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Api.Services;

/// <summary>
/// 30/12/2026: manda un mensaje con un PDF adjunto por la mensajería de una venta de MercadoLibre.
/// Solo sirve si la charla está abierta (el comprador ya escribió): si no, MeLi no deja y se avisa el motivo.
/// Antes de mandar mira la charla, así un reintento no le repite el archivo al comprador.
/// </summary>
public static class MeliMensajeAdjunto
{
    private const string Base = "https://api.mercadolibre.com";

    private sealed record Charla(string Estado, string Substatus, long CompradorId, bool YaEnviado);

    /// <summary>Null si quedó mandado; si no, el motivo en palabras simples.</summary>
    public static async Task<string?> EnviarAsync(HttpClient http, long vendedorId, long orderId, string texto,
        byte[] pdf, string nombre, CancellationToken ct)
    {
        // El paquete y el comprador salen de la orden: lo guardado puede no tener el paquete.
        long pack, comprador;
        using (var r = await http.GetAsync($"{Base}/orders/{orderId}", ct))
        {
            if (!r.IsSuccessStatusCode) return $"no pude leer la venta (código {(int)r.StatusCode})";
            using var o = JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct));
            pack = o.RootElement.TryGetProperty("pack_id", out var pk) && pk.ValueKind == JsonValueKind.Number ? pk.GetInt64() : orderId;
            comprador = o.RootElement.GetProperty("buyer").GetProperty("id").GetInt64();
        }

        var (charla, error) = await LeerAsync(http, pack, vendedorId, nombre, ct);
        if (charla is null) return error;
        if (charla.YaEnviado) return null;
        if (charla.Estado == "blocked") return Motivo(charla.Substatus);
        if (charla.CompradorId != 0) comprador = charla.CompradorId;

        string adjunto;
        using (var form = new MultipartFormDataContent())
        {
            var archivo = new ByteArrayContent(pdf);
            archivo.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            archivo.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data")
                { Name = "\"file\"", FileName = $"\"{nombre}\"" };
            form.Add(archivo);
            // .NET pone el separador entre comillas y algunos servidores no lo entienden.
            var sep = form.Headers.ContentType!.Parameters.First(x => x.Name == "boundary");
            sep.Value = sep.Value!.Trim('"');
            using var r = await http.PostAsync($"{Base}/messages/attachments?tag=post_sale&site_id=MLA", form, ct);
            var body = await r.Content.ReadAsStringAsync(ct);
            if (!r.IsSuccessStatusCode) return $"MercadoLibre no aceptó el PDF (código {(int)r.StatusCode})";
            using var d = JsonDocument.Parse(body);
            adjunto = d.RootElement.TryGetProperty("id", out var id) ? id.GetString() ?? "" : "";
            if (adjunto == "") return "MercadoLibre no aceptó el PDF";
        }

        var mensaje = JsonSerializer.Serialize(new
        {
            from = new { user_id = vendedorId }, to = new { user_id = comprador }, text = texto, attachments = new[] { adjunto }
        });
        try
        {
            using var r = await http.PostAsync($"{Base}/messages/packs/{pack}/sellers/{vendedorId}?tag=post_sale",
                new StringContent(mensaje, Encoding.UTF8, "application/json"), ct);
            var body = await r.Content.ReadAsStringAsync(ct);
            if (r.IsSuccessStatusCode)
                return Moderado(body) ? "MercadoLibre frenó el mensaje. Mandala a mano desde la venta" : null;
            var b = body.ToLowerInvariant();
            if (b.Contains("blocked")) return Motivo(b);
            return $"MercadoLibre rechazó el mensaje (código {(int)r.StatusCode})";
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            // Se cortó justo al mandar: pudo haber llegado igual. Se mira la charla antes de decir que falló.
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try
            {
                var (otra, _) = await LeerAsync(http, pack, vendedorId, nombre, cts.Token);
                if (otra is { YaEnviado: true }) return null;
            }
            catch (Exception e2) when (e2 is HttpRequestException or OperationCanceledException) { }
            return "MercadoLibre no confirmó el envío. Mirá los mensajes de la venta antes de reintentar";
        }
    }

    private static async Task<(Charla? Charla, string? Error)> LeerAsync(HttpClient http, long pack, long vendedorId, string nombre, CancellationToken ct)
    {
        using var r = await http.GetAsync($"{Base}/messages/packs/{pack}/sellers/{vendedorId}?tag=post_sale&mark_as_read=false&limit=50&offset=0", ct);
        if (!r.IsSuccessStatusCode) return (null, $"no pude leer los mensajes de la venta (código {(int)r.StatusCode})");
        using var d = JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct));
        string estado = "", sub = "";
        if (d.RootElement.TryGetProperty("conversation_status", out var cs) && cs.ValueKind == JsonValueKind.Object)
        {
            estado = Texto(cs, "status"); sub = Texto(cs, "substatus");
        }
        long comprador = 0; var ya = false;
        if (d.RootElement.TryGetProperty("messages", out var ms) && ms.ValueKind == JsonValueKind.Array)
            foreach (var m in ms.EnumerateArray())
            {
                if (!m.TryGetProperty("from", out var f) || !f.TryGetProperty("user_id", out var u)) continue;
                if (!long.TryParse(u.ToString(), out var de)) continue;
                if (de != vendedorId) { if (comprador == 0) comprador = de; continue; }
                if (Moderado(m) || !m.TryGetProperty("message_attachments", out var ad) || ad.ValueKind != JsonValueKind.Array) continue;
                ya |= ad.EnumerateArray().Any(a => Limpio(Texto(a, "original_filename")) == Limpio(nombre));
            }
        return (new(estado, sub, comprador, ya), null);
    }

    private static string Motivo(string substatus) =>
        substatus.Contains("initiated_by_seller") || substatus.Contains("initiated_by_buyer")
            ? "el comprador todavía no escribió en esta venta y MercadoLibre no deja mandarle archivos. Cuando escriba, probá de nuevo"
            : "MercadoLibre tiene cerrados los mensajes de esta venta";

    private static bool Moderado(string body)
    {
        try { using var d = JsonDocument.Parse(body); return Moderado(d.RootElement); }
        catch (JsonException) { return false; }
    }

    private static bool Moderado(JsonElement m) => m.ValueKind == JsonValueKind.Object
        && m.TryGetProperty("message_moderation", out var mm) && mm.ValueKind == JsonValueKind.Object && Texto(mm, "status") == "rejected";

    private static string Texto(JsonElement e, string campo)
        => e.TryGetProperty(campo, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static string Limpio(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
}
