namespace Web.Models;

// 27/11/2026: "Mandar a cobrar" — ver Api/Services/CobranzaVisitaService.cs.

public class CobComprobanteDto
{
    public int VentaId { get; set; }
    public string Numero { get; set; } = "";
    public DateTime Fecha { get; set; }
    public decimal Total { get; set; }
    public decimal Saldo { get; set; }
    public int Dias { get; set; }
}

public class CobRepartidorDto
{
    public int Id { get; set; }
    public string Nombre { get; set; } = "";
}

public class CobAbiertaDto
{
    public int StopId { get; set; }
    public int ClienteId { get; set; }
    public int? VentaId { get; set; }
    public DateTime Fecha { get; set; }
    public int? RepartidorId { get; set; }
    public string? RepartidorNombre { get; set; }
    public string? Nota { get; set; }
    // 01/12/2026: lo elegido (null = todo el saldo de las facturas) y la cuota de máquina.
    public decimal? Importe { get; set; }
    public int? MaquinaId { get; set; }
    public decimal? MaquinaMonto { get; set; }
}

/// <summary>01/12/2026: máquina financiada del cliente que todavía debe. Propuesto = la cuota.</summary>
public class CobMaquinaDto
{
    public int ComodatoId { get; set; }
    public string Nombre { get; set; } = "";
    public string Moneda { get; set; } = "ARS";
    public decimal Saldo { get; set; }
    public decimal? ValorCuota { get; set; }
    public int? CuotasTotales { get; set; }
    public int? CuotaActual { get; set; }
    public decimal Propuesto { get; set; }
    public string Texto { get; set; } = "";
    public bool EnDolares => Moneda == "USD";
}

public class CobPrepararDto
{
    public int ClienteId { get; set; }
    public int? VentaId { get; set; }
    public string Nombre { get; set; } = "";
    public string? Direccion { get; set; }
    public List<CobComprobanteDto> Comprobantes { get; set; } = new();
    public decimal SaldoTodas { get; set; }
    public decimal SaldoSolo { get; set; }
    public List<CobRepartidorDto> Repartidores { get; set; } = new();
    public CobAbiertaDto? Abierta { get; set; }
    public decimal SaldoAlquileres { get; set; }
    public List<CobMaquinaDto> Maquinas { get; set; } = new();
}

public class CobMandarRequest
{
    public int? ClienteId { get; set; }
    public int? VentaId { get; set; }
    public bool Todas { get; set; } = true;
    public int? RepartidorId { get; set; }
    public DateTime? Fecha { get; set; }
    public string? Nota { get; set; }
    public decimal? Importe { get; set; }
    public int? MaquinaId { get; set; }
    public decimal? MaquinaMonto { get; set; }
}

public class CobMandarResult
{
    public bool Ok { get; set; }
    public string Mensaje { get; set; } = "";
    public int? StopId { get; set; }
}

public class CobDeudorDto
{
    public int ClienteId { get; set; }
    public string Nombre { get; set; } = "";
    public string? Direccion { get; set; }
    public decimal Saldo { get; set; }
    public int Cantidad { get; set; }
    public DateTime FechaMasAntigua { get; set; }
    public int Dias { get; set; }
    public int? StopIdAbierta { get; set; }
    public DateTime? FechaAbierta { get; set; }
    public string? RepartidorAbierta { get; set; }
    public bool EnEsteDia { get; set; }
    public string? UltimoNoPago { get; set; }
}

public static class CobTexto
{
    /// <summary>"🚚 Mati · vie 28/11" / "🚚 sin repartidor · hoy".</summary>
    public static string Etiqueta(CobAbiertaDto a)
    {
        var hoy = DateTime.UtcNow.AddHours(-3).Date;
        var dia = a.Fecha.Date == hoy ? "hoy" : a.Fecha.Date == hoy.AddDays(1) ? "mañana " + a.Fecha.ToString("dd/MM")
            : a.Fecha.Date < hoy ? "quedó del " + a.Fecha.ToString("dd/MM")
            : a.Fecha.ToString("ddd dd/MM", new System.Globalization.CultureInfo("es-AR"));
        return $"🚚 {(string.IsNullOrWhiteSpace(a.RepartidorNombre) ? "sin repartidor" : a.RepartidorNombre)} · {dia}";
    }
}
