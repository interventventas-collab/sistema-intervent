using System.Net.Http.Json;
namespace Web.Services;

/// <summary>18/11/2026 — "#gasto" por WhatsApp. Archivo aparte para no pisarse con otras sesiones.</summary>
public partial class ApiClient
{
    public record GastoWaComentarioDto(int Id, string Texto, string? Usuario, DateTime CreatedAt);
    public record GastoWaDto(int Id, string Numero, string? Quien, string Texto, string? MediaUrl, string? MediaFilename,
        decimal? Importe, string? Medio, string Estado, int? PagoId, string? PagoNumero, string? MotivoRechazo,
        string? ResueltoPor, DateTime? ResueltoAt, DateTime CreatedAt, List<GastoWaComentarioDto> Comentarios,
        List<GastoWaAdjuntoDto>? Adjuntos = null,
        string? Concepto = null, int? CajaId = null, string? CajaNombre = null,
        string? SugConcepto = null, int? SugCajaId = null,
        int? ProveedorId = null, string? ProveedorNombre = null, string? Origen = null, int? SugProveedorId = null,
        bool ProveedorCtaCte = false,
        string? Duda = null, string? Aviso = null, string? TambienEn = null, GastoWaProveedorDto? SugProveedor = null,
        string? AsociadoDetalle = null, bool NoEsRepetido = false);
    /// <summary>01/12/2026 (Gastos.com): proveedor con cuántas veces se usó y si tiene cuenta corriente.</summary>
    public record GastoWaProveedorDto(int Id, string Nombre, int Usos, bool CuentaCorriente);
    // 30/11/2026: aprobar con concepto + caja, y suma del mes por concepto.
    public record GastoWaCajaDto(int Id, string Nombre, string Tipo);
    public record GastoWaOpcionesDto(List<string> Conceptos, List<GastoWaCajaDto> Cajas);
    public record GastoWaResumenItemDto(int Id, string Texto, decimal Importe, DateTime CreatedAt, string? Quien);
    public record GastoWaResumenConceptoDto(string Concepto, decimal Total, int Cantidad, List<GastoWaResumenItemDto> Items);
    public record GastoWaResumenDto(int Anio, int Mes, decimal Total, decimal TotalMesAnterior,
        List<GastoWaResumenConceptoDto> Conceptos, int PendientesCant, decimal PendientesTotal,
        List<GastoWaResumenConceptoDto>? Proveedores = null);
    /// <summary>28/11/2026: comprobantes de más (reenvíos, "Responder" con "gas"). El primero sigue en MediaUrl.</summary>
    public record GastoWaAdjuntoDto(string MediaUrl, string? MediaFilename);
    public record GastoWaPersonaDto(string Nombre, string Numero);
    public record GastoWaNumerosDto(List<string> Numeros, bool UsaAlertas, List<GastoWaPersonaDto> DeAlertas);

    private const string GwBase = "/api/compras/gastos-whatsapp";

    public async Task<List<GastoWaDto>> GetGastosWaAsync(string? estado = null)
        => await GetAsync<List<GastoWaDto>>(GwBase + (string.IsNullOrEmpty(estado) ? "" : "?estado=" + estado)) ?? new();
    public async Task<GastoWaDto?> GetGastoWaAsync(int id) => await GetAsync<GastoWaDto>($"{GwBase}/{id}");

    private async Task<bool> GwEnviar(HttpMethod m, string url, object? body)
    {
        try
        {
            using var req = new HttpRequestMessage(m, url);
            if (body is not null) req.Content = JsonContent.Create(body);
            var r = await _http.SendAsync(req);
            return r.IsSuccessStatusCode;
        }
        catch { return false; }
    }
    public Task<bool> ComentarGastoWaAsync(int id, string texto) => GwEnviar(HttpMethod.Post, $"{GwBase}/{id}/comentarios", new { Texto = texto });
    public Task<bool> AplicarGastoWaAsync(int id, int pagoId) => GwEnviar(HttpMethod.Post, $"{GwBase}/{id}/aplicar", new { PagoId = pagoId });
    public Task<bool> RechazarGastoWaAsync(int id, string? motivo) => GwEnviar(HttpMethod.Post, $"{GwBase}/{id}/rechazar", new { Motivo = motivo });
    public Task<bool> IgnorarGastoWaAsync(int id) => GwEnviar(HttpMethod.Post, $"{GwBase}/{id}/ignorar", new { });
    public Task<bool> ReabrirGastoWaAsync(int id) => GwEnviar(HttpMethod.Post, $"{GwBase}/{id}/reabrir", new { });
    public async Task<GastoWaNumerosDto?> GetGastoWaNumerosAsync() => await GetAsync<GastoWaNumerosDto>($"{GwBase}/numeros");
    public Task<bool> GuardarGastoWaNumerosAsync(List<string> numeros) => GwEnviar(HttpMethod.Put, $"{GwBase}/numeros", new { Numeros = numeros });

    public async Task<int> GetCountGastosWaAsync() { try { return await GetAsync<int>($"{GwBase}/count"); } catch { return 0; } }
    public async Task<GastoWaOpcionesDto?> GetGastoWaOpcionesAsync() => await GetAsync<GastoWaOpcionesDto>($"{GwBase}/opciones");
    public async Task<GastoWaResumenDto?> GetGastoWaResumenAsync(int anio, int mes) => await GetAsync<GastoWaResumenDto>($"{GwBase}/resumen?anio={anio}&mes={mes}");

    /// <summary>Devuelve null si salió bien, o el mensaje de error del servidor.</summary>
    private async Task<string?> GwEnviarMsg(HttpMethod m, string url, object body)
    {
        try
        {
            using var req = new HttpRequestMessage(m, url) { Content = JsonContent.Create(body) };
            var r = await _http.SendAsync(req);
            if (r.IsSuccessStatusCode) return null;
            try { var j = await r.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(); if (j.TryGetProperty("message", out var msg)) return msg.GetString(); } catch { }
            return "No se pudo (" + (int)r.StatusCode + ")";
        }
        catch { return "No se pudo conectar"; }
    }
    public Task<string?> AprobarGastoWaAsync(int id, string concepto, int cajaId, decimal? importe, int? proveedorId = null, string? descontar = null)
        => GwEnviarMsg(HttpMethod.Post, $"{GwBase}/{id}/aprobar", new { Concepto = concepto, CajaId = cajaId, Importe = importe, ProveedorId = proveedorId, Descontar = descontar });
    public async Task<List<GastoWaProveedorDto>> GetGastoWaProveedoresAsync(string? q, int? id = null)
        => await GetAsync<List<GastoWaProveedorDto>>($"{GwBase}/proveedores?take={(string.IsNullOrWhiteSpace(q) ? 8 : 15)}"
            + (string.IsNullOrWhiteSpace(q) ? "" : "&q=" + Uri.EscapeDataString(q.Trim())) + (id is int i ? "&id=" + i : "")) ?? new();

    public async Task<(int id, string? error)> CrearGastoManualAsync(string texto, decimal importe, string? fecha, string? mediaUrl, string? mediaFilename)
    {
        try
        {
            var r = await _http.PostAsJsonAsync($"{GwBase}/manual", new { Texto = texto, Importe = importe, Fecha = fecha, MediaUrl = mediaUrl, MediaFilename = mediaFilename });
            var j = await r.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
            if (r.IsSuccessStatusCode) return (j.GetProperty("id").GetInt32(), null);
            return (0, j.TryGetProperty("message", out var m) ? m.GetString() : "No se pudo guardar");
        }
        catch { return (0, "No se pudo conectar"); }
    }

    public async Task<(string? url, string? nombre, string? error)> SubirTicketGastoAsync(Microsoft.AspNetCore.Components.Forms.IBrowserFile archivo)
    {
        try
        {
            using var form = new MultipartFormDataContent();
            var sc = new StreamContent(archivo.OpenReadStream(16 * 1024 * 1024));
            sc.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(string.IsNullOrWhiteSpace(archivo.ContentType) ? "application/octet-stream" : archivo.ContentType);
            form.Add(sc, "file", archivo.Name);
            var r = await _http.PostAsync($"{GwBase}/subir", form);
            var j = await r.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
            if (r.IsSuccessStatusCode) return (j.GetProperty("url").GetString(), j.GetProperty("filename").GetString(), null);
            return (null, null, j.TryGetProperty("message", out var m) ? m.GetString() : "No se pudo subir");
        }
        catch (Exception ex) { return (null, null, "No se pudo subir: " + ex.Message); }
    }
    public Task<string?> CambiarConceptoGastoWaAsync(int id, string concepto)
        => GwEnviarMsg(HttpMethod.Put, $"{GwBase}/{id}/concepto", new { Concepto = concepto });
}
