namespace Web.Models;

// 2026-09-21: página "Órdenes MeLi · Depósito" (/deposito/ordenes-meli). Sin plata a propósito.

public class MeliDepoListado
{
    public List<MeliDepoCuenta> Cuentas { get; set; } = new();
    public List<MeliDepoOrden> Ordenes { get; set; } = new();
}

public class MeliDepoCuenta
{
    public int Id { get; set; }
    public string Nombre { get; set; } = "";
}

/// <summary>Una fila del listado = un ENVÍO (lo que va en un mismo paquete).</summary>
public class MeliDepoOrden
{
    public long Numero { get; set; }
    public long NumeroVenta { get; set; }
    /// <summary>ShippingId para pedir la etiqueta; null si es Full o no tiene envio.</summary>
    public long? NumeroEnvio { get; set; }
    public bool EtiquetaImpresa { get; set; }
    /// <summary>Primera impresion (UTC), si se sabe.</summary>
    public DateTime? EtiquetaImpresaAt { get; set; }
    /// <summary>2026-12-22: MeLi todavía no habilitó la etiqueta: no se puede imprimir.</summary>
    public bool EnEspera { get; set; }
    /// <summary>Día de entrega de una en espera, si MeLi ya lo dice (hora argentina).</summary>
    public DateTime? EntregaEsperaAr { get; set; }
    public DateTime Fecha { get; set; }
    public string Cuenta { get; set; } = "";
    public string Comprador { get; set; } = "";
    public string Tipo { get; set; } = "";
    public string TipoClave { get; set; } = "";
    public string Estado { get; set; } = "";
    public string EstadoClave { get; set; } = "";
    public int Unidades { get; set; }
    public List<MeliDepoOrdenProducto> Productos { get; set; } = new();
    // 2026-11-07: solo vienen cuando se pide envio=me1 (ventanita ME1 de Preparación).
    public string? Destinatario { get; set; }
    public string? Direccion { get; set; }
    public string? Localidad { get; set; }
    public string? Cp { get; set; }
    // 2026-11-10: en qué anda el envío (horas en hora argentina). Quién lleva/entregó: solo ME1.
    public DateTime? ImpresaAr { get; set; }
    public DateTime? SalioAr { get; set; }
    public DateTime? EntregadaAr { get; set; }
    public bool EnRuta { get; set; }
    public string? Lleva { get; set; }
    public string? Entrego { get; set; }
    /// <summary>2026-11-26: el tostadero ya marcó "Café listo" en su tablet.</summary>
    public bool CafeListo { get; set; }
}

public class MeliDepoOrdenProducto
{
    public string Titulo { get; set; } = "";
    public int Cantidad { get; set; }
    public string? Foto { get; set; }
    /// <summary>2026-09-24: lugar en el depósito ("PB · TOST"); combo = lugares juntos con " / ".</summary>
    public string? Lugar { get; set; }
    public bool LugarDudoso { get; set; }
}

public class MeliDepoFicha
{
    public bool Ok { get; set; }
    public string? Mensaje { get; set; }
    public long Numero { get; set; }
    public long? NumeroEnvio { get; set; }
    public long? NumeroVenta { get; set; }
    public DateTime? Fecha { get; set; }
    public string? Cuenta { get; set; }
    public string? Comprador { get; set; }
    public string? Tipo { get; set; }
    public string? Estado { get; set; }
    public int Unidades { get; set; }
    public List<MeliDepoFichaProducto> Productos { get; set; } = new();
    public bool MensajesOk { get; set; }
    public List<MeliDepoMensaje> Mensajes { get; set; } = new();
    public bool NotasOk { get; set; }
    public List<MeliDepoNota> Notas { get; set; } = new();
    public List<PostitDto> Postits { get; set; } = new();
    public List<MeliDepoPregunta> Preguntas { get; set; } = new();
    public List<MeliDepoCompra> Compras { get; set; } = new();
}

public class MeliDepoFichaProducto
{
    public string Titulo { get; set; } = "";
    public int Cantidad { get; set; }
    public string? Sku { get; set; }
    public string? Foto { get; set; }
    public bool EsCombo { get; set; }
    public string? Lugar { get; set; }
    public bool LugarDudoso { get; set; }
    public List<MeliDepoComponente> Componentes { get; set; } = new();
}

public class MeliDepoComponente
{
    public int? ProductoId { get; set; }
    public string? Lugar { get; set; }
    public bool LugarDudoso { get; set; }
    public string Nombre { get; set; } = "";
    public string? Sku { get; set; }
    public decimal Cantidad { get; set; }
    public string? Formato { get; set; }
}

/// <summary>2026-09-24: nota de la venta en MeLi ("Agregar nota" de la web de MeLi).</summary>
public class MeliDepoNota
{
    public string Texto { get; set; } = "";
    public DateTime? Fecha { get; set; }   // UTC
}

public class MeliDepoMensaje
{
    public string De { get; set; } = "";   // "comprador" | "vendedor"
    public string Texto { get; set; } = "";
    public DateTime? Fecha { get; set; }
}

public class MeliDepoPregunta
{
    public string Texto { get; set; } = "";
    public string? Respuesta { get; set; }
    public DateTime Fecha { get; set; }
    public string? Producto { get; set; }
    public bool DeEsteProducto { get; set; }
}

public class MeliDepoCompra
{
    public long Numero { get; set; }
    public DateTime Fecha { get; set; }
    public string Cuenta { get; set; } = "";
    public string Estado { get; set; } = "";
    public List<MeliDepoOrdenProducto> Productos { get; set; } = new();
}
