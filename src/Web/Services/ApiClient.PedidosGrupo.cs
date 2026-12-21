using System.Net.Http.Json;

namespace Web.Services;

/// <summary>21/12/2026: ventanita "Pedidos de Osmar" (grupo de WhatsApp) en Nueva venta y Depósito.</summary>
public partial class ApiClient
{
    public record PedidoGrupoParteDto(int Id, string Texto, List<string> Fotos, string? Documento, bool SinFoto, DateTime Cuando);
    public record PedidoGrupoDto(int Id, string? Autor, bool Mio, DateTime Cuando, List<PedidoGrupoParteDto> Partes, string? Estado,
        int? VentaId, string? VentaNumero, string? VentaCliente, string? MarcadoPor, DateTime? MarcadoAt, string? Reaccion, string? ReaccionDetalle);
    public record PedidosGrupoEstadoDto(string Grupo, bool Activo, bool Leyendo, DateTime? LeidoAt, string? Error, int SinCargar, List<PedidoGrupoDto> Pedidos);

    public async Task<PedidosGrupoEstadoDto?> GetPedidosGrupoAsync()
    { try { return await GetAsync<PedidosGrupoEstadoDto>("/api/pedidos-grupo"); } catch { return null; } }

    public Task<string?> PedidoGrupoCargadaAsync(int id, int ventaId) => PgEnviar($"/api/pedidos-grupo/{id}/cargada", new { VentaId = ventaId });
    public Task<string?> PedidoGrupoNoEsPedidoAsync(int id) => PgEnviar($"/api/pedidos-grupo/{id}/no-es-pedido", new { });
    public Task<string?> PedidoGrupoDeshacerAsync(int id) => PgEnviar($"/api/pedidos-grupo/{id}/deshacer", new { });
    public Task<string?> PedidosGrupoLeerYaAsync() => PgEnviar("/api/pedidos-grupo/leer", new { });

    /// <summary>null = salió bien; si no, el motivo para mostrar.</summary>
    private async Task<string?> PgEnviar(string url, object body)
    {
        try
        {
            var r = await _http.PostAsJsonAsync(url, body);
            if (r.IsSuccessStatusCode) return null;
            try
            {
                var j = await r.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
                if (j.TryGetProperty("error", out var e)) return e.GetString();
            }
            catch { }
            return "No se pudo (" + (int)r.StatusCode + ")";
        }
        catch { return "No se pudo conectar"; }
    }
}
