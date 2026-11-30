using System.Net;
using Web.Models;
namespace Web.Services;

/// <summary>30/11/2026 — Cajas con el ojito (clave de Nitro) y DINA (ahorro cifrado).
/// Todo esto manda el token de Nitro en X-Vault-Token. "Cerrada" (423) se convierte en VaultLockedException.</summary>
public partial class ApiClient
{
    private async Task<T?> ConCandadoAsync<T>(HttpMethod m, string url, object? body, string? token)
    {
        try { return await VaultRequestAsync<T>(m, url, body, token); }
        catch (HttpRequestException ex) when (ex.Message.Contains("cerrad", StringComparison.OrdinalIgnoreCase))
        { throw new VaultLockedException(ex.Message); }
    }

    // ── Cajas ──
    public Task<List<CafeCajaDto>?> GetCafeCajasConClaveAsync(string? token, bool incluirInactivas = false)
        => ConCandadoAsync<List<CafeCajaDto>>(HttpMethod.Get, $"/api/cafe/cajas?incluirInactivas={(incluirInactivas ? "true" : "false")}", null, token);
    public Task<List<CafeCajaMovimientoDto>?> GetCafeCajaMovimientosConClaveAsync(string? token, int? cajaId = null, int dias = 60)
        => ConCandadoAsync<List<CafeCajaMovimientoDto>>(HttpMethod.Get, $"/api/cafe/cajas/movimientos?dias={dias}" + (cajaId.HasValue ? $"&cajaId={cajaId}" : ""), null, token);
    public Task<CafeCajaDto?> EditarCafeCajaConClaveAsync(string? token, int id, string nombre, string tipo, decimal saldoInicial, int? orden, bool isActive, string? notas)
        => ConCandadoAsync<CafeCajaDto>(HttpMethod.Put, $"/api/cafe/cajas/{id}", new { nombre, tipo, saldoInicial, orden, isActive, notas }, token);
    public Task<CafeArqueoResultDto?> CafeCajaArqueoConClaveAsync(string? token, int cajaId, DateTime fecha, decimal contadoReal, string? notas)
        => ConCandadoAsync<CafeArqueoResultDto>(HttpMethod.Post, $"/api/cafe/cajas/{cajaId}/arqueo", new { fechaStr = fecha.ToString("yyyy-MM-dd"), contadoReal, notas }, token);

    // ── DINA ──
    public record DinaItemDto(int Id, string Fecha, string Mov, string Que, decimal Cantidad, string Ubicacion, string? Nota, DateTime CreatedAt, string? CreatedBy);
    public record DinaReq(string Fecha, string Mov, string Que, decimal Cantidad, string Ubicacion, string? Nota);
    private record DinaIdDto(int Id);

    public Task<List<DinaItemDto>?> GetDinaAsync(string? token)
        => ConCandadoAsync<List<DinaItemDto>>(HttpMethod.Get, "/api/dina", null, token);
    public async Task<int> CrearDinaAsync(string? token, DinaReq r)
        => (await ConCandadoAsync<DinaIdDto>(HttpMethod.Post, "/api/dina", r, token))?.Id ?? 0;
    public async Task EditarDinaAsync(string? token, int id, DinaReq r)
        => await ConCandadoAsync<object>(HttpMethod.Put, $"/api/dina/{id}", r, token);
    public async Task BorrarDinaAsync(string? token, int id)
        => await ConCandadoAsync<object>(HttpMethod.Delete, $"/api/dina/{id}", null, token);
}
