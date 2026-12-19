using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Api.Models;

/// <summary>
/// 18/11/2026: "#gasto" por WhatsApp. Pedido del dueño: "escribir #gasto y un detalle libre, todo en un
/// mensaje, que me llegue una notificación y al tocarla me lleve a Nuevo pago viendo ese mensaje".
/// El sistema NO contesta nada por WhatsApp (para no pagar mensajes). Cada fila es un gasto que llegó;
/// en el sistema se le dejan comentarios y se aplica (tilde, queda atado al pago) o se rechaza.
/// </summary>
[Table("Gastos_WhatsApp")]
public class GastoWhatsApp
{
    public int Id { get; set; }
    /// <summary>Id del mensaje en WhatsApp_TwilioMensajes (el texto original queda también en el chat).</summary>
    public int? MensajeId { get; set; }
    [MaxLength(30)] public string Numero { get; set; } = "";
    [MaxLength(120)] public string? NombrePerfil { get; set; }
    /// <summary>Lo que escribió después de "#gasto".</summary>
    [MaxLength(1000)] public string Texto { get; set; } = "";
    /// <summary>Foto o PDF del ticket (el que vino con el mensaje o el que mandó enseguida después).</summary>
    [MaxLength(500)] public string? MediaUrl { get; set; }
    [MaxLength(300)] public string? MediaFilename { get; set; }
    /// <summary>Importe que el sistema leyó del texto (null si no encontró ninguno).</summary>
    [Column(TypeName = "decimal(18,2)")] public decimal? Importe { get; set; }
    /// <summary>EFECTIVO / TRANSFERENCIA / MERCADOPAGO si lo dijo en el texto.</summary>
    [MaxLength(20)] public string? Medio { get; set; }
    /// <summary>PENDIENTE / APLICADO / APROBADO / IGNORADO (19/11: reemplaza a RECHAZADO, que queda para lo viejo).
    /// 30/11/2026: APROBADO = gasto sin factura aprobado con concepto; sale de una caja (CajaMovimientoId).</summary>
    [MaxLength(15)] public string Estado { get; set; } = "PENDIENTE";
    /// <summary>Pago a proveedor (Cafe_PagosProveedor) con el que se aplicó.</summary>
    public int? PagoId { get; set; }
    [MaxLength(30)] public string? PagoNumero { get; set; }
    [MaxLength(300)] public string? MotivoRechazo { get; set; }
    [MaxLength(120)] public string? ResueltoPor { get; set; }
    public DateTime? ResueltoAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    /// <summary>30/11/2026: concepto "Grupo › Detalle" (ej. "Mantenimiento › Ferretería") para la suma mensual.</summary>
    [MaxLength(100)] public string? Concepto { get; set; }
    /// <summary>30/11/2026: caja de la que salió la plata al aprobarlo, y el movimiento de SALIDA creado.</summary>
    public int? CajaId { get; set; }
    public int? CajaMovimientoId { get; set; }
    /// <summary>01/12/2026 (Gastos.com): proveedor elegido (sobre todo en Mercadería). Si además se descontó de su
    /// cuenta corriente, PagoId/PagoNumero apuntan al pago a cuenta creado (y CajaMovimientoId queda null).</summary>
    public int? ProveedorId { get; set; }
    /// <summary>01/12/2026: null = llegó por WhatsApp; "MANUAL" = cargado desde la compu.</summary>
    [MaxLength(10)] public string? Origen { get; set; }
    /// <summary>17/12/2026: por qué hay que mirarlo antes de aprobar ("¿Es un gasto?", "Puede ser el mismo que…").
    /// null = sin dudas. Se borra al confirmarlo o aprobarlo.</summary>
    [MaxLength(200)] public string? Duda { get; set; }
    /// <summary>17/12/2026: el mismo gasto llegó también por el otro lado: "GRUPO" o "FIJO".</summary>
    [MaxLength(10)] public string? TambienEn { get; set; }
    /// <summary>19/12/2026: Estado ASOCIADO = ya estaba cargado por otro lado, no suma ni toca la caja. A qué quedó atado:
    /// "GASTO" / "PAGO" (Cafe_PagosProveedor) / "CAJA" (Cafe_CajaMovimientos) / null = no se indicó cuál.</summary>
    [MaxLength(10)] public string? AsociadoTipo { get; set; }
    public int? AsociadoId { get; set; }
    [MaxLength(200)] public string? AsociadoDetalle { get; set; }
    /// <summary>19/12/2026: contestaron "No, es otro gasto": no se vuelve a preguntar.</summary>
    public bool NoEsRepetido { get; set; }
}

/// <summary>17/12/2026: cómo le dicen a un proveedor en los mensajes ("dlk" = Dulkre).</summary>
[Table("Gastos_ProveedorApodos")]
public class GastoProveedorApodo
{
    public int Id { get; set; }
    /// <summary>En minúscula y sin acentos.</summary>
    [MaxLength(40)] public string Apodo { get; set; } = "";
    public int ProveedorId { get; set; }
    [MaxLength(120)] public string? Usuario { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

[Table("Gastos_WhatsApp_Comentarios")]
public class GastoWhatsAppComentario
{
    public int Id { get; set; }
    public int GastoId { get; set; }
    [MaxLength(1000)] public string Texto { get; set; } = "";
    [MaxLength(120)] public string? Usuario { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>28/11/2026: comprobantes de más de un gasto (el primero queda en GastoWhatsApp.MediaUrl).</summary>
[Table("Gastos_WhatsApp_Adjuntos")]
public class GastoWhatsAppAdjunto
{
    public int Id { get; set; }
    public int GastoId { get; set; }
    public int? MensajeId { get; set; }
    [MaxLength(500)] public string MediaUrl { get; set; } = "";
    [MaxLength(300)] public string? MediaFilename { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>01/12/2026: a qué fue a parar cada mensaje de WhatsApp de gastos/redirigidas. Sirve para la marca
/// debajo del mensaje en el chat ("✅ Gasto N°27"), para no pegar dos veces lo mismo y para la lista de
/// "sin cargar". Tipo: GASTO / REDI / NADA ("No es nada", lo sacó alguien de la lista).</summary>
[Table("WhatsApp_MensajesCargados")]
public class WhatsAppMensajeCargado
{
    public int Id { get; set; }
    public int MensajeId { get; set; }
    [MaxLength(10)] public string Tipo { get; set; } = "";
    public int? RefId { get; set; }
    [MaxLength(120)] public string? Usuario { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
