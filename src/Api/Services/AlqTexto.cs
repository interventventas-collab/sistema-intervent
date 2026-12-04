using System.Globalization;
using System.Text.RegularExpressions;
using Api.Models;

namespace Api.Services;

/// <summary>2026-12-04: cómo se escriben en los papeles la hora, la entrega y el retiro de un alquiler.
/// La entrega y el retiro pueden no estar cargados (EntregaSinFecha / RetiroSinFecha): FechaEntrega y FechaRetiro
/// siguen teniendo un día estimado para el stock, el mapa y la factura, pero ese día NO se muestra.</summary>
public static class AlqTexto
{
    private static readonly CultureInfo Es = new("es-AR");

    /// <summary>"9am", "15.30", "20 hs", "1500" → "09:00", "15:30"… Si no se entiende, queda como está.
    /// Misma cuenta que AlqDias.Hora en la web.</summary>
    public static string Hora(string? s)
    {
        var v = (s ?? "").Trim();
        var m = Regex.Match(v, @"^(\d{1,2})(?:[:.]?(\d{2}))?\s*(am|pm|hs|h)?\.?$", RegexOptions.IgnoreCase);
        if (!m.Success) return v;
        var h = int.Parse(m.Groups[1].Value);
        var min = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 0;
        if (m.Groups[3].Value.Equals("pm", StringComparison.OrdinalIgnoreCase) && h < 12) h += 12;
        return h > 23 || min > 59 ? v : $"{h:00}:{min:00}";
    }

    public static string Evento(AlqReserva r)
    {
        var a = Hora(r.HoraInicio); var b = Hora(r.HoraFin);
        return a.Length > 0 && b.Length > 0 ? $"{a} a {b} hs" : a.Length > 0 ? $"{a} hs" : b.Length > 0 ? $"hasta {b} hs" : "";
    }

    /// <summary>"04/12/2026 (VIERNES) 10:00 hs", o vacío si no está cargado (para anotar a mano).</summary>
    public static string Entrega(AlqReserva r) => Momento(r.EntregaSinFecha, r.FechaEntrega, r.HoraEntrega);
    public static string Retiro(AlqReserva r) => Momento(r.RetiroSinFecha, r.FechaRetiro, r.HoraRetiro);

    private static string Momento(bool sinFecha, DateTime fecha, string? hora)
    {
        var f = sinFecha ? "" : fecha.ToString("dd/MM/yyyy", Es) + " (" + fecha.ToString("dddd", Es).ToUpper(Es) + ")";
        var h = Hora(hora);
        return (f + (h.Length > 0 ? $" {h} hs" : "")).Trim();
    }
}
