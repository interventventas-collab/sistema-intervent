using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Api.Models;

/// <summary>21/12/2026: cada mensaje leído del grupo de pedidos de WhatsApp ("Imprimir pedidos de Osmar") con el celu de
/// los grupos. Se muestra en vivo en Nueva venta y en Depósito; al cargar la venta se le pone 🧾 en el grupo.</summary>
[Table("Ventas_PedidosGrupo")]
public class PedidoGrupoMensaje
{
    public int Id { get; set; }
    [MaxLength(120)] public string Grupo { get; set; } = "";
    /// <summary>Id que le pone WhatsApp al mensaje. Con esto se le reacciona.</summary>
    [MaxLength(200)] public string Clave { get; set; } = "";
    [MaxLength(120)] public string? Autor { get; set; }
    public bool Mio { get; set; }
    [MaxLength(2000)] public string Texto { get; set; } = "";
    /// <summary>Cuándo se mandó (UTC).</summary>
    public DateTime Cuando { get; set; }
    /// <summary>JSON con las direcciones de las fotos guardadas.</summary>
    public string? Fotos { get; set; }
    public bool SinFoto { get; set; }
    [MaxLength(200)] public string? Documento { get; set; }
    /// <summary>null = sin marcar / CARGADA / NOPEDIDO. Cada mensaje lleva la suya (22/12/2026).</summary>
    [MaxLength(10)] public string? Estado { get; set; }
    public int? VentaId { get; set; }
    [MaxLength(120)] public string? MarcadoPor { get; set; }
    public DateTime? MarcadoAt { get; set; }
    /// <summary>null = no lleva / PENDIENTE / OK / FALLO</summary>
    [MaxLength(10)] public string? Reaccion { get; set; }
    [MaxLength(200)] public string? ReaccionDetalle { get; set; }
    /// <summary>28/12/2026: cuántas veces falló poner el 💻 (ver PedidosGrupoService.MaxReintentos).</summary>
    public int ReaccionIntentos { get; set; }
    /// <summary>28/12/2026: emoji puesto a mano en un pedido sin cargar (PedidosGrupoService.EmojisSueltos). null = el 💻 de cargado.</summary>
    [MaxLength(8)] public string? ReaccionEmoji { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
