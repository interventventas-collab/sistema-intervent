using System.Collections.Concurrent;
using SkiaSharp;

namespace Api.Services;

/// <summary>
/// 02/12/2026 — Mapa de la zona de un repartidor para la hoja de ruta impresa: las paradas con su
/// número de recorrido (globitos, sin líneas) sobre un plano en GRIS CLARO: no tienen impresora
/// color y el dueño no quiere gastar tinta de más.
///
/// El plano sale de OpenStreetMap: la clave de Google del sistema no tiene habilitados los mapas
/// fijos (Static Maps da 403). Se usa poco (una hoja por repartidor por día) y los cuadraditos del
/// plano quedan guardados en memoria un rato para no pedirlos dos veces. Lleva la mención a
/// OpenStreetMap que piden sus condiciones de uso.
/// </summary>
public static class HojaDeRutaMapa
{
    public record Punto(int Nro, double Lat, double Lng);

    private const int Tile = 256;
    private static readonly ConcurrentDictionary<string, (byte[] Png, DateTime At)> Cache = new();

    private static double PxX(double lng, int z) => (lng + 180.0) / 360.0 * Tile * (1 << z);
    private static double PxY(double lat, int z)
    {
        var s = Math.Sin(lat * Math.PI / 180.0);
        return (0.5 - Math.Log((1 + s) / (1 - s)) / (4 * Math.PI)) * Tile * (1 << z);
    }

    /// <summary>Arma el PNG del mapa (ancho x alto en píxeles). Null si no hay paradas con ubicación.</summary>
    public static async Task<byte[]?> GenerarAsync(HttpClient http, List<Punto> puntos, int ancho, int alto)
    {
        puntos = puntos.Where(p => Math.Abs(p.Lat) > 0.0001 && Math.Abs(p.Lng) > 0.0001).ToList();
        if (puntos.Count == 0) return null;

        // 02/12/2026 (2ª): lo más cerca posible. Se busca el zoom "con decimales" en el que las paradas
        // llenan la hoja (margen chico), se bajan los cuadraditos del zoom entero de abajo y se agrandan
        // hasta ese punto: así el mapa ocupa toda la hoja en vez de quedar con la mitad vacía.
        const int margenX = 45, margenTop = 70, margenBot = 30;   // arriba más lugar: el globito sube
        double Ajuste(int zz)
        {
            var xs = puntos.Select(p => PxX(p.Lng, zz)).ToList();
            var ys = puntos.Select(p => PxY(p.Lat, zz)).ToList();
            var fx = (ancho - 2.0 * margenX) / Math.Max(1, xs.Max() - xs.Min());
            var fy = (alto - (double)margenTop - margenBot) / Math.Max(1, ys.Max() - ys.Min());
            return Math.Min(fx, fy);   // cuánto se puede agrandar el zoom zz y que entre todo
        }
        int z = 3;
        while (z < 16 && Ajuste(z + 1) >= 1) z++;
        var esc = Math.Clamp(Ajuste(z), 1.0, z >= 16 ? 1.6 : 2.0);   // 1 = sin agrandar; <2 = no llega al zoom siguiente
        double X(double lng) => PxX(lng, z) * esc;
        double Y(double lat) => PxY(lat, z) * esc;
        var cx = (puntos.Min(p => X(p.Lng)) + puntos.Max(p => X(p.Lng))) / 2;
        var cy = (puntos.Min(p => Y(p.Lat)) + puntos.Max(p => Y(p.Lat))) / 2 - (margenTop - margenBot) / 2.0;
        var x0 = cx - ancho / 2.0;
        var y0 = cy - alto / 2.0;
        var t = Tile * esc;   // tamaño de cada cuadradito ya agrandado

        using var bmp = new SKBitmap(ancho, alto);
        using var cv = new SKCanvas(bmp);
        cv.Clear(SKColors.White);

        // Plano en gris claro: pasa a blanco y negro y lo aclara (menos tinta, los números resaltan).
        using (var gris = new SKPaint
        {
            FilterQuality = SKFilterQuality.High,
            ColorFilter = SKColorFilter.CreateColorMatrix(new float[]
            {
                0.16f, 0.32f, 0.06f, 0, 0.42f,
                0.16f, 0.32f, 0.06f, 0, 0.42f,
                0.16f, 0.32f, 0.06f, 0, 0.42f,
                0,     0,     0,     1, 0
            })
        })
        {
            int n = 1 << z;
            for (int tx = (int)Math.Floor(x0 / t); tx <= (int)Math.Floor((x0 + ancho) / t); tx++)
            for (int ty = (int)Math.Floor(y0 / t); ty <= (int)Math.Floor((y0 + alto) / t); ty++)
            {
                if (ty < 0 || ty >= n) continue;
                var png = await TileAsync(http, z, ((tx % n) + n) % n, ty);
                if (png is null) continue;
                using var img = SKBitmap.Decode(png);
                if (img is null) continue;
                var dx = (float)(tx * t - x0); var dy = (float)(ty * t - y0);
                // +0.5 para que no queden rayitas blancas entre cuadraditos al agrandar.
                cv.DrawBitmap(img, new SKRect(dx, dy, dx + (float)t + 0.5f, dy + (float)t + 0.5f), gris);
            }
        }

        SKPoint P(Punto p) => new((float)(X(p.Lng) - x0), (float)(Y(p.Lat) - y0));

        // Globito con el número (sin líneas, pedido del dueño): la punta marca el lugar exacto.
        using var relleno = new SKPaint { Color = SKColors.White, IsAntialias = true };
        using var borde = new SKPaint { Color = SKColors.Black, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2.6f, StrokeJoin = SKStrokeJoin.Round };
        using var letra = new SKPaint { Color = SKColors.Black, IsAntialias = true, TextSize = 22, TextAlign = SKTextAlign.Center,
            Typeface = SKTypeface.FromFile("/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf")
            ?? SKTypeface.FromFamilyName("DejaVu Sans", SKFontStyle.Bold) ?? SKTypeface.Default };
        using var punto = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        // Paradas en el mismo lugar (o casi pegadas) van en UN globito "9 · 10 · 11": si no, se tapan.
        var grupos = new List<(SKPoint C, List<int> Nros)>();
        foreach (var p in puntos.OrderBy(p => p.Nro))
        {
            var c = P(p);
            var i = grupos.FindIndex(g => SKPoint.Distance(g.C, c) < 30);
            if (i >= 0) grupos[i].Nros.Add(p.Nro); else grupos.Add((c, new List<int> { p.Nro }));
        }
        // De abajo hacia arriba en la hoja: el globito de más abajo tapa al de arriba, nunca al revés.
        foreach (var g in grupos.OrderBy(g => g.C.Y))
        {
            var txt = string.Join(" · ", g.Nros);
            var w = Math.Max(40f, letra.MeasureText(txt) + 20);
            const float h = 35, punta = 13;
            var top = g.C.Y - punta - h;
            using var forma = new SKPath();
            var r = new SKRect(g.C.X - w / 2, top, g.C.X + w / 2, top + h);
            forma.AddRoundRect(r, h / 2, h / 2);
            using var pico = new SKPath();
            pico.MoveTo(g.C.X - 7, top + h - 1);
            pico.LineTo(g.C.X, g.C.Y);
            pico.LineTo(g.C.X + 7, top + h - 1);
            pico.Close();
            using var todo = forma.Op(pico, SKPathOp.Union) ?? forma;
            cv.DrawPath(todo, relleno);
            cv.DrawPath(todo, borde);
            cv.DrawText(txt, g.C.X, top + h / 2 + 8, letra);
            cv.DrawCircle(g.C, 2.5f, punto);
        }

        // Mención obligatoria de OpenStreetMap.
        using (var chico = new SKPaint { Color = new SKColor(90, 90, 90), IsAntialias = true, TextSize = 12, TextAlign = SKTextAlign.Right })
        using (var fondo = new SKPaint { Color = new SKColor(255, 255, 255, 220) })
        {
            const string txt = "© colaboradores de OpenStreetMap";
            var w = chico.MeasureText(txt);
            cv.DrawRect(ancho - w - 10, alto - 20, w + 10, 20, fondo);
            cv.DrawText(txt, ancho - 5, alto - 6, chico);
        }

        using var data = SKImage.FromBitmap(bmp).Encode(SKEncodedImageFormat.Png, 90);
        return data.ToArray();
    }

    private static async Task<byte[]?> TileAsync(HttpClient http, int z, int x, int y)
    {
        var key = $"{z}/{x}/{y}";
        if (Cache.TryGetValue(key, out var c) && c.At > DateTime.UtcNow.AddDays(-3)) return c.Png;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://tile.openstreetmap.org/{key}.png");
            req.Headers.UserAgent.ParseAdd("HojaDeRuta/1.0 (uso interno, pocas hojas por dia)");
            using var res = await http.SendAsync(req);
            if (!res.IsSuccessStatusCode) return null;
            var png = await res.Content.ReadAsByteArrayAsync();
            if (Cache.Count > 3000) Cache.Clear();
            Cache[key] = (png, DateTime.UtcNow);
            return png;
        }
        catch { return null; }   // sin plano en ese cuadradito: igual salen los números
    }
}
