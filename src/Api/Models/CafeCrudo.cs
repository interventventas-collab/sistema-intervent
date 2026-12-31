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
    /// <summary>24/12: ya tostado afuera (Cartujano) y guardado en bolsas de crudo. Mismo manejo, grupo aparte en la pantalla.</summary>
    public bool Elaborado { get; set; }
    /// <summary>24/12: a quién se le compra (Cafe_Proveedores). Null = sin cargar.</summary>
    public int? ProveedorId { get; set; }
    /// <summary>31/12: lugar en la pantalla, igual para todos. Null = al final, por nombre.</summary>
    public int? Orden { get; set; }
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
    /// <summary>COMPRA | TUESTE | CORRECCION | DESHECHO | MUDANZA (cambio de estante) | ENVIO (crudo que sale a elaborar) | VUELTA (entra como elaborado)
    /// | TOSTADO (lo que salió de la tostadora propia y entra como elaborado; mismo Grupo que su TUESTE)</summary>
    [Required, MaxLength(12)] public string Tipo { get; set; } = "";
    [Column(TypeName = "decimal(9,2)")] public decimal Antes { get; set; }
    [Column(TypeName = "decimal(9,2)")] public decimal Despues { get; set; }
    public Guid Grupo { get; set; }
    /// <summary>De / a qué estante, escrito para leer.</summary>
    [MaxLength(300)] public string? Detalle { get; set; }
    /// <summary>Lo mismo en JSON (CrudoLugares.Delta), para Deshacer.</summary>
    public string? Lugares { get; set; }
    /// <summary>Solo VUELTA: de qué envío y cuántas de las bolsas mandadas quedan saldadas.</summary>
    public int? EnvioId { get; set; }
    [Column(TypeName = "decimal(9,2)")] public decimal? EnvioBolsas { get; set; }
    /// <summary>30/12: cuánto pesaba cada bolsa y cuántos kilos entraron (+) o salieron (−) del stock. Quedan fijos aunque después se edite el peso.</summary>
    [Column(TypeName = "decimal(6,2)")] public decimal? KgBolsa { get; set; }
    [Column(TypeName = "decimal(10,2)")] public decimal? Kg { get; set; }
    /// <summary>Kilos perdidos al tostar (VUELTA, COMPRA de elaborado que descontó crudo, o TUESTE si se anotó). Va una sola vez por carga; en una mezcla, repartida. Null = no se sabe.</summary>
    [Column(TypeName = "decimal(10,2)")] public decimal? Merma { get; set; }
    /// <summary>31/12: lo que escribieron al terminar de tostar o cuando volvió. Uno por Grupo, en su primera fila.</summary>
    [MaxLength(500)] public string? Comentario { get; set; }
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

/// <summary>24/12/2026: crudo que está afuera elaborándose. Pendientes = de las mandadas, las que no volvieron (0 = cerrado o anulado).</summary>
[Table("Cafe_CrudoEnvios")]
public class CafeCrudoEnvio
{
    public int Id { get; set; }
    public int CrudoId { get; set; }
    public int ProveedorId { get; set; }
    [Column(TypeName = "decimal(9,2)")] public decimal Bolsas { get; set; }
    [Column(TypeName = "decimal(9,2)")] public decimal Pendientes { get; set; }
    /// <summary>Kilos por bolsa al salir: si después cambian los del crudo, la merma no se mueve.</summary>
    [Column(TypeName = "decimal(6,2)")] public decimal KgBolsa { get; set; }
    public Guid Grupo { get; set; }
    [MaxLength(100)] public string? Usuario { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    [Timestamp] public byte[]? Version { get; set; }
}

/// <summary>31/12/2026: una tostada hecha ACÁ. Las bolsas ya bajaron con los movimientos TUESTE del mismo Grupo.
/// TerminadaAt null = está en la tostadora. KgTostados null al terminar = no lo pesaron.</summary>
[Table("Cafe_CrudoTostadas")]
public class CafeCrudoTostada
{
    public int Id { get; set; }
    public Guid Grupo { get; set; }
    [Required, MaxLength(60)] public string Quien { get; set; } = "";
    [Column(TypeName = "decimal(10,2)")] public decimal? KgTostados { get; set; }
    public DateTime? TerminadaAt { get; set; }
    [MaxLength(100)] public string? Usuario { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    [Timestamp] public byte[]? Version { get; set; }
}
