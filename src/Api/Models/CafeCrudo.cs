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
    /// <summary>24/12: a quién se le compra (Cafe_Proveedores). Null = sin cargar.</summary>
    public int? ProveedorId { get; set; }
    /// <summary>Cambia sola en cada guardado: cubre también las mudanzas entre estantes, que no tocan el total.</summary>
    [Timestamp] public byte[]? Version { get; set; }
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
    /// <summary>COMPRA | TUESTE | CORRECCION | DESHECHO | MUDANZA (cambio de estante)</summary>
    [Required, MaxLength(12)] public string Tipo { get; set; } = "";
    [Column(TypeName = "decimal(9,2)")] public decimal Antes { get; set; }
    [Column(TypeName = "decimal(9,2)")] public decimal Despues { get; set; }
    public Guid Grupo { get; set; }
    /// <summary>De / a qué estante, escrito para leer.</summary>
    [MaxLength(300)] public string? Detalle { get; set; }
    /// <summary>Lo mismo en JSON (CrudoLugares.Delta), para Deshacer.</summary>
    public string? Lugares { get; set; }
    [MaxLength(100)] public string? Usuario { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>24/12/2026: cuántas bolsas de un crudo hay en un estante del plano. La suma puede ser menor que
/// CafeCrudo.Bolsas: la diferencia está "sin ubicar". Se maneja desde CrudoLugares.</summary>
[Table("Cafe_CrudoUbicaciones")]
public class CafeCrudoUbicacion
{
    public int Id { get; set; }
    public int CrudoId { get; set; }
    public int ElementoId { get; set; }
    [ForeignKey(nameof(ElementoId))] public DepositoPlanoElemento? Elemento { get; set; }
    public int Cara { get; set; } = 1;
    public int Posicion { get; set; } = 1;
    public int Nivel { get; set; }
    [Column(TypeName = "decimal(9,2)")] public decimal Bolsas { get; set; }
}

[Table("Cafe_CrudoComentarios")]
public class CafeCrudoComentario
{
    public int Id { get; set; }
    public int CrudoId { get; set; }
    [Required, MaxLength(500)] public string Texto { get; set; } = "";
    [MaxLength(100)] public string? Usuario { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>Ficha técnica, remito, foto… El archivo vive en /data/files/crudo con el nombre de Archivo.</summary>
[Table("Cafe_CrudoArchivos")]
public class CafeCrudoArchivo
{
    public int Id { get; set; }
    public int CrudoId { get; set; }
    [Required, MaxLength(200)] public string Nombre { get; set; } = "";
    [Required, MaxLength(60)] public string Archivo { get; set; } = "";
    public long Tamano { get; set; }
    [MaxLength(100)] public string? Usuario { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
