using System.Collections.Concurrent;
using SkiaSharp;

namespace Api.Services;

/// <summary>
/// 02/12/2026 — Mapa de la zona de un repartidor para la hoja de ruta impresa: las paradas con su
/// número de recorrido sobre un plano en GRIS CLARO (no tienen impresora color y el dueño no quiere
/// gastar tinta de más) y una línea fina que las une en orden.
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

        // El zoom más cercano en el que entran todas las paradas con un margen alrededor.
        const int margen = 70;
        int z = 16;
        for (; z > 3; z--)
        {
            var xs = puntos.Select(p => PxX(p.Lng, z)).ToList();
            var ys = puntos.Select(p => PxY(p.Lat, z)).ToList();
            if (xs.Max() - xs.Min() <= ancho - 2 * margen && ys.Max() - ys.Min() <= alto - 2 * margen) break;
        }
        var cx = (puntos.Min(p => PxX(p.Lng, z)) + puntos.Max(p => PxX(p.Lng, z))) / 2;
        var cy = (puntos.Min(p => PxY(p.Lat, z)) + puntos.Max(p => PxY(p.Lat, z))) / 2;
        var x0 = cx - ancho / 2.0;
        var y0 = cy - alto / 2.0;

        using var bmp = new SKBitmap(ancho, alto);
        using var cv = new SKCanvas(bmp);
        cv.Clear(SKColors.White);

        // Plano en gris claro: pasa a blanco y negro y lo aclara (menos tinta, los números resaltan).
        using (var gris = new SKPaint
        {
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
            for (int tx = (int)Math.Floor(x0 / Tile); tx <= (int)Math.Floor((x0 + ancho) / Tile); tx++)
            for (int ty = (int)Math.Floor(y0 / Tile); ty <= (int)Math.Floor((y0 + alto) / Tile); ty++)
            {
                if (ty < 0 || ty >= n) continue;
                var png = await TileAsync(http, z, ((tx % n) + n) % n, ty);
                if (png is null) continue;
                using var img = SKBitmap.Decode(png);
                if (img is null) continue;
                cv.DrawBitmap(img, (float)(tx * Tile - x0), (float)(ty * Tile - y0), gris);
            }
        }

        SKPoint P(Punto p) => new((float)(PxX(p.Lng, z) - x0), (float)(PxY(p.Lat, z) - y0));

        // Línea fina que une las paradas en el orden del recorrido.
        using (var linea = new SKPaint { Color = new SKColor(40, 40, 40), StrokeWidth = 2.2f, IsAntialias = true, Style = SKPaintStyle.Stroke })
        using (var path = new SKPath())
        {
            var ord = puntos.OrderBy(p => p.Nro).ToList();
            path.MoveTo(P(ord[0]));
            foreach (var p in ord.Skip(1)) path.LineTo(P(p));
            cv.DrawPath(path, linea);
        }

        // Número de cada parada: redondel blanco con borde negro (se lee bien en blanco y negro).
        using var relleno = new SKPaint { Color = SKColors.White, IsAntialias = true };
        using var borde = new SKPaint { Color = SKColors.Black, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2.4f };
        using var letra = new SKPaint { Color = SKColors.Black, IsAntialias = true, TextSize = 17, TextAlign = SKTextAlign.Center,
            Typeface = SKTypeface.FromFile("/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf")
            ?? SKTypeface.FromFamilyName("DejaVu Sans", SKFontStyle.Bold) ?? SKTypeface.Default };
        // Paradas en el mismo lugar (o casi pegadas) van en UNA etiqueta "9 · 10 · 11": si no, los
        // redondeles se tapan y no se lee ninguno.
        var grupos = new List<(SKPoint C, List<int> Nros)>();
        foreach (var p in puntos.OrderBy(p => p.Nro))
        {
            var c = P(p);
            var i = grupos.FindIndex(g => SKPoint.Distance(g.C, c) < 16);
            if (i >= 0) grupos[i].Nros.Add(p.Nro); else grupos.Add((c, new List<int> { p.Nro }));
        }
        foreach (var g in grupos.OrderByDescending(g => g.Nros[0]))   // el 1 queda arriba si se pisan
        {
            var txt = string.Join(" · ", g.Nros);
            if (g.Nros.Count == 1)
            {
                var r = g.Nros[0] >= 10 ? 15f : 13f;
                cv.DrawCircle(g.C, r, relleno);
                cv.DrawCircle(g.C, r, borde);
            }
            else
            {
                var w = letra.MeasureText(txt) + 14;
                var rect = new SKRect(g.C.X - w / 2, g.C.Y - 13, g.C.X + w / 2, g.C.Y + 13);
                cv.DrawRoundRect(rect, 13, 13, relleno);
                cv.DrawRoundRect(rect, 13, 13, borde);
            }
            cv.DrawText(txt, g.C.X, g.C.Y + 6, letra);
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
