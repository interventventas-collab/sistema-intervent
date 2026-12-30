using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Api.Models;

/// <summary>
/// 30/12/2026: factura que emitimos NOSOTROS (ARCA) para una venta de MercadoLibre que MeLi no facturó.
/// NO es una venta: no crea Cafe_Ventas, no toca stock ni deudas ni Panorama. Va al Libro IVA como SISTEMA.
/// Una fila por venta (SaleKey = pack u orden, índice único): así no se puede facturar dos veces.
/// </summary>
[Table("Meli_FacturasPropias")]
public class MeliFacturaPropia
{
    public int Id { get; set; }
    /// <summary>PackId si la venta es un pack, si no MeliOrderId.</summary>
    public long SaleKey { get; set; }
    public int MeliAccountId { get; set; }
    /// <summary>Órdenes incluidas, separadas por coma.</summary>
    public string OrderIds { get; set; } = "";
    /// <summary>EMITIENDO | AUTORIZADA | DUDOSA (se cortó la conexión con ARCA: hay que verificar antes de reintentar).</summary>
    [MaxLength(20)] public string Estado { get; set; } = "EMITIENDO";
    public int ArcaWebserviceAccountId { get; set; }
    public int CbteTipo { get; set; }
    public int PtoVta { get; set; }
    public int? CbteNro { get; set; }
    [MaxLength(20)] public string? Cae { get; set; }
    [MaxLength(8)] public string? CaeVto { get; set; }
    public DateTime Fecha { get; set; }
    public int DocTipo { get; set; }
    [MaxLength(20)] public string DocNro { get; set; } = "0";
    [MaxLength(200)] public string ReceptorNombre { get; set; } = "";
    [MaxLength(300)] public string? ReceptorDomicilio { get; set; }
    public int CondicionIvaId { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal ImpNeto { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal ImpIva { get; set; }
    [Column(TypeName = "decimal(18,2)")] public decimal ImpTotal { get; set; }
    /// <summary>Renglones (List&lt;MeliFacturaRenglon&gt;) con precio CON IVA, para el PDF.</summary>
    public string ItemsJson { get; set; } = "[]";
    [MaxLength(100)] public string? CreadoPor { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    /// <summary>Cuándo se adjuntó el PDF a la venta en MercadoLibre (UTC). Null = falta subirlo.</summary>
    public DateTime? MeliSubidaAt { get; set; }
    /// <summary>Por qué falló el último intento de subirlo.</summary>
    [MaxLength(300)] public string? MeliSubidaError { get; set; }
    /// <summary>Cuándo se le mandó el PDF al comprador por los mensajes de la venta (UTC). Null = no se mandó desde acá.</summary>
    public DateTime? MensajeEnviadoAt { get; set; }
    /// <summary>Por qué falló el último intento de mandarla por mensaje.</summary>
    [MaxLength(300)] public string? MensajeError { get; set; }
}
