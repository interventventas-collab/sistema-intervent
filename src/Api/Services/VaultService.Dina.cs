using System.Text.Json;
using Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Api.Services;

/// <summary>30/11/2026 — DINA (ahorro) y el candado de Cajas. Usan la MISMA clave de Nitro:
/// - Cajas: los saldos solo salen si el pedido trae un token de Nitro abierto.
/// - DINA: cada movimiento se guarda cifrado entero (AES-256-GCM con la clave de Nitro): cantidad,
///   moneda, ubicación, nota y fecha. En la base no queda nada legible.</summary>
public partial class VaultService
{
    /// <summary>¿El token es de una sesión de Nitro abierta? (renueva el auto-cierre).</summary>
    public bool SesionAbierta(string? token) => GetKeyForToken(token) is not null;

    public record DinaDatos(string Fecha, string Mov, string Que, decimal Cantidad, string Ubicacion, string? Nota);
    public record DinaItem(int Id, string Fecha, string Mov, string Que, decimal Cantidad, string Ubicacion, string? Nota, DateTime CreatedAt, string? CreatedBy);

    private static readonly JsonSerializerOptions DinaJson = new(JsonSerializerDefaults.Web);

    private static string? ValidarDina(DinaDatos d)
    {
        if (d.Mov is not ("ingreso" or "retiro")) return "Elegí Ingreso o Retiro.";
        if (d.Que is not ("green" or "argentos")) return "Elegí Green o Argentos.";
        if (d.Cantidad <= 0m) return "Poné la cantidad.";
        if (string.IsNullOrWhiteSpace(d.Ubicacion)) return "Escribí la ubicación.";
        if (!DateOnly.TryParse(d.Fecha, out _)) return "Fecha inválida.";
        return null;
    }

    private static DinaDatos Limpiar(DinaDatos d) => d with
    {
        Ubicacion = d.Ubicacion.Trim(),
        Nota = string.IsNullOrWhiteSpace(d.Nota) ? null : d.Nota.Trim(),
        Cantidad = Math.Round(d.Cantidad, 2)
    };

    public async Task<List<DinaItem>> DinaListarAsync(string token)
    {
        var key = GetKeyForToken(token) ?? throw new UnauthorizedAccessException("Bóveda bloqueada.");
        var filas = await _db.DinaMovimientos.AsNoTracking().OrderByDescending(x => x.Id).ToListAsync();
        var res = new List<DinaItem>();
        foreach (var f in filas)
        {
            var d = JsonSerializer.Deserialize<DinaDatos>(Decrypt(f.DatosEnc, key), DinaJson)!;
            res.Add(new DinaItem(f.Id, d.Fecha, d.Mov, d.Que, d.Cantidad, d.Ubicacion, d.Nota, f.CreatedAt, f.CreatedBy));
        }
        return res.OrderByDescending(x => x.Fecha).ThenByDescending(x => x.Id).ToList();
    }

    public async Task<(int id, string? error)> DinaCrearAsync(string token, DinaDatos d, string? usuario)
    {
        var key = GetKeyForToken(token) ?? throw new UnauthorizedAccessException("Bóveda bloqueada.");
        if (ValidarDina(d) is { } err) return (0, err);
        var f = new DinaMovimiento
        {
            DatosEnc = Encrypt(JsonSerializer.Serialize(Limpiar(d), DinaJson), key),
            CreatedAt = DateTime.UtcNow,
            CreatedBy = usuario
        };
        _db.DinaMovimientos.Add(f);
        await _db.SaveChangesAsync();
        return (f.Id, null);
    }

    public async Task<string?> DinaEditarAsync(string token, int id, DinaDatos d)
    {
        var key = GetKeyForToken(token) ?? throw new UnauthorizedAccessException("Bóveda bloqueada.");
        if (ValidarDina(d) is { } err) return err;
        var f = await _db.DinaMovimientos.FindAsync(id);
        if (f is null) return "No existe ese movimiento.";
        f.DatosEnc = Encrypt(JsonSerializer.Serialize(Limpiar(d), DinaJson), key);
        f.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return null;
    }

    public async Task<bool> DinaBorrarAsync(string token, int id)
    {
        _ = GetKeyForToken(token) ?? throw new UnauthorizedAccessException("Bóveda bloqueada.");
        var f = await _db.DinaMovimientos.FindAsync(id);
        if (f is null) return false;
        _db.DinaMovimientos.Remove(f);
        await _db.SaveChangesAsync();
        return true;
    }
}
