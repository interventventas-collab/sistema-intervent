using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Api.Controllers;
using Api.Data;
using Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Api.Services;

/// <summary>
/// 2026-12-24: en qué estantes del plano están las bolsas de café crudo y cuántas hay en cada uno.
/// Lo que no está en ningún estante es "sin ubicar" (Bolsas − suma de los lugares), no se guarda aparte.
/// Lo usan la ficha de la bolsa (CafeCrudoController) y el plano (DepositoPlanoController), con la misma cuenta.
/// En el plano el crudo viaja como un producto con id NEGATIVO (−Id del crudo; el lugar, −Id del lugar).
/// Todo cambio toca CafeCrudo (tiene Version): si dos personas guardan a la vez, la segunda repite.
/// </summary>
public static class CrudoLugares
{
    public sealed record Estante(DepositoPlanoElemento Rack, int Cara, int Pos, int Nivel)
    {
        public string Codigo => DepositoPlanoController.CodigoEstante(Rack, Cara, Pos, Nivel);
    }
    /// <summary>Cuánto cambió un lugar en un movimiento (para poder deshacerlo). Va como JSON en el historial.</summary>
    public sealed record Delta(int E, int C, int P, int N, decimal D);
    public sealed class ErrorCrudo(string msg) : Exception(msg);

    public static string N(decimal d) => d.ToString("0.##", CultureInfo.InvariantCulture).Replace('.', ',');
    public static string Bol(decimal b) => N(b) + (b == 1 ? " bolsa" : " bolsas");
    public static bool EsMedia(decimal b) => b * 2 == Math.Truncate(b * 2);

    public static Task<List<CafeCrudoUbicacion>> DeAsync(AppDbContext db, int crudoId)
        => db.CafeCrudoUbicaciones.Include(u => u.Elemento).Where(u => u.CrudoId == crudoId).OrderBy(u => u.Id).ToListAsync();

    public static decimal SinUbicar(CafeCrudo c, IEnumerable<CafeCrudoUbicacion> lugares) => c.Bolsas - lugares.Sum(l => l.Bolsas);

    public static string CodigoDe(CafeCrudoUbicacion l) => DepositoPlanoController.CodigoEstante(l.Elemento!, l.Cara, l.Posicion, l.Nivel);

    public static async Task<Estante> EstanteAsync(AppDbContext db, string codigo)
    {
        var (rack, cara, pos, niv, error) = await DepositoPlanoController.ResolverEstanteAsync(db, codigo, true);
        return rack is null ? throw new ErrorCrudo(error ?? "Ese estante no existe.") : new Estante(rack, cara, pos, niv);
    }

    /// <summary>Suma (o resta) bolsas en un lugar. No toca el total del crudo.</summary>
    public static void Cambiar(AppDbContext db, CafeCrudo c, List<CafeCrudoUbicacion> lugares, Estante e, decimal d, List<Delta> deltas)
    {
        if (d == 0) return;
        var l = lugares.FirstOrDefault(x => x.ElementoId == e.Rack.Id && x.Cara == e.Cara && x.Posicion == e.Pos && x.Nivel == e.Nivel);
        if (l is null)
        {
            l = new CafeCrudoUbicacion { CrudoId = c.Id, ElementoId = e.Rack.Id, Elemento = e.Rack, Cara = e.Cara, Posicion = e.Pos, Nivel = e.Nivel };
            db.CafeCrudoUbicaciones.Add(l); lugares.Add(l);
        }
        l.Bolsas += d;
        if (l.Bolsas < 0) throw new ErrorCrudo($"En {e.Codigo} no hay tantas bolsas de {c.Nombre}.");
        if (l.Bolsas == 0) { lugares.Remove(l); db.CafeCrudoUbicaciones.Remove(l); }
        deltas.Add(new Delta(e.Rack.Id, e.Cara, e.Pos, e.Nivel, d));
    }

    public static Estante De(CafeCrudoUbicacion l) => new(l.Elemento!, l.Cara, l.Posicion, l.Nivel);

    /// <summary>Saca bolsas: de un lugar (id), de "sin ubicar" (0) o solo (null): primero lo sin ubicar y después los estantes.
    /// Devuelve de dónde salieron, escrito.</summary>
    public static string Sacar(AppDbContext db, CafeCrudo c, List<CafeCrudoUbicacion> lugares, decimal q, int? lugarId, List<Delta> deltas, int? menosEste = null)
    {
        var sin = SinUbicar(c, lugares);
        if (lugarId is > 0)
        {
            var l = lugares.FirstOrDefault(x => x.Id == lugarId) ?? throw new ErrorCrudo($"{c.Nombre} ya no está en ese estante, actualizá la pantalla.");
            var cod = CodigoDe(l);
            if (q > l.Bolsas) throw new ErrorCrudo($"En {cod} hay {Bol(l.Bolsas)} de {c.Nombre}.");
            Cambiar(db, c, lugares, De(l), -q, deltas);
            return cod;
        }
        if (lugarId == 0)
        {
            if (q > sin) throw new ErrorCrudo($"De {c.Nombre} hay {Bol(sin)} sin ubicar.");
            return "sin ubicar";
        }
        var partes = new List<string>();
        var falta = q;
        if (sin > 0) { var t = Math.Min(sin, falta); falta -= t; if (t > 0) partes.Add("sin ubicar"); }
        foreach (var l in lugares.Where(x => x.Id != menosEste).ToList())
        {
            if (falta <= 0) break;
            var t = Math.Min(l.Bolsas, falta); falta -= t;
            partes.Add(CodigoDe(l));
            Cambiar(db, c, lugares, De(l), -t, deltas);
        }
        if (falta > 0) throw new ErrorCrudo($"De {c.Nombre} no alcanza: hay {N(c.Bolsas)}.");
        return string.Join(" + ", partes);
    }

    /// <summary>kg: kilos que cambian; null = bolsas × peso (solo se pasa cuando también se editó el peso).</summary>
    public static CafeCrudoMovimiento Anotar(AppDbContext db, CafeCrudo c, string tipo, decimal queda, Guid grupo, string usuario, string? detalle = null, List<Delta>? deltas = null, decimal? kg = null)
    {
        var ahora = DateTime.UtcNow;
        var m = new CafeCrudoMovimiento
        {
            KgBolsa = c.KgBolsa, Kg = kg ?? (queda - c.Bolsas) * c.KgBolsa,
            CrudoId = c.Id, Tipo = tipo, Antes = c.Bolsas, Despues = queda, Grupo = grupo, Usuario = usuario, CreatedAt = ahora,
            Detalle = detalle is { Length: > 300 } ? detalle[..300] : detalle,
            Lugares = deltas is { Count: > 0 } ? JsonSerializer.Serialize(deltas) : null,
        };
        db.CafeCrudoMovimientos.Add(m);
        c.Bolsas = queda;
        c.UltimoMovimientoAt = ahora;
        return m;
    }

    /// <summary>Pasa bolsas de un lugar a otro (destino null = quedan sin ubicar). El total no cambia.</summary>
    public static void Mudar(AppDbContext db, CafeCrudo c, List<CafeCrudoUbicacion> lugares, decimal q, int? desdeId, Estante? hacia, string usuario)
    {
        if (q <= 0 || !EsMedia(q)) throw new ErrorCrudo("Las bolsas van enteras o con media (por ejemplo 3 o 3,5).");
        var destino = hacia is null ? null : lugares.FirstOrDefault(x => x.ElementoId == hacia.Rack.Id && x.Cara == hacia.Cara && x.Posicion == hacia.Pos && x.Nivel == hacia.Nivel);
        if ((destino is not null && destino.Id == desdeId) || (hacia is null && desdeId == 0)) throw new ErrorCrudo("Elegí un lugar distinto al que ya tienen.");
        var deltas = new List<Delta>();
        var de = Sacar(db, c, lugares, q, desdeId, deltas, destino?.Id);
        if (hacia is not null) Cambiar(db, c, lugares, hacia, q, deltas);
        Anotar(db, c, "MUDANZA", c.Bolsas, Guid.NewGuid(), usuario, $"{Bol(q)}: {de} → {hacia?.Codigo ?? "sin ubicar"}", deltas);
    }

    // ───────────── lo que muestra el plano ─────────────

    public sealed record Lugar(int Id, DepositoPlanoElemento Rack, int Cara, int Pos, int Nivel, decimal Bolsas);
    public sealed record Item(int Id, string Nombre, string? Tono, decimal Bolsas, string? Proveedor, List<Lugar> Lugares, DateTime? At, bool Elaborado)
    {
        public int ProductoId => -Id;
        public string Titulo => Nombre.ToUpperInvariant() + (Elaborado ? " · elaborado" : " · crudo");
        public decimal SinUbicar => Bolsas - Lugares.Sum(l => l.Bolsas);
        public string Foto => $"/api/cafe/crudo/bolsa/{Tono ?? "NATURAL"}{(Elaborado ? "-E" : "")}.svg";
    }

    public static async Task<List<Item>> TodosAsync(AppDbContext db)
    {
        var cs = await db.CafeCrudos.AsNoTracking().Where(c => c.IsActive).OrderBy(c => c.Nombre)
            .Select(c => new { c.Id, c.Nombre, c.Tono, c.Bolsas, c.Elaborado, c.UltimoMovimientoAt, Prov = db.CafeProveedores.Where(p => p.Id == c.ProveedorId).Select(p => p.Nombre).FirstOrDefault() }).ToListAsync();
        var ls = await db.CafeCrudoUbicaciones.AsNoTracking().Include(u => u.Elemento).ToListAsync();
        return cs.Select(c => new Item(c.Id, c.Nombre, c.Tono, c.Bolsas, c.Prov,
            ls.Where(l => l.CrudoId == c.Id).Select(l => new Lugar(l.Id, l.Elemento!, DepositoPlanoController.NormCara(l.Elemento!, l.Cara), l.Posicion, l.Nivel, l.Bolsas))
              .OrderBy(l => l.Rack.Codigo).ThenBy(l => l.Nivel).ToList(), c.UltimoMovimientoAt, c.Elaborado)).ToList();
    }

    private static string Plano(string s)
        => new(s.Normalize(System.Text.NormalizationForm.FormD).Where(ch => CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark).ToArray());

    /// <summary>Todas las palabras tienen que estar en el nombre, el proveedor o "café crudo bolsa".</summary>
    public static bool Coincide(Item c, string? q)
    {
        var donde = Plano($"cafe {(c.Elaborado ? "elaborado" : "")} crudo bolsas {c.Nombre} {c.Proveedor}").ToLowerInvariant();
        return (q ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).All(p => donde.Contains(Plano(p).ToLowerInvariant()));
    }

    /// <summary>"12", "12 bolsas" o "3,5". Null = no dijo cuántas.</summary>
    public static decimal? Cantidad(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var m = Regex.Match(s.Trim(), @"^(\d{1,5}(?:[.,]\d)?)(?:\s*bolsas?)?$", RegexOptions.IgnoreCase);
        return m.Success ? decimal.Parse(m.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture)
            : throw new ErrorCrudo("Poné cuántas bolsas, por ejemplo 3 o 3,5.");
    }

    /// <summary>Tela, contorno: los mismos tonos que dibuja la pantalla (CafeCrudoBolsas.razor).</summary>
    public static readonly Dictionary<string, (string Tela, string Borde)> Colores = new()
    {
        ["NATURAL"] = ("#cfae78", "#8b6b42"), ["CLARO"] = ("#ebdfc6", "#a08c69"), ["TOSTADO"] = ("#bd8447", "#74491f"), ["OSCURO"] = ("#6b4630", "#3a2115"),
        ["ROJIZO"] = ("#c67a62", "#81402c"), ["VERDE"] = ("#a3b078", "#616f3b"), ["AZUL"] = ("#94adbf", "#4d687c"), ["GRIS"] = ("#bcb7ae", "#77726a"),
    };

    /// <summary>Un color por bolsa (máximo 40) para dibujar el estante.</summary>
    public static List<string> ColoresDe(IEnumerable<(string? Tono, decimal Bolsas)> xs)
        => xs.SelectMany(x => Enumerable.Repeat(Colores.GetValueOrDefault(x.Tono ?? "NATURAL", Colores["NATURAL"]).Tela, (int)Math.Min(40, Math.Ceiling(x.Bolsas)))).Take(40).ToList();
}
