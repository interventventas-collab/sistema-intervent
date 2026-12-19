using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Api.Models;

/// <summary>
/// 19/12/2026: plata que un empleado recibió de más y queda A CUENTA de lo próximo que se le pague.
/// Nace cuando un pago, una redirigida o un descuento supera lo que se le debe y se elige "dejarlo a cuenta".
/// Se gasta con pagos de Nom_Pagos que apuntan acá (ACuentaId): lo disponible es Monto − la suma de esos pagos.
/// </summary>
[Table("Nom_ACuenta")]
public class NomACuenta
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public int Id { get; set; }
    public int EmpleadoId { get; set; }
    [Column(TypeName = "date")]
    public DateTime Fecha { get; set; }
    [Column(TypeName = "decimal(18,2)")]
    public decimal Monto { get; set; }
    [Required, MaxLength(50)]
    public string Metodo { get; set; } = "efectivo";
    [MaxLength(500)]
    public string? Detalle { get; set; }
    public int? CajaId { get; set; }
    public int? CajaMovimientoId { get; set; }
    /// <summary>Une las partes de una misma plata (ej. $380.000 = sueldo + aguinaldo + a cuenta).</summary>
    public Guid? Grupo { get; set; }
    /// <summary>Si vino de una cobranza redirigida: el medio. Al anular la cobranza se deshace todo.</summary>
    public int? CobranzaMedioId { get; set; }
    [MaxLength(120)]
    public string? CargadoPor { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
