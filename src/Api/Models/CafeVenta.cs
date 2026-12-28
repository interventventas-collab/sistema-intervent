using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Api.Models;

[Table("Cafe_Ventas")]
public class CafeVenta
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public int Id { get; set; }

    [Required, MaxLength(20)]
    public string Numero { get; set; } = string.Empty;

    public DateTime Fecha { get; set; }

    public int? ClienteId { get; set; }

    [ForeignKey(nameof(ClienteId))]
    public CafeCliente? ClienteNav { get; set; }

    [MaxLength(200)]
    public string? ClienteNombreSnapshot { get; set; }

    [MaxLength(20)]
    public string? ClienteTipoSnapshot { get; set; } // BAR | OTRO

    [MaxLength(50)]
    public string? ClienteTelefonoSnapshot { get; set; }

    [MaxLength(200)]
    public string? ClienteRazonSocialSnapshot { get; set; }

    [MaxLength(500)]
    public string? ClienteDomicilioEntregaSnapshot { get; set; }

    /// <summary>2026-09-15: texto del recuadro DOMICILIO DE ENTREGA del PDF, con la localidad sumada.
    /// No se guarda: lo arma CafeVentasController.CompletarDomicilioEntregaImpreso justo antes de
    /// generar el PDF. Si queda null, el PDF usa el snapshot como antes.</summary>
    [NotMapped]
    public string? DomicilioEntregaImpreso { get; set; }

    /// <summary>28/12/2026: número de la factura que reemplazó a esta cotización, para el sello
    /// FACTURADA del PDF. No se guarda: se completa junto con el domicilio impreso.</summary>
    [NotMapped]
    public string? FacturadaComoImpreso { get; set; }

    public string? ClienteComentariosComprobante { get; set; }

    [MaxLength(50)]
    public string? ClienteCuitSnapshot { get; set; }

    [MaxLength(300)]
    public string? ClienteDireccionSnapshot { get; set; }

    [MaxLength(150)]
    public string? ClienteLocalidadSnapshot { get; set; }

    [MaxLength(150)]
    public string? ClienteCiudadSnapshot { get; set; }

    [MaxLength(20)]
    public string? ClienteCpSnapshot { get; set; }

    /// <summary>Link de Google Maps del domicilio de entrega (pin exacto). Opcional. 2026-07-02.
    /// Prioridad al mostrarlo al repartidor: venta.MapeoLink → cliente.MapeoLink → búsqueda por dirección.</summary>
    [MaxLength(500)]
    public string? MapeoLink { get; set; }

    [Column(TypeName = "decimal(18,2)")] public decimal Subtotal { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal Descuento { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal Total { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal CostoTotal { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal Margen { get; set; }

    [MaxLength(500)]
    public string? Observaciones { get; set; }

    [MaxLength(20)]
    public string Estado { get; set; } = "emitido"; // emitido | anulado

    /// <summary>Tipo de comprobante: X (cotizacion/remito interno), FA, FB, FC.</summary>
    [MaxLength(10)]
    public string TipoComprobante { get; set; } = "X";

    /// <summary>Condicion IVA del cliente: CF (consumidor final), RI (responsable inscripto), MO (monotributo), EX (exento).</summary>
    [MaxLength(20)]
    public string CondicionIva { get; set; } = "CF";

    /// <summary>2026-07-14: solo aplica a PRESUPUESTOS (PRO). Si true (default), el PDF muestra el
    /// desglose de IVA 21% estimado + total c/IVA (comportamiento historico). Si false, el presupuesto
    /// sale con el total SIN IVA (el neto pelado), sin la linea de IVA ni la nota de proforma.</summary>
    public bool MostrarIvaProforma { get; set; } = true;

    /// <summary>Condicion de pago: EFECTIVO, TRANSFERENCIA, DEBITO, CREDITO, CTA_CORRIENTE, CHEQUE.</summary>
    [MaxLength(20)]
    public string CondicionPago { get; set; } = "EFECTIVO";

    /// <summary>CSV con dias de la semana de visita/reparto (LUN,MAR,MIE,...). Aparece al pie del comprobante.</summary>
    [MaxLength(50)]
    public string? WeekDays { get; set; }

    /// <summary>"EN RADAR" - jerga interna: cuando estemos por la zona. Si está activo, en lugar
    /// de listar días específicos en el PDF se imprime "a coordinar". USO INTERNO: el cliente NO ve
    /// "EN RADAR" en ningún lado. La UI lo activa tildeando los 6 días LUN-SAB o tocando el botón.</summary>
    public bool EnRadar { get; set; } = false;

    /// <summary>2026-06-01: "RETIRA" - el cliente retira la mercaderia en el local (no se reparte).
    /// Si es true, en el PDF se imprime "🚗 RETIRA EN LOCAL" en lugar de dias de visita.</summary>
    public bool Retira { get; set; } = false;

    /// <summary>2026-06-05: "TRANSPORTE" — la venta se despacha por empresa de transporte.
    /// Excluyente con EnRadar / Retira. A futuro genera volante + remito especial.</summary>
    public bool PorTransporte { get; set; } = false;

    /// <summary>2026-06-05: Empresa de transporte (texto libre, ej "Andreani", "Cruz del Sur").</summary>
    [MaxLength(120)]
    public string? TransporteEmpresa { get; set; }

    /// <summary>2026-06-05: Destino del envio por transporte (ciudad/sucursal).</summary>
    [MaxLength(200)]
    public string? TransporteDestino { get; set; }

    /// <summary>2026-08-03: Transporte elegido del catalogo Cafe_Transportes (para el rotulo).
    /// Si es null se usa el texto libre TransporteEmpresa/TransporteDestino (legacy).</summary>
    public int? TransporteId { get; set; }

    /// <summary>2026-08-03: Remitente alternativo (Cafe_Remitentes) para el rotulo.
    /// Si es null, el rotulo usa los "Datos del negocio" de Cafe_Settings por default.</summary>
    public int? RemitenteId { get; set; }

    /// <summary>2026-08-03: Cantidad de bultos que se despachan (aparece en el rotulo). Null = sin especificar.</summary>
    public int? CantidadBultos { get; set; }

    /// <summary>2026-08-03: Si el envio es fragil (estampa "FRAGIL" en el rotulo).</summary>
    public bool EsFragil { get; set; } = false;

    /// <summary>2026-06-05: Operador (persona) que cargó la venta. Toma el valor del header
    /// X-Operator-Name al crear. Sirve para mostrar iniciales en el listado y auditoria.</summary>
    [MaxLength(20)]
    public string? CreadoPorOperador { get; set; }

    /// <summary>2026-06-02: Comentario INTERNO para el armado del pedido. Independiente de Observaciones.
    /// Se muestra como post-it amarillo desplegable en /cafe/preparacion. NO sale en el PDF al cliente.
    /// Ej: "no llevar 3 capsulas, ese cliente las rechaza", "sumar 1 sobre cortesia".</summary>
    public string? ComentarioArmado { get; set; }

    /// <summary>2026-10-06: renglones de las máquinas de café del cliente (comodato / financiada) que el
    /// operador tildó "que salga en el comprobante" en Nueva Venta. Es una FOTO del momento (el texto
    /// ya armado, renglones separados por \n): si después el cliente paga cuotas, el comprobante viejo
    /// sigue diciendo lo que decía. Sale en el PDF abajo de los productos. Null = no se muestra nada.</summary>
    [MaxLength(1000)]
    public string? LeyendaMaquinas { get; set; }

    /// <summary>Si esta marcado como pagado (estampa el sello en el PDF).</summary>
    public bool IsPaid { get; set; }

    /// <summary>01/12/2026: sellos extra que se estampan en el comprobante y en la tarjeta de Preparación
    /// ("SOLO ENTREGAR", "URGENTE", frases propias). Un sello por renglón: "TEXTO|#color". PAGADO NO va
    /// acá (es IsPaid). Null = sin sellos.</summary>
    [MaxLength(500)]
    public string? Sellos { get; set; }

    // ============================================================
    // ARCA — datos de la factura emitida (solo aplica si TipoComprobante in FA/FB/FC)
    // ============================================================
    /// <summary>"no_aplica" (X/PRO) | "pendiente" (rechazado o aún no emitido) | "autorizado" | "rechazado"</summary>
    [MaxLength(20)]
    public string ArcaEstado { get; set; } = "no_aplica";

    /// <summary>Código de Autorización Electrónica devuelto por ARCA (14 dígitos).</summary>
    [MaxLength(20)]
    public string? ArcaCae { get; set; }

    public DateTime? ArcaCaeVto { get; set; }

    /// <summary>Punto de venta usado para emitir (ej: 2).</summary>
    public int? ArcaPtoVta { get; set; }

    /// <summary>
    /// Certificado/CUIT (ArcaWebserviceAccount) con el que se emitió esta factura.
    /// NULL = se usó el CUIT del negocio por default (comportamiento histórico,
    /// una sola sociedad). Se guarda para saber con qué empresa se facturó y para
    /// que la Nota de Crédito use el mismo CUIT que la factura original.
    /// </summary>
    public int? ArcaWebserviceAccountId { get; set; }

    /// <summary>Número de comprobante asignado por ARCA (correlativo).</summary>
    public int? ArcaCbteNro { get; set; }

    /// <summary>1=Factura A, 6=Factura B, 11=Factura C — mapeado desde TipoComprobante.</summary>
    public int? ArcaCbteTipoNum { get; set; }

    /// <summary>Concepto AFIP: 1=Productos (default), 2=Servicios, 3=Productos y Servicios.
    /// Cuando es 2 o 3, ARCA exige las fechas de prestación (ConceptoServDesde/Hasta).</summary>
    public int Concepto { get; set; } = 1;

    /// <summary>Solo aplica si Concepto in (2,3). Fecha de inicio del período de prestación.</summary>
    public DateTime? ConceptoServDesde { get; set; }

    /// <summary>Solo aplica si Concepto in (2,3). Fecha de fin del período de prestación.
    /// Internamente se usa también como FchVtoPago al armar el SOAP a ARCA.</summary>
    public DateTime? ConceptoServHasta { get; set; }

    [MaxLength(1000)]
    public string? ArcaError { get; set; }

    /// <summary>Nota tipo "post-it" del admin pegada a esta venta (interna, no se imprime).
    /// Útil para marcar ventas que requieren atención, dejarse recordatorios, etc.</summary>
    [MaxLength(1000)]
    public string? PinNota { get; set; }

    /// <summary>Token aleatorio (~20 chars) para link publico /comprobante/{token}. Permite
    /// que el operador comparta el comprobante por WhatsApp/Email sin attachments — el cliente
    /// abre el link y ve el comprobante online + boton para descargar PDF. Generado al crear
    /// la venta; en ventas migradas viejas puede ser null hasta el primer share.</summary>
    [MaxLength(64)]
    public string? PublicToken { get; set; }

    /// <summary>Quien entrega la venta (Gabriel, Nacho, Maxi, Alexis, Miguel, Rodrigo, o
    /// "Logistica tercerizada"). Opcional. Aparece en el PDF para que el cliente/chofer sepa
    /// quien lleva la mercaderia. Pedido del usuario 2026-05-20.</summary>
    [MaxLength(100)]
    public string? EntregaPor { get; set; }

    /// <summary>Estado del flujo de Preparacion de Pedidos. null = la venta NO entro en el
    /// tablero de preparacion. Valores posibles: PARA_PREPARAR, EN_PREPARACION, LISTO,
    /// EN_CAMINO, ENTREGADO. El usuario decide cuando una venta entra al flujo apretando
    /// el boton "📦 A preparacion" en el listado de ventas. Pedido 2026-05-19.</summary>
    [MaxLength(20)]
    public string? EstadoPreparacion { get; set; }

    /// <summary>Cuando se cambio por ultima vez el EstadoPreparacion. Sirve para mostrar
    /// "armado hace X minutos" en el tablero.</summary>
    public DateTime? PreparacionUpdatedAt { get; set; }

    /// <summary>Si != null, la venta queda OCULTA del tablero de Preparacion aunque tenga
    /// PDF subido a Drive. Se setea desde el boton X individual o el boton "Limpiar tablero".
    /// La venta sigue existiendo y el PDF en Drive tambien — solo deja de mostrarse en
    /// /cafe/preparacion. Pedido 2026-05-28.</summary>
    public DateTime? PreparacionOcultoAt { get; set; }

    /// <summary>Ultima vez que se imprimio desde el tablero de Preparacion (boton mini impresora).
    /// Sirve para mostrar chip "Impreso hace X min" en la card. Pedido 2026-05-28.</summary>
    public DateTime? ImpresaAt { get; set; }
    /// <summary>Cuantas veces se imprimio desde el tablero. Permite reimprimir siempre.</summary>
    public int ImpresaCount { get; set; }

    /// <summary>Repartidor que entrego la venta (cuando lo marca desde /repartidor/{token}).
    /// Distinto de EntregaPor (que es el repartidor "asignado" antes del reparto).</summary>
    public int? EntregadoPorRepartidorId { get; set; }
    public DateTime? EntregadoAt { get; set; }

    /// <summary>2026-06-08: Comentario opcional que el repartidor escribe al marcar
    /// como entregado (ej: "lo dejé con el casero", "no había nadie y volví más tarde").
    /// Se muestra en la ficha de venta del admin.</summary>
    [MaxLength(500)]
    public string? ComentarioEntrega { get; set; }

    /// <summary>Importe Neto (sin IVA) que ARCA registró efectivamente. Guardamos lo que devuelve
    /// el FECAESolicitar para que el PDF reconstruya los totales sin lugar a interpretación.
    /// NULL en facturas viejas (pre-2026-05-15) que no guardaban esto — para esas se calcula
    /// fallback desde Subtotal/Total.</summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal? ArcaImpNeto { get; set; }

    /// <summary>Importe IVA que ARCA registró (=0 para Factura C).</summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal? ArcaImpIVA { get; set; }

    /// <summary>Importe Total (con IVA) que ARCA registró. Lo que el cliente declara en su CUIT.
    /// Es el valor que se imprime grande en el PDF del comprobante.</summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal? ArcaImpTotal { get; set; }

    // ============================================================
    // Trazabilidad Proforma → Factura
    // ============================================================
    /// <summary>Si esta venta fue creada a partir de otra (típicamente una proforma convertida a
    /// factura), guardamos el Id de la venta origen para mantener el vínculo. Null = es una venta
    /// creada desde cero.</summary>
    public int? OrigenVentaId { get; set; }
    /// <summary>Si esta venta fue convertida a factura (PRO o X que se transformó en FA/FB/FC),
    /// guardamos el Id de la factura resultante. Null = no se convirtió todavía.</summary>
    public int? FacturadaComoVentaId { get; set; }

    /// <summary>2026-06-09: si esta venta es una NOTA DE CREDITO (NCA/NCB/NCC), guardamos el
    /// Id de la factura original que estamos acreditando. Null = no es una NC.</summary>
    public int? VentaOrigenNcId { get; set; }
    /// <summary>2026-06-09: si esta venta es una FACTURA y ya se emitió una NC sobre ella,
    /// guardamos el Id de esa NC. Null = factura sin NC emitida. Sirve para mostrar el chip
    /// "ya tiene NC #X" en el listado y para evitar emitir NC duplicada.</summary>
    public int? NotaCreditoVentaId { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }

    /// <summary>ID del archivo en Google Drive cuando el PDF se subió. Null si nunca se subió.</summary>
    [MaxLength(100)]
    public string? DriveFileId { get; set; }

    /// <summary>Cuándo se subió el PDF a Google Drive. Null si nunca se subió.</summary>
    public DateTime? DriveSubidoAt { get; set; }

    /// <summary>Cuántas veces se subió el PDF a Drive. Permite mostrar visualmente si
    /// se re-subió (color/badge distinto en el botón de la tabla de ventas).
    /// 0 = nunca subido, 1 = normal, 2+ = re-subido (atención).</summary>
    public int DriveSubidasCount { get; set; }

    /// <summary>2026-06-03: marca que esta venta se EDITO despues de que ya estaba armada (LISTO/EN_CAMINO/ENTREGADO).
    /// Cuando se re-sube a Drive con este flag, la card en /cafe/preparacion muestra un chip "PEDIDO MODIFICADO"
    /// para avisar al armador. Se resetea a false cuando se marca como LISTO de nuevo (rearmado).</summary>
    public bool ModificadoDespuesDeArmar { get; set; }

    /// <summary>10/11/2026: quién tiene la venta abierta para modificarla ahora (cartel rojo "OJO" en
    /// Preparación). La pantalla de ventas lo renueva cada ~30 s (EditandoAt); si pasan 90 s sin
    /// renovar se da por terminado solo (cerró sin guardar, se cortó, etc.).</summary>
    [MaxLength(100)]
    public string? EditandoPor { get; set; }
    public DateTime? EditandoAt { get; set; }

    /// <summary>10/11/2026: desde cuándo hay cambios que los del depósito todavía no vieron (aviso
    /// amarillo "Osmar cambió este pedido"). Se lee del historial de la venta desde esta hora.
    /// Se limpia con "Entendido" o al marcarla LISTO.</summary>
    public DateTime? CambioAvisoDesde { get; set; }

    // ═══════════════════════════════════════════════════════════════════════
    //  ENTREGA CON FIRMA Y RECIBO (2026-06-22)
    // ═══════════════════════════════════════════════════════════════════════

    /// <summary>Se hereda de Cafe_Clientes.SolicitarFirmaEntrega al crear la venta. El operador puede
    /// destildarlo manualmente. Si true, cuando el repartidor confirma entrega le sale modal con firma + nombre.</summary>
    public bool SolicitarFirmaEntrega { get; set; } = false;

    /// <summary>Imagen de la firma del receptor en base64 (data URL). Se llena cuando el repartidor confirma con firma.</summary>
    [Column(TypeName = "nvarchar(max)")]
    public string? FirmaBase64 { get; set; }

    /// <summary>Nombre completo de quien recibe el pedido (lo que escribe el repartidor en el modal).</summary>
    [MaxLength(200)]
    public string? NombreReceptor { get; set; }

    /// <summary>DNI del receptor — campo preparado para usar a futuro, hoy no se pide pero queda en DB.</summary>
    [MaxLength(50)]
    public string? DniReceptor { get; set; }

    /// <summary>Momento exacto en que se confirmo la entrega con firma. Distinto a EntregadoAt (que es solo cambio de estado).</summary>
    public DateTime? EntregaFirmadaAt { get; set; }

    /// <summary>Si el repartidor salto la firma (cliente no estaba / no quiso firmar), aca queda el motivo escrito.</summary>
    [MaxLength(300)]
    public string? MotivoSinFirma { get; set; }

    /// <summary>Si el cliente tiene email cargado, se le manda automaticamente el recibo PDF al confirmar entrega.
    /// Esta columna marca cuando se envio (o null si no se envio aun).</summary>
    public DateTime? ReciboEntregaEnviadoAt { get; set; }

    public ICollection<CafeVentaItem> Items { get; set; } = new List<CafeVentaItem>();
}

[Table("Cafe_VentaItems")]
public class CafeVentaItem
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public int Id { get; set; }

    public int VentaId { get; set; }

    [ForeignKey(nameof(VentaId))]
    public CafeVenta? VentaNav { get; set; }

    /// <summary>FK a Cafe_Productos. Nullable porque los items de "concepto libre"
    /// (servicios, otros conceptos manuales que no están en el catálogo) no apuntan
    /// a un producto del inventario.</summary>
    public int? ProductoId { get; set; }

    [ForeignKey(nameof(ProductoId))]
    public CafeProducto? ProductoNav { get; set; }

    /// <summary>Si es true, este item es un "concepto libre" (descripción + precio cargado
    /// a mano, sin producto del catálogo). En ese caso ProductoId es null y no descuenta stock.</summary>
    public bool EsConceptoLibre { get; set; }

    /// <summary>2026-06-01: FK a Cafe_Kits. Si tiene valor, este item es un "producto compuesto"
    /// (kit): se vende como 1 línea con el nombre del kit, pero al descontar stock se mueven
    /// los componentes del kit (Cafe_KitItems × Cantidad). Mutuamente exclusivo con ProductoId
    /// (los kits no tienen un ProductoId propio).</summary>
    public int? KitId { get; set; }

    [ForeignKey(nameof(KitId))]
    public CafeKit? KitNav { get; set; }

    /// <summary>2026-06-05: FK a Cafe_Servicios. Si tiene valor, este item es un servicio
    /// (envio, mano de obra, instalacion, etc). No descuenta stock. Mutuamente exclusivo
    /// con ProductoId y KitId. La categoria se setea a "SERVICIO".</summary>
    public int? ServicioId { get; set; }

    [ForeignKey(nameof(ServicioId))]
    public CafeServicio? ServicioNav { get; set; }

    /// <summary>2026-06-08: FK a Cafe_Combos. Si este item proviene de un "combo" agregado en la venta
    /// (botón "Agregar combo" o producto compuesto buscado por SKU), marca el origen.
    /// Se usa SOLO para presentación: en el PDF/factura los items con mismo ComboOrigenId se
    /// agrupan en UNA línea con el nombre del combo (el cliente no ve el desglose).
    /// En la pantalla de carga y en /cafe/preparacion siguen viéndose desglosados.
    /// Las ventas viejas (sin combo en este flujo) quedan en NULL y se muestran como siempre.</summary>
    public int? ComboOrigenId { get; set; }

    [ForeignKey(nameof(ComboOrigenId))]
    public CafeCombo? ComboOrigenNav { get; set; }

    [Required, MaxLength(200)]
    public string ProductoNombreSnapshot { get; set; } = string.Empty;

    [Required, MaxLength(20)]
    public string Categoria { get; set; } = "CAFE"; // CAFE | OTROS | LIBRE

    [Required, MaxLength(20)]
    public string Formato { get; set; } = "1KG"; // 1KG | MEDIO | CUARTO | UNIT

    public int Cantidad { get; set; }

    [Column(TypeName = "decimal(18,2)")] public decimal PrecioUnitario { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal CostoUnitario { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal Subtotal { get; set; }
    [Column(TypeName = "decimal(18,3)")] public decimal GramosDescontados { get; set; }

    /// <summary>Tipo de molienda (solo CAFE): "EN GRANOS" | "MOLIDO FILTRO" | "MOLIDO EXPRESS" | "MOLIDO CAFETERA ITALIANA" | etc. | null = sin especificar. 2026-06-08: corregido "ESPRESS"→"EXPRESS".</summary>
    [MaxLength(30)]
    public string? Molienda { get; set; }

    /// <summary>Si el producto va en envase doy pack. Aparece como 'd.p.' al lado del nombre en el comprobante.</summary>
    public bool EsDoyPack { get; set; }

    /// <summary>Si el producto va en envase plateado. Default: false = envase negro.
    /// Solo aplica si NO está marcado EsDoyPack (son mutuamente excluyentes en la UI).</summary>
    public bool EsEnvasePlateado { get; set; }

    /// <summary>Descuento porcentual aplicado a esta linea (0-100). 0 = sin descuento.</summary>
    [Column(TypeName = "decimal(5,2)")]
    public decimal DescuentoPct { get; set; }
}
