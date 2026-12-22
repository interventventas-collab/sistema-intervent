using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Api.Services;

/// <summary>22/12/2026 — Lee UN renglón de un pedido ("2 k bracol") y busca productos parecidos, sin inteligencia artificial.
/// Solo texto: lo usa PedidoGrupoSugeridorService para armar los candidatos y como respaldo si la IA no contesta.</summary>
public static partial class PedidoGrupoProductos
{
    /// <summary>Formato null = no dice cómo (que decida la ficha). Clave = lo pedido sin cantidad, para recordar lo aceptado.</summary>
    public record Renglon(string Texto, int Cantidad, string? Formato, string Clave);
    public record Prod(int Id, string Sku, string Nombre, string Categoria, string? Marca, HashSet<string> Palabras);

    private const string Kilo = @"(?:k|kg|kgs|kilo|kilos)\b\.?";
    [GeneratedRegex(@"^(?:(?<n>\d{1,4})\s*(?:x|de|u|un|unid\w*|paq\w*|bolsas?)?\s+)?(?:(?<m>1/2|½|medio|0[.,]5)|(?<c>1/4|¼|cuarto|0[.,]25))(?![\d/])\s*(?:" + Kilo + @")?\s*(?:de\s+)?(?<r>\D.*)$")]
    private static partial Regex Fraccion();
    [GeneratedRegex(@"^(?<n>\d{1,4})\s*" + Kilo + @"\s*(?:de\s+)?(?<r>.+)$")] private static partial Regex Kilos();
    [GeneratedRegex(@"^(?<n>\d{1,4})\s*(?:cajas?|bultos?)\b\.?\s*(?:de\s+)?(?<r>.+)$")] private static partial Regex Bultos();
    [GeneratedRegex(@"^(?<n>\d{1,4})\s*(?:x|u|un|unid\w*|paq\w*)?\s+(?<r>.+)$")] private static partial Regex Suelto();
    [GeneratedRegex(@"^\d{1,2} de [a-z]+ \d{2,5}\b")] private static partial Regex Calle();   // "9 de julio 450"

    /// <summary>null = no arranca con una cantidad (cliente, dirección, aviso…).</summary>
    public static Renglon? Leer(string renglon)
    {
        var t = SinAcentos(renglon).Trim().TrimStart('-', '*', '•', '·').Trim();
        if (t == "" || Calle().IsMatch(t)) return null;
        foreach (var (rx, fmt) in new (Regex, string?)[] { (Fraccion(), "?"), (Kilos(), "1KG"), (Bultos(), "BULTO"), (Suelto(), null) })
        {
            var m = rx.Match(t);
            if (!m.Success) continue;
            var clave = Clave(m.Groups["r"].Value);
            if (clave == "") return null;
            var n = m.Groups["n"].Success ? int.Parse(m.Groups["n"].Value) : 1;
            return n < 1 ? null : new(renglon.Trim(), n, fmt == "?" ? (m.Groups["m"].Success ? "MEDIO" : "CUARTO") : fmt, clave);
        }
        return null;
    }

    public static string Clave(string s)
    {
        var c = string.Join(' ', Trozos(s));
        return c.Length <= 200 ? c : c[..200];
    }

    public static Prod Preparar(int id, string? sku, string nombre, string categoria, string? marca)
        => new(id, sku ?? "", nombre, categoria, marca, Trozos($"{nombre} {marca} {sku}").ToHashSet());

    /// <summary>Los que más se parecen, de mayor a menor (1 = están todas las palabras). `compro` = veces que ese cliente lo llevó.</summary>
    public static List<(Prod P, double Puntos)> Buscar(Renglon r, IEnumerable<Prod> prods, IReadOnlyDictionary<int, int> compro, int max)
    {
        var q = r.Clave.Split(' ').Where(p => p.Length >= 2 && p is not ("de" or "del" or "la" or "el" or "en" or "con")).ToList();
        if (q.Count == 0) return new();
        return prods.Select(p => (P: p, Texto: q.Average(w => Palabra(w, p))))
            .Where(x => x.Texto >= 0.45)
            .Select(x => (x.P, Puntos: x.Texto + (compro.ContainsKey(x.P.Id) ? 0.25 : 0) + (r.Formato is "1KG" or "MEDIO" or "CUARTO" && x.P.Categoria == "CAFE" ? 0.1 : 0)))
            .OrderByDescending(x => x.Puntos).ThenByDescending(x => compro.GetValueOrDefault(x.P.Id)).ThenBy(x => x.P.Nombre.Length)
            .Take(max).ToList();
    }

    /// <summary>Claro = están todas las palabras y el segundo queda lejos.</summary>
    public static bool EsClaro(List<(Prod P, double Puntos)> c) => c.Count > 0 && c[0].Puntos >= 0.95 && (c.Count == 1 || c[0].Puntos - c[1].Puntos >= 0.2);

    private static double Palabra(string w, Prod p)
    {
        if (p.Palabras.Contains(w)) return 1;
        if (w.All(char.IsDigit)) return 0;
        double mejor = 0;
        foreach (var x in p.Palabras)
        {
            if (w.Length >= 3 && x.StartsWith(w, StringComparison.Ordinal) || x.Length >= 4 && w.StartsWith(x, StringComparison.Ordinal)) mejor = Math.Max(mejor, 0.85);
            else if (PedidoGrupoLector.Parecidas(w, x)) mejor = Math.Max(mejor, 0.8);
        }
        // "bracol" = BRAsil COLombia: dos palabras pegadas y cortadas.
        if (mejor == 0 && w.Length >= 5)
            for (var i = 2; i <= w.Length - 2 && mejor == 0; i++)
                if (p.Palabras.Any(x => x.StartsWith(w[..i], StringComparison.Ordinal)) && p.Palabras.Any(x => x.StartsWith(w[i..], StringComparison.Ordinal))) mejor = 0.7;
        return mejor;
    }

    private static IEnumerable<string> Trozos(string s)
        => Regex.Split(SinAcentos(s), "[^a-z0-9]+").Where(x => x != "");

    private static string SinAcentos(string s)
    {
        var sb = new StringBuilder();
        foreach (var ch in s.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark) sb.Append(char.ToLowerInvariant(ch));
        return sb.ToString();
    }
}
