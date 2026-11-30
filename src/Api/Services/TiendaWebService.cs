using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Api.Data;
using Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Api.Services;

/// <summary>
/// 2026-11-29: arma el catálogo de la web frikaf.com.ar (precios por 1 unidad) desde la base. Reemplaza a
/// scripts/generar_catalogo_frikaf.py, que había que correr a mano (la web tenía precios del 29/09).
///
/// Reglas de precio (las mismas del script, pedido del dueño 28-29/09/2026), siempre con IVA:
///  - CAFÉ: lista MAYORISTA (tipo OTRO) del kg: PrecioOtro (o futuro vigente) ?? PrecioBar ?? Pvp1 ?? Pvp2 ?? PrecioPorKg.
///  - Resto: el MÁS BARATO entre su precio del sistema (si tiene OEM, el OEM), MercadoLibre −10% (solo
///    publicaciones activas de 1 unidad) y OEM −10%, nunca debajo del costo + IVA.
///  - Ninguna opción por arriba del costo, o ninguna → sin precio ("Consultá precio").
///  - Costo de $1/$2 = mal cargado (se toma como desconocido). Precio del sistema &lt; 30% de MeLi/OEM = mal cargado.
///
/// Escribe /srv/landing-frikaf/catalogo-auto.json (carpeta que Caddy sirve como frikaf.com.ar; en prod está
/// montada desde caddy/static/frikaf). Es otro archivo que catalogo.json (que está en git) para que la
/// actualización de cada noche no deje el repo modificado. La web lee primero el auto y si no está, el viejo.
/// El detalle de dónde sale cada precio queda en Tienda_Ajustes (no es público: lleva el costo).
/// Lo que el dueño cambia a mano (ocultar, destacar, precio propio, oferta) NO entra acá: la web lo aplica
/// al vuelo desde /api/tienda/web, así se ve al instante sin regenerar.
/// </summary>
public class TiendaWebService
{
    public const string Carpeta = "/srv/landing-frikaf";
    public static string ArchivoCatalogo => Path.Combine(Carpeta, "catalogo-auto.json");

    public const string K_GENERADO = "CatalogoGenerado";        // "yyyy-MM-dd HH:mm" hora AR
    public const string K_DETALLE = "CatalogoDetalle";          // json [{id,o,cc}]
    public const string K_RESUMEN = "CatalogoResumen";          // json {total,sinPrecio}
    public const string K_AUTO = "PreciosAuto";                 // "1" (default) / "0"

    private readonly AppDbContext _db;
    private readonly ILogger<TiendaWebService> _log;
    private static readonly SemaphoreSlim _lock = new(1, 1);

    public TiendaWebService(AppDbContext db, ILogger<TiendaWebService> log) { _db = db; _log = log; }

    public class FilaCatalogo
    {
        public int Id { get; set; }
        public string? Sku { get; set; }
        public string? Marca { get; set; }
        public string Nombre { get; set; } = "";
        public string? Categoria { get; set; }
        public decimal? Costo { get; set; }
        public decimal? IvaPct { get; set; }
        public decimal? PrecioOtro { get; set; }
        public decimal? PrecioBar { get; set; }
        public decimal? Pvp1 { get; set; }
        public decimal? Pvp2 { get; set; }
        public decimal? PrecioPorKg { get; set; }
        public decimal? OtroFut { get; set; }
        public decimal? BarFut { get; set; }
        public decimal? Oem { get; set; }
        public decimal? VSis { get; set; }
        public decimal? VMl { get; set; }
        public decimal? MlUnit { get; set; }
        public string? Img { get; set; }
    }

    /// <summary>Un producto del catálogo público (nombres cortos: el archivo pesa ~400 KB).</summary>
    public record ProductoWeb(int id, string sku, string m, string n, string c, int? p, int v, string img, string k);
    /// <summary>De dónde sale el precio (o: texto para el dueño) y el costo con IVA (cc). Privado.</summary>
    public record DetallePrecio(int id, string o, int cc);
    public record Resultado(int Total, int SinPrecio, string Generado);

    private const string SQL = @"
WITH comp AS (
  SELECT c.MeliItemId, c.CafeProductoId pid, c.Cantidad, ISNULL(c.Formato,'') fmt FROM MeliItemComponentes c
  UNION
  SELECT i.MeliItemId, i.CafeProductoId, 1, ISNULL(i.CafeFormato,'') FROM MeliItems i WHERE i.CafeProductoId IS NOT NULL
    AND NOT EXISTS (SELECT 1 FROM MeliItemComponentes c WHERE c.MeliItemId=i.MeliItemId)
),
ml AS (
  SELECT comp.pid, SUM(o.Quantity*comp.Cantidad) u FROM MeliOrders o JOIN comp ON comp.MeliItemId=o.ItemId
  WHERE o.DateCreated>=DATEADD(day,-90,GETDATE()) AND o.Status='paid' GROUP BY comp.pid
),
sis AS (
  SELECT i.ProductoId pid, SUM(i.Cantidad) u FROM Cafe_VentaItems i JOIN Cafe_Ventas v ON v.Id=i.VentaId
  WHERE v.Fecha>=DATEADD(day,-90,GETDATE()) AND i.ProductoId IS NOT NULL GROUP BY i.ProductoId
),
pu AS (
  SELECT comp.pid, mi.Price unit, mi.Thumbnail,
   ROW_NUMBER() OVER (PARTITION BY comp.pid ORDER BY mi.SoldQuantity DESC, mi.Price) rn
  FROM comp JOIN MeliItems mi ON mi.MeliItemId=comp.MeliItemId
  WHERE mi.Status='active' AND comp.Cantidad=1 AND comp.fmt IN ('','UNIT','1KG')
    AND NOT EXISTS (SELECT 1 FROM MeliItemComponentes c2 WHERE c2.MeliItemId=comp.MeliItemId AND c2.CafeProductoId<>comp.pid)
),
th AS (
  SELECT comp.pid, mi.Thumbnail, ROW_NUMBER() OVER (PARTITION BY comp.pid ORDER BY mi.SoldQuantity DESC) rn
  FROM comp JOIN MeliItems mi ON mi.MeliItemId=comp.MeliItemId WHERE ISNULL(mi.Thumbnail,'')<>''
)
SELECT p.Id, p.Sku, ISNULL(m.Nombre,p.Marca) AS Marca, p.Nombre, p.Categoria,
  CAST(p.Costo AS decimal(18,4)) AS Costo, CAST(p.IvaPct AS decimal(18,4)) AS IvaPct,
  CAST(p.PrecioOtro AS decimal(18,4)) AS PrecioOtro, CAST(p.PrecioBar AS decimal(18,4)) AS PrecioBar,
  CAST(p.Pvp1 AS decimal(18,4)) AS Pvp1, CAST(p.Pvp2 AS decimal(18,4)) AS Pvp2, CAST(p.PrecioPorKg AS decimal(18,4)) AS PrecioPorKg,
  CAST(CASE WHEN p.FechaAplicaPreciosFuturos IS NOT NULL AND CAST(GETDATE() AS date)>=p.FechaAplicaPreciosFuturos THEN p.PrecioOtroFuturo END AS decimal(18,4)) AS OtroFut,
  CAST(CASE WHEN p.FechaAplicaPreciosFuturos IS NOT NULL AND CAST(GETDATE() AS date)>=p.FechaAplicaPreciosFuturos THEN p.PrecioBarFuturo END AS decimal(18,4)) AS BarFut,
  CAST(o.PvpConIva * CASE WHEN ISNULL(p.MultiplicadorOem,0)<=0 THEN 1 ELSE p.MultiplicadorOem END AS decimal(18,4)) AS Oem,
  CAST(ISNULL(sis.u,0) AS decimal(18,4)) AS VSis, CAST(ISNULL(ml.u,0) AS decimal(18,4)) AS VMl,
  CAST(pu.unit AS decimal(18,4)) AS MlUnit, COALESCE(pu.Thumbnail, th.Thumbnail, o.ImagenUrl, '') AS Img
FROM Cafe_Productos p
LEFT JOIN Cafe_Marcas m ON m.Id=p.MarcaId
LEFT JOIN Cafe_Oems o ON o.Id=p.OemId AND o.PvpConIva>0
LEFT JOIN sis ON sis.pid=p.Id LEFT JOIN ml ON ml.pid=p.Id
LEFT JOIN pu ON pu.pid=p.Id AND pu.rn=1
LEFT JOIN th ON th.pid=p.Id AND th.rn=1
WHERE p.IsActive=1";

    private static readonly JsonSerializerOptions JsonOpt = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public async Task<Resultado> GenerarAsync(string por, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var filas = await _db.Database.SqlQueryRaw<FilaCatalogo>(SQL).ToListAsync(ct);
            var productos = new List<ProductoWeb>(filas.Count);
            var detalle = new List<DetallePrecio>(filas.Count);
            int sinPrecio = 0;
            foreach (var r in filas)
            {
                var (precio, origen, cc) = Calcular(r);
                if (precio is null) sinPrecio++;
                var marca = string.IsNullOrWhiteSpace(r.Marca) || r.Marca == "NULL" ? "Sin marca" : r.Marca.Replace("®", "").Trim();
                var cat = (r.Categoria ?? "").ToUpperInvariant();
                productos.Add(new ProductoWeb(r.Id, r.Sku ?? "", marca, Lindo(r.Nombre), CategoriaWeb(marca, r.Nombre, cat),
                    precio, (int)((r.VSis ?? 0) + (r.VMl ?? 0)), r.Img ?? "", cat == "CAFE" ? "1 kg" : ""));
                detalle.Add(new DetallePrecio(r.Id, origen, cc));
            }
            var generado = PanoramaService.AhoraAr().ToString("yyyy-MM-dd HH:mm");
            var json = JsonSerializer.Serialize(new { generado, productos }, JsonOpt);
            Directory.CreateDirectory(Carpeta);
            var tmp = ArchivoCatalogo + ".tmp";
            await File.WriteAllTextAsync(tmp, json, ct);
            File.Move(tmp, ArchivoCatalogo, true);

            await GuardarAjusteAsync(K_GENERADO, generado, por);
            await GuardarAjusteAsync(K_DETALLE, JsonSerializer.Serialize(detalle, JsonOpt), por);
            await GuardarAjusteAsync(K_RESUMEN, JsonSerializer.Serialize(new { total = productos.Count, sinPrecio }), por);
            await _db.SaveChangesAsync(ct);
            _log.LogInformation("[TiendaWeb] catalogo generado por {Por}: {N} productos ({S} sin precio)", por, productos.Count, sinPrecio);
            return new Resultado(productos.Count, sinPrecio, generado);
        }
        finally { _lock.Release(); }
    }

    /// <summary>Precio web, texto de dónde sale y costo con IVA (redondeado para arriba).</summary>
    public static (int? precio, string origen, int cc) Calcular(FilaCatalogo r)
    {
        var iva = r.IvaPct is > 0 ? r.IvaPct.Value : 21m;
        var fIva = 1 + iva / 100m;
        var costoCIva = (r.Costo ?? 0) * fIva;
        if (costoCIva <= 2 * fIva) costoCIva = 0; // costo de $1/$2: mal cargado
        static decimal? N(decimal? x) => x is > 0 ? x : null;

        decimal? precio; string origen;
        if ((r.Categoria ?? "").ToUpperInvariant() == "CAFE")
        {
            var b = new[] { N(r.OtroFut) ?? N(r.PrecioOtro), N(r.BarFut) ?? N(r.PrecioBar), N(r.Pvp1), N(r.Pvp2), N(r.PrecioPorKg) }
                .FirstOrDefault(x => x is not null);
            precio = b * fIva;
            origen = b is null ? "sin precio en la lista mayorista" : "lista mayorista + IVA";
        }
        else
        {
            var ops = new List<(decimal v, string t)>();
            if (N(r.MlUnit) is decimal ml) ops.Add((ml * 0.9m, $"MeLi {Pesos(ml)} −10%"));
            if (N(r.Oem) is decimal oem) ops.Add((oem * 0.9m, $"OEM {Pesos(oem)} −10%"));
            (decimal v, string t)? propio = null;
            if (N(r.Oem) is decimal oem2) propio = (oem2, "precio del sistema (OEM)");
            else
            {
                var b = new[] { N(r.OtroFut) ?? N(r.PrecioOtro), N(r.BarFut) ?? N(r.PrecioBar), N(r.Pvp1), N(r.Pvp2) }.FirstOrDefault(x => x is not null);
                if (b is decimal bb) propio = (bb * fIva, "lista del sistema + IVA");
            }
            if (propio is not null && ops.Count > 0 && propio.Value.v < 0.3m * ops.Min(o => o.v)) propio = null; // mal cargado
            if (propio is not null) ops.Add(propio.Value);
            var validas = ops.Where(o => o.v >= costoCIva).ToList();
            if (validas.Count > 0) { var m = validas.MinBy(o => o.v); precio = m.v; origen = m.t; }
            else { precio = null; origen = ops.Count == 0 ? "sin referencia (ni MeLi ni OEM ni lista)" : "todas las referencias quedan debajo del costo"; }
        }
        var cc = (int)Math.Ceiling(costoCIva);
        if (precio is null) return (null, origen, cc);
        var p = Redondear(precio.Value);
        if (p < cc) { p = cc; origen += " → subido al costo + IVA"; }
        return (p, origen, cc);
    }

    private static int Redondear(decimal v)
    {
        var paso = v < 100 ? 1 : v < 2000 ? 10 : 100; // hacia abajo, para no pasarse
        return (int)(Math.Floor(v / paso) * paso);
    }

    public static string Pesos(decimal v) => "$" + Math.Round(v).ToString("N0", new CultureInfo("es-AR"));

    public static string Lindo(string nombre)
    {
        nombre = Regex.Replace(nombre ?? "", @"\s+", " ").Trim();
        var letras = nombre.Where(char.IsLetter).ToList();
        if (letras.Count > 0 && letras.All(char.IsUpper))
            return CultureInfo.GetCultureInfo("es-AR").TextInfo.ToTitleCase(nombre.ToLowerInvariant());
        return nombre;
    }

    public static string CategoriaWeb(string marca, string nombre, string cat)
    {
        var n = (nombre ?? "").ToUpperInvariant();
        bool R(string pat) => Regex.IsMatch(n, pat);
        if (cat == "CAFE" && !R("VASO|TAPA|AZUCAR|EDULC")) return "Café";
        if (marca == "Mascardi" || R(@"\bSILLA|SILLON|SILLÓN|BANQUITO|\bMESA\b|REPOSERA")) return "Muebles";
        if (marca is "Venturo" or "Aliafor" or "Patroll" or "Pegasso" || R("DISCO|MECHA|BROCA|FLAP|COPA DIAMANT|PUNTAS ATORN")) return "Herramientas";
        if (marca == "Vertice" || R("ORINAL|CHATA")) return "Salud e higiene";
        if (R("VASO|TAPA .*(CC|ONZ|OZ)|TAPA VASO|POTE|COLLAR|PORTAVASO|SORBET|REMOS|AGITADOR|REVOLVED|SERVILLET|BAJALENGUA")) return "Vasos y descartables";
        if (R("AZUCAR|AZÚCAR|EDULCOR|STEVIA")) return "Azúcar y edulcorante";
        if (R(@"\bTE\b|\bTÉ\b|MATE COCIDO|INFUS|YERBA")) return "Té e infusiones";
        if (R("CHOCOLATE|GALLET|ALFAJOR|YOGUR|CREMA|LECHE|SNACK|BUDIN|MAGDAL")) return "Alimentos y snacks";
        if (R("CAFETERA|FILTRO|EMBUDO|JUNTA|POCILLO|MOLINILLO|PAVA|TAZA|DESCALCIF|GOMA BAJO")) return "Cafeteras y accesorios";
        if (marca == "Colombraro" || R("RECIP|CESTO|ORGANIZ|BALDE|CANASTO|FUENTE|BOWL|PERCHA")) return "Hogar y bazar";
        return "Otros";
    }

    // ---------- lectura ----------

    /// <summary>Productos del último catálogo armado (el auto; si todavía no hay, el viejo catalogo.json).</summary>
    public static async Task<List<ProductoWeb>> LeerCatalogoAsync()
    {
        foreach (var f in new[] { ArchivoCatalogo, Path.Combine(Carpeta, "catalogo.json") })
        {
            if (!File.Exists(f)) continue;
            try
            {
                using var fs = File.OpenRead(f);
                using var doc = await JsonDocument.ParseAsync(fs);
                var lista = new List<ProductoWeb>();
                foreach (var x in doc.RootElement.GetProperty("productos").EnumerateArray())
                {
                    int? p = x.TryGetProperty("p", out var pe) && pe.ValueKind == JsonValueKind.Number ? (int)pe.GetDouble() : null;
                    string S(string k) => x.TryGetProperty(k, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : "";
                    int v = x.TryGetProperty("v", out var ve) && ve.ValueKind == JsonValueKind.Number ? (int)ve.GetDouble() : 0;
                    lista.Add(new ProductoWeb(x.GetProperty("id").GetInt32(), S("sku"), S("m"), S("n"), S("c"), p, v, S("img"), S("k")));
                }
                return lista;
            }
            catch { /* archivo a medio escribir o viejo: probar el otro */ }
        }
        return new();
    }

    public async Task<string?> AjusteAsync(string clave) =>
        (await _db.TiendaAjustes.AsNoTracking().FirstOrDefaultAsync(a => a.Clave == clave))?.Valor;

    public async Task<Dictionary<string, string>> AjustesAsync(IEnumerable<string> claves)
    {
        var ks = claves.ToList();
        return await _db.TiendaAjustes.AsNoTracking().Where(a => ks.Contains(a.Clave)).ToDictionaryAsync(a => a.Clave, a => a.Valor);
    }

    /// <summary>Deja el cambio en el contexto; el que llama hace SaveChanges. Valor vacío = borra (vuelve al default).</summary>
    public async Task GuardarAjusteAsync(string clave, string? valor, string? por)
    {
        var a = await _db.TiendaAjustes.FirstOrDefaultAsync(x => x.Clave == clave);
        if (string.IsNullOrWhiteSpace(valor)) { if (a is not null) _db.TiendaAjustes.Remove(a); return; }
        if (a is null) _db.TiendaAjustes.Add(new TiendaAjuste { Clave = clave, Valor = valor, Por = por });
        else { a.Valor = valor; a.At = DateTime.UtcNow; a.Por = por; }
    }

    public async Task<List<DetallePrecio>> DetalleAsync()
    {
        var j = await AjusteAsync(K_DETALLE);
        if (string.IsNullOrWhiteSpace(j)) return new();
        try { return JsonSerializer.Deserialize<List<DetallePrecio>>(j) ?? new(); } catch { return new(); }
    }

    public static List<string> PartirCodigos(string? codigos) =>
        (codigos ?? "").Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}

/// <summary>2026-11-29: actualiza solos los precios de la web una vez por día, desde las 3 AM (hora argentina).
/// Si el servidor estuvo apagado a esa hora, lo hace apenas arranca. Se apaga desde Tienda web (PreciosAuto=0).</summary>
public class TiendaWebBackgroundService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<TiendaWebBackgroundService> _log;
    public TiendaWebBackgroundService(IServiceScopeFactory f, ILogger<TiendaWebBackgroundService> log) { _scopeFactory = f; _log = log; }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(3), ct); } catch (OperationCanceledException) { return; }
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var svc = scope.ServiceProvider.GetRequiredService<TiendaWebService>();
                var ahora = PanoramaService.AhoraAr();
                var auto = await svc.AjusteAsync(TiendaWebService.K_AUTO) != "0";
                var ult = await svc.AjusteAsync(TiendaWebService.K_GENERADO);
                var hoy = ahora.ToString("yyyy-MM-dd");
                var falta = string.IsNullOrEmpty(ult) || !File.Exists(TiendaWebService.ArchivoCatalogo);
                if (auto && (falta || (ahora.Hour >= 3 && string.CompareOrdinal(ult![..10], hoy) < 0)))
                    await svc.GenerarAsync("automático", ct);
            }
            catch (Exception ex) { _log.LogWarning(ex, "[TiendaWeb] no se pudo actualizar el catalogo (no critico)"); }
            try { await Task.Delay(TimeSpan.FromMinutes(15), ct); } catch (OperationCanceledException) { break; }
        }
    }
}
