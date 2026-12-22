using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Api.Models;

/// <summary>22/12/2026: qué producto se aceptó la última vez para una forma de escribirlo en el grupo de pedidos
/// ("bracol" → Brasil/Colombia). Una fila por texto y cliente; la próxima vez se sugiere ese.</summary>
[Table("Ventas_PedidosGrupoAprendido")]
public class PedidoGrupoAprendido
{
    public int Id { get; set; }
    /// <summary>Lo escrito, sin la cantidad ni acentos (PedidoGrupoProductos.Leer).</summary>
    [MaxLength(200)] public string Clave { get; set; } = "";
    /// <summary>0 = venta sin cliente.</summary>
    public int ClienteId { get; set; }
    public int ProductoId { get; set; }
    [MaxLength(20)] public string Formato { get; set; } = "";
    [MaxLength(40)] public string? Molienda { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
