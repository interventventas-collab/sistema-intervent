using System.Net.Http.Json;

namespace Web.Services;

// 2026-11-29: Tienda web (frikaf.com.ar) desde el sistema: precios, productos, remate, portada y colores.
// Los errores de la API vienen como { error: "..." } → HttpRequestException con ese texto.
public partial class ApiClient
{
    public Task<TiendaEstadoDto?> GetTiendaEstadoAsync() => GetAsync<TiendaEstadoDto>("/api/tienda/estado");
    public Task<List<TiendaProductoDto>?> GetTiendaProductosAsync() => GetAsync<List<TiendaProductoDto>>("/api/tienda/productos");
    public Task<List<TiendaBuscarDto>?> BuscarTiendaAsync(string q) => GetAsync<List<TiendaBuscarDto>>($"/api/tienda/buscar?q={Uri.EscapeDataString(q)}");
    public Task<List<TiendaRemateDto>?> GetTiendaRemateAsync() => GetAsync<List<TiendaRemateDto>>("/api/tienda/remate");

    public async Task<TiendaActualizarDto?> ActualizarTiendaAsync()
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsync("/api/tienda/actualizar", null);
        await ThrowIfErrorAsync(resp);
        return await resp.Content.ReadFromJsonAsync<TiendaActualizarDto>();
    }

    public async Task SetTiendaAutoAsync(bool activo)
    {
        await SetAuthHeaderAsync();
        await ThrowIfErrorAsync(await _http.PutAsJsonAsync("/api/tienda/auto", new { activo }));
    }

    public async Task GuardarTiendaProductoAsync(int id, bool oculto, bool destacado, decimal? precioPropio, bool oferta)
    {
        await SetAuthHeaderAsync();
        await ThrowIfErrorAsync(await _http.PutAsJsonAsync($"/api/tienda/productos/{id}", new { oculto, destacado, precioPropio, oferta }));
    }

    public async Task GuardarTiendaPortadaAsync(Dictionary<string, string?> campos)
    {
        await SetAuthHeaderAsync();
        await ThrowIfErrorAsync(await _http.PutAsJsonAsync("/api/tienda/portada", campos));
    }

    public async Task GuardarTiendaRemateAsync(int? id, TiendaRemateGuardarDto dto)
    {
        await SetAuthHeaderAsync();
        var resp = id is null
            ? await _http.PostAsJsonAsync("/api/tienda/remate", dto)
            : await _http.PutAsJsonAsync($"/api/tienda/remate/{id}", dto);
        await ThrowIfErrorAsync(resp);
    }

    public async Task BorrarTiendaRemateAsync(int id)
    {
        await SetAuthHeaderAsync();
        await ThrowIfErrorAsync(await _http.DeleteAsync($"/api/tienda/remate/{id}"));
    }
}

public class TiendaEstadoDto
{
    public string Generado { get; set; } = "";
    public bool Auto { get; set; }
    public int Total { get; set; }
    public int SinPrecio { get; set; }
    public string Paleta { get; set; } = "negro-amarillo";
    public Dictionary<string, string> Portada { get; set; } = new();
}

public class TiendaActualizarDto
{
    public int Total { get; set; }
    public int SinPrecio { get; set; }
    public string Generado { get; set; } = "";
}

public class TiendaProductoDto
{
    public int Id { get; set; }
    public string Sku { get; set; } = "";
    public string N { get; set; } = "";
    public string M { get; set; } = "";
    public string Img { get; set; } = "";
    public int? P { get; set; }
    public int V { get; set; }
    public string? Origen { get; set; }
    public int? Cc { get; set; }
    public decimal Iva { get; set; } = 21m;
    public bool Oculto { get; set; }
    public bool Destacado { get; set; }
    public decimal? PrecioPropio { get; set; }
    public bool Oferta { get; set; }
}

public class TiendaBuscarDto
{
    public int Id { get; set; }
    public string Sku { get; set; } = "";
    public string N { get; set; } = "";
    public string M { get; set; } = "";
    public string Img { get; set; } = "";
    public int? P { get; set; }
    public int? Cc { get; set; }
    public decimal Iva { get; set; } = 21m;
}

public class TiendaRemateProdDto
{
    public int Id { get; set; }
    public string? Sku { get; set; }
    public string N { get; set; } = "";
    public string? Img { get; set; }
    public int? P { get; set; }
    public int? Cc { get; set; }
    public decimal Iva { get; set; } = 21m;
}

public class TiendaRemateDto
{
    public int Id { get; set; }
    public string Codigos { get; set; } = "";
    public string? Titulo { get; set; }
    public string? Frase { get; set; }
    public decimal Precio { get; set; }
    public decimal? PrecioAntes { get; set; }
    public int? Quedan { get; set; }
    public int? Total { get; set; }
    public string? Hasta { get; set; }
    public bool Visible { get; set; }
    public List<string> Fotos { get; set; } = new();
    public bool Vencido { get; set; }
    public List<TiendaRemateProdDto> Prods { get; set; } = new();
    public List<string> Faltan { get; set; } = new();
}

public record TiendaRemateGuardarDto(string Codigos, string? Titulo, string? Frase, decimal Precio, decimal? PrecioAntes,
    int? Quedan, int? Total, DateTime? Hasta, bool Visible, List<string>? Fotos);
