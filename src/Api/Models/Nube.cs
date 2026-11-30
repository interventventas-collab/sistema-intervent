using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Api.Models;

// 2026-11-30: ☁ Nube (archivos por secciones para que todos los bajen) + 📤 Compartir
// (la oficina le manda un archivo, una venta o una pantalla a alguien y le salta una tarjeta).
// Los archivos viven en el disco del FileStorageService, carpeta "Nube/{seccionId}/".

[Table("Nube_Secciones")]
public class NubeSeccion
{
    [Key, DatabaseGenerated(DatabaseGeneratedOption.Identity)] public int Id { get; set; }
    [MaxLength(80)] public string Nombre { get; set; } = "";
    [MaxLength(16)] public string? Emoji { get; set; }
    public int Orden { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

[Table("Nube_Archivos")]
public class NubeArchivo
{
    [Key, DatabaseGenerated(DatabaseGeneratedOption.Identity)] public int Id { get; set; }
    public int SeccionId { get; set; }
    [MaxLength(255)] public string Nombre { get; set; } = "";
    /// <summary>Path relativo dentro del storage (ej. Nube/3/ab12cd_rustdesk.exe).</summary>
    [MaxLength(400)] public string Archivo { get; set; } = "";
    public long Tamano { get; set; }
    [MaxLength(1000)] public string? Nota { get; set; }
    [MaxLength(120)] public string? SubidoPor { get; set; }
    public DateTime SubidoAt { get; set; } = DateTime.UtcNow;
    public int Descargas { get; set; }
}

[Table("Compartidos")]
public class Compartido
{
    [Key, DatabaseGenerated(DatabaseGeneratedOption.Identity)] public int Id { get; set; }
    public int DeUserId { get; set; }
    [MaxLength(120)] public string DeNombre { get; set; } = "";
    /// <summary>archivo | venta | pantalla</summary>
    [MaxLength(20)] public string Tipo { get; set; } = "pantalla";
    [MaxLength(200)] public string Titulo { get; set; } = "";
    [MaxLength(2000)] public string? Detalle { get; set; }
    [MaxLength(500)] public string? Url { get; set; }
    public int? ArchivoId { get; set; }
    public int? VentaId { get; set; }
    [MaxLength(1000)] public string? Mensaje { get; set; }
    public bool Urgente { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    /// <summary>30/11: qué tienen que hacer: ver | imprimir | instalar. Imprimir/instalar quedan en la lista
    /// de "Pedidos para armar" del depósito hasta que tocan ✓ Listo.</summary>
    [MaxLength(20)] public string Accion { get; set; } = "ver";
    public int? Copias { get; set; }
}

[Table("Compartidos_Destinos")]
public class CompartidoDestino
{
    [Key, DatabaseGenerated(DatabaseGeneratedOption.Identity)] public int Id { get; set; }
    public int CompartidoId { get; set; }
    public int UserId { get; set; }
    public DateTime? VistoAt { get; set; }
    /// <summary>Quién lo abrió (el PIN de esa compu, ej. WALTER en el usuario del depósito).</summary>
    [MaxLength(120)] public string? VistoPor { get; set; }
    /// <summary>Cuándo tocaron ✓ Listo (impreso / instalado).</summary>
    public DateTime? HechoAt { get; set; }
    [MaxLength(120)] public string? HechoPor { get; set; }
}
