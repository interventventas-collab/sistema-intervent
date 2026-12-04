using System.Globalization;
using Web.Models;

namespace Web.Services;

/// <summary>29/11/2026: pedido de los socios — en Alquileres lo más importante es el DÍA DEL EVENTO
/// (la fiesta), no la entrega ni el retiro. Lo comparten Reservas (compu), Oficina → Alquileres (celu)
/// y el Calendario: fecha+horario del evento, totales de cada día ("990 sillas · 10 mesas") y lo que
/// falta del depósito ese día.</summary>
public static class AlqDias
{
    private static readonly CultureInfo Ar = CultureInfo.GetCultureInfo("es-AR");

    /// <summary>Día del evento; si no lo cargaron, el de la entrega (para que no desaparezca de la lista).</summary>
    public static DateTime DiaEvento(AlqReservaDto r) => (r.FechaEvento ?? r.FechaEntrega).Date;

    /// <summary>"21:00 a 04:00", "desde 21:00", "hasta 04:00" o "" si no hay horario.</summary>
    public static string Horario(AlqReservaDto r)
    {
        var h1 = Hora(r.HoraInicio);
        var h2 = Hora(r.HoraFin);
        if (h1.Length > 0 && h2.Length > 0) return $"{h1} a {h2}";
        if (h1.Length > 0) return $"desde {h1}";
        if (h2.Length > 0) return $"hasta {h2}";
        return "";
    }

    /// <summary>"9am", "15.30", "20 hs", "1500" → "09:00", "15:30"… Si no se entiende, queda como está.
    /// Misma cuenta que AlqTexto.Hora en la API.</summary>
    public static string Hora(string? s)
    {
        var v = (s ?? "").Trim();
        var m = System.Text.RegularExpressions.Regex.Match(v, @"^(\d{1,2})(?:[:.]?(\d{2}))?\s*(am|pm|hs|h)?\.?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!m.Success) return v;
        var h = int.Parse(m.Groups[1].Value);
        var min = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 0;
        if (m.Groups[3].Value.Equals("pm", StringComparison.OrdinalIgnoreCase) && h < 12) h += 12;
        return h > 23 || min > 59 ? v : $"{h:00}:{min:00}";
    }

    /// <summary>Entrega y retiro para mostrar: "sáb 19/12", o "a coordinar" si no los cargaron
    /// (la fecha que viene es una estimada, solo para el stock y el mapa).</summary>
    public static string Sale(AlqReservaDto r) => r.EntregaSinFecha ? "a coordinar" : DiaCorto(r.FechaEntrega);
    public static string Vuelve(AlqReservaDto r) => r.RetiroSinFecha ? "a coordinar" : DiaCorto(r.FechaRetiro);

    /// <summary>"sáb 19/12"</summary>
    public static string DiaCorto(DateTime d) => d.ToString("ddd dd/MM", Ar);

    private static bool Cerrada(AlqReservaDto r) => r.Estado is "finalizado" or "cancelado";

    // "SILLAS SIN APOYABRAZOS BLANCA" → "silla"; "MANTELES ..." → "mantel"
    private static string Sustantivo(string? nombre)
    {
        var n = System.Text.RegularExpressions.Regex.Replace(nombre ?? "", @"\(.*?\)", " ").Trim().ToLowerInvariant();
        var sp = n.IndexOf(' ');
        var w = sp < 0 ? n : n[..sp];
        if (w.Length > 3 && w.EndsWith("es") && "lrnd".Contains(w[^3])) return w[..^2];
        if (w.Length > 3 && w.EndsWith('s')) return w[..^1];
        return w;
    }

    public static string Plural(string w, int n) =>
        n == 1 || w.Length == 0 ? w : ("aeiouáéíóú".Contains(w[^1]) ? w + "s" : w + "es");

    /// <summary>Total por tipo de cosa (sillas, mesas, manteles…) de esas reservas. Solo equipos del
    /// catálogo: los renglones escritos a mano (flete, etc.) no se cuentan.</summary>
    public static List<(string Nombre, int Cant)> Totales(IEnumerable<AlqReservaDto> rs, bool soloLoQueFalta = false) =>
        rs.SelectMany(r => r.Items)
          .Where(i => i.EquipoId.HasValue && !i.EsLibre)
          .GroupBy(i => Sustantivo(i.EquipoNombre))
          .Select(g => (Nombre: g.Key, Cant: g.Sum(i => soloLoQueFalta ? i.Falta : i.Cantidad)))
          .Where(x => x.Cant > 0 && x.Nombre.Length > 0)
          .OrderByDescending(x => x.Cant)
          .ToList();

    /// <summary>"990 sillas · 10 mesas"</summary>
    public static string TotalesTexto(IEnumerable<AlqReservaDto> rs, bool soloLoQueFalta = false) =>
        string.Join(" · ", Totales(rs, soloLoQueFalta).Select(t => $"{t.Cant.ToString("N0", Ar)} {Plural(t.Nombre, t.Cant)}"));

    /// <summary>Lo que no alcanza ese día: para cada equipo que usan esas reservas, stock menos lo que
    /// está afuera ese día (las reservas que lo cubren + las atrasadas que todavía no volvieron).
    /// Misma cuenta que el cuadro "Qué hay que armar" de Reservas. Devuelve "faltan 90 sillas sin apoyabrazos blanca".</summary>
    public static List<string> Faltantes(IEnumerable<AlqReservaDto> delDia, IEnumerable<AlqReservaDto> todas,
        IEnumerable<AlqEquipoDto>? equipos, DateTime dia, DateTime hoy)
    {
        if (equipos is null) return new();
        var stock = equipos.ToDictionary(e => e.Id, e => (e.StockTotal, e.Nombre));
        var ids = delDia.SelectMany(r => r.Items).Where(i => i.EquipoId.HasValue).Select(i => i.EquipoId!.Value).Distinct();
        var res = new List<string>();
        foreach (var id in ids)
        {
            if (!stock.TryGetValue(id, out var e)) continue;
            var fuera = 0;
            foreach (var r in todas)
            {
                if (Cerrada(r)) continue;
                var cubre = r.FechaEntrega.Date <= dia && r.FechaRetiro.Date >= dia;
                var enLaCalle = r.Estado == "entregado" || r.EntregadoPorRepartidorId.HasValue
                                || r.FechaEntrega.Date < hoy || r.Items.Any(i => i.CantidadDevuelta > 0);
                var sigueAfuera = enLaCalle && r.FechaRetiro.Date < dia;
                if (!cubre && !sigueAfuera) continue;
                fuera += r.Items.Where(i => i.EquipoId == id).Sum(i => i.Falta);
            }
            var falta = fuera - e.StockTotal;
            if (falta > 0)
            {
                var nom = System.Text.RegularExpressions.Regex.Replace(e.Nombre ?? "", @"\(.*?\)", " ");
                nom = System.Text.RegularExpressions.Regex.Replace(nom, @"\s+", " ").Trim().ToLowerInvariant();
                res.Add($"faltan {falta.ToString("N0", Ar)} {nom}");
            }
        }
        return res;
    }
}
