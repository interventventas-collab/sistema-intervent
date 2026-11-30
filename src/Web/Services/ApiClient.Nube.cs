using System.Net.Http.Json;
namespace Web.Services;

/// <summary>30/11/2026 — ☁ Nube + 📤 Compartir. Archivo aparte para no pisarse con otras sesiones.</summary>
public partial class ApiClient
{
    public record NubeSeccionDto(int Id, string Nombre, string? Emoji, int Orden, int Cantidad);
    public record NubeEstadoDto(bool PuedeEditar, List<NubeSeccionDto> Secciones);
    public record NubeArchivoDto(int Id, int SeccionId, string Nombre, long Tamano, string? Nota, string? SubidoPor, DateTime SubidoAt, int Descargas);
    public record NubeDestinatarioDto(int Id, string Nombre, bool EsDeposito);
    public record NubeRecibidoDto(int Id, string DeNombre, string Tipo, string Titulo, string? Detalle, string? Url, int? ArchivoId,
        int? VentaId, string? Mensaje, bool Urgente, DateTime CreatedAt, DateTime? VistoAt,
        string Accion = "ver", int? Copias = null, DateTime? HechoAt = null);
    public record NubeDestinoEstadoDto(string Nombre, DateTime? VistoAt, string? VistoPor, DateTime? HechoAt = null, string? HechoPor = null);
    public record NubeEnviadoDto(int Id, string DeNombre, string Tipo, string Titulo, string? Mensaje, bool Urgente, DateTime CreatedAt,
        List<NubeDestinoEstadoDto> Destinos, string Accion = "ver", int? Copias = null);
    public record NubeCompartirReq(string Tipo, string? Titulo, string? Detalle, string? Url, int? ArchivoId, int? VentaId,
        string? Mensaje, bool Urgente, List<int> Para, string? DeNombre, string? Accion = null, int? Copias = null);

    private const string NubeBase = "/api/nube";

    public async Task<NubeEstadoDto?> GetNubeAsync() => await GetAsync<NubeEstadoDto>($"{NubeBase}/secciones");
    public async Task<List<NubeArchivoDto>> GetNubeArchivosAsync(int seccionId)
        => await GetAsync<List<NubeArchivoDto>>($"{NubeBase}/archivos?seccionId={seccionId}") ?? new();
    /// <summary>30/11: "📦 Mandar al depósito" de Listas: guarda la lista de hoy (o el catálogo) en la Nube.</summary>
    public record LcANubeDto(int ArchivoId, string Nombre, string Detalle);
    public async Task<LcANubeDto?> LcANubeAsync(string tipo, int id, string? por)
        => await PostAsync<LcANubeDto>($"/api/listas-catalogos/{tipo}/{id}/a-nube", new { por });
    public async Task<NubeSeccionDto?> CrearNubeSeccionAsync(string nombre, string? emoji)
        => await PostAsync<NubeSeccionDto>($"{NubeBase}/secciones", new { nombre, emoji });
    public async Task EditarNubeSeccionAsync(int id, string nombre, string? emoji)
        => await NubeSend(HttpMethod.Put, $"{NubeBase}/secciones/{id}", new { nombre, emoji });
    public async Task BorrarNubeSeccionAsync(int id) => await NubeSend(HttpMethod.Delete, $"{NubeBase}/secciones/{id}", null);
    public async Task EditarNubeArchivoAsync(int id, string? nota, string? nombre, int? seccionId)
        => await NubeSend(HttpMethod.Put, $"{NubeBase}/archivos/{id}", new { nota, nombre, seccionId });
    public async Task BorrarNubeArchivoAsync(int id) => await NubeSend(HttpMethod.Delete, $"{NubeBase}/archivos/{id}", null);
    public static string NubeBajarUrl(int archivoId) => $"{NubeBase}/archivos/{archivoId}/bajar";
    /// <summary>Para 🖨 Imprimir: PDF y fotos se abren en el navegador.</summary>
    public static string NubeVerUrl(int archivoId) => $"{NubeBase}/archivos/{archivoId}/ver";

    public async Task<List<NubeDestinatarioDto>> GetNubeDestinatariosAsync()
        => await GetAsync<List<NubeDestinatarioDto>>($"{NubeBase}/destinatarios") ?? new();
    public async Task NubeCompartirAsync(NubeCompartirReq r) => await NubeSend(HttpMethod.Post, $"{NubeBase}/compartir", r);
    public async Task<List<NubeRecibidoDto>> GetNubePendientesAsync()
        => await GetAsync<List<NubeRecibidoDto>>($"{NubeBase}/compartir/pendientes") ?? new();
    public async Task<List<NubeRecibidoDto>> GetNubeParaHacerAsync()
        => await GetAsync<List<NubeRecibidoDto>>($"{NubeBase}/compartir/parahacer") ?? new();
    public async Task NubeListoAsync(int id, string? por) => await NubeSend(HttpMethod.Post, $"{NubeBase}/compartir/{id}/listo", new { por });
    public async Task<List<NubeRecibidoDto>> GetNubeConmigoAsync()
        => await GetAsync<List<NubeRecibidoDto>>($"{NubeBase}/compartir/conmigo") ?? new();
    public async Task<List<NubeEnviadoDto>> GetNubeEnviadosAsync()
        => await GetAsync<List<NubeEnviadoDto>>($"{NubeBase}/compartir/enviados") ?? new();
    public async Task NubeVistoAsync(int id, string? por) => await NubeSend(HttpMethod.Post, $"{NubeBase}/compartir/{id}/visto", new { por });

    /// <summary>Tira HttpRequestException con el mensaje del servidor si falla.</summary>
    private async Task NubeSend(HttpMethod m, string url, object? body)
    {
        await SetAuthHeaderAsync();
        using var req = new HttpRequestMessage(m, url);
        if (body is not null) req.Content = JsonContent.Create(body);
        var r = await _http.SendAsync(req);
        await ThrowIfErrorAsync(r);
    }
}
