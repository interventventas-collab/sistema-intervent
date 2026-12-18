using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Api.Models;

/// <summary>16/12/2026: cada mensaje leído de un grupo de gastos por WhatsApp Web (Gastos.com → "Del grupo").
/// Se guarda todo lo leído para no volver a mostrarlo ni bajar dos veces la misma foto.</summary>
[Table("Gastos_GrupoMensajes")]
public class GastoGrupoMensaje
{
    public int Id { get; set; }
    [MaxLength(120)] public string Grupo { get; set; } = "";
    /// <summary>Id que le pone WhatsApp al mensaje (único por grupo). Con esto se le reacciona.</summary>
    [MaxLength(200)] public string Clave { get; set; } = "";
    [MaxLength(120)] public string? Autor { get; set; }
    /// <summary>true = lo mandó la línea vinculada.</summary>
    public bool Mio { get; set; }
    [MaxLength(1000)] public string Texto { get; set; } = "";
    /// <summary>Cuándo se mandó (UTC).</summary>
    public DateTime Cuando { get; set; }
    /// <summary>JSON con las direcciones de las fotos ya guardadas en el sistema.</summary>
    public string? Fotos { get; set; }
    /// <summary>Tenía foto pero no se pudo bajar (se reintenta en la próxima lectura).</summary>
    public bool SinFoto { get; set; }
    /// <summary>Nombre del PDF/archivo, que por ahora no se baja.</summary>
    [MaxLength(200)] public string? Documento { get; set; }
    /// <summary>NUEVO (recién leído) / VOLCADO (entró a Gastos.com) / CHARLA (no parece un gasto) / DESCARTADO</summary>
    [MaxLength(12)] public string Estado { get; set; } = "NUEVO";
    public int? GastoId { get; set; }
    /// <summary>18/12/2026: si el grupo es de redirigidas, la redirigida que se armó con este mensaje.</summary>
    public int? RediId { get; set; }
    /// <summary>Foto: null = la une el sistema sola; 0 = va suelta; otro = Id del mensaje al que la pegaron a mano.</summary>
    public int? UnidoA { get; set; }
    /// <summary>null = no lleva / PENDIENTE / OK / FALLO</summary>
    [MaxLength(10)] public string? Reaccion { get; set; }
    [MaxLength(200)] public string? ReaccionDetalle { get; set; }
    [MaxLength(120)] public string? Usuario { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
