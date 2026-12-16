using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Api.Models;

[Table("Cafe_Cobranzas")]
public class CafeCobranza
{
    [Key]
    public int Id { get; set; }

    /// <summary>Numero correlativo del recibo (ej: 0100-00000001).</summary>
    [Required, MaxLength(20)]
    public string Numero { get; set; } = string.Empty;

    public DateTime Fecha { get; set; } = DateTime.UtcNow;

    /// <summary>2026-06-06: Nullable para permitir cobrar ventas "ocasionales" (sin cliente
    /// del catálogo). Cuando es null, la cobranza esta asociada solo a la venta via
    /// CafeCobranzaComprobante.VentaId, y el snapshot del nombre se lee desde la venta.</summary>
    public int? ClienteId { get; set; }
    [ForeignKey(nameof(ClienteId))]
    public CafeCliente? Cliente { get; set; }

    /// <summary>Total cobrado (suma de los medios de pago).</summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal Total { get; set; }

    /// <summary>Retenciones sufridas (concepto generico "Retenciones"). Cancela saldo igual aunque no entra a caja.</summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal Retenciones { get; set; }

    [MaxLength(100)]
    public string? Operador { get; set; }

    [MaxLength(500)]
    public string? Observaciones { get; set; }

    /// <summary>VIGENTE | ANULADA</summary>
    [Required, MaxLength(20)]
    public string Estado { get; set; } = "VIGENTE";

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }

    public List<CafeCobranzaComprobante> Comprobantes { get; set; } = new();
    public List<CafeCobranzaMedio> Medios { get; set; } = new();
}

[Table("Cafe_CobranzasComprobantes")]
public class CafeCobranzaComprobante
{
    [Key]
    public int Id { get; set; }

    public int CobranzaId { get; set; }
    [ForeignKey(nameof(CobranzaId))]
    public CafeCobranza? Cobranza { get; set; }

    /// <summary>VentaId nullable: si es NULL = cobranza "a cuenta" (no asignada a una venta puntual).</summary>
    public int? VentaId { get; set; }
    [ForeignKey(nameof(VentaId))]
    public CafeVenta? Venta { get; set; }

    /// <summary>2026-08-27: si la cobranza paga una RESERVA DE ALQUILER en vez de una venta.
    /// Excluyente con VentaId: una imputacion es de una venta o de una reserva, nunca de las dos.
    /// Las reservas se vuelven cobrables cuando se les emite la factura (decision de Osmar 27/08).</summary>
    public int? ReservaId { get; set; }

    public AlqReserva? Reserva { get; set; }

    /// <summary>2026-10-06: si la cobranza paga la cuota de una MAQUINA FINANCIADA (Cafe_Comodatos).
    /// Excluyente con VentaId y ReservaId. 🚨 NO es "a cuenta" aunque VentaId y ReservaId vengan null:
    /// todo lo que arma "a cuenta" tiene que mirar tambien ComodatoId (el mismo bug ya paso con alquileres).</summary>
    public int? ComodatoId { get; set; }

    public CafeComodato? Comodato { get; set; }

    /// <summary>Siempre en PESOS (asi todos los totales y reportes siguen en pesos).
    /// Si la maquina es en dolares: Importe = ImporteUsd × dolar del dia.</summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal Importe { get; set; }

    /// <summary>2026-10-06: solo para maquinas en dolares — los USD que se le descuentan a la maquina.</summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal? ImporteUsd { get; set; }

    /// <summary>16/12/2026: lo que el cliente pagó de más y NOS QUEDAMOS nosotros (elección del operador al
    /// cobrar). 🚨 NO es "a cuenta" aunque VentaId, ReservaId y ComodatoId vengan null: no le da saldo a
    /// favor al cliente. Todo lo que arma "a cuenta" tiene que mirar también este campo.</summary>
    public bool NosLoQuedamos { get; set; }
}

[Table("Cafe_CobranzasMedios")]
public class CafeCobranzaMedio
{
    [Key]
    public int Id { get; set; }

    public int CobranzaId { get; set; }
    [ForeignKey(nameof(CobranzaId))]
    public CafeCobranza? Cobranza { get; set; }

    public int CajaId { get; set; }
    [ForeignKey(nameof(CajaId))]
    public CafeCaja? Caja { get; set; }

    /// <summary>Siempre en PESOS. En la caja "Dólares (efectivo)" es ImporteUsd × CotizacionUsd.</summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal Importe { get; set; }

    /// <summary>2026-10-06: solo caja EFECTIVO_USD — los dolares que entraron de verdad. El saldo de esa
    /// caja se cuenta en dolares con esto, no con Importe.</summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal? ImporteUsd { get; set; }

    /// <summary>2026-10-06: el dolar del dia con el que se paso a pesos (solo caja EFECTIVO_USD).</summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal? CotizacionUsd { get; set; }

    /// <summary>Nro de transferencia, nro de operacion MP, destinatario V, etc.</summary>
    [MaxLength(200)]
    public string? Referencia { get; set; }

    /// <summary>Si el medio fue un cheque, apunta al registro creado en Cafe_Cheques.</summary>
    public int? ChequeId { get; set; }

    // ── Cobro REDIRIGIDO (05/09/2026) ────────────────────────────────────────────────────────
    // El cliente paga, pero la plata se la queda un empleado y le cuenta como pago. Es UNA sola
    // operación: entra la cobranza y sale el pago al mismo tiempo. Antes se cargaba sólo la mitad
    // (la entrada), y por eso la caja "V" habia juntado $27.316.100 que no existian.

    /// <summary>El empleado de NÓMINA que se queda con la plata.</summary>
    public int? RedirigidoEmpleadoId { get; set; }

    /// <summary>Contra qué se imputa: "viajes" o "sueldo".</summary>
    [MaxLength(10)]
    public string? RedirigidoDestino { get; set; }

    /// <summary>El pago que se generó (Viajes_Pagos o Nom_Pagos), para poder deshacerlo.</summary>
    public int? RedirigidoPagoId { get; set; }

    /// <summary>El renglón que cierra la caja de paso, para que quede en cero.</summary>
    public int? RedirigidoMovimientoId { get; set; }

    // ── 09/09/2026: el destinatario también puede ser un PROVEEDOR ───────────────────────────
    // Mismo circuito que con un empleado: el cliente paga, la plata se la queda el proveedor y
    // le cancela lo que le debemos. Se distingue por RedirigidoDestino = "proveedor", y en ese
    // caso RedirigidoPagoId guarda el id del Cafe_PagosProveedor generado.

    /// <summary>El proveedor que se queda con la plata (solo los que tienen AceptaRedirigido).</summary>
    public int? RedirigidoProveedorId { get; set; }

    /// <summary>Contra qué factura de compra se imputa. NULL = "a cuenta" — que es el caso normal
    /// hoy, porque todavía no se cargan las compras. El saldo del proveedor sale igual: la cuenta
    /// corriente se lleva por totales, no factura por factura.</summary>
    public int? RedirigidoCompraId { get; set; }
    [ForeignKey(nameof(ChequeId))]
    public CafeCheque? Cheque { get; set; }
}
