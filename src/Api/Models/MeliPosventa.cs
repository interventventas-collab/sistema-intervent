using System.ComponentModel.DataAnnotations.Schema;

namespace Api.Models;

/// <summary>
/// 2026-12-31: "Posventa MeLi". Un mensaje de comprador sin responder o un reclamo abierto. El sistema solo AVISA:
/// se responde en MercadoLibre. La fila se cierra sola cuando MeLi dice que ya se contestó o se cerró el reclamo.
/// Todas las fechas en UTC.
/// </summary>
[Table("Meli_Posventa")]
public class MeliPosventa
{
    public int Id { get; set; }
    public int MeliAccountId { get; set; }
    /// <summary>MENSAJE | RECLAMO</summary>
    public string Tipo { get; set; } = "MENSAJE";
    /// <summary>MENSAJE: pack (o venta si no tiene pack). RECLAMO: número de reclamo.</summary>
    public long Clave { get; set; }
    /// <summary>Venta o pack al que pertenece (para buscar producto y comprador, y armar el link).</summary>
    public long? VentaId { get; set; }
    public string Texto { get; set; } = "";
    /// <summary>Solo reclamos: en qué está, según MeLi ("Devolución en preparación").</summary>
    public string? Situacion { get; set; }
    /// <summary>Solo reclamos: complainant (comprador) | respondent (nosotros) | mediator (MeLi).</summary>
    public string? Responsable { get; set; }
    public bool NosToca { get; set; } = true;
    public DateTime Desde { get; set; }
    public DateTime? UltimoAt { get; set; }
    public DateTime? VenceAt { get; set; }
    public bool Abierto { get; set; } = true;
    /// <summary>"No hace falta responder": oculta hasta que el comprador escriba después de esta fecha.</summary>
    public DateTime? DescartadoHasta { get; set; }
    public string? DescartadoPor { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
