using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Api.Models;

/// <summary>15/12/2026: quién tuvo cada alquiler y de quién pasó a quién (entrega y retiro). Lo escribe solo
/// AppDbContext al guardar (AlqRepartoRecorder): al reasignar se borra la carga anterior y se perdía el dato.</summary>
[Table("Alq_RepartoHistorial")]
public class AlqRepartoHistorial
{
    [Key] public int Id { get; set; }
    public int ReservaId { get; set; }
    [MaxLength(100)] public string? Quien { get; set; }
    /// <summary>compu | celu | mapeo | sistema</summary>
    [MaxLength(20)] public string? Desde { get; set; }
    [Required, MaxLength(500)] public string Detalle { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
