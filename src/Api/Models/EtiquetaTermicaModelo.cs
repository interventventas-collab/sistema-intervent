using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Api.Models;

/// <summary>
/// 2026-12-26: modelo guardado del editor de etiquetas térmicas (/etiquetas). Compartido por todos.
/// Medidas en milímetros. Troquel = alto del talón de arriba (0 = sin troquel). Diseno = JSON con los
/// elementos dibujados; lo escribe y lo lee solo js/etiquetas-editor.js.
/// </summary>
[Table("Etiquetas_Modelos")]
public class EtiquetaTermicaModelo
{
    [Key]
    public int Id { get; set; }

    [Required, MaxLength(100)]
    public string Nombre { get; set; } = "";

    [Column(TypeName = "decimal(6,1)")]
    public decimal Ancho { get; set; }
    [Column(TypeName = "decimal(6,1)")]
    public decimal Alto { get; set; }
    [Column(TypeName = "decimal(6,1)")]
    public decimal Troquel { get; set; }

    [Required]
    public string Diseno { get; set; } = "[]";

    /// <summary>Sube en cada guardado: si dos personas editan a la vez, la segunda no pisa a la primera.</summary>
    [ConcurrencyCheck]
    public int Version { get; set; } = 1;

    public bool Activo { get; set; } = true;

    [MaxLength(100)]
    public string? CreadoPor { get; set; }
    [MaxLength(100)]
    public string? EditadoPor { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
