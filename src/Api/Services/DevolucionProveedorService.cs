using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Api.Data;
using Api.Models;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Api.Services;

/// <summary>
/// 2026-12-30: "Devolver a Colombraro". La devolución abierta se va llenando de a poco (celu y PC a la vez).
/// Cada renglón dice cuántas unidades van y cuántas de esas se sacan del stock (puede ser ninguna).
/// El stock baja al cargar, no cuando pasa el camión; borrar o corregir el renglón lo devuelve.
/// Al Excel y a la hoja va el código del proveedor (número solo), sumando los colores.
/// </summary>
public class DevolucionProveedorService
{
    public const string Proveedor = "Colombraro";
    private readonly AppDbContext _db;
    private readonly CafeStockLogger _stockLogger;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<DevolucionProveedorService> _log;

    public DevolucionProveedorService(AppDbContext db, CafeStockLogger stockLogger, IServiceScopeFactory scopeFactory,
        ILogger<DevolucionProveedorService> log)
    {
        _db = db; _stockLogger = stockLogger; _scopeFactory = scopeFactory; _log = log;
    }

    /// <summary>Algo que se le puede decir tal cual a la persona.</summary>
    public class AvisoException : Exception { public AvisoException(string m) : base(m) { } }

    public record Pieza(int P, int N);
    public record ItemDto(int Id, int? ProductoId, int? ComboId, string Codigo, string Nombre, string? Variante,
        int Cantidad, int Descontado, bool ConProducto, int? StockAhora, bool StockInfinito, List<int> Cargas, DateTime Ultima);
    /// <summary>Qué pasó con lo recién cargado: Tenias = lo que ya había de ese código y color.</summary>
    public record AgregadoDto(int Cantidad, int Descontado, int Tenias);
    public record DevolucionDto(int Id, string Estado, DateTime? CreatedAt, DateTime? CerradaAt, string? CerradaPor,
        DateTime? NotaCreditoAt, int Unidades, int Codigos, List<ItemDto> Items, AgregadoDto? Agregado = null);
    public record FilaDto(int Id, DateTime? CerradaAt, int Unidades, int Codigos, DateTime? NotaCreditoAt);
    public record ResumenDto(int Unidades, int FaltaNotaCredito);
    public record VarianteDto(int? ProductoId, int? ComboId, string Sku, string Nombre, string Color, int Stock, bool Infinito, bool Armado);
    public record GrupoDto(string Codigo, string Nombre, List<VarianteDto> Variantes);
    // Bajar = que descuente lo que haya (hasta la cantidad): se calcula acá, con el stock de ese instante.
    // Descontar (número justo) queda para las pantallas abiertas desde antes del 31/12.
    public record AgregarReq(int? ProductoId, int? ComboId, string? Codigo, string? Nombre, string? Variante, int Cantidad, int Descontar, bool? Bajar = null);
    public record CambiarReq(string? Codigo, int Cantidad, int Descontar, bool? Bajar = null);

    // ───────────────────────── leer ─────────────────────────

    public async Task<ResumenDto> ResumenAsync(CancellationToken ct)
    {
        var u = await (from i in _db.DevolucionesProveedorItems
                       join d in _db.DevolucionesProveedor on i.DevolucionId equals d.Id
                       where d.Proveedor == Proveedor && d.Estado == "ABIERTA"
                       select (int?)i.Cantidad).SumAsync(ct) ?? 0;
        var nc = await _db.DevolucionesProveedor.CountAsync(d => d.Proveedor == Proveedor && d.Estado == "CERRADA" && d.NotaCreditoAt == null, ct);
        return new(u, nc);
    }

    public async Task<DevolucionDto> AbiertaAsync(CancellationToken ct)
    {
        var id = await _db.DevolucionesProveedor.AsNoTracking()
            .Where(d => d.Proveedor == Proveedor && d.Estado == "ABIERTA").Select(d => (int?)d.Id).FirstOrDefaultAsync(ct);
        return id is null ? new(0, "ABIERTA", null, null, null, null, 0, 0, new()) : (await VerAsync(id.Value, ct))!;
    }

    public async Task<DevolucionDto?> VerAsync(int id, CancellationToken ct)
    {
        var d = await _db.DevolucionesProveedor.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return null;
        var items = await _db.DevolucionesProveedorItems.AsNoTracking().Where(i => i.DevolucionId == id).OrderBy(i => i.Id).ToListAsync(ct);
        var ids = items.SelectMany(i => Piezas(i).Select(p => p.P)).Distinct().ToList();
        var stock = await _db.CafeProductos.AsNoTracking().Where(p => ids.Contains(p.Id))
            .Select(p => new { p.Id, p.StockUnidades, p.StockInfinito }).ToDictionaryAsync(p => p.Id, ct);
        var filas = items.Select(i =>
        {
            var pz = Piezas(i).Where(p => stock.ContainsKey(p.P)).ToList();
            return new ItemDto(i.Id, i.ProductoId, i.ComboId, i.Codigo, i.Nombre ?? "", i.Variante, i.Cantidad, i.Descontado,
                pz.Count > 0,
                pz.Count == 0 ? null : pz.Min(p => Math.Max(0, stock[p.P].StockUnidades) / p.N),
                pz.Count > 0 && pz.All(p => stock[p.P].StockInfinito),
                LasCargas(i), i.UltimaCargaAt ?? i.CreatedAt);
        }).ToList();
        return new(d.Id, d.Estado, d.CreatedAt, d.CerradaAt, d.CerradaPor, d.NotaCreditoAt,
            filas.Sum(f => f.Cantidad), filas.Select(f => f.Codigo).Distinct().Count(), filas);
    }

    public async Task<List<FilaDto>> CerradasAsync(CancellationToken ct)
    {
        var ds = await _db.DevolucionesProveedor.AsNoTracking()
            .Where(d => d.Proveedor == Proveedor && d.Estado == "CERRADA").OrderByDescending(d => d.CerradaAt).Take(60).ToListAsync(ct);
        var ids = ds.Select(d => d.Id).ToList();
        var its = await _db.DevolucionesProveedorItems.AsNoTracking().Where(i => ids.Contains(i.DevolucionId))
            .Select(i => new { i.DevolucionId, i.Codigo, i.Cantidad }).ToListAsync(ct);
        return ds.Select(d =>
        {
            var x = its.Where(i => i.DevolucionId == d.Id).ToList();
            return new FilaDto(d.Id, d.CerradaAt, x.Sum(i => i.Cantidad), x.Select(i => i.Codigo).Distinct().Count(), d.NotaCreditoAt);
        }).ToList();
    }

    // ───────────────────────── buscar ─────────────────────────

    private record Cand(int? ProductoId, int? ComboId, string Sku, string Nombre, string? Barra, string? Oem, int Stock, bool Infinito, bool Armado)
    {
        public string Codigo { get; set; } = "";
    }

    /// <summary>Busca por código de barras, código o nombre. Colombraro usa la misma barra para todos los colores,
    /// por eso el resultado viene agrupado por código, con los colores adentro.</summary>
    public async Task<List<GrupoDto>> BuscarAsync(string? texto, CancellationToken ct)
    {
        var q = Normal(texto);
        if (q.Length < 2) return new();

        var prods = await _db.CafeProductos.AsNoTracking()
            .Where(p => p.IsActive && p.Categoria != "CAFE" && p.MarcaNav != null && p.MarcaNav.Nombre == Proveedor)
            .Select(p => new { p.Id, p.Sku, p.Nombre, p.Barcode, OemCod = p.OemNav!.Codigo, OemBarra = p.OemNav!.Barcode, p.StockUnidades, p.StockInfinito })
            .ToListAsync(ct);
        var porId = prods.ToDictionary(p => p.Id);
        var cands = prods.Select(p => new Cand(p.Id, null, p.Sku ?? "", p.Nombre,
            string.IsNullOrWhiteSpace(p.Barcode) ? p.OemBarra : p.Barcode, p.OemCod, p.StockUnidades, p.StockInfinito, false)).ToList();

        // Los armados (cesto con tapa): solo los que son un artículo de Colombraro, no los packs nuestros.
        var combos = await _db.CafeCombos.AsNoTracking().Where(c => c.IsActive && c.EsCompuesto && c.Sku != null)
            .Select(c => new { c.Id, c.Sku, c.Nombre, OemCod = c.OemNav!.Codigo, OemBarra = c.OemNav!.Barcode, Items = c.Items.Select(i => new { i.ProductoId, i.Cantidad }).ToList() })
            .ToListAsync(ct);
        foreach (var c in combos)
        {
            if (c.Items.Count == 0 || !SkuColombraro.IsMatch(c.Sku!) || c.Items.Any(i => !porId.ContainsKey(i.ProductoId))) continue;
            cands.Add(new Cand(null, c.Id, c.Sku!, c.Nombre, c.OemBarra, c.OemCod,
                c.Items.Min(i => Math.Max(0, porId[i.ProductoId].StockUnidades) / Math.Max(1, i.Cantidad)),
                c.Items.All(i => porId[i.ProductoId].StockInfinito), true));
        }

        // Lo que ya se escribió a mano una vez para ese producto queda como su código.
        var usados = await _db.DevolucionesProveedorItems.AsNoTracking().Where(i => i.ProductoId != null || i.ComboId != null)
            .OrderBy(i => i.Id).Select(i => new { i.ProductoId, i.ComboId, i.Codigo }).ToListAsync(ct);
        var recordado = new Dictionary<(int?, int?), string>();
        foreach (var u in usados) recordado[(u.ProductoId, u.ComboId)] = u.Codigo;
        foreach (var c in cands)
            c.Codigo = recordado.GetValueOrDefault((c.ProductoId, c.ComboId)) ?? CodigoPuro(c.Barra, c.Sku, c.Oem);

        List<Cand> hallados;
        if (Regex.IsMatch(q, "^\\d{8,14}$"))
        {
            var cod = CodigoDeBarra(q);
            hallados = cands.Where(c => c.Barra?.Trim() == q || (cod != null && c.Codigo == cod)).ToList();
            var cods = hallados.Select(c => c.Codigo).Where(c => c != "").ToHashSet();
            hallados = cands.Where(c => cods.Contains(c.Codigo) || hallados.Contains(c)).ToList();
        }
        else
        {
            var exactos = cands.Where(c => c.Codigo == q || Normal(c.Sku) == q).ToList();
            if (exactos.Count > 0)
            {
                var cods = exactos.Select(c => c.Codigo).Where(c => c != "").ToHashSet();
                hallados = cands.Where(c => cods.Contains(c.Codigo) || exactos.Contains(c)).ToList();
            }
            else
            {
                var palabras = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                hallados = cands.Where(c =>
                {
                    var t = Normal($"{c.Codigo} {c.Sku} {c.Nombre}");
                    return palabras.All(t.Contains);
                }).ToList();
            }
        }

        // Sin código conocido cada producto va solo: no hay con qué juntarlo.
        return hallados.GroupBy(c => c.Codigo != "" ? c.Codigo : "?" + c.Sku)
            .OrderBy(g => g.Key.StartsWith('?')).ThenBy(g => g.Key.Length).ThenBy(g => g.Key).Take(40)
            .Select(g =>
            {
                var l = g.OrderBy(c => c.Sku).ToList();
                var comun = Comun(l.Select(c => c.Nombre).ToList());
                var colores = l.Select(c => ColorDe(c.Sku)).ToList();
                var vars = l.Select((c, n) =>
                {
                    var color = colores[n];
                    if (color is null || colores.Count(x => x == color) > 1)
                    {
                        var resto = c.Nombre.Length > comun.Length ? c.Nombre[comun.Length..].Trim() : "";
                        color = resto.Length is > 1 and <= 30 ? resto : c.Sku;
                    }
                    return new VarianteDto(c.ProductoId, c.ComboId, c.Sku, c.Nombre, color, Math.Max(0, c.Stock), c.Infinito, c.Armado);
                }).ToList();
                return new GrupoDto(l[0].Codigo, comun.Length >= 6 ? comun : l[0].Nombre, vars);
            }).ToList();
    }

    private static readonly Regex SkuColombraro = new("^C?\\d{3,5}(?!\\d)[A-Za-z-]*$", RegexOptions.Compiled);

    /// <summary>La barra de Colombraro es 7790733 + código en 5 cifras + control (7790733043032 → 4303).</summary>
    private static string? CodigoDeBarra(string? barra)
    {
        var b = (barra ?? "").Trim();
        return Regex.IsMatch(b, "^7790733\\d{6}$") && int.TryParse(b.AsSpan(7, 5), out var n) && n > 0 ? n.ToString() : null;
    }

    private static string CodigoPuro(string? barra, string? sku, string? oem)
    {
        if (CodigoDeBarra(barra) is { } b) return b;
        var s = (sku ?? "").Trim();
        if (SkuColombraro.IsMatch(s)) return Regex.Match(s, "\\d+").Value;
        var o = (oem ?? "").Trim();
        return Regex.IsMatch(o, "^\\d{2,6}$") ? o : "";
    }

    private static readonly Dictionary<string, string> Colores = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AZ"] = "Azul", ["ROJ"] = "Rojo", ["ROJO"] = "Rojo", ["RO"] = "Rojo", ["VER"] = "Verde", ["VE"] = "Verde", ["BL"] = "Blanco",
        ["NEG"] = "Negro", ["NE"] = "Negro", ["AM"] = "Amarillo", ["AMA"] = "Amarillo", ["NAR"] = "Naranja", ["FU"] = "Fucsia",
        ["CEL"] = "Celeste", ["MAR"] = "Marrón", ["BEI"] = "Beige", ["GR"] = "Gris", ["TR"] = "Transparente", ["VIO"] = "Violeta",
        ["VP"] = "Verde (VP)", ["VM"] = "Verde (VM)",
    };

    private static string? ColorDe(string sku)
    {
        var m = Regex.Match(sku, "^C?\\d{3,5}-?([A-Za-z]+)$");
        return m.Success && Colores.TryGetValue(m.Groups[1].Value, out var c) ? c : null;
    }

    /// <summary>Principio que comparten los nombres, cortado en una palabra entera.</summary>
    private static string Comun(List<string> nombres)
    {
        if (nombres.Count == 1) return nombres[0].Trim();
        var a = nombres[0];
        var n = nombres.Min(x => x.Length);
        var i = 0;
        while (i < n && nombres.All(x => char.ToUpperInvariant(x[i]) == char.ToUpperInvariant(a[i]))) i++;
        if (nombres.Any(x => i < x.Length && x[i] != ' ')) i = a.LastIndexOf(' ', Math.Max(0, Math.Min(i, a.Length) - 1)) is var k and > 0 ? k : 0;
        return a[..i].TrimEnd(' ', '-', '.');
    }

    private static string Normal(string? s)
    {
        var d = (s ?? "").Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        return new string(d.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray());
    }

    // ───────────────────────── cargar, corregir, borrar ─────────────────────────

    public async Task<AgregadoDto> AgregarAsync(AgregarReq r, string quien, CancellationToken ct)
    {
        var codigo = ValidarCodigo(r.Codigo);
        ValidarCantidad(r.Cantidad, r.Descontar);

        var piezas = new List<Pieza>();
        string? nombre = Corto(r.Nombre, 300);
        if (r.ProductoId is int pid)
        {
            var p = await _db.CafeProductos.AsNoTracking().Include(x => x.MarcaNav).FirstOrDefaultAsync(x => x.Id == pid, ct);
            if (p is null || p.MarcaNav?.Nombre != Proveedor || p.Categoria == "CAFE") throw new AvisoException("Ese producto no es de Colombraro.");
            nombre = p.Nombre;
            piezas.Add(new(pid, 1));
        }
        else if (r.ComboId is int cid)
        {
            var c = await _db.CafeCombos.AsNoTracking().Include(x => x.Items).ThenInclude(i => i.ProductoNav).ThenInclude(p => p!.MarcaNav)
                .FirstOrDefaultAsync(x => x.Id == cid && x.EsCompuesto, ct);
            if (c is null || c.Items.Count == 0 || c.Items.Any(i => i.ProductoNav?.MarcaNav?.Nombre != Proveedor || i.ProductoNav.Categoria == "CAFE"))
                throw new AvisoException("Ese producto no es de Colombraro.");
            nombre = c.Nombre;
            piezas = c.Items.GroupBy(i => i.ProductoId).Select(g => new Pieza(g.Key, g.Sum(i => Math.Max(1, i.Cantidad)))).ToList();
        }
        else if (r.Descontar > 0 && r.Bajar is null) throw new AvisoException("Ese código no está en el sistema: solo se puede anotar.");

        var devId = await AbiertaOCrearAsync(quien, ct);
        AgregadoDto hecho = new(r.Cantidad, 0, 0);
        await EnTurnoAsync(devId, piezas, async (d, prods) =>
        {
            var desc = r.Bajar switch { null => r.Descontar, true => Math.Min(r.Cantidad, Disponible(prods, piezas)), false => 0 };
            var iguales = _db.DevolucionesProveedorItems.Where(i => i.DevolucionId == devId && i.Codigo == codigo
                && i.ProductoId == r.ProductoId && i.ComboId == r.ComboId);
            hecho = new(r.Cantidad, desc, await iguales.SumAsync(i => (int?)i.Cantidad, ct) ?? 0);
            // El mismo producto cargado dos veces suma en su renglón; lo que baja del stock y lo solo anotado van aparte.
            var item = await (desc > 0 ? iguales.Where(i => i.Descontado > 0) : iguales.Where(i => i.Descontado == 0))
                .OrderBy(i => i.Id).FirstOrDefaultAsync(ct);
            if (item != null) await _db.Entry(item).ReloadAsync(ct);
            var json = piezas.Count == 0 ? null : JsonSerializer.Serialize(piezas);
            // Si cambió el armado desde la primera carga, va en renglón aparte: así cada uno devuelve lo suyo.
            if (item != null && item.PiezasJson != json) item = null;
            if (item is null)
            {
                item = new DevolucionProveedorItem
                {
                    DevolucionId = devId, ProductoId = r.ProductoId, ComboId = r.ComboId, Codigo = codigo, Nombre = nombre,
                    Variante = Corto(r.Variante, 100), PiezasJson = json, CreatedBy = Corto(quien, 120), CreatedAt = DateTime.UtcNow,
                };
                _db.DevolucionesProveedorItems.Add(item);
            }
            else
            {
                item.UpdatedAt = DateTime.UtcNow;
                var cargas = $"{item.Cargas ?? item.Cantidad.ToString()}+{r.Cantidad}";
                item.Cargas = cargas.Length <= 400 ? cargas : $"{item.Cantidad}+{r.Cantidad}";
            }
            item.UltimaCargaAt = DateTime.UtcNow;
            ValidarCantidad(item.Cantidad + r.Cantidad, item.Descontado + desc);
            item.Cantidad += r.Cantidad;
            item.Descontado += desc;
            await MoverStockAsync(prods, piezas, desc, d.Id, codigo, quien, ct);
        }, ct);
        return hecho;
    }

    public Task CambiarAsync(int itemId, CambiarReq r, string quien, CancellationToken ct)
    {
        var codigo = ValidarCodigo(r.Codigo);
        ValidarCantidad(r.Cantidad, r.Descontar);
        return SobreItemAsync(itemId, async (d, item, prods, piezas) =>
        {
            if (piezas.Count == 0 && r.Descontar > 0) throw new AvisoException("Ese código no está en el sistema: solo se puede anotar.");
            var desc = r.Bajar switch { null => r.Descontar, true => (int)Math.Min(r.Cantidad, (long)Disponible(prods, piezas) + item.Descontado), false => 0 };
            var mas = desc - item.Descontado;
            if (r.Cantidad != item.Cantidad) item.Cargas = null;   // ya lo revisaron: deja de figurar como repetido
            item.Codigo = codigo;
            item.Cantidad = r.Cantidad;
            item.Descontado = desc;
            item.UpdatedAt = DateTime.UtcNow;
            await MoverStockAsync(prods, piezas, mas, d.Id, codigo, quien, ct);
        }, ct);
    }

    public Task BorrarAsync(int itemId, string quien, CancellationToken ct)
        => SobreItemAsync(itemId, async (d, item, prods, piezas) =>
        {
            await MoverStockAsync(prods, piezas, -item.Descontado, d.Id, item.Codigo, quien, ct);
            _db.DevolucionesProveedorItems.Remove(item);
        }, ct);

    public async Task CerrarAsync(int id, string quien, CancellationToken ct)
    {
        await EnTurnoAsync(id, new(), async (d, _) =>
        {
            if (!await _db.DevolucionesProveedorItems.AnyAsync(i => i.DevolucionId == id, ct)) throw new AvisoException("Todavía no hay nada cargado.");
            d.Estado = "CERRADA";
            d.CerradaAt = DateTime.UtcNow;
            d.CerradaPor = Corto(quien, 120);
        }, ct);
    }

    public async Task NotaCreditoAsync(int id, bool recibida, string quien, CancellationToken ct)
    {
        var d = await _db.DevolucionesProveedor.FirstOrDefaultAsync(x => x.Id == id && x.Estado == "CERRADA", ct)
            ?? throw new AvisoException("No encontré esa devolución.");
        d.NotaCreditoAt = recibida ? DateTime.UtcNow : null;
        d.NotaCreditoPor = recibida ? Corto(quien, 120) : null;
        await _db.SaveChangesAsync(ct);
    }

    private async Task<int> AbiertaOCrearAsync(string quien, CancellationToken ct)
    {
        for (var intento = 0; ; intento++)
        {
            var id = await _db.DevolucionesProveedor.AsNoTracking().Where(d => d.Proveedor == Proveedor && d.Estado == "ABIERTA")
                .Select(d => (int?)d.Id).FirstOrDefaultAsync(ct);
            if (id is int v) return v;
            var nueva = new DevolucionProveedor { CreatedBy = Corto(quien, 120), CreatedAt = DateTime.UtcNow };
            _db.DevolucionesProveedor.Add(nueva);
            try { await _db.SaveChangesAsync(ct); return nueva.Id; }
            catch (DbUpdateException) when (intento == 0)
            {
                // Otro la abrió en el mismo momento: se usa esa.
                _db.Entry(nueva).State = EntityState.Detached;
            }
        }
    }

    private async Task SobreItemAsync(int itemId, Func<DevolucionProveedor, DevolucionProveedorItem, Dictionary<int, CafeProducto>, List<Pieza>, Task> cambio, CancellationToken ct)
    {
        var item = await _db.DevolucionesProveedorItems.FirstOrDefaultAsync(i => i.Id == itemId, ct)
            ?? throw new AvisoException("Ese renglón ya no está.");
        var piezas = Piezas(item);
        await EnTurnoAsync(item.DevolucionId, piezas, async (d, prods) =>
        {
            await _db.Entry(item).ReloadAsync(ct);
            if (_db.Entry(item).State == EntityState.Detached) throw new AvisoException("Ese renglón ya lo borró otra persona.");
            await cambio(d, item, prods, piezas);
        }, ct);
    }

    /// <summary>Todo cambio pasa por acá: toma turno sobre los productos y sobre la devolución, y guarda stock y
    /// renglón juntos (o ninguno). Así dos personas cargando a la vez no se pisan.</summary>
    private async Task EnTurnoAsync(int devId, List<Pieza> piezas, Func<DevolucionProveedor, Dictionary<int, CafeProducto>, Task> cambio, CancellationToken ct)
    {
        var ids = piezas.Select(p => p.P).Distinct().ToList();
        var prods = await _db.CafeProductos.Where(p => ids.Contains(p.Id)).ToListAsync(ct);
        var antes = prods.ToDictionary(p => p.Id, p => p.StockUnidades);
        await CafeStockHelper.CambiarStockEnTurnoAsync(_db, prods, async () =>
        {
            foreach (var e in _db.ChangeTracker.Entries<DevolucionProveedorItem>().Where(e => e.State == EntityState.Added).ToList())
                e.State = EntityState.Detached;   // por si es un reintento
            await _db.Database.ExecuteSqlInterpolatedAsync($"SELECT Id FROM Devoluciones_Proveedor WITH (UPDLOCK, ROWLOCK) WHERE Id = {devId}", ct);
            var d = await _db.DevolucionesProveedor.FirstOrDefaultAsync(x => x.Id == devId, ct) ?? throw new AvisoException("No encontré esa devolución.");
            await _db.Entry(d).ReloadAsync(ct);
            if (d.Estado != "ABIERTA") throw new AvisoException("Esa devolución ya se cerró. Actualizá la pantalla.");
            foreach (var p in prods) antes[p.Id] = p.StockUnidades;
            await cambio(d, prods.ToDictionary(p => p.Id));
        }, ct);
        AvisarMeli(prods.Where(p => p.StockUnidades != antes[p.Id]).Select(p => p.Id).ToList());
    }

    /// <summary>Cuántas unidades se pueden sacar ahora (en los armados manda la pieza que menos hay).</summary>
    private static int Disponible(Dictionary<int, CafeProducto> prods, List<Pieza> piezas)
        => piezas.Count == 0 || piezas.Any(z => !prods.ContainsKey(z.P)) ? 0
            : piezas.Min(z => prods[z.P].StockInfinito ? int.MaxValue : Math.Max(0, prods[z.P].StockUnidades) / z.N);

    private static List<int> LasCargas(DevolucionProveedorItem i)
        => string.IsNullOrEmpty(i.Cargas) ? new() { i.Cantidad } : i.Cargas.Split('+').Select(int.Parse).ToList();

    /// <summary>sacar &gt; 0 descuenta, &lt; 0 devuelve al stock.</summary>
    private async Task MoverStockAsync(Dictionary<int, CafeProducto> prods, List<Pieza> piezas, int sacar, int devId, string codigo, string quien, CancellationToken ct)
    {
        if (sacar == 0) return;
        foreach (var pz in piezas)
        {
            if (!prods.TryGetValue(pz.P, out var p)) throw new AvisoException("Falta un producto en el sistema: no se pudo mover el stock.");
            var n = sacar * pz.N;
            if (n > 0 && !p.StockInfinito && p.StockUnidades < n)
                throw new AvisoException(piezas.Count > 1
                    ? $"No alcanza el stock de \"{p.Nombre}\": hay {Math.Max(0, p.StockUnidades)} y hacen falta {n}."
                    : $"Ahora hay {Math.Max(0, p.StockUnidades)} en stock y querés sacar {n}. Bajá la cantidad a sacar o elegí solo anotar.");
            var antes = p.StockUnidades;
            p.StockUnidades = antes - n;
            p.StockChangedAt = DateTime.UtcNow;
            p.UpdatedAt = DateTime.UtcNow;
            await _stockLogger.LogAsync(p.Id, n > 0 ? "RESTA" : "SUMA", antes, p.StockUnidades, operadorNombre: quien,
                comentario: n > 0 ? $"Devolución a {Proveedor} N° {devId} · código {codigo}" : $"Corregida la devolución a {Proveedor} N° {devId} · código {codigo} · vuelve al stock",
                saveChanges: false);
            await CafeStockHelper.SyncStockPorDepositoAsync(_db, p, ct);
        }
    }

    private void AvisarMeli(List<int> productos)
    {
        if (productos.Count == 0) return;
        _ = Task.Run(async () =>
        {
            using var scope = _scopeFactory.CreateScope();
            var push = scope.ServiceProvider.GetRequiredService<MeliStockPushService>();
            foreach (var pid in productos)
            {
                try { await push.PushStockForProductoAsync(pid); }
                catch (Exception ex) { _log.LogWarning(ex, "[Devolver proveedor] push de stock del producto {Id} falló", pid); }
            }
        });
    }

    private static List<Pieza> Piezas(DevolucionProveedorItem i)
        => string.IsNullOrEmpty(i.PiezasJson) ? new() : JsonSerializer.Deserialize<List<Pieza>>(i.PiezasJson) ?? new();

    private static string ValidarCodigo(string? c)
    {
        var s = (c ?? "").Trim().ToUpperInvariant();
        if (s.Length == 0) throw new AvisoException("Falta el código de Colombraro.");
        if (!Regex.IsMatch(s, "^[0-9A-Z][0-9A-Z ./-]{0,29}$")) throw new AvisoException("Revisá el código: solo números (y letras si hace falta).");
        return s;
    }

    private static void ValidarCantidad(int cant, int desc)
    {
        if (cant < 1) throw new AvisoException("Poné cuántas unidades van.");
        if (cant > 100_000) throw new AvisoException("Son demasiadas unidades, revisá el número.");
        if (desc < 0 || desc > cant) throw new AvisoException("Lo que sale del stock no puede ser más que lo que se devuelve.");
    }

    private static string? Corto(string? s, int max)
        => string.IsNullOrWhiteSpace(s) ? null : s.Trim().Length > max ? s.Trim()[..max] : s.Trim();

    // ───────────────────────── Excel y hoja para firmar ─────────────────────────

    private async Task<(DevolucionProveedor D, List<(string Codigo, int Cantidad)> Filas)> FilasAsync(int id, CancellationToken ct)
    {
        var d = await _db.DevolucionesProveedor.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new AvisoException("No encontré esa devolución.");
        var its = await _db.DevolucionesProveedorItems.AsNoTracking().Where(i => i.DevolucionId == id).Select(i => new { i.Codigo, i.Cantidad }).ToListAsync(ct);
        if (its.Count == 0) throw new AvisoException("Todavía no hay nada cargado.");
        var filas = its.GroupBy(i => i.Codigo).Select(g => (g.Key, g.Sum(i => i.Cantidad)))
            .OrderBy(f => long.TryParse(f.Key, out var n) ? n : long.MaxValue).ThenBy(f => f.Key).ToList();
        return (d, filas);
    }

    private static DateTime FechaAr(DevolucionProveedor d) => (d.CerradaAt ?? DateTime.UtcNow).AddHours(-3);

    public async Task<(byte[] Bytes, string Nombre)> ExcelAsync(int id, CancellationToken ct)
    {
        var (d, filas) = await FilasAsync(id, ct);
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Devolucion");
        ws.Cell(1, 1).Value = "Codigo";
        ws.Cell(1, 2).Value = "Cantidad";
        ws.Row(1).Style.Font.Bold = true;
        for (var i = 0; i < filas.Count; i++)
        {
            // Como número cuando se puede (sin perder ceros de adelante), así Excel no marca advertencias.
            if (long.TryParse(filas[i].Codigo, out var n) && n.ToString() == filas[i].Codigo) ws.Cell(i + 2, 1).Value = n;
            else ws.Cell(i + 2, 1).Value = filas[i].Codigo;
            ws.Cell(i + 2, 2).Value = filas[i].Cantidad;
        }
        ws.Column(1).Width = 14; ws.Column(2).Width = 12;
        ws.Column(1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Left;
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return (ms.ToArray(), $"Devolucion-{Proveedor}-{d.Id}-{FechaAr(d):dd-MM-yyyy}.xlsx");
    }

    /// <summary>La hoja dos veces: una copia para el camionero y otra para nosotros.</summary>
    public async Task<(byte[] Bytes, string Nombre)> HojaAsync(int id, CancellationToken ct)
    {
        var (d, filas) = await FilasAsync(id, ct);
        QuestPDF.Settings.License = LicenseType.Community;
        var pdf = Document.Create(doc =>
        {
            foreach (var copia in new[] { "Copia transportista", "Copia nuestra" })
                doc.Page(pg =>
                {
                    pg.Size(PageSizes.A4);
                    pg.Margin(36);
                    pg.DefaultTextStyle(t => t.FontSize(12));
                    pg.Header().PaddingBottom(12).Column(c =>
                    {
                        c.Item().Text($"Devolución de mercadería a {Proveedor}").FontSize(18).Bold();
                        c.Item().PaddingTop(3).Row(r =>
                        {
                            r.RelativeItem().Text($"{FechaAr(d):dd/MM/yyyy} · N° {d.Id}").FontColor(Colors.Grey.Darken2);
                            r.AutoItem().Text(copia).FontColor(Colors.Grey.Darken2);
                        });
                    });
                    // Hasta 24 códigos va una tabla; si hay más, dos al lado y sigue en otra hoja.
                    pg.Content().Column(col =>
                    {
                        var n = 0;
                        foreach (var tanda in EnHojas(filas))
                        {
                            if (n++ > 0) col.Item().PageBreak();
                            col.Item().Row(r =>
                            {
                                r.RelativeItem().Element(e => Tabla(e, tanda.Izq));
                                if (tanda.Der.Count > 0) { r.ConstantItem(18); r.RelativeItem().Element(e => Tabla(e, tanda.Der)); }
                            });
                        }
                        col.Item().PaddingTop(10).AlignRight().Text($"{filas.Count} {(filas.Count == 1 ? "código" : "códigos")} · Total {filas.Sum(f => f.Cantidad)} unidades").FontSize(14).Bold();
                    });
                    pg.Footer().Column(c =>
                    {
                        c.Item().PaddingTop(44).Row(r =>
                        {
                            r.RelativeItem().BorderTop(1).PaddingTop(5).Column(x => { x.Item().Text("Retira (transportista)").Bold(); x.Item().Text("Firma, aclaración y DNI").FontSize(10); });
                            r.ConstantItem(40);
                            r.RelativeItem().BorderTop(1).PaddingTop(5).Column(x => { x.Item().Text("Entrega").Bold(); x.Item().Text("Firma y aclaración").FontSize(10); });
                        });
                    });
                });
        }).GeneratePdf();
        return (pdf, $"Devolucion-{Proveedor}-{d.Id}.pdf");
    }

    private static IEnumerable<(List<(string Codigo, int Cantidad)> Izq, List<(string Codigo, int Cantidad)> Der)> EnHojas(List<(string Codigo, int Cantidad)> filas)
    {
        const int alto = 24;   // renglones por columna que entran en una hoja
        if (filas.Count <= alto) { yield return (filas, new()); yield break; }
        for (var i = 0; i < filas.Count; i += alto * 2)
        {
            var hoja = filas.Skip(i).Take(alto * 2).ToList();
            yield return (hoja.Take(alto).ToList(), hoja.Skip(alto).ToList());
        }
    }

    private static void Tabla(IContainer e, List<(string Codigo, int Cantidad)> filas) => e.Table(t =>
    {
        static IContainer Celda(IContainer c) => c.Border(0.7f).BorderColor(Colors.Grey.Medium).PaddingVertical(4).PaddingHorizontal(8);
        t.ColumnsDefinition(c => { c.RelativeColumn(); c.RelativeColumn(); });
        t.Header(h => { h.Cell().Element(Celda).Text("Código").Bold(); h.Cell().Element(Celda).AlignRight().Text("Cantidad").Bold(); });
        foreach (var f in filas) { t.Cell().Element(Celda).Text(f.Codigo); t.Cell().Element(Celda).AlignRight().Text(f.Cantidad.ToString()); }
    });
}
