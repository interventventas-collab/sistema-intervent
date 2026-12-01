using System.Net.Http.Json;
namespace Web.Services;

/// <summary>01/12/2026 — Gastos.com: ⚙ Palabras y teléfonos, lo que cobra Meta, marcas en el chat y "sin cargar".</summary>
public partial class ApiClient
{
    public record GastoWaTelefonoDto(string Nombre, string Numero);
    public record GastoWaConfigDto(List<string> PalabrasGasto, List<string> PalabrasRedi, List<GastoWaTelefonoDto> Telefonos,
        bool UsaAlertas, List<GastoWaPersonaDto> DeAlertas, bool Reacciones);
    public record GastoWaConsumoMesDto(int Anio, int Mes, long Mensajes, long Cobrados, decimal Costo);
    public record GastoWaConsumoDto(bool Ok, List<GastoWaConsumoMesDto> Meses);
    public record GastoWaMarcaDto(int MensajeId, string Tipo, int? RefId, string Leyenda, bool Palabra);
    public record GastoWaMarcasChatDto(List<GastoWaMarcaDto> Marcas, List<int> SinCargar);
    public record GastoWaSueltoDto(int MensajeId, string Numero, string? Quien, string? Cuerpo, string? MediaUrl, string? MediaFilename, DateTime CreatedAt);

    public async Task<GastoWaConfigDto?> GetGastoWaConfigAsync() => await GetAsync<GastoWaConfigDto>($"{GwBase}/config");
    public Task<string?> GuardarGastoWaPalabrasAsync(List<string> gasto, List<string> redi)
        => GwEnviarMsg(HttpMethod.Put, $"{GwBase}/config/palabras", new { Gasto = gasto, Redi = redi });
    public Task<string?> GuardarGastoWaTelefonosAsync(List<GastoWaTelefonoDto> telefonos)
        => GwEnviarMsg(HttpMethod.Put, $"{GwBase}/config/telefonos", new { Telefonos = telefonos });
    public Task<string?> GuardarGastoWaReaccionesAsync(bool prendidas)
        => GwEnviarMsg(HttpMethod.Put, $"{GwBase}/config/reacciones", new { Prendidas = prendidas });
    public async Task<GastoWaConsumoDto?> GetGastoWaConsumoMetaAsync() => await GetAsync<GastoWaConsumoDto>($"{GwBase}/consumo-meta?meses=3");

    /// <summary>Marcas de una charla. null si no es admin o falla (el chat sigue igual, sin marcas).</summary>
    public async Task<GastoWaMarcasChatDto?> GetGastoWaMarcasAsync(string numero)
    {
        try
        {
            var r = await _http.GetAsync($"{GwBase}/marcas?numero={Uri.EscapeDataString(numero)}");
            if (!r.IsSuccessStatusCode) return null;
            return await r.Content.ReadFromJsonAsync<GastoWaMarcasChatDto>();
        }
        catch { return null; }
    }
    public async Task<List<GastoWaSueltoDto>> GetGastoWaSinCargarAsync()
    {
        try { return await GetAsync<List<GastoWaSueltoDto>>($"{GwBase}/sin-cargar") ?? new(); }
        catch { return new(); }
    }
    /// <summary>tipo: GASTO o REDI. Devuelve el error, o null si quedó cargado.</summary>
    public Task<string?> CargarGastoWaDesdeMensajeAsync(int mensajeId, string tipo)
        => GwEnviarMsg(HttpMethod.Post, $"{GwBase}/desde-mensaje", new { MensajeId = mensajeId, Tipo = tipo });
    public Task<string?> NoEsNadaGastoWaAsync(int mensajeId, bool deshacer = false)
        => GwEnviarMsg(HttpMethod.Post, $"{GwBase}/no-es-nada/{mensajeId}{(deshacer ? "?deshacer=true" : "")}", new { });
}
