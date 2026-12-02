using Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Api.Services;

/// <summary>
/// 2026-09-24: ubicación de los productos en el depósito. Se arranca por PLANTA (lo que más tiempo
/// hace perder es subir a buscar algo que estaba abajo) y una ZONA corta opcional. El texto que se
/// muestra en todos lados sale de acá, así se lee igual en el armado, en el celu y en MeLi Depósito.
/// Cuando haya pasillo y estante se suman acá sin tocar lo ya cargado.
/// </summary>
public static class UbicacionHelper
{
    public static readonly (string Codigo, string Nombre)[] Plantas =
    {
        ("PB", "Planta baja"),
        ("P1", "Primer piso"),
        ("OTRO", "Otro depósito"),
    };

    public static bool PlantaValida(string? planta) => Plantas.Any(p => p.Codigo == planta);

    public static string NombrePlanta(string? planta) =>
        Plantas.FirstOrDefault(p => p.Codigo == planta).Nombre ?? planta ?? "";

    /// <summary>Zona en mayúsculas, sin espacios de más. Vacía → null.</summary>
    public static string? NormalizarZona(string? zona)
    {
        if (string.IsNullOrWhiteSpace(zona)) return null;
        var z = string.Join(' ', zona.Trim().ToUpperInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return z.Length > 30 ? z[..30] : z;
    }

    /// <summary>"PB · TOST", "P1", o null si no tiene planta.</summary>
    public static string? Texto(string? planta, string? zona)
    {
        if (string.IsNullOrEmpty(planta)) return null;
        return string.IsNullOrEmpty(zona) ? planta : $"{planta} · {zona}";
    }
}

/// <summary>
/// 2026-12-02: el PLANO del depósito es el único lugar donde se decide dónde va un producto.
/// Las pantallas viejas (Ubicaciones, Stock ideal, tareas del depósito) solo MUESTRAN el estante
/// del plano; la planta vieja (PB/P1) queda como pista y solo se puede corregir si el producto
/// todavía no tiene ningún estante en el plano.
/// </summary>
public static class LugarPlanoHelper
{
    public const string MsgUsarPlano = "Para cambiarlo usá 📦 Ubicar en el plano.";

    /// <summary>ProductoId → códigos de estante del plano ("C4-F1-R2-A2", ...). Una sola consulta
    /// para todos los ids (no uno por uno). Los productos sin estante no aparecen.</summary>
    public static async Task<Dictionary<int, List<string>>> CodigosAsync(AppDbContext db, IEnumerable<int> ids)
    {
        var lista = ids.Distinct().ToList();
        if (lista.Count == 0) return new();
        var filas = await db.DepositoEstanteProductos.AsNoTracking()
            .Where(a => lista.Contains(a.ProductoId))
            .Join(db.DepositoPlanoElementos.AsNoTracking(), a => a.ElementoId, e => e.Id,
                (a, e) => new { a.ProductoId, a.Cara, a.Posicion, a.Nivel, Rack = e })
            .ToListAsync();
        return filas.GroupBy(f => f.ProductoId).ToDictionary(g => g.Key, g => g
            .OrderBy(l => l.Rack.Codigo).ThenBy(l => l.Cara).ThenBy(l => l.Nivel).ThenBy(l => l.Posicion)
            .Select(l => Api.Controllers.DepositoPlanoController.CodigoEstante(l.Rack, l.Cara, l.Posicion, l.Nivel))
            .Distinct().ToList());
    }

    /// <summary>Mensaje de 400 cuando quieren tocar la planta de algo que ya está en el plano.</summary>
    public static string MsgYaEnPlano(IEnumerable<string> codigos)
        => $"Este producto ya está ubicado en el plano ({string.Join(", ", codigos)}). {MsgUsarPlano}";
}
