using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Api.Models;

/// <summary>
/// 2026-12-16: variedad de café CRUDO (verde) que se controla por BOLSAS. Es solo control interno:
/// no es un producto, no se vende, no va a MeLi y no toca las tolvas del tostado.
/// Sube con "Compré", baja con "Tosté" (admite medias bolsas) y se corrige al contar.
/// </summary>
[Table("Cafe_Crudos")]
public class CafeCrudo
{
    public int Id { get; set; }
    /// <summary>Lo que se estampa en el dibujo de la bolsa.</summary>
    [Required, MaxLength(30)] public string Nombre { get; set; } = "";
    [Column(TypeName = "decimal(6,2)")] public decimal KgBolsa { get; set; } = 60m;
    /// <summary>ConcurrencyCheck: si dos personas cargan a la vez, la segunda tiene que repetir (no se pisa).</summary>
    [ConcurrencyCheck, Column(TypeName = "decimal(9,2)")] public decimal Bolsas { get; set; }
    /// <summary>Color de la bolsa en la pantalla; null = natural.</summary>
    [MaxLength(12)] public string? Tono { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UltimoMovimientoAt { get; set; }
}

/// <summary>Historial de las bolsas de crudo. Una tostada con mezcla = varias filas con el mismo Grupo.</summary>
[Table("Cafe_CrudoMovimientos")]
public class CafeCrudoMovimiento
{
    public int Id { get; set; }
    public int CrudoId { get; set; }
    /// <summary>COMPRA | TUESTE | CORRECCION | DESHECHO</summary>
    [Required, MaxLength(12)] public string Tipo { get; set; } = "";
    [Column(TypeName = "decimal(9,2)")] public decimal Antes { get; set; }
    [Column(TypeName = "decimal(9,2)")] public decimal Despues { get; set; }
    public Guid Grupo { get; set; }
    [MaxLength(100)] public string? Usuario { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
