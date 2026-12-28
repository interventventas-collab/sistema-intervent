using System.Net.Http.Json;

namespace Web.Services;

/// <summary>21/12/2026: ventanita "Pedidos de Osmar" (grupo de WhatsApp) en Nueva venta y Depósito.</summary>
public partial class ApiClient
{
    public record PedidoGrupoParteDto(int Id, string Texto, List<string> Fotos, string? Documento, bool SinFoto, DateTime Cuando);
    public record PedidoGrupoDto(int Id, string? Autor, bool Mio, DateTime Cuando, List<PedidoGrupoParteDto> Partes, string? Estado,
        int? VentaId, string? VentaNumero, string? VentaCliente, string? MarcadoPor, DateTime? MarcadoAt, string? Reaccion, string? ReaccionDetalle,
        string? Tipo = null, int? SigueA = null, List<PedidoGrupoClienteDto>? Clientes = null, bool ClienteSeguro = false, string? ReaccionEmoji = null);
    /// <summary>Cliente que puede ser el del mensaje, con el motivo ("coincide la dirección").</summary>
    public record PedidoGrupoClienteDto(int Id, string Nombre, string? Domicilio, string Motivo);
    /// <summary>Lo que se manda a Nueva venta: los mensajes tildados y el cliente sugerido (null = que lo busque).</summary>
    public record PedidoGrupoCarga(List<PedidoGrupoDto> Pedidos, PedidoGrupoClienteDto? Cliente, bool Sugerir = false);
    public record PedidosGrupoEstadoDto(string Grupo, bool Activo, bool Leyendo, DateTime? LeidoAt, string? Error, int SinCargar, List<PedidoGrupoDto> Pedidos);

    public async Task<PedidosGrupoEstadoDto?> GetPedidosGrupoAsync()
    { try { return await GetAsync<PedidosGrupoEstadoDto>("/api/pedidos-grupo"); } catch { return null; } }

    public Task<string?> PedidosGrupoCargadasAsync(IEnumerable<int> ids, int ventaId) => PgEnviar("/api/pedidos-grupo/cargadas", new { Ids = ids.ToList(), VentaId = ventaId });
    public Task<string?> PedidoGrupoNoEsPedidoAsync(int id) => PgEnviar($"/api/pedidos-grupo/{id}/no-es-pedido", new { });
    public Task<string?> PedidoGrupoDeshacerAsync(int id) => PgEnviar($"/api/pedidos-grupo/{id}/deshacer", new { });
    public Task<string?> PedidoGrupoReaccionarAsync(int id, string? emoji = null) => PgEnviar($"/api/pedidos-grupo/{id}/reaccionar", new { Emoji = emoji });
    public Task<string?> PedidosGrupoLeerYaAsync() => PgEnviar("/api/pedidos-grupo/leer", new { });

    public record PedidoGrupoSugerenciaDto(int MensajeId, string Texto, int Cantidad, string? Formato, string? Molienda, List<int> Opciones, bool Seguro);
    public record PedidoGrupoSugerirDto(List<PedidoGrupoSugerenciaDto> Renglones, string? Aviso);

    /// <summary>22/12/2026: renglones que propone el sistema para esos mensajes. null = no se pudo.</summary>
    public async Task<PedidoGrupoSugerirDto?> PedidosGrupoSugerirAsync(IEnumerable<int> ids, int clienteId)
    {
        try
        {
            var r = await _http.PostAsJsonAsync("/api/pedidos-grupo/sugerir", new { Ids = ids.ToList(), ClienteId = clienteId });
            return r.IsSuccessStatusCode ? await r.Content.ReadFromJsonAsync<PedidoGrupoSugerirDto>() : null;
        }
        catch { return null; }
    }
    public Task<string?> PedidosGrupoAprenderAsync(string texto, int clienteId, int productoId, string formato, string? molienda)
        => PgEnviar("/api/pedidos-grupo/aprender", new { Texto = texto, ClienteId = clienteId, ProductoId = productoId, Formato = formato, Molienda = molienda });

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
