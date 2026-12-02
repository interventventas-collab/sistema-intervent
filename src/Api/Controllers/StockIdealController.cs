using Api.Data;
using Api.Models;
using Api.Services;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Security.Claims;

namespace Api.Controllers;

/// <summary>2026-09-02: "Stock ideal" — cuantas unidades queremos tener SIEMPRE de cada producto.
/// Sirve para armar los pedidos al proveedor: los productos que quedaron por debajo de su ideal
/// aparecen en la lista de faltantes con cuanto falta de cada uno, y de ahi sale el Excel del pedido.
///
/// OJO: no confundir con StockMinimoMeLi (la reserva que se le esconde a MeLi). Son dos numeros
/// distintos a proposito: si se usara uno solo, poner un ideal alto dejaria a MeLi sin stock.
///
/// Endpoints:
///   GET  /lista        -> filas (todas o solo las que faltan) con stock, ideal, faltan y ultima entrada.
///   PUT  /bulk         -> guarda varios ideales de una (la planilla de la pantalla).
///   GET  /pedido.xlsx  -> Excel del pedido, solo los faltantes, con los mismos filtros de /lista.
///   GET  /export       -> Excel para configurar ideales (bajar -> editar -> subir).
///   POST /preview      -> lee el Excel editado y muestra que cambiaria (dry-run, NO toca la base).
///   POST /apply        -> aplica esos cambios.
/// El emparejamiento del Excel es por la columna 'id'; si falta, cae al 'codigo' (Sku).</summary>
[ApiController]
[Route("api/stock/ideal")]
[Authorize]
public class StockIdealController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly StockFaltantesService _faltantes;
    private readonly ClaveDiaCeluService _clave;
    public StockIdealController(AppDbContext db, StockFaltantesService faltantes, ClaveDiaCeluService clave)
    {
        _db = db;
        _faltantes = faltantes;
        _clave = clave;
    }

    // ───────────────────────── DTOs ─────────────────────────

    /// <summary>Una fila de la pantalla. OJO con la unidad: los productos de CAFE llevan el stock
    /// en GRAMOS (StockUnidades siempre 0), asi que para ellos el stock y el ideal se cuentan en
    /// KILOS. Los de OTROS van en unidades. Por eso StockActual es decimal y viaja la Unidad.</summary>
    public record StockIdealRow(
        int ProductoId, string? Codigo, string Nombre, string? Marca, string? Categoria,
        decimal StockActual, int? StockIdeal, int? StockPiso, decimal Faltan, string Unidad,
        DateTime? UltimaEntrada,
        // 2026-11-11: para la solapa Configurar (x bulto, lugar en el depósito y nota del producto).
        int? UxB = null, string? UbicacionPlanta = null, string? UbicacionZona = null,
        string? Ubicacion = null, string? Notas = null,
        // 2026-12-02: estantes del plano del depósito ("C4-F1-R2-A2"). Vacío/null = sin lugar en el plano.
        // La pantalla ya no cambia la zona: muestra esto y manda a "📦 Ubicar en el plano".
        List<string>? Plano = null);

    public record StockIdealListResult(
        int Total, int ConIdeal, int Faltantes, int EnCero, decimal UnidadesFaltantes,
        List<string> Marcas, List<StockIdealRow> Filas);

    /// <summary>Un renglon de la planilla. TocaIdeal/TocaPiso dicen QUE campo se esta guardando:
    /// sin eso, guardar el piso borraria el ideal (llega null y no se sabe si es "vacialo" o
    /// "no lo toques").</summary>
    public record StockIdealBulkItem(int ProductoId, int? StockIdeal, int? StockPiso = null,
        bool TocaIdeal = true, bool TocaPiso = false);
    public record StockIdealBulkRequest(List<StockIdealBulkItem> Items);
    public record StockIdealBulkResult(int Actualizados, int Quitados, int NoEncontrados);

    public record StockIdealCambioDto(
        int ProductoId, string? Codigo, string Descripcion,
        int? IdealViejo, int? IdealNuevo, bool Asigna, bool Quita,
        int? PisoViejo = null, int? PisoNuevo = null);

    public record StockIdealPreviewDto(
        int TotalFilas, int SinCambios, int Asignan, int Quitan, int NoEncontrados,
        List<StockIdealCambioDto> Cambios, List<string> Errores);

    public record StockIdealApplyResultDto(
        int Actualizados, int Quitados, int NoEncontrados, List<string> Errores);

    // Proyeccion liviana: lo justo para armar las filas sin traer la entidad entera.
    private record ProdInfo(int Id, string? Sku, string Nombre, string? Marca, string? Categoria,
        int StockUnidades, decimal StockGramos, int? StockIdeal, int? StockPiso, int? UxB, string? Barcode,
        string? UbicacionPlanta = null, string? UbicacionZona = null, string? Notas = null);

    /// <summary>El cafe se mide en kilos (viene guardado en gramos); todo lo demas, en unidades.</summary>
    private static bool EsCafe(string? categoria)
        => string.Equals(categoria, "CAFE", StringComparison.OrdinalIgnoreCase);

    private static decimal StockDe(ProdInfo p)
        => EsCafe(p.Categoria) ? Math.Round(p.StockGramos / 1000m, 2) : p.StockUnidades;

    private static string UnidadDe(string? categoria) => EsCafe(categoria) ? "kg" : "u";

    // ───────────────────────── LISTA ─────────────────────────

    /// <summary>GET /api/stock/ideal/lista — una fila por producto activo. Con soloFaltantes=true
    /// devuelve unicamente los que tienen ideal cargado y estan por debajo.</summary>
    [HttpGet("lista")]
    public async Task<IActionResult> Lista(
        [FromQuery] bool soloFaltantes = true,
        [FromQuery] string? marca = null,
        [FromQuery] string? q = null,
        [FromQuery] string? categoria = null)
    {
        var prods = await CargarProductosAsync(marca, q, categoria);

        // Todas las marcas activas (para el combo del filtro), sin depender de los filtros actuales.
        var marcasRaw = await _db.CafeProductos.AsNoTracking()
            .Where(p => p.IsActive)
            .Select(p => new { p.Marca, MarcaTabla = p.MarcaNav != null ? p.MarcaNav.Nombre : null })
            .ToListAsync();
        var marcas = marcasRaw
            .Select(m => m.Marca ?? m.MarcaTabla)
            .Where(m => !string.IsNullOrWhiteSpace(m))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(m => m, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Ultima entrada de stock, solo de los productos que vamos a mostrar.
        var ids = prods.Select(p => p.Id).ToList();
        var ultimasEntradas = await UltimasEntradasAsync(ids);
        // 2026-12-02: lugar en el plano de todos en una sola consulta.
        var plano = await LugarPlanoHelper.CodigosAsync(_db, ids);

        var filas = prods
            .Select(p =>
            {
                var stock = StockDe(p);
                return new StockIdealRow(
                    p.Id, p.Sku, p.Nombre, p.Marca, p.Categoria,
                    stock, p.StockIdeal, p.StockPiso,
                    Faltante(p.StockIdeal, p.StockPiso, stock), UnidadDe(p.Categoria),
                    ultimasEntradas.TryGetValue(p.Id, out var f) ? f : null,
                    p.UxB, p.UbicacionPlanta, p.UbicacionZona,
                    UbicacionHelper.Texto(p.UbicacionPlanta, p.UbicacionZona), p.Notas,
                    plano.GetValueOrDefault(p.Id) ?? new List<string>());
            })
            .ToList();

        // Los totales se calculan SIEMPRE sobre todo lo filtrado, aunque despues mostremos
        // solo los faltantes: asi el resumen de arriba no cambia al tildar la casilla.
        int conIdeal = filas.Count(f => f.StockIdeal.HasValue || f.StockPiso.HasValue);
        var faltantes = filas.Where(f => f.Faltan > 0).ToList();
        int enCero = faltantes.Count(f => f.StockActual <= 0);
        decimal unidadesFaltantes = faltantes.Sum(f => f.Faltan);

        var visibles = soloFaltantes ? faltantes : filas;

        // Los que mas faltan primero; los que estan en cero, arriba de todo.
        visibles = visibles
            .OrderByDescending(f => f.StockActual <= 0 && f.Faltan > 0)
            .ThenByDescending(f => f.Faltan)
            .ThenBy(f => f.Marca ?? "")
            .ThenBy(f => f.Nombre)
            .ToList();

        return Ok(new StockIdealListResult(
            filas.Count, conIdeal, faltantes.Count, enCero, unidadesFaltantes,
            marcas.Select(m => m!).ToList(), visibles));
    }

    /// <summary>Cuanto hay que pedir. El PISO decide si hay que pedir; el IDEAL, hasta donde.
    /// Sin piso cargado dispara el ideal (como funcionaba antes). La cuenta vive en
    /// StockFaltantesService para que la pantalla, el robot y los Excel usen la MISMA.</summary>
    private static decimal Faltante(int? ideal, int? piso, decimal stock)
        => StockFaltantesService.CuantoPedir(ideal, piso, stock);

    private async Task<List<ProdInfo>> CargarProductosAsync(string? marca, string? q, string? categoria)
    {
        var query = _db.CafeProductos.AsNoTracking().Where(p => p.IsActive);

        if (!string.IsNullOrWhiteSpace(categoria))
        {
            var cat = categoria.Trim().ToUpperInvariant();
            query = query.Where(p => p.Categoria == cat);
        }
        if (!string.IsNullOrWhiteSpace(marca))
        {
            var m = marca.Trim();
            // Se escribe como dos condiciones (y no con ??) para que EF lo pueda pasar a SQL.
            query = query.Where(p =>
                (p.Marca != null && p.Marca == m) ||
                (p.Marca == null && p.MarcaNav != null && p.MarcaNav.Nombre == m));
        }
        if (!string.IsNullOrWhiteSpace(q))
        {
            var t = q.Trim();
            query = query.Where(p => p.Nombre.Contains(t) || (p.Sku != null && p.Sku.Contains(t)));
        }

        // OJO: el OrderBy por marca NO va en el query. La marca sale de dos lados (el texto suelto
        // o la tabla de marcas) y EF no sabe traducir ese "uno u otro" a SQL → tira 500.
        var lista = await query
            .Select(p => new ProdInfo(
                p.Id, p.Sku, p.Nombre,
                p.Marca ?? (p.MarcaNav != null ? p.MarcaNav.Nombre : null),
                p.Categoria, p.StockUnidades, p.StockGramos, p.StockIdeal, p.StockPiso, p.UxB, p.Barcode,
                p.UbicacionPlanta, p.UbicacionZona, p.Notas))
            .ToListAsync();

        return lista
            .OrderBy(p => p.Marca ?? "", StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Nombre, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Fecha de la ultima entrada de stock de cada producto (movimientos que SUMARON
    /// y no fueron deshechos). Mismo criterio que la tarjeta "ultimo ingreso" de Stock.</summary>
    private async Task<Dictionary<int, DateTime>> UltimasEntradasAsync(List<int> productoIds)
    {
        if (productoIds.Count == 0) return new();
        return await _db.StockMovimientos.AsNoTracking()
            .Where(m => productoIds.Contains(m.ProductoId) && !m.Reverted && m.StockDespues > m.StockAntes && m.TipoMov != "CANCELACION")
            .GroupBy(m => m.ProductoId)
            .Select(g => new { ProductoId = g.Key, Fecha = g.Max(m => m.CreatedAt) })
            .ToDictionaryAsync(x => x.ProductoId, x => x.Fecha);
    }

    // ───────────────────────── NOTA y BAJA (solapa Configurar) ─────────────────────────

    public record NotaRequest(string? Notas);

    /// <summary>2026-11-11: el comentario de la solapa Configurar es la MISMA nota del producto
    /// (CafeProducto.Notas, la que se edita en Productos). Vacío = sin nota.</summary>
    [HttpPut("{id:int}/nota")]
    public async Task<IActionResult> GuardarNota(int id, [FromBody] NotaRequest req)
    {
        var p = await _db.CafeProductos.FindAsync(id);
        if (p is null) return NotFound(new { error = "Producto no encontrado." });
        var nota = string.IsNullOrWhiteSpace(req?.Notas) ? null : req!.Notas!.Trim();
        if (nota is { Length: > 500 }) nota = nota[..500];
        p.Notas = nota;
        p.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return Ok(new { ok = true, notas = nota });
    }

    /// <summary>2026-11-11: dar de baja = dejarlo INACTIVO. 2026-11-12: además pausa sus publicaciones
    /// de MeLi (ver ProductoBajaService). La pantalla nueva usa POST /api/cafe/productos/{id}/baja con
    /// la opción de stock en 0; esta queda por si alguien tiene la página vieja abierta.</summary>
    [HttpPost("{id:int}/baja")]
    public async Task<IActionResult> DarDeBaja(int id, [FromServices] ProductoBajaService svc)
    {
        var r = await svc.DarDeBajaAsync(id, stockEnCero: false, desde: "Stock ideal", User?.Identity?.Name);
        return r.Mensaje == "Producto no encontrado." ? NotFound(new { error = r.Mensaje }) : Ok(r);
    }

    // ───────────────────────── GUARDAR (planilla) ─────────────────────────

    /// <summary>PUT /api/stock/ideal/bulk — guarda varios ideales de una. StockIdeal null saca el ideal.</summary>
    [HttpPut("bulk")]
    public async Task<IActionResult> Bulk([FromBody] StockIdealBulkRequest req)
    {
        if (req?.Items is null || req.Items.Count == 0)
            return Ok(new StockIdealBulkResult(0, 0, 0));

        var ids = req.Items.Select(i => i.ProductoId).Distinct().ToList();
        var prods = await _db.CafeProductos.Where(p => ids.Contains(p.Id)).ToListAsync();
        var dic = prods.ToDictionary(p => p.Id);

        int actualizados = 0, quitados = 0, noEncontrados = 0;
        foreach (var item in req.Items)
        {
            if (!dic.TryGetValue(item.ProductoId, out var p)) { noEncontrados++; continue; }

            bool cambio = false;
            if (item.TocaIdeal)
            {
                int? nuevo = item.StockIdeal.HasValue ? Math.Max(0, item.StockIdeal.Value) : (int?)null;
                if (p.StockIdeal != nuevo)
                {
                    p.StockIdeal = nuevo;
                    if (nuevo.HasValue) actualizados++; else quitados++;
                    cambio = true;
                }
            }
            if (item.TocaPiso)
            {
                int? nuevoPiso = item.StockPiso.HasValue ? Math.Max(0, item.StockPiso.Value) : (int?)null;
                if (p.StockPiso != nuevoPiso)
                {
                    p.StockPiso = nuevoPiso;
                    if (nuevoPiso.HasValue) actualizados++; else quitados++;
                    cambio = true;
                }
            }
            if (!cambio) continue;
            p.UpdatedAt = DateTime.UtcNow;
        }

        if (actualizados > 0 || quitados > 0) await _db.SaveChangesAsync();
        return Ok(new StockIdealBulkResult(actualizados, quitados, noEncontrados));
    }


    // ───────────────────────── CELU DEL DEPÓSITO (clave del día) ─────────────────────────
    // 2026-11-10: pantalla /ideal-celu, sin usuario: se abre con un QR fijo y pide una clave que
    // se ve en el sistema y cambia sola cada día (hora argentina). La clave y el pase salen de
    // firmar la fecha con el secreto de la app: no se guarda nada y a la medianoche dejan de
    // servir. Solo deja ver y cambiar ideal y piso, sin costos ni precios. Las rutas van bajo
    // /api/public/, que ya está permitida en WaMovilScopeMiddleware para los celus con huella.

    public record CeluEntrarRequest(string? Clave);
    public record CeluFila(int ProductoId, string? Codigo, string Nombre, string? Marca,
        decimal StockActual, int? StockIdeal, int? StockPiso, string Unidad, string? Barcode,
        string? Foto = null, string? Ubicacion = null, DateTime? Vence = null, decimal VenceQuedan = 0,
        // 2026-12-02: estantes del plano del depósito (el lugar que manda). Vacío = sin lugar en el plano.
        List<string>? Plano = null);

    private const int MAX_ITEMS_CELU = 20;

    // La clave y el pase viven en ClaveDiaCeluService (los usan también /depo y Preparación).
    private bool PaseCeluValido() => _clave.PaseValido(Request);

    private ObjectResult PaseVencido() => StatusCode(403, new { error = "La clave cambió. Pedí la de hoy." });

    /// <summary>GET /api/stock/ideal/celu/clave — la clave de hoy, para mostrarla adentro del sistema.</summary>
    [HttpGet("celu/clave")]
    public IActionResult ClaveDeHoy() => Ok(new { clave = _clave.ClaveDeHoy() });

    [AllowAnonymous]
    [EnableRateLimiting("clave-celu")]
    [HttpPost("/api/public/stock-ideal-celu/entrar")]
    public IActionResult EntrarCelu([FromBody] CeluEntrarRequest? req)
    {
        var pase = _clave.Entrar(req?.Clave);
        if (pase is null)
            return StatusCode(403, new { error = "Clave incorrecta. Mirá la clave de hoy en el sistema." });
        return Ok(new { token = pase });
    }

    [AllowAnonymous]
    [HttpGet("/api/public/stock-ideal-celu/lista")]
    public async Task<IActionResult> ListaCelu()
    {
        if (!PaseCeluValido()) return PaseVencido();
        var prods = await CargarProductosAsync(null, null, null);
        var ids = prods.Select(p => p.Id).ToList();
        // 2026-11-10: foto, ubicación y vencimiento para la tarjeta del celu.
        var fotos = await FotosCeluAsync(ids);
        var lugares = (await _db.CafeProductos.AsNoTracking()
                .Where(p => p.IsActive && p.UbicacionPlanta != null)
                .Select(p => new { p.Id, p.UbicacionPlanta, p.UbicacionZona }).ToListAsync())
            .ToDictionary(x => x.Id, x => UbicacionHelper.Texto(x.UbicacionPlanta, x.UbicacionZona));
        var vencs = await VencimientosService.ResumenAsync(_db, ids);
        var plano = await LugarPlanoHelper.CodigosAsync(_db, ids);
        return Ok(prods
            .OrderBy(p => p.Nombre)
            .Select(p =>
            {
                var v = vencs.GetValueOrDefault(p.Id);
                return new CeluFila(p.Id, p.Sku, p.Nombre, p.Marca, StockDe(p), p.StockIdeal, p.StockPiso, UnidadDe(p.Categoria), p.Barcode,
                    fotos.GetValueOrDefault(p.Id), lugares.GetValueOrDefault(p.Id), v?.ProximoVence, v?.ProximoQuedan ?? 0,
                    plano.GetValueOrDefault(p.Id) ?? new List<string>());
            })
            .ToList());
    }

    /// <summary>Foto de cada producto: la propia (sacada en el depósito) o, si no hay, la de su
    /// publicación de MeLi. Misma regla que las tareas del depósito (DepositoTareasController.FotosAsync).</summary>
    private async Task<Dictionary<int, string>> FotosCeluAsync(List<int> ids)
    {
        var res = new Dictionary<int, string>();
        if (ids.Count == 0) return res;
        var regs = await _db.CafeProductoFotos.AsNoTracking()
            .Select(f => new { f.CafeProductoId, f.FotoPropiaArchivo, f.Estado }).ToListAsync();
        var activos = ids.ToHashSet();
        foreach (var f in regs.Where(f => f.FotoPropiaArchivo != null && activos.Contains(f.CafeProductoId)))
            res[f.CafeProductoId] = $"/api/public/producto-foto/img/{f.FotoPropiaArchivo}";
        // REPORTADA sin foto propia = la de MeLi está mal y no se muestra.
        var meliOculta = regs.Where(f => f.FotoPropiaArchivo == null && f.Estado == "REPORTADA").Select(f => f.CafeProductoId).ToHashSet();
        // 2026-11-16: misma regla de foto de MeLi que todo el sistema (FotoProductoService)
        var faltan = ids.Where(id => !res.ContainsKey(id) && !meliOculta.Contains(id)).ToList();
        foreach (var (pid, url) in await new Api.Services.FotoProductoService(_db).MeliAsync(faltan))
            res[pid] = url;
        return res;
    }

    [AllowAnonymous]
    [HttpPut("/api/public/stock-ideal-celu/guardar")]
    public async Task<IActionResult> GuardarCelu([FromBody] StockIdealBulkRequest? req)
    {
        if (!PaseCeluValido()) return PaseVencido();
        if (req?.Items is null || req.Items.Count > MAX_ITEMS_CELU)
            return BadRequest(new { error = "Pedido inválido" });
        return await Bulk(req);
    }


    // ═════════════════════ LISTA "PARA PEDIR" (acumulada) ═════════════════════
    // A diferencia de /lista (que es la foto de AHORA), esta lista se acumula: el producto entra
    // cuando cruza por debajo del ideal y QUEDA hasta que alguien lo marque como pedido, aunque
    // en el medio entren unas pocas unidades. Ese era el caso que se perdia antes.

    public record PendienteRow(
        int Id, int ProductoId, string? Codigo, string Nombre, string? Marca,
        decimal StockAlDetectar, int IdealAlDetectar, DateTime DetectadoAt,
        decimal StockAhora, int? IdealAhora, decimal Faltan, string Unidad, bool YaRepuesto,
        // Bultos: cuantas cajas hay que pedir para cubrir lo que falta. Siempre para ARRIBA,
        // porque al proveedor se le compra por caja entera. Null si el producto no tiene
        // cargadas las unidades por bulto (UxB) o si se mide en kilos.
        int? UnidadesPorBulto, int? Bultos, decimal? UnidadesSiPidoBultos,
        // "Ya lo pedi": el renglon sigue en la lista pero marcado, para no pedirlo dos veces.
        bool Pedido, DateTime? PedidoAt, string? PedidoPor, decimal? CantidadPedida,
        // 2026-11-10: sumado al pedido que se está armando (todavía no se le pidió a nadie).
        bool EnArmado = false, decimal? CantidadArmado = null, string? ArmadoPor = null,
        int? PedidoProveedorId = null);

    public record ArmarRequest(decimal? Cantidad, string? Quien = null);
    public record CerrarPedidoRequest(string? Marca, string? Quien = null);
    public record EnviarPedidoRequest(string? Para, string? Mensaje = null, string? Quien = null);
    public record PedidoCerradoRow(int Id, string? Marca, int Productos, DateTime CerradoAt, string? CerradoPor, string? UltimoEmail);

    public record PendientesResult(
        int Total, int YaRepuestos, int EnCero, int NuevosEnganchados, int YaPedidos,
        List<PendienteRow> Filas);

    /// <summary>Quien: en el deposito entran todos con el mismo usuario, asi que la pantalla manda
    /// la persona que eligieron. Si no viene, queda el usuario de la sesion.</summary>
    public record MarcarPedidoRequest(decimal? CantidadPedida, string? Quien = null);

    public record HistorialFaltanteRow(int Id, string? Codigo, string Nombre, string? Marca, string Estado,
        DateTime? ResueltoAt, string? ResueltoPor, decimal? CantidadPedida, DateTime DetectadoAt);

    /// <summary>GET /api/stock/ideal/pendientes — la lista de para pedir. Antes de devolverla
    /// engancha los que hayan quedado por debajo desde la ultima vez (asi la pantalla se llena
    /// sola aunque el robot no haya pasado todavia).</summary>
    [HttpGet("pendientes")]
    public async Task<IActionResult> Pendientes([FromQuery] string? marca = null, [FromQuery] string? q = null)
    {
        int nuevos = await _faltantes.EngancharAsync();

        // PEDIDO tambien entra: el producto ya se le pidio al proveedor pero la mercaderia no
        // llego, asi que sigue faltando. Se muestra marcado para que nadie lo pida dos veces.
        var filas = await _db.CafeStockFaltantes.AsNoTracking()
            .Where(f => f.Estado == "PENDIENTE" || f.Estado == "PEDIDO" || f.Estado == "ARMANDO")
            .Select(f => new
            {
                f.Id, f.ProductoId, f.StockAlDetectar, f.IdealAlDetectar, f.DetectadoAt,
                f.Estado, f.ResueltoAt, f.ResueltoPor, f.CantidadPedida, f.ArmadoPor, f.PedidoProveedorId,
                Codigo = f.Producto!.Sku,
                f.Producto.Nombre,
                Marca = f.Producto.Marca ?? (f.Producto.MarcaNav != null ? f.Producto.MarcaNav.Nombre : null),
                f.Producto.Categoria,
                f.Producto.StockUnidades,
                f.Producto.StockGramos,
                IdealAhora = f.Producto.StockIdeal,
                PisoAhora = f.Producto.StockPiso,
                f.Producto.UxB,
            })
            .ToListAsync();

        // Filtros en memoria: la lista de pendientes es chica (decenas), no vale la pena en SQL.
        if (!string.IsNullOrWhiteSpace(marca))
            filas = filas.Where(f => string.Equals(f.Marca, marca.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        if (!string.IsNullOrWhiteSpace(q))
        {
            var t = q.Trim();
            filas = filas.Where(f =>
                f.Nombre.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                (f.Codigo ?? "").Contains(t, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        var rows = filas.Select(f =>
        {
            var stockAhora = StockFaltantesService.StockDe(f.Categoria, f.StockUnidades, f.StockGramos);
            var ideal = f.IdealAhora ?? f.IdealAlDetectar;
            // "Ya repuesto" = volvio a estar por encima del PISO (o del ideal si no hay piso).
            var faltan = StockFaltantesService.CuantoPedir(ideal, f.PisoAhora, stockAhora);
            var (uxb, bultos, unidadesBultos) = CalcularBultos(f.Categoria, f.UxB, faltan);
            var pedido = f.Estado == "PEDIDO";
            var enArmado = f.Estado == "ARMANDO";
            return new PendienteRow(
                f.Id, f.ProductoId, f.Codigo, f.Nombre, f.Marca,
                f.StockAlDetectar, f.IdealAlDetectar, f.DetectadoAt,
                stockAhora, f.IdealAhora, faltan,
                StockFaltantesService.UnidadDe(f.Categoria),
                YaRepuesto: faltan <= 0,
                UnidadesPorBulto: uxb, Bultos: bultos, UnidadesSiPidoBultos: unidadesBultos,
                Pedido: pedido,
                PedidoAt: pedido ? f.ResueltoAt : null,
                PedidoPor: pedido ? f.ResueltoPor : null,
                CantidadPedida: pedido ? f.CantidadPedida : null,
                EnArmado: enArmado,
                CantidadArmado: enArmado ? f.CantidadPedida : null,
                ArmadoPor: enArmado ? f.ArmadoPor : null,
                PedidoProveedorId: f.PedidoProveedorId);
        })
        // Arriba lo que hay que pedir (y de eso, lo que esta en cero). Despues lo ya pedido,
        // que sigue faltando pero no hay que volver a pedirlo. Al final lo ya repuesto.
        .OrderBy(r => r.YaRepuesto)
        .ThenBy(r => r.Pedido)
        .ThenByDescending(r => r.StockAhora <= 0)
        .ThenByDescending(r => r.Faltan)
        .ThenBy(r => r.Nombre)
        .ToList();

        return Ok(new PendientesResult(
            rows.Count,
            rows.Count(r => r.YaRepuesto),
            rows.Count(r => r.StockAhora <= 0),
            nuevos,
            rows.Count(r => r.Pedido),
            rows));
    }

    /// <summary>Cuantas cajas hay que pedir para cubrir lo que falta. Redondea siempre para
    /// ARRIBA: al proveedor se le compra la caja entera, no se puede pedir media.
    /// Devuelve todo en null si el producto no tiene cargadas las unidades por bulto, o si se
    /// mide en kilos (el cafe), donde "bulto" no significa nada.</summary>
    private static (int? Uxb, int? Bultos, decimal? Unidades) CalcularBultos(
        string? categoria, int? uxb, decimal faltan)
    {
        if (StockFaltantesService.UnidadDe(categoria) != "u") return (null, null, null);
        if (uxb is null || uxb.Value <= 0) return (null, null, null);
        if (faltan <= 0) return (uxb, null, null);   // ya repuesto: el dato sirve, el pedido no
        var bultos = (int)Math.Ceiling(faltan / uxb.Value);
        return (uxb, bultos, bultos * (decimal)uxb.Value);
    }

    /// <summary>GET /api/stock/ideal/pendientes/contador — solo el numero, para el menu.
    /// A proposito NO engancha (no busca productos nuevos): tiene que ser barato porque lo pide
    /// el menu en cada pantalla. De enganchar se ocupan el robot y la pantalla al entrar.</summary>
    [HttpGet("pendientes/contador")]
    public async Task<IActionResult> ContadorPendientes()
    {
        var total = await _db.CafeStockFaltantes.CountAsync(f => f.Estado == "PENDIENTE");
        return Ok(new { total });
    }

    /// <summary>POST /api/stock/ideal/pendientes/{id}/pedido — "ya lo pedi": sale de la lista.</summary>
    [HttpPost("pendientes/{id:int}/pedido")]
    public async Task<IActionResult> MarcarPedido(int id, [FromBody] MarcarPedidoRequest? req)
        => await ResolverAsync(id, "PEDIDO", req?.CantidadPedida, req?.Quien);

    /// <summary>DELETE /api/stock/ideal/pendientes/{id} — sacarlo de la lista sin pedirlo
    /// (se anotó de más, ya no hace falta, etc.).</summary>
    [HttpDelete("pendientes/{id:int}")]
    public async Task<IActionResult> Descartar(int id)
        => await ResolverAsync(id, "DESCARTADO", null);

    /// <summary>POST /api/stock/ideal/pendientes/{id}/deshacer-pedido — se marco "ya lo pedi"
    /// por error: el renglon vuelve a la lista de lo que hay que pedir.</summary>
    [HttpPost("pendientes/{id:int}/deshacer-pedido")]
    public async Task<IActionResult> DeshacerPedido(int id)
    {
        var f = await _db.CafeStockFaltantes.FirstOrDefaultAsync(x => x.Id == id);
        if (f is null) return NotFound(new { error = "Ese renglón ya no está en la lista." });
        if (f.Estado == "PENDIENTE") return Ok(new { ok = true, yaEstaba = true });
        if (f.Estado != "PEDIDO")
            return BadRequest(new { error = "Ese renglón no está marcado como pedido." });

        // El indice unico solo deja UN renglon PENDIENTE por producto. Si mientras tanto se
        // engancho otro, este sobra: lo descartamos en vez de chocar contra la base.
        var yaHayPendiente = await _db.CafeStockFaltantes
            .AnyAsync(x => x.ProductoId == f.ProductoId && x.Estado == "PENDIENTE" && x.Id != f.Id);
        if (yaHayPendiente)
        {
            f.Estado = "DESCARTADO";
            f.ResueltoAt = DateTime.UtcNow;
            f.ResueltoPor = User.FindFirst(ClaimTypes.Name)?.Value;
            await _db.SaveChangesAsync();
            return Ok(new { ok = true, deduplicado = true });
        }

        f.Estado = "PENDIENTE";
        f.ResueltoAt = null;
        f.ResueltoPor = null;
        f.CantidadPedida = null;
        f.PedidoProveedorId = null;
        await _db.SaveChangesAsync();
        return Ok(new { ok = true });
    }

    // ───────────────────────── PEDIDO EN ARMADO ─────────────────────────
    // 2026-11-10: "Pedir" suma el producto a un pedido que se arma de a poco. Recién al cerrarlo
    // pasa a PEDIDO (enviado, sin llegar). Mientras tanto no se le pidió nada a nadie.

    private string? QuienEs(string? quien)
    {
        var q = quien?.Trim();
        if (string.IsNullOrEmpty(q)) return User.FindFirst(ClaimTypes.Name)?.Value;
        return q[..Math.Min(q.Length, 120)];
    }

    private static string? MarcaDe(CafeProducto? p)
    {
        var m = p?.Marca ?? p?.MarcaNav?.Nombre;
        return string.IsNullOrWhiteSpace(m) ? null : m.Trim();
    }

    /// <summary>POST pendientes/{id}/armar — lo suma al pedido, o le cambia la cantidad si ya estaba.</summary>
    [HttpPost("pendientes/{id:int}/armar")]
    public async Task<IActionResult> Armar(int id, [FromBody] ArmarRequest? req)
    {
        var f = await _db.CafeStockFaltantes.Include(x => x.Producto).FirstOrDefaultAsync(x => x.Id == id);
        if (f is null) return NotFound(new { error = "Ese renglón ya no está en la lista." });
        if (f.Estado != "PENDIENTE" && f.Estado != "ARMANDO")
            return BadRequest(new { error = "Ese producto ya no está para pedir." });

        var cantidad = req?.Cantidad ?? f.CantidadPedida;
        if (cantidad is null && f.Producto is { } p)
        {
            var stock = StockFaltantesService.StockDe(p.Categoria, p.StockUnidades, p.StockGramos);
            cantidad = StockFaltantesService.CuantoPedir(p.StockIdeal ?? f.IdealAlDetectar, p.StockPiso, stock);
        }
        if (cantidad is null or <= 0)
            return BadRequest(new { error = "Poné una cantidad mayor a cero." });

        if (f.Estado == "PENDIENTE") f.ArmadoPor = QuienEs(req?.Quien);
        f.Estado = "ARMANDO";
        f.CantidadPedida = cantidad;
        await _db.SaveChangesAsync();
        return Ok(new { ok = true });
    }

    /// <summary>POST pendientes/{id}/quitar-armado — lo saca del pedido y vuelve a Para pedir.</summary>
    [HttpPost("pendientes/{id:int}/quitar-armado")]
    public async Task<IActionResult> QuitarArmado(int id)
    {
        var f = await _db.CafeStockFaltantes.FirstOrDefaultAsync(x => x.Id == id);
        if (f is null) return NotFound(new { error = "Ese renglón ya no está en la lista." });
        if (f.Estado != "ARMANDO") return Ok(new { ok = true, yaEstaba = true });

        // El índice único solo deja UN renglón PENDIENTE por producto.
        var yaHayPendiente = await _db.CafeStockFaltantes
            .AnyAsync(x => x.ProductoId == f.ProductoId && x.Estado == "PENDIENTE" && x.Id != f.Id);
        f.Estado = yaHayPendiente ? "DESCARTADO" : "PENDIENTE";
        f.CantidadPedida = null;
        f.ArmadoPor = null;
        if (yaHayPendiente) f.ResueltoAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return Ok(new { ok = true });
    }

    /// <summary>POST pedidos/cerrar — cierra lo armado de UNA marca: cada proveedor recibe lo suyo.</summary>
    [HttpPost("pedidos/cerrar")]
    public async Task<IActionResult> CerrarPedido([FromBody] CerrarPedidoRequest? req)
    {
        var marca = string.IsNullOrWhiteSpace(req?.Marca) ? null : req!.Marca!.Trim();
        var armados = await _db.CafeStockFaltantes
            .Include(x => x.Producto!).ThenInclude(p => p.MarcaNav)
            .Where(x => x.Estado == "ARMANDO")
            .ToListAsync();
        var filas = armados.Where(x => string.Equals(MarcaDe(x.Producto), marca, StringComparison.OrdinalIgnoreCase)).ToList();
        if (filas.Count == 0)
            return BadRequest(new { error = "No hay productos en armado de esa marca." });

        // Sin transacción (la conexión con reintentos no la admite suelta): si falla el segundo
        // guardado queda un pedido vacío que no se ve en ningún lado, y los productos siguen en armado.
        var quien = QuienEs(req?.Quien);
        var pedido = new CafePedidoProveedor { Marca = marca, CerradoAt = DateTime.UtcNow, CerradoPor = quien };
        _db.CafePedidosProveedor.Add(pedido);
        await _db.SaveChangesAsync();
        foreach (var f in filas)
        {
            f.Estado = "PEDIDO";
            f.ResueltoAt = pedido.CerradoAt;
            f.ResueltoPor = quien;
            f.PedidoProveedorId = pedido.Id;
        }
        await _db.SaveChangesAsync();

        var ultimoEmail = await _db.CafePedidosProveedor.AsNoTracking()
            .Where(p => p.Marca == marca && p.UltimoEmail != null)
            .OrderByDescending(p => p.UltimoEmailAt)
            .Select(p => p.UltimoEmail)
            .FirstOrDefaultAsync();

        return Ok(new PedidoCerradoRow(pedido.Id, marca, filas.Count, pedido.CerradoAt, quien, ultimoEmail));
    }

    private async Task<(CafePedidoProveedor Pedido, List<PedidoProveedorLinea> Lineas)?> DatosPedidoAsync(int id)
    {
        var pedido = await _db.CafePedidosProveedor.FirstOrDefaultAsync(p => p.Id == id);
        if (pedido is null) return null;
        var filas = await _db.CafeStockFaltantes.AsNoTracking()
            .Where(f => f.PedidoProveedorId == id && f.Estado != "DESCARTADO")
            .Select(f => new { f.CantidadPedida, f.Producto!.Sku, f.Producto.Nombre, f.Producto.Categoria, f.Producto.UxB })
            .ToListAsync();
        var lineas = filas
            .OrderBy(f => f.Nombre)
            .Select(f =>
            {
                var cantidad = f.CantidadPedida ?? 0;
                var (uxb, bultos, _) = CalcularBultos(f.Categoria, f.UxB, cantidad);
                return new PedidoProveedorLinea(f.Sku, f.Nombre, cantidad, StockFaltantesService.UnidadDe(f.Categoria), bultos, uxb);
            })
            .ToList();
        return (pedido, lineas);
    }

    private static string NombrePdf(CafePedidoProveedor p)
    {
        var marca = new string((p.Marca ?? "sin-marca").Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray());
        return $"Pedido-{marca}-{p.Id}.pdf";
    }

    /// <summary>El remitente que ya está configurado para los mails: va como encabezado del PDF.</summary>
    private static async Task<string?> RemitenteAsync(IntegrationService integraciones)
    {
        var smtp = await integraciones.GetByProviderAsync("email-smtp");
        if (string.IsNullOrWhiteSpace(smtp?.Settings)) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(smtp.Settings);
            return doc.RootElement.TryGetProperty("fromName", out var n) ? n.GetString() : null;
        }
        catch (System.Text.Json.JsonException) { return null; }
    }

    /// <summary>GET pedidos/{id}/pdf — el PDF para bajar.</summary>
    [HttpGet("pedidos/{id:int}/pdf")]
    public async Task<IActionResult> PdfPedido(int id,
        [FromServices] CafePedidoProveedorPdfService pdf, [FromServices] IntegrationService integraciones)
    {
        if (await DatosPedidoAsync(id) is not { } d) return NotFound(new { error = "Ese pedido no existe." });
        var bytes = pdf.Generar(d.Pedido.Id, d.Pedido.Marca, d.Pedido.CerradoAt, await RemitenteAsync(integraciones), d.Lineas);
        return File(bytes, "application/pdf", NombrePdf(d.Pedido));
    }

    /// <summary>POST pedidos/{id}/email — lo manda con el PDF adjunto a la dirección que escriban.</summary>
    [HttpPost("pedidos/{id:int}/email")]
    public async Task<IActionResult> EmailPedido(int id, [FromBody] EnviarPedidoRequest? req,
        [FromServices] CafePedidoProveedorPdfService pdf, [FromServices] IntegrationService integraciones,
        [FromServices] EnvioComprobanteService envio, [FromServices] ILogger<StockIdealController> log)
    {
        var para = req?.Para?.Trim() ?? "";
        if (!System.Net.Mail.MailAddress.TryCreate(para, out var direccion) || direccion.Address != para || para.Length > 254)
            return BadRequest(new { error = "Ese mail no parece válido. Revisalo." });
        if (await DatosPedidoAsync(id) is not { } d) return NotFound(new { error = "Ese pedido no existe." });

        var marca = string.IsNullOrWhiteSpace(d.Pedido.Marca) ? "" : $" {d.Pedido.Marca}";
        var remitente = await RemitenteAsync(integraciones);
        var mensaje = req?.Mensaje?.Trim();
        if (mensaje?.Length > 2000) mensaje = mensaje[..2000];
        var cuerpo = "Hola, les pasamos el pedido adjunto."
            + (string.IsNullOrEmpty(mensaje) ? "" : "\n\n" + mensaje)
            + "\n\nMuchas gracias."
            + (string.IsNullOrWhiteSpace(remitente) ? "" : "\n" + remitente);
        var bytes = pdf.Generar(d.Pedido.Id, d.Pedido.Marca, d.Pedido.CerradoAt, remitente, d.Lineas);

        try
        {
            var (ok, error) = await envio.EnviarEmailConAdjuntoAsync(para, $"Pedido{marca} N° {d.Pedido.Id}", cuerpo, bytes, NombrePdf(d.Pedido));
            if (!ok) return BadRequest(new { error = error ?? "No se pudo mandar el mail." });
        }
        catch (Exception ex) when (ex is System.Net.Mail.SmtpException or InvalidOperationException or FormatException)
        {
            log.LogWarning(ex, "[Pedido proveedor] no se pudo mandar el pedido {Id}", id);
            return BadRequest(new { error = "No se pudo mandar el mail. Probá de nuevo o bajá el PDF." });
        }

        d.Pedido.UltimoEmail = para;
        d.Pedido.UltimoEmailAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return Ok(new { ok = true });
    }

    /// <summary>GET /api/stock/ideal/historial — lo que ya salio de la lista (llego, se repuso solo
    /// o lo sacaron), de lo mas nuevo a lo mas viejo.</summary>
    [HttpGet("historial")]
    public async Task<IActionResult> Historial([FromQuery] int limite = 500)
    {
        if (limite < 1) limite = 1;
        if (limite > 1000) limite = 1000;
        var filas = await _db.CafeStockFaltantes.AsNoTracking()
            .Where(f => f.Estado == "REPUESTO" || f.Estado == "REPUESTO_SOLO" || f.Estado == "DESCARTADO")
            .OrderByDescending(f => f.ResueltoAt)
            .Take(limite)
            .Select(f => new HistorialFaltanteRow(
                f.Id, f.Producto!.Sku, f.Producto.Nombre,
                f.Producto.Marca ?? (f.Producto.MarcaNav != null ? f.Producto.MarcaNav.Nombre : null),
                f.Estado, f.ResueltoAt, f.ResueltoPor, f.CantidadPedida, f.DetectadoAt))
            .ToListAsync();
        return Ok(filas);
    }

    private async Task<IActionResult> ResolverAsync(int id, string estado, decimal? cantidad, string? quien = null)
    {
        var f = await _db.CafeStockFaltantes.FirstOrDefaultAsync(x => x.Id == id);
        if (f is null) return NotFound(new { error = "Ese renglón ya no está en la lista." });
        // PEDIDO tambien se puede sacar con la ✕ (el renglon sigue vivo en la lista hasta que
        // entra la mercaderia, asi que tiene que poder descartarse igual que un PENDIENTE).
        if (f.Estado != "PENDIENTE" && f.Estado != "PEDIDO" && f.Estado != "ARMANDO") return Ok(new { ok = true, yaEstaba = true });
        if (f.Estado == estado) return Ok(new { ok = true, yaEstaba = true });

        f.Estado = estado;
        f.ResueltoAt = DateTime.UtcNow;
        f.ResueltoPor = string.IsNullOrWhiteSpace(quien) ? User.FindFirst(ClaimTypes.Name)?.Value : quien.Trim()[..Math.Min(quien.Trim().Length, 120)];
        if (cantidad.HasValue && cantidad.Value > 0) f.CantidadPedida = cantidad.Value;
        await _db.SaveChangesAsync();
        return Ok(new { ok = true });
    }

    // ───────────────────────── EXCEL DEL PEDIDO ─────────────────────────

    /// <summary>GET /api/stock/ideal/pedido.xlsx — Excel para mandarle al proveedor.
    /// origen=pendientes (default) usa la lista de "para pedir" acumulada; origen=ahora usa la
    /// foto del momento (los que estan por debajo justo ahora).</summary>
    [HttpGet("pedido.xlsx")]
    public async Task<IActionResult> ExportPedido(
        [FromQuery] string? marca = null,
        [FromQuery] string? q = null,
        [FromQuery] string? categoria = null,
        [FromQuery] string origen = "pendientes")
    {
        // Fila del Excel, venga de donde venga.
        var faltantes = string.Equals(origen, "ahora", StringComparison.OrdinalIgnoreCase)
            ? await FilasPedidoDeAhoraAsync(marca, q, categoria)
            : await FilasPedidoDePendientesAsync(marca, q);

        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Pedido");

        var hoyAr = DateTime.UtcNow.AddHours(-3);
        ws.Cell(1, 1).Value = "PEDIDO A PROVEEDOR";
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(1, 1).Style.Font.FontSize = 14;
        ws.Cell(2, 1).Value = $"Generado el {hoyAr:dd/MM/yyyy HH:mm}"
            + (string.IsNullOrWhiteSpace(marca) ? "" : $" · Marca: {marca}");
        ws.Cell(2, 1).Style.Font.FontColor = XLColor.FromHtml("#6b7280");

        // 'bultos' y 'unid. x bulto' salen del UxB del producto: al proveedor se le compra por
        // caja entera, asi que el pedido redondeado para arriba es el numero que se manda.
        var headers = new[] { "codigo", "producto", "marca", "stock actual", "stock ideal",
                              "PEDIR", "unidad", "bultos", "unid. x bulto", "unidades si pido bultos" };
        for (int i = 0; i < headers.Length; i++)
        {
            var cell = ws.Cell(4, i + 1);
            cell.Value = headers[i];
            cell.Style.Font.Bold = true;
            cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            cell.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            cell.Style.Fill.BackgroundColor = (i == 5)
                ? XLColor.FromHtml("#dbeafe") : XLColor.FromHtml("#e5e7eb");
            // (la columna 'unidad' aclara si se pide en unidades o en kilos — el cafe va en kilos)
        }

        int r = 5;
        foreach (var x in faltantes)
        {
            ws.Cell(r, 1).Value = x.Codigo ?? "";
            ws.Cell(r, 2).Value = x.Nombre;
            ws.Cell(r, 3).Value = x.Marca ?? "";
            ws.Cell(r, 4).Value = x.Stock;
            ws.Cell(r, 5).Value = x.Ideal;
            ws.Cell(r, 6).Value = x.Faltan;
            ws.Cell(r, 6).Style.Font.Bold = true;
            ws.Cell(r, 6).Style.Fill.BackgroundColor = XLColor.FromHtml("#eff6ff");
            ws.Cell(r, 7).Value = x.Unidad == "kg" ? "kilos" : "unidades";
            if (x.Bultos.HasValue)
            {
                ws.Cell(r, 8).Value = x.Bultos.Value;
                ws.Cell(r, 8).Style.Font.Bold = true;
                ws.Cell(r, 8).Style.Fill.BackgroundColor = XLColor.FromHtml("#eff6ff");
                ws.Cell(r, 9).Value = x.UxB!.Value;
                ws.Cell(r, 10).Value = x.UnidadesSiPidoBultos!.Value;
            }
            else if (x.Unidad == "u")
            {
                // Sin UxB no se puede calcular: se avisa en vez de dejar el hueco en blanco.
                ws.Cell(r, 8).Value = "—";
                ws.Cell(r, 9).Value = "falta cargar";
                ws.Cell(r, 9).Style.Font.FontColor = XLColor.FromHtml("#b45309");
            }
            // Los que estan en cero van marcados: son los urgentes.
            if (x.Stock <= 0)
                ws.Cell(r, 4).Style.Font.FontColor = XLColor.FromHtml("#b91c1c");
            r++;
        }

        if (faltantes.Count > 0)
        {
            ws.Cell(r, 5).Value = "TOTAL";
            ws.Cell(r, 5).Style.Font.Bold = true;
            // Solo se suma si todo el pedido va en la misma unidad: sumar kilos con unidades no significa nada.
            var unidades = faltantes.Select(x => x.Unidad).Distinct().ToList();
            if (unidades.Count == 1)
            {
                ws.Cell(r, 6).Value = faltantes.Sum(x => x.Faltan);
                ws.Cell(r, 7).Value = unidades[0] == "kg" ? "kilos" : "unidades";
            }
            else ws.Cell(r, 6).Value = "—";
            ws.Cell(r, 6).Style.Font.Bold = true;
            var totalBultos = faltantes.Sum(x => x.Bultos ?? 0);
            if (totalBultos > 0)
            {
                ws.Cell(r, 8).Value = totalBultos;
                ws.Cell(r, 8).Style.Font.Bold = true;
            }
            ws.Range(r, 1, r, 10).Style.Border.TopBorder = XLBorderStyleValues.Thin;
        }
        else
        {
            ws.Cell(5, 1).Value = "No hay productos por debajo del stock ideal.";
        }

        ws.SheetView.FreezeRows(4);
        ws.Columns().AdjustToContents();
        foreach (var c in ws.Columns()) if (c.Width < 12) c.Width = 12;
        ws.Column(2).Width = 45;

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return File(ms.ToArray(),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            $"pedido-{hoyAr:yyyyMMdd-HHmm}.xlsx");
    }

    /// <summary>Una fila del Excel del pedido, venga de la lista acumulada o de la foto de ahora.</summary>
    private record FilaPedido(string? Codigo, string Nombre, string? Marca,
        decimal Stock, int Ideal, decimal Faltan, string Unidad, int? UxB)
    {
        /// <summary>Cajas enteras a pedir (siempre para arriba). Null si no hay UxB o va en kilos.</summary>
        public int? Bultos => UnidadesPorBultoValidas ? (int)Math.Ceiling(Faltan / UxB!.Value) : null;
        /// <summary>Cuantas unidades terminas comprando si pedis esas cajas enteras.</summary>
        public decimal? UnidadesSiPidoBultos => Bultos.HasValue ? Bultos.Value * (decimal)UxB!.Value : null;
        private bool UnidadesPorBultoValidas => Unidad == "u" && UxB is > 0 && Faltan > 0;
    }

    /// <summary>Los que estan por debajo del ideal JUSTO AHORA.</summary>
    private async Task<List<FilaPedido>> FilasPedidoDeAhoraAsync(string? marca, string? q, string? categoria)
    {
        var prods = await CargarProductosAsync(marca, q, categoria);
        return prods
            .Select(p => new FilaPedido(p.Sku, p.Nombre, p.Marca, StockDe(p), p.StockIdeal ?? 0,
                Faltante(p.StockIdeal, p.StockPiso, StockDe(p)), UnidadDe(p.Categoria), p.UxB))
            .Where(x => x.Faltan > 0)
            .OrderBy(x => x.Marca).ThenBy(x => x.Nombre)
            .ToList();
    }

    /// <summary>La lista de "para pedir" acumulada. Incluye los ya repuestos (siguen anotados
    /// hasta que alguien los marque), pero para el Excel se piden solo los que todavia faltan.</summary>
    private async Task<List<FilaPedido>> FilasPedidoDePendientesAsync(string? marca, string? q)
    {
        await _faltantes.EngancharAsync();

        var filas = await _db.CafeStockFaltantes.AsNoTracking()
            .Where(f => f.Estado == "PENDIENTE" || f.Estado == "ARMANDO")
            .Select(f => new
            {
                f.IdealAlDetectar,
                Codigo = f.Producto!.Sku,
                f.Producto.Nombre,
                Marca = f.Producto.Marca ?? (f.Producto.MarcaNav != null ? f.Producto.MarcaNav.Nombre : null),
                f.Producto.Categoria,
                f.Producto.StockUnidades,
                f.Producto.StockGramos,
                IdealAhora = f.Producto.StockIdeal,
                PisoAhora = f.Producto.StockPiso,
                f.Producto.UxB,
            })
            .ToListAsync();

        if (!string.IsNullOrWhiteSpace(marca))
            filas = filas.Where(f => string.Equals(f.Marca, marca.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        if (!string.IsNullOrWhiteSpace(q))
        {
            var t = q.Trim();
            filas = filas.Where(f =>
                f.Nombre.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                (f.Codigo ?? "").Contains(t, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        return filas
            .Select(f =>
            {
                var stock = StockFaltantesService.StockDe(f.Categoria, f.StockUnidades, f.StockGramos);
                var ideal = f.IdealAhora ?? f.IdealAlDetectar;
                return new FilaPedido(f.Codigo, f.Nombre, f.Marca, stock, ideal,
                    StockFaltantesService.CuantoPedir(ideal, f.PisoAhora, stock),
                    StockFaltantesService.UnidadDe(f.Categoria), f.UxB);
            })
            .Where(x => x.Faltan > 0)
            .OrderBy(x => x.Marca).ThenBy(x => x.Nombre)
            .ToList();
    }

    // ───────────────────────── EXCEL DE CONFIGURACION ─────────────────────────

    /// <summary>GET /api/stock/ideal/export — Excel para cargar los ideales de a muchos.</summary>
    [HttpGet("export")]
    public async Task<IActionResult> Export()
    {
        var prods = await CargarProductosAsync(null, null, null);

        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Stock ideal");

        var headers = new[] { "id", "codigo", "descripcion", "marca", "stock_actual", "stock_ideal", "stock_piso", "unidad" };
        for (int i = 0; i < headers.Length; i++)
        {
            var cell = ws.Cell(1, i + 1);
            cell.Value = headers[i];
            cell.Style.Font.Bold = true;
            cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            cell.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            // La columna editable en amarillo; las de solo-lectura en gris.
            // Las DOS editables (ideal y piso) en amarillo; el resto en gris.
            cell.Style.Fill.BackgroundColor = (i == 5 || i == 6)
                ? XLColor.FromHtml("#fef08a") : XLColor.FromHtml("#e5e7eb");
        }
        ws.Cell(1, 1).GetComment().AddText("NO TOCAR. Se usa para emparejar el producto al subir el Excel.");
        ws.Cell(1, 2).GetComment().AddText("Codigo del producto (referencia, no se modifica).");
        ws.Cell(1, 5).GetComment().AddText("Stock actual (referencia, no se modifica).");
        ws.Cell(1, 6).GetComment().AddText("EDITA ACA. Cuantas unidades queres tener siempre (a eso se repone).");
        ws.Cell(1, 7).GetComment().AddText("EDITA ACA. El aviso salta cuando el stock baja de este numero. Vacio = avisa apenas baja del ideal.");

        int r = 2;
        foreach (var p in prods)
        {
            ws.Cell(r, 1).Value = p.Id;
            ws.Cell(r, 2).Value = p.Sku ?? "";
            ws.Cell(r, 3).Value = p.Nombre;
            ws.Cell(r, 4).Value = p.Marca ?? "";
            ws.Cell(r, 5).Value = StockDe(p);
            if (p.StockIdeal.HasValue) ws.Cell(r, 6).Value = p.StockIdeal.Value;
            if (p.StockPiso.HasValue) ws.Cell(r, 7).Value = p.StockPiso.Value;
            ws.Cell(r, 8).Value = UnidadDe(p.Categoria) == "kg" ? "kilos" : "unidades";
            ws.Cell(r, 8).Style.Fill.BackgroundColor = XLColor.FromHtml("#f9fafb");
            for (int c = 1; c <= 5; c++) ws.Cell(r, c).Style.Fill.BackgroundColor = XLColor.FromHtml("#f9fafb");
            r++;
        }

        ws.SheetView.FreezeRows(1);
        ws.Columns().AdjustToContents();
        foreach (var c in ws.Columns()) if (c.Width < 12) c.Width = 12;
        ws.Column(3).Width = 45;

        var info = wb.Worksheets.Add("LEEME");
        info.Cell(1, 1).Value = "COMO CARGAR EL STOCK IDEAL";
        info.Cell(1, 1).Style.Font.Bold = true;
        info.Cell(1, 1).Style.Font.FontSize = 14;
        int rr = 3;
        void L(string t, bool bold = false) { var cc = info.Cell(rr, 1); cc.Value = t; cc.Style.Font.Bold = bold; rr++; }
        L("1) Edita SOLO la columna amarilla 'stock_ideal' en la hoja 'Stock ideal'.");
        L("2) 'stock_ideal': cuantas unidades queres tener SIEMPRE de ese producto. A eso se repone.");
        L("3) 'stock_piso': cuando el stock baja de ese numero, salta el aviso.");
        L("   Ejemplo: ideal 100 y piso 10 → mientras tengas mas de 10 no te molesta; cuando");
        L("   quedan 10 o menos aparece en Faltantes y te dice que pidas hasta llegar a 100.");
        L("   Si dejas el piso VACIO, avisa apenas bajas del ideal (puede ser mucho ruido).");
        L("4) Deja el ideal VACIO para no controlar ese producto (no aparece nunca en Faltantes).");
        L("   Mira la columna 'unidad': el cafe se cuenta en KILOS y todo lo demas en UNIDADES.");
        L("5) NO cambies la columna 'id' (se usa para reconocer cada producto).");
        L("6) Podes borrar las filas de los productos que no queres tocar: solo se aplican los que dejes.");
        L("7) Guarda el archivo y subilo con el boton 'Subir Excel'. Antes de aplicar vas a ver una vista previa.");
        L("");
        L("OJO: esto NO es el 'stock minimo para MeLi'.", true);
        L("El stock minimo para MeLi son unidades que se le esconden a Mercado Libre.");
        L("El stock ideal es solo para saber cuanto pedirle al proveedor. Son dos numeros distintos.");
        info.Columns().AdjustToContents();

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return File(ms.ToArray(),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            $"stock-ideal-{DateTime.UtcNow.AddHours(-3):yyyyMMdd-HHmm}.xlsx");
    }

    // ───────────────────────── PREVIEW / APPLY ─────────────────────────

    /// <summary>POST /api/stock/ideal/preview — dry-run del Excel editado. NO toca la base.</summary>
    [HttpPost("preview")]
    public async Task<IActionResult> Preview(IFormFile file)
    {
        var (cambios, errores, noEncontrados, totalFilas) = await LeerExcelAsync(file);
        if (cambios is null) return BadRequest(new { error = errores.FirstOrDefault() ?? "No se pudo leer el archivo." });

        return Ok(new StockIdealPreviewDto(
            totalFilas,
            SinCambios: totalFilas - cambios.Count - noEncontrados,
            Asignan: cambios.Count(c => c.Asigna),
            Quitan: cambios.Count(c => c.Quita),
            NoEncontrados: noEncontrados,
            Cambios: cambios,
            Errores: errores));
    }

    /// <summary>POST /api/stock/ideal/apply — aplica los cambios del Excel.</summary>
    [HttpPost("apply")]
    public async Task<IActionResult> Apply(IFormFile file)
    {
        var (cambios, errores, noEncontrados, _) = await LeerExcelAsync(file);
        if (cambios is null) return BadRequest(new { error = errores.FirstOrDefault() ?? "No se pudo leer el archivo." });

        var ids = cambios.Select(c => c.ProductoId).ToList();
        var prods = await _db.CafeProductos.Where(p => ids.Contains(p.Id)).ToListAsync();
        var dic = prods.ToDictionary(p => p.Id);

        int actualizados = 0, quitados = 0;
        foreach (var c in cambios)
        {
            if (!dic.TryGetValue(c.ProductoId, out var p)) continue;
            p.StockIdeal = c.IdealNuevo;
            p.StockPiso = c.PisoNuevo;
            p.UpdatedAt = DateTime.UtcNow;
            if (c.IdealNuevo.HasValue) actualizados++; else quitados++;
        }

        if (actualizados > 0 || quitados > 0) await _db.SaveChangesAsync();
        return Ok(new StockIdealApplyResultDto(actualizados, quitados, noEncontrados, errores));
    }

    /// <summary>Lee el Excel y arma la lista de cambios (sin tocar la base). Devuelve null en Cambios
    /// si el archivo no se pudo abrir. Filas cuyo ideal no cambia respecto de la base: se descartan.</summary>
    private async Task<(List<StockIdealCambioDto>? Cambios, List<string> Errores, int NoEncontrados, int TotalFilas)>
        LeerExcelAsync(IFormFile file)
    {
        var errores = new List<string>();
        if (file is null || file.Length == 0)
            return (null, new List<string> { "No llegó ningún archivo." }, 0, 0);

        XLWorkbook wb;
        try
        {
            using var input = new MemoryStream();
            await file.CopyToAsync(input);
            input.Position = 0;
            wb = new XLWorkbook(input);
        }
        catch (Exception ex)
        {
            return (null, new List<string> { $"No se pudo abrir el Excel: {ex.Message}" }, 0, 0);
        }

        using (wb)
        {
            var ws = wb.Worksheets.FirstOrDefault(w => w.Name.Equals("Stock ideal", StringComparison.OrdinalIgnoreCase))
                     ?? wb.Worksheets.FirstOrDefault();
            if (ws is null)
                return (null, new List<string> { "El Excel no tiene ninguna hoja." }, 0, 0);

            // Mapa de columnas por nombre de encabezado (fila 1), para aguantar que las muevan de lugar.
            var cols = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var cell in ws.Row(1).CellsUsed())
            {
                var name = cell.GetString().Trim();
                if (!string.IsNullOrEmpty(name) && !cols.ContainsKey(name)) cols[name] = cell.Address.ColumnNumber;
            }
            if (!cols.ContainsKey("id") && !cols.ContainsKey("codigo"))
                return (null, new List<string> { "El Excel no tiene la columna 'id' ni 'codigo'. Bajá el Excel de nuevo y editá ese." }, 0, 0);
            if (!cols.ContainsKey("stock_ideal"))
                return (null, new List<string> { "El Excel no tiene la columna 'stock_ideal'. Bajá el Excel de nuevo y editá ese." }, 0, 0);

            int colId = cols.GetValueOrDefault("id");
            int colCodigo = cols.GetValueOrDefault("codigo");
            int colIdeal = cols["stock_ideal"];
            // 2026-09-02: el piso es opcional — un Excel bajado antes de que existiera sigue sirviendo.
            int colPiso = cols.GetValueOrDefault("stock_piso");

            // Base actual, para comparar. Traigo todos los activos: son pocos miles.
            var todos = await _db.CafeProductos.AsNoTracking()
                .Where(p => p.IsActive)
                .Select(p => new { p.Id, p.Sku, p.Nombre, p.StockIdeal, p.StockPiso })
                .ToListAsync();
            var porId = todos.ToDictionary(p => p.Id);
            var porSku = todos.Where(p => !string.IsNullOrWhiteSpace(p.Sku))
                .GroupBy(p => p.Sku!.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var cambios = new List<StockIdealCambioDto>();
            var vistos = new HashSet<int>();
            int noEncontrados = 0, totalFilas = 0;
            var ultimaFila = ws.LastRowUsed()?.RowNumber() ?? 1;

            for (int r = 2; r <= ultimaFila; r++)
            {
                var row = ws.Row(r);
                if (row.IsEmpty()) continue;

                // Emparejar: primero por id, si no hay, por codigo.
                dynamic? prod = null;
                if (colId > 0)
                {
                    var raw = row.Cell(colId).GetString().Trim();
                    if (int.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out var pid)
                        && porId.TryGetValue(pid, out var byId)) prod = byId;
                }
                if (prod is null && colCodigo > 0)
                {
                    var sku = row.Cell(colCodigo).GetString().Trim();
                    if (!string.IsNullOrWhiteSpace(sku) && porSku.TryGetValue(sku, out var bySku)) prod = bySku;
                }

                totalFilas++;
                if (prod is null) { noEncontrados++; continue; }

                int prodId = (int)prod.Id;
                if (!vistos.Add(prodId))
                {
                    errores.Add($"Fila {r}: el producto aparece más de una vez, se toma la primera.");
                    continue;
                }

                // Celda vacia => sacar ese numero (null). Numero (incluye 0) => asignar.
                // Devuelve (ok, valor). ok=false cuando lo escrito no es un numero.
                (bool ok, int? valor) LeerNumero(int columna)
                {
                    if (columna <= 0) return (true, null);
                    var txt = row.Cell(columna).GetString().Trim();
                    if (string.IsNullOrWhiteSpace(txt)) return (true, null);
                    if (decimal.TryParse(txt.Replace(".", "").Replace(",", "."),
                            NumberStyles.Any, CultureInfo.InvariantCulture, out var d))
                        return (true, Math.Max(0, (int)Math.Round(d)));
                    errores.Add($"Fila {r}: '{txt}' no es un número, se ignora esa fila.");
                    return (false, null);
                }

                var (okIdeal, nuevo) = LeerNumero(colIdeal);
                if (!okIdeal) continue;
                var (okPiso, nuevoPiso) = LeerNumero(colPiso);
                if (!okPiso) continue;

                int? viejo = (int?)prod.StockIdeal;
                int? viejoPiso = (int?)prod.StockPiso;
                // Si el Excel no trae la columna del piso, el piso NO se toca.
                if (colPiso <= 0) nuevoPiso = viejoPiso;

                if (viejo == nuevo && viejoPiso == nuevoPiso) continue;

                cambios.Add(new StockIdealCambioDto(
                    prodId, (string?)prod.Sku, (string)prod.Nombre,
                    viejo, nuevo, Asigna: nuevo.HasValue, Quita: !nuevo.HasValue,
                    PisoViejo: viejoPiso, PisoNuevo: nuevoPiso));
            }

            return (cambios, errores, noEncontrados, totalFilas);
        }
    }
}
