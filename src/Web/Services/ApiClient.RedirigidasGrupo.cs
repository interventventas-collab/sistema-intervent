using Web.Models;

namespace Web.Services;

/// <summary>18/12/2026 — Redirigidas del grupo de WhatsApp Web (pestaña "Redirigidas" de la bolsita 💰).</summary>
public partial class ApiClient
{
    private const string RediBase = "/api/cafe/redirigidas-pendientes";
    public record RediGrupoEstadoDto(List<string> Grupos, bool Leyendo, string? Aviso, bool AvisoEsError, DateTime? LeidoAt, DateTime? ProximaAt);

    public async Task<RediGrupoEstadoDto?> GetRediGrupoAsync() { try { return await GetAsync<RediGrupoEstadoDto>($"{RediBase}/grupo"); } catch { return null; } }
    public Task<string?> TraerRediGrupoAsync() => GwEnviarMsg(HttpMethod.Post, $"{RediBase}/grupo/traer", new { });
    public Task<string?> GuardarRediDatosAsync(int id, int? clienteId = null, string? recibeTipo = null, int? empleadoId = null, int? proveedorId = null, decimal? importe = null)
        => GwEnviarMsg(HttpMethod.Put, $"{RediBase}/{id}/datos", new { ClienteId = clienteId, RecibeTipo = recibeTipo, EmpleadoId = empleadoId, ProveedorId = proveedorId, Importe = importe });
    public Task<string?> RediSinDudaAsync(int id) => GwEnviarMsg(HttpMethod.Post, $"{RediBase}/{id}/sin-duda", new { });
    public Task<string?> RediEsLaMismaAsync(int id, string? operador) => GwEnviarMsg(HttpMethod.Post, $"{RediBase}/{id}/es-la-misma", new { Operador = operador });
    public async Task<List<GrupoCharlaDto>> GetRediNoTomadosAsync() { try { return await GetAsync<List<GrupoCharlaDto>>($"{RediBase}/grupo/no-tomados") ?? new(); } catch { return new(); } }
    public Task<string?> MensajeEsRedirigidaAsync(int mensajeId) => GwEnviarMsg(HttpMethod.Post, $"{RediBase}/grupo/{mensajeId}/es-redirigida", new { });
}
