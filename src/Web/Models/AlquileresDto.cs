namespace Web.Models;

public class AlqEquipoDto
{
    public int Id { get; set; }
    public string Sku { get; set; } = string.Empty;
    public string Nombre { get; set; } = string.Empty;
    public string? Categoria { get; set; }
    public string? Descripcion { get; set; }
    public int StockTotal { get; set; }
    public decimal PrecioDiario { get; set; }
    public decimal? PrecioReposicion { get; set; }
    public bool IsActive { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public int Orden { get; set; }
}

public class CreateAlqEquipoRequest
{
    public string? Sku { get; set; }
    public string Nombre { get; set; } = string.Empty;
    public string? Categoria { get; set; }
    public string? Descripcion { get; set; }
    public int StockTotal { get; set; }
    public decimal PrecioDiario { get; set; }
    public decimal? PrecioReposicion { get; set; }
}

public class UpdateAlqEquipoRequest
{
    public string? Sku { get; set; }
    public string? Nombre { get; set; }
    public string? Categoria { get; set; }
    public string? Descripcion { get; set; }
    public int? StockTotal { get; set; }
    public decimal? PrecioDiario { get; set; }
    public decimal? PrecioReposicion { get; set; }
    public bool? IsActive { get; set; }
    public int? Orden { get; set; }
}

public class AlqClienteDto
{
    public int Id { get; set; }
    public string Nombre { get; set; } = string.Empty;
    public string? Empresa { get; set; }
    public string? DniCuit { get; set; }
    public string? Telefono { get; set; }
    public string? Telefono2 { get; set; }
    public string? Email { get; set; }
    public string? DireccionDefault { get; set; }
    public string? Piso { get; set; }
    public string? Depto { get; set; }
    public string? Barrio { get; set; }
    public string? EntreCalles { get; set; }
    public string? Notas { get; set; }
    public bool IsActive { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

public class CreateAlqClienteRequest
{
    public string Nombre { get; set; } = string.Empty;
    public string? Empresa { get; set; }
    public string? DniCuit { get; set; }
    public string? Telefono { get; set; }
    public string? Telefono2 { get; set; }
    public string? Email { get; set; }
    public string? DireccionDefault { get; set; }
    public string? Piso { get; set; }
    public string? Depto { get; set; }
    public string? Barrio { get; set; }
    public string? EntreCalles { get; set; }
    public string? Notas { get; set; }
}

public class UpdateAlqClienteRequest
{
    public string? Nombre { get; set; }
    public string? Empresa { get; set; }
    public string? DniCuit { get; set; }
    public string? Telefono { get; set; }
    public string? Telefono2 { get; set; }
    public string? Email { get; set; }
    public string? DireccionDefault { get; set; }
    public string? Piso { get; set; }
    public string? Depto { get; set; }
    public string? Barrio { get; set; }
    public string? EntreCalles { get; set; }
    public string? Notas { get; set; }
    public bool? IsActive { get; set; }
}

// ===== Reservas =====
public class AlqReservaItemDto
{
    public int Id { get; set; }
    public int? EquipoId { get; set; }
    public string EquipoSku { get; set; } = "";
    public string EquipoNombre { get; set; } = "";
    public int Cantidad { get; set; }
    public decimal PrecioUnitario { get; set; }
    /// <summary>true si es un item de "descripción libre" (texto, sin equipo del catálogo).</summary>
    public bool EsLibre { get; set; }
    /// <summary>2026-09-10: si se multiplica por los dias cobrados (el flete no).</summary>
    public bool MultiplicaPorDias { get; set; } = true;
    /// <summary>18/11/2026: cuántas ya volvieron (devolución parcial).</summary>
    public int CantidadDevuelta { get; set; }
    public int Falta => Math.Max(0, Cantidad - CantidadDevuelta);
}

public class AlqReservaDto
{
    public int Id { get; set; }
    public string Numero { get; set; } = "";
    public int ClienteId { get; set; }
    public string ClienteNombre { get; set; } = "";
    public string? ClienteTelefono { get; set; }
    public DateTime FechaEntrega { get; set; }
    public DateTime FechaRetiro { get; set; }
    public DateTime? FechaEvento { get; set; }
    public string? HoraInicio { get; set; }
    public string? HoraFin { get; set; }
    public string? HoraEntrega { get; set; }
    public string? HoraRetiro { get; set; }
    public string? NotaEntrega { get; set; }
    public string? NotaRetiro { get; set; }
    public string? NotaEvento { get; set; }
    public bool EntregaSinFecha { get; set; }
    public bool RetiroSinFecha { get; set; }
    public string? DireccionEvento { get; set; }
    public string? MapeoLink { get; set; }
    public decimal MontoTotal { get; set; }
    public decimal Descuento { get; set; }
    public decimal Sena { get; set; }
    public string Estado { get; set; } = "reservado";
    /// <summary>2026-09-10: dias cobrados.</summary>
    public int Dias { get; set; } = 1;
    // 2026-11-24: razón social del cliente (Oficina la muestra y busca por ella)
    public string? ClienteRazonSocial { get; set; }
    public string? Notas { get; set; }
    public string? NotasInternas { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public List<AlqReservaItemDto> Items { get; set; } = new();

    // ===== QR + Repartidor (2026-06-26) =====
    public string? PublicToken { get; set; }
    public decimal MontoCobrado { get; set; }
    public int? EntregadoPorRepartidorId { get; set; }
    public string? EntregadoPorRepartidorNombre { get; set; }
    public DateTime? EntregadoAt { get; set; }
    public string? ComentarioEntrega { get; set; }
    public int? RetiradoPorRepartidorId { get; set; }
    public string? RetiradoPorRepartidorNombre { get; set; }
    public DateTime? RetiradoAt { get; set; }
    public string? ComentarioRetiro { get; set; }
    public int? AsignadoARepartidorId { get; set; }
    public string? AsignadoARepartidorNombre { get; set; }
    // Repartidor asignado para el RETIRO (aparte de la entrega). 2026-07-08
    public int? AsignadoRetiroARepartidorId { get; set; }
    public string? AsignadoRetiroARepartidorNombre { get; set; }

    // ===== ARCA — facturación (2026-07-04) =====
    public string TipoComprobante { get; set; } = "X";
    public string CondicionIva { get; set; } = "CF";
    public int Concepto { get; set; } = 2;
    public string ArcaEstado { get; set; } = "no_aplica";
    public string? ArcaCae { get; set; }
    public DateTime? ArcaCaeVto { get; set; }
    public int? ArcaPtoVta { get; set; }
    public int? ArcaWebserviceAccountId { get; set; }
    public int? ArcaCbteNro { get; set; }
    public int? ArcaCbteTipoNum { get; set; }
    public string? ArcaError { get; set; }
    public decimal? ArcaImpTotal { get; set; }
    public string? FormaPago { get; set; }
    public bool FacturaResumida { get; set; }
    public string? ResumenDescripcion { get; set; }

    // ===== Nota de credito que anula la factura (2026-08-27) =====
    public string NcEstado { get; set; } = "no_aplica";
    public string? NcCae { get; set; }
    public int? NcPtoVta { get; set; }
    public int? NcCbteNro { get; set; }
    public int? NcCbteTipoNum { get; set; }
    public decimal? NcImpTotal { get; set; }
    public DateTime? NcFecha { get; set; }
    public string? NcMotivo { get; set; }
    public string? NcError { get; set; }
}

public class CreateAlqReservaItemRequest
{
    public int? EquipoId { get; set; }
    public string? Descripcion { get; set; }
    public int Cantidad { get; set; }
    public decimal PrecioUnitario { get; set; }
    /// <summary>2026-09-10: si este renglon se multiplica por los dias. El FLETE va en false.</summary>
    public bool MultiplicaPorDias { get; set; } = true;
}

public class CreateAlqReservaRequest
{
    /// <summary>2026-09-10: si la reserva nace de un PRESUPUESTO, su id va aca. La API marca esa
    /// cotizacion con el numero de reserva y ya no deja pasarla a reserva una segunda vez.</summary>
    public int? CotizacionId { get; set; }
    /// <summary>2026-09-10: dias cobrados, heredados del presupuesto.</summary>
    public int Dias { get; set; } = 1;
    public int ClienteId { get; set; }
    public DateTime FechaEntrega { get; set; }
    public DateTime FechaRetiro { get; set; }
    public DateTime? FechaEvento { get; set; }
    public string? HoraInicio { get; set; }
    public string? HoraFin { get; set; }
    public string? HoraEntrega { get; set; }
    public string? HoraRetiro { get; set; }
    public string? NotaEntrega { get; set; }
    public string? NotaRetiro { get; set; }
    public string? NotaEvento { get; set; }
    public bool EntregaSinFecha { get; set; }
    public bool RetiroSinFecha { get; set; }
    public string? DireccionEvento { get; set; }
    public decimal Descuento { get; set; }
    public decimal Sena { get; set; }
    public decimal? MontoTotalManual { get; set; }
    public string? Estado { get; set; }
    public string? Notas { get; set; }
    public string? NotasInternas { get; set; }
    public string? MapeoLink { get; set; }
    public bool GuardarMapeoEnCliente { get; set; }
    public List<CreateAlqReservaItemRequest> Items { get; set; } = new();
    // ===== ARCA — facturación (2026-07-04) =====
    public string? TipoComprobante { get; set; }
    public string? CondicionIva { get; set; }
    public int? Concepto { get; set; }
    public int? ArcaWebserviceAccountId { get; set; }
    public string? FormaPago { get; set; }
    public bool FacturaResumida { get; set; }
    public string? ResumenDescripcion { get; set; }
}

// ===== Resumen dashboard (2026-06-26) =====
public record AlqProximoDto(int Id, string Numero, string ClienteNombre, DateTime Fecha, string Tipo);
public class AlqDashboardResumen
{
    public int EnCalle { get; set; }
    public decimal MontoEnCalle { get; set; }
    public decimal SaldoACobrar { get; set; }
    public int ARetirarHoy { get; set; }
    public int Vencidos { get; set; }
    public int EntregasHoy { get; set; }
    public int RetirosHoy { get; set; }
    public List<AlqProximoDto> Proximos { get; set; } = new();
}

// ===== Repartidor / Cobranzas pendientes (2026-06-26) =====
public record AlqCobranzaPendienteDto(
    int Id, int ReservaId, string ReservaNumero, string ClienteNombre,
    int RepartidorId, string RepartidorNombre,
    decimal Importe, string Tipo, bool MarcadoEntregado, bool MarcadoRetirado,
    string? Notas, string Estado, string? RechazadaMotivo,
    DateTime CreatedAt, decimal ReservaSaldo,
    int? ClienteId = null, int? CobranzaCreadaId = null);

public class UpdateAlqReservaRequest
{
    /// <summary>2026-09-10: dias cobrados. Null = no lo toques.</summary>
    public int? Dias { get; set; }
    public int? ClienteId { get; set; }
    public DateTime? FechaEntrega { get; set; }
    public DateTime? FechaRetiro { get; set; }
    public DateTime? FechaEvento { get; set; }
    public bool FechaEventoSet { get; set; }
    public string? HoraInicio { get; set; }
    public string? HoraFin { get; set; }
    public string? HoraEntrega { get; set; }
    public string? HoraRetiro { get; set; }
    public string? NotaEntrega { get; set; }
    public string? NotaRetiro { get; set; }
    public string? NotaEvento { get; set; }
    public bool? EntregaSinFecha { get; set; }
    public bool? RetiroSinFecha { get; set; }
    public string? DireccionEvento { get; set; }
    public decimal? Descuento { get; set; }
    public decimal? Sena { get; set; }
    public decimal? MontoTotalManual { get; set; }
    public string? Estado { get; set; }
    public string? Notas { get; set; }
    public string? NotasInternas { get; set; }
    public string? MapeoLink { get; set; }
    public bool GuardarMapeoEnCliente { get; set; }
    public List<CreateAlqReservaItemRequest>? Items { get; set; }
    // ===== ARCA — facturación (2026-07-04) =====
    public string? TipoComprobante { get; set; }
    public string? CondicionIva { get; set; }
    public int? Concepto { get; set; }
    public int? ArcaWebserviceAccountId { get; set; }
    public string? FormaPago { get; set; }
    public bool FacturaResumida { get; set; }
    public string? ResumenDescripcion { get; set; }
}

public class AlqDisponibilidadDto
{
    public int EquipoId { get; set; }
    public string EquipoSku { get; set; } = "";
    public string EquipoNombre { get; set; } = "";
    public int StockTotal { get; set; }
    public int StockComprometido { get; set; }
    public int Disponible { get; set; }
}

public class AlqCondicionesDto
{
    public string Texto { get; set; } = "";
}

// ===== Fletes por zona (2026-08-31) =====
public class AlqFleteDto
{
    public int Id { get; set; }
    public string Zona { get; set; } = string.Empty;
    public decimal Precio { get; set; }
    public string? Notas { get; set; }
    public bool IsActive { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

public class CreateAlqFleteRequest
{
    public string Zona { get; set; } = string.Empty;
    public decimal Precio { get; set; }
    public string? Notas { get; set; }
}

public class UpdateAlqFleteRequest
{
    public string? Zona { get; set; }
    public decimal? Precio { get; set; }
    public string? Notas { get; set; }
    public bool? IsActive { get; set; }
}

// ===== Cotizaciones de alquiler (2026-08-31) =====
public class AlqCotizacionItemDto
{
    public int Id { get; set; }
    public int? EquipoId { get; set; }
    public string Nombre { get; set; } = string.Empty;
    public int Cantidad { get; set; }
    public decimal PrecioUnitario { get; set; }
}

public class AlqCotizacionDto
{
    public int Id { get; set; }
    public string Telefono { get; set; } = string.Empty;
    /// <summary>2026-10-20: a quién (calculadora). Nombre o teléfono, uno alcanza.</summary>
    public string? Nombre { get; set; }
    public int? ClienteId { get; set; }
    public DateTime? FechaEvento { get; set; }
    public string? FleteZona { get; set; }
    public decimal FleteMonto { get; set; }
    public decimal Descuento { get; set; }
    public decimal Total { get; set; }
    public string? Texto { get; set; }
    public string? Operador { get; set; }
    public int? ReservaId { get; set; }
    /// <summary>2026-09-10: dias cobrados. 1 = un solo dia (la cuenta de siempre).</summary>
    public int Dias { get; set; } = 1;
    /// <summary>2026-09-10: numero de la reserva en la que se convirtio ("A-0123"). Null = todavia
    /// no se paso a reserva (o la reserva se borro y el presupuesto volvio a quedar libre).</summary>
    public string? ReservaNumero { get; set; }
    public DateTime CreatedAt { get; set; }
    public List<AlqCotizacionItemDto> Items { get; set; } = new();
}

public class CrearAlqCotizacionRequest
{
    /// <summary>2026-09-10: dias cobrados. 1 = un solo dia.</summary>
    public int Dias { get; set; } = 1;
    public string Telefono { get; set; } = string.Empty;
    public string? Nombre { get; set; }
    public int? ClienteId { get; set; }
    public DateTime? FechaEvento { get; set; }
    public string? FleteZona { get; set; }
    public decimal FleteMonto { get; set; }
    public decimal Descuento { get; set; }
    public string? Texto { get; set; }
    public string? Operador { get; set; }
    public List<CrearAlqCotizacionItemRequest> Items { get; set; } = new();
}

public class CrearAlqCotizacionItemRequest
{
    public int? EquipoId { get; set; }
    public string Nombre { get; set; } = string.Empty;
    public int Cantidad { get; set; }
    public decimal PrecioUnitario { get; set; }
}

// ===== Texto fijo del presupuesto de alquiler (2026-09-01) =====
// Dos textos libres que el dueño escribe una vez y salen SIEMPRE: uno arriba del presupuesto
// y otro abajo del TOTAL (tipico: las condiciones de pago). Se editan en /alquileres/texto.
public class AlqPresupuestoTextoDto
{
    public string Encabezado { get; set; } = "";
    public string Pie { get; set; } = "";
}

/// <summary>2026-10-05: pagos de una reserva (cobranzas con recibo + seña vieja escrita a mano + cobros
/// del repartidor de antes del 14/09 que no tienen recibo).</summary>
public class AlqReservaPagoDto
{
    public int CobranzaId { get; set; }
    public string Numero { get; set; } = "";
    public DateTime Fecha { get; set; }
    public decimal Importe { get; set; }
    public string Medios { get; set; } = "";
}

public class AlqReservaPagosDto
{
    public decimal SenaAnterior { get; set; }
    public decimal CobradoSinRecibo { get; set; }
    public List<AlqReservaPagoDto> Pagos { get; set; } = new();
}

/// <summary>2026-11-03: factura o nota de crédito de alquiler para el listado de Ventas (tilde "Ver alquileres").</summary>
public class AlqComprobanteListadoDto
{
    public int ReservaId { get; set; }
    public string ReservaNumero { get; set; } = "";
    public string ClienteNombre { get; set; } = "";
    public DateTime Fecha { get; set; }
    public string Clase { get; set; } = "factura";
    public string TipoComprobante { get; set; } = "";
    public int PtoVta { get; set; }
    public int CbteNro { get; set; }
    public decimal Total { get; set; }
    public string? AnulaA { get; set; }
    public string? AnuladaPor { get; set; }
    public string? Motivo { get; set; }
    public int? ClienteId { get; set; }
    public int CbteTipoNum { get; set; }
    /// <summary>Es la factura que hoy vale para esa reserva (se puede cobrar o anular).</summary>
    public bool EsVigente { get; set; }
    public DateTime? FechaEntrega { get; set; }
    public DateTime? FechaRetiro { get; set; }
    /// <summary>Total de la reserva (neto, sin IVA).</summary>
    public decimal MontoReserva { get; set; }
    public string? Observaciones { get; set; }
    public List<AlqComprobanteListadoItemDto>? Items { get; set; }
}

public class AlqComprobanteListadoItemDto
{
    public string Nombre { get; set; } = "";
    public int Cantidad { get; set; }
    public decimal PrecioUnitario { get; set; }
}
