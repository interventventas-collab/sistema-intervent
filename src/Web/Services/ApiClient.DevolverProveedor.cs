using System.Net.Http.Json;
using Web.Models;

namespace Web.Services;

// 2026-12-30: "Devolver a Colombraro". pase = null → con usuario; con pase → celu del depósito (clave del día).
public partial class ApiClient
{
    public async Task<RespuestaCelu<T>> DevolverAsync<T>(string? pase, HttpMethod metodo, string ruta, object? cuerpo = null)
    {
        if (pase is not null) return await MandarCeluAsync<T>(metodo, "/api/public/depo-devolver/" + ruta, pase, cuerpo);
        try
        {
            await SetAuthHeaderAsync();
            using var req = new HttpRequestMessage(metodo, "/api/stock/devolver/" + ruta);
            if (cuerpo is not null) req.Content = JsonContent.Create(cuerpo);
            var resp = await _http.SendAsync(req);
            await ThrowIfErrorAsync(resp);
            return new(await resp.Content.ReadFromJsonAsync<T>(), false, null);
        }
        catch (HttpRequestException ex) when (ex.InnerException is null) { return new(default, false, ex.Message); }
        catch { return new(default, false, "Sin conexión. Probá de nuevo."); }
    }

    /// <summary>Unidades cargadas en la devolución abierta, para el numerito del botón de Stock.</summary>
    public async Task<int> GetDevolverUnidadesAsync()
        => (await DevolverAsync<DevolverResumenDto>(null, HttpMethod.Get, "resumen")).Dato?.Unidades ?? 0;
}
