using Api.Data;
using Api.Models;
using Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Api.Controllers;

/// <summary>
/// Endpoints publicos (sin auth) usados por la pantalla mobile /repartidor/{token}.
/// El "login" del repartidor es el PIN de 3 digitos del DNI — patron tomado de Horas Extras.
/// La sesion del PIN es manejada por el frontend (15 min de inactividad). Aca cada endpoint
/// pide el PIN cada vez (el backend no guarda sesion), pero el frontend lo guarda y reenvia.
/// </summary>
[ApiController]
[Route("api/cafe/repartidor-public")]
[AllowAnonymous]
// 2026-09-18: anota la ultima vez que el repartidor abrio su link (ver RepartidorUsoFilter).
[Api.Filters.RepartidorUsoFilter]
public class CafeRepartidorPublicController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly MeliShipmentService _me1Service;
    private readonly TelegramService _telegram;
    private readonly WhatsAppOutboundService _wa;
    private readonly MapeoEntregasService _entregas;
    private readonly ViajesAutoService _viajes;
    private readonly ViajesCuentaReporteService _reporteCuenta;
    private readonly GoogleMapsLinkResolverService _mapsResolver;
    public CafeRepartidorPublicController(AppDbContext db, MeliShipmentService me1Service,
        TelegramService telegram, WhatsAppOutboundService wa, MapeoEntregasService entregas,
        ViajesAutoService viajes, ViajesCuentaReporteService reporteCuenta,
        GoogleMapsLinkResolverService mapsResolver)
    {
        _db = db; _me1Service = me1Service; _telegram = telegram; _wa = wa; _entregas = entregas;
        _viajes = viajes; _reporteCuenta = reporteCuenta; _mapsResolver = mapsResolver;
    }

    /// <summary>15/10/2026: punto exacto de los links de Maps propios de una venta, ya resueltos.
    /// Vive mientras la API está levantada: cada link se le pregunta a Google UNA vez y no en cada
    /// refresco de la lista del repartidor. Los que no se pudieron resolver se reintentan a la hora.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, ((decimal lat, decimal lng)? coords, DateTime at)> _coordsDeLink = new();

    /// <summary>15/10/2026: el link de Maps propio de la venta (otro domicilio de entrega) no traía
    /// punto exacto, así que Waze buscaba por la dirección escrita (aproximada) o ni aparecía.
    /// Primero lo busca en los domicilios de entrega del cliente (ya resueltos al guardarlos);
    /// si no, abre el link (también los cortos maps.app.goo.gl) y saca el punto.</summary>
    private async Task<Dictionary<string, (decimal lat, decimal lng)>> CoordsDeLinksAsync(List<string> links)
    {
        var res = new Dictionary<string, (decimal lat, decimal lng)>();
        if (links.Count == 0) return res;

        var deDomicilios = await _db.CafeClienteDirecciones
            .Where(d => d.MapeoLink != null && links.Contains(d.MapeoLink) && d.MapeoLat != null && d.MapeoLng != null)
            .Select(d => new { d.MapeoLink, d.MapeoLat, d.MapeoLng })
            .ToListAsync();
        foreach (var d in deDomicilios)
            if (d.MapeoLat != 0m || d.MapeoLng != 0m) res[d.MapeoLink!] = (d.MapeoLat!.Value, d.MapeoLng!.Value);

        var faltan = new List<string>();
        foreach (var l in links.Where(l => !res.ContainsKey(l)))
        {
            if (_coordsDeLink.TryGetValue(l, out var c) && (c.coords.HasValue || DateTime.UtcNow - c.at < TimeSpan.FromHours(1)))
            { if (c.coords.HasValue) res[l] = c.coords.Value; }
            else faltan.Add(l);
        }
        // Los links que nunca se vieron se resuelven todos juntos (cada uno corta solo a los 8 s).
        var resueltos = await Task.WhenAll(faltan.Select(async l => (l, coords: await _mapsResolver.TryResolverCoordenadasAsync(l))));
        foreach (var (l, coords) in resueltos)
        {
            _coordsDeLink[l] = (coords, DateTime.UtcNow);
            if (coords.HasValue) res[l] = coords.Value;
        }
        return res;
    }

    /// <summary>
    /// 2026-09-04: lo que lleva ganado hoy el repartidor que cobra POR ENTREGA (Nacho, que va con
    /// su propio auto). Devuelve null-ish (Aplica = false) para todos los demas, que cobran sueldo.
    /// </summary>
    /// <summary>Saldo = lo que se le debe DE VERDAD (todo lo ganado menos todo lo pagado, incluidos
    /// los pagos sueltos a cuenta). ImportePendiente es la suma cruda de los viajes sin cerrar: si
    /// el dueño ya le adelanto plata, los dos numeros NO coinciden y el que vale es Saldo.</summary>
    public record MisViajesDto(bool Aplica, decimal Tarifa, int ViajesHoy, decimal ImporteHoy,
        int ViajesPendientes, decimal ImportePendiente, DateTime? PendienteDesde, decimal Saldo,
        // 05/09/2026: lo que le pagaron y todavia no vio, para avisarle con un cartel.
        decimal PagosSinVer, int CantidadPagosSinVer,
        // 05/09/2026: respuestas del dueño que todavia no leyo.
        int RespuestasSinLeer);

    [HttpGet("mis-pedidos/{tokenRepartidor}/viajes")]
    public async Task<IActionResult> MisViajes(string tokenRepartidor)
    {
        var vacio = new MisViajesDto(false, 0, 0, 0, 0, 0, null, 0, 0, 0, 0);
        var r = await _db.CafeRepartidores.FirstOrDefaultAsync(x => x.PublicToken == tokenRepartidor && x.IsActive);
        if (r is null) return Ok(vacio);

        var driverIds = await _db.MapeoDrivers.Where(d => d.CafeRepartidorId == r.Id).Select(d => d.Id).ToListAsync();
        if (driverIds.Count == 0) return Ok(vacio);

        var emp = await _db.ViajesEmpleados.FirstOrDefaultAsync(e =>
            e.IsActive && e.ModoAutomatico && e.MapeoDriverId != null && driverIds.Contains(e.MapeoDriverId.Value));
        if (emp is null) return Ok(vacio);

        await _viajes.SincronizarAsync(emp);

        var hoy = ViajesAutoService.HoyAr();
        var ents = await _db.ViajesEntregas.Where(x => x.EmpleadoId == emp.Id).ToListAsync();
        var hoyEnts = ents.Where(x => x.Fecha == hoy).ToList();
        var pend = ents.Where(x => x.LiquidadoPagoId is null).ToList();
        // 19/10/2026: los paquetes de más (no se cobran) no son entregas.

        var registros = await _db.ViajesRegistros.Where(r => r.EmpleadoId == emp.Id)
            .SumAsync(r => (decimal)r.CantidadCABA * r.TarifaCABA + (decimal)r.CantidadPCIA * r.TarifaPCIA);
        var pagado = await _db.ViajesPagos.Where(x => x.EmpleadoId == emp.Id).SumAsync(x => x.Importe);
        var saldo = registros + ents.Sum(x => x.Tarifa) - pagado;

        var sinVer = await _db.ViajesPagos
            .Where(x => x.EmpleadoId == emp.Id && x.VistoPorEmpleadoAt == null && x.Importe > 0)
            .ToListAsync();

        return Ok(new MisViajesDto(true, emp.TarifaViaje,
            hoyEnts.Count(x => x.TarifaNoSuma == null), hoyEnts.Sum(x => x.Tarifa),
            pend.Count(x => x.TarifaNoSuma == null), pend.Sum(x => x.Tarifa),
            pend.Count == 0 ? null : pend.Min(x => x.Fecha),
            saldo, sinVer.Sum(x => x.Importe), sinVer.Count,
            await _db.ViajesReportes.CountAsync(a => a.EmpleadoId == emp.Id
                && a.Respuesta != null && a.RespuestaVistaAt == null)));
    }

    // ─────────────────────────────────────────────────────────────────────────────────────────
    // "Mi cuenta": el detalle completo, para que el repartidor no tenga que preguntar cuánto se
    // le debe ni por qué le bajó. Pedido del dueño el 05/09/2026.
    // ─────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Un renglón de lo que hizo. Las entregas de un día van juntas en uno solo; cada cosa cargada
    /// a mano (un día en el depósito, un premio) va en su propio renglón con su motivo, porque
    /// decir "1 viaje · $20.000" no se entiende.
    /// </summary>
    public record MiDiaDto(DateTime Fecha, int Viajes, decimal Importe, bool Cobrado,
        List<string> Donde, string Que, bool EsExtra);
    public record MiPagoDto(DateTime Fecha, decimal Importe, string Detalle, string Medio, bool EsNuevo);
    public record MiAvisoDto(DateTime Fecha, string Texto, string? Respuesta, DateTime? RespuestaAt,
        // 19/10/2026: pedido de sumar una entrega. SumaAprobada null = esperando.
        string? Tipo = null, DateTime? SumaFecha = null, string? SumaCliente = null, bool? SumaAprobada = null);
    /// <summary>
    /// 08/09/2026 — Un renglón de la cuenta, igual que el que ve la oficina: los viajes y los pagos
    /// mezclados en orden, con el saldo corriendo. Antes el celu los tenía en dos solapas separadas,
    /// así que el repartidor veía "ya cobraste a cuenta $X" sin poder ver de dónde salía.
    /// Hora/CargadoPor: cuándo y quién lo cargó. Las entregas del mapa no las carga una persona:
    /// de esas van Desde/Hasta, entre qué horas se entregaron.
    /// </summary>
    /// <summary>
    /// 17/09/2026 — Una entrega suelta del día, para poder desplegar el renglón en el celu y verlas
    /// todas. Pedido de él: "que diga también dirección y horario en que se entregó".
    /// EntregadoAt va en UTC: la pantalla lo pasa a hora argentina.
    /// </summary>
    public record MiEntregaDto(string Cliente, string? Direccion, DateTime? EntregadoAt, decimal Tarifa,
        // 30/09/2026 — "no suma": dos en el mismo lugar y cobra una. Id para poder marcarla desde el celu.
        int Id = 0, bool NoSuma = false, string? NoSumaPor = null, bool Liquidado = false, bool Repetida = false,
        // 19/10/2026 — por qué no se cobra, y con qué entrega va junta (mismo lugar, mismo día).
        string? NoSumaMotivo = null, int? JuntoCon = null);

    public record MiMovDto(DateTime Fecha, string Que, List<string> Donde,
        decimal Suma, decimal Pago, decimal Saldo, bool EsPago, bool EsExtra,
        DateTime? Hora, string? CargadoPor, DateTime? Desde, DateTime? Hasta,
        // 08/09/2026 — visto bueno del repartidor, sólo en los pagos.
        // PideConfirmacion: si se le pregunta (los pagos viejos no).
        // Confirmado: null = no contestó · true = "sí, la recibí" · false = "no me llegó".
        int PagoId = 0, bool PideConfirmacion = false, bool? Confirmado = null, DateTime? ConfirmadoAt = null,
        // 17/09/2026 — todas las entregas de ese día, una por una, para desplegar el renglón.
        List<MiEntregaDto>? Entregas = null);

    public record MiCuentaDto(bool Aplica, decimal Tarifa, decimal TotalGanado, decimal TotalCobrado,
        decimal Saldo, List<MiDiaDto> Dias, List<MiPagoDto> Pagos, List<MiAvisoDto> Avisos,
        // 06/09/2026: el mismo resumen que ve el dueño — sin cobrar menos lo cobrado a cuenta.
        decimal SinCobrar, DateTime? DesdeCuando, decimal ACuenta,
        // 08/09/2026: la cuenta unificada + el resumen del mes que corre.
        List<MiMovDto>? Movimientos = null,
        int EntregasMes = 0, decimal GanadoMes = 0, decimal PagadoMes = 0, decimal Arrastre = 0);

    /// <summary>Todo su historial: día por día lo que hizo, y todo lo que cobró.</summary>
    [HttpGet("mis-pedidos/{tokenRepartidor}/viajes/detalle")]
    public async Task<IActionResult> MiCuenta(string tokenRepartidor)
    {
        var emp = await EmpleadoDeViajesAsync(tokenRepartidor);
        if (emp is null) return Ok(new MiCuentaDto(false, 0, 0, 0, 0, new(), new(), new(), 0, null, 0));

        await _viajes.SincronizarAsync(emp);

        var ents = await _db.ViajesEntregas.Where(x => x.EmpleadoId == emp.Id).ToListAsync();

        var dias = new List<MiDiaDto>();
        foreach (var g in ents.GroupBy(x => x.Fecha).OrderByDescending(g => g.Key))
        {
            // Las entregas de verdad (una parada del mapa) van juntas.
            var entregas = g.Where(x => x.StopId != null).ToList();
            if (entregas.Count > 0)
                dias.Add(new MiDiaDto(g.Key, entregas.Count(ViajesAutoService.Cuenta), entregas.Sum(x => x.Tarifa),
                    entregas.All(x => x.LiquidadoPagoId != null),
                    entregas.OrderBy(x => x.Id)
                        .Select(x => !string.IsNullOrWhiteSpace(x.Cliente) ? x.Cliente!
                               : (!string.IsNullOrWhiteSpace(x.Direccion) ? x.Direccion! : "entrega"))
                        .Take(6).ToList(),
                    ViajesAutoService.TextoEntregas(entregas), false));

            // Y lo cargado a mano va aparte, agrupado por su motivo.
            foreach (var extra in g.Where(x => x.StopId == null)
                                   .GroupBy(x => x.Detalle ?? "Ajuste"))
                dias.Add(new MiDiaDto(g.Key, extra.Count(), extra.Sum(x => x.Tarifa),
                    extra.All(x => x.LiquidadoPagoId != null), new List<string>(),
                    extra.Key, true));
        }

        var pagos = await _db.ViajesPagos.Where(x => x.EmpleadoId == emp.Id)
            .OrderByDescending(x => x.Fecha).ThenByDescending(x => x.Id).ToListAsync();

        // Cómo le pagaron, dicho en criollo. Sale del tipo de caja de la que salió la plata.
        var tiposCaja = await _db.CafeCajas.ToDictionaryAsync(c => c.Id, c => c.Tipo);

        // Al abrir su cuenta da por vistos los pagos: el cartel de "te pagamos" deja de aparecer.
        var sinVer = pagos.Where(p => p.VistoPorEmpleadoAt == null).ToList();
        foreach (var p in sinVer) p.VistoPorEmpleadoAt = DateTime.UtcNow;
        if (sinVer.Count > 0) await _db.SaveChangesAsync();

        // Sus avisos y lo que le contestaron. Al abrirlos se dan por leídos.
        var avisos = await _db.ViajesReportes.Where(a => a.EmpleadoId == emp.Id)
            .OrderByDescending(a => a.Id).Take(20).ToListAsync();
        var respSinLeer = avisos.Where(a => a.Respuesta != null && a.RespuestaVistaAt == null).ToList();
        foreach (var a in respSinLeer) a.RespuestaVistaAt = DateTime.UtcNow;
        if (respSinLeer.Count > 0) await _db.SaveChangesAsync();

        // La lista completa (no sólo la suma): los cargados a mano también son renglones de la cuenta.
        var regs = await _db.ViajesRegistros.Where(r => r.EmpleadoId == emp.Id).ToListAsync();
        var registros = regs.Sum(r => (decimal)r.CantidadCABA * r.TarifaCABA + (decimal)r.CantidadPCIA * r.TarifaPCIA);
        var ganado = registros + ents.Sum(x => x.Tarifa);
        var cobrado = pagos.Sum(x => x.Importe);

        // Lo que todavía no se cerró, y desde cuándo viene arrastrando.
        var pend = ents.Where(x => x.LiquidadoPagoId is null).ToList();
        var sinCobrar = pend.Sum(x => x.Tarifa);
        var desdeCuando = pend.Count == 0 ? (DateTime?)null : pend.Min(x => x.Fecha);

        // ── 08/09/2026: la cuenta unificada, igual que la de la oficina ──
        // Viajes y pagos en una sola lista, en orden, con el saldo corriendo. Se arma sobre TODA la
        // historia (si no, el saldo de cada renglón no cerraría con el total de arriba).
        var filas = new List<(DateTime fecha, int orden, string que, List<string> donde, decimal suma,
            decimal pago, bool esPago, bool esExtra, DateTime? hora, string? quien,
            DateTime? desde, DateTime? hasta,
            int pagoId, bool pide, bool? confirmado, DateTime? confirmadoAt,
            List<MiEntregaDto> entregas)>();

        foreach (var g in ents.Where(x => x.StopId != null).GroupBy(x => x.Fecha))
        {
            // En el celu entran pocos nombres por renglón: tres y "+N más", como en la oficina.
            var todos = g.OrderBy(x => x.Id)
                .Select(x => !string.IsNullOrWhiteSpace(x.Cliente) ? x.Cliente!
                       : (!string.IsNullOrWhiteSpace(x.Direccion) ? x.Direccion! : "entrega"))
                .ToList();
            var muestra = todos.Take(3).ToList();
            if (todos.Count > muestra.Count) muestra.Add($"+{todos.Count - muestra.Count} más");
            // 17/09/2026 — y todas, una por una, con dirección y hora: es lo que se ve al desplegar.
            var rep = ViajesAutoService.RepetidasSinResolver(g);
            var junto = ViajesAutoService.JuntoCon(g);
            var detalle = g.OrderBy(x => x.EntregadoAt ?? DateTime.MaxValue).ThenBy(x => x.Id)
                .Select(x => new MiEntregaDto(
                    !string.IsNullOrWhiteSpace(x.Cliente) ? x.Cliente!
                        : (!string.IsNullOrWhiteSpace(x.Direccion) ? x.Direccion! : "entrega"),
                    x.Direccion, x.EntregadoAt, x.Tarifa,
                    x.Id, x.TarifaNoSuma != null, x.NoSumaPor, x.LiquidadoPagoId != null, rep.Contains(x.Id),
                    x.NoSumaMotivo, junto.TryGetValue(x.Id, out var j) ? j : null))
                .ToList();
            filas.Add((g.Key, 0, ViajesAutoService.TextoEntregas(g),
                muestra,
                g.Sum(x => x.Tarifa), 0m, false, false,
                null, null, g.Min(x => x.EntregadoAt), g.Max(x => x.EntregadoAt),
                0, false, null, null, detalle));
        }

        foreach (var g in ents.Where(x => x.StopId == null).GroupBy(x => new { x.Fecha, Det = x.Detalle ?? "Ajuste" }))
            filas.Add((g.Key.Fecha, 1, g.Key.Det, new List<string>(), g.Sum(x => x.Tarifa), 0m, false, true,
                g.Min(x => x.CreatedAt),
                g.Select(x => x.CargadoPor).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)), null, null,
                0, false, null, null, new List<MiEntregaDto>()));

        foreach (var r in regs)
            filas.Add((r.Fecha, 1, $"{r.CantidadCABA + r.CantidadPCIA} viajes cargados a mano",
                new List<string>(),
                (decimal)r.CantidadCABA * r.TarifaCABA + (decimal)r.CantidadPCIA * r.TarifaPCIA, 0m, false, true,
                r.UpdatedAt ?? r.CreatedAt, r.CargadoPor, null, null,
                0, false, null, null, new List<MiEntregaDto>()));

        foreach (var p in pagos)
            filas.Add((p.Fecha, 2, "Pago" + (string.IsNullOrWhiteSpace(p.Descripcion) ? "" : " · " + p.Descripcion),
                new List<string>(), 0m, p.Importe, true, false, p.CreatedAt, p.CargadoPor, null, null,
                p.Id, p.PideConfirmacion, p.Confirmado, p.ConfirmadoAt, new List<MiEntregaDto>()));

        var movimientos = new List<MiMovDto>(filas.Count);
        decimal acum = 0m;
        foreach (var f in filas.OrderBy(f => f.fecha).ThenBy(f => f.orden))
        {
            acum += f.suma - f.pago;
            movimientos.Add(new MiMovDto(f.fecha, f.que, f.donde, f.suma, f.pago, acum,
                f.esPago, f.esExtra, f.hora, f.quien, f.desde, f.hasta,
                f.pagoId, f.pide, f.confirmado, f.confirmadoAt, f.entregas));
        }
        movimientos.Reverse();   // lo último arriba, como en la oficina

        // Resumen del mes que corre. El arrastre es lo que venía debiéndose de meses anteriores:
        // sin ese renglón la cuenta de arriba no cerraría a partir del 1 de octubre.
        var hoyAr = DateTime.UtcNow.AddHours(-3).Date;   // el server va en UTC
        var inicioMes = new DateTime(hoyAr.Year, hoyAr.Month, 1);
        var entregasMes = ents.Count(x => x.Fecha >= inicioMes && ViajesAutoService.Cuenta(x))
                        + regs.Where(r => r.Fecha >= inicioMes).Sum(r => r.CantidadCABA + r.CantidadPCIA);
        var ganadoMes = ents.Where(x => x.Fecha >= inicioMes).Sum(x => x.Tarifa)
                      + regs.Where(r => r.Fecha >= inicioMes)
                            .Sum(r => (decimal)r.CantidadCABA * r.TarifaCABA + (decimal)r.CantidadPCIA * r.TarifaPCIA);
        var pagadoMes = pagos.Where(p => p.Fecha >= inicioMes).Sum(p => p.Importe);

        return Ok(new MiCuentaDto(true, emp.TarifaViaje, ganado, cobrado, ganado - cobrado, dias,
            pagos.Select(p => new MiPagoDto(p.Fecha, p.Importe, p.Descripcion ?? "pago",
                MedioEnCriollo(p.CajaId, tiposCaja, p.Descripcion),
                sinVer.Any(x => x.Id == p.Id))).ToList(),
            avisos.Select(a => new MiAvisoDto(a.CreatedAt, a.Texto, a.Respuesta, a.RespuestaAt,
                a.Tipo, a.SumaFecha, a.SumaCliente, a.SumaAprobada)).ToList(),
            sinCobrar, desdeCuando, Math.Max(0m, sinCobrar - (ganado - cobrado)),
            movimientos, entregasMes, ganadoMes, pagadoMes, (ganado - cobrado) - (ganadoMes - pagadoMes)));
    }

    /// <summary>"en efectivo", "por transferencia"... para que el repartidor sepa cómo le pagaron.</summary>
    private static string MedioEnCriollo(int? cajaId, Dictionary<int, string> tipos, string? descripcion)
    {
        if (cajaId.HasValue && tipos.TryGetValue(cajaId.Value, out var tipo))
            return tipo switch
            {
                "EFECTIVO" => "en efectivo",
                "BANCO" => "por transferencia",
                "BILLETERA_VIRTUAL" => "por billetera virtual",
                "CHEQUES_CARTERA" => "con cheque",
                "V_PRIVADO" => "redirigido",
                _ => ""
            };
        // Los pagos viejos no dicen de dónde salieron; los redirigidos se reconocen por el texto.
        if (!string.IsNullOrWhiteSpace(descripcion) &&
            descripcion.StartsWith("Cobranza redirigida", StringComparison.OrdinalIgnoreCase))
            return "cobranza que te quedaste vos";
        return "";
    }

    /// <summary>
    /// 17/09/2026 — El PDF de su cuenta, para el período que eligió con los botones. Es EXACTAMENTE
    /// el mismo papel que baja la oficina desde Viajes: él ve lo mismo que nosotros.
    /// </summary>
    [HttpGet("mis-pedidos/{tokenRepartidor}/viajes/reporte")]
    public async Task<IActionResult> ReporteCuenta(string tokenRepartidor,
        [FromQuery] string p = "mes", [FromQuery] DateTime? desde = null, [FromQuery] DateTime? hasta = null)
    {
        var emp = await EmpleadoDeViajesAsync(tokenRepartidor);
        if (emp is null) return NotFound(new { error = "No encontramos tu ficha" });

        var (d, h, titulo) = ViajesCuentaReporteService.Periodo(p, desde, hasta);
        var rep = await _reporteCuenta.ArmarAsync(emp.Id, d, h, titulo);
        if (rep is null) return NotFound(new { error = "No encontramos tu cuenta" });

        return File(_reporteCuenta.Pdf(rep), "application/pdf",
            ViajesCuentaReporteService.NombreArchivo(rep, "pdf"));
    }

    public record ReportarRequest(string Texto);

    /// <summary>El repartidor avisa que algo de su cuenta no le cierra.</summary>
    [HttpPost("mis-pedidos/{tokenRepartidor}/viajes/reporte")]
    public async Task<IActionResult> Reportar(string tokenRepartidor, [FromBody] ReportarRequest req)
    {
        var emp = await EmpleadoDeViajesAsync(tokenRepartidor);
        if (emp is null) return NotFound(new { error = "No encontramos tu ficha" });
        if (string.IsNullOrWhiteSpace(req?.Texto))
            return BadRequest(new { error = "Escribí qué es lo que no te cierra" });

        var texto = req.Texto.Trim();
        if (texto.Length > 500) texto = texto[..500];

        _db.ViajesReportes.Add(new Models.ViajesReporte { EmpleadoId = emp.Id, Texto = texto });
        await _db.SaveChangesAsync();
        return Ok(new { ok = true });
    }

    /// <summary>La ficha de viajes del repartidor que abrió el link, o null si cobra sueldo.</summary>
    public class ConfirmarPagoRequest { public bool Recibio { get; set; } }

    /// <summary>
    /// 08/09/2026 — El repartidor da el visto bueno de un pago: "sí, la recibí" o "no me llegó".
    /// ⚠ NO mueve ningún número: es un visto bueno, no una operación. Si moviera plata, un dedazo
    /// en el colectivo le descuadraría la cuenta a la oficina.
    /// Puede cambiar de opinión (dijo que no y después entró la transferencia): se guarda la
    /// respuesta nueva y la vieja queda en el historial, no se pisa.
    /// </summary>
    [HttpPost("mis-pedidos/{tokenRepartidor}/viajes/pagos/{pagoId:int}/confirmar")]
    public async Task<IActionResult> ConfirmarPago(string tokenRepartidor, int pagoId,
        [FromBody] ConfirmarPagoRequest req)
    {
        var emp = await EmpleadoDeViajesAsync(tokenRepartidor);
        if (emp is null) return NotFound(new { error = "No encontramos tu ficha" });

        // El pago tiene que ser SUYO: el token no puede servir para tocar la cuenta de otro.
        var pago = await _db.ViajesPagos.FirstOrDefaultAsync(p => p.Id == pagoId && p.EmpleadoId == emp.Id);
        if (pago is null) return NotFound(new { error = "Ese pago no es tuyo" });

        pago.Confirmado = req.Recibio;
        pago.ConfirmadoAt = DateTime.UtcNow;
        pago.UpdatedAt = DateTime.UtcNow;
        _db.ViajesPagoConfirmaciones.Add(new Models.ViajesPagoConfirmacion
        {
            PagoId = pago.Id,
            Recibio = req.Recibio,
            CreatedAt = DateTime.UtcNow
        });
        await _db.SaveChangesAsync();
        return Ok(new { ok = true, confirmado = pago.Confirmado, confirmadoAt = pago.ConfirmadoAt });
    }

    public record NoSumaRequest(bool NoSuma, string? Motivo = null);

    /// <summary>30/09/2026 — El repartidor marca desde su celu una entrega como "no suma" (dos en el
    /// mismo lugar y cobra una), o la vuelve a sumar. Sólo sus propias entregas.</summary>
    [HttpPost("mis-pedidos/{tokenRepartidor}/viajes/entregas/{entregaId:int}/no-suma")]
    public async Task<IActionResult> NoSuma(string tokenRepartidor, int entregaId, [FromBody] NoSumaRequest req)
    {
        var emp = await EmpleadoDeViajesAsync(tokenRepartidor);
        if (emp is null) return NotFound(new { error = "No encontramos tu ficha" });
        var e = await _db.ViajesEntregas.FirstOrDefaultAsync(x => x.Id == entregaId && x.EmpleadoId == emp.Id);
        if (e is null) return NotFound(new { error = "Esa entrega no es tuya" });
        // 19/10/2026: desde el celu el motivo es obligatorio (pedido del dueño).
        if (req.NoSuma && string.IsNullOrWhiteSpace(req.Motivo))
            return BadRequest(new { error = "Escribí por qué no se cobra" });
        var err = ViajesAutoService.MarcarNoSuma(e, req.NoSuma, emp.Nombre, req.Motivo);
        if (err is not null) return BadRequest(new { error = err });
        await _db.SaveChangesAsync();
        return Ok(new { ok = true, tarifa = e.Tarifa });
    }

    public record PedirSumaRequest(string? Fecha, string? Cliente, string? Comentario);

    /// <summary>
    /// 19/10/2026 — El repartidor pide que le sumen una entrega que el mapa no contó. No suma nada
    /// hasta que la oficina la aprueba (Viajes → arriba, junto a sus avisos).
    /// </summary>
    [HttpPost("mis-pedidos/{tokenRepartidor}/viajes/pedir-suma")]
    public async Task<IActionResult> PedirSuma(string tokenRepartidor, [FromBody] PedirSumaRequest req)
    {
        var emp = await EmpleadoDeViajesAsync(tokenRepartidor);
        if (emp is null) return NotFound(new { error = "No encontramos tu ficha" });
        var cliente = req.Cliente?.Trim();
        var comentario = req.Comentario?.Trim();
        if (string.IsNullOrWhiteSpace(cliente)) return BadRequest(new { error = "Poné a quién o dónde fue" });
        if (string.IsNullOrWhiteSpace(comentario)) return BadRequest(new { error = "Contá por qué hay que sumarla" });

        var hoy = ViajesAutoService.HoyAr();
        var fecha = DateTime.TryParseExact(req.Fecha, "yyyy-MM-dd",
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var f)
            ? f.Date : hoy;
        if (fecha > hoy) return BadRequest(new { error = "No puede ser un día que todavía no pasó" });
        if (fecha < hoy.AddDays(-60)) return BadRequest(new { error = "Es demasiado vieja (más de 60 días)" });

        if (cliente.Length > 150) cliente = cliente[..150];
        var texto = $"Pide sumar una entrega del {fecha:dd/MM} · {cliente} · \"{comentario}\"";
        _db.ViajesReportes.Add(new Models.ViajesReporte
        {
            EmpleadoId = emp.Id, Tipo = "SUMA", SumaFecha = fecha, SumaCliente = cliente,
            Texto = texto.Length > 500 ? texto[..500] : texto
        });
        await _db.SaveChangesAsync();
        return Ok(new { ok = true });
    }

    private async Task<Models.ViajesEmpleado?> EmpleadoDeViajesAsync(string tokenRepartidor)
    {
        var r = await _db.CafeRepartidores.FirstOrDefaultAsync(x => x.PublicToken == tokenRepartidor && x.IsActive);
        if (r is null) return null;
        var driverIds = await _db.MapeoDrivers.Where(d => d.CafeRepartidorId == r.Id).Select(d => d.Id).ToListAsync();
        if (driverIds.Count == 0) return null;
        return await _db.ViajesEmpleados.FirstOrDefaultAsync(e =>
            e.IsActive && e.ModoAutomatico && e.MapeoDriverId != null && driverIds.Contains(e.MapeoDriverId.Value));
    }

    public record RepartidorListItemDto(int Id, string Nombre);
    public record InfoVentaDto(int VentaId, string Numero, DateTime Fecha,
        string? ClienteNombre, string? ClienteDireccion, string? ClienteLocalidad, string? ClienteCiudad,
        decimal TotalCobrable, decimal SaldoPendiente,
        bool YaEntregada, string? EntregadoPor,
        List<ItemSimpleDto> Items);
    public record ItemSimpleDto(int Cantidad, string Nombre, string Formato, string? Molienda, bool EsDoyPack, bool EsEnvasePlateado);

    /// <summary>Lista de repartidores activos para el primer paso "¿Quien sos?".
    /// Solo Nombre + Id, sin PIN.</summary>
    [HttpGet("repartidores")]
    public async Task<IActionResult> Repartidores()
    {
        var l = await _db.CafeRepartidores.Where(r => r.IsActive)
            .OrderBy(r => r.Nombre)
            .Select(r => new RepartidorListItemDto(r.Id, r.Nombre))
            .ToListAsync();
        return Ok(l);
    }

    public record LoginRequest(int RepartidorId, string Pin);

    /// <summary>Valida que el PIN coincida con el repartidor. Devuelve el nombre si OK
    /// (el frontend lo usa para mostrar "Hola, Maxi"). NO devuelve token — el frontend
    /// guarda RepartidorId + Pin en sessionStorage y reenvía en cada request.</summary>
    [HttpPost("login")]
    public async Task<IActionResult> Login([FromBody] LoginRequest req)
    {
        var r = await _db.CafeRepartidores.FirstOrDefaultAsync(x => x.Id == req.RepartidorId && x.IsActive);
        if (r is null) return BadRequest(new { error = "Repartidor no encontrado" });
        if (string.IsNullOrEmpty(r.DniUltimos3)) return BadRequest(new { error = "Este repartidor no tiene PIN configurado. Avisale al admin." });
        if ((req.Pin ?? "").Trim() != r.DniUltimos3) return Unauthorized(new { error = "PIN incorrecto" });
        return Ok(new { id = r.Id, nombre = r.Nombre });
    }

    /// <summary>Devuelve info de la venta para el repartidor (al escanear el QR).
    /// NO pide PIN — la info no es sensible (cliente, importe, items).</summary>
    [HttpGet("venta/{token}")]
    public async Task<IActionResult> InfoVenta(string token)
    {
        if (string.IsNullOrWhiteSpace(token)) return BadRequest();
        var v = await _db.CafeVentas
            .Include(x => x.Items)
            .FirstOrDefaultAsync(x => x.PublicToken == token);
        if (v is null) return NotFound(new { error = "Venta no encontrada (token invalido)" });

        var totalCobrable = (v.ArcaImpTotal.HasValue && v.ArcaImpTotal.Value > 0m) ? v.ArcaImpTotal.Value : v.Total;
        var pagado = await _db.CafeCobranzasComprobantes
            .Where(c => c.VentaId == v.Id && c.Cobranza!.Estado == "VIGENTE").SumAsync(c => (decimal?)c.Importe) ?? 0m;
        var saldo = totalCobrable - pagado;

        string? entregadoPor = null;
        if (v.EntregadoPorRepartidorId.HasValue)
            entregadoPor = await _db.CafeRepartidores.Where(r => r.Id == v.EntregadoPorRepartidorId.Value)
                .Select(r => r.Nombre).FirstOrDefaultAsync();

        var items = v.Items.Select(i => new ItemSimpleDto(
            i.Cantidad, i.ProductoNombreSnapshot, i.Formato, i.Molienda, i.EsDoyPack, i.EsEnvasePlateado)).ToList();

        // 2026-06-18: para el repartidor lo que importa es DONDE entregar (DomicilioEntrega), no
        // la direccion fiscal. Si esta vacio caemos a Direccion. Snapshot porque es lo que se
        // guardo cuando se cargo la venta — consistente.
        var dirParaRepartidor = string.IsNullOrWhiteSpace(v.ClienteDomicilioEntregaSnapshot)
            ? v.ClienteDireccionSnapshot
            : v.ClienteDomicilioEntregaSnapshot;
        return Ok(new InfoVentaDto(
            v.Id, v.Numero, v.Fecha,
            v.ClienteNombreSnapshot, dirParaRepartidor, v.ClienteLocalidadSnapshot, v.ClienteCiudadSnapshot,
            totalCobrable, saldo,
            v.EntregadoPorRepartidorId.HasValue, entregadoPor,
            items));
    }

    public record CobrarRequest(int RepartidorId, string Pin, bool MarcarEntregado, decimal? Importe, string? Notas);

    /// <summary>Carga una cobranza pendiente. Valida PIN del repartidor en cada request.
    /// El Importe es opcional — si no viene, se asume que no cobro (solo entrego).
    /// Si MarcarEntregado=true y la venta esta en flujo de Preparacion, se setea a "ENTREGADO".
    /// </summary>
    [HttpPost("cobrar/{token}")]
    public async Task<IActionResult> Cobrar(string token, [FromBody] CobrarRequest req)
    {
        if (string.IsNullOrWhiteSpace(token)) return BadRequest();
        var v = await _db.CafeVentas.FirstOrDefaultAsync(x => x.PublicToken == token);
        if (v is null) return NotFound(new { error = "Venta no encontrada" });

        // Validar PIN
        var rep = await _db.CafeRepartidores.FirstOrDefaultAsync(x => x.Id == req.RepartidorId && x.IsActive);
        if (rep is null) return BadRequest(new { error = "Repartidor no valido" });
        if (string.IsNullOrEmpty(rep.DniUltimos3) || (req.Pin ?? "").Trim() != rep.DniUltimos3)
            return Unauthorized(new { error = "PIN incorrecto" });

        var importe = Math.Max(0m, req.Importe ?? 0m);
        var marcoEntregado = req.MarcarEntregado;

        if (importe <= 0m && !marcoEntregado)
            return BadRequest(new { error = "No marcaste 'entregue' ni cargaste importe — no hay nada que guardar" });

        // Si solo marca entregado (sin importe), actualizar directo la venta sin crear cobranza pendiente
        if (importe <= 0m && marcoEntregado)
        {
            v.EntregadoPorRepartidorId = rep.Id;
            v.EntregadoAt = DateTime.UtcNow;
            if (v.EstadoPreparacion != null)
            {
                var estadoAntE = v.EstadoPreparacion;
                v.EstadoPreparacion = "ENTREGADO";
                v.PreparacionUpdatedAt = DateTime.UtcNow;
                // 2026-06-09 log
                _db.CafeVentaPreparacionLogs.Add(new CafeVentaPreparacionLog
                {
                    VentaId = v.Id, EstadoAnterior = estadoAntE, EstadoNuevo = "ENTREGADO",
                    OperadorNombre = $"repartidor: {rep.Nombre}",
                    Notas = "Repartidor marco entregada (sin cobro)",
                    CreatedAt = DateTime.UtcNow
                });
            }
            await _db.SaveChangesAsync();
            return Ok(new { soloEntrega = true, mensaje = $"✓ Marcaste como entregada (sin cobro)" });
        }

        // 2026-07-27: candado anti-duplicado. Si el repartidor toca dos veces el boton
        // (doble tap) o el celular reintenta por mala señal, no queremos crear dos cobranzas
        // pendientes identicas. Chequeamos si ya hay una PENDIENTE de la misma venta, del mismo
        // repartidor, por el mismo importe, cargada en los ultimos 5 minutos. Es una ventana corta
        // a proposito: no molesta si mas tarde hay que cargar otro cobro legitimo de la misma venta.
        var hace5min = DateTime.UtcNow.AddMinutes(-5);
        var yaCargada = await _db.CafeCobranzasPendientes
            .Where(p => p.VentaId == v.Id
                        && p.RepartidorId == rep.Id
                        && p.Estado == "PENDIENTE"
                        && p.Importe == importe
                        && p.CreatedAt >= hace5min)
            .OrderByDescending(p => p.CreatedAt)
            .FirstOrDefaultAsync();
        if (yaCargada is not null)
        {
            // Igual reflejamos la entrega en la venta por si el primer intento no la marco.
            if (marcoEntregado && !v.EntregadoPorRepartidorId.HasValue)
            {
                v.EntregadoPorRepartidorId = rep.Id;
                v.EntregadoAt = DateTime.UtcNow;
                await _db.SaveChangesAsync();
            }
            return Ok(new { id = yaCargada.Id, duplicada = true, mensaje = "✓ Ya la habias cargado recien — no la dupliqué" });
        }

        // Sino, crear cobranza pendiente que el admin aprueba despues
        var pend = new CafeCobranzaPendiente
        {
            VentaId = v.Id,
            RepartidorId = rep.Id,
            Importe = importe,
            MarcadoEntregado = marcoEntregado,
            Notas = string.IsNullOrWhiteSpace(req.Notas) ? null : req.Notas!.Trim(),
            Estado = "PENDIENTE",
            CreatedAt = DateTime.UtcNow
        };
        _db.CafeCobranzasPendientes.Add(pend);

        // Si marca entregado, anotar repartidor en la venta tambien (info inmediata aunque
        // la cobranza este pendiente de aprobar)
        if (marcoEntregado)
        {
            v.EntregadoPorRepartidorId = rep.Id;
            v.EntregadoAt = DateTime.UtcNow;
            if (v.EstadoPreparacion != null)
            {
                var estadoAntC = v.EstadoPreparacion;
                v.EstadoPreparacion = "ENTREGADO";
                v.PreparacionUpdatedAt = DateTime.UtcNow;
                // 2026-06-09 log
                _db.CafeVentaPreparacionLogs.Add(new CafeVentaPreparacionLog
                {
                    VentaId = v.Id, EstadoAnterior = estadoAntC, EstadoNuevo = "ENTREGADO",
                    OperadorNombre = $"repartidor: {rep.Nombre}",
                    Notas = "Repartidor marco entregada + cobranza precargada",
                    CreatedAt = DateTime.UtcNow
                });
            }
        }

        await _db.SaveChangesAsync();
        return Ok(new { id = pend.Id, mensaje = $"✓ Cobranza precargada — el admin la va a aprobar despues" });
    }

    // ============================================================
    // 2026-06-05: Flujo nuevo "Mis Pedidos" del repartidor
    // ============================================================
    //  /sesion/login          → genera SessionToken (8 hs) tras validar PIN
    //  /sesion/me             → devuelve nombre del repartidor logueado (valida token)
    //  /sesion/logout         → revoca el token actual
    //  /escanear/{tokenVenta} → agrega la venta a la lista del repartidor logueado
    //  /mis-pedidos/{tokenRepartidor}                       → GET lista (publico, no auth)
    //  /mis-pedidos/{tokenRepartidor}/entregar/{ventaId}    → POST con PIN
    //  /mis-pedidos/{tokenRepartidor}/cobrar/{ventaId}      → POST con PIN + importe

    private const string SessionHeader = "X-Repartidor-Session";
    private static readonly TimeSpan SessionDuration = TimeSpan.FromHours(8);

    private string? ReadSessionToken() =>
        Request.Headers.TryGetValue(SessionHeader, out var v) ? v.ToString() : null;

    private async Task<CafeRepartidorSesion?> ResolverSesion(CancellationToken ct = default)
    {
        var token = ReadSessionToken();
        if (string.IsNullOrWhiteSpace(token)) return null;
        var s = await _db.CafeRepartidorSesiones
            .Include(x => x.Repartidor)
            .FirstOrDefaultAsync(x => x.SessionToken == token && !x.Revoked, ct);
        if (s is null || s.ExpiresAt <= DateTime.UtcNow) return null;
        // Touch last-used (no critical, no esperamos al save)
        s.LastUsedAt = DateTime.UtcNow;
        try { await _db.SaveChangesAsync(ct); } catch { }
        return s;
    }

    public record SesionLoginResult(string SessionToken, DateTime ExpiresAt, int RepartidorId, string Nombre, string? PublicToken);

    [HttpPost("sesion/login")]
    public async Task<IActionResult> SesionLogin([FromBody] LoginRequest req)
    {
        var r = await _db.CafeRepartidores.FirstOrDefaultAsync(x => x.Id == req.RepartidorId && x.IsActive);
        if (r is null) return BadRequest(new { error = "Repartidor no encontrado" });
        if (string.IsNullOrEmpty(r.DniUltimos3))
            return BadRequest(new { error = "Este repartidor no tiene PIN configurado. Avisale al admin." });
        if ((req.Pin ?? "").Trim() != r.DniUltimos3)
            return Unauthorized(new { error = "PIN incorrecto" });

        var sessionToken = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N").Substring(0, 16);
        var now = DateTime.UtcNow;
        var ua = Request.Headers["User-Agent"].ToString();
        var device = string.IsNullOrEmpty(ua) ? null : (ua.Length > 180 ? ua.Substring(0, 180) : ua);

        var sesion = new CafeRepartidorSesion
        {
            RepartidorId = r.Id,
            SessionToken = sessionToken,
            DeviceInfo = device,
            CreatedAt = now,
            ExpiresAt = now.Add(SessionDuration),
            LastUsedAt = now,
            Revoked = false
        };
        _db.CafeRepartidorSesiones.Add(sesion);
        await _db.SaveChangesAsync();

        // Si no tiene PublicToken, generarlo ya (para el enlace fijo /mis-pedidos)
        if (string.IsNullOrEmpty(r.PublicToken))
        {
            r.PublicToken = Guid.NewGuid().ToString("N");
            r.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
        }

        return Ok(new SesionLoginResult(sessionToken, sesion.ExpiresAt, r.Id, r.Nombre, r.PublicToken));
    }

    [HttpGet("sesion/me")]
    public async Task<IActionResult> SesionMe()
    {
        var s = await ResolverSesion();
        if (s is null) return Unauthorized(new { error = "Sesion expirada o invalida" });
        return Ok(new { repartidorId = s.RepartidorId, nombre = s.Repartidor?.Nombre, expiresAt = s.ExpiresAt });
    }

    [HttpPost("sesion/logout")]
    public async Task<IActionResult> SesionLogout()
    {
        var s = await ResolverSesion();
        if (s is null) return Ok(); // ya no esta
        s.Revoked = true;
        await _db.SaveChangesAsync();
        return Ok();
    }

    public record EscanearResult(bool Ok, string? Mensaje, int? VentaId, string? Numero,
        string? ClienteNombre, decimal? Total, bool YaEntregada);

    /// <summary>Escaneo de un QR de venta cuando ya hay sesion activa. Agrega la venta a la
    /// lista del repartidor (insert en QrEscaneos con accion=cargado). NO marca entregado —
    /// eso lo hace el repartidor despues en /mis-pedidos confirmando con PIN.</summary>
    [HttpPost("escanear/{tokenVenta}")]
    public async Task<IActionResult> Escanear(string tokenVenta)
    {
        var s = await ResolverSesion();
        if (s is null) return Unauthorized(new { error = "Necesitas loguearte primero (sesion vencida)" });

        var v = await _db.CafeVentas.FirstOrDefaultAsync(x => x.PublicToken == tokenVenta);
        if (v is null) return NotFound(new EscanearResult(false, "Venta no encontrada (QR invalido)", null, null, null, null, false));

        // 2026-06-12: regla "el último que escanea se lo queda". El dueño del pedido es el
        // repartidor del ÚLTIMO escaneo 'cargado'. Si otro lo tenía, al escanear pasa a mi
        // lista y desaparece de la del anterior (la lista filtra por dueño actual).
        // Si lo tenía yo mismo, no se agrega duplicado.
        var ultimoCargado = await _db.CafeQrEscaneos
            .Where(e => e.VentaId == v.Id && e.Accion == "cargado")
            .OrderByDescending(e => e.CreatedAt).ThenByDescending(e => e.Id)
            .FirstOrDefaultAsync();
        var yaEsMia = ultimoCargado is not null && ultimoCargado.RepartidorId == s.RepartidorId;

        string? transferidoDe = null;
        if (!yaEsMia)
        {
            if (ultimoCargado is not null && !v.EntregadoPorRepartidorId.HasValue)
            {
                var otro = await _db.CafeRepartidores.FindAsync(ultimoCargado.RepartidorId);
                transferidoDe = otro?.Nombre;
            }
            _db.CafeQrEscaneos.Add(new CafeQrEscaneo
            {
                VentaId = v.Id,
                RepartidorId = s.RepartidorId,
                Accion = "cargado",
                CreatedAt = DateTime.UtcNow,
                Ip = Request.HttpContext.Connection.RemoteIpAddress?.ToString()
            });
            await _db.SaveChangesAsync();
        }

        var totalCobrable = (v.ArcaImpTotal.HasValue && v.ArcaImpTotal.Value > 0m) ? v.ArcaImpTotal.Value : v.Total;
        var msg = yaEsMia
            ? $"Ya estaba en tu lista: {v.Numero}"
            : transferidoDe is not null
                ? $"⚠ Este pedido lo tenía {transferidoDe} — ahora pasó a TU lista: {v.Numero}"
                : $"✅ Cargado: {v.Numero}";
        return Ok(new EscanearResult(true, msg, v.Id, v.Numero,
            v.ClienteNombreSnapshot, totalCobrable, v.EntregadoPorRepartidorId.HasValue));
    }

    public record MisPedidosVentaDto(int Id, string Numero, DateTime Fecha,
        string? ClienteNombre, string? ClienteDireccion, string? ClienteLocalidad,
        decimal Total, decimal Saldo,
        bool YaEntregada, DateTime? EntregadoAt, string? EstadoPreparacion,
        DateTime CargadoAt,
        // 2026-06-08: comentario que dejó el repartidor al marcar entregado (opcional)
        string? ComentarioEntrega,
        // 2026-06-08 v2: true si la venta tiene PublicToken (el PDF se genera al toque).
        // En la práctica es true para todas las ventas creadas con el sistema actual.
        bool TienePdf,
        // 2026-06-11: datos del cliente para mostrar accesos rápidos (teléfono, Maps/Waze)
        // y para poder capturar la ubicación si todavía no la tiene.
        int? ClienteId,
        string? ClienteTelefono,
        decimal? ClienteLat,
        decimal? ClienteLng,
        // 2026-06-11: link de Maps que vos pegaste manual en la ficha del cliente — si existe
        // se prioriza sobre la búsqueda por dirección (más exacto). Lat/Lng siempre gana si están.
        string? ClienteMapeoLink,
        // 2026-06-22: si true, el repartidor tiene que pedir firma + nombre al receptor al entregar.
        // El modal de confirmacion se enriquece con canvas de firma + input nombre + opcion "Saltar con motivo".
        bool SolicitarFirmaEntrega = false);

    /// <summary>2026-06-09: cobros hechos por el repartidor (siempre en efectivo) — para el arqueo.</summary>
    public record MisPedidosCobroDto(int VentaId, decimal Importe, string Estado, DateTime FechaCobro);

    public record MisPedidosResult(int RepartidorId, string Nombre,
        List<MisPedidosVentaDto> Pedidos,
        // 2026-06-09: cobros del repartidor (todos en efectivo) — el frontend filtra por fecha y arma arqueo
        List<MisPedidosCobroDto> Cobros);

    /// <summary>Devuelve la lista de pedidos cargados por el repartidor. URL publica con
    /// token fijo del repartidor — sin PIN. El PIN solo se pide al CONFIRMAR entrega/cobro.</summary>
    // ─── 20/11/2026: el repartidor cambia el orden de SU ruta de hoy (botones o arrastrando) ───
    // Manda todas sus paradas de hoy en el orden nuevo; se renumeran 1..N y el Mapeo de la oficina
    // lo ve igual. En las que movió queda anotado quién y cuándo.
    public record OrdenRutaRequest(int[] StopIds, int[]? MovidaIds, string? Accion);

    [HttpPost("mis-pedidos/{tokenRepartidor}/mapeo/orden")]
    public async Task<IActionResult> OrdenRuta(string tokenRepartidor, [FromBody] OrdenRutaRequest req)
    {
        var r = await _db.CafeRepartidores.FirstOrDefaultAsync(x => x.PublicToken == tokenRepartidor && x.IsActive);
        if (r is null) return NotFound();
        if (req?.StopIds is null || req.StopIds.Length == 0) return BadRequest(new { error = "Nada para ordenar." });
        var driverIds = await _db.MapeoDrivers.Where(d => d.CafeRepartidorId == r.Id).Select(d => d.Id).ToListAsync();
        var hoyAr = DateTime.UtcNow.AddHours(-3).Date;
        var suyas = await _db.MapeoStops
            .Where(s => s.AssignedDriverId != null && driverIds.Contains(s.AssignedDriverId.Value) && s.FechaReparto == hoyAr)
            .ToListAsync();
        var porId = suyas.ToDictionary(s => s.Id);
        if (req.StopIds.Any(id => !porId.ContainsKey(id)))
            return BadRequest(new { error = "La ruta cambió mientras la mirabas. Tocá 🔄 y probá de nuevo." });

        // Las que mandó, en ese orden; las que no vinieron (recién asignadas) quedan al final como estaban.
        var orden = req.StopIds.Distinct().Select(id => porId[id]).ToList();
        orden.AddRange(suyas.Where(s => !req.StopIds.Contains(s.Id))
            .OrderBy(s => s.OrderInRoute ?? int.MaxValue).ThenBy(s => s.Id));
        var now = DateTime.UtcNow;
        int n = 1;
        foreach (var s in orden)
        {
            if (s.OrderInRoute != n) { s.OrderInRoute = n; s.UpdatedAt = now; }
            n++;
        }
        var nombre = string.IsNullOrWhiteSpace(r.Nombre) ? "El repartidor" : r.Nombre.Split(' ')[0];
        var texto = req.Accion switch
        {
            "despues" => $"{nombre} la pasó para después",
            "final" => $"{nombre} la dejó para el final",
            "ahora" => $"{nombre} la adelantó",
            _ => $"{nombre} la cambió de lugar"
        };
        foreach (var id in req.MovidaIds ?? Array.Empty<int>())
            if (porId.TryGetValue(id, out var m)) { m.MovidaTexto = texto; m.MovidaAt = now; }
        await _db.SaveChangesAsync();
        return Ok();
    }

    // ─── 20/11/2026: con qué vehículo sale a repartir (lo elige arriba, entre su nombre y Shell) ───
    public record CocheElegirRequest(string? Placa, string? Comentario);

    [HttpGet("mis-pedidos/{tokenRepartidor}/coche")]
    public async Task<IActionResult> MiCoche(string tokenRepartidor, [FromServices] FlotaService flota)
    {
        var r = await _db.CafeRepartidores.FirstOrDefaultAsync(x => x.PublicToken == tokenRepartidor && x.IsActive);
        if (r is null) return NotFound();
        return Ok(new { Elegido = await flota.ElegidoHoyAsync(r.Id), Opciones = await flota.CochesAsync(r.Id) });
    }

    [HttpPost("mis-pedidos/{tokenRepartidor}/coche")]
    public async Task<IActionResult> ElegirCoche(string tokenRepartidor, [FromBody] CocheElegirRequest req, [FromServices] FlotaService flota)
    {
        var r = await _db.CafeRepartidores.FirstOrDefaultAsync(x => x.PublicToken == tokenRepartidor && x.IsActive);
        if (r is null) return NotFound();
        var (ok, error) = await flota.ElegirAsync(r.Id, req.Placa, req.Comentario);
        if (!ok) return BadRequest(new { error });
        return Ok(await flota.ElegidoHoyAsync(r.Id));
    }

    public record KmPropioRequest(int Km);

    /// <summary>20/11/2026 (2ª): el dueño de un auto propio (Nacho, Siena) anota los km.</summary>
    [HttpPost("mis-pedidos/{tokenRepartidor}/coche/propio/{placa}/km")]
    public async Task<IActionResult> KmPropio(string tokenRepartidor, string placa, [FromBody] KmPropioRequest req, [FromServices] FlotaService flota)
    {
        var r = await _db.CafeRepartidores.FirstOrDefaultAsync(x => x.PublicToken == tokenRepartidor && x.IsActive);
        if (r is null) return NotFound();
        var (ok, error) = await flota.KmPropioAsync(r.Id, placa, req.Km);
        return ok ? Ok() : BadRequest(new { error });
    }

    /// <summary>20/11/2026 (2ª): el dueño de un auto propio cambia la foto desde el celu.</summary>
    [HttpPost("mis-pedidos/{tokenRepartidor}/coche/propio/{placa}/foto")]
    [RequestSizeLimit(20_000_000)]
    public async Task<IActionResult> FotoPropio(string tokenRepartidor, string placa, IFormFile? file, [FromServices] FlotaService flota)
    {
        var r = await _db.CafeRepartidores.FirstOrDefaultAsync(x => x.PublicToken == tokenRepartidor && x.IsActive);
        if (r is null) return NotFound();
        if (!await flota.EsPropioDeAsync(r.Id, placa)) return BadRequest(new { error = "Ese vehículo no es tuyo." });
        if (file is null || file.Length == 0) return BadRequest(new { error = "Elegí una foto." });
        using var ms = new MemoryStream();
        await file.CopyToAsync(ms); ms.Position = 0;
        var (ok, error) = await flota.GuardarFotoAsync(placa, ms);
        return ok ? Ok() : BadRequest(new { error });
    }

    [HttpGet("mis-pedidos/{tokenRepartidor}/coche/foto/{placa}")]
    public async Task<IActionResult> FotoCoche(string tokenRepartidor, string placa, [FromServices] FlotaService flota)
    {
        if (!await _db.CafeRepartidores.AnyAsync(x => x.PublicToken == tokenRepartidor && x.IsActive)) return NotFound();
        var foto = await flota.FotoAsync(placa);
        if (foto is null) return NotFound();
        Response.Headers.CacheControl = "private, max-age=604800";
        return File(foto, "image/jpeg");
    }

    [HttpGet("mis-pedidos/{tokenRepartidor}")]
    public async Task<IActionResult> MisPedidos(string tokenRepartidor, [FromQuery] int dias = 14)
    {
        var r = await _db.CafeRepartidores.FirstOrDefaultAsync(x => x.PublicToken == tokenRepartidor && x.IsActive);
        if (r is null) return NotFound(new { error = "Enlace invalido o repartidor inactivo" });

        var desde = DateTime.UtcNow.AddDays(-Math.Max(1, dias));
        // Traer todos los QrEscaneos "cargados" recientes del repartidor + datos de la venta
        // + LEFT JOIN con CafeClientes para traer telefono y coordenadas (Mapeo) si las tiene.
        var rows = await _db.CafeQrEscaneos
            .Where(e => e.RepartidorId == r.Id && e.Accion == "cargado" && e.CreatedAt >= desde)
            .OrderByDescending(e => e.CreatedAt)
            .Join(_db.CafeVentas, e => e.VentaId, v => v.Id, (e, v) => new { e, v })
            .GroupJoin(_db.CafeClientes, ev => ev.v.ClienteId, c => c.Id,
                       (ev, cs) => new { ev.e, ev.v, c = cs.FirstOrDefault() })
            .Select(x => new {
                x.v.Id, x.v.Numero, x.v.Fecha,
                ClienteNombre = x.v.ClienteNombreSnapshot,
                // 2026-06-18: para el repartidor importa DONDE entregar. Prioridad:
                //   1. DomicilioEntrega de la ficha actual del cliente (puede haber sido actualizado)
                //   2. DomicilioEntregaSnapshot (capturado al cargar la venta)
                //   3. Direccion de la ficha actual (fiscal)
                //   4. DireccionSnapshot
                ClienteDireccion = (x.c != null && x.c.DomicilioEntrega != null && x.c.DomicilioEntrega != "")
                    ? x.c.DomicilioEntrega
                    : ((x.v.ClienteDomicilioEntregaSnapshot != null && x.v.ClienteDomicilioEntregaSnapshot != "")
                        ? x.v.ClienteDomicilioEntregaSnapshot
                        : ((x.c != null && x.c.Direccion != null && x.c.Direccion != "")
                            ? x.c.Direccion
                            : x.v.ClienteDireccionSnapshot)),
                ClienteLocalidad = x.v.ClienteLocalidadSnapshot,
                Total = (x.v.ArcaImpTotal.HasValue && x.v.ArcaImpTotal.Value > 0m) ? x.v.ArcaImpTotal.Value : x.v.Total,
                x.v.EntregadoAt,
                YaEntregada = x.v.EntregadoPorRepartidorId.HasValue,
                x.v.EstadoPreparacion,
                CargadoAt = x.e.CreatedAt,
                x.v.ComentarioEntrega,
                // 2026-06-08 v2: con PublicToken alcanza — el PDF se genera al toque, no depende de Drive
                TienePdf = !string.IsNullOrEmpty(x.v.PublicToken),
                // 2026-06-11: campos para accesos rápidos del repartidor
                ClienteId = x.v.ClienteId,
                ClienteTelefono = (x.c != null ? x.c.Telefono : null) ?? x.v.ClienteTelefonoSnapshot,
                // 2026-07-02: si la venta tiene su propio link de Maps (override), gana sobre el del
                // cliente — y anulamos las coords del cliente para que ese link no sea pisado por el pin fijo.
                ClienteLat = (x.v.MapeoLink != null && x.v.MapeoLink != "") ? (decimal?)null : (x.c != null ? x.c.MapeoLat : null),
                ClienteLng = (x.v.MapeoLink != null && x.v.MapeoLink != "") ? (decimal?)null : (x.c != null ? x.c.MapeoLng : null),
                ClienteMapeoLink = (x.v.MapeoLink != null && x.v.MapeoLink != "") ? x.v.MapeoLink : (x.c != null ? x.c.MapeoLink : null),
                // 2026-06-22: flag para mostrar modal de firma al confirmar entrega
                x.v.SolicitarFirmaEntrega
            })
            .ToListAsync();

        // 2026-06-12: regla "el último que escanea se lo queda" — un pedido PENDIENTE solo
        // aparece en la lista de su dueño actual (el repartidor del último escaneo 'cargado').
        // Las ya entregadas no se filtran: quedan en el historial del que las trabajó.
        var idsParaDuenio = rows.Where(x => !x.YaEntregada).Select(x => x.Id).Distinct().ToList();
        if (idsParaDuenio.Count > 0)
        {
            var duenios = await _db.CafeQrEscaneos
                .Where(e => idsParaDuenio.Contains(e.VentaId) && e.Accion == "cargado")
                .Select(e => new { e.VentaId, e.RepartidorId, e.CreatedAt, e.Id })
                .ToListAsync();
            var duenioActual = duenios
                .GroupBy(e => e.VentaId)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(e => e.CreatedAt).ThenByDescending(e => e.Id).First().RepartidorId);
            rows = rows.Where(x => x.YaEntregada
                || !duenioActual.TryGetValue(x.Id, out var owner) || owner == r.Id).ToList();
        }
        // Dedupe: si el repartidor escaneó la misma venta varias veces, mostrarla una sola vez (el escaneo más reciente)
        rows = rows.GroupBy(x => x.Id).Select(g => g.OrderByDescending(x => x.CargadoAt).First()).ToList();

        // 2026-08-12: NO filtramos por la tabla de rechazos acá. Al rechazar ya se borra el escaneo
        // "cargado" (desvincula), así que la venta sale sola de la lista. Si el admin se la REASIGNA,
        // se crea un "cargado" nuevo y tiene que volver a aparecer — filtrar por rechazos la escondería
        // para siempre aunque se la reasignen (bug 2026-08-12).

        // Saldos: sumar cobranzas vigentes por venta
        var ventaIds = rows.Select(x => x.Id).Distinct().ToList();
        var pagosDic = ventaIds.Count == 0
            ? new Dictionary<int, decimal>()
            : await _db.CafeCobranzasComprobantes
                .Where(c => c.VentaId.HasValue && ventaIds.Contains(c.VentaId.Value) && c.Cobranza!.Estado == "VIGENTE")
                .GroupBy(c => c.VentaId!.Value)
                .Select(g => new { g.Key, S = g.Sum(x => x.Importe) })
                .ToDictionaryAsync(x => x.Key, x => x.S);

        // 15/10/2026: si la venta trae su propio link de Maps, mandar también el punto exacto (para Waze).
        var linksSinPunto = rows.Where(x => x.ClienteLat == null && !string.IsNullOrWhiteSpace(x.ClienteMapeoLink) && !x.YaEntregada)
            .Select(x => x.ClienteMapeoLink!.Trim()).Distinct().ToList();
        var coordsLink = await CoordsDeLinksAsync(linksSinPunto);
        (decimal? lat, decimal? lng) Punto(decimal? lat, decimal? lng, string? link)
            => lat.HasValue ? (lat, lng)
             : (!string.IsNullOrWhiteSpace(link) && coordsLink.TryGetValue(link.Trim(), out var c)) ? (c.lat, c.lng)
             : (null, null);

        var pedidos = rows.Select(x => new MisPedidosVentaDto(
            x.Id, x.Numero, x.Fecha,
            x.ClienteNombre, x.ClienteDireccion, x.ClienteLocalidad,
            x.Total, x.Total - (pagosDic.TryGetValue(x.Id, out var pg) ? pg : 0m),
            x.YaEntregada, x.EntregadoAt, x.EstadoPreparacion,
            x.CargadoAt,
            x.ComentarioEntrega,
            x.TienePdf,
            x.ClienteId, x.ClienteTelefono,
            Punto(x.ClienteLat, x.ClienteLng, x.ClienteMapeoLink).lat,
            Punto(x.ClienteLat, x.ClienteLng, x.ClienteMapeoLink).lng,
            x.ClienteMapeoLink,
            x.SolicitarFirmaEntrega
        )).ToList();

        // 2026-06-09: cobros del repartidor (siempre en efectivo, viven en Cafe_CobranzasPendientes).
        // Si el admin aprobo -> Estado='APROBADA'. Si rechazo -> 'RECHAZADA'. Sino 'PENDIENTE'.
        // Para el arqueo del repartidor sumamos PENDIENTE + APROBADA (todo lo que cobro en mano).
        var cobros = await _db.CafeCobranzasPendientes
            .Where(p => p.RepartidorId == r.Id
                     && p.Estado != "RECHAZADA"
                     && p.CreatedAt >= desde)
            .Select(p => new MisPedidosCobroDto(p.VentaId, p.Importe, p.Estado, p.CreatedAt))
            .ToListAsync();

        return Ok(new MisPedidosResult(r.Id, r.Nombre, pedidos, cobros));
    }

    public record MisPedidosResumenItemDto(string ProductoNombre, string? Formato, decimal Cantidad, decimal Subtotal);
    public record MisPedidosResumenDto(int VentaId, string Numero, string? ClienteNombre, string? ClienteDireccion,
        string? ClienteLocalidad, decimal Total, string? Observaciones, string? ComentarioEntrega,
        List<MisPedidosResumenItemDto> Items);

    /// <summary>2026-06-10: Devuelve el resumen de items + observaciones de una venta para
    /// que el repartidor lo vea en un modal dentro de Mis Pedidos (sin descargar PDF).
    /// Valida que la venta este en la lista del repartidor (QrEscaneos accion='cargado').</summary>
    [HttpGet("mis-pedidos/{tokenRepartidor}/venta/{ventaId:int}/resumen")]
    public async Task<IActionResult> MisPedidosResumen(string tokenRepartidor, int ventaId)
    {
        var r = await _db.CafeRepartidores.FirstOrDefaultAsync(x => x.PublicToken == tokenRepartidor && x.IsActive);
        if (r is null) return NotFound(new { error = "Enlace invalido o repartidor inactivo" });

        var enSuLista = await _db.CafeQrEscaneos.AnyAsync(e =>
            e.VentaId == ventaId && e.RepartidorId == r.Id && e.Accion == "cargado");
        if (!enSuLista) return Forbid();

        var v = await _db.CafeVentas
            .Include(x => x.Items!).ThenInclude(it => it.ProductoNav)
            .FirstOrDefaultAsync(x => x.Id == ventaId);
        if (v is null) return NotFound(new { error = "Venta no encontrada" });

        // Items desglosados (el repartidor ve TODO lo que tiene que llevar, sin agrupar por combo)
        var items = new List<MisPedidosResumenItemDto>();
        if (v.Items is not null)
        {
            foreach (var it in v.Items.OrderBy(x => x.Id))
            {
                var nombre = !string.IsNullOrWhiteSpace(it.ProductoNombreSnapshot)
                    ? it.ProductoNombreSnapshot
                    : (it.ProductoNav?.Nombre ?? (it.ServicioId.HasValue ? "Servicio" : "(producto)"));
                items.Add(new MisPedidosResumenItemDto(
                    nombre!,
                    it.Formato,
                    it.Cantidad,
                    it.Subtotal));
            }
        }

        var totalCobrable = (v.ArcaImpTotal.HasValue && v.ArcaImpTotal.Value > 0m) ? v.ArcaImpTotal.Value : v.Total;

        // 2026-06-18: mismo criterio que las otras cards — el repartidor necesita DomicilioEntrega prioritario.
        var dirResumen = string.IsNullOrWhiteSpace(v.ClienteDomicilioEntregaSnapshot)
            ? v.ClienteDireccionSnapshot
            : v.ClienteDomicilioEntregaSnapshot;
        return Ok(new MisPedidosResumenDto(
            v.Id, v.Numero,
            v.ClienteNombreSnapshot, dirResumen, v.ClienteLocalidadSnapshot,
            totalCobrable,
            v.Observaciones,
            v.ComentarioEntrega,
            items));
    }

    /// <summary>2026-06-05: Escaneo de QR desde la pantalla Mis Pedidos del repartidor.
    /// Usa el publicToken del repartidor (la URL fija) como autorizacion — no requiere PIN
    /// porque solo "carga" el pedido a la lista, no confirma entrega.</summary>
    [HttpPost("mis-pedidos/{tokenRepartidor}/escanear/{tokenVenta}")]
    public async Task<IActionResult> MisPedidosEscanear(string tokenRepartidor, string tokenVenta)
    {
        var r = await _db.CafeRepartidores.FirstOrDefaultAsync(x => x.PublicToken == tokenRepartidor && x.IsActive);
        if (r is null) return NotFound(new EscanearResult(false, "Enlace invalido o repartidor inactivo", null, null, null, null, false));

        var v = await _db.CafeVentas.FirstOrDefaultAsync(x => x.PublicToken == tokenVenta);
        if (v is null) return NotFound(new EscanearResult(false, "Venta no encontrada (QR invalido)", null, null, null, null, false));

        // Idempotente: no agregar duplicado
        var yaCargada = await _db.CafeQrEscaneos.AnyAsync(e =>
            e.VentaId == v.Id && e.RepartidorId == r.Id && e.Accion == "cargado");
        if (!yaCargada)
        {
            _db.CafeQrEscaneos.Add(new CafeQrEscaneo
            {
                VentaId = v.Id,
                RepartidorId = r.Id,
                Accion = "cargado",
                CreatedAt = DateTime.UtcNow,
                Ip = Request.HttpContext.Connection.RemoteIpAddress?.ToString()
            });
            await _db.SaveChangesAsync();
        }

        var totalCobrable = (v.ArcaImpTotal.HasValue && v.ArcaImpTotal.Value > 0m) ? v.ArcaImpTotal.Value : v.Total;
        var msg = yaCargada
            ? $"Ya estaba en tu lista: {v.Numero}"
            : $"✅ Cargado: {v.Numero}";
        return Ok(new EscanearResult(true, msg, v.Id, v.Numero,
            v.ClienteNombreSnapshot, totalCobrable, v.EntregadoPorRepartidorId.HasValue));
    }

    /// <summary>2026-06-08: Comentario opcional al marcar entrega ("dejé con el casero").</summary>
    // 2026-06-22: extender EntregarRequest con datos de firma + receptor. Todos opcionales para
    // compatibilidad con clientes viejos que no manden esos campos. Cuando v.SolicitarFirmaEntrega=true
    // el frontend deberia enviar FirmaBase64 + NombreReceptor, o MotivoSinFirma si se salto.
    public record EntregarRequest(
        string? Pin,
        string? Comentario = null,
        string? FirmaBase64 = null,
        string? NombreReceptor = null,
        string? DniReceptor = null,
        string? MotivoSinFirma = null);

    /// <summary>Marca como entregada una venta de la lista del repartidor.
    /// 2026-06-08: ya NO valida PIN — el publicToken (URL única del repartidor) basta como auth.
    /// El frontend muestra un botón "¿Confirmás?" para evitar tap accidental.
    /// Registra en QrEscaneos accion=entregado.</summary>
    [HttpPost("mis-pedidos/{tokenRepartidor}/entregar/{ventaId:int}")]
    public async Task<IActionResult> MisPedidosEntregar(string tokenRepartidor, int ventaId, [FromBody] EntregarRequest? req)
    {
        var r = await _db.CafeRepartidores.FirstOrDefaultAsync(x => x.PublicToken == tokenRepartidor && x.IsActive);
        if (r is null) return NotFound(new { error = "Enlace invalido" });

        var v = await _db.CafeVentas.FirstOrDefaultAsync(x => x.Id == ventaId);
        if (v is null) return NotFound(new { error = "Venta no encontrada" });

        // Verificar que sea de su lista
        var enSuLista = await _db.CafeQrEscaneos.AnyAsync(e =>
            e.VentaId == v.Id && e.RepartidorId == r.Id && e.Accion == "cargado");
        if (!enSuLista) return BadRequest(new { error = "Esta venta no esta en tu lista" });

        v.EntregadoPorRepartidorId = r.Id;
        v.EntregadoAt = DateTime.UtcNow;
        // 2026-06-08: comentario del repartidor (opcional)
        var comentario = req?.Comentario?.Trim();
        if (!string.IsNullOrWhiteSpace(comentario))
        {
            v.ComentarioEntrega = comentario.Length > 500 ? comentario.Substring(0, 500) : comentario;
        }
        // 2026-06-22: datos de firma + receptor (opcionales). Si vienen, los persistimos en la venta.
        var firma = req?.FirmaBase64?.Trim();
        var nombreReceptor = req?.NombreReceptor?.Trim();
        var motivoSin = req?.MotivoSinFirma?.Trim();
        if (!string.IsNullOrEmpty(firma))
        {
            v.FirmaBase64 = firma;
            v.EntregaFirmadaAt = DateTime.UtcNow;
        }
        if (!string.IsNullOrEmpty(nombreReceptor))
        {
            v.NombreReceptor = nombreReceptor.Length > 200 ? nombreReceptor.Substring(0, 200) : nombreReceptor;
        }
        if (!string.IsNullOrEmpty(req?.DniReceptor))
        {
            v.DniReceptor = req.DniReceptor.Length > 50 ? req.DniReceptor.Substring(0, 50) : req.DniReceptor;
        }
        if (!string.IsNullOrEmpty(motivoSin))
        {
            v.MotivoSinFirma = motivoSin.Length > 300 ? motivoSin.Substring(0, 300) : motivoSin;
        }
        if (v.EstadoPreparacion != null)
        {
            var estadoAntE2 = v.EstadoPreparacion;
            v.EstadoPreparacion = "ENTREGADO";
            v.PreparacionUpdatedAt = DateTime.UtcNow;
            // 2026-06-09 log
            _db.CafeVentaPreparacionLogs.Add(new CafeVentaPreparacionLog
            {
                VentaId = v.Id, EstadoAnterior = estadoAntE2, EstadoNuevo = "ENTREGADO",
                OperadorNombre = $"repartidor: {r.Nombre}",
                Notas = "Repartidor marco entregado desde /mis-pedidos" + (string.IsNullOrWhiteSpace(comentario) ? "" : $" — comentario: {comentario}"),
                CreatedAt = DateTime.UtcNow
            });
        }
        _db.CafeQrEscaneos.Add(new CafeQrEscaneo
        {
            VentaId = v.Id,
            RepartidorId = r.Id,
            Accion = "entregado",
            CreatedAt = DateTime.UtcNow,
            Ip = Request.HttpContext.Connection.RemoteIpAddress?.ToString()
        });
        await _db.SaveChangesAsync();
        return Ok(new { ok = true, mensaje = $"✓ Marcado como entregado" });
    }

    /// <summary>2026-06-08: Devuelve la URL del PDF de la venta en Google Drive (preview).
    /// Lo usa el botón "📄 Ver comprobante" en /mis-pedidos para que el repartidor vea
    /// la mercadería sin tener que armar UI nueva — reusa el PDF que ya existe.
    /// Solo accesible si la venta está en su lista.</summary>
    [HttpGet("mis-pedidos/{tokenRepartidor}/comprobante/{ventaId:int}")]
    public async Task<IActionResult> MisPedidosComprobante(string tokenRepartidor, int ventaId)
    {
        var r = await _db.CafeRepartidores.FirstOrDefaultAsync(x => x.PublicToken == tokenRepartidor && x.IsActive);
        if (r is null) return NotFound(new { error = "Enlace invalido" });
        var enSuLista = await _db.CafeQrEscaneos.AnyAsync(e =>
            e.VentaId == ventaId && e.RepartidorId == r.Id && e.Accion == "cargado");
        if (!enSuLista) return BadRequest(new { error = "Esta venta no esta en tu lista" });

        var v = await _db.CafeVentas
            .Where(x => x.Id == ventaId)
            .Select(x => new { x.PublicToken, x.Numero })
            .FirstOrDefaultAsync();
        if (v is null) return NotFound(new { error = "Venta no encontrada" });
        if (string.IsNullOrEmpty(v.PublicToken))
            return Ok(new { url = (string?)null, numero = v.Numero, mensaje = "Esta venta no tiene token público" });

        // 2026-06-08 v2: usar el endpoint público que GENERA el PDF al toque (no depende de Drive).
        // Así siempre funciona, incluso si la venta es nueva y todavía no se subió a Drive.
        var url = $"/api/cafe/ventas/publica/{v.PublicToken}/pdf";
        return Ok(new { url, numero = v.Numero });
    }

    // ═══════════════════════════════════════════════════════════════════════
    //  20/10/2026: sección "Oficina" del link (ver Services/RepartidorOficina.cs)
    // ═══════════════════════════════════════════════════════════════════════

    public record OficinaLinkDto(List<string> Permisos, string? ShellSaldo, DateTime? ShellAt);
    public record BancoAbrirRequest(string Operador, string Pin);
    public record BancoSaldoDto(decimal Saldo, DateTime Fecha, string Operador);

    /// <summary>Qué cuadraditos ve este link y el saldo de Shell (ese lo ven todos, sin tilde).</summary>
    [HttpGet("mis-pedidos/{tokenRepartidor}/oficina")]
    public async Task<IActionResult> MiOficina(string tokenRepartidor)
    {
        var r = await _db.CafeRepartidores.AsNoTracking()
            .FirstOrDefaultAsync(x => x.PublicToken == tokenRepartidor && x.IsActive);
        if (r is null) return NotFound(new { error = "Link inválido" });

        var permisos = new List<string>();
        if (r.VerComprobantes) permisos.Add("comprobantes");
        permisos.AddRange(RepartidorOficina.Todas.Where(RepartidorOficina.Parse(r.Oficina).Contains));

        var shell = await _db.Set<ShellAccount>().AsNoTracking().OrderByDescending(s => s.Id).FirstOrDefaultAsync();
        return Ok(new OficinaLinkDto(permisos, shell?.LastSaldo, shell?.LastSaldoAt));
    }

    // 4 números son 10.000 combinaciones y el link no tiene login: después de 5 claves mal, 15 minutos
    // sin poder probar (por link). Vive en memoria: alcanza para frenar a alguien probando a mano.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (int Fallas, DateTime Hasta)> _bancoIntentos = new();

    /// <summary>Saldo del banco: pide la clave (PIN de operador) de Osmar, Germán o Gabriel.
    /// Es el último saldo que bajó el robot del Galicia (el mismo de la alerta "banco bajo").</summary>
    [HttpPost("mis-pedidos/{tokenRepartidor}/oficina/banco")]
    public async Task<IActionResult> MiOficinaBanco(string tokenRepartidor, [FromBody] BancoAbrirRequest req)
    {
        var r = await RepartidorOficina.ConPermisoAsync(_db, tokenRepartidor, RepartidorOficina.Banco);
        if (r is null) return NotFound(new { error = "No tenés habilitado ver el banco" });

        if (_bancoIntentos.TryGetValue(tokenRepartidor, out var it) && it.Fallas >= 5 && it.Hasta > DateTime.UtcNow)
            return StatusCode(429, new { error = $"Demasiadas claves mal. Probá de nuevo en {Math.Max(1, (int)Math.Ceiling((it.Hasta - DateTime.UtcNow).TotalMinutes))} minutos." });

        var op = (req.Operador ?? "").Trim().ToUpperInvariant();
        var pin = (req.Pin ?? "").Trim();
        var row = RepartidorOficina.ClaveBanco.Contains(op) ? await _db.CafeOperadoresPin.FindAsync(op) : null;
        if (row is null || pin.Length < 4 || !BCrypt.Net.BCrypt.Verify(pin, row.PinHash))
        {
            var fallas = (it.Hasta > DateTime.UtcNow ? it.Fallas : 0) + 1;
            _bancoIntentos[tokenRepartidor] = (fallas, DateTime.UtcNow.AddMinutes(15));
            return Unauthorized(new { error = "Clave incorrecta" });
        }
        _bancoIntentos.TryRemove(tokenRepartidor, out _);

        var mov = await _db.CafeExtractoMovimientos.AsNoTracking()
            .OrderByDescending(m => m.Fecha).ThenByDescending(m => m.Id)
            .FirstOrDefaultAsync();
        if (mov is null) return NotFound(new { error = "Todavía no hay movimientos del banco" });
        return Ok(new BancoSaldoDto(mov.Saldo, mov.Fecha, op));
    }

    // ═══════════════════════════════════════════════════════════════════════
    //  16/10/2026: "Comprobantes" en el link del repartidor
    // ═══════════════════════════════════════════════════════════════════════
    // Pedido del dueño: él y sus hermanos (Gabriel, German, Osmar) necesitan bajar un comprobante
    // desde el celu y mandarlo por WhatsApp sin entrar al sistema. Solo para el repartidor que
    // tiene el tilde VerComprobantes (lo prende la oficina). Ven TODOS los comprobantes de venta,
    // no solo los suyos, pero solo para ver/bajar: no cambian nada.

    public record ComprobanteLinkDto(int Id, DateTime Fecha, string Tipo, string TipoTexto, string NumeroTexto,
        string Cliente, decimal Total, bool ArcaPendiente,
        // 17/10/2026: el estado, como en el listado de Ventas. Pago: "Pagada" / "Debe $X" / "Pendiente"
        // (nivel ok/parcial/pend; vacio = no es deuda: NC, presupuesto, anulada con NC, ya facturada).
        string? PagoTexto = null, string PagoNivel = "",
        string? EstadoPreparacion = null,
        string? EntregadoPor = null, DateTime? EntregadoAt = null, bool Retira = false,
        string? LoTiene = null, string? Rechazo = null, string? RechazoMotivo = null,
        decimal? Cobrado = null, string? ComentarioEntrega = null);
    public record ComprobantesLinkDto(bool Aplica, List<ComprobanteLinkDto> Items, bool HayMas);

    private static readonly string[] TiposComprobanteLink = { "FA", "FB", "FC", "NCA", "NCB", "NCC", "X", "PRO" };

    private static string TipoTextoLink(string t) => t switch
    {
        "FA" => "Factura A", "FB" => "Factura B", "FC" => "Factura C",
        "NCA" => "Nota de crédito A", "NCB" => "Nota de crédito B", "NCC" => "Nota de crédito C",
        "X" => "Presupuesto", "PRO" => "Proforma",
        _ => "Comprobante"
    };

    /// <summary>Lista para la pantalla "Comprobantes": sin filtro, los ultimos 50 (del mas nuevo al
    /// mas viejo). Con texto busca por cliente, razon social o numero; con dia, solo ese dia.
    /// "saltar" es para el boton "Ver mas viejos".</summary>
    [HttpGet("mis-pedidos/{tokenRepartidor}/comprobantes")]
    public async Task<IActionResult> MisComprobantes(string tokenRepartidor, [FromQuery] string? q = null,
        [FromQuery] DateTime? dia = null, [FromQuery] int saltar = 0)
    {
        var r = await _db.CafeRepartidores.AsNoTracking()
            .FirstOrDefaultAsync(x => x.PublicToken == tokenRepartidor && x.IsActive);
        if (r is null || !r.VerComprobantes) return Ok(new ComprobantesLinkDto(false, new(), false));

        const int porPagina = 50;
        var query = _db.CafeVentas.AsNoTracking()
            .Where(v => TiposComprobanteLink.Contains(v.TipoComprobante) && v.Estado != "anulado");
        if (dia.HasValue)
        {
            var d = dia.Value.Date;
            var d1 = d.AddDays(1);
            query = query.Where(v => v.Fecha >= d && v.Fecha < d1);
        }
        var texto = (q ?? "").Trim();
        if (texto.Length > 0)
        {
            // Numero de factura: "12345" o "0003-00012345" → busca por el numero de ARCA.
            var soloDigitos = new string(texto.Where(char.IsDigit).ToArray());
            int? nro = null;
            if (soloDigitos.Length > 0 && soloDigitos.Length == texto.Replace("-", "").Replace(" ", "").Length)
            {
                var ultimos = texto.Contains('-') ? texto[(texto.LastIndexOf('-') + 1)..] : soloDigitos;
                if (int.TryParse(ultimos.TrimStart('0').Length == 0 ? "0" : ultimos.TrimStart('0'), out var n)) nro = n;
            }
            query = query.Where(v =>
                (v.ClienteNombreSnapshot != null && v.ClienteNombreSnapshot.Contains(texto))
                || (v.ClienteRazonSocialSnapshot != null && v.ClienteRazonSocialSnapshot.Contains(texto))
                || v.Numero.Contains(texto)
                || (nro != null && v.ArcaCbteNro == nro));
        }

        var filas = await query
            .OrderByDescending(v => v.Fecha).ThenByDescending(v => v.Id)
            .Skip(Math.Max(0, saltar)).Take(porPagina + 1)
            .Select(v => new
            {
                v.Id, v.Fecha, v.TipoComprobante, v.Numero, v.ClienteNombreSnapshot, v.ClienteRazonSocialSnapshot,
                v.Total, v.ArcaImpTotal, v.ArcaEstado, v.ArcaCae, v.ArcaPtoVta, v.ArcaCbteNro,
                v.EstadoPreparacion, v.EntregadoPorRepartidorId, v.EntregadoAt, v.Retira, v.ComentarioEntrega,
                v.NotaCreditoVentaId, v.FacturadaComoVentaId
            })
            .ToListAsync();

        // 17/10/2026: pago y entrega, con las MISMAS cuentas que el listado de Ventas
        // (CafeVentasController.GetSaldos y la carga de escaneos/rechazos/cobrado del listado).
        var ids = filas.Select(f => f.Id).ToList();
        var pagados = await _db.CafeCobranzasComprobantes.AsNoTracking()
            .Where(c => c.VentaId != null && ids.Contains(c.VentaId!.Value) && c.Cobranza!.Estado == "VIGENTE")
            .GroupBy(c => c.VentaId!.Value)
            .Select(g => new { VentaId = g.Key, Pagado = g.Sum(x => x.Importe) })
            .ToDictionaryAsync(x => x.VentaId, x => x.Pagado);
        var escaneos = (await _db.CafeQrEscaneos.AsNoTracking()
                .Where(e => ids.Contains(e.VentaId) && e.Accion == "cargado")
                .Join(_db.CafeRepartidores, e => e.RepartidorId, rr => rr.Id, (e, rr) => new { e.VentaId, e.CreatedAt, rr.Nombre })
                .ToListAsync())
            .GroupBy(x => x.VentaId).ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.CreatedAt).First());
        var rechazos = (await _db.CafeRepartidorRechazos.AsNoTracking()
                .Where(x => x.Origen == "venta_cafe" && ids.Contains(x.ReferenciaId))
                .Join(_db.CafeRepartidores, x => x.RepartidorId, rr => rr.Id, (x, rr) => new { VentaId = x.ReferenciaId, x.CreatedAt, rr.Nombre, x.Motivo })
                .ToListAsync())
            .GroupBy(x => x.VentaId).ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.CreatedAt).First());
        var cobrado = await _db.CafeCobranzasPendientes.AsNoTracking()
            .Where(x => ids.Contains(x.VentaId) && x.Estado != "RECHAZADA")
            .GroupBy(x => x.VentaId)
            .Select(g => new { VentaId = g.Key, Total = g.Sum(x => x.Importe) })
            .ToDictionaryAsync(x => x.VentaId, x => x.Total);
        var repIds = filas.Where(f => f.EntregadoPorRepartidorId.HasValue).Select(f => f.EntregadoPorRepartidorId!.Value).Distinct().ToList();
        var repNombres = await _db.CafeRepartidores.AsNoTracking().Where(x => repIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Nombre);

        var items = filas.Take(porPagina).Select(v =>
        {
            var esArca = v.TipoComprobante is "FA" or "FB" or "FC" or "NCA" or "NCB" or "NCC";
            var autorizada = esArca && v.ArcaEstado == "autorizado" && !string.IsNullOrEmpty(v.ArcaCae)
                             && v.ArcaPtoVta.HasValue && v.ArcaCbteNro.HasValue;
            string numero;
            if (autorizada) numero = $"{v.ArcaPtoVta!.Value:D4}-{v.ArcaCbteNro!.Value:D8}";
            // Igual que el PDF del presupuesto: "CAFE-2026-2052" → "N° 2052".
            else if (v.TipoComprobante == "X" && v.Numero.Contains('-')) numero = "N° " + v.Numero[(v.Numero.LastIndexOf('-') + 1)..];
            else numero = v.Numero;
            var cliente = !string.IsNullOrWhiteSpace(v.ClienteRazonSocialSnapshot)
                ? v.ClienteRazonSocialSnapshot! : (v.ClienteNombreSnapshot ?? "Consumidor final");
            // Facturas: el total con IVA que registro ARCA (Total puede ser el neto).
            var total = autorizada && v.ArcaImpTotal.HasValue ? v.ArcaImpTotal.Value : v.Total;
            var esNc = v.TipoComprobante.StartsWith("NC");

            // Pago: lo cobrable de una factura es el total con IVA (ArcaImpTotal).
            string? pagoTexto = null; var pagoNivel = "";
            var totalCobrar = v.ArcaImpTotal is > 0m ? v.ArcaImpTotal.Value : v.Total;
            var pagado = pagados.TryGetValue(v.Id, out var pg) ? pg : 0m;
            if (esNc) pagoTexto = null;
            else if (v.NotaCreditoVentaId.HasValue) pagoTexto = "Anulada con NC";
            else if (v.FacturadaComoVentaId.HasValue) pagoTexto = "Facturada";
            else if (v.TipoComprobante == "PRO") pagoTexto = null;   // presupuesto: no es deuda
            else if (totalCobrar - pagado <= 0.01m) { pagoTexto = "Pagada"; pagoNivel = "ok"; }
            else if (pagado > 0.01m) { pagoTexto = $"Debe ${(totalCobrar - pagado).ToString("N0", new System.Globalization.CultureInfo("es-AR"))}"; pagoNivel = "parcial"; }
            else { pagoTexto = "Pendiente"; pagoNivel = "pend"; }

            // Entrega: rechazo "vigente" = no entregada y sin reasignar despues (igual que Ventas).
            escaneos.TryGetValue(v.Id, out var esc);
            string? rechNombre = null, rechMotivo = null;
            if (!v.EntregadoPorRepartidorId.HasValue && rechazos.TryGetValue(v.Id, out var rech)
                && (esc == null || rech.CreatedAt >= esc.CreatedAt))
            { rechNombre = rech.Nombre; rechMotivo = rech.Motivo; }
            var entregadoPor = v.EntregadoPorRepartidorId.HasValue && repNombres.TryGetValue(v.EntregadoPorRepartidorId.Value, out var nm) ? nm : null;

            if (esNc && total > 0) total = -total;
            return new ComprobanteLinkDto(v.Id, v.Fecha, v.TipoComprobante, TipoTextoLink(v.TipoComprobante),
                numero, cliente, total, esArca && !autorizada,
                pagoTexto, pagoNivel, v.EstadoPreparacion, entregadoPor, v.EntregadoAt, v.Retira,
                esc?.Nombre, rechNombre, rechMotivo,
                cobrado.TryGetValue(v.Id, out var cb) ? cb : null, v.ComentarioEntrega);
        }).ToList();

        return Ok(new ComprobantesLinkDto(true, items, filas.Count > porPagina));
    }

    /// <summary>El PDF de un comprobante para bajarlo o compartirlo. Es el mismo PDF que recibe el
    /// cliente (el del link publico de la venta); si la venta vieja no tenia token, se le crea.</summary>
    [HttpGet("mis-pedidos/{tokenRepartidor}/comprobantes/{ventaId:int}/pdf")]
    public async Task<IActionResult> MiComprobantePdf(string tokenRepartidor, int ventaId)
    {
        var r = await _db.CafeRepartidores.AsNoTracking()
            .FirstOrDefaultAsync(x => x.PublicToken == tokenRepartidor && x.IsActive);
        if (r is null || !r.VerComprobantes) return NotFound(new { error = "No tenés habilitado ver comprobantes" });
        var v = await _db.CafeVentas.FirstOrDefaultAsync(x => x.Id == ventaId);
        if (v is null || !TiposComprobanteLink.Contains(v.TipoComprobante)) return NotFound(new { error = "Comprobante no encontrado" });
        if (string.IsNullOrEmpty(v.PublicToken))
        {
            v.PublicToken = CafeVentasController.GeneratePublicToken();
            await _db.SaveChangesAsync();
        }
        return Redirect($"/api/cafe/ventas/publica/{v.PublicToken}/pdf");
    }

    // 21/10/2026: pedido del dueño: Gabriel, German y Osmar asignan el repartidor desde
    // "Comprobantes" en el celu. Mismo efecto que "Asignar repartidor" de Ventas en la compu
    // (CafeRepartidoresController.ReasignarEscaneo, sin marcar entregada): el escaneo "cargado"
    // es lo que despues dice "Lo tiene X". Solo con el tilde VerComprobantes.

    public record RepartidorOpcionDto(int Id, string Nombre);
    public record AsignarDesdeLinkRequest(int? RepartidorId, bool Retira = false);

    [HttpGet("mis-pedidos/{tokenRepartidor}/comprobantes/repartidores")]
    public async Task<IActionResult> RepartidoresParaAsignar(string tokenRepartidor)
    {
        var r = await _db.CafeRepartidores.AsNoTracking()
            .FirstOrDefaultAsync(x => x.PublicToken == tokenRepartidor && x.IsActive);
        if (r is null || !r.VerComprobantes) return NotFound(new { error = "No tenés habilitado ver comprobantes" });
        var lista = await _db.CafeRepartidores.AsNoTracking()
            .Where(x => x.IsActive)
            .OrderBy(x => x.Nombre)
            .Select(x => new RepartidorOpcionDto(x.Id, x.Nombre))
            .ToListAsync();
        return Ok(lista);
    }

    [HttpPost("mis-pedidos/{tokenRepartidor}/comprobantes/{ventaId:int}/asignar")]
    public async Task<IActionResult> AsignarDesdeLink(string tokenRepartidor, int ventaId, [FromBody] AsignarDesdeLinkRequest req)
    {
        var r = await _db.CafeRepartidores.AsNoTracking()
            .FirstOrDefaultAsync(x => x.PublicToken == tokenRepartidor && x.IsActive);
        if (r is null || !r.VerComprobantes) return NotFound(new { error = "No tenés habilitado ver comprobantes" });
        var v = await _db.CafeVentas.FirstOrDefaultAsync(x => x.Id == ventaId);
        if (v is null || !TiposComprobanteLink.Contains(v.TipoComprobante) || v.Estado == "anulado")
            return NotFound(new { error = "Comprobante no encontrado" });
        if (v.TipoComprobante.StartsWith("NC")) return BadRequest(new { error = "Una nota de crédito no se reparte" });
        if (v.EntregadoAt.HasValue) return BadRequest(new { error = "Ya está entregado: eso se cambia desde la compu" });

        CafeRepartidor? nuevo = null;
        if (!req.Retira && req.RepartidorId.HasValue)
        {
            nuevo = await _db.CafeRepartidores.FirstOrDefaultAsync(x => x.Id == req.RepartidorId.Value && x.IsActive);
            if (nuevo is null) return NotFound(new { error = "Ese repartidor ya no está activo" });
        }

        var existentes = await _db.CafeQrEscaneos
            .Where(e => e.VentaId == v.Id && e.Accion == "cargado")
            .ToListAsync();
        _db.CafeQrEscaneos.RemoveRange(existentes);
        v.Retira = req.Retira;
        if (nuevo is not null)
        {
            var origen = $"link-{r.Nombre}";
            _db.CafeQrEscaneos.Add(new CafeQrEscaneo
            {
                VentaId = v.Id,
                RepartidorId = nuevo.Id,
                Accion = "cargado",
                CreatedAt = DateTime.UtcNow,
                Ip = origen.Length > 64 ? origen[..64] : origen
            });
        }
        await _db.SaveChangesAsync();
        return Ok(new { ok = true, loTiene = nuevo?.Nombre, retira = v.Retira });
    }

    // 2026-06-10: SoloCobrar=true → carga la cobranza pero NO marca esta venta como entregada
    // (sirve para "cobranza suelta" que el admin imputa a otra venta del cliente)
    // 2026-06-22: extender con datos de firma + receptor (opcional). Solo se persisten si NO es SoloCobrar.
    public record CobrarRequestV2(
        string? Pin,
        decimal Importe,
        string? Notas,
        bool SoloCobrar = false,
        string? FirmaBase64 = null,
        string? NombreReceptor = null,
        string? DniReceptor = null,
        string? MotivoSinFirma = null);

    /// <summary>Carga un cobro pendiente para esta venta.
    /// 2026-06-08: ya NO valida PIN — el cobro queda como PRE-CARGA pendiente de aprobación del admin
    /// (no toca plata real hasta que admin la aprueba en /cafe/cobranzas-pendientes). El frontend
    /// muestra "¿Confirmás?" para evitar tap accidental.
    /// Registra en QrEscaneos accion=cobrado. Marca entregado tambien.</summary>
    [HttpPost("mis-pedidos/{tokenRepartidor}/cobrar/{ventaId:int}")]
    public async Task<IActionResult> MisPedidosCobrar(string tokenRepartidor, int ventaId, [FromBody] CobrarRequestV2 req)
    {
        var r = await _db.CafeRepartidores.FirstOrDefaultAsync(x => x.PublicToken == tokenRepartidor && x.IsActive);
        if (r is null) return NotFound(new { error = "Enlace invalido" });

        var v = await _db.CafeVentas.FirstOrDefaultAsync(x => x.Id == ventaId);
        if (v is null) return NotFound(new { error = "Venta no encontrada" });

        var importe = Math.Max(0m, req.Importe);
        if (importe <= 0m) return BadRequest(new { error = "Ingresá un importe mayor a 0" });

        // Verificar que sea de su lista
        var enSuLista = await _db.CafeQrEscaneos.AnyAsync(e =>
            e.VentaId == v.Id && e.RepartidorId == r.Id && e.Accion == "cargado");
        if (!enSuLista) return BadRequest(new { error = "Esta venta no esta en tu lista" });

        // Crear cobranza pendiente (admin aprueba despues)
        var pend = new CafeCobranzaPendiente
        {
            VentaId = v.Id,
            RepartidorId = r.Id,
            Importe = importe,
            // 2026-06-10: SoloCobrar → no se marca como entregado (cobranza suelta)
            MarcadoEntregado = !req.SoloCobrar,
            Notas = string.IsNullOrWhiteSpace(req.Notas) ? null : req.Notas!.Trim(),
            Estado = "PENDIENTE",
            CreatedAt = DateTime.UtcNow
        };
        _db.CafeCobranzasPendientes.Add(pend);

        // Marcar entregado en la venta (solo si NO es "cobranza suelta")
        if (!req.SoloCobrar)
        {
            v.EntregadoPorRepartidorId = r.Id;
            v.EntregadoAt = DateTime.UtcNow;
            if (v.EstadoPreparacion != null)
            {
                var estadoAntCob = v.EstadoPreparacion;
                v.EstadoPreparacion = "ENTREGADO";
                v.PreparacionUpdatedAt = DateTime.UtcNow;
                // 2026-06-09 log
                _db.CafeVentaPreparacionLogs.Add(new CafeVentaPreparacionLog
                {
                    VentaId = v.Id, EstadoAnterior = estadoAntCob, EstadoNuevo = "ENTREGADO",
                    OperadorNombre = $"repartidor: {r.Nombre}",
                    Notas = $"Cobro precargado desde /mis-pedidos — importe ${importe:N2}",
                    CreatedAt = DateTime.UtcNow
                });
            }
            // 2026-06-22: datos de firma + receptor (igual que en MisPedidosEntregar)
            var firma2 = req.FirmaBase64?.Trim();
            var nombreRec2 = req.NombreReceptor?.Trim();
            var motivoSin2 = req.MotivoSinFirma?.Trim();
            if (!string.IsNullOrEmpty(firma2))
            {
                v.FirmaBase64 = firma2;
                v.EntregaFirmadaAt = DateTime.UtcNow;
            }
            if (!string.IsNullOrEmpty(nombreRec2))
            {
                v.NombreReceptor = nombreRec2.Length > 200 ? nombreRec2.Substring(0, 200) : nombreRec2;
            }
            if (!string.IsNullOrEmpty(req.DniReceptor))
            {
                v.DniReceptor = req.DniReceptor.Length > 50 ? req.DniReceptor.Substring(0, 50) : req.DniReceptor;
            }
            if (!string.IsNullOrEmpty(motivoSin2))
            {
                v.MotivoSinFirma = motivoSin2.Length > 300 ? motivoSin2.Substring(0, 300) : motivoSin2;
            }
        }

        // Log de escaneo: accion cobrado (o cobrado_suelto si no se entrego)
        _db.CafeQrEscaneos.Add(new CafeQrEscaneo
        {
            VentaId = v.Id,
            RepartidorId = r.Id,
            Accion = req.SoloCobrar ? "cobrado_suelto" : "cobrado",
            CreatedAt = DateTime.UtcNow,
            Ip = Request.HttpContext.Connection.RemoteIpAddress?.ToString()
        });

        await _db.SaveChangesAsync();
        return Ok(new { ok = true, pendienteId = pend.Id, mensaje = $"✓ Cobro $ {importe:N2} cargado (pendiente de aprobar)" });
    }

    // ══════════════════════════════════════════════════════════════════════════════
    // 18/11/2026: "↩ Me equivoqué" — el repartidor corrige solo lo que marcó mal HOY.
    // Pedido del dueño: "que cuando cargan algo mal, ya sea entrega o cobranza, puedan arreglarlo".
    // (Caso: Walter marcó El Túnel "solo entregué" y lo había cobrado.)
    //   cobre       → "También lo cobré": carga el cobro (queda PENDIENTE para Osmar, como siempre).
    //   importe     → "Cobré otro importe": cambia el monto del cobro pendiente.
    //   no_cobre    → "No lo cobré": el cobro pendiente pasa a RECHAZADA (no se borra: queda el rastro).
    //   no_entregue → "No lo entregué": vuelve a su lista (estado de armado anterior) y sus cobros
    //                 pendientes de esa venta pasan a RECHAZADA.
    // Límites: solo ventas entregadas por él HOY (hora AR). Si Osmar ya APROBÓ el cobro, la plata ya
    // está en la caja: no se toca desde el celu, se le dice que avise a la oficina.
    // Cada corrección deja un renglón "me equivoqué: …" en el historial de la venta.
    // ══════════════════════════════════════════════════════════════════════════════
    public record CorregirRequest(string Accion, decimal? Importe = null);

    [HttpPost("mis-pedidos/{tokenRepartidor}/corregir/{ventaId:int}")]
    public async Task<IActionResult> MisPedidosCorregir(string tokenRepartidor, int ventaId, [FromBody] CorregirRequest req)
    {
        var r = await _db.CafeRepartidores.FirstOrDefaultAsync(x => x.PublicToken == tokenRepartidor && x.IsActive);
        if (r is null) return NotFound(new { error = "Enlace invalido" });

        var v = await _db.CafeVentas.FirstOrDefaultAsync(x => x.Id == ventaId);
        if (v is null) return NotFound(new { error = "Venta no encontrada" });

        var hoyAr = DateTime.UtcNow.AddHours(-3).Date;
        if (v.EntregadoPorRepartidorId != r.Id || v.EntregadoAt is null || v.EntregadoAt.Value.AddHours(-3).Date != hoyAr)
            return BadRequest(new { error = "Solo podés corregir lo que entregaste hoy. Para lo de otros días avisale a la oficina." });

        var cobros = await _db.CafeCobranzasPendientes
            .Where(p => p.VentaId == v.Id && p.RepartidorId == r.Id && p.Estado != "RECHAZADA")
            .OrderByDescending(p => p.Id)
            .ToListAsync();
        if (cobros.Any(p => p.Estado == "APROBADA"))
            return BadRequest(new { error = "Osmar ya aprobó el cobro de este pedido. Avisale a la oficina para que lo corrija." });
        var pendiente = cobros.FirstOrDefault(p => p.Estado == "PENDIENTE");

        var ahora = DateTime.UtcNow;
        var totalCobrable = (v.ArcaImpTotal.HasValue && v.ArcaImpTotal.Value > 0m) ? v.ArcaImpTotal.Value : v.Total;
        string detalle, mensaje;

        void Rechazar(CafeCobranzaPendiente p, string motivo)
        {
            p.Estado = "RECHAZADA";
            p.RechazadaMotivo = motivo;
            p.RevisadaPor = $"repartidor: {r.Nombre}";
            p.RevisadaAt = ahora;
        }

        switch ((req?.Accion ?? "").Trim().ToLowerInvariant())
        {
            case "cobre":
            {
                if (pendiente is not null)
                    return BadRequest(new { error = "Ya tiene un cobro cargado. Si el monto está mal, usá \"Cobré otro importe\"." });
                var imp = Math.Round(req!.Importe ?? totalCobrable, 2);
                if (imp <= 0m) return BadRequest(new { error = "Ingresá un importe mayor a 0" });
                _db.CafeCobranzasPendientes.Add(new CafeCobranzaPendiente
                {
                    VentaId = v.Id, RepartidorId = r.Id, Importe = imp, MarcadoEntregado = true,
                    Notas = "Me equivoqué: lo había marcado solo entregado", Estado = "PENDIENTE", CreatedAt = ahora
                });
                _db.CafeQrEscaneos.Add(new CafeQrEscaneo
                {
                    VentaId = v.Id, RepartidorId = r.Id, Accion = "cobrado", CreatedAt = ahora,
                    Ip = Request.HttpContext.Connection.RemoteIpAddress?.ToString()
                });
                detalle = $"me equivoqué: también lo cobré, {VentaHistorialRecorder.Plata(imp)} (queda para que lo apruebe Osmar)";
                mensaje = $"💰 Cobro {VentaHistorialRecorder.Plata(imp)} cargado";
                break;
            }
            case "importe":
            {
                if (pendiente is null) return BadRequest(new { error = "Este pedido no tiene cobro cargado." });
                var imp = Math.Round(req!.Importe ?? 0m, 2);
                if (imp <= 0m) return BadRequest(new { error = "Ingresá un importe mayor a 0" });
                if (imp == pendiente.Importe) return BadRequest(new { error = "Es el mismo importe que ya estaba." });
                var antes = pendiente.Importe;
                pendiente.Importe = imp;
                var nota = $"Me equivoqué: era {VentaHistorialRecorder.Plata(antes)}";
                var notas = string.IsNullOrWhiteSpace(pendiente.Notas) ? nota : pendiente.Notas + " · " + nota;
                pendiente.Notas = notas.Length > 500 ? notas[..500] : notas;
                detalle = $"me equivoqué: cambió el importe cobrado de {VentaHistorialRecorder.Plata(antes)} a {VentaHistorialRecorder.Plata(imp)}";
                mensaje = $"✏ Importe cambiado a {VentaHistorialRecorder.Plata(imp)}";
                break;
            }
            case "no_cobre":
            {
                if (pendiente is null) return BadRequest(new { error = "Este pedido no tiene cobro cargado." });
                foreach (var p in cobros) Rechazar(p, "El repartidor se equivocó: no lo cobró");
                detalle = $"me equivoqué: no lo cobré (se sacó el cobro de {VentaHistorialRecorder.Plata(pendiente.Importe)})";
                mensaje = "✕ Cobro sacado";
                break;
            }
            case "no_entregue":
            {
                foreach (var p in cobros) Rechazar(p, "El repartidor se equivocó: no lo entregó");
                // Vuelve al estado de armado que tenía antes de marcarla entregada (no a "Para armar":
                // ya está armada y la tiene él en la camioneta).
                if (v.EstadoPreparacion == "ENTREGADO")
                {
                    var anterior = await _db.CafeVentaPreparacionLogs
                        .Where(l => l.VentaId == v.Id && l.EstadoNuevo == "ENTREGADO")
                        .OrderByDescending(l => l.Id).Select(l => l.EstadoAnterior).FirstOrDefaultAsync();
                    var volverA = string.IsNullOrEmpty(anterior) || anterior == "ENTREGADO" ? "EN_CAMINO" : anterior;
                    _db.CafeVentaPreparacionLogs.Add(new CafeVentaPreparacionLog
                    {
                        VentaId = v.Id, EstadoAnterior = "ENTREGADO", EstadoNuevo = volverA,
                        OperadorNombre = $"repartidor: {r.Nombre}",
                        Notas = "Me equivoqué desde /mis-pedidos: no lo entregó, vuelve a su lista",
                        CreatedAt = ahora
                    });
                    v.EstadoPreparacion = volverA;
                    v.PreparacionUpdatedAt = ahora;
                }
                v.EntregadoPorRepartidorId = null;
                v.EntregadoAt = null;
                v.ComentarioEntrega = null;
                v.FirmaBase64 = null; v.EntregaFirmadaAt = null;
                v.NombreReceptor = null; v.DniReceptor = null; v.MotivoSinFirma = null;
                var escEntregado = await _db.CafeQrEscaneos
                    .Where(e => e.VentaId == v.Id && e.Accion == "entregado").ToListAsync();
                _db.CafeQrEscaneos.RemoveRange(escEntregado);
                detalle = "me equivoqué: no lo entregué, vuelve a su lista"
                    + (cobros.Count > 0 ? $" (se sacó el cobro de {VentaHistorialRecorder.Plata(cobros.Sum(p => p.Importe))})" : "");
                mensaje = "↩ Volvió a tu lista de pendientes";
                break;
            }
            default:
                return BadRequest(new { error = "Acción inválida" });
        }

        _db.CafeVentaHistorial.Add(new CafeVentaHistorial
        {
            VentaId = v.Id, Tipo = "ENTREGA", Quien = r.Nombre, Desde = "celu",
            Detalle = detalle, CreatedAt = ahora
        });
        await _db.SaveChangesAsync();
        return Ok(new { ok = true, mensaje });
    }

    public record CapturarUbicacionRequest(decimal Lat, decimal Lng);

    /// <summary>2026-06-11: el repartidor parado en la puerta del cliente captura su GPS actual
    /// y lo guarda en CafeCliente.MapeoLat/Lng. Sólo guarda si el cliente AÚN no tiene coords —
    /// no pisa nada. La próxima visita ya muestra los enlaces de Maps/Waze.</summary>
    [HttpPost("mis-pedidos/{tokenRepartidor}/cliente/{clienteId:int}/capturar-ubicacion")]
    public async Task<IActionResult> CapturarUbicacionCliente(
        string tokenRepartidor, int clienteId, [FromBody] CapturarUbicacionRequest req)
    {
        var r = await _db.CafeRepartidores.FirstOrDefaultAsync(x => x.PublicToken == tokenRepartidor && x.IsActive);
        if (r is null) return NotFound(new { error = "Enlace invalido" });

        if (req.Lat == 0 && req.Lng == 0)
            return BadRequest(new { error = "Coordenadas vacias" });
        if (req.Lat < -90 || req.Lat > 90 || req.Lng < -180 || req.Lng > 180)
            return BadRequest(new { error = "Coordenadas fuera de rango" });

        var c = await _db.CafeClientes.FirstOrDefaultAsync(x => x.Id == clienteId);
        if (c is null) return NotFound(new { error = "Cliente no encontrado" });

        if (c.MapeoLat.HasValue && c.MapeoLng.HasValue)
            return Ok(new { ok = true, yaExistia = true, mensaje = "Este cliente ya tenia ubicacion guardada" });

        c.MapeoLat = req.Lat;
        c.MapeoLng = req.Lng;
        if (string.IsNullOrEmpty(c.MapeoLink))
            c.MapeoLink = $"https://www.google.com/maps/search/?api=1&query={req.Lat.ToString(System.Globalization.CultureInfo.InvariantCulture)},{req.Lng.ToString(System.Globalization.CultureInfo.InvariantCulture)}";

        await _db.SaveChangesAsync();
        return Ok(new { ok = true, yaExistia = false, mensaje = "✓ Ubicacion guardada. La proxima entrega ya va a tener el enlace de Maps." });
    }

    public record ReportarErrorUbicacionRequest(decimal? Lat, decimal? Lng);

    /// <summary>2026-08-13: el repartidor SOLO AVISA que la ubicacion esta mal. Ya NO la modifica
    /// ni la borra (eso no funcionaba en la calle). Dispara el aviso "UBICACION_ERRONEA" de Mis Alertas
    /// (campanita/Telegram/WhatsApp) para que la corrijan desde el sistema (armado de ruta). Si el celu
    /// mando Lat/Lng, van SOLO como pista dentro del aviso; nunca pisan la ubicacion guardada.</summary>
    [HttpPost("mis-pedidos/{tokenRepartidor}/cliente/{clienteId:int}/reportar-error-ubicacion")]
    public async Task<IActionResult> ReportarErrorUbicacion(
        string tokenRepartidor, int clienteId, [FromBody] ReportarErrorUbicacionRequest req)
    {
        var r = await _db.CafeRepartidores.FirstOrDefaultAsync(x => x.PublicToken == tokenRepartidor && x.IsActive);
        if (r is null) return NotFound(new { error = "Enlace invalido" });

        var c = await _db.CafeClientes.FirstOrDefaultAsync(x => x.Id == clienteId);
        if (c is null) return NotFound(new { error = "Cliente no encontrado" });

        // Pista opcional: donde estaba parado el repartidor. NO se guarda como ubicacion del cliente.
        string? hint = null;
        if (req.Lat.HasValue && req.Lng.HasValue &&
            req.Lat.Value >= -90 && req.Lat.Value <= 90 && req.Lng.Value >= -180 && req.Lng.Value <= 180)
        {
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            hint = $"https://www.google.com/maps/search/?api=1&query={req.Lat.Value.ToString(ci)},{req.Lng.Value.ToString(ci)}";
        }

        var direccion = !string.IsNullOrWhiteSpace(c.Direccion) ? c.Direccion! : "(sin direccion cargada)";
        await NotificarUbicacionErroneaAsync(r.Nombre, c.Nombre, direccion, hint);
        return Ok(new { ok = true, reemplazado = false, mensaje = "✓ Listo, avisamos a la oficina. Van a corregir la ubicacion." });
    }

    // ============================================================
    // 2026-06-17: ME1 (MercadoLibre) en /mis-pedidos del repartidor.
    // El admin asigna desde /meli/me1/entregas, el repartidor las ve
    // como cards amarillas y marca entregado desde el celu.
    // ============================================================

    public record MisPedidosMe1Dto(
        int Id, long MeliShipmentId, long? MeliOrderId,
        string? ReceiverName, string? BuyerNickname, string? ReceiverPhone,
        string? AddressLine, string? Neighborhood, string? City, string? State, string? ZipCode,
        decimal? OrderTotal, string? ItemsSummary, string? TrackingNumber,
        string? Status, string? Substatus,
        DateTime? DateShipped, DateTime? DateDelivered,
        bool YaEntregada, DateTime? EntregadoAt,
        // 2026-10-16: punto exacto que manda MeLi, para el botón grande "Ir con Waze"
        decimal? Latitude = null, decimal? Longitude = null
    );

    // ── 2026-07-27: Ruta del Mapeo (Flex/paradas) en SOLO-LECTURA para el teléfono del repartidor ──
    public record MisPedidosMapeoDto(
        int Id, int? OrderInRoute, string Origin, string? OriginRefId,
        string? Nombre, string Direccion, string? Localidad,
        decimal Latitude, decimal Longitude, string? Telefono,
        string? Comprador, long? NumeroVenta,
        bool Entregado, DateTime? DateDelivered,
        // 2026-09-02: cerrada SIN entregar (cancelada, "no encontró", o MeLi avisó que no se
        // entregó). No cuenta como entregada, pero tampoco le queda pendiente.
        bool NoEntregada = false,
        // 2026-09-02: el repartidor la tildó a mano en su lista. Es SOLO visual — sirve para que la
        // lista avance a la parada siguiente. No toca MercadoLibre, no genera cobranza y no cuenta
        // como entrega en ningún número. Se usa sobre todo en los Flex, que se cierran en la app de
        // MeLi y tardan en confirmarse.
        bool Visto = false,
        // 2026-09-02: lo que el comprador escribió del domicilio ("entregar de 8 a 17 hs", "no hay
        // timbre"). Ya lo guardábamos y no se veía en ningún lado: el repartidor lo necesita ANTES
        // de bajarse. Si la parada se marcó como no entregada, el motivo va adelante con "⚠ ... · ".
        string? Notas = null,
        // Domicilio COMERCIAL segun MercadoLibre (lo que la etiqueta imprime asi).
        bool EsComercial = false,
        // 27/11/2026: parada de COBRANZA ("Mandar a cobrar"): cuánto cobrar y de qué comprobantes.
        decimal? CobrarSaldo = null,
        string? CobrarDetalle = null
    );

    /// <summary>Paradas del Mapeo asignadas a este repartidor (vía MapeoDrivers.CafeRepartidorId),
    /// en orden de ruta. SOLO LECTURA: el repartidor ve su recorrido; NO marca entregado acá
    /// (los Flex se cierran por la app de Flex de MeLi). No genera cobranzas ni toca el rinde.</summary>
    [HttpGet("mis-pedidos/{tokenRepartidor}/mapeo")]
    public async Task<IActionResult> MisPedidosMapeo(string tokenRepartidor)
    {
        var r = await _db.CafeRepartidores.FirstOrDefaultAsync(x => x.PublicToken == tokenRepartidor && x.IsActive);
        if (r is null) return NotFound(new { error = "Enlace invalido o repartidor inactivo" });

        // MapeoDrivers vinculados a este repartidor real.
        var driverIds = await _db.MapeoDrivers.Where(d => d.CafeRepartidorId == r.Id).Select(d => d.Id).ToListAsync();
        if (driverIds.Count == 0) return Ok(new List<MisPedidosMapeoDto>());

        // ⚠ 2026-09-03 REGLA DE ORO: al repartidor le llega SOLO el día de hoy. En el mapa se puede
        // estar armando el reparto de mañana o del sábado, con zonas y choferes ya asignados —
        // nada de eso tiene que aparecerle en el celular hasta que llegue ese día.
        var hoyAr = DateTime.UtcNow.AddHours(-3).Date;
        var stops = await _db.MapeoStops
            .Where(s => s.AssignedDriverId != null && driverIds.Contains(s.AssignedDriverId.Value)
                     && s.FechaReparto == hoyAr)
            .OrderBy(s => s.OrderInRoute ?? int.MaxValue).ThenBy(s => s.Id)
            .ToListAsync();

        // Enriquecer Flex/ME1 con datos del envío de MeLi (comprador, nº venta, entregado).
        var refs = stops.Where(s => (s.Origin == "flex" || s.Origin == "me1") && s.OriginRefId != null)
                        .Select(s => long.TryParse(s.OriginRefId, out var v) ? v : 0L).Where(v => v != 0L).Distinct().ToList();
        var ships = refs.Count == 0
            ? new Dictionary<long, MeliShipment>()
            : await _db.MeliShipments.Where(m => refs.Contains(m.MeliShipmentId)).ToDictionaryAsync(m => m.MeliShipmentId);

        // ¿Ya se entregó? Lo contesta el mismo servicio que usan el mapa y el dashboard, así los tres
        // dicen lo mismo — y vale para TODOS los orígenes, no solo los de MeLi. 2026-09-02
        var entregasPorStop = await _entregas.EntregasAsync(stops);
        var noEntregadas = await _entregas.NoEntregadasAsync(stops);
        var vistos = await LeerVistosAsync(r.Id);

        // 27/11/2026: cobranzas mandadas → cuánto cobrar HOY (se calcula al momento: si la oficina
        // ya imputó un pago, el monto baja solo).
        var cobrar = new Dictionary<int, (decimal saldo, string detalle)>();
        var stopsCob = stops.Where(s => s.Origin == CobranzaVisitaService.Origin).ToList();
        if (stopsCob.Count > 0)
        {
            var cobSvc = HttpContext.RequestServices.GetRequiredService<CobranzaVisitaService>();
            foreach (var s in stopsCob)
            {
                // 01/12/2026: con lo elegido en la ventanita (importe y cuota de máquina).
                var ac = await cobSvc.ACobrarAsync(s.OriginRefId);
                var det = ac.Detalle;
                if (ac.Usd is > 0m) det += (ac.Pesos > 0.01m ? " · además USD " : " · cobrar USD ") + ac.Usd.Value.ToString("N0", new System.Globalization.CultureInfo("es-AR"));
                cobrar[s.Id] = (ac.Pesos, det);
            }
        }

        var result = stops.Select(s =>
        {
            string? comprador = null; long? numeroVenta = null;
            entregasPorStop.TryGetValue(s.Id, out var entregadaAt);
            bool entregado = entregadaAt.HasValue;
            DateTime? dd = entregadaAt;
            if ((s.Origin == "flex" || s.Origin == "me1") && s.OriginRefId != null
                && long.TryParse(s.OriginRefId, out var sid) && ships.TryGetValue(sid, out var m))
            {
                comprador = m.BuyerNickname;
                numeroVenta = m.MeliOrderId;
            }
            return new MisPedidosMapeoDto(
                s.Id, s.OrderInRoute, s.Origin, s.OriginRefId,
                s.Alias ?? s.ContactName, s.Direccion, s.Localidad,
                s.Latitude, s.Longitude, s.Telefono,
                comprador, numeroVenta, entregado, dd,
                !entregado && noEntregadas.Contains(s.Id),
                vistos.Contains(s.Id),
                s.Notas,
                (s.Origin == "flex" || s.Origin == "me1") && s.OriginRefId != null
                    && long.TryParse(s.OriginRefId, out var sid2) && ships.TryGetValue(sid2, out var m2)
                    && string.Equals(m2.DeliveryPreference, "business", StringComparison.OrdinalIgnoreCase),
                cobrar.TryGetValue(s.Id, out var cb) ? cb.saldo : null,
                cobrar.TryGetValue(s.Id, out var cb2) ? cb2.detalle : null);
        }).ToList();

        return Ok(result);
    }

    // ══════════════════════════════════════════════════════════════════════════════
    // 2026-09-02: TILDE VISUAL de la lista del repartidor.
    //
    // Los Flex se cierran en la app de MercadoLibre, no acá, y MeLi tarda en confirmarlos. Sin esto
    // el envío ya entregado se le queda arriba de la lista sin tildar mientras él va tres cuadras
    // más adelante, y la lista deja de servirle para ubicarse.
    //
    // El tilde es SOLO visual: hace avanzar su lista y nada más. No toca MercadoLibre, no marca
    // entregado, no genera cobranza y NO cuenta como entrega en ningún número del sistema. Cuando
    // MeLi después confirma de verdad, el renglón pasa solo a entregado real.
    //
    // Se guarda en AppSettings (una fila por repartidor y por día) para no tocar el esquema de la
    // base: agregar una columna obligaría a correr un ALTER a mano en producción. Es el mismo
    // criterio que ya usan los colores de zona del mapa y los chats de Depósito.
    // ══════════════════════════════════════════════════════════════════════════════

    /// <summary>Clave del día para ese repartidor. La fecha va en hora argentina: la lista es "la de hoy".</summary>
    private static string VistosKey(int repartidorId)
        => $"mapeo.visto.rep{repartidorId}.{DateTime.UtcNow.AddHours(-3):yyyy-MM-dd}";

    private async Task<HashSet<int>> LeerVistosAsync(int repartidorId)
    {
        var s = await _db.AppSettings.FindAsync(VistosKey(repartidorId));
        if (s is null || string.IsNullOrWhiteSpace(s.Value)) return new HashSet<int>();
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<List<int>>(s.Value)?.ToHashSet()
                   ?? new HashSet<int>();
        }
        catch { return new HashSet<int>(); }   // dato raro: arrancamos limpio, no rompemos la pantalla
    }

    public record CobranzaVisitaCobroRequest(decimal Importe, string? Notas);

    /// <summary>27/11/2026: el repartidor cobró una cobranza que le mandaron ("Mandar a cobrar").
    /// Queda como cobro PENDIENTE para que la oficina lo apruebe e impute (igual que los cobros de
    /// ventas), contra el comprobante más viejo que debe. La parada se cierra como hecha.</summary>
    [HttpPost("mis-pedidos/{tokenRepartidor}/cobranza/{stopId:int}")]
    public async Task<IActionResult> CobrarCobranzaVisita(string tokenRepartidor, int stopId, [FromBody] CobranzaVisitaCobroRequest req)
    {
        var r = await _db.CafeRepartidores.FirstOrDefaultAsync(x => x.PublicToken == tokenRepartidor && x.IsActive);
        if (r is null) return NotFound(new { error = "Enlace invalido o repartidor inactivo" });
        if (req is null || req.Importe <= 0m) return BadRequest(new { error = "Ingresá un importe mayor a 0" });

        var driverIds = await _db.MapeoDrivers.Where(d => d.CafeRepartidorId == r.Id).Select(d => d.Id).ToListAsync();
        var stop = await _db.MapeoStops.FirstOrDefaultAsync(s => s.Id == stopId && s.Origin == CobranzaVisitaService.Origin);
        if (stop is null) return NotFound(new { error = "Cobranza no encontrada" });
        if (stop.AssignedDriverId == null || !driverIds.Contains(stop.AssignedDriverId.Value))
            return BadRequest(new { error = "Esa cobranza no es tuya" });

        var cobSvc = HttpContext.RequestServices.GetRequiredService<CobranzaVisitaService>();
        var (cid, vid) = CobranzaVisitaService.ParseRef(stop.OriginRefId);
        var ac = await cobSvc.ACobrarAsync(stop.OriginRefId);
        var comps = ac.Comps;
        int? ventaId = comps.Count > 0 ? comps[0].VentaId : vid;
        if (ventaId is null)
        {
            // Ya no debe nada en el sistema: igual se registra contra su última venta, así la plata no se pierde.
            ventaId = await _db.CafeVentas.Where(v => v.ClienteId == cid && v.Estado != "anulado")
                .OrderByDescending(v => v.Fecha).Select(v => (int?)v.Id).FirstOrDefaultAsync();
        }
        if (ventaId is null) return BadRequest(new { error = "No encontré a qué venta cargarlo: avisá a la oficina" });

        var notas = "Cobranza mandada (" + (comps.Count <= 1 ? (comps.FirstOrDefault()?.Numero ?? "sin deuda") : $"{comps.Count} comprobantes") + ")";
        // 01/12/2026: si iba la cuota de una máquina, la marca [máq id:monto] le dice a Nueva cobranza que la
        // tilde al revisarlo (primero la cuota, el resto a las facturas). Con la marca, "Aprobar" directo no va.
        if (ac.Maquina is not null && ac.MaquinaMonto > 0.01m)
            notas = $"[máq {ac.Maquina.ComodatoId}:{ac.MaquinaMonto.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)}] Cuota {ac.Maquina.Texto}"
                  + (ac.Maquina.EnDolares ? " (USD " : " ($ ") + ac.MaquinaMonto.ToString("N0", new System.Globalization.CultureInfo("es-AR")) + ")" + " · " + notas;
        if (!string.IsNullOrWhiteSpace(req.Notas)) notas += " · " + req.Notas.Trim();
        if (notas.Length > 500) notas = notas[..500];
        _db.CafeCobranzasPendientes.Add(new CafeCobranzaPendiente
        {
            VentaId = ventaId.Value,
            RepartidorId = r.Id,
            Importe = req.Importe,
            MarcadoEntregado = false,
            Notas = notas,
            Estado = "PENDIENTE",
            CreatedAt = DateTime.UtcNow
        });
        _db.CafeQrEscaneos.Add(new CafeQrEscaneo
        {
            VentaId = ventaId.Value, RepartidorId = r.Id, Accion = "cobrado_suelto", CreatedAt = DateTime.UtcNow,
            Ip = Request.HttpContext.Connection.RemoteIpAddress?.ToString()
        });
        stop.InternalStatus = "entregado";
        stop.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return Ok(new { ok = true, mensaje = $"💰 Cobro $ {req.Importe:N2} cargado (pendiente de aprobar)" });
    }

    public record NoEntregadaRequest(string Motivo);

    /// <summary>
    /// 2026-09-02: "FUI Y NO SE PUDO". El repartidor pasó por el domicilio y no pudo entregar.
    ///
    /// Ojo con la diferencia, que es la que se nos escapó y dejó una ruta abierta toda la noche:
    ///   · RECHAZAR  = "esta no me la llevo" → la parada le sale de la ruta y vuelve al pool.
    ///   · ACÁ       = "fui y no se pudo"    → la parada LE QUEDA, marcada como fallida, porque se
    ///                                          gastó el viaje y eso tiene que verse en el día.
    ///
    /// Cierra la parada (deja de contar como pendiente, así su recorrido puede terminar) pero NO es
    /// una entrega: en el mapa sale con la cruz roja y el motivo. Es todo INTERNO — no le escribe
    /// nada a MercadoLibre; el Flex se sigue cerrando en la app de ellos.
    /// </summary>
    [HttpPost("mis-pedidos/{tokenRepartidor}/no-entregada/{stopId:int}")]
    public async Task<IActionResult> MarcarNoEntregada(string tokenRepartidor, int stopId, [FromBody] NoEntregadaRequest req)
    {
        var r = await _db.CafeRepartidores.FirstOrDefaultAsync(x => x.PublicToken == tokenRepartidor && x.IsActive);
        if (r is null) return NotFound(new { error = "Enlace invalido o repartidor inactivo" });

        var motivo = (req?.Motivo ?? "").Trim();
        if (motivo.Length == 0) return BadRequest(new { error = "Decinos por qué no se pudo entregar" });
        if (motivo.Length > 200) motivo = motivo.Substring(0, 200);

        var driverIds = await _db.MapeoDrivers.Where(d => d.CafeRepartidorId == r.Id).Select(d => d.Id).ToListAsync();
        var stop = await _db.MapeoStops.FirstOrDefaultAsync(s => s.Id == stopId);
        if (stop is null) return NotFound(new { error = "Parada no encontrada" });
        if (stop.AssignedDriverId == null || !driverIds.Contains(stop.AssignedDriverId.Value))
            return BadRequest(new { error = "Esa parada no es tuya" });

        stop.InternalStatus = "no_encontrado";
        // El motivo va adelante de las notas para que se lea primero en el globito del mapa,
        // sin borrar lo que ya hubiera anotado (nº de venta, "tocar timbre 3 veces", etc).
        var marca = $"⚠ No se pudo entregar: {motivo} ({r.Nombre})";
        stop.Notas = string.IsNullOrWhiteSpace(stop.Notas) ? marca : $"{marca} · {stop.Notas}";
        if (stop.Notas.Length > 500) stop.Notas = stop.Notas.Substring(0, 500);
        stop.UpdatedAt = DateTime.UtcNow;

        // Si la había tildado a mano, ese tilde ya no hace falta.
        var vistos = await LeerVistosAsync(r.Id);
        if (vistos.Remove(stopId))
        {
            var k = VistosKey(r.Id);
            var setting = await _db.AppSettings.FindAsync(k);
            if (setting is not null)
            {
                setting.Value = System.Text.Json.JsonSerializer.Serialize(vistos.OrderBy(x => x).ToList());
                setting.UpdatedAt = DateTime.UtcNow;
            }
        }

        await _db.SaveChangesAsync();

        var descripcion = (stop.Alias ?? stop.ContactName ?? "Parada") +
            (string.IsNullOrWhiteSpace(stop.Direccion) ? "" : $" · {stop.Direccion}") +
            (string.IsNullOrWhiteSpace(stop.Localidad) ? "" : $" · {stop.Localidad}");
        await NotificarEnvioRechazadoAsync(r.Nombre, descripcion, motivo, noPudoEntregar: true);

        return Ok(new { ok = true, motivo });
    }

    public record VistoRequest(bool Visto);

    /// <summary>Tilda (o destilda) una parada en la lista del repartidor. Solo visual — ver el bloque
    /// de arriba. Valida que la parada sea de él, igual que el resto de la pantalla.</summary>
    [HttpPost("mis-pedidos/{tokenRepartidor}/visto/{stopId:int}")]
    public async Task<IActionResult> MarcarVisto(string tokenRepartidor, int stopId, [FromBody] VistoRequest req)
    {
        var r = await _db.CafeRepartidores.FirstOrDefaultAsync(x => x.PublicToken == tokenRepartidor && x.IsActive);
        if (r is null) return NotFound(new { error = "Enlace invalido o repartidor inactivo" });

        var driverIds = await _db.MapeoDrivers.Where(d => d.CafeRepartidorId == r.Id).Select(d => d.Id).ToListAsync();
        var stop = await _db.MapeoStops.FirstOrDefaultAsync(s => s.Id == stopId);
        if (stop is null) return NotFound(new { error = "Parada no encontrada" });
        if (stop.AssignedDriverId == null || !driverIds.Contains(stop.AssignedDriverId.Value))
            return BadRequest(new { error = "Esa parada no es tuya" });

        // 2026-09-02: las paradas SUELTAS (las que se cargan a mano en el mapa, sin venta ni envío
        // atrás) no las confirma nadie más: no hay factura, ni MercadoLibre, ni otro circuito que
        // las cierre. Para esas el tilde del repartidor ES la entrega, y la oficina la ve entregada
        // en el mapa. Para todo el resto (ventas, alquileres, Flex, ME1, visitas) el tilde sigue
        // siendo solo visual, porque cada una tiene su propia forma de cerrarse de verdad.
        var esParadaSuelta = stop.Origin is "manual" or "favorito";
        if (esParadaSuelta)
        {
            stop.InternalStatus = req.Visto ? "entregado" : "pending";
            stop.UpdatedAt = DateTime.UtcNow;
            var vistosSuelta = await LeerVistosAsync(r.Id);
            if (vistosSuelta.Remove(stopId))   // si venía tildada a mano, ya no hace falta
            {
                var k = VistosKey(r.Id);
                var st2 = await _db.AppSettings.FindAsync(k);
                if (st2 is not null) st2.Value = System.Text.Json.JsonSerializer.Serialize(vistosSuelta.OrderBy(x => x).ToList());
            }
            await _db.SaveChangesAsync();
            return Ok(new { ok = true, visto = req.Visto, entregada = req.Visto });
        }

        var vistos = await LeerVistosAsync(r.Id);
        if (req.Visto) vistos.Add(stopId); else vistos.Remove(stopId);

        var key = VistosKey(r.Id);
        var valor = System.Text.Json.JsonSerializer.Serialize(vistos.OrderBy(x => x).ToList());
        var setting = await _db.AppSettings.FindAsync(key);
        if (setting is null) _db.AppSettings.Add(new AppSetting { Key = key, Value = valor, UpdatedAt = DateTime.UtcNow });
        else { setting.Value = valor; setting.UpdatedAt = DateTime.UtcNow; }

        // Limpieza: los tildes son del día. Borramos los de más de una semana para no acumular filas.
        var corte = $"mapeo.visto.rep{r.Id}.{DateTime.UtcNow.AddHours(-3).AddDays(-7):yyyy-MM-dd}";
        var viejos = await _db.AppSettings
            .Where(x => x.Key.StartsWith($"mapeo.visto.rep{r.Id}.") && string.Compare(x.Key, corte) < 0)
            .ToListAsync();
        if (viejos.Count > 0) _db.AppSettings.RemoveRange(viejos);

        await _db.SaveChangesAsync();
        return Ok(new { ok = true, visto = req.Visto, entregada = false });
    }

    /// <summary>2026-06-17: lista las ME1 asignadas al repartidor (pendientes + las que el repartidor entrego).
    /// Misma autenticacion que /mis-pedidos: PublicToken del repartidor + repartidor activo.</summary>
    [HttpGet("mis-pedidos/{tokenRepartidor}/me1")]
    public async Task<IActionResult> MisPedidosMe1(string tokenRepartidor, [FromQuery] int dias = 14)
    {
        var r = await _db.CafeRepartidores.FirstOrDefaultAsync(x => x.PublicToken == tokenRepartidor && x.IsActive);
        if (r is null) return NotFound(new { error = "Enlace invalido o repartidor inactivo" });

        var desde = DateTime.UtcNow.AddDays(-Math.Max(1, dias));

        // Trae ME1 asignadas al repartidor (pendientes) + las que el repartidor marco entregadas
        // dentro del rango (para que vea su historial reciente).
        var list = await _db.MeliShipments
            .Where(s => s.Mode == "me1" &&
                ((s.RepartidorAsignadoId == r.Id && s.Status != "delivered" && s.Status != "not_delivered" && s.Status != "cancelled")
                 || (s.EntregadoPorRepartidorId == r.Id && s.EntregadoPorRepartidorAt >= desde)))
            .OrderByDescending(s => s.DateCreated ?? s.LastSyncedAt)
            .ToListAsync();

        return Ok(list.Select(s => new MisPedidosMe1Dto(
            s.Id, s.MeliShipmentId, s.MeliOrderId,
            s.ReceiverName, s.BuyerNickname, s.ReceiverPhone,
            s.AddressLine, s.Neighborhood, s.City, s.State, s.ZipCode,
            s.OrderTotal, s.ItemsSummary, s.TrackingNumber,
            s.Status, s.Substatus,
            s.DateShipped, s.DateDelivered,
            s.EntregadoPorRepartidorId.HasValue, s.EntregadoPorRepartidorAt,
            s.Latitude, s.Longitude
        )));
    }

    /// <summary>2026-06-17: marca un envio ME1 como entregado desde el celu del repartidor.
    /// Llama a la API de MeLi (irreversible). Doble confirmacion se hace en el frontend.
    /// Valida que el envio este asignado a este repartidor y que aun no este entregado.</summary>
    [HttpPost("mis-pedidos/{tokenRepartidor}/me1/{shipmentId:int}/entregar")]
    public async Task<IActionResult> EntregarMe1(string tokenRepartidor, int shipmentId)
    {
        var r = await _db.CafeRepartidores.FirstOrDefaultAsync(x => x.PublicToken == tokenRepartidor && x.IsActive);
        if (r is null) return NotFound(new { error = "Enlace invalido o repartidor inactivo" });

        var ship = await _db.MeliShipments.FirstOrDefaultAsync(s => s.Id == shipmentId);
        if (ship is null) return NotFound(new { error = "Envio no encontrado" });
        if (ship.RepartidorAsignadoId != r.Id) return Forbid();
        if (ship.Status == "delivered") return BadRequest(new { error = "Este envio ya esta entregado en MeLi" });

        var (ok, error) = await _me1Service.SetMe1StatusAsync(
            shipmentId, "delivered", null, null, null,
            $"Entregado por {r.Nombre} via app");
        if (!ok) return BadRequest(new { error = error ?? "No se pudo marcar entregado en MeLi" });

        ship.EntregadoPorRepartidorId = r.Id;
        ship.EntregadoPorRepartidorAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        return Ok(new { ok = true });
    }

    /// <summary>2026-11-25: "Avisar despacho" desde el celu del repartidor (si la oficina no lo avisó al
    /// armar el recorrido). Es el mismo "Sí, sale hoy": MeLi le avisa al comprador "En camino" y, como ya
    /// tiene repartidor, el robot manda "Salió a distribución" enseguida.</summary>
    [HttpPost("mis-pedidos/{tokenRepartidor}/me1/{shipmentId:int}/despachar")]
    public async Task<IActionResult> DespacharMe1(string tokenRepartidor, int shipmentId, [FromServices] Me1AvisosService avisos)
    {
        var r = await _db.CafeRepartidores.FirstOrDefaultAsync(x => x.PublicToken == tokenRepartidor && x.IsActive);
        if (r is null) return NotFound(new { error = "Enlace invalido o repartidor inactivo" });

        var ship = await _db.MeliShipments.AsNoTracking().FirstOrDefaultAsync(s => s.Id == shipmentId);
        if (ship is null) return NotFound(new { error = "Envio no encontrado" });
        if (ship.RepartidorAsignadoId != r.Id) return Forbid();
        if (!MeliShipmentService.Me1SinDespachar(ship.Status, ship.Substatus))
            return BadRequest(new { error = ship.Status == "shipped" ? "Ya estaba avisado a MeLi" : "Este envio no se puede avisar como despachado" });

        var (avisados, _, errores) = await avisos.ElegirDiaSalidaAsync(new[] { ship.MeliShipmentId }, Me1AvisosService.HoyAr());
        if (avisados == 0) return BadRequest(new { error = errores.FirstOrDefault() ?? "MeLi no lo acepto" });
        return Ok(new { ok = true });
    }

    public record NoEntregadoMe1Request(string? Motivo);

    /// <summary>2026-11-18: "No pude entregar" desde el celu del repartidor → visita fallida en MeLi
    /// (no estaba / dirección mal / no había quien reciba / zona peligrosa). NO es final: el envío
    /// le sigue apareciendo para volver a intentar.</summary>
    [HttpPost("mis-pedidos/{tokenRepartidor}/me1/{shipmentId:int}/no-entregado")]
    public async Task<IActionResult> NoEntregadoMe1(string tokenRepartidor, int shipmentId, [FromBody] NoEntregadoMe1Request req)
    {
        var r = await _db.CafeRepartidores.FirstOrDefaultAsync(x => x.PublicToken == tokenRepartidor && x.IsActive);
        if (r is null) return NotFound(new { error = "Enlace invalido o repartidor inactivo" });

        var motivo = (req.Motivo ?? "").Trim().ToLowerInvariant();
        if (!MeliShipmentService.Me1VisitasFallidas.Contains(motivo))
            return BadRequest(new { error = "Elegí por qué no lo pudiste entregar" });

        var ship = await _db.MeliShipments.FirstOrDefaultAsync(s => s.Id == shipmentId);
        if (ship is null) return NotFound(new { error = "Envio no encontrado" });
        if (ship.RepartidorAsignadoId != r.Id) return Forbid();
        if (ship.Status is "delivered" or "not_delivered" or "cancelled")
            return BadRequest(new { error = "Este envio ya esta cerrado en MeLi" });

        var (ok, error) = await _me1Service.SetMe1StatusAsync(shipmentId, "shipped", motivo, null, null,
            $"Visita fallida ({motivo}) - {r.Nombre} via app");
        if (!ok) return BadRequest(new { error = error ?? "No se pudo avisar a MeLi" });
        return Ok(new { ok = true });
    }

    // ─────────────────────────── RECHAZAR ENVÍO (2026-08-12) ───────────────────────────

    /// <summary>Cuerpo del rechazo: qué envío y por qué. El motivo es OBLIGATORIO.</summary>
    public record RechazarRequest(string Origen, int ReferenciaId, string? Motivo);

    /// <summary>2026-08-12: el repartidor RECHAZA un envío que le asignaron, desde el celu.
    /// Sirve para los 3 orígenes que ve en /mis-pedidos:
    ///   - "venta_cafe": venta de café (Cafe_Ventas.Id) — validada por QrEscaneos "cargado".
    ///   - "me1": Flex/ME1 de MercadoLibre (MeliShipments.Id) — validada por RepartidorAsignadoId.
    ///   - "mapeo": parada de la ruta (MapeoStops.Id) — validada por MapeoDrivers.CafeRepartidorId.
    /// Guarda el motivo (obligatorio), saca el envío de su lista (las 3 listas excluyen lo rechazado)
    /// y dispara el aviso "ENVIO_RECHAZADO" al dueño (campanita/Telegram/WhatsApp, según Mis Alertas).
    /// NO se pierde: el admin lo puede reasignar. Auth: PublicToken del repartidor.</summary>
    [HttpPost("mis-pedidos/{tokenRepartidor}/rechazar")]
    public async Task<IActionResult> RechazarEnvio(string tokenRepartidor, [FromBody] RechazarRequest req)
    {
        var r = await _db.CafeRepartidores.FirstOrDefaultAsync(x => x.PublicToken == tokenRepartidor && x.IsActive);
        if (r is null) return NotFound(new { error = "Enlace invalido o repartidor inactivo" });

        var motivo = req?.Motivo?.Trim();
        if (string.IsNullOrWhiteSpace(motivo))
            return BadRequest(new { error = "Escribí el motivo del rechazo" });
        if (motivo.Length > 500) motivo = motivo.Substring(0, 500);

        var origen = (req?.Origen ?? "").Trim().ToLowerInvariant();
        var refId = req?.ReferenciaId ?? 0;
        if (refId <= 0) return BadRequest(new { error = "Envío inválido" });

        string descripcion;

        switch (origen)
        {
            case "venta_cafe":
            {
                var v = await _db.CafeVentas.FirstOrDefaultAsync(x => x.Id == refId);
                if (v is null) return NotFound(new { error = "Venta no encontrada" });
                var enSuLista = await _db.CafeQrEscaneos.AnyAsync(e =>
                    e.VentaId == v.Id && e.RepartidorId == r.Id && e.Accion == "cargado");
                if (!enSuLista) return BadRequest(new { error = "Esta venta no esta en tu lista" });
                descripcion = $"Venta {v.Numero}" +
                    (string.IsNullOrWhiteSpace(v.ClienteNombreSnapshot) ? "" : $" · {v.ClienteNombreSnapshot}") +
                    (string.IsNullOrWhiteSpace(v.ClienteLocalidadSnapshot) ? "" : $" · {v.ClienteLocalidadSnapshot}");
                // Desvincular: borrar los escaneos "cargado" de esta venta, así el listado del admin
                // deja de mostrar "Lo tiene {repartidor}" y pasa a "Asignar" (mismo criterio que
                // reasignar/desvincular a mano). El chip "🚫 Rechazó {repartidor}" lo pone la fila de rechazo.
                var escaneosCargado = await _db.CafeQrEscaneos
                    .Where(e => e.VentaId == v.Id && e.Accion == "cargado").ToListAsync();
                _db.CafeQrEscaneos.RemoveRange(escaneosCargado);
                // 2026-09-02: sacarla TAMBIÉN de su ruta en el mapa. Antes la venta se le iba de la
                // lista pero la parada le quedaba asignada, así que le contaba como pendiente para
                // siempre y su recorrido nunca figuraba terminado. Mismo criterio que rechazar una
                // parada del mapa: vuelve al pool para que la oficina se la dé a otro.
                var refVenta = v.Id.ToString();
                var stopVenta = await _db.MapeoStops
                    .FirstOrDefaultAsync(s => s.Origin == "venta_cafe" && s.OriginRefId == refVenta);
                if (stopVenta is not null && stopVenta.AssignedDriverId.HasValue)
                {
                    stopVenta.AssignedDriverId = null;
                    stopVenta.OrderInRoute = null;
                    stopVenta.UpdatedAt = DateTime.UtcNow;
                }
                break;
            }
            case "me1":
            {
                var ship = await _db.MeliShipments.FirstOrDefaultAsync(s => s.Id == refId);
                if (ship is null) return NotFound(new { error = "Envío no encontrado" });
                if (ship.RepartidorAsignadoId != r.Id) return BadRequest(new { error = "Este envío no está asignado a vos" });
                descripcion = $"MeLi {(ship.MeliOrderId?.ToString() ?? "")}".Trim() +
                    (string.IsNullOrWhiteSpace(ship.ReceiverName) ? "" : $" · {ship.ReceiverName}") +
                    (string.IsNullOrWhiteSpace(ship.AddressLine) ? "" : $" · {ship.AddressLine}");
                // Sacarlo de la lista del repartidor: vuelve al pool para reasignar.
                ship.RepartidorAsignadoId = null;
                break;
            }
            case "mapeo":
            {
                var stop = await _db.MapeoStops.FirstOrDefaultAsync(s => s.Id == refId);
                if (stop is null) return NotFound(new { error = "Parada no encontrada" });
                var driverIds = await _db.MapeoDrivers.Where(d => d.CafeRepartidorId == r.Id).Select(d => d.Id).ToListAsync();
                if (stop.AssignedDriverId == null || !driverIds.Contains(stop.AssignedDriverId.Value))
                    return BadRequest(new { error = "Esta parada no está asignada a vos" });
                descripcion = (stop.Alias ?? stop.ContactName ?? "Parada") +
                    (string.IsNullOrWhiteSpace(stop.Direccion) ? "" : $" · {stop.Direccion}") +
                    (string.IsNullOrWhiteSpace(stop.Localidad) ? "" : $" · {stop.Localidad}");
                // Sacarla de la ruta del repartidor: vuelve al pool para reasignar.
                stop.AssignedDriverId = null;
                break;
            }
            default:
                return BadRequest(new { error = "Origen de envío desconocido" });
        }

        if (descripcion.Length > 300) descripcion = descripcion.Substring(0, 300);

        _db.CafeRepartidorRechazos.Add(new CafeRepartidorRechazo
        {
            RepartidorId = r.Id,
            Origen = origen,
            ReferenciaId = refId,
            Motivo = motivo,
            Descripcion = descripcion,
            CreatedAt = DateTime.UtcNow
        });
        await _db.SaveChangesAsync();

        await NotificarEnvioRechazadoAsync(r.Nombre, descripcion, motivo);

        return Ok(new { ok = true, mensaje = "Envío rechazado. Ya avisamos." });
    }

    /// <summary>2026-08-12: dispara el aviso "ENVIO_RECHAZADO" de Mis Alertas cuando un repartidor
    /// rechaza un envío. Respeta los canales/destinatarios configurados en Automatizaciones y Alertas
    /// (campanita 🔔 / Telegram 📲 / WhatsApp 📱). Mismo mecanismo que FICHADA / ALTA_CLIENTE.
    /// Nunca rompe el rechazo si un canal falla.</summary>
    private async Task NotificarEnvioRechazadoAsync(string repartidorNombre, string descripcion, string motivo,
        bool noPudoEntregar = false)
    {
        // 2026-09-02: el mismo aviso sirve para los dos casos, con distinto texto — así el usuario
        // no tiene que configurar una alerta nueva (y no hay que sembrar una fila a mano en prod).
        var titulo = noPudoEntregar ? "Un repartidor no pudo entregar" : "Un repartidor rechazó un envío";
        var icono = noPudoEntregar ? "⚠" : "🚫";
        var verbo = noPudoEntregar ? "no pudo entregar" : "rechazó";
        try
        {
            var alerta = await _db.MisAlertas.FirstOrDefaultAsync(x => x.Tipo == "ENVIO_RECHAZADO");
            if (alerta is null || !alerta.Activa) return;
            if (!alerta.CanalCampanita && !alerta.CanalTelegram && !alerta.CanalWhatsApp) return;

            var detalleCorto = $"{repartidorNombre} {verbo}: {descripcion} — motivo: {motivo}";
            var texto = $"{icono} <b>{titulo}</b>\n" +
                        $"🧑 {repartidorNombre}\n" +
                        $"📦 {descripcion}\n" +
                        $"📝 Motivo: {motivo}";

            // Telegram (si está tildado).
            bool enviadoTg = false;
            if (alerta.CanalTelegram)
            {
                var (ok, _) = await _telegram.SendMessageAsync(texto, categoria: "ALERTAS");
                enviadoTg = ok;
            }

            // WhatsApp (si está tildado): a las personas tildadas para esta alerta, por la línea elegida.
            // 2026-11-18: salvo que los avisos automáticos por WhatsApp estén apagados (Mis alertas).
            var waGeneral = alerta.CanalWhatsApp && await WaAvisosAutomaticos.EstanPrendidosAsync(_db);
            if (alerta.CanalWhatsApp && !waGeneral)
                HttpContext?.RequestServices.GetService<ILogger<CafeRepartidorPublicController>>()?.LogInformation("[Repartidor] aviso {Tipo} no sale por WhatsApp: avisos automáticos por WhatsApp apagados", alerta.Tipo);
            if (waGeneral)
            {
                var idsDest = await _db.AutoDestinatarios.Where(d => d.AutoKey == $"alerta:{alerta.Id}")
                    .Select(d => d.PersonaId).ToListAsync();
                var personas = await _db.AutoPersonas
                    .Where(p => p.Activo && idsDest.Contains(p.Id) && p.WhatsAppNumero != null).ToListAsync();
                var textoWa = $"{icono} {titulo}\n🧑 {repartidorNombre}\n📦 {descripcion}\n📝 Motivo: {motivo}";
                foreach (var per in personas)
                {
                    try
                    {
                        var num = per.WhatsAppNumero!.StartsWith("whatsapp:") ? per.WhatsAppNumero : "whatsapp:" + per.WhatsAppNumero;
                        var (sid, canal, lin) = await _wa.SendTextAsync(num, textoWa, lineaOverride: alerta.LineaPhoneId);
                        if (sid != null)
                            _db.WhatsAppTwilioMensajes.Add(new WhatsAppTwilioMensaje
                            {
                                Direccion = "OUTGOING", Numero = num, Cuerpo = textoWa,
                                TwilioMessageSid = sid, Canal = canal, LineaPhoneId = lin, Procesado = true, CreatedAt = DateTime.UtcNow
                            });
                    }
                    catch { /* seguir con el resto */ }
                }
            }

            // Campanita (si está tildada): queda encendida hasta que la mirás.
            if (alerta.CanalCampanita)
            {
                alerta.EstaDisparada = true;
                alerta.Vista = false;
                alerta.DisparadaAt = DateTime.UtcNow;
                alerta.UltimoDetalle = detalleCorto;
                alerta.UpdatedAt = DateTime.UtcNow;
            }

            // Historial: una fila por rechazo.
            _db.MisAlertasHistorial.Add(new MisAlertaHistorial
            {
                AlertaId = alerta.Id,
                Tipo = "ENVIO_RECHAZADO",
                Mensaje = string.IsNullOrWhiteSpace(alerta.Mensaje) ? titulo : alerta.Mensaje,
                Detalle = detalleCorto,
                Alcance = string.IsNullOrWhiteSpace(alerta.Alcance) ? "admin,oficina" : alerta.Alcance,
                PorTelegram = alerta.CanalTelegram,
                EnviadoTelegram = enviadoTg
            });
            await _db.SaveChangesAsync();
        }
        catch { /* nunca romper el rechazo por un aviso */ }
    }

    /// <summary>2026-08-13: dispara el aviso "UBICACION_ERRONEA" de Mis Alertas cuando un repartidor
    /// reporta que la ubicación de un cliente está mal. NO modifica la ubicación: solo avisa para que
    /// la corrijan desde el sistema (armado de ruta). Mismos canales que ENVIO_RECHAZADO. Nunca rompe.</summary>
    private async Task NotificarUbicacionErroneaAsync(string repartidorNombre, string clienteNombre, string direccion, string? hintLink)
    {
        try
        {
            var alerta = await _db.MisAlertas.FirstOrDefaultAsync(x => x.Tipo == "UBICACION_ERRONEA");
            if (alerta is null || !alerta.Activa) return;
            if (!alerta.CanalCampanita && !alerta.CanalTelegram && !alerta.CanalWhatsApp) return;

            var detalleCorto = $"{repartidorNombre} reportó mal la ubicación de {clienteNombre} ({direccion})";
            var hintLine = string.IsNullOrWhiteSpace(hintLink) ? "" : $"\n📌 Estaba parado acá: {hintLink}";
            var texto = $"📍 <b>Ubicación mal cargada — corregir desde el sistema</b>\n" +
                        $"🧑 Reportó: {repartidorNombre}\n" +
                        $"👤 Cliente: {clienteNombre}\n" +
                        $"🏠 {direccion}{hintLine}";

            // Telegram (si está tildado).
            bool enviadoTg = false;
            if (alerta.CanalTelegram)
            {
                var (ok, _) = await _telegram.SendMessageAsync(texto, categoria: "ALERTAS");
                enviadoTg = ok;
            }

            // WhatsApp (si está tildado): a las personas tildadas para esta alerta, por la línea elegida.
            // 2026-11-18: salvo que los avisos automáticos por WhatsApp estén apagados (Mis alertas).
            var waGeneral = alerta.CanalWhatsApp && await WaAvisosAutomaticos.EstanPrendidosAsync(_db);
            if (alerta.CanalWhatsApp && !waGeneral)
                HttpContext?.RequestServices.GetService<ILogger<CafeRepartidorPublicController>>()?.LogInformation("[Repartidor] aviso {Tipo} no sale por WhatsApp: avisos automáticos por WhatsApp apagados", alerta.Tipo);
            if (waGeneral)
            {
                var idsDest = await _db.AutoDestinatarios.Where(d => d.AutoKey == $"alerta:{alerta.Id}")
                    .Select(d => d.PersonaId).ToListAsync();
                var personas = await _db.AutoPersonas
                    .Where(p => p.Activo && idsDest.Contains(p.Id) && p.WhatsAppNumero != null).ToListAsync();
                var textoWa = $"📍 Ubicación mal cargada — corregir desde el sistema\n👤 Cliente: {clienteNombre}\n🏠 {direccion}\n🧑 Reportó: {repartidorNombre}"
                            + (string.IsNullOrWhiteSpace(hintLink) ? "" : $"\n📌 {hintLink}");
                foreach (var per in personas)
                {
                    try
                    {
                        var num = per.WhatsAppNumero!.StartsWith("whatsapp:") ? per.WhatsAppNumero : "whatsapp:" + per.WhatsAppNumero;
                        var (sid, canal, lin) = await _wa.SendTextAsync(num, textoWa, lineaOverride: alerta.LineaPhoneId);
                        if (sid != null)
                            _db.WhatsAppTwilioMensajes.Add(new WhatsAppTwilioMensaje
                            {
                                Direccion = "OUTGOING", Numero = num, Cuerpo = textoWa,
                                TwilioMessageSid = sid, Canal = canal, LineaPhoneId = lin, Procesado = true, CreatedAt = DateTime.UtcNow
                            });
                    }
                    catch { /* seguir con el resto */ }
                }
            }

            // Campanita (si está tildada): queda encendida hasta que la mirás.
            if (alerta.CanalCampanita)
            {
                alerta.EstaDisparada = true;
                alerta.Vista = false;
                alerta.DisparadaAt = DateTime.UtcNow;
                alerta.UltimoDetalle = detalleCorto;
                alerta.UpdatedAt = DateTime.UtcNow;
            }

            // Historial: una fila por reporte.
            _db.MisAlertasHistorial.Add(new MisAlertaHistorial
            {
                AlertaId = alerta.Id,
                Tipo = "UBICACION_ERRONEA",
                Mensaje = string.IsNullOrWhiteSpace(alerta.Mensaje) ? "Repartidor reportó una ubicación mal cargada" : alerta.Mensaje,
                Detalle = detalleCorto,
                Alcance = string.IsNullOrWhiteSpace(alerta.Alcance) ? "admin,oficina" : alerta.Alcance,
                PorTelegram = alerta.CanalTelegram,
                EnviadoTelegram = enviadoTg
            });
            await _db.SaveChangesAsync();
        }
        catch { /* nunca romper el reporte por un aviso */ }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // 2026-09-17: "POR DONDE VAN" — el celu del repartidor manda su ubicacion.
    // Lo pidio Gabriel. Solo manda el repartidor que tiene SeguirUbicacion=1 (lo prende
    // la oficina en Administracion -> Repartidores); en el celu no aparece nada.
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>El celu pregunta al abrir si tiene que mandar la ubicacion y cada cuanto.
    /// Devolvemos siempre 200 (aunque el token sea invalido) para no darle informacion
    /// de mas a nadie que adivine un enlace.</summary>
    [HttpGet("mis-pedidos/{tokenRepartidor}/seguimiento")]
    public async Task<IActionResult> SeguimientoConfig(string tokenRepartidor)
    {
        var r = await _db.CafeRepartidores
            .FirstOrDefaultAsync(x => x.PublicToken == tokenRepartidor && x.IsActive);
        return Ok(new { seguir = r?.SeguirUbicacion == true, cadaSegundos = 900 });
    }

    public record UbicacionPingRequest(decimal? Lat, decimal? Lng, int? Accuracy, string? Fuente);

    /// <summary>Guarda un punto del recorrido. Lo llama el celu cada 15 minutos y cada vez que el
    /// repartidor toca la pantalla (abre la lista, marca una entrega, escanea). Nunca devuelve error
    /// "duro": si algo no cuadra contesta ok=false y el celu sigue como si nada.</summary>
    [HttpPost("mis-pedidos/{tokenRepartidor}/ubicacion")]
    public async Task<IActionResult> GuardarUbicacion(string tokenRepartidor, [FromBody] UbicacionPingRequest req)
    {
        var r = await _db.CafeRepartidores
            .FirstOrDefaultAsync(x => x.PublicToken == tokenRepartidor && x.IsActive);
        if (r is null || !r.SeguirUbicacion) return Ok(new { ok = false, seguir = false });

        var lat = req.Lat ?? 0m;
        var lng = req.Lng ?? 0m;
        if (lat == 0m && lng == 0m) return Ok(new { ok = false, motivo = "sin coordenadas" });
        if (lat < -90 || lat > 90 || lng < -180 || lng > 180)
            return Ok(new { ok = false, motivo = "fuera de rango" });

        // Un punto por minuto como mucho: si el repartidor marca tres entregas seguidas
        // no llenamos la tabla con el mismo lugar.
        var hace1min = DateTime.UtcNow.AddMinutes(-1);
        var reciente = await _db.CafeRepartidorUbicaciones
            .AnyAsync(u => u.RepartidorId == r.Id && u.CreatedAt >= hace1min);
        if (reciente) return Ok(new { ok = true, guardado = false });

        _db.CafeRepartidorUbicaciones.Add(new CafeRepartidorUbicacion
        {
            RepartidorId = r.Id,
            Lat = lat,
            Lng = lng,
            Accuracy = req.Accuracy,
            Fuente = string.IsNullOrWhiteSpace(req.Fuente) ? "auto" : req.Fuente!.Trim(),
            CreatedAt = DateTime.UtcNow
        });
        await _db.SaveChangesAsync();

        // Limpieza de los de mas de 30 dias. De a ratos, no en cada ping.
        try
        {
            if (Random.Shared.Next(20) == 0)
            {
                var limite = DateTime.UtcNow.AddDays(-30);
                var viejos = await _db.CafeRepartidorUbicaciones
                    .Where(u => u.CreatedAt < limite).Take(500).ToListAsync();
                if (viejos.Count > 0)
                {
                    _db.CafeRepartidorUbicaciones.RemoveRange(viejos);
                    await _db.SaveChangesAsync();
                }
            }
        }
        catch { /* la limpieza nunca puede romper el ping */ }

        return Ok(new { ok = true, guardado = true });
    }
}
