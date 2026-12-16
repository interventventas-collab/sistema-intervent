using System.Net.Http.Json;

namespace Web.Services;

/// <summary>16/12/2026: Gastos.com → "Del grupo" (lo leído del grupo de WhatsApp Web).</summary>
public partial class ApiClient
{
    public record GrupoFotoDto(int MensajeId, string? Url, string? Documento, bool SinBajar, bool Propia);
    public record GrupoFilaDto(int Id, string Grupo, string Texto, string Quien, DateTime Cuando, decimal? Importe, bool Tildado,
        string? Aviso, List<GrupoFotoDto> Fotos, bool EsSoloFoto);
    public record GrupoDestinoDto(int Id, string Leyenda);
    public record GrupoCharlaDto(int Id, string Texto, string Quien, DateTime Cuando, bool Descartado);
    public record GrupoGastosDto(List<string> Grupos, bool Reaccionar, bool Leyendo, string? Aviso, bool AvisoEsError, DateTime? LeidoAt,
        List<GrupoFilaDto> Filas, List<GrupoDestinoDto> YaVolcados, List<GrupoCharlaDto> Otros, int ReaccionesPendientes, int ReaccionesFalladas, string? ReaccionError);
    public record GrupoVolcarItem(int Id, decimal Importe);
    private record GrupoEstadoDto(bool Leyendo);

    public async Task<GrupoGastosDto?> GetGastosGrupoAsync()
    { try { return await GetAsync<GrupoGastosDto>($"{GwBase}/grupo"); } catch { return null; } }
    /// <summary>null = no contestó (un corte de un segundo no cuenta como "terminó").</summary>
    public async Task<bool?> GastosGrupoLeyendoAsync()
    { try { return (await GetAsync<GrupoEstadoDto>($"{GwBase}/grupo/estado"))?.Leyendo; } catch { return null; } }
    public Task<string?> TraerGastosGrupoAsync() => GwEnviarMsg(HttpMethod.Post, $"{GwBase}/grupo/traer", new { });
    public Task<string?> GuardarGastosGrupoConfigAsync(List<string>? grupos, bool? reaccionar)
        => GwEnviarMsg(HttpMethod.Put, $"{GwBase}/grupo/config", new { Grupos = grupos, Reaccionar = reaccionar });
    public Task<string?> VolcarGastosGrupoAsync(List<GrupoVolcarItem> items, bool reaccionar)
        => GwEnviarMsg(HttpMethod.Post, $"{GwBase}/grupo/volcar", new { Items = items, Reaccionar = reaccionar });
    public Task<string?> UnirFotoGrupoAsync(int id, int a) => GwEnviarMsg(HttpMethod.Post, $"{GwBase}/grupo/{id}/unir", new { A = a });
    public Task<string?> DescartarGastoGrupoAsync(int id, bool deshacer = false)
        => GwEnviarMsg(HttpMethod.Post, $"{GwBase}/grupo/{id}/descartar{(deshacer ? "?deshacer=true" : "")}", new { });
    public Task<string?> ReaccionesGrupoAsync(bool olvidar) => GwEnviarMsg(HttpMethod.Post, $"{GwBase}/grupo/reacciones?olvidar={(olvidar ? "true" : "false")}", new { });
}
