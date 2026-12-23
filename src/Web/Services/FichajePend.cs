using System.Net.Http.Json;

namespace Web.Services;

/// <summary>23/12/2026: horarios que esperan aprobación (salida olvidada, sin conexión, lejos, "me pidieron venir antes").</summary>
public record FichajePendDto(int Id, int EmpleadoId, int? NomEmpleadoId, string Nombre, DateTime Fecha, string Tipo, string Hora, string? HoraEntrada,
    string? HoraFija, string Origen, string? Motivo, string? Comentario, int? DistanciaM, int VecesEnElMes, bool EsPropio, DateTime CreatedAt)
{
    public static async Task<List<FichajePendDto>> TraerAsync(HttpClient http, OperatorService op)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "api/fichaje/pendientes");
        Operador(req, op);
        using var r = await http.SendAsync(req);
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<List<FichajePendDto>>() ?? new();
    }

    /// <summary>null = salió bien; si no, el motivo para mostrar.</summary>
    public static async Task<string?> ResolverAsync(HttpClient http, OperatorService op, int id, string accion, string? hora)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, $"api/fichaje/pendientes/{id}/resolver") { Content = JsonContent.Create(new { Accion = accion, Hora = hora }) };
            Operador(req, op);
            using var r = await http.SendAsync(req);
            if (r.IsSuccessStatusCode) return null;
            try { return (await r.Content.ReadFromJsonAsync<Err>())?.Error ?? "No se pudo guardar."; } catch { return "No se pudo guardar."; }
        }
        catch { return "No se pudo guardar. Revisá la conexión."; }
    }

    private record Err(string? Error);
    private static void Operador(HttpRequestMessage req, OperatorService op)
    {
        if (!string.IsNullOrWhiteSpace(op.Current)) req.Headers.TryAddWithoutValidation("X-Operator-Name", op.Current);
    }
}
