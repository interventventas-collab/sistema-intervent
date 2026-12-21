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
    // 21/12/2026: celu aparte que lee los grupos.
    public record CeluGruposDto(bool Activo, DateTime? VinculadoAt, bool Vinculando, string? Info, bool? Conectado);
    public async Task<CeluGruposDto?> GetCeluGruposAsync()
    { try { return await GetAsync<CeluGruposDto>($"{GwBase}/grupo/celu"); } catch { return null; } }
    public Task<string?> VincularCeluGruposAsync() => GwEnviarMsg(HttpMethod.Post, $"{GwBase}/grupo/celu/vincular", new { });
    public Task<string?> CancelarCeluGruposAsync() => GwEnviarMsg(HttpMethod.Post, $"{GwBase}/grupo/celu/cancelar", new { });
    public Task<string?> DesvincularCeluGruposAsync() => GwEnviarMsg(HttpMethod.Post, $"{GwBase}/grupo/celu/desvincular", new { });
    public string CeluGruposQrUrl => $"{GwBase}/grupo/celu/qr?t={DateTimeOffset.Now.ToUnixTimeMilliseconds()}";

    public Task<string?> GrupoEsGastoAsync(int id) => GwEnviarMsg(HttpMethod.Post, $"{GwBase}/grupo/{id}/es-gasto", new { });

    public Task<string?> ConfirmarGastoAsync(int id) => GwEnviarMsg(HttpMethod.Post, $"{GwBase}/{id}/confirmar", new { });
    // 19/12/2026: "Ya está cargado". Tipo: GASTO / PAGO / CAJA.
    public record GastoAsociableDto(string Tipo, int Id, string Titulo, string? Texto, decimal Importe, DateTime Fecha);
    public async Task<Dictionary<int, GastoAsociableDto>> GetGastosSugeridosAsync()
        => await GetAsync<Dictionary<int, GastoAsociableDto>>($"{GwBase}/asociables/sugeridos") ?? new();
    public async Task<List<GastoAsociableDto>> GetGastoAsociablesAsync(int id, string? q, decimal? importe)
        => await GetAsync<List<GastoAsociableDto>>($"{GwBase}/{id}/asociables?q={Uri.EscapeDataString(q?.Trim() ?? "")}"
            + (importe is decimal i ? "&importe=" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) : "")) ?? new();
    public Task<string?> AsociarGastoAsync(int id, string? tipo, int? a) => GwEnviarMsg(HttpMethod.Post, $"{GwBase}/{id}/asociar", new { Tipo = tipo, Id = a });
    public Task<string?> GastoNoEsRepetidoAsync(int id) => GwEnviarMsg(HttpMethod.Post, $"{GwBase}/{id}/no-es-repetido", new { });
    public Task<string?> UnirGastoAsync(int id, int a) => GwEnviarMsg(HttpMethod.Post, $"{GwBase}/{id}/unir", new { A = a });
    public Task<string?> SoltarFotoGastoAsync(int id, string url) => GwEnviarMsg(HttpMethod.Post, $"{GwBase}/{id}/soltar-foto", new { Url = url });

    public async Task<List<GastoApodoDto>> GetGastoApodosAsync()
    { try { return await GetAsync<List<GastoApodoDto>>($"{GwBase}/apodos") ?? new(); } catch { return new(); } }
    public Task<string?> GuardarGastoApodoAsync(string apodo, int proveedorId) => GwEnviarMsg(HttpMethod.Post, $"{GwBase}/apodos", new { Apodo = apodo, ProveedorId = proveedorId });
    public Task<string?> SacarGastoApodoAsync(int id) => GwEnviarMsg(HttpMethod.Delete, $"{GwBase}/apodos/{id}", new { });
}
