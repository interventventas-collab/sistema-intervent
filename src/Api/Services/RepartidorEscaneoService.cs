using Api.Data;
using Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Api.Services;

/// <summary>
/// 15/12/2026: el repartidor escanea el QR de un comprobante (venta o alquiler) desde su celu y, además de
/// quedarle en su lista, entra en SU ruta y en el Mapeo de la oficina a su nombre. Antes quedaba solo en
/// "Otros (no están en la ruta)" y la oficina no se enteraba.
///
/// Reglas (acordadas con el dueño):
///  - El último que escanea se lo queda, también en el mapa; se avisa quién lo tenía.
///  - Entra en el mapa de HOY, al final de su ruta. Si la oficina ya lo tenía puesto en un día que viene
///    (o el alquiler es para más adelante) se respeta ese día y solo cambia el repartidor.
///  - Sin ubicación no se pone en el mapa: queda en "Otros" y se le avisa.
///  - Si algo falla con el mapa, el escaneo igual queda hecho.
/// </summary>
public class RepartidorEscaneoService
{
    private readonly AppDbContext _db;
    private readonly VentaMapeoService _ventaMapeo;
    private readonly AlqMapeoService _alqMapeo;
    private readonly ILogger<RepartidorEscaneoService> _logger;

    public RepartidorEscaneoService(AppDbContext db, VentaMapeoService ventaMapeo, AlqMapeoService alqMapeo,
        ILogger<RepartidorEscaneoService> logger)
    { _db = db; _ventaMapeo = ventaMapeo; _alqMapeo = alqMapeo; _logger = logger; }

    // La cámara sigue leyendo el mismo QR mientras se busca la dirección (puede tardar unos segundos):
    // sin esto, dos lecturas juntas crearían la parada dos veces.
    private static readonly SemaphoreSlim[] Turnos = Enumerable.Range(0, 32).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    private static DateTime HoyAr => DateTime.UtcNow.AddHours(-3).Date;

    /// <summary>La venta tiene que venir con ClienteNav.</summary>
    public async Task<string> EscanearVentaAsync(CafeRepartidor rep, CafeVenta v, string? ip)
    {
        v = await VentaMapeoService.FacturaOVentaAsync(_db, v);
        var turno = Turnos[v.Id % Turnos.Length];
        await turno.WaitAsync();
        try
        {
            var ultimo = await _db.CafeQrEscaneos.Where(e => e.VentaId == v.Id && e.Accion == "cargado")
                .OrderByDescending(e => e.CreatedAt).ThenByDescending(e => e.Id).FirstOrDefaultAsync();
            var yaEsMia = ultimo?.RepartidorId == rep.Id;
            var entregada = v.EntregadoAt.HasValue || v.EntregadoPorRepartidorId.HasValue;
            string? loTenia = !yaEsMia && ultimo is not null && !entregada ? await NombreRepAsync(ultimo.RepartidorId) : null;
            if (!yaEsMia)
            {
                _db.CafeQrEscaneos.Add(new CafeQrEscaneo
                { VentaId = v.Id, RepartidorId = rep.Id, Accion = "cargado", CreatedAt = DateTime.UtcNow, Ip = ip });
                await _db.SaveChangesAsync();
            }
            if (entregada) return $"⚠ {v.Numero} ya figura entregada";
            if (v.Estado == "anulado") return $"⚠ {v.Numero} está anulada";

            return await PonerEnRutaAsync(rep, "venta_cafe", v.Id, v.Numero, loTenia, HoyAr, null, async () =>
            {
                var r = await _ventaMapeo.SumarVentaAsync(v, fecha: HoyAr);
                if (!r.SinUbicacion || r.YaEstaba) return r.StopId;
                // Las ventas sin dirección entran al mapa en 0,0: acá no, queda en "Otros".
                var vacia = await _db.MapeoStops.FirstAsync(s => s.Id == r.StopId);
                _db.MapeoStops.Remove(vacia);
                await _db.SaveChangesAsync();
                return null;
            });
        }
        finally { turno.Release(); }
    }

    /// <summary>La reserva tiene que venir con ClienteNav. Si ya se entregó, lo que se carga es el RETIRO.</summary>
    public async Task<string> EscanearAlquilerAsync(CafeRepartidor rep, AlqReserva r, string? ip)
    {
        var turno = Turnos[r.Id % Turnos.Length];
        await turno.WaitAsync();
        try
        {
            if (r.RetiradoPorRepartidorId.HasValue) return $"⚠ {r.Numero} ya figura entregado y retirado";
            var esRetiro = r.EntregadoPorRepartidorId.HasValue;
            var accion = esRetiro ? "cargado_retiro" : "cargado";
            var ultimo = await _db.AlqQrEscaneos.Where(e => e.ReservaId == r.Id && e.Accion == accion)
                .OrderByDescending(e => e.CreatedAt).ThenByDescending(e => e.Id).FirstOrDefaultAsync();
            var yaEsMia = ultimo?.RepartidorId == rep.Id;
            string? loTenia = !yaEsMia && ultimo is not null ? await NombreRepAsync(ultimo.RepartidorId) : null;
            if (!yaEsMia)
            {
                _db.AlqQrEscaneos.Add(new AlqQrEscaneo
                { ReservaId = r.Id, RepartidorId = rep.Id, Accion = accion, CreatedAt = DateTime.UtcNow, Ip = ip });
                await _db.SaveChangesAsync();
            }
            if (r.Estado == "cancelado") return $"⚠ {r.Numero} está cancelado";

            var hoy = HoyAr;
            var fecha = (esRetiro ? r.FechaRetiro : r.FechaEntrega).Date;
            var sinFecha = esRetiro ? r.RetiroSinFecha : r.EntregaSinFecha;
            var dia = !sinFecha && fecha > hoy ? fecha : hoy;
            var desde = hoy;
            if (esRetiro && r.EntregadoAt?.AddHours(-3).Date == hoy)
            {
                // Se entregó hoy: la parada de hoy puede ser la de esa entrega, ya hecha. No es la del retiro.
                if (dia > hoy) desde = hoy.AddDays(1);
                else
                {
                    var refTxt = r.Id.ToString();
                    var deHoy = await _db.MapeoStops.FirstOrDefaultAsync(s => s.Origin == "alquiler" && s.OriginRefId == refTxt && s.FechaReparto == hoy);
                    if (deHoy is not null && !MapeoEntregasService.EsParadaDeRetiro(deHoy, r.EntregadoAt, r.FechaRetiro))
                        return (loTenia is null ? "✅ " : $"⚠ Lo tenía {loTenia}, ahora es tuyo. ") + $"Retiro cargado: {r.Numero}, lo tenés abajo en Otros";
                }
            }
            // Mientras no se entregó, la parada que haya para el día del retiro no es la de la entrega: no tocarla.
            DateTime? hasta = esRetiro ? null : (fecha > hoy ? fecha : hoy);
            return await PonerEnRutaAsync(rep, "alquiler", r.Id, r.Numero, loTenia, desde, hasta,
                async () => (await _alqMapeo.SumarReservaAsync(r, fecha: dia)).StopId);
        }
        finally { turno.Release(); }
    }

    private async Task<string> PonerEnRutaAsync(CafeRepartidor rep, string origin, int refId, string numero,
        string? loTenia, DateTime desde, DateTime? hasta, Func<Task<int?>> crear)
    {
        var aviso = loTenia is null ? "" : $"⚠ Lo tenía {loTenia}, ahora es tuyo. ";
        try
        {
            var hoy = HoyAr;
            var refTxt = refId.ToString();
            // ¿Ya está en el mapa, hoy o un día que viene? Se usa esa parada: no se duplica.
            var stop = await _db.MapeoStops
                .Where(s => s.Origin == origin && s.OriginRefId == refTxt && s.FechaReparto >= desde
                         && (hasta == null || s.FechaReparto <= hasta)
                         && (s.FechaReparto == hoy || s.InternalStatus == "pending"))
                .OrderBy(s => s.FechaReparto).FirstOrDefaultAsync();
            if (stop is null)
            {
                var id = await crear();
                if (id is null)
                    return $"{aviso}{numero} cargado, pero le falta la dirección: no entró en la ruta, lo tenés abajo en Otros";
                stop = await _db.MapeoStops.FirstAsync(s => s.Id == id);
            }

            var suyos = await _db.MapeoDrivers.Where(d => d.CafeRepartidorId == rep.Id)
                .OrderByDescending(d => d.IsActive).ThenBy(d => d.Id).ToListAsync();
            var yaEnSuRuta = stop.AssignedDriverId.HasValue && suyos.Any(d => d.Id == stop.AssignedDriverId);
            var cuando = stop.FechaReparto.Date == hoy ? "en tu ruta" : $"en tu ruta del {stop.FechaReparto:dd/MM}";
            if (yaEnSuRuta) return $"{aviso}Ya estaba {cuando}: {numero}";

            // En el mapa podía figurar otro aunque nadie lo hubiera escaneado.
            if (loTenia is null && stop.AssignedDriverId.HasValue)
            {
                loTenia = await _db.MapeoDrivers.Where(d => d.Id == stop.AssignedDriverId).Select(d => d.Nombre).FirstOrDefaultAsync();
                if (loTenia is not null) aviso = $"⚠ Lo tenía {loTenia}, ahora es tuyo. ";
            }

            var driver = suyos.FirstOrDefault();
            if (driver is null)
            {
                // Espejo del repartidor en el mapa (lo mismo que hace la lista de choferes del mapa).
                driver = new MapeoDriver { Nombre = rep.Nombre, CafeRepartidorId = rep.Id, IsActive = true, CreatedAt = DateTime.UtcNow };
                _db.MapeoDrivers.Add(driver);
                await _db.SaveChangesAsync();
                suyos.Add(driver);
            }

            var ids = suyos.Select(d => d.Id).ToList();
            var ordenes = await _db.MapeoStops
                .Where(s => s.FechaReparto == stop.FechaReparto && s.AssignedDriverId != null && ids.Contains(s.AssignedDriverId.Value))
                .Select(s => s.OrderInRoute).ToListAsync();
            stop.AssignedDriverId = driver.Id;
            stop.AssignedVehicleSlot = null;
            // Al final. Si la oficina todavía no ordenó su ruta, queda sin número como las demás.
            stop.OrderInRoute = ordenes.Count == 0 ? 1 : ordenes.Max() + 1;
            if (stop.InternalStatus is "cancelado" or "no_encontrado") stop.InternalStatus = "pending";
            var texto = $"{rep.Nombre.Split(' ')[0]} la escaneó" + (loTenia is null ? "" : $" (la tenía {loTenia})");
            stop.MovidaTexto = texto.Length > 120 ? texto[..120] : texto;
            stop.MovidaAt = DateTime.UtcNow;
            stop.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
            return $"{(aviso.Length > 0 ? aviso : "✅ ")}Quedó {cuando}: {numero}";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Escaneo del repartidor {Rep}: no se pudo poner {Origin} {Ref} en el mapa", rep.Id, origin, refId);
            return $"{aviso}{numero} cargado, pero no se pudo poner en la ruta: lo tenés abajo en Otros";
        }
    }

    private Task<string?> NombreRepAsync(int id) =>
        _db.CafeRepartidores.Where(x => x.Id == id).Select(x => (string?)x.Nombre).FirstOrDefaultAsync();
}
