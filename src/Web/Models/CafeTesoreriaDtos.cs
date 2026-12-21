namespace Web.Models;

// ========== Cajas ==========
public class CafeCajaDto
{
    public int Id { get; set; }
    public string Nombre { get; set; } = "";
    public string Tipo { get; set; } = "EFECTIVO";
    public decimal SaldoInicial { get; set; }
    public int Orden { get; set; }
    public bool IsActive { get; set; } = true;
    public string? Notas { get; set; }
    public decimal SaldoActual { get; set; }
    /// <summary>2026-09-30: día del último arqueo. Una cobranza no se puede fechar antes.</summary>
    public DateTime? UltimoArqueo { get; set; }
    /// <summary>2026-10-06: caja "Dólares (efectivo)". Saldo y movimientos en USD: no se suma con los pesos.</summary>
    public bool EnDolares { get; set; }
    /// <summary>30/11/2026: sin la clave de Nitro los saldos vienen en 0 y esto en true.</summary>
    public bool Oculto { get; set; }
}

// Movimientos de caja: todo lo que mueve plata y NO es una cobranza (05/09/2026).
// El Importe viene con signo: negativo lo que sale, positivo lo que entra.
public class CafeCajaMovimientoDto
{
    public int Id { get; set; }
    public int CajaId { get; set; }
    public string CajaNombre { get; set; } = "";
    public DateTime Fecha { get; set; }
    public string Tipo { get; set; } = "SALIDA";
    public decimal Importe { get; set; }
    public string Motivo { get; set; } = "";
    public int? TransferenciaGrupoId { get; set; }
    public string? CargadoPor { get; set; }
    /// <summary>Anulado: sigue en la lista pero tachado, y el saldo no lo cuenta.</summary>
    public bool Anulado { get; set; }
    /// <summary>Hora real en que se cargo (UTC). La Fecha es solo el dia y se puede antedatar.</summary>
    public DateTime CreatedAt { get; set; }
    public string? AnuladoPor { get; set; }
}

public class CafeOkDto { public bool Ok { get; set; } }

// Resultado de un arqueo: qué decía el sistema y cuánto se corrigió.
public class CafeArqueoResultDto
{
    public bool Ok { get; set; }
    public bool SinCambios { get; set; }
    public decimal SaldoSistema { get; set; }
    public decimal Diferencia { get; set; }
}

public record CafeOtraDeudaDto(string Tipo, int Mes, decimal Debe);

// A quién se le puede redirigir una cobranza (05/09/2026).
public class CafeDestinatarioDto
{
    public int EmpleadoId { get; set; }
    public string Nombre { get; set; } = "";
    /// <summary>Si además cobra por entrega, hay que preguntar contra qué se imputa.</summary>
    public bool TieneViajes { get; set; }
    public int? ViajesEmpleadoId { get; set; }
    public decimal DeudaViajes { get; set; }
    public decimal DeudaSueldo { get; set; }
    /// <summary>19/12/2026: lo que se le debe además del sueldo (aguinaldo, horas extras…).</summary>
    public List<CafeOtraDeudaDto> OtrasDeudas { get; set; } = new();
}

// Aviso que manda el repartidor desde su celu (05/09/2026).
public class ViajesReporteDto
{
    public int Id { get; set; }
    public int EmpleadoId { get; set; }
    public string EmpleadoNombre { get; set; } = "";
    public string Texto { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public string Estado { get; set; } = "NUEVO";
    public string? Respuesta { get; set; }
    public DateTime? RespuestaAt { get; set; }
    // 19/10/2026: pedido de sumar una entrega (Tipo = "SUMA"). SumaAprobada null = esperando.
    public string? Tipo { get; set; }
    public DateTime? SumaFecha { get; set; }
    public string? SumaCliente { get; set; }
    public bool? SumaAprobada { get; set; }
}

// ========== Cheques ==========
public class CafeChequeDto
{
    public int Id { get; set; }
    public string Numero { get; set; } = "";
    public string Banco { get; set; } = "";
    public string? Emisor { get; set; }
    public int? ClienteOrigenId { get; set; }
    public string? ClienteOrigenNombre { get; set; }
    public decimal Importe { get; set; }
    public DateTime? FechaCobro { get; set; }
    public DateTime? FechaVencimiento { get; set; }
    public string Estado { get; set; } = "EN_CARTERA";
    public DateTime? FechaCambioEstado { get; set; }
    public string? Observaciones { get; set; }
    public int? CobranzaOrigenId { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class CreateChequeRequest
{
    public string Numero { get; set; } = "";
    /// <summary>FK al catalogo Cafe_Bancos (forma nueva). Si va vacio se usa Banco como fallback.</summary>
    public int? BancoId { get; set; }
    public string? Banco { get; set; }
    public string? Emisor { get; set; }
    public decimal Importe { get; set; }
    public DateTime? FechaCobro { get; set; }
    public DateTime? FechaVencimiento { get; set; }
    public int? ClienteOrigenId { get; set; }
    public string? Observaciones { get; set; }
}

// ========== Bancos (catalogo maestro) ==========
public class CafeBancoDto
{
    public int Id { get; set; }
    public string Nombre { get; set; } = "";
    public string? Alias { get; set; }
    public string? Cuit { get; set; }
    public bool IsActive { get; set; }
    public int SortOrder { get; set; }
    public int UsoEnCheques { get; set; }
    public int UsoEnEcheqs { get; set; }
    /// <summary>Lo que se muestra en dropdowns y tablas: Alias ?? Nombre.</summary>
    public string Display => string.IsNullOrWhiteSpace(Alias) ? Nombre : Alias!;
}

public class CreateBancoRequest
{
    public string Nombre { get; set; } = "";
    public string? Alias { get; set; }
    public string? Cuit { get; set; }
    public int? SortOrder { get; set; }
}

public class UpdateBancoRequest
{
    public string? Nombre { get; set; }
    public string? Alias { get; set; }
    public string? Cuit { get; set; }
    public bool? IsActive { get; set; }
    public int? SortOrder { get; set; }
}

// ========== Sincronizacion MeLi (publicaciones extendidas) ==========
public class SyncConfigDto
{
    public bool SyncStock { get; set; } = true;
    public bool SyncPrecio { get; set; }
    public decimal AjustePct { get; set; }
    public decimal AjusteFijo { get; set; }
    public string? AjusteRedondeo { get; set; }
    public DateTime? LastSyncAt { get; set; }
    /// <summary>2026-06-11: precio independiente (factor sobre PrecioOtro)</summary>
    public bool PrecioIndependiente { get; set; }
    public decimal? PrecioFactor { get; set; }
    public decimal? PrecioBaseRef { get; set; }
    public string? ListingType { get; set; }
    public string? InstallmentConfig { get; set; }
    public bool? FreeShipping { get; set; }
}

public class PublicacionExtendidaDto
{
    public string MeliItemId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Sku { get; set; } = "";
    public string? Thumbnail { get; set; }
    public string Status { get; set; } = "";
    public string? LogisticType { get; set; }
    public string CategoryId { get; set; } = "";
    public string ListingTypeId { get; set; } = "";
    public int CafeProductoId { get; set; }
    public string CafeProductoNombre { get; set; } = "";
    public string? CafeProductoMarca { get; set; }
    public decimal Costo { get; set; }
    public decimal IvaPct { get; set; }
    public decimal? PrecioBar { get; set; }
    public decimal? PrecioOtro { get; set; }
    public decimal? PrecioBarConIva { get; set; }
    public decimal? PrecioOtroConIva { get; set; }
    public decimal MargenSinComisDollar { get; set; }
    public decimal MargenSinComisPct { get; set; }
    public int StockSistema { get; set; }
    public int StockMeli { get; set; }
    public decimal PrecioMeli { get; set; }
    public decimal? PrecioMeliCalculado { get; set; }
    public decimal ComisionPct { get; set; }
    public decimal ComisionFija { get; set; }
    public decimal ComisionTotal { get; set; }
    public decimal NetoDeMeliConIva { get; set; }
    public decimal NetoDeMeliSinIva { get; set; }
    public decimal MargenRealConMeli { get; set; }
    public decimal MargenRealConMeliPct { get; set; }
    public decimal DiferenciaPrecio { get; set; }
    public decimal DiferenciaPrecioPct { get; set; }
    public SyncConfigDto Config { get; set; } = new();
    /// <summary>Si la fila es una variante (color/talle), Id en MeLi. Null = publicacion sin variantes.</summary>
    public string? VariationId { get; set; }
    /// <summary>Texto humano de la variante. Ej: "Negro / Luxury".</summary>
    public string? VariationAttributes { get; set; }
}

public class UpdateSyncConfigRequest
{
    public bool SyncStock { get; set; } = true;
    public bool SyncPrecio { get; set; }
    public decimal AjustePct { get; set; }
    public decimal AjusteFijo { get; set; }
    public string? AjusteRedondeo { get; set; }
}

public class UpdatePrecioResultDto
{
    public decimal NuevoPrecio { get; set; }
    public decimal ComisionTotal { get; set; }
    public decimal NetoConIva { get; set; }
    public decimal NetoSinIva { get; set; }
    // 2026-07-02: verificacion del objetivo cumplido despues del push.
    public decimal? ShippingCost { get; set; }
    public decimal? Costo { get; set; }
    public decimal? GananciaReal { get; set; }
    public decimal? MargenRealPct { get; set; }
    public decimal? ObjetivoPct { get; set; }
    public bool? DentroDelUmbral { get; set; }
    public decimal? DesviacionPt { get; set; }
}

// ========== Cobranzas ==========
public class ComprobantePendienteDto
{
    public int VentaId { get; set; }
    public string Numero { get; set; } = "";
    public DateTime Fecha { get; set; }
    public decimal Total { get; set; }
    public decimal Pagado { get; set; }
    public decimal Saldo { get; set; }
    /// <summary>Solo se rellena cuando se agruparon varias sucursales por CUIT — sirve
    /// para mostrar de que sucursal viene cada comprobante.</summary>
    public int? ClienteId { get; set; }
    public string? ClienteNombre { get; set; }
    /// <summary>2026-06-16: tipo del comprobante (FA/FB/FC/NCA/NCB/NCC/X). Usado para detectar NCs.</summary>
    public string? TipoComprobante { get; set; }
    /// <summary>2026-06-16: numero oficial ARCA (PtoVta + CbteNro). Si set, mostramos abajo del numero interno.</summary>
    public int? ArcaPtoVta { get; set; }
    public int? ArcaCbteNro { get; set; }

    /// <summary>2026-08-27: si viene seteado, la linea es una RESERVA DE ALQUILER facturada
    /// (VentaId viene en 0), no una venta.</summary>
    public int? ReservaId { get; set; }

    public bool EsAlquiler => ReservaId is > 0;

    /// <summary>21/10/2026: ventas a CONSUMIDOR FINAL — quién compró (nombre · teléfono · dirección).</summary>
    public string? Quien { get; set; }

    /// <summary>Clave unica para el diccionario de imputaciones de la pantalla: la venta va con su
    /// Id y el alquiler con el Id de la reserva EN NEGATIVO, asi nunca se pisan entre si.</summary>
    public int Clave => EsAlquiler ? -ReservaId!.Value : VentaId;
}

public class SucursalMismoCuitDto
{
    public int Id { get; set; }
    public string Nombre { get; set; } = "";
    public string? Cuit { get; set; }
}

// ========== Cheques Banco (importacion desde Excel del banco) ==========
public class ChequeBancoDto
{
    public int Id { get; set; }
    public string IdBanco { get; set; } = "";
    public string Tipo { get; set; } = "";           // RECIBIDO | EMITIDO | ENDOSADO
    public string Numero { get; set; } = "";
    public string? Cmc7 { get; set; }
    public string? Clausula { get; set; }
    public string? BancoEmisor { get; set; }
    public DateTime? FechaEmision { get; set; }
    public DateTime? FechaPago { get; set; }
    public decimal Importe { get; set; }
    public string Estado { get; set; } = "";
    public string? Motivo { get; set; }
    public string? CuentaLibradora { get; set; }
    public string? CbuDeposito { get; set; }
    public string? LibradorNombre { get; set; }
    public string? LibradorCuit { get; set; }
    public string? BeneficiarioActualNombre { get; set; }
    public string? BeneficiarioActualCuit { get; set; }
    public string? ContraparteNombre { get; set; }
    public string? ContraparteCuit { get; set; }
    public int CantidadEndosos { get; set; }
    public int CantidadCesiones { get; set; }
    public int CantidadAvales { get; set; }
    // Linkeo a cobranza (cuando el e-cheq se asocio)
    public int? CafeChequeId { get; set; }
    public int? CobranzaId { get; set; }
    public string? CobranzaNumero { get; set; }
}

public class SugerenciaClienteEcheqDto
{
    public int Id { get; set; }
    public string Nombre { get; set; } = "";
    public string? RazonSocial { get; set; }
    public string? Cuit { get; set; }
    public int? CodigoInterno { get; set; }
}

public class AsociarECheqRequest
{
    public int ClienteId { get; set; }
    public decimal Retenciones { get; set; }
    public string? Observaciones { get; set; }
    public List<ImputarComprobanteItem> Comprobantes { get; set; } = new();
}

public class ImputarComprobanteItem
{
    public int? VentaId { get; set; }
    public decimal Importe { get; set; }
    /// <summary>01/10/2026: si es un alquiler, va la reserva (y VentaId null).</summary>
    public int? ReservaId { get; set; }
}

public class ChequesResumenDto
{
    public int Cantidad { get; set; }
    public decimal Importe { get; set; }
}

public class ChequesBancoStatsDto
{
    public ChequesResumenDto EmitidosPorPagar { get; set; } = new();
    public ChequesResumenDto RecibidosDisponibles { get; set; } = new();
    public ChequesResumenDto EmitidosPagados { get; set; } = new();
    public ChequesResumenDto RecibidosUsados { get; set; } = new();
}

public class ImportChequeBancoResultDto
{
    public string Archivo { get; set; } = "";
    public string TipoDetectado { get; set; } = "";
    public int Nuevos { get; set; }
    public int Actualizados { get; set; }
    public int SinCambios { get; set; }
    public List<string> Errores { get; set; } = new();
}

// ========== Calendario Notas ==========
public class CalendarioNotaDto
{
    public int Id { get; set; }
    public DateTime Fecha { get; set; }
    public string Titulo { get; set; } = "";
    public string? Descripcion { get; set; }
    public decimal? Importe { get; set; }
    public string? Color { get; set; }
    public string? CreadoPor { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class CrearCalendarioNotaRequest
{
    public DateTime Fecha { get; set; }
    public string Titulo { get; set; } = "";
    public string? Descripcion { get; set; }
    public decimal? Importe { get; set; }
    public string? Color { get; set; }
    public string? CreadoPor { get; set; }
}

// ========== Extracto Bancario ==========
public class ExtractoMovimientoDto
{
    public int Id { get; set; }
    public DateTime Fecha { get; set; }
    public string? Descripcion { get; set; }
    public decimal Debitos { get; set; }
    public decimal Creditos { get; set; }
    public decimal Saldo { get; set; }
    public string? Concepto { get; set; }
    public string? ObservacionesCliente { get; set; }
    public string? LeyendaAdicional1 { get; set; }  // razon social
    public string? LeyendaAdicional2 { get; set; }  // CUIT
    public string? TipoMovimiento { get; set; }
    public int? VentaIdAsociada { get; set; }
    public string? VentaNumeroAsociada { get; set; }
    public string? AsociadoPor { get; set; }
    public DateTime? AsociadoAt { get; set; }
    // Sugerencia
    public int? ClienteSugeridoId { get; set; }
    public string? ClienteSugeridoNombre { get; set; }
    // 2026-06-19: si el mov esta asociado a una cobranza con imputaciones multiples,
    // ComprobantesAsociados trae los N numeros de venta y CobranzaNumeroAsociada el de la cobranza.
    public List<string>? ComprobantesAsociados { get; set; }
    public string? CobranzaNumeroAsociada { get; set; }
    // 2026-07-11: asociado a una venta pero sin cobranza vigente (proceso a medias).
    // VentaClienteId = cliente de la venta, para retomar la cobranza precargada.
    public bool SinCobranza { get; set; }
    public int? VentaClienteId { get; set; }
    // 2026-08-10: movimiento ignorado por carga manual.
    public DateTime? IgnoradoAt { get; set; }
    public string? IgnoradoPor { get; set; }
    public string? IgnoradoMotivo { get; set; }
}

/// <summary>13/11/2026: transferencia que salió del Galicia y todavía no dice qué pagó (pastilla Banco Galicia).</summary>
public class SalidaBancoDto
{
    public int Id { get; set; }
    public DateTime Fecha { get; set; }
    public decimal Importe { get; set; }
    public string? Nombre { get; set; }
    public string? Cuit { get; set; }
    public string? Descripcion { get; set; }
    public int? ProveedorId { get; set; }
    public string? ProveedorNombre { get; set; }
    public bool ConCuentaCorriente { get; set; }
}

public class SaldoBancoDto
{
    public decimal Saldo { get; set; }
    public DateTime UltimaFecha { get; set; }
    public int CantidadMovimientos { get; set; }
    public DateTime? UltimoImportadoAt { get; set; }
}

public class ImportExtractoResultDto
{
    public string Archivo { get; set; } = "";
    public int Nuevos { get; set; }
    public int SinCambios { get; set; }
    public List<string> Errores { get; set; } = new();
}

public class AsociarMovimientoRequest
{
    public int VentaId { get; set; }
    public string? Operador { get; set; }
}

public class MovimientoDisponibleDto
{
    public int Id { get; set; }
    public DateTime Fecha { get; set; }
    public string? Descripcion { get; set; }
    public decimal Importe { get; set; }
    public string? Concepto { get; set; }
    public int? VentaIdAsociada { get; set; }
    public string? VentaNumeroAsociada { get; set; }
    /// <summary>Quien mando la plata y su CUIT, segun el banco (21/12/2026).</summary>
    public string? NombreOrigen { get; set; }
    public string? CuitOrigen { get; set; }
}

public class MarcarMovimientosUsadosRequest
{
    public List<int> MovimientoIds { get; set; } = new();
    public int CobranzaId { get; set; }
}

// ========== Repartidores + Cobranzas pendientes (QR) ==========
public class RepartidorDto
{
    public int Id { get; set; }
    public string Nombre { get; set; } = "";
    public string? DniUltimos3 { get; set; }
    public bool IsActive { get; set; } = true;
    /// <summary>2026-06-05: token fijo para la URL /mis-pedidos/{PublicToken}</summary>
    public string? PublicToken { get; set; }
    /// <summary>2026-09-17: si esta prendido, su celu manda la ubicacion mientras reparte y se lo
    /// ve en el mapa con el boton "Por donde van". En el celu del repartidor no aparece nada.</summary>
    public bool SeguirUbicacion { get; set; }
    /// <summary>16/10/2026: en su link aparece "Comprobantes" (ver y compartir los ultimos 50).</summary>
    public bool VerComprobantes { get; set; }
    /// <summary>20/10/2026: qué más ve en la sección "Oficina" de su link, separado por coma
    /// (cobranzas, cheques, listas, stock, alquileres, banco). Null = nada.</summary>
    public string? Oficina { get; set; }
}

public class CrearRepartidorRequest
{
    public string Nombre { get; set; } = "";
    public string? DniUltimos3 { get; set; }
}

public class EditarRepartidorRequest
{
    public string Nombre { get; set; } = "";
    public string? DniUltimos3 { get; set; }
    public bool IsActive { get; set; } = true;
    public bool SeguirUbicacion { get; set; }
    public bool VerComprobantes { get; set; }
    /// <summary>20/10/2026: tildes de la sección Oficina. Null = no tocar lo guardado.</summary>
    public List<string>? Oficina { get; set; }
}

public class CobranzaPendienteDto
{
    public int Id { get; set; }
    public int VentaId { get; set; }
    public string VentaNumero { get; set; } = "";
    public int? ClienteId { get; set; }
    public string? ClienteNombre { get; set; }
    public decimal VentaTotal { get; set; }
    public int RepartidorId { get; set; }
    public string RepartidorNombre { get; set; } = "";
    public decimal Importe { get; set; }
    public bool MarcadoEntregado { get; set; }
    public string? Notas { get; set; }
    public string Estado { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    // 2026-06-10: true si la venta ya tenia 100% cobrado al momento (el repartidor cobro extra)
    public bool VentaYaCobrada { get; set; }
}

public class AprobarCobranzaPendienteRequest
{
    public string? Operador { get; set; }
    public int? CajaId { get; set; }
}

public class RechazarCobranzaPendienteRequest
{
    public string? Motivo { get; set; }
    public string? Operador { get; set; }
}

public class ArqueoItemDto
{
    public int VentaId { get; set; }
    public string VentaNumero { get; set; } = "";
    public string? ClienteNombre { get; set; }
    public decimal Importe { get; set; }
    public bool MarcadoEntregado { get; set; }
    public string Estado { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public bool EsAlquiler { get; set; }
}

public class ArqueoDto
{
    public int RepartidorId { get; set; }
    public string RepartidorNombre { get; set; } = "";
    public DateTime Fecha { get; set; }
    public decimal TotalPendiente { get; set; }
    public decimal TotalAprobado { get; set; }
    public int CantPendiente { get; set; }
    public int CantAprobado { get; set; }
    public List<ArqueoItemDto> Items { get; set; } = new();
}

// ========== Repartidor publico (mobile) ==========
public class RepartidorPublicItemDto
{
    public int Id { get; set; }
    public string Nombre { get; set; } = "";
}

public class InfoVentaPublicDto
{
    public int VentaId { get; set; }
    public string Numero { get; set; } = "";
    public DateTime Fecha { get; set; }
    public string? ClienteNombre { get; set; }
    public string? ClienteDireccion { get; set; }
    public string? ClienteLocalidad { get; set; }
    public string? ClienteCiudad { get; set; }
    public decimal TotalCobrable { get; set; }
    public decimal SaldoPendiente { get; set; }
    public bool YaEntregada { get; set; }
    public string? EntregadoPor { get; set; }
    public List<ItemSimplePublicDto> Items { get; set; } = new();
}

public class ItemSimplePublicDto
{
    public int Cantidad { get; set; }
    public string Nombre { get; set; } = "";
    public string Formato { get; set; } = "";
    public string? Molienda { get; set; }
    public bool EsDoyPack { get; set; }
    public bool EsEnvasePlateado { get; set; }
}

public class CobranzaListDto
{
    public int Id { get; set; }
    public string Numero { get; set; } = "";
    public DateTime Fecha { get; set; }
    public int ClienteId { get; set; }
    public string ClienteNombre { get; set; } = "";
    public decimal Total { get; set; }
    public decimal Retenciones { get; set; }
    public string Estado { get; set; } = "";
    // 2026-06-19: numeros de venta imputados (para chips en el listado).
    public List<string>? Comprobantes { get; set; }
    // 2026-06-22: datos enriquecidos para el listado tipo "ficha".
    public int? ClienteCodigo { get; set; }
    public string? ClienteFantasia { get; set; }
    public string? ClienteEntrega { get; set; }
    public string? FormaPago { get; set; }
    public string? FormaPagoDetalle { get; set; }
    /// <summary>23/09/2026: en un cobro redirigido, a quién fue la plata (ej "Walter Ignacion Carrizo · viajes").</summary>
    public string? RedirigidoA { get; set; }
    /// <summary>24/10/2026: el comentario que le escribieron a la redirigida (ej "GF", "a Nacho").</summary>
    public string? RedirigidoComentario { get; set; }
    /// <summary>01/10/2026: si el cheque de la cobranza se endoso, a quien y con que pago.</summary>
    public string? EndosadoA { get; set; }
    /// <summary>2026-10-06: lo cobrado que no es mercadería ("☕ Cuota de máquina: … · hoy le falta $X", "🎪 Alquiler RES-…").</summary>
    public List<string>? Aplicaciones { get; set; }
    /// <summary>2026-10-06: "MERCADERIA,ALQUILER,MAQUINA" (lo que haya), para el filtro "¿Qué se cobró?".</summary>
    public string? QueSeCobro { get; set; }
    // 2026-07-03: chips ricos + trazabilidad.
    public List<CobranzaComprobanteChip>? ComprobantesInfo { get; set; }
    public string? CargoPorNombre { get; set; }
    public string? RepartidorNombre { get; set; }
    public DateTime? RepartidorCobroAt { get; set; }
    public string? AproboPorNombre { get; set; }
    public DateTime? AproboAt { get; set; }
    /// <summary>30/11/2026: lo que entró a la caja de dólares, en USD, y a qué dólar se anotó.</summary>
    public decimal? TotalUsd { get; set; }
    public decimal? CotizacionUsd { get; set; }
    /// <summary>30/11/2026: toda la cobranza fue en dólares → se muestra en USD, no en pesos.</summary>
    public bool SoloDolares { get; set; }
    /// <summary>21/12/2026: cómo entró: QR | ALQUILER | REDI | BANCO | MANO, y su detalle en una línea.</summary>
    public string? Origen { get; set; }
    public string? OrigenDetalle { get; set; }
}

public class CobranzaComprobanteChip
{
    public string Numero { get; set; } = "";
    public string? TipoComprobante { get; set; }
    public int? ArcaPtoVta { get; set; }
    public int? ArcaCbteNro { get; set; }
}

public class CobranzaDetalleDto
{
    public int Id { get; set; }
    public string Numero { get; set; } = "";
    public DateTime Fecha { get; set; }
    public int ClienteId { get; set; }
    public string ClienteNombre { get; set; } = "";
    public decimal Total { get; set; }
    public decimal Retenciones { get; set; }
    public string Estado { get; set; } = "";
    public string? Operador { get; set; }
    public string? Observaciones { get; set; }
    public List<CobranzaComprobanteDto> Comprobantes { get; set; } = new();
    public List<CobranzaMedioDto> Medios { get; set; } = new();
}

public class CobranzaComprobanteDto
{
    public int Id { get; set; }
    public int? VentaId { get; set; }
    public string? VentaNumero { get; set; }
    public decimal Importe { get; set; }
    /// <summary>2026-10-06: alquiler o cuota de máquina. Ninguna de las dos es "a cuenta".</summary>
    public int? ReservaId { get; set; }
    public int? ComodatoId { get; set; }
    public decimal? ImporteUsd { get; set; }
    /// <summary>16/12/2026: pagó de más y nos lo quedamos (no le queda a favor).</summary>
    public bool NosLoQuedamos { get; set; }
}

/// <summary>16/12/2026: plata a favor de un cliente (ver CafeCobranzasController.AFavor).</summary>
public class AFavorDto
{
    public decimal Total { get; set; }
    public decimal ACuenta { get; set; }
    public DateTime? ACuentaDesde { get; set; }
    public List<int> VentasQueDescuentan { get; set; } = new();
    public decimal ParaVenta { get; set; }
}

public class DiferenciaCobranzaDto
{
    public int CobranzaId { get; set; }
    public string Numero { get; set; } = "";
    public DateTime Fecha { get; set; }
    public string Cliente { get; set; } = "";
    public decimal Importe { get; set; }
    public string? Operador { get; set; }
}

public class CobranzaMedioDto
{
    public int Id { get; set; }
    public int CajaId { get; set; }
    public string CajaNombre { get; set; } = "";
    public decimal Importe { get; set; }
    public string? Referencia { get; set; }
    public int? ChequeId { get; set; }
    /// <summary>2026-10-06: caja de dólares — USD que entraron y dólar del día (Importe va en pesos).</summary>
    public decimal? ImporteUsd { get; set; }
    public decimal? CotizacionUsd { get; set; }
}

/// <summary>2026-10-06: máquina financiada del cliente que todavía debe (para cobrar la cuota en Nueva cobranza).
/// Precio/Pagado/Saldo en la moneda de la máquina (Moneda = ARS | USD).</summary>
public class MaquinaPendienteDto
{
    public int ComodatoId { get; set; }
    public string Nombre { get; set; } = "";
    public string Moneda { get; set; } = "ARS";
    public decimal Precio { get; set; }
    public decimal Pagado { get; set; }
    public decimal Saldo { get; set; }
    public decimal? ValorCuota { get; set; }
    public bool EnDolares => Moneda == "USD";
}

/// <summary>25/11/2026: máquina financiada que debe, de cualquier cliente (botón Máquinas de Nueva cobranza).</summary>
public class MaquinaDeudorDto
{
    public int ClienteId { get; set; }
    public int ComodatoId { get; set; }
    public string Nombre { get; set; } = "";
    public string Moneda { get; set; } = "ARS";
    public decimal Saldo { get; set; }
    public decimal? ValorCuota { get; set; }
    public int? CuotasTotales { get; set; }
    public int? CuotaActual { get; set; }
    public bool EnDolares => Moneda == "USD";
}

// ========== Depositos + Stock por deposito ==========
public class CafeDepositoDto
{
    public int Id { get; set; }
    public string Nombre { get; set; } = "";
    public string? Direccion { get; set; }
    public string? Notas { get; set; }
    public bool IsDefault { get; set; }
    public bool IsActive { get; set; } = true;
    public int Orden { get; set; }
    public int CantidadProductos { get; set; }
    public decimal StockGramosTotal { get; set; }
    public int StockUnidadesTotal { get; set; }
}

public class StockProductoDto
{
    public int ProductoId { get; set; }
    public string Codigo { get; set; } = "";
    public string Nombre { get; set; } = "";
    public string Categoria { get; set; } = "";
    public decimal StockGramos { get; set; }
    public int StockUnidades { get; set; }
    /// <summary>2026-09-28: productos "shell" (caja + tapa): los códigos que lo componen, ej "(9234TR + 7045-TR)".</summary>
    public string? Composicion { get; set; }
    /// <summary>2026-09-28: los inactivos no se ofrecen en el buscador de Cargar stock.</summary>
    public bool IsActive { get; set; } = true;
}

// ========== Saldos por venta ==========
public class VentaSaldoDto
{
    public int VentaId { get; set; }
    public decimal Total { get; set; }
    public decimal Pagado { get; set; }
    public decimal Saldo { get; set; }
    /// <summary>09/10/2026: "Anulada con NC CAFE-…" / "Anula FC CAFE-…". Null si no hay vinculo.</summary>
    public string? VinculoNc { get; set; }
}

// ========== Pagos a proveedores ==========
public class PagoListDto
{
    public int Id { get; set; }
    public string Numero { get; set; } = "";
    public DateTime Fecha { get; set; }
    public int ProveedorId { get; set; }
    public string ProveedorNombre { get; set; } = "";
    public decimal Total { get; set; }
    public decimal Retenciones { get; set; }
    public string Estado { get; set; } = "";
    /// <summary>30/11/2026: de qué caja(s) salió la plata.</summary>
    public string? SaleDe { get; set; }
    /// <summary>30/11/2026: comprobantes adjuntos del pago.</summary>
    public List<PagoArchivoDto> Archivos { get; set; } = new();
}
public class PagoArchivoDto
{
    public int Id { get; set; }
    public int PagoId { get; set; }
    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "";
    public long FileSize { get; set; }
    public DateTime UploadedAt { get; set; }
    public string? UploadedBy { get; set; }
}

// ========== Estado de cuenta ==========
public class MovimientoCuentaDto
{
    public DateTime Fecha { get; set; }
    public string Tipo { get; set; } = "";
    public string Numero { get; set; } = "";
    public decimal Debe { get; set; }
    public decimal Haber { get; set; }
    public decimal SaldoAcumulado { get; set; }
    public string? Detalle { get; set; }
}

public class EstadoCuentaDto
{
    public int ClienteId { get; set; }
    public string ClienteNombre { get; set; } = "";
    public decimal Saldo { get; set; }
    public List<MovimientoCuentaDto> Movimientos { get; set; } = new();
}


// ─────────────────────────────────────────────────────────────────────────────
// 09/09/2026 — Proveedores que pueden recibir un COBRO REDIRIGIDO.
// Sólo los tildados en su ficha: hay 560 activos y una lista así sería un dedazo.
// ─────────────────────────────────────────────────────────────────────────────

public class CafeProveedorRedirDto
{
    public int Id { get; set; }
    public string Nombre { get; set; } = "";
    /// <summary>Positivo = le debemos. Negativo = le pagamos de más (o todavía no cargamos las compras).</summary>
    public decimal Saldo { get; set; }
    /// <summary>Cuántas facturas suyas están sin pagar. Si es 0, la cobranza va "a cuenta".</summary>
    public int FacturasPendientes { get; set; }
}

public class CafeFacturaProvDto
{
    public int Id { get; set; }
    /// <summary>17/09/2026: documento de la cuenta corriente ("AFIP:..." / "DEU:..."). Id ya no se usa.</summary>
    public string Clave { get; set; } = "";
    public string Numero { get; set; } = "";
    public DateTime Fecha { get; set; }
    public decimal Total { get; set; }
    public decimal Saldo { get; set; }
    public string? Comprobante { get; set; }
}

// ========== Cheques: vista unificada (2026-09-10) ==========
// Una sola lista con los cheques de las DOS tablas (cartera + banco), agrupados por la
// situacion en la que estan. Ver CafeChequesUnificadoController en la API.
public class ChequeUniDto
{
    public string Key { get; set; } = "";
    /// <summary>CARTERA (Cafe_Cheques) | BANCO (Cafe_ChequesBanco)</summary>
    public string Origen { get; set; } = "";
    public int Id { get; set; }
    public string Numero { get; set; } = "";
    public string Banco { get; set; } = "";
    public string? Emisor { get; set; }
    public int? ClienteId { get; set; }
    public string? ClienteNombre { get; set; }
    public decimal Importe { get; set; }
    public DateTime? Vence { get; set; }
    public string Vista { get; set; } = "";
    public string EstadoTexto { get; set; } = "";
    public bool PuedeImputar { get; set; }
    public bool PuedeDepositar { get; set; }
    public bool PuedeVentanilla { get; set; }
    public bool PuedeEndosar { get; set; }
    public bool PuedeRechazar { get; set; }
    public bool PuedeAcreditar { get; set; }
    /// <summary>Cuando no es null, este cheque esta cargado DOS VECES (por los dos caminos).</summary>
    public string? DuplicadoKey { get; set; }
    public int? DuplicadoCarteraId { get; set; }
    public int? DuplicadoBancoId { get; set; }
    public string? Observaciones { get; set; }
    /// <summary>2026-10-01: el banco ya lo muestra endosado a este (y aca sigue en mano, sin anotar).</summary>
    public string? BancoEndosadoA { get; set; }
    public int? BancoEndosadoProveedorId { get; set; }
    /// <summary>01/10/2026: columnas "Vino de" / "Fue a" / "Detalle".</summary>
    public bool EsPropio { get; set; }
    public string? VinoDe { get; set; }
    public string? VinoDeSub { get; set; }
    public string? FueA { get; set; }
    public string? FueASub { get; set; }
    public string? Detalle { get; set; }
}

public class ChequesUniConteosDto
{
    public int EnMano { get; set; }
    public int EnBanco { get; set; }
    public int Usados { get; set; }
    public int Rechazados { get; set; }
    public int APagar { get; set; }
    public int Duplicados { get; set; }
    public int EndososSinAnotar { get; set; }
    public decimal EndososSinAnotarImporte { get; set; }
    public int Todos { get; set; }
}

public class ChequesUniResumenDto
{
    public int Cantidad { get; set; }
    public decimal Importe { get; set; }
    public DateTime? PrimerVencimiento { get; set; }
}

public class ChequesUnificadoResponse
{
    public ChequesUniConteosDto Conteos { get; set; } = new();
    public ChequesUniResumenDto Resumen { get; set; } = new();
    public List<ChequeUniDto> Filas { get; set; } = new();
    public ChequesUniCabeceraDto Cabecera { get; set; } = new();
    public List<ChequesUniVtoDiaDto> Proximos { get; set; } = new();
}

public class ChequesUniCabeceraDto
{
    public int EnManoCant { get; set; }
    public decimal EnManoImporte { get; set; }
    public decimal VenceSemanaImporte { get; set; }
    public int APagarCant { get; set; }
    public decimal APagarImporte { get; set; }
}

public class ChequesUniVtoDiaDto
{
    public DateTime Fecha { get; set; }
    public decimal Entra { get; set; }
    public decimal Pago { get; set; }
}
