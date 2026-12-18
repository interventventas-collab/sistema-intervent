using System.Net.Http.Json;

namespace Web.Services;

/// <summary>Gastos.com y el grupo de WhatsApp Web (16/12/2026; 17/12: entra directo a "Para aprobar").</summary>
public partial class ApiClient
{
    public record GrupoEstadoDto(List<string> Grupos, bool Reaccionar, bool Auto, bool FijoApagado, bool Leyendo, string? Aviso, bool AvisoEsError,
        DateTime? LeidoAt, DateTime? ProximaAt, int ReaccionesPendientes, int ReaccionesFalladas, string? ReaccionError, List<string>? GruposRedi = null);
    public record GrupoCharlaDto(int Id, string Texto, string Quien, DateTime Cuando);
    public record GastoApodoDto(int Id, string Apodo, int ProveedorId, string Proveedor);
    private record GrupoLeyendoDto(bool Leyendo);

    public async Task<GrupoEstadoDto?> GetGastosGrupoAsync()
    { try { return await GetAsync<GrupoEstadoDto>($"{GwBase}/grupo"); } catch { return null; } }
    /// <summary>null = no contestó (un corte de un segundo no cuenta como "terminó").</summary>
    public async Task<bool?> GastosGrupoLeyendoAsync()
    { try { return (await GetAsync<GrupoLeyendoDto>($"{GwBase}/grupo/estado"))?.Leyendo; } catch { return null; } }
    public Task<string?> TraerGastosGrupoAsync() => GwEnviarMsg(HttpMethod.Post, $"{GwBase}/grupo/traer", new { });
    public Task<string?> GuardarGastosGrupoConfigAsync(List<string>? grupos = null, bool? reaccionar = null, bool? auto = null, bool? fijoApagado = null, List<string>? gruposRedi = null)
        => GwEnviarMsg(HttpMethod.Put, $"{GwBase}/grupo/config", new { Grupos = grupos, Reaccionar = reaccionar, Auto = auto, FijoApagado = fijoApagado, GruposRedi = gruposRedi });
    public Task<string?> ReaccionesGrupoAsync(bool olvidar) => GwEnviarMsg(HttpMethod.Post, $"{GwBase}/grupo/reacciones?olvidar={(olvidar ? "true" : "false")}", new { });
    public async Task<List<GrupoCharlaDto>> GetGrupoNoTomadosAsync()
    { try { return await GetAsync<List<GrupoCharlaDto>>($"{GwBase}/grupo/no-tomados") ?? new(); } catch { return new(); } }
    public Task<string?> GrupoEsGastoAsync(int id) => GwEnviarMsg(HttpMethod.Post, $"{GwBase}/grupo/{id}/es-gasto", new { });

    public Task<string?> ConfirmarGastoAsync(int id) => GwEnviarMsg(HttpMethod.Post, $"{GwBase}/{id}/confirmar", new { });
    public Task<string?> UnirGastoAsync(int id, int a) => GwEnviarMsg(HttpMethod.Post, $"{GwBase}/{id}/unir", new { A = a });
    public Task<string?> SoltarFotoGastoAsync(int id, string url) => GwEnviarMsg(HttpMethod.Post, $"{GwBase}/{id}/soltar-foto", new { Url = url });

    public async Task<List<GastoApodoDto>> GetGastoApodosAsync()
    { try { return await GetAsync<List<GastoApodoDto>>($"{GwBase}/apodos") ?? new(); } catch { return new(); } }
    public Task<string?> GuardarGastoApodoAsync(string apodo, int proveedorId) => GwEnviarMsg(HttpMethod.Post, $"{GwBase}/apodos", new { Apodo = apodo, ProveedorId = proveedorId });
    public Task<string?> SacarGastoApodoAsync(int id) => GwEnviarMsg(HttpMethod.Delete, $"{GwBase}/apodos/{id}", new { });
}
