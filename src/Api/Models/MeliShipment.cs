using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Api.Models;

[Table("MeliShipments")]
public class MeliShipment
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public int Id { get; set; }

    public long MeliShipmentId { get; set; }
    public int MeliAccountId { get; set; }

    [ForeignKey(nameof(MeliAccountId))]
    public MeliAccount? MeliAccount { get; set; }

    public long? MeliOrderId { get; set; }

    [MaxLength(40)] public string? Status { get; set; }
    [MaxLength(40)] public string? Substatus { get; set; }
    [MaxLength(30)] public string? LogisticType { get; set; }
    /// <summary>Modo de envio segun MeLi: me1 (manda el vendedor), me2, custom, not_specified.</summary>
    [MaxLength(30)] public string? Mode { get; set; }
    [MaxLength(60)] public string? TrackingNumber { get; set; }

    [MaxLength(200)] public string? ReceiverName { get; set; }
    [MaxLength(50)] public string? ReceiverPhone { get; set; }
    /// <summary>Nickname del comprador en MeLi (para cotejar con el panel).</summary>
    [MaxLength(100)] public string? BuyerNickname { get; set; }

    [MaxLength(300)] public string? AddressLine { get; set; }
    [MaxLength(200)] public string? StreetName { get; set; }
    [MaxLength(20)] public string? StreetNumber { get; set; }
    [MaxLength(150)] public string? Neighborhood { get; set; }
    [MaxLength(150)] public string? City { get; set; }
    [MaxLength(150)] public string? State { get; set; }
    [MaxLength(20)] public string? ZipCode { get; set; }

    [Column(TypeName = "decimal(10,7)")] public decimal? Latitude { get; set; }
    [Column(TypeName = "decimal(10,7)")] public decimal? Longitude { get; set; }
    [MaxLength(50)] public string? GeolocationType { get; set; }

    [MaxLength(500)] public string? Comment { get; set; }

    /// <summary>2026-09-02: tipo de domicilio segun MercadoLibre — "residential" o "business".
    /// Es lo que en la etiqueta del Flex se imprime como COMERCIAL. Sirve para saber con que se va
    /// a encontrar el repartidor y para armar la ruta (los comercios cierran al mediodia).</summary>
    [MaxLength(20)] public string? DeliveryPreference { get; set; }
    [MaxLength(500)] public string? ItemsSummary { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal? OrderTotal { get; set; }

    public DateTime? DateCreated { get; set; }
    public DateTime? DateReadyToShip { get; set; }
    public DateTime? DateShipped { get; set; }
    public DateTime? DateDelivered { get; set; }
    public DateTime? EstimatedDeliveryFinal { get; set; }
    public DateTime? EstimatedDeliveryLimit { get; set; }

    /// <summary>Estado interno para la pantalla de mapeo: pending | en_ruta | entregado | no_encontrado | reprogramado.</summary>
    [MaxLength(30)] public string InternalStatus { get; set; } = "pending";

    public string? Notes { get; set; }

    public DateTime LastSyncedAt { get; set; } = DateTime.UtcNow;

    /// <summary>2026-06-16: cuando posteamos el link de Google Maps como nota interna en la
    /// orden de MeLi (para el repartidor). Si esta seteado no volvemos a postear (evita duplicar).</summary>
    public DateTime? MapsNoteSentAt { get; set; }

    /// <summary>2026-07-17: cuando posteamos el TELEFONO del comprador como nota en la orden de MeLi.
    /// MeLi ofusca el telefono hasta que el envio avanza; en cuanto aparece, lo dejamos escrito en la
    /// nota de la venta (una sola vez). Si esta seteado no volvemos a postear (evita duplicar).</summary>
    public DateTime? PhoneNoteSentAt { get; set; }

    /// <summary>2026-06-17: repartidor (Cafe_Repartidores.Id) al que el admin le asigna esta orden ME1
    /// desde /me1/entregas. El repartidor ve sus ME1 pendientes en /mis-pedidos y las marca entregadas
    /// con doble confirmacion (impacta en MeLi instantaneamente — no es reversible).</summary>
    public int? RepartidorAsignadoId { get; set; }

    /// <summary>2026-06-17: repartidor que efectivamente marco la entrega desde el celu. Puede ser distinto
    /// del asignado si se reasignaron caminos.</summary>
    public int? EntregadoPorRepartidorId { get; set; }

    /// <summary>2026-06-17: cuando el repartidor toco "Entregue" desde /mis-pedidos.</summary>
    public DateTime? EntregadoPorRepartidorAt { get; set; }

    /// <summary>28/12/2026: ME1 — quién recibió el paquete, lo carga el repartidor al marcar entregado.
    /// Queda solo en el sistema: a MercadoLibre no se le manda.</summary>
    [MaxLength(100)] public string? RecibioNombre { get; set; }
    [MaxLength(20)] public string? RecibioDni { get; set; }

    /// <summary>2026-11-18: ME1 — día (Argentina) en que sale del depósito, elegido al imprimir la etiqueta
    /// ("¿Sale hoy?"). Ese día a la mañana el job Me1Avisos le avisa a MeLi "En camino".</summary>
    public DateTime? Me1SaleFecha { get; set; }

    /// <summary>2026-11-18: ME1 — último día (Argentina) en que se le avisó a MeLi "Salió a distribución",
    /// para no repetirlo en el mismo día (y volver a mandarlo si se reintenta otro día).</summary>
    public DateTime? Me1SalioDistribucionFecha { get; set; }

    /// <summary>2026-11-18: ME1 — cuándo se avisó la última visita fallida (no estaba, dirección mal,
    /// no había quien reciba, zona peligrosa). Ese día ya no cuenta como "sin marcar".</summary>
    public DateTime? Me1VisitaFallidaAt { get; set; }
}
