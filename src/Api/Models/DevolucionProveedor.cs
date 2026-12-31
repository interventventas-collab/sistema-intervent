using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Api.Models;

/// <summary>2026-12-30: mercadería que le devolvemos al proveedor ("Devolver a Colombraro", en Stock).
/// Hay una sola ABIERTA por proveedor (índice único); al cerrarla no se toca más.</summary>
[Table("Devoluciones_Proveedor")]
public class DevolucionProveedor
{
    [Key] public int Id { get; set; }
    [Required, MaxLength(60)] public string Proveedor { get; set; } = "Colombraro";
    [Required, MaxLength(20)] public string Estado { get; set; } = "ABIERTA";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    [MaxLength(120)] public string? CreatedBy { get; set; }
    public DateTime? CerradaAt { get; set; }
    [MaxLength(120)] public string? CerradaPor { get; set; }
    public DateTime? NotaCreditoAt { get; set; }
    [MaxLength(120)] public string? NotaCreditoPor { get; set; }
}

[Table("Devoluciones_ProveedorItems")]
public class DevolucionProveedorItem
{
    [Key] public int Id { get; set; }
    public int DevolucionId { get; set; }
    public int? ProductoId { get; set; }
    public int? ComboId { get; set; }
    /// <summary>El código del proveedor, número solo. Es lo que va al Excel y a la hoja.</summary>
    [Required, MaxLength(50)] public string Codigo { get; set; } = "";
    [MaxLength(300)] public string? Nombre { get; set; }
    [MaxLength(100)] public string? Variante { get; set; }
    public int Cantidad { get; set; }
    /// <summary>Cuántas de esas unidades se sacaron del stock (0 = solo anotado).</summary>
    public int Descontado { get; set; }
    /// <summary>Qué descuenta cada unidad: [{"P":productoId,"N":cantidad}]. Se guarda la foto del momento, para
    /// devolver exactamente lo mismo si se borra el renglón aunque después cambie el armado.</summary>
    [MaxLength(1000)] public string? PiezasJson { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    [MaxLength(120)] public string? CreatedBy { get; set; }
    public DateTime? UpdatedAt { get; set; }
    /// <summary>Las cargas que se fueron sumando ("5+3"), para señalar los repetidos. Null = una sola, o ya se corrigió.</summary>
    [MaxLength(400)] public string? Cargas { get; set; }
    public DateTime? UltimaCargaAt { get; set; }
}
