using Api.Data;
using Api.DTOs;
using ClosedXML.Excel;
using Api.Models;
using Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Api.Controllers;

[ApiController]
[Route("api/cafe/productos")]
[Authorize]
public class CafeProductosController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly IServiceScopeFactory _scopeFactory;
    private static readonly string[] CategoriasValidas = { "CAFE", "OTROS" };

    public CafeProductosController(AppDbContext db, IServiceScopeFactory scopeFactory) { _db = db; _scopeFactory = scopeFactory; }

    /// <summary>Dispara push de stock a MeLi en background (fire-and-forget) cuando el usuario
    /// edita stock manualmente desde la pantalla de productos. El push respeta los kill switches
    /// (si master_enabled = false, no hace nada).</summary>
    private void FireAndForgetPushMeli(int cafeProductoId)
    {
        var scopeFactory = _scopeFactory;
        _ = Task.Run(async () =>
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var pushSvc = scope.ServiceProvider.GetRequiredService<MeliStockPushService>();
                await pushSvc.PushStockForProductoAsync(cafeProductoId);
            }
            catch { /* errores capturados por el service, marca queda en StockChangedAt */ }
        });
    }

    /// <summary>2026-05-30: dispara push de PRECIO a MeLi en background (fire-and-forget)
    /// cuando se modifica PrecioOtro o IvaPct. Solo pushea publicaciones "claimed"
    /// (SyncPrecio=true en MeliItem_SyncConfig). Las no-claimed se respetan en silencio.</summary>
    private void FireAndForgetPushPrecioMeli(int cafeProductoId)
    {
        var scopeFactory = _scopeFactory;
        _ = Task.Run(async () =>
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var pushSvc = scope.ServiceProvider.GetRequiredService<MeliPricePushService>();
                await pushSvc.PushPrecioForProductoAsync(cafeProductoId);
            }
            catch { /* errores capturados por el service, marca queda en PriceChangedAt */ }
        });
    }

    private static CafeProductoDto Map(CafeProducto p) => new(
        p.Id, p.Sku, p.Barcode,
        p.Nombre, p.Categoria, p.Marca,
        p.MarcaId, p.MarcaNav?.Nombre,
        p.Costo, p.PrecioPorKg,
        p.Pvp1, p.Pvp2,
        p.BarPctSobreCosto, p.UxB,
        p.OemId, p.OemNav?.Codigo,
        p.StockGramos, p.StockUnidades,
        p.Notas, p.IsActive, p.IvaPct, p.CreatedAt, p.UpdatedAt,
        p.OemNav?.PvpConIva, p.OemNav?.IvaPct,
        p.PrecioOtro, p.PrecioBar,
        p.PrecioBulto, p.PrecioBultoOtro,
        p.FechaAplicaPreciosFuturos,
        p.PrecioPorKgFuturo, p.PrecioBarFuturo, p.PrecioOtroFuturo,
        p.PrecioBultoFuturo, p.PrecioBultoOtroFuturo,
        p.UsaPreciosFuturos,
        p.IsVisibleEnVentas,
        p.ImportSource,
        p.Packs?.Where(pk => pk.IsActive)
            .OrderBy(pk => pk.SortOrder).ThenBy(pk => pk.Cantidad)
            .Select(pk => new CafeProductoPackDto(pk.Id, pk.Cantidad, pk.Nombre, pk.PrecioOverride, pk.IsActive, pk.SortOrder, pk.ConEstuche))
            .ToList() ?? new List<CafeProductoPackDto>(),
        StockMinimoMeLi: p.StockMinimoMeLi,
        StockIdeal: p.StockIdeal,
        StockPiso: p.StockPiso,
        StockInfinito: p.StockInfinito,
        MultiplicadorOem: p.MultiplicadorOem,
        SinPrecioBar: p.SinPrecioBar,
        FormatoPorDefecto: p.FormatoPorDefecto,
        CostoUsd: p.CostoUsd,
        CostoUsdCotizacion: p.CostoUsdCotizacion,
        CostoUsdFecha: p.CostoUsdFecha,
        Tercerizado: p.Tercerizado,
        PrecioMedioKg: p.PrecioMedioKg,
        PrecioCuartoKg: p.PrecioCuartoKg,
        MoliendaFija: p.MoliendaFija,
        EnvaseFijo: p.EnvaseFijo,
        UnidadAltoCm: p.UnidadAltoCm, UnidadAnchoCm: p.UnidadAnchoCm, UnidadLargoCm: p.UnidadLargoCm, UnidadPesoG: p.UnidadPesoG,
        BultoLargoCm: p.BultoLargoCm, BultoAnchoCm: p.BultoAnchoCm, BultoAltoCm: p.BultoAltoCm, BultoPesoKg: p.BultoPesoKg,
        Encastrable: p.Encastrable);

    /// <summary>Búsqueda rápida (solo Id, Sku, Nombre, StockUnidades). Usado por la UI de
    /// edición de componentes MeLi en /cafe/skus-meli (selector de producto).</summary>
    [HttpGet("search")]
    public async Task<IActionResult> Search([FromQuery] string q, [FromQuery] int limit = 15)
    {
        if (string.IsNullOrWhiteSpace(q) || q.Length < 2)
            return Ok(new List<object>());
        var qUp = q.Trim().ToUpperInvariant();
        var result = await _db.CafeProductos.AsNoTracking()
            .Where(p => p.IsActive && (p.Sku!.ToUpper().Contains(qUp) || p.Nombre.ToUpper().Contains(qUp)))
            .OrderBy(p => p.Sku)
            .Take(Math.Min(limit, 50))
            .Select(p => new { Id = p.Id, Sku = p.Sku ?? "", Nombre = p.Nombre, StockUnidades = p.StockUnidades < 0 ? 0 : p.StockUnidades })
            .ToListAsync();
        return Ok(result);
    }

    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] string? categoria = null)
    {
        var q = _db.CafeProductos.Include(p => p.OemNav).Include(p => p.MarcaNav).Include(p => p.Packs).AsQueryable();
        if (!string.IsNullOrWhiteSpace(categoria))
        {
            var c = NormCat(categoria);
            q = q.Where(p => p.Categoria == c);
        }
        var list = await q.ToListAsync();
        // Orden natural por SKU (F1, F2, F3, ..., F10, F11) y luego por nombre.
        // Productos sin SKU caen al final, ordenados por nombre.
        list = list
            .OrderBy(p => p.Categoria)
            .ThenBy(p => string.IsNullOrEmpty(p.Sku) ? 1 : 0)
            .ThenBy(p => SkuLetras(p.Sku))
            .ThenBy(p => SkuNumero(p.Sku))
            .ThenBy(p => p.Sku)
            .ThenBy(p => p.Nombre)
            .ToList();

        // 2026-06-01: calcular StockArmable para productos "shell" (con OemId + linkeados a MeliItems
        // via CafeProductoId). Stock armable = min(stock componente - reserva componente) / cantidad.
        // Para productos físicos normales (sin OemId o sin linkeo a MeLi) queda null y la UI muestra StockUnidades.
        var armableMap = await CalcularStockArmableBulkAsync(list.Select(p => p.Id).ToList());
        var composicionMap = await ComposicionProductos.ShellsAsync(_db, list.Select(p => p.Id).ToHashSet());

        // 2026-06-02: desglose de stock por depósito para que la UI muestre '280 propio + 50 Full'
        // en lugar del total 330. Bulk query por todos los productos a la vez.
        var productoIds = list.Select(p => p.Id).ToList();
        var stockPorDep = await _db.CafeStockPorDeposito.AsNoTracking()
            .Where(s => productoIds.Contains(s.ProductoId))
            .Join(_db.CafeDepositos.AsNoTracking(), s => s.DepositoId, d => d.Id, (s, d) => new { s.ProductoId, DepNombre = d.Nombre, s.StockUnidades })
            .ToListAsync();
        var stockMap = stockPorDep.GroupBy(x => x.ProductoId)
            .ToDictionary(g => g.Key, g => new {
                Propio = g.Where(x => x.DepNombre == "9 de Abril").Sum(x => (int?)x.StockUnidades),
                Full = g.Where(x => x.DepNombre == "Full MeLi").Sum(x => (int?)x.StockUnidades)
            });

        return Ok(list.Select(p => {
            var dto = Map(p);
            if (armableMap.TryGetValue(p.Id, out var armable))
                dto = dto with { StockArmable = armable };
            if (composicionMap.TryGetValue(p.Id, out var composicion))
                dto = dto with { Composicion = composicion };
            if (stockMap.TryGetValue(p.Id, out var s))
                dto = dto with { StockPropio = s.Propio, StockFull = s.Full };
            return dto;
        }).ToList());
    }

    /// <summary>2026-08-25 — Baja un Excel simple (SKU · Nombre · Marca · Stock total · una columna por
    /// depósito) con los productos que
    /// el usuario tiene filtrados en pantalla. Los filtros de marca/tipo/texto son client-side, así que
    /// el front manda los ids de las filas visibles y en el orden en que se ven: el archivo sale igual
    /// a lo que muestra la pantalla. El stock es el físico (StockUnidades), que es lo que sirve para
    /// contar mercadería — no el "armable" que la grilla muestra para los combos.</summary>
    [HttpPost("export-excel")]
    public async Task<IActionResult> ExportExcel([FromBody] ExportProductosRequest req)
    {
        var ids = req?.Ids?.Distinct().ToList() ?? new List<int>();
        if (ids.Count == 0) return BadRequest(new { error = "No hay productos para exportar." });

        var prods = await _db.CafeProductos.AsNoTracking()
            .Where(p => ids.Contains(p.Id))
            .Select(p => new
            {
                p.Id,
                p.Sku,
                p.Nombre,
                Marca = p.Marca ?? (p.MarcaNav != null ? p.MarcaNav.Nombre : null),
                p.StockUnidades
            })
            .ToListAsync();

        // Respetar el orden en que vinieron los ids (= el orden de la pantalla).
        var orden = ids.Select((id, i) => new { id, i }).ToDictionary(x => x.id, x => x.i);
        prods = prods.OrderBy(p => orden.TryGetValue(p.Id, out var i) ? i : int.MaxValue).ToList();

        // 2026-08-25: desglose por depósito. Las columnas se arman solas con los depósitos que
        // realmente tienen stock de estos productos (hoy "9 de Abril" y "Full MeLi"), así no hay
        // nombres de depósito hardcodeados que se rompan si mañana agregan otro.
        var stockDep = await _db.CafeStockPorDeposito.AsNoTracking()
            .Where(s => ids.Contains(s.ProductoId))
            .Join(_db.CafeDepositos.AsNoTracking(), s => s.DepositoId, d => d.Id,
                  (s, d) => new { s.ProductoId, DepId = d.Id, DepNombre = d.Nombre, d.Orden, s.StockUnidades })
            .ToListAsync();

        var depositos = stockDep
            .GroupBy(x => new { x.DepId, x.DepNombre, x.Orden })
            .Where(g => g.Any(x => x.StockUnidades != 0))
            .Select(g => new { g.Key.DepId, g.Key.DepNombre, g.Key.Orden })
            .OrderBy(d => d.Orden).ThenBy(d => d.DepId)
            .ToList();

        var porDep = stockDep
            .GroupBy(x => x.ProductoId)
            .ToDictionary(g => g.Key,
                          g => g.GroupBy(x => x.DepId).ToDictionary(gg => gg.Key, gg => gg.Sum(x => x.StockUnidades)));

        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Productos y stock");

        var headers = new List<string> { "SKU", "Nombre", "Marca", "Stock total" };
        headers.AddRange(depositos.Select(d => d.DepNombre));
        for (int i = 0; i < headers.Count; i++)
        {
            var cell = ws.Cell(1, i + 1);
            cell.Value = headers[i];
            cell.Style.Font.Bold = true;
            cell.Style.Font.FontColor = XLColor.White;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml(i >= 4 ? "#374151" : "#1f2937");
            cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        }
        ws.Cell(1, 4).GetComment().AddText(
            "Stock total del producto. Si la suma de los depósitos no da igual, es porque hay movimientos viejos cargados sin depósito.");

        int totalCols = headers.Count;
        int r = 2;
        foreach (var p in prods)
        {
            ws.Cell(r, 1).Value = p.Sku ?? "";
            ws.Cell(r, 2).Value = p.Nombre;
            ws.Cell(r, 3).Value = p.Marca ?? "";
            ws.Cell(r, 4).Value = Math.Max(0, p.StockUnidades);
            ws.Cell(r, 4).Style.NumberFormat.Format = "#,##0";

            porDep.TryGetValue(p.Id, out var mapa);
            for (int i = 0; i < depositos.Count; i++)
            {
                var col = 5 + i;
                var cant = mapa is not null && mapa.TryGetValue(depositos[i].DepId, out var v) ? Math.Max(0, v) : 0;
                ws.Cell(r, col).Value = cant;
                ws.Cell(r, col).Style.NumberFormat.Format = "#,##0";
                // Los ceros en gris clarito, para que la vista se vaya sola a donde SÍ hay mercadería.
                if (cant == 0) ws.Cell(r, col).Style.Font.FontColor = XLColor.FromHtml("#9ca3af");
            }

            if (r % 2 == 0)
                for (int c = 1; c <= totalCols; c++) ws.Cell(r, c).Style.Fill.BackgroundColor = XLColor.FromHtml("#f9fafb");
            r++;
        }

        // Total de unidades al pie, para que se vea de una cuánta mercadería hay en la lista.
        if (prods.Count > 0)
        {
            ws.Cell(r + 1, 3).Value = "TOTAL";
            ws.Cell(r + 1, 3).Style.Font.Bold = true;
            for (int c = 4; c <= totalCols; c++)
            {
                var letra = ws.Cell(1, c).Address.ColumnLetter;
                ws.Cell(r + 1, c).FormulaA1 = $"SUM({letra}2:{letra}{prods.Count + 1})";
                ws.Cell(r + 1, c).Style.Font.Bold = true;
                ws.Cell(r + 1, c).Style.NumberFormat.Format = "#,##0";
            }
        }

        ws.SheetView.FreezeRows(1);
        ws.RangeUsed()?.SetAutoFilter();
        ws.Column(1).Width = 16;
        ws.Column(2).Width = 62;
        ws.Column(3).Width = 18;
        for (int c = 4; c <= totalCols; c++) ws.Column(c).Width = 16;

        // 2026-09-02: hoja aparte con los precios del cafe por 1 kg / 1/2 kg / 1/4 kg.
        // Va en su propia solapa para no ensuciar la de stock (que tiene una columna por deposito).
        // Los numeros salen de CafePricingService — el MISMO motor que usa la venta, la lista de
        // precios y MeLi — asi que coinciden con lo que se cobra de verdad.
        await AgregarHojaPreciosCafeAsync(wb, ids, orden);

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return File(ms.ToArray(),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            "productos-stock.xlsx");
    }

    /// <summary>2026-09-02 — Solapa "Precios café" del Excel de productos.
    /// Una fila por café con el precio de 1 kg, 1/2 kg y 1/4 kg, para BARES y para el resto,
    /// sin IVA y con IVA. Las fracciones NO son el kilo dividido: llevan el costo de
    /// fraccionamiento y el redondeo que define CafePricingService, igual que en una venta real.
    /// Si en la selección no hay café, la solapa directamente no se crea.</summary>
    private async Task AgregarHojaPreciosCafeAsync(XLWorkbook wb, List<int> ids, Dictionary<int, int> orden)
    {
        var cafes = await _db.CafeProductos.AsNoTracking()
            .Where(p => ids.Contains(p.Id) && p.Categoria == "CAFE")
            .ToListAsync();
        if (cafes.Count == 0) return;

        cafes = cafes.OrderBy(p => orden.TryGetValue(p.Id, out var i) ? i : int.MaxValue).ToList();
        var settings = await _db.CafeSettings.AsNoTracking().FirstOrDefaultAsync() ?? new CafeSetting();

        var ws = wb.Worksheets.Add("Precios café");

        // Fila 1: los dos grandes bloques (BARES / RESTO DE CLIENTES). Fila 2: el detalle.
        ws.Cell(1, 4).Value = "BARES";
        ws.Range(1, 4, 1, 9).Merge();
        ws.Cell(1, 10).Value = "RESTO DE CLIENTES";
        ws.Range(1, 10, 1, 15).Merge();
        foreach (var (col, hex) in new[] { (4, "#1d4ed8"), (10, "#15803d") })
        {
            var c = ws.Cell(1, col);
            c.Style.Font.Bold = true;
            c.Style.Font.FontColor = XLColor.White;
            c.Style.Fill.BackgroundColor = XLColor.FromHtml(hex);
            c.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        }

        var headers = new List<string>
        {
            "SKU", "Nombre", "Costo s/IVA",
            "1 kg s/IVA", "½ kg s/IVA", "¼ kg s/IVA", "1 kg c/IVA", "½ kg c/IVA", "¼ kg c/IVA",
            "1 kg s/IVA", "½ kg s/IVA", "¼ kg s/IVA", "1 kg c/IVA", "½ kg c/IVA", "¼ kg c/IVA"
        };
        for (int i = 0; i < headers.Count; i++)
        {
            var cell = ws.Cell(2, i + 1);
            cell.Value = headers[i];
            cell.Style.Font.Bold = true;
            cell.Style.Font.FontColor = XLColor.White;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml(i < 3 ? "#1f2937" : i < 9 ? "#1d4ed8" : "#15803d");
            cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        }
        ws.Cell(2, 5).GetComment().AddText(
            "El ½ kg y el ¼ kg no son el kilo dividido: llevan sumado el costo de fraccionamiento " +
            $"(${settings.CostoFraccionamiento:N0}) y después se redondean para arriba. " +
            "Es la misma cuenta que hace el sistema al cargar una venta.");

        int r = 3;
        foreach (var p in cafes)
        {
            decimal Precio(string formato, string tipo)
                => CafePricingService.CalcularPrecioBreakdown(p, formato, tipo, settings).PrecioLista;
            decimal ConIva(decimal v) => Math.Round(v * (1m + p.IvaPct / 100m), 2, MidpointRounding.AwayFromZero);

            ws.Cell(r, 1).Value = p.Sku ?? "";
            ws.Cell(r, 2).Value = p.Nombre;
            ws.Cell(r, 3).Value = p.Costo;

            int col = 4;
            foreach (var tipo in new[] { CafePricingService.TIPO_BAR, CafePricingService.TIPO_OTRO })
            {
                var kg = Precio(CafePricingService.FORMATO_1KG, tipo);
                var medio = Precio(CafePricingService.FORMATO_MEDIO, tipo);
                var cuarto = Precio(CafePricingService.FORMATO_CUARTO, tipo);
                foreach (var v in new[] { kg, medio, cuarto, ConIva(kg), ConIva(medio), ConIva(cuarto) })
                    ws.Cell(r, col++).Value = v;
            }

            for (int c = 3; c <= 15; c++) ws.Cell(r, c).Style.NumberFormat.Format = "$ #,##0.00";
            if (r % 2 == 0)
                for (int c = 1; c <= 15; c++) ws.Cell(r, c).Style.Fill.BackgroundColor = XLColor.FromHtml("#f9fafb");
            r++;
        }

        ws.SheetView.FreezeRows(2);
        ws.Range(2, 1, r - 1, 15).SetAutoFilter();
        ws.Column(1).Width = 16;
        ws.Column(2).Width = 46;
        for (int c = 3; c <= 15; c++) ws.Column(c).Width = 14;
    }

    /// <summary>2026-06-01 — Calcula el stock armable (en lote) para una lista de productos.
    /// Solo aplica a los que están linkeados a MeliItems via CafeProductoId Y esas publicaciones
    /// tienen componentes (MeliItemComponentes). Para otros productos no devuelve nada.</summary>
    private async Task<Dictionary<int, int>> CalcularStockArmableBulkAsync(List<int> productoIds)
    {
        var result = new Dictionary<int, int>();
        if (productoIds.Count == 0) return result;

        // 1) MeliItems linkeados a alguno de estos productos (activos o paused).
        // 2026-06-01 (revertido): volvemos a filtrar por Status active/paused. La hipotesis
        // de "ignorar status" producia falsos positivos: productos individuales (C186BL/GR/ROJ)
        // que NO son combos tenian MeliItemComponentes fantasma de una MLA vieja closed
        // (mapping erroneo de Contabilium) y se mostraban como shell. La composicion mal
        // cargada en MeliItemComponentes hay que limpiarla por separado, no compensarla aca.
        var meliItems = await _db.MeliItems.AsNoTracking()
            .Where(mi => mi.CafeProductoId != null
                && productoIds.Contains(mi.CafeProductoId.Value)
                && (mi.Status == "active" || mi.Status == "paused"))
            .Select(mi => new { mi.Id, mi.MeliItemId, ProdId = mi.CafeProductoId!.Value })
            .ToListAsync();
        if (meliItems.Count == 0) return result;

        var meliIds = meliItems.Select(x => x.MeliItemId).Distinct().ToList();

        // 2) Componentes de esas publicaciones
        var comps = await _db.MeliItemComponentes.AsNoTracking()
            .Where(c => meliIds.Contains(c.MeliItemId))
            .Select(c => new { c.MeliItemId, c.CafeProductoId, c.Cantidad })
            .ToListAsync();
        if (comps.Count == 0) return result;

        // 3) Stock + reserva de los componentes
        var compProdIds = comps.Select(c => c.CafeProductoId).Distinct().ToList();
        var compStocks = await _db.CafeProductos.AsNoTracking()
            .Where(p => compProdIds.Contains(p.Id))
            .Select(p => new { p.Id, p.StockUnidades, p.StockMinimoMeLi })
            .ToDictionaryAsync(p => p.Id);

        // 4) Calcular armable por producto = max(armable por publicacion linkeada)
        // Agrupar comps por MeliItemId y, para cada producto, recorrer sus MeliItems linkeadas.
        var compsByMeliId = comps.GroupBy(c => c.MeliItemId)
            .ToDictionary(g => g.Key, g => g.ToList());

        foreach (var prodGroup in meliItems.GroupBy(x => x.ProdId))
        {
            int armableMax = 0;
            bool tieneAlgunaCompReal = false;  // 2026-06-02: track si al menos una MLA tiene componentes cargados
            foreach (var mi in prodGroup)
            {
                if (!compsByMeliId.TryGetValue(mi.MeliItemId, out var compsList)) continue;
                // 2026-06-02 FIX BUG: ignorar componentes RECURSIVOS (el producto es componente de
                // si mismo). Eso es basura — la mayoria viene de Contabilium con mappings autoreferentes.
                // Caso real: C949BL (cesto) aparece como componente de su propia MLA, y eso le
                // marcaba "0 armable" tapando su stock real. 5394 entradas asi en la DB.
                var compsValidas = compsList.Where(c => c.CafeProductoId != mi.ProdId).ToList();
                if (compsValidas.Count == 0) continue;  // todas las componentes eran recursivas → no es shell
                tieneAlgunaCompReal = true;  // esta MLA SI tiene componentes reales — el producto es un shell real
                int armableThis = int.MaxValue;
                foreach (var c in compsValidas)
                {
                    if (!compStocks.TryGetValue(c.CafeProductoId, out var ps)) { armableThis = 0; break; }
                    int reservaComp = ps.StockMinimoMeLi ?? 0;
                    int disponible = Math.Max(0, ps.StockUnidades - reservaComp);
                    int armableCalc = c.Cantidad > 0 ? (int)(disponible / c.Cantidad) : 0;
                    if (armableCalc < armableThis) armableThis = armableCalc;
                }
                if (armableThis != int.MaxValue && armableThis > armableMax) armableMax = armableThis;
            }
            // 2026-06-02 BUG FIX: solo marcar como shell/armable si AL MENOS UNA MLA active/paused
            // tiene componentes cargados realmente. Si ninguna los tiene, NO guardamos nada — la UI
            // muestra el StockUnidades normal del producto en lugar de "0 (armable)".
            // Antes este metodo guardaba result[prodId] = 0 siempre, tapando el stock real del
            // producto fisico (caso D400/D401: tenian 730/543 unidades pero la UI decia "0 armable").
            if (tieneAlgunaCompReal)
            {
                result[prodGroup.Key] = armableMax;
            }
        }
        return result;
    }

    // "F1" → "F", "C8733NEG" → "C", "PAL50COLOR" → "PAL"
    private static string SkuLetras(string? sku)
    {
        if (string.IsNullOrEmpty(sku)) return "";
        var i = 0;
        while (i < sku.Length && !char.IsDigit(sku[i])) i++;
        return sku.Substring(0, i).ToUpperInvariant();
    }

    // "F1" → 1, "F11" → 11, "C8733NEG" → 8733, "ABC" → 0
    private static int SkuNumero(string? sku)
    {
        if (string.IsNullOrEmpty(sku)) return 0;
        var i = 0;
        while (i < sku.Length && !char.IsDigit(sku[i])) i++;
        var start = i;
        while (i < sku.Length && char.IsDigit(sku[i])) i++;
        if (i == start) return 0;
        return int.TryParse(sku.AsSpan(start, i - start), out var n) ? n : 0;
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> GetById(int id)
    {
        var p = await _db.CafeProductos.Include(x => x.OemNav).Include(x => x.MarcaNav).Include(x => x.Packs).FirstOrDefaultAsync(x => x.Id == id);
        if (p is null) return NotFound(new { error = "Producto no encontrado" });
        return Ok(Map(p));
    }

    /// <summary>
    /// Preview de sincronizacion a MeLi: lista todas las publicaciones vinculadas a este cafe,
    /// con el stock+precio actual en MeLi vs el que se va a pushear.
    /// </summary>
    public record StockInfinitoRequest(bool Activo);

    /// <summary>2026-12-17: prende o apaga el "∞". Lo usan oficina y Depósito. Queda anotado quién y cuándo
    /// (auditoría) y republica en MeLi todas las publicaciones que llevan este producto.</summary>
    [HttpPut("{id:int}/stock-infinito")]
    public async Task<IActionResult> PonerStockInfinito(int id, [FromBody] StockInfinitoRequest req, [FromServices] AuditLogService audit)
    {
        var p = await _db.CafeProductos.FindAsync(id);
        if (p is null) return NotFound(new { error = "Producto no encontrado" });
        if (p.Categoria == "CAFE") return BadRequest(new { error = "El ∞ es para mercadería que te consigue un proveedor, no para el café" });
        if (p.StockInfinito != req.Activo)
        {
            p.StockInfinito = req.Activo;
            p.UpdatedAt = DateTime.UtcNow;
            p.StockChangedAt = DateTime.UtcNow;   // si el envío falla, el respaldo lo reintenta
            await _db.SaveChangesAsync();
            await audit.LogAsync("CafeProducto", id.ToString(), req.Activo ? "INFINITO_ON" : "INFINITO_OFF",
                $"{p.Sku} {p.Nombre}: stock infinito {(req.Activo ? "prendido" : "apagado")} (stock real {Math.Max(0, p.StockUnidades)})",
                User?.Identity?.Name ?? User?.FindFirst("name")?.Value);
            FireAndForgetPushMeli(id);
        }
        return Ok(new { stockInfinito = p.StockInfinito });
    }

    [HttpGet("{id:int}/meli-preview")]
    public async Task<IActionResult> MeliPreview(int id)
    {
        var cafe = await _db.CafeProductos.FirstOrDefaultAsync(p => p.Id == id);
        if (cafe is null) return NotFound(new { error = "Cafe no encontrado" });
        var settings = await _db.CafeSettings.FindAsync(1) ?? new Models.CafeSetting { Id = 1 };

        var items = await _db.MeliItems
            .Include(i => i.MeliAccount)
            .Where(i => i.CafeProductoId == id && i.Status == "active")
            .OrderBy(i => i.CafeFormato).ThenBy(i => i.MeliItemId)
            .ToListAsync();

        var listaKg = cafe.Pvp1 ?? cafe.Pvp2 ?? cafe.PrecioPorKg ?? 0m;
        var rows = items.Select(it =>
        {
            var formato = string.IsNullOrEmpty(it.CafeFormato) ? "1KG" : it.CafeFormato;
            decimal precioSinIva = formato switch
            {
                "1KG" => listaKg,
                "MEDIO" => Math.Round(listaKg / 2m + settings.CostoFraccionamiento, 2, MidpointRounding.AwayFromZero),
                "CUARTO" => Math.Round(listaKg / 4m + settings.CostoFraccionamiento, 2, MidpointRounding.AwayFromZero),
                _ => listaKg
            };
            decimal precioConIva = cafe.IvaPct > 0
                ? Math.Round(precioSinIva * (1m + cafe.IvaPct / 100m), 2, MidpointRounding.AwayFromZero)
                : precioSinIva;
            int gramosPorUnidad = formato switch { "MEDIO" => 500, "CUARTO" => 250, _ => 1000 };
            int stockNuevo = (int)Math.Floor(cafe.StockGramos / gramosPorUnidad);

            bool esFull = string.Equals(it.LogisticType, "fulfillment", StringComparison.OrdinalIgnoreCase);
            return new
            {
                meliItemId = it.MeliItemId,
                title = it.Title,
                cuenta = it.MeliAccount != null ? it.MeliAccount.Nickname : "—",
                formato,
                logisticType = it.LogisticType,
                esFull,
                skuMeli = it.Sku,
                stockMeli = it.AvailableQuantity,
                stockNuevo,
                stockDelta = stockNuevo - it.AvailableQuantity,
                precioMeli = it.Price,
                precioNuevo = precioConIva,
                precioDelta = precioConIva - it.Price,
                cambia = stockNuevo != it.AvailableQuantity || precioConIva != it.Price
            };
        }).ToList();

        return Ok(new
        {
            cafe = new { id = cafe.Id, sku = cafe.Sku, nombre = cafe.Nombre, stockGramos = cafe.StockGramos, pvp1 = cafe.Pvp1, ivaPct = cafe.IvaPct },
            publicaciones = rows
        });
    }

    /// <summary>2026-06-15: Devuelve cuántas unidades del producto están "reservadas" por
    /// ventas MeLi pendientes de despacho (etiqueta no impresa en Flex / no retiradas en ME1).
    /// Usado por pantallas admin para mostrar el reservado al lado del stock actual.</summary>
    [HttpGet("{id:int}/reserva")]
    public async Task<IActionResult> GetReserva(int id, [FromServices] StockReservaService reservaService)
    {
        var unidades = await reservaService.GetReservaAsync(id);
        return Ok(new { productoId = id, reservado = unidades });
    }

    /// <summary>2026-06-15: Batch — devuelve reservas para varios productos a la vez.
    /// Usado en listados (tabla productos, carrito stock-masivo) para no hacer N requests.</summary>
    [HttpPost("reservas-batch")]
    public async Task<IActionResult> GetReservasBatch([FromBody] int[] ids, [FromServices] StockReservaService reservaService)
    {
        if (ids is null || ids.Length == 0) return Ok(new Dictionary<int, int>());
        var d = await reservaService.GetReservasAsync(ids);
        return Ok(d);
    }

    /// <summary>2026-06-15: Listado completo de reservas activas con detalle por orden MeLi.
    /// Útil para auditar las reservas contra el panel MeLi (saber qué órdenes específicas las causan).</summary>
    [HttpGet("reservas-detalle")]
    public async Task<IActionResult> GetReservasDetalle([FromQuery] int dias = 14,
        [FromServices] StockReservaService reservaService = null!)
    {
        var detalle = await reservaService.GetReservasDetalleAsync(dias);
        return Ok(detalle);
    }

    /// <summary>
    /// Consulta a MeLi el tipo de logistica (Full, drop_off, etc.) de cada publicacion vinculada al cafe
    /// y actualiza la columna LogisticType. Necesario para no pushear stock a publicaciones Full.
    /// </summary>
    [HttpPost("{id:int}/refresh-meli-logistic")]
    public async Task<IActionResult> RefreshMeliLogistic(int id, [FromServices] Api.Services.MeliAccountService accountService, [FromServices] IHttpClientFactory httpFactory)
    {
        var items = await _db.MeliItems
            .Include(i => i.MeliAccount)
            .Where(i => i.CafeProductoId == id && i.Status == "active")
            .ToListAsync();
        if (items.Count == 0) return Ok(new { updated = 0, items = new object[0] });

        int updated = 0;
        var details = new List<object>();
        foreach (var item in items)
        {
            try
            {
                if (item.MeliAccount is null) { details.Add(new { item.MeliItemId, error = "sin cuenta" }); continue; }
                var token = await accountService.GetValidTokenAsync(item.MeliAccount);
                if (token is null) { details.Add(new { item.MeliItemId, error = "sin token" }); continue; }

                var http = httpFactory.CreateClient();
                http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
                var url = $"https://api.mercadolibre.com/items/{item.MeliItemId}?attributes=shipping";
                var resp = await http.GetAsync(url);
                if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized || resp.StatusCode == System.Net.HttpStatusCode.Forbidden)
                {
                    var newTok = await accountService.GetValidTokenAsync(item.MeliAccount, forceRefresh: true);
                    if (newTok is not null)
                    {
                        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", newTok);
                        resp = await http.GetAsync(url);
                    }
                }
                if (!resp.IsSuccessStatusCode) { details.Add(new { item.MeliItemId, error = $"http {(int)resp.StatusCode}" }); continue; }

                var body = await resp.Content.ReadAsStringAsync();
                var doc = System.Text.Json.JsonDocument.Parse(body).RootElement;
                string? logistic = null;
                if (doc.TryGetProperty("shipping", out var sh) && sh.ValueKind == System.Text.Json.JsonValueKind.Object)
                {
                    if (sh.TryGetProperty("logistic_type", out var lt) && lt.ValueKind == System.Text.Json.JsonValueKind.String)
                        logistic = lt.GetString();
                }
                item.CambiarLogistica(logistic);
                item.UpdatedAt = DateTime.UtcNow;
                updated++;
                details.Add(new { item.MeliItemId, logistic });
            }
            catch (Exception ex)
            {
                details.Add(new { item.MeliItemId, error = ex.Message });
            }
        }
        await _db.SaveChangesAsync();
        return Ok(new { updated, total = items.Count, items = details });
    }

    public record PushMeliRequest(List<int>? MeliItemIds, bool PushPrice = true, bool PushStock = true);

    public record RenameMeliSkuRequest(List<int>? MeliItemIds);

    /// <summary>
    /// Renombra el SKU en MeLi para las publicaciones vinculadas a este cafe, aplicando el SKU del cafe.
    /// Usa seller_custom_field + attributes[SELLER_SKU] para cubrir categorias viejas y nuevas.
    /// </summary>
    [HttpPost("{id:int}/rename-meli-sku")]
    public async Task<IActionResult> RenameMeliSku(int id, [FromBody] RenameMeliSkuRequest req,
        [FromServices] Api.Services.MeliAccountService accountService,
        [FromServices] IHttpClientFactory httpFactory)
    {
        var cafe = await _db.CafeProductos.FirstOrDefaultAsync(p => p.Id == id);
        if (cafe is null) return NotFound(new { error = "Cafe no encontrado" });
        if (string.IsNullOrWhiteSpace(cafe.Sku)) return BadRequest(new { error = "El cafe no tiene SKU cargado." });

        var newSku = cafe.Sku.Trim().ToUpperInvariant();
        // Si se pasan IDs puntuales, confiamos en esos (sirve tambien para publicaciones vinculadas
        // via componente, cuyo CafeProductoId es null). Si no, caemos al filtro por CafeProductoId directo.
        IQueryable<MeliItem> q;
        if (req.MeliItemIds is not null && req.MeliItemIds.Count > 0)
        {
            var ids = req.MeliItemIds;
            q = _db.MeliItems.Include(i => i.MeliAccount).Where(i => ids.Contains(i.Id) && i.Status == "active");
        }
        else
        {
            q = _db.MeliItems.Include(i => i.MeliAccount).Where(i => i.CafeProductoId == id && i.Status == "active");
        }
        var items = await q.ToListAsync();

        int ok = 0;
        var details = new List<object>();
        foreach (var item in items)
        {
            try
            {
                if (item.MeliAccount is null) { details.Add(new { item.MeliItemId, success = false, message = "sin cuenta" }); continue; }
                if (string.Equals(item.Sku, newSku, StringComparison.OrdinalIgnoreCase))
                { details.Add(new { item.MeliItemId, success = true, message = "ya tenia el SKU correcto", oldSku = item.Sku, newSku }); ok++; continue; }
                var token = await accountService.GetValidTokenAsync(item.MeliAccount);
                if (token is null) { details.Add(new { item.MeliItemId, success = false, message = "sin token" }); continue; }

                var http = httpFactory.CreateClient();
                http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

                // Pushear ambos: seller_custom_field (legacy) + attributes[SELLER_SKU] (categorias nuevas).
                var payload = new
                {
                    seller_custom_field = newSku,
                    attributes = new[] { new { id = "SELLER_SKU", value_name = newSku } }
                };
                var json = System.Text.Json.JsonSerializer.Serialize(payload);
                var content = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json");
                var resp = await http.PutAsync($"https://api.mercadolibre.com/items/{item.MeliItemId}", content);
                if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized || resp.StatusCode == System.Net.HttpStatusCode.Forbidden)
                {
                    var newTok = await accountService.GetValidTokenAsync(item.MeliAccount, forceRefresh: true);
                    if (newTok is not null)
                    {
                        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", newTok);
                        content = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json");
                        resp = await http.PutAsync($"https://api.mercadolibre.com/items/{item.MeliItemId}", content);
                    }
                }
                if (!resp.IsSuccessStatusCode)
                {
                    var body = await resp.Content.ReadAsStringAsync();
                    details.Add(new { item.MeliItemId, success = false, message = $"http {(int)resp.StatusCode}: {body.Substring(0, Math.Min(body.Length, 200))}" });
                    continue;
                }
                var oldSku = item.Sku;
                item.Sku = newSku;
                item.UpdatedAt = DateTime.UtcNow;
                ok++;
                details.Add(new { item.MeliItemId, success = true, message = "renombrado", oldSku, newSku });
            }
            catch (Exception ex)
            {
                details.Add(new { item.MeliItemId, success = false, message = ex.Message });
            }
        }
        await _db.SaveChangesAsync();
        return Ok(new { total = items.Count, ok, newSku, results = details });
    }

    /// <summary>
    /// Pushea precio + stock a las publicaciones MeLi vinculadas al cafe.
    /// Si no se pasan IDs, pushea todas. Devuelve resultado por publicacion.
    /// </summary>
    [HttpPost("{id:int}/push-meli")]
    public async Task<IActionResult> PushMeli(int id, [FromBody] PushMeliRequest req, [FromServices] Api.Services.MeliItemService meliService)
    {
        if (!await _db.CafeProductos.AnyAsync(p => p.Id == id))
            return NotFound(new { error = "Cafe no encontrado" });

        var q = _db.MeliItems.Where(i => i.CafeProductoId == id && i.Status == "active");
        if (req.MeliItemIds is not null && req.MeliItemIds.Count > 0)
        {
            var ids = req.MeliItemIds;
            q = q.Where(i => ids.Contains(i.Id));
        }
        var items = await q.ToListAsync();

        var results = new List<object>();
        foreach (var it in items)
        {
            try
            {
                var r = await meliService.PushFromProductAsync(it.Id, req.PushPrice, req.PushStock);
                results.Add(new { meliItemId = it.MeliItemId, success = r.Success, message = r.Message, pushedPrice = r.PushedPrice, pushedStock = r.PushedStock });
            }
            catch (Exception ex)
            {
                results.Add(new { meliItemId = it.MeliItemId, success = false, message = ex.Message, pushedPrice = (decimal?)null, pushedStock = (int?)null });
            }
        }
        return Ok(new { total = items.Count, ok = results.Count(r => (bool)r.GetType().GetProperty("success")!.GetValue(r)!), results });
    }

    [HttpGet("{id:int}/historial-precios")]
    public async Task<IActionResult> HistorialPrecios(int id)
    {
        if (!await _db.CafeProductos.AnyAsync(p => p.Id == id))
            return NotFound(new { error = "Producto no encontrado" });

        var rows = await _db.CafeHistorialPrecios
            .Where(h => h.ProductoId == id)
            .OrderByDescending(h => h.ChangedAt)
            .Select(h => new CafeHistorialPrecioDto(
                h.Id,
                h.Pvp1Anterior, h.Pvp2Anterior, h.CostoAnterior, h.IvaPctAnterior,
                h.Pvp1Nuevo, h.Pvp2Nuevo, h.CostoNuevo, h.IvaPctNuevo,
                h.ChangedAt, h.ChangedBy, h.Motivo))
            .ToListAsync();

        return Ok(rows);
    }

    /// <summary>2026-11-17: "Sumar tapas" en Nueva venta: pares vaso → tapa (solo tapas activas).</summary>
    [HttpGet("tapas")]
    public async Task<IActionResult> Tapas()
    {
        var pares = await (
            from pt in _db.CafeProductoTapas.AsNoTracking()
            join t in _db.CafeProductos.AsNoTracking() on pt.TapaProductoId equals t.Id
            where t.IsActive
            select new { pt.VasoProductoId, pt.TapaProductoId }).ToListAsync();
        return Ok(pares);
    }

    /// <summary>2026-11-06: "Última venta dd/MM/yyyy · hace N días (cliente)" debajo del botón
    /// Ver historial. Una sola consulta para toda la lista: la venta (no anulada) más nueva de cada producto.</summary>
    [HttpGet("ultimas-ventas")]
    public async Task<IActionResult> UltimasVentas()
    {
        // Ventas nuestras: la más nueva no anulada de cada producto (fecha de la venta + hora de carga).
        var sistema = await _db.Database.SqlQueryRaw<UltimaVentaFila>(@"
            SELECT ProductoId, Fecha, Cuando, Cliente, CAST(NULL AS bigint) AS MeliOrderId FROM (
                SELECT vi.ProductoId AS ProductoId, v.Fecha AS Fecha, DATEADD(hour, -3, v.CreatedAt) AS Cuando,
                       COALESCE(v.ClienteNombreSnapshot, v.ClienteRazonSocialSnapshot) AS Cliente,
                       ROW_NUMBER() OVER (PARTITION BY vi.ProductoId ORDER BY v.Fecha DESC, v.Id DESC) AS rn
                FROM Cafe_VentaItems vi
                JOIN Cafe_Ventas v ON v.Id = vi.VentaId
                WHERE vi.ProductoId IS NOT NULL AND v.Estado <> 'anulado'
            ) x WHERE rn = 1").ToListAsync();

        // MeLi: el último descuento de stock por venta de MeLi ("Orden MeLi #NNN · ...") y de ahí
        // el comprador y la fecha de la orden (MeliOrders.DateCreated ya está en hora argentina).
        var meli = await _db.Database.SqlQueryRaw<UltimaVentaFila>(@"
            SELECT x.ProductoId AS ProductoId,
                   CAST(COALESCE(o.DateCreated, DATEADD(hour, -3, x.CreatedAt)) AS date) AS Fecha,
                   COALESCE(o.DateCreated, DATEADD(hour, -3, x.CreatedAt)) AS Cuando,
                   o.BuyerNickname AS Cliente, x.OrderId AS MeliOrderId
            FROM (
                SELECT m.ProductoId, m.CreatedAt,
                       TRY_CAST(SUBSTRING(m.Comentario, 13, CHARINDEX(' ', m.Comentario + ' ', 13) - 13) AS bigint) AS OrderId,
                       ROW_NUMBER() OVER (PARTITION BY m.ProductoId ORDER BY m.Id DESC) AS rn
                FROM Stock_Movimientos m
                WHERE m.TipoMov LIKE 'VENTA_MELI%' AND m.Reverted = 0 AND m.Comentario LIKE 'Orden MeLi #%'
            ) x
            OUTER APPLY (SELECT TOP 1 mo.DateCreated, mo.BuyerNickname FROM MeliOrders mo WHERE mo.MeliOrderId = x.OrderId) o
            WHERE x.rn = 1").ToListAsync();

        var porProducto = sistema.ToDictionary(f => f.ProductoId);
        foreach (var m in meli)
        {
            // Gana la más nueva. Las nuestras se comparan por la fecha de la venta y, si es el mismo día, por la hora.
            if (!porProducto.TryGetValue(m.ProductoId, out var s0)
                || m.Fecha.Date > s0.Fecha.Date
                || (m.Fecha.Date == s0.Fecha.Date && m.Cuando > s0.Cuando))
                porProducto[m.ProductoId] = m;
        }
        return Ok(porProducto.Values.Select(f => new CafeProductoUltimaVentaDto(
            f.ProductoId, f.Fecha, f.Cliente, f.MeliOrderId is null ? "SISTEMA" : "MELI", f.MeliOrderId)).ToList());
    }

    public class UltimaVentaFila
    {
        public int ProductoId { get; set; }
        public DateTime Fecha { get; set; }
        public DateTime Cuando { get; set; }
        public string? Cliente { get; set; }
        public long? MeliOrderId { get; set; }
    }

    /// <summary>2026-11-06: botón "Ver historial" del listado. Tres pestañas:
    /// ventas = renglones de ventas nuestras (sin anuladas), con el VentaId para el ojito del PDF;
    /// entradas = stock sumado + cambios de costo (hoy no se anota proveedor ni factura por producto);
    /// movimientos = todo Stock_Movimientos (ventas nuestras y MeLi, conteos, ajustes, devoluciones).
    /// Fechas de stock/costo en UTC (la pantalla las pasa a hora argentina).</summary>
    [HttpGet("{id:int}/historial")]
    public async Task<IActionResult> Historial(int id, [FromQuery] string tipo = "ventas",
        [FromQuery] int skip = 0, [FromQuery] int take = 30)
    {
        if (!await _db.CafeProductos.AnyAsync(p => p.Id == id))
            return NotFound(new { error = "Producto no encontrado" });
        skip = Math.Max(0, skip);
        take = Math.Clamp(take, 1, 200);

        switch ((tipo ?? "").Trim().ToLowerInvariant())
        {
            case "ventas":
            {
                var q = _db.CafeVentaItems
                    .Where(i => i.ProductoId == id && i.VentaNav!.Estado != "anulado");
                var filas = await q
                    .OrderByDescending(i => i.VentaNav!.Fecha).ThenByDescending(i => i.VentaId)
                    .Skip(skip).Take(take)
                    .Select(i => new CafeProductoHistVentaDto(
                        i.VentaId, i.VentaNav!.Fecha,
                        i.VentaNav.ClienteNombreSnapshot ?? i.VentaNav.ClienteRazonSocialSnapshot,
                        i.Cantidad, i.PrecioUnitario,
                        i.VentaNav.TipoComprobante, i.VentaNav.Numero, i.Formato))
                    .ToListAsync();
                string? resumen = null;
                if (skip == 0)
                {
                    var desde = DateTime.UtcNow.AddHours(-3).Date.AddDays(-90);
                    var ult = q.Where(i => i.VentaNav!.Fecha >= desde);
                    var nVentas = await ult.Select(i => i.VentaId).Distinct().CountAsync();
                    var nClientes = await ult.Where(i => i.VentaNav!.ClienteId != null)
                        .Select(i => i.VentaNav!.ClienteId).Distinct().CountAsync();
                    var meli = await _db.StockMovimientos.CountAsync(m => m.ProductoId == id
                        && m.TipoMov.StartsWith("VENTA_MELI") && m.CreatedAt >= desde.AddHours(3));
                    resumen = $"Últimos 3 meses: {nVentas} venta{(nVentas == 1 ? "" : "s")} · {nClientes} cliente{(nClientes == 1 ? "" : "s")}"
                        + (meli > 0 ? $" · además {meli} por MercadoLibre (en Movimientos)" : "");
                }
                return Ok(new { items = filas, hayMas = filas.Count == take, resumen });
            }
            case "entradas":
            {
                // Se traen skip+take de cada lado, se mezclan por fecha y se corta la página.
                var n = skip + take;
                var entradas = await _db.StockMovimientos
                    .Where(m => m.ProductoId == id && m.TipoMov == "SUMA")
                    .OrderByDescending(m => m.CreatedAt).Take(n)
                    .Select(m => new CafeProductoHistEntradaDto(m.CreatedAt, "ENTRADA",
                        m.StockDespues - m.StockAntes, null, null,
                        m.OperadorNombreSnap, m.Comentario, m.DepositoNombreSnap))
                    .ToListAsync();
                var costos = await _db.CafeHistorialPrecios
                    .Where(h => h.ProductoId == id && h.CostoNuevo != null && h.CostoAnterior != h.CostoNuevo)
                    .OrderByDescending(h => h.ChangedAt).Take(n)
                    .Select(h => new CafeProductoHistEntradaDto(h.ChangedAt, "COSTO",
                        null, h.CostoAnterior, h.CostoNuevo, h.ChangedBy, h.Motivo, null))
                    .ToListAsync();
                var todas = entradas.Concat(costos).OrderByDescending(x => x.FechaUtc).ToList();
                var pagina = todas.Skip(skip).Take(take).ToList();
                return Ok(new { items = pagina, hayMas = todas.Count > skip + take || entradas.Count == n || costos.Count == n, resumen = (string?)null });
            }
            case "movimientos":
            {
                var filas = await _db.StockMovimientos
                    .Where(m => m.ProductoId == id)
                    .OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id)
                    .Skip(skip).Take(take)
                    .Select(m => new CafeProductoHistMovDto(m.CreatedAt, m.TipoMov,
                        m.StockDespues - m.StockAntes, m.StockDespues,
                        m.OperadorNombreSnap, m.Comentario, m.DepositoNombreSnap, m.Reverted))
                    .ToListAsync();
                return Ok(new { items = filas, hayMas = filas.Count == take, resumen = (string?)null });
            }
            default:
                return BadRequest(new { error = "tipo debe ser ventas, entradas o movimientos" });
        }
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateCafeProductoRequest req,
        [FromServices] Api.Services.CafeStockLogger stockLogger)
    {
        if (string.IsNullOrWhiteSpace(req.Nombre))
            return BadRequest(new { error = "El nombre es obligatorio" });
        if (req.Costo < 0) return BadRequest(new { error = "El costo no puede ser negativo" });
        var cat = NormCat(req.Categoria);

        // OTROS exige PVP cargado a mano. Acepta cualquiera de los dos modelos:
        //   - Legacy: Pvp2
        //   - Nuevo (2026-05): PrecioOtro
        if (cat == "OTROS"
            && (!req.Pvp2.HasValue || req.Pvp2.Value <= 0)
            && (!req.PrecioOtro.HasValue || req.PrecioOtro.Value <= 0))
            return BadRequest(new { error = "Para productos OTROS el PVP es obligatorio" });

        // Resolver MarcaId: si vino MarcaId valido, lo uso. Si no, intento crear marca al vuelo desde el string Marca.
        var (marcaId, marcaNombre) = await ResolveMarcaAsync(req.MarcaId, req.Marca);

        var p = new CafeProducto
        {
            Sku = string.IsNullOrWhiteSpace(req.Sku) ? null : req.Sku.Trim().ToUpperInvariant(),
            Barcode = string.IsNullOrWhiteSpace(req.Barcode) ? null : req.Barcode.Trim(),
            Nombre = req.Nombre.Trim(),
            Categoria = cat,
            Marca = marcaNombre,
            MarcaId = marcaId,
            Costo = req.Costo,
            PrecioPorKg = req.PrecioPorKg,
            // 2026-11-04: en OTROS, Pvp1/Pvp2 son espejo de PrecioBar/PrecioOtro (no se ven en la ficha).
            // "Crear similar" los copiaba del producto base y quedaban precios viejos escondidos (B90X120).
            Pvp1 = cat == "OTROS" && (req.PrecioBar ?? req.PrecioOtro) is > 0 ? (req.PrecioBar ?? req.PrecioOtro) : req.Pvp1,
            Pvp2 = cat == "OTROS" && req.PrecioOtro is > 0 ? req.PrecioOtro : req.Pvp2,
            BarPctSobreCosto = cat == "OTROS" ? req.BarPctSobreCosto : null,
            // Modelo NUEVO de precios (solo OTROS, en CAFE quedan null):
            PrecioOtro = cat == "OTROS" ? req.PrecioOtro : null,
            PrecioBar = cat == "OTROS" ? req.PrecioBar : null,
            SinPrecioBar = cat == "OTROS" && req.SinPrecioBar,
            // 2026-09-29: solo café.
            Tercerizado = cat == "CAFE" && req.Tercerizado,
            PrecioMedioKg = cat == "CAFE" && req.PrecioMedioKg > 0 ? req.PrecioMedioKg : null,
            PrecioCuartoKg = cat == "CAFE" && req.PrecioCuartoKg > 0 ? req.PrecioCuartoKg : null,
            MoliendaFija = cat == "CAFE" ? LimpiarFijo(req.MoliendaFija) : null,
            EnvaseFijo = cat == "CAFE" ? LimpiarFijo(req.EnvaseFijo) : null,
            // 2026-11-18: medidas y peso (cualquier categoría). <= 0 se guarda vacío.
            UnidadAltoCm = Medida(req.UnidadAltoCm),
            UnidadAnchoCm = Medida(req.UnidadAnchoCm),
            UnidadLargoCm = Medida(req.UnidadLargoCm),
            UnidadPesoG = Medida(req.UnidadPesoG),
            BultoLargoCm = Medida(req.BultoLargoCm),
            BultoAnchoCm = Medida(req.BultoAnchoCm),
            BultoAltoCm = Medida(req.BultoAltoCm),
            BultoPesoKg = Medida(req.BultoPesoKg),
            Encastrable = req.Encastrable,
            PrecioBulto = cat == "OTROS" ? req.PrecioBulto : null,
            PrecioBultoOtro = cat == "OTROS" ? req.PrecioBultoOtro : null,
            // 2026-07-07: formato por defecto al vender. "UNIT"/vacio = Suelto (se guarda null).
            FormatoPorDefecto = cat == "OTROS" && !string.IsNullOrWhiteSpace(req.FormatoPorDefecto)
                && req.FormatoPorDefecto != "UNIT" ? req.FormatoPorDefecto : null,
            UxB = cat == "OTROS" ? req.UxB : null,
            OemId = cat == "OTROS" ? req.OemId : null,
            StockGramos = Math.Max(0m, req.StockGramos ?? 0m),
            StockUnidades = Math.Max(0, req.StockUnidades ?? 0),
            StockMinimoMeLi = req.StockMinimoMeLi.HasValue && req.StockMinimoMeLi.Value >= 0
                ? req.StockMinimoMeLi.Value : (int?)null,
            // 2026-09-02: stock ideal (para armar pedidos). No dispara push a MeLi: es interno.
            StockIdeal = req.StockIdeal.HasValue && req.StockIdeal.Value >= 0
                ? req.StockIdeal.Value : (int?)null,
            StockPiso = req.StockPiso.HasValue && req.StockPiso.Value >= 0
                ? req.StockPiso.Value : (int?)null,
            Notas = string.IsNullOrWhiteSpace(req.Notas) ? null : req.Notas.Trim(),
            IvaPct = NormalizeIva(req.IvaPct),
            // 2026-09-07: costo en dolares de referencia. No participa de ningun calculo:
            // el Costo en pesos de arriba sigue siendo el unico que usa el sistema.
            CostoUsd = req.CostoUsd.HasValue && req.CostoUsd.Value > 0 ? req.CostoUsd.Value : null,
            CostoUsdCotizacion = req.CostoUsd.HasValue && req.CostoUsd.Value > 0
                && req.CostoUsdCotizacion.HasValue && req.CostoUsdCotizacion.Value > 0
                ? req.CostoUsdCotizacion.Value : null,
            CostoUsdFecha = req.CostoUsd.HasValue && req.CostoUsd.Value > 0
                ? ViajesAutoService.HoyAr() : null,
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        };
        _db.CafeProductos.Add(p);
        await _db.SaveChangesAsync();
        if (cat == "OTROS" && req.Packs is { Count: > 0 })
        {
            foreach (var pk in req.Packs)
            {
                if (pk.Cantidad <= 0 || string.IsNullOrWhiteSpace(pk.Nombre)) continue;
                _db.CafeProductoPacks.Add(new CafeProductoPack
                {
                    ProductoId = p.Id,
                    Cantidad = pk.Cantidad,
                    Nombre = pk.Nombre.Trim(),
                    PrecioOverride = pk.PrecioOverride,
                    SortOrder = pk.SortOrder,
                    ConEstuche = pk.ConEstuche,
                    IsActive = true,
                    CreatedAt = DateTime.UtcNow
                });
            }
            await _db.SaveChangesAsync();
        }
        // 2026-11-04: si el producto nace con stock, anotarlo tambien en el deposito principal
        // (de ahi lo toma MeLi) y dejar el movimiento en el historial. Antes solo quedaba en la ficha
        // y el deposito 9 de Abril arrancaba vacio (B90X120: ficha 2900, deposito nada).
        if (p.StockUnidades > 0 || p.StockGramos > 0)
        {
            var depDefault = await _db.CafeDepositos
                .Where(d => d.IsDefault && d.IsActive).OrderBy(d => d.Id)
                .Select(d => (int?)d.Id).FirstOrDefaultAsync();
            depDefault ??= await _db.CafeDepositos.OrderBy(d => d.Id).Select(d => (int?)d.Id).FirstOrDefaultAsync();
            if (depDefault.HasValue)
            {
                _db.CafeStockPorDeposito.Add(new CafeStockPorDeposito
                {
                    ProductoId = p.Id, DepositoId = depDefault.Value,
                    StockUnidades = p.StockUnidades, StockGramos = p.StockGramos,
                    UpdatedAt = DateTime.UtcNow
                });
                p.StockChangedAt = DateTime.UtcNow;
                await _db.SaveChangesAsync();
            }
            if (p.StockUnidades > 0)
            {
                var op = HttpContext.Request.Headers["X-Operator-Name"].ToString();
                await stockLogger.LogAsync(
                    productoId: p.Id,
                    tipoMov: "AJUSTE_ADMIN",
                    stockAntes: 0,
                    stockDespues: p.StockUnidades,
                    operadorNombre: string.IsNullOrWhiteSpace(op) ? (User?.Identity?.Name ?? "Sistema") : op,
                    comentario: "Stock inicial al crear el producto",
                    saveChanges: true);
            }
        }
        var saved = await _db.CafeProductos.Include(x => x.OemNav).Include(x => x.MarcaNav).Include(x => x.Packs).FirstAsync(x => x.Id == p.Id);
        return Ok(Map(saved));
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, [FromBody] UpdateCafeProductoRequest req,
        [FromServices] Api.Services.CafeStockLogger stockLogger)
    {
        var p = await _db.CafeProductos.FindAsync(id);
        if (p is null) return NotFound(new { error = "Producto no encontrado" });

        // Snapshot de los valores ANTERIORES para grabar historial si cambian.
        var oldPvp1 = p.Pvp1; var oldPvp2 = p.Pvp2; var oldCosto = p.Costo; var oldIva = p.IvaPct;
        // 2026-05-30: snapshot de precio (PrecioOtro) e IVA para detectar cambio y disparar push.
        var oldPrecioOtro = p.PrecioOtro;
        // 2026-06-15: snapshot de stock para generar movimiento AJUSTE_ADMIN si cambia.
        // Antes este endpoint editaba el stock SIN dejar huella en Stock_Movimientos,
        // causando agujeros en el historial (ej: C2144ROJ — saltó de 66 a 90 sin movimiento).
        var oldStockUnidades = p.StockUnidades;
        var oldStockGramos = p.StockGramos;
        if (req.Nombre is not null)
        {
            if (string.IsNullOrWhiteSpace(req.Nombre)) return BadRequest(new { error = "El nombre no puede ser vacio" });
            p.Nombre = req.Nombre.Trim();
        }
        if (req.Sku is not null) p.Sku = string.IsNullOrWhiteSpace(req.Sku) ? null : req.Sku.Trim().ToUpperInvariant();
        if (req.Barcode is not null) p.Barcode = string.IsNullOrWhiteSpace(req.Barcode) ? null : req.Barcode.Trim();
        if (req.Categoria is not null) p.Categoria = NormCat(req.Categoria);
        // Marca: si viene MarcaId (incluyendo 0/null+ClearMarcaId), lo aplico. El string Marca queda
        // sincronizado con el nombre de la marca correspondiente, o null si se desvinculo.
        if (req.MarcaId.HasValue && req.MarcaId.Value > 0)
        {
            var (mid, mnombre) = await ResolveMarcaAsync(req.MarcaId, null);
            p.MarcaId = mid;
            p.Marca = mnombre;
        }
        else if (req.ClearMarcaId)
        {
            p.MarcaId = null;
            p.Marca = null;
        }
        else if (req.Marca is not null)
        {
            // Compatibilidad: si solo viene el texto, intento crear/matchear marca por nombre.
            var (mid, mnombre) = await ResolveMarcaAsync(null, req.Marca);
            p.MarcaId = mid;
            p.Marca = mnombre;
        }
        if (req.Costo.HasValue)
        {
            if (req.Costo.Value < 0) return BadRequest(new { error = "El costo no puede ser negativo" });
            p.Costo = req.Costo.Value;
        }
        if (req.PrecioPorKg.HasValue) p.PrecioPorKg = req.PrecioPorKg.Value;
        if (req.Pvp1.HasValue) p.Pvp1 = req.Pvp1.Value;
        if (req.Pvp2.HasValue) p.Pvp2 = req.Pvp2.Value;
        if (req.BarPctSobreCosto.HasValue) p.BarPctSobreCosto = req.BarPctSobreCosto.Value;
        else if (req.ClearBarPctSobreCosto) p.BarPctSobreCosto = null;
        // Modelo NUEVO de precios (solo OTROS):
        if (req.PrecioOtro.HasValue) p.PrecioOtro = req.PrecioOtro.Value;
        else if (req.ClearPrecioOtro) p.PrecioOtro = null;
        if (req.PrecioBar.HasValue) p.PrecioBar = req.PrecioBar.Value;
        else if (req.ClearPrecioBar) p.PrecioBar = null;
        // 2026-06-10: flag explicito "sin precio diferenciado BAR" (todos pagan PrecioOtro)
        if (req.SinPrecioBar.HasValue) p.SinPrecioBar = req.SinPrecioBar.Value;
        // 2026-09-29: café tercerizado + precio propio de ½ y ¼ kg.
        if (req.Tercerizado.HasValue) p.Tercerizado = req.Tercerizado.Value;
        if (req.PrecioMedioKg > 0) p.PrecioMedioKg = req.PrecioMedioKg;
        else if (req.ClearPrecioMedioKg) p.PrecioMedioKg = null;
        if (req.PrecioCuartoKg > 0) p.PrecioCuartoKg = req.PrecioCuartoKg;
        else if (req.ClearPrecioCuartoKg) p.PrecioCuartoKg = null;
        // 2026-09-29: molienda/envase fijos. En el update SIEMPRE vienen (vacío = se eligen en la venta).
        if (req.MoliendaFija is not null) p.MoliendaFija = LimpiarFijo(req.MoliendaFija);
        if (req.EnvaseFijo is not null) p.EnvaseFijo = LimpiarFijo(req.EnvaseFijo);
        // 2026-11-18: medidas y peso. Solo la ficha de Productos las manda (MedidasEnviadas).
        if (req.MedidasEnviadas)
        {
            p.UnidadAltoCm = Medida(req.UnidadAltoCm);
            p.UnidadAnchoCm = Medida(req.UnidadAnchoCm);
            p.UnidadLargoCm = Medida(req.UnidadLargoCm);
            p.UnidadPesoG = Medida(req.UnidadPesoG);
            p.BultoLargoCm = Medida(req.BultoLargoCm);
            p.BultoAnchoCm = Medida(req.BultoAnchoCm);
            p.BultoAltoCm = Medida(req.BultoAltoCm);
            p.BultoPesoKg = Medida(req.BultoPesoKg);
            p.Encastrable = req.Encastrable;
        }
        if (req.PrecioBulto.HasValue) p.PrecioBulto = req.PrecioBulto.Value;
        else if (req.ClearPrecioBulto) p.PrecioBulto = null;
        if (req.PrecioBultoOtro.HasValue) p.PrecioBultoOtro = req.PrecioBultoOtro.Value;
        else if (req.ClearPrecioBultoOtro) p.PrecioBultoOtro = null;
        // 2026-07-07: formato por defecto al vender. ClearFormatoPorDefecto → Suelto (null);
        // si trae un valor no vacio ni "UNIT" se guarda; sino no se toca.
        if (req.ClearFormatoPorDefecto) p.FormatoPorDefecto = null;
        else if (!string.IsNullOrWhiteSpace(req.FormatoPorDefecto))
            p.FormatoPorDefecto = req.FormatoPorDefecto == "UNIT" ? null : req.FormatoPorDefecto;
        // 2026-09-07: costo en DOLARES (solo referencia). Cada vez que se toca, se re-sella
        // con la cotizacion que el usuario tenia a la vista y la fecha argentina, para poder
        // mostrar despues "lo cargaste el X con el dolar a Y".
        if (req.ClearCostoUsd)
        {
            p.CostoUsd = null;
            p.CostoUsdCotizacion = null;
            p.CostoUsdFecha = null;
        }
        else if (req.CostoUsd.HasValue && req.CostoUsd.Value > 0)
        {
            p.CostoUsd = req.CostoUsd.Value;
            if (req.CostoUsdCotizacion.HasValue && req.CostoUsdCotizacion.Value > 0)
                p.CostoUsdCotizacion = req.CostoUsdCotizacion.Value;
            p.CostoUsdFecha = ViajesAutoService.HoyAr();
        }
        // Precios FUTUROS (cambio programado)
        if (req.FechaAplicaPreciosFuturos.HasValue) p.FechaAplicaPreciosFuturos = req.FechaAplicaPreciosFuturos.Value.Date;
        else if (req.ClearFechaAplicaPreciosFuturos) p.FechaAplicaPreciosFuturos = null;
        if (req.PrecioPorKgFuturo.HasValue) p.PrecioPorKgFuturo = req.PrecioPorKgFuturo.Value;
        else if (req.ClearPrecioPorKgFuturo) p.PrecioPorKgFuturo = null;
        if (req.PrecioBarFuturo.HasValue) p.PrecioBarFuturo = req.PrecioBarFuturo.Value;
        else if (req.ClearPrecioBarFuturo) p.PrecioBarFuturo = null;
        if (req.PrecioOtroFuturo.HasValue) p.PrecioOtroFuturo = req.PrecioOtroFuturo.Value;
        else if (req.ClearPrecioOtroFuturo) p.PrecioOtroFuturo = null;
        if (req.PrecioBultoFuturo.HasValue) p.PrecioBultoFuturo = req.PrecioBultoFuturo.Value;
        else if (req.ClearPrecioBultoFuturo) p.PrecioBultoFuturo = null;
        if (req.PrecioBultoOtroFuturo.HasValue) p.PrecioBultoOtroFuturo = req.PrecioBultoOtroFuturo.Value;
        else if (req.ClearPrecioBultoOtroFuturo) p.PrecioBultoOtroFuturo = null;
        if (req.UxB.HasValue) p.UxB = req.UxB.Value;
        else if (req.ClearUxB) p.UxB = null;
        if (req.OemId.HasValue) p.OemId = req.OemId.Value;
        else if (req.ClearOemId) p.OemId = null;
        var stockCambio = false;
        if (req.StockGramos.HasValue && req.StockGramos.Value != p.StockGramos)
        {
            p.StockGramos = Math.Max(0m, req.StockGramos.Value);
            stockCambio = true;
        }
        if (req.StockUnidades.HasValue && req.StockUnidades.Value != p.StockUnidades)
        {
            p.StockUnidades = Math.Max(0, req.StockUnidades.Value);
            stockCambio = true;
        }
        if (stockCambio) p.StockChangedAt = DateTime.UtcNow;
        // 2026-05-25: stock mínimo MeLi por producto. Si vino el flag clear → null. Si no, asignar el valor.
        // 2026-06-02 FIX: detectar cambio para disparar push event-driven. El stock efectivo
        // que MeLi recibe es (StockUnidades - StockMinimoMeLi), entonces si cambia StockMinimoMeLi
        // tambien hay que avisarle a MeLi. Antes no se hacia → C949NEG (entre otros) quedo paused
        // despues de bajar la reserva porque el push nunca se disparo.
        var oldStockMinimoMeLi = p.StockMinimoMeLi;
        if (req.ClearStockMinimoMeLi) p.StockMinimoMeLi = null;
        else if (req.StockMinimoMeLi.HasValue && req.StockMinimoMeLi.Value >= 0) p.StockMinimoMeLi = req.StockMinimoMeLi.Value;
        bool stockMinimoCambio = oldStockMinimoMeLi != p.StockMinimoMeLi;

        // 2026-09-02: stock ideal. Es SOLO interno (armar pedidos), no toca lo que ve MeLi,
        // asi que a proposito NO dispara stockCambio ni push.
        if (req.ClearStockIdeal) p.StockIdeal = null;
        else if (req.StockIdeal.HasValue && req.StockIdeal.Value >= 0) p.StockIdeal = req.StockIdeal.Value;
        if (req.ClearStockPiso) p.StockPiso = null;
        else if (req.StockPiso.HasValue && req.StockPiso.Value >= 0) p.StockPiso = req.StockPiso.Value;

        if (stockMinimoCambio)
        {
            stockCambio = true;
            p.StockChangedAt = DateTime.UtcNow;
        }
        // Si cambió el stock, sincronizar Cafe_StockPorDeposito (deposito principal)
        // para que la pantalla stock-masivo no quede desfasada.
        if (stockCambio)
        {
            var depDefault = await _db.CafeDepositos
                .Where(d => d.IsDefault && d.IsActive)
                .Select(d => (int?)d.Id).FirstOrDefaultAsync();
            depDefault ??= await _db.CafeDepositos.OrderBy(d => d.Id).Select(d => (int?)d.Id).FirstOrDefaultAsync();
            if (depDefault.HasValue)
            {
                var spd = await _db.CafeStockPorDeposito
                    .FirstOrDefaultAsync(s => s.ProductoId == p.Id && s.DepositoId == depDefault.Value);
                if (spd is null)
                {
                    _db.CafeStockPorDeposito.Add(new CafeStockPorDeposito
                    {
                        ProductoId = p.Id, DepositoId = depDefault.Value,
                        StockUnidades = p.StockUnidades, StockGramos = p.StockGramos,
                        UpdatedAt = DateTime.UtcNow
                    });
                }
                else
                {
                    spd.StockUnidades = p.StockUnidades;
                    spd.StockGramos = p.StockGramos;
                    spd.UpdatedAt = DateTime.UtcNow;
                }
            }
        }
        // Si cambió el stock, disparar push event-driven a MeLi después del SaveChanges
        var dispararPush = stockCambio;
        if (req.Notas is not null) p.Notas = string.IsNullOrWhiteSpace(req.Notas) ? null : req.Notas.Trim();
        // 2026-11-12: desde acá solo se ACTIVA. Dar de baja va por POST {id}/baja, que además pausa
        // las publicaciones de MeLi (antes quedaban activas y se seguía vendiendo algo que no existe).
        if (req.IsActive == true) p.IsActive = true;
        if (req.IvaPct.HasValue) p.IvaPct = NormalizeIva(req.IvaPct);
        p.UpdatedAt = DateTime.UtcNow;

        // 2026-05-30: detectar cambio de PRECIO (PrecioOtro o IvaPct) y disparar push event-driven.
        // Marca PriceChangedAt para que el background service también lo procese si el push inline falla.
        bool precioOtroOIvaCambio = (oldPrecioOtro ?? -1m) != (p.PrecioOtro ?? -1m) || oldIva != p.IvaPct;
        // 2026-07-13: el precio con OBJETIVO de ganancia depende del COSTO. Si cambia el costo, hay que
        // recalcular el precio de las publicaciones con objetivo para mantener el %. Antes solo se disparaba
        // por cambio de PrecioOtro/IVA → cambiar el costo dejaba el precio (y el margen) viejo. Para las
        // publicaciones SIN objetivo el precio base no depende del costo, así que el push recalcula lo mismo (inocuo).
        bool costoCambio = oldCosto != p.Costo;
        if (precioOtroOIvaCambio || costoCambio) p.PriceChangedAt = DateTime.UtcNow;
        var dispararPushPrecio = precioOtroOIvaCambio || costoCambio;

        // Si algun precio cambio, grabar historial.
        bool precioCambio = oldPvp1 != p.Pvp1 || oldPvp2 != p.Pvp2 || oldCosto != p.Costo || oldIva != p.IvaPct;
        if (precioCambio)
        {
            _db.CafeHistorialPrecios.Add(new CafeHistorialPrecio
            {
                ProductoId = p.Id,
                Pvp1Anterior = oldPvp1, Pvp2Anterior = oldPvp2, CostoAnterior = oldCosto, IvaPctAnterior = oldIva,
                Pvp1Nuevo = p.Pvp1, Pvp2Nuevo = p.Pvp2, CostoNuevo = p.Costo, IvaPctNuevo = p.IvaPct,
                ChangedAt = DateTime.UtcNow,
                ChangedBy = User?.Identity?.Name ?? "Sistema"
            });
        }

        // Sincronizar packs si vinieron en el request (null = no tocar; lista vacia = borrar todos).
        if (req.Packs is not null)
        {
            var existentes = await _db.CafeProductoPacks.Where(x => x.ProductoId == p.Id).ToListAsync();
            var idsRecibidos = req.Packs.Where(x => x.Id.HasValue).Select(x => x.Id!.Value).ToHashSet();
            // Borrar los que ya no vienen
            foreach (var viejo in existentes.Where(x => !idsRecibidos.Contains(x.Id)).ToList())
            {
                _db.CafeProductoPacks.Remove(viejo);
            }
            // Crear / actualizar
            foreach (var pk in req.Packs)
            {
                if (pk.Cantidad <= 0 || string.IsNullOrWhiteSpace(pk.Nombre)) continue;
                if (pk.Id.HasValue)
                {
                    var existente = existentes.FirstOrDefault(x => x.Id == pk.Id.Value);
                    if (existente is null) continue;
                    existente.Cantidad = pk.Cantidad;
                    existente.Nombre = pk.Nombre.Trim();
                    existente.PrecioOverride = pk.PrecioOverride;
                    existente.SortOrder = pk.SortOrder;
                    existente.ConEstuche = pk.ConEstuche;
                }
                else
                {
                    _db.CafeProductoPacks.Add(new CafeProductoPack
                    {
                        ProductoId = p.Id,
                        Cantidad = pk.Cantidad,
                        Nombre = pk.Nombre.Trim(),
                        PrecioOverride = pk.PrecioOverride,
                        SortOrder = pk.SortOrder,
                        ConEstuche = pk.ConEstuche,
                        IsActive = true,
                        CreatedAt = DateTime.UtcNow
                    });
                }
            }
        }

        await _db.SaveChangesAsync();

        // 2026-06-15: si cambió el stock por edición manual desde la ficha,
        // dejar movimiento AJUSTE_ADMIN para que el historial quede completo.
        // (Antes este cambio se hacía sin loguear, causando saltos en el historial.)
        if (p.StockUnidades != oldStockUnidades)
        {
            var op = HttpContext.Request.Headers["X-Operator-Name"].ToString();
            await stockLogger.LogAsync(
                productoId: p.Id,
                tipoMov: "AJUSTE_ADMIN",
                stockAntes: oldStockUnidades,
                stockDespues: p.StockUnidades,
                operadorNombre: string.IsNullOrWhiteSpace(op) ? (User?.Identity?.Name ?? "Sistema") : op,
                comentario: "Edición manual desde ficha producto",
                saveChanges: true);
        }

        var saved = await _db.CafeProductos.Include(x => x.OemNav).Include(x => x.MarcaNav).Include(x => x.Packs).FirstAsync(x => x.Id == p.Id);
        // Si cambió el stock, disparar push a MeLi en background (respeta kill switches)
        if (dispararPush) FireAndForgetPushMeli(p.Id);
        // 2026-05-30: si cambió el precio (PrecioOtro o IvaPct), disparar push de PRECIO a las
        // publicaciones "claimed" (SyncPrecio=true). Las no-claimed se ignoran en silencio.
        if (dispararPushPrecio) FireAndForgetPushPrecioMeli(p.Id);
        return Ok(Map(saved));
    }

    /// <summary>Resuelve marca: si viene un MarcaId valido, lo busca. Si no y viene texto, lo busca/crea
    /// por nombre. Devuelve (MarcaId, NombreMarca) — null/null si no hay marca.</summary>
    private async Task<(int?, string?)> ResolveMarcaAsync(int? marcaId, string? marcaTexto)
    {
        if (marcaId.HasValue && marcaId.Value > 0)
        {
            var existing = await _db.CafeMarcas.FindAsync(marcaId.Value);
            if (existing is null) return (null, null);
            return (existing.Id, existing.Nombre);
        }
        if (string.IsNullOrWhiteSpace(marcaTexto)) return (null, null);
        var nombre = marcaTexto.Trim();
        var match = await _db.CafeMarcas.FirstOrDefaultAsync(m => m.Nombre == nombre);
        if (match is not null) return (match.Id, match.Nombre);
        // Crear al vuelo
        var nuevo = new CafeMarca { Nombre = nombre, IsActive = true, CreatedAt = DateTime.UtcNow };
        _db.CafeMarcas.Add(nuevo);
        await _db.SaveChangesAsync();
        return (nuevo.Id, nuevo.Nombre);
    }

    /// <summary>10/10/2026 — Convierte un producto suelto en COMPUESTO (ej. el tacho 1925 beige que estaba
    /// cargado entero → cesto C2144BEI + tapa C7000BEI). Productos y compuestos viven en tablas distintas,
    /// así que no se "transforma" el registro: se crea el compuesto con el MISMO SKU, nombre, categoría,
    /// marca, OEM y foto propia; sus publicaciones de MeLi pasan a descontar los componentes; y el
    /// suelto queda inactivo con el SKU "-SUELTO-VIEJO" (para que no choque). Las ventas viejas quedan
    /// con el suelto. Si tiene stock o es parte de otro armado, no deja: hay que resolverlo primero.</summary>
    public record ConvertirCompuestoItem(int ProductoId, int Cantidad);
    /// <summary>26/10/2026: EsCompuesto=false lo convierte en COMBO (pasa a la pantalla Combos) en vez de compuesto.
    /// 26/10/2026: StockPartes = stock FINAL de cada parte que el usuario repasó en la ventana. Con eso el armado
    /// se puede convertir aunque tenga stock: queda en 0 y las partes con lo que se cargó, todo en el mismo
    /// guardado (antes había que dejarlo en 0 a mano y MeLi pausaba la publicación en ese momento).</summary>
    public record ConvertirStockParte(int ProductoId, int Stock);
    public record ConvertirCompuestoRequest(List<ConvertirCompuestoItem> Items, bool EsCompuesto = true, List<ConvertirStockParte>? StockPartes = null);

    [HttpPost("{id:int}/convertir-compuesto")]
    public async Task<IActionResult> ConvertirEnCompuesto(int id, [FromBody] ConvertirCompuestoRequest req,
        [FromServices] AuditLogService audit)
    {
        var p = await _db.CafeProductos.FindAsync(id);
        if (p is null) return NotFound(new { error = "Producto no encontrado" });
        if (!p.IsActive) return BadRequest(new { error = "El producto está inactivo." });
        var sku = p.Sku?.Trim();
        if (string.IsNullOrWhiteSpace(sku)) return BadRequest(new { error = "El producto no tiene SKU: cargale uno antes de convertirlo." });

        var items = (req.Items ?? new()).Where(i => i.ProductoId > 0 && i.Cantidad > 0)
            .GroupBy(i => i.ProductoId).Select(g => new ConvertirCompuestoItem(g.Key, g.Sum(x => x.Cantidad))).ToList();
        if (items.Count == 0) return BadRequest(new { error = "Elegí al menos una parte." });
        if (items.Any(i => i.ProductoId == id)) return BadRequest(new { error = "El producto no puede ser parte de sí mismo." });
        var compIds = items.Select(i => i.ProductoId).ToList();
        var comps = await _db.CafeProductos.Where(x => compIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id);
        if (comps.Count != compIds.Count) return BadRequest(new { error = "Alguna de las partes no existe." });
        var inactiva = comps.Values.FirstOrDefault(x => !x.IsActive);
        if (inactiva is not null) return BadRequest(new { error = $"{inactiva.Sku ?? inactiva.Nombre} está inactivo." });

        if (await _db.CafeCombos.AnyAsync(c => c.Sku == sku))
            return BadRequest(new { error = $"Ya hay un combo o compuesto con el SKU {sku}." });
        // El stock PROPIO del armado se resuelve acá mismo (queda en 0 y las partes con lo que cargó el usuario).
        // El de Full está en el depósito de MeLi y no se puede mover desde acá: ese sí bloquea.
        var filasDep = await _db.CafeStockPorDeposito.Where(s => s.ProductoId == id)
            .Join(_db.CafeDepositos, s => s.DepositoId, d => d.Id, (s, d) => new { Fila = s, DepNombre = d.Nombre }).ToListAsync();
        var enFull = filasDep.Where(x => x.DepNombre == "Full MeLi").Sum(x => x.Fila.StockUnidades);
        if (enFull != 0)
            return BadRequest(new { error = $"Tiene {enFull} u. en Full de MercadoLibre: eso no se puede pasar a las partes desde acá." });
        if (p.StockGramos != 0)
            return BadRequest(new { error = "Tiene stock en kilos: dejalo en 0 antes de convertirlo." });
        var stockArmado = Math.Max(p.StockUnidades, filasDep.Sum(x => x.Fila.StockUnidades));
        var stockPartes = (req.StockPartes ?? new()).Where(s => compIds.Contains(s.ProductoId))
            .GroupBy(s => s.ProductoId).ToDictionary(g => g.Key, g => g.Last().Stock);
        if (stockPartes.Values.Any(v => v < 0)) return BadRequest(new { error = "El stock de una parte no puede ser negativo." });
        var enArmados = await _db.CafeComboItems.Where(ci => ci.ProductoId == id)
            .Select(ci => ci.ComboNav!.Sku ?? ci.ComboNav!.Nombre).Distinct().ToListAsync();
        if (enArmados.Count > 0)
            return BadRequest(new { error = $"Es parte de otros armados ({string.Join(", ", enArmados.Take(5))}). Sacalo de ahí primero." });

        // Todo se graba en UN solo SaveChanges al final: o pasa todo junto o no pasa nada.
        var foto = await _db.CafeProductoFotos.FirstOrDefaultAsync(f => f.CafeProductoId == id);
        var combo = new CafeCombo
        {
            Nombre = p.Nombre, Sku = sku, Marca = p.Marca, Categoria = p.Categoria,
            IsActive = true, CreatedAt = DateTime.UtcNow, EsCompuesto = req.EsCompuesto,
            OemId = req.EsCompuesto ? p.OemId : null, MultiplicadorOem = req.EsCompuesto && p.OemId != null ? 1m : null,
            FotoPropiaArchivo = foto?.FotoPropiaArchivo, FotoPropiaAt = foto?.FotoPropiaArchivo != null ? DateTime.UtcNow : null,
            ImportSource = $"CONVERTIDO_DESDE_PRODUCTO_{id}",
            Notas = $"Convertido el {DateTime.UtcNow.AddHours(-3):dd/MM/yyyy} desde el producto suelto #{id}"
        };
        var orden = 0;
        foreach (var it in items)
            combo.Items.Add(new CafeComboItem { ProductoId = it.ProductoId, Formato = "UNIT", Cantidad = it.Cantidad, SortOrder = orden++ });
        _db.CafeCombos.Add(combo);

        // Publicaciones de MeLi: las que descontaban ESTE producto pasan a descontar sus partes.
        var source = $"CONVERTIDO_COMPUESTO_{id}";
        var directas = await _db.MeliItems.Where(m => m.CafeProductoId == id).ToListAsync();
        foreach (var m in directas)
        {
            m.CafeProductoId = null;
            var yaTiene = await _db.MeliItemComponentes.AnyAsync(c => c.MeliItemId == m.MeliItemId);
            if (!yaTiene)
                foreach (var it in items)
                    _db.MeliItemComponentes.Add(new MeliItemComponente { MeliItemId = m.MeliItemId, CafeProductoId = it.ProductoId, Cantidad = it.Cantidad, Formato = "UNIT", Source = source });
        }
        var viaComp = await _db.MeliItemComponentes.Where(c => c.CafeProductoId == id).ToListAsync();
        foreach (var c in viaComp)
        {
            foreach (var it in items)
                _db.MeliItemComponentes.Add(new MeliItemComponente { MeliItemId = c.MeliItemId, MeliVariationId = c.MeliVariationId, CafeProductoId = it.ProductoId, Cantidad = c.Cantidad * it.Cantidad, Formato = "UNIT", Source = source });
            _db.MeliItemComponentes.Remove(c);
        }

        // Stock: las partes quedan con lo que cargó el usuario y el armado en 0, en el MISMO guardado.
        var quien = User?.Identity?.Name;
        var tipoTxt = req.EsCompuesto ? "compuesto" : "combo";
        var partesTocadas = new List<int>();
        foreach (var (pid, nuevo) in stockPartes)
        {
            var comp = comps[pid];
            var antes = comp.StockUnidades;
            if (antes == nuevo) continue;
            comp.StockUnidades = nuevo;
            comp.UpdatedAt = DateTime.UtcNow;
            comp.StockChangedAt = DateTime.UtcNow;
            await CafeStockHelper.SyncStockPorDepositoAsync(_db, comp);
            _db.StockMovimientos.Add(new StockMovimiento
            {
                ProductoId = pid, OperadorNombreSnap = quien, DepositoNombreSnap = "9 de Abril", TipoMov = "SET",
                Cantidad = Math.Abs(nuevo - antes), StockAntes = antes, StockDespues = nuevo,
                Comentario = $"Repasado al convertir {sku} en {tipoTxt}", CreatedAt = DateTime.UtcNow
            });
            partesTocadas.Add(pid);
        }
        if (stockArmado != 0)
        {
            _db.StockMovimientos.Add(new StockMovimiento
            {
                ProductoId = id, OperadorNombreSnap = quien, DepositoNombreSnap = "9 de Abril", TipoMov = "SET",
                Cantidad = Math.Abs(stockArmado), StockAntes = stockArmado, StockDespues = 0,
                Comentario = $"Convertido en {tipoTxt}: su stock pasa a las partes", CreatedAt = DateTime.UtcNow
            });
            p.StockUnidades = 0;
            foreach (var f in filasDep) { f.Fila.StockUnidades = 0; f.Fila.UpdatedAt = DateTime.UtcNow; }
            // Sin StockChangedAt: el suelto viejo ya no tiene publicaciones y no hay que mandarle 0 a nadie.
        }

        var skuViejo = sku + "-SUELTO-VIEJO";
        var n = 2;
        while (await _db.CafeProductos.AnyAsync(x => x.Sku == skuViejo)) skuViejo = $"{sku}-SUELTO-VIEJO{n++}";
        p.IsActive = false;
        p.Sku = skuViejo;
        await _db.SaveChangesAsync();

        var publis = directas.Select(m => m.MeliItemId).Concat(viaComp.Select(c => c.MeliItemId)).Distinct().ToList();
        await audit.LogAsync("CafeProducto", id.ToString(), "CONVERTIR_COMPUESTO",
            $"{sku} pasó a {(req.EsCompuesto ? "compuesto" : "combo")} #{combo.Id} = " + string.Join(" + ", items.Select(i => $"{(i.Cantidad > 1 ? i.Cantidad + "x " : "")}{comps[i.ProductoId].Sku}"))
            + $"; publicaciones: {(publis.Count == 0 ? "ninguna" : string.Join(", ", publis))}; el suelto quedó inactivo como {skuViejo}"
            + (stockArmado != 0 || partesTocadas.Count > 0
                ? $"; stock: armado {stockArmado}→0" + string.Concat(partesTocadas.Select(pid => $", {comps[pid].Sku} → {comps[pid].StockUnidades}"))
                : ""),
            User?.Identity?.Name);

        // MeLi: las publicaciones ahora descuentan las partes → mandarles el stock nuevo ya (sin pasar por 0).
        if (publis.Count > 0)
        {
            var scopeFactory = _scopeFactory;
            _ = Task.Run(async () =>
            {
                try
                {
                    using var scope = scopeFactory.CreateScope();
                    await scope.ServiceProvider.GetRequiredService<MeliStockPushService>().PushStockForMeliItemsAsync(publis);
                }
                catch { /* el background de stock lo reintenta por StockChangedAt de las partes */ }
            });
        }

        return Ok(new { comboId = combo.Id, sku, skuViejo, publicaciones = publis });
    }

    /// <summary>2026-11-12: qué publicaciones de MeLi se pausan si se da de baja (para el cartel).</summary>
    [HttpGet("{id:int}/baja-preview")]
    public async Task<IActionResult> BajaPreview(int id, [FromServices] ProductoBajaService svc)
    {
        var r = await svc.PreviewAsync(id);
        return r is null ? NotFound(new { error = "Producto no encontrado." }) : Ok(r);
    }

    public record DarDeBajaRequest(bool StockEnCero, string? Desde = null);

    /// <summary>2026-11-12: dar de baja = inactivo (+ stock en 0 si se elige) + pausar sus publicaciones de MeLi.</summary>
    [HttpPost("{id:int}/baja")]
    public async Task<IActionResult> DarDeBaja(int id, [FromBody] DarDeBajaRequest req, [FromServices] ProductoBajaService svc)
    {
        var r = await svc.DarDeBajaAsync(id, req?.StockEnCero ?? false, string.IsNullOrWhiteSpace(req?.Desde) ? "Productos" : req!.Desde!, User?.Identity?.Name);
        return r.Mensaje == "Producto no encontrado." ? NotFound(new { error = r.Mensaje }) : Ok(r);
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id)
    {
        var p = await _db.CafeProductos.FindAsync(id);
        if (p is null) return NotFound(new { error = "Producto no encontrado" });
        _db.CafeProductos.Remove(p);
        await _db.SaveChangesAsync();
        return Ok(new { deleted = true });
    }

    private static string NormCat(string? c)
    {
        if (string.IsNullOrWhiteSpace(c)) return "CAFE";
        var v = c.Trim().ToUpperInvariant();
        return CategoriasValidas.Contains(v) ? v : "CAFE";
    }

    // IVA permitido: 21 (default) o 10.5. Cualquier otro valor cae a 21.
    private static decimal NormalizeIva(decimal? iva)
    {
        if (!iva.HasValue) return 21m;
        var v = iva.Value;
        if (v == 10.5m) return 10.5m;
        return 21m;
    }

    /// <summary>2026-09-29: "" o espacios = sin fijo (null).</summary>
    /// <summary>2026-11-18: medida/peso cargado; 0 o negativo = vacío.</summary>
    private static decimal? Medida(decimal? v) => v is > 0 ? Math.Round(v.Value, 3) : null;

    private static string? LimpiarFijo(string? v)
        => string.IsNullOrWhiteSpace(v) ? null : v.Trim().ToUpperInvariant();
}


/// <summary>Ids de los productos visibles en pantalla, en el orden en que se ven. Ver ExportExcel.</summary>
public record ExportProductosRequest(List<int> Ids);
