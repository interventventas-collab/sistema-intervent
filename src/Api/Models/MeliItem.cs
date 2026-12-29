using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Api.Models;

public class MeliItem
{
    public int Id { get; set; }
    public string MeliItemId { get; set; } = string.Empty;
    public int MeliAccountId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? CategoryId { get; set; }
    public string? CategoryPath { get; set; }
    public decimal Price { get; set; }
    public decimal? OriginalPrice { get; set; }
    public string CurrencyId { get; set; } = "ARS";
    public int AvailableQuantity { get; set; }
    public int SoldQuantity { get; set; }
    public string Status { get; set; } = string.Empty;
    public string? Condition { get; set; }
    public string? ListingTypeId { get; set; }
    public string? InstallmentTag { get; set; }
    public bool FreeShipping { get; set; }
    // 2026-06-12: true si la publicacion es de catalogo (catalog_listing en la API de MeLi).
    // En catalogo el precio puede cambiar solo segun la competencia — importante visualizarlo.
    public bool CatalogListing { get; set; }
    public string? Thumbnail { get; set; }
    public string? Permalink { get; set; }
    public string? Sku { get; set; }
    public string? UserProductId { get; set; }
    public string? FamilyId { get; set; }
    public string? FamilyName { get; set; }
    // Cuando una publicacion tiene variantes, hay una fila por variante. Null si la
    // publicacion no tiene variantes (item simple).
    public string? VariationId { get; set; }
    public string? VariationAttributes { get; set; }
    public DateTime? DateCreated { get; set; }
    public DateTime? LastUpdated { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }

    public int? ProductId { get; set; }
    public Product? Product { get; set; }

    // Una publicacion puede vincularse a un Producto O a un Combo (mutuamente excluyente).
    public int? ComboId { get; set; }
    public Combo? Combo { get; set; }

    // Vinculo nuevo al modulo Cafe (sistema actual). Coexiste con ProductId/ComboId del sistema legacy.
    public int? CafeProductoId { get; set; }
    public CafeProducto? CafeProducto { get; set; }

    /// <summary>Formato del cafe que representa esta publicacion: 1KG | MEDIO | CUARTO. Null = no aplica.</summary>
    [System.ComponentModel.DataAnnotations.MaxLength(10)]
    public string? CafeFormato { get; set; }

    /// <summary>Tipo de logistica MeLi: fulfillment (Full) | drop_off | cross_docking | xd_drop_off | not_specified. Null = todavia no consultado.</summary>
    [System.ComponentModel.DataAnnotations.MaxLength(30)]
    public string? LogisticType { get; set; }

    /// <summary>Ratio del precio publicado en MeLi sobre el precio NETO+IVA del sistema.
    /// Captura: cuotas absorbidas + envio gratis + comision MeLi + margen del vendedor.
    /// Se usa al pushear precios: precio_meli = precio_neto_sistema × 1.21 × ratio.
    /// Capturado por el script de inicializacion 2026-05-21.</summary>
    [System.ComponentModel.DataAnnotations.Schema.Column(TypeName = "decimal(8,4)")]
    public decimal? PriceRatioOverIva { get; set; }
    public DateTime? PriceRatioCapturedAt { get; set; }

    /// <summary>2026-06-19: sale_fee real (lo que MeLi cobra de comision) obtenido por API
    /// /sites/MLA/listing_prices. Cacheado para que el listado /publicaciones calcule
    /// el neto sin tener que consultar la API por cada item. Si null, se cae al calculo
    /// simple (-32% en publicaciones). Refrescable manualmente o por job.
    /// PriceSnapshot guarda el precio al que se calculo — si el precio actual difiere,
    /// el dato esta stale y conviene refrescar.</summary>
    [System.ComponentModel.DataAnnotations.Schema.Column(TypeName = "decimal(18,2)")]
    public decimal? SaleFeeAmount { get; set; }
    [System.ComponentModel.DataAnnotations.Schema.Column(TypeName = "decimal(18,2)")]
    public decimal? SaleFeeFixedFee { get; set; }
    [System.ComponentModel.DataAnnotations.Schema.Column(TypeName = "decimal(8,4)")]
    public decimal? SaleFeePercentageFee { get; set; }
    [System.ComponentModel.DataAnnotations.Schema.Column(TypeName = "decimal(8,4)")]
    public decimal? SaleFeeFinancingFee { get; set; }
    [System.ComponentModel.DataAnnotations.Schema.Column(TypeName = "decimal(18,2)")]
    public decimal? SaleFeeListingFee { get; set; }
    /// <summary>2026-07-14: costo de envío a cargo del vendedor cacheado (para calcular el margen REAL
    /// en la lista sin llamar a MeLi por fila). Se guarda en GetListingCostsAsync. Null = no cacheado aún.</summary>
    [System.ComponentModel.DataAnnotations.Schema.Column(TypeName = "decimal(18,2)")]
    public decimal? SaleFeeShippingCost { get; set; }
    [System.ComponentModel.DataAnnotations.Schema.Column(TypeName = "decimal(18,2)")]
    public decimal? SaleFeePriceSnapshot { get; set; }
    public DateTime? SaleFeeCapturedAt { get; set; }

    // ── 2026-08-31: promociones de MercadoLibre ──
    // El campo Price es el precio DE LISTA. Si la publicación entró a una campaña, el comprador
    // paga menos y el margen calculado sobre Price es mentira. Medido el 31/08 en la cuenta real:
    // el azúcar MLA2048049400 figuraba a $23.998,99 y se estaba vendiendo a $17.999,24 por la
    // campaña "CYBER FEST 09.09" (y a $16.799,29 para compradores de nivel 6).
    //
    // Se captura aparte y en lote (ver MeliPromocionesService): pedir promoción por publicación
    // sería una llamada por cada una de las 5.900.

    /// <summary>Lo que el comprador paga hoy por la promoción. NULL = no está en ninguna.</summary>
    [Column(TypeName = "decimal(18,2)")]
    public decimal? PromoPrecio { get; set; }

    /// <summary>Nombre de la campaña, para poder decirle al usuario por qué está más barata.</summary>
    [MaxLength(120)]
    public string? PromoNombre { get; set; }

    /// <summary>DEAL, SMART, LIGHTNING, PRICE_DISCOUNT…</summary>
    [MaxLength(40)]
    public string? PromoTipo { get; set; }

    /// <summary>Hasta cuándo dura. Sirve para avisar y para limpiar lo vencido.</summary>
    public DateTime? PromoHasta { get; set; }

    /// <summary>Cuándo se capturó. Si es viejo, el dato puede no valer.</summary>
    public DateTime? PromoCapturadaAt { get; set; }

    public int? CafeComboId { get; set; }   // Promo de cafe fraccionado (Cafe_Combos)
    public int? CafeKitId { get; set; }     // Kit compuesto / BOM (Cafe_Kits)
    public CafeKit? CafeKit { get; set; }

    /// <summary>2026-05-29: ajuste opcional para el push de precio (Contabilium-style).
    /// Si está cargado, se aplica al precio base: precio_final = base * (1+Pct/100) + Pesos -> redondear.
    /// Persiste por dispositivo (se ve desde cualquier compu del usuario).</summary>
    [System.ComponentModel.DataAnnotations.Schema.Column(TypeName = "decimal(18,4)")]
    public decimal? AjustePctOverride { get; set; }
    [System.ComponentModel.DataAnnotations.Schema.Column(TypeName = "decimal(18,2)")]
    public decimal? AjustePesosOverride { get; set; }
    /// <summary>"" / "99" / "999" / "000" — terminación al redondear hacia arriba.</summary>
    public string? AjusteRedondeoOverride { get; set; }

    /// <summary>2026-09-10: última vez que se le mandó el stock a MeLi a ESTA publicación.
    /// Antes esto se deducía del producto (CafeProducto.LastPushedToMeli), y eso mentía: mandarle
    /// el stock a UNA publicación marcaba al producto entero como "ya avisado", así que el job de
    /// respaldo nunca volvía a mirar a las hermanas y se quedaban con el número viejo de MeLi
    /// (caso real 10/09: el cesto C1924NEG tenía 72 en el sistema y 5, 12 y 12 en tres publicaciones).
    /// Ahora se marca publicación por publicación. Null = nunca se le mandó.</summary>
    public DateTime? LastStockPushedAt { get; set; }

    /// <summary>2026-12-29: cambia cómo se envía. Si SALIÓ de Full, MeLi suele dejarle el stock propio en 0:
    /// se borra la marca de "stock ya mandado" para que el job de respaldo se lo mande de nuevo.</summary>
    public void CambiarLogistica(string? nueva)
    {
        if (LogisticType == "fulfillment" && !string.IsNullOrEmpty(nueva) && nueva != "fulfillment") LastStockPushedAt = null;
        LogisticType = nueva;
    }

    public MeliAccount? MeliAccount { get; set; }
}
