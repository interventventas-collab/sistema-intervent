using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Api.Models;

/// <summary>30/11/2026: un movimiento de DINA (ahorro). TODO lo que importa va cifrado en DatosEnc
/// (JSON con fecha, ingreso/retiro, green/argentos, cantidad, ubicación y nota) con la clave de Nitro.</summary>
[Table("Dina_Movimientos")]
public class DinaMovimiento
{
    [Key]
    public int Id { get; set; }
    public string DatosEnc { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    [MaxLength(120)]
    public string? CreatedBy { get; set; }
    public DateTime? UpdatedAt { get; set; }
}
