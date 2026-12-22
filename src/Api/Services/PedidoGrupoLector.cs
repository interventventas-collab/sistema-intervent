using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Api.Services;

/// <summary>22/12/2026 — Lee el texto de un mensaje del grupo de pedidos y SUGIERE: comprobante ("Xxxx" = cotización,
/// "####" = factura) y cliente (por teléfono, CUIT, dirección o nombre). Solo texto, sin base: lo usa PedidosGrupoService.</summary>
public static partial class PedidoGrupoLector
{
    /// <summary>Cliente ya preparado para comparar (se arma una vez y se guarda unos minutos).</summary>
    public record Ficha(int Id, string Nombre, string? Domicilio, bool CompraSeguido, List<HashSet<string>> Nombres,
        List<HashSet<string>> Direcciones, HashSet<string> Telefonos, string? Cuit);
    public record Sugerido(int Id, string Nombre, string? Domicilio, string Motivo);
    /// <summary>Seguro = hay uno claro (se elige solo al cargar). Si no, son opciones para elegir.</summary>
    public record Resultado(List<Sugerido> Clientes, bool Seguro);
    public static readonly Resultado Nada = new(new(), false);

    // La marca puede venir sola en el renglón o pegada a lo que sigue ("Xxxx Esteban Echeverría 290").
    [GeneratedRegex(@"^\s*(?:(?<x>x{2,})(?![a-z])|(?<f>#{2,}))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Marca();
    [GeneratedRegex(@"^\d{1,2} de [a-z]+ \d{2,5}\b")] private static partial Regex CalleConFecha();   // "9 de julio 450"
    [GeneratedRegex(@"\b(carga|cargar|entrega|entregar|entregan|paga|pago|cobra|cobrar|abona|importante|gracias|urgente)\b")]
    private static partial Regex Aviso();

    // Renglón que SOLO dice cómo o cuándo va ("Radar miércoles o jueves"): no es el cliente. "Santo Domingo 450" sí puede serlo.
    [GeneratedRegex(@"^(?:(?:radar|retira|retiran|transporte|envio|reparto|flete|lunes|martes|miercoles|jueves|viernes|sabado|domingo|hoy|manana|pasado|semana|proxima|proximo|a|o|y|u|e|el|la|para|por|de|en|am|pm|tarde|temprano|mediodia|sin|falta)(?: |$))+$")]
    private static partial Regex SoloCuando();

    private static readonly HashSet<string> Comunes = new()
    { "srl", "sas", "calle", "avenida", "del", "las", "los", "para", "con", "por", "esquina", "local", "piso", "dto", "depto",
      "pedido", "cliente", "hoy", "alq", "bar", "cafe", "cafeteria", "resto", "restaurant", "restaurante", "san", "santa", "general" };

    private static string PrimerRenglon(string texto)
        => texto.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l != "") ?? "";

    /// <summary>"COTIZACION", "FACTURA" o null (sin marca).</summary>
    public static string? Tipo(string texto)
    {
        var m = Marca().Match(PrimerRenglon(texto));
        return !m.Success ? null : m.Groups["x"].Success ? "COTIZACION" : "FACTURA";
    }

    public static bool Arranca(string texto) => Tipo(texto) is not null;

    public static Ficha Preparar(int id, string nombre, string? razon, string? domEntrega, string? direccion, string? tel, string? tel2, string? cuit, bool compraSeguido)
        => new(id, nombre, string.IsNullOrWhiteSpace(domEntrega) ? direccion : domEntrega, compraSeguido,
            new[] { nombre, razon }.Select(Palabras).Where(p => p.Count > 0).ToList(),
            new[] { domEntrega, direccion }.Select(d => Plano(d).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet()).Where(p => p.Count > 1).ToList(),
            RepetidosService.Telefonos(tel, tel2), Cuit(cuit));

    public static Resultado Buscar(string texto, IReadOnlyCollection<Ficha> fichas)
    {
        var renglones = texto.Replace("\r", "").Split('\n').Select(l => l.Trim()).Where(l => l != "").ToList();
        if (renglones.Count == 0) return Nada;
        renglones[0] = Marca().Replace(renglones[0], "");
        // El cliente va arriba: los 2 primeros renglones que no son un producto ("2 k ...") ni un aviso ("se entrega...").
        var cabeza = renglones.Select(Plano).Where(l => l != "" && (!char.IsDigit(l[0]) || CalleConFecha().IsMatch(l)) && !Aviso().IsMatch(l) && !SoloCuando().IsMatch(l)).Take(2).ToList();
        var tels = RepetidosService.Telefonos(texto);
        var cuits = Regex.Matches(texto, @"\b\d{2}[- ]?\d{8}[- ]?\d\b").Select(m => Cuit(m.Value)).OfType<string>().ToHashSet();

        var puntos = new List<(Ficha F, double P, string Motivo)>();
        foreach (var f in fichas)
        {
            double mejor = 0; var motivo = "";
            void Probar(double p, string m) { if (p > mejor) { mejor = p; motivo = m; } }
            if (f.Cuit is not null && cuits.Contains(f.Cuit)) Probar(100, "coincide el CUIT");
            if (tels.Count > 0 && f.Telefonos.Overlaps(tels)) Probar(100, "coincide el teléfono");
            foreach (var l in cabeza)
            {
                foreach (var n in f.Nombres) Probar(PuntosNombre(Palabras(l), n), "coincide el nombre");
                foreach (var d in f.Direcciones) Probar(PuntosDireccion(l, d), "coincide la dirección");
            }
            if (mejor >= 60) puntos.Add((f, mejor + (f.CompraSeguido ? 6 : 0), motivo));
        }
        if (puntos.Count == 0) return Nada;
        var orden = puntos.OrderByDescending(x => x.P).ThenBy(x => x.F.Nombre).ToList();
        var seguro = orden[0].P >= 85 && (orden.Count == 1 || orden[1].P <= orden[0].P - 12);
        return new(orden.Take(seguro ? 1 : 3).Select(x => new Sugerido(x.F.Id, x.F.Nombre, x.F.Domicilio, x.Motivo)).ToList(), seguro);
    }

    private static double PuntosNombre(HashSet<string> renglon, HashSet<string> nombre)
    {
        if (renglon.Count == 0) return 0;
        var iguales = nombre.Count(n => renglon.Any(r => Parecidas(r, n)));
        if (iguales == 0) return 0;
        if (iguales == nombre.Count) return nombre.Count >= 2 ? 95 : nombre.First().Length >= 5 ? (renglon.Count == 1 ? 90 : 72) : 60;
        // Escribieron menos que lo que dice la ficha ("Graciela Neira" → "Graciela Neira alq Formosa").
        if (iguales >= renglon.Count) return renglon.Count >= 2 ? 86 : renglon.First().Length >= 4 ? 64 : 0;
        return 0;
    }

    private static double PuntosDireccion(string renglon, HashSet<string> dir)
    {
        double mejor = 0;
        var t = renglon.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 1; i < t.Length; i++)
        {
            if (t[i].Length is < 2 or > 5 || !t[i].All(char.IsDigit) || !dir.Contains(t[i])) continue;
            var calle = t[..i].Where(p => p.Length >= 4 && !p.All(char.IsDigit) && !Comunes.Contains(p)).ToList();
            if (calle.Count == 0) continue;
            var hay = calle.Count(p => dir.Any(d => Parecidas(p, d)));
            if (hay > 0) mejor = Math.Max(mejor, 62 + 30.0 * hay / calle.Count);
        }
        return mejor;
    }

    /// <summary>Iguales, o con una sola letra de diferencia si la palabra es larga (Echeverria / Echeveria).</summary>
    internal static bool Parecidas(string a, string b)
    {
        if (a == b) return true;
        if (a.Length < 6 || b.Length < 6 || Math.Abs(a.Length - b.Length) > 1 || a[0] != b[0]) return false;
        int i = 0; while (i < a.Length && i < b.Length && a[i] == b[i]) i++;
        int x = a.Length - 1, y = b.Length - 1;
        while (x >= i && y >= i && a[x] == b[y]) { x--; y--; }
        return x - i < 1 && y - i < 1;
    }

    private static HashSet<string> Palabras(string? s)
        => Plano(s).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(p => p.Length >= 3 && !p.All(char.IsDigit) && !Comunes.Contains(p)).ToHashSet();

    private static string? Cuit(string? c)
    {
        var d = new string((c ?? "").Where(char.IsDigit).ToArray());
        return d.Length == 11 && d.Distinct().Count() > 2 ? d : null;
    }

    private static string Plano(string? s)
    {
        var sb = new StringBuilder();
        foreach (var ch in (s ?? "").Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                sb.Append(char.IsLetterOrDigit(ch) ? char.ToLowerInvariant(ch) : ' ');
        return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
    }
}
