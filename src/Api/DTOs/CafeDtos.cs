namespace Api.DTOs;

// ===== Clientes =====
public record CafeClienteDto(
    int Id, string? Codigo, string Nombre, string? RazonSocial, string Tipo,
    string? Cuit, string? Telefono, string? Email,
    string? Direccion, string? Localidad, string? Ciudad, string? Cp,
    string? CondicionIvaDefault,
    string? DomicilioEntrega,
    string? Notas, string? ComentariosComprobante,
    bool IsActive, DateTime CreatedAt, DateTime? UpdatedAt,
    int? CodigoInterno = null, string? MapeoLink = null,
    decimal? MapeoLat = null, decimal? MapeoLng = null,
    bool TieneMiniImpresora = false,
    // 2026-06-22: si true, todas las ventas para este cliente piden firma al entregar.
    bool SolicitarFirmaEntrega = false,
    // 2026-07-01: teléfono 2 + entre calles (sirven para ventas y alquileres/eventos)
    string? Telefono2 = null, string? EntreCalles = null,
    // 2026-08-14: vínculo con un comprador de MercadoLibre (usuario de ML)
    long? MeliBuyerId = null, string? MeliNickname = null,
    // 2026-08-20: "mandarle SIEMPRE el comprobante" por cada canal. Prende el tilde solo
    // cuando elegís este cliente en una venta.
    bool EnviarSiempreEmail = false, bool EnviarSiempreWhatsapp = false,
    // 2026-08-31: localidad del domicilio de ENTREGA (la fiscal es `Localidad`).
    string? LocalidadEntrega = null,
    // 2026-10-16: comprobante de siempre (null / FACTURA / X / PRO).
    string? ComprobantePreferido = null,
    // 2026-10-28: CP y provincia de ENTREGA.
    string? CpEntrega = null, string? ProvinciaEntrega = null,
    // 2026-11-05: piso / depto del domicilio de entrega.
    string? PisoDeptoEntrega = null,
    // 2026-12-01: actividad del cliente, SOLO en el listado completo (GET /api/cafe/clientes).
    // Compras = comprobantes de venta emitidos (sin presupuestos ni notas de credito).
    // Alquileres = reservas de alquiler. OtrosMovimientos = tiene cobranzas o maquinas en comodato.
    // Sirve para mostrar "7 compras · ultima hace 6 dias" y para mandar al fondo del buscador a los
    // ~8.700 clientes de la migracion que nunca tuvieron nada.
    int Compras = 0, DateTime? UltimaCompra = null, int Alquileres = 0, bool OtrosMovimientos = false,
    // 2026-12-02: ¿la máquina en comodato/financiada sale en el comprobante? null = sí (default) · false = no.
    bool? MaquinasEnComprobante = null);

// 2026-07-29: Direcciones de entrega múltiples por cliente.
public record CafeDireccionDto(
    int Id, int ClienteId, string? Etiqueta, string Direccion,
    string? EntreCalles, string? Localidad, string? Ciudad, string? Cp, string? Telefono,
    string? MapeoLink, decimal? MapeoLat, decimal? MapeoLng,
    bool EsPrincipal, bool IsActive, string? NotasInternas = null);

public class CafeDireccionUpsertRequest
{
    public string? Etiqueta { get; set; }
    public string Direccion { get; set; } = string.Empty;
    public string? EntreCalles { get; set; }
    public string? NotasInternas { get; set; }
    public string? Localidad { get; set; }
    public string? Ciudad { get; set; }
    public string? Cp { get; set; }
    public string? Telefono { get; set; }
    public string? MapeoLink { get; set; }
    public bool EsPrincipal { get; set; }
}

/// <summary>2026-11-07: "Usar como principal". Lo que hoy figura como domicilio principal en la
/// ficha abierta (puede tener cambios sin guardar): pasa al domicilio alternativo, y el alternativo
/// pasa a ser el principal del cliente.</summary>
public class CafeHacerPrincipalRequest
{
    public string? Domicilio { get; set; }
    public string? PisoDepto { get; set; }
    public string? Localidad { get; set; }
    public string? Cp { get; set; }
    public string? Provincia { get; set; }
    public string? EntreCalles { get; set; }
    public string? MapeoLink { get; set; }
    public decimal? MapeoLat { get; set; }
    public decimal? MapeoLng { get; set; }
}

/// <summary>Cómo quedó el domicilio principal del cliente después del cambio (para la ficha).</summary>
public record CafeHacerPrincipalResponse(
    string? Domicilio, string? PisoDepto, string? Localidad, string? Cp, string? Provincia,
    string? EntreCalles, string? MapeoLink, decimal? MapeoLat, decimal? MapeoLng);

public class CreateCafeClienteRequest
{
    public string Nombre { get; set; } = string.Empty;
    public string? RazonSocial { get; set; }
    public string Tipo { get; set; } = "OTRO";
    public string? Cuit { get; set; }
    public string? Telefono { get; set; }
    public string? Telefono2 { get; set; }
    public string? Email { get; set; }
    public string? Direccion { get; set; }
    public string? EntreCalles { get; set; }
    public string? Localidad { get; set; }
    public string? Ciudad { get; set; }
    public string? Cp { get; set; }
    public string? CondicionIvaDefault { get; set; }
    public string? DomicilioEntrega { get; set; }
    public string? LocalidadEntrega { get; set; }
    public string? CpEntrega { get; set; }
    public string? ProvinciaEntrega { get; set; }
    public string? PisoDeptoEntrega { get; set; }
    public string? Notas { get; set; }
    public string? ComentariosComprobante { get; set; }
    /// <summary>Enlace de Google Maps cargado al crear el cliente. Si viene, intentamos
    /// extraer las coordenadas automáticamente en el backend.</summary>
    public string? MapeoLink { get; set; }
    /// <summary>Código interno (correlativo) pre-asignado en el frontend antes de guardar.
    /// Si viene, el backend lo valida: si está libre lo usa, si está tomado asigna el siguiente disponible.</summary>
    public int? CodigoInterno { get; set; }
    /// <summary>2026-08-20: tildes "mandarle siempre el comprobante" (uno por canal).</summary>
    public bool EnviarSiempreEmail { get; set; }
    public bool EnviarSiempreWhatsapp { get; set; }
    /// <summary>2026-10-16: comprobante de siempre (null / FACTURA / X / PRO).</summary>
    public string? ComprobantePreferido { get; set; }
    /// <summary>2026-08-14: si el cliente se dio de alta vinculándolo a un comprador de MercadoLibre,
    /// acá vienen el BuyerId y el nickname de ese usuario de ML.</summary>
    public long? MeliBuyerId { get; set; }
    public string? MeliNickname { get; set; }
}

public class UpdateCafeClienteRequest
{
    public string? Nombre { get; set; }
    public string? RazonSocial { get; set; }
    public string? Tipo { get; set; }
    public string? Cuit { get; set; }
    public string? Telefono { get; set; }
    public string? Telefono2 { get; set; }
    public string? Email { get; set; }
    public string? Direccion { get; set; }
    public string? EntreCalles { get; set; }
    public string? Localidad { get; set; }
    public string? Ciudad { get; set; }
    public string? Cp { get; set; }
    public string? CondicionIvaDefault { get; set; }
    public string? DomicilioEntrega { get; set; }
    public string? LocalidadEntrega { get; set; }
    public string? CpEntrega { get; set; }
    public string? ProvinciaEntrega { get; set; }
    public string? PisoDeptoEntrega { get; set; }
    public string? Notas { get; set; }
    public string? ComentariosComprobante { get; set; }
    public bool? IsActive { get; set; }
    public string? MapeoLink { get; set; }
    public bool ClearMapeoLink { get; set; }
    /// <summary>Si true, en /cafe/preparacion las cards de este cliente muestran botón mini impresora.</summary>
    public bool? TieneMiniImpresora { get; set; }
    /// <summary>2026-06-22: si true, todas las ventas nuevas de este cliente piden firma al entregar.</summary>
    public bool? SolicitarFirmaEntrega { get; set; }
    /// <summary>2026-08-20: tildes "mandarle siempre el comprobante" (uno por canal). Se pueden
    /// prender desde la ficha o desde la estrellita del panel de envío de la venta.</summary>
    public bool? EnviarSiempreEmail { get; set; }
    public bool? EnviarSiempreWhatsapp { get; set; }
    /// <summary>2026-10-16: comprobante de siempre. null = no tocar · "" = se elige cada vez ·
    /// "FACTURA" / "X" / "PRO".</summary>
    public string? ComprobantePreferido { get; set; }
    /// <summary>2026-12-02: ¿su máquina sale en el comprobante? null = no tocar · true / false.</summary>
    public bool? MaquinasEnComprobante { get; set; }
    /// <summary>2026-08-14: vincular (o revincular) este cliente con un comprador de MercadoLibre.
    /// Si viene MeliBuyerId, se guarda el vínculo. Si viene ClearMeliVinculo=true, se borra.</summary>
    public long? MeliBuyerId { get; set; }
    public string? MeliNickname { get; set; }
    public bool ClearMeliVinculo { get; set; }
}

// ===== Productos =====
// Convencion: Pvp1, Pvp2 se guardan SIN IVA. La UI calcula el con-IVA usando IvaPct.
public record CafeProductoDto(
    int Id, string? Sku, string? Barcode,
    string Nombre, string Categoria, string? Marca,
    int? MarcaId, string? MarcaNombre,
    decimal Costo, decimal? PrecioPorKg,
    decimal? Pvp1, decimal? Pvp2,
    decimal? BarPctSobreCosto, int? UxB,
    int? OemId, string? OemCodigo,
    decimal StockGramos, int StockUnidades,
    string? Notas, bool IsActive,
    decimal IvaPct,
    DateTime CreatedAt, DateTime? UpdatedAt,
    decimal? OemPvpConIva = null, decimal? OemIvaPct = null,
    // Modelo nuevo de precios para OTROS (null = no aplica / cae al modelo legacy):
    decimal? PrecioOtro = null, decimal? PrecioBar = null,
    // Precio del bulto completo (descuento por volumen, SOLO OTROS). Si cantidad >= UxB,
    // el sistema cobra (bultosCompletos × PrecioBulto + sueltas × PrecioBar/Otro).
    decimal? PrecioBulto = null, decimal? PrecioBultoOtro = null,
    // Precios FUTUROS (cambio programado de precios). Se cargan ahora pero se aplican recien
    // a partir de FechaAplicaPreciosFuturos.
    DateTime? FechaAplicaPreciosFuturos = null,
    decimal? PrecioPorKgFuturo = null,
    decimal? PrecioBarFuturo = null,
    decimal? PrecioOtroFuturo = null,
    decimal? PrecioBultoFuturo = null,
    decimal? PrecioBultoOtroFuturo = null,
    bool UsaPreciosFuturos = false,
    // 2026-05-22: Clone Contabilium
    bool IsVisibleEnVentas = true,
    string? ImportSource = null,
    // 2026-05-22: Packs prearmados (Pack x 100, etc.). Solo OTROS.
    List<CafeProductoPackDto>? Packs = null,
    // 2026-05-25: stock mínimo de reserva al pushear a MeLi (override por producto, null = global)
    int? StockMinimoMeLi = null,
    // 2026-09-02: stock ideal = cuánto queremos tener siempre en el depósito (para armar pedidos).
    // Null = no se controla. OJO: no confundir con StockMinimoMeLi, son dos números distintos.
    int? StockIdeal = null,
    // 2026-09-02: punto de pedido. Null = sin piso (dispara con el ideal).
    int? StockPiso = null,
    // 2026-06-01: para productos "shell" linkeados a publicaciones MeLi via componentes,
    // cantidad de cestos/combos armables a partir del stock real de los componentes (min).
    // Null si no aplica (productos físicos normales con stock propio).
    int? StockArmable = null,
    // 2026-06-02: desglose de stock por deposito (para mostrar 'X propio + Y Full' en la UI)
    // StockPropio = stock en deposito principal '9 de Abril'.
    // StockFull = stock en deposito 'Full MeLi'. Null si no esta en ese deposito.
    int? StockPropio = null,
    int? StockFull = null,
    // 2026-12-17: "∞" — MeLi ve siempre 100 y se puede vender sin tenerlo (lo consigue el proveedor).
    bool StockInfinito = false,
    // 2026-06-10: multiplicador del OEM. Precio efectivo = OemPvpConIva × MultiplicadorOem.
    // Necesario para mostrar el precio real en el catálogo cuando hay OEM linkeado.
    decimal? MultiplicadorOem = null,
    // 2026-06-10: si true, el producto NO tiene precio diferenciado para BAR — todos los
    // clientes (BAR y OTRO) pagan el PrecioOtro. Default false (comportamiento legacy).
    bool SinPrecioBar = false,
    // 2026-07-07: formato que sale PREDETERMINADO al cargar el producto en una venta
    // (null/"UNIT" = Suelto; "PACK_{N}" = un pack; "BULTO"; o CAFE "1KG"/"MEDIO"/"CUARTO").
    string? FormatoPorDefecto = null,
    // 2026-09-07: costo en DOLARES, solo referencia. No se usa para calcular margenes ni precios.
    // CostoUsdCotizacion = a cuanto estaba el dolar cuando se cargo el costo en pesos.
    decimal? CostoUsd = null,
    decimal? CostoUsdCotizacion = null,
    DateTime? CostoUsdFecha = null,
    // 2026-09-28: productos "shell" (tacho + tapa, caja + tapa): los códigos que lo componen, ej "(9234TR + 7045-TR)".
    string? Composicion = null,
    // 2026-09-29: café tercerizado (no suma a kilos vendidos) + precio propio de ½ y ¼ kg.
    bool Tercerizado = false,
    decimal? PrecioMedioKg = null,
    decimal? PrecioCuartoKg = null,
    // 2026-09-29: molienda y envase fijos (null = se eligen en la venta).
    string? MoliendaFija = null,
    string? EnvaseFijo = null,
    // 2026-11-18: medidas y peso (unidad y bulto) + encastrable. Todo opcional.
    decimal? UnidadAltoCm = null, decimal? UnidadAnchoCm = null, decimal? UnidadLargoCm = null, decimal? UnidadPesoG = null,
    decimal? BultoLargoCm = null, decimal? BultoAnchoCm = null, decimal? BultoAltoCm = null, decimal? BultoPesoKg = null,
    bool? Encastrable = null);

public record CafeProductoPackDto(
    int Id, int Cantidad, string Nombre, decimal? PrecioOverride,
    bool IsActive, int SortOrder, bool ConEstuche = false);

/// <summary>Item enviado por el frontend cuando edita los packs de un producto. Si Id viene
/// con valor, se actualiza el pack existente; si Id es null, se crea uno nuevo. Los packs que
/// existen en DB pero NO vienen en la lista se eliminan.</summary>
public class CafeProductoPackRequest
{
    public int? Id { get; set; }
    public int Cantidad { get; set; }
    public string Nombre { get; set; } = string.Empty;
    public decimal? PrecioOverride { get; set; }
    public int SortOrder { get; set; }
    /// <summary>2026-11-04: pack armado en estuche (ver CafeProductoPack.ConEstuche).</summary>
    public bool ConEstuche { get; set; }
}

public class CreateCafeProductoRequest
{
    public string? Sku { get; set; }
    public string? Barcode { get; set; }
    public string Nombre { get; set; } = string.Empty;
    public string Categoria { get; set; } = "CAFE";
    public string? Marca { get; set; }
    public int? MarcaId { get; set; }
    public decimal Costo { get; set; }
    public decimal? PrecioPorKg { get; set; }
    public decimal? Pvp1 { get; set; }
    public decimal? Pvp2 { get; set; }
    public decimal? BarPctSobreCosto { get; set; }
    public int? UxB { get; set; }
    public int? OemId { get; set; }
    public decimal? StockGramos { get; set; }
    public int? StockUnidades { get; set; }
    /// <summary>Override por producto: reserva interna que se le resta al stock al pushear a MeLi.
    /// Null = usar el global de AppSettings (default 1). 0 = sin reserva. N = reservar N unidades.</summary>
    public int? StockMinimoMeLi { get; set; }
    /// <summary>2026-09-02 — Stock ideal (cuánto queremos tener siempre). Null = no se controla.</summary>
    public int? StockIdeal { get; set; }
    /// <summary>2026-09-02 — Punto de pedido. Null = sin piso (dispara con el ideal).</summary>
    public int? StockPiso { get; set; }
    public string? Notas { get; set; }
    public decimal? IvaPct { get; set; }
    // Modelo nuevo de precios para OTROS:
    public decimal? PrecioOtro { get; set; }
    public decimal? PrecioBar { get; set; }
    // Precio del bulto completo (descuento por volumen, SOLO OTROS).
    public decimal? PrecioBulto { get; set; }
    public decimal? PrecioBultoOtro { get; set; }
    /// <summary>2026-06-10: si true, todos los clientes pagan PrecioOtro (sin diferenciar BAR).</summary>
    public bool SinPrecioBar { get; set; } = false;
    /// <summary>2026-09-29: solo CAFE. Tercerizado + precio propio de ½ y ¼ kg (null = se calcula).</summary>
    public bool Tercerizado { get; set; }
    public decimal? PrecioMedioKg { get; set; }
    public decimal? PrecioCuartoKg { get; set; }
    /// <summary>2026-09-29: molienda/envase fijos. Vacío = se eligen en la venta.</summary>
    public string? MoliendaFija { get; set; }
    public string? EnvaseFijo { get; set; }
    /// <summary>2026-11-18: medidas y peso (unidad y bulto) + encastrable. Todo opcional.</summary>
    public decimal? UnidadAltoCm { get; set; }
    public decimal? UnidadAnchoCm { get; set; }
    public decimal? UnidadLargoCm { get; set; }
    public decimal? UnidadPesoG { get; set; }
    public decimal? BultoLargoCm { get; set; }
    public decimal? BultoAnchoCm { get; set; }
    public decimal? BultoAltoCm { get; set; }
    public decimal? BultoPesoKg { get; set; }
    public bool? Encastrable { get; set; }
    /// <summary>2026-07-07: formato por defecto al vender (null/"UNIT" = Suelto). Solo OTROS.</summary>
    public string? FormatoPorDefecto { get; set; }
    /// <summary>Packs prearmados a crear junto con el producto. Opcional. Solo OTROS.</summary>
    public List<CafeProductoPackRequest>? Packs { get; set; }
    /// <summary>2026-09-07 — costo en dolares (referencia). Null = el producto se compra en pesos.</summary>
    public decimal? CostoUsd { get; set; }
    /// <summary>Cotizacion del dolar que la UI tenia a la vista al cargar. Si viene null y hay
    /// CostoUsd, la API la completa con el dolar BNA del momento.</summary>
    public decimal? CostoUsdCotizacion { get; set; }
}

// ===== Kits (productos compuestos / BOM) =====
public record CafeKitDto(
    int Id, string Sku, string Nombre, string? Descripcion,
    string Categoria, string? Marca, int? MarcaId, string? MarcaNombre,
    decimal? Pvp1, decimal? Pvp2, decimal IvaPct,
    string? Notas, bool IsActive,
    int StockVirtual, decimal CostoCalculado,
    List<CafeKitItemDto> Items,
    DateTime CreatedAt, DateTime? UpdatedAt);

public record CafeKitItemDto(
    int Id,
    int ProductoId,
    string? ProductoSku,
    string ProductoNombre,
    int ProductoStock,
    decimal Cantidad,
    int KitsPosibles); // floor(stock / cantidad) — cuantos kits permite armar este componente

public class CafeKitItemRequest
{
    public int? Id { get; set; }
    public int ProductoId { get; set; }
    public decimal Cantidad { get; set; } = 1m;
}

public class CreateCafeKitRequest
{
    public string Sku { get; set; } = "";
    public string Nombre { get; set; } = "";
    public string? Descripcion { get; set; }
    public string Categoria { get; set; } = "OTROS";
    public string? Marca { get; set; }
    public int? MarcaId { get; set; }
    public decimal? Pvp1 { get; set; }
    public decimal? Pvp2 { get; set; }
    public decimal? IvaPct { get; set; }
    public string? Notas { get; set; }
    public List<CafeKitItemRequest> Items { get; set; } = new();
}

public class UpdateCafeKitRequest
{
    public string? Sku { get; set; }
    public string? Nombre { get; set; }
    public string? Descripcion { get; set; }
    public string? Categoria { get; set; }
    public string? Marca { get; set; }
    public int? MarcaId { get; set; }
    public bool ClearMarcaId { get; set; }
    public decimal? Pvp1 { get; set; }
    public decimal? Pvp2 { get; set; }
    public decimal? IvaPct { get; set; }
    public string? Notas { get; set; }
    public bool? IsActive { get; set; }
    public List<CafeKitItemRequest>? Items { get; set; }
}

public record CafeHistorialPrecioDto(
    int Id,
    decimal? Pvp1Anterior, decimal? Pvp2Anterior, decimal? CostoAnterior, decimal? IvaPctAnterior,
    decimal? Pvp1Nuevo, decimal? Pvp2Nuevo, decimal? CostoNuevo, decimal? IvaPctNuevo,
    DateTime ChangedAt, string? ChangedBy, string? Motivo);

public class UpdateCafeProductoRequest
{
    public string? Sku { get; set; }
    public string? Barcode { get; set; }
    public string? Nombre { get; set; }
    public string? Categoria { get; set; }
    public string? Marca { get; set; }
    public int? MarcaId { get; set; }
    public bool ClearMarcaId { get; set; }
    public decimal? Costo { get; set; }
    public decimal? PrecioPorKg { get; set; }
    public decimal? Pvp1 { get; set; }
    public decimal? Pvp2 { get; set; }
    public decimal? BarPctSobreCosto { get; set; }
    public int? UxB { get; set; }
    public int? OemId { get; set; }
    public bool ClearBarPctSobreCosto { get; set; }   // marca explicita para vaciar
    public bool ClearUxB { get; set; }
    public bool ClearOemId { get; set; }
    public decimal? StockGramos { get; set; }
    public int? StockUnidades { get; set; }
    /// <summary>Override por producto: reserva interna que se le resta al stock al pushear a MeLi.
    /// Null = no cambiar. 0 explícito = sin reserva. ClearStockMinimoMeLi=true → poner null.</summary>
    public int? StockMinimoMeLi { get; set; }
    public bool ClearStockMinimoMeLi { get; set; }
    /// <summary>2026-09-02 — Stock ideal. Null = no cambiar. ClearStockIdeal=true → poner null.</summary>
    public int? StockIdeal { get; set; }
    public bool ClearStockIdeal { get; set; }
    public int? StockPiso { get; set; }
    public bool ClearStockPiso { get; set; }
    public string? Notas { get; set; }
    public bool? IsActive { get; set; }
    public decimal? IvaPct { get; set; }
    // Modelo nuevo de precios para OTROS:
    public decimal? PrecioOtro { get; set; }
    public decimal? PrecioBar { get; set; }
    public bool ClearPrecioOtro { get; set; }
    public bool ClearPrecioBar { get; set; }
    /// <summary>2026-06-10: flag "todos los clientes pagan PrecioOtro" — si null, no cambia.</summary>
    public bool? SinPrecioBar { get; set; }
    /// <summary>2026-09-29: solo CAFE. Null = no cambia. Clear* = volver al precio calculado.</summary>
    public bool? Tercerizado { get; set; }
    public decimal? PrecioMedioKg { get; set; }
    public decimal? PrecioCuartoKg { get; set; }
    /// <summary>2026-09-29: molienda/envase fijos. Vacío = se eligen en la venta.</summary>
    public string? MoliendaFija { get; set; }
    public string? EnvaseFijo { get; set; }
    /// <summary>2026-11-18: medidas y peso + encastrable. Si MedidasEnviadas=true se pisan los 9
    /// tal cual vienen (null = vacío). Si es false (otras pantallas que usan este update) no se tocan.</summary>
    public decimal? UnidadAltoCm { get; set; }
    public decimal? UnidadAnchoCm { get; set; }
    public decimal? UnidadLargoCm { get; set; }
    public decimal? UnidadPesoG { get; set; }
    public decimal? BultoLargoCm { get; set; }
    public decimal? BultoAnchoCm { get; set; }
    public decimal? BultoAltoCm { get; set; }
    public decimal? BultoPesoKg { get; set; }
    public bool? Encastrable { get; set; }
    public bool MedidasEnviadas { get; set; }
    public bool ClearPrecioMedioKg { get; set; }
    public bool ClearPrecioCuartoKg { get; set; }
    // Precio del bulto completo (descuento por volumen, SOLO OTROS).
    public decimal? PrecioBulto { get; set; }
    public decimal? PrecioBultoOtro { get; set; }
    public bool ClearPrecioBulto { get; set; }
    public bool ClearPrecioBultoOtro { get; set; }
    /// <summary>2026-07-07: formato por defecto al vender. Si ClearFormatoPorDefecto=true → null
    /// (Suelto). Si trae valor → se guarda ese. Si ambos vacios/null → no cambia.</summary>
    public string? FormatoPorDefecto { get; set; }
    public bool ClearFormatoPorDefecto { get; set; }

    /// <summary>2026-09-07 — costo en dolares (referencia). Null = no cambiar.
    /// ClearCostoUsd=true → borrar el costo en dolares (el producto vuelve a ser solo en pesos).</summary>
    public decimal? CostoUsd { get; set; }
    public bool ClearCostoUsd { get; set; }
    /// <summary>Cotizacion del dolar a la vista en la UI al momento de guardar. Si viene null
    /// y hay CostoUsd, la API la completa con el dolar BNA del momento.</summary>
    public decimal? CostoUsdCotizacion { get; set; }

    // Precios FUTUROS (cambio programado). Si vienen cargados, se guardan y se aplican
    // automaticamente cuando hoy >= FechaAplicaPreciosFuturos.
    public DateTime? FechaAplicaPreciosFuturos { get; set; }
    public bool ClearFechaAplicaPreciosFuturos { get; set; }
    public decimal? PrecioPorKgFuturo { get; set; }
    public bool ClearPrecioPorKgFuturo { get; set; }
    public decimal? PrecioBarFuturo { get; set; }
    public bool ClearPrecioBarFuturo { get; set; }
    public decimal? PrecioOtroFuturo { get; set; }
    public bool ClearPrecioOtroFuturo { get; set; }
    public decimal? PrecioBultoFuturo { get; set; }
    public bool ClearPrecioBultoFuturo { get; set; }
    public decimal? PrecioBultoOtroFuturo { get; set; }
    public bool ClearPrecioBultoOtroFuturo { get; set; }

    /// <summary>Packs prearmados del producto. Si es null, no se tocan los packs existentes.
    /// Si es una lista (incluso vacia), reemplaza la lista actual: items con Id se actualizan,
    /// items sin Id se crean, items que no aparezcan se borran.</summary>
    public List<CafeProductoPackRequest>? Packs { get; set; }
}

// ===== Settings =====
public record CafeSettingDto(
    decimal CostoFraccionamiento, decimal RedondeoMultiplo,
    decimal MargenOtrosBarPct, decimal MargenOtrosNoBarPct,
    string? NegocioNombre, string? NegocioTelefono, string? NegocioWhatsappNumero,
    string? NegocioDireccion, string? NegocioCuit,
    string? NegocioEmail, string? NegocioWeb, string? NegocioLogoUrl,
    string? WhatsappMensajeTemplate, string? WhatsappMensajeClienteTemplate,
    string? NegocioRazonSocial, string? NegocioCondicionIva,
    string? NegocioIngresosBrutos, DateTime? NegocioInicioActividad,
    string? NegocioLocalidad, string? NegocioCp,
    DateTime? UpdatedAt,
    string? ListaPreciosHeaderImageUrl = null,
    string? NegocioTelefono2 = null,
    string? NegocioWeb2 = null,
    decimal? CostoFraccionamientoFuturo = null,
    DateTime? FechaAplicaFraccionamientoFuturo = null);

public class UpdateCafeSettingRequest
{
    public decimal? CostoFraccionamiento { get; set; }
    public decimal? RedondeoMultiplo { get; set; }
    public decimal? MargenOtrosBarPct { get; set; }
    public decimal? MargenOtrosNoBarPct { get; set; }
    public string? NegocioNombre { get; set; }
    public string? NegocioTelefono { get; set; }
    public string? NegocioWhatsappNumero { get; set; }
    public string? NegocioDireccion { get; set; }
    public string? NegocioCuit { get; set; }
    public string? NegocioEmail { get; set; }
    public string? NegocioWeb { get; set; }
    public string? NegocioLogoUrl { get; set; }
    public string? WhatsappMensajeTemplate { get; set; }
    public string? WhatsappMensajeClienteTemplate { get; set; }
    public string? NegocioRazonSocial { get; set; }
    public string? NegocioCondicionIva { get; set; }
    public string? NegocioIngresosBrutos { get; set; }
    public DateTime? NegocioInicioActividad { get; set; }
    public string? NegocioLocalidad { get; set; }
    public string? NegocioCp { get; set; }
    public string? ListaPreciosHeaderImageUrl { get; set; }
    public string? NegocioTelefono2 { get; set; }
    public string? NegocioWeb2 { get; set; }
}

// ===== Ventas =====
public record CafeVentaItemDto(
    int Id, int? ProductoId, string ProductoNombre, string Categoria,
    string Formato, int Cantidad,
    decimal PrecioUnitario, decimal CostoUnitario, decimal Subtotal,
    decimal GramosDescontados,
    string? Molienda, bool EsDoyPack,
    decimal DescuentoPct,
    bool EsConceptoLibre = false,
    bool EsEnvasePlateado = false,
    // 2026-06-08: items que vinieron del mismo combo (mismo ComboOrigenId)
    // se agrupan en una sola línea en el PDF/factura. ComboOrigenNombre se completa
    // sólo si Cafe_Combos tiene un registro vigente; si fue borrado queda null y
    // el agrupado igual funciona (usa "Combo" como fallback).
    int? ComboOrigenId = null,
    string? ComboOrigenNombre = null,
    string? ComboOrigenSku = null,
    // 2026-07-04: si el ítem es un Servicio del catálogo (Cafe_Servicios), su Id. Se necesita
    // para que al ver/editar la venta el ítem se muestre bien (nombre + precio) y no como
    // "Producto no encontrado".
    int? ServicioId = null);

public record CafeVentaDto(
    int Id, string Numero, DateTime Fecha,
    int? ClienteId, string? ClienteNombre, string? ClienteTipo, string? ClienteTelefono,
    // 2026-06-08: codigo interno del cliente para mostrar (#123) al lado del nombre en el listado
    int? ClienteCodigoInterno,
    decimal Subtotal, decimal Descuento, decimal Total,
    decimal CostoTotal, decimal Margen,
    string? Observaciones, string Estado,
    string? WeekDays, bool EnRadar, bool IsPaid, bool Retira,
    string TipoComprobante, string CondicionIva, string CondicionPago,
    DateTime CreatedAt,
    List<CafeVentaItemDto> Items,
    string? ClienteRazonSocial,
    string? ClienteDomicilioEntrega,
    string? ClienteComentariosComprobante,
    string? ClienteCuit,
    string? ClienteDireccion,
    string? ClienteLocalidad,
    string? ClienteCiudad,
    string? ClienteCp,
    string ArcaEstado,
    string? ArcaCae,
    DateTime? ArcaCaeVto,
    int? ArcaPtoVta,
    int? ArcaCbteNro,
    int? ArcaCbteTipoNum,
    string? ArcaError,
    int? OrigenVentaId = null,
    int? FacturadaComoVentaId = null,
    bool EsSaldoMigracion = false,
    string? PinNota = null,
    string? PublicToken = null,
    string? EntregaPor = null,
    string? EstadoPreparacion = null,
    DateTime? PreparacionUpdatedAt = null,
    decimal? ArcaImpTotal = null,
    int? EntregadoPorRepartidorId = null,
    string? EntregadoPorRepartidorNombre = null,
    DateTime? EntregadoAt = null,
    string? DriveFileId = null,
    DateTime? DriveSubidoAt = null,
    int DriveSubidasCount = 0,
    string? ComentarioArmado = null,
    string? EscaneadoPorRepartidorNombre = null,
    DateTime? EscaneadoAt = null,
    // 2026-06-05: Transporte
    bool PorTransporte = false,
    string? TransporteEmpresa = null,
    string? TransporteDestino = null,
    // 2026-08-03: Rotulo de transporte
    int? TransporteId = null,
    int? RemitenteId = null,
    int? CantidadBultos = null,
    bool EsFragil = false,
    // 2026-06-05: Quien cargo la venta (OSMAR/GERMAN/GABRIEL/etc). Null para ventas previas a la migracion.
    string? CreadoPorOperador = null,
    // 2026-06-23: Concepto AFIP. 1=Productos, 2=Servicios, 3=Productos y Servicios.
    int Concepto = 1,
    DateTime? ConceptoServDesde = null,
    DateTime? ConceptoServHasta = null,
    // 2026-07-02: link de Google Maps propio de la venta (override del domicilio de entrega)
    string? MapeoLink = null,
    // 2026-07-03: con que certificado/CUIT se emitio (multi-sociedad). Null = CUIT del negocio por default.
    int? ArcaWebserviceAccountId = null,
    // 2026-07-03: monto cobrado en la calle por el repartidor cuando entrego (suma de
    // CafeCobranzasPendientes no rechazadas para esta venta). Null si no cobro.
    decimal? CobradoEnEntrega = null,
    // 2026-07-14: solo presupuestos (PRO). true = PDF con desglose de IVA (default); false = total sin IVA.
    bool MostrarIvaProforma = true,
    // 2026-08-12: si un repartidor RECHAZÓ esta venta (y todavía no se reasignó ni entregó), el listado
    // muestra el chip "🚫 Rechazó {nombre}" con el motivo, en vez de "Asignar".
    string? RechazadoPorRepartidorNombre = null,
    string? RechazoMotivo = null,
    // 2026-08-20: estado del envío del comprobante al cliente, por canal. Lo pintan los
    // cartelitos 📧/📱 del listado. Vacío = nunca se mandó (o es una venta anterior a esto).
    List<CafeVentaEnvioDto>? Envios = null,
    // 2026-10-06: renglones de máquinas (comodato / financiada) que salen en el comprobante.
    string? LeyendaMaquinas = null,
    // 2026-10-07: lo que escribió el repartidor al marcarla entregada (ej. quién la recibió) y el
    // nombre del receptor si lo cargó. Se ven en el chip "Entregó X" y en su ventanita de detalle.
    string? ComentarioEntrega = null,
    string? NombreReceptor = null,
    // 01/12/2026: sellos extra ("TEXTO|#color" por renglón).
    string? Sellos = null);

/// <summary>2026-08-20: cómo le fue al envío del comprobante por un canal.
/// Estado: PENDIENTE (está en la cola, sale a la hora de ProgramadoPara) | ENVIADO | ERROR | CANCELADO.</summary>
public record CafeVentaEnvioDto(
    string Canal, string Estado, string? Destino,
    DateTime? ProgramadoPara, DateTime? EnviadoAt, string? Error, bool Automatico);

public class CafeCotizarItemRequest
{
    public int ProductoId { get; set; }
    /// <summary>2026-06-01: si está seteado, el item es un Kit (producto compuesto). En ese caso
    /// ProductoId puede ser 0/ignorado. Formato y Cantidad se interpretan a nivel Kit (no del componente).
    /// Al guardar la venta, se descuentan los componentes del Kit (Cafe_KitItems).</summary>
    public int? KitId { get; set; }
    /// <summary>2026-06-05: si está seteado, el item es un Servicio del catalogo Cafe_Servicios
    /// (envio, mano de obra, etc). No descuenta stock. ProductoId queda en 0/null.</summary>
    public int? ServicioId { get; set; }
    public string Formato { get; set; } = "1KG";  // 1KG | MEDIO | CUARTO | UNIT
    public int Cantidad { get; set; } = 1;
    public string? Molienda { get; set; }   // EN GRANOS | MOLIDO FILTRO | MOLIDO ESPRESS | null
    public bool EsDoyPack { get; set; }
    public bool EsEnvasePlateado { get; set; }
    public decimal DescuentoPct { get; set; }   // 0-100, descuento porcentual de la linea
    /// <summary>Si el operador pisa el precio unitario a mano, viene cargado acá. Si es null,
    /// se calcula automáticamente con producto + matriz de precios. Si es &gt;= 0, ese
    /// valor reemplaza al calculado (después se le aplica el descuento de la línea).</summary>
    public decimal? PrecioUnitarioOverride { get; set; }

    // ---- Concepto libre ----
    /// <summary>Si es true, el item es un "concepto libre" (sin producto del catálogo).
    /// En ese caso ProductoId se ignora y se usan DescripcionLibre + PrecioUnitarioOverride.</summary>
    public bool EsConceptoLibre { get; set; }
    /// <summary>Texto que va en la descripción del item (solo si EsConceptoLibre=true).</summary>
    public string? DescripcionLibre { get; set; }

    /// <summary>Si viene seteado, pisa el nombre del producto en el snapshot (ProductoNombreSnapshot)
    /// de esa línea de venta. NO modifica el producto del catálogo. Aplica a items del catálogo
    /// (no a concepto libre, que ya usa DescripcionLibre).</summary>
    public string? DescripcionOverride { get; set; }

    /// <summary>2026-06-08: Si este item proviene de un combo agregado a la venta (botón "Agregar combo"
    /// o producto compuesto buscado por SKU), marca el ID del combo origen. En el PDF/factura los items
    /// con mismo ComboOrigenId se agrupan en una sola línea con el nombre del combo. En la pantalla de
    /// carga/edit y en /cafe/preparacion se siguen viendo desglosados.
    /// 2026-07-06: además gobierna el PRECIO cuando el combo es un COMPUESTO con OEM: en ese caso el
    /// precio sale del OEM del compuesto (una línea = la caja), y el resto de los componentes (la tapa)
    /// van incluidos a $0. Ver CotizarInternoAsync en CafeVentasController.</summary>
    public int? ComboOrigenId { get; set; }
}

public class CafeCotizarRequest
{
    public int? ClienteId { get; set; }
    public string? ClienteTipo { get; set; }  // override si no hay clienteId
    public List<CafeCotizarItemRequest> Items { get; set; } = new();
    public decimal Descuento { get; set; }
    // 2026-06-18: si se está editando una venta existente, mandar su Id para que el
    // cotizador no cuente su propio stock reservado como conflicto.
    public int? EditandoVentaId { get; set; }
    // 2026-07-14: tipo de comprobante (X/PRO/FA/FB/FC). El PRESUPUESTO (PRO) NO descuenta
    // stock, así que no debe bloquearse por stock insuficiente — solo avisa. Los demás sí.
    public string? TipoComprobante { get; set; }
}

public record CafeCotizadoItemDto(
    int ProductoId, string ProductoNombre, string Categoria,
    string Formato, int Cantidad,
    decimal PrecioUnitario, decimal CostoUnitario, decimal Subtotal,
    decimal GramosNecesarios, decimal StockGramosDisponible, int StockUnidadesDisponible,
    bool StockOk, string? Aviso,
    string? Molienda, bool EsDoyPack,
    decimal DescuentoPct,
    bool EsEnvasePlateado = false,
    int? KitId = null,           // 2026-06-01: si != null, este item es un Kit (producto compuesto)
    string? KitSku = null,        // SKU del kit para mostrar en la grilla
    // 2026-09-08: true si el precio de esta linea sale de un precio PACTADO con el cliente
    // (Cafe_PreciosEspecialesCliente) y no del catalogo. La venta lo muestra con un cartelito
    // para que el que carga entienda por que el numero es distinto al de la lista.
    bool EsPrecioEspecial = false);

public record CafeCotizadoDto(
    string ClienteTipoUsado,  // BAR | OTRO
    decimal Subtotal, decimal Descuento, decimal Total,
    decimal CostoTotal, decimal Margen,
    bool TodoOk,
    List<CafeCotizadoItemDto> Items);

public class CreateCafeVentaRequest
{
    public DateTime? Fecha { get; set; }
    public int? ClienteId { get; set; }
    /// <summary>2026-07-29: dirección de entrega elegida (Cafe_ClienteDirecciones). Si viene, se usa
    /// como domicilio de entrega de esta venta (snapshot + link para el mapa). 0/null = domicilio de siempre.</summary>
    public int? ClienteDireccionId { get; set; }
    public string? ClienteNombreOverride { get; set; }   // si no hay cliente cargado
    public string? ClienteTipoOverride { get; set; }     // BAR | OTRO si no hay cliente cargado

    // ---- Overrides ad-hoc para modo "Venta Rápida" (sin cliente del catálogo) ----
    // Si ClienteId es null o 0, estos campos se snapshotean en la venta tal como vienen.
    public string? ClienteRazonSocialOverride { get; set; }
    public string? ClienteCuitOverride { get; set; }
    public string? ClienteDireccionOverride { get; set; }
    public string? ClienteLocalidadOverride { get; set; }
    public string? ClienteCiudadOverride { get; set; }
    public string? ClienteCpOverride { get; set; }
    public string? ClienteTelefonoOverride { get; set; }
    public string? ClienteDomicilioEntregaOverride { get; set; }

    /// <summary>21/10/2026: venta al cliente CONSUMIDOR FINAL. Quién compró de verdad (lo pide el cartel
    /// obligatorio de Nueva Venta). Van a la venta, no se crea ningún cliente.</summary>
    public string? CfNombre { get; set; }
    public string? CfTelefono { get; set; }
    public string? CfDireccion { get; set; }

    public List<CafeCotizarItemRequest> Items { get; set; } = new();
    public decimal Descuento { get; set; }
    public string? Observaciones { get; set; }
    public string? WeekDays { get; set; }
    public bool EnRadar { get; set; }
    public bool Retira { get; set; }
    /// <summary>2026-06-05: si true, la venta se despacha por empresa de transporte.</summary>
    public bool PorTransporte { get; set; }
    public string? TransporteEmpresa { get; set; }
    public string? TransporteDestino { get; set; }
    public int? TransporteId { get; set; }
    public int? RemitenteId { get; set; }
    public int? CantidadBultos { get; set; }
    public bool EsFragil { get; set; }
    public bool IsPaid { get; set; }
    public string? TipoComprobante { get; set; }
    public string? CondicionIva { get; set; }
    public string? CondicionPago { get; set; }
    /// <summary>2026-07-14: solo presupuestos (PRO). true (default) = PDF con desglose IVA; false = total sin IVA.</summary>
    public bool MostrarIvaProforma { get; set; } = true;
    public string? EntregaPor { get; set; }
    /// <summary>2026-06-02: Nota interna para armado (post-it en /cafe/preparacion). NO sale en PDF.</summary>
    public string? ComentarioArmado { get; set; }
    /// <summary>2026-10-06: renglones de máquinas que salen en el comprobante (texto ya armado, \n entre renglones).
    /// En el Update: null = no tocar, "" = sacarlo.</summary>
    public string? LeyendaMaquinas { get; set; }
    /// <summary>01/12/2026: sellos extra ("TEXTO|#color" por renglón).</summary>
    public string? Sellos { get; set; }
    /// <summary>2026-06-22: override del flag del cliente. Si es null se hereda del cliente; si viene true/false el operador
    /// decidio manualmente para esta venta puntual.</summary>
    public bool? SolicitarFirmaEntrega { get; set; }
    /// <summary>2026-06-23: Concepto AFIP. 1=Productos (default), 2=Servicios, 3=Productos y Servicios.</summary>
    public int Concepto { get; set; } = 1;
    /// <summary>Solo aplica si Concepto in (2,3). Inicio periodo de prestacion.</summary>
    public DateTime? ConceptoServDesde { get; set; }
    /// <summary>Solo aplica si Concepto in (2,3). Fin periodo de prestacion.</summary>
    public DateTime? ConceptoServHasta { get; set; }
    /// <summary>2026-07-02: link de Google Maps del domicilio de entrega. Se guarda en la venta.</summary>
    public string? MapeoLink { get; set; }
    /// <summary>2026-07-02: si es true, ademas guarda el link en la ficha del cliente (para futuras entregas).</summary>
    public bool GuardarMapeoEnCliente { get; set; }
    /// <summary>2026-07-03: certificado/CUIT con el que se factura (multi-sociedad). Null = CUIT del
    /// negocio por default. Solo aplica a FA/FB/FC.</summary>
    public int? ArcaWebserviceAccountId { get; set; }
    /// <summary>2026-09-15: tilde "Ya entregado" abajo de Emitir. Quién lo entregó es OPCIONAL:
    /// un repartidor, "retiró el cliente", o ninguno.</summary>
    public bool YaEntregado { get; set; }
    public int? EntregadoPorRepartidorId { get; set; }
    public bool EntregadoRetiroCliente { get; set; }
}

public class UpdateCafeVentaFlagsRequest
{
    public string? WeekDays { get; set; }
    public bool? EnRadar { get; set; }
    public bool? Retira { get; set; }
    public bool? IsPaid { get; set; }
}

/// <summary>Edita una venta. Si se envia Items != null, reemplaza todos los items, recalcula precios
/// y ajusta stock (devuelve el de los viejos, descuenta el de los nuevos). Si se envia Descuento, lo usa
/// para el descuento global de la venta. Solo aplica items si Estado = "emitido".</summary>
public class UpdateCafeVentaRequest
{
    public DateTime? Fecha { get; set; }
    public int? ClienteId { get; set; }
    public string? ClienteNombreOverride { get; set; }
    public string? ClienteTipoOverride { get; set; }
    /// <summary>2026-07-30: domicilio de entrega elegido al editar. >0 = domicilio alternativo (por Id);
    /// null/0 = domicilio de siempre. Igual que en la creación.</summary>
    public int? ClienteDireccionId { get; set; }

    // ---- Overrides ad-hoc para modo "Venta Rápida" (sin cliente del catálogo) ----
    public string? ClienteRazonSocialOverride { get; set; }
    public string? ClienteCuitOverride { get; set; }
    public string? ClienteDireccionOverride { get; set; }
    public string? ClienteLocalidadOverride { get; set; }
    public string? ClienteCiudadOverride { get; set; }
    public string? ClienteCpOverride { get; set; }
    public string? ClienteTelefonoOverride { get; set; }
    public string? ClienteDomicilioEntregaOverride { get; set; }

    /// <summary>21/10/2026: venta al cliente CONSUMIDOR FINAL. Quién compró de verdad (lo pide el cartel
    /// obligatorio de Nueva Venta). Van a la venta, no se crea ningún cliente.</summary>
    public string? CfNombre { get; set; }
    public string? CfTelefono { get; set; }
    public string? CfDireccion { get; set; }

    public string? Observaciones { get; set; }
    public string? TipoComprobante { get; set; }
    public string? CondicionIva { get; set; }
    public string? CondicionPago { get; set; }
    /// <summary>2026-07-14: solo presupuestos (PRO). true = PDF con desglose IVA; false = total sin IVA.</summary>
    public bool? MostrarIvaProforma { get; set; }
    public string? WeekDays { get; set; }
    public bool? EnRadar { get; set; }
    public bool? Retira { get; set; }
    public bool? PorTransporte { get; set; }
    public string? TransporteEmpresa { get; set; }
    public string? TransporteDestino { get; set; }
    public int? TransporteId { get; set; }
    public int? RemitenteId { get; set; }
    public int? CantidadBultos { get; set; }
    public bool? EsFragil { get; set; }
    public bool? IsPaid { get; set; }
    public List<CafeCotizarItemRequest>? Items { get; set; }
    public decimal? Descuento { get; set; }
    public string? EntregaPor { get; set; }
    /// <summary>2026-06-02: Nota interna para armado (post-it en /cafe/preparacion). NO sale en PDF.</summary>
    public string? ComentarioArmado { get; set; }
    /// <summary>2026-10-06: renglones de máquinas que salen en el comprobante (texto ya armado, \n entre renglones).
    /// En el Update: null = no tocar, "" = sacarlo.</summary>
    public string? LeyendaMaquinas { get; set; }
    /// <summary>01/12/2026: sellos extra. Null = no tocar, "" = sacarlos.</summary>
    public string? Sellos { get; set; }
    /// <summary>2026-06-23: Concepto AFIP. 1=Productos, 2=Servicios, 3=Productos y Servicios.</summary>
    public int? Concepto { get; set; }
    public DateTime? ConceptoServDesde { get; set; }
    public DateTime? ConceptoServHasta { get; set; }
    /// <summary>2026-07-02: link de Google Maps del domicilio de entrega. Se guarda en la venta.</summary>
    public string? MapeoLink { get; set; }
    /// <summary>2026-07-02: si es true, ademas guarda el link en la ficha del cliente (para futuras entregas).</summary>
    public bool GuardarMapeoEnCliente { get; set; }
    /// <summary>2026-09-15: tilde "Ya entregado" al editar. Null = no tocar la entrega.
    /// true = queda entregada (con quién, opcional); false = se desmarca si estaba entregada.</summary>
    public bool? YaEntregado { get; set; }
    public int? EntregadoPorRepartidorId { get; set; }
    public bool? EntregadoRetiroCliente { get; set; }
}

public class DeleteCafeVentaRequest
{
    public string Password { get; set; } = string.Empty;
}

public class BulkDeleteCafeVentasRequest
{
    public List<int> Ids { get; set; } = new();
    public string Password { get; set; } = string.Empty;
}

/// <summary>2026-09-28: Operadores = todos los que pueden eliminar (OSMAR + los que tengan clave propia
/// en sales.delete_password_op.{OPERADOR}, ej. GERMAN). Permitidos = texto listo "OSMAR o GERMAN".</summary>
public record DeleteCafeVentaSettingsDto(string AllowedOperator, string Hint, List<string> Operadores, string Permitidos);

// ===== Proveedores =====
public record CafeProveedorDto(
    int Id, string Nombre, string? Contacto, string? Telefono, string? Email,
    string? Notas,
    string? Cuit, string? CategoriaImpositiva,
    string? Direccion, string? CodigoPostal, string? Provincia, string? Ciudad, string? Web,
    bool IsActive, DateTime CreatedAt, DateTime? UpdatedAt,
    int ComprasCount, decimal TotalComprado,
    // 09/09/2026: si está habilitado para recibir cobros redirigidos.
    bool AceptaRedirigido = false,
    // 17/09/2026: cuenta corriente (facturas de AFIP + cotizaciones) y desde qué día cuenta.
    bool CuentaCorriente = false, DateTime? CuentaCorrienteDesde = null);

public class CreateCafeProveedorRequest
{
    public string Nombre { get; set; } = string.Empty;
    public string? Contacto { get; set; }
    public string? Telefono { get; set; }
    public string? Email { get; set; }
    public string? Notas { get; set; }
    public string? Cuit { get; set; }
    public string? CategoriaImpositiva { get; set; }
    public string? Direccion { get; set; }
    public string? CodigoPostal { get; set; }
    public string? Provincia { get; set; }
    public string? Ciudad { get; set; }
    public string? Web { get; set; }
}

public class UpdateCafeProveedorRequest
{
    public string? Nombre { get; set; }
    public string? Contacto { get; set; }
    public string? Telefono { get; set; }
    public string? Email { get; set; }
    public string? Notas { get; set; }
    public string? Cuit { get; set; }
    public string? CategoriaImpositiva { get; set; }
    public string? Direccion { get; set; }
    public string? CodigoPostal { get; set; }
    public string? Provincia { get; set; }
    public string? Ciudad { get; set; }
    public string? Web { get; set; }
    public bool? IsActive { get; set; }
    /// <summary>09/09/2026 — habilita a este proveedor para recibir COBROS REDIRIGIDOS.</summary>
    public bool? AceptaRedirigido { get; set; }
}

// ===== Compras =====
public record CafeCompraItemDto(
    int Id, int ProductoId, string ProductoNombre, string? ProductoSku, string Categoria,
    decimal Cantidad, decimal CostoUnitario, decimal Subtotal,
    decimal StockActualGramos, int StockActualUnidades, decimal CostoActualProducto);

public record CafeCompraDto(
    int Id, string Numero, int? ProveedorId, string? ProveedorNombre,
    DateTime Fecha, string? NumeroComprobante, string Estado, decimal Total,
    string? Observaciones,
    DateTime CreatedAt, DateTime? UpdatedAt,
    DateTime? ConfirmadaAt, DateTime? PagadaAt, DateTime? AnuladaAt,
    List<CafeCompraItemDto> Items);

public class CafeCompraItemRequest
{
    public int ProductoId { get; set; }
    public decimal Cantidad { get; set; }
    public decimal CostoUnitario { get; set; }
}

public class CreateCafeCompraRequest
{
    public int? ProveedorId { get; set; }
    public DateTime? Fecha { get; set; }
    public string? NumeroComprobante { get; set; }
    public string? Observaciones { get; set; }
    public List<CafeCompraItemRequest> Items { get; set; } = new();
}

public class UpdateCafeCompraRequest
{
    public int? ProveedorId { get; set; }
    public bool ClearProveedor { get; set; }
    public DateTime? Fecha { get; set; }
    public string? NumeroComprobante { get; set; }
    public string? Observaciones { get; set; }
    public List<CafeCompraItemRequest>? Items { get; set; }
}

/// <summary>Producto que el cliente compro mas seguido (sugerencia para el form de Nueva Venta).</summary>
public record CafeTopProductoClienteDto(
    int ProductoId, string? Sku, string Nombre, string Categoria, string? Marca,
    string Formato,                         // 1KG / MEDIO / CUARTO / UNIT
    int TimesOrdered,                        // cantidad de comprobantes que lo incluyen
    int TotalQuantity,                       // suma de cantidades
    DateTime LastPurchase,
    decimal StockGramos, int StockUnidades,
    decimal PrecioReferencia,               // precio aplicable al tipo del cliente actual
    // 2026-09-29: cómo lo llevó la ÚLTIMA vez (molienda y envase), para el Modo venta del chat.
    string? Molienda = null, bool EsDoyPack = false, bool EsEnvasePlateado = false,
    // 2026-10-28: cuánto PAGÓ la última vez (precio unitario con el descuento del renglón) y cuándo,
    // para que en "Lo que más compra" se vea al lado del precio de hoy.
    decimal? UltimoPrecio = null, DateTime? UltimoPrecioFecha = null);

// ===== Combos =====
public record CafeComboItemDto(
    int Id, int ProductoId, string ProductoNombre, string Categoria, string? Marca,
    string? ProductoSku, decimal? ProductoPvp1, decimal? ProductoPvp2,
    string Formato, int Cantidad,
    string? Molienda, bool EsDoyPack,
    int SortOrder,
    bool EsEnvasePlateado = false);

public record CafeComboDto(
    int Id, string Nombre, string? Descripcion,
    bool IsActive, DateTime CreatedAt, DateTime? UpdatedAt,
    int ItemsCount,
    decimal PreviewPrecioBar,    // suma de PVP1*cantidad (con costo de fraccionamiento si aplica)
    decimal PreviewPrecioOtro,   // suma de PVP2*cantidad
    List<CafeComboItemDto> Items,
    string? Sku = null,           // 2026-06-01: para que el buscador de venta pueda matchear por SKU
    bool EsCompuesto = false,     // 2026-06-01: si true, aparece tambien en pestana "Producto" del buscador
    // 2026-06-18: OEM en compuestos. Cuando esta cargado, el precio del compuesto se calcula
    // como OemPvpConIva * MultiplicadorOem (ignorando suma de componentes).
    int? OemId = null,
    string? OemCodigo = null,
    decimal? OemPvpConIva = null,
    decimal? OemIvaPct = null,
    decimal? MultiplicadorOem = null,
    // 2026-06-18: costo s/IVA = suma de (componente.Costo × cantidad), y stock disponible = min(componente.Stock / cantidad)
    decimal CostoSumaComponentes = 0m,
    int StockDisponible = 0,
    // 2026-10-09: foto propia del armado (solo sistema). Null = portada de su publicación de MeLi (salvo FotoMeliOculta).
    string? FotoPropiaArchivo = null,
    bool FotoMeliOculta = false);

public class CafeComboItemRequest
{
    public int ProductoId { get; set; }
    public string Formato { get; set; } = "1KG";
    public int Cantidad { get; set; } = 1;
    public string? Molienda { get; set; }
    public bool EsDoyPack { get; set; }
    public bool EsEnvasePlateado { get; set; }
    public int SortOrder { get; set; }
}

public class CreateCafeComboRequest
{
    public string Nombre { get; set; } = string.Empty;
    public string? Descripcion { get; set; }
    public List<CafeComboItemRequest> Items { get; set; } = new();
    // 2026-06-18: OEM opcional para compuestos. Si EsCompuesto + OemId presente,
    // el precio se toma de OEM.PvpConIva * MultiplicadorOem en vez de sumar componentes.
    public int? OemId { get; set; }
    public decimal? MultiplicadorOem { get; set; }
    public bool? EsCompuesto { get; set; }
}

public class UpdateCafeComboRequest
{
    public string? Nombre { get; set; }
    public string? Descripcion { get; set; }
    public bool? IsActive { get; set; }
    public List<CafeComboItemRequest>? Items { get; set; }
    // 2026-06-18: OEM. Si OemId viene con valor, se actualiza; si viene null explicito
    // (con el flag ClearOem=true) se desvincula.
    public int? OemId { get; set; }
    public decimal? MultiplicadorOem { get; set; }
    public bool? ClearOem { get; set; }
    public bool? EsCompuesto { get; set; }
}

// ===== OEMs (lista del proveedor) =====
public record CafeOemDto(
    int Id, string Codigo, string? Descripcion, string? Marca,
    int? MarcaId, string? MarcaNombre,
    decimal Costo, decimal? PvpConIva, decimal? IvaPct,
    string? Barcode, string? Proveedor, int? UxB,
    bool IsActive, DateTime CreatedAt, DateTime? UpdatedAt, DateTime? LastImportAt,
    int VariantesCount,
    // 2026-06-10: URL al producto en el sitio del proveedor (Colombraro, etc.)
    string? UrlWeb = null,
    // 2026-06-11: datos extraidos de la web del proveedor (scraping)
    string? ImagenUrl = null,
    string? DescripcionWeb = null,
    string? EspecificacionesJson = null,
    DateTime? ScrapedAt = null);

public class CreateCafeOemRequest
{
    public string Codigo { get; set; } = string.Empty;
    public string? Descripcion { get; set; }
    public string? Marca { get; set; }
    public int? MarcaId { get; set; }
    public decimal Costo { get; set; }
    public decimal? PvpConIva { get; set; }
    public decimal? IvaPct { get; set; }
    public string? Barcode { get; set; }
    public string? Proveedor { get; set; }
    public int? UxB { get; set; }
    public string? UrlWeb { get; set; }
}

public class UpdateCafeOemRequest
{
    public string? Codigo { get; set; }
    public string? Descripcion { get; set; }
    public string? Marca { get; set; }
    public int? MarcaId { get; set; }
    public bool ClearMarcaId { get; set; }
    public decimal? Costo { get; set; }
    public decimal? PvpConIva { get; set; }
    public decimal? IvaPct { get; set; }
    public string? Barcode { get; set; }
    public string? Proveedor { get; set; }
    public int? UxB { get; set; }
    public bool ClearUxB { get; set; }
    public string? UrlWeb { get; set; }
    public bool ClearUrlWeb { get; set; }
    public bool? IsActive { get; set; }
}

public record CafeOemImportResultDto(
    int Creados, int Actualizados, int Omitidos,
    string? Proveedor,
    int VariantesPropagadas,
    List<string> Errores,
    int ProductosEnviadosAMeli = 0,
    int Excluidos = 0);

// 2026-07-10: vista previa de importacion de OEMs (dry-run, no aplica nada)
public record CafeOemImportCambioDto(
    string Codigo,
    string? Descripcion,
    bool EsNuevo,
    decimal? CostoViejo, decimal? CostoNuevo,
    decimal? PvpViejo, decimal? PvpNuevo,
    bool CambiaCosto, bool CambiaPvp,
    List<string>? Alertas = null);

public record CafeOemImportPreviewDto(
    int Creados, int Actualizados, int Omitidos,
    string? Proveedor,
    bool TieneColumnaCosto, bool TieneColumnaPvp,
    List<CafeOemImportCambioDto> Cambios,
    List<string> Errores);

// ===== Consultas (busqueda interna en lenguaje natural) =====
public class CafeConsultaRequest
{
    public string Query { get; set; } = string.Empty;
}

public class CafeConsultaResultDto
{
    /// <summary>Como renderizar: "tabla" | "ficha" | "vacio" | "ayuda" | "error".</summary>
    public string Tipo { get; set; } = "vacio";
    public string Titulo { get; set; } = "";
    public string? Subtitulo { get; set; }
    public string? Total { get; set; }
    /// <summary>Headers de la tabla (en orden). Si Tipo=tabla.</summary>
    public List<string> Columnas { get; set; } = new();
    /// <summary>Filas de la tabla. Cada fila es un dict {columna => valor formateado}. Si Tipo=tabla.</summary>
    public List<Dictionary<string, string>> Filas { get; set; } = new();
    /// <summary>Para Tipo=ficha: pares clave/valor.</summary>
    public List<KeyValuePair<string, string>> Datos { get; set; } = new();
    /// <summary>Lista de ejemplos cuando no se encuentra nada o no se entiende.</summary>
    public List<string> Ayuda { get; set; } = new();
}

// ===== Buscar precio por codigo (buscador simple SKU -> costo sin IVA + sugerido) =====
public class CafePrecioLineaDto
{
    /// <summary>Ej: "Sugerido", "Precio Bar (por kg)", "Precio Comercial (por kg)".</summary>
    public string Etiqueta { get; set; } = "";
    public decimal SinIva { get; set; }
    public decimal ConIva { get; set; }
    /// <summary>Aclaracion opcional, ej: "segun OEM 3622".</summary>
    public string? Nota { get; set; }
}

// 2026-10-14: precios por formato de los cafes (1 kg / ½ / ¼) para el cotizador del chat.
public class CafePrecioFormatoDto
{
    /// <summary>"1KG" | "MEDIO" | "CUARTO" | "UNIT".</summary>
    public string Formato { get; set; } = "";
    /// <summary>"1 kg" | "½ kg" | "¼ kg".</summary>
    public string Etiqueta { get; set; } = "";
    /// <summary>Costo sin IVA de ese formato.</summary>
    public decimal Costo { get; set; }
    /// <summary>Precio sin IVA de ese formato, calculado por el MISMO motor que la venta
    /// (fraccionamiento + redondeo incluidos).</summary>
    public decimal Bar { get; set; }
    public decimal Comercial { get; set; }
}

public class CafePrecioConsultaDto
{
    public bool Encontrado { get; set; }
    /// <summary>2026-10-17: para poder pasar un presupuesto del chat a venta.</summary>
    public int ProductoId { get; set; }
    /// <summary>Mensaje cuando no se encontro (para mostrar al usuario).</summary>
    public string? Mensaje { get; set; }
    public string Sku { get; set; } = "";
    public string Nombre { get; set; } = "";
    public string Categoria { get; set; } = "";
    public string? Marca { get; set; }
    public string Stock { get; set; } = "";
    public decimal CostoSinIva { get; set; }
    public decimal IvaPct { get; set; } = 21m;
    public bool TieneOem { get; set; }
    public string? OemCodigo { get; set; }
    public bool Activo { get; set; } = true;
    public List<CafePrecioLineaDto> Precios { get; set; } = new();
    /// <summary>Precios Bar/Comercial del motor de ventas: cafes en 1 kg / ½ / ¼, el resto un solo
    /// renglon "UNIT" (etiqueta vacia).</summary>
    public List<CafePrecioFormatoDto> Formatos { get; set; } = new();
}

// ===== Listas de precios =====
public class CafeListaPreciosFiltroRequest
{
    public int? ClienteId { get; set; }       // si > 0 toma el tipo del cliente
    public string? Tipo { get; set; }          // BAR | OTRO — usado si no hay clienteId
    public List<int>? MarcaIds { get; set; }   // null o vacio = todas
    public string? Categoria { get; set; }     // CAFE | OTROS | null = ambas
    public string? Observaciones { get; set; } // texto libre que va en el bloque comercial del PDF
    /// <summary>Si se pasa, se generan los precios "vigentes" a esa fecha — usa el precio Futuro
    /// si la fecha es >= FechaAplicaPreciosFuturos del producto. Sino usa el precio Actual.
    /// Sirve para entregar al cliente la lista con los precios nuevos antes de que se apliquen.</summary>
    public DateTime? FechaVigencia { get; set; }
    /// <summary>Numero/etiqueta de la lista (texto libre — ej: "5", "5/2026", "Mayo 2026").
    /// Si esta cargado, aparece en el header del PDF debajo del titulo "LISTA DE PRECIOS".</summary>
    public string? NumeroLista { get; set; }
}

public record CafeListaPreciosNegocioDto(
    string? Nombre, string? Telefono, string? WhatsappNumero,
    string? Direccion, string? Cuit,
    string? Email, string? Web, string? LogoUrl,
    string? ListaPreciosHeaderImageUrl = null);

public record CafeListaPreciosClienteDto(
    int? Id, string? Codigo, string? Nombre, string Tipo,
    string? Telefono, string? Email);

public record CafeListaPreciosItemCafeDto(
    int ProductoId, string? Sku, string Nombre,
    decimal Precio1Kg, decimal PrecioMedio, decimal PrecioCuarto,
    decimal Lista1Kg, decimal ListaMedio, decimal ListaCuarto,
    decimal DescuentoPct);

public record CafeListaPreciosItemOtroDto(
    int ProductoId, string? Sku, string Nombre,
    decimal Precio, decimal Lista, decimal DescuentoPct);

public record CafeListaPreciosMarcaGroupDto(
    int? MarcaId, string MarcaNombre, string? ProveedorNombre,
    List<CafeListaPreciosItemCafeDto> ItemsCafe,
    List<CafeListaPreciosItemOtroDto> ItemsOtros);

public record CafeListaPreciosPreviewDto(
    DateTime Fecha,
    DateTime ValidezHasta,
    string TipoCliente,
    CafeListaPreciosNegocioDto Negocio,
    CafeListaPreciosClienteDto? Cliente,
    List<CafeListaPreciosMarcaGroupDto> Grupos,
    string? Observaciones,
    // Si se calcularon precios para una fecha distinta a hoy (precios "vigentes desde X").
    // El frontend lo usa para imprimir un banner "Vigente desde dd/MM/yyyy" arriba de la lista.
    DateTime? VigenteDesde = null,
    // Numero/etiqueta de la lista (ej: "5/2026") — se imprime debajo de "LISTA DE PRECIOS".
    string? NumeroLista = null);

// ===== Marcas =====
public record CafeMarcaDto(
    int Id, string Nombre,
    int? ProveedorId, string? ProveedorNombre,
    string? Notas, bool IsActive, bool BloqueaDescuento,
    decimal MargenPctSobreCosto,
    DateTime CreatedAt, DateTime? UpdatedAt,
    int ProductosCount, int OemsCount,
    string? DescuentoProveedor = null, string? ComoRemarcamos = null, string? ReglaMeli = null);

public class CreateCafeMarcaRequest
{
    public string Nombre { get; set; } = string.Empty;
    public int? ProveedorId { get; set; }
    public string? Notas { get; set; }
    public decimal? MargenPctSobreCosto { get; set; }
    public string? DescuentoProveedor { get; set; }
    public string? ComoRemarcamos { get; set; }
    public string? ReglaMeli { get; set; }
}

public class UpdateCafeMarcaRequest
{
    public string? Nombre { get; set; }
    public int? ProveedorId { get; set; }
    public bool ClearProveedor { get; set; }
    public string? Notas { get; set; }
    public bool? IsActive { get; set; }
    public bool? BloqueaDescuento { get; set; }
    public decimal? MargenPctSobreCosto { get; set; }
    public string? DescuentoProveedor { get; set; }
    public string? ComoRemarcamos { get; set; }
    public string? ReglaMeli { get; set; }
}

// ===== Descuentos por canal x marca =====
public record CafeDescuentoClienteDto(
    int Id,
    string TipoCliente,
    int? MarcaId,
    string? MarcaNombre,
    bool MarcaBloqueaDescuento,
    decimal DescuentoPct);

// Vista grilla: una fila por marca activa, columnas con el descuento por tipo de cliente.
public record CafeDescuentoGrillaFila(
    int? MarcaId,                 // null = fila "(general)"
    string MarcaNombre,           // "(General — todas las marcas)" para la fila general
    bool BloqueaDescuento,
    Dictionary<string, decimal?> DescuentoPorTipo);  // { "BAR": 25, "OTRO": 25 }

public record CafeDescuentoGrillaResponse(
    List<string> Tipos,
    List<CafeDescuentoGrillaFila> Filas);

public class UpsertDescuentoRequest
{
    public string TipoCliente { get; set; } = "OTRO";
    public int? MarcaId { get; set; }   // null = general
    public decimal DescuentoPct { get; set; }
}

// ===== Reglas de precios (tipo cliente x categoria x marca opcional) =====
public record CafeReglaPrecioDto(
    int Id, string TipoCliente, string Categoria,
    int? MarcaId, string? MarcaNombre, decimal DescuentoPct);

public class UpsertReglaPrecioRequest
{
    public string TipoCliente { get; set; } = "OTRO";
    public string Categoria { get; set; } = "OTROS";
    public int? MarcaId { get; set; }
    public decimal DescuentoPct { get; set; }
}

// ===== Duplicar comprobante =====
/// <summary>Payload que devuelve el endpoint duplicar — datos pre-armados para que el
/// frontend abra el modal de "Nueva venta" con todo cargado. NO crea la venta nueva
/// en la DB; eso ocurre cuando el usuario confirma desde el modal.</summary>
public record DuplicarVentaPayloadDto(
    int? ClienteId,
    string? ClienteNombre,
    string ClienteTipo,
    string TipoComprobante,
    string CondicionIva,
    string CondicionPago,
    string? WeekDays,
    bool EnRadar,
    bool Retira,
    string? Observaciones,
    List<CafeCotizarItemRequest> Items,
    string? OrigenNumero,    // ej "CAFE-2026-0001" — solo para mostrar en el modal "Duplicado de X"
    string? ComentarioArmado = null);

// ===== Convertir Proforma → Factura =====
public class ConvertirAFacturaRequest
{
    /// <summary>"FA" | "FB" | "FC" — el tipo de factura a emitir</summary>
    public string TipoFactura { get; set; } = "FB";
    /// <summary>Condición IVA del receptor. Si null, se hereda de la proforma.</summary>
    public string? CondicionIva { get; set; }
    /// <summary>2026-07-03: certificado/CUIT con el que se factura (multi-sociedad). Null = default.</summary>
    public int? ArcaWebserviceAccountId { get; set; }
}

// ════════════════════════════════════════════════════════════════════════
// 2026-07-14: Borradores de venta COMPARTIDOS (servidor, hasta 10)
// ════════════════════════════════════════════════════════════════════════
public record BorradorServerDto(
    int Id,
    string? ClienteNombre,
    int ItemsCount,
    decimal Total,
    string? CreadoPorOperador,
    DateTime UpdatedAt,
    string PayloadJson);

public class SaveBorradorRequest
{
    /// <summary>Snapshot del formulario de Nueva Venta serializado a JSON.</summary>
    public string PayloadJson { get; set; } = "";
    public string? ClienteNombre { get; set; }
    public int ItemsCount { get; set; }
    public decimal Total { get; set; }
}

// 2026-08-01: Catalogo unificado — junta productos, combos, compuestos, kits y servicios
// en una sola lista buscable/filtrable. Solo LECTURA (cada fila enlaza a su editor actual).
public record CafeCatalogoItemDto(
    int Id,
    string Tipo,            // producto | combo | compuesto | kit | servicio
    string? Sku,
    string Nombre,
    string? Categoria,
    int? Stock,            // null = no aplica (servicios); en combos/kits es el stock armable
    bool StockEsArmable,   // true si Stock salio de "cuantos puedo armar"
    bool IsActive,
    string? Detalle,       // ej "4 × ABE-CHED" o "3 componentes"
    string EditRoute       // a donde va la fila al tocar Editar
);


// ===== 2026-11-06: "Ver historial" de un producto =====
public record CafeProductoHistVentaDto(int VentaId, DateTime Fecha, string? Cliente, int Cantidad,
    decimal PrecioUnitario, string TipoComprobante, string Numero, string? Formato = null);

public record CafeProductoHistEntradaDto(DateTime FechaUtc, string Tipo, int? Cantidad,
    decimal? CostoAnterior, decimal? CostoNuevo, string? Quien, string? Detalle, string? Deposito);

public record CafeProductoHistMovDto(DateTime FechaUtc, string TipoMov, int Diferencia, int StockDespues,
    string? Quien, string? Comentario, string? Deposito, bool Reverted);

public record CafeProductoUltimaVentaDto(int ProductoId, DateTime Fecha, string? Cliente,
    string Canal = "SISTEMA", long? MeliOrderId = null);
