using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Api.Models;

/// <summary>30/11/2026: comprobante de un pago a proveedor (transferencia, recibo, etc.). Varios por pago.
/// El contenido va EN LA BASE (varbinary) para que entre en los backups. Se borra en cascada con el pago.</summary>
[Table("Cafe_PagoProveedorArchivos")]
public class CafePagoProveedorArchivo
{
    [Key]
    public int Id { get; set; }

    public int PagoId { get; set; }

    [MaxLength(255)]
    public string FileName { get; set; } = "";

    [MaxLength(120)]
    public string ContentType { get; set; } = "application/pdf";

    public long FileSize { get; set; }

    public byte[] Contenido { get; set; } = System.Array.Empty<byte>();

    public DateTime UploadedAt { get; set; } = DateTime.UtcNow;
    [MaxLength(120)]
    public string? UploadedBy { get; set; }
}
