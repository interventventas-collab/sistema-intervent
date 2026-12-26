using System.Net.Http.Json;
using Web.Models;

namespace Web.Services;

// 2026-11-26: "Plano del depósito" (/deposito/plano y /deposito/estante/{codigo}).
// Los errores de la API vienen como { error: "..." } → HttpRequestException con ese texto
// (la pantalla lo muestra en un cartelito).
public partial class ApiClient
{
    public async Task<PlanoDepositoDto?> GetPlanoDepositoAsync(string planta)
        => await GetAsync<PlanoDepositoDto>($"/api/deposito/plano?planta={Uri.EscapeDataString(planta)}");

    public async Task<PlanoElementoDto?> CrearElementoPlanoAsync(PlanoElementoGuardarDto dto)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync("/api/deposito/plano/elementos", dto);
        await ThrowIfErrorAsync(resp);
        return await resp.Content.ReadFromJsonAsync<PlanoElementoDto>();
    }

    public async Task<PlanoElementoDto?> GuardarElementoPlanoAsync(int id, PlanoElementoGuardarDto dto)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PutAsJsonAsync($"/api/deposito/plano/elementos/{id}", dto);
        await ThrowIfErrorAsync(resp);
        return await resp.Content.ReadFromJsonAsync<PlanoElementoDto>();
    }

    public async Task BorrarElementoPlanoAsync(int id)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.DeleteAsync($"/api/deposito/plano/elementos/{id}");
        await ThrowIfErrorAsync(resp);
    }

    public async Task<PlanoRackDto?> GetRackPlanoAsync(int id)
        => await GetAsync<PlanoRackDto>($"/api/deposito/plano/racks/{id}");

    /// <summary>Un estante por su código (ej. B-3-2). null si no existe.</summary>
    public async Task<PlanoEstanteDetalleDto?> GetEstantePlanoAsync(string codigo)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.GetAsync($"/api/deposito/plano/estante/{Uri.EscapeDataString(codigo)}");
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        await ThrowIfErrorAsync(resp);
        return await resp.Content.ReadFromJsonAsync<PlanoEstanteDetalleDto>();
    }

    public async Task<PlanoAsignacionDto?> GuardarProductoEnEstanteAsync(string codigo, int productoId, string? cantidad, string? nota, bool mover = false)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync($"/api/deposito/plano/estante/{Uri.EscapeDataString(codigo)}/productos",
            new { productoId, cantidad, nota, mover });
        await ThrowIfErrorAsync(resp);
        return await resp.Content.ReadFromJsonAsync<PlanoAsignacionDto>();
    }

    /// <summary>2026-11-27: comentario libre del estante (vacío lo borra).</summary>
    public async Task GuardarNotaEstanteAsync(string codigo, string? nota)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PutAsJsonAsync($"/api/deposito/plano/estante/{Uri.EscapeDataString(codigo)}/nota", new { nota });
        await ThrowIfErrorAsync(resp);
    }

    /// <summary>2026-11-28: qué se ve en el estante aunque no tenga stock (null = nada).</summary>
    public async Task GuardarDibujoEstanteAsync(string codigo, string? dibujo, int? cantidad, string? texto)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PutAsJsonAsync($"/api/deposito/plano/estante/{Uri.EscapeDataString(codigo)}/dibujo", new { dibujo, cantidad, texto });
        await ThrowIfErrorAsync(resp);
    }

    /// <summary>2026-11-28: PIN que pide el QR del estante a los que no tienen usuario (solo admin).</summary>
    public async Task<string?> GetPinPublicoAsync()
    {
        await SetAuthHeaderAsync();
        var resp = await _http.GetAsync("/api/deposito/plano/pin-publico");
        if (!resp.IsSuccessStatusCode) return null;
        return (await resp.Content.ReadFromJsonAsync<PinPublicoDto>())?.Pin;
    }

    public async Task GuardarPinPublicoAsync(string pin)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PutAsJsonAsync("/api/deposito/plano/pin-publico", new { pin });
        await ThrowIfErrorAsync(resp);
    }

    public class PinPublicoDto { public string? Pin { get; set; } }

    /// <summary>2026-11-30: vecinos de cada pared del plano (arriba, abajo, derecha, izquierda).</summary>
    public async Task GuardarVecinosPlanoAsync(string arriba, string abajo, string derecha, string izquierda)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PutAsJsonAsync("/api/deposito/plano/vecinos", new { arriba, abajo, derecha, izquierda });
        await ThrowIfErrorAsync(resp);
    }

    /// <summary>2026-11-28: foto del estante.</summary>
    public async Task SubirFotoEstanteAsync(string codigo, Microsoft.AspNetCore.Components.Forms.IBrowserFile archivo)
    {
        await SetAuthHeaderAsync();
        using var form = new MultipartFormDataContent();
        var sc = new StreamContent(archivo.OpenReadStream(16 * 1024 * 1024));
        sc.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(string.IsNullOrWhiteSpace(archivo.ContentType) ? "image/jpeg" : archivo.ContentType);
        form.Add(sc, "file", archivo.Name);
        var resp = await _http.PostAsync($"/api/deposito/plano/estante/{Uri.EscapeDataString(codigo)}/foto", form);
        await ThrowIfErrorAsync(resp);
    }

    public async Task SacarFotoEstanteAsync(string codigo)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.DeleteAsync($"/api/deposito/plano/estante/{Uri.EscapeDataString(codigo)}/foto");
        await ThrowIfErrorAsync(resp);
    }

    public async Task SacarProductoDeEstanteAsync(int asignacionId)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.DeleteAsync($"/api/deposito/plano/asignaciones/{asignacionId}");
        await ThrowIfErrorAsync(resp);
    }

    public async Task<List<PlanoBuscarDto>> BuscarEnPlanoAsync(string q)
        => await GetAsync<List<PlanoBuscarDto>>($"/api/deposito/plano/buscar?q={Uri.EscapeDataString(q)}") ?? new();

    /// <summary>2026-11-26: productos con lugar viejo que no están en ningún estante (null = todas las plantas).</summary>
    public async Task<List<PlanoSinEstanteDto>> GetProductosSinEstanteAsync(string? planta)
        => await GetAsync<List<PlanoSinEstanteDto>>("/api/deposito/plano/sin-estante"
            + (string.IsNullOrWhiteSpace(planta) ? "" : "?planta=" + Uri.EscapeDataString(planta))) ?? new();

    /// <summary>¿la zona de un producto es un estante del plano? "C3-F4-R2-A3" (calle-fila-rack-altura),
    /// el anterior "C3-R4-A3", "D2-3" (rack-nivel), "D2-3B" o el viejo "D2-1-3".</summary>
    public static bool EsCodigoEstante(string? zona)
        => !string.IsNullOrWhiteSpace(zona) && (EsCodigoCalle(zona) || RePiso.IsMatch(zona.Trim()) || ReEstanteria.IsMatch(zona.Trim())
            || System.Text.RegularExpressions.Regex.IsMatch(zona.Trim(), @"^[A-Z0-9]+-\d+([A-Z]|-\d+)?$"));

    private static readonly System.Text.RegularExpressions.Regex ReFila =
        new(@"^(?:C(\d{1,2})-)?F(\d{1,2})-R(\d{1,2})-A(\d{1,2})(?:-P(\d{1,2}))?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    // 2026-11-27: lugar en el piso de una calle (C3-PISO1) y estantería suelta (TOST-A3)
    private static readonly System.Text.RegularExpressions.Regex RePiso =
        new(@"^(?:C(\d{1,2})-)?PISO(\d{1,2})(?:-P(\d{1,2}))?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    private static readonly System.Text.RegularExpressions.Regex ReEstanteria =
        new(@"^([A-Z][A-Z0-9]*)-A(\d{1,2})(?:-P(\d{1,2}))?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    private static readonly System.Text.RegularExpressions.Regex ReCalle =
        new(@"^C(\d{1,2})-R(\d{1,2})-A(\d{1,2})(?:-P(\d{1,2}))?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>¿es un código con calle/fila (C3-F4-R2-A3, F4-R2-A3 o el anterior C3-R4-A3)?</summary>
    public static bool EsCodigoCalle(string? cod) => !string.IsNullOrWhiteSpace(cod) && (ReFila.IsMatch(cod.Trim()) || ReCalle.IsMatch(cod.Trim()) || RePisoRack.IsMatch(cod.Trim()));
    // 2026-11-30: piso de la calle frente al rack (C5-F3-R2-PISO)
    private static readonly System.Text.RegularExpressions.Regex RePisoRack =
        new(@"^(?:C(\d{1,2})-)?F(\d{1,2})-R(\d{1,2})-PISO$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>2026-11-27: el código escrito para leerlo — "C3-F4-R2-A3" → "Calle 3 · Fila 4 · Rack 2 · Altura 3"
    /// ("(el piso)" si es 1); el viejo "D2-3" → "Rack D2 · Altura 3". Para el cartelito al pasar el cursor.
    /// Si no es un estante, null.</summary>
    public static string? DesgloseEstante(string? cod)
    {
        if (string.IsNullOrWhiteSpace(cod)) return null;
        var c = cod.Trim();
        var mp0 = System.Text.RegularExpressions.Regex.Match(c, @"^(?:C(\d{1,2})-)?F(\d{1,2})-R(\d{1,2})-PISO$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (mp0.Success)
            return (mp0.Groups[1].Success ? $"Calle {int.Parse(mp0.Groups[1].Value)} · " : "") + $"F{int.Parse(mp0.Groups[2].Value)}-R{int.Parse(mp0.Groups[3].Value)} · en el piso";
        var m = ReFila.Match(c);
        if (m.Success)
        {
            var alt = int.Parse(m.Groups[4].Value);
            return (m.Groups[1].Success ? $"Calle {int.Parse(m.Groups[1].Value)} · " : "")
                + $"Fila {int.Parse(m.Groups[2].Value)} · Rack {int.Parse(m.Groups[3].Value)} · Altura {alt}"
                + (m.Groups[5].Success ? $" · Posición {int.Parse(m.Groups[5].Value)}" : "");
        }
        m = RePiso.Match(c);
        if (m.Success)
            return (m.Groups[1].Success ? $"Calle {int.Parse(m.Groups[1].Value)} · " : "") + $"Piso · Lugar {int.Parse(m.Groups[2].Value)}"
                + (m.Groups[3].Success ? $" · Posición {int.Parse(m.Groups[3].Value)}" : "");
        m = ReEstanteria.Match(c);
        if (m.Success)
            return $"Estantería {m.Groups[1].Value.ToUpperInvariant()} · Altura {int.Parse(m.Groups[2].Value)}"
                + (m.Groups[3].Success ? $" · Posición {int.Parse(m.Groups[3].Value)}" : "");
        m = ReCalle.Match(c);
        if (m.Success)
        {
            var alt = int.Parse(m.Groups[3].Value);
            return $"Calle {int.Parse(m.Groups[1].Value)} · Rack {int.Parse(m.Groups[2].Value)} · Altura {alt}{(alt == 1 ? " (el piso)" : "")}";
        }
        var (rack, pos, niv, conLetra) = PartirEstante(cod);
        if (niv <= 0) return null;
        return $"Rack {rack} · Altura {niv}{(niv == 1 ? " (el piso)" : "")}{(conLetra ? $" · Posición {pos}" : "")}";
    }

    /// <summary>2026-11-27: código de un estante de un lado del rack (igual que en el servidor):
    /// "C3-F4-R2-A3" (+ "-P2"); sin calle "F4-R2-A3"; sin fila, el de siempre.</summary>
    public static string CodigoEstante(PlanoElementoDto rack, int cara, int pos, int nivel)
    {
        var posTxt = cara <= 2 && (rack.Posiciones ?? 1) > 1 ? $"-P{pos}" : "";
        if (rack.EsPiso) return CodigoPiso(rack) + posTxt;
        if (rack.EsEstanteria) return $"{rack.Codigo}-A{nivel}" + posTxt;
        var calle = CalleDe(rack, cara);
        // 2026-11-30: nivel 0 = el piso de la calle frente al rack
        if (nivel == 0 && rack.Fila is int f0 && rack.NroFila is int r0)
            return (calle is int c0 ? $"C{c0}-" : "") + $"F{f0}-R{r0}-PISO";
        if (rack.Fila is int f && rack.NroFila is int r)
            return (calle is int c ? $"C{c}-" : "") + $"F{f}-R{r}-A{nivel}" + posTxt;
        return CodigoEstante(rack.Codigo, rack.Posiciones, pos, nivel);
    }

    /// <summary>La calle de ese lado (si el rack tiene un solo lado con calle, esa).</summary>
    public static int? CalleDe(PlanoElementoDto r, int cara)
        => cara switch
        {
            3 when r.CallePunta1 is not null => r.CallePunta1,
            4 when r.CallePunta2 is not null => r.CallePunta2,
            2 when r.Calle2 is not null => r.Calle2,
            _ => r.Calle1 ?? r.Calle2,
        };

    /// <summary>2026-11-27: cómo se llama el rack: "F4-R2" (fila 4, rack 2). Sin fila, su código de siempre.</summary>
    public static string NombreRack(PlanoElementoDto r)
        => r.EsPiso ? CodigoPiso(r) : r.Fila is int f && r.NroFila is int n ? $"F{f}-R{n}" : (r.Codigo ?? "?");

    /// <summary>2026-11-27: "C3-PISO1" (lugar en el piso de una calle).</summary>
    public static string CodigoPiso(PlanoElementoDto r) => (r.Calle1 is int c ? $"C{c}-" : "") + $"PISO{r.NroFila ?? 1}";

    /// <summary>2026-11-27: cómo se titula: "Rack F4-R2", "Estantería TOST" (o su nombre), "Piso C3-PISO1".</summary>
    public static string TituloLugar(PlanoElementoDto r)
        => r.EsPiso ? $"Lugar en el piso {CodigoPiso(r)}"
         : r.EsEstanteria ? (string.IsNullOrWhiteSpace(r.Nombre) ? $"Estantería {r.Codigo}" : r.Nombre!)
         : $"Rack {NombreRack(r)}";

    /// <summary>Para dibujar: el nombre del rack (un solo texto).</summary>
    public static List<(int Cara, string Texto)> LadosRack(PlanoElementoDto r)
        => r.EsPiso || r.EsEstanteria ? new() { (1, NombreRack(r)) }
         : r.Fila is not null && r.NroFila is not null ? new() { (1, NombreRack(r)) } : new();

    /// <summary>2026-11-27: los lados del rack que dan a una calle: (1, "Calle 1 · Fila 2 · Rack 1"), (2, …).
    /// Sin calles cargadas: un solo lado con el nombre del rack.</summary>
    public static List<(int Cara, string Titulo)> CarasDe(PlanoElementoDto r)
    {
        if (r.EsPiso) return new() { (1, (r.Calle1 is int cp ? $"Calle {cp} · " : "") + $"Piso · Lugar {r.NroFila ?? 1}") };
        if (r.EsEstanteria) return new() { (1, TituloLugar(r)) };
        var fr = r.Fila is int f && r.NroFila is int n ? $"Fila {f} · Rack {n}" : $"Rack {r.Codigo}";
        var l = new List<(int, string)>();
        if (r.Calle1 is int c1) l.Add((1, $"Calle {c1} · {fr}"));
        if (r.Calle2 is int c2) l.Add((2, $"Calle {c2} · {fr}"));
        if (l.Count == 0) l.Add((1, fr));
        // 2026-11-28: puntas que dan a una calle
        if (r.CallePunta1 is int p1) l.Add((3, $"Calle {p1} · {fr} (punta)"));
        if (r.CallePunta2 is int p2) l.Add((4, $"Calle {p2} · {fr} (punta)"));
        return l;
    }

    /// <summary>2026-11-27: código del estante, igual que en el servidor (DepositoPlanoController.CodigoEstante).
    /// Rack con una posición: "D2-3"; con varias: "D2-3A", "D2-3B" (la posición es la letra).</summary>
    public static string CodigoEstante(string? rack, int? posiciones, int pos, int nivel)
        => (posiciones ?? 1) <= 1 ? $"{rack}-{nivel}" : $"{rack}-{nivel}{LetraPosicion(pos)}";

    public static string LetraPosicion(int pos) => pos >= 1 && pos <= 26 ? ((char)('A' + pos - 1)).ToString() : pos.ToString();

    /// <summary>2026-11-27: parte el código del estante: "D2-3" → (D2, 1, 3); "D2-3B" → (D2, 2, 3, conLetra);
    /// el viejo "D2-1-3" → (D2, 1, 3). Si no es un estante, Niv = 0.</summary>
    public static (string Rack, int Pos, int Niv, bool ConLetra) PartirEstante(string? cod)
    {
        var c = (cod ?? "").Trim().ToUpperInvariant();
        var m = System.Text.RegularExpressions.Regex.Match(c, @"^([A-Z0-9]+)-(\d{1,3})([A-Z])?$");
        if (m.Success)
            return (m.Groups[1].Value, m.Groups[3].Success ? m.Groups[3].Value[0] - 'A' + 1 : 1, int.Parse(m.Groups[2].Value), m.Groups[3].Success);
        m = System.Text.RegularExpressions.Regex.Match(c, @"^([A-Z0-9]+)-(\d{1,3})-(\d{1,3})$");
        if (m.Success) return (m.Groups[1].Value, int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value), false);
        return (c, 0, 0, false);
    }

    /// <summary>2026-11-27: "Rack D2 · nivel 3 (el piso)" y, si el rack tiene varias posiciones, "· lugar B".</summary>
    public static string TextoEstante(string? rack, int? posiciones, int pos, int nivel)
        => $"Rack {rack} · nivel {nivel}{(nivel == 1 ? " (el piso)" : "")}{((posiciones ?? 1) > 1 ? $" · lugar {LetraPosicion(pos)}" : "")}";

    /// <summary>Dirección del ZPL con una etiqueta QR por estante (se la pasa a zebraImprimir).</summary>
    public static string UrlEtiquetasRackPlano(int rackId, string origen, string? estante = null, bool porRack = false)
        => $"/api/deposito/plano/racks/{rackId}/etiquetas.zpl?origen={Uri.EscapeDataString(origen)}"
           + (string.IsNullOrWhiteSpace(estante) ? "" : $"&estante={Uri.EscapeDataString(estante)}")
           + (porRack ? "&porRack=true" : "");

    /// <summary>2026-12-26: varias etiquetas elegidas (claves de GetEtiquetasPlanoAsync) en un solo envío.</summary>
    public static string UrlEtiquetasElegidasPlano(string origen, IEnumerable<string> claves)
        => $"/api/deposito/plano/etiquetas.zpl?origen={Uri.EscapeDataString(origen)}&items={string.Join(",", claves)}";

    /// <summary>2026-12-26: todas las etiquetas de racks que se pueden imprimir.</summary>
    public async Task<List<EtiquetaLadoDto>> GetEtiquetasPlanoAsync()
        => await _http.GetFromJsonAsync<List<EtiquetaLadoDto>>("/api/deposito/plano/etiquetas") ?? new();
}

// 2026-11-29: globitos en el plano — dónde está cada producto de una o varias ventas / pedidos (o productos sueltos).
public partial class ApiClient
{
    public async Task<UbicarRespuestaDto?> UbicarEnPlanoAsync(IEnumerable<int>? ventaIds, IEnumerable<int>? productoIds, IEnumerable<long>? meliNumeros = null)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync("/api/deposito/plano/ubicar",
            new { ventaIds = ventaIds?.ToList() ?? new(), productoIds = productoIds?.ToList() ?? new(), meliNumeros = meliNumeros?.ToList() ?? new() });
        await ThrowIfErrorAsync(resp);
        return await resp.Content.ReadFromJsonAsync<UbicarRespuestaDto>();
    }
}

public class UbicarRespuestaDto { public List<UbicarGrupoDto> Grupos { get; set; } = new(); }

public class UbicarGrupoDto
{
    public int? VentaId { get; set; }
    public long? Meli { get; set; }
    public string Titulo { get; set; } = "";
    public List<UbicarItemDto> Items { get; set; } = new();
}

public class UbicarItemDto
{
    public int? ItemId { get; set; }
    public int ProductoId { get; set; }
    public string? Sku { get; set; }
    public string Nombre { get; set; } = "";
    public string? Cantidad { get; set; }
    public int? Stock { get; set; }
    public string? Foto { get; set; }
    public string? LugarViejo { get; set; }
    public decimal? Bolsas { get; set; }      // 24/12: café crudo (id negativo)
    public decimal? SinUbicar { get; set; }
    public string? Cuantas { get; set; }      // las que se guardan en el lugar elegido
    public List<UbicarLugarDto> Lugares { get; set; } = new();
}

public class UbicarLugarDto
{
    public string Codigo { get; set; } = "";
    public string? Desglose { get; set; }
    public int RackId { get; set; }
    public string Planta { get; set; } = "PB";
    public int Cara { get; set; }
    public int Posicion { get; set; }
    public int Nivel { get; set; }
}

// 2026-12-02: panel "📦 Ubicar productos" del plano (buscar por nombre / código / marca, elegir varios).
public partial class ApiClient
{
    public async Task<List<UbicarProductoDto>> GetProductosUbicarAsync(string? q, string? marca, string filtro, string planta)
        => await GetAsync<List<UbicarProductoDto>>("/api/deposito/plano/productos-ubicar?filtro=" + Uri.EscapeDataString(filtro)
            + "&planta=" + Uri.EscapeDataString(planta)
            + (string.IsNullOrWhiteSpace(q) ? "" : "&q=" + Uri.EscapeDataString(q.Trim()))
            + (string.IsNullOrWhiteSpace(marca) ? "" : "&marca=" + Uri.EscapeDataString(marca))) ?? new();

    public async Task<List<UbicarMarcaDto>> GetMarcasUbicarAsync(string filtro, string planta)
        => await GetAsync<List<UbicarMarcaDto>>($"/api/deposito/plano/marcas-ubicar?filtro={Uri.EscapeDataString(filtro)}&planta={Uri.EscapeDataString(planta)}") ?? new();

    /// <summary>"Es de arriba / Es de abajo" (solo productos que todavía no tienen estante).</summary>
    public async Task CambiarPlantaPistaAsync(int productoId, string planta)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PutAsJsonAsync($"/api/deposito/plano/planta-pista/{productoId}", new { planta });
        await ThrowIfErrorAsync(resp);
    }
}

public class UbicarProductoDto
{
    public int ProductoId { get; set; }
    public string? Sku { get; set; }
    public string Nombre { get; set; } = "";
    public string? Marca { get; set; }
    public int? Stock { get; set; }
    public string? Foto { get; set; }
    public string? PlantaVieja { get; set; }
    public decimal? Bolsas { get; set; }      // 24/12: café crudo (id negativo)
    public decimal? SinUbicar { get; set; }
    public List<UbicarLugarDto> Lugares { get; set; } = new();
}

public class UbicarMarcaDto { public string Marca { get; set; } = ""; public int N { get; set; } }
