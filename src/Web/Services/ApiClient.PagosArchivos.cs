using System.Net;
using System.Net.Http.Json;
using Web.Models;
namespace Web.Services;

/// <summary>30/11/2026 — Pagos unificados: pagos de sueldos en la lista de Pagos + comprobantes y nóminas
/// vinculados al pago. Archivo aparte para no pisarse con otras sesiones.</summary>
public partial class ApiClient
{
    /// <summary>Pagos a empleados entre dos fechas (pestaña Sueldos de Pagos).</summary>
    public async Task<List<NomPagoListaDto>?> GetNomPagosListaAsync(DateTime? desde, DateTime? hasta)
    {
        var qs = new List<string>();
        if (desde.HasValue) qs.Add($"desde={desde.Value:yyyy-MM-dd}");
        if (hasta.HasValue) qs.Add($"hasta={hasta.Value:yyyy-MM-dd}");
        return await GetAsync<List<NomPagoListaDto>>("/api/nominas/pagos-lista" + (qs.Count > 0 ? "?" + string.Join("&", qs) : ""));
    }

    /// <summary>Cambia la etiqueta (nomina / comprobante / otro) de un archivo de la liquidación.</summary>
    public async Task<NomNominaArchivoDto?> CambiarTipoNominaArchivoAsync(int liqId, int archivoId, string tipo)
        => await PutAsync<NomNominaArchivoDto>($"/api/nominas/liquidaciones/{liqId}/archivos/{archivoId}", new { Tipo = tipo });

    // ── Comprobantes de pagos a proveedores ──
    public async Task<(PagoArchivoDto? archivo, string? error)> SubirArchivoPagoProveedorAsync(int pagoId, string fileName, string contentType, string base64)
    {
        try
        {
            var a = await PostAsync<PagoArchivoDto>($"/api/cafe/pagos-proveedor/{pagoId}/archivos",
                new { FileName = fileName, ContentType = contentType, Base64 = base64 });
            return a is null ? (null, "No se pudo subir el archivo") : (a, null);
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    public async Task<byte[]?> DescargarArchivoPagoProveedorAsync(int pagoId, int archivoId)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.GetAsync($"/api/cafe/pagos-proveedor/{pagoId}/archivos/{archivoId}/download");
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return null; }
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadAsByteArrayAsync();
    }

    public async Task<bool> BorrarArchivoPagoProveedorAsync(int pagoId, int archivoId)
        => await DeleteAsync($"/api/cafe/pagos-proveedor/{pagoId}/archivos/{archivoId}");

    // ── 30/11/2026: Nueva cobranza: último dólar del día usado (para completarlo solo) ──
    /// <summary>Origen: "ultimo" (el último que se usó, de esta semana) o "bna" (dólar BNA venta de hoy).</summary>
    public record UltimoDolarDto(decimal? Dolar, string? Origen);
    public async Task<UltimoDolarDto?> GetUltimoDolarCobranzaAsync()
        => await GetAsync<UltimoDolarDto>("/api/cafe/cobranzas/ultimo-dolar");
}
