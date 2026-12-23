using Api.Data;
using Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class DashboardController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly MapeoEntregasService _entregas;

    public DashboardController(AppDbContext db, MapeoEntregasService entregas)
    {
        _db = db;
        _entregas = entregas;
    }

    /// <summary>
    /// Devuelve la sumatoria de kg de café vendidos en el mes actual desde el módulo
    /// Café (tablas Cafe_Ventas + Cafe_VentaItems). Suma los GramosDescontados de los
    /// items con Categoria='CAFE' de ventas no anuladas del mes en curso y los convierte
    /// a kg. Cuenta también cuántos items y cuántas ventas distintas.
    /// </summary>
    [HttpGet("coffee-monthly-kg")]
    public async Task<IActionResult> GetCoffeeMonthlyKg()
    {
        var now = DateTime.UtcNow;
        var monthStart = new DateTime(now.Year, now.Month, 1);
        var nextMonthStart = monthStart.AddMonths(1);

        // Items de ventas Café no anuladas, en el mes actual, con categoría "CAFE".
        // GramosDescontados ya viene calculado por línea (formato 1KG/MEDIO/CUARTO * cantidad).
        var rows = await _db.CafeVentaItems
            .Where(i => i.VentaNav != null
                        && i.VentaNav.Estado != "anulado"
                        && i.VentaNav.Fecha >= monthStart
                        && i.VentaNav.Fecha < nextMonthStart
                        // 2026-10-06: cotización + su factura = la misma venta. Cuenta la cotización
                        // (fecha en que se vendió); antes sumaba las dos.
                        && !(i.VentaNav.OrigenVentaId != null && _db.CafeVentas.Any(o => o.Id == i.VentaNav.OrigenVentaId
                               && o.FacturadaComoVentaId == i.VentaNav.Id && o.Estado != "anulado"))
                        && i.Categoria == "CAFE"
                        // 2026-09-29: el café tercerizado (FT) no suma a la balanza.
                        && !(i.ProductoNav != null && i.ProductoNav.Tercerizado))
            .Select(i => new { i.GramosDescontados, i.VentaId })
            .ToListAsync();

        var gramosTotal = rows.Sum(r => r.GramosDescontados);
        var kgTotal = gramosTotal / 1000m;
        var items = rows.Count;
        var sales = rows.Select(r => r.VentaId).Distinct().Count();

        return Ok(new
        {
            kgTotal = Math.Round(kgTotal, 3),
            items,
            sales,
            periodStart = monthStart,
            periodEnd = nextMonthStart.AddMilliseconds(-1),
            generatedAt = DateTime.UtcNow
        });
    }

    /// <summary>
    /// 2026-06-05: Histórico de kg de café por mes (últimos N meses, default 12).
    /// Para mostrar tooltip al hover sobre la balanza del dashboard.
    /// </summary>
    [HttpGet("coffee-monthly-kg-historico")]
    public async Task<IActionResult> GetCoffeeMonthlyKgHistorico([FromQuery] int meses = 12)
    {
        meses = Math.Clamp(meses, 1, 24);
        var now = DateTime.UtcNow;
        var hasta = new DateTime(now.Year, now.Month, 1).AddMonths(1);
        var desde = hasta.AddMonths(-meses);

        // Agregar por mes
        var rows = await _db.CafeVentaItems
            .Where(i => i.VentaNav != null
                        && i.VentaNav.Estado != "anulado"
                        && i.VentaNav.Fecha >= desde
                        && i.VentaNav.Fecha < hasta
                        // 2026-10-06: cotización + su factura = la misma venta. Cuenta la cotización
                        // (fecha en que se vendió); antes sumaba las dos.
                        && !(i.VentaNav.OrigenVentaId != null && _db.CafeVentas.Any(o => o.Id == i.VentaNav.OrigenVentaId
                               && o.FacturadaComoVentaId == i.VentaNav.Id && o.Estado != "anulado"))
                        && i.Categoria == "CAFE"
                        && !(i.ProductoNav != null && i.ProductoNav.Tercerizado))
            .Select(i => new { i.GramosDescontados, i.VentaNav!.Fecha })
            .ToListAsync();

        var grouped = rows
            .GroupBy(r => new { r.Fecha.Year, r.Fecha.Month })
            .Select(g => new
            {
                year = g.Key.Year,
                month = g.Key.Month,
                kgTotal = Math.Round(g.Sum(x => x.GramosDescontados) / 1000m, 2),
                items = g.Count()
            })
            .OrderByDescending(x => x.year).ThenByDescending(x => x.month)
            .ToList();

        // Rellenar meses sin ventas con 0 (para que aparezcan en el tooltip)
        var resultado = new List<object>();
        for (int i = 0; i < meses; i++)
        {
            var d = hasta.AddMonths(-i - 1);
            var found = grouped.FirstOrDefault(g => g.year == d.Year && g.month == d.Month);
            resultado.Add(new
            {
                year = d.Year,
                month = d.Month,
                periodStart = d,
                kgTotal = found?.kgTotal ?? 0m,
                items = found?.items ?? 0
            });
        }

        return Ok(resultado);
    }

    /// <summary>
    /// Stock total de café disponible (en kg) desde el módulo Café (Cafe_Productos).
    /// Suma StockGramos de todos los productos con Categoria='CAFE' y activos, y lo
    /// convierte a kg. Cuenta variedades totales y cuántas tienen stock > 0.
    /// </summary>
    [HttpGet("coffee-stock-kg")]
    public async Task<IActionResult> GetCoffeeStockKg()
    {
        var rows = await _db.CafeProductos
            .Where(p => p.IsActive && p.Categoria == "CAFE")
            .Select(p => new { p.Id, p.Nombre, p.StockGramos })
            .ToListAsync();

        decimal kgTotal = rows.Sum(r => r.StockGramos) / 1000m;
        int variedades = rows.Count;
        int conStock = rows.Count(r => r.StockGramos > 0m);

        return Ok(new
        {
            kgTotal = Math.Round(kgTotal, 3),
            variedades,
            variedadesConStock = conStock,
            generatedAt = DateTime.UtcNow
        });
    }

    /// <summary>
    /// 2026-07-08: Espacio en disco del servidor para el chip del dashboard.
    /// La API a propósito NO ve el disco del host (el container no monta /proc por
    /// seguridad), así que NO lo calcula acá. El robot de limpieza de las 2 AM
    /// (/usr/local/bin/docker-cache-cleanup.sh) mide el disco por fuera y lo guarda en
    /// AppSettings['system.disk.stats'] como JSON ({totalGb,usedGb,freeGb,pct,at}).
    /// Este endpoint solo devuelve ese JSON tal cual (o null si todavía no se registró).
    /// </summary>
    [HttpGet("disk-usage")]
    public async Task<IActionResult> GetDiskUsage()
    {
        var s = await _db.AppSettings.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Key == "system.disk.stats");
        if (s is null || string.IsNullOrWhiteSpace(s.Value))
            return Ok((object?)null);
        return Content(s.Value, "application/json");
    }

    /// <summary>
    /// Resumen financiero del dashboard, vinculado al módulo Café (Cafe_Ventas):
    /// - Ventas del mes en curso (suma de Total + cantidad de comprobantes,
    ///   incluye cotización/proforma/FA/FB/FC, excluye anuladas).
    /// - Saldos pendientes de cobro: ventas no pagadas, no anuladas, con cliente asignado
    ///   (consumidor final sin pagar lo descartamos — generalmente es venta cash que el
    ///   operador no marcó).
    /// </summary>
    [HttpGet("sales-summary")]
    public async Task<IActionResult> GetSalesSummary()
    {
        var now = DateTime.UtcNow;
        var monthStart = new DateTime(now.Year, now.Month, 1);
        var nextMonthStart = monthStart.AddMonths(1);

        // Ventas del mes (no anuladas) — todas: cotización, proforma, FA, FB, FC.
        var monthlySales = await _db.CafeVentas
            .Where(s => s.Estado != "anulado"
                        && s.Fecha >= monthStart
                        && s.Fecha < nextMonthStart)
            .GroupBy(_ => 1)
            .Select(g => new { Total = g.Sum(s => s.Total), Count = g.Count() })
            .FirstOrDefaultAsync();

        // Saldos a cobrar: ventas no anuladas, no pagadas, con cliente asignado.
        var clientBalance = await _db.CafeVentas
            .Where(s => s.Estado != "anulado" && !s.IsPaid && s.ClienteId != null)
            .GroupBy(_ => 1)
            .Select(g => new
            {
                Total = g.Sum(s => s.Total),
                Count = g.Count(),
                DistinctClients = g.Select(s => s.ClienteId).Distinct().Count()
            })
            .FirstOrDefaultAsync();

        return Ok(new
        {
            monthlySalesTotal = monthlySales?.Total ?? 0m,
            monthlySalesCount = monthlySales?.Count ?? 0,
            clientBalanceTotal = clientBalance?.Total ?? 0m,
            clientBalanceCount = clientBalance?.Count ?? 0,
            clientsWithBalance = clientBalance?.DistinctClients ?? 0,
            periodStart = monthStart,
            periodEnd = nextMonthStart.AddMilliseconds(-1),
            generatedAt = DateTime.UtcNow
        });
    }

    /// <summary>
    /// 2026-07-04: Historial de ventas de los últimos N meses (default 12) para el mini
    /// gráfico de la card "Ventas del mes". Por cada mes devuelve el desglose entre
    /// cotizaciones (X/PRO — sin IVA por definición) y facturas (FA/FB/FC — con y sin IVA).
    ///
    /// Para "sin IVA" de facturas: preferimos ArcaImpNeto (autoritativo, lo que ARCA registró).
    /// Cuando es null (facturas viejas pre-2026-05-15) hacemos fallback a Subtotal - Descuento.
    /// </summary>
    public record MonthlySalesPointDto(
        int Year, int Month, string MonthLabel,
        decimal TotalGeneral, int TotalCount,
        decimal CotizacionesTotal, int CotizacionesCount,
        decimal FacturasConIva, decimal FacturasSinIva, int FacturasCount);

    [HttpGet("monthly-sales-history")]
    public async Task<IActionResult> GetMonthlySalesHistory([FromQuery] int months = 12)
    {
        if (months < 1) months = 1;
        if (months > 24) months = 24;

        var arNow = DateTime.UtcNow.AddHours(-3);
        var startMonth = new DateTime(arNow.Year, arNow.Month, 1).AddMonths(-(months - 1));
        var startMonthUtc = startMonth.AddHours(3); // 00:00 ART → 03:00 UTC (aprox — sirve para filtro)

        // Traemos los campos minimos que necesitamos para calcular todo en memoria.
        var raw = await _db.CafeVentas
            .Where(v => v.Estado != "anulado" && v.Fecha >= startMonth)
            .Select(v => new
            {
                v.Fecha,
                v.TipoComprobante,
                v.Total,
                v.Subtotal,
                v.Descuento,
                v.ArcaImpNeto,
                v.ArcaImpTotal
            })
            .ToListAsync();

        var esFactura = new HashSet<string> { "FA", "FB", "FC" };
        var esCotiz = new HashSet<string> { "X", "PRO" };
        var cultura = new System.Globalization.CultureInfo("es-AR");

        var byMonth = raw
            .GroupBy(v => new { v.Fecha.Year, v.Fecha.Month })
            .ToDictionary(g => (g.Key.Year, g.Key.Month), g => g.ToList());

        var result = new List<MonthlySalesPointDto>();
        for (int i = 0; i < months; i++)
        {
            var m = startMonth.AddMonths(i);
            var key = (m.Year, m.Month);
            byMonth.TryGetValue(key, out var ventas);
            ventas ??= new();

            decimal totalGeneral = 0m;
            int totalCount = 0;
            decimal cotizTotal = 0m;
            int cotizCount = 0;
            decimal facConIva = 0m;
            decimal facSinIva = 0m;
            int facCount = 0;

            foreach (var v in ventas)
            {
                totalGeneral += v.Total;
                totalCount++;
                var tc = (v.TipoComprobante ?? "").ToUpperInvariant();
                if (esCotiz.Contains(tc))
                {
                    cotizTotal += v.Total;
                    cotizCount++;
                }
                else if (esFactura.Contains(tc))
                {
                    // Preferimos ArcaImpTotal (con IVA autoritativo). Fallback: Total.
                    facConIva += v.ArcaImpTotal ?? v.Total;
                    // Preferimos ArcaImpNeto. Fallback: Subtotal - Descuento.
                    facSinIva += v.ArcaImpNeto ?? (v.Subtotal - v.Descuento);
                    facCount++;
                }
            }

            var label = m.ToString("MMM yyyy", cultura);
            result.Add(new MonthlySalesPointDto(
                m.Year, m.Month, label,
                totalGeneral, totalCount,
                cotizTotal, cotizCount,
                facConIva, facSinIva, facCount));
        }

        return Ok(result);
    }

    // ════════════════════════════════════════════════════════════════════════════════
    // 2026-06-25: Dashboard NUEVO — el "Equipo trabajando ahora" y el "Resumen del día"
    // ════════════════════════════════════════════════════════════════════════════════

    public record DashboardEquipoItem(
        int NomEmpleadoId, string Nombre, string? ApodoKiosko, string? ApodoRepartidor,
        string Estado, string? HoraEntrada, string? HoraSalida, string? Trabajado,
        decimal PorRendir, decimal Pagado, decimal LeDebo, bool TieneRepartidor,
        // 2026-06-26: desglose para mandar al admin a la pantalla de aprobación correcta.
        decimal PorRendirVentas = 0, decimal PorRendirAlquiler = 0,
        // 2026-07-04: carga operativa del repartidor (entregas + alquileres del dia).
        int VentasPendientes = 0, int VentasEntregadasHoy = 0,
        int AlqEntregadosHoy = 0, int AlqRetiradosHoy = 0,
        // 2026-08-15: la ruta de HOY del repartidor, contada sobre las mismas paradas que se ven
        // en el mapa (no sobre cada modulo por separado), asi los numeros de las dos pantallas
        // coinciden siempre. Y por donde va: el ultimo domicilio que marco entregado y a que hora.
        int RutaEntregadas = 0, int RutaFaltan = 0,
        // 2026-09-02: paradas cerradas SIN entregar (canceladas, "no encontro", o MeLi aviso que no
        // se entrego). No cuentan como entregadas ni como pendientes: ya no hay nada que hacer.
        int RutaNoEntregadas = 0,
        string? UltimoDomicilio = null, string? UltimaEntregaHora = null,
        // Minutos desde la última entrega. Si pasa mucho tiempo, algo le pasó (se trabó, se le
        // rompió algo, se olvidó de marcar) y conviene llamarlo. -1 = todavía no entregó nada.
        int MinutosSinMarcar = -1,
        // 2026-11-10: hora (Argentina, "HH:mm") de cada parada que entregó hoy, para dibujar los
        // puntitos en la rayita del día del Dashboard nuevo. Mismas paradas que RutaEntregadas.
        List<string>? EntregasHoras = null,
        // 2026-11-11 (2ª): lo que hay que pagarle HOY (o quedó atrasado) según la fecha de pago de
        // sus extras (feriado, horas extra, comisión, plus, aguinaldo).
        decimal PagarHoy = 0, string? PagarHoyDetalle = null, string? PagarHoyTipo = null,
        int PagarHoyAnio = 0, int PagarHoyMes = 0, bool PagarHoyAtrasado = false,
        // 2026-11-16: "Equipo hoy" sin contradicciones (pedido del dueño).
        // ActivoHoy = hizo algo hoy en el sistema (o MeLi le marcó una entrega): si no fichó, NO es "no vino".
        bool ActivoHoy = false,
        // Último día de vacaciones aprobadas si hoy está de vacaciones.
        DateTime? VacacionesHasta = null,
        // Tareas del depósito a su nombre sin terminar (y sus títulos, para el cartelito).
        int TareasPendientes = 0, string? TareasDetalle = null,
        // Cobros en la calle sin aprobar: cuántos y de qué día es el más viejo (hora argentina).
        int CobrosARendir = 0, DateTime? RendirDesde = null,
        // Último día (antes de hoy, últimos 7) que fichó la entrada y no la salida.
        DateTime? SalidaSinFichar = null,
        // Paradas de hoy por tipo: así se ve que los Flex también cuentan.
        int RutaFlex = 0, int RutaMe1 = 0, int RutaVentas = 0, int RutaAlquiler = 0, int RutaOtras = 0,
        // 2026-11-20: con qué vehículo salió hoy (lo elige el repartidor en su celu). null = no eligió.
        string? Coche = null);

    // 2026-06-25: orden fijo pedido por Osmar — repartidores primero (alexis, walter,
    // benjamin, gonzalo, rodrigo), después oficina (osmar, german, gabriel, miguel).
    // Match por la primera palabra del nombre, sin acentos.
    private static readonly string[] _ordenEquipo = new[]
    {
        "alexis", "walter", "benjamin", "gonzalo", "rodrigo",
        "osmar", "german", "gabriel", "miguel"
    };
    private static int OrdenPersonalizado(string nombre)
    {
        if (string.IsNullOrWhiteSpace(nombre)) return int.MaxValue;
        var first = nombre.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
        // Normalize → quitar acentos → lowercase
        var sb = new System.Text.StringBuilder();
        foreach (var c in first.Normalize(System.Text.NormalizationForm.FormD))
        {
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
                sb.Append(c);
        }
        var normalized = sb.ToString().ToLowerInvariant();
        var idx = Array.IndexOf(_ordenEquipo, normalized);
        return idx >= 0 ? idx : int.MaxValue;
    }

    /// <summary>
    /// 2026-06-25: Devuelve el estado actual del equipo cruzando las 3 tablas
    /// (nominas + fichaje + repartidores) por NomEmpleadoId. Para cada empleado activo
    /// devuelve: estado de fichaje del día, hora entrada/salida, tiempo trabajado,
    /// monto pendiente de rendir (si es repartidor), pagado del mes, y le-debo (neto
    /// liquidado − pagado).
    /// </summary>
    [HttpGet("equipo-dia")]
    public async Task<IActionResult> GetEquipoDia()
    {
        var arNow = DateTime.UtcNow.AddHours(-3);
        var hoy = arNow.Date;
        var anio = arNow.Year;
        var mes = arNow.Month;

        var emps = await _db.NomEmpleados.Where(e => e.IsActive).ToListAsync();
        var fichas = await _db.HorasExtrasEmpleados.Where(f => f.NomEmpleadoId != null).ToListAsync();
        var repartidores = await _db.CafeRepartidores.Where(r => r.NomEmpleadoId != null).ToListAsync();
        var fichaIds = fichas.Select(f => f.Id).ToList();
        var regsHoy = await _db.HorasExtrasRegistros.Where(r => r.Fecha == hoy && fichaIds.Contains(r.EmpleadoId)).ToListAsync();
        var repIds = repartidores.Select(r => r.Id).ToList();
        var pendientesRepartidor = await _db.CafeCobranzasPendientes
            .Where(p => p.Estado == "PENDIENTE" && repIds.Contains(p.RepartidorId))
            .GroupBy(p => p.RepartidorId)
            .Select(g => new { RepartidorId = g.Key, Total = g.Sum(x => x.Importe), Cnt = g.Count(), Desde = g.Min(x => x.CreatedAt) })
            .ToListAsync();
        // 2026-06-26: sumar también lo pendiente de rendir de ALQUILERES (mismo repartidor).
        var pendientesAlqRepartidor = await _db.AlqCobranzasPendientes
            .Where(p => p.Estado == "PENDIENTE" && repIds.Contains(p.RepartidorId))
            .GroupBy(p => p.RepartidorId)
            .Select(g => new { RepartidorId = g.Key, Total = g.Sum(x => x.Importe), Cnt = g.Count(), Desde = g.Min(x => x.CreatedAt) })
            .ToListAsync();
        // 2026-07-04: contadores de carga por repartidor para el card del dashboard.
        // Ventas pendientes = escaneadas via QR por el repartidor pero aun sin entregar.
        // Ventas/Alquileres entregados-retirados HOY = fecha ART entre 00:00 y 23:59.
        var hoyUtcDesde = hoy.AddHours(3);       // 00:00 ART -> 03:00 UTC
        var hoyUtcHasta = hoyUtcDesde.AddDays(1);

        var ventasPendByRep = new Dictionary<int, int>();
        var ventasEntHoyByRep = new Dictionary<int, int>();
        var alqEntByRep = new Dictionary<int, int>();
        var alqRetByRep = new Dictionary<int, int>();

        // 2026-08-15: ruta del dia por repartidor, contada sobre las MISMAS paradas del mapa.
        // Antes cada modulo contaba lo suyo (ventas por un lado, alquileres por otro) y los envios
        // de MercadoLibre no se contaban en ningun lado, asi que la tarjeta nunca decia cuanto le
        // faltaba de verdad. Ahora sale del mapa: entregadas, cuantas faltan, y donde estuvo por
        // ultima vez. Un MapeoDriver es el chofer del mapa; CafeRepartidorId lo ata al repartidor real.
        var rutaEntByRep = new Dictionary<int, int>();
        var rutaNoEntByRep = new Dictionary<int, int>();
        var rutaFaltanByRep = new Dictionary<int, int>();
        var ultimoDomByRep = new Dictionary<int, string>();
        var ultimaHoraByRep = new Dictionary<int, string>();
        var minsSinMarcarByRep = new Dictionary<int, int>();
        var horasEntregaByRep = new Dictionary<int, List<string>>();
        var rutaTiposByRep = new Dictionary<int, (int Flex, int Me1, int Ventas, int Alq, int Otras)>();
        if (repIds.Count > 0)
        {
            var driversMapa = await _db.MapeoDrivers
                .Where(d => d.CafeRepartidorId != null && repIds.Contains(d.CafeRepartidorId!.Value))
                .Select(d => new { d.Id, RepId = d.CafeRepartidorId!.Value })
                .ToListAsync();
            if (driversMapa.Count > 0)
            {
                var repPorDriver = driversMapa.ToDictionary(d => d.Id, d => d.RepId);
                var driverIds = repPorDriver.Keys.ToList();
                // 2026-09-03: "Ruta de hoy" es literal — el mapa ahora tiene días y puede haber
                // paradas armadas para mañana. Sin este filtro, la tarjeta contaría las de otros días.
                var paradas = await _db.MapeoStops
                    .Where(s => s.AssignedDriverId != null && driverIds.Contains(s.AssignedDriverId!.Value)
                             && s.FechaReparto == hoy)
                    .ToListAsync();
                var entregasPorStop = await _entregas.EntregasAsync(paradas);
                var noEntregadas = await _entregas.NoEntregadasAsync(paradas);
                foreach (var grupo in paradas.GroupBy(s => repPorDriver[s.AssignedDriverId!.Value]))
                {
                    var entregadas = grupo.Where(s => entregasPorStop.TryGetValue(s.Id, out var e) && e.HasValue).ToList();
                    // Cerradas sin entregar: no son entregas, pero tampoco le quedan pendientes.
                    var cerradas = grupo.Count(s => !entregasPorStop.TryGetValue(s.Id, out var e2) || !e2.HasValue
                                                    ? noEntregadas.Contains(s.Id) : false);
                    rutaEntByRep[grupo.Key] = entregadas.Count;
                    rutaNoEntByRep[grupo.Key] = cerradas;
                    rutaFaltanByRep[grupo.Key] = grupo.Count() - entregadas.Count - cerradas;
                    rutaTiposByRep[grupo.Key] = (grupo.Count(s => s.Origin == "flex"), grupo.Count(s => s.Origin == "me1"),
                        grupo.Count(s => s.Origin == "venta_cafe"), grupo.Count(s => s.Origin == "alquiler"),
                        grupo.Count(s => s.Origin is not ("flex" or "me1" or "venta_cafe" or "alquiler")));
                    // Las horas se guardan en UTC; en pantalla van en hora de Argentina.
                    horasEntregaByRep[grupo.Key] = entregadas
                        .Select(s => entregasPorStop[s.Id]!.Value)
                        .OrderBy(h => h)
                        .Select(h => h.AddHours(-3).ToString("HH:mm"))
                        .ToList();
                    // La ultima entrega = la de hora mas reciente. Es "por donde anda" el repartidor.
                    var ultima = entregadas
                        .Select(s => new { Stop = s, Hora = entregasPorStop[s.Id]!.Value })
                        .OrderByDescending(x => x.Hora).FirstOrDefault();
                    if (ultima != null)
                    {
                        ultimoDomByRep[grupo.Key] = string.IsNullOrWhiteSpace(ultima.Stop.Alias)
                            ? ultima.Stop.Direccion
                            : $"{ultima.Stop.Alias} — {ultima.Stop.Direccion}";
                        // Las horas se guardan en UTC; el usuario las lee en hora de Argentina.
                        ultimaHoraByRep[grupo.Key] = ultima.Hora.AddHours(-3).ToString("HH:mm");
                        // Hace cuánto que no marca nada (solo tiene sentido si todavía le falta algo).
                        if (grupo.Count() - entregadas.Count > 0)
                            minsSinMarcarByRep[grupo.Key] = (int)Math.Max(0, (DateTime.UtcNow - ultima.Hora).TotalMinutes);
                    }
                }
            }
        }

        if (repIds.Count > 0)
        {
            // Ventas asignadas (QR) sin entregar aun.
            var pendRows = await _db.CafeQrEscaneos
                .Where(e => e.Accion == "cargado" && repIds.Contains(e.RepartidorId))
                .Select(e => new { e.RepartidorId, e.VentaId })
                .Distinct()
                .Join(_db.CafeVentas, x => x.VentaId, v => v.Id,
                    (x, v) => new { x.RepartidorId, v.EntregadoAt, v.Estado })
                .Where(x => x.EntregadoAt == null && x.Estado != "anulado")
                .GroupBy(x => x.RepartidorId)
                .Select(g => new { RepartidorId = g.Key, Cnt = g.Count() })
                .ToListAsync();
            foreach (var r in pendRows) ventasPendByRep[r.RepartidorId] = r.Cnt;

            var ventasHoyRows = await _db.CafeVentas
                .Where(v => v.EntregadoPorRepartidorId != null && repIds.Contains(v.EntregadoPorRepartidorId!.Value)
                    && v.EntregadoAt != null && v.EntregadoAt >= hoyUtcDesde && v.EntregadoAt < hoyUtcHasta)
                .GroupBy(v => v.EntregadoPorRepartidorId!.Value)
                .Select(g => new { RepartidorId = g.Key, Cnt = g.Count() })
                .ToListAsync();
            foreach (var r in ventasHoyRows) ventasEntHoyByRep[r.RepartidorId] = r.Cnt;

            var alqEntRows = await _db.AlqReservas
                .Where(r => r.EntregadoPorRepartidorId != null && repIds.Contains(r.EntregadoPorRepartidorId!.Value)
                    && r.EntregadoAt != null && r.EntregadoAt >= hoyUtcDesde && r.EntregadoAt < hoyUtcHasta)
                .GroupBy(r => r.EntregadoPorRepartidorId!.Value)
                .Select(g => new { RepartidorId = g.Key, Cnt = g.Count() })
                .ToListAsync();
            foreach (var r in alqEntRows) alqEntByRep[r.RepartidorId] = r.Cnt;

            var alqRetRows = await _db.AlqReservas
                .Where(r => r.RetiradoPorRepartidorId != null && repIds.Contains(r.RetiradoPorRepartidorId!.Value)
                    && r.RetiradoAt != null && r.RetiradoAt >= hoyUtcDesde && r.RetiradoAt < hoyUtcHasta)
                .GroupBy(r => r.RetiradoPorRepartidorId!.Value)
                .Select(g => new { RepartidorId = g.Key, Cnt = g.Count() })
                .ToListAsync();
            foreach (var r in alqRetRows) alqRetByRep[r.RepartidorId] = r.Cnt;
        }

        var liqsDelMes = await _db.NomLiquidaciones.Where(l => l.Anio == anio && l.Mes == mes).ToListAsync();
        var liqIds = liqsDelMes.Select(l => l.Id).ToList();
        var pagosDelMes = await _db.NomPagos.Where(p => liqIds.Contains(p.LiquidacionId)).ToListAsync();

        var fichaByEmp = fichas.ToDictionary(f => f.NomEmpleadoId!.Value, f => f);
        var cochesHoy = await HttpContext.RequestServices.GetRequiredService<FlotaService>().CochesHoyAsync();
        var repByEmp = repartidores.GroupBy(r => r.NomEmpleadoId!.Value).ToDictionary(g => g.Key, g => g.First());
        // Ventas y alquiler separados, para mandar al admin a la pantalla de aprobación correcta.
        var pendVentasByRep = pendientesRepartidor.ToDictionary(p => p.RepartidorId, p => p.Total);
        var pendAlqByRep = pendientesAlqRepartidor.ToDictionary(p => p.RepartidorId, p => p.Total);
        var pendByRep = new Dictionary<int, decimal>();
        foreach (var kv in pendVentasByRep) pendByRep[kv.Key] = kv.Value;
        foreach (var a in pendAlqByRep)
            pendByRep[a.Key] = (pendByRep.TryGetValue(a.Key, out var v) ? v : 0m) + a.Value;
        var liqByEmp = liqsDelMes.ToDictionary(l => l.EmpleadoId, l => l);
        var pagosByLiq = pagosDelMes.GroupBy(p => p.LiquidacionId).ToDictionary(g => g.Key, g => g.Sum(x => x.Monto));
        var regByFicha = regsHoy.ToDictionary(r => r.EmpleadoId, r => r);
        // 23/12/2026: salida mandada desde el celu o sin conexión, todavía sin aprobar: igual ya se fue.
        var salidaPendHoy = (await _db.HorasExtrasPendientes.AsNoTracking()
            .Where(p => p.Fecha == hoy && p.Tipo == "SALIDA" && p.Estado == "PENDIENTE").ToListAsync())
            .GroupBy(p => p.EmpleadoId).ToDictionary(g => g.Key, g => g.Max(p => p.Hora));
        var aPagar = await NomExtrasController.APagarHastaAsync(_db, hoy);
        var liqIdsAPagar = aPagar.Values.SelectMany(v => v).Select(v => v.Extra.LiquidacionId).Distinct().ToList();
        var liqsAPagar = await _db.NomLiquidaciones
            .Where(l => liqIdsAPagar.Contains(l.Id))
            .ToDictionaryAsync(l => l.Id, l => new { l.Anio, l.Mes });

        // ── 2026-11-16: lo nuevo de "Equipo hoy" ──
        // Quién hizo algo hoy (mismos movimientos que la columna "Último movimiento", sin las fichadas).
        var activosHoy = (await EquipoFichaController.CargarMovsAsync(_db, hoyUtcDesde, DateTime.UtcNow.AddMinutes(1), null))
            .Where(m => m.Donde != "Fichador").Select(m => m.EmpId).ToHashSet();
        var vacHoy = await _db.NomVacaciones.AsNoTracking()
            .Where(v => v.Estado == "aprobada" && v.Desde <= hoy && v.Hasta >= hoy)
            .Select(v => new { v.EmpleadoId, v.Hasta }).ToListAsync();
        var vacByEmp = vacHoy.GroupBy(v => v.EmpleadoId).ToDictionary(g => g.Key, g => g.Max(x => x.Hasta).Date);
        var tareasPend = await _db.DepTareas.AsNoTracking()
            .Where(t => t.EmpleadoId != null && t.TerminadaAt == null && t.CanceladaAt == null)
            .OrderBy(t => t.CreatedAt)
            .Select(t => new { Emp = t.EmpleadoId!.Value, t.Titulo, t.Para }).ToListAsync();
        var tareasByEmp = tareasPend.GroupBy(t => t.Emp).ToDictionary(g => g.Key, g => g.ToList());
        var semanaAtras = hoy.AddDays(-7);
        var sinSalida = await _db.HorasExtrasRegistros.AsNoTracking()
            .Where(r => r.Fecha < hoy && r.Fecha >= semanaAtras && r.HoraEntrada != null && r.HoraSalida == null && fichaIds.Contains(r.EmpleadoId)
                && !_db.HorasExtrasPendientes.Any(p => p.EmpleadoId == r.EmpleadoId && p.Fecha == r.Fecha && p.Tipo == "SALIDA" && p.Estado == "PENDIENTE"))
            .GroupBy(r => r.EmpleadoId).Select(g => new { g.Key, Ult = g.Max(x => x.Fecha) }).ToListAsync();
        // Solo cuenta si después de ese día no volvió a fichar bien (si no, ya pasó y no molesta).
        var ultimaCompleta = await _db.HorasExtrasRegistros.AsNoTracking()
            .Where(r => r.Fecha < hoy && r.Fecha >= semanaAtras && r.HoraEntrada != null && r.HoraSalida != null && fichaIds.Contains(r.EmpleadoId))
            .GroupBy(r => r.EmpleadoId).Select(g => new { g.Key, Ult = g.Max(x => x.Fecha) }).ToListAsync();
        var completaByFicha = ultimaCompleta.ToDictionary(x => x.Key, x => x.Ult);
        var sinSalidaByFicha = sinSalida
            .Where(x => !completaByFicha.TryGetValue(x.Key, out var c) || c < x.Ult)
            .ToDictionary(x => x.Key, x => x.Ult.Date);
        var cobrosCntByRep = new Dictionary<int, int>();
        var rendirDesdeByRep = new Dictionary<int, DateTime>();
        foreach (var p in pendientesRepartidor.Select(x => (x.RepartidorId, x.Cnt, x.Desde))
                     .Concat(pendientesAlqRepartidor.Select(x => (x.RepartidorId, x.Cnt, x.Desde))))
        {
            cobrosCntByRep[p.RepartidorId] = cobrosCntByRep.GetValueOrDefault(p.RepartidorId) + p.Cnt;
            var d = p.Desde.AddHours(-3).Date;
            if (!rendirDesdeByRep.TryGetValue(p.RepartidorId, out var ya) || d < ya) rendirDesdeByRep[p.RepartidorId] = d;
        }

        var result = emps.Select(e =>
        {
            string estado = "no_ficha";
            string? horaEntrada = null;
            string? horaSalida = null;
            string? trabajado = null;
            string? apodoKiosko = null;
            string? apodoRepartidor = null;

            if (fichaByEmp.TryGetValue(e.Id, out var ficha))
            {
                apodoKiosko = ficha.Nombre;
                if (regByFicha.TryGetValue(ficha.Id, out var reg))
                {
                    // Acá se muestra lo que pasó de verdad (hora real), no la hora fija que cuenta para el pago.
                    var entReal = reg.EntradaReal ?? reg.HoraEntrada;
                    var salReal = reg.HoraSalida.HasValue ? reg.SalidaReal ?? reg.HoraSalida : salidaPendHoy.TryGetValue(ficha.Id, out var sp) ? sp : null;
                    if (entReal.HasValue)
                    {
                        horaEntrada = entReal.Value.ToString(@"hh\:mm");
                        if (salReal.HasValue)
                        {
                            estado = "salio";
                            horaSalida = salReal.Value.ToString(@"hh\:mm");
                            var t = salReal.Value - entReal.Value;
                            trabajado = $"{(int)t.TotalHours}h {t.Minutes}m";
                        }
                        else
                        {
                            estado = "trabajando";
                            var ahora = arNow.TimeOfDay;
                            if (ahora > entReal.Value)
                            {
                                var t = ahora - entReal.Value;
                                trabajado = $"{(int)t.TotalHours}h {t.Minutes}m";
                            }
                        }
                    }
                    else estado = "sin-fichar";
                }
                else estado = "sin-fichar";
            }

            decimal porRendir = 0m, porRendirVentas = 0m, porRendirAlq = 0m;
            int ventasPend = 0, ventasEntHoy = 0, alqEntHoy = 0, alqRetHoy = 0;
            int rutaEnt = 0, rutaFaltan = 0, rutaNoEnt = 0;
            string? ultimoDom = null, ultimaHora = null;
            int minsSinMarcar = -1;
            List<string>? horasEntrega = null;
            bool tieneRepartidor = repByEmp.TryGetValue(e.Id, out var rep);
            (int Flex, int Me1, int Ventas, int Alq, int Otras) rt = default;
            if (rep is not null) rutaTiposByRep.TryGetValue(rep.Id, out rt);
            if (tieneRepartidor && rep != null)
            {
                apodoRepartidor = rep.Nombre;
                if (pendByRep.TryGetValue(rep.Id, out var monto)) porRendir = monto;
                pendVentasByRep.TryGetValue(rep.Id, out porRendirVentas);
                pendAlqByRep.TryGetValue(rep.Id, out porRendirAlq);
                ventasPendByRep.TryGetValue(rep.Id, out ventasPend);
                ventasEntHoyByRep.TryGetValue(rep.Id, out ventasEntHoy);
                alqEntByRep.TryGetValue(rep.Id, out alqEntHoy);
                alqRetByRep.TryGetValue(rep.Id, out alqRetHoy);
                rutaEntByRep.TryGetValue(rep.Id, out rutaEnt);
                rutaNoEntByRep.TryGetValue(rep.Id, out rutaNoEnt);
                rutaFaltanByRep.TryGetValue(rep.Id, out rutaFaltan);
                ultimoDomByRep.TryGetValue(rep.Id, out ultimoDom);
                ultimaHoraByRep.TryGetValue(rep.Id, out ultimaHora);
                if (!minsSinMarcarByRep.TryGetValue(rep.Id, out minsSinMarcar)) minsSinMarcar = -1;
                horasEntregaByRep.TryGetValue(rep.Id, out horasEntrega);
            }

            decimal neto = 0m, pagado = 0m;
            if (liqByEmp.TryGetValue(e.Id, out var liq))
            {
                neto = liq.NetoAPagar;
                pagosByLiq.TryGetValue(liq.Id, out pagado);
            }
            decimal leDebo = neto - pagado;
            if (leDebo < 0) leDebo = 0;

            decimal pagarHoy = 0m; string? pagarDet = null, pagarTipo = null; int pagarAnio = 0, pagarMes = 0; bool atrasado = false;
            if (aPagar.TryGetValue(e.Id, out var lp) && lp.Count > 0)
            {
                pagarHoy = lp.Sum(v => v.Debe);
                atrasado = lp.Any(v => v.Extra.FechaPago < hoy);
                var primero = lp.OrderBy(v => v.Extra.FechaPago).First().Extra;
                pagarTipo = primero.Tipo;
                if (liqsAPagar.TryGetValue(primero.LiquidacionId, out var lq)) { pagarAnio = lq.Anio; pagarMes = lq.Mes; }
                pagarDet = string.Join(" + ", lp.GroupBy(v => v.Extra.Tipo).Select(g =>
                    NomExtrasController.TipoLabel(g.Key).ToLowerInvariant()
                    + (g.Key == "feriado" && g.Count() == 1 && g.First().Extra.Fecha is { } ff ? $" {ff:dd/MM}" : "")));
                if (atrasado)
                    pagarDet += $" · era el {lp.Where(v => v.Extra.FechaPago < hoy).Min(v => v.Extra.FechaPago)!.Value:dd/MM}";
            }

            return new DashboardEquipoItem(
                e.Id, e.Nombre, apodoKiosko, apodoRepartidor,
                estado, horaEntrada, horaSalida, trabajado,
                porRendir, pagado, leDebo, tieneRepartidor,
                porRendirVentas, porRendirAlq,
                ventasPend, ventasEntHoy, alqEntHoy, alqRetHoy,
                rutaEnt, rutaFaltan, rutaNoEnt, ultimoDom, ultimaHora, minsSinMarcar,
                horasEntrega ?? new List<string>(),
                pagarHoy, pagarDet, pagarTipo, pagarAnio, pagarMes, atrasado,
                activosHoy.Contains(e.Id),
                vacByEmp.TryGetValue(e.Id, out var vh) ? vh : null,
                tareasByEmp.TryGetValue(e.Id, out var tl) ? tl.Count : 0,
                tl is null ? null : string.Join("\n", tl.Take(8).Select(t => "· " + t.Titulo + (t.Para == "HOY" ? " (para hoy)" : ""))) + (tl.Count > 8 ? $"\n… y {tl.Count - 8} más" : ""),
                rep is not null && cobrosCntByRep.TryGetValue(rep.Id, out var cc) ? cc : 0,
                rep is not null && rendirDesdeByRep.TryGetValue(rep.Id, out var rd) ? rd : null,
                ficha is not null && sinSalidaByFicha.TryGetValue(ficha.Id, out var ss) ? ss : null,
                rt.Flex, rt.Me1, rt.Ventas, rt.Alq, rt.Otras,
                rep is not null && cochesHoy.TryGetValue(rep.Id, out var coche) ? coche : null);
        })
        .OrderBy(x => OrdenPersonalizado(x.Nombre))
        .ThenBy(x => x.Nombre)
        .ToList();

        var resumen = new
        {
            trabajando = result.Count(r => r.Estado == "trabajando"),
            salio = result.Count(r => r.Estado == "salio"),
            sinFichar = result.Count(r => r.Estado == "sin-fichar"),
            noFicha = result.Count(r => r.Estado == "no_ficha")
        };
        return Ok(new { items = result, resumen, fecha = hoy });
    }

    public record DashboardResumenDiaDto(
        int ChequesHoyCantidad, decimal ChequesHoyImporte,
        int ChequesProxima7DiasCantidad, decimal ChequesProxima7DiasImporte,
        int PreguntasMeliPendientes, int PreguntasMeliNoVistas);

    /// <summary>
    /// 2026-06-25: Resumen del día para el dashboard nuevo. Cheques que tenés que cubrir
    /// hoy + próximos 7 días + preguntas MeLi sin responder.
    /// </summary>
    [HttpGet("resumen-dia")]
    public async Task<IActionResult> GetResumenDia()
    {
        var arNow = DateTime.UtcNow.AddHours(-3);
        var hoy = arNow.Date;
        var en7 = hoy.AddDays(7);

        var chequesHoy = await _db.CafeChequesBanco
            .Where(c => c.Tipo == "EMITIDO"
                && (c.Estado == "Aceptado" || c.Estado == "Disponible")
                && c.FechaPago.HasValue && c.FechaPago.Value.Date == hoy)
            .GroupBy(_ => 1)
            .Select(g => new { Cant = g.Count(), Importe = g.Sum(x => x.Importe) })
            .FirstOrDefaultAsync();

        var chequesProxima7 = await _db.CafeChequesBanco
            .Where(c => c.Tipo == "EMITIDO"
                && (c.Estado == "Aceptado" || c.Estado == "Disponible")
                && c.FechaPago.HasValue
                && c.FechaPago.Value.Date > hoy
                && c.FechaPago.Value.Date <= en7)
            .GroupBy(_ => 1)
            .Select(g => new { Cant = g.Count(), Importe = g.Sum(x => x.Importe) })
            .FirstOrDefaultAsync();

        var preguntasMeli = await _db.MeliQuestions.CountAsync(q => q.Status == "UNANSWERED");
        var preguntasMeliNoVistas = await _db.MeliQuestions.CountAsync(q => q.Status == "UNANSWERED" && q.SeenAt == null);

        return Ok(new DashboardResumenDiaDto(
            chequesHoy?.Cant ?? 0, chequesHoy?.Importe ?? 0m,
            chequesProxima7?.Cant ?? 0, chequesProxima7?.Importe ?? 0m,
            preguntasMeli, preguntasMeliNoVistas));
    }

    /// <summary>
    /// 2026-07-17: código de autorización + horario de la colecta de HOY (colectas/devoluciones MeLi).
    /// El robot los baja del correo. Devuelve la fila del día de hoy (hora Argentina); si todavía no
    /// llegó nada, viene todo en null (la UI muestra "esperando…").
    /// </summary>
    [HttpGet("meli-codigo-colecta")]
    public async Task<IActionResult> GetMeliCodigoColecta()
    {
        var hoyArg = DateTime.UtcNow.AddHours(-3).Date;
        var fila = await _db.MeliCodigosColecta.FirstOrDefaultAsync(x => x.FechaCodigo == hoyArg && x.Cuenta == "principal");

        if (fila is null)
            return Ok(new MeliCodigoColectaDto(null, null, false));

        return Ok(new MeliCodigoColectaDto(
            string.IsNullOrWhiteSpace(fila.Codigo) ? null : fila.Codigo,
            fila.HorarioColecta,
            fila.ColectaCancelada));
    }

    /// <summary>
    /// 2026-11-20: códigos de colecta de HOY de todas las cuentas (TIENDA FRIKAF y, si está
    /// configurada su casilla, GROVAS). La principal va siempre primero, aunque no haya llegado nada.
    /// </summary>
    [HttpGet("meli-codigos-colecta")]
    public async Task<IActionResult> GetMeliCodigosColecta()
    {
        var hoyArg = DateTime.UtcNow.AddHours(-3).Date;
        var cfg = await _db.AppSettings.Where(s => s.Key.StartsWith("colecta."))
            .ToDictionaryAsync(s => s.Key, s => s.Value);
        string Cfg(string k, string def) => cfg.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : def;

        var cuentas = new List<(string cuenta, string nombre)> { ("principal", Cfg("colecta.principal.nombre", "TIENDA FRIKAF")) };
        if (Cfg("colecta.cuenta2.user", "") != "")
            cuentas.Add(("cuenta2", Cfg("colecta.cuenta2.nombre", "CUENTA 2")));

        var filas = await _db.MeliCodigosColecta.Where(x => x.FechaCodigo == hoyArg).ToListAsync();
        var res = cuentas.Select(c =>
        {
            var f = filas.FirstOrDefault(x => x.Cuenta == c.cuenta);
            return new MeliCodigoColectaCuentaDto(c.cuenta, c.nombre,
                f is null || string.IsNullOrWhiteSpace(f.Codigo) ? null : f.Codigo,
                f?.HorarioColecta, f?.ColectaCancelada ?? false);
        }).ToList();
        return Ok(res);
    }
}

/// <summary>Código + horario de la colecta de hoy. Todo en null/false si todavía no llegó nada.</summary>
public record MeliCodigoColectaDto(string? Codigo, string? Horario, bool Cancelada);

/// <summary>2026-11-20: una fila por cuenta con colecta (principal primero). Cuenta = "principal" / "cuenta2".</summary>
public record MeliCodigoColectaCuentaDto(string Cuenta, string Nombre, string? Codigo, string? Horario, bool Cancelada);
