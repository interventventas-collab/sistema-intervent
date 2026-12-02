using System.Text.Json;
using Api.Data;
using Api.Models;
using Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Api.Controllers;

/// <summary>2026-12-02: Stock → "↩ Vuelven al depósito" (ver MeliDevolucionesService).
/// Todas las fechas salen en UTC (el front las pasa a hora AR con ToArTime).</summary>
[ApiController]
[Route("api/stock/devoluciones")]
[Authorize]
public class MeliDevolucionesController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly MeliDevolucionesService _svc;

    public MeliDevolucionesController(AppDbContext db, MeliDevolucionesService svc)
    {
        _db = db; _svc = svc;
    }

    public record DevolucionFilaDto(int Id, string Producto, int Cantidad, string? Comprador, DateTime VentaFecha,
        string Motivo, string EstadoTexto, bool Llego, bool Alerta, string Estado,
        int? CantidadOk, string? ConfirmadoPor, DateTime? ConfirmadoAt, string? Foto = null);
    public record DevolucionesResumenDto(int PorRecibir, int YaLlegaron, int Recibidos, int RotosNoVuelven);
    public record PasoDto(DateTime? Cuando, string Texto, bool Destacado, bool Pendiente);
    public record AdjuntoDto(string Nombre, string Url);
    public record MensajeDto(DateTime Cuando, string De, string Donde, string Texto, List<AdjuntoDto> Adjuntos);
    public record DevolucionDetalleDto(
        DevolucionFilaDto Fila, string? Sku, string? StockAhora, decimal UnitPrice, decimal Total, bool ProductoVinculado,
        long MeliOrderId, long? PackId, long? ClaimId, long? ReturnId, long? VueltaShipmentId, string? VueltaTracking,
        string? UrlVenta, string? Origen,
        string? ReasonTexto, string? Devuelve, string? Resolvio, string? QuienPaga, string? Plata,
        string AvisoTitulo, string? AvisoSub,
        List<PasoDto> Recorrido, List<MensajeDto> Mensajes, string? Nota, DateTime? SyncAt, string? SyncError);
    public record LlegoBienRequest(int CantidadOk, string? Nota);
    public record NotaRequest(string? Nota);

    private string Quien() => User?.Identity?.Name ?? User?.FindFirst("name")?.Value ?? "admin";
    private static DateTime ArAUtc(DateTime ar) => DateTime.SpecifyKind(ar.AddHours(3), DateTimeKind.Utc);
    private static string Ar(DateTime utc) => utc.AddHours(-3).ToString("dd/MM HH:mm");
    private static string ArDia(DateTime utc) => utc.AddHours(-3).ToString("dd/MM");

    [HttpGet("resumen")]
    public async Task<ActionResult<DevolucionesResumenDto>> Resumen(CancellationToken ct)
    {
        var q = _db.MeliDevoluciones.AsNoTracking();
        return new DevolucionesResumenDto(
            await q.CountAsync(d => d.Estado == "POR_RECIBIR", ct),
            await q.CountAsync(d => d.Estado == "POR_RECIBIR" && d.VueltaLlegoAt != null, ct),
            await q.CountAsync(d => d.Estado == "RECIBIDO", ct),
            await q.CountAsync(d => d.Estado == "ROTO" || d.Estado == "NO_VUELVE", ct));
    }

    /// <summary>estado = POR_RECIBIR | RECIBIDO | ROTOS (rotos + no vuelven)</summary>
    [HttpGet]
    public async Task<ActionResult<List<DevolucionFilaDto>>> Lista([FromQuery] string? estado, CancellationToken ct)
    {
        var q = _db.MeliDevoluciones.AsNoTracking();
        q = (estado ?? "POR_RECIBIR").ToUpperInvariant() switch
        {
            "RECIBIDO" => q.Where(d => d.Estado == "RECIBIDO"),
            "ROTOS" => q.Where(d => d.Estado == "ROTO" || d.Estado == "NO_VUELVE"),
            _ => q.Where(d => d.Estado == "POR_RECIBIR"),
        };
        var lista = await q.ToListAsync(ct);
        var fotos = await FotosAsync(lista.Select(d => d.ItemId), ct);
        var filas = lista.Select(d => Fila(d, fotos.GetValueOrDefault(d.ItemId))).ToList();
        // Primero las que ya llegaron (hay que revisarlas), después las alertas, después el resto por fecha.
        return filas.OrderByDescending(f => f.Llego).ThenByDescending(f => f.Alerta)
            .ThenByDescending(f => f.ConfirmadoAt ?? f.VentaFecha).ToList();
    }

    [HttpGet("{id:int}")]
    public async Task<ActionResult<DevolucionDetalleDto>> Detalle(int id, CancellationToken ct)
    {
        var d = await _db.MeliDevoluciones.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return NotFound();
        return await Armar(d, ct);
    }

    [HttpPost("{id:int}/actualizar")]
    public async Task<ActionResult<DevolucionDetalleDto>> Actualizar(int id, CancellationToken ct)
    {
        var r = await _svc.SincronizarAsync(id, ct);
        if (r == MeliDevolucionesService.SyncResultado.Limite)
            return BadRequest(new { error = "MeLi pidió esperar un momento. Probá de nuevo en un minuto." });
        return await Detalle(id, ct);
    }

    [HttpPost("{id:int}/llego-bien")]
    public async Task<ActionResult<DevolucionDetalleDto>> LlegoBien(int id, [FromBody] LlegoBienRequest req, CancellationToken ct)
    {
        var r = await _svc.LlegoBienAsync(id, req.CantidadOk, req.Nota, Quien(), ct);
        if (!r.Ok) return BadRequest(new { error = r.Error });
        return await Detalle(id, ct);
    }

    [HttpPost("{id:int}/roto")]
    public async Task<ActionResult<DevolucionDetalleDto>> Roto(int id, [FromBody] NotaRequest req, CancellationToken ct)
    {
        var r = await _svc.MarcarAsync(id, "ROTO", req.Nota, Quien(), ct);
        if (!r.Ok) return BadRequest(new { error = r.Error });
        return await Detalle(id, ct);
    }

    [HttpPost("{id:int}/no-vuelve")]
    public async Task<ActionResult<DevolucionDetalleDto>> NoVuelve(int id, [FromBody] NotaRequest req, CancellationToken ct)
    {
        var r = await _svc.MarcarAsync(id, "NO_VUELVE", req.Nota, Quien(), ct);
        if (!r.Ok) return BadRequest(new { error = r.Error });
        return await Detalle(id, ct);
    }

    [HttpPost("{id:int}/deshacer")]
    public async Task<ActionResult<DevolucionDetalleDto>> Deshacer(int id, CancellationToken ct)
    {
        var r = await _svc.DeshacerAsync(id, Quien(), ct);
        if (!r.Ok) return BadRequest(new { error = r.Error });
        return await Detalle(id, ct);
    }

    public record BuscarEtiquetaDto(bool Encontrada, int? Id, string? Estado, string Mensaje);

    /// <summary>2026-12-02: "📷 Escanear etiqueta". Recibe lo que leyó la cámara (QR o código de barras de la
    /// etiqueta del paquete que volvió, o un número tipeado) y busca la devolución por cualquiera de sus números:
    /// envío de vuelta, seguimiento, venta, pack, envío original, devolución o reclamo.</summary>
    [HttpGet("buscar")]
    public async Task<ActionResult<BuscarEtiquetaDto>> Buscar([FromQuery] string codigo, CancellationToken ct)
    {
        codigo = (codigo ?? "").Trim();
        if (codigo.Length == 0) return new BuscarEtiquetaDto(false, null, null, "No llegó ningún código.");

        var numeros = System.Text.RegularExpressions.Regex.Matches(codigo, "\\d{6,}")
            .Select(m => long.TryParse(m.Value, out var v) ? v : (long?)null)
            .Where(v => v.HasValue).Select(v => v!.Value).Distinct().ToList();
        // Seguimientos tipo "ZQNSLPJHUVLLBEUTR2EX7LBU4Y": letras y números, 20 o más.
        var palabras = System.Text.RegularExpressions.Regex.Matches(codigo.ToUpperInvariant(), "[A-Z0-9]{20,}")
            .Select(m => m.Value).Distinct().ToList();

        var q = _db.MeliDevoluciones.AsNoTracking();
        var encontradas = await q.Where(d =>
                (d.VueltaShipmentId != null && numeros.Contains(d.VueltaShipmentId.Value))
                || numeros.Contains(d.MeliOrderId)
                || (d.PackId != null && numeros.Contains(d.PackId.Value))
                || (d.ShippingId != null && numeros.Contains(d.ShippingId.Value))
                || (d.ReturnId != null && numeros.Contains(d.ReturnId.Value))
                || (d.ClaimId != null && numeros.Contains(d.ClaimId.Value))
                || (d.VueltaTracking != null && palabras.Contains(d.VueltaTracking)))
            .OrderByDescending(d => d.Estado == "POR_RECIBIR").ThenByDescending(d => d.VentaFecha)
            .Select(d => new { d.Id, d.Estado, d.ItemTitle })
            .ToListAsync(ct);

        if (encontradas.Count == 0)
        {
            var leido = codigo.Length > 120 ? codigo[..120] + "…" : codigo;
            return new BuscarEtiquetaDto(false, null, null, $"No encontré ninguna devolución con esa etiqueta. Leí: {leido}");
        }
        var e = encontradas[0];
        var msg = e.Estado == "POR_RECIBIR" ? $"Encontrada: {e.ItemTitle}" : $"Esta devolución ya estaba confirmada: {e.ItemTitle}";
        return new BuscarEtiquetaDto(true, e.Id, e.Estado, msg);
    }

    /// <summary>Foto o archivo que mandó el comprador o MeLi en un mensaje.</summary>
    [HttpGet("{id:int}/adjunto")]
    public async Task<IActionResult> Adjunto(int id, [FromQuery] string origen, [FromQuery] string archivo, CancellationToken ct)
    {
        var r = await _svc.BajarAdjuntoAsync(id, origen, archivo, ct);
        if (r is null) return NotFound();
        return File(r.Value.bytes, r.Value.tipo);
    }

    // ───────────────────────── armado de textos ─────────────────────────

    private static string MotivoCorto(MeliDevolucion d)
    {
        if (d.Origen == "NO_ENTREGADO") return "el correo no la pudo entregar";
        return d.ReasonId switch
        {
            "PDD9939" => "se arrepintió",
            _ when !string.IsNullOrWhiteSpace(d.ReasonTexto) => d.ReasonTexto!.Length > 60 ? d.ReasonTexto[..60] + "…" : d.ReasonTexto!,
            _ when d.ClaimId == null && d.SyncAt != null => "sin reclamo en MeLi",
            _ => "devolución",
        };
    }

    private static (string texto, bool llego, bool alerta) EstadoTexto(MeliDevolucion d)
    {
        var ahora = DateTime.UtcNow;
        switch (d.Estado)
        {
            case "RECIBIDO":
                return ($"Recibido {(d.ConfirmadoAt.HasValue ? Ar(d.ConfirmadoAt.Value) : "")} · {d.CantidadOk} de {d.Cantidad} bien · {d.ConfirmadoPor}", false, false);
            case "ROTO":
                return ($"Llegó roto · {d.ConfirmadoPor} {(d.ConfirmadoAt.HasValue ? Ar(d.ConfirmadoAt.Value) : "")}", false, false);
            case "NO_VUELVE":
                return ($"No vuelve · {d.ConfirmadoPor} {(d.ConfirmadoAt.HasValue ? Ar(d.ConfirmadoAt.Value) : "")}", false, false);
        }
        if (d.SyncAt == null) return ("Trayendo los datos de MeLi…", false, false);
        if (d.VueltaLlegoAt is DateTime llego)
            return ($"MeLi: llegó al depósito el {Ar(llego)} · falta confirmar", true, false);
        if (d.VueltaSalioAt is DateTime salio)
        {
            var dias = (int)(ahora - salio).TotalDays;
            if (dias >= 7) return ($"En camino hace {dias} días · reclamar a MeLi", false, true);
            return ($"En camino · salió el {ArDia(salio)}", false, false);
        }
        if (d.ReturnId != null) return ("El comprador todavía no la despachó", false, false);
        if (d.ClaimId != null && d.ConDevolucion == false)
            return ("MeLi le devolvió la plata sin pedir devolución · probablemente no vuelve", false, false);
        if (d.Origen == "NO_ENTREGADO") return ("El correo no la entregó · vuelve al remitente", false, false);
        return ("Sin datos de devolución en MeLi", false, false);
    }

    /// <summary>2026-12-02: foto de la publicación de MeLi (MeliItems.Thumbnail), en tamaño grande (-O).</summary>
    private async Task<Dictionary<string, string>> FotosAsync(IEnumerable<string> itemIds, CancellationToken ct)
    {
        var ids = itemIds.Distinct().ToList();
        if (ids.Count == 0) return new();
        var filas = await _db.MeliItems.AsNoTracking()
            .Where(m => ids.Contains(m.MeliItemId) && m.Thumbnail != null && m.Thumbnail != "")
            .Select(m => new { m.MeliItemId, m.Thumbnail })
            .ToListAsync(ct);
        return filas.GroupBy(f => f.MeliItemId)
            .ToDictionary(g => g.Key, g => FotoGrande(g.First().Thumbnail!));
    }

    private static string FotoGrande(string url)
    {
        url = url.Replace("http://", "https://");
        return System.Text.RegularExpressions.Regex.Replace(url, "-[A-Z]\\.(jpg|webp|png)$", "-O.jpg");
    }

    private static DevolucionFilaDto Fila(MeliDevolucion d, string? foto = null)
    {
        var (texto, llego, alerta) = EstadoTexto(d);
        return new DevolucionFilaDto(d.Id, d.ItemTitle ?? d.ItemId, d.Cantidad, d.BuyerNickname, ArAUtc(d.VentaFecha),
            MotivoCorto(d), texto, llego, alerta, d.Estado, d.CantidadOk, d.ConfirmadoPor, d.ConfirmadoAt, foto);
    }

    private async Task<DevolucionDetalleDto> Armar(MeliDevolucion d, CancellationToken ct)
    {
        // Producto del sistema: el que descontó stock por esta venta.
        var prefijo = $"Orden MeLi #{d.MeliOrderId} ";
        var prodId = await _db.StockMovimientos.AsNoTracking()
            .Where(m => m.TipoMov == "VENTA_MELI" && m.Comentario != null && m.Comentario.StartsWith(prefijo))
            .Select(m => (int?)m.ProductoId).FirstOrDefaultAsync(ct);
        string? sku = null, stock = null;
        if (prodId is int pid)
        {
            var p = await _db.CafeProductos.AsNoTracking().FirstOrDefaultAsync(x => x.Id == pid, ct);
            if (p != null)
            {
                sku = p.Sku;
                stock = string.Equals(p.Categoria, "CAFE", StringComparison.OrdinalIgnoreCase)
                    ? $"{p.StockGramos / 1000m:0.##} kg" : p.StockUnidades.ToString("N0");
            }
        }

        var fila = Fila(d, (await FotosAsync(new[] { d.ItemId }, ct)).GetValueOrDefault(d.ItemId));

        string? devuelve = d.CantidadReclamada.HasValue
            ? $"{d.CantidadReclamada} de {d.Cantidad} {(d.CantidadReclamada == 1 ? "unidad" : "unidades")}{(d.CantidadReclamada >= d.Cantidad ? " (devolución total)" : " (parcial)")}"
            : null;
        string? resolvio = d.ResueltoAt.HasValue
            ? $"{(d.ResueltoPor == "mediator" ? "MeLi" : d.ResueltoPor == "complainant" ? "El comprador" : d.ResueltoPor == "respondent" ? "Nosotros" : d.ResueltoPor ?? "MeLi")}, el {ArDia(d.ResueltoAt.Value)}"
              + (d.Resolucion switch
              {
                  "item_returned" => " · a favor del comprador (devolvió el producto)",
                  "refund" or "partial_refunded" => " · a favor del comprador (le devolvieron la plata)",
                  _ when !string.IsNullOrEmpty(d.Resolucion) => $" · {d.Resolucion}",
                  _ => "",
              })
            : (d.ClaimEstado == "opened" ? "Todavía abierto" : null);
        string? quienPaga = d.Cobertura switch
        {
            true => "MeLi cubre los costos · no somos responsables",
            false => "Sin cobertura de MeLi · puede haber costo para nosotros",
            _ => null,
        };
        string? plata = d.PlataEstado switch
        {
            "refunded" => "Devuelta al comprador",
            "retained" => "Retenida por MeLi hasta cerrar la devolución",
            "available" => "Liberada para nosotros",
            null => null,
            var x => x,
        };

        // Aviso de arriba
        string avisoTit, avisoSub;
        if (d.Estado == "RECIBIDO") { avisoTit = $"Recibido: {d.CantidadOk} de {d.Cantidad} llegaron bien."; avisoSub = $"Lo confirmó {d.ConfirmadoPor} el {(d.ConfirmadoAt.HasValue ? Ar(d.ConfirmadoAt.Value) : "")}" + (d.Nota != null ? $" · “{d.Nota}”" : ""); }
        else if (d.Estado == "ROTO") { avisoTit = "Llegó roto: no se sumó al stock."; avisoSub = $"Lo marcó {d.ConfirmadoPor} el {(d.ConfirmadoAt.HasValue ? Ar(d.ConfirmadoAt.Value) : "")}" + (d.Nota != null ? $" · “{d.Nota}”" : ""); }
        else if (d.Estado == "NO_VUELVE") { avisoTit = "No vuelve: el comprador se quedó con el producto."; avisoSub = $"Lo marcó {d.ConfirmadoPor} el {(d.ConfirmadoAt.HasValue ? Ar(d.ConfirmadoAt.Value) : "")}" + (d.Nota != null ? $" · “{d.Nota}”" : ""); }
        else if (d.VueltaLlegoAt is DateTime ll) { avisoTit = $"MeLi dice que llegó al depósito el {ArDia(ll)} a las {ll.AddHours(-3):HH:mm}."; avisoSub = "Falta que alguien lo revise y confirme."; }
        else { avisoTit = fila.EstadoTexto + "."; avisoSub = "Cuando llegue, revisalo y confirmá acá."; }

        // Recorrido
        var pasos = new List<PasoDto> { new(ArAUtc(d.VentaFecha), "Venta", false, false) };
        if (d.EntregadaCompradorAt.HasValue) pasos.Add(new(d.EntregadaCompradorAt, "Entregada al comprador", false, false));
        if (d.ReclamoAt.HasValue) pasos.Add(new(d.ReclamoAt, "El comprador abrió el reclamo" + (d.ReturnId != null ? " · MeLi generó la etiqueta de devolución" : ""), false, false));
        if (d.ResueltoAt.HasValue) pasos.Add(new(d.ResueltoAt, "MeLi resolvió el reclamo", false, false));
        if (d.VueltaSalioAt.HasValue) pasos.Add(new(d.VueltaSalioAt, d.Origen == "NO_ENTREGADO" ? "El correo no la pudo entregar" : "El paquete salió hacia nosotros", false, false));
        if (d.VueltaLlegoAt.HasValue) pasos.Add(new(d.VueltaLlegoAt, $"Entregado en {d.VueltaDestino ?? "el depósito"} (según MeLi)", true, false));
        if (d.ConfirmadoAt.HasValue)
            pasos.Add(new(d.ConfirmadoAt, d.Estado switch
            {
                "RECIBIDO" => $"{d.ConfirmadoPor} confirmó: llegaron bien {d.CantidadOk} de {d.Cantidad} (se sumaron al stock)",
                "ROTO" => $"{d.ConfirmadoPor} marcó: llegó roto",
                _ => $"{d.ConfirmadoPor} marcó: no vuelve",
            }, true, false));
        else pasos.Add(new(null, "Falta: alguien del depósito lo revisa y confirma", false, true));
        pasos = pasos.OrderBy(p => p.Pendiente).ThenBy(p => p.Cuando ?? DateTime.MaxValue).ToList();

        // Mensajes
        var guardados = string.IsNullOrEmpty(d.MensajesJson) ? new List<MeliDevolucionesService.MensajeGuardado>()
            : JsonSerializer.Deserialize<List<MeliDevolucionesService.MensajeGuardado>>(d.MensajesJson) ?? new();
        var mensajes = guardados.Select(m => new MensajeDto(m.Cuando, m.De, m.Donde == "reclamo" ? "en el reclamo" : "en la venta", m.Texto,
            m.Adjuntos.Select(a => new AdjuntoDto(a.Nombre ?? a.Archivo,
                $"api/stock/devoluciones/{d.Id}/adjunto?origen={m.Donde}&archivo={Uri.EscapeDataString(a.Archivo)}")).ToList())).ToList();

        var urlVenta = $"https://vendedores.mercadolibre.com.ar/ventas/{d.PackId ?? d.MeliOrderId}/detalle";

        return new DevolucionDetalleDto(fila, sku, stock, d.UnitPrice, d.UnitPrice * d.Cantidad, prodId != null,
            d.MeliOrderId, d.PackId, d.ClaimId, d.ReturnId, d.VueltaShipmentId, d.VueltaTracking, urlVenta,
            d.Origen == "NO_ENTREGADO" ? "El correo no la pudo entregar" : "Devolución del comprador",
            d.ReasonTexto, devuelve, resolvio, quienPaga, plata, avisoTit, avisoSub,
            pasos, mensajes, d.Nota, d.SyncAt, d.SyncError);
    }
}
