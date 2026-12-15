using Api.Data;
using Api.DTOs;
using Api.Models;
using Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Api.Controllers;

[ApiController]
[Route("api/alquileres/reservas")]
[Authorize]
public class AlqReservasController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly Api.Services.QrRepartidorService _qr;
    private readonly Api.Services.AlqReservaPdfService _pdf;
    private readonly Api.Services.ArcaInvoiceService _arca;
    private readonly Api.Services.ArcaInvoicePdfService _arcaPdf;
    private readonly Api.Services.ArcaEmisorService _emisor;
    private static readonly string[] EstadosValidos = { "reservado", "confirmado", "entregado", "finalizado", "cancelado" };

    private readonly Api.Services.AlqMapeoService _alqMapeo;

    public AlqReservasController(AppDbContext db, Api.Services.QrRepartidorService qr, Api.Services.AlqReservaPdfService pdf, Api.Services.ArcaInvoiceService arca, Api.Services.ArcaInvoicePdfService arcaPdf, Api.Services.ArcaEmisorService emisor, Api.Services.AlqMapeoService alqMapeo) { _db = db; _qr = qr; _pdf = pdf; _arca = arca; _arcaPdf = arcaPdf; _emisor = emisor; _alqMapeo = alqMapeo; }

    public record SumarAlMapaRequest(string? Direccion, string? Link);

    /// <summary>2026-11-03: una factura o NC de alquiler, venga del historial o de los campos vigentes de la reserva.</summary>
    private sealed record AlqCbteFila(int ReservaId, string Clase, string Tipo, int TipoNum, int PtoVta, int Nro,
        DateTime? Fecha, string? Cae, DateTime? CaeVto, decimal? Neto, decimal? Iva, decimal Total,
        int? CuentaId, string? Motivo)
    {
        public (int, int, int) Clave => (PtoVta, TipoNum, Nro);
    }

    /// <summary>2026-11-03: junta el historial (Alq_ReservaComprobantes) con el comprobante vigente de cada
    /// reserva, igual que el Libro IVA, y empareja cada NC con la factura que anula (misma reserva, emitida
    /// antes: primero la del mismo importe, si no la última que quedó sin anular).</summary>
    private async Task<(List<AlqCbteFila> Filas, Dictionary<(int, int, int), AlqCbteFila> AnulaA,
        Dictionary<(int, int, int), AlqCbteFila> AnuladaPor)> ComprobantesAlquilerAsync(int? reservaId = null)
    {
        var filas = new List<AlqCbteFila>();

        foreach (var h in await _db.AlqReservaComprobantes.AsNoTracking()
            .Where(c => c.Cae != null && c.CbteNro > 0 && (reservaId == null || c.ReservaId == reservaId))
            .OrderBy(c => c.Id)
            .ToListAsync())
            filas.Add(new(h.ReservaId, h.Clase, h.TipoComprobante, h.CbteTipoNum, h.PtoVta, h.CbteNro,
                          h.Fecha ?? h.CreatedAt, h.Cae, h.CaeVto, h.ImpNeto, h.ImpIVA, h.ImpTotal ?? 0,
                          h.ArcaWebserviceAccountId, h.Motivo));

        foreach (var r in await _db.AlqReservas.AsNoTracking()
            .Where(x => ((x.ArcaCae != null && x.ArcaCbteNro != null) || (x.NcCae != null && x.NcCbteNro != null))
                        && (reservaId == null || x.Id == reservaId))
            .ToListAsync())
        {
            if (r.ArcaCae != null && r.ArcaCbteNro is > 0)
                filas.Add(new(r.Id, "factura", r.TipoComprobante, r.ArcaCbteTipoNum ?? 0, r.ArcaPtoVta ?? 0,
                              r.ArcaCbteNro.Value, r.ArcaFecha, r.ArcaCae, r.ArcaCaeVto, r.ArcaImpNeto, r.ArcaImpIVA,
                              r.ArcaImpTotal ?? 0, r.ArcaWebserviceAccountId, null));
            if (r.NcCae != null && r.NcCbteNro is > 0)
            {
                var tipoNc = (r.NcCbteTipoNum ?? 0) switch { 3 => "NCA", 8 => "NCB", 13 => "NCC", _ => "NC" };
                filas.Add(new(r.Id, "nota_credito", tipoNc, r.NcCbteTipoNum ?? 0, r.NcPtoVta ?? 0,
                              r.NcCbteNro.Value, r.NcFecha ?? r.NcEmitidaAt, r.NcCae, r.NcCaeVto, r.NcImpNeto,
                              r.NcImpIVA, r.NcImpTotal ?? 0, r.ArcaWebserviceAccountId, r.NcMotivo));
            }
        }

        // Un comprobante = una fila, aunque venga de las dos fuentes.
        filas = filas.GroupBy(x => x.Clave).Select(g => g.First()).ToList();

        var anulaA = new Dictionary<(int, int, int), AlqCbteFila>();
        var anuladaPor = new Dictionary<(int, int, int), AlqCbteFila>();
        foreach (var g in filas.GroupBy(x => x.ReservaId))
        {
            var libres = g.Where(x => x.Clase == "factura").OrderBy(x => x.Fecha).ThenBy(x => x.Nro).ToList();
            foreach (var nc in g.Where(x => x.Clase == "nota_credito").OrderBy(x => x.Fecha).ThenBy(x => x.Nro))
            {
                var antes = libres.Where(f => f.Fecha == null || nc.Fecha == null || f.Fecha <= nc.Fecha).ToList();
                if (antes.Count == 0) continue;
                var fc = antes.LastOrDefault(f => f.Total == nc.Total) ?? antes.Last();
                libres.Remove(fc);
                anulaA[nc.Clave] = fc;
                anuladaPor[fc.Clave] = nc;
            }
        }
        return (filas, anulaA, anuladaPor);
    }

    /// <summary>2026-11-03: todas las facturas y notas de credito de alquileres (para el tilde "Ver
    /// alquileres" del listado de Ventas). EsVigente = es la factura que hoy vale para esa reserva
    /// (se puede cobrar o anular).</summary>
    [HttpGet("comprobantes-listado")]
    public async Task<IActionResult> ComprobantesListado([FromQuery] DateTime? desde)
    {
        var (filas, anulaA, anuladaPor) = await ComprobantesAlquilerAsync();
        static string Num(AlqCbteFila f) => $"{f.PtoVta:D4}-{f.Nro:D8}";

        var ids = filas.Select(x => x.ReservaId).Distinct().ToList();
        var reservas = await _db.AlqReservas.AsNoTracking().Include(x => x.ClienteNav)
            .Include(x => x.Items).ThenInclude(i => i.EquipoNav)
            .Where(x => ids.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id);

        var lista = filas
            .Where(x => x.Fecha != null && (!desde.HasValue || x.Fecha.Value.Date >= desde.Value.Date))
            .Select(x =>
            {
                reservas.TryGetValue(x.ReservaId, out var r);
                var cliente = !string.IsNullOrWhiteSpace(r?.ClienteNav?.Nombre)
                    ? r!.ClienteNav!.Nombre : (r?.ClienteNav?.RazonSocial ?? "");
                var esVigente = x.Clase == "factura" && r is not null && r.ArcaCbteNro == x.Nro
                    && r.ArcaPtoVta == x.PtoVta && r.ArcaCae != null
                    && !(r.NcEstado == "autorizado" && r.NcCae != null);
                return new AlqComprobanteListadoDto(x.ReservaId, r?.Numero ?? "", cliente, x.Fecha!.Value.Date,
                    x.Clase, x.Tipo, x.PtoVta, x.Nro, x.Total,
                    anulaA.TryGetValue(x.Clave, out var fa) ? Num(fa) : null,
                    anuladaPor.TryGetValue(x.Clave, out var nc) ? Num(nc) : null,
                    x.Motivo, r?.ClienteId, x.TipoNum, esVigente,
                    r is { EntregaSinFecha: true } ? null : r?.FechaEntrega, r is { RetiroSinFecha: true } ? null : r?.FechaRetiro, r?.MontoTotal ?? 0, r?.Notas,
                    r?.Items.Select(i => new AlqComprobanteListadoItemDto(
                        i.EquipoId.HasValue ? (i.EquipoNav?.Nombre ?? "—") : (i.Descripcion ?? "—"),
                        i.Cantidad, i.PrecioUnitario)).ToList());
            })
            .OrderByDescending(x => x.Fecha).ThenByDescending(x => x.CbteNro)
            .ToList();
        return Ok(lista);
    }

    /// <summary>2026-11-03: PDF de CUALQUIER factura o NC de una reserva, también las viejas que quedaron
    /// solo en el historial (la anulada, la NC de antes de re-facturar). Arma una copia de la reserva en
    /// memoria con los datos de ese comprobante y usa el mismo PDF de siempre. No guarda nada.</summary>
    [HttpGet("{id:int}/comprobante-pdf")]
    public async Task<IActionResult> ComprobantePdf(int id, [FromQuery] int ptoVta, [FromQuery] int tipo, [FromQuery] int nro)
    {
        var r = await _db.AlqReservas.AsNoTracking()
            .Include(x => x.ClienteNav)
            .Include(x => x.Items).ThenInclude(i => i.EquipoNav)
            .FirstOrDefaultAsync(x => x.Id == id);
        if (r is null) return NotFound(new { error = "Reserva no encontrada" });
        var (filas, anulaA, _) = await ComprobantesAlquilerAsync(id);
        var c = filas.FirstOrDefault(f => f.PtoVta == ptoVta && f.TipoNum == tipo && f.Nro == nro);
        if (c is null) return NotFound(new { error = "No encontré ese comprobante en el alquiler" });

        void PonerFactura(AlqCbteFila f)
        {
            r.ArcaCae = f.Cae; r.ArcaCaeVto = f.CaeVto; r.ArcaFecha = f.Fecha;
            r.ArcaPtoVta = f.PtoVta; r.ArcaCbteNro = f.Nro; r.ArcaCbteTipoNum = f.TipoNum;
            r.ArcaImpNeto = f.Neto; r.ArcaImpIVA = f.Iva; r.ArcaImpTotal = f.Total;
            r.ArcaWebserviceAccountId = f.CuentaId ?? r.ArcaWebserviceAccountId;
        }
        var esNc = c.Clase == "nota_credito";
        if (esNc)
        {
            if (anulaA.TryGetValue(c.Clave, out var fa)) PonerFactura(fa);
            r.NcCae = c.Cae; r.NcCaeVto = c.CaeVto; r.NcFecha = c.Fecha;
            r.NcPtoVta = c.PtoVta; r.NcCbteNro = c.Nro; r.NcCbteTipoNum = c.TipoNum;
            r.NcImpNeto = c.Neto; r.NcImpIVA = c.Iva; r.NcImpTotal = c.Total; r.NcMotivo = c.Motivo;
            r.ArcaWebserviceAccountId = c.CuentaId ?? r.ArcaWebserviceAccountId;
        }
        else PonerFactura(c);

        var bytes = BuildFacturaPdf(r, notaCredito: esNc);
        var letra = ArcaInvoicePdfService.LetraDelTipo(c.TipoNum);
        var nombre = $"{(esNc ? "NotaCredito" : "Factura")}-{letra}-{c.PtoVta:D5}-{c.Nro:D8}.pdf";
        return File(bytes, "application/pdf", nombre);
    }


    /// <summary>Suma una reserva de alquiler al mapa de reparto (mismo patrón que ventas).</summary>
    [HttpPost("{id:int}/sumar-al-mapa")]
    public async Task<IActionResult> SumarAlMapa(int id, [FromBody] SumarAlMapaRequest? req)
    {
        var r = await _db.AlqReservas.Include(x => x.ClienteNav).FirstOrDefaultAsync(x => x.Id == id);
        if (r is null) return NotFound(new { ok = false, mensaje = "Reserva no encontrada." });
        var res = await _alqMapeo.SumarReservaAsync(r, req?.Direccion, req?.Link);
        return Ok(new
        {
            ok = res.Ok,
            yaEstaba = res.YaEstaba,
            motivo = res.Motivo,
            mensaje = res.Mensaje,
            clienteId = res.ClienteId,
            clienteNombre = res.Nombre,
            direccionSugerida = res.DireccionSugerida,
            nombre = res.Nombre,
            localidad = res.Localidad,
            stopId = res.StopId
        });
    }

    public record DescargarListaRequest(List<int> Ids, List<string> Columnas, string Formato, bool PorRetiro, string? Titulo);

    /// <summary>2026-12-04: baja en Excel o PDF la lista que se está viendo en Reservas, con las columnas elegidas.</summary>
    [HttpPost("descargar-lista")]
    public async Task<IActionResult> DescargarLista([FromBody] DescargarListaRequest req)
    {
        if (req.Ids is not { Count: > 0 }) return BadRequest(new { error = "No hay alquileres para descargar" });
        if (req.Columnas is not { Count: > 0 }) return BadRequest(new { error = "Elegí al menos una columna" });
        var reservas = await _db.AlqReservas.AsNoTracking().Include(x => x.ClienteNav)
            .Include(x => x.Items).ThenInclude(i => i.EquipoNav)
            .Where(x => req.Ids.Contains(x.Id)).ToListAsync();
        return req.Formato == "pdf"
            ? File(AlqListadoService.Pdf(reservas, req.Columnas, req.PorRetiro, req.Titulo ?? ""), "application/pdf")
            : File(AlqListadoService.Excel(reservas, req.Columnas, req.PorRetiro),
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
    }

    /// <summary>PDF descargable del comprobante de la reserva (como el de ventas). Pedido 2026-06-29.</summary>
    [HttpGet("{id:int}/pdf")]
    public async Task<IActionResult> Pdf(int id, [FromQuery] bool inline = false)
    {
        var (bytes, filename) = await GenerarPdfBytesAsync(id);
        if (bytes is null) return NotFound(new { error = "Reserva no encontrada" });
        // 2026-09-24: inline=true → sin nombre de archivo, para verlo embebido (ojito del mapa).
        return inline ? File(bytes, "application/pdf") : File(bytes, "application/pdf", filename);
    }

    /// <summary>Genera los bytes del PDF del comprobante de la reserva (misma lógica que el botón Descargar).
    /// Reutilizable desde otros controllers — ej. adjuntar la reserva por WhatsApp. Devuelve (null,"") si no existe.</summary>
    [NonAction]
    public async Task<(byte[]? bytes, string filename)> GenerarPdfBytesAsync(int id)
    {
        var r = await _db.AlqReservas
            .Include(x => x.ClienteNav)
            .Include(x => x.Items).ThenInclude(i => i.EquipoNav)
            .FirstOrDefaultAsync(x => x.Id == id);
        if (r is null) return (null, "");
        if (string.IsNullOrEmpty(r.PublicToken))
        {
            r.PublicToken = Guid.NewGuid().ToString("N");
            r.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
        }
        var cfg = await _db.CafeSettings.FindAsync(1);
        var qr = await _qr.GenerarQrAlquilerAsync(r.PublicToken);
        var condiciones = (await _db.AppSettings.FindAsync("alq.condiciones"))?.Value;
        await CompletarDireccionImpresaAsync(r);
        var bytes = _pdf.Generar(r, cfg, qr, condiciones, await AlqDiasPricing.PorcentajeAsync(_db));
        return (bytes, BuildPdfFilename(r));
    }

    /// <summary>2026-09-17: el papel de la reserva salía sin localidad. La dirección del evento se
    /// autocompleta con la calle de la ficha pero sin la localidad. Se completa al IMPRIMIR (no se
    /// guarda) para que salga también en reservas viejas y para no cambiar el texto que usa el mapa.
    /// Si la dirección arranca con un domicilio del cliente se le suma SU localidad, igual que en
    /// ventas: alternativo → su Localidad (o Ciudad); entrega de la ficha → LocalidadEntrega; fiscal →
    /// Localidad (o Ciudad). Si el evento es en otro lado (se escribió a mano) queda como está.
    /// Sin dirección cargada, sale el domicilio de entrega de la ficha.</summary>
    [NonAction]
    public async Task CompletarDireccionImpresaAsync(AlqReserva r)
    {
        try
        {
            static bool Hay(string? x) => !string.IsNullOrWhiteSpace(x);
            var cli = r.ClienteNav;
            var texto = r.DireccionEvento?.Trim();
            string? calle = null;
            string? localidad = null;

            if (!Hay(texto))
            {
                if (cli is not null && Hay(cli.DomicilioEntrega))
                { texto = calle = cli.DomicilioEntrega!.Trim(); localidad = cli.LocalidadEntrega; }
                else if (cli is not null && Hay(cli.Direccion))
                { texto = calle = cli.Direccion!.Trim(); localidad = Hay(cli.Localidad) ? cli.Localidad : cli.Ciudad; }
            }
            else if (cli is not null)
            {
                var alt = (await _db.CafeClienteDirecciones.AsNoTracking()
                        .Where(d => d.ClienteId == cli.Id && d.IsActive)
                        .Select(d => new { d.Direccion, d.Localidad, d.Ciudad })
                        .ToListAsync())
                    .Where(d => Hay(d.Direccion) && texto!.StartsWith(d.Direccion.Trim(), StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(d => d.Direccion.Length)
                    .FirstOrDefault();
                if (alt is not null)
                { calle = alt.Direccion.Trim(); localidad = Hay(alt.Localidad) ? alt.Localidad : alt.Ciudad; }
                else if (Hay(cli.DomicilioEntrega) && texto!.StartsWith(cli.DomicilioEntrega!.Trim(), StringComparison.OrdinalIgnoreCase))
                { calle = cli.DomicilioEntrega!.Trim(); localidad = cli.LocalidadEntrega; }
                else if (Hay(cli.Direccion) && texto!.StartsWith(cli.Direccion!.Trim(), StringComparison.OrdinalIgnoreCase))
                { calle = cli.Direccion!.Trim(); localidad = Hay(cli.Localidad) ? cli.Localidad : cli.Ciudad; }
            }

            if (!Hay(texto)) { r.DireccionImpresa = null; return; }
            localidad = localidad?.Trim();
            // La localidad va pegada a la calle, antes de las entrecalles: "Calle 123, Pilar · e/ A y B".
            if (calle is not null && Hay(localidad) && !texto!.Contains(localidad!, StringComparison.OrdinalIgnoreCase))
                texto = texto.Substring(0, calle.Length) + ", " + localidad + texto.Substring(calle.Length);
            r.DireccionImpresa = texto;
        }
        catch
        {
            // Nunca romper el papel de la reserva por esto: queda la dirección como estaba.
            r.DireccionImpresa = null;
        }
    }

    /// <summary>2026-08-24: el archivo baja con NOMBRE DEL CLIENTE - FECHA DEL EVENTO - DIRECCION,
    /// en vez del numero de reserva (que al cliente no le dice nada). Pedido del usuario.
    /// Si falta la fecha del evento usa la de entrega; si falta la direccion del evento usa la del cliente.</summary>
    [NonAction]
    public static string BuildPdfFilename(AlqReserva r)
    {
        var cliente = !string.IsNullOrWhiteSpace(r.ClienteNav?.Nombre)
            ? r.ClienteNav!.Nombre
            : (r.ClienteNav?.RazonSocial ?? "");
        var fecha = (r.FechaEvento ?? r.FechaEntrega).ToString("yyyy-MM-dd");
        var direccion = !string.IsNullOrWhiteSpace(r.DireccionEvento)
            ? r.DireccionEvento!
            : (r.ClienteNav?.DomicilioEntrega ?? r.ClienteNav?.Direccion ?? "");

        // Sanitizar: chars invalidos en filesystem → espacio, colapsar espacios y truncar.
        static string Sanitize(string s, int maxLen)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            var invalid = new HashSet<char>(System.IO.Path.GetInvalidFileNameChars()) { '/', '\\', ':', '*', '?', '"', '<', '>', '|' };
            var clean = new string(s.Select(c => invalid.Contains(c) ? ' ' : c).ToArray());
            clean = System.Text.RegularExpressions.Regex.Replace(clean, @"\s+", " ").Trim();
            return clean.Length > maxLen ? clean.Substring(0, maxLen).Trim() : clean;
        }

        var parts = new List<string>();
        var clienteSan = Sanitize(cliente, 60);
        if (!string.IsNullOrWhiteSpace(clienteSan)) parts.Add(clienteSan);
        parts.Add(fecha);
        var direccionSan = Sanitize(direccion, 60);
        if (!string.IsNullOrWhiteSpace(direccionSan)) parts.Add(direccionSan);
        // Si no hay ni cliente ni direccion, al menos que se distinga por el numero.
        if (parts.Count == 1) parts.Insert(0, Sanitize(r.Numero, 30));

        return string.Join(" - ", parts) + ".pdf";
    }

    public record AlqProximoDto(int Id, string Numero, string ClienteNombre, DateTime Fecha, string Tipo);
    public record AlqDashboardResumen(
        int EnCalle, decimal MontoEnCalle, decimal SaldoACobrar,
        int ARetirarHoy, int Vencidos, int EntregasHoy, int RetirosHoy,
        List<AlqProximoDto> Proximos);

    /// <summary>Resumen para la card del dashboard: equipos en calle, vencidos, movimientos de hoy
    /// y próximos. Pedido 2026-06-26.</summary>
    [HttpGet("resumen-dashboard")]
    public async Task<IActionResult> ResumenDashboard()
    {
        var hoy = DateTime.Today;
        var activas = await _db.AlqReservas
            .Include(r => r.ClienteNav)
            .Where(r => r.Estado != "cancelado")
            .ToListAsync();

        var enCalleList = activas.Where(r => r.EntregadoPorRepartidorId.HasValue && !r.RetiradoPorRepartidorId.HasValue).ToList();
        var saldoACobrar = activas.Where(r => r.Estado != "finalizado")
            .Sum(r => Math.Max(0m, r.MontoTotal - r.Sena - r.MontoCobrado));

        // Movimientos programados de hoy
        var entregasHoy = activas.Count(r => r.FechaEntrega.Date == hoy && !r.EntregadoPorRepartidorId.HasValue);
        var retirosHoy = enCalleList.Count(r => r.FechaRetiro.Date == hoy);
        var aRetirarHoy = enCalleList.Count(r => r.FechaRetiro.Date == hoy);
        var vencidos = enCalleList.Count(r => r.FechaRetiro.Date < hoy);

        // Próximos: entregas pendientes y retiros en calle, ordenados por fecha
        var proximos = new List<AlqProximoDto>();
        proximos.AddRange(activas.Where(r => !r.EntregadoPorRepartidorId.HasValue && r.FechaEntrega.Date >= hoy)
            .Select(r => new AlqProximoDto(r.Id, r.Numero, r.ClienteNav?.Nombre ?? "—", r.FechaEntrega, "entrega")));
        proximos.AddRange(enCalleList.Where(r => r.FechaRetiro.Date >= hoy)
            .Select(r => new AlqProximoDto(r.Id, r.Numero, r.ClienteNav?.Nombre ?? "—", r.FechaRetiro, "retiro")));
        proximos = proximos.OrderBy(p => p.Fecha).Take(5).ToList();

        return Ok(new AlqDashboardResumen(
            enCalleList.Count, enCalleList.Sum(r => r.MontoTotal), saldoACobrar,
            aRetirarHoy, vencidos, entregasHoy, retirosHoy, proximos));
    }

    /// <summary>PNG del QR que va en el comprobante. Lleva a /alquiler/{token}. Si la reserva
    /// es vieja y no tiene token, se lo genera al vuelo.</summary>
    [HttpGet("{id:int}/qr")]
    public async Task<IActionResult> Qr(int id)
    {
        var r = await _db.AlqReservas.FirstOrDefaultAsync(x => x.Id == id);
        if (r is null) return NotFound();
        if (string.IsNullOrEmpty(r.PublicToken))
        {
            r.PublicToken = Guid.NewGuid().ToString("N");
            r.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
        }
        var png = await _qr.GenerarQrAlquilerAsync(r.PublicToken);
        if (png is null) return NotFound(new { error = "No hay URL publica configurada (mapeo.public_base_url)" });
        return File(png, "image/png");
    }

    // 20/10/2026: link del repartidor → Oficina → 🪑 Alquileres (el mismo listado de Reservas de la compu).
    [AllowAnonymous]
    [HttpGet("repartidor/{token}")]
    public async Task<IActionResult> ListParaRepartidor(string token, [FromQuery] string? estado = null,
        [FromQuery] DateTime? from = null, [FromQuery] DateTime? to = null)
    {
        if (await RepartidorOficina.ConPermisoAsync(_db, token, RepartidorOficina.Alquileres) is null) return NotFound(new { error = "No tenés habilitado ver esto" });
        return await GetAll(estado, from, to);
    }

    [HttpGet]
    public async Task<IActionResult> GetAll(
        [FromQuery] string? estado = null,
        [FromQuery] DateTime? from = null,
        [FromQuery] DateTime? to = null)
    {
        var q = _db.AlqReservas
            .Include(r => r.ClienteNav)
            .Include(r => r.EntregadoPorRepartidor)
            .Include(r => r.RetiradoPorRepartidor)
            .Include(r => r.Items).ThenInclude(i => i.EquipoNav)
            .AsQueryable();
        if (!string.IsNullOrWhiteSpace(estado))
        {
            var e = estado.Trim().ToLowerInvariant();
            q = q.Where(r => r.Estado == e);
        }
        // Filtro de rango: trae las reservas que se solapan con [from, to]
        if (from.HasValue)
        {
            var f = from.Value.Date;
            q = q.Where(r => r.FechaRetiro >= f);
        }
        if (to.HasValue)
        {
            var t = to.Value.Date;
            q = q.Where(r => r.FechaEntrega <= t);
        }
        var list = await q.OrderByDescending(r => r.FechaEntrega).ThenByDescending(r => r.Id).ToListAsync();
        var asignados = await CalcularAsignadosAsync(list.Select(r => r.Id).ToList());
        return Ok(list.Select(r =>
        {
            asignados.TryGetValue(r.Id, out var a);
            return Map(r, a.EId, a.EN, a.RId, a.RN);
        }).ToList());
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> GetById(int id)
    {
        var r = await _db.AlqReservas
            .Include(r => r.ClienteNav)
            .Include(r => r.EntregadoPorRepartidor)
            .Include(r => r.RetiradoPorRepartidor)
            .Include(r => r.Items).ThenInclude(i => i.EquipoNav)
            .FirstOrDefaultAsync(r => r.Id == id);
        if (r is null) return NotFound(new { error = "Reserva no encontrada" });
        var asign = await CalcularAsignadosAsync(new List<int> { r.Id });
        asign.TryGetValue(r.Id, out var aa);
        return Ok(Map(r, aa.EId, aa.EN, aa.RId, aa.RN));
    }

    public record ReservaPagoDto(int CobranzaId, string Numero, DateTime Fecha, decimal Importe, string Medios);
    public record ReservaPagosDto(decimal SenaAnterior, decimal CobradoSinRecibo, List<ReservaPagoDto> Pagos);

    /// <summary>2026-10-05: lo que pagó el cliente por esta reserva, pago por pago (las cobranzas vigentes
    /// imputadas a la reserva). Además la seña escrita a mano de antes (sin recibo) y lo que cobró el
    /// repartidor por QR antes del 14/09 (sumaba a MontoCobrado sin recibo), para que la lista cierre con
    /// lo que se descuenta del saldo: Sena + MontoCobrado.</summary>
    [HttpGet("{id:int}/pagos")]
    public async Task<IActionResult> GetPagos(int id)
    {
        var r = await _db.AlqReservas.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
        if (r is null) return NotFound(new { error = "Reserva no encontrada" });
        var filas = await _db.CafeCobranzasComprobantes.AsNoTracking()
            .Where(c => c.ReservaId == id && c.Cobranza!.Estado == "VIGENTE")
            .Select(c => new
            {
                c.CobranzaId, c.Cobranza!.Numero, c.Cobranza.Fecha, c.Importe,
                Cajas = c.Cobranza.Medios.Select(m => m.Caja != null ? m.Caja.Nombre : "").ToList()
            })
            .ToListAsync();
        var pagos = filas
            .OrderBy(f => f.Fecha)
            .Select(f => new ReservaPagoDto(f.CobranzaId, f.Numero, f.Fecha, f.Importe,
                string.Join(" · ", f.Cajas.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct())))
            .ToList();
        var sinRecibo = Math.Max(0m, r.MontoCobrado - pagos.Sum(p => p.Importe));
        return Ok(new ReservaPagosDto(r.Sena, sinRecibo, pagos));
    }

    public record AsignarRepartoRequest(int? NuevoRepartidorId);

    /// <summary>Asignar la reserva a un repartidor desde el panel admin (sin que escanee el QR).
    /// Reemplaza el escaneo 'cargado' actual. Si NuevoRepartidorId es null, la deja sin asignar.
    /// Hace que la reserva aparezca en el panel "Mis pedidos" de ese repartidor. Pedido 2026-06-26.</summary>
    [HttpPost("{id:int}/asignar-reparto")]
    public async Task<IActionResult> AsignarReparto(int id, [FromBody] AsignarRepartoRequest req)
    {
        var r = await _db.AlqReservas.FirstOrDefaultAsync(x => x.Id == id);
        if (r is null) return NotFound(new { error = "Reserva no encontrada" });

        // Dos etapas independientes: si la reserva TODAVIA no se entregó, lo que se asigna es la ENTREGA
        // (accion 'cargado'); si ya se entregó, lo que se asigna es el RETIRO (accion 'cargado_retiro').
        // Así el repartidor que entregó se desvincula al entregar y el retiro es "otra historia". 2026-07-08
        var esRetiro = r.EntregadoPorRepartidorId.HasValue;
        var accion = esRetiro ? "cargado_retiro" : "cargado";

        var existentes = await _db.AlqQrEscaneos
            .Where(e => e.ReservaId == id && e.Accion == accion).ToListAsync();
        _db.AlqQrEscaneos.RemoveRange(existentes);

        string mensaje;
        if (req.NuevoRepartidorId.HasValue)
        {
            var rep = await _db.CafeRepartidores.FirstOrDefaultAsync(x => x.Id == req.NuevoRepartidorId.Value && x.IsActive);
            if (rep is null) return NotFound(new { error = "Repartidor no encontrado" });
            _db.AlqQrEscaneos.Add(new AlqQrEscaneo
            {
                ReservaId = id,
                RepartidorId = rep.Id,
                Accion = accion,
                CreatedAt = DateTime.UtcNow,
                Ip = "admin-asignar"
            });
            mensaje = esRetiro ? $"Retiro asignado a {rep.Nombre}" : $"Entrega asignada a {rep.Nombre}";
        }
        else
        {
            mensaje = esRetiro ? "Retiro sin asignar (que nadie lo tenga)" : "Entrega sin asignar (que nadie la tenga)";
        }

        await _db.SaveChangesAsync();
        return Ok(new { ok = true, mensaje });
    }

    public record RepartoHistorialDto(DateTime Cuando, string? Quien, string? Desde, string Texto);

    /// <summary>15/12/2026: quién lo tuvo y de quién pasó a quién (entrega y retiro).</summary>
    [HttpGet("{id:int}/reparto-historial")]
    public async Task<IActionResult> RepartoHistorial(int id) =>
        Ok(await _db.AlqRepartoHistorial.AsNoTracking().Where(h => h.ReservaId == id).OrderBy(h => h.Id)
            .Select(h => new RepartoHistorialDto(h.CreatedAt, h.Quien, h.Desde, h.Detalle)).ToListAsync());

    public record LimpiarRepartoRequest(string Tipo);   // "entrega" | "retiro"

    /// <summary>Deshace la entrega o el retiro marcado por un repartidor (saca el "Entregó X" /
    /// "Retiró X") y reacomoda el estado de la reserva. Pedido 2026-06-26.</summary>
    [HttpPost("{id:int}/limpiar-reparto")]
    public async Task<IActionResult> LimpiarReparto(int id, [FromBody] LimpiarRepartoRequest req)
    {
        var r = await _db.AlqReservas.FirstOrDefaultAsync(x => x.Id == id);
        if (r is null) return NotFound(new { error = "Reserva no encontrada" });

        var tipo = (req.Tipo ?? "").Trim().ToLowerInvariant();
        if (tipo == "retiro")
        {
            r.RetiradoPorRepartidorId = null;
            r.RetiradoAt = null;
            r.ComentarioRetiro = null;
            if (r.Estado == "finalizado") r.Estado = "entregado";
        }
        else // "entrega" (deshace entrega; el retiro no puede existir sin entrega, así que también lo limpia)
        {
            r.EntregadoPorRepartidorId = null;
            r.EntregadoAt = null;
            r.ComentarioEntrega = null;
            r.RetiradoPorRepartidorId = null;
            r.RetiradoAt = null;
            r.ComentarioRetiro = null;
            if (r.Estado == "entregado" || r.Estado == "finalizado") r.Estado = "confirmado";
        }
        r.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return Ok(new { ok = true });
    }

    public record DevolucionItem(int ItemId, int Devuelto);
    public record DevolucionRequest(bool Todo, List<DevolucionItem>? Items);

    /// <summary>
    /// 18/11/2026 — "✓ Volvió todo" / "Volvió parte…" desde Pendientes de retiro.
    /// Todo = todas las cosas volvieron → la reserva queda Finalizada.
    /// Parte = se anota cuántas volvieron de cada cosa; lo que falta sigue "en la calle"
    /// (la reserva queda Entregada). Si con lo anotado ya volvió todo, se finaliza igual.
    /// </summary>
    [HttpPost("{id:int}/devolucion")]
    public async Task<IActionResult> Devolucion(int id, [FromBody] DevolucionRequest req)
    {
        var r = await _db.AlqReservas.Include(x => x.Items).FirstOrDefaultAsync(x => x.Id == id);
        if (r is null) return NotFound(new { error = "Reserva no encontrada" });
        if (r.Estado == "cancelado") return BadRequest(new { error = "La reserva está cancelada" });

        if (req.Todo)
        {
            foreach (var it in r.Items) it.CantidadDevuelta = it.Cantidad;
        }
        else
        {
            foreach (var d in req.Items ?? new())
            {
                var it = r.Items.FirstOrDefault(x => x.Id == d.ItemId);
                if (it is null) continue;
                it.CantidadDevuelta = Math.Clamp(d.Devuelto, 0, it.Cantidad);
            }
        }

        var volvioTodo = r.Items.All(x => x.CantidadDevuelta >= x.Cantidad);
        if (volvioTodo) r.Estado = "finalizado";
        else if (r.Estado is "reservado" or "confirmado" or "finalizado") r.Estado = "entregado";
        r.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return Ok(new { ok = true, estado = r.Estado });
    }

    // 2026-08-19 — Candado contra fechas con el año a medio escribir (año 0001, 0002, 0202...).
    // El <input type="date"> del navegador avisa el cambio en cada dígito del año, así que una
    // pantalla puede llegar a mandar una fecha con año basura. Acá no entra.
    private const int AnioMin = 2000;
    private const int AnioMax = 2100;
    private static string? ErrorAnio(DateTime? d, string campo)
    {
        if (!d.HasValue || d.Value == default) return null;
        var a = d.Value.Year;
        return a < AnioMin || a > AnioMax
            ? $"La fecha de {campo} tiene el año {a:0000}, que no es válido. Revisá que el año esté completo (ej: {DateTime.Today.Year})."
            : null;
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateAlqReservaRequest req)
    {
        if (req.ClienteId <= 0) return BadRequest(new { error = "Tenés que elegir un cliente" });
        if (req.FechaEntrega == default || req.FechaRetiro == default)
            return BadRequest(new { error = "Las fechas de entrega y retiro son obligatorias" });
        var errAnio = ErrorAnio(req.FechaEntrega, "entrega") ?? ErrorAnio(req.FechaRetiro, "retiro") ?? ErrorAnio(req.FechaEvento, "evento");
        if (errAnio is not null) return BadRequest(new { error = errAnio });
        if (req.FechaRetiro < req.FechaEntrega)
            return BadRequest(new { error = "La fecha de retiro no puede ser anterior a la de entrega" });
        if (req.Items is null || req.Items.Count == 0)
            return BadRequest(new { error = "Agregá al menos un equipo a la reserva" });

        var cliente = await _db.CafeClientes.FindAsync(req.ClienteId);
        if (cliente is null) return BadRequest(new { error = "Cliente no encontrado" });

        // 2026-09-10: si la reserva nace de un PRESUPUESTO, frenamos acá el doble pasaje.
        // No alcanza con esconder el botón en la pantalla: dos pestañas abiertas, un doble clic o
        // el botón "atrás" del navegador alcanzaban para crear la reserva dos veces, y cada copia
        // se come el stock de los equipos en esas fechas aunque en realidad esté libre.
        AlqCotizacion? cotizacion = null;
        if (req.CotizacionId is int cotId and > 0)
        {
            cotizacion = await _db.AlqCotizaciones.FirstOrDefaultAsync(x => x.Id == cotId);
            if (cotizacion is null) return BadRequest(new { error = "No encontré ese presupuesto" });

            if (cotizacion.ReservaId is int yaId)
            {
                // Si la reserva se borró después, el presupuesto vuelve a quedar libre.
                var ya = await _db.AlqReservas.AsNoTracking()
                    .Where(r => r.Id == yaId)
                    .Select(r => new { r.Id, r.Numero })
                    .FirstOrDefaultAsync();
                if (ya is not null)
                    return BadRequest(new
                    {
                        error = $"Ese presupuesto ya se pasó a la reserva {ya.Numero}. Abrila desde el historial en vez de crear una nueva.",
                        reservaId = ya.Id,
                        reservaNumero = ya.Numero
                    });
                cotizacion.ReservaId = null;
            }
        }

        // Separar items del catálogo (con EquipoId) de los items de "descripción libre" (texto).
        // Consolidar los del catálogo por EquipoId; los libres pasan tal cual (con descripción no vacía).
        var consolidados = req.Items
            .Where(i => i.EquipoId is > 0)
            .GroupBy(i => i.EquipoId!.Value)
            .Select(g => new { EquipoId = g.Key, Cantidad = g.Sum(x => x.Cantidad), PrecioUnitario = g.First().PrecioUnitario,
                               MultiplicaPorDias = g.First().MultiplicaPorDias })
            .ToList();
        var libres = req.Items
            .Where(i => (i.EquipoId is null or <= 0) && !string.IsNullOrWhiteSpace(i.Descripcion))
            .Select(i => new { Descripcion = i.Descripcion!.Trim(), Cantidad = i.Cantidad, PrecioUnitario = i.PrecioUnitario,
                               MultiplicaPorDias = i.MultiplicaPorDias })
            .ToList();
        if (consolidados.Count == 0 && libres.Count == 0)
            return BadRequest(new { error = "Agregá al menos un equipo o una descripción a la reserva" });

        // Validar disponibilidad por equipo en el rango (los items libres no descuentan stock)
        foreach (var it in consolidados)
        {
            if (it.Cantidad <= 0) return BadRequest(new { error = "Las cantidades deben ser mayores a 0" });
            var equipo = await _db.AlqEquipos.FindAsync(it.EquipoId);
            if (equipo is null) return BadRequest(new { error = $"Equipo {it.EquipoId} no encontrado" });

            var comprometido = await CalcularComprometidoAsync(it.EquipoId, req.FechaEntrega, req.FechaRetiro, excluirReservaId: null);
            var disponible = equipo.StockTotal - comprometido;
            if (it.Cantidad > disponible)
            {
                return BadRequest(new
                {
                    error = $"No hay stock suficiente de '{equipo.Nombre}' ({equipo.Sku}) para esas fechas. " +
                            $"Stock total: {equipo.StockTotal}, ya reservado en ese rango: {comprometido}, disponible: {disponible}, pediste: {it.Cantidad}."
                });
            }
        }
        if (libres.Any(l => l.Cantidad <= 0)) return BadRequest(new { error = "Las cantidades deben ser mayores a 0" });

        // Estado y subtotal
        var estado = NormalizarEstado(req.Estado) ?? "reservado";

        // 2026-09-10: alquiler por varios dias. El primer dia entero y cada uno extra a un porcentaje
        // (configurable, 50% por default). Los renglones con MultiplicaPorDias=false — el FLETE — se
        // cobran una sola vez, sean 1 o 5 dias.
        var dias = AlqDiasPricing.Normalizar(req.Dias);
        var factor = AlqDiasPricing.Factor(dias, await AlqDiasPricing.PorcentajeAsync(_db));
        decimal PorDias(decimal monto, bool multiplica) => multiplica ? monto * factor : monto;

        var subtotal = consolidados.Sum(i => PorDias(i.Cantidad * i.PrecioUnitario, i.MultiplicaPorDias))
                     + libres.Sum(i => PorDias(i.Cantidad * i.PrecioUnitario, i.MultiplicaPorDias));
        var total = req.MontoTotalManual.HasValue
            ? Math.Max(0m, req.MontoTotalManual.Value)
            : Math.Max(0m, subtotal - Math.Max(0m, req.Descuento));

        var reserva = new AlqReserva
        {
            Numero = await GenerarNumeroAsync(),
            PublicToken = Guid.NewGuid().ToString("N"),
            ClienteId = req.ClienteId,
            FechaEvento = req.FechaEvento?.Date,
            FechaEntrega = req.FechaEntrega.Date,
            FechaRetiro = req.FechaRetiro.Date,
            HoraInicio = NormHora(req.HoraInicio),
            HoraFin = NormHora(req.HoraFin),
            HoraEntrega = NormHora(req.HoraEntrega),
            HoraRetiro = NormHora(req.HoraRetiro),
            NotaEntrega = NormNota(req.NotaEntrega),
            NotaRetiro = NormNota(req.NotaRetiro),
            NotaEvento = NormNota(req.NotaEvento),
            EntregaSinFecha = req.EntregaSinFecha,
            RetiroSinFecha = req.RetiroSinFecha,
            DireccionEvento = string.IsNullOrWhiteSpace(req.DireccionEvento) ? null : req.DireccionEvento.Trim(),
            MapeoLink = string.IsNullOrWhiteSpace(req.MapeoLink) ? null : req.MapeoLink.Trim(),
            Descuento = Math.Max(0m, req.Descuento),
            // 2026-10-05: la seña ya NO se escribe a mano: se carga como cobranza (recibo + caja) desde
            // "+ Cargar seña o pago". Escribirla acá y además cargar la cobranza contaba la plata dos veces
            // (alquiler de Rubén: seña $200.000 + redirigida $200.000 por la misma plata).
            Sena = 0m,
            MontoTotal = total,
            Estado = estado,
            Notas = string.IsNullOrWhiteSpace(req.Notas) ? null : req.Notas.Trim(),
            NotasInternas = string.IsNullOrWhiteSpace(req.NotasInternas) ? null : req.NotasInternas.Trim(),
            FormaPago = string.IsNullOrWhiteSpace(req.FormaPago) ? null : req.FormaPago.Trim(),
            // ARCA (2026-07-04): configuración de facturación (la emisión es aparte, por botón).
            TipoComprobante = NormTipoComprobante(req.TipoComprobante),
            CondicionIva = NormCondIva(req.CondicionIva),
            Concepto = (req.Concepto is 1 or 2 or 3) ? req.Concepto.Value : 2,
            ArcaWebserviceAccountId = req.ArcaWebserviceAccountId is > 0 ? req.ArcaWebserviceAccountId : null,
            FacturaResumida = req.FacturaResumida,
            ResumenDescripcion = string.IsNullOrWhiteSpace(req.ResumenDescripcion) ? null : req.ResumenDescripcion.Trim(),
            CreatedAt = DateTime.UtcNow,
            Dias = dias,
            Items = consolidados.Select(i => new AlqReservaItem
            {
                EquipoId = i.EquipoId,
                Cantidad = i.Cantidad,
                PrecioUnitario = i.PrecioUnitario,
                MultiplicaPorDias = i.MultiplicaPorDias
            }).Concat(libres.Select(l => new AlqReservaItem
            {
                EquipoId = null,
                Descripcion = l.Descripcion,
                Cantidad = l.Cantidad,
                PrecioUnitario = l.PrecioUnitario,
                MultiplicaPorDias = l.MultiplicaPorDias
            })).ToList()
        };
        _db.AlqReservas.Add(reserva);

        // Si pidió guardar el link tambien en la ficha del cliente (para futuras entregas)
        if (req.GuardarMapeoEnCliente && !string.IsNullOrWhiteSpace(req.MapeoLink))
        {
            cliente.MapeoLink = req.MapeoLink.Trim();
            cliente.MapeoLat = null; cliente.MapeoLng = null; // se re-resuelven del nuevo link cuando corresponda
        }

        // El presupuesto queda pegado a la reserva. Recién después de guardar existe el Id de la
        // reserva, así que son dos escrituras: van juntas en una transacción para que no pueda
        // quedar la reserva creada y el presupuesto sin marcar (ahí se podría pasar dos veces).
        if (cotizacion is not null)
        {
            // El contexto tiene reintentos automáticos (EnableRetryOnFailure), y con eso EF no acepta
            // una transacción abierta a mano: hay que pasarle el bloque entero para que, si reintenta,
            // reintente las dos escrituras juntas.
            var estrategia = _db.Database.CreateExecutionStrategy();
            await estrategia.ExecuteAsync(async () =>
            {
                using var tx = await _db.Database.BeginTransactionAsync();
                await _db.SaveChangesAsync();
                cotizacion.ReservaId = reserva.Id;
                await _db.SaveChangesAsync();
                await tx.CommitAsync();
            });
        }
        else
        {
            await _db.SaveChangesAsync();
        }

        // Recargo con includes para devolver el DTO completo
        var saved = await _db.AlqReservas
            .Include(r => r.ClienteNav)
            .Include(r => r.EntregadoPorRepartidor)
            .Include(r => r.RetiradoPorRepartidor)
            .Include(r => r.Items).ThenInclude(i => i.EquipoNav)
            .FirstAsync(r => r.Id == reserva.Id);
        return Ok(Map(saved));
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, [FromBody] UpdateAlqReservaRequest req)
    {
        var reserva = await _db.AlqReservas
            .Include(r => r.Items)
            .FirstOrDefaultAsync(r => r.Id == id);
        if (reserva is null) return NotFound(new { error = "Reserva no encontrada" });

        var errAnio = ErrorAnio(req.FechaEntrega, "entrega") ?? ErrorAnio(req.FechaRetiro, "retiro") ?? ErrorAnio(req.FechaEvento, "evento");
        if (errAnio is not null) return BadRequest(new { error = errAnio });

        // 2026-09-10: dias cobrados. Si no vienen, se deja el que ya tenia la reserva (asi las
        // pantallas viejas y los otros endpoints no le cambian el precio sin querer).
        if (req.Dias.HasValue) reserva.Dias = AlqDiasPricing.Normalizar(req.Dias.Value);
        var factor = AlqDiasPricing.Factor(reserva.Dias, await AlqDiasPricing.PorcentajeAsync(_db));
        decimal PorDias(decimal monto, bool multiplica) => multiplica ? monto * factor : monto;

        if (req.ClienteId.HasValue) reserva.ClienteId = req.ClienteId.Value;
        if (req.FechaEntrega.HasValue) reserva.FechaEntrega = req.FechaEntrega.Value.Date;
        if (req.FechaRetiro.HasValue) reserva.FechaRetiro = req.FechaRetiro.Value.Date;
        if (req.FechaEventoSet) reserva.FechaEvento = req.FechaEvento?.Date;
        if (reserva.FechaRetiro < reserva.FechaEntrega)
            return BadRequest(new { error = "La fecha de retiro no puede ser anterior a la de entrega" });
        if (req.HoraInicio is not null) reserva.HoraInicio = NormHora(req.HoraInicio);
        if (req.HoraFin is not null) reserva.HoraFin = NormHora(req.HoraFin);
        if (req.HoraEntrega is not null) reserva.HoraEntrega = NormHora(req.HoraEntrega);
        if (req.HoraRetiro is not null) reserva.HoraRetiro = NormHora(req.HoraRetiro);
        if (req.NotaEntrega is not null) reserva.NotaEntrega = NormNota(req.NotaEntrega);
        if (req.NotaRetiro is not null) reserva.NotaRetiro = NormNota(req.NotaRetiro);
        if (req.NotaEvento is not null) reserva.NotaEvento = NormNota(req.NotaEvento);
        if (req.EntregaSinFecha.HasValue) reserva.EntregaSinFecha = req.EntregaSinFecha.Value;
        if (req.RetiroSinFecha.HasValue) reserva.RetiroSinFecha = req.RetiroSinFecha.Value;
        if (req.DireccionEvento is not null) reserva.DireccionEvento = string.IsNullOrWhiteSpace(req.DireccionEvento) ? null : req.DireccionEvento.Trim();
        if (req.MapeoLink is not null) reserva.MapeoLink = string.IsNullOrWhiteSpace(req.MapeoLink) ? null : req.MapeoLink.Trim();
        if (req.GuardarMapeoEnCliente && !string.IsNullOrWhiteSpace(req.MapeoLink))
        {
            var cli = await _db.CafeClientes.FindAsync(reserva.ClienteId);
            if (cli is not null) { cli.MapeoLink = req.MapeoLink.Trim(); cli.MapeoLat = null; cli.MapeoLng = null; }
        }
        if (req.Descuento.HasValue) reserva.Descuento = Math.Max(0m, req.Descuento.Value);
        // 2026-10-05: la seña escrita a mano (reservas viejas) solo se puede BAJAR o quitar, nunca subir:
        // la plata nueva entra como cobranza. Quitarla sirve cuando esa seña ya está cargada como cobranza.
        if (req.Sena.HasValue && req.Sena.Value < reserva.Sena) reserva.Sena = Math.Max(0m, req.Sena.Value);
        if (req.Notas is not null) reserva.Notas = string.IsNullOrWhiteSpace(req.Notas) ? null : req.Notas.Trim();
        if (req.NotasInternas is not null) reserva.NotasInternas = string.IsNullOrWhiteSpace(req.NotasInternas) ? null : req.NotasInternas.Trim();
        if (req.FormaPago is not null) reserva.FormaPago = string.IsNullOrWhiteSpace(req.FormaPago) ? null : req.FormaPago.Trim();
        // ARCA (2026-07-04): configuración de facturación. No se toca si la reserva YA fue autorizada (tiene CAE).
        // 2026-08-27: salvo que esa factura haya sido ANULADA con una nota de crédito — ahí se puede volver
        // a elegir comprobante y empresa para re-facturar (tipico: salio con la empresa equivocada).
        if (reserva.ArcaEstado != "autorizado" || reserva.NcEstado == "autorizado")
        {
            if (req.TipoComprobante is not null) reserva.TipoComprobante = NormTipoComprobante(req.TipoComprobante);
            if (req.CondicionIva is not null) reserva.CondicionIva = NormCondIva(req.CondicionIva);
            if (req.Concepto is 1 or 2 or 3) reserva.Concepto = req.Concepto.Value;
            if (req.ArcaWebserviceAccountId.HasValue)
                reserva.ArcaWebserviceAccountId = req.ArcaWebserviceAccountId.Value > 0 ? req.ArcaWebserviceAccountId.Value : null;
            reserva.FacturaResumida = req.FacturaResumida;
            reserva.ResumenDescripcion = string.IsNullOrWhiteSpace(req.ResumenDescripcion) ? null : req.ResumenDescripcion.Trim();
        }
        if (req.Estado is not null)
        {
            var ne = NormalizarEstado(req.Estado);
            if (ne is null) return BadRequest(new { error = $"Estado invalido. Validos: {string.Join(", ", EstadosValidos)}" });
            reserva.Estado = ne;
        }

        // 2026-06-26: no permitir que el estado quede por debajo de la realidad del reparto.
        // Si un repartidor ya entregó/retiró, el estado se mantiene consistente (evita desincronización
        // al editar la reserva). El admin puede deshacer el reparto desde "Asignar reparto".
        if (reserva.Estado != "cancelado")
        {
            if (reserva.RetiradoPorRepartidorId.HasValue) reserva.Estado = "finalizado";
            else if (reserva.EntregadoPorRepartidorId.HasValue && (reserva.Estado == "reservado" || reserva.Estado == "confirmado"))
                reserva.Estado = "entregado";
        }

        // Si vienen items, reemplazar todos. Validar disponibilidad excluyendo esta reserva.
        if (req.Items is not null)
        {
            var consolidados = req.Items
                .Where(i => i.EquipoId is > 0)
                .GroupBy(i => i.EquipoId!.Value)
                .Select(g => new { EquipoId = g.Key, Cantidad = g.Sum(x => x.Cantidad), PrecioUnitario = g.First().PrecioUnitario,
                                   MultiplicaPorDias = g.First().MultiplicaPorDias })
                .ToList();
            var libres = req.Items
                .Where(i => (i.EquipoId is null or <= 0) && !string.IsNullOrWhiteSpace(i.Descripcion))
                .Select(i => new { Descripcion = i.Descripcion!.Trim(), Cantidad = i.Cantidad, PrecioUnitario = i.PrecioUnitario,
                                   MultiplicaPorDias = i.MultiplicaPorDias })
                .ToList();
            if (consolidados.Count == 0 && libres.Count == 0)
                return BadRequest(new { error = "La reserva debe tener al menos un equipo o una descripción" });

            foreach (var it in consolidados)
            {
                if (it.Cantidad <= 0) return BadRequest(new { error = "Las cantidades deben ser mayores a 0" });
                var equipo = await _db.AlqEquipos.FindAsync(it.EquipoId);
                if (equipo is null) return BadRequest(new { error = $"Equipo {it.EquipoId} no encontrado" });

                var comprometido = await CalcularComprometidoAsync(it.EquipoId, reserva.FechaEntrega, reserva.FechaRetiro, excluirReservaId: reserva.Id);
                var disponible = equipo.StockTotal - comprometido;
                if (it.Cantidad > disponible)
                {
                    return BadRequest(new
                    {
                        error = $"No hay stock suficiente de '{equipo.Nombre}' ({equipo.Sku}) para esas fechas. " +
                                $"Disponible: {disponible}, pediste: {it.Cantidad}."
                    });
                }
            }
            if (libres.Any(l => l.Cantidad <= 0)) return BadRequest(new { error = "Las cantidades deben ser mayores a 0" });

            _db.AlqReservaItems.RemoveRange(reserva.Items);
            reserva.Items = consolidados.Select(i => new AlqReservaItem
            {
                EquipoId = i.EquipoId,
                Cantidad = i.Cantidad,
                PrecioUnitario = i.PrecioUnitario,
                MultiplicaPorDias = i.MultiplicaPorDias
            }).Concat(libres.Select(l => new AlqReservaItem
            {
                EquipoId = null,
                Descripcion = l.Descripcion,
                Cantidad = l.Cantidad,
                PrecioUnitario = l.PrecioUnitario,
                MultiplicaPorDias = l.MultiplicaPorDias
            })).ToList();
            var subtotal = consolidados.Sum(i => PorDias(i.Cantidad * i.PrecioUnitario, i.MultiplicaPorDias))
                         + libres.Sum(i => PorDias(i.Cantidad * i.PrecioUnitario, i.MultiplicaPorDias));
            reserva.MontoTotal = req.MontoTotalManual.HasValue
                ? Math.Max(0m, req.MontoTotalManual.Value)
                : Math.Max(0m, subtotal - reserva.Descuento);
        }
        else
        {
            // Sin items nuevos: usar el total a mano si vino, si no recalcular desde los items existentes
            var subtotal = reserva.Items.Sum(i => PorDias(i.Cantidad * i.PrecioUnitario, i.MultiplicaPorDias));
            reserva.MontoTotal = req.MontoTotalManual.HasValue
                ? Math.Max(0m, req.MontoTotalManual.Value)
                : Math.Max(0m, subtotal - reserva.Descuento);
        }

        reserva.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        var saved = await _db.AlqReservas
            .Include(r => r.ClienteNav)
            .Include(r => r.EntregadoPorRepartidor)
            .Include(r => r.RetiradoPorRepartidor)
            .Include(r => r.Items).ThenInclude(i => i.EquipoNav)
            .FirstAsync(r => r.Id == reserva.Id);
        return Ok(Map(saved));
    }

    public record EliminarReservaRequest(string? Password);

    private async Task<bool> EsClaveEliminarDelOperadorAsync(string password)
    {
        var op = HttpContext.Request.Headers["X-Operator-Name"].ToString().Trim().ToUpperInvariant();
        if (op == "") return false;
        var allowedOp = (await _db.AppSettings.FindAsync("sales.delete_allowed_operator"))?.Value ?? "OSMAR";
        var key = string.Equals(op, allowedOp, StringComparison.OrdinalIgnoreCase)
            ? "sales.delete_password"
            : "sales.delete_password_op." + op;
        var expected = (await _db.AppSettings.FindAsync(key))?.Value ?? "";
        return expected != "" && password == expected;
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id, [FromBody] EliminarReservaRequest? req = null)
    {
        var r = await _db.AlqReservas.FindAsync(id);
        if (r is null) return NotFound(new { error = "Reserva no encontrada" });

        // 1) Bloquear si tiene cobranzas cargadas (pendientes o aprobadas). Hay que anularlas/rechazarlas primero.
        var cobranzas = await _db.AlqCobranzasPendientes
            .Where(c => c.ReservaId == id && c.Estado != "RECHAZADA").CountAsync();
        if (cobranzas > 0 || r.MontoCobrado > 0)
            return BadRequest(new { error = "Esta reserva tiene cobranzas aplicadas. Primero rechazá/anulá las cobranzas en 'Cobros repartidor' y después podés eliminarla." });

        // 2) Pedir clave del usuario actual (acción sensible).
        var userIdClaim = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                       ?? User.FindFirst("sub")?.Value;
        if (!int.TryParse(userIdClaim, out var userId))
            return Unauthorized(new { error = "Sesión inválida" });
        var user = await _db.Users.FindAsync(userId);
        if (user is null) return Unauthorized(new { error = "Usuario no encontrado" });
        // 2026-09-28: además de la clave del login, vale la clave de eliminar comprobantes del
        // operador activo (la de OSMAR, o la propia de GERMAN en sales.delete_password_op.GERMAN).
        if (string.IsNullOrEmpty(req?.Password)
            || !(BCrypt.Net.BCrypt.Verify(req.Password, user.PasswordHash) || await EsClaveEliminarDelOperadorAsync(req.Password)))
            return BadRequest(new { error = "Clave incorrecta" });

        _db.AlqReservas.Remove(r);
        await _db.SaveChangesAsync();
        return Ok(new { deleted = true });
    }

    /// <summary>
    /// Texto editable con las condiciones de servicio que aparece al pie del PDF de la reserva.
    /// Vive en AppSettings con la key "alq.condiciones".
    /// </summary>
    [HttpGet("condiciones")]
    public async Task<IActionResult> GetCondiciones()
    {
        var s = await _db.AppSettings.FindAsync("alq.condiciones");
        return Ok(new { texto = s?.Value ?? "" });
    }

    [HttpPut("condiciones")]
    public async Task<IActionResult> SetCondiciones([FromBody] SetCondicionesRequest req)
    {
        var s = await _db.AppSettings.FindAsync("alq.condiciones");
        if (s is null)
        {
            s = new AppSetting { Key = "alq.condiciones", Value = req.Texto ?? "" };
            _db.AppSettings.Add(s);
        }
        else
        {
            s.Value = req.Texto ?? "";
        }
        await _db.SaveChangesAsync();
        return Ok(new { texto = s.Value });
    }

    public class SetCondicionesRequest { public string? Texto { get; set; } }

    /// <summary>Disponibilidad de TODOS los equipos para un rango de fechas.</summary>
    [HttpGet("disponibilidad")]
    public async Task<IActionResult> Disponibilidad(
        [FromQuery] DateTime fechaEntrega,
        [FromQuery] DateTime fechaRetiro,
        [FromQuery] int? excluirReservaId = null)
    {
        if (fechaRetiro < fechaEntrega)
            return BadRequest(new { error = "La fecha de retiro no puede ser anterior a la de entrega" });

        var equipos = await _db.AlqEquipos.Where(e => e.IsActive).OrderBy(e => e.Nombre).ToListAsync();
        var result = new List<AlqDisponibilidadDto>();
        foreach (var eq in equipos)
        {
            var comp = await CalcularComprometidoAsync(eq.Id, fechaEntrega, fechaRetiro, excluirReservaId);
            result.Add(new AlqDisponibilidadDto(eq.Id, eq.Sku, eq.Nombre, eq.StockTotal, comp, eq.StockTotal - comp));
        }
        return Ok(result);
    }

    // --- helpers ---

    /// <summary>
    /// Cantidad comprometida de un equipo en cualquier reserva que se solape con [from, to].
    /// Solo cuentan reservas con estado != cancelado y != finalizado (las finalizadas ya volvieron).
    /// </summary>
    private async Task<int> CalcularComprometidoAsync(int equipoId, DateTime from, DateTime to, int? excluirReservaId)
    {
        var f = from.Date; var t = to.Date;
        var q = _db.AlqReservaItems
            .Where(i => i.EquipoId == equipoId
                && i.ReservaNav!.Estado != "cancelado"
                && i.ReservaNav!.Estado != "finalizado"
                && i.ReservaNav!.FechaEntrega <= t
                && i.ReservaNav!.FechaRetiro >= f);
        if (excluirReservaId.HasValue) q = q.Where(i => i.ReservaId != excluirReservaId.Value);
        // 18/11/2026: lo que ya volvió (devolución parcial) deja de estar comprometido.
        return await q.SumAsync(i => (int?)(i.Cantidad - i.CantidadDevuelta)) ?? 0;
    }

    private async Task<string> GenerarNumeroAsync()
    {
        var year = DateTime.UtcNow.Year;
        var prefix = $"RES-{year}-";
        var existing = await _db.AlqReservas
            .Where(r => r.Numero.StartsWith(prefix))
            .Select(r => r.Numero)
            .ToListAsync();
        int max = 0;
        foreach (var s in existing)
        {
            if (int.TryParse(s.Substring(prefix.Length), out var n) && n > max) max = n;
        }
        return $"{prefix}{(max + 1):D4}";
    }

    private static string? NormalizarEstado(string? estado)
    {
        if (string.IsNullOrWhiteSpace(estado)) return null;
        var e = estado.Trim().ToLowerInvariant();
        return EstadosValidos.Contains(e) ? e : null;
    }

    private static string? NormHora(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var v = s.Trim();
        return v.Length > 8 ? v.Substring(0, 8) : v;
    }

    private static string? NormNota(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var v = s.Trim();
        return v.Length > 300 ? v[..300] : v;
    }

    private static AlqReservaDto Map(AlqReserva r, int? asignadoId = null, string? asignadoNombre = null,
        int? asignadoRetiroId = null, string? asignadoRetiroNombre = null) => new(
        r.Id, r.Numero,
        r.ClienteId, r.ClienteNav?.Nombre ?? "—", r.ClienteNav?.Telefono,
        r.FechaEntrega, r.FechaRetiro, r.HoraInicio, r.HoraFin,
        r.DireccionEvento,
        r.MontoTotal, r.Descuento, r.Sena,
        r.Estado, r.Notas,
        r.CreatedAt, r.UpdatedAt,
        r.Items.Select(i => new AlqReservaItemDto(
            i.Id, i.EquipoId,
            i.EquipoId.HasValue ? (i.EquipoNav?.Sku ?? "—") : "",
            i.EquipoId.HasValue ? (i.EquipoNav?.Nombre ?? "—") : (i.Descripcion ?? "—"),
            i.Cantidad, i.PrecioUnitario, EsLibre: !i.EquipoId.HasValue,
            MultiplicaPorDias: i.MultiplicaPorDias, CantidadDevuelta: i.CantidadDevuelta)).ToList(),
        r.FechaEvento,
        r.MapeoLink,
        r.PublicToken, r.MontoCobrado,
        r.EntregadoPorRepartidorId, r.EntregadoPorRepartidor?.Nombre, r.EntregadoAt, r.ComentarioEntrega,
        r.RetiradoPorRepartidorId, r.RetiradoPorRepartidor?.Nombre, r.RetiradoAt, r.ComentarioRetiro,
        asignadoId, asignadoNombre,
        asignadoRetiroId, asignadoRetiroNombre,
        // ARCA (2026-07-04)
        r.TipoComprobante, r.CondicionIva, r.Concepto,
        r.ArcaEstado, r.ArcaCae, r.ArcaCaeVto, r.ArcaPtoVta,
        r.ArcaWebserviceAccountId, r.ArcaCbteNro, r.ArcaCbteTipoNum,
        r.ArcaError, r.ArcaImpTotal, r.FormaPago,
        r.FacturaResumida, r.ResumenDescripcion,
        r.NotasInternas,
        // Nota de credito (2026-08-27)
        r.NcEstado, r.NcCae, r.NcPtoVta, r.NcCbteNro, r.NcCbteTipoNum,
        r.NcImpTotal, r.NcFecha, r.NcMotivo, r.NcError,
        r.Dias,
        r.ClienteNav?.RazonSocial,
        r.HoraEntrega, r.HoraRetiro, r.NotaEntrega, r.NotaRetiro, r.NotaEvento, r.EntregaSinFecha, r.RetiroSinFecha);

    /// <summary>Texto del renglón resumen de una factura resumida. Si la reserva tiene ResumenDescripcion
    /// cargado a mano se usa ese; sino se arma juntando los equipos: "180 SILLAS + 38 MESA...".</summary>
    private static string BuildResumen(AlqReserva r)
    {
        if (!string.IsNullOrWhiteSpace(r.ResumenDescripcion)) return r.ResumenDescripcion!.Trim();
        var partes = r.Items
            .Select(i => $"{i.Cantidad} {(i.EquipoId.HasValue ? (i.EquipoNav?.Nombre ?? "") : (i.Descripcion ?? ""))}".Trim())
            .Where(s => !string.IsNullOrWhiteSpace(s));
        var txt = string.Join(" + ", partes);
        if (string.IsNullOrWhiteSpace(txt)) txt = "Alquiler de equipos para el evento";
        return txt.Length > 500 ? txt.Substring(0, 500) : txt;
    }

    private static string NormTipoComprobante(string? t)
    {
        var v = (t ?? "").Trim().ToUpperInvariant();
        return v is "FA" or "FB" or "FC" or "X" ? v : "X";
    }

    private static string NormCondIva(string? c)
    {
        var v = (c ?? "").Trim().ToUpperInvariant();
        return v is "CF" or "RI" or "MO" or "EX" ? v : "CF";
    }

    public class EmitirArcaReservaRequest
    {
        /// <summary>Certificado/CUIT con el que se factura. Si null, usa el guardado en la reserva o el default.</summary>
        public int? ArcaWebserviceAccountId { get; set; }
    }

    /// <summary>
    /// 2026-07-04 — Emite la reserva como factura electrónica AFIP, reusando el mismo motor que Café.
    /// El alquiler se factura como Servicio (Concepto 2) con período = FechaEntrega→FechaRetiro.
    /// Los equipos van como renglones de la factura. El total prorratea para coincidir con MontoTotal.
    /// NO tira excepción: si ARCA rechaza, deja la reserva "pendiente" con el error.
    /// </summary>
    [HttpPost("{id:int}/emitir-arca")]
    public async Task<IActionResult> EmitirArca(int id, [FromBody] EmitirArcaReservaRequest? body)
    {
        var r = await _db.AlqReservas
            .Include(x => x.ClienteNav)
            .Include(x => x.Items).ThenInclude(i => i.EquipoNav)
            .FirstOrDefaultAsync(x => x.Id == id);
        if (r is null) return NotFound(new { error = "Reserva no encontrada" });
        // Ya facturada: solo se puede volver a facturar si esa factura fue ANULADA con una NC
        // autorizada (caso tipico: salio con la empresa equivocada). El historial ya guarda la vieja.
        if (r.ArcaEstado == "autorizado" && !string.IsNullOrEmpty(r.ArcaCae))
        {
            if (r.NcEstado != "autorizado" || string.IsNullOrEmpty(r.NcCae))
                return BadRequest(new { error = $"Esta reserva ya está facturada (CAE {r.ArcaCae}). Para corregir, se emite una Nota de Crédito." });
            // 2026-08-27: ANTES de pisar nada, asegurar que la factura vieja y su NC queden en el
            // historial. Las emitidas antes de que existiera Alq_ReservaComprobantes no estan ahi, y
            // si se pisan desaparecen del sistema aunque en ARCA sigan existiendo (y el Libro IVA
            // quedaria con la NC restando sin su factura). Paso obligatorio, no cosmetico.
            await ArchivarSiFaltaAsync(r, "factura", r.TipoComprobante, r.ArcaCbteTipoNum, r.ArcaPtoVta,
                r.ArcaCbteNro, r.ArcaCae, r.ArcaCaeVto, r.ArcaFecha, r.ArcaImpNeto, r.ArcaImpIVA,
                r.ArcaImpTotal, r.ArcaWebserviceAccountId, null);
            var tipoNcViejo = (r.NcCbteTipoNum ?? 0) switch { 3 => "NCA", 8 => "NCB", 13 => "NCC", _ => "NC" };
            await ArchivarSiFaltaAsync(r, "nota_credito", tipoNcViejo, r.NcCbteTipoNum, r.NcPtoVta,
                r.NcCbteNro, r.NcCae, r.NcCaeVto, r.NcFecha, r.NcImpNeto, r.NcImpIVA,
                r.NcImpTotal, r.ArcaWebserviceAccountId, r.NcMotivo);
            await _db.SaveChangesAsync();

            // Recien ahora limpiar los campos del comprobante vigente.
            r.ArcaEstado = "no_aplica"; r.ArcaCae = null; r.ArcaCaeVto = null; r.ArcaFecha = null;
            r.ArcaPtoVta = null; r.ArcaCbteNro = null; r.ArcaCbteTipoNum = null;
            r.ArcaImpNeto = null; r.ArcaImpIVA = null; r.ArcaImpTotal = null; r.ArcaError = null;
            r.NcEstado = "no_aplica"; r.NcCae = null; r.NcCaeVto = null; r.NcFecha = null;
            r.NcPtoVta = null; r.NcCbteNro = null; r.NcCbteTipoNum = null;
            r.NcImpNeto = null; r.NcImpIVA = null; r.NcImpTotal = null; r.NcError = null;
            r.NcMotivo = null; r.NcEmitidaAt = null;
        }
        if (r.TipoComprobante is not ("FA" or "FB" or "FC"))
            return BadRequest(new { error = "Elegí un tipo de factura (A, B o C) en la reserva antes de emitir." });

        // Permitir override de empresa en el momento de emitir; si no, usar la guardada.
        if (body?.ArcaWebserviceAccountId is > 0) r.ArcaWebserviceAccountId = body.ArcaWebserviceAccountId;

        // 1. Resolver certificado/CUIT (igual que Café: elegido o fallback al CUIT del negocio).
        Api.Models.ArcaWebserviceAccount? arcaAccount;
        if (r.ArcaWebserviceAccountId is > 0)
        {
            arcaAccount = await _db.ArcaWebserviceAccounts
                .FirstOrDefaultAsync(a => a.Id == r.ArcaWebserviceAccountId!.Value && a.IsActive);
            if (arcaAccount is null)
                return BadRequest(new { error = "El certificado ARCA elegido no existe o está desactivado." });
        }
        else
        {
            var cfg = await _db.CafeSettings.FindAsync(1);
            var cuitDigits = new string((cfg?.NegocioCuit ?? "").Where(char.IsDigit).ToArray());
            if (cuitDigits.Length != 11) return BadRequest(new { error = "Elegí con qué empresa facturar (o cargá el CUIT del negocio)." });
            arcaAccount = await _db.ArcaWebserviceAccounts
                .Where(a => a.Cuit == cuitDigits && a.IsActive)
                .OrderByDescending(a => a.Environment == "production").FirstOrDefaultAsync();
            if (arcaAccount is null) return BadRequest(new { error = $"No hay certificado ARCA activo para el CUIT {cuitDigits}." });
        }
        r.ArcaWebserviceAccountId = arcaAccount.Id;

        int cbteTipo = r.TipoComprobante switch { "FA" => 1, "FB" => 6, "FC" => 11, _ => 0 };

        // 2. Receptor (cliente de Cafe_Clientes). CUIT → DocTipo 80, sino Consumidor Final (99/0).
        var cuitCli = new string((r.ClienteNav?.Cuit ?? "").Where(char.IsDigit).ToArray());
        int docTipo = cuitCli.Length == 11 ? 80 : 99;
        string docNro = cuitCli.Length == 11 ? cuitCli : "0";

        // Condición IVA del receptor: la de la reserva, o la del cliente si la tiene cargada.
        var condIva = r.CondicionIva;
        if (!string.IsNullOrEmpty(r.ClienteNav?.CondicionIvaDefault)) condIva = r.ClienteNav!.CondicionIvaDefault!;
        r.CondicionIva = condIva;
        int condIvaReceptor = condIva switch { "RI" => 1, "EX" => 4, "CF" => 5, "MO" => 6, _ => 5 };

        // 3. Items para AFIP.
        var items = new List<EmitirComprobanteItemDto>();
        if (r.FacturaResumida)
        {
            // UN SOLO renglón: descripción resumen + el total de la reserva. Esto además hace que
            // el importe AFIP sea siempre el MontoTotal (aunque los equipos estén sin precio / total a mano).
            items.Add(new EmitirComprobanteItemDto
            {
                Descripcion = BuildResumen(r),
                Cantidad = 1,
                PrecioUnitario = r.MontoTotal,
                AlicIvaId = 5, // 21%
            });
        }
        else if (r.Items.Sum(i => i.Cantidad * i.PrecioUnitario) <= 0m && r.MontoTotal > 0m)
        {
            // 2026-08-27 — LA FACTURA EN $0. Con "Usar precios" destildado los equipos quedan en $0 y el
            // total se pone a mano; AFIP factura sumando cantidad x precio, asi que los renglones tal cual
            // daban CERO. Paso RES-2026-0052: 150 sillas, total $290.000, Factura C emitida en $0 con CAE.
            // Ahora, si los renglones no tienen precio, va UN renglon con el resumen de equipos y el total.
            items.Add(new EmitirComprobanteItemDto
            {
                Descripcion = BuildResumen(r),
                Cantidad = 1,
                PrecioUnitario = r.MontoTotal,
                AlicIvaId = 5, // 21%
            });
        }
        else
        {
            // Un renglón por equipo. Prorrateo para que el total AFIP == MontoTotal de la reserva
            // (contempla descuento global y total manual).
            decimal subtotalItems = r.Items.Sum(i => i.Cantidad * i.PrecioUnitario);
            decimal factor = (subtotalItems > 0m && r.MontoTotal > 0m) ? (r.MontoTotal / subtotalItems) : 1m;
            foreach (var it in r.Items)
            {
                var pu = factor != 1m
                    ? Math.Round(it.PrecioUnitario * factor, 2, MidpointRounding.AwayFromZero)
                    : it.PrecioUnitario;
                items.Add(new EmitirComprobanteItemDto
                {
                    Descripcion = it.EquipoId.HasValue ? (it.EquipoNav?.Nombre ?? "Alquiler") : (it.Descripcion ?? "Alquiler"),
                    Cantidad = it.Cantidad,
                    PrecioUnitario = pu,
                    AlicIvaId = 5, // 21%
                });
            }
        }
        if (items.Count == 0)
            return BadRequest(new { error = "La reserva no tiene equipos para facturar." });
        // 2026-08-27: ULTIMO FRENO. Una factura con CAE en $0 no se puede corregir, solo anular con NC.
        // Si por lo que sea el importe da cero, no se emite nada.
        if (items.Sum(i => i.Cantidad * i.PrecioUnitario) <= 0m)
            return BadRequest(new { error = "La factura daría $0. Cargá los precios de los equipos o el TOTAL de la reserva antes de facturar." });

        // 4. Fechas. Emisión = hoy (ART). Servicio = entrega→retiro. FchVtoPago nunca anterior a la emisión.
        var fechaEmision = DateTime.UtcNow.AddHours(-3).Date;
        DateTime? servDesde = r.Concepto != 1 ? r.FechaEntrega : null;
        DateTime? servHasta = r.Concepto != 1 ? r.FechaRetiro : null;
        DateTime? vtoPago = r.Concepto != 1 ? (r.FechaRetiro >= fechaEmision ? r.FechaRetiro : fechaEmision) : null;

        var req = new EmitirComprobanteRequest
        {
            PtoVta = arcaAccount.PtoVta,
            CbteTipo = cbteTipo,
            Concepto = r.Concepto,
            DocTipo = docTipo,
            DocNro = docNro,
            ReceptorNombre = r.ClienteNav?.RazonSocial ?? r.ClienteNav?.Nombre ?? "Consumidor Final",
            ReceptorDomicilio = r.ClienteNav?.Direccion,
            CondicionIVAReceptorId = condIvaReceptor,
            Items = items,
            Fecha = fechaEmision,
            FchServDesde = servDesde,
            FchServHasta = servHasta,
            FchVtoPago = vtoPago,
        };

        // 5. Emitir + persistir.
        try
        {
            var res = await _arca.EmitirComprobanteAsync(arcaAccount.Id, req);
            if (res.Success)
            {
                r.ArcaEstado = "autorizado";
                r.ArcaCae = res.Cae;
                if (DateTime.TryParseExact(res.CaeVto, "yyyyMMdd",
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var caeVto))
                    r.ArcaCaeVto = caeVto;
                if (DateTime.TryParseExact(res.Fecha, "yyyyMMdd",
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var fEmi))
                    r.ArcaFecha = fEmi;
                else r.ArcaFecha = fechaEmision;
                r.ArcaPtoVta = res.PtoVta;
                r.ArcaCbteNro = res.CbteNro;
                r.ArcaCbteTipoNum = res.CbteTipo;
                r.ArcaImpNeto = res.ImpNeto;
                r.ArcaImpIVA = res.ImpIVA;
                r.ArcaImpTotal = res.ImpTotal;
                r.ArcaError = null;
                ArchivarComprobante(r, "factura", r.TipoComprobante, res.CbteTipo, res.PtoVta, res.CbteNro,
                    res.Cae, r.ArcaCaeVto, r.ArcaFecha, res.ImpNeto, res.ImpIVA, res.ImpTotal,
                    arcaAccount.Id, arcaAccount.Cuit, null);
            }
            else
            {
                r.ArcaEstado = "pendiente";
                r.ArcaError = res.Error ?? "ARCA rechazó la factura.";
            }
        }
        catch (Exception ex)
        {
            r.ArcaEstado = "pendiente";
            r.ArcaError = "Error inesperado: " + ex.Message;
        }
        r.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        var saved = await _db.AlqReservas
            .Include(x => x.ClienteNav)
            .Include(x => x.EntregadoPorRepartidor).Include(x => x.RetiradoPorRepartidor)
            .Include(x => x.Items).ThenInclude(i => i.EquipoNav)
            .FirstAsync(x => x.Id == r.Id);
        if (r.ArcaEstado == "autorizado") return Ok(Map(saved));
        return BadRequest(new { error = r.ArcaError, reserva = Map(saved) });
    }

    /// <summary>2026-08-27 — Deja constancia de un comprobante emitido (factura o NC) en el historial
    /// de la reserva. No hace SaveChanges: lo hace el llamador junto con el resto de los cambios.</summary>
    private void ArchivarComprobante(AlqReserva r, string clase, string tipo, int cbteTipoNum,
        int ptoVta, int cbteNro, string? cae, DateTime? caeVto, DateTime? fecha,
        decimal? neto, decimal? iva, decimal? total, int? cuentaId, string? cuitEmisor, string? motivo)
    {
        _db.AlqReservaComprobantes.Add(new AlqReservaComprobante
        {
            ReservaId = r.Id,
            Clase = clase,
            TipoComprobante = tipo,
            CbteTipoNum = cbteTipoNum,
            PtoVta = ptoVta,
            CbteNro = cbteNro,
            Cae = cae,
            CaeVto = caeVto,
            Fecha = fecha,
            ImpNeto = neto,
            ImpIVA = iva,
            ImpTotal = total,
            ArcaWebserviceAccountId = cuentaId,
            CuitEmisor = cuitEmisor,
            Motivo = motivo,
            Operador = Request.Headers["X-Operator-Name"].ToString() is { Length: > 0 } op ? op : null,
            CreatedAt = DateTime.UtcNow,
        });
    }

    /// <summary>2026-08-27: archiva un comprobante SOLO si todavia no esta en el historial (mismo punto
    /// de venta + tipo + numero). Sirve para rescatar los emitidos antes de que existiera la tabla, antes
    /// de que sus datos se pisen al re-facturar.</summary>
    private async Task ArchivarSiFaltaAsync(AlqReserva r, string clase, string tipo, int? cbteTipoNum,
        int? ptoVta, int? cbteNro, string? cae, DateTime? caeVto, DateTime? fecha,
        decimal? neto, decimal? iva, decimal? total, int? cuentaId, string? motivo)
    {
        if (string.IsNullOrEmpty(cae) || cbteNro is not > 0) return;
        var yaEsta = await _db.AlqReservaComprobantes.AnyAsync(c =>
            c.ReservaId == r.Id && c.PtoVta == (ptoVta ?? 0) &&
            c.CbteTipoNum == (cbteTipoNum ?? 0) && c.CbteNro == cbteNro.Value);
        if (yaEsta) return;

        var cuit = cuentaId is > 0
            ? (await _db.ArcaWebserviceAccounts.Where(x => x.Id == cuentaId!.Value).Select(x => x.Cuit).FirstOrDefaultAsync())
            : null;
        ArchivarComprobante(r, clase, tipo, cbteTipoNum ?? 0, ptoVta ?? 0, cbteNro.Value,
            cae, caeVto, fecha, neto, iva, total, cuentaId, cuit, motivo);
    }

    /// <summary>Renglones AFIP de la reserva prorrateados para sumar exactamente <paramref name="neto"/>.
    /// Misma logica que usan la emision y el PDF, para que la NC acredite el mismo importe que la factura.</summary>
    private static List<EmitirComprobanteItemDto> BuildItemsPorNeto(AlqReserva r, decimal neto)
    {
        var items = new List<EmitirComprobanteItemDto>();
        if (r.FacturaResumida)
        {
            items.Add(new EmitirComprobanteItemDto
            {
                Descripcion = BuildResumen(r),
                Cantidad = 1,
                PrecioUnitario = neto,
                AlicIvaId = 5, // 21%
            });
            return items;
        }
        decimal subtotal = r.Items.Sum(i => i.Cantidad * i.PrecioUnitario);
        if (subtotal <= 0m && neto > 0m)
        {
            // Equipos sin precio (total a mano): un solo renglon con el importe, sino la NC saldria en $0.
            items.Add(new EmitirComprobanteItemDto
            {
                Descripcion = BuildResumen(r),
                Cantidad = 1,
                PrecioUnitario = neto,
                AlicIvaId = 5,
            });
            return items;
        }
        decimal factor = (subtotal > 0m && neto > 0m) ? (neto / subtotal) : 1m;
        foreach (var it in r.Items)
        {
            var pu = factor != 1m
                ? Math.Round(it.PrecioUnitario * factor, 2, MidpointRounding.AwayFromZero)
                : it.PrecioUnitario;
            items.Add(new EmitirComprobanteItemDto
            {
                Descripcion = it.EquipoId.HasValue ? (it.EquipoNav?.Nombre ?? "Alquiler") : (it.Descripcion ?? "Alquiler"),
                Cantidad = it.Cantidad,
                PrecioUnitario = pu,
                AlicIvaId = 5, // 21%
            });
        }
        return items;
    }

    public class EmitirNotaCreditoReservaRequest
    {
        /// <summary>Por que se anula (queda guardado y sale impreso en la NC).</summary>
        public string? Motivo { get; set; }
    }

    /// <summary>
    /// 2026-08-27 — Emite la NOTA DE CREDITO que anula la factura de esta reserva.
    ///
    /// Reglas que NO son negociables:
    ///  - La NC va SIEMPRE con el MISMO CUIT que emitio la factura (si salio con la empresa equivocada,
    ///    la NC tambien tiene que salir de esa empresa: es la unica manera de revertirla).
    ///  - Va por el MISMO importe que registro ARCA (no por el total actual de la reserva, que pudo
    ///    haber cambiado despues de facturar).
    ///  - Lleva el bloque CbtesAsoc apuntando al comprobante original; sin eso ARCA la rechaza.
    ///
    /// Es NC total: no hay anulacion parcial de un alquiler.
    /// </summary>
    [HttpPost("{id:int}/nota-credito")]
    public async Task<IActionResult> EmitirNotaCredito(int id, [FromBody] EmitirNotaCreditoReservaRequest? body)
    {
        var r = await _db.AlqReservas
            .Include(x => x.ClienteNav)
            .Include(x => x.Items).ThenInclude(i => i.EquipoNav)
            .FirstOrDefaultAsync(x => x.Id == id);
        if (r is null) return NotFound(new { error = "Reserva no encontrada" });

        if (r.ArcaEstado != "autorizado" || string.IsNullOrEmpty(r.ArcaCae))
            return BadRequest(new { error = "Esta reserva no tiene una factura con CAE — no hay nada que anular." });
        if (r.NcEstado == "autorizado" && !string.IsNullOrEmpty(r.NcCae))
            return BadRequest(new { error = $"Esta factura ya fue anulada con la nota de crédito {r.NcPtoVta:D5}-{r.NcCbteNro:D8} (CAE {r.NcCae})." });

        var (cbteTipoNc, tipoNcStr) = (r.ArcaCbteTipoNum ?? 0) switch
        {
            1 => (3, "NCA"),
            6 => (8, "NCB"),
            11 => (13, "NCC"),
            _ => r.TipoComprobante switch
            {
                "FA" => (3, "NCA"),
                "FB" => (8, "NCB"),
                "FC" => (13, "NCC"),
                _ => (0, ""),
            }
        };
        if (cbteTipoNc == 0)
            return BadRequest(new { error = $"No sé qué nota de crédito corresponde a un comprobante tipo {r.TipoComprobante}." });

        // La NC se emite con el MISMO certificado que la factura original. Sin eso, no la anula.
        if (r.ArcaWebserviceAccountId is not > 0)
            return BadRequest(new { error = "La factura original no tiene registrada la empresa emisora — la nota de crédito hay que emitirla desde ARCA." });
        var arcaAccount = await _db.ArcaWebserviceAccounts
            .FirstOrDefaultAsync(a => a.Id == r.ArcaWebserviceAccountId!.Value && a.IsActive);
        if (arcaAccount is null)
            return BadRequest(new { error = "El certificado ARCA con el que se emitió la factura no existe o está desactivado." });

        var cuitCli = new string((r.ClienteNav?.Cuit ?? "").Where(char.IsDigit).ToArray());
        int docTipo = cuitCli.Length == 11 ? 80 : 99;
        string docNro = cuitCli.Length == 11 ? cuitCli : "0";
        int condIvaReceptor = r.CondicionIva switch { "RI" => 1, "EX" => 4, "MO" => 6, "CF" => 5, _ => 5 };

        // Importe: el que registro ARCA en la factura, NO el total de hoy de la reserva.
        decimal netoOriginal = r.ArcaImpNeto ?? r.MontoTotal;
        var items = BuildItemsPorNeto(r, netoOriginal);
        if (items.Count == 0)
            return BadRequest(new { error = "La reserva no tiene renglones para acreditar." });

        var fechaEmision = DateTime.UtcNow.AddHours(-3).Date;
        DateTime? servDesde = r.Concepto != 1 ? r.FechaEntrega : null;
        DateTime? servHasta = r.Concepto != 1 ? r.FechaRetiro : null;
        DateTime? vtoPago = r.Concepto != 1 ? (r.FechaRetiro >= fechaEmision ? r.FechaRetiro : fechaEmision) : null;

        var req = new EmitirComprobanteRequest
        {
            PtoVta = r.ArcaPtoVta ?? arcaAccount.PtoVta,
            CbteTipo = cbteTipoNc,
            Concepto = r.Concepto,
            DocTipo = docTipo,
            DocNro = docNro,
            ReceptorNombre = r.ClienteNav?.RazonSocial ?? r.ClienteNav?.Nombre ?? "Consumidor Final",
            ReceptorDomicilio = r.ClienteNav?.Direccion,
            CondicionIVAReceptorId = condIvaReceptor,
            Items = items,
            Fecha = fechaEmision,
            CbtesAsoc = new List<CbteAsocDto>
            {
                new CbteAsocDto
                {
                    Tipo = r.ArcaCbteTipoNum ?? 0,
                    PtoVta = r.ArcaPtoVta ?? 0,
                    Nro = r.ArcaCbteNro ?? 0,
                }
            },
            FchServDesde = servDesde,
            FchServHasta = servHasta,
            FchVtoPago = vtoPago,
        };

        var motivo = (body?.Motivo ?? "").Trim();
        if (motivo.Length > 300) motivo = motivo.Substring(0, 300);

        try
        {
            var res = await _arca.EmitirComprobanteAsync(arcaAccount.Id, req);
            if (res.Success)
            {
                r.NcEstado = "autorizado";
                r.NcCae = res.Cae;
                if (DateTime.TryParseExact(res.CaeVto, "yyyyMMdd",
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var caeVto))
                    r.NcCaeVto = caeVto;
                if (DateTime.TryParseExact(res.Fecha, "yyyyMMdd",
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var fEmi))
                    r.NcFecha = fEmi;
                else r.NcFecha = fechaEmision;
                r.NcPtoVta = res.PtoVta;
                r.NcCbteNro = res.CbteNro;
                r.NcCbteTipoNum = res.CbteTipo;
                r.NcImpNeto = res.ImpNeto;
                r.NcImpIVA = res.ImpIVA;
                r.NcImpTotal = res.ImpTotal;
                r.NcError = null;
                r.NcMotivo = string.IsNullOrWhiteSpace(motivo) ? null : motivo;
                r.NcEmitidaAt = DateTime.UtcNow;
                ArchivarComprobante(r, "nota_credito", tipoNcStr, res.CbteTipo, res.PtoVta, res.CbteNro,
                    res.Cae, r.NcCaeVto, r.NcFecha, res.ImpNeto, res.ImpIVA, res.ImpTotal,
                    arcaAccount.Id, arcaAccount.Cuit, r.NcMotivo);
            }
            else
            {
                r.NcEstado = "pendiente";
                r.NcError = res.Error ?? "ARCA rechazó la nota de crédito.";
            }
        }
        catch (Exception ex)
        {
            r.NcEstado = "pendiente";
            r.NcError = "Error inesperado: " + ex.Message;
        }
        r.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        var saved = await _db.AlqReservas
            .Include(x => x.ClienteNav)
            .Include(x => x.EntregadoPorRepartidor).Include(x => x.RetiradoPorRepartidor)
            .Include(x => x.Items).ThenInclude(i => i.EquipoNav)
            .FirstAsync(x => x.Id == r.Id);
        if (r.NcEstado == "autorizado") return Ok(Map(saved));
        return BadRequest(new { error = r.NcError, reserva = Map(saved) });
    }

    /// <summary>2026-08-27 — PDF de la NOTA DE CREDITO (mismo formato sobrio que la factura, con su CAE
    /// y el comprobante que anula impreso arriba).</summary>
    [HttpGet("{id:int}/nota-credito-pdf")]
    public async Task<IActionResult> NotaCreditoPdf(int id)
    {
        var r = await _db.AlqReservas
            .Include(x => x.ClienteNav)
            .Include(x => x.Items).ThenInclude(i => i.EquipoNav)
            .FirstOrDefaultAsync(x => x.Id == id);
        if (r is null) return NotFound(new { error = "Reserva no encontrada" });
        if (r.NcEstado != "autorizado" || string.IsNullOrEmpty(r.NcCae))
            return BadRequest(new { error = "Esta reserva no tiene nota de crédito emitida." });
        var (bytes, filename) = await GenerarNotaCreditoPdfBytesAsync(id);
        return File(bytes!, "application/pdf", filename);
    }

    /// <summary>30/09/2026: bytes del PDF de la NOTA DE CREDITO (el mismo del botón), para el robot de
    /// respaldo en Drive. (null,"") si no existe o no tiene NC emitida.</summary>
    [NonAction]
    public async Task<(byte[]? bytes, string filename)> GenerarNotaCreditoPdfBytesAsync(int id)
    {
        var r = await _db.AlqReservas
            .Include(x => x.ClienteNav)
            .Include(x => x.Items).ThenInclude(i => i.EquipoNav)
            .FirstOrDefaultAsync(x => x.Id == id);
        if (r is null || r.NcEstado != "autorizado" || string.IsNullOrEmpty(r.NcCae)) return (null, "");
        var bytes = BuildFacturaPdf(r, notaCredito: true);
        var letra = ArcaInvoicePdfService.LetraDelTipo(r.NcCbteTipoNum ?? 0);
        return (bytes, $"NotaCredito-{letra}-{r.NcPtoVta:D5}-{r.NcCbteNro:D8}.pdf");
    }

    /// <summary>2026-07-04 — PDF de la FACTURA AFIP de una reserva facturada (formato sobrio, con CAE + QR fiscal).
    /// Documento APARTE del comprobante de reserva (ese lleva el QR del repartidor + datos de logística).</summary>
    [HttpGet("{id:int}/factura-pdf")]
    public async Task<IActionResult> FacturaPdf(int id)
    {
        var r = await _db.AlqReservas
            .Include(x => x.ClienteNav)
            .Include(x => x.Items).ThenInclude(i => i.EquipoNav)
            .FirstOrDefaultAsync(x => x.Id == id);
        if (r is null) return NotFound(new { error = "Reserva no encontrada" });
        if (r.ArcaEstado != "autorizado" || string.IsNullOrEmpty(r.ArcaCae))
            return BadRequest(new { error = "Esta reserva todavía no está facturada." });
        var (bytes, filename) = await GenerarFacturaPdfBytesAsync(id);
        return File(bytes!, "application/pdf", filename);
    }

    /// <summary>2026-09-17: bytes del PDF de la FACTURA de la reserva (el mismo del botón de Reservas),
    /// para mandarla por el chat de WhatsApp con su propio botón. (null,"") si no existe o no está facturada.</summary>
    [NonAction]
    public async Task<(byte[]? bytes, string filename)> GenerarFacturaPdfBytesAsync(int id)
    {
        var r = await _db.AlqReservas
            .Include(x => x.ClienteNav)
            .Include(x => x.Items).ThenInclude(i => i.EquipoNav)
            .FirstOrDefaultAsync(x => x.Id == id);
        if (r is null || r.ArcaEstado != "autorizado" || string.IsNullOrEmpty(r.ArcaCae)) return (null, "");
        var bytes = BuildFacturaPdf(r, notaCredito: false);
        var letra = ArcaInvoicePdfService.LetraDelTipo(r.ArcaCbteTipoNum ?? 0);
        return (bytes, $"Factura-{letra}-{r.ArcaPtoVta:D5}-{r.ArcaCbteNro:D8}.pdf");
    }

    /// <summary>2026-09-17: domicilio fiscal del cliente con su localidad, para la factura
    /// ("Calle 123, Pilar"). Si la localidad ya está escrita en la dirección, no se repite.</summary>
    private static string? DomicilioFiscalConLocalidad(CafeCliente? cli)
    {
        var dir = cli?.Direccion?.Trim();
        if (string.IsNullOrWhiteSpace(dir)) return null;
        var loc = (!string.IsNullOrWhiteSpace(cli!.Localidad) ? cli.Localidad : cli.Ciudad)?.Trim();
        return !string.IsNullOrWhiteSpace(loc) && !dir.Contains(loc, StringComparison.OrdinalIgnoreCase)
            ? $"{dir}, {loc}"
            : dir;
    }

    /// <summary>Arma el PDF de factura AFIP (sobrio) a partir de la reserva facturada. Reutiliza
    /// el mismo generador que Café, pero SIN QR de repartidor ni datos de logística.</summary>
    private byte[] BuildFacturaPdf(AlqReserva r, bool notaCredito = false)
    {
        // Emisor: el CUIT con el que se facturó (o el del negocio como fallback).
        var cuitEmisor = "";
        var cuenta = r.ArcaWebserviceAccountId is > 0
            ? _db.ArcaWebserviceAccounts.FirstOrDefault(a => a.Id == r.ArcaWebserviceAccountId!.Value)
            : null;
        if (cuenta is not null) cuitEmisor = cuenta.Cuit;
        else cuitEmisor = _db.CafeSettings.Find(1)?.NegocioCuit ?? "";

        var ficha = _emisor.GetEntityByCuitAsync(cuitEmisor).GetAwaiter().GetResult();
        var emisor = new PdfEmisor
        {
            Cuit = ficha?.Cuit ?? new string((cuitEmisor ?? "").Where(char.IsDigit).ToArray()),
            RazonSocial = ficha?.RazonSocial ?? "—",
            CondicionIva = ficha?.CondicionIva ?? "Responsable Inscripto",
            Domicilio = ficha?.Domicilio,
            IIBBTipo = ficha?.IIBBTipo,
            IIBBNumero = ficha?.IIBBNumero,
            InicioActividades = ficha?.InicioActividades,
            LogoBytes = _emisor.TryGetLogoBytes(ficha?.LogoPath),
            Telefono = ficha?.Telefono, Telefono2 = ficha?.Telefono2,
            Email = ficha?.Email, Web = ficha?.Web, Web2 = ficha?.Web2,
            BancoNombre = ficha?.BancoNombre, BancoCbu = ficha?.BancoCbu, BancoAlias = ficha?.BancoAlias,
        };

        // La NOTA DE CREDITO usa sus propios datos fiscales (Nc*), pero los mismos renglones y el
        // mismo cliente: es el espejo de la factura que anula.
        int cbteTipoNum = notaCredito ? (r.NcCbteTipoNum ?? 0) : (r.ArcaCbteTipoNum ?? 0);
        var letra = ArcaInvoicePdfService.LetraDelTipo(cbteTipoNum);
        decimal neto = (notaCredito ? r.NcImpNeto : r.ArcaImpNeto) ?? r.MontoTotal;
        decimal ivaImporte = (notaCredito ? r.NcImpIVA : r.ArcaImpIVA) ?? 0m;
        decimal total = (notaCredito ? r.NcImpTotal : r.ArcaImpTotal) ?? r.MontoTotal;

        // En la NC dejamos impreso QUE comprobante anula (ademas del bloque CbtesAsoc que fue a ARCA).
        string? observaciones = null;
        if (notaCredito)
        {
            var letraOrig = ArcaInvoicePdfService.LetraDelTipo(r.ArcaCbteTipoNum ?? 0);
            observaciones = $"Anula Factura {letraOrig} {r.ArcaPtoVta:D5}-{r.ArcaCbteNro:D8}"
                          + (r.ArcaFecha.HasValue ? $" del {r.ArcaFecha.Value:dd/MM/yyyy}" : "")
                          + (string.IsNullOrWhiteSpace(r.NcMotivo) ? "" : $" · Motivo: {r.NcMotivo}");
        }

        var comp = new PdfComprobante
        {
            CbteTipoNro = cbteTipoNum,
            CbteTipoNombre = ArcaWsService.NombreCbte(cbteTipoNum),
            PtoVta = (notaCredito ? r.NcPtoVta : r.ArcaPtoVta) ?? 0,
            CbteNro = (notaCredito ? r.NcCbteNro : r.ArcaCbteNro) ?? 0,
            NumeroInterno = r.Numero,
            Fecha = ((notaCredito ? r.NcFecha : r.ArcaFecha) ?? DateTime.UtcNow.AddHours(-3)).ToString("yyyyMMdd"),
            Concepto = r.Concepto,
            ImpNeto = neto,
            ImpTotal = total,
            Cae = notaCredito ? r.NcCae : r.ArcaCae,
            CaeVto = (notaCredito ? r.NcCaeVto : r.ArcaCaeVto)?.ToString("yyyyMMdd") ?? "",
            CondicionPago = notaCredito ? null : r.FormaPago,
            Observaciones = observaciones,
            // 2026-09-17: la factura va SIN el recuadro "Domicilio de entrega" (ponía la calle fiscal sin
            // localidad y el sello PENDIENTE siempre). La entrega va en el papel de la reserva.
            OcultarBloqueEntrega = true,
            // FACTURA SOBRIA: sin QrRepartidorBytes ni datos de logística (esos van en el comprobante de reserva).
        };

        if (r.FacturaResumida)
        {
            // UN SOLO renglón: el resumen de equipos + el neto (el total va abajo).
            comp.Items.Add(new PdfItem
            {
                Descripcion = BuildResumen(r),
                Sku = null,
                Producto = BuildResumen(r),
                Formato = "",
                Cantidad = 1,
                PrecioUnitario = neto,
                AlicPct = letra == "C" ? 0m : 21m,
            });
        }
        else if (r.Items.Sum(i => i.Cantidad * i.PrecioUnitario) <= 0m && neto > 0m)
        {
            // Equipos sin precio: igual que en la emision, un renglon con el resumen y el importe.
            comp.Items.Add(new PdfItem
            {
                Descripcion = BuildResumen(r),
                Sku = null,
                Producto = BuildResumen(r),
                Formato = "",
                Cantidad = 1,
                PrecioUnitario = neto,
                AlicPct = letra == "C" ? 0m : 21m,
            });
        }
        else
        {
            // Renglones = equipos, prorrateados para sumar el neto que registró ARCA.
            decimal subtotalItems = r.Items.Sum(i => i.Cantidad * i.PrecioUnitario);
            decimal factor = subtotalItems > 0m ? neto / subtotalItems : 1m;
            foreach (var it in r.Items)
            {
                var pu = factor != 1m
                    ? Math.Round(it.PrecioUnitario * factor, 2, MidpointRounding.AwayFromZero)
                    : it.PrecioUnitario;
                comp.Items.Add(new PdfItem
                {
                    Descripcion = it.EquipoId.HasValue ? (it.EquipoNav?.Nombre ?? "Alquiler") : (it.Descripcion ?? "Alquiler"),
                    Sku = it.EquipoId.HasValue ? it.EquipoNav?.Sku : null,
                    Producto = it.EquipoId.HasValue ? (it.EquipoNav?.Nombre ?? "Alquiler") : (it.Descripcion ?? "Alquiler"),
                    Formato = "",
                    Cantidad = it.Cantidad,
                    PrecioUnitario = pu,
                    AlicPct = letra == "C" ? 0m : 21m,
                });
            }
        }
        if (letra is "A" or "B")
            comp.IvasDesglosados.Add(new PdfIvaDesglose { Pct = 21m, Importe = ivaImporte });

        var cuitCli = new string((r.ClienteNav?.Cuit ?? "").Where(char.IsDigit).ToArray());
        var receptor = new PdfReceptor
        {
            DocTipo = cuitCli.Length == 11 ? 80 : 99,
            DocNro = cuitCli.Length == 11 ? cuitCli : "0",
            Nombre = r.ClienteNav?.RazonSocial ?? r.ClienteNav?.Nombre ?? "Consumidor Final",
            Domicilio = DomicilioFiscalConLocalidad(r.ClienteNav),
            CondicionIvaId = r.CondicionIva switch { "RI" => 1, "EX" => 4, "MO" => 6, "CF" => 5, _ => 5 },
            CondicionVenta = r.FormaPago switch
            {
                "EFECTIVO" => "Efectivo",
                "TRANSFERENCIA" => "Transferencia",
                "MERCADOPAGO" => "Mercado Pago",
                "DEBITO" => "Débito",
                "CREDITO" => "Crédito",
                "CHEQUE" => "Cheque",
                _ => null
            },
        };

        return _arcaPdf.GenerarPdfBytes(emisor, comp, receptor, false);
    }

    /// <summary>Dado un set de reservas, devuelve el repartidor "dueño" actual de cada una
    /// (el del ultimo escaneo 'cargado' en Alq_QrEscaneos). Igual regla que ventas.</summary>
    /// <summary>Calcula, por reserva, el repartidor asignado para la ENTREGA (ultimo 'cargado')
    /// y el asignado para el RETIRO (ultimo 'cargado_retiro'). Son dos etapas independientes:
    /// cuando la reserva se entrega, el repartidor de entrega se desvincula y el retiro se asigna aparte. 2026-07-08</summary>
    private async Task<Dictionary<int, (int? EId, string? EN, int? RId, string? RN)>> CalcularAsignadosAsync(List<int> reservaIds)
    {
        var res = new Dictionary<int, (int?, string?, int?, string?)>();
        if (reservaIds.Count == 0) return res;
        var escaneos = await _db.AlqQrEscaneos
            .Where(e => reservaIds.Contains(e.ReservaId) && (e.Accion == "cargado" || e.Accion == "cargado_retiro"))
            .Select(e => new { e.ReservaId, e.RepartidorId, e.Accion, e.CreatedAt, e.Id })
            .ToListAsync();
        if (escaneos.Count == 0) return res;

        var repIds = escaneos.Select(e => e.RepartidorId).Distinct().ToList();
        var reps = await _db.CafeRepartidores.Where(r => repIds.Contains(r.Id))
            .ToDictionaryAsync(r => r.Id, r => r.Nombre);

        int? UltimoDueno(int reservaId, string accion) => escaneos
            .Where(e => e.ReservaId == reservaId && e.Accion == accion)
            .OrderByDescending(e => e.CreatedAt).ThenByDescending(e => e.Id)
            .Select(e => (int?)e.RepartidorId).FirstOrDefault();

        foreach (var rid in reservaIds.Distinct())
        {
            var eId = UltimoDueno(rid, "cargado");
            var rId = UltimoDueno(rid, "cargado_retiro");
            if (eId is null && rId is null) continue;
            string? en = eId.HasValue && reps.TryGetValue(eId.Value, out var n1) ? n1 : null;
            string? rn = rId.HasValue && reps.TryGetValue(rId.Value, out var n2) ? n2 : null;
            res[rid] = (eId, en, rId, rn);
        }
        return res;
    }

    /// <summary>2026-11-19: renglón de arriba de Reservas: el mes en curso (facturado hasta hoy +
    /// reservado hasta fin de mes) y el mes que viene (todo reservado). Mismo cálculo que la
    /// tarjeta Intereventos del Panorama.</summary>
    [HttpGet("resumen-meses")]
    public async Task<IActionResult> ResumenMeses([FromServices] Api.Services.PanoramaService panorama, CancellationToken ct)
    {
        var hoy = Api.Services.PanoramaService.AhoraAr().Date;
        var ini = new DateTime(hoy.Year, hoy.Month, 1);
        var sig = ini.AddMonths(1);
        var actual = await panorama.AlquilerDetalleAsync(ini, hoy.AddDays(1), sig, ct);
        var proximo = await panorama.AlquilerDetalleAsync(sig, sig.AddMonths(1), null, ct);
        return Ok(new
        {
            mesActual = new { anio = ini.Year, mes = ini.Month, detalle = actual },
            mesSiguiente = new { anio = sig.Year, mes = sig.Month, detalle = proximo }
        });
    }
}
