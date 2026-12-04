namespace Api.DTOs;

// ===== Equipos =====
public record AlqEquipoDto(
    int Id, string Sku, string Nombre, string? Categoria, string? Descripcion,
    int StockTotal, decimal PrecioDiario, decimal? PrecioReposicion,
    bool IsActive, DateTime CreatedAt, DateTime? UpdatedAt, int Orden);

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

// ===== Cotizaciones de alquiler (2026-08-31) =====
public record AlqCotizacionItemDto(int Id, int? EquipoId, string Nombre, int Cantidad, decimal PrecioUnitario);

public record AlqCotizacionDto(
    int Id, string Telefono, int? ClienteId, DateTime? FechaEvento,
    string? FleteZona, decimal FleteMonto, decimal Descuento, decimal Total,
    string? Texto, string? Operador, int? ReservaId, DateTime CreatedAt,
    List<AlqCotizacionItemDto> Items,
    // 2026-09-10: dias cobrados (1 = como venia). El flete NO se multiplica.
    int Dias,
    // 2026-09-10: el numero de la reserva en la que se convirtio ("A-0123"), para mostrarlo
    // en el historial del chat sin tener que ir a buscar la reserva.
    string? ReservaNumero = null,
    // 2026-10-20: a quién (calculadora). Nombre o teléfono, uno alcanza.
    string? Nombre = null);

public class CrearAlqCotizacionRequest
{
    public string Telefono { get; set; } = string.Empty;
    public string? Nombre { get; set; }
    public int? ClienteId { get; set; }
    public DateTime? FechaEvento { get; set; }
    public string? FleteZona { get; set; }
    public decimal FleteMonto { get; set; }
    public decimal Descuento { get; set; }
    public string? Texto { get; set; }
    public string? Operador { get; set; }
    /// <summary>2026-09-10: dias cobrados. 1 (o 0/vacio) = un solo dia, la cuenta de siempre.</summary>
    public int Dias { get; set; } = 1;
    public List<CrearAlqCotizacionItemRequest> Items { get; set; } = new();
}

public class CrearAlqCotizacionItemRequest
{
    public int? EquipoId { get; set; }
    public string Nombre { get; set; } = string.Empty;
    public int Cantidad { get; set; }
    public decimal PrecioUnitario { get; set; }
}

public class GuardarOrdenEquiposRequest
{
    /// <summary>Los ids en el orden final: el primero queda arriba de todo.</summary>
    public List<int> Ids { get; set; } = new();
}

// ===== Fletes por zona (2026-08-31) =====
public record AlqFleteDto(
    int Id, string Zona, decimal Precio, string? Notas,
    bool IsActive, DateTime CreatedAt, DateTime? UpdatedAt);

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

// ===== Clientes =====
public record AlqClienteDto(
    int Id, string Nombre, string? Empresa, string? DniCuit,
    string? Telefono, string? Telefono2, string? Email,
    string? DireccionDefault, string? Piso, string? Depto, string? Barrio, string? EntreCalles,
    string? Notas,
    bool IsActive, DateTime CreatedAt, DateTime? UpdatedAt);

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
// EquipoId null + EsLibre=true => item de "descripción libre" (texto). EquipoNombre trae la descripción.
public record AlqReservaItemDto(int Id, int? EquipoId, string EquipoSku, string EquipoNombre, int Cantidad, decimal PrecioUnitario, bool EsLibre = false,
    // 2026-09-10: si se multiplica por los dias cobrados (el flete no).
    bool MultiplicaPorDias = true,
    // 18/11/2026: cuántas ya volvieron (devolución parcial).
    int CantidadDevuelta = 0);

public record AlqReservaDto(
    int Id, string Numero,
    int ClienteId, string ClienteNombre, string? ClienteTelefono,
    DateTime FechaEntrega, DateTime FechaRetiro,
    string? HoraInicio, string? HoraFin,
    string? DireccionEvento,
    decimal MontoTotal, decimal Descuento, decimal Sena,
    string Estado, string? Notas,
    DateTime CreatedAt, DateTime? UpdatedAt,
    List<AlqReservaItemDto> Items,
    DateTime? FechaEvento = null,
    // Link de Google Maps del lugar del evento (propio de la reserva). 2026-07-02
    string? MapeoLink = null,
    // ===== QR + Repartidor (2026-06-26) =====
    string? PublicToken = null,
    decimal MontoCobrado = 0,
    int? EntregadoPorRepartidorId = null, string? EntregadoPorRepartidorNombre = null,
    DateTime? EntregadoAt = null, string? ComentarioEntrega = null,
    int? RetiradoPorRepartidorId = null, string? RetiradoPorRepartidorNombre = null,
    DateTime? RetiradoAt = null, string? ComentarioRetiro = null,
    // Repartidor asignado para la ENTREGA (ultimo 'cargado' en Alq_QrEscaneos), aunque no haya entregado todavia
    int? AsignadoARepartidorId = null, string? AsignadoARepartidorNombre = null,
    // Repartidor asignado para el RETIRO (ultimo 'cargado_retiro'). Se asigna aparte, una vez entregada. 2026-07-08
    int? AsignadoRetiroARepartidorId = null, string? AsignadoRetiroARepartidorNombre = null,
    // ===== ARCA — facturación de la reserva (2026-07-04) =====
    string TipoComprobante = "X",
    string CondicionIva = "CF",
    int Concepto = 2,
    string ArcaEstado = "no_aplica",
    string? ArcaCae = null,
    DateTime? ArcaCaeVto = null,
    int? ArcaPtoVta = null,
    int? ArcaWebserviceAccountId = null,
    int? ArcaCbteNro = null,
    int? ArcaCbteTipoNum = null,
    string? ArcaError = null,
    decimal? ArcaImpTotal = null,
    string? FormaPago = null,
    // 2026-07-06: factura en un solo renglón (resumen de equipos)
    bool FacturaResumida = false,
    string? ResumenDescripcion = null,
    // 2026-08-05: notas internas (uso interno, NO se imprimen)
    string? NotasInternas = null,
    // ===== Nota de credito que anula la factura (2026-08-27) =====
    string NcEstado = "no_aplica",
    string? NcCae = null,
    int? NcPtoVta = null,
    int? NcCbteNro = null,
    int? NcCbteTipoNum = null,
    decimal? NcImpTotal = null,
    DateTime? NcFecha = null,
    string? NcMotivo = null,
    string? NcError = null,
    // 2026-09-10: dias cobrados. 1 = un solo dia (todo lo anterior a esta fecha).
    int Dias = 1,
    // 2026-11-24: razón social del cliente (Oficina la muestra y busca por ella)
    string? ClienteRazonSocial = null,
    // 2026-12-04: horario y comentario de la entrega y del retiro
    string? HoraEntrega = null, string? HoraRetiro = null,
    string? NotaEntrega = null, string? NotaRetiro = null, string? NotaEvento = null,
    bool EntregaSinFecha = false, bool RetiroSinFecha = false);

public class CreateAlqReservaItemRequest
{
    /// <summary>Null cuando es un item de "descripción libre" (texto). Sino, el equipo del catálogo.</summary>
    public int? EquipoId { get; set; }
    /// <summary>Texto libre cuando EquipoId es null (ej: "Flete especial").</summary>
    public string? Descripcion { get; set; }
    public int Cantidad { get; set; }
    public decimal PrecioUnitario { get; set; }
    /// <summary>
    /// 2026-09-10: si este renglon se multiplica por los dias cobrados. Los equipos del catalogo si,
    /// los de texto libre (el tipico "Flete Moron") no. Default true; el front lo manda explicito.
    /// </summary>
    public bool MultiplicaPorDias { get; set; } = true;
}

public class CreateAlqReservaRequest
{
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
    /// <summary>Si viene con valor, se usa como total final (modo "importe a mano"). Si es null, se calcula sumando los items.</summary>
    public decimal? MontoTotalManual { get; set; }
    public string? Estado { get; set; }
    /// <summary>Observaciones que SÍ se imprimen en el comprobante.</summary>
    public string? Notas { get; set; }
    /// <summary>Notas internas: uso interno, NUNCA se imprimen. 2026-08-05.</summary>
    public string? NotasInternas { get; set; }
    /// <summary>Link de Google Maps del lugar del evento. Se guarda en la reserva.</summary>
    public string? MapeoLink { get; set; }
    /// <summary>Si es true, ademas guarda el link en la ficha del cliente (para futuras entregas).</summary>
    public bool GuardarMapeoEnCliente { get; set; }
    /// <summary>
    /// 2026-09-10: si la reserva nace de un PRESUPUESTO, su id viene aca. Al guardar, la
    /// cotizacion queda marcada con el ReservaId y ya no se puede volver a pasar a reserva
    /// (si no, quedaban dos reservas y el stock se comia dos veces).
    /// </summary>
    public int? CotizacionId { get; set; }
    /// <summary>2026-09-10: dias cobrados. Se hereda del presupuesto; 1 = la cuenta de siempre.</summary>
    public int Dias { get; set; } = 1;
    public List<CreateAlqReservaItemRequest> Items { get; set; } = new();
    // ===== ARCA — facturación (2026-07-04). Todos opcionales; si TipoComprobante="X" no se factura. =====
    public string? TipoComprobante { get; set; }
    public string? CondicionIva { get; set; }
    public int? Concepto { get; set; }
    /// <summary>Certificado/CUIT con el que se factura (multi-empresa). Null = default del negocio.</summary>
    public int? ArcaWebserviceAccountId { get; set; }
    public string? FormaPago { get; set; }
    /// <summary>2026-07-06: factura en un solo renglón (resumen de equipos + total).</summary>
    public bool FacturaResumida { get; set; }
    public string? ResumenDescripcion { get; set; }
}

public class UpdateAlqReservaRequest
{
    /// <summary>2026-09-10: dias cobrados. Null = no lo toques (compatibilidad con lo que ya andaba).</summary>
    public int? Dias { get; set; }
    public int? ClienteId { get; set; }
    public DateTime? FechaEntrega { get; set; }
    public DateTime? FechaRetiro { get; set; }
    public DateTime? FechaEvento { get; set; }
    public bool FechaEventoSet { get; set; }   // true si el form mandó explícitamente FechaEvento (permite limpiarla)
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
    /// <summary>Si viene con valor, se usa como total final (modo "importe a mano"). Si es null, se calcula sumando los items.</summary>
    public decimal? MontoTotalManual { get; set; }
    public string? Estado { get; set; }
    /// <summary>Observaciones que SÍ se imprimen en el comprobante.</summary>
    public string? Notas { get; set; }
    /// <summary>Notas internas: uso interno, NUNCA se imprimen. 2026-08-05.</summary>
    public string? NotasInternas { get; set; }
    /// <summary>Link de Google Maps del lugar del evento. Se guarda en la reserva.</summary>
    public string? MapeoLink { get; set; }
    /// <summary>Si es true, ademas guarda el link en la ficha del cliente (para futuras entregas).</summary>
    public bool GuardarMapeoEnCliente { get; set; }
    public List<CreateAlqReservaItemRequest>? Items { get; set; }
    // ===== ARCA — facturación (2026-07-04) =====
    public string? TipoComprobante { get; set; }
    public string? CondicionIva { get; set; }
    public int? Concepto { get; set; }
    public int? ArcaWebserviceAccountId { get; set; }
    public string? FormaPago { get; set; }
    /// <summary>2026-07-06: factura en un solo renglón (resumen de equipos + total).</summary>
    public bool FacturaResumida { get; set; }
    public string? ResumenDescripcion { get; set; }
}

// ===== Disponibilidad =====
public record AlqDisponibilidadDto(int EquipoId, string EquipoSku, string EquipoNombre, int StockTotal, int StockComprometido, int Disponible);

/// <summary>2026-11-03: una factura o nota de credito de alquiler, para mostrarla en el listado de Ventas
/// (tilde "Ver alquileres"). AnulaA = numero de la factura que anula esta NC; AnuladaPor = numero de la
/// NC que anulo esta factura.</summary>
public record AlqComprobanteListadoDto(
    int ReservaId, string ReservaNumero, string ClienteNombre, DateTime Fecha,
    string Clase, string TipoComprobante, int PtoVta, int CbteNro, decimal Total,
    string? AnulaA, string? AnuladaPor, string? Motivo,
    int? ClienteId = null, int CbteTipoNum = 0, bool EsVigente = false,
    DateTime? FechaEntrega = null, DateTime? FechaRetiro = null, decimal MontoReserva = 0,
    string? Observaciones = null, List<AlqComprobanteListadoItemDto>? Items = null);

/// <summary>2026-11-03: renglón de equipo para el cartelito (hover) del listado de Ventas.</summary>
public record AlqComprobanteListadoItemDto(string Nombre, int Cantidad, decimal PrecioUnitario);
