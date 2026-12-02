using System.ComponentModel.DataAnnotations.Schema;

namespace Api.Models;

/// <summary>
/// 2026-12-02: "Vuelven al depósito". Una venta de MeLi que se canceló DESPUÉS de despacharse (el comprador
/// la devolvió) o que el correo no pudo entregar. Guarda todo lo que MeLi informa de la devolución (reclamo,
/// motivo, envío de vuelta, mensajes) y lo que hizo el depósito al recibirla.
/// El stock se suma SOLO cuando alguien confirma "Llegó bien" (puede llegar roto, o no volver nunca).
/// </summary>
[Table("Meli_Devoluciones")]
public class MeliDevolucion
{
    public int Id { get; set; }
    public long MeliOrderId { get; set; }
    public int MeliAccountId { get; set; }
    public string ItemId { get; set; } = "";
    public string? ItemTitle { get; set; }
    public int Cantidad { get; set; }
    public decimal UnitPrice { get; set; }
    public string? BuyerNickname { get; set; }
    public DateTime VentaFecha { get; set; }          // como viene en MeliOrders.DateCreated (hora AR)
    public long? PackId { get; set; }
    public long? ShippingId { get; set; }
    /// <summary>DEVOLUCION (cancelada después de despachar) | NO_ENTREGADO (el correo no la entregó)</summary>
    public string Origen { get; set; } = "DEVOLUCION";
    public DateTime? EntregadaCompradorAt { get; set; } // UTC

    // Reclamo
    public long? ClaimId { get; set; }
    public string? ClaimTipo { get; set; }
    public string? ClaimEstado { get; set; }
    public string? ReasonId { get; set; }
    public string? ReasonTexto { get; set; }
    public int? CantidadReclamada { get; set; }
    public DateTime? ReclamoAt { get; set; }          // UTC
    public string? Resolucion { get; set; }
    public string? ResueltoPor { get; set; }
    public DateTime? ResueltoAt { get; set; }         // UTC
    public bool? Cobertura { get; set; }
    public bool? ConDevolucion { get; set; }          // el reclamo tiene devolución física

    // Devolución (envío de vuelta)
    public long? ReturnId { get; set; }
    public string? ReturnEstado { get; set; }
    public string? PlataEstado { get; set; }
    public long? VueltaShipmentId { get; set; }
    public string? VueltaTracking { get; set; }
    public string? VueltaDestino { get; set; }
    public DateTime? VueltaCreadaAt { get; set; }     // UTC
    public DateTime? VueltaSalioAt { get; set; }      // UTC
    public DateTime? VueltaLlegoAt { get; set; }      // UTC

    public string? MensajesJson { get; set; }

    // Lo que hizo el depósito
    /// <summary>POR_RECIBIR | RECIBIDO | ROTO | NO_VUELVE</summary>
    public string Estado { get; set; } = "POR_RECIBIR";
    public int? CantidadOk { get; set; }
    public string? ConfirmadoPor { get; set; }
    public DateTime? ConfirmadoAt { get; set; }
    public string? Nota { get; set; }

    public DateTime? SyncAt { get; set; }
    public string? SyncError { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
}
