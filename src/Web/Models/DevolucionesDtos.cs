namespace Web.Models;

// 2026-12-02: "↩ Vuelven al depósito" (/stock/devoluciones): ventas de MeLi que vuelven
// (devolución del comprador o el correo no pudo entregar). Las fechas vienen en UTC → ToArTime().

public record DevolucionesResumenDto(int PorRecibir, int YaLlegaron, int Recibidos, int RotosNoVuelven);

public record DevolucionFilaDto(
    int Id, string Producto, int Cantidad, string? Comprador, DateTime VentaFecha, string Motivo,
    string EstadoTexto, bool Llego, bool Alerta, string Estado, int? CantidadOk,
    string? ConfirmadoPor, DateTime? ConfirmadoAt, string? Foto = null);

public record DevolucionPasoDto(DateTime? Cuando, string Texto, bool Destacado, bool Pendiente);

public record DevolucionAdjuntoDto(string Nombre, string Url);

public record DevolucionMensajeDto(DateTime Cuando, string De, string Donde, string Texto, List<DevolucionAdjuntoDto>? Adjuntos);

public record DevolucionDetalleDto(
    DevolucionFilaDto Fila, string? Sku, string? StockAhora, decimal UnitPrice, decimal Total, bool ProductoVinculado,
    long MeliOrderId, long? PackId, long? ClaimId, long? ReturnId, long? VueltaShipmentId, string? VueltaTracking,
    string? UrlVenta, string? Origen, string? ReasonTexto, string? Devuelve, string? Resolvio, string? QuienPaga,
    string? Plata, string AvisoTitulo, string? AvisoSub, List<DevolucionPasoDto>? Recorrido,
    List<DevolucionMensajeDto>? Mensajes, string? Nota, DateTime? SyncAt, string? SyncError);

/// <summary>2026-12-02: resultado de "📷 Escanear etiqueta".</summary>
public record BuscarEtiquetaDto(bool Encontrada, int? Id, string? Estado, string Mensaje);
