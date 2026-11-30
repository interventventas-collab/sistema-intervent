using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Api.Models;

/// <summary>2026-11-29: Tienda web (frikaf.com.ar) manejada desde el sistema. Lo que el dueño cambia de UN
/// producto en la web: ocultarlo, destacarlo en la portada, ponerle un precio propio y mostrarlo como oferta
/// (nuestro precio normal tachado). Sin fila = como lo calcula la regla automática.</summary>
[Table("Tienda_Productos")]
public class TiendaProducto
{
    [Key, DatabaseGenerated(DatabaseGeneratedOption.None)]
    public int ProductoId { get; set; }
    public bool Oculto { get; set; }
    public bool Destacado { get; set; }
    [Column(TypeName = "decimal(18,2)")]
    public decimal? PrecioPropio { get; set; }
    public bool Oferta { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    [MaxLength(100)]
    public string? Por { get; set; }
}

/// <summary>2026-11-29: una tarjeta del 🔥 Remate de la web. Codigos = uno o varios SKU separados por coma
/// (varios = se vende como lote). Fotos = urls separadas por salto de línea (si no hay, la del producto).
/// Quedan = lo baja el dueño a mano; 0 = VENDIDO.</summary>
[Table("Tienda_Remate")]
public class TiendaRemate
{
    [Key]
    public int Id { get; set; }
    [MaxLength(500)]
    public string Codigos { get; set; } = "";
    [MaxLength(200)]
    public string? Titulo { get; set; }
    [MaxLength(300)]
    public string? Frase { get; set; }
    [Column(TypeName = "decimal(18,2)")]
    public decimal Precio { get; set; }
    [Column(TypeName = "decimal(18,2)")]
    public decimal? PrecioAntes { get; set; }
    public int? Quedan { get; set; }
    public int? Total { get; set; }
    public DateTime? Hasta { get; set; }
    public bool Visible { get; set; } = true;
    public string? Fotos { get; set; }
    public int Orden { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    [MaxLength(100)]
    public string? Por { get; set; }
}

/// <summary>2026-11-29: ajustes de la tienda web (clave → valor): textos de la portada, paleta de colores,
/// actualización automática de precios, fecha del último catálogo y el detalle de cada precio.</summary>
[Table("Tienda_Ajustes")]
public class TiendaAjuste
{
    [Key, MaxLength(50)]
    public string Clave { get; set; } = "";
    public string Valor { get; set; } = "";
    public DateTime At { get; set; } = DateTime.UtcNow;
    [MaxLength(100)]
    public string? Por { get; set; }
}
