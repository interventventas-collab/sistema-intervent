using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Api.Models;

/// <summary>23/12/2026: horario que NO se fichó normalmente en el depósito y espera el OK de admin u oficina:
/// salida olvidada, fichaje sin conexión o lejos, y "me pidieron venir antes". Mientras está PENDIENTE no
/// suma horas (en el registro del día la hora queda vacía, o la fija si es ENTRADA_ANTES).</summary>
[Table("HorasExtras_Pendientes")]
public class HorasExtrasPendiente
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public int Id { get; set; }
    public int EmpleadoId { get; set; }
    [ForeignKey(nameof(EmpleadoId))]
    public HorasExtrasEmpleado? Empleado { get; set; }
    [Column(TypeName = "date")]
    public DateTime Fecha { get; set; }
    /// <summary>ENTRADA · SALIDA · ENTRADA_ANTES</summary>
    [Required, MaxLength(20)]
    public string Tipo { get; set; } = "SALIDA";
    [Column(TypeName = "time")]
    public TimeSpan Hora { get; set; }
    /// <summary>OLVIDO · SINCONEXION · LEJOS · ANTES</summary>
    [Required, MaxLength(20)]
    public string Origen { get; set; } = "OLVIDO";
    [MaxLength(80)]
    public string? Motivo { get; set; }
    [MaxLength(400)]
    public string? Comentario { get; set; }
    [Column(TypeName = "decimal(10,7)")]
    public decimal? Lat { get; set; }
    [Column(TypeName = "decimal(10,7)")]
    public decimal? Lon { get; set; }
    /// <summary>Metros hasta el depósito, si el celular dio la ubicación.</summary>
    public int? DistanciaM { get; set; }
    /// <summary>PENDIENTE · APROBADA · CORREGIDA · RECHAZADA · REEMPLAZADA</summary>
    [Required, MaxLength(20)]
    public string Estado { get; set; } = "PENDIENTE";
    [Column(TypeName = "time")]
    public TimeSpan? HoraFinal { get; set; }
    [MaxLength(120)]
    public string? ResueltoPor { get; set; }
    public DateTime? ResueltoAt { get; set; }
    /// <summary>Id que pone el celular: si se manda dos veces, entra una sola.</summary>
    [MaxLength(64)]
    public string? ClienteId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
