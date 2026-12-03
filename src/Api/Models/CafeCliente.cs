using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Api.Models;

[Table("Cafe_Clientes")]
public class CafeCliente
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public int Id { get; set; }

    /// <summary>Código secuencial autogenerado (formato '0001'). Único, sirve para buscar rápido.</summary>
    [MaxLength(20)]
    public string? Codigo { get; set; }

    /// <summary>Nombre fantasía o nombre comercial del cliente. Es el campo "Nombre" original — se usa para mostrar.</summary>
    [Required, MaxLength(200)]
    public string Nombre { get; set; } = string.Empty;

    /// <summary>Razón social (nombre legal) — se usa cuando se emite factura.</summary>
    [MaxLength(200)]
    public string? RazonSocial { get; set; }

    [Required, MaxLength(20)]
    public string Tipo { get; set; } = "OTRO"; // BAR | OTRO | ALQUILERES (etiqueta: cotiza como OTRO)

    [MaxLength(20)]
    public string? Cuit { get; set; }

    [MaxLength(50)]
    public string? Telefono { get; set; }

    /// <summary>2026-07-01: teléfono secundario (útil para eventos/alquileres y ventas).</summary>
    [MaxLength(50)]
    public string? Telefono2 { get; set; }

    [MaxLength(255)]
    public string? Email { get; set; }

    [MaxLength(300)]
    public string? Direccion { get; set; }

    /// <summary>2026-07-01: entre qué calles (referencia para la entrega).</summary>
    [MaxLength(200)]
    public string? EntreCalles { get; set; }

    [MaxLength(150)]
    public string? Localidad { get; set; }

    [MaxLength(150)]
    public string? Ciudad { get; set; }

    [MaxLength(20)]
    public string? Cp { get; set; }

    /// <summary>Condición IVA por default del cliente (CF, RI, MO, EX). Se usa al crear venta si no se especifica.</summary>
    [MaxLength(20)]
    public string? CondicionIvaDefault { get; set; }

    /// <summary>Domicilio donde se entregan los pedidos (puede ser distinto del Direccion fiscal).</summary>
    [MaxLength(500)]
    public string? DomicilioEntrega { get; set; }

    /// <summary>2026-11-05 — Piso / depto del domicilio de entrega, aparte para que no estorbe al
    /// buscar la dirección en Google. Se suma al domicilio de cada venta ("Larrea 322 · 5º I").</summary>
    [MaxLength(60)]
    public string? PisoDeptoEntrega { get; set; }

    /// <summary>Domicilio de entrega con el piso/depto pegado, para copiar a la venta (remito,
    /// celu del repartidor, mapa). Null si no hay domicilio de entrega.</summary>
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public string? DomicilioEntregaCompleto => string.IsNullOrWhiteSpace(DomicilioEntrega) ? DomicilioEntrega
        : string.IsNullOrWhiteSpace(PisoDeptoEntrega) ? DomicilioEntrega
        : DomicilioEntrega!.Trim() + " · " + PisoDeptoEntrega!.Trim();

    /// <summary>2026-08-31 — La localidad del domicilio de ENTREGA, que puede ser otra que la
    /// fiscal. Antes sólo existía `Localidad`, que es la del domicilio fiscal (la que completa
    /// ARCA con el CUIT). Osmar: *"pongo dirección pero no hay localidad para elegir"*.
    ///
    /// Sirve para dos cosas concretas: que el reparto sepa a qué pueblo va, y que el mapa pueda
    /// encontrar el punto — geocodificar "Calle 123" sin localidad es una lotería.
    /// Si queda vacía, se usa la fiscal.</summary>
    public string? LocalidadEntrega { get; set; }

    /// <summary>2026-10-28 — CP y provincia del domicilio de ENTREGA (los de `Cp`/`Ciudad` son
    /// los fiscales). Se completan solos al elegir la localidad de la lista oficial.</summary>
    [MaxLength(10)]
    public string? CpEntrega { get; set; }
    [MaxLength(100)]
    public string? ProvinciaEntrega { get; set; }

    [MaxLength(500)]
    public string? Notas { get; set; }

    /// <summary>Comentarios que se imprimen en TODOS los comprobantes de este cliente
    /// (ej: "Entregar antes de las 11 hs", "Solicitar firma del recepcionista").</summary>
    public string? ComentariosComprobante { get; set; }

    public bool IsActive { get; set; } = true;

    /// <summary>Si true, en /cafe/preparacion las cards de este cliente muestran un boton
    /// "mini impresora" para imprimir el ticket rapido. Pensado para clientes mayoristas
    /// que reciben muchas ventas seguidas. Pedido 2026-05-28.</summary>
    public bool TieneMiniImpresora { get; set; } = false;

    /// <summary>Código interno correlativo asignado por el operador (botón en la ficha).
    /// NO confundir con `Codigo` (que es texto libre). Este es un número único para uso interno
    /// del operador: identificar clientes en mapeo, reportes, integraciones externas, etc.</summary>
    public int? CodigoInterno { get; set; }

    /// <summary>Enlace corto de Google Maps a la ubicación del cliente (formato https://maps.app.goo.gl/...).
    /// Si está cargado, el cliente aparece en la página "Clientes Mapeados".</summary>
    [MaxLength(500)]
    public string? MapeoLink { get; set; }

    /// <summary>Latitud extraída del MapeoLink (cuando se resuelve el redirect de Google Maps).
    /// Si está cargada, el cliente puede aparecer como pin en el mapa Leaflet del Mapeo —
    /// independiente de si Google cambia el formato del link en el futuro.</summary>
    [Column(TypeName = "decimal(10,7)")]
    public decimal? MapeoLat { get; set; }

    /// <summary>Longitud extraída del MapeoLink.</summary>
    [Column(TypeName = "decimal(10,7)")]
    public decimal? MapeoLng { get; set; }

    /// <summary>2026-06-22: si esta en true, cada venta que se cree para este cliente automaticamente
    /// se marca con SolicitarFirmaEntrega=true, asi cuando el repartidor entrega le pide firma y nombre.
    /// El operador puede destildarlo manualmente en cada venta si en ese caso particular no se necesita.</summary>
    public bool SolicitarFirmaEntrega { get; set; } = false;

    /// <summary>2026-08-14: vínculo con un comprador de MercadoLibre (base de clientes MeLi).
    /// Se setea cuando, al dar de alta o editar el cliente, se elige su usuario de ML desde el
    /// buscador de la ficha. Sirve para no cargar dos veces al mismo comprador y para saber que
    /// este cliente vino de MeLi. Es el BuyerId (id estable del comprador en MeLi).</summary>
    public long? MeliBuyerId { get; set; }

    /// <summary>Nombre de usuario (nickname) del comprador en MercadoLibre, guardado para mostrarlo
    /// en la ficha sin tener que ir a la base de clientes MeLi.</summary>
    [MaxLength(255)]
    public string? MeliNickname { get; set; }

    /// <summary>2026-08-20: "mandarle SIEMPRE el comprobante por mail". Cuando está en true, al
    /// elegir este cliente en una venta el tilde 📧 ya viene prendido (se puede apagar para esa
    /// venta puntual sin perder la marca).</summary>
    public bool EnviarSiempreEmail { get; set; } = false;

    /// <summary>2026-08-20: lo mismo pero por WhatsApp. OJO: WhatsApp depende de la ventana de
    /// 24 hs de Meta — si el cliente no escribió, el tilde aparece apagado y avisa por qué.</summary>
    public bool EnviarSiempreWhatsapp { get; set; } = false;

    /// <summary>2026-10-16: comprobante que se le hace SIEMPRE a este cliente. null = se elige cada
    /// vez · "FACTURA" (la letra A/B/C la pone el sistema según IVA) · "X" cotización · "PRO" presupuesto.
    /// Se prende desde la ficha o con el tilde "Siempre así con este cliente" de la venta.</summary>
    [MaxLength(10)]
    public string? ComprobantePreferido { get; set; }

    /// <summary>2026-12-02: ¿la máquina en comodato / financiada sale en el comprobante? null = sí (lo
    /// de siempre) · false = no. Se guarda solo al tocar el ☕ de la venta: la próxima arranca igual.</summary>
    public bool? MaquinasEnComprobante { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
}
