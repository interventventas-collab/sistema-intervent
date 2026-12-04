using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Api.Models;

[Table("Alq_Reservas")]
public class AlqReserva
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public int Id { get; set; }

    [Required, MaxLength(20)]
    public string Numero { get; set; } = string.Empty;

    // 2026-07-02: ClienteId apunta a la base de clientes GENERAL (Cafe_Clientes), unificado con ventas.
    public int ClienteId { get; set; }

    [ForeignKey(nameof(ClienteId))]
    public CafeCliente? ClienteNav { get; set; }

    public DateTime FechaEntrega { get; set; }
    public DateTime FechaRetiro { get; set; }

    /// <summary>Día del evento en sí (la fiesta). Suele caer entre la entrega y el retiro. Opcional.</summary>
    public DateTime? FechaEvento { get; set; }

    [MaxLength(8)]
    public string? HoraInicio { get; set; }

    [MaxLength(8)]
    public string? HoraFin { get; set; }

    // 2026-12-04: horario y comentario de la ENTREGA y del RETIRO (opcionales). HoraInicio/HoraFin son del evento.
    // Ojo: ComentarioEntrega/ComentarioRetiro son otra cosa (lo que escribe el repartidor al terminar).
    [MaxLength(8)]
    public string? HoraEntrega { get; set; }
    [MaxLength(8)]
    public string? HoraRetiro { get; set; }
    [MaxLength(300)]
    public string? NotaEntrega { get; set; }
    [MaxLength(300)]
    public string? NotaRetiro { get; set; }
    /// <summary>Comentario corto del evento. Los tres (entrega, evento, retiro) salen en el comprobante.</summary>
    [MaxLength(300)]
    public string? NotaEvento { get; set; }
    /// <summary>true = no cargaron la entrega: FechaEntrega es un día estimado que no se muestra (ver AlqTexto).</summary>
    public bool EntregaSinFecha { get; set; }
    public bool RetiroSinFecha { get; set; }

    [MaxLength(300)]
    public string? DireccionEvento { get; set; }

    /// <summary>2026-09-17: dirección que se IMPRIME en el papel de la reserva, con la localidad de la
    /// ficha sumada. No se guarda: se arma al imprimir (AlqReservasController.CompletarDireccionImpresa).</summary>
    [NotMapped]
    public string? DireccionImpresa { get; set; }

    /// <summary>Link de Google Maps del lugar del evento (pin exacto). Opcional. 2026-07-02.</summary>
    [MaxLength(500)]
    public string? MapeoLink { get; set; }

    [Column(TypeName = "decimal(10,7)")]
    public decimal? LatitudEvento { get; set; }

    [Column(TypeName = "decimal(10,7)")]
    public decimal? LongitudEvento { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal MontoTotal { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal Sena { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal Descuento { get; set; }

    [MaxLength(30)]
    public string Estado { get; set; } = "reservado";

    /// <summary>
    /// 2026-09-10: dias cobrados. Viene heredado del presupuesto; en la reserva solo se recalcula si
    /// se estan usando los precios por renglon (en modo "solo total" el sistema no sabe cuanto vale
    /// cada cosa). Aparte de FechaEntrega/FechaRetiro, que son logistica.
    /// </summary>
    public int Dias { get; set; } = 1;

    /// <summary>Observaciones que SÍ se imprimen en el comprobante de la reserva.</summary>
    [MaxLength(1000)]
    public string? Notas { get; set; }

    /// <summary>Notas internas: solo para uso del equipo, NUNCA se imprimen. 2026-08-05.</summary>
    [MaxLength(1000)]
    public string? NotasInternas { get; set; }

    /// <summary>Forma de pago de la reserva (Efectivo, Transferencia, etc.). 2026-07-04.</summary>
    [MaxLength(30)]
    public string? FormaPago { get; set; }

    // ===== QR + Repartidor (2026-06-26) =====
    /// <summary>Token publico para el QR del comprobante: lleva a /alquiler/{token}.</summary>
    [MaxLength(64)]
    public string? PublicToken { get; set; }

    /// <summary>Monto cobrado en mano por repartidores (cobranzas aprobadas). Baja el saldo.</summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal MontoCobrado { get; set; }

    public int? EntregadoPorRepartidorId { get; set; }
    [ForeignKey(nameof(EntregadoPorRepartidorId))]
    public CafeRepartidor? EntregadoPorRepartidor { get; set; }
    public DateTime? EntregadoAt { get; set; }
    [MaxLength(500)]
    public string? ComentarioEntrega { get; set; }

    public int? RetiradoPorRepartidorId { get; set; }
    [ForeignKey(nameof(RetiradoPorRepartidorId))]
    public CafeRepartidor? RetiradoPorRepartidor { get; set; }
    public DateTime? RetiradoAt { get; set; }
    [MaxLength(500)]
    public string? ComentarioRetiro { get; set; }

    // ============================================================
    // ARCA — facturación electrónica de la reserva (2026-07-04)
    // Mismo esquema que CafeVenta. Aditivo: una reserva sin facturar queda en "no_aplica".
    // ============================================================
    /// <summary>Tipo de comprobante: "X" (sin facturar/remito) | FA | FB | FC.</summary>
    [MaxLength(10)]
    public string TipoComprobante { get; set; } = "X";

    /// <summary>Condición IVA del cliente receptor: CF | RI | MO | EX.</summary>
    [MaxLength(20)]
    public string CondicionIva { get; set; } = "CF";

    /// <summary>Concepto AFIP: 1=Productos, 2=Servicios (default alquiler), 3=Mixto.</summary>
    public int Concepto { get; set; } = 2;

    /// <summary>2026-07-06: si es true, la factura sale en UN SOLO renglón (resumen de los equipos) + el total,
    /// en vez del desglose por equipo. También hace que el total AFIP sea el MontoTotal de la reserva.</summary>
    public bool FacturaResumida { get; set; }

    /// <summary>Texto del renglón resumen. Si está vacío se arma solo con los equipos ("180 SILLAS + 38 MESA...").</summary>
    [MaxLength(500)]
    public string? ResumenDescripcion { get; set; }

    /// <summary>"no_aplica" (X) | "pendiente" | "autorizado" | "rechazado".</summary>
    [MaxLength(20)]
    public string ArcaEstado { get; set; } = "no_aplica";

    [MaxLength(20)]
    public string? ArcaCae { get; set; }
    public DateTime? ArcaCaeVto { get; set; }
    /// <summary>Fecha de emisión que ARCA registró (para el PDF y el QR fiscal).</summary>
    public DateTime? ArcaFecha { get; set; }
    public int? ArcaPtoVta { get; set; }

    /// <summary>Certificado/CUIT (ArcaWebserviceAccount) con el que se emitió.</summary>
    public int? ArcaWebserviceAccountId { get; set; }

    public int? ArcaCbteNro { get; set; }
    /// <summary>1=FA, 6=FB, 11=FC.</summary>
    public int? ArcaCbteTipoNum { get; set; }

    [MaxLength(1000)]
    public string? ArcaError { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal? ArcaImpNeto { get; set; }
    [Column(TypeName = "decimal(18,2)")]
    public decimal? ArcaImpIVA { get; set; }
    [Column(TypeName = "decimal(18,2)")]
    public decimal? ArcaImpTotal { get; set; }

    // ============================================================
    // NOTA DE CREDITO que ANULA la factura de arriba (2026-08-27)
    // Una factura con CAE no se puede borrar ni cambiar de empresa: la unica forma de revertirla
    // es emitir una NC contra ARCA apuntando al comprobante original (CbtesAsoc).
    // ============================================================
    /// <summary>"no_aplica" | "pendiente" (ARCA la rechazo) | "autorizado".</summary>
    [MaxLength(20)]
    public string NcEstado { get; set; } = "no_aplica";

    [MaxLength(20)]
    public string? NcCae { get; set; }
    public DateTime? NcCaeVto { get; set; }
    /// <summary>Fecha de emision que registro ARCA (para el PDF y el QR fiscal de la NC).</summary>
    public DateTime? NcFecha { get; set; }
    public int? NcPtoVta { get; set; }
    public int? NcCbteNro { get; set; }
    /// <summary>3=NC A, 8=NC B, 13=NC C.</summary>
    public int? NcCbteTipoNum { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal? NcImpNeto { get; set; }
    [Column(TypeName = "decimal(18,2)")]
    public decimal? NcImpIVA { get; set; }
    [Column(TypeName = "decimal(18,2)")]
    public decimal? NcImpTotal { get; set; }

    [MaxLength(1000)]
    public string? NcError { get; set; }

    /// <summary>Por que se anulo (lo escribe el operador). Sale impreso en la NC.</summary>
    [MaxLength(300)]
    public string? NcMotivo { get; set; }

    public DateTime? NcEmitidaAt { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }

    public ICollection<AlqReservaItem> Items { get; set; } = new List<AlqReservaItem>();
}

[Table("Alq_ReservaItems")]
public class AlqReservaItem
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public int Id { get; set; }

    public int ReservaId { get; set; }

    [ForeignKey(nameof(ReservaId))]
    public AlqReserva? ReservaNav { get; set; }

    // 2026-07-06: nullable — un item puede ser de "descripción libre" (texto), sin equipo del catálogo.
    public int? EquipoId { get; set; }

    /// <summary>
    /// 2026-09-10: si este renglón se multiplica por los días cobrados. Los equipos del catálogo sí;
    /// los renglones escritos a mano (el típico "Flete Morón") no — el flete se cobra una sola vez.
    /// Se puede cambiar renglón por renglón desde la pantalla.
    /// </summary>
    public bool MultiplicaPorDias { get; set; } = true;

    [ForeignKey(nameof(EquipoId))]
    public AlqEquipo? EquipoNav { get; set; }

    /// <summary>Texto libre cuando el item NO es un equipo del catálogo (ej: "Flete especial", "Mantelería"). 2026-07-06.</summary>
    [MaxLength(300)]
    public string? Descripcion { get; set; }

    public int Cantidad { get; set; }

    /// <summary>18/11/2026: cuántas de estas ya volvieron ("Volvió parte…" en Pendientes de retiro).
    /// Mientras sea menor que Cantidad, lo que falta sigue contando como "en la calle".</summary>
    public int CantidadDevuelta { get; set; }

    [Column(TypeName = "decimal(18,2)")]
    public decimal PrecioUnitario { get; set; }
}
