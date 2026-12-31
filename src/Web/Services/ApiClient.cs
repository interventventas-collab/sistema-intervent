using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Web.Models;

namespace Web.Services;

public partial class ApiClient
{
    private readonly HttpClient _http;
    // Cliente con timeout largo para operaciones lentas (ej: leer saldo de Shell,
    // que espera el token del mail). Mismo origen → la cookie de auth viaja igual.
    private readonly HttpClient _httpLong;
    // Robot del banco Galicia: si el banco está lento puede tardar hasta ~9 min.
    private readonly HttpClient _httpGalicia;
    private readonly AuthService _authService;
    private readonly NavigationManager _navigation;
    private readonly OperatorService _operator;
    private readonly Microsoft.JSInterop.IJSRuntime _js;
    private readonly AvisoRepetidoService _avisos;

    // 2026-06-24: ultimo touch al timestamp de inactividad del operador. Throttle
    // para no escribir a localStorage en cada request — basta con refrescar 1 vez
    // por minuto para mantener la sesion viva mientras el usuario opera.
    private DateTime _lastOperatorTouchUtc = DateTime.MinValue;
    private const int OperatorTouchThrottleSeconds = 60;

    public ApiClient(HttpClient http, AuthService authService, NavigationManager navigation, OperatorService op, Microsoft.JSInterop.IJSRuntime js, AvisoRepetidoService avisos)
    {
        _js = js;
        _avisos = avisos;
        _http = http;
        _httpLong = new HttpClient { BaseAddress = http.BaseAddress, Timeout = TimeSpan.FromMinutes(4) };
        _httpGalicia = new HttpClient { BaseAddress = http.BaseAddress, Timeout = TimeSpan.FromMinutes(10) };
        _authService = authService;
        _navigation = navigation;
        _operator = op;
    }

    private void EnsureOperatorHeader()
    {
        // Setea/actualiza el header X-Operator-Name con el operador actual.
        _http.DefaultRequestHeaders.Remove("X-Operator-Name");
        if (!string.IsNullOrWhiteSpace(_operator.Current))
            _http.DefaultRequestHeaders.Add("X-Operator-Name", _operator.Current);
    }

    public async Task<SystemInfoDto?> GetSystemInfoAsync()
    {
        return await GetAsync<SystemInfoDto>("/api/system/info");
    }

    public async Task<HostInfoDto?> GetHostInfoAsync()
    {
        return await GetAsync<HostInfoDto>("/api/system/host-info");
    }

    public async Task<UserDto?> GetMeAsync()
    {
        return await GetAsync<UserDto>("/api/auth/me");
    }

    // 2026-11-26: telefono dentro del sistema (interno segun quien usa la compu)
    public async Task<TelefonoConfig?> GetTelefonoConfigAsync()
    {
        return await GetAsync<TelefonoConfig>("/api/telefono/config");
    }

    public async Task<TelefonoEstado?> GetTelefonoEstadoAsync()
    {
        return await GetAsync<TelefonoEstado>("/api/telefono/estado");
    }

    public async Task<List<TelefonoPerdida>> GetTelefonoPerdidasAsync()
        => await GetAsync<List<TelefonoPerdida>>("/api/telefono/perdidas") ?? new();

    public async Task MarcarTelefonoPerdidasVistasAsync()
    {
        try { await _http.PostAsync("/api/telefono/perdidas/vistas", null); } catch { }
    }

    public async Task<List<TelefonoMensaje>> GetTelefonoMensajesAsync()
        => await GetAsync<List<TelefonoMensaje>>("/api/telefono/mensajes") ?? new();

    private static object MensajeBody(TelefonoMensaje m) => new { texto = m.Texto, destino = m.Destino, hora = m.Hora, dias = m.Dias, fecha = m.Fecha, activo = m.Activo };

    private static async Task<(bool ok, string? error)> Resultado(HttpResponseMessage r)
        => r.IsSuccessStatusCode ? (true, null) : (false, (await r.Content.ReadAsStringAsync()).Trim('"') is { Length: > 0 and < 200 } t ? t : "No se pudo guardar");

    public async Task<(bool ok, string? error)> GuardarTelefonoMensajeAsync(TelefonoMensaje m)
    {
        var r = m.Id > 0
            ? await _http.PutAsJsonAsync($"/api/telefono/mensajes/{m.Id}", MensajeBody(m))
            : await _http.PostAsJsonAsync("/api/telefono/mensajes", MensajeBody(m));
        return await Resultado(r);
    }

    public async Task BorrarTelefonoMensajeAsync(int id) => await _http.DeleteAsync($"/api/telefono/mensajes/{id}");

    public async Task<(bool ok, string? error)> ProbarTelefonoMensajeAsync(TelefonoMensaje m)
        => await Resultado(await _http.PostAsJsonAsync("/api/telefono/mensajes/probar", MensajeBody(m)));

    // --- Users ---
    public async Task<List<UserManageDto>?> GetUsersAsync()
    {
        return await GetAsync<List<UserManageDto>>("/api/users");
    }

    public async Task<UserManageDto?> CreateUserAsync(CreateUserRequest request)
    {
        return await PostAsync<UserManageDto>("/api/users", request);
    }

    public async Task<UserManageDto?> UpdateUserAsync(int id, UpdateUserRequest request)
    {
        return await PutAsync<UserManageDto>($"/api/users/{id}", request);
    }

    public async Task<bool> DeleteUserAsync(int id)
    {
        return await DeleteAsync($"/api/users/{id}");
    }

    public async Task<bool> ResetUserPasswordAsync(int id, string newPassword)
    {
        var r = await PostAsync<object>($"/api/users/{id}/reset-password", new { newPassword });
        return r is not null;
    }

    // --- Sesiones abiertas (quien esta adentro y desde que aparato) ---
    public async Task<SesionesListadoDto?> GetSesionesAsync(int diasHistorial = 7)
    {
        return await GetAsync<SesionesListadoDto>($"/api/sesiones?diasHistorial={diasHistorial}");
    }

    public async Task<List<EntradaSesionDto>?> GetEntradasSesionAsync(int id)
    {
        return await GetAsync<List<EntradaSesionDto>>($"/api/sesiones/{id}/entradas");
    }

    public async Task<bool> CerrarSesionAsync(int id)
    {
        var r = await PostAsync<object>($"/api/sesiones/{id}/cerrar", new { });
        return r is not null;
    }

    public async Task<bool> CerrarTodasLasSesionesAsync(int userId)
    {
        var r = await PostAsync<object>($"/api/sesiones/usuario/{userId}/cerrar-todas", new { });
        return r is not null;
    }

    public async Task<bool> PonerApodoSesionAsync(int id, string? apodo)
    {
        var r = await PutAsync<object>($"/api/sesiones/{id}/apodo", new { apodo });
        return r is not null;
    }

    public async Task<RedesConocidasDto?> GetRedesConocidasAsync()
    {
        return await GetAsync<RedesConocidasDto>("/api/sesiones/redes");
    }

    public async Task<bool> GuardarRedesConocidasAsync(List<RedConocidaDto> redes)
    {
        var r = await PutAsync<object>("/api/sesiones/redes", new { redes });
        return r is not null;
    }

    // --- Roles ---
    public async Task<List<RoleDto>?> GetRolesAsync()
    {
        return await GetAsync<List<RoleDto>>("/api/roles");
    }

    public async Task<RoleDto?> CreateRoleAsync(CreateRoleRequest request)
    {
        return await PostAsync<RoleDto>("/api/roles", request);
    }

    public async Task<RoleDto?> UpdateRoleAsync(int id, UpdateRoleRequest request)
    {
        return await PutAsync<RoleDto>($"/api/roles/{id}", request);
    }

    public async Task<bool> DeleteRoleAsync(int id)
    {
        return await DeleteAsync($"/api/roles/{id}");
    }

    public async Task<List<MenuTreeDto>?> GetMenuTreeAsync()
    {
        return await GetAsync<List<MenuTreeDto>>("/api/roles/menu-tree");
    }

    // --- Profile ---
    public async Task<ProfileDto?> GetProfileAsync()
    {
        return await GetAsync<ProfileDto>("/api/auth/profile");
    }

    public async Task<ProfileDto?> UpdateProfileAsync(UpdateProfileRequest request)
    {
        return await PutAsync<ProfileDto>("/api/auth/profile", request);
    }

    public async Task<bool> ChangePasswordAsync(ChangePasswordRequest request)
    {
        await SetAuthHeaderAsync();
        var response = await _http.PutAsJsonAsync("/api/auth/password", request);

        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            await _authService.LogoutAsync();
            _navigation.NavigateTo("/login", forceLoad: true);
            return false;
        }

        return response.IsSuccessStatusCode;
    }

    // --- MeLi Item Details (pictures + description) ---
    public async Task<MeliItemDetailsDto?> GetMeliItemDetailsAsync(string meliItemId)
    {
        return await GetAsync<MeliItemDetailsDto>($"/api/meli/items/{meliItemId}/details");
    }

    // --- 2026-08-04: Salud / infracciones de publicaciones (por qué están pausadas y qué hacer) ---
    // Usa el cliente de timeout largo porque consulta MeLi en vivo (puede tardar 1-2 min).
    public async Task<MeliSaludResponse?> GetMeliSaludAsync(int? accountId = null)
    {
        var url = accountId.HasValue ? $"/api/meli/items/salud?accountId={accountId.Value}" : "/api/meli/items/salud";
        await SetAuthHeaderAsync();
        var response = await _httpLong.GetAsync(url);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            await HandleUnauthorizedAsync();
            return default;
        }
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<MeliSaludResponse>();
    }

    // --- 2026-07-21: Gestion de fotos de publicaciones (Etapa 1) ---
    public async Task<MeliItemPicturesDto?> GetMeliItemPicturesAsync(string meliItemId)
    {
        return await GetAsync<MeliItemPicturesDto>($"/api/meli/items/{meliItemId}/pictures");
    }

    /// <summary>Guarda la lista final ORDENADA de fotos en MeLi. Devuelve las fotos resultantes,
    /// o (null, mensaje de error) si MeLi rechazo el cambio.</summary>
    public async Task<(MeliItemPicturesDto? result, string? error)> UpdateMeliItemPicturesAsync(string meliItemId, UpdateItemPicturesRequest request)
    {
        await SetAuthHeaderAsync();
        var response = await _http.PutAsJsonAsync($"/api/meli/items/{meliItemId}/pictures", request);
        if (response.IsSuccessStatusCode)
        {
            var dto = await response.Content.ReadFromJsonAsync<MeliItemPicturesDto>();
            return (dto, null);
        }
        string error = "No se pudieron guardar las fotos.";
        try
        {
            var el = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
            if (el.TryGetProperty("error", out var e) && e.GetString() is string s && !string.IsNullOrWhiteSpace(s))
                error = s;
        }
        catch { }
        return (null, error);
    }

    // --- 2026-07-21: Detección de fotos en infracción (Etapa 1.5) ---
    public async Task<ScanPhotoInfractionsResult?> ScanPhotoInfractionsAsync()
    {
        return await GetAsync<ScanPhotoInfractionsResult>("/api/meli/photo-infractions");
    }

    public async Task<PictureDiagnosisDto?> DiagnosePictureAsync(string meliItemId, string pictureRef)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync($"/api/meli/items/{meliItemId}/diagnose-picture", new { pictureRef });
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadFromJsonAsync<PictureDiagnosisDto>();
    }

    // --- 2026-07-22: Ficha técnica (atributos) de publicaciones existentes ---
    public async Task<MeliItemAttributesDto?> GetMeliItemAttributesAsync(string meliItemId)
    {
        return await GetAsync<MeliItemAttributesDto>($"/api/meli/items/{meliItemId}/attributes");
    }

    public async Task<List<SuggestedAttributeDto>?> SuggestItemAttributesAsync(string meliItemId)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsync($"/api/meli/items/{meliItemId}/suggest-attributes", null);
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadFromJsonAsync<List<SuggestedAttributeDto>>();
    }

    public async Task<(MeliItemAttributesDto? result, string? error)> UpdateMeliItemAttributesAsync(string meliItemId, UpdateItemAttributesRequest request)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PutAsJsonAsync($"/api/meli/items/{meliItemId}/attributes", request);
        if (resp.IsSuccessStatusCode)
            return (await resp.Content.ReadFromJsonAsync<MeliItemAttributesDto>(), null);
        string error = "No se pudo guardar la ficha técnica.";
        try
        {
            var el = await resp.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
            if (el.TryGetProperty("error", out var e) && e.GetString() is string s && !string.IsNullOrWhiteSpace(s)) error = s;
        }
        catch { }
        return (null, error);
    }

    // --- Arreglo masivo de fotos en infracción ---
    public async Task<(FixInfractionPreview? preview, string? error)> PreviewFixInfractionsAsync()
    {
        await SetAuthHeaderAsync();
        var resp = await _http.GetAsync("/api/meli/photo-infractions/preview-fix");
        if (resp.IsSuccessStatusCode)
            return (await resp.Content.ReadFromJsonAsync<FixInfractionPreview>(), null);
        string error = "No se pudo analizar.";
        try
        {
            var el = await resp.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
            if (el.TryGetProperty("error", out var e) && e.GetString() is string s && !string.IsNullOrWhiteSpace(s)) error = s;
        }
        catch { }
        return (null, error);
    }

    public async Task<ApplyFixResult?> ApplyFixInfractionsAsync(IEnumerable<object> items)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync("/api/meli/photo-infractions/apply-fix", new { items });
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadFromJsonAsync<ApplyFixResult>();
    }

    /// <summary>Baja una foto desde un enlace externo y la devuelve como data-URI (o (null, error)).</summary>
    public async Task<(string? dataUri, string? error)> FetchImageFromUrlAsync(string url)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync("/api/meli/fetch-image", new { url });
        if (resp.IsSuccessStatusCode)
        {
            var el = await resp.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
            var du = el.TryGetProperty("dataUri", out var d) ? d.GetString() : null;
            return (du, null);
        }
        string error = "No se pudo traer la foto del enlace.";
        try
        {
            var el = await resp.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
            if (el.TryGetProperty("error", out var e) && e.GetString() is string s && !string.IsNullOrWhiteSpace(s)) error = s;
        }
        catch { }
        return (null, error);
    }

    // --- 2026-06-19: Refresco de sale_fee real (comision MeLi) ---
    public async Task<bool> RefreshMeliItemSaleFeeAsync(string meliItemId)
    {
        var resp = await _http.PostAsync($"/api/meli/items/{meliItemId}/refresh-salefee", null);
        return resp.IsSuccessStatusCode;
    }

    public async Task<bool> RefreshMeliItemsSaleFeeBulkAsync()
    {
        var resp = await _http.PostAsync("/api/meli/items/refresh-salefee-bulk", null);
        return resp.IsSuccessStatusCode;
    }

    // --- 2026-07-06: Aplicar el codigo del compuesto/combo a sus publicaciones MeLi ---
    public async Task<(int total, int ok, string newSku)?> RenameComboMeliSkuAsync(int comboId)
    {
        var resp = await _http.PostAsync($"/api/cafe/combos/{comboId}/rename-meli-sku", null);
        if (!resp.IsSuccessStatusCode) return null;
        var el = await resp.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        int total = el.TryGetProperty("total", out var t) ? t.GetInt32() : 0;
        int ok = el.TryGetProperty("ok", out var o) ? o.GetInt32() : 0;
        string newSku = el.TryGetProperty("newSku", out var s) ? (s.GetString() ?? "") : "";
        return (total, ok, newSku);
    }

        // --- Item-Product Linking ---
    public async Task<MeliItemDto?> LinkItemToProductAsync(string meliItemId, int productId)
    {
        return await PutAsync<MeliItemDto>($"/api/meli/items/{meliItemId}/link", new { productId });
    }

    public async Task<MeliItemDto?> LinkItemToComboAsync(string meliItemId, int comboId)
    {
        return await PutAsync<MeliItemDto>($"/api/meli/items/{meliItemId}/link-combo", new { comboId });
    }

    // 2026-08-13: vincular una publicación a un producto del sistema (Cafe_Productos) via componente,
    // con la cantidad que descuenta cada venta. Devuelve el stock resultante en MeLi (para refrescar la UI).
    // Lanza excepción con el mensaje del backend si falla.
    public async Task<int?> CreateComponenteAsync(string meliItemId, int cafeProductoId, decimal cantidad, string? meliVariationId = null,
        string? formato = null)
    {
        // 2026-09-28: formato solo para café (1KG / MEDIO / CUARTO).
        var resp = await PostAsync<ComponenteResultDto>("/api/meli/componente",
            new { meliItemId, cafeProductoId, cantidad, formato, meliVariationId });
        return resp?.AvailableQuantity;
    }

    /// <summary>Cambia la cantidad de un componente ya cargado. El backend re-pushea el stock.</summary>
    public async Task<bool> UpdateComponenteAsync(int id, decimal cantidad)
    {
        await SetAuthHeaderAsync();
        var resp = await _httpLong.PutAsJsonAsync($"/api/meli/componente/{id}",
            new { cantidad, formato = (string?)null });
        return resp.IsSuccessStatusCode;
    }

    /// <summary>Saca un componente de la receta. El backend re-pushea el stock.</summary>
    public async Task<bool> DeleteComponenteAsync(int id)
    {
        await SetAuthHeaderAsync();
        var resp = await _httpLong.DeleteAsync($"/api/meli/componente/{id}");
        return resp.IsSuccessStatusCode;
    }

    // 2026-08-13: poner/cambiar el SKU de una publicación en MeLi (esté o no vinculada). Devuelve el SKU aplicado.
    public async Task<string?> SetItemSkuAsync(string meliItemId, string sku)
    {
        var resp = await PostAsync<SetSkuResultDto>($"/api/meli/items/{meliItemId}/set-sku", new { sku });
        return resp?.Sku;
    }

    // 2026-08-13: desvincular COMPLETO una publicación (componentes + producto/combo/cafe directo).
    public async Task<bool> UnlinkAllAsync(string meliItemId)
    {
        await SetAuthHeaderAsync();
        var response = await _http.DeleteAsync($"/api/meli/items/{meliItemId}/link-all");
        return response.IsSuccessStatusCode;
    }

    // 2026-08-13: preferencias por usuario (clave-valor). Ej: columnas visibles de Publicaciones.
    public async Task<string?> GetUserPrefAsync(string key)
    {
        var resp = await GetAsync<UserPrefValueDto>($"/api/user-prefs/{key}");
        return resp?.Value;
    }

    public async Task SetUserPrefAsync(string key, string value)
    {
        await PutAsync<object>($"/api/user-prefs/{key}", new { value });
    }

    public async Task<MeliItemDto?> UnlinkItemProductAsync(string meliItemId)
    {
        await SetAuthHeaderAsync();
        var response = await _http.DeleteAsync($"/api/meli/items/{meliItemId}/link");
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadFromJsonAsync<MeliItemDto>();
    }

    // --- Products ---
    public async Task<List<ProductDto>?> GetProductsAsync()
    {
        return await GetAsync<List<ProductDto>>("/api/products");
    }

    public async Task<ProductDto?> CreateProductAsync(CreateProductRequest request)
    {
        return await PostAsync<ProductDto>("/api/products", request);
    }

    /// <summary>Crea una variedad de cafe (padre + 3 hijos 1kg/500g/250g) en una sola llamada.</summary>
    public async Task<CreateCoffeeVarietyResponse?> CreateCoffeeVarietyAsync(CreateCoffeeVarietyRequest request)
    {
        return await PostAsync<CreateCoffeeVarietyResponse>("/api/products/coffee-variety", request);
    }

    public async Task<ProductDto?> UpdateProductAsync(int id, UpdateProductRequest request)
    {
        return await PutAsync<ProductDto>($"/api/products/{id}", request);
    }

    public async Task<int> BulkDeleteProductsAsync(List<int> ids)
    {
        var result = await PostAsync<Dictionary<string, int>>("/api/products/bulk-delete", new { ids });
        return result?.GetValueOrDefault("deleted") ?? 0;
    }

    public async Task<int> BulkToggleProductStatusAsync(List<int> ids, bool isActive)
    {
        var result = await PutAsync<Dictionary<string, int>>("/api/products/bulk-toggle-status", new { ids, isActive });
        return result?.GetValueOrDefault("updated") ?? 0;
    }

    // --- Suppliers ---
    public async Task<List<SupplierDto>?> GetSuppliersAsync()
        => await GetAsync<List<SupplierDto>>("/api/suppliers");

    public async Task<SupplierDto?> CreateSupplierAsync(CreateSupplierRequest request)
        => await PostAsync<SupplierDto>("/api/suppliers", request);

    public async Task<SupplierDto?> UpdateSupplierAsync(int id, UpdateSupplierRequest request)
        => await PutAsync<SupplierDto>($"/api/suppliers/{id}", request);

    public async Task<bool> DeleteSupplierAsync(int id)
        => await DeleteAsync($"/api/suppliers/{id}");

    // --- Alquileres: Equipos ---
    // 28/10/2026: tokenRepartidor = la CALCU ALQUILER del celu del repartidor (link sin login, con su tilde).
    public async Task<List<AlqEquipoDto>?> GetAlqEquiposAsync(string? tokenRepartidor = null)
        => await GetAsync<List<AlqEquipoDto>>(tokenRepartidor is null ? "/api/alquileres/equipos"
            : $"/api/alquileres/equipos/repartidor/{Uri.EscapeDataString(tokenRepartidor)}");

    public async Task<AlqEquipoDto?> CreateAlqEquipoAsync(CreateAlqEquipoRequest request)
        => await PostAsync<AlqEquipoDto>("/api/alquileres/equipos", request);

    public async Task<AlqEquipoDto?> UpdateAlqEquipoAsync(int id, UpdateAlqEquipoRequest request)
        => await PutAsync<AlqEquipoDto>($"/api/alquileres/equipos/{id}", request);

    /// <summary>Guarda el orden de los equipos del cotizador (los ids en el orden final). 2026-08-31.</summary>
    public async Task<bool> GuardarOrdenAlqEquiposAsync(List<int> ids)
    {
        var resp = await _http.PutAsJsonAsync("/api/alquileres/equipos/orden", new { ids });
        return resp.IsSuccessStatusCode;
    }

    public async Task<bool> DeleteAlqEquipoAsync(int id)
        => await DeleteAsync($"/api/alquileres/equipos/{id}");

    // --- 2026-10-17: presupuestos de productos pasados por el chat ---
    public async Task<List<CafeCotizacionChatDto>?> GetCotizacionesChatAsync(string telefono, int limit = 10)
        => await GetAsync<List<CafeCotizacionChatDto>>($"/api/cafe/cotizaciones-chat?telefono={Uri.EscapeDataString(telefono)}&limit={limit}");

    // 2026-10-20: historial de la calculadora (por nombre o teléfono; sin texto = los últimos).
    public async Task<List<CafeCotizacionChatDto>?> BuscarCotizacionesChatAsync(string? q, int limit = 30)
        => await GetAsync<List<CafeCotizacionChatDto>>($"/api/cafe/cotizaciones-chat/buscar?q={Uri.EscapeDataString(q ?? "")}&limit={limit}");

    public async Task<CafeCotizacionChatDto?> GetCotizacionChatAsync(int id)
        => await GetAsync<CafeCotizacionChatDto>($"/api/cafe/cotizaciones-chat/{id}");

    public async Task<List<AlqCotizacionDto>?> BuscarAlqCotizacionesAsync(string? q, int limit = 30)
        => await GetAsync<List<AlqCotizacionDto>>($"/api/alquileres/cotizaciones/buscar?q={Uri.EscapeDataString(q ?? "")}&limit={limit}");

    public async Task<CafeCotizacionChatDto?> CrearCotizacionChatAsync(CafeCotizacionChatDto req)
        => await PostAsync<CafeCotizacionChatDto>("/api/cafe/cotizaciones-chat", req);

    public async Task MarcarCotizacionChatVentaAsync(int id, int ventaId)
        => await PostAsync<object>($"/api/cafe/cotizaciones-chat/{id}/venta", new { VentaId = ventaId });

    // 2026-11-03: facturas y notas de crédito de alquileres para el tilde "Ver alquileres" de Ventas.
    public async Task<List<AlqComprobanteListadoDto>?> GetAlqComprobantesListadoAsync()
        => await GetAsync<List<AlqComprobanteListadoDto>>("/api/alquileres/reservas/comprobantes-listado");

    /// <summary>2026-12-04: la lista de Reservas en Excel o PDF.</summary>
    public async Task<(byte[]? bytes, string? error)> DescargarAlqListaAsync(List<int> ids, List<string> columnas, string formato, bool porRetiro, string titulo)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync("/api/alquileres/reservas/descargar-lista", new { ids, columnas, formato, porRetiro, titulo });
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return (null, "Sesión expirada"); }
        if (resp.IsSuccessStatusCode) return (await resp.Content.ReadAsByteArrayAsync(), null);
        try { var err = await resp.Content.ReadFromJsonAsync<ErrorResp>(); return (null, err?.Error ?? $"Error {(int)resp.StatusCode}"); }
        catch { return (null, $"Error {(int)resp.StatusCode}"); }
    }

    /// <summary>2026-11-03: PDF de cualquier factura o NC de un alquiler (también las viejas y anuladas).</summary>
    public async Task<(byte[]? bytes, string? error)> GetAlqComprobantePdfAsync(int reservaId, int ptoVta, int tipo, int nro)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.GetAsync($"/api/alquileres/reservas/{reservaId}/comprobante-pdf?ptoVta={ptoVta}&tipo={tipo}&nro={nro}");
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return (null, "Sesión expirada"); }
        if (resp.IsSuccessStatusCode) return (await resp.Content.ReadAsByteArrayAsync(), null);
        try { var err = await resp.Content.ReadFromJsonAsync<ErrorResp>(); return (null, err?.Error ?? $"Error {(int)resp.StatusCode}"); }
        catch { return (null, $"Error {(int)resp.StatusCode}"); }
    }

    // --- Alquileres: Cotizaciones pegadas al telefono (2026-08-31) ---
    public async Task<List<AlqCotizacionDto>?> GetAlqCotizacionesAsync(string telefono, int limit = 20)
        => await GetAsync<List<AlqCotizacionDto>>($"/api/alquileres/cotizaciones?telefono={Uri.EscapeDataString(telefono)}&limit={limit}");

    public async Task<AlqCotizacionDto?> GetAlqCotizacionAsync(int id)
        => await GetAsync<AlqCotizacionDto>($"/api/alquileres/cotizaciones/{id}");

    public async Task<AlqCotizacionDto?> CrearAlqCotizacionAsync(CrearAlqCotizacionRequest req, string? tokenRepartidor = null)
        => await PostAsync<AlqCotizacionDto>(tokenRepartidor is null ? "/api/alquileres/cotizaciones"
            : $"/api/alquileres/cotizaciones/repartidor/{Uri.EscapeDataString(tokenRepartidor)}", req);

    // 2026-09-10: porcentaje del dia extra en los alquileres de varios dias.
    public record AlqDiasPorcentajeDto(decimal Porcentaje);

    public async Task<AlqDiasPorcentajeDto?> GetAlqDiasPorcentajeAsync(string? tokenRepartidor = null)
        => await GetAsync<AlqDiasPorcentajeDto>(tokenRepartidor is null ? "/api/alquileres/cotizaciones/dias-porcentaje"
            : $"/api/alquileres/cotizaciones/repartidor/{Uri.EscapeDataString(tokenRepartidor)}/dias-porcentaje");

    public async Task<bool> SetAlqDiasPorcentajeAsync(decimal pct)
    {
        var resp = await _http.PutAsJsonAsync("/api/alquileres/cotizaciones/dias-porcentaje",
                                              new AlqDiasPorcentajeDto(pct));
        return resp.IsSuccessStatusCode;
    }

    public async Task<bool> BorrarAlqCotizacionAsync(int id)
        => await DeleteAsync($"/api/alquileres/cotizaciones/{id}");

    // --- Alquileres: texto fijo del presupuesto, encabezado y pie (2026-09-01) ---
    public async Task<AlqPresupuestoTextoDto?> GetAlqPresupuestoTextoAsync(string? tokenRepartidor = null)
        => await GetAsync<AlqPresupuestoTextoDto>(tokenRepartidor is null ? "/api/alquileres/cotizaciones/texto"
            : $"/api/alquileres/cotizaciones/repartidor/{Uri.EscapeDataString(tokenRepartidor)}/texto");

    public async Task<bool> SaveAlqPresupuestoTextoAsync(AlqPresupuestoTextoDto txt)
    {
        var resp = await _http.PutAsJsonAsync("/api/alquileres/cotizaciones/texto", txt);
        return resp.IsSuccessStatusCode;
    }

    // --- Alquileres: Fletes por zona (2026-08-31) ---
    public async Task<List<AlqFleteDto>?> GetAlqFletesAsync(bool soloActivos = false, string? tokenRepartidor = null)
        => await GetAsync<List<AlqFleteDto>>(tokenRepartidor is null
            ? $"/api/alquileres/fletes?soloActivos={soloActivos.ToString().ToLowerInvariant()}"
            : $"/api/alquileres/fletes/repartidor/{Uri.EscapeDataString(tokenRepartidor)}?soloActivos={soloActivos.ToString().ToLowerInvariant()}");

    public async Task<AlqFleteDto?> CreateAlqFleteAsync(CreateAlqFleteRequest request)
        => await PostAsync<AlqFleteDto>("/api/alquileres/fletes", request);

    public async Task<AlqFleteDto?> UpdateAlqFleteAsync(int id, UpdateAlqFleteRequest request)
        => await PutAsync<AlqFleteDto>($"/api/alquileres/fletes/{id}", request);

    public async Task<bool> DeleteAlqFleteAsync(int id)
        => await DeleteAsync($"/api/alquileres/fletes/{id}");

    // --- Alquileres: Clientes ---
    public async Task<List<AlqClienteDto>?> GetAlqClientesAsync()
        => await GetAsync<List<AlqClienteDto>>("/api/alquileres/clientes");

    public async Task<AlqClienteDto?> CreateAlqClienteAsync(CreateAlqClienteRequest request)
        => await PostAsync<AlqClienteDto>("/api/alquileres/clientes", request);

    public async Task<AlqClienteDto?> UpdateAlqClienteAsync(int id, UpdateAlqClienteRequest request)
        => await PutAsync<AlqClienteDto>($"/api/alquileres/clientes/{id}", request);

    public async Task<bool> DeleteAlqClienteAsync(int id)
        => await DeleteAsync($"/api/alquileres/clientes/{id}");

    // --- Alquileres: Reservas ---
    public async Task<List<AlqReservaDto>?> GetAlqReservasAsync(string? estado = null, DateTime? from = null, DateTime? to = null)
    {
        var qs = new List<string>();
        if (!string.IsNullOrWhiteSpace(estado)) qs.Add($"estado={Uri.EscapeDataString(estado)}");
        if (from.HasValue) qs.Add($"from={from.Value:yyyy-MM-dd}");
        if (to.HasValue) qs.Add($"to={to.Value:yyyy-MM-dd}");
        var url = "/api/alquileres/reservas" + (qs.Count > 0 ? "?" + string.Join("&", qs) : "");
        return await GetAsync<List<AlqReservaDto>>(url);
    }

    public async Task<AlqReservaDto?> GetAlqReservaAsync(int id)
        => await GetAsync<AlqReservaDto>($"/api/alquileres/reservas/{id}");

    public async Task<AlqReservaPagosDto?> GetAlqReservaPagosAsync(int id)
        => await GetAsync<AlqReservaPagosDto>($"/api/alquileres/reservas/{id}/pagos");

    public async Task<AlqReservaDto?> CreateAlqReservaAsync(CreateAlqReservaRequest request)
        => await PostAsync<AlqReservaDto>("/api/alquileres/reservas", request);

    public async Task<AlqReservaDto?> UpdateAlqReservaAsync(int id, UpdateAlqReservaRequest request)
        => await PutAsync<AlqReservaDto>($"/api/alquileres/reservas/{id}", request);

    /// <summary>2026-07-04: emite la reserva como factura AFIP. Devuelve (ok, error).
    /// Opcionalmente permite override de la empresa emisora en el momento.</summary>
    public async Task<(bool ok, string? error)> EmitirArcaReservaAsync(int id, int? arcaWebserviceAccountId = null)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync($"/api/alquileres/reservas/{id}/emitir-arca",
            new { arcaWebserviceAccountId });
        if (resp.IsSuccessStatusCode) return (true, null);
        try
        {
            var err = await resp.Content.ReadFromJsonAsync<ErrorResp>();
            return (false, err?.Error ?? "No se pudo facturar");
        }
        catch { return (false, "No se pudo facturar"); }
    }

    /// <summary>2026-08-27: emite la NOTA DE CREDITO que anula la factura de la reserva.
    /// Sale con la MISMA empresa y por el MISMO importe que la factura original. Devuelve (ok, error).</summary>
    public async Task<(bool ok, string? error)> EmitirNotaCreditoReservaAsync(int id, string? motivo = null)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync($"/api/alquileres/reservas/{id}/nota-credito", new { motivo });
        if (resp.IsSuccessStatusCode) return (true, null);
        try
        {
            var err = await resp.Content.ReadFromJsonAsync<ErrorResp>();
            return (false, err?.Error ?? "No se pudo emitir la nota de crédito");
        }
        catch { return (false, "No se pudo emitir la nota de crédito"); }
    }

    /// <summary>Elimina una reserva. Requiere clave del usuario y falla si tiene cobranzas.
    /// Devuelve (ok, mensajeDeError).</summary>
    public async Task<(bool ok, string? error)> DeleteAlqReservaAsync(int id, string password)
    {
        await SetAuthHeaderAsync();
        var req = new HttpRequestMessage(HttpMethod.Delete, $"/api/alquileres/reservas/{id}")
        {
            Content = JsonContent.Create(new { password })
        };
        var resp = await _http.SendAsync(req);
        if (resp.IsSuccessStatusCode) return (true, null);
        try
        {
            var err = await resp.Content.ReadFromJsonAsync<ErrorResp>();
            return (false, err?.Error ?? "No se pudo eliminar");
        }
        catch { return (false, "No se pudo eliminar"); }
    }
    private record ErrorResp(string? Error);

    public async Task<List<AlqDisponibilidadDto>?> GetAlqDisponibilidadAsync(DateTime fechaEntrega, DateTime fechaRetiro, int? excluirReservaId = null)
    {
        var url = $"/api/alquileres/reservas/disponibilidad?fechaEntrega={fechaEntrega:yyyy-MM-dd}&fechaRetiro={fechaRetiro:yyyy-MM-dd}";
        if (excluirReservaId.HasValue) url += $"&excluirReservaId={excluirReservaId.Value}";
        return await GetAsync<List<AlqDisponibilidadDto>>(url);
    }

    public async Task<string> GetAlqCondicionesAsync()
    {
        var resp = await GetAsync<AlqCondicionesDto>("/api/alquileres/reservas/condiciones");
        return resp?.Texto ?? "";
    }

    public async Task<bool> SetAlqCondicionesAsync(string texto)
    {
        var resp = await PutAsync<AlqCondicionesDto>("/api/alquileres/reservas/condiciones", new { texto });
        return resp is not null;
    }

    public async Task<AlqDashboardResumen?> GetAlqResumenDashboardAsync()
        => await GetAsync<AlqDashboardResumen>("/api/alquileres/reservas/resumen-dashboard");

    public async Task<(byte[]? bytes, string? error)> GetAlqReservaPdfAsync(int id)
    {
        var (bytes, _, error) = await GetAlqReservaPdfConNombreAsync(id);
        return (bytes, error);
    }

    /// <summary>2026-08-24: igual que GetAlqReservaPdfAsync pero devuelve tambien el nombre de archivo
    /// que arma la API (cliente - fecha del evento - direccion), para que el navegador lo baje asi.</summary>
    public async Task<(byte[]? bytes, string? filename, string? error)> GetAlqReservaPdfConNombreAsync(int id)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.GetAsync($"/api/alquileres/reservas/{id}/pdf");
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return (null, null, "Sesión expirada"); }
        if (resp.IsSuccessStatusCode)
        {
            string? fname = null;
            try
            {
                var cd = resp.Content.Headers.ContentDisposition;
                fname = cd?.FileNameStar ?? cd?.FileName;
                if (!string.IsNullOrWhiteSpace(fname)) fname = fname!.Trim('"');
            }
            catch { }
            return (await resp.Content.ReadAsByteArrayAsync(), fname, null);
        }
        return (null, null, $"Error {(int)resp.StatusCode}");
    }

    /// <summary>2026-07-04: PDF de la FACTURA AFIP (sobria, con CAE) de una reserva facturada.</summary>
    public async Task<(byte[]? bytes, string? error)> GetAlqFacturaPdfAsync(int id)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.GetAsync($"/api/alquileres/reservas/{id}/factura-pdf");
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return (null, "Sesión expirada"); }
        if (resp.IsSuccessStatusCode) return (await resp.Content.ReadAsByteArrayAsync(), null);
        try { var err = await resp.Content.ReadFromJsonAsync<ErrorResp>(); return (null, err?.Error ?? $"Error {(int)resp.StatusCode}"); }
        catch { return (null, $"Error {(int)resp.StatusCode}"); }
    }

    /// <summary>2026-08-27: PDF de la NOTA DE CREDITO de una reserva.</summary>
    public async Task<(byte[]? bytes, string? error)> GetAlqNotaCreditoPdfAsync(int id)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.GetAsync($"/api/alquileres/reservas/{id}/nota-credito-pdf");
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return (null, "Sesión expirada"); }
        if (resp.IsSuccessStatusCode) return (await resp.Content.ReadAsByteArrayAsync(), null);
        try { var err = await resp.Content.ReadFromJsonAsync<ErrorResp>(); return (null, err?.Error ?? $"Error {(int)resp.StatusCode}"); }
        catch { return (null, $"Error {(int)resp.StatusCode}"); }
    }

    // ===== Alquileres: Repartidor / Cobranzas pendientes (2026-06-26) =====
    /// <summary>URL (relativa) del PNG del QR de la reserva, para usar directo en un &lt;img src&gt;.</summary>
    public string AlqReservaQrUrl(int reservaId) => $"/api/alquileres/reservas/{reservaId}/qr";

    public async Task<List<AlqCobranzaPendienteDto>?> GetAlqCobranzasPendientesAsync(string? estado = null, int? repartidorId = null)
    {
        var qs = new List<string>();
        if (!string.IsNullOrWhiteSpace(estado)) qs.Add($"estado={estado}");
        if (repartidorId.HasValue) qs.Add($"repartidorId={repartidorId}");
        var url = "/api/alquileres/cobranzas-pendientes" + (qs.Count > 0 ? "?" + string.Join("&", qs) : "");
        return await GetAsync<List<AlqCobranzaPendienteDto>>(url);
    }

    public async Task<int> GetCountAlqCobranzasPendientesAsync()
    {
        var r = await GetAsync<CountResultDto>("/api/alquileres/cobranzas-pendientes/count-pendientes");
        return r?.Count ?? 0;
    }

    /// <summary>Anula un cobro de alquiler ya aprobado (pide clave). Devuelve (ok, error).</summary>
    public async Task<(bool ok, string? error)> AnularAlqCobranzaAsync(int id, string password, string? operador)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync($"/api/alquileres/cobranzas-pendientes/{id}/anular", new { password, operador });
        if (resp.IsSuccessStatusCode) return (true, null);
        try { var e = await resp.Content.ReadFromJsonAsync<ErrorResp>(); return (false, e?.Error ?? "No se pudo anular"); }
        catch { return (false, "No se pudo anular"); }
    }

    public async Task<bool> RechazarAlqCobranzaAsync(int id, string? motivo, string? operador)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync($"/api/alquileres/cobranzas-pendientes/{id}/rechazar", new { motivo, operador });
        return resp.IsSuccessStatusCode;
    }

    /// <summary>2026-09-14: un cobro de alquiler puntual, para precargar la Nueva cobranza de Tesorería.</summary>
    public async Task<AlqCobranzaPendienteDto?> GetAlqCobranzaPendienteAsync(int id)
        => await GetAsync<AlqCobranzaPendienteDto>($"/api/alquileres/cobranzas-pendientes/{id}");

    /// <summary>2026-09-14: se procesó en Tesorería → queda aprobada atada a esa cobranza.</summary>
    // 2026-09-26: redirigidas cargadas por WhatsApp ("redi") → bolsita
    public async Task<int> GetCountRediPendientesAsync()
        => (await GetAsync<CountResultDto>("/api/cafe/redirigidas-pendientes/count-pendientes"))?.Count ?? 0;
    public async Task<List<RediPendienteDto>> GetRediPendientesAsync(string estado)
        => await GetAsync<List<RediPendienteDto>>($"/api/cafe/redirigidas-pendientes?estado={Uri.EscapeDataString(estado)}") ?? new();
    public async Task<RediPendienteDto?> GetRediPendienteAsync(int id)
        => await GetAsync<RediPendienteDto>($"/api/cafe/redirigidas-pendientes/{id}");
    public async Task<bool> VincularRediPendienteAsync(int id, int cobranzaId, string? operador)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync($"/api/cafe/redirigidas-pendientes/{id}/vincular", new { CobranzaId = cobranzaId, Operador = operador });
        return resp.IsSuccessStatusCode;
    }
    public async Task<bool> RechazarRediPendienteAsync(int id, string? motivo, string? operador)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync($"/api/cafe/redirigidas-pendientes/{id}/rechazar", new { motivo, operador });
        return resp.IsSuccessStatusCode;
    }
    public async Task<bool> RestaurarRediPendienteAsync(int id)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync($"/api/cafe/redirigidas-pendientes/{id}/restaurar", new { });
        return resp.IsSuccessStatusCode;
    }

    public async Task<bool> VincularAlqCobranzaPendienteAsync(int pendienteId, int cobranzaId, string? operador = null)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync($"/api/alquileres/cobranzas-pendientes/{pendienteId}/vincular",
            new { CobranzaId = cobranzaId, Operador = operador });
        return resp.IsSuccessStatusCode;
    }

    /// <summary>Devuelve una cobranza de alquiler RECHAZADA a PENDIENTE (se rechazó por error).</summary>
    public async Task<bool> RestaurarAlqCobranzaAsync(int id, string? operador)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync($"/api/alquileres/cobranzas-pendientes/{id}/restaurar", new { operador });
        return resp.IsSuccessStatusCode;
    }

    /// <summary>15/12/2026: quién tuvo el alquiler y de quién pasó a quién.</summary>
    public async Task<List<AlqRepartoHistorialDto>?> GetRepartoHistorialAlqAsync(int reservaId)
        => await GetAsync<List<AlqRepartoHistorialDto>>($"/api/alquileres/reservas/{reservaId}/reparto-historial");

    public record AlqRepartoHistorialDto(DateTime Cuando, string? Quien, string? Desde, string Texto);

    /// <summary>Asigna una reserva a un repartidor desde el panel admin (o la deja sin asignar si es null).</summary>
    public async Task<bool> AsignarRepartoAlqAsync(int reservaId, int? nuevoRepartidorId)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync($"/api/alquileres/reservas/{reservaId}/asignar-reparto", new { nuevoRepartidorId });
        return resp.IsSuccessStatusCode;
    }

    /// <summary>18/11/2026: "Volvió todo" (todo=true) o "Volvió parte…" (cuántas volvieron de cada renglón).</summary>
    public async Task<(bool ok, string? error)> DevolucionAlqAsync(int reservaId, bool todo, List<(int itemId, int devuelto)>? items = null)
    {
        await SetAuthHeaderAsync();
        var body = new { todo, items = items?.Select(x => new { itemId = x.itemId, devuelto = x.devuelto }).ToList() };
        var resp = await _http.PostAsJsonAsync($"/api/alquileres/reservas/{reservaId}/devolucion", body);
        if (resp.IsSuccessStatusCode) return (true, null);
        var txt = await resp.Content.ReadAsStringAsync();
        return (false, string.IsNullOrWhiteSpace(txt) ? $"Error {(int)resp.StatusCode}" : txt);
    }

    /// <summary>Deshace la entrega o el retiro marcado por un repartidor (tipo = "entrega" | "retiro").</summary>
    public async Task<bool> LimpiarRepartoAlqAsync(int reservaId, string tipo)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync($"/api/alquileres/reservas/{reservaId}/limpiar-reparto", new { tipo });
        return resp.IsSuccessStatusCode;
    }

    // --- Avisos / novedades (globito de bienvenida) ---
    public async Task<bool> GetWelcomeNoticeAsync()
    {
        try
        {
            var r = await GetAsync<WelcomeNoticeStatus>("/api/notices/welcome");
            return r?.Show ?? false;
        }
        catch { return false; }
    }

    public async Task<bool> DismissWelcomeNoticeAsync()
    {
        try
        {
            await SetAuthHeaderAsync();
            var resp = await _http.PostAsync("/api/notices/welcome/dismiss", null);
            return resp.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    public record WelcomeNoticeStatus(bool Show);

    // --- Nominas: Empleados ---
    public async Task<List<NomEmpleadoDto>?> GetNomEmpleadosAsync()
        => await GetAsync<List<NomEmpleadoDto>>("/api/nominas/empleados");

    public async Task<NomEmpleadoDto?> CreateNomEmpleadoAsync(CreateNomEmpleadoRequest request)
        => await PostAsync<NomEmpleadoDto>("/api/nominas/empleados", request);

    public async Task<NomEmpleadoDto?> UpdateNomEmpleadoAsync(int id, UpdateNomEmpleadoRequest request)
        => await PutAsync<NomEmpleadoDto>($"/api/nominas/empleados/{id}", request);

    public async Task<bool> DeleteNomEmpleadoAsync(int id)
        => await DeleteAsync($"/api/nominas/empleados/{id}");

    // --- 2026-07-31: Nominas: documentación personal adjunta por empleado ---
    // 2026-11-02: almanaque de vacaciones (Empleados -> Vacaciones).
    public record VacacionDto(int Id, int EmpleadoId, DateTime Desde, DateTime Hasta, int Periodo, string Estado, string? Nota);
    public record EmpleadoVacDto(int Id, string Nombre, string? Puesto, DateTime FechaIngreso);
    public record FeriadoVacDto(DateTime Fecha, string Descripcion);
    public record VacacionesDatosDto(DateTime Hoy, List<EmpleadoVacDto> Empleados, List<VacacionDto> Vacaciones, List<FeriadoVacDto> Feriados);
    public record GuardarVacacionRequest(int EmpleadoId, DateTime Desde, DateTime Hasta, int Periodo, string? Estado, string? Nota);

    public async Task<VacacionesDatosDto?> GetVacacionesAsync(int anio)
        => await GetAsync<VacacionesDatosDto>($"/api/nominas/vacaciones?anio={anio}");

    public async Task<VacacionDto?> CrearVacacionAsync(GuardarVacacionRequest req)
        => await PostAsync<VacacionDto>("/api/nominas/vacaciones", req);

    public async Task<VacacionDto?> ActualizarVacacionAsync(int id, GuardarVacacionRequest req)
        => await PutAsync<VacacionDto>($"/api/nominas/vacaciones/{id}", req);

    public async Task<bool> BorrarVacacionAsync(int id)
        => await DeleteAsync($"/api/nominas/vacaciones/{id}");

    public async Task<List<NomEmpleadoArchivoDto>?> GetEmpleadoArchivosAsync(int empId)
        => await GetAsync<List<NomEmpleadoArchivoDto>>($"/api/nominas/empleados/{empId}/archivos");

    public async Task<(NomEmpleadoArchivoDto? archivo, string? error)> UploadEmpleadoArchivoAsync(int empId, string fileName, string contentType, string base64)
    {
        await SetAuthHeaderAsync();
        var body = new { FileName = fileName, ContentType = contentType, Base64 = base64 };
        var resp = await _http.PostAsJsonAsync($"/api/nominas/empleados/{empId}/archivos", body);
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return (null, "Sesión expirada"); }
        var content = await resp.Content.ReadAsStringAsync();
        if (resp.IsSuccessStatusCode)
        {
            try
            {
                return (System.Text.Json.JsonSerializer.Deserialize<NomEmpleadoArchivoDto>(content,
                    new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true }), null);
            }
            catch { return (null, "No se pudo leer la respuesta"); }
        }
        try { using var doc = System.Text.Json.JsonDocument.Parse(content); if (doc.RootElement.TryGetProperty("error", out var err)) return (null, err.GetString()); }
        catch { }
        return (null, "No se pudo subir el archivo");
    }

    public async Task<byte[]?> DownloadEmpleadoArchivoAsync(int empId, int archivoId)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.GetAsync($"/api/nominas/empleados/{empId}/archivos/{archivoId}/download");
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return null; }
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadAsByteArrayAsync();
    }

    public async Task<bool> DeleteEmpleadoArchivoAsync(int empId, int archivoId)
        => await DeleteAsync($"/api/nominas/empleados/{empId}/archivos/{archivoId}");

    // --- Nominas: Liquidaciones ---
    public async Task<List<NomLiquidacionDto>?> GetNomLiquidacionesAsync(int? anio = null, int? mes = null, string? estado = null)
    {
        var qs = new List<string>();
        if (anio.HasValue) qs.Add($"anio={anio.Value}");
        if (mes.HasValue) qs.Add($"mes={mes.Value}");
        if (!string.IsNullOrWhiteSpace(estado)) qs.Add($"estado={Uri.EscapeDataString(estado)}");
        var url = "/api/nominas/liquidaciones" + (qs.Count > 0 ? "?" + string.Join("&", qs) : "");
        return await GetAsync<List<NomLiquidacionDto>>(url);
    }

    public async Task<NomLiquidacionDto?> GetNomLiquidacionAsync(int id)
        => await GetAsync<NomLiquidacionDto>($"/api/nominas/liquidaciones/{id}");

    public async Task<NomLiquidacionDto?> CreateNomLiquidacionAsync(CreateNomLiquidacionRequest request)
        => await PostAsync<NomLiquidacionDto>("/api/nominas/liquidaciones", request);

    public async Task<NomLiquidacionDto?> UpdateNomLiquidacionAsync(int id, UpdateNomLiquidacionRequest request)
        => await PutAsync<NomLiquidacionDto>($"/api/nominas/liquidaciones/{id}", request);

    public async Task<bool> DeleteNomLiquidacionAsync(int id)
        => await DeleteAsync($"/api/nominas/liquidaciones/{id}");

    public async Task<NomLiquidacionDto?> AddNomPagoAsync(CreateNomPagoRequest request)
        => await PostAsync<NomLiquidacionDto>("/api/nominas/pagos", request);

    public async Task<bool> DeleteNomPagoAsync(int id)
        => await DeleteAsync($"/api/nominas/pagos/{id}");

    // 2026-11-11: módulos aparte (Horas extras, Comisiones, Feriados, Aguinaldo, Plus)
    public async Task<NomExtrasModuloDto?> GetNomExtrasAsync(string tipo, int anio, int mes)
        => await GetAsync<NomExtrasModuloDto>($"/api/nominas/extras/{tipo}?anio={anio}&mes={mes}");
    public async Task<List<NomExtraDto>?> GetNomExtrasListaAsync(int anio, int mes)
        => await GetAsync<List<NomExtraDto>>($"/api/nominas/extras-lista?anio={anio}&mes={mes}");
    public async Task CrearNomExtraAsync(object req) => await PostAsync<object>("/api/nominas/extras", req);
    // 2026-11-16: Sueldos centralizado (empleado → conceptos), fechas de pago del sueldo y próximos pagos.
    public async Task<List<SueldoMesEmpleadoDto>?> GetSueldosMesAsync(int anio, int mes)
        => await GetAsync<List<SueldoMesEmpleadoDto>>($"/api/nominas/sueldos-mes?anio={anio}&mes={mes}");
    public async Task<List<PendienteAnteriorDto>?> GetPendientesAnterioresAsync(int anio, int mes)
        => await GetAsync<List<PendienteAnteriorDto>>($"/api/nominas/pendientes-anteriores?anio={anio}&mes={mes}");
    public async Task<List<SueldoFechaDto>?> GetSueldoFechasAsync(int liqId)
        => await GetAsync<List<SueldoFechaDto>>($"/api/nominas/liquidaciones/{liqId}/sueldo-fechas");
    public async Task<List<SueldoFechaDto>?> AgregarSueldoFechaAsync(int liqId, string fechaStr, decimal monto)
        => await PostAsync<List<SueldoFechaDto>>($"/api/nominas/liquidaciones/{liqId}/sueldo-fechas", new { FechaStr = fechaStr, Monto = monto });
    public async Task<List<SueldoFechaDto>?> BorrarSueldoFechaAsync(int id)
        => await DeleteWithBodyAsync<List<SueldoFechaDto>>($"/api/nominas/sueldo-fechas/{id}");
    public async Task<List<ProximoPagoDto>?> GetProximosPagosAsync(int dias = 7)
        => await GetAsync<List<ProximoPagoDto>>($"/api/nominas/proximos-pagos?dias={dias}");
    /// <summary>2026-11-16: igual que CrearNomExtraAsync pero devuelve el id (para pagarlo enseguida desde "Nuevo pago").</summary>
    public async Task<NomExtraCreadoDto?> CrearNomExtraConIdAsync(object req) => await PostAsync<NomExtraCreadoDto>("/api/nominas/extras", req);
    public async Task EditarNomExtraAsync(int id, object req) => await PutAsync<object>($"/api/nominas/extras/{id}", req);
    public async Task BorrarNomExtraAsync(int id) => await DeleteWithBodyAsync<object>($"/api/nominas/extras/{id}");
    public async Task PagarNomExtraAsync(int id, object req) => await PostAsync<object>($"/api/nominas/extras/{id}/pagar", req);
    /// <summary>30/11/2026: igual que PagarNomExtraAsync pero devuelve el Id del pago creado (para colgarle el comprobante).</summary>
    public record PagoExtraResultDto(bool Ok, int PagoId, int LiquidacionId);
    public async Task<PagoExtraResultDto?> PagarNomExtraConIdAsync(int id, object req) => await PostAsync<PagoExtraResultDto>($"/api/nominas/extras/{id}/pagar", req);
    // 19/12/2026: pagos repartidos entre conceptos, descuentos y plata a cuenta.
    public async Task<DeudasEmpleadoDto?> GetDeudasEmpleadoAsync(int empleadoId) => await GetAsync<DeudasEmpleadoDto>($"/api/nominas/empleados/{empleadoId}/deudas");
    public async Task<PagoExtraResultDto?> PagoRepartidoAsync(object req) => await PostAsync<PagoExtraResultDto>("/api/nominas/pagos/repartido", req);
    public async Task UsarACuentaAsync(int empleadoId, int anio, int mes) => await PostAsync<object>("/api/nominas/a-cuenta/usar", new { EmpleadoId = empleadoId, Anio = anio, Mes = mes });
    public async Task BorrarACuentaAsync(int id) => await DeleteWithBodyAsync<object>($"/api/nominas/a-cuenta/{id}");
    public async Task CrearNomFeriadoAsync(object req) => await PostAsync<object>("/api/nominas/feriados", req);
    public async Task BorrarNomFeriadoAsync(int id) => await DeleteWithBodyAsync<object>($"/api/nominas/feriados/{id}");

    /// <summary>Trae los datos del panel '¿Cuanto debo pagar?' — empleados con saldo,
    /// agrupados con sus liquidaciones pendientes y conceptos.</summary>
    public async Task<DashboardDeudasDto?> GetNomDashboardDeudasAsync()
        => await GetAsync<DashboardDeudasDto>("/api/nominas/dashboard/deudas");

    /// <summary>Devuelve (y crea si no existe) el token publico del panel.</summary>
    public async Task<string?> GetNomPanelPublicTokenAsync()
    {
        await SetAuthHeaderAsync();
        var resp = await _http.GetAsync("/api/nominas/dashboard/public-token");
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return null; }
        if (!resp.IsSuccessStatusCode) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            if (doc.RootElement.TryGetProperty("token", out var t)) return t.GetString();
        }
        catch { }
        return null;
    }

    /// <summary>Regenera el token publico del panel (invalida el anterior).</summary>
    public async Task<string?> RegenerateNomPanelPublicTokenAsync()
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsync("/api/nominas/dashboard/public-token/regenerate", null);
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return null; }
        if (!resp.IsSuccessStatusCode) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            if (doc.RootElement.TryGetProperty("token", out var t)) return t.GetString();
        }
        catch { }
        return null;
    }

    /// <summary>Version PUBLICA (sin login) del dashboard de deudas. Token en la URL.</summary>
    public async Task<DashboardDeudasDto?> GetNomDashboardDeudasPublicAsync(string token)
    {
        var resp = await _http.GetAsync($"/api/nominas/dashboard/publica/{Uri.EscapeDataString(token)}/deudas");
        if (!resp.IsSuccessStatusCode) return null;
        try { return await resp.Content.ReadFromJsonAsync<DashboardDeudasDto>(); }
        catch { return null; }
    }

    /// <summary>Version PUBLICA (sin login) de pagar — token en URL + clave global en body.</summary>
    public async Task<(bool ok, string? error)> NomDashboardPagarPublicAsync(string token, DashboardPagarRequest req)
    {
        var resp = await _http.PostAsJsonAsync($"/api/nominas/dashboard/publica/{Uri.EscapeDataString(token)}/pagar", req);
        if (resp.IsSuccessStatusCode) return (true, null);
        var content = await resp.Content.ReadAsStringAsync();
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(content);
            if (doc.RootElement.TryGetProperty("error", out var err)) return (false, err.GetString());
        }
        catch { }
        return (false, content);
    }

    /// <summary>Registra un pago desde el panel — siempre requiere operador + clave.</summary>
    public async Task<(bool ok, string? error)> NomDashboardPagarAsync(DashboardPagarRequest req)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync("/api/nominas/dashboard/pagar", req);
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return (false, "Sesión expirada"); }
        if (resp.IsSuccessStatusCode) return (true, null);
        var content = await resp.Content.ReadAsStringAsync();
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(content);
            if (doc.RootElement.TryGetProperty("error", out var err)) return (false, err.GetString());
        }
        catch { }
        return (false, content);
    }

    /// <summary>Descarga un Excel multi-hoja con resumen, pendientes, pagos detallados, por empleado y por mes.
    /// Filtros: rango de meses YYYYMM + ids de empleados (vacio = todos) + soloPendientes.</summary>
    public async Task<byte[]?> ExportNomLiquidacionesExcelAsync(int? desdeYYYYMM, int? hastaYYYYMM, List<int>? empleadoIds, bool soloPendientes)
    {
        await SetAuthHeaderAsync();
        var body = new { DesdeYYYYMM = desdeYYYYMM, HastaYYYYMM = hastaYYYYMM, EmpleadoIds = empleadoIds, SoloPendientes = soloPendientes };
        var resp = await _http.PostAsJsonAsync("/api/nominas/liquidaciones/export", body);
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return null; }
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadAsByteArrayAsync();
    }

    /// <summary>Edita un pago de liquidacion. Requiere operador + clave (los mismos que
    /// para borrar comprobantes del modulo Cafe).</summary>
    public async Task<(NomLiquidacionDto? liq, string? error)> UpdateNomPagoAsync(int id, UpdateNomPagoRequest req)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PutAsJsonAsync($"/api/nominas/pagos/{id}", req);
        if (resp.StatusCode == HttpStatusCode.Unauthorized)
        {
            await HandleUnauthorizedAsync();
            return (null, "Sesión expirada");
        }
        var content = await resp.Content.ReadAsStringAsync();
        if (resp.IsSuccessStatusCode)
        {
            try
            {
                return (System.Text.Json.JsonSerializer.Deserialize<NomLiquidacionDto>(content,
                    new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true }), null);
            }
            catch { return (null, "No se pudo leer la respuesta"); }
        }
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(content);
            if (doc.RootElement.TryGetProperty("error", out var err)) return (null, err.GetString());
        }
        catch { }
        return (null, content);
    }

    public async Task<NomResumenMensualDto?> GetNomResumenAsync(int anio, int mes)
        => await GetAsync<NomResumenMensualDto>($"/api/nominas/resumen?anio={anio}&mes={mes}");

    // --- 2026-07-01: Nominas: archivos adjuntos (recibos / nóminas) por liquidación ---
    public async Task<List<NomNominaArchivoDto>?> GetNominaArchivosAsync(int liqId)
        => await GetAsync<List<NomNominaArchivoDto>>($"/api/nominas/liquidaciones/{liqId}/archivos");

    public async Task<(NomNominaArchivoDto? archivo, string? error)> UploadNominaArchivoAsync(int liqId, string fileName, string contentType, string base64,
        string? tipo = null, int? pagoId = null)
    {
        await SetAuthHeaderAsync();
        var body = new { FileName = fileName, ContentType = contentType, Base64 = base64, Tipo = tipo, PagoId = pagoId };
        var resp = await _http.PostAsJsonAsync($"/api/nominas/liquidaciones/{liqId}/archivos", body);
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return (null, "Sesión expirada"); }
        var content = await resp.Content.ReadAsStringAsync();
        if (resp.IsSuccessStatusCode)
        {
            try
            {
                return (System.Text.Json.JsonSerializer.Deserialize<NomNominaArchivoDto>(content,
                    new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true }), null);
            }
            catch { return (null, "No se pudo leer la respuesta"); }
        }
        try { using var doc = System.Text.Json.JsonDocument.Parse(content); if (doc.RootElement.TryGetProperty("error", out var err)) return (null, err.GetString()); }
        catch { }
        return (null, "No se pudo subir el archivo");
    }

    public async Task<byte[]?> DownloadNominaArchivoAsync(int liqId, int archivoId)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.GetAsync($"/api/nominas/liquidaciones/{liqId}/archivos/{archivoId}/download");
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return null; }
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadAsByteArrayAsync();
    }

    public async Task<bool> DeleteNominaArchivoAsync(int liqId, int archivoId)
        => await DeleteAsync($"/api/nominas/liquidaciones/{liqId}/archivos/{archivoId}");

    // ════════════════════════════════════════════════════════════
    // BÓVEDA DE CONTRASEÑAS
    // ════════════════════════════════════════════════════════════
    // El token de la bóveda viaja en el header X-Vault-Token (NO la cookie de auth).
    // Si el server contesta 401 en estos endpoints significa "bóveda bloqueada"
    // (clave maestra incorrecta o auto-lock), no que el JWT de login expiró.
    public class VaultLockedException : Exception { public VaultLockedException(string msg) : base(msg) { } }

    private async Task<T?> VaultRequestAsync<T>(HttpMethod method, string url, object? body, string? vaultToken)
    {
        await SetAuthHeaderAsync();
        using var req = new HttpRequestMessage(method, url);
        if (!string.IsNullOrEmpty(vaultToken)) req.Headers.Add("X-Vault-Token", vaultToken);
        if (body is not null)
        {
            req.Content = System.Net.Http.Json.JsonContent.Create(body);
        }
        var response = await _http.SendAsync(req);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            // Si el JWT de login expiró el server contestaría 401 antes de llegar al [Authorize] del vault.
            // Distinguimos: el body típicamente viene { "error": "Bóveda bloqueada" }.
            string? body2 = null;
            try { body2 = await response.Content.ReadAsStringAsync(); } catch { }
            if (body2 is not null && body2.Contains("Bóveda", StringComparison.OrdinalIgnoreCase))
                throw new VaultLockedException("Bóveda bloqueada");
            await HandleUnauthorizedAsync();
            return default;
        }
        await ThrowIfErrorAsync(response);
        if (response.Content.Headers.ContentLength == 0) return default;
        return await response.Content.ReadFromJsonAsync<T>();
    }

    public Task<VaultStatusDto?> GetVaultStatusAsync(string? token = null)
        => VaultRequestAsync<VaultStatusDto>(HttpMethod.Get, "/api/vault/status", null, token);

    public Task<VaultStatusDto?> SetupVaultAsync(VaultSetupRequest request)
        => VaultRequestAsync<VaultStatusDto>(HttpMethod.Post, "/api/vault/setup", request, null);

    public Task<VaultUnlockResponse?> UnlockVaultAsync(string password)
        => VaultRequestAsync<VaultUnlockResponse>(HttpMethod.Post, "/api/vault/unlock", new { password }, null);

    public Task LockVaultAsync(string token)
        => VaultRequestAsync<object>(HttpMethod.Post, "/api/vault/lock", null, token);

    public Task<List<VaultEntryDto>?> ListVaultEntriesAsync(string token)
        => VaultRequestAsync<List<VaultEntryDto>>(HttpMethod.Get, "/api/vault/entries", null, token);

    public Task<VaultEntryDto?> CreateVaultEntryAsync(string token, VaultUpsertEntryRequest request)
        => VaultRequestAsync<VaultEntryDto>(HttpMethod.Post, "/api/vault/entries", request, token);

    public Task<VaultEntryDto?> UpdateVaultEntryAsync(string token, int id, VaultUpsertEntryRequest request)
        => VaultRequestAsync<VaultEntryDto>(HttpMethod.Put, $"/api/vault/entries/{id}", request, token);

    public async Task<bool> DeleteVaultEntryAsync(string token, int id)
    {
        try
        {
            await VaultRequestAsync<object>(HttpMethod.Delete, $"/api/vault/entries/{id}", null, token);
            return true;
        }
        catch { return false; }
    }

    public Task ChangeVaultMasterAsync(string token, VaultChangeMasterRequest request)
        => VaultRequestAsync<object>(HttpMethod.Post, "/api/vault/change-master", request, token);

    public Task UpdateVaultSettingsAsync(string token, VaultUpdateSettingsRequest request)
        => VaultRequestAsync<object>(HttpMethod.Put, "/api/vault/settings", request, token);

    public Task<VaultGenerateResponse?> GenerateVaultPasswordAsync(string token, VaultGenerateRequest request)
        => VaultRequestAsync<VaultGenerateResponse>(HttpMethod.Post, "/api/vault/generate", request, token);

    public Task<List<string>?> ListVaultCategoriasAsync(string token)
        => VaultRequestAsync<List<string>>(HttpMethod.Get, "/api/vault/categorias", null, token);

    public async Task<byte[]?> DownloadVaultTemplateAsync()
    {
        await SetAuthHeaderAsync();
        var resp = await _http.GetAsync("/api/vault/template-excel");
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadAsByteArrayAsync();
    }

    public async Task<VaultImportResultDto?> ImportVaultExcelAsync(string token, Stream fileStream, string fileName)
    {
        await SetAuthHeaderAsync();
        using var content = new MultipartFormDataContent();
        var streamContent = new StreamContent(fileStream);
        streamContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        content.Add(streamContent, "file", fileName);

        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/vault/import-excel");
        req.Content = content;
        req.Headers.Add("X-Vault-Token", token);

        using var resp = await _http.SendAsync(req);
        if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized)
            throw new VaultLockedException("Bóveda bloqueada");
        if (!resp.IsSuccessStatusCode)
        {
            var err = await resp.Content.ReadAsStringAsync();
            throw new Exception(string.IsNullOrEmpty(err) ? $"Error {(int)resp.StatusCode}" : err);
        }
        return await resp.Content.ReadFromJsonAsync<VaultImportResultDto>();
    }

    // --- Postits ---
    public async Task<List<PostitDto>?> GetPostitsAsync(string? scope = null)
    {
        var url = "/api/postits";
        if (!string.IsNullOrWhiteSpace(scope)) url += $"?scope={Uri.EscapeDataString(scope)}";
        return await GetAsync<List<PostitDto>>(url);
    }

    public async Task<PostitDto?> CreatePostitAsync(CreatePostitRequest request)
        => await PostAsync<PostitDto>("/api/postits", request);

    public async Task<PostitDto?> UpdatePostitAsync(int id, UpdatePostitRequest request)
        => await PutAsync<PostitDto>($"/api/postits/{id}", request);

    public async Task<bool> DeletePostitAsync(int id)
        => await DeleteAsync($"/api/postits/{id}");

    // 2026-09-17: guarda el orden elegido con las flechitas ▲▼
    public async Task OrdenarPostitsAsync(OrdenarPostitsRequest request)
        => await PutAsync<object>("/api/postits/orden", request);

    // --- Visitas (recibos de visita / cambio, 2026-08-05) ---
    public async Task<List<VisitaDto>?> GetVisitasAsync(string? estado = null)
    {
        var url = "/api/visitas";
        if (!string.IsNullOrWhiteSpace(estado)) url += $"?estado={Uri.EscapeDataString(estado)}";
        return await GetAsync<List<VisitaDto>>(url);
    }

    public async Task<VisitaDto?> GetVisitaAsync(int id)
        => await GetAsync<VisitaDto>($"/api/visitas/{id}");

    public async Task<VisitaDto?> CreateVisitaAsync(CreateVisitaRequest request)
        => await PostAsync<VisitaDto>("/api/visitas", request);

    public async Task<bool> DeleteVisitaAsync(int id)
        => await DeleteAsync($"/api/visitas/{id}");

    // Preparación de pedidos (tablero de Osmar) para visitas
    public async Task<bool> MandarVisitaPreparacionAsync(int id)
    {
        try { var r = await _http.PostAsJsonAsync($"/api/visitas/{id}/mandar-preparacion", new { }); return r.IsSuccessStatusCode; }
        catch { return false; }
    }

    public async Task<List<VisitaPreparacionDto>?> GetVisitasPreparacionAsync()
        => await GetAsync<List<VisitaPreparacionDto>>("/api/visitas/preparacion");

    public async Task<List<VisitaPreparacionDto>?> GetVisitasPreparacionArmadosAsync(string rango = "hoy")
        => await GetAsync<List<VisitaPreparacionDto>>($"/api/visitas/preparacion/armados?rango={Uri.EscapeDataString(rango)}");

    public async Task<bool> MarcarVisitaArmadaAsync(int id)
    {
        try { var r = await _http.PostAsJsonAsync($"/api/visitas/{id}/preparacion/armada", new { }); return r.IsSuccessStatusCode; }
        catch { return false; }
    }

    public async Task<bool> VolverAArmarVisitaAsync(int id)
    {
        try { var r = await _http.PostAsJsonAsync($"/api/visitas/{id}/preparacion/volver", new { }); return r.IsSuccessStatusCode; }
        catch { return false; }
    }

    public async Task<bool> QuitarVisitaDePreparacionAsync(int id)
    {
        try { var r = await _http.PostAsJsonAsync($"/api/visitas/{id}/preparacion/quitar", new { }); return r.IsSuccessStatusCode; }
        catch { return false; }
    }

    /// <summary>Suma la visita al mapa de reparto como parada. Devuelve un mensaje para mostrar.</summary>
    public async Task<(bool ok, string? mensaje)> SumarVisitaAlMapaAsync(int id)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync($"/api/visitas/{id}/sumar-al-mapa", new { });
            var txt = await resp.Content.ReadAsStringAsync();
            string? msg = null;
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(txt);
                if (doc.RootElement.TryGetProperty("mensaje", out var m)) msg = m.GetString();
                else if (doc.RootElement.TryGetProperty("error", out var e)) msg = e.GetString();
            }
            catch { }
            return (resp.IsSuccessStatusCode, msg);
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    /// <summary>Envía el recibo de la visita al cliente por WhatsApp API desde la línea elegida.</summary>
    public async Task<(bool ok, string? error)> EnviarVisitaWhatsAppAsync(int id, string? numero, string? lineaPhoneId)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync($"/api/visitas/{id}/enviar-whatsapp",
                new { Numero = numero, LineaPhoneId = lineaPhoneId });
            if (resp.IsSuccessStatusCode) return (true, null);
            string err = "Error enviando";
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err;
            }
            catch { }
            return (false, err);
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    // --- Chat interno entre usuarios (2026-07-02) ---
    public async Task<ChatConversacionesDto?> GetChatConversacionesAsync()
        => await GetAsync<ChatConversacionesDto>("/api/chat/conversaciones");

    public async Task<List<ChatMensajeDto>?> GetChatMensajesAsync(string con)
        => await GetAsync<List<ChatMensajeDto>>($"/api/chat/mensajes?con={Uri.EscapeDataString(con)}");

    public async Task<ChatMensajeDto?> EnviarChatAsync(EnviarChatRequest request)
        => await PostAsync<ChatMensajeDto>("/api/chat/enviar", request);

    /// <summary>2026-07-06: enviar un mensaje con adjunto (foto/archivo/audio) por multipart.</summary>
    public async Task<ChatMensajeDto?> EnviarChatAdjuntoAsync(int? paraUserId, string? cuerpo, string? firma,
        Stream fileStream, string fileName, string contentType)
    {
        await SetAuthHeaderAsync();
        using var content = new MultipartFormDataContent();
        var sc = new StreamContent(fileStream);
        if (!string.IsNullOrEmpty(contentType))
            sc.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
        content.Add(sc, "archivo", string.IsNullOrEmpty(fileName) ? "adjunto" : fileName);
        if (paraUserId.HasValue) content.Add(new StringContent(paraUserId.Value.ToString()), "paraUserId");
        if (!string.IsNullOrWhiteSpace(cuerpo)) content.Add(new StringContent(cuerpo), "cuerpo");
        if (!string.IsNullOrWhiteSpace(firma)) content.Add(new StringContent(firma), "firma");
        var resp = await _http.PostAsync("/api/chat/enviar-adjunto", content);
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadFromJsonAsync<ChatMensajeDto>();
    }

    public async Task<ChatNoLeidosDto?> GetChatNoLeidosAsync()
        => await GetAsync<ChatNoLeidosDto>("/api/chat/no-leidos");

    // --- Visibilidad granular del sidebar por rol (2026-05-28) ---
    public async Task<Dictionary<string, List<string>>?> GetMenuVisibilityAsync()
        => await GetAsync<Dictionary<string, List<string>>>("/api/menu-visibility");

    public async Task<bool> SetMenuVisibilityAsync(string role, string key, bool enabled)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync("/api/menu-visibility/set", new { role, key, enabled });
        return resp.IsSuccessStatusCode;
    }

    /// <summary>Verifica si la password coincide con la del usuario logueado. Usado para
    /// proteger acciones sensibles (ej: activar modo edición del sidebar).</summary>
    public async Task<bool> VerifyMyPasswordAsync(string password)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync("/api/auth/verify-password", new { password });
        if (!resp.IsSuccessStatusCode) return false;
        var data = await resp.Content.ReadFromJsonAsync<VerifyPasswordResponse>();
        return data?.ok ?? false;
    }
    private record VerifyPasswordResponse(bool ok);

    // --- Asistente ---
    public async Task<AssistantChatResponse?> AssistantChatAsync(List<AssistantChatMessage> messages)
        => await PostAsync<AssistantChatResponse>("/api/assistant/chat", new AssistantChatRequest { Messages = messages });

    // --- Cafe: Saldos migracion (saldos del sistema viejo a matchear con clientes) ---
    public async Task<List<CafeSaldoMigracionDto>?> GetCafeSaldosMigracionAsync(string? estado = null, string? q = null)
    {
        var qs = new List<string>();
        if (!string.IsNullOrEmpty(estado)) qs.Add($"estado={Uri.EscapeDataString(estado)}");
        if (!string.IsNullOrEmpty(q)) qs.Add($"q={Uri.EscapeDataString(q)}");
        var url = "/api/cafe/saldos-migracion" + (qs.Count > 0 ? "?" + string.Join("&", qs) : "");
        return await GetAsync<List<CafeSaldoMigracionDto>>(url);
    }
    public async Task<CafeSaldosMigracionStatsDto?> GetCafeSaldosMigracionStatsAsync()
        => await GetAsync<CafeSaldosMigracionStatsDto>("/api/cafe/saldos-migracion/stats");
    public async Task<object?> ImportarSaldosMigracionAsync(List<CafeSaldoMigracionImportItem> items, bool reemplazarPendientes)
        => await PostAsync<object>("/api/cafe/saldos-migracion/import", new { items, reemplazarPendientes });
    public async Task<CafeSaldoMigracionAsociarResultDto?> AsociarSaldoMigracionAsync(int id, int clienteId, DateTime? fechaVenta, string? notas)
        => await PostAsync<CafeSaldoMigracionAsociarResultDto>($"/api/cafe/saldos-migracion/{id}/asociar", new { clienteId, fechaVenta, notasInternas = notas });
    public async Task<bool> IgnorarSaldoMigracionAsync(int id, string? notas)
        => await PostAsync<object>($"/api/cafe/saldos-migracion/{id}/ignorar", new { notas }) is not null;
    public async Task<bool> ReactivarSaldoMigracionAsync(int id)
        => await PostAsync<object>($"/api/cafe/saldos-migracion/{id}/reactivar", new { }) is not null;
    public async Task<List<CafeSaldoMigracionSugerenciaDto>?> GetSaldoMigracionSugerenciasAsync(int id)
        => await GetAsync<List<CafeSaldoMigracionSugerenciaDto>>($"/api/cafe/saldos-migracion/{id}/sugerencias");
    public async Task<bool> DeleteSaldoMigracionAsync(int id)
        => await DeleteAsync($"/api/cafe/saldos-migracion/{id}");

    // --- Cafe: Comodatos / Máquinas (comodato + financiada) ---
    public async Task<List<CafeComodatoDto>?> GetCafeComodatosAsync(string? modalidad = null, string? estado = null, int? clienteId = null, string? q = null)
    {
        var qs = new List<string>();
        if (!string.IsNullOrEmpty(modalidad)) qs.Add($"modalidad={Uri.EscapeDataString(modalidad)}");
        if (!string.IsNullOrEmpty(estado)) qs.Add($"estado={Uri.EscapeDataString(estado)}");
        if (clienteId.HasValue) qs.Add($"clienteId={clienteId}");
        if (!string.IsNullOrEmpty(q)) qs.Add($"q={Uri.EscapeDataString(q)}");
        var url = "/api/cafe/comodatos" + (qs.Count > 0 ? "?" + string.Join("&", qs) : "");
        return await GetAsync<List<CafeComodatoDto>>(url);
    }
    /// <summary>2026-10-06: resumen liviano de máquinas en clientes (todas, o de un cliente).</summary>
    public async Task<List<MaquinaResumenDto>?> GetMaquinasResumenAsync(int? clienteId = null)
        => await GetAsync<List<MaquinaResumenDto>>("/api/cafe/maquinas-resumen" + (clienteId.HasValue ? $"?clienteId={clienteId}" : ""));
    public async Task<CafeComodatoDetalleDto?> GetCafeComodatoDetalleAsync(int id)
        => await GetAsync<CafeComodatoDetalleDto>($"/api/cafe/comodatos/{id}");
    public async Task<CafeComodatosStatsDto?> GetCafeComodatosStatsAsync()
        => await GetAsync<CafeComodatosStatsDto>("/api/cafe/comodatos/stats");
    public async Task<CafeComodatoDto?> CreateCafeComodatoAsync(CafeComodatoCreateRequest req)
        => await PostAsync<CafeComodatoDto>("/api/cafe/comodatos", req);
    public async Task<CafeComodatoDto?> UpdateCafeComodatoAsync(int id, CafeComodatoUpdateRequest req)
        => await PutAsync<CafeComodatoDto>($"/api/cafe/comodatos/{id}", req);
    public async Task<bool> DeleteCafeComodatoAsync(int id)
        => await DeleteAsync($"/api/cafe/comodatos/{id}");
    public async Task<object?> RegistrarPagoComodatoAsync(int id, CafeComodatoPagoRequest req)
        => await PostAsync<object>($"/api/cafe/comodatos/{id}/pagos", req);
    public async Task<bool> AnularPagoComodatoAsync(int id, int pagoId)
        => await DeleteAsync($"/api/cafe/comodatos/{id}/pagos/{pagoId}");
    // 30/10/2026: "Cargar varias" — borrador de renglones + guardar los completos.
    public async Task<List<CafeComodatoCargaFila>?> GetCafeComodatosCargaVariasAsync()
        => await GetAsync<List<CafeComodatoCargaFila>>("/api/cafe/comodatos/carga-varias");
    public async Task GuardarBorradorCafeComodatosCargaVariasAsync(List<CafeComodatoCargaFila> filas)
        => await PutAsync<object>("/api/cafe/comodatos/carga-varias", filas);
    public async Task<CafeComodatoCargaResultado?> GuardarCafeComodatosCargaVariasAsync(List<CafeComodatoCargaFila> filas)
        => await PostAsync<CafeComodatoCargaResultado>("/api/cafe/comodatos/carga-varias/guardar", filas);

    /// <summary>Descarga el PDF del comprobante de Comodato / Financiación para que firme el cliente.</summary>
    public async Task<(byte[]? bytes, string? error)> GetCafeComodatoComprobantePdfAsync(int id)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.GetAsync($"/api/cafe/comodatos/{id}/comprobante.pdf");
        if (resp.StatusCode == HttpStatusCode.Unauthorized)
        {
            await HandleUnauthorizedAsync();
            return (null, "Sesión expirada");
        }
        if (resp.IsSuccessStatusCode)
            return (await resp.Content.ReadAsByteArrayAsync(), null);
        return (null, $"Error {resp.StatusCode}");
    }

    // --- Cafe: Clientes ---
    public async Task<List<CafeClienteDto>?> GetCafeClientesAsync()
        => await GetAsync<List<CafeClienteDto>>("/api/cafe/clientes");

    // 2026-10-08: alta / edición / unificar / borrar cliente avisan a las OTRAS pestañas abiertas
    // (Nueva Venta, Reservas, Cobranzas...) para que refresquen su lista. Ver Shared/ClientesSync.razor.
    private async Task<T> AvisarClientesSi<T>(T r) where T : class?
    {
        if (r is not null) await Web.Shared.ClientesSync.AvisarAsync(_js);
        return r;
    }

    /// <summary>16/12/2026: si ya hay una ficha con ese teléfono, CUIT o nombre, pregunta antes de crear otra.
    /// Si eligen usar la que está, la devuelve con YaExistia = true (no se crea ni se toca nada).</summary>
    public async Task<CafeClienteDto?> CreateCafeClienteAsync(CreateCafeClienteRequest request)
    {
        List<AvisoRepetidoService.FichaParecida>? parecidas = null;
        try
        {
            parecidas = await PostAsync<List<AvisoRepetidoService.FichaParecida>>("/api/cafe/clientes/parecidos",
                new { request.Nombre, request.Telefono, request.Telefono2, request.Cuit });
        }
        catch { /* el aviso es una ayuda: si falla, se crea como siempre */ }
        if (parecidas is { Count: > 0 })
        {
            var elegida = await _avisos.ElegirClienteAsync(parecidas);
            if (elegida is null) throw new AvisoCanceladoException("No se creó el cliente.");
            if (elegida > 0)
            {
                var ya = await GetCafeClienteAsync(elegida.Value);
                if (ya is not null) ya.YaExistia = true;
                return ya;
            }
        }
        return await AvisarClientesSi(await PostAsync<CafeClienteDto>("/api/cafe/clientes", request));
    }

    public async Task<CafeClienteDto?> UpdateCafeClienteAsync(int id, UpdateCafeClienteRequest request)
        => await AvisarClientesSi(await PutAsync<CafeClienteDto>($"/api/cafe/clientes/{id}", request));

    /// <summary>2026-10-16: un cliente por id (lo usa la venta del chat para el comprobante de siempre).</summary>
    public async Task<CafeClienteDto?> GetCafeClienteAsync(int id)
        => await GetAsync<CafeClienteDto>($"/api/cafe/clientes/{id}");

    // 2026-08-14: devuelve el cliente del sistema que ya está vinculado a este comprador de ML
    // (por su BuyerId), o null si ninguno lo tiene. Sirve para avisar antes de duplicar.
    public async Task<CafeClienteDto?> GetCafeClientePorMeliBuyerAsync(long buyerId)
        => await GetAsync<CafeClienteDto>($"/api/cafe/clientes/by-meli-buyer/{buyerId}");

    // 2026-08-03: el borrado de cliente puede terminar en "borrado suave" (marcar Inactivo)
    // cuando el cliente tiene movimientos historicos. Devolvemos el resultado detallado
    // para que la pantalla muestre el mensaje correcto en vez de fallar en silencio.
    public async Task<DeleteClienteResult> DeleteCafeClienteAsync(int id)
    {
        await SetAuthHeaderAsync();
        var response = await _http.DeleteAsync($"/api/cafe/clientes/{id}");
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            await HandleUnauthorizedAsync();
            return new DeleteClienteResult(false, false, "Tu sesión expiró. Volvé a entrar.");
        }
        var body = await response.Content.ReadAsStringAsync();
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(body);
            var root = doc.RootElement;
            bool deleted = root.TryGetProperty("deleted", out var d) && d.GetBoolean();
            bool soft = root.TryGetProperty("softDeleted", out var s) && s.GetBoolean();
            string? msg = root.TryGetProperty("error", out var e) ? e.GetString() : null;
            if (deleted) return new DeleteClienteResult(true, false, null);
            if (soft) return new DeleteClienteResult(false, true, msg);
            return new DeleteClienteResult(false, false, msg);
        }
        catch
        {
            if (response.IsSuccessStatusCode) return new DeleteClienteResult(true, false, null);
            return new DeleteClienteResult(false, false, $"Error {(int)response.StatusCode}");
        }
    }

    // 2026-07-29: direcciones de entrega múltiples por cliente
    // 2026-10-05: unificar dos clientes duplicados (todo lo del "otro" pasa al que queda).
    public async Task<UnificarClientePreviewDto?> GetUnificarClientePreviewAsync(int quedaId, int otroId)
        => await GetAsync<UnificarClientePreviewDto>($"/api/cafe/clientes/{quedaId}/unificar/preview?otroId={otroId}");

    public async Task<UnificarClienteResult?> UnificarClienteAsync(int quedaId, int otroId)
        => await AvisarClientesSi(await PostAsync<UnificarClienteResult>($"/api/cafe/clientes/{quedaId}/unificar", new { otroId }));

    public async Task<List<CafeDireccionDto>> GetCafeDireccionesAsync(int clienteId)
        => await GetAsync<List<CafeDireccionDto>>($"/api/cafe/clientes/{clienteId}/direcciones") ?? new();

    public async Task<CafeDireccionDto?> CreateCafeDireccionAsync(int clienteId, CafeDireccionUpsertRequest req)
        => await PostAsync<CafeDireccionDto>($"/api/cafe/clientes/{clienteId}/direcciones", req);

    /// <summary>2026-11-07: el domicilio alternativo pasa a ser el principal (y el principal queda como alternativo).</summary>
    public async Task<CafeHacerPrincipalResponse?> HacerPrincipalCafeDireccionAsync(int dirId, CafeHacerPrincipalRequest req)
        => await PostAsync<CafeHacerPrincipalResponse>($"/api/cafe/clientes/direcciones/{dirId}/hacer-principal", req);

    public async Task<CafeDireccionDto?> UpdateCafeDireccionAsync(int dirId, CafeDireccionUpsertRequest req)
        => await PutAsync<CafeDireccionDto>($"/api/cafe/clientes/direcciones/{dirId}", req);

    public async Task<bool> DeleteCafeDireccionAsync(int dirId)
        => await DeleteAsync($"/api/cafe/clientes/direcciones/{dirId}");

    // ─────────────────────────────────────────────────────────────────────
    // 2026-09-08: precios PACTADOS con un cliente puntual (ficha del cliente).
    // ─────────────────────────────────────────────────────────────────────
    public async Task<List<CafePrecioEspecialDto>> GetPreciosEspecialesAsync(int clienteId)
        => await GetAsync<List<CafePrecioEspecialDto>>($"/api/cafe/precios-especiales/cliente/{clienteId}") ?? new();

    /// <summary>Formatos en los que se puede vender ese producto (suelto / bulto / pack x N,
    /// o kilo y fracciones si es café) con el precio que hoy paga ese cliente.</summary>
    public async Task<CafePrecioEspecialOpcionesDto?> GetPrecioEspecialOpcionesAsync(int clienteId, int productoId)
        => await GetAsync<CafePrecioEspecialOpcionesDto>($"/api/cafe/precios-especiales/opciones?clienteId={clienteId}&productoId={productoId}");

    /// <summary>Mapa (producto+formato → precio) para el preview de la pantalla de Ventas.</summary>
    public async Task<List<CafePrecioEspecialMapaDto>> GetPreciosEspecialesMapaAsync(int clienteId)
        => await GetAsync<List<CafePrecioEspecialMapaDto>>($"/api/cafe/precios-especiales/mapa/{clienteId}") ?? new();

    public async Task<bool> GuardarPrecioEspecialAsync(int clienteId, int productoId, string formato, decimal precio, string? notas)
    {
        var r = await PostAsync<GuardarPrecioEspecialResult>("/api/cafe/precios-especiales",
            new { clienteId, productoId, formato, precio, notas });
        return r is not null;
    }

    public async Task<bool> ActualizarPrecioEspecialAsync(int id, decimal precio, string? notas)
        => await PutAsync<OkResult>($"/api/cafe/precios-especiales/{id}", new { precio, notas }) is not null;

    public async Task<bool> BorrarPrecioEspecialAsync(int id)
        => await DeleteAsync($"/api/cafe/precios-especiales/{id}");

    // 2026-11-06: descuento fijo por MARCA para un cliente (Precios y descuentos especiales).
    public async Task<List<CafeDescMarcaDto>> GetDescuentosMarcaAsync()
        => await GetAsync<List<CafeDescMarcaDto>>("/api/cafe/descuentos-marca") ?? new();

    public async Task<CafeDescMarcaPreviewDto?> GetDescuentoMarcaPreviewAsync(int marcaId, decimal pct, int? clienteId)
        => await GetAsync<CafeDescMarcaPreviewDto>($"/api/cafe/descuentos-marca/preview?marcaId={marcaId}&pct={pct.ToString(System.Globalization.CultureInfo.InvariantCulture)}&clienteId={clienteId}");

    public async Task<CafeDescMarcaVentaDto> GetDescuentosMarcaClienteAsync(int clienteId)
        => await GetAsync<CafeDescMarcaVentaDto>($"/api/cafe/descuentos-marca/cliente/{clienteId}") ?? new();

    public async Task<List<CafeClienteSimpleDto>> GetClientesSimilaresAsync(int clienteId)
        => await GetAsync<List<CafeClienteSimpleDto>>($"/api/cafe/descuentos-marca/similares/{clienteId}") ?? new();

    public async Task<bool> GuardarDescuentoMarcaAsync(List<int> clienteIds, int marcaId, decimal descuentoPct, List<int>? productoIds)
        => await PostAsync<OkResult>("/api/cafe/descuentos-marca", new { clienteIds, marcaId, descuentoPct, productoIds }) is not null;

    public async Task<bool> BorrarDescuentoMarcaAsync(int clienteId, int marcaId)
        => await DeleteAsync($"/api/cafe/descuentos-marca?clienteId={clienteId}&marcaId={marcaId}");

    // 2026-10-26: Ventas → Precios especiales (listas que valen para varios clientes).
    public async Task<List<CafeListaEspecialDto>> GetListasEspecialesAsync()
        => await GetAsync<List<CafeListaEspecialDto>>("/api/cafe/listas-especiales") ?? new();

    public async Task<List<CafePactoDto>> GetPactosTodosAsync()
        => await GetAsync<List<CafePactoDto>>("/api/cafe/listas-especiales/pactos") ?? new();

    public async Task<CafePrecioEspecialOpcionesDto?> GetListaEspecialOpcionesAsync(int listaId, int productoId)
        => await GetAsync<CafePrecioEspecialOpcionesDto>($"/api/cafe/listas-especiales/{listaId}/opciones?productoId={productoId}");

    public async Task<int?> CrearListaEspecialAsync(string nombre, string? notas)
        => (await PostAsync<GuardarPrecioEspecialResult>("/api/cafe/listas-especiales", new { nombre, notas }))?.Id;

    public async Task<bool> RenombrarListaEspecialAsync(int id, string nombre, string? notas)
        => await PutAsync<OkResult>($"/api/cafe/listas-especiales/{id}", new { nombre, notas }) is not null;

    public async Task<bool> BorrarListaEspecialAsync(int id)
        => await DeleteAsync($"/api/cafe/listas-especiales/{id}");

    /// <summary>Devuelve cuántos precios que el cliente ya tenía pactados se reemplazaron.</summary>
    public async Task<int?> AgregarClienteListaEspecialAsync(int listaId, int clienteId)
        => (await PostAsync<ListaEspecialResult>($"/api/cafe/listas-especiales/{listaId}/clientes", new { clienteId }))?.Reemplazados;

    public async Task<bool> QuitarClienteListaEspecialAsync(int listaId, int clienteId)
        => await DeleteAsync($"/api/cafe/listas-especiales/{listaId}/clientes/{clienteId}");

    public async Task<int?> GuardarItemListaEspecialAsync(int listaId, int productoId, string formato, decimal precio)
        => (await PostAsync<ListaEspecialResult>($"/api/cafe/listas-especiales/{listaId}/items", new { productoId, formato, precio }))?.Reemplazados;

    public async Task<bool> CambiarPrecioItemListaEspecialAsync(int itemId, decimal precio)
        => await PutAsync<OkResult>($"/api/cafe/listas-especiales/items/{itemId}", new { precio }) is not null;

    public async Task<bool> QuitarItemListaEspecialAsync(int itemId)
        => await DeleteAsync($"/api/cafe/listas-especiales/items/{itemId}");

    public async Task<byte[]?> PdfListaEspecialAsync(int listaId, List<int> itemIds, int? clienteId)
    {
        await SetAuthHeaderAsync();
        var response = await _http.PostAsJsonAsync($"/api/cafe/listas-especiales/{listaId}/pdf", new { itemIds, clienteId });
        if (response.IsSuccessStatusCode) return await response.Content.ReadAsByteArrayAsync();
        await ThrowIfErrorAsync(response);
        return null;
    }

    private class ListaEspecialResult { public int Id { get; set; } public int Reemplazados { get; set; } }
    private class GuardarPrecioEspecialResult { public int Id { get; set; } }
    private class OkResult { public bool Ok { get; set; } }

    // ─────────────────────────────────────────────────────────────────────
    // 2026-09-29: plan de bonificación por cliente (Núcleo: caja D401 cada 5 kg de F1
    // + 10% en kg a fin de mes). Tiran HttpRequestException con el motivo si falla.
    // ─────────────────────────────────────────────────────────────────────
    public async Task<CafeBonifResumenDto?> GetBonificacionClienteAsync(int clienteId, int? excluirVentaId = null)
        => await GetAsync<CafeBonifResumenDto>($"/api/cafe/bonificaciones/cliente/{clienteId}"
            + (excluirVentaId is int ev ? $"?excluirVentaId={ev}" : ""));

    public async Task<CafeBonifResumenDto?> GuardarPlanBonificacionAsync(int clienteId, CafeBonifGuardarPlanRequest req)
        => await PutAsync<CafeBonifResumenDto>($"/api/cafe/bonificaciones/cliente/{clienteId}/plan", req);

    /// <summary>kgOtorgado null = volver a lo sugerido.</summary>
    public async Task<CafeBonifResumenDto?> GuardarBonificacionMesAsync(int clienteId, int anio, int mes, decimal? kgOtorgado, string? nota)
        => await PutAsync<CafeBonifResumenDto>($"/api/cafe/bonificaciones/cliente/{clienteId}/mes/{anio}/{mes}", new { kgOtorgado, nota });

    // 2026-09-29: avisos por WhatsApp de la ficha (lo que debe el cliente, a Gabriel u otros).
    public async Task<CafeAvisosClienteDto?> GetAvisosClienteAsync(int clienteId)
        => await GetAsync<CafeAvisosClienteDto>($"/api/cafe/cliente-avisos/cliente/{clienteId}");

    public async Task<bool> EnviarDeudaAhoraAsync(int clienteId, List<int> personaIds)
        => await PostAsync<object>($"/api/cafe/cliente-avisos/cliente/{clienteId}/enviar-ahora", new { personaIds }) is not null;

    public async Task<bool> ProgramarDeudaAsync(int clienteId, CafeAvisoProgramarRequest req)
        => await PostAsync<object>($"/api/cafe/cliente-avisos/cliente/{clienteId}/programar", req) is not null;

    public async Task<bool> EnviarResumenBonifAsync(int clienteId)
        => await PostAsync<object>($"/api/cafe/cliente-avisos/cliente/{clienteId}/enviar-resumen-bonif", new { }) is not null;

    public async Task<bool> ProbarAvisoVentaAsync(int clienteId)
        => await PostAsync<object>($"/api/cafe/cliente-avisos/cliente/{clienteId}/probar-aviso-venta", new { }) is not null;

    public async Task<bool> CambiarActivoAvisoDeudaAsync(int avisoId, bool activo)
        => await PutAsync<object>($"/api/cafe/cliente-avisos/{avisoId}/activo", new { activo }) is not null;

    public async Task<bool> BorrarAvisoDeudaAsync(int avisoId)
        => await DeleteAsync($"/api/cafe/cliente-avisos/{avisoId}");

    /// <summary>Asigna un código interno correlativo al cliente (max + 1).</summary>
    public async Task<CafeClienteDto?> AsignarCodigoInternoAsync(int id)
        => await PostAsync<CafeClienteDto>($"/api/cafe/clientes/{id}/asignar-codigo-interno", new { });

    /// <summary>Devuelve el próximo código interno disponible (MAX + 1) SIN asignarlo.
    /// Usado para mostrar el código antes de guardar un cliente nuevo.</summary>
    public async Task<int?> GetNextCodigoInternoAsync()
    {
        var resp = await GetAsync<NextCodigoInternoResponse>("/api/cafe/clientes/next-codigo-interno");
        return resp?.CodigoInterno;
    }
    private class NextCodigoInternoResponse { public int CodigoInterno { get; set; } }

    /// <summary>2026-10-28: mapa de la ficha. Busca la dirección escrita (punto + cómo la entendió Google).</summary>
    public Task<UbicacionDto?> UbicarDireccionAsync(string q)
        => GetAsync<UbicacionDto>($"/api/cafe/clientes/ubicar?q={Uri.EscapeDataString(q)}");
    /// <summary>2026-10-28: punto de un link de Google Maps pegado (también los cortos).</summary>
    public Task<UbicacionDto?> ResolverLinkMapsAsync(string url)
        => GetAsync<UbicacionDto>($"/api/cafe/clientes/resolver-link?url={Uri.EscapeDataString(url)}");
    /// <summary>2026-10-28: calle y número de un punto del mapa.</summary>
    public async Task<string?> DireccionDePuntoAsync(decimal lat, decimal lng)
        => (await GetAsync<UbicacionDto>(FormattableString.Invariant($"/api/mapeo/stops/reverse-geocode?lat={lat}&lng={lng}")))?.Address;
    public class UbicacionDto
    {
        public bool Ok { get; set; }
        public decimal Lat { get; set; }
        public decimal Lng { get; set; }
        public string? Direccion { get; set; }
        public string? Address { get; set; }
    }

    /// <summary>2026-10-28: localidades que ya usan los clientes (las pone primero el buscador).</summary>
    public Task<T?> GetLocalidadesUsadasAsync<T>() => GetAsync<T>("/api/cafe/clientes/localidades-usadas");

    /// <summary>Re-extrae las coordenadas a partir del MapeoLink (si falló la primera vez).</summary>
    public async Task<CafeClienteDto?> ReExtraerCoordsAsync(int id)
        => await PostAsync<CafeClienteDto>($"/api/cafe/clientes/{id}/reextraer-coords", new { });

    /// <summary>Saca el código interno (vuelve a null).</summary>
    public async Task<CafeClienteDto?> QuitarCodigoInternoAsync(int id)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.DeleteAsync($"/api/cafe/clientes/{id}/codigo-interno");
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return null; }
        if (!resp.IsSuccessStatusCode) return null;
        var body = await resp.Content.ReadAsStringAsync();
        return System.Text.Json.JsonSerializer.Deserialize<CafeClienteDto>(body, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
    }

    // --- Cafe: Productos ---
    public async Task<List<CafeProductoDto>?> GetCafeProductosAsync(string? categoria = null)
    {
        var url = "/api/cafe/productos";
        if (!string.IsNullOrWhiteSpace(categoria)) url += $"?categoria={Uri.EscapeDataString(categoria)}";
        return await GetAsync<List<CafeProductoDto>>(url);
    }

    // --- 2026-11-17: "Sumar tapas": qué tapa va con cada vaso ---
    public record VasoTapaDto(int VasoProductoId, int TapaProductoId);
    public async Task<List<VasoTapaDto>?> GetVasoTapasAsync()
        => await GetAsync<List<VasoTapaDto>>("/api/cafe/productos/tapas");

    // --- 2026-11-04: Vencimientos ("Asignar vencimiento") ---
    public async Task<VencProductoDto?> GetVencimientosProductoAsync(int productoId)
        => await GetAsync<VencProductoDto>($"/api/cafe/vencimientos/producto/{productoId}");
    public async Task<VencProductoDto?> AsignarVencimientoAsync(int productoId, decimal cantidad, DateTime fecha)
        => await PostAsync<VencProductoDto>($"/api/cafe/vencimientos/producto/{productoId}", new { Cantidad = cantidad, FechaVence = fecha.Date });
    public async Task<VencProductoDto?> EditarVencimientoAsync(int id, decimal cantidad, DateTime fecha)
        => await PutAsync<VencProductoDto>($"/api/cafe/vencimientos/{id}", new { Cantidad = cantidad, FechaVence = fecha.Date });
    public async Task<bool> BorrarVencimientoAsync(int id)
        => await DeleteAsync($"/api/cafe/vencimientos/{id}");
    public async Task<List<VencProductoDto>?> GetVencimientosCargaAsync(string? q, bool soloConStock, bool soloAsignados, string? marca = null)
        => await GetAsync<List<VencProductoDto>>($"/api/cafe/vencimientos/carga?q={Uri.EscapeDataString(q ?? "")}&soloConStock={soloConStock}&soloAsignados={soloAsignados}&marca={Uri.EscapeDataString(marca ?? "")}");
    public async Task<VencContarResp?> ContarStockVencimientosAsync(int productoId, int contado, bool confirmado, bool coincide = false, string? origen = null)
        => await PostAsync<VencContarResp>($"/api/cafe/vencimientos/producto/{productoId}/contar", new { Contado = contado, Confirmado = confirmado, Coincide = coincide, Origen = origen });
    public async Task<List<string>?> GetVencimientosMarcasAsync()
        => await GetAsync<List<string>>("/api/cafe/vencimientos/marcas");
    public async Task<List<VencResumenDto>?> GetVencimientosResumenAsync(List<int> productoIds)
        => await PostAsync<List<VencResumenDto>>("/api/cafe/vencimientos/resumen", productoIds);
    public async Task<List<VencResumenDto>?> GetVencimientosResumenTodosAsync(bool sinArmar = false)
        => await GetAsync<List<VencResumenDto>>("/api/cafe/vencimientos/resumen-todos" + (sinArmar ? "?sinArmar=true" : ""));
    public async Task<List<VencAlertaDto>?> GetVencimientosAlertasAsync(int dias = 30)
        => await GetAsync<List<VencAlertaDto>>($"/api/cafe/vencimientos/alertas?dias={dias}");

    public async Task<CafeProductoDto?> GetCafeProductoAsync(int id)
        => await GetAsync<CafeProductoDto>($"/api/cafe/productos/{id}");

    public async Task<CafeProductoDto?> CreateCafeProductoAsync(CreateCafeProductoRequest request)
        => await PostAsync<CafeProductoDto>("/api/cafe/productos", request);

    public async Task<CafeProductoDto?> UpdateCafeProductoAsync(int id, UpdateCafeProductoRequest request)
        => await PutAsync<CafeProductoDto>($"/api/cafe/productos/{id}", request);

    public record StockInfinitoResp(bool StockInfinito);
    /// <summary>2026-12-17: prende o apaga el ∞ de un producto. Null = no se pudo.</summary>
    public async Task<bool?> PonerStockInfinitoAsync(int id, bool activo)
        => (await PutAsync<StockInfinitoResp>($"/api/cafe/productos/{id}/stock-infinito", new { activo }))?.StockInfinito;

    public async Task<bool> DeleteCafeProductoAsync(int id)
        => await DeleteAsync($"/api/cafe/productos/{id}");

    public async Task<List<CafeHistorialPrecioDto>?> GetCafeProductoHistorialAsync(int id)
        => await GetAsync<List<CafeHistorialPrecioDto>>($"/api/cafe/productos/{id}/historial-precios");

    /// <summary>2026-11-06: la venta más nueva de cada producto (para "Última venta …" del listado).</summary>
    public async Task<List<CafeProductoUltimaVentaDto>?> GetCafeProductosUltimasVentasAsync()
        => await GetAsync<List<CafeProductoUltimaVentaDto>>("/api/cafe/productos/ultimas-ventas");

    /// <summary>2026-11-06: "Ver historial" del listado. tipo = ventas | entradas | movimientos.</summary>
    public async Task<CafeProductoHistPagina<T>?> GetCafeProductoHistAsync<T>(int id, string tipo, int skip, int take = 30)
        => await GetAsync<CafeProductoHistPagina<T>>($"/api/cafe/productos/{id}/historial?tipo={tipo}&skip={skip}&take={take}");

    /// <summary>2026-08-25: Excel simple (SKU · Nombre · Marca · Stock) de los productos que se ven
    /// en pantalla. Se mandan los ids ya filtrados y en orden, para que el archivo salga igual a la grilla.</summary>
    public async Task<byte[]?> ExportCafeProductosExcelAsync(List<int> ids)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync("/api/cafe/productos/export-excel", new { Ids = ids });
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadAsByteArrayAsync();
    }

    // --- Cafe: Settings ---
    public async Task<CafeSettingDto?> GetCafeSettingsAsync()
        => await GetAsync<CafeSettingDto>("/api/cafe/settings");

    public async Task<CafeSettingDto?> UpdateCafeSettingsAsync(UpdateCafeSettingRequest request)
        => await PutAsync<CafeSettingDto>("/api/cafe/settings", request);

    // --- Cafe: Ventas ---
    /// <summary>2026-09-07: resumen del listado de Ventas (pendientes + total del mes).</summary>
    public async Task<CafeVentasResumenDto?> GetCafeVentasResumenAsync()
        => await GetAsync<CafeVentasResumenDto>("/api/cafe/ventas/resumen-listado");

    public async Task<List<CafeVentaDto>?> GetCafeVentasAsync(DateTime? from = null, DateTime? to = null)
    {
        var qs = new List<string>();
        if (from.HasValue) qs.Add($"from={from.Value:yyyy-MM-dd}");
        if (to.HasValue) qs.Add($"to={to.Value:yyyy-MM-dd}");
        var url = "/api/cafe/ventas" + (qs.Count > 0 ? "?" + string.Join("&", qs) : "");
        return await GetAsync<List<CafeVentaDto>>(url);
    }

    /// <summary>2026-07-07: busca ventas por texto libre en TODO el historial (nombre, nro, CUIT,
    /// telefono, direccion, etc.). El backend ignora paginacion y fechas, y devuelve hasta 500
    /// coincidencias. Usado por el buscador del listado para que encuentre clientes viejos sin
    /// tener que ampliar el rango a mano.</summary>
    public async Task<List<CafeVentaDto>?> BuscarCafeVentasAsync(string search)
    {
        var url = "/api/cafe/ventas?search=" + Uri.EscapeDataString(search);
        return await GetAsync<List<CafeVentaDto>>(url);
    }

    /// <summary>2026-06-22: variante paginada. Devuelve (lista, totalCount). totalCount viene en
    /// el header X-Total-Count del response. Si se pasan fechas, el backend ignora la paginacion
    /// y trae todo el rango (totalCount queda = lista.Count en ese caso).</summary>
    public async Task<(List<CafeVentaDto> Items, int TotalCount)> GetCafeVentasPagedAsync(
        int limit = 50, int offset = 0, DateTime? from = null, DateTime? to = null)
    {
        var qs = new List<string> { $"limit={limit}", $"offset={offset}" };
        if (from.HasValue) qs.Add($"from={from.Value:yyyy-MM-dd}");
        if (to.HasValue) qs.Add($"to={to.Value:yyyy-MM-dd}");
        var url = "/api/cafe/ventas?" + string.Join("&", qs);
        try
        {
            var resp = await _http.GetAsync(url);
            if (!resp.IsSuccessStatusCode) return (new(), 0);
            var items = await resp.Content.ReadFromJsonAsync<List<CafeVentaDto>>() ?? new();
            int total = items.Count;
            if (resp.Headers.TryGetValues("X-Total-Count", out var vals))
            {
                var v = vals.FirstOrDefault();
                if (int.TryParse(v, out var n)) total = n;
            }
            return (items, total);
        }
        catch { return (new(), 0); }
    }

    /// <summary>2026-06-24: trae TODAS las ventas impagas (saldo > 0) de un cliente, sin paginar.
    /// Usado por el formulario de Nueva Venta para calcular el saldo anterior sin depender de la
    /// lista paginada (que solo tiene 50 ventas en memoria y se perdia las deudas viejas).</summary>
    public async Task<List<CafeVentaDto>?> GetCafeVentasImpagasClienteAsync(int clienteId, int? excludeVentaId = null)
    {
        var url = $"/api/cafe/ventas/cliente/{clienteId}/impagas";
        if (excludeVentaId.HasValue) url += $"?excludeVentaId={excludeVentaId.Value}";
        return await GetAsync<List<CafeVentaDto>>(url);
    }

    public async Task<CafeVentaDto?> GetCafeVentaAsync(int id)
        => await GetAsync<CafeVentaDto>($"/api/cafe/ventas/{id}");

    /// <summary>21/10/2026: cartel de Consumidor final — ¿el teléfono es de un cliente o ya compró antes?</summary>
    public async Task<ConsumidorFinalBusquedaDto?> BuscarConsumidorFinalAsync(string? telefono)
        => await GetAsync<ConsumidorFinalBusquedaDto>($"/api/cafe/ventas/consumidor-final?telefono={Uri.EscapeDataString(telefono ?? "")}");

    /// <summary>Setea / borra la nota pin de una venta. Pasar null o vacío para borrar.</summary>
    public async Task<bool> UpdateCafeVentaPinNotaAsync(int id, string? nota)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PutAsJsonAsync($"/api/cafe/ventas/{id}/pin", new { Nota = nota });
        return resp.IsSuccessStatusCode;
    }

    // === Extracto Bancario (2026-05-19) ===
    public async Task<SaldoBancoDto?> GetSaldoBancoAsync()
        => await GetAsync<SaldoBancoDto>("/api/cafe/extracto-banco/saldo");

    /// <summary>13/11/2026: desde qué día cuenta la solapa Salieron (igual que la API).</summary>
    public static readonly DateTime SalieronDesde = new(2026, 11, 13);

    /// <summary>13/11/2026: transferencias que salieron (desde hoy) sin decir qué pagaron.</summary>
    public async Task<List<SalidaBancoDto>?> GetSalieronBancoAsync()
        => await GetAsync<List<SalidaBancoDto>>("/api/cafe/extracto-banco/salieron");

    public async Task<List<ExtractoMovimientoDto>?> GetExtractoMovimientosAsync(
        DateTime? desde = null, DateTime? hasta = null, string? tipo = null, string? asociado = null)
    {
        var qs = new List<string>();
        if (desde.HasValue) qs.Add($"desde={desde.Value:yyyy-MM-dd}");
        if (hasta.HasValue) qs.Add($"hasta={hasta.Value:yyyy-MM-dd}");
        if (!string.IsNullOrEmpty(tipo)) qs.Add("tipo=" + Uri.EscapeDataString(tipo));
        if (!string.IsNullOrEmpty(asociado)) qs.Add("asociado=" + asociado);
        var url = "/api/cafe/extracto-banco" + (qs.Count > 0 ? "?" + string.Join("&", qs) : "");
        return await GetAsync<List<ExtractoMovimientoDto>>(url);
    }

    public async Task<(List<ImportExtractoResultDto>? result, string? error)> ImportExtractoAsync(IEnumerable<(string name, Stream stream)> archivos)
    {
        await SetAuthHeaderAsync();
        using var content = new MultipartFormDataContent();
        foreach (var f in archivos)
        {
            var sc = new StreamContent(f.stream);
            sc.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
            content.Add(sc, "files", f.name);
        }
        var resp = await _http.PostAsync("/api/cafe/extracto-banco/import", content);
        if (!resp.IsSuccessStatusCode)
        {
            var body = await resp.Content.ReadAsStringAsync();
            return (null, $"HTTP {(int)resp.StatusCode}: {body}");
        }
        var data = await resp.Content.ReadFromJsonAsync<List<ImportExtractoResultDto>>();
        return (data, null);
    }

    public async Task<bool> AsociarMovimientoExtractoAsync(int id, int ventaId, string? operador = null)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync($"/api/cafe/extracto-banco/{id}/asociar",
            new AsociarMovimientoRequest { VentaId = ventaId, Operador = operador });
        return resp.IsSuccessStatusCode;
    }

    public async Task<bool> DesasociarMovimientoExtractoAsync(int id)
        => await DeleteAsync($"/api/cafe/extracto-banco/{id}/asociar");

    // ─── 2026-08-10: Ignorar / deshacer movimiento por carga manual ──────
    public async Task<bool> IgnorarMovimientoExtractoAsync(int id, string? motivo, string? operador = null)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync($"/api/cafe/extracto-banco/{id}/ignorar",
            new { Motivo = motivo, Operador = operador });
        return resp.IsSuccessStatusCode;
    }
    public async Task<bool> DesignorarMovimientoExtractoAsync(int id)
        => await DeleteAsync($"/api/cafe/extracto-banco/{id}/ignorar");

    public async Task<List<MovimientoDisponibleDto>?> GetMovimientosAsociadosSinCobrarAsync(int clienteId, int? incluir = null)
        => await GetAsync<List<MovimientoDisponibleDto>>($"/api/cafe/extracto-banco/asociados-sin-cobrar/{clienteId}"
                                                         + (incluir is int i ? $"?incluir={i}" : ""));

    public async Task<bool> MarcarMovimientosUsadosAsync(List<int> ids, int cobranzaId)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync("/api/cafe/extracto-banco/marcar-usados",
            new MarcarMovimientosUsadosRequest { MovimientoIds = ids, CobranzaId = cobranzaId });
        return resp.IsSuccessStatusCode;
    }

    // ─── 2026-06-03: Descartar/restaurar movimiento bancario por cliente ──────
    public async Task<bool> DescartarMovimientoParaClienteAsync(int movId, int clienteId, string? operador = null)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync($"/api/cafe/extracto-banco/{movId}/descartar-cliente/{clienteId}", new { Operador = operador });
        return resp.IsSuccessStatusCode;
    }
    public async Task<bool> RestaurarMovimientoParaClienteAsync(int movId, int clienteId)
        => await DeleteAsync($"/api/cafe/extracto-banco/{movId}/descartar-cliente/{clienteId}");

    public record MovDescartadoDto(int MovimientoId, DateTime Fecha, string? Descripcion, decimal Importe, DateTime DescartadoAt, string? DescartadoPor);
    public async Task<List<MovDescartadoDto>?> GetMovimientosDescartadosParaClienteAsync(int clienteId)
        => await GetAsync<List<MovDescartadoDto>>($"/api/cafe/extracto-banco/descartados/{clienteId}");

    // === Repartidores (admin) ===
    public async Task<List<RepartidorDto>?> GetRepartidoresAsync()
        => await GetAsync<List<RepartidorDto>>("/api/cafe/repartidores");
    public async Task<RepartidorDto?> CrearRepartidorAsync(CrearRepartidorRequest req)
        => await PostAsync<RepartidorDto>("/api/cafe/repartidores", req);
    public async Task<bool> EditarRepartidorAsync(int id, EditarRepartidorRequest req)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PutAsJsonAsync($"/api/cafe/repartidores/{id}", req);
        return resp.IsSuccessStatusCode;
    }
    public async Task<bool> BorrarRepartidorAsync(int id)
        => await DeleteAsync($"/api/cafe/repartidores/{id}");
    public record RegenerarTokenResp(string PublicToken, int SesionesRevocadas);
    public async Task<RegenerarTokenResp?> RegenerarRepartidorTokenAsync(int id)
        => await PostAsync<RegenerarTokenResp>($"/api/cafe/repartidores/{id}/regenerar-public-token", new {});

    public record QrEscaneoDto(int Id, int VentaId, string? VentaNumero, int RepartidorId,
        string RepartidorNombre, string Accion, DateTime CreatedAt, string? Ip);
    public async Task<List<QrEscaneoDto>?> GetQrEscaneosAsync(int? repartidorId = null, int dias = 30)
    {
        var qs = new List<string> { $"dias={dias}" };
        if (repartidorId.HasValue) qs.Add($"repartidorId={repartidorId.Value}");
        return await GetAsync<List<QrEscaneoDto>>($"/api/cafe/repartidores/qr-escaneos?{string.Join("&", qs)}");
    }

    /// <summary>27/10/2026: historial completo de la venta (para "Ver historial").</summary>
    public async Task<VentaHistorialDto?> GetVentaHistorialAsync(int ventaId)
        => await GetAsync<VentaHistorialDto>($"/api/cafe/ventas/{ventaId}/historial");

    /// <summary>27/10/2026: ¿hay que avisar antes de asignar esta venta? (vieja o ya entregada)</summary>
    public async Task<AvisoAsignarDto?> GetAvisoAsignarAsync(int ventaId)
        => await GetAsync<AvisoAsignarDto>($"/api/cafe/ventas/{ventaId}/aviso-asignar");

    public async Task<bool> ReasignarEscaneoAsync(int ventaId, int? nuevoRepartidorId,
        bool esRetira = false, bool marcarEntregada = false,
        DateTime? fechaEntrega = null, string? comentarioEntrega = null)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync("/api/cafe/repartidores/qr-escaneos/reasignar",
            new
            {
                VentaId = ventaId,
                NuevoRepartidorId = nuevoRepartidorId,
                EsRetira = esRetira,
                MarcarEntregada = marcarEntregada,
                FechaEntrega = fechaEntrega,
                ComentarioEntrega = comentarioEntrega
            });
        return resp.IsSuccessStatusCode;
    }

    public async Task<bool> DesmarcarEntregaAsync(int ventaId)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsync($"/api/cafe/repartidores/ventas/{ventaId}/desmarcar-entrega", null);
        return resp.IsSuccessStatusCode;
    }

    // === Cobranzas pendientes (admin) ===
    public async Task<List<CobranzaPendienteDto>?> GetCobranzasPendientesAsync(string estado = "PENDIENTE",
        int? repartidorId = null, DateTime? desde = null, DateTime? hasta = null)
    {
        var url = $"/api/cafe/cobranzas-pendientes?estado={Uri.EscapeDataString(estado)}";
        if (repartidorId.HasValue && repartidorId.Value > 0) url += $"&repartidorId={repartidorId.Value}";
        if (desde.HasValue) url += $"&desde={desde.Value:yyyy-MM-dd}";
        if (hasta.HasValue) url += $"&hasta={hasta.Value:yyyy-MM-dd}";
        return await GetAsync<List<CobranzaPendienteDto>>(url);
    }

    public string BuildCobranzasPendientesExportUrl(string formato, string estado,
        int? repartidorId, DateTime? desde, DateTime? hasta)
    {
        var url = $"/api/cafe/cobranzas-pendientes/export-{formato}?estado={Uri.EscapeDataString(estado)}";
        if (repartidorId.HasValue && repartidorId.Value > 0) url += $"&repartidorId={repartidorId.Value}";
        if (desde.HasValue) url += $"&desde={desde.Value:yyyy-MM-dd}";
        if (hasta.HasValue) url += $"&hasta={hasta.Value:yyyy-MM-dd}";
        return url;
    }

    public async Task<(byte[]? bytes, string? error)> DownloadCobranzasPendientesAsync(string formato, string estado,
        int? repartidorId, DateTime? desde, DateTime? hasta)
    {
        var url = BuildCobranzasPendientesExportUrl(formato, estado, repartidorId, desde, hasta);
        await SetAuthHeaderAsync();
        var resp = await _http.GetAsync(url);
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return (null, "Sesión expirada"); }
        if (!resp.IsSuccessStatusCode) return (null, $"Error {(int)resp.StatusCode}");
        return (await resp.Content.ReadAsByteArrayAsync(), null);
    }
    public async Task<int> GetCountCobranzasPendientesAsync()
    {
        var r = await GetAsync<CountResultDto>("/api/cafe/cobranzas-pendientes/count-pendientes");
        return r?.Count ?? 0;
    }
    public record CountResultDto(int Count);

    // 2026-09-25: "Plata que entró" — repartidores + transferencias + cheques en una sola lista.
    public async Task<PlataResumenDto?> GetPlataResumenAsync()
        => await GetAsync<PlataResumenDto>("/api/plata-que-entro/resumen");
    public async Task<List<PlataItemDto>> GetPlataListaAsync(string tab = "por-volcar")
        => await GetAsync<List<PlataItemDto>>($"/api/plata-que-entro?tab={Uri.EscapeDataString(tab)}") ?? new();

    // 2026-11-17: ignorar un cheque cargado que no es cobro (el cliente lo anuló, vino repetido…).
    public async Task<bool> IgnorarChequePlataAsync(int chequeId, string motivo, string? operador = null)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync($"/api/plata-que-entro/cheque/{chequeId}/ignorar", new { Motivo = motivo, Operador = operador });
        return resp.IsSuccessStatusCode;
    }
    public async Task<bool> DesignorarChequePlataAsync(int chequeId)
        => await DeleteAsync($"/api/plata-que-entro/cheque/{chequeId}/ignorar");

    // 2026-06-18: dropdown hover de la topbar — próximos cheques EMITIDOS por pagar.
    public record ChequeProximoDto(int Id, string Numero, DateTime? FechaPago, decimal Importe,
        string? ContraparteNombre, string? Motivo, string Estado);
    public async Task<List<ChequeProximoDto>> GetChequesProximosPagarAsync(int take = 5)
        => await GetAsync<List<ChequeProximoDto>>($"/api/cafe/cheques-banco/proximos-pagar?take={take}") ?? new();

    // 2026-07-10: Motor de alertas configurables ("Mis Alertas").
    public record AlertaDto(int Id, string Tipo, decimal? Umbral, string? TextoParam, string Mensaje,
        bool CanalCampanita, bool CanalWhatsApp, bool CanalCorreo, bool CanalTelegram, bool Activa, List<string> Roles,
        bool EstaDisparada, bool Vista, string? UltimoDetalle, DateTime? DisparadaAt, bool EsSistema = false,
        List<int>? Destinatarios = null, string? LineaPhoneId = null);
    public record AlertaUpsertRequest(string Tipo, decimal? Umbral, string? TextoParam, string Mensaje,
        bool CanalCampanita, bool CanalWhatsApp, bool CanalCorreo, bool CanalTelegram, bool Activa, List<string>? Roles,
        List<int>? Destinatarios = null, string? LineaPhoneId = null);
    // 2026-07-11: alertas del sistema (Ventas MeLi / Fichadas): prender/apagar + canal.
    public record SistemaAlertaRequest(bool Activa, bool CanalCampanita, bool CanalTelegram, bool? CanalWhatsApp = null, bool? CanalCorreo = null, List<int>? Destinatarios = null, string? LineaPhoneId = null, bool LineaSet = false);
    public record CorreoImportanteDto(int Id, string? Remitente, string? RemitenteEmail, string? Asunto,
        string? Adelanto, DateTime? Fecha, bool TieneAdjuntos, string? Adjuntos, string? GmailLink);
    public record ConfigCorreoAlertasDto(string? Host, int Port, string? Usuario, bool TieneClave, bool Configurada);
    public record ConfigCorreoAlertasRequest(string? Host, int? Port, string? Usuario, string? Password);
    public record AlertaDisparadaDto(int Id, string Tipo, string Mensaje, string? Detalle, DateTime? DisparadaAt, bool Vista);
    public record AlertasBellDto(int NoVistas, List<AlertaDisparadaDto> Disparadas, Dictionary<string, int>? Numeritos = null);

    public async Task<List<AlertaDto>?> GetMisAlertasAsync()
        => await GetAsync<List<AlertaDto>>("/api/mis-alertas");

    public async Task<(AlertaDto? alerta, string? error)> CrearAlertaAsync(AlertaUpsertRequest req)
    {
        try
        {
            await SetAuthHeaderAsync();
            var resp = await _http.PostAsJsonAsync("/api/mis-alertas", req);
            if (resp.IsSuccessStatusCode) return (await resp.Content.ReadFromJsonAsync<AlertaDto>(), null);
            return (null, await ExtraerError(resp));
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    public async Task<(AlertaDto? alerta, string? error)> ActualizarAlertaAsync(int id, AlertaUpsertRequest req)
    {
        try
        {
            await SetAuthHeaderAsync();
            var resp = await _http.PutAsJsonAsync($"/api/mis-alertas/{id}", req);
            if (resp.IsSuccessStatusCode) return (await resp.Content.ReadFromJsonAsync<AlertaDto>(), null);
            return (null, await ExtraerError(resp));
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    public async Task<bool> EliminarAlertaAsync(int id)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.DeleteAsync($"/api/mis-alertas/{id}");
        return resp.IsSuccessStatusCode;
    }

    public async Task<bool> ToggleAlertaAsync(int id)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsync($"/api/mis-alertas/{id}/toggle", null);
        return resp.IsSuccessStatusCode;
    }

    public async Task<AutoProbarResp?> ProbarMisAlertaAsync(int id)
    {
        var resp = await _http.PostAsync($"/api/mis-alertas/{id}/probar", null);
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadFromJsonAsync<AutoProbarResp>();
    }

    public async Task<bool> UpdateSistemaAlertaAsync(string tipo, SistemaAlertaRequest req)
    {
        try
        {
            await SetAuthHeaderAsync();
            var resp = await _http.PutAsJsonAsync($"/api/mis-alertas/sistema/{tipo}", req);
            return resp.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    public async Task<AlertasBellDto?> GetAlertasDisparadasAsync()
        => await GetAsync<AlertasBellDto>("/api/mis-alertas/disparadas");

    public async Task<bool> MarcarAlertasVistasAsync()
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsync("/api/mis-alertas/marcar-vistas", null);
        return resp.IsSuccessStatusCode;
    }

    public async Task<List<CorreoImportanteDto>> GetCorreosImportantesAsync()
        => await GetAsync<List<CorreoImportanteDto>>("/api/mis-alertas/correos") ?? new();

    // 2026-07-17: código + horario de la colecta de hoy (colectas/devoluciones de MeLi).
    public record MeliCodigoColectaDto(string? Codigo, string? Horario, bool Cancelada);

    public async Task<MeliCodigoColectaDto?> GetMeliCodigoColectaAsync()
        => await GetAsync<MeliCodigoColectaDto>("/api/dashboard/meli-codigo-colecta");

    // 2026-11-20: una fila por cuenta con colecta (TIENDA FRIKAF primero, GROVAS después).
    public record MeliCodigoColectaCuentaDto(string Cuenta, string Nombre, string? Codigo, string? Horario, bool Cancelada);

    public async Task<List<MeliCodigoColectaCuentaDto>> GetMeliCodigosColectaAsync()
        => await GetAsync<List<MeliCodigoColectaCuentaDto>>("/api/dashboard/meli-codigos-colecta") ?? new();

    public record HistorialAlertaDto(int Id, string Tipo, string Mensaje, string? Detalle,
        string? RemitenteEmail, string? GmailLink, bool PorTelegram, bool EnviadoTelegram, DateTime CreatedAt);

    public async Task<List<HistorialAlertaDto>> GetHistorialAlertasAsync(string? tipo = null)
    {
        var url = string.IsNullOrWhiteSpace(tipo) || tipo == "TODOS"
            ? "/api/mis-alertas/historial"
            : $"/api/mis-alertas/historial?tipo={Uri.EscapeDataString(tipo)}";
        return await GetAsync<List<HistorialAlertaDto>>(url) ?? new();
    }

    public async Task<ConfigCorreoAlertasDto?> GetConfigCorreoAlertasAsync()
        => await GetAsync<ConfigCorreoAlertasDto>("/api/mis-alertas/config-correo");

    /// <summary>10/10/2026: producto suelto → compuesto con el mismo SKU (ver CafeProductosController).</summary>
    public async Task<(bool ok, string? error)> ConvertirProductoEnCompuestoAsync(int productoId, List<(int productoId, int cantidad)> partes, bool esCompuesto = true,
        List<(int productoId, int stock)>? stockPartes = null)
    {
        try
        {
            await SetAuthHeaderAsync();
            var resp = await _http.PostAsJsonAsync($"/api/cafe/productos/{productoId}/convertir-compuesto",
                new { Items = partes.Select(x => new { ProductoId = x.productoId, Cantidad = x.cantidad }).ToList(), EsCompuesto = esCompuesto,
                    StockPartes = stockPartes?.Select(x => new { ProductoId = x.productoId, Stock = x.stock }).ToList() });
            return resp.IsSuccessStatusCode ? (true, null) : (false, await ExtraerError(resp));
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public async Task<(bool ok, string? error)> SaveConfigCorreoAlertasAsync(ConfigCorreoAlertasRequest req)
    {
        try
        {
            await SetAuthHeaderAsync();
            var resp = await _http.PostAsJsonAsync("/api/mis-alertas/config-correo", req);
            return resp.IsSuccessStatusCode ? (true, null) : (false, await ExtraerError(resp));
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    private static async Task<string> ExtraerError(HttpResponseMessage resp)
    {
        try
        {
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            if (doc.RootElement.TryGetProperty("error", out var e)) return e.GetString() ?? "Error";
        }
        catch { }
        return "Error";
    }
    public async Task<bool> AprobarCobranzaPendienteAsync(int id, AprobarCobranzaPendienteRequest req)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync($"/api/cafe/cobranzas-pendientes/{id}/aprobar", req);
        return resp.IsSuccessStatusCode;
    }
    public async Task<CobranzaPendienteDto?> GetCobranzaPendienteAsync(int id)
        => await GetAsync<CobranzaPendienteDto>($"/api/cafe/cobranzas-pendientes/{id}");
    public async Task<bool> VincularCobranzaPendienteAsync(int pendienteId, int cobranzaId, string? operador = null)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync($"/api/cafe/cobranzas-pendientes/{pendienteId}/vincular",
            new { CobranzaId = cobranzaId, Operador = operador });
        return resp.IsSuccessStatusCode;
    }
    public async Task<bool> RechazarCobranzaPendienteAsync(int id, RechazarCobranzaPendienteRequest req)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync($"/api/cafe/cobranzas-pendientes/{id}/rechazar", req);
        return resp.IsSuccessStatusCode;
    }

    /// <summary>Devuelve una cobranza de venta RECHAZADA a PENDIENTE (se rechazó por error).</summary>
    public async Task<bool> RestaurarCobranzaPendienteAsync(int id, string? operador)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync($"/api/cafe/cobranzas-pendientes/{id}/restaurar", new { operador });
        return resp.IsSuccessStatusCode;
    }
    public async Task<ArqueoDto?> GetArqueoRepartidorAsync(int repartidorId, DateTime? fecha = null)
    {
        var url = $"/api/cafe/cobranzas-pendientes/arqueo/{repartidorId}"
            + (fecha.HasValue ? $"?fecha={fecha.Value:yyyy-MM-dd}" : "");
        return await GetAsync<ArqueoDto>(url);
    }

    public async Task<List<ArqueoDto>?> GetArqueoTodosAsync(DateTime? fecha = null)
    {
        var url = "/api/cafe/cobranzas-pendientes/arqueo/todos"
            + (fecha.HasValue ? $"?fecha={fecha.Value:yyyy-MM-dd}" : "");
        return await GetAsync<List<ArqueoDto>>(url);
    }

    // === Calendario Notas (2026-05-19) ===
    public async Task<List<CalendarioNotaDto>?> GetCalendarioNotasAsync(DateTime? desde = null, DateTime? hasta = null)
    {
        var qs = new List<string>();
        if (desde.HasValue) qs.Add($"desde={desde.Value:yyyy-MM-dd}");
        if (hasta.HasValue) qs.Add($"hasta={hasta.Value:yyyy-MM-dd}");
        var url = "/api/cafe/calendario/notas" + (qs.Count > 0 ? "?" + string.Join("&", qs) : "");
        return await GetAsync<List<CalendarioNotaDto>>(url);
    }

    public async Task<CalendarioNotaDto?> CrearCalendarioNotaAsync(CrearCalendarioNotaRequest req)
        => await PostAsync<CalendarioNotaDto>("/api/cafe/calendario/notas", req);

    public async Task<bool> BorrarCalendarioNotaAsync(int id)
        => await DeleteAsync($"/api/cafe/calendario/notas/{id}");

    // === Cheques Banco (2026-05-19) ===
    public async Task<ChequesBancoStatsDto?> GetChequesBancoStatsAsync()
        => await GetAsync<ChequesBancoStatsDto>("/api/cafe/cheques-banco/stats");

    public async Task<List<ChequeBancoDto>?> GetChequesBancoAsync(string? tipo = null, string? estado = null, string? q = null)
    {
        var qs = new List<string>();
        if (!string.IsNullOrWhiteSpace(tipo)) qs.Add("tipo=" + Uri.EscapeDataString(tipo));
        if (!string.IsNullOrWhiteSpace(estado)) qs.Add("estado=" + Uri.EscapeDataString(estado));
        if (!string.IsNullOrWhiteSpace(q)) qs.Add("q=" + Uri.EscapeDataString(q));
        var url = "/api/cafe/cheques-banco" + (qs.Count > 0 ? "?" + string.Join("&", qs) : "");
        return await GetAsync<List<ChequeBancoDto>>(url);
    }

    // ── Foto del producto: aprobar / reportar erronea + foto propia por QR (2026-08-05) ──
    public record ProductoFotoEstadoDto(int CafeProductoId, string? Estado, string? Usuario,
        string? Comentario, string? FotoPropiaArchivo, DateTime UpdatedAt, bool TieneOriginal = false);

    public record ProductoFotoTokenDto(string Token);

    /// <summary>Marca la foto de un producto a nivel sistema. estado = "APROBADA" | "REPORTADA"
    /// o null/"" para limpiar la marca. Devuelve el estado guardado (null si falló).</summary>
    public async Task<ProductoFotoEstadoDto?> MarcarFotoProductoAsync(int productoId, string? estado, string? comentario = null)
        => await PostAsync<ProductoFotoEstadoDto>($"/api/cafe/producto-foto/{productoId}", new { estado, comentario });

    /// <summary>2026-09-28: estado de foto de TODOS los productos que tienen alguna marca o foto propia.</summary>
    public async Task<List<ProductoFotoEstadoDto>?> GetFotosProductosAsync()
        => await GetAsync<List<ProductoFotoEstadoDto>>("/api/cafe/producto-foto");

    /// <summary>2026-09-28: quita la foto propia del producto (vuelve a verse la de MeLi). No toca MeLi.</summary>
    public async Task<bool> QuitarFotoPropiaAsync(int productoId, bool combo = false)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.DeleteAsync($"{FotoBase(productoId, combo)}/propia");
        return resp.IsSuccessStatusCode;
    }

    /// <summary>Estado actual de la foto de un producto (para sondear mientras el celu sube por QR).</summary>
    public async Task<ProductoFotoEstadoDto?> GetEstadoFotoProductoAsync(int productoId, bool combo = false)
        => await GetAsync<ProductoFotoEstadoDto>(FotoBase(productoId, combo));

    // ── 2026-10-09: tirita de fotos de MeLi para elegir + portada de los armados + X para esconderla ──
    public record ComboPortadaDto(int ComboId, string Thumbnail);
    public record OpcionFotoPublicacionDto(string Mla, string? Titulo, List<string> Fotos);

    /// <summary>Portada de MeLi de cada armado (publicación con ese mismo tacho + tapa).</summary>
    public async Task<List<ComboPortadaDto>?> GetPortadasArmadosAsync()
        => await GetAsync<List<ComboPortadaDto>>("/api/cafe/producto-foto/combos-portadas");

    /// <summary>Fotos en vivo de las publicaciones de MeLi de este producto (o armado) para elegir una.</summary>
    public async Task<List<OpcionFotoPublicacionDto>?> GetOpcionesFotoAsync(int id, bool combo = false)
        => await GetAsync<List<OpcionFotoPublicacionDto>>($"{FotoBase(id, combo)}/opciones");

    /// <summary>Esconde (oculta=true) o vuelve a mostrar la portada de MeLi de un armado. No toca MeLi.</summary>
    public async Task<ProductoFotoEstadoDto?> OcultarFotoMeliComboAsync(int comboId, bool oculta)
        => await PostAsync<ProductoFotoEstadoDto>($"/api/cafe/producto-foto/combo/{comboId}/ocultar-meli", new { oculta });

    /// <summary>2026-10-09: ruta de la foto de un producto o (combo=true) de un ARMADO de Cafe_Combos.</summary>
    private static string FotoBase(int id, bool combo)
        => combo ? $"/api/cafe/producto-foto/combo/{id}" : $"/api/cafe/producto-foto/{id}";

    /// <summary>Genera un token de un solo uso (30 min) para subir la foto de este producto por QR.</summary>
    public async Task<ProductoFotoTokenDto?> CrearTokenFotoProductoAsync(int productoId, bool combo = false)
        => await PostAsync<ProductoFotoTokenDto>($"{FotoBase(productoId, combo)}/token", new { });

    /// <summary>Sube la foto propia DIRECTO desde la compu (sin QR).</summary>
    public async Task<ProductoFotoEstadoDto?> SubirFotoProductoAsync(int productoId, Stream fileStream, string fileName, string contentType, bool combo = false)
    {
        await SetAuthHeaderAsync();
        using var content = new MultipartFormDataContent();
        var sc = new StreamContent(fileStream);
        if (!string.IsNullOrEmpty(contentType))
            sc.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
        content.Add(sc, "file", string.IsNullOrEmpty(fileName) ? "foto.jpg" : fileName);
        var resp = await _http.PostAsync($"{FotoBase(productoId, combo)}/subir", content);
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadFromJsonAsync<ProductoFotoEstadoDto>();
    }

    // ── 2026-10-01: Fotos chroma (fondo verde/azul → blanco 1200x1200 para MeLi) ──
    public record ChromaResultadoDto(string TempId, string? Antes, string? Despues, string? ColorUsado, string? Aviso, string? Error);
    public record FotoPropiaSkuDto(string Sku, int CafeProductoId, string Nombre, string Archivo);

    private static async Task<string> MensajeDeErrorAsync(HttpResponseMessage resp)
    {
        try
        {
            var j = await resp.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
            if (j.TryGetProperty("mensaje", out var m) && m.GetString() is { Length: > 0 } t) return t;
        }
        catch { /* sin cuerpo */ }
        return $"No se pudo procesar la foto (error {(int)resp.StatusCode}).";
    }

    /// <summary>Sube la foto con la tela verde/azul y devuelve antes/después. No guarda nada en el producto.</summary>
    public async Task<(ChromaResultadoDto? res, string? error)> ChromaSubirAsync(byte[] bytes, string fileName, string contentType, string color, int tolerancia, int suavizado)
    {
        await SetAuthHeaderAsync();
        using var content = new MultipartFormDataContent();
        var bc = new ByteArrayContent(bytes);
        bc.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(string.IsNullOrEmpty(contentType) ? "image/jpeg" : contentType);
        content.Add(bc, "file", string.IsNullOrEmpty(fileName) ? "foto.jpg" : fileName);
        content.Add(new StringContent(color), "color");
        content.Add(new StringContent(tolerancia.ToString()), "tolerancia");
        content.Add(new StringContent(suavizado.ToString()), "suavizado");
        var resp = await _http.PostAsync("/api/cafe/producto-foto/chroma/subir", content);
        if (!resp.IsSuccessStatusCode) return (null, await MensajeDeErrorAsync(resp));
        return (await resp.Content.ReadFromJsonAsync<ChromaResultadoDto>(), null);
    }

    /// <summary>Reprocesa la foto ya subida (por su TempId) con otro color/tolerancia/suavizado.</summary>
    public async Task<(ChromaResultadoDto? res, string? error)> ChromaProcesarAsync(string tempId, string color, int tolerancia, int suavizado)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync("/api/cafe/producto-foto/chroma/procesar", new { tempId, color, tolerancia, suavizado });
        if (!resp.IsSuccessStatusCode) return (null, await MensajeDeErrorAsync(resp));
        return (await resp.Content.ReadFromJsonAsync<ChromaResultadoDto>(), null);
    }

    /// <summary>Guarda la foto procesada como foto propia del producto (y la original al lado).</summary>
    public async Task<(ProductoFotoEstadoDto? res, string? error)> ChromaConfirmarAsync(int productoId, string tempId, string color, int tolerancia, int suavizado)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync($"/api/cafe/producto-foto/{productoId}/chroma/confirmar", new { tempId, color, tolerancia, suavizado });
        if (!resp.IsSuccessStatusCode) return (null, await MensajeDeErrorAsync(resp));
        return (await resp.Content.ReadFromJsonAsync<ProductoFotoEstadoDto>(), null);
    }

    /// <summary>Vuelve a abrir la foto original (con la tela) guardada del producto, para reprocesarla.</summary>
    public async Task<(ChromaResultadoDto? res, string? error)> ChromaReabrirAsync(int productoId)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsync($"/api/cafe/producto-foto/{productoId}/chroma/reabrir", null);
        if (!resp.IsSuccessStatusCode) return (null, await MensajeDeErrorAsync(resp));
        return (await resp.Content.ReadFromJsonAsync<ChromaResultadoDto>(), null);
    }

    // ── 2026-10-01: GALERÍA de fotos chroma ──
    public record GaleriaFotoDto(int Id, string? Archivo, string? ColorUsado, string? Aviso, string? Error,
        string Color, int Tolerancia, int Suavizado, string? Usuario, DateTime CreatedAt,
        int? ProductoId, string? ProductoSku, string? ProductoNombre, List<string> Publicaciones);
    public record GaleriaVistaPreviaDto(string? Antes, string? Despues, string? ColorUsado, string? Aviso, string? Error);
    public record PublicacionBuscadaDto(string MeliItemId, string Titulo, string? Sku, string Estado,
        string? Thumbnail, string? Cuenta, bool DeCatalogo);

    public record FotosLinkDto(string Token);

    /// <summary>Link público del celu para sacar fotos (sin usuario ni clave). Se crea si no existe.</summary>
    public async Task<FotosLinkDto?> GetFotosLinkAsync()
        => await GetAsync<FotosLinkDto>("/api/cafe/producto-foto/galeria/link");

    /// <summary>Cambia el link del celu: el anterior deja de funcionar. Sólo admin.</summary>
    public async Task<(FotosLinkDto? res, string? error)> CambiarFotosLinkAsync()
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsync("/api/cafe/producto-foto/galeria/link/cambiar", null);
        if (resp.StatusCode == System.Net.HttpStatusCode.Forbidden) return (null, "Sólo un administrador puede cambiar el link.");
        if (!resp.IsSuccessStatusCode) return (null, await MensajeDeErrorAsync(resp));
        return (await resp.Content.ReadFromJsonAsync<FotosLinkDto>(), null);
    }

    public async Task<List<GaleriaFotoDto>?> GetGaleriaFotosAsync()
        => await GetAsync<List<GaleriaFotoDto>>("/api/cafe/producto-foto/galeria");

    /// <summary>Sube UNA foto a la galería (queda procesada).</summary>
    public async Task<(GaleriaFotoDto? res, string? error)> GaleriaSubirAsync(byte[] bytes, string fileName, string contentType)
    {
        await SetAuthHeaderAsync();
        using var content = new MultipartFormDataContent();
        var bc = new ByteArrayContent(bytes);
        bc.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(string.IsNullOrEmpty(contentType) ? "image/jpeg" : contentType);
        content.Add(bc, "file", string.IsNullOrEmpty(fileName) ? "foto.jpg" : fileName);
        var resp = await _http.PostAsync("/api/cafe/producto-foto/galeria/subir", content);
        if (!resp.IsSuccessStatusCode) return (null, await MensajeDeErrorAsync(resp));
        return (await resp.Content.ReadFromJsonAsync<GaleriaFotoDto>(), null);
    }

    public async Task<(GaleriaVistaPreviaDto? res, string? error)> GaleriaVistaPreviaAsync(int id, string color, int tolerancia, int suavizado, bool conAntes)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync($"/api/cafe/producto-foto/galeria/{id}/vista-previa?conAntes={conAntes.ToString().ToLowerInvariant()}",
            new { color, tolerancia, suavizado });
        if (!resp.IsSuccessStatusCode) return (null, await MensajeDeErrorAsync(resp));
        return (await resp.Content.ReadFromJsonAsync<GaleriaVistaPreviaDto>(), null);
    }

    public async Task<(GaleriaFotoDto? res, string? error)> GaleriaRetocarAsync(int id, string color, int tolerancia, int suavizado)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync($"/api/cafe/producto-foto/galeria/{id}/retocar", new { color, tolerancia, suavizado });
        if (!resp.IsSuccessStatusCode) return (null, await MensajeDeErrorAsync(resp));
        return (await resp.Content.ReadFromJsonAsync<GaleriaFotoDto>(), null);
    }

    public async Task<(ProductoFotoEstadoDto? res, string? error)> GaleriaAProductoAsync(int id, int productoId)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync($"/api/cafe/producto-foto/galeria/{id}/a-producto", new { productoId });
        if (!resp.IsSuccessStatusCode) return (null, await MensajeDeErrorAsync(resp));
        return (await resp.Content.ReadFromJsonAsync<ProductoFotoEstadoDto>(), null);
    }

    public async Task<bool> GaleriaMarcarPublicacionAsync(List<int> ids, string mla)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync("/api/cafe/producto-foto/galeria/marcar-publicacion", new { ids, mla });
        return resp.IsSuccessStatusCode;
    }

    public async Task<bool> GaleriaBorrarAsync(int id)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.DeleteAsync($"/api/cafe/producto-foto/galeria/{id}");
        return resp.IsSuccessStatusCode;
    }

    public async Task<List<PublicacionBuscadaDto>?> GaleriaBuscarPublicacionesAsync(string q)
        => await GetAsync<List<PublicacionBuscadaDto>>("/api/cafe/producto-foto/galeria/publicaciones?q=" + Uri.EscapeDataString(q));

    /// <summary>Fotos propias de los productos con esos SKU (para ofrecerlas en Publicaciones).</summary>
    public async Task<List<FotoPropiaSkuDto>?> GetFotosPropiasPorSkuAsync(IEnumerable<string> skus)
        => await GetAsync<List<FotoPropiaSkuDto>>("/api/cafe/producto-foto/por-sku?skus=" + Uri.EscapeDataString(string.Join(",", skus)));

    /// <summary>Baja una foto propia y la devuelve como data URI (para agregarla como foto nueva en MeLi).</summary>
    public async Task<string?> GetFotoPropiaDataUriAsync(string archivo)
    {
        var resp = await _http.GetAsync("/api/public/producto-foto/img/" + Uri.EscapeDataString(archivo));
        if (!resp.IsSuccessStatusCode) return null;
        var bytes = await resp.Content.ReadAsByteArrayAsync();
        var tipo = resp.Content.Headers.ContentType?.MediaType ?? "image/jpeg";
        return $"data:{tipo};base64,{Convert.ToBase64String(bytes)}";
    }

    /// <summary>Sube la foto propia bajando la imagen de un LINK (URL).</summary>
    public async Task<ProductoFotoEstadoDto?> SubirFotoProductoDesdeUrlAsync(int productoId, string url, bool combo = false)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync($"{FotoBase(productoId, combo)}/desde-url", new { url });
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadFromJsonAsync<ProductoFotoEstadoDto>();
    }

    /// <summary>Clientes cuyo CUIT matchea el del librador del e-cheq. Vacio si no hay match.</summary>
    public async Task<List<SugerenciaClienteEcheqDto>?> GetClienteSugeridoECheqAsync(int echeqId)
        => await GetAsync<List<SugerenciaClienteEcheqDto>>($"/api/cafe/cheques-banco/{echeqId}/cliente-sugerido");

    /// <summary>Asocia el e-cheq a una cobranza nueva del cliente, imputando a las facturas elegidas.
    /// Devuelve (cobranzaId, numero, error).</summary>
    public async Task<(int? cobranzaId, string? numero, string? error)> AsociarECheqACobranzaAsync(int echeqId, AsociarECheqRequest req)
    {
        if (!await SeguirConChequeAsync(req)) return (null, null, "No se guardó la cobranza.");
        try
        {
            var resp = await _http.PostAsJsonAsync($"/api/cafe/cheques-banco/{echeqId}/asociar-cobranza", req);
            if (resp.IsSuccessStatusCode)
            {
                using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                var root = doc.RootElement;
                int? cid = root.TryGetProperty("cobranzaId", out var c) ? c.GetInt32() : null;
                string? num = root.TryGetProperty("numero", out var n) ? n.GetString() : null;
                return (cid, num, null);
            }
            string err = "Error";
            try { using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                  if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err; }
            catch { }
            return (null, null, err);
        }
        catch (Exception ex) { return (null, null, ex.Message); }
    }

    public async Task<List<ImportChequeBancoResultDto>?> ImportChequesBancoAsync(IEnumerable<(string name, Stream stream)> archivos)
    {
        await SetAuthHeaderAsync();
        using var content = new MultipartFormDataContent();
        foreach (var f in archivos)
        {
            var sc = new StreamContent(f.stream);
            sc.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
            content.Add(sc, "files", f.name);
        }
        var resp = await _http.PostAsync("/api/cafe/cheques-banco/import", content);
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadFromJsonAsync<List<ImportChequeBancoResultDto>>();
    }

    // === Sellos propios del cierre de la venta (01/12/2026) ===
    private record SellosGuardadosResp(string? Sellos);
    public async Task<string?> GetSellosGuardadosAsync()
        => (await GetAsync<SellosGuardadosResp>("/api/cafe/ventas/sellos-guardados"))?.Sellos;
    public async Task<string?> GuardarSellosGuardadosAsync(string? sellos)
        => (await PutAsync<SellosGuardadosResp>("/api/cafe/ventas/sellos-guardados", new { sellos }))?.Sellos;

    // === Preparacion de Pedidos (2026-05-19) ===
    public async Task<List<CafePreparacionVentaDto>?> GetCafePreparacionAsync(int dias = 7)
        => await GetAsync<List<CafePreparacionVentaDto>>($"/api/cafe/ventas/preparacion?dias={dias}");

    public async Task<bool> CambiarEstadoPreparacionAsync(int id, CafeCambiarEstadoPreparacionRequest req)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PatchAsJsonAsync($"/api/cafe/ventas/{id}/estado-preparacion", req);
        return resp.IsSuccessStatusCode;
    }

    /// <summary>10/11/2026: "tengo esta venta abierta para modificar" (cartel rojo OJO en Preparación).</summary>
    public async Task MarcarEditandoVentaAsync(int id)
    {
        try { await SetAuthHeaderAsync(); using var r = await _http.PostAsync($"/api/cafe/ventas/{id}/editando", null); } catch { }
    }

    /// <summary>10/11/2026: cerré la venta sin guardar → se saca el cartel rojo.</summary>
    public async Task SoltarEditandoVentaAsync(int id)
    {
        try { await SetAuthHeaderAsync(); using var r = await _http.DeleteAsync($"/api/cafe/ventas/{id}/editando"); } catch { }
    }

    /// <summary>10/11/2026: "Entendido" del aviso amarillo de qué cambió el pedido.</summary>
    public async Task<bool> CambioVistoPreparacionAsync(int id)
    {
        try { await SetAuthHeaderAsync(); using var r = await _http.PostAsync($"/api/cafe/ventas/preparacion/{id}/cambio-visto", null); return r.IsSuccessStatusCode; }
        catch { return false; }
    }

    /// <summary>Oculta UNA venta del tablero de Preparacion (la venta y el PDF en Drive siguen intactos).</summary>
    public async Task<bool> OcultarPreparacionAsync(int id, string? operador = null)
    {
        await SetAuthHeaderAsync();
        var q = string.IsNullOrWhiteSpace(operador) ? "" : "?operador=" + Uri.EscapeDataString(operador);
        var resp = await _http.PostAsync($"/api/cafe/ventas/preparacion/ocultar/{id}{q}", null);
        return resp.IsSuccessStatusCode;
    }

    // 14/10/2026: sacados del tablero, buscar para traer y traer con quién.
    public async Task<List<string>> GetOperadoresPreparacionAsync()
        => await GetAsync<List<string>>("/api/cafe/ventas/preparacion/operadores") ?? new();
    public async Task<List<PrepVentaChicaDto>> GetSacadosDelTableroAsync(int dias = 7)
        => await GetAsync<List<PrepVentaChicaDto>>($"/api/cafe/ventas/preparacion/sacados?dias={dias}") ?? new();
    public async Task<List<PrepVentaChicaDto>> BuscarParaTableroAsync(string q)
        => await GetAsync<List<PrepVentaChicaDto>>($"/api/cafe/ventas/preparacion/buscar?q={Uri.EscapeDataString(q)}") ?? new();
    public async Task<(bool ok, string? error)> TraerAlTableroAsync(int id, string operador)
    {
        try
        {
            await SetAuthHeaderAsync();
            var resp = await _http.PostAsync($"/api/cafe/ventas/preparacion/traer/{id}?operador={Uri.EscapeDataString(operador)}", null);
            return resp.IsSuccessStatusCode ? (true, null) : (false, await ExtraerError(resp));
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    /// <summary>Oculta TODAS las ventas que estan en el tablero ahora. Devuelve cuantas oculto.</summary>
    public async Task<int> LimpiarTableroPreparacionAsync(int dias = 7)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsync($"/api/cafe/ventas/preparacion/limpiar-tablero?dias={dias}", null);
        if (!resp.IsSuccessStatusCode) return 0;
        var data = await resp.Content.ReadFromJsonAsync<LimpiarTableroResponse>();
        return data?.ocultas ?? 0;
    }
    private record LimpiarTableroResponse(int ocultas);

    /// <summary>Lista las ventas ya MARCADAS COMO LISTO/EN_CAMINO/ENTREGADO — para la sección
    /// colapsable "Ya armados" del tablero. Rango: hoy / ayer / 7d / 30d / todos.</summary>
    public async Task<List<CafePreparacionVentaDto>?> GetCafePreparacionArmadosAsync(string rango = "7d")
        => await GetAsync<List<CafePreparacionVentaDto>>($"/api/cafe/ventas/preparacion/armados?rango={rango}");

    // ─── Camino al picking (2026-08-02) ───
    /// <summary>Crea una lista de picking CONGELADA sumando los productos de los pedidos tildados.</summary>
    public async Task<PickingCrearResult?> CrearPickingAsync(List<int> ventaIds, string? operador)
        => await PostAsync<PickingCrearResult>("/api/cafe/picking/crear", new { ventaIds, operador });

    /// <summary>Devuelve el celu del deposito habilitado (o Registrado=false si no hay).</summary>
    public async Task<PickingDispositivoDto?> GetPickingDispositivoAsync()
        => await GetAsync<PickingDispositivoDto>("/api/cafe/picking/dispositivo");

    /// <summary>"Olvida" el celu del deposito actual (para cambiar de aparato).</summary>
    public async Task<bool> OlvidarPickingDispositivoAsync()
        => await DeleteAsync("/api/cafe/picking/dispositivo");

    // ─── 2026-09-21: página "Órdenes MeLi · Depósito" (listado + ficha grande, sin plata) ───
    public async Task<MeliDepoListado?> GetMeliDepoOrdenesAsync(int dias, int? cuenta, string? envio, string? estado, string? q)
    {
        var url = $"/api/meli-deposito/ordenes?dias={dias}";
        if (cuenta.HasValue) url += $"&cuenta={cuenta}";
        if (!string.IsNullOrEmpty(envio)) url += $"&envio={envio}";
        if (!string.IsNullOrEmpty(estado)) url += $"&estado={estado}";
        if (!string.IsNullOrWhiteSpace(q)) url += $"&q={Uri.EscapeDataString(q.Trim())}";
        return await GetAsync<MeliDepoListado>(url);
    }

    public async Task<MeliDepoFicha?> GetMeliDepoFichaAsync(long numero)
        => await GetAsync<MeliDepoFicha>($"/api/meli-deposito/ficha/{numero}");

    /// <summary>Escanea una etiqueta de venta MeLi (Flex/Correo) y trae su ficha.</summary>
    public async Task<MeliDepoFicha?> EscanearMeliDepoAsync(string code)
        => await PostAsync<MeliDepoFicha>("/api/meli-deposito/escanear", new { code });

    // ─── 2026-06-03: Config del modo nuevo de fichada (piloto WiFi + GPS) ───
    public record ConfigFichadaDto(bool ActivarModoNuevo, string? Wifi1Ip, string? Wifi1Label,
        string? Wifi2Ip, string? Wifi2Label, bool RequiereHuella, bool LoguearGps,
        bool BloquearPorGps, decimal? NegocioLat, decimal? NegocioLon, int RadioMetros,
        DateTime? UpdatedAt, string? UpdatedBy);

    public async Task<ConfigFichadaDto?> GetConfigFichadaAsync()
        => await GetAsync<ConfigFichadaDto>("/api/horas-extras/admin/config-fichada");

    public class UpdateConfigFichadaRequest
    {
        public bool? ActivarModoNuevo { get; set; }
        public string? Wifi1Ip { get; set; }
        public string? Wifi1Label { get; set; }
        public string? Wifi2Ip { get; set; }
        public string? Wifi2Label { get; set; }
        public bool? RequiereHuella { get; set; }
        public bool? LoguearGps { get; set; }
        public bool? BloquearPorGps { get; set; }
        public decimal? NegocioLat { get; set; }
        public decimal? NegocioLon { get; set; }
        public int? RadioMetros { get; set; }
        public string? UpdatedBy { get; set; }
    }

    // ─── 2026-06-27: toda la fichada por empleado (WiFi, GPS, kiosco, solo-info) en una pantalla ───
    public record EmpleadoPilotoDto(int Id, string Nombre, bool ProbarWifi, bool ProbarGps, bool Kiosco, bool SoloInfo, bool KioscoPersonal);
    public async Task<List<EmpleadoPilotoDto>?> GetEmpleadosPilotoAsync()
        => await GetAsync<List<EmpleadoPilotoDto>>("/api/horas-extras/admin/config-fichada/empleados-piloto");
    /// <summary>Setea uno o varios flags del empleado. Pasá null en el que no querés tocar.</summary>
    public async Task<bool> SetEmpleadoPilotoAsync(int id, bool? wifi = null, bool? gps = null, bool? kiosco = null, bool? soloInfo = null, bool? kioscoPersonal = null)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PutAsJsonAsync($"/api/horas-extras/admin/config-fichada/empleados-piloto/{id}",
            new { Wifi = wifi, Gps = gps, Kiosco = kiosco, SoloInfo = soloInfo, KioscoPersonal = kioscoPersonal });
        return resp.IsSuccessStatusCode;
    }
    public async Task<(ConfigFichadaDto? cfg, string? error)> UpdateConfigFichadaAsync(UpdateConfigFichadaRequest req)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PutAsJsonAsync("/api/horas-extras/admin/config-fichada", req);
        if (!resp.IsSuccessStatusCode)
        {
            var body = await resp.Content.ReadAsStringAsync();
            return (null, body);
        }
        return (await resp.Content.ReadFromJsonAsync<ConfigFichadaDto>(), null);
    }
    public async Task<string?> GetMiIpFichadaAsync()
    {
        var d = await GetAsync<MiIpResponse>("/api/horas-extras/admin/config-fichada/mi-ip");
        return d?.Ip;
    }
    private record MiIpResponse(string? Ip);

    /// <summary>Marca una venta como impresa (chip "Impreso hace X min" en la card).</summary>
    public async Task<bool> MarcarImpresaAsync(int id)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsync($"/api/cafe/ventas/{id}/marcar-impresa", null);
        return resp.IsSuccessStatusCode;
    }

    /// <summary>URL del endpoint para imprimir PDF combinado de varias ventas. Para usar con un &lt;a target="_blank"&gt;.</summary>
    public string GetImprimirPdfCombinadoUrl(IEnumerable<int> ids)
        => $"/api/cafe/ventas/imprimir-pdf-combinado?ids={string.Join(",", ids)}&inline=true";

    // 2026-11-16: con los remitos de alquiler tildados en el tablero (van al final del mismo PDF)
    public string GetImprimirPdfCombinadoUrl(IEnumerable<int> ids, IEnumerable<int> alquileres)
        => $"/api/cafe/ventas/imprimir-pdf-combinado?ids={string.Join(",", ids)}&alq={string.Join(",", alquileres)}&inline=true";

    // 2026-11-16: alquileres en "Pedidos para armar"
    public async Task<List<AlqTableroItemDto>?> GetAlqTableroAsync(string estado, string? rango = null)
        => await GetAsync<List<AlqTableroItemDto>>($"/api/deposito-tareas/alquileres-tablero?estado={estado}&rango={rango}");
    public async Task MarcarAlqArmadoAsync(int tareaId)
        => await PostAsync<object>($"/api/deposito-tareas/{tareaId}/armado", new { });
    public async Task VolverAlqAArmarAsync(int tareaId)
        => await PostAsync<object>($"/api/deposito-tareas/{tareaId}/volver", new { });

    // === Preventas (admin) ===
    public async Task<List<CafePreventaAdminDto>?> GetCafePreventasAdminAsync(string estado = "pendiente")
        => await GetAsync<List<CafePreventaAdminDto>>($"/api/preventas/admin?estado={Uri.EscapeDataString(estado)}");

    public async Task<CafePreventaDetalleDto?> GetCafePreventaDetalleAsync(int id)
        => await GetAsync<CafePreventaDetalleDto>($"/api/preventas/admin/{id}");

    public async Task<int> GetCafePreventasPendientesCountAsync()
    {
        var r = await GetAsync<PendientesCountDto>("/api/preventas/admin/pendientes-count");
        return r?.count ?? 0;
    }

    public async Task<bool> MarcarPreventaProcesadaAsync(int id)
    {
        await SetAuthHeaderAsync();
        var r = await _http.PostAsync($"/api/preventas/admin/{id}/marcar-procesada", null);
        return r.IsSuccessStatusCode;
    }

    public async Task<bool> CancelarPreventaAsync(int id)
    {
        await SetAuthHeaderAsync();
        var r = await _http.PostAsync($"/api/preventas/admin/{id}/cancelar", null);
        return r.IsSuccessStatusCode;
    }

    public async Task<bool> ReabrirPreventaAsync(int id)
    {
        await SetAuthHeaderAsync();
        var r = await _http.PostAsync($"/api/preventas/admin/{id}/reabrir", null);
        return r.IsSuccessStatusCode;
    }

    public async Task<bool> VincularPreventaVentaAsync(int preventaId, int ventaId)
    {
        await SetAuthHeaderAsync();
        var r = await _http.PostAsJsonAsync($"/api/preventas/admin/{preventaId}/vincular-venta", new { VentaId = ventaId });
        return r.IsSuccessStatusCode;
    }

    public async Task<List<CafePreventaVendedorDto>?> GetCafePreventaVendedoresAsync()
        => await GetAsync<List<CafePreventaVendedorDto>>("/api/preventas/admin/vendedores");

    private record PendientesCountDto(int count);

    /// <summary>Lista de clientes con saldo pendiente (deudores), ordenada por venta más antigua primero.</summary>
    // 2026-08-24: manda por mail el resumen de deuda de un cliente (desde "¿Quién me debe?").
    public record EnviarSaldoResultDto(bool Ok, string? Error);

    public record PreviewSaldoDto(string Asunto, string Cuerpo);

    // 2026-08-24: UN mail con el total de varias cuentas (sucursales del mismo cliente).
    public async Task<PreviewSaldoDto?> PreviewSaldoGrupoAsync(IEnumerable<int> clienteIds)
        => await GetAsync<PreviewSaldoDto>($"/api/cafe/clientes/enviar-saldo-grupo/preview?ids={string.Join(",", clienteIds)}");

    public async Task<EnviarSaldoResultDto?> EnviarSaldoGrupoAsync(List<int> clienteIds, string? email)
        => await PostAsync<EnviarSaldoResultDto>("/api/cafe/clientes/enviar-saldo-grupo",
            new { clienteIds, email });

    public async Task<PreviewSaldoDto?> PreviewSaldoClienteAsync(int clienteId)
        => await GetAsync<PreviewSaldoDto>($"/api/cafe/clientes/{clienteId}/enviar-saldo/preview");

    public async Task<EnviarSaldoResultDto?> EnviarSaldoClienteAsync(int clienteId, string? email)
        => await PostAsync<EnviarSaldoResultDto>($"/api/cafe/clientes/{clienteId}/enviar-saldo", new { email });

    public async Task<List<ClienteSaldoPendienteDto>?> GetCafeClientesSaldosPendientesAsync()
        => await GetAsync<List<ClienteSaldoPendienteDto>>("/api/cafe/clientes/saldos-pendientes");

    /// <summary>Manda AHORA por Telegram el resumen de deudas (el mismo que sale cada mañana a las 8).</summary>
    public async Task<ResultadoEnvioDeudoresDto?> EnviarDeudoresAhoraAsync()
        => await PostAsync<ResultadoEnvioDeudoresDto>("/api/cafe/clientes/deudores-diario/enviar-ahora", new { });

    /// <summary>2026-06-06: ventas ocasionales (sin cliente del catálogo) con saldo pendiente.</summary>
    public async Task<List<VentaOcasionalSaldoDto>?> GetCafeVentasOcasionalesSaldosAsync()
        => await GetAsync<List<VentaOcasionalSaldoDto>>("/api/cafe/clientes/saldos-ocasionales");

    /// <summary>Token publico del panel de saldos de clientes — para compartir link sin login.</summary>
    public async Task<string?> GetCafeClientesPanelPublicTokenAsync()
    {
        await SetAuthHeaderAsync();
        var resp = await _http.GetAsync("/api/cafe/clientes/saldos-pendientes/public-token");
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return null; }
        if (!resp.IsSuccessStatusCode) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            if (doc.RootElement.TryGetProperty("token", out var t)) return t.GetString();
        }
        catch { }
        return null;
    }

    /// <summary>Regenera el token publico del panel de saldos (invalida el anterior).</summary>
    public async Task<string?> RegenerateCafeClientesPanelPublicTokenAsync()
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsync("/api/cafe/clientes/saldos-pendientes/public-token/regenerate", null);
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return null; }
        if (!resp.IsSuccessStatusCode) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            if (doc.RootElement.TryGetProperty("token", out var t)) return t.GetString();
        }
        catch { }
        return null;
    }

    /// <summary>Descarga Excel de cuentas corrientes de los clientes seleccionados (o todos los deudores si la lista está vacía).</summary>
    public async Task<byte[]?> ExportSaldosPendientesExcelAsync(List<int>? clienteIds)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync("/api/cafe/clientes/saldos-pendientes/excel",
            new { ClienteIds = clienteIds });
        if (resp.IsSuccessStatusCode) return await resp.Content.ReadAsByteArrayAsync();
        return null;
    }

    /// <summary>Devuelve los bytes del PDF de una venta Café (cotización/proforma) o null si fallo.</summary>
    /// <summary>Descarga el PDF "Recibo de Visita por Cobranza" — para imprimir cuando el
    /// repartidor va solo a cobrar un comprobante antiguo.</summary>
    public async Task<(byte[]? bytes, string? error)> GetCafeVentaReciboVisitaPdfAsync(int id)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.GetAsync($"/api/cafe/ventas/{id}/recibo-visita.pdf");
        if (!resp.IsSuccessStatusCode) return (null, $"HTTP {(int)resp.StatusCode}");
        return (await resp.Content.ReadAsByteArrayAsync(), null);
    }

    // ── 27/11/2026: "Mandar a cobrar" (cobranza asignada a un repartidor) ──
    private static string CobQs(params (string k, int? v)[] ps)
        => string.Join("&", ps.Where(p => p.v.HasValue && p.v.Value > 0).Select(p => $"{p.k}={p.v}").DefaultIfEmpty("x=0"));

    public async Task<CobPrepararDto?> CobPrepararAsync(int? clienteId, int? ventaId)
        => await GetAsync<CobPrepararDto>("/api/cafe/cobranza-visitas/preparar?" + CobQs(("clienteId", clienteId), ("ventaId", ventaId)));

    public async Task<(CobMandarResult? res, string? error)> CobMandarAsync(CobMandarRequest req)
    {
        await SetAuthHeaderAsync();
        try
        {
            var resp = await _http.PostAsJsonAsync("/api/cafe/cobranza-visitas", req);
            if (resp.IsSuccessStatusCode) return (await resp.Content.ReadFromJsonAsync<CobMandarResult>(), null);
            try { var err = await resp.Content.ReadFromJsonAsync<ErrorResp>(); return (null, err?.Error ?? "No se pudo mandar"); }
            catch { return (null, $"No se pudo mandar (HTTP {(int)resp.StatusCode})"); }
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    public async Task<(bool ok, string? error)> CobCancelarAsync(int stopId)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.DeleteAsync($"/api/cafe/cobranza-visitas/{stopId}");
        if (resp.IsSuccessStatusCode) return (true, null);
        try { var err = await resp.Content.ReadFromJsonAsync<ErrorResp>(); return (false, err?.Error ?? "No se pudo cancelar"); }
        catch { return (false, "No se pudo cancelar"); }
    }

    public async Task<List<CobAbiertaDto>?> CobAbiertasAsync()
        => await GetAsync<List<CobAbiertaDto>>("/api/cafe/cobranza-visitas/abiertas");

    public async Task<List<CobDeudorDto>?> CobDeudoresAsync(DateTime fecha)
        => await GetAsync<List<CobDeudorDto>>($"/api/cafe/cobranza-visitas/deudores?fecha={fecha:yyyy-MM-dd}");

    public async Task<(byte[]? bytes, string? error)> CobReciboPdfAsync(int? stopId, int? clienteId, int? ventaId, bool todas = true)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.GetAsync("/api/cafe/cobranza-visitas/recibo.pdf?" + CobQs(("stopId", stopId), ("clienteId", clienteId), ("ventaId", ventaId)) + "&todas=" + (todas ? "true" : "false"));
        if (resp.IsSuccessStatusCode) return (await resp.Content.ReadAsByteArrayAsync(), null);
        try { var err = await resp.Content.ReadFromJsonAsync<ErrorResp>(); return (null, err?.Error ?? "No se pudo generar el recibo"); }
        catch { return (null, $"HTTP {(int)resp.StatusCode}"); }
    }

    public async Task<(byte[]? bytes, string? error)> GetCafeVentaPdfAsync(int id)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.GetAsync($"/api/cafe/ventas/{id}/pdf");
        if (resp.StatusCode == HttpStatusCode.Unauthorized)
        {
            await HandleUnauthorizedAsync();
            return (null, "Sesión expirada");
        }
        if (resp.IsSuccessStatusCode)
            return (await resp.Content.ReadAsByteArrayAsync(), null);
        var body = await resp.Content.ReadAsStringAsync();
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var err))
                return (null, err.GetString());
        }
        catch { }
        return (null, body);
    }

    public async Task<CafeCotizadoDto?> CotizarCafeAsync(CafeCotizarRequest request)
        => await PostAsync<CafeCotizadoDto>("/api/cafe/ventas/cotizar", request);

    public async Task<CafeVentaDto?> CreateCafeVentaAsync(CreateCafeVentaRequest request)
        => await PostAsync<CafeVentaDto>("/api/cafe/ventas", request);

    // ── 2026-07-14: Borradores de venta COMPARTIDOS (servidor, hasta 10) ──
    public async Task<List<BorradorServerDto>?> ListBorradoresAsync()
        => await GetAsync<List<BorradorServerDto>>("/api/cafe/borradores");

    /// <summary>Crea un borrador. Devuelve (id, full): full=true si ya hay 10 (no se creó).</summary>
    public async Task<(int? id, bool full)> CreateBorradorAsync(SaveBorradorRequest req)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync("/api/cafe/borradores", req);
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return (null, false); }
        if (resp.StatusCode == HttpStatusCode.Conflict) return (null, true);
        if (!resp.IsSuccessStatusCode) return (null, false);
        try
        {
            var doc = await resp.Content.ReadFromJsonAsync<Dictionary<string, System.Text.Json.JsonElement>>();
            if (doc != null && doc.TryGetValue("id", out var idEl) && idEl.TryGetInt32(out var id)) return (id, false);
        }
        catch { }
        return (null, false);
    }

    public async Task<bool> UpdateBorradorAsync(int id, SaveBorradorRequest req)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PutAsJsonAsync($"/api/cafe/borradores/{id}", req);
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return false; }
        return resp.IsSuccessStatusCode;
    }

    public async Task<bool> DeleteBorradorAsync(int id)
        => await DeleteAsync($"/api/cafe/borradores/{id}");

    /// <summary>Asegura que la venta tenga un PublicToken (lo genera si no tiene)
    /// y devuelve el token, asi el frontend puede armar la URL publica.</summary>
    public async Task<string?> EnsurePublicTokenAsync(int id)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsync($"/api/cafe/ventas/{id}/ensure-public-token", null);
        if (resp.StatusCode == HttpStatusCode.Unauthorized)
        {
            await HandleUnauthorizedAsync();
            return null;
        }
        if (!resp.IsSuccessStatusCode) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            if (doc.RootElement.TryGetProperty("token", out var t)) return t.GetString();
        }
        catch { }
        return null;
    }

    /// <summary>Manda el comprobante por email al destinatario indicado (con PDF adjunto).
    /// publicUrl: si esta seteada, se agrega como "Ver online: {url}" al final del body.</summary>
    public async Task<(bool sent, string? error)> SendCafeVentaEmailAsync(int id, string to, string? subject = null, string? body = null, string? publicUrl = null)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync($"/api/cafe/ventas/{id}/send-email", new { To = to, Subject = subject, Body = body, PublicUrl = publicUrl });
        if (resp.StatusCode == HttpStatusCode.Unauthorized)
        {
            await HandleUnauthorizedAsync();
            return (false, "Sesión expirada");
        }
        var content = await resp.Content.ReadAsStringAsync();
        if (resp.IsSuccessStatusCode) return (true, null);
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(content);
            if (doc.RootElement.TryGetProperty("error", out var err)) return (false, err.GetString());
        }
        catch { }
        return (false, content);
    }

    /// <summary>Manda el comprobante por WhatsApp via el container vinculado (con PDF adjunto).</summary>
    public async Task<(bool sent, string? error)> SendCafeVentaWhatsappInternoAsync(int id, string phone, string? caption = null)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync($"/api/cafe/ventas/{id}/send-whatsapp-interno", new { Phone = phone, Caption = caption });
        if (resp.StatusCode == HttpStatusCode.Unauthorized)
        {
            await HandleUnauthorizedAsync();
            return (false, "Sesión expirada");
        }
        var content = await resp.Content.ReadAsStringAsync();
        if (resp.IsSuccessStatusCode) return (true, null);
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(content);
            if (doc.RootElement.TryGetProperty("error", out var err)) return (false, err.GetString());
        }
        catch { }
        return (false, content);
    }

    // ═══ 2026-08-20: envío del comprobante al cliente (cola + cartelitos del listado) ═══

    /// <summary>Anota el envío del comprobante por un canal ("EMAIL" / "WHATSAPP"). Por defecto
    /// queda en la cola y sale a los minutos configurados (así se puede corregir la venta antes);
    /// con inmediato=true sale ahora mismo. Devuelve el estado del envío para pintarlo en pantalla.</summary>
    public async Task<(bool ok, string? error, CafeVentaEnvioDto? envio)> ProgramarEnvioVentaAsync(
        int ventaId, string canal, string destino, string? lineaPhoneId = null,
        bool automatico = false, bool inmediato = false,
        string? mensaje = null, string? mensajeAparte = null)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync($"/api/cafe/ventas/{ventaId}/envios",
            new { Canal = canal, Destino = destino, LineaPhoneId = lineaPhoneId, Automatico = automatico,
                  Inmediato = inmediato, Mensaje = mensaje, MensajeAparte = mensajeAparte });
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return (false, "Sesión expirada", null); }
        return await LeerRespuestaEnvioAsync(resp);
    }

    /// <summary>Frena un envío que todavía no salió.</summary>
    public async Task<(bool ok, string? error)> CancelarEnvioVentaAsync(int ventaId, string canal)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsync($"/api/cafe/ventas/{ventaId}/envios/{canal}/cancelar", null);
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return (false, "Sesión expirada"); }
        var (ok, error, _) = await LeerRespuestaEnvioAsync(resp);
        return (ok, error);
    }

    /// <summary>Manda ya un envío que estaba esperando, sin aguantar los minutos que faltan.</summary>
    public async Task<(bool ok, string? error, CafeVentaEnvioDto? envio)> EnviarAhoraVentaAsync(int ventaId, string canal)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsync($"/api/cafe/ventas/{ventaId}/envios/{canal}/ahora", null);
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return (false, "Sesión expirada", null); }
        return await LeerRespuestaEnvioAsync(resp);
    }

    private static async Task<(bool ok, string? error, CafeVentaEnvioDto? envio)> LeerRespuestaEnvioAsync(HttpResponseMessage resp)
    {
        var content = await resp.Content.ReadAsStringAsync();
        CafeVentaEnvioDto? envio = null;
        string? error = null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(content);
            if (doc.RootElement.TryGetProperty("envio", out var e))
                envio = System.Text.Json.JsonSerializer.Deserialize<CafeVentaEnvioDto>(e.GetRawText(),
                    new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (doc.RootElement.TryGetProperty("error", out var err)) error = err.GetString();
        }
        catch { }
        if (resp.IsSuccessStatusCode) return (true, null, envio);
        return (false, error ?? content, envio);
    }

    /// <summary>Cuántos minutos espera un envío antes de salir (0 = al toque).</summary>
    public async Task<int> GetDemoraEnvioAsync()
    {
        await SetAuthHeaderAsync();
        try
        {
            var resp = await _http.GetAsync("/api/cafe/ventas/envios/demora");
            if (!resp.IsSuccessStatusCode) return 5;
            using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            return doc.RootElement.TryGetProperty("minutos", out var m) ? m.GetInt32() : 5;
        }
        catch { return 5; }
    }

    public async Task<bool> SetDemoraEnvioAsync(int minutos)
    {
        await SetAuthHeaderAsync();
        try
        {
            var resp = await _http.PostAsync($"/api/cafe/ventas/envios/demora?minutos={minutos}", null);
            return resp.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    /// <summary>Semáforo de la ventana de 24 hs de Meta: dice si a ese número se le puede mandar
    /// por WhatsApp HOY por esa línea. Es el mismo cálculo del "🟢 le podés escribir".</summary>
    public async Task<(bool abierta, DateTime? ultimoEntranteAt, int minutosRestantes)> GetVentanaWhatsAppAsync(
        string numero, string? lineaPhoneId = null)
    {
        await SetAuthHeaderAsync();
        try
        {
            var url = $"/api/cafe/ventas/envios/ventana-whatsapp?numero={Uri.EscapeDataString(numero)}";
            if (!string.IsNullOrWhiteSpace(lineaPhoneId)) url += $"&linea={Uri.EscapeDataString(lineaPhoneId)}";
            var resp = await _http.GetAsync(url);
            if (!resp.IsSuccessStatusCode) return (false, null, 0);
            using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            var abierta = root.TryGetProperty("abierta", out var a) && a.GetBoolean();
            DateTime? ult = root.TryGetProperty("ultimoEntranteAt", out var u) && u.ValueKind != System.Text.Json.JsonValueKind.Null
                ? u.GetDateTime() : null;
            var min = root.TryGetProperty("minutosRestantes", out var mr) ? mr.GetInt32() : 0;
            return (abierta, ult, min);
        }
        catch { return (false, null, 0); }
    }

    public async Task<CafeVentaDto?> AnularCafeVentaAsync(int id)
        => await PostAsync<CafeVentaDto>($"/api/cafe/ventas/{id}/anular", new { });

    public async Task<CafeVentaDto?> RetryArcaCafeVentaAsync(int id)
        => await PostAsync<CafeVentaDto>($"/api/cafe/ventas/{id}/retry-arca", new { });

    /// <summary>Devuelve todas las FA/FB/FC que no estan autorizadas en ARCA — pendientes,
    /// rechazadas, etc — para la pantalla 'Errores ARCA'.</summary>
    public async Task<List<CafeVentaDto>?> GetCafeArcaErroresAsync()
        => await GetAsync<List<CafeVentaDto>>("/api/cafe/ventas/arca/errores");

    /// <summary>Pide al backend un payload pre-armado para duplicar el comprobante.
    /// NO crea la venta — solo devuelve los datos para llenar el modal de Nueva Venta.</summary>
    public async Task<DuplicarVentaPayloadDto?> DuplicarCafeVentaAsync(int id)
        => await PostAsync<DuplicarVentaPayloadDto>($"/api/cafe/ventas/{id}/duplicar", new { });

    /// <summary>Convierte una proforma (X o PRO) en factura real (FA/FB/FC) con CAE de ARCA.
    /// Crea una venta NUEVA, vincula a la original. Devuelve la nueva venta con su CAE.</summary>
    public async Task<CafeVentaDto?> ConvertirCafeVentaAFacturaAsync(int id, ConvertirAFacturaRequest req)
        => await PostAsync<CafeVentaDto>($"/api/cafe/ventas/{id}/convertir-a-factura", req);

    // 2026-06-09 Nota de Credito Fase 1 (TOTAL)
    public record EmitirNcRequest(string? Motivo);
    public class EmitirNcResponse
    {
        public bool ok { get; set; }
        public int? ncVentaId { get; set; }
        public string? ncNumero { get; set; }
        public string? ncTipo { get; set; }
        public string? cae { get; set; }
        public string? mensaje { get; set; }
        public string? error { get; set; }
    }
    public async Task<(EmitirNcResponse? data, string? errorMsg)> EmitirNotaCreditoAsync(int ventaId, string? motivo)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync($"/api/cafe/ventas/{ventaId}/nota-credito", new EmitirNcRequest(motivo));
            if (resp.IsSuccessStatusCode)
            {
                var data = await resp.Content.ReadFromJsonAsync<EmitirNcResponse>();
                return (data, null);
            }
            var errBody = await resp.Content.ReadAsStringAsync();
            try
            {
                var errObj = System.Text.Json.JsonSerializer.Deserialize<EmitirNcResponse>(errBody,
                    new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                return (null, errObj?.error ?? errBody);
            }
            catch { return (null, errBody); }
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    /// <summary>Genera un PDF de PREVIEW del comprobante con los datos del modal sin guardar
    /// nada en la base. Devuelve los bytes para abrir en una pestaña nueva.</summary>
    public async Task<(byte[]? bytes, string? error)> PreviewCafeVentaPdfAsync(CreateCafeVentaRequest request)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync("/api/cafe/ventas/preview-pdf", request);
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return (null, "Sesión expirada"); }
        if (resp.IsSuccessStatusCode) return (await resp.Content.ReadAsByteArrayAsync(), null);
        var body = await resp.Content.ReadAsStringAsync();
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var err))
                return (null, err.GetString());
        }
        catch { }
        return (null, body);
    }

    public async Task<CafeVentaDto?> UpdateCafeVentaFlagsAsync(int id, UpdateCafeVentaFlagsRequest req)
        => await PutAsync<CafeVentaDto>($"/api/cafe/ventas/{id}/flags", req);

    public async Task<CafeVentaDto?> UpdateCafeVentaAsync(int id, UpdateCafeVentaRequest req)
        => await PutAsync<CafeVentaDto>($"/api/cafe/ventas/{id}", req);

    public async Task<DeleteCafeVentaSettingsDto?> GetCafeDeleteSettingsAsync()
        => await GetAsync<DeleteCafeVentaSettingsDto>("/api/cafe/ventas/delete-settings");

    public async Task<List<CafeTopProductoClienteDto>?> GetCafeTopProductosByClienteAsync(int clienteId, int count = 10)
        => await GetAsync<List<CafeTopProductoClienteDto>>($"/api/cafe/ventas/top-productos-cliente/{clienteId}?count={count}");

    /// <summary>2026-06-08: marca un producto como "descartado" en las sugerencias del cliente.
    /// El producto deja de aparecer en "Más comprados" hasta que el cliente lo vuelva a comprar.</summary>
    public async Task<bool> DescartarTopProductoClienteAsync(int clienteId, int productoId)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync($"/api/cafe/ventas/top-productos-cliente/{clienteId}/descartar",
            new { ProductoId = productoId });
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return false; }
        return resp.IsSuccessStatusCode;
    }

    /// <summary>Restaura un producto descartado (vuelve a aparecer en sugerencias).
    /// Si productoId &lt;= 0 → restaura TODOS los descartados del cliente.</summary>
    public async Task<bool> RestaurarTopProductoClienteAsync(int clienteId, int productoId = 0)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync($"/api/cafe/ventas/top-productos-cliente/{clienteId}/restaurar",
            new { ProductoId = productoId });
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return false; }
        return resp.IsSuccessStatusCode;
    }

    /// <summary>Devuelve los IDs de productos descartados de un cliente (para mostrar contador).</summary>
    public async Task<List<int>?> GetCafeTopProductosDescartadosAsync(int clienteId)
        => await GetAsync<List<int>>($"/api/cafe/ventas/top-productos-cliente/{clienteId}/descartados");

    // --- Cafe: Proveedores ---
    public async Task<List<CafeProveedorDto>?> GetCafeProveedoresAsync(bool? activos = null)
    {
        var url = "/api/cafe/proveedores" + (activos == true ? "?activos=true" : "");
        return await GetAsync<List<CafeProveedorDto>>(url);
    }
    public async Task<CafeProveedorDto?> GetCafeProveedorAsync(int id)
        => await GetAsync<CafeProveedorDto>($"/api/cafe/proveedores/{id}");
    public async Task<CafeProveedorDto?> CreateCafeProveedorAsync(CreateCafeProveedorRequest req)
        => await PostAsync<CafeProveedorDto>("/api/cafe/proveedores", req);
    public async Task<CafeProveedorDto?> UpdateCafeProveedorAsync(int id, UpdateCafeProveedorRequest req)
        => await PutAsync<CafeProveedorDto>($"/api/cafe/proveedores/{id}", req);
    public async Task<bool> DeleteCafeProveedorAsync(int id)
        => await DeleteAsync($"/api/cafe/proveedores/{id}");

    // --- Cafe: Marcas ---
    public async Task<List<CafeMarcaDto>?> GetCafeMarcasAsync(bool? activos = null, int? proveedorId = null)
    {
        var qs = new List<string>();
        if (activos == true) qs.Add("activos=true");
        if (proveedorId.HasValue) qs.Add($"proveedorId={proveedorId.Value}");
        var url = "/api/cafe/marcas" + (qs.Count > 0 ? "?" + string.Join("&", qs) : "");
        return await GetAsync<List<CafeMarcaDto>>(url);
    }
    public async Task<CafeMarcaDto?> GetCafeMarcaAsync(int id)
        => await GetAsync<CafeMarcaDto>($"/api/cafe/marcas/{id}");
    public async Task<CafeMarcaDto?> CreateCafeMarcaAsync(CreateCafeMarcaRequest req)
        => await PostAsync<CafeMarcaDto>("/api/cafe/marcas", req);
    public async Task<CafeMarcaDto?> UpdateCafeMarcaAsync(int id, UpdateCafeMarcaRequest req)
        => await PutAsync<CafeMarcaDto>($"/api/cafe/marcas/{id}", req);
    public async Task<bool> DeleteCafeMarcaAsync(int id)
        => await DeleteAsync($"/api/cafe/marcas/{id}");

    // --- Cafe: Listas de precios ---
    public async Task<CafeListaPreciosPreviewDto?> GetCafeListaPreciosPreviewAsync(CafeListaPreciosFiltroRequest req)
        => await PostAsync<CafeListaPreciosPreviewDto>("/api/cafe/listas-precios/preview", req);

    // --- Cafe: Control de precios de packs (2026-09-01) ---
    public async Task<List<PackControlDto>?> ListarPacksControlAsync()
        => await GetAsync<List<PackControlDto>>("/api/cafe/packs-control");

    public async Task<bool> ActualizarPrecioPackAsync(int packId, decimal? precioAMano, bool seguirAlProducto)
    {
        var r = await PutAsync<object>($"/api/cafe/packs-control/{packId}",
            new { precioAMano, seguirAlProducto });
        return r is not null;
    }

    // --- Cafe: Listas de precios personalizadas (Fase 1) ---
    public async Task<List<ListaCustomDto>?> ListarListasCustomAsync()
        => await GetAsync<List<ListaCustomDto>>("/api/cafe/listas-custom");

    public async Task<ListaCustomDto?> GetListaCustomAsync(int id)
        => await GetAsync<ListaCustomDto>($"/api/cafe/listas-custom/{id}");

    public async Task<CrearListaCustomResponse?> CrearListaCustomAsync(CrearListaCustomRequest req)
        => await PostAsync<CrearListaCustomResponse>("/api/cafe/listas-custom", req);

    public async Task<bool> ActualizarListaCustomAsync(int id, CrearListaCustomRequest req)
    {
        var r = await PutAsync<object>($"/api/cafe/listas-custom/{id}", req);
        return r is not null;
    }

    public async Task<bool> BorrarListaCustomAsync(int id)
        => await DeleteAsync($"/api/cafe/listas-custom/{id}");

    public async Task<CrearListaCustomResponse?> DuplicarListaCustomAsync(int id)
        => await PostAsync<CrearListaCustomResponse>($"/api/cafe/listas-custom/{id}/duplicar", new { });

    // --- Fase 2: secciones + items + items disponibles ---
    public async Task<ContenidoListaCustomDto?> GetContenidoListaCustomAsync(int listaId)
        => await GetAsync<ContenidoListaCustomDto>($"/api/cafe/listas-custom/{listaId}/contenido");

    public async Task<List<ItemDisponibleDto>?> GetItemsDisponiblesAsync(string tipo, string? q = null, string? marca = null, string? categoria = null)
        => await GetAsync<List<ItemDisponibleDto>>($"/api/cafe/listas-custom/items-disponibles?tipo={Uri.EscapeDataString(tipo)}&q={Uri.EscapeDataString(q ?? "")}&marca={Uri.EscapeDataString(marca ?? "")}&categoria={Uri.EscapeDataString(categoria ?? "")}");

    public record AgregarItemsBulkResult(int Agregados, int Salteados);
    public async Task<AgregarItemsBulkResult?> AgregarItemsBulkAsync(int seccionId, List<(string Tipo, int RefId)> items)
    {
        var payload = new { items = items.Select(i => new { tipoItem = i.Tipo, refId = i.RefId }).ToList() };
        var r = await PostAsync<JsonElement>($"/api/cafe/listas-custom/secciones/{seccionId}/items-bulk", payload);
        if (r.ValueKind != JsonValueKind.Object) return null;
        var agregados = r.TryGetProperty("agregados", out var a) ? a.GetInt32() : 0;
        var salteados = r.TryGetProperty("salteados", out var s) ? s.GetInt32() : 0;
        return new AgregarItemsBulkResult(agregados, salteados);
    }

    public async Task<int?> CrearSeccionAsync(int listaId, string titulo)
    {
        var r = await PostAsync<JsonElement>($"/api/cafe/listas-custom/{listaId}/secciones", new { titulo });
        if (r.ValueKind == JsonValueKind.Object && r.TryGetProperty("id", out var idEl)) return idEl.GetInt32();
        return null;
    }

    public async Task<bool> RenombrarSeccionAsync(int seccionId, string titulo)
        => (await PutAsync<object>($"/api/cafe/listas-custom/secciones/{seccionId}", new { titulo })) is not null;

    public async Task<bool> BorrarSeccionAsync(int seccionId)
        => await DeleteAsync($"/api/cafe/listas-custom/secciones/{seccionId}");

    public async Task<bool> MoverSeccionAsync(int seccionId, string direccion)
        => (await PostAsync<object>($"/api/cafe/listas-custom/secciones/{seccionId}/mover?direccion={direccion}", new { })) is not null;

    public async Task<int?> AgregarItemAsync(int seccionId, string tipo, int refId, bool esNovedad = false, string? notas = null)
    {
        var r = await PostAsync<JsonElement>($"/api/cafe/listas-custom/secciones/{seccionId}/items",
            new { tipoItem = tipo, refId, esNovedad, notas });
        if (r.ValueKind == JsonValueKind.Object && r.TryGetProperty("id", out var idEl)) return idEl.GetInt32();
        return null;
    }

    public async Task<bool> BorrarItemListaCustomAsync(int itemId)
        => await DeleteAsync($"/api/cafe/listas-custom/items/{itemId}");

    public async Task<bool> ToggleNovedadAsync(int itemId)
        => (await PutAsync<object>($"/api/cafe/listas-custom/items/{itemId}/novedad", new { })) is not null;

    public async Task<bool> MoverItemListaCustomAsync(int itemId, string direccion)
        => (await PostAsync<object>($"/api/cafe/listas-custom/items/{itemId}/mover?direccion={direccion}", new { })) is not null;

    public async Task<bool> ReorderItemsAsync(int seccionId, List<int> itemIds)
        => (await PostAsync<object>($"/api/cafe/listas-custom/secciones/{seccionId}/reorder-items", new { itemIds })) is not null;

    public async Task<CafeConsultaResultDto?> ConsultarCafeAsync(string query)
        => await PostAsync<CafeConsultaResultDto>("/api/cafe/consultas", new CafeConsultaRequest { Query = query });

    public async Task<CafePrecioConsultaDto?> BuscarPrecioCafeAsync(string codigo, bool compuestos = false)
        => await GetAsync<CafePrecioConsultaDto>($"/api/cafe/consultas/precio?codigo={Uri.EscapeDataString(codigo)}{(compuestos ? "&compuestos=true" : "")}");

    // --- Cotejo MeLi <-> Contabilium ---
    public async Task<CotejoImportResultDto?> ImportContabiliumStagingAsync()
        => await PostAsync<CotejoImportResultDto>("/api/meli/cotejo/import-staging", new { });

    public async Task<CotejoResumenDto?> GetCotejoResumenAsync()
        => await GetAsync<CotejoResumenDto>("/api/meli/cotejo/resumen");

    public async Task<List<string>?> GetCotejoMarcasContabAsync()
        => await GetAsync<List<string>>("/api/meli/cotejo/marcas-contab");

    public async Task<List<CotejoFilaDto>?> GetCotejoListadoAsync(string categoria = "todos", string? buscar = null, int take = 200, string? marcaContab = null, string? vinculacion = null)
    {
        var qs = new List<string> { $"categoria={Uri.EscapeDataString(categoria)}", $"take={take}" };
        if (!string.IsNullOrWhiteSpace(buscar)) qs.Add($"buscar={Uri.EscapeDataString(buscar)}");
        if (!string.IsNullOrWhiteSpace(marcaContab)) qs.Add($"marcaContab={Uri.EscapeDataString(marcaContab)}");
        if (!string.IsNullOrWhiteSpace(vinculacion)) qs.Add($"vinculacion={Uri.EscapeDataString(vinculacion)}");
        return await GetAsync<List<CotejoFilaDto>>("/api/meli/cotejo/listar?" + string.Join("&", qs));
    }

    public async Task<ComboDetalleDto?> GetCotejoComboDetalleAsync(string skuCombo)
        => await GetAsync<ComboDetalleDto>($"/api/meli/cotejo/combo/{Uri.EscapeDataString(skuCombo)}");

    public async Task<CrearProductosCotejoResultDto?> CrearProductosCotejoAsync(CrearProductosCotejoRequest req)
        => await PostAsync<CrearProductosCotejoResultDto>("/api/meli/cotejo/crear-productos", req);

    public async Task<CrearKitsCotejoResultDto?> CrearKitsCotejoAsync(CrearKitsCotejoRequest req)
        => await PostAsync<CrearKitsCotejoResultDto>("/api/meli/cotejo/crear-kits", req);

    public async Task<VincularOemsResultDto?> VincularOemsAutomaticoAsync()
        => await PostAsync<VincularOemsResultDto>("/api/meli/cotejo/vincular-oems", new { });

    // --- Catalogo unificado (productos + combos + compuestos + kits + servicios) ---
    public async Task<List<CafeCatalogoItemDto>?> GetCafeCatalogoAsync()
        => await GetAsync<List<CafeCatalogoItemDto>>("/api/cafe/catalogo");

    // --- 2026-10-30: Fichas técnicas de café ---
    public async Task<List<FichaTecnicaDto>?> GetFichasTecnicasAsync()
        => await GetAsync<List<FichaTecnicaDto>>("/api/cafe/fichas-tecnicas");

    public async Task<FichaTecnicaDto?> GetFichaTecnicaAsync(int id)
        => await GetAsync<FichaTecnicaDto>($"/api/cafe/fichas-tecnicas/{id}");

    /// <summary>null si el producto todavía no tiene ficha.</summary>
    public async Task<FichaTecnicaDto?> GetFichaTecnicaPorProductoAsync(int productoId)
        => await GetAsync<FichaTecnicaDto>($"/api/cafe/fichas-tecnicas/por-producto/{productoId}");

    public async Task<List<FichaProductoCafeDto>?> GetFichaProductosCafeAsync()
        => await GetAsync<List<FichaProductoCafeDto>>("/api/cafe/fichas-tecnicas/productos");

    public async Task<FichaTecnicaDto?> CrearFichaTecnicaAsync(int? cafeProductoId, string? nombre, int? duplicarDeId)
        => await PostAsync<FichaTecnicaDto>("/api/cafe/fichas-tecnicas", new { cafeProductoId, nombre, duplicarDeId });

    public async Task<FichaTecnicaDto?> GuardarFichaTecnicaAsync(FichaTecnicaDto f)
        => await PutAsync<FichaTecnicaDto>($"/api/cafe/fichas-tecnicas/{f.Id}", f);

    public async Task<bool> BorrarFichaTecnicaAsync(int id)
        => await DeleteAsync($"/api/cafe/fichas-tecnicas/{id}");

    /// <summary>tipo = "cafe" | "etiqueta".</summary>
    public async Task<FichaTecnicaDto?> SubirFotoFichaTecnicaAsync(int id, string tipo, Stream stream, string fileName, string contentType)
    {
        await SetAuthHeaderAsync();
        using var content = new MultipartFormDataContent();
        var sc = new StreamContent(stream);
        sc.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(string.IsNullOrEmpty(contentType) ? "image/jpeg" : contentType);
        content.Add(sc, "file", fileName);
        var resp = await _http.PostAsync($"/api/cafe/fichas-tecnicas/{id}/foto/{tipo}", content);
        await ThrowIfErrorAsync(resp);
        return await resp.Content.ReadFromJsonAsync<FichaTecnicaDto>();
    }

    /// <summary>Pone la foto bajándola de un enlace pegado (también link de Google Imágenes).</summary>
    public async Task<FichaTecnicaDto?> FotoFichaTecnicaDesdeUrlAsync(int id, string tipo, string url)
        => await PostAsync<FichaTecnicaDto>($"/api/cafe/fichas-tecnicas/{id}/foto/{tipo}/desde-url", new { url });

    public async Task<FichaTecnicaDto?> QuitarFotoFichaTecnicaAsync(int id, string tipo)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.DeleteAsync($"/api/cafe/fichas-tecnicas/{id}/foto/{tipo}");
        await ThrowIfErrorAsync(resp);
        return await resp.Content.ReadFromJsonAsync<FichaTecnicaDto>();
    }

    /// <summary>Logo de arriba de las fichas (uno para todas).</summary>
    public async Task<FichaLogoDto?> GetFichaLogoAsync()
        => await GetAsync<FichaLogoDto>("/api/cafe/fichas-tecnicas/logo");

    public async Task<FichaLogoDto?> SubirFichaLogoAsync(Stream stream, string fileName, string contentType)
    {
        await SetAuthHeaderAsync();
        using var content = new MultipartFormDataContent();
        var sc = new StreamContent(stream);
        sc.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(string.IsNullOrEmpty(contentType) ? "image/png" : contentType);
        content.Add(sc, "file", fileName);
        var resp = await _http.PostAsync("/api/cafe/fichas-tecnicas/logo", content);
        await ThrowIfErrorAsync(resp);
        return await resp.Content.ReadFromJsonAsync<FichaLogoDto>();
    }

    public async Task<FichaLogoDto?> FichaLogoDesdeUrlAsync(string url)
        => await PostAsync<FichaLogoDto>("/api/cafe/fichas-tecnicas/logo/desde-url", new { url });

    /// <summary>Lista de sabores de la rueda por familia (una para todas las fichas).</summary>
    public async Task<Dictionary<string, List<string>>?> GetFichaSaboresAsync()
        => await GetAsync<Dictionary<string, List<string>>>("/api/cafe/fichas-tecnicas/sabores");

    public async Task<Dictionary<string, List<string>>?> GuardarFichaSaboresAsync(Dictionary<string, List<string>> lista)
        => await PutAsync<Dictionary<string, List<string>>>("/api/cafe/fichas-tecnicas/sabores", lista);

    public async Task<FichaLogoDto?> GuardarFichaLogoTamanoAsync(int tamano)
        => await PutAsync<FichaLogoDto>("/api/cafe/fichas-tecnicas/logo/tamano", new { tamano });

    public async Task<bool> QuitarFichaLogoAsync()
        => await DeleteAsync("/api/cafe/fichas-tecnicas/logo");

    public string GetFichaTecnicaPdfUrl(int id, bool descargar = false)
        => $"/api/cafe/fichas-tecnicas/{id}/pdf{(descargar ? "?descargar=1" : "")}";

    // --- Kits (productos compuestos / BOM) ---
    public async Task<List<CafeKitDto>?> GetCafeKitsAsync(bool? activos = null, string? categoria = null)
    {
        var qs = new List<string>();
        if (activos == true) qs.Add("activos=true");
        if (!string.IsNullOrWhiteSpace(categoria)) qs.Add($"categoria={Uri.EscapeDataString(categoria)}");
        var url = "/api/cafe/kits" + (qs.Count > 0 ? "?" + string.Join("&", qs) : "");
        return await GetAsync<List<CafeKitDto>>(url);
    }

    public async Task<CafeKitDto?> CreateCafeKitAsync(CreateCafeKitRequest req)
        => await PostAsync<CafeKitDto>("/api/cafe/kits", req);

    public async Task<CafeKitDto?> UpdateCafeKitAsync(int id, UpdateCafeKitRequest req)
        => await PutAsync<CafeKitDto>($"/api/cafe/kits/{id}", req);

    public async Task<bool> DeleteCafeKitAsync(int id)
        => await DeleteAsync($"/api/cafe/kits/{id}");

    // --- Descuentos por canal x marca ---
    public async Task<CafeDescuentoGrillaResponse?> GetDescuentosGrillaAsync()
        => await GetAsync<CafeDescuentoGrillaResponse>("/api/cafe/descuentos/grilla");

    public async Task<bool> UpsertDescuentoAsync(UpsertDescuentoRequest req)
    {
        await SetAuthHeaderAsync();
        var response = await _http.PostAsJsonAsync("/api/cafe/descuentos", req);
        if (response.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return false; }
        if (!response.IsSuccessStatusCode) await ThrowIfErrorAsync(response);
        return true;
    }

    // --- Reglas de precios ---
    public async Task<CafeReglasPreciosResponse?> GetReglasPreciosAsync()
        => await GetAsync<CafeReglasPreciosResponse>("/api/cafe/reglas-precios");

    public async Task<bool> UpsertReglaPrecioAsync(UpsertReglaPrecioRequest req)
    {
        await SetAuthHeaderAsync();
        var response = await _http.PostAsJsonAsync("/api/cafe/reglas-precios", req);
        if (response.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return false; }
        if (!response.IsSuccessStatusCode) await ThrowIfErrorAsync(response);
        return true;
    }

    public async Task<bool> DeleteReglaPrecioAsync(int id)
        => await DeleteAsync($"/api/cafe/reglas-precios/{id}");

    public async Task<byte[]?> ExportCafeListaPreciosExcelAsync(CafeListaPreciosFiltroRequest req)
    {
        await SetAuthHeaderAsync();
        var response = await _http.PostAsJsonAsync("/api/cafe/listas-precios/export-excel", req);
        if (response.IsSuccessStatusCode) return await response.Content.ReadAsByteArrayAsync();
        await ThrowIfErrorAsync(response);
        return null;
    }

    public async Task<byte[]?> ExportCafeListaPreciosPdfAsync(CafeListaPreciosFiltroRequest req)
    {
        await SetAuthHeaderAsync();
        var response = await _http.PostAsJsonAsync("/api/cafe/listas-precios/export-pdf", req);
        if (response.IsSuccessStatusCode) return await response.Content.ReadAsByteArrayAsync();
        await ThrowIfErrorAsync(response);
        return null;
    }

    /// <summary>Excel con los productos vendidos en el rango de fechas, agrupados + hoja con detalle.</summary>
    public async Task<byte[]?> ExportCafeProductosVendidosAsync(DateTime desde, DateTime hasta)
    {
        await SetAuthHeaderAsync();
        var url = $"/api/cafe/ventas/export/productos-vendidos?desde={desde:yyyy-MM-dd}&hasta={hasta:yyyy-MM-dd}";
        var response = await _http.GetAsync(url);
        if (response.IsSuccessStatusCode) return await response.Content.ReadAsByteArrayAsync();
        await ThrowIfErrorAsync(response);
        return null;
    }

    // --- Cafe: Compras ---
    public async Task<List<CafeCompraDto>?> GetCafeComprasAsync(DateTime? from = null, DateTime? to = null, string? estado = null, int? proveedorId = null)
    {
        var qs = new List<string>();
        if (from.HasValue) qs.Add($"from={from.Value:yyyy-MM-dd}");
        if (to.HasValue) qs.Add($"to={to.Value:yyyy-MM-dd}");
        if (!string.IsNullOrEmpty(estado)) qs.Add($"estado={Uri.EscapeDataString(estado)}");
        if (proveedorId.HasValue) qs.Add($"proveedorId={proveedorId.Value}");
        var url = "/api/cafe/compras" + (qs.Count > 0 ? "?" + string.Join("&", qs) : "");
        return await GetAsync<List<CafeCompraDto>>(url);
    }
    public async Task<CafeCompraDto?> GetCafeCompraAsync(int id)
        => await GetAsync<CafeCompraDto>($"/api/cafe/compras/{id}");
    public async Task<CafeCompraDto?> CreateCafeCompraAsync(CreateCafeCompraRequest req)
        => await PostAsync<CafeCompraDto>("/api/cafe/compras", req);
    public async Task<CafeCompraDto?> UpdateCafeCompraAsync(int id, UpdateCafeCompraRequest req)
        => await PutAsync<CafeCompraDto>($"/api/cafe/compras/{id}", req);
    public async Task<bool> DeleteCafeCompraAsync(int id)
        => await DeleteAsync($"/api/cafe/compras/{id}");
    public async Task<CafeCompraDto?> ConfirmarCafeCompraAsync(int id)
        => await PostAsync<CafeCompraDto>($"/api/cafe/compras/{id}/confirmar", new { });
    public async Task<CafeCompraDto?> PagarCafeCompraAsync(int id)
        => await PostAsync<CafeCompraDto>($"/api/cafe/compras/{id}/pagar", new { });
    public async Task<CafeCompraDto?> AnularCafeCompraAsync(int id)
        => await PostAsync<CafeCompraDto>($"/api/cafe/compras/{id}/anular", new { });

    public async Task<bool> DeleteCafeVentaAsync(int id, string password)
    {
        await SetAuthHeaderAsync();
        var response = await _http.PostAsJsonAsync($"/api/cafe/ventas/{id}/delete", new { password });
        if (response.IsSuccessStatusCode) return true;
        await ThrowIfErrorAsync(response);
        return false;
    }

    public async Task<bool> RecuperarCafeVentaAsync(int id, string password)
    {
        await SetAuthHeaderAsync();
        var response = await _http.PostAsJsonAsync($"/api/cafe/ventas/{id}/recuperar", new { password });
        if (response.IsSuccessStatusCode) return true;
        await ThrowIfErrorAsync(response);
        return false;
    }

    public async Task<int> BulkDeleteCafeVentasAsync(List<int> ids, string password)
    {
        await SetAuthHeaderAsync();
        var response = await _http.PostAsJsonAsync("/api/cafe/ventas/bulk-delete", new { ids, password });
        if (response.IsSuccessStatusCode)
        {
            var json = await response.Content.ReadFromJsonAsync<BulkDeleteResponse>();
            return json?.Deleted ?? 0;
        }
        await ThrowIfErrorAsync(response);
        return 0;
    }

    private class BulkDeleteResponse { public int Deleted { get; set; } }

    // --- Cafe: Combos ---
    public async Task<List<CafeComboDto>?> GetCafeCombosAsync(bool? activos = null)
    {
        var url = "/api/cafe/combos" + (activos == true ? "?activos=true" : "");
        return await GetAsync<List<CafeComboDto>>(url);
    }

    // 2026-06-18: toggle individual de EsCompuesto (Compuesto <-> Combo MeLi) sin reenviar items.
    public async Task<bool> SetEsCompuestoAsync(int comboId, bool esCompuesto)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PatchAsJsonAsync($"/api/cafe/combos/{comboId}/es-compuesto", new { EsCompuesto = esCompuesto });
        return resp.IsSuccessStatusCode;
    }

    public record ReclasificarComboResult(int Total, int QuedaronCompuestos, int PasaronACombo, List<string> SkusDegradados);
    public async Task<ReclasificarComboResult?> ReclasificarCombosAutomaticoAsync()
        => await PostAsync<ReclasificarComboResult>("/api/cafe/combos/reclasificar-automatico", new { });

    public async Task<CafeComboDto?> GetCafeComboAsync(int id)
        => await GetAsync<CafeComboDto>($"/api/cafe/combos/{id}");

    public async Task<CafeComboDto?> CreateCafeComboAsync(CreateCafeComboRequest req)
        => await PostAsync<CafeComboDto>("/api/cafe/combos", req);

    public async Task<CafeComboDto?> UpdateCafeComboAsync(int id, UpdateCafeComboRequest req)
        => await PutAsync<CafeComboDto>($"/api/cafe/combos/{id}", req);

    public async Task<bool> DeleteCafeComboAsync(int id)
        => await DeleteAsync($"/api/cafe/combos/{id}");

    // 2026-06-18: sugeridor masivo OEM para compuestos
    public async Task<SugerirOemsResponse?> SugerirOemsAsync()
        => await GetAsync<SugerirOemsResponse>("/api/cafe/combos/sugerir-oems");

    public async Task<AplicarSugerenciasOemResponse?> AplicarSugerenciasOemAsync(AplicarSugerenciasOemRequest req)
        => await PostAsync<AplicarSugerenciasOemResponse>("/api/cafe/combos/aplicar-sugerencias-oem", req);

    // --- Cafe: OEMs ---
    public async Task<List<CafeOemDto>?> GetCafeOemsAsync(string? proveedor = null, string? marca = null, string? q = null)
    {
        var qs = new List<string>();
        if (!string.IsNullOrEmpty(proveedor)) qs.Add($"proveedor={Uri.EscapeDataString(proveedor)}");
        if (!string.IsNullOrEmpty(marca)) qs.Add($"marca={Uri.EscapeDataString(marca)}");
        if (!string.IsNullOrEmpty(q)) qs.Add($"q={Uri.EscapeDataString(q)}");
        var url = "/api/cafe/oems" + (qs.Count > 0 ? "?" + string.Join("&", qs) : "");
        return await GetAsync<List<CafeOemDto>>(url);
    }

    public async Task<CafeOemDto?> GetCafeOemAsync(int id)
        => await GetAsync<CafeOemDto>($"/api/cafe/oems/{id}");

    public async Task<CafeOemDto?> CreateCafeOemAsync(CreateCafeOemRequest req)
        => await PostAsync<CafeOemDto>("/api/cafe/oems", req);

    public async Task<CafeOemDto?> UpdateCafeOemAsync(int id, UpdateCafeOemRequest req)
        => await PutAsync<CafeOemDto>($"/api/cafe/oems/{id}", req);

    public async Task<bool> DeleteCafeOemAsync(int id)
        => await DeleteAsync($"/api/cafe/oems/{id}");

    /// <summary>2026-06-11: scrapea la web del proveedor del OEM y actualiza imagen/descripcion/ficha.</summary>
    public async Task<HttpResponseMessage> ScrapeCafeOemWebAsync(int id)
    {
        await SetAuthHeaderAsync();
        return await _http.PostAsJsonAsync($"/api/cafe/oems/{id}/scrape-web", new { });
    }

    // ==========================================
    // 2026-06-11: Precio independiente por MLA (familias con cuotas)
    // ==========================================

    public async Task<HttpResponseMessage> MarcarPrecioIndependienteAsync(string mlaId)
    {
        await SetAuthHeaderAsync();
        return await _http.PostAsJsonAsync($"/api/meli/items/mla/{mlaId}/marcar-precio-independiente", new { });
    }

    public async Task<HttpResponseMessage> DesmarcarPrecioIndependienteAsync(string mlaId)
    {
        await SetAuthHeaderAsync();
        return await _http.PostAsJsonAsync($"/api/meli/items/mla/{mlaId}/desmarcar-precio-independiente", new { });
    }

    public async Task<HttpResponseMessage> RecalcularFactorAsync(string mlaId)
    {
        await SetAuthHeaderAsync();
        return await _http.PostAsJsonAsync($"/api/meli/items/mla/{mlaId}/recalcular-factor", new { });
    }

    public async Task<HttpResponseMessage> MarcarFamiliaPrecioIndependienteAsync(string familyId, bool marcar = true)
    {
        await SetAuthHeaderAsync();
        return await _http.PostAsJsonAsync($"/api/meli/family/{familyId}/marcar-precio-independiente?marcar={(marcar ? "true" : "false")}", new { });
    }

    public async Task<HttpResponseMessage> PreviewPropagacionAsync(int cafeProductoId, decimal nuevoPrecioBase)
    {
        await SetAuthHeaderAsync();
        return await _http.GetAsync($"/api/meli/preview-propagacion/{cafeProductoId}?nuevoPrecioBase={nuevoPrecioBase}");
    }

    public async Task<HttpResponseMessage> PushMasivoFamiliaAsync(string familyId)
    {
        await SetAuthHeaderAsync();
        return await _http.PostAsJsonAsync($"/api/meli/family/{familyId}/push-masivo", new { });
    }

    /// <summary>2026-06-11: análisis de margen por familia (neto que queda en cada MLA).</summary>
    public async Task<HttpResponseMessage> GetAnalisisMargenFamiliaAsync(string familyId, decimal? comisionCategoriaPct = null, decimal? envioGratisCostoEstimado = null)
    {
        await SetAuthHeaderAsync();
        var qs = new List<string>();
        if (comisionCategoriaPct.HasValue) qs.Add($"comisionCategoriaPct={comisionCategoriaPct.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
        if (envioGratisCostoEstimado.HasValue) qs.Add($"envioGratisCostoEstimado={envioGratisCostoEstimado.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
        var query = qs.Count > 0 ? "?" + string.Join("&", qs) : "";
        return await _http.GetAsync($"/api/meli/family/{familyId}/analisis-margen{query}");
    }

    /// <summary>2026-06-11: override del tag de cuotas para una MLA específica.</summary>
    public async Task<HttpResponseMessage> OverrideCuotasMlaAsync(string mlaId, string? tag)
    {
        await SetAuthHeaderAsync();
        return await _http.PostAsJsonAsync($"/api/meli/items/mla/{mlaId}/override-cuotas", new { tag });
    }

    /// <summary>2026-06-11: arranca el job masivo de scraping para todos los OEMs.</summary>
    public async Task<HttpResponseMessage> StartCafeOemScrapeMasivoAsync(string? proveedor = null, bool soloFaltantes = true)
    {
        await SetAuthHeaderAsync();
        var qs = new List<string>();
        if (!string.IsNullOrWhiteSpace(proveedor)) qs.Add($"proveedor={Uri.EscapeDataString(proveedor)}");
        qs.Add($"soloFaltantes={soloFaltantes.ToString().ToLower()}");
        var url = "/api/cafe/oems/scrape-web/masivo?" + string.Join("&", qs);
        return await _http.PostAsJsonAsync(url, new { });
    }

    /// <summary>2026-06-11: status del job masivo de scraping.</summary>
    public async Task<CafeOemScrapeMasivoStatusDto?> GetCafeOemScrapeMasivoStatusAsync()
        => await GetAsync<CafeOemScrapeMasivoStatusDto>("/api/cafe/oems/scrape-web/masivo/status");

    public async Task<CafeOemImportResultDto?> ImportCafeOemsAsync(Stream fileStream, string fileName, string proveedor,
        IEnumerable<string>? codigosExcluidos = null)
    {
        await SetAuthHeaderAsync();
        using var content = new MultipartFormDataContent();
        var streamContent = new StreamContent(fileStream);
        streamContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        content.Add(streamContent, "file", fileName);
        content.Add(new StringContent(proveedor ?? ""), "proveedor");
        // 2026-09-15: códigos destildados en la vista previa (uno por línea) → el servidor no los toca.
        if (codigosExcluidos is not null)
            content.Add(new StringContent(string.Join("\n", codigosExcluidos)), "excluir");
        var response = await _http.PostAsync("/api/cafe/oems/import", content);
        if (response.IsSuccessStatusCode)
            return await response.Content.ReadFromJsonAsync<CafeOemImportResultDto>();
        await ThrowIfErrorAsync(response);
        return null;
    }

    // 2026-07-10: vista previa (dry-run) de la importacion de OEMs.
    public async Task<CafeOemImportPreviewDto?> PreviewCafeOemsAsync(Stream fileStream, string fileName, string proveedor)
    {
        await SetAuthHeaderAsync();
        using var content = new MultipartFormDataContent();
        var streamContent = new StreamContent(fileStream);
        streamContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        content.Add(streamContent, "file", fileName);
        content.Add(new StringContent(proveedor ?? ""), "proveedor");
        var response = await _http.PostAsync("/api/cafe/oems/import/preview", content);
        if (response.IsSuccessStatusCode)
            return await response.Content.ReadFromJsonAsync<CafeOemImportPreviewDto>();
        await ThrowIfErrorAsync(response);
        return null;
    }

    // 2026-07-10: productos vinculados a un OEM (para ver el impacto de un cambio de precio).
    public async Task<List<CafeOemVarianteDto>?> GetCafeOemVariantesAsync(int oemId)
        => await GetAsync<List<CafeOemVarianteDto>>($"/api/cafe/oems/{oemId}/variantes");

    // 2026-07-10: descarga la plantilla Excel vacia para cargar OEMs.
    public async Task<byte[]?> DownloadCafeOemTemplateAsync()
    {
        await SetAuthHeaderAsync();
        var resp = await _http.GetAsync("/api/cafe/oems/plantilla");
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadAsByteArrayAsync();
    }

    // 2026-07-15: gestión masiva de Stock mínimo (StockMinimoMeLi) por Excel
    public async Task<byte[]?> DownloadStockMinimoExcelAsync()
    {
        await SetAuthHeaderAsync();
        var resp = await _http.GetAsync("/api/stock/minimo/export");
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadAsByteArrayAsync();
    }

    public async Task<StockMinimoPreviewDto?> PreviewStockMinimoAsync(Stream fileStream, string fileName)
    {
        await SetAuthHeaderAsync();
        using var content = new MultipartFormDataContent();
        var sc = new StreamContent(fileStream);
        sc.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        content.Add(sc, "file", fileName);
        var resp = await _http.PostAsync("/api/stock/minimo/preview", content);
        if (resp.IsSuccessStatusCode)
            return await resp.Content.ReadFromJsonAsync<StockMinimoPreviewDto>();
        await ThrowIfErrorAsync(resp);
        return null;
    }

    public async Task<StockMinimoApplyResultDto?> ApplyStockMinimoAsync(Stream fileStream, string fileName)
    {
        await SetAuthHeaderAsync();
        using var content = new MultipartFormDataContent();
        var sc = new StreamContent(fileStream);
        sc.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        content.Add(sc, "file", fileName);
        var resp = await _http.PostAsync("/api/stock/minimo/apply", content);
        if (resp.IsSuccessStatusCode)
            return await resp.Content.ReadFromJsonAsync<StockMinimoApplyResultDto>();
        await ThrowIfErrorAsync(resp);
        return null;
    }

    // 2026-11-03: Tareas del depósito (/deposito/tareas)
    public async Task<DepTareasResumenDto?> GetDepTareasResumenAsync()
        => await GetAsync<DepTareasResumenDto>("/api/deposito-tareas/resumen");

    public async Task<List<DepTareaEmpleadoDto>?> GetDepTareasEmpleadosAsync()
        => await GetAsync<List<DepTareaEmpleadoDto>>("/api/deposito-tareas/empleados");

    public async Task<DepTareaLinkDto?> CrearDepTareasLinkAsync(int empleadoId)
        => await PostAsync<DepTareaLinkDto>($"/api/deposito-tareas/empleados/{empleadoId}/link", new { });

    public async Task<List<DepTareaCandidatoDto>?> GetDepTareasCandidatosAsync(string fuente, string tipo, string? q = null)
        => await GetAsync<List<DepTareaCandidatoDto>>($"/api/deposito-tareas/candidatos?fuente={fuente}&tipo={tipo}&q={Uri.EscapeDataString(q ?? "")}");

    public async Task<DepTareaCrearResultDto?> CrearDepTareaAsync(string tipo, string? titulo, string? comentario, int? empleadoId, string para, List<int> productoIds, int? alqReservaId = null)
        => await PostAsync<DepTareaCrearResultDto>("/api/deposito-tareas", new { tipo, titulo, comentario, empleadoId, para, productoIds, alqReservaId });

    // 2026-11-16: alquileres día por día (pantalla del depósito)
    public async Task<AlqDepoResDto?> GetDepAlquileresAsync(int dias = 10)
        => await GetAsync<AlqDepoResDto>($"/api/deposito-tareas/alquileres?dias={dias}");

    public async Task<List<DepTareaDto>?> GetDepTareasAsync(string estado)
        => await GetAsync<List<DepTareaDto>>($"/api/deposito-tareas?estado={estado}");

    public async Task<DepTareaDetalleDto?> GetDepTareaAsync(int id)
        => await GetAsync<DepTareaDetalleDto>($"/api/deposito-tareas/{id}");

    public async Task<DepTareaAceptarResultDto?> AceptarDepTareaConteoAsync(int itemId)
        => await PostAsync<DepTareaAceptarResultDto>($"/api/deposito-tareas/items/{itemId}/aceptar", new { });

    public async Task DescartarDepTareaConteoAsync(int itemId)
        => await PostAsync<object>($"/api/deposito-tareas/items/{itemId}/descartar", new { });

    public async Task<List<DepTareaNombrePendienteDto>?> GetDepTareasNombresPendientesAsync()
        => await GetAsync<List<DepTareaNombrePendienteDto>>("/api/deposito-tareas/nombres-pendientes");

    public async Task AprobarDepTareaNombreAsync(int itemId, string nombre)
        => await PostAsync<object>($"/api/deposito-tareas/items/{itemId}/nombre/aprobar", new { nombre });

    public async Task RechazarDepTareaNombreAsync(int itemId)
        => await PostAsync<object>($"/api/deposito-tareas/items/{itemId}/nombre/rechazar", new { });

    public async Task<DepAvisosDto?> GetDepTareasAvisosAsync()
        => await GetAsync<DepAvisosDto>("/api/deposito-tareas/avisos");

    public async Task MarcarDepTareaItemVistoAsync(int itemId)
        => await PostAsync<object>($"/api/deposito-tareas/items/{itemId}/visto", new { });

    public async Task PedirRecontarDepTareaItemAsync(int itemId)
        => await PostAsync<object>($"/api/deposito-tareas/items/{itemId}/recontar", new { });

    public async Task AprobarDepTareaFotoAsync(int itemId)
        => await PostAsync<object>($"/api/deposito-tareas/items/{itemId}/foto/aprobar", new { });

    public async Task RechazarDepTareaFotoAsync(int itemId)
        => await PostAsync<object>($"/api/deposito-tareas/items/{itemId}/foto/rechazar", new { });

    public async Task MarcarDepTareaVistaAsync(int id)
        => await PostAsync<object>($"/api/deposito-tareas/{id}/visto", new { });

    public async Task CancelarDepTareaAsync(int id)
        => await PostAsync<object>($"/api/deposito-tareas/{id}/cancelar", new { });

    // 2026-09-24: Ubicación de los productos en el depósito (/cafe/ubicaciones)
    public async Task<UbicacionesResumenDto?> GetUbicacionesResumenAsync()
        => await GetAsync<UbicacionesResumenDto>("/api/cafe/ubicaciones/resumen");

    public async Task<List<UbicacionProductoDto>?> GetUbicacionesProductosAsync(string? q, string? categoria, string? lugar)
    {
        var qs = new List<string>();
        if (!string.IsNullOrWhiteSpace(q)) qs.Add($"q={Uri.EscapeDataString(q)}");
        if (!string.IsNullOrWhiteSpace(categoria)) qs.Add($"categoria={Uri.EscapeDataString(categoria)}");
        if (!string.IsNullOrWhiteSpace(lugar)) qs.Add($"lugar={Uri.EscapeDataString(lugar)}");
        return await GetAsync<List<UbicacionProductoDto>>($"/api/cafe/ubicaciones/productos?{string.Join("&", qs)}");
    }

    public async Task<UbicacionAsignarResultDto?> AsignarUbicacionAsync(List<int> ids, string? planta, string? zona, string? zonaNombre)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync("/api/cafe/ubicaciones/asignar", new { ids, planta, zona, zonaNombre });
        if (resp.IsSuccessStatusCode)
            return await resp.Content.ReadFromJsonAsync<UbicacionAsignarResultDto>();
        await ThrowIfErrorAsync(resp);
        return null;
    }

    /// <summary>2026-12-02: estantes del plano de un producto + planta vieja (pista). Liviano: para abrir editores chicos.</summary>
    public async Task<UbicacionPlanoDto?> GetUbicacionPlanoAsync(int productoId)
        => await GetAsync<UbicacionPlanoDto>($"/api/cafe/ubicaciones/{productoId}/plano");

    public async Task RenombrarZonaUbicacionAsync(string planta, string codigo, string? nombre)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync("/api/cafe/ubicaciones/zona-nombre", new { planta, codigo, nombre });
        await ThrowIfErrorAsync(resp);
    }

    public async Task MarcarUbicacionNoEstaAsync(int productoId)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsync($"/api/cafe/ubicaciones/{productoId}/no-esta", null);
        await ThrowIfErrorAsync(resp);
    }

    public async Task MarcarUbicacionOkAsync(int productoId)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsync($"/api/cafe/ubicaciones/{productoId}/esta-ok", null);
        await ThrowIfErrorAsync(resp);
    }

    // 2026-09-02: Stock ideal (cuánto queremos tener siempre) — lista de faltantes + planilla + Excel
    public async Task<StockIdealListResultDto?> GetStockIdealListaAsync(
        bool soloFaltantes, string? marca = null, string? q = null, string? categoria = null)
    {
        var qs = new List<string> { $"soloFaltantes={(soloFaltantes ? "true" : "false")}" };
        if (!string.IsNullOrWhiteSpace(marca)) qs.Add($"marca={Uri.EscapeDataString(marca)}");
        if (!string.IsNullOrWhiteSpace(q)) qs.Add($"q={Uri.EscapeDataString(q)}");
        if (!string.IsNullOrWhiteSpace(categoria)) qs.Add($"categoria={Uri.EscapeDataString(categoria)}");
        return await GetAsync<StockIdealListResultDto>($"/api/stock/ideal/lista?{string.Join("&", qs)}");
    }

    public async Task<StockIdealBulkResultDto?> SaveStockIdealBulkAsync(StockIdealBulkRequestDto req)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PutAsJsonAsync("/api/stock/ideal/bulk", req);
        if (resp.IsSuccessStatusCode)
            return await resp.Content.ReadFromJsonAsync<StockIdealBulkResultDto>();
        await ThrowIfErrorAsync(resp);
        return null;
    }

    // 2026-11-11: solapa Configurar de Stock ideal — comentario (nota del producto) y dar de baja.
    public async Task GuardarNotaProductoIdealAsync(int productoId, string? notas)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PutAsJsonAsync($"/api/stock/ideal/{productoId}/nota", new { notas });
        await ThrowIfErrorAsync(resp);
    }

    // 2026-11-12: dar de baja un producto pausa sus publicaciones de MeLi (+ stock en 0 si se elige).
    public Task<ProductoBajaPreviewDto?> GetProductoBajaPreviewAsync(int productoId)
        => GetAsync<ProductoBajaPreviewDto>($"/api/cafe/productos/{productoId}/baja-preview");

    public async Task<ProductoBajaResultadoDto?> DarDeBajaProductoAsync(int productoId, bool stockEnCero, string desde)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync($"/api/cafe/productos/{productoId}/baja", new { stockEnCero, desde });
        await ThrowIfErrorAsync(resp);
        return await resp.Content.ReadFromJsonAsync<ProductoBajaResultadoDto>();
    }

    public async Task DarDeBajaProductoIdealAsync(int productoId)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsync($"/api/stock/ideal/{productoId}/baja", null);
        await ThrowIfErrorAsync(resp);
    }

    // 2026-11-10: celu del depósito con la clave del día. No pasa por el aviso de sesión vencida:
    // esa pantalla no tiene usuario, y si la clave cambió vuelve a pedirla.
    private const string URL_IDEAL_CELU = "/api/public/stock-ideal-celu";

    public async Task<string?> GetClaveIdealCeluAsync()
        => (await GetAsync<ClaveIdealCeluDto>("/api/stock/ideal/celu/clave"))?.Clave;

    public async Task<(string? Token, string? Error)> EntrarIdealCeluAsync(string clave)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync($"{URL_IDEAL_CELU}/entrar", new { clave });
            if (resp.IsSuccessStatusCode)
                return ((await resp.Content.ReadFromJsonAsync<PaseIdealCeluDto>())?.Token, null);
            return (null, (int)resp.StatusCode switch
            {
                429 => "Probaste muchas veces. Esperá un minuto.",
                403 => "Clave incorrecta. Mirá la clave de hoy en el sistema.",
                _ => "No se pudo entrar. Probá de nuevo.",
            });
        }
        catch { return (null, "Sin conexión. Probá de nuevo."); }
    }

    /// <summary>Filas null + Vencido true = hay que volver a pedir la clave.</summary>
    public async Task<(List<StockIdealRowDto>? Filas, bool Vencido)> GetListaIdealCeluAsync(string pase)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{URL_IDEAL_CELU}/lista");
        req.Headers.Add("X-Pase-Celu", pase);
        var resp = await _http.SendAsync(req);
        if ((int)resp.StatusCode == 403) return (null, true);
        if (!resp.IsSuccessStatusCode) return (null, false);
        return (await resp.Content.ReadFromJsonAsync<List<StockIdealRowDto>>(), false);
    }

    /// <summary>Devuelve "" si guardó, "vencido" si cambió la clave, o null si falló.</summary>
    public async Task<string?> GuardarIdealCeluAsync(string pase, StockIdealBulkItemDto item)
    {
        using var req = new HttpRequestMessage(HttpMethod.Put, $"{URL_IDEAL_CELU}/guardar")
        {
            Content = JsonContent.Create(new StockIdealBulkRequestDto { Items = new() { item } }),
        };
        req.Headers.Add("X-Pase-Celu", pase);
        var resp = await _http.SendAsync(req);
        if ((int)resp.StatusCode == 403) return "vencido";
        return resp.IsSuccessStatusCode ? "" : null;
    }

    // 2026-11-10: inicio del celu del depósito (/depo) y lo que se carga desde la lista.
    private const string URL_DEPO_CELU = "/api/public/depo-celu";

    /// <summary>Resultado de una llamada con el pase del celu: Vencido = hay que pedir la clave de nuevo.</summary>
    public record RespuestaCelu<T>(T? Dato, bool Vencido, string? Error);

    private async Task<RespuestaCelu<T>> MandarCeluAsync<T>(HttpMethod metodo, string url, string pase, object? cuerpo = null)
    {
        try
        {
            using var req = new HttpRequestMessage(metodo, url);
            req.Headers.Add("X-Pase-Celu", pase);
            if (cuerpo is not null) req.Content = JsonContent.Create(cuerpo);
            var resp = await _http.SendAsync(req);
            if ((int)resp.StatusCode == 403) return new(default, true, null);
            if (!resp.IsSuccessStatusCode)
            {
                string? err = null;
                try { err = (await resp.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("error").GetString(); } catch { }
                return new(default, false, err ?? "No se pudo. Probá de nuevo.");
            }
            return new(await resp.Content.ReadFromJsonAsync<T>(), false, null);
        }
        catch { return new(default, false, "Sin conexión. Probá de nuevo."); }
    }

    public Task<RespuestaCelu<LinksDepoCeluDto>> GetLinksDepoCeluAsync(string pase)
        => MandarCeluAsync<LinksDepoCeluDto>(HttpMethod.Get, $"{URL_DEPO_CELU}/links", pase);

    public Task<RespuestaCelu<ZonasDepoCeluDto>> GetZonasDepoCeluAsync(string pase)
        => MandarCeluAsync<ZonasDepoCeluDto>(HttpMethod.Get, $"{URL_DEPO_CELU}/zonas", pase);

    public Task<RespuestaCelu<System.Text.Json.JsonElement>> PonerUbicacionCeluAsync(string pase, int productoId, string? planta, string? zona)
        => MandarCeluAsync<System.Text.Json.JsonElement>(HttpMethod.Put, $"{URL_DEPO_CELU}/producto/{productoId}/ubicacion", pase, new { planta, zona });

    public Task<RespuestaCelu<System.Text.Json.JsonElement>> SumarVencimientoCeluAsync(string pase, int productoId, DateTime fechaVence, decimal cantidad)
        => MandarCeluAsync<System.Text.Json.JsonElement>(HttpMethod.Post, $"{URL_DEPO_CELU}/producto/{productoId}/vencimiento", pase,
            new { fechaVence = fechaVence.ToString("yyyy-MM-dd"), cantidad });

    public Task<RespuestaCelu<PaseIdealCeluDto>> TokenFotoCeluAsync(string pase, int productoId)
        => MandarCeluAsync<PaseIdealCeluDto>(HttpMethod.Post, $"{URL_DEPO_CELU}/producto/{productoId}/foto", pase);

    public async Task<byte[]?> DownloadStockIdealPedidoExcelAsync(
        string? marca = null, string? q = null, string? categoria = null, string origen = "pendientes")
    {
        await SetAuthHeaderAsync();
        var qs = new List<string> { $"origen={Uri.EscapeDataString(origen)}" };
        if (!string.IsNullOrWhiteSpace(marca)) qs.Add($"marca={Uri.EscapeDataString(marca)}");
        if (!string.IsNullOrWhiteSpace(q)) qs.Add($"q={Uri.EscapeDataString(q)}");
        if (!string.IsNullOrWhiteSpace(categoria)) qs.Add($"categoria={Uri.EscapeDataString(categoria)}");
        var resp = await _http.GetAsync("/api/stock/ideal/pedido.xlsx?" + string.Join("&", qs));
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadAsByteArrayAsync();
    }

    // Lista de "para pedir": se acumula sola; el producto sale cuando lo marcan como pedido.
    public async Task<StockIdealPendientesResultDto?> GetStockIdealPendientesAsync(
        string? marca = null, string? q = null)
    {
        var qs = new List<string>();
        if (!string.IsNullOrWhiteSpace(marca)) qs.Add($"marca={Uri.EscapeDataString(marca)}");
        if (!string.IsNullOrWhiteSpace(q)) qs.Add($"q={Uri.EscapeDataString(q)}");
        var url = "/api/stock/ideal/pendientes" + (qs.Count > 0 ? "?" + string.Join("&", qs) : "");
        return await GetAsync<StockIdealPendientesResultDto>(url);
    }

    // 2026-12-31: 📮 Posventa MeLi (mensajes sin responder, reclamos y devoluciones; solo avisa).
    public record PosventaFilaDto(int Id, string Tipo, string Cuenta, string Texto, string? Situacion, bool NosToca, string? Responsable,
        DateTime Desde, DateTime? VenceAt, string? Producto, string? Foto, string? Comprador, string? VentaDia, string? Url);
    public record PosventaCuentaDto(string Nombre, DateTime? LeidaAt, string? Error);
    public record PosventaDto(List<PosventaFilaDto> Filas, List<PosventaCuentaDto> Cuentas);

    public Task<PosventaDto?> GetPosventaAsync() => GetAsync<PosventaDto>("/api/meli/posventa");

    public async Task<PosventaDto?> ActualizarPosventaAsync()
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsync("/api/meli/posventa/actualizar", null);
        await ThrowIfErrorAsync(resp);
        return await resp.Content.ReadFromJsonAsync<PosventaDto>();
    }

    public async Task DescartarPosventaAsync(int id, bool descartar)
    {
        await SetAuthHeaderAsync();
        await ThrowIfErrorAsync(await _http.PostAsJsonAsync($"/api/meli/posventa/{id}/descartar", new { descartar }));
    }

    // 2026-12-02: ↩ Vuelven al depósito (devoluciones de MeLi). Los POST tiran HttpRequestException
    // con el { error } que manda la API (ThrowIfErrorAsync), así la pantalla lo muestra en el aviso.
    public Task<DevolucionesResumenDto?> GetDevolucionesResumenAsync()
        => GetAsync<DevolucionesResumenDto>("/api/stock/devoluciones/resumen");

    public Task<List<DevolucionFilaDto>?> GetDevolucionesAsync(string estado)
        => GetAsync<List<DevolucionFilaDto>>($"/api/stock/devoluciones?estado={Uri.EscapeDataString(estado)}");

    public Task<DevolucionDetalleDto?> GetDevolucionAsync(int id)
        => GetAsync<DevolucionDetalleDto>($"/api/stock/devoluciones/{id}");

    public Task<BuscarEtiquetaDto?> BuscarDevolucionPorEtiquetaAsync(string codigo)
        => GetAsync<BuscarEtiquetaDto>($"/api/stock/devoluciones/buscar?codigo={Uri.EscapeDataString(codigo)}");

    public Task<DevolucionDetalleDto?> DevolucionLlegoBienAsync(int id, int cantidadOk, string? nota)
        => PostDevolucionAsync($"/api/stock/devoluciones/{id}/llego-bien", new { cantidadOk, nota });

    public Task<DevolucionDetalleDto?> DevolucionRotoAsync(int id, string? nota)
        => PostDevolucionAsync($"/api/stock/devoluciones/{id}/roto", new { nota });

    public Task<DevolucionDetalleDto?> DevolucionNoVuelveAsync(int id, string? nota)
        => PostDevolucionAsync($"/api/stock/devoluciones/{id}/no-vuelve", new { nota });

    public Task<DevolucionDetalleDto?> DevolucionDeshacerAsync(int id)
        => PostDevolucionAsync($"/api/stock/devoluciones/{id}/deshacer", null);

    public Task<DevolucionDetalleDto?> DevolucionActualizarAsync(int id)
        => PostDevolucionAsync($"/api/stock/devoluciones/{id}/actualizar", null);

    private async Task<DevolucionDetalleDto?> PostDevolucionAsync(string url, object? body)
    {
        await SetAuthHeaderAsync();
        var resp = body is null ? await _http.PostAsync(url, null) : await _http.PostAsJsonAsync(url, body);
        await ThrowIfErrorAsync(resp);
        return await resp.Content.ReadFromJsonAsync<DevolucionDetalleDto>();
    }

    /// <summary>Solo el número de productos para pedir. Lo usa el menú, así que es liviano.</summary>
    public async Task<int> GetStockIdealPendientesContadorAsync()
    {
        try
        {
            var r = await GetAsync<ContadorDto>("/api/stock/ideal/pendientes/contador");
            return r?.Total ?? 0;
        }
        catch { return 0; }
    }

    private class ContadorDto { public int Total { get; set; } }

    public async Task<bool> MarcarStockIdealPedidoAsync(int id, decimal? cantidadPedida = null, string? quien = null)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync($"/api/stock/ideal/pendientes/{id}/pedido",
            new { cantidadPedida, quien });
        return resp.IsSuccessStatusCode;
    }

    /// <summary>2026-11-09: lo que ya salió de la lista de faltantes (llegó, se repuso solo o lo sacaron).</summary>
    public async Task<List<StockIdealHistorialDto>?> GetStockIdealHistorialAsync()
        => await GetAsync<List<StockIdealHistorialDto>>("/api/stock/ideal/historial");

    public async Task<bool> DescartarStockIdealPendienteAsync(int id)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.DeleteAsync($"/api/stock/ideal/pendientes/{id}");
        return resp.IsSuccessStatusCode;
    }

    /// <summary>Se marcó "ya lo pedí" por error: vuelve a la lista de lo que hay que pedir.</summary>
    public async Task<bool> DeshacerStockIdealPedidoAsync(int id)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync(
            $"/api/stock/ideal/pendientes/{id}/deshacer-pedido", new { });
        return resp.IsSuccessStatusCode;
    }

    // 2026-11-10: pedido en armado. "Pedir" lo suma de a poco y recién al cerrarlo pasa a "Enviados".
    /// <summary>Lo suma al pedido en armado, o le cambia la cantidad si ya estaba. Sin cantidad, usa lo que falta.</summary>
    public async Task<(bool ok, string? error)> ArmarStockIdealAsync(int id, decimal? cantidad, string? quien)
    {
        try
        {
            await SetAuthHeaderAsync();
            var resp = await _http.PostAsJsonAsync($"/api/stock/ideal/pendientes/{id}/armar", new { cantidad, quien });
            return resp.IsSuccessStatusCode ? (true, null) : (false, await ExtraerError(resp));
        }
        catch (HttpRequestException ex) { return (false, ex.Message); }
    }

    /// <summary>Lo saca del pedido en armado: vuelve a "Para pedir".</summary>
    public async Task<(bool ok, string? error)> QuitarArmadoStockIdealAsync(int id)
    {
        try
        {
            await SetAuthHeaderAsync();
            var resp = await _http.PostAsJsonAsync($"/api/stock/ideal/pendientes/{id}/quitar-armado", new { });
            return resp.IsSuccessStatusCode ? (true, null) : (false, await ExtraerError(resp));
        }
        catch (HttpRequestException ex) { return (false, ex.Message); }
    }

    /// <summary>Cierra lo que está en armado de una marca (marca null = productos sin marca).</summary>
    public async Task<(StockIdealPedidoCerradoDto? pedido, string? error)> CerrarPedidoProveedorAsync(string? marca, string? quien)
    {
        try
        {
            await SetAuthHeaderAsync();
            var resp = await _http.PostAsJsonAsync("/api/stock/ideal/pedidos/cerrar", new { marca, quien });
            if (!resp.IsSuccessStatusCode) return (null, await ExtraerError(resp));
            return (await resp.Content.ReadFromJsonAsync<StockIdealPedidoCerradoDto>(), null);
        }
        catch (HttpRequestException ex) { return (null, ex.Message); }
    }

    public async Task<byte[]?> DownloadPedidoProveedorPdfAsync(int id)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.GetAsync($"/api/stock/ideal/pedidos/{id}/pdf");
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadAsByteArrayAsync();
    }

    /// <summary>Manda el pedido con el PDF adjunto al mail que escribieron.</summary>
    public async Task<(bool ok, string? error)> EnviarPedidoProveedorEmailAsync(int id, string para, string? mensaje, string? quien)
    {
        try
        {
            await SetAuthHeaderAsync();
            var resp = await _http.PostAsJsonAsync($"/api/stock/ideal/pedidos/{id}/email", new { para, mensaje, quien });
            return resp.IsSuccessStatusCode ? (true, null) : (false, await ExtraerError(resp));
        }
        catch (HttpRequestException ex) { return (false, ex.Message); }
    }

    public async Task<byte[]?> DownloadStockIdealExcelAsync()
    {
        await SetAuthHeaderAsync();
        var resp = await _http.GetAsync("/api/stock/ideal/export");
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadAsByteArrayAsync();
    }

    public async Task<StockIdealPreviewDto?> PreviewStockIdealAsync(Stream fileStream, string fileName)
    {
        await SetAuthHeaderAsync();
        using var content = new MultipartFormDataContent();
        var sc = new StreamContent(fileStream);
        sc.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        content.Add(sc, "file", fileName);
        var resp = await _http.PostAsync("/api/stock/ideal/preview", content);
        if (resp.IsSuccessStatusCode)
            return await resp.Content.ReadFromJsonAsync<StockIdealPreviewDto>();
        await ThrowIfErrorAsync(resp);
        return null;
    }

    public async Task<StockIdealApplyResultDto?> ApplyStockIdealAsync(Stream fileStream, string fileName)
    {
        await SetAuthHeaderAsync();
        using var content = new MultipartFormDataContent();
        var sc = new StreamContent(fileStream);
        sc.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        content.Add(sc, "file", fileName);
        var resp = await _http.PostAsync("/api/stock/ideal/apply", content);
        if (resp.IsSuccessStatusCode)
            return await resp.Content.ReadFromJsonAsync<StockIdealApplyResultDto>();
        await ThrowIfErrorAsync(resp);
        return null;
    }

    // --- Brands ---
    public async Task<List<BrandDto>?> GetBrandsAsync()
        => await GetAsync<List<BrandDto>>("/api/brands");

    public async Task<BrandDto?> CreateBrandAsync(CreateBrandRequest request)
        => await PostAsync<BrandDto>("/api/brands", request);

    public async Task<BrandDto?> UpdateBrandAsync(int id, UpdateBrandRequest request)
        => await PutAsync<BrandDto>($"/api/brands/{id}", request);

    public async Task<bool> DeleteBrandAsync(int id)
        => await DeleteAsync($"/api/brands/{id}");

    // --- Clients ---
    public async Task<List<ClientDto>?> GetClientsAsync()
        => await GetAsync<List<ClientDto>>("/api/clients");

    public async Task<ClientDto?> CreateClientAsync(CreateClientRequest request)
        => await PostAsync<ClientDto>("/api/clients", request);

    public async Task<ClientDto?> UpdateClientAsync(int id, UpdateClientRequest request)
        => await PutAsync<ClientDto>($"/api/clients/{id}", request);

    public async Task<bool> DeleteClientAsync(int id)
        => await DeleteAsync($"/api/clients/{id}");

    // --- Customer Tiers (listas de precios por tipo de cliente) ---
    public async Task<List<CustomerTierDto>?> GetCustomerTiersAsync()
        => await GetAsync<List<CustomerTierDto>>("/api/customer-tiers");

    public async Task<CustomerTierDto?> CreateCustomerTierAsync(CreateCustomerTierRequest request)
        => await PostAsync<CustomerTierDto>("/api/customer-tiers", request);

    public async Task<CustomerTierDto?> UpdateCustomerTierAsync(int id, UpdateCustomerTierRequest request)
        => await PutAsync<CustomerTierDto>($"/api/customer-tiers/{id}", request);

    public async Task<bool> DeleteCustomerTierAsync(int id)
        => await DeleteAsync($"/api/customer-tiers/{id}");

    public async Task<List<ProductTierPriceDto>?> GetProductTierPricesAsync(int productId)
        => await GetAsync<List<ProductTierPriceDto>>($"/api/products/{productId}/tier-prices");

    public async Task<ProductTierPriceDto?> SetProductPriceOverrideAsync(SetProductPriceOverrideRequest request)
        => await PostAsync<ProductTierPriceDto>("/api/customer-tiers/price-override", request);

    public async Task<bool> DeleteProductPriceOverrideAsync(int productId, int tierId)
        => await DeleteAsync($"/api/customer-tiers/price-override/{productId}/{tierId}");

    // --- Inventory: depositos + ajustes de stock ---
    public async Task<List<WarehouseDto>?> GetWarehousesAsync()
        => await GetAsync<List<WarehouseDto>>("/api/inventory/warehouses");

    public async Task<StockMovementDto?> AdjustStockAsync(AdjustStockRequest request)
        => await PostAsync<StockMovementDto>("/api/inventory/stock-adjust", request);

    public async Task<List<StockMovementDto>?> GetStockMovementsAsync(int? productId = null, int? warehouseId = null, int take = 50)
    {
        var qs = new List<string>();
        if (productId.HasValue) qs.Add($"productId={productId.Value}");
        if (warehouseId.HasValue) qs.Add($"warehouseId={warehouseId.Value}");
        qs.Add($"take={take}");
        return await GetAsync<List<StockMovementDto>>("/api/inventory/movements?" + string.Join("&", qs));
    }

    // --- Sales (ventas / comprobantes) ---
    public async Task<List<SaleDto>?> GetSalesAsync()
        => await GetAsync<List<SaleDto>>("/api/sales");

    public async Task<SaleDto?> GetSaleAsync(int id)
        => await GetAsync<SaleDto>($"/api/sales/{id}");

    public async Task<SaleDto?> CreateSaleAsync(CreateSaleRequest request)
        => await PostAsync<SaleDto>("/api/sales", request);

    public async Task<SaleDto?> UpdateSaleAsync(int id, UpdateSaleRequest request)
        => await PutAsync<SaleDto>($"/api/sales/{id}", request);

    public async Task<SaleDto?> CancelSaleAsync(int id)
        => await PostAsync<SaleDto>($"/api/sales/{id}/cancel", new { });

    public async Task<DeleteSaleSettingsDto?> GetSaleDeleteSettingsAsync()
        => await GetAsync<DeleteSaleSettingsDto>("/api/sales/delete-settings");

    public async Task<List<TopProductByClientDto>?> GetTopProductsByClientAsync(int clientId, int count = 10)
        => await GetAsync<List<TopProductByClientDto>>($"/api/sales/top-products-by-client/{clientId}?count={count}");

    public async Task<bool> DeleteSaleAsync(int id, string password)
    {
        await SetAuthHeaderAsync();
        var response = await _http.PostAsJsonAsync($"/api/sales/{id}/delete", new { password });
        if (response.IsSuccessStatusCode) return true;
        await ThrowIfErrorAsync(response);
        return false;
    }

    // ===== Empresas (display names editables) =====
    public async Task<List<CompanyNameDto>?> GetCompanyNamesAsync()
        => await GetAsync<List<CompanyNameDto>>("/api/companies/names");

    public async Task<List<CompanyNameDto>?> UpdateCompanyNamesAsync(string password, Dictionary<string, string> names)
        => await PostAsync<List<CompanyNameDto>>("/api/companies/names", new { password, names });

    public async Task<SaleDto?> UpdateSaleFlagsAsync(int id, UpdateSaleFlagsRequest request)
    {
        var response = await _http.PatchAsJsonAsync($"/api/sales/{id}/flags", request);
        if (response.IsSuccessStatusCode)
            return await response.Content.ReadFromJsonAsync<SaleDto>();
        return null;
    }

    public async Task<CompanyInfoDto?> GetCompanyInfoAsync()
        => await GetAsync<CompanyInfoDto>("/api/sales/company-info");

    public async Task<CompanyInfoDto?> UpdateCompanyInfoAsync(CompanyInfoDto info)
        => await PutAsync<CompanyInfoDto>("/api/sales/company-info", info);

    // --- Treasury (cuentas + movimientos) ---
    public async Task<List<TreasuryAccountDto>?> GetTreasuryAccountsAsync()
        => await GetAsync<List<TreasuryAccountDto>>("/api/treasury/accounts");
    public async Task<TreasuryAccountDto?> CreateTreasuryAccountAsync(CreateTreasuryAccountRequest r)
        => await PostAsync<TreasuryAccountDto>("/api/treasury/accounts", r);
    public async Task<TreasuryAccountDto?> UpdateTreasuryAccountAsync(int id, UpdateTreasuryAccountRequest r)
        => await PutAsync<TreasuryAccountDto>($"/api/treasury/accounts/{id}", r);
    public async Task<bool> DeleteTreasuryAccountAsync(int id)
        => await DeleteAsync($"/api/treasury/accounts/{id}");
    public async Task<List<TreasuryMovementDto>?> GetTreasuryMovementsAsync(int? accountId = null)
    {
        var url = "/api/treasury/movements";
        if (accountId.HasValue) url += $"?accountId={accountId.Value}";
        return await GetAsync<List<TreasuryMovementDto>>(url);
    }
    public async Task<List<TreasuryMovementDto>?> CreateTreasuryMovementAsync(CreateTreasuryMovementRequest r)
        => await PostAsync<List<TreasuryMovementDto>>("/api/treasury/movements", r);
    public async Task<bool> DeleteTreasuryMovementAsync(int id)
        => await DeleteAsync($"/api/treasury/movements/{id}");

    // --- Empleados ---
    public async Task<List<EmployeeDto>?> GetEmployeesAsync()
        => await GetAsync<List<EmployeeDto>>("/api/employees");
    public async Task<EmployeeDto?> CreateEmployeeAsync(CreateEmployeeRequest r)
        => await PostAsync<EmployeeDto>("/api/employees", r);
    public async Task<EmployeeDto?> UpdateEmployeeAsync(int id, UpdateEmployeeRequest r)
        => await PutAsync<EmployeeDto>($"/api/employees/{id}", r);
    public async Task<bool> DeleteEmployeeAsync(int id)
        => await DeleteAsync($"/api/employees/{id}");

    // --- Liquidaciones de sueldo ---
    public async Task<List<PayrollDto>?> GetPayrollsAsync(int? employeeId = null, int? year = null, int? month = null)
    {
        var qs = new List<string>();
        if (employeeId.HasValue) qs.Add($"employeeId={employeeId.Value}");
        if (year.HasValue) qs.Add($"year={year.Value}");
        if (month.HasValue) qs.Add($"month={month.Value}");
        var url = "/api/payrolls" + (qs.Count > 0 ? "?" + string.Join("&", qs) : "");
        return await GetAsync<List<PayrollDto>>(url);
    }
    public async Task<PayrollDto?> CreatePayrollAsync(CreatePayrollRequest r)
        => await PostAsync<PayrollDto>("/api/payrolls", r);
    public async Task<PayrollDto?> UpdatePayrollAsync(int id, UpdatePayrollRequest r)
        => await PutAsync<PayrollDto>($"/api/payrolls/{id}", r);
    public async Task<bool> DeletePayrollAsync(int id)
        => await DeleteAsync($"/api/payrolls/{id}");
    public async Task<int> GeneratePayrollMonthAsync(GeneratePayrollMonthRequest r)
    {
        var result = await PostAsync<Dictionary<string, int>>("/api/payrolls/generate-month", r);
        return result?.GetValueOrDefault("created") ?? 0;
    }
    public async Task<PayrollDto?> AddPayrollPaymentAsync(int payrollId, AddPayrollPaymentRequest r)
        => await PostAsync<PayrollDto>($"/api/payrolls/{payrollId}/payments", r);
    public async Task<PayrollDto?> DeletePayrollPaymentAsync(int paymentId)
        => await DeleteWithBodyAsync<PayrollDto>($"/api/payrolls/payments/{paymentId}");

    // --- Lookup AFIP ---
    public async Task<FiscalLookupDto?> LookupCuitAsync(string cuit)
        => await GetAsync<FiscalLookupDto>($"/api/fiscal/lookup?cuit={Uri.EscapeDataString(cuit)}");

    /// <summary>Consulta el padrón oficial ARCA (datos fiscales completos: razón social,
    /// domicilio, CP, localidad, provincia, condición IVA). Requiere cert ARCA autorizado.</summary>
    public async Task<ArcaPadronDto?> ConsultarPadronArcaAsync(string cuit, string? cuitEmisor = null)
    {
        var url = $"/api/fiscal/padron?cuit={Uri.EscapeDataString(cuit)}";
        if (!string.IsNullOrEmpty(cuitEmisor))
            url += $"&cuitEmisor={Uri.EscapeDataString(cuitEmisor)}";
        return await GetAsync<ArcaPadronDto>(url);
    }

    // --- Alta de clientes por enlace público ---
    private record AltaCountResp(int Count);
    private record AltaOkResp(bool Ok);

    /// <summary>Devuelve/genera el enlace público para que el cliente cargue su alta.</summary>
    public async Task<AltaLinkDto?> GetAltaClientesLinkAsync()
        => await GetAsync<AltaLinkDto>("/api/cafe/alta-clientes/link");

    /// <summary>Genera un token nuevo (invalida el enlace anterior).</summary>
    public async Task<AltaLinkDto?> RegenerarAltaClientesLinkAsync()
        => await PostAsync<AltaLinkDto>("/api/cafe/alta-clientes/regenerar-link", new { });

    public async Task<List<CafeClienteAltaDto>?> GetAltasClientesPendientesAsync()
        => await GetAsync<List<CafeClienteAltaDto>>("/api/cafe/alta-clientes/pendientes");

    public async Task<int> GetAltasClientesPendientesCountAsync()
    {
        var r = await GetAsync<AltaCountResp>("/api/cafe/alta-clientes/pendientes/count");
        return r?.Count ?? 0;
    }

    public async Task<AprobarAltaResultDto?> AprobarAltaClienteAsync(int id, AprobarAltaClienteRequest req)
        => await PostAsync<AprobarAltaResultDto>($"/api/cafe/alta-clientes/{id}/aprobar", req);

    public async Task<bool> RechazarAltaClienteAsync(int id, string? motivo, string? operador)
    {
        var r = await PostAsync<AltaOkResp>($"/api/cafe/alta-clientes/{id}/rechazar", new { motivo, operador });
        return r?.Ok ?? false;
    }

    /// <summary>Marca una solicitud de alta como ya cargada (la saca de pendientes y la enlaza
    /// al cliente creado). Se usa cuando el operador la terminó de cargar desde la pantalla de Clientes.</summary>
    public async Task<bool> MarcarAltaCargadaAsync(int id, int clienteId, string? operador)
    {
        var r = await PostAsync<AltaOkResp>($"/api/cafe/alta-clientes/{id}/marcar-cargada", new { clienteId, operador });
        return r?.Ok ?? false;
    }

    // Métodos PÚBLICOS (los usa el formulario sin login; los endpoints son AllowAnonymous).
    // token vacío => enlace FIJO y corto /alta-cliente (endpoints "abiertos", sin token).
    public async Task<AltaInitDto?> AltaPublicaInitAsync(string token)
    {
        var url = string.IsNullOrEmpty(token)
            ? "/api/cafe/alta-clientes/publica/init"
            : $"/api/cafe/alta-clientes/publica/{token}/init";
        var resp = await _http.GetAsync(url);
        return await resp.Content.ReadFromJsonAsync<AltaInitDto>();
    }

    public async Task<ArcaPadronDto?> AltaPublicaPadronAsync(string token, string cuit)
    {
        var url = string.IsNullOrEmpty(token)
            ? $"/api/cafe/alta-clientes/publica/padron?cuit={Uri.EscapeDataString(cuit)}"
            : $"/api/cafe/alta-clientes/publica/{token}/padron?cuit={Uri.EscapeDataString(cuit)}";
        var resp = await _http.GetAsync(url);
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadFromJsonAsync<ArcaPadronDto>();
    }

    public async Task<AltaEnviarResultDto?> AltaPublicaEnviarAsync(string token, AltaClientePublicaRequest req)
    {
        var url = string.IsNullOrEmpty(token)
            ? "/api/cafe/alta-clientes/publica"
            : $"/api/cafe/alta-clientes/publica/{token}";
        var resp = await _http.PostAsJsonAsync(url, req);
        return await resp.Content.ReadFromJsonAsync<AltaEnviarResultDto>();
    }

    // --- Cotizaciones ---
    public async Task<DolarBnaDto?> GetDolarBnaAsync()
        => await GetAsync<DolarBnaDto>("/api/quotes/dolar-bna");

    /// <summary>Sumatoria de kg de café FRIKAF vendidos en el mes en curso.</summary>
    public async Task<CoffeeMonthlyKgDto?> GetCoffeeMonthlyKgAsync()
        => await GetAsync<CoffeeMonthlyKgDto>("/api/dashboard/coffee-monthly-kg");

    public record CoffeeMonthlyHistoricoRow(int Year, int Month, DateTime PeriodStart, decimal KgTotal, int Items);
    public async Task<List<CoffeeMonthlyHistoricoRow>?> GetCoffeeMonthlyKgHistoricoAsync(int meses = 12)
        => await GetAsync<List<CoffeeMonthlyHistoricoRow>>($"/api/dashboard/coffee-monthly-kg-historico?meses={meses}");

    public async Task<CoffeeStockKgDto?> GetCoffeeStockKgAsync()
        => await GetAsync<CoffeeStockKgDto>("/api/dashboard/coffee-stock-kg");

    /// <summary>2026-07-08: espacio en disco del servidor (lo registra el robot de las 2 AM).</summary>
    public async Task<DiskUsageDto?> GetDiskUsageAsync()
        => await GetAsync<DiskUsageDto>("/api/dashboard/disk-usage");

    /// <summary>Resumen financiero (ventas del mes + saldos a cobrar de clientes).</summary>
    public async Task<SalesSummaryDto?> GetSalesSummaryAsync()
        => await GetAsync<SalesSummaryDto>("/api/dashboard/sales-summary");

    // ════════════════════════════════════════════════════════════════════════════════
    // 2026-06-25: Dashboard nuevo — equipo trabajando ahora + resumen del día
    // ════════════════════════════════════════════════════════════════════════════════
    public record DashboardEquipoItem(
        int NomEmpleadoId, string Nombre, string? ApodoKiosko, string? ApodoRepartidor,
        string Estado, string? HoraEntrada, string? HoraSalida, string? Trabajado,
        decimal PorRendir, decimal Pagado, decimal LeDebo, bool TieneRepartidor,
        decimal PorRendirVentas = 0, decimal PorRendirAlquiler = 0,
        // 2026-07-04: carga del repartidor para la card del dashboard.
        // Ventas asignadas via QR y aun sin entregar / ya entregadas hoy por este repartidor.
        int VentasPendientes = 0, int VentasEntregadasHoy = 0,
        // Alquileres entregados/retirados HOY por este repartidor.
        int AlqEntregadosHoy = 0, int AlqRetiradosHoy = 0,
        // 2026-08-15: la ruta de HOY contada sobre las mismas paradas del mapa (envíos de MeLi,
        // ventas, alquileres y visitas juntos) + por dónde anda: último domicilio entregado y hora.
        int RutaEntregadas = 0, int RutaFaltan = 0,
        // 2026-09-02: paradas cerradas SIN entregar (canceladas, "no encontró", MeLi avisó que no se
        // entregó, venta anulada). No son entregas ni pendientes: RutaFaltan ya viene sin ellas.
        int RutaNoEntregadas = 0,
        string? UltimoDomicilio = null, string? UltimaEntregaHora = null,
        // Minutos desde la última entrega (-1 = todavía no entregó nada hoy).
        int MinutosSinMarcar = -1,
        List<string>? EntregasHoras = null,
        // 2026-11-11 (2ª): lo que hay que pagarle hoy (o quedó atrasado) por fecha de pago de sus extras.
        decimal PagarHoy = 0, string? PagarHoyDetalle = null, string? PagarHoyTipo = null,
        int PagarHoyAnio = 0, int PagarHoyMes = 0, bool PagarHoyAtrasado = false,
        // 2026-11-16: "Equipo hoy" sin contradicciones + vacaciones, tareas, rendir, salida sin fichar, tipos de parada.
        bool ActivoHoy = false, DateTime? VacacionesHasta = null,
        int TareasPendientes = 0, string? TareasDetalle = null,
        int CobrosARendir = 0, DateTime? RendirDesde = null,
        DateTime? SalidaSinFichar = null,
        int RutaFlex = 0, int RutaMe1 = 0, int RutaVentas = 0, int RutaAlquiler = 0, int RutaOtras = 0,
        string? Coche = null);   // 20/11/2026: con qué vehículo salió hoy
    public record DashboardEquipoResumen(int Trabajando, int Salio, int SinFichar, int NoFicha);
    public record DashboardEquipoResponse(List<DashboardEquipoItem> Items, DashboardEquipoResumen Resumen, DateTime Fecha);

    public async Task<DashboardEquipoResponse?> GetDashboardEquipoAsync()
        => await GetAsync<DashboardEquipoResponse>("/api/dashboard/equipo-dia");

    // 2026-11-13: ficha completa de cada empleado desplegable en "Equipo hoy" (solo el dueño).
    public record EquipoUltimoDto(int EmpId, DateTime CuandoUtc, string Texto, string Donde);
    public record EquipoMovDto(string Hora, string Texto, string Donde);
    public record EquipoSemanaDto(string Clase, int Cantidad);
    public record EquipoUltimoFichaDto(DateTime CuandoUtc, string Texto, string Donde);
    public record EquipoLiqDto(int Id, int Anio, int Mes, decimal NetoAPagar, decimal Adelantos, string Estado,
        decimal DiasTrabajados, decimal KgCafe, decimal Pagado, DateTime? UltimoPago);
    public record EquipoVacDto(int Periodo, int LeTocan, int Tomadas, int Pedidas,
        DateTime? ProximaDesde, DateTime? ProximaHasta, string? ProximaEstado);
    public record EquipoDocDto(int Id, string FileName, DateTime UploadedAt);
    public record EquipoLinkDto(string Que, string Ruta);
    public record EquipoFichaDto(int Id, string Nombre, string? Puesto, DateTime FechaIngreso, string? Documento,
        string? TelefonoContacto, string? TelefonoFamiliar, string? Email, string? Domicilio,
        string? Banco, string? Cbu, string? Alias,
        string ModalidadSueldo, decimal SueldoBase, decimal JornalDiario, decimal ValorHora,
        decimal? ComisionPorcentaje, decimal ComisionPorKg, decimal BonoFijo,
        DateTime Dia, List<EquipoMovDto> DelDia, int[] Ritmo, List<EquipoSemanaDto> Semana,
        EquipoUltimoFichaDto? Ultimo, List<string> UsaDesde, string Fichar,
        EquipoLiqDto? MesActual, EquipoLiqDto? MesAnterior, EquipoVacDto Vacaciones,
        List<EquipoDocDto> Documentos, List<EquipoLinkDto> Links,
        List<EquipoFichadaDto>? Fichadas = null);
    /// <summary>2026-11-16: un día del fichaje (hora argentina, "HH:mm").</summary>
    public record EquipoFichadaDto(DateTime Fecha, string? Entrada, string? Salida, string? Horas);

    public async Task<List<EquipoUltimoDto>?> GetEquipoUltimosAsync()
        => await GetAsync<List<EquipoUltimoDto>>("/api/equipo-ficha/ultimos");

    public async Task<EquipoFichaDto?> GetEquipoFichaAsync(int empId, DateTime? dia = null)
        => await GetAsync<EquipoFichaDto>($"/api/equipo-ficha/{empId}" + (dia is null ? "" : $"?fecha={dia:yyyy-MM-dd}"));

    // 2026-07-04: historial de ventas por mes para el mini gráfico en la card "Ventas del mes".
    public record MonthlySalesPointDto(
        int Year, int Month, string MonthLabel,
        decimal TotalGeneral, int TotalCount,
        decimal CotizacionesTotal, int CotizacionesCount,
        decimal FacturasConIva, decimal FacturasSinIva, int FacturasCount);

    public async Task<List<MonthlySalesPointDto>?> GetMonthlySalesHistoryAsync(int months = 12)
        => await GetAsync<List<MonthlySalesPointDto>>($"/api/dashboard/monthly-sales-history?months={months}");

    public record DashboardResumenDiaDto(
        int ChequesHoyCantidad, decimal ChequesHoyImporte,
        int ChequesProxima7DiasCantidad, decimal ChequesProxima7DiasImporte,
        int PreguntasMeliPendientes, int PreguntasMeliNoVistas);

    public async Task<DashboardResumenDiaDto?> GetDashboardResumenDiaAsync()
        => await GetAsync<DashboardResumenDiaDto>("/api/dashboard/resumen-dia");

    /// <summary>
    /// Sube una imagen de marca (logo, fondo, etc) bajo una key. Si ya hay una con
    /// la misma key, se reemplaza. La imagen luego se sirve desde /api/branding/{key}.
    /// </summary>
    public async Task UploadBrandingImageAsync(string key, Stream stream, string fileName, string contentType)
    {
        await SetAuthHeaderAsync();
        using var content = new MultipartFormDataContent();
        var streamContent = new StreamContent(stream);
        if (!string.IsNullOrEmpty(contentType))
            streamContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
        content.Add(streamContent, "file", string.IsNullOrEmpty(fileName) ? "upload" : fileName);

        var response = await _http.PostAsync($"/api/branding/upload/{Uri.EscapeDataString(key)}", content);
        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync();
            throw new InvalidOperationException(string.IsNullOrEmpty(error) ? response.ReasonPhrase : error);
        }
    }

    /// <summary>2026-07-03: borra una imagen de branding (usada por el overlay de personalizacion de cards del dashboard).</summary>
    public async Task DeleteBrandingImageAsync(string key)
    {
        await SetAuthHeaderAsync();
        var response = await _http.DeleteAsync($"/api/branding/{Uri.EscapeDataString(key)}");
        if (!response.IsSuccessStatusCode && (int)response.StatusCode != 404)
        {
            var error = await response.Content.ReadAsStringAsync();
            throw new InvalidOperationException(string.IsNullOrEmpty(error) ? response.ReasonPhrase : error);
        }
    }

    // --- Stock batches (lotes con vencimiento) ---
    public async Task<List<StockBatchDto>?> GetStockBatchesAsync(int productId)
        => await GetAsync<List<StockBatchDto>>($"/api/products/{productId}/stock-batches");

    public async Task<StockBatchDto?> CreateStockBatchAsync(int productId, CreateStockBatchRequest request)
        => await PostAsync<StockBatchDto>($"/api/products/{productId}/stock-batches", request);

    public async Task<StockBatchDto?> UpdateStockBatchAsync(int batchId, UpdateStockBatchRequest request)
        => await PutAsync<StockBatchDto>($"/api/stock-batches/{batchId}", request);

    public async Task<bool> DeleteStockBatchAsync(int batchId)
        => await DeleteAsync($"/api/stock-batches/{batchId}");

    // --- Combos ---
    public async Task<List<ComboDto>?> GetCombosAsync()
        => await GetAsync<List<ComboDto>>("/api/combos");

    public async Task<string?> GetNextComboSkuAsync()
    {
        var res = await GetAsync<Dictionary<string, string>>("/api/combos/next-sku");
        return res?.GetValueOrDefault("sku");
    }

    public async Task<ComboDto?> CreateComboAsync(CreateComboRequest request)
        => await PostAsync<ComboDto>("/api/combos", request);

    public async Task<ComboDto?> UpdateComboAsync(int id, UpdateComboRequest request)
        => await PutAsync<ComboDto>($"/api/combos/{id}", request);

    public async Task<bool> DeleteComboAsync(int id)
        => await DeleteAsync($"/api/combos/{id}");

    public async Task<bool> DeleteProductAsync(int id)
    {
        return await DeleteAsync($"/api/products/{id}");
    }

    // --- Integrations ---
    public async Task<List<IntegrationDto>?> GetIntegrationsAsync()
    {
        return await GetAsync<List<IntegrationDto>>("/api/integrations");
    }

    public async Task<IntegrationDto?> GetIntegrationAsync(string provider)
    {
        return await GetAsync<IntegrationDto>($"/api/integrations/{provider}");
    }

    public async Task<IntegrationDto?> SaveIntegrationAsync(SaveIntegrationRequest request)
    {
        return await PostAsync<IntegrationDto>("/api/integrations", request);
    }

    public async Task<bool> DeleteIntegrationAsync(string provider)
    {
        return await DeleteAsync($"/api/integrations/{provider}");
    }

    public async Task<string?> TestEmailAsync()
    {
        await SetAuthHeaderAsync();
        var response = await _http.PostAsync("/api/integrations/email-smtp/test", null);

        if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
        {
            await _authService.LogoutAsync();
            _navigation.NavigateTo("/login", forceLoad: true);
            return null;
        }

        var body = await response.Content.ReadAsStringAsync();
        try
        {
            var doc = System.Text.Json.JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("message", out var msg))
                return msg.GetString();
            if (doc.RootElement.TryGetProperty("error", out var err))
                throw new Exception(err.GetString());
        }
        catch (System.Text.Json.JsonException) { }

        if (!response.IsSuccessStatusCode)
            throw new Exception($"Error del servidor ({response.StatusCode})");

        return body;
    }

    // 2026-09-30: respaldo automático de todos los comprobantes en Drive.
    public record DriveRespaldoEstadoDto(bool Activo, bool DriveConectado, int Subidos, int Pendientes, int ConError,
        DateTime? UltimaSubidaAt, string? UltimoError);

    public Task<DriveRespaldoEstadoDto?> GetDriveRespaldoAsync()
        => GetAsync<DriveRespaldoEstadoDto>("/api/integrations/google-drive/respaldo");

    public Task<DriveRespaldoEstadoDto?> SetDriveRespaldoAsync(bool activo)
        => PostAsync<DriveRespaldoEstadoDto>("/api/integrations/google-drive/respaldo", new { activo });

    public async Task<string?> TestGoogleDriveAsync()
    {
        await SetAuthHeaderAsync();
        var response = await _http.PostAsync("/api/integrations/google-drive/test", null);

        if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
        {
            await _authService.LogoutAsync();
            _navigation.NavigateTo("/login", forceLoad: true);
            return null;
        }

        var body = await response.Content.ReadAsStringAsync();
        try
        {
            var doc = System.Text.Json.JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("message", out var msg))
                return msg.GetString();
            if (doc.RootElement.TryGetProperty("error", out var err))
                throw new Exception(err.GetString());
        }
        catch (System.Text.Json.JsonException) { }

        if (!response.IsSuccessStatusCode)
            throw new Exception($"Error del servidor ({response.StatusCode})");

        return body;
    }

    /// <summary>Pide la URL de Google Auth al backend para abrir el popup/redirect del OAuth.</summary>
    public async Task<string?> GetGoogleDriveOAuthUrlAsync(string redirectUri)
    {
        await SetAuthHeaderAsync();
        var response = await _http.GetAsync($"/api/integrations/google-drive/oauth-start?redirectUri={Uri.EscapeDataString(redirectUri)}");

        if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
        {
            await _authService.LogoutAsync();
            _navigation.NavigateTo("/login", forceLoad: true);
            return null;
        }

        var body = await response.Content.ReadAsStringAsync();
        try
        {
            var doc = System.Text.Json.JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("url", out var u))
                return u.GetString();
            if (doc.RootElement.TryGetProperty("error", out var err))
                throw new Exception(err.GetString());
        }
        catch (System.Text.Json.JsonException) { }

        if (!response.IsSuccessStatusCode)
            throw new Exception($"Error del servidor ({response.StatusCode})");

        return null;
    }

    /// <summary>Canjea el code que devolvió Google por el refresh_token y lo guarda en el backend.</summary>
    public async Task<string?> ExchangeGoogleDriveOAuthCodeAsync(string code, string redirectUri)
    {
        await SetAuthHeaderAsync();
        var payload = new { code, redirectUri };
        var json = System.Text.Json.JsonSerializer.Serialize(payload);
        var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        var response = await _http.PostAsync("/api/integrations/google-drive/oauth-exchange", content);

        if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
        {
            await _authService.LogoutAsync();
            _navigation.NavigateTo("/login", forceLoad: true);
            return null;
        }

        var body = await response.Content.ReadAsStringAsync();
        try
        {
            var doc = System.Text.Json.JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("message", out var msg))
                return msg.GetString();
            if (doc.RootElement.TryGetProperty("error", out var err))
                throw new Exception(err.GetString());
        }
        catch (System.Text.Json.JsonException) { }

        if (!response.IsSuccessStatusCode)
            throw new Exception($"Error del servidor ({response.StatusCode})");

        return body;
    }

    /// <summary>Sube el PDF de una venta a Google Drive. Devuelve (fileId, link a Drive, fecha de subida).</summary>
    public async Task<(string fileId, string link, DateTime? subidoAt)> SubirVentaADriveAsync(int ventaId)
    {
        await SetAuthHeaderAsync();
        var response = await _http.PostAsync($"/api/cafe/ventas/{ventaId}/drive-upload", null);

        if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
        {
            await _authService.LogoutAsync();
            _navigation.NavigateTo("/login", forceLoad: true);
            return ("", "", null);
        }

        var body = await response.Content.ReadAsStringAsync();
        System.Text.Json.JsonDocument? doc = null;
        try { doc = System.Text.Json.JsonDocument.Parse(body); } catch { }

        if (!response.IsSuccessStatusCode)
        {
            var msg = "Error desconocido";
            if (doc is not null && doc.RootElement.TryGetProperty("error", out var err))
                msg = err.GetString() ?? msg;
            throw new Exception(msg);
        }

        var root = doc!.RootElement;
        var fileId = root.TryGetProperty("fileId", out var f) ? (f.GetString() ?? "") : "";
        var link = root.TryGetProperty("link", out var l) ? (l.GetString() ?? "") : "";
        DateTime? subidoAt = null;
        if (root.TryGetProperty("subidoAt", out var sa) && sa.ValueKind == System.Text.Json.JsonValueKind.String)
        {
            if (DateTime.TryParse(sa.GetString(), out var dt)) subidoAt = dt;
        }
        return (fileId, link, subidoAt);
    }

    // --- MercadoLibre Accounts ---
    public async Task<List<MeliAccountDto>?> GetMeliAccountsAsync()
    {
        return await GetAsync<List<MeliAccountDto>>("/api/meli/accounts");
    }

    public async Task<MeliAuthUrlResponse?> GetMeliAuthUrlAsync()
    {
        return await GetAsync<MeliAuthUrlResponse>("/api/meli/auth-url");
    }

    public async Task<MeliAccountDto?> MeliCallbackAsync(string code)
    {
        return await PostAsync<MeliAccountDto>("/api/meli/callback", new MeliCallbackRequest { Code = code });
    }


    public async Task<string?> CreateMeliTestUserAsync(string siteId)
    {
        await SetAuthHeaderAsync();
        var response = await _http.PostAsJsonAsync("/api/meli/test-user", new { siteId });
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            await HandleUnauthorizedAsync();
            return null;
        }
        var body = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("error", out var err))
                    throw new Exception(err.GetString());
            }
            catch (System.Text.Json.JsonException) { }
            throw new Exception(body);
        }
        return body;
    }

    public async Task<MeliAccountStatsDto?> GetMeliAccountStatsAsync(int id)
    {
        return await GetAsync<MeliAccountStatsDto>($"/api/meli/accounts/{id}/stats");
    }

    public async Task<bool> DeleteMeliAccountAsync(int id)
    {
        return await DeleteAsync($"/api/meli/accounts/{id}");
    }

    // --- ARCA (scraping) Accounts ---
    public async Task<List<ArcaAccountDto>?> GetArcaAccountsAsync()
        => await GetAsync<List<ArcaAccountDto>>("/api/arca/accounts");

    public async Task<ArcaAccountDto?> CreateArcaAccountAsync(CreateArcaAccountRequest request)
        => await PostAsync<ArcaAccountDto>("/api/arca/accounts", request);

    public async Task<ArcaAccountDto?> UpdateArcaAccountAsync(int id, UpdateArcaAccountRequest request)
        => await PutAsync<ArcaAccountDto>($"/api/arca/accounts/{id}", request);

    public async Task<bool> DeleteArcaAccountAsync(int id)
        => await DeleteAsync($"/api/arca/accounts/{id}");

    /// <summary>Dispara el test (login + scraping) — responde inmediato. Pollear status.</summary>
    public async Task<(bool ok, string? error)> StartArcaTestAsync(int accountId)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsync($"/api/arca/accounts/{accountId}/test", null);
        if (resp.StatusCode == HttpStatusCode.Unauthorized)
        {
            await HandleUnauthorizedAsync();
            return (false, "Sesión expirada");
        }
        if (resp.IsSuccessStatusCode) return (true, null);
        var body = await resp.Content.ReadAsStringAsync();
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var err))
                return (false, err.GetString());
        }
        catch { }
        return (false, body);
    }

    public async Task<ArcaTestStatusDto?> GetArcaTestStatusAsync()
        => await GetAsync<ArcaTestStatusDto>("/api/arca/test/status");

    // --- ARCA Webservice (certificados .pfx) ---
    public async Task<List<ArcaWebserviceAccountDto>?> GetArcaWebserviceAccountsAsync()
        => await GetAsync<List<ArcaWebserviceAccountDto>>("/api/arca-webservice/accounts");

    public async Task<(bool ok, string? error, ArcaWebserviceAccountDto? dto)> UploadArcaWebserviceAccountAsync(
        string cuit, string? alias, string? password, string environment, Stream fileStream, string fileName, int? ptoVta = null)
    {
        await SetAuthHeaderAsync();
        using var content = new MultipartFormDataContent();
        var streamContent = new StreamContent(fileStream);
        streamContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/x-pkcs12");
        content.Add(streamContent, "file", fileName);
        content.Add(new StringContent(cuit ?? ""), "cuit");
        if (!string.IsNullOrEmpty(alias)) content.Add(new StringContent(alias), "alias");
        if (!string.IsNullOrEmpty(password)) content.Add(new StringContent(password), "password");
        content.Add(new StringContent(string.IsNullOrEmpty(environment) ? "production" : environment), "environment");
        if (ptoVta.HasValue && ptoVta.Value > 0) content.Add(new StringContent(ptoVta.Value.ToString()), "ptoVta");

        var response = await _http.PostAsync("/api/arca-webservice/accounts", content);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            await HandleUnauthorizedAsync();
            return (false, "Sesión expirada", null);
        }
        if (response.IsSuccessStatusCode)
        {
            var dto = await response.Content.ReadFromJsonAsync<ArcaWebserviceAccountDto>();
            return (true, null, dto);
        }
        var body = await response.Content.ReadAsStringAsync();
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var err))
                return (false, err.GetString(), null);
        }
        catch { }
        return (false, body, null);
    }

    public async Task<ArcaWebserviceAccountDto?> UpdateArcaWebserviceAccountAsync(int id, UpdateArcaWebserviceAccountRequest req)
        => await PutAsync<ArcaWebserviceAccountDto>($"/api/arca-webservice/accounts/{id}", req);

    public async Task<bool> DeleteArcaWebserviceAccountAsync(int id)
        => await DeleteAsync($"/api/arca-webservice/accounts/{id}");

    // Wizard de generación de certificado (CSR → .crt → .pfx)
    public async Task<(bool ok, string? error, GenerateArcaCsrResponseDto? dto)> GenerateArcaCsrAsync(string cuit, string alias)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync("/api/arca-webservice/csr", new { cuit, alias });
        if (resp.StatusCode == HttpStatusCode.Unauthorized)
        {
            await HandleUnauthorizedAsync();
            return (false, "Sesión expirada", null);
        }
        if (resp.IsSuccessStatusCode)
        {
            var dto = await resp.Content.ReadFromJsonAsync<GenerateArcaCsrResponseDto>();
            return (true, null, dto);
        }
        var body = await resp.Content.ReadAsStringAsync();
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var err))
                return (false, err.GetString(), null);
        }
        catch { }
        return (false, body, null);
    }

    /// <summary>Devuelve los bytes del .csr generado (para descargar desde Blazor).</summary>
    public async Task<(byte[]? bytes, string? error)> DownloadArcaCsrAsync(int csrId)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.GetAsync($"/api/arca-webservice/csr/{csrId}/download");
        if (resp.StatusCode == HttpStatusCode.Unauthorized)
        {
            await HandleUnauthorizedAsync();
            return (null, "Sesión expirada");
        }
        if (!resp.IsSuccessStatusCode) return (null, $"HTTP {(int)resp.StatusCode}");
        var bytes = await resp.Content.ReadAsByteArrayAsync();
        return (bytes, null);
    }

    public async Task<TestCertificateResultDto?> TestArcaCertificateAsync(int accountId)
        => await PostAsync<TestCertificateResultDto>($"/api/arca-webservice/accounts/{accountId}/test-certificate", new { });

    public async Task<UltimosComprobantesResultDto?> GetArcaLastComprobantesAsync(int accountId, UltimosComprobantesRequest req)
        => await PostAsync<UltimosComprobantesResultDto>($"/api/arca-webservice/accounts/{accountId}/last-comprobantes", req);

    public async Task<ConsultaComprobanteResultDto?> ConsultarArcaComprobanteAsync(int accountId, int ptoVta, int cbteTipo, int cbteNro)
        => await PostAsync<ConsultaComprobanteResultDto>($"/api/arca-webservice/accounts/{accountId}/consultar-comprobante",
            new { ptoVta, cbteTipo, cbteNro });

    public async Task<ComprobanteEmitidoDto?> GenerateArcaComprobanteAsync(int accountId, EmitirComprobanteRequest req)
        => await PostAsync<ComprobanteEmitidoDto>($"/api/arca-webservice/accounts/{accountId}/generate-comprobante", req);

    // --- ARCA Emisor (ficha de empresa) ---
    public async Task<List<ArcaEmisorDto>?> GetArcaEmisoresAsync()
        => await GetAsync<List<ArcaEmisorDto>>("/api/arca-emisor");

    public async Task<ArcaEmisorDto?> GetArcaEmisorAsync(string cuit)
        => await GetAsync<ArcaEmisorDto>($"/api/arca-emisor/{cuit}");

    public async Task<ArcaEmisorDto?> UpsertArcaEmisorAsync(UpsertArcaEmisorRequest req)
        => await PostAsync<ArcaEmisorDto>("/api/arca-emisor", req);

    public async Task<(bool ok, string? error, ArcaEmisorDto? dto)> UploadArcaEmisorLogoAsync(string cuit, Stream stream, string fileName, string contentType)
    {
        await SetAuthHeaderAsync();
        using var content = new MultipartFormDataContent();
        var streamContent = new StreamContent(stream);
        streamContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(string.IsNullOrEmpty(contentType) ? "application/octet-stream" : contentType);
        content.Add(streamContent, "file", fileName);
        var resp = await _http.PostAsync($"/api/arca-emisor/{cuit}/logo", content);
        if (resp.StatusCode == HttpStatusCode.Unauthorized)
        {
            await HandleUnauthorizedAsync();
            return (false, "Sesión expirada", null);
        }
        if (resp.IsSuccessStatusCode)
        {
            var dto = await resp.Content.ReadFromJsonAsync<ArcaEmisorDto>();
            return (true, null, dto);
        }
        var body = await resp.Content.ReadAsStringAsync();
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var err)) return (false, err.GetString(), null);
        }
        catch { }
        return (false, body, null);
    }

    public async Task<bool> DeleteArcaEmisorLogoAsync(string cuit)
        => await DeleteAsync($"/api/arca-emisor/{cuit}/logo");

    /// <summary>Devuelve bytes del PDF de un comprobante autorizado, o null si fallo.</summary>
    public async Task<(byte[]? bytes, string? error)> GetArcaComprobantePdfAsync(int accountId, int ptoVta, int cbteTipo, int cbteNro)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync(
            $"/api/arca-webservice/accounts/{accountId}/comprobante-pdf",
            new { ptoVta, cbteTipo, cbteNro });
        if (resp.StatusCode == HttpStatusCode.Unauthorized)
        {
            await HandleUnauthorizedAsync();
            return (null, "Sesión expirada");
        }
        if (resp.IsSuccessStatusCode)
        {
            return (await resp.Content.ReadAsByteArrayAsync(), null);
        }
        var body = await resp.Content.ReadAsStringAsync();
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var err))
                return (null, err.GetString());
        }
        catch { }
        return (null, body);
    }

    public async Task<(bool ok, string? error, ArcaWebserviceAccountDto? dto)> FinalizeArcaCsrAsync(
        int csrId, Stream crtStream, string crtFileName, string? password, string environment, string? alias)
    {
        await SetAuthHeaderAsync();
        using var content = new MultipartFormDataContent();
        var streamContent = new StreamContent(crtStream);
        streamContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        content.Add(streamContent, "crt", crtFileName);
        if (!string.IsNullOrEmpty(password)) content.Add(new StringContent(password), "password");
        content.Add(new StringContent(string.IsNullOrEmpty(environment) ? "production" : environment), "environment");
        if (!string.IsNullOrEmpty(alias)) content.Add(new StringContent(alias), "alias");

        var resp = await _http.PostAsync($"/api/arca-webservice/csr/{csrId}/finalize", content);
        if (resp.StatusCode == HttpStatusCode.Unauthorized)
        {
            await HandleUnauthorizedAsync();
            return (false, "Sesión expirada", null);
        }
        if (resp.IsSuccessStatusCode)
        {
            var dto = await resp.Content.ReadFromJsonAsync<ArcaWebserviceAccountDto>();
            return (true, null, dto);
        }
        var body = await resp.Content.ReadAsStringAsync();
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var err))
                return (false, err.GetString(), null);
        }
        catch { }
        return (false, body, null);
    }

    /// <summary>Dispara la descarga de Mis Comprobantes (Emitidos + Recibidos) — pollear status.</summary>
    public async Task<(bool ok, string? error)> StartArcaComprobantesAsync(int accountId, ArcaRangoFechasRequest rango)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync($"/api/arca/accounts/{accountId}/comprobantes", rango);
        if (resp.StatusCode == HttpStatusCode.Unauthorized)
        {
            await HandleUnauthorizedAsync();
            return (false, "Sesión expirada");
        }
        if (resp.IsSuccessStatusCode) return (true, null);
        var body = await resp.Content.ReadAsStringAsync();
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var err))
                return (false, err.GetString());
        }
        catch { }
        return (false, body);
    }

    // --- MercadoLibre Orders ---
    public async Task<MeliOrdersResponse?> GetMeliOrdersAsync(DateTime from, DateTime to, int? accountId = null, string? buscar = null)
    {
        var url = $"/api/meli/orders?from={from:yyyy-MM-ddTHH:mm:ss}&to={to:yyyy-MM-ddTHH:mm:ss}";
        if (accountId.HasValue)
            url += $"&accountId={accountId.Value}";
        return await GetAsync<MeliOrdersResponse>(url + BuscarQs(buscar));
    }

    // 2026-09-28: cuánto deja cada venta de MeLi (lo que informa Mercado Pago + costo del sistema).
    // Solo responde a quien tiene permiso de Órdenes; si no, devuelve null.
    public record OrdenFinanzaDto(long MeliOrderId, long? PackId, decimal Vendido,
        decimal? Comision, decimal? Envio, decimal? Retenciones, decimal? Otros, decimal? Neto,
        decimal? Costo, bool Consultado);
    /// <summary>Con texto, el listado busca en todas las fechas (por usuario o número de venta).</summary>
    private static string BuscarQs(string? b) => string.IsNullOrWhiteSpace(b) ? "" : $"&buscar={Uri.EscapeDataString(b.Trim())}";
    public async Task<List<OrdenFinanzaDto>?> GetOrdenesFinanzasAsync(DateTime from, DateTime to, string? buscar = null)
    {
        try { return await GetAsync<List<OrdenFinanzaDto>>($"/api/meli/orders/finanzas?from={from:yyyy-MM-ddTHH:mm:ss}&to={to:yyyy-MM-ddTHH:mm:ss}" + BuscarQs(buscar)); }
        catch { return null; }
    }

    // 30/12/2026: cartel de factura y botón Facturar de Órdenes (ventas que MeLi no facturó).
    public record MeliFacturaEstadoDto(long MeliOrderId, string Estado, string? Numero, int? PropiaId, string? Aviso,
        bool FaltaSubir = false, string? SubidaError = null, DateTime? MensajeAt = null, string? MensajeError = null, bool PuedeMandar = false);
    public record MeliFacturaRenglon(string Descripcion, decimal Cantidad, decimal PrecioConIva);
    public class MeliFacturaBorradorDto
    {
        public string Empresa { get; set; } = "";
        public string EmpresaCuit { get; set; } = "";
        public string Comprador { get; set; } = "";
        public string Nombre { get; set; } = "";
        public string? Domicilio { get; set; }
        public int DocTipo { get; set; }
        public string DocNro { get; set; } = "";
        public int CondicionIvaId { get; set; }
        public List<MeliFacturaRenglon> Items { get; set; } = new();
        public decimal Total { get; set; }
        public decimal EnvioCobrado { get; set; }
        public string? Aviso { get; set; }
        public bool DeArca { get; set; }
        public bool ModoPrueba { get; set; }
    }
    public record MeliFacturaResultadoDto(bool Ok, string Mensaje, int? PropiaId);
    public async Task<List<MeliFacturaEstadoDto>?> GetMeliFacturasEstadoAsync(DateTime from, DateTime to, string? buscar = null)
    {
        try { return await GetAsync<List<MeliFacturaEstadoDto>>($"/api/meli/orders/facturas?from={from:yyyy-MM-ddTHH:mm:ss}&to={to:yyyy-MM-ddTHH:mm:ss}" + BuscarQs(buscar)); }
        catch { return null; }
    }
    public async Task<(MeliFacturaBorradorDto? Dto, string? Error)> GetMeliFacturaBorradorAsync(long orderId)
    {
        await SetAuthHeaderAsync();
        try
        {
            var r = await _http.GetAsync($"/api/meli/orders/facturas/borrador/{orderId}");
            await ThrowIfErrorAsync(r);
            return (await r.Content.ReadFromJsonAsync<MeliFacturaBorradorDto>(), null);
        }
        catch (Exception ex) { return (null, ex.Message); }
    }
    public async Task<MeliFacturaResultadoDto?> EmitirMeliFacturaAsync(long orderId, MeliFacturaBorradorDto b)
        => await PostAsync<MeliFacturaResultadoDto>($"/api/meli/orders/facturas/emitir/{orderId}",
            new { b.Nombre, b.Domicilio, b.DocTipo, b.DocNro, b.CondicionIvaId, TotalVisto = b.Total });

    public async Task<MeliFacturaResultadoDto?> SubirMeliFacturaAsync(int id)
        => await PostAsync<MeliFacturaResultadoDto>($"/api/meli/orders/facturas/{id}/subir", new { });

    public async Task<MeliFacturaResultadoDto?> MandarMeliFacturaAsync(int id)
        => await PostAsync<MeliFacturaResultadoDto>($"/api/meli/orders/facturas/{id}/mensaje", new { });

    public async Task<MeliOrderSyncResult?> SyncMeliOrdersAsync(DateTime from, DateTime to)
    {
        var url = $"/api/meli/orders/sync?from={from:yyyy-MM-ddTHH:mm:ss}&to={to:yyyy-MM-ddTHH:mm:ss}";
        return await PostAsync<MeliOrderSyncResult>(url, new { });
    }

    // --- MercadoLibre Items ---
    public async Task<MeliItemsResponse?> GetMeliItemsAsync(int? accountId = null, string? status = null)
    {
        var url = "/api/meli/items";
        var queryParams = new List<string>();
        if (accountId.HasValue)
            queryParams.Add($"accountId={accountId.Value}");
        if (!string.IsNullOrEmpty(status))
            queryParams.Add($"status={status}");
        if (queryParams.Any())
            url += "?" + string.Join("&", queryParams);
        return await GetAsync<MeliItemsResponse>(url);
    }

    public async Task<MeliItemSyncResult?> SyncMeliItemsAsync(string? status = null, int? accountId = null)
    {
        var url = "/api/meli/items/sync";
        var queryParams = new List<string>();
        if (!string.IsNullOrEmpty(status)) queryParams.Add($"status={status}");
        if (accountId.HasValue) queryParams.Add($"accountId={accountId.Value}");
        if (queryParams.Any()) url += "?" + string.Join("&", queryParams);
        return await PostAsync<MeliItemSyncResult>(url, new { });
    }

    // 2026-07-10: trae una familia completa (todos los colores/modalidades, activas y pausadas) por su número.
    // Devuelve el ProgressId para pollear el progreso con el mismo endpoint que el sync normal.
    public async Task<string?> SyncMeliFamilyAsync(string familyId)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsync($"/api/meli/items/sync-family?familyId={Uri.EscapeDataString(familyId)}", null);
        if (!resp.IsSuccessStatusCode) { await ThrowIfErrorAsync(resp); return null; }
        var doc = await resp.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        return doc.TryGetProperty("ProgressId", out var pid) ? pid.GetString()
             : (doc.TryGetProperty("progressId", out var pid2) ? pid2.GetString() : null);
    }

    // 2026-07-11: trae TODAS las familias completas de una. Devuelve el ProgressId.
    public async Task<string?> SyncAllMeliFamiliesAsync()
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsync("/api/meli/items/sync-all-families", null);
        if (!resp.IsSuccessStatusCode) { await ThrowIfErrorAsync(resp); return null; }
        var doc = await resp.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        return doc.TryGetProperty("ProgressId", out var pid) ? pid.GetString()
             : (doc.TryGetProperty("progressId", out var pid2) ? pid2.GetString() : null);
    }

    // === Snapshot Contabilium pre-corte ===
    public class SnapshotTriggerResult { public bool Ok { get; set; } public DateTime Fecha { get; set; } public int Skus { get; set; } public int DurationSec { get; set; } }

    public async Task<SnapshotTriggerResult?> TriggerContabiliumSnapshotAsync()
    {
        using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromMinutes(10));
        var resp = await _http.PostAsync("/api/contabilium/snapshot/trigger", null, cts.Token);
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadFromJsonAsync<SnapshotTriggerResult>();
    }

    public string GetContabiliumSnapshotDownloadUrl(DateTime? fecha = null)
        => "/api/contabilium/snapshot/download" + (fecha.HasValue ? $"?fecha={fecha.Value:yyyy-MM-dd}" : "");

    /// <summary>Llama /api/meli/items/audit. Compara MLAs de MeLi vs sistema. No modifica nada.
    // === Reactivación de publicaciones MeLi pausadas por push erróneo ===
    public class ReactivacionCandidato
    {
        public string MeliItemId { get; set; } = "";
        public string Title { get; set; } = "";
        public string Sku { get; set; } = "";
        public int AccountId { get; set; }
        public string Nickname { get; set; } = "";
        public int CafeProductoId { get; set; }
        public string CafeProductoSku { get; set; } = "";
        public string CafeProductoNombre { get; set; } = "";
        public DateTime LastPushedToMeli { get; set; }
    }
    public class ReactivacionCandidatosResp { public int Count { get; set; } public List<ReactivacionCandidato> Items { get; set; } = new(); }
    public class ReactivacionResult { public int Procesadas { get; set; } public int Reactivadas { get; set; } public int YaActivas { get; set; } public int Errores { get; set; } public List<string> Detalles { get; set; } = new(); }

    // === Cambios detectados (precio + status MeLi) ===
    public class MeliCambioDto
    {
        public int Id { get; set; }
        public string MeliItemId { get; set; } = "";
        public string? Sku { get; set; }
        public string? Title { get; set; }
        public string Tipo { get; set; } = "";
        public string? ValorAnterior { get; set; }
        public string? ValorNuevo { get; set; }
        public decimal? Delta { get; set; }
        public decimal? DeltaPct { get; set; }
        public string Source { get; set; } = "";
        public DateTime DetectedAt { get; set; }
        public DateTime? SeenAt { get; set; }
        public string? AccountNickname { get; set; }
    }

    public async Task<List<MeliCambioDto>?> GetMeliCambiosAsync(bool soloSinVer = false, string? tipo = null, int limit = 200)
    {
        var qs = new List<string>();
        if (soloSinVer) qs.Add("soloSinVer=true");
        if (!string.IsNullOrWhiteSpace(tipo)) qs.Add($"tipo={Uri.EscapeDataString(tipo)}");
        qs.Add($"limit={limit}");
        return await GetAsync<List<MeliCambioDto>>("/api/meli/cambios?" + string.Join("&", qs));
    }

    public class CountResp { public int Count { get; set; } }
    public async Task<int> GetMeliCambiosCountPendientesAsync()
    {
        var r = await GetAsync<CountResp>("/api/meli/cambios/count-pending");
        return r?.Count ?? 0;
    }

    public async Task MarkCambioSeenAsync(int id)
        => await _http.PostAsync($"/api/meli/cambios/{id}/mark-seen", null);

    public async Task MarkAllCambiosSeenAsync()
        => await _http.PostAsync("/api/meli/cambios/mark-all-seen", null);

    /// <summary>2026-07-16: cantidad de publicaciones esperando revisión de precio (pausadas con
    /// stock / reactivadas). Alimenta el cartel rojo del layout.</summary>
    public async Task<int> GetMeliCambiosCountRevisarAsync()
    {
        var r = await GetAsync<CountResp>("/api/meli/cambios/count-revisar");
        return r?.Count ?? 0;
    }

    public class ActivarPublicacionResp { public bool Ok { get; set; } public string? Detalle { get; set; } public string? Error { get; set; } }
    /// <summary>2026-07-16: activa una publicación pausada (ya revisada) directo desde el sistema.</summary>
    public async Task<(bool ok, string? mensaje)> ActivarPublicacionMeliAsync(int cambioId)
    {
        try
        {
            var resp = await _http.PostAsync($"/api/meli/cambios/{cambioId}/activar-publicacion", null);
            var body = await resp.Content.ReadFromJsonAsync<ActivarPublicacionResp>();
            if (resp.IsSuccessStatusCode) return (true, body?.Detalle);
            return (false, body?.Error ?? $"Error {(int)resp.StatusCode}");
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    // === WhatsApp Pedidos ===
    public class WhatsAppPedidoDto
    {
        public int Id { get; set; }
        public string Telefono { get; set; } = "";
        public string TextoCrudo { get; set; } = "";
        public int? ClienteId { get; set; }
        public string? ClienteNombre { get; set; }
        public string? ProductosParseados { get; set; }
        public string? ParseError { get; set; }
        public string Estado { get; set; } = "";
        public int? VentaIdGenerada { get; set; }
        public DateTime RecibidoAt { get; set; }
        public string Source { get; set; } = "";
        public DateTime? SeenAt { get; set; }
        /// <summary>PEDIDO | COTIZACION (XC) | PRESUPUESTO (XP) | FACTURA (XF)</summary>
        public string TipoSolicitado { get; set; } = "PEDIDO";
    }

    public class WhatsAppPedidoConfig
    {
        public string Trigger { get; set; } = "#PED";
        public bool PollEnabled { get; set; }
        public bool AutoResponderEnabled { get; set; } = true;
        /// <summary>Interruptor de la IA lectora de pedidos (identifica productos/cliente).</summary>
        public bool IaEnabled { get; set; } = true;
        public List<WhatsAppPedidoTelefonoDto> Telefonos { get; set; } = new();
    }

    public class WhatsAppPedidoTelefonoDto
    {
        public int Id { get; set; }
        public string Telefono { get; set; } = "";
        public string? Etiqueta { get; set; }
        public bool Activo { get; set; } = true;
        public string? LastMessageId { get; set; }
        public DateTime? LastReadAt { get; set; }
    }

    public async Task<int> GetWhatsAppPedidosCountPendientesAsync()
    {
        var r = await GetAsync<CountResp>("/api/whatsapp/pedidos/count-pending");
        return r?.Count ?? 0;
    }

    public async Task<List<WhatsAppPedidoDto>?> ListarWhatsAppPedidosAsync(string? estado = null, bool soloSinVer = false, int limit = 100)
    {
        var qs = new List<string>();
        if (!string.IsNullOrWhiteSpace(estado)) qs.Add($"estado={Uri.EscapeDataString(estado)}");
        if (soloSinVer) qs.Add("soloSinVer=true");
        qs.Add($"limit={limit}");
        return await GetAsync<List<WhatsAppPedidoDto>>("/api/whatsapp/pedidos?" + string.Join("&", qs));
    }

    public class RecibirPedidoResp { public int Id { get; set; } public string Estado { get; set; } = ""; public string? Error { get; set; } }
    public async Task<RecibirPedidoResp?> RecibirWhatsAppPedidoAsync(string telefono, string texto, int? clienteId = null, string? source = null)
    {
        var resp = await _http.PostAsJsonAsync("/api/whatsapp/pedidos/recibir", new { telefono, texto, clienteId, source });
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadFromJsonAsync<RecibirPedidoResp>();
    }

    public async Task<bool> ReParsearWhatsAppPedidoAsync(int id)
    {
        var resp = await _http.PostAsync($"/api/whatsapp/pedidos/{id}/re-parsear", null);
        return resp.IsSuccessStatusCode;
    }

    public async Task MarkWhatsAppPedidoSeenAsync(int id)
        => await _http.PostAsync($"/api/whatsapp/pedidos/{id}/mark-seen", null);

    public async Task DescartarWhatsAppPedidoAsync(int id)
        => await _http.PostAsync($"/api/whatsapp/pedidos/{id}/descartar", null);

    public async Task<bool> EliminarWhatsAppPedidoAsync(int id)
    {
        var r = await _http.DeleteAsync($"/api/whatsapp/pedidos/{id}");
        return r.IsSuccessStatusCode;
    }

    public async Task<WhatsAppPedidoConfig?> GetWhatsAppPedidosConfigAsync()
        => await GetAsync<WhatsAppPedidoConfig>("/api/whatsapp/pedidos/config");

    public async Task<bool> SetWhatsAppPedidosConfigAsync(string trigger, bool? pollEnabled = null, bool? autoResponderEnabled = null, bool? iaEnabled = null)
    {
        var resp = await _http.PostAsJsonAsync("/api/whatsapp/pedidos/config", new { trigger, pollEnabled, autoResponderEnabled, iaEnabled });
        return resp.IsSuccessStatusCode;
    }

    public async Task<bool> ResetWhatsAppPedidosCursorAsync()
    {
        var resp = await _http.PostAsync("/api/whatsapp/pedidos/reset-cursor", null);
        return resp.IsSuccessStatusCode;
    }

    // === Teléfonos autorizados ===
    public async Task<WhatsAppPedidoTelefonoDto?> AgregarTelefonoAutorizadoAsync(string telefono, string? etiqueta)
    {
        var resp = await _http.PostAsJsonAsync("/api/whatsapp/pedidos/telefonos", new { telefono, etiqueta, activo = true });
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadFromJsonAsync<WhatsAppPedidoTelefonoDto>();
    }

    public async Task<bool> EditarTelefonoAutorizadoAsync(int id, string? telefono, string? etiqueta, bool? activo)
    {
        var resp = await _http.PostAsJsonAsync($"/api/whatsapp/pedidos/telefonos/{id}", new { telefono, etiqueta, activo });
        return resp.IsSuccessStatusCode;
    }

    public async Task<bool> BorrarTelefonoAutorizadoAsync(int id)
    {
        var resp = await _http.DeleteAsync($"/api/whatsapp/pedidos/telefonos/{id}");
        return resp.IsSuccessStatusCode;
    }

    public async Task<bool> ResetCursorTelefonoAsync(int id)
    {
        var resp = await _http.PostAsync($"/api/whatsapp/pedidos/telefonos/{id}/reset-cursor", null);
        return resp.IsSuccessStatusCode;
    }

    // Para "traer pedido" en Nueva Venta
    public async Task<List<WhatsAppPedidoDto>?> ListarPedidosDisponiblesParaVentaAsync(int limit = 50)
        => await GetAsync<List<WhatsAppPedidoDto>>($"/api/whatsapp/pedidos/disponibles-para-venta?limit={limit}");

    public async Task<bool> VincularPedidoAVentaAsync(int pedidoId, int ventaId)
    {
        var resp = await _http.PostAsJsonAsync($"/api/whatsapp/pedidos/{pedidoId}/vincular-venta", new { ventaId });
        return resp.IsSuccessStatusCode;
    }

    public async Task<ReactivacionCandidatosResp?> GetReactivacionCandidatosAsync()
        => await GetAsync<ReactivacionCandidatosResp>("/api/meli/items/reactivar-pausadas/candidatos");

    public async Task<ReactivacionResult?> ReactivarPausadasAsync(List<string>? meliItemIds = null, int stockSafeDefault = 1)
    {
        using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromMinutes(20));
        var resp = await _http.PostAsJsonAsync("/api/meli/items/reactivar-pausadas",
            new { meliItemIds, stockSafeDefault }, cts.Token);
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadFromJsonAsync<ReactivacionResult>();
    }

    /// Demora ~1-2 minutos por cuenta (paginado scroll_id de MeLi).</summary>
    public async Task<MeliAuditResult?> AuditMeliItemsAsync(int? accountId = null)
    {
        var url = "/api/meli/items/audit";
        if (accountId.HasValue) url += $"?accountId={accountId.Value}";
        // Timeout amplio porque puede demorar varios minutos
        using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromMinutes(15));
        var response = await _http.PostAsync(url, null, cts.Token);
        if (!response.IsSuccessStatusCode) return null;
        var json = await response.Content.ReadAsStringAsync();
        return System.Text.Json.JsonSerializer.Deserialize<MeliAuditResult>(json,
            new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
    }

    // ===== Historial de movimientos de stock (/cafe/historial-stock) =====
    public async Task<List<StockHistorialItem>?> GetStockHistorialAsync(DateTime? desde = null, DateTime? hasta = null,
        int? operadorId = null, int? productoId = null, string? tipoMov = null, string? texto = null, int limit = 500,
        IEnumerable<string>? tipos = null, IEnumerable<int>? productoIds = null)
    {
        var qs = new List<string>();
        if (tipos is not null && tipos.Any()) qs.Add($"tipos={Uri.EscapeDataString(string.Join(",", tipos))}");
        if (productoIds is not null && productoIds.Any()) qs.Add($"productoIds={string.Join(",", productoIds)}");
        if (desde.HasValue) qs.Add($"desde={desde.Value:yyyy-MM-dd}");
        if (hasta.HasValue) qs.Add($"hasta={hasta.Value:yyyy-MM-dd}");
        if (operadorId.HasValue) qs.Add($"operadorId={operadorId.Value}");
        if (productoId.HasValue) qs.Add($"productoId={productoId.Value}");
        if (!string.IsNullOrWhiteSpace(tipoMov)) qs.Add($"tipoMov={Uri.EscapeDataString(tipoMov)}");
        if (!string.IsNullOrWhiteSpace(texto)) qs.Add($"texto={Uri.EscapeDataString(texto)}");
        qs.Add($"limit={limit}");
        return await GetAsync<List<StockHistorialItem>>("/api/stock/admin/movimientos?" + string.Join("&", qs));
    }

    // 2026-08-25: "último ingreso" de un producto = la última vez que ENTRÓ mercadería
    // (las ventas y los descuentos no cuentan). Se muestra al elegir el producto para cargar stock.
    public record UltimoIngresoDto(DateTime? Fecha, int Cantidad, string? Operador, string? TipoMov, string? Deposito, int StockDespues);
    public async Task<UltimoIngresoDto?> GetUltimoIngresoAsync(int productoId, int? depositoId = null)
        => await GetAsync<UltimoIngresoDto>($"/api/stock/admin/ultimo-ingreso/{productoId}"
            + (depositoId.HasValue ? $"?depositoId={depositoId.Value}" : ""));

    public async Task<StockHistorialStats?> GetStockHistorialStatsAsync(DateTime? desde = null, DateTime? hasta = null)
    {
        var qs = new List<string>();
        if (desde.HasValue) qs.Add($"desde={desde.Value:yyyy-MM-dd}");
        if (hasta.HasValue) qs.Add($"hasta={hasta.Value:yyyy-MM-dd}");
        var url = "/api/stock/admin/movimientos/stats" + (qs.Count > 0 ? "?" + string.Join("&", qs) : "");
        return await GetAsync<StockHistorialStats>(url);
    }

    public async Task<(MeliItemSyncByIdBatchResult? Result, string? Error)> SyncMeliItemByIdAsync(string meliItemId)
    {
        var response = await _http.PostAsJsonAsync("/api/meli/items/sync-by-id", new { meliItemId });
        if (response.IsSuccessStatusCode)
        {
            var result = await response.Content.ReadFromJsonAsync<MeliItemSyncByIdBatchResult>();
            return (result, null);
        }
        try
        {
            var err = await response.Content.ReadFromJsonAsync<Dictionary<string, string>>();
            return (null, err is not null && err.TryGetValue("error", out var msg) ? msg : "Error al traer las publicaciones.");
        }
        catch
        {
            return (null, "Error al traer las publicaciones.");
        }
    }

    public async Task<SyncProgressResponse?> GetSyncProgressAsync(string? id = null)
    {
        var url = "/api/meli/items/sync/progress";
        if (!string.IsNullOrEmpty(id)) url += $"?id={id}";
        return await GetAsync<SyncProgressResponse>(url);
    }

    public async Task<List<ItemPromotionDto>?> GetItemPromotionsAsync(string meliItemId)
    {
        return await GetAsync<List<ItemPromotionDto>>($"/api/meli/items/{meliItemId}/promotions");
    }

    // 2026-06-01: costo del producto/combo en sistema (para calcular margen)
    public record ProductCostComp(string Sku, string Nombre, decimal CostoUnit, decimal Cantidad, decimal CostoTotal);
    public record ProductCostResp(decimal TotalCost, List<ProductCostComp> Components, string Source);
    public async Task<ProductCostResp?> GetProductCostAsync(string meliItemId)
    {
        try { return await _http.GetFromJsonAsync<ProductCostResp>($"api/meli/items/{meliItemId}/product-cost"); }
        catch { return null; }
    }

    public async Task<ListingCostDto?> GetItemCostsAsync(string meliItemId)
    {
        try
        {
            return await _http.GetFromJsonAsync<ListingCostDto>($"api/meli/items/{meliItemId}/costs");
        }
        catch
        {
            return null;
        }
    }

    public async Task<MeliItemDto?> UpdateMeliItemAsync(string meliItemId, UpdateMeliItemRequest request)
    {
        await SetAuthHeaderAsync();
        var response = await _http.PutAsJsonAsync($"/api/meli/items/{meliItemId}", request);

        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            await _authService.LogoutAsync();
            _navigation.NavigateTo("/login", forceLoad: true);
            return default;
        }

        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync();
            try
            {
                var doc = System.Text.Json.JsonDocument.Parse(errorBody);
                if (doc.RootElement.TryGetProperty("error", out var errorProp))
                    throw new Exception(errorProp.GetString());
            }
            catch (System.Text.Json.JsonException) { }
            throw new Exception($"Error del servidor ({response.StatusCode})");
        }

        return await response.Content.ReadFromJsonAsync<MeliItemDto>();
    }

    public async Task<List<OpenAiModelDto>> GetOpenAiModelsAsync()
    {
        await SetAuthHeaderAsync();
        var response = await _http.GetAsync("/api/integrations/openai/models");

        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            await _authService.LogoutAsync();
            _navigation.NavigateTo("/login", forceLoad: true);
            return new();
        }

        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync();
            try
            {
                var doc = System.Text.Json.JsonDocument.Parse(errorBody);
                if (doc.RootElement.TryGetProperty("error", out var errorProp))
                    throw new Exception(errorProp.GetString());
            }
            catch (System.Text.Json.JsonException) { }
            throw new Exception($"Error al obtener modelos ({response.StatusCode})");
        }

        return await response.Content.ReadFromJsonAsync<List<OpenAiModelDto>>() ?? new();
    }

    public async Task<List<ClaudeModelDto>> GetClaudeModelsAsync()
    {
        await SetAuthHeaderAsync();
        var response = await _http.GetAsync("/api/integrations/claude/models");

        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            await _authService.LogoutAsync();
            _navigation.NavigateTo("/login", forceLoad: true);
            return new();
        }

        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync();
            try
            {
                var doc = System.Text.Json.JsonDocument.Parse(errorBody);
                if (doc.RootElement.TryGetProperty("error", out var errorProp))
                    throw new Exception(errorProp.GetString());
            }
            catch (System.Text.Json.JsonException) { }
            throw new Exception($"Error al obtener modelos ({response.StatusCode})");
        }

        return await response.Content.ReadFromJsonAsync<List<ClaudeModelDto>>() ?? new();
    }

    public async Task<int> DeleteMeliItemsBulkAsync(List<int> ids)
    {
        await SetAuthHeaderAsync();
        var response = await _http.PostAsJsonAsync("/api/meli/items/bulk-delete", new { ids });

        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            await _authService.LogoutAsync();
            _navigation.NavigateTo("/login", forceLoad: true);
            return 0;
        }

        if (!response.IsSuccessStatusCode)
            throw new Exception($"Error al eliminar publicaciones ({response.StatusCode})");

        var result = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        return result.GetProperty("deleted").GetInt32();
    }

    public async Task<MeliPushResultDto?> PushMeliItemFromProductAsync(int itemId, bool pushPrice = true, bool pushStock = true, decimal? overridePrice = null)
    {
        await SetAuthHeaderAsync();
        var body = new { pushPrice, pushStock, overridePrice };
        var response = await _http.PostAsJsonAsync($"/api/meli/items/{itemId}/push-from-product", body);
        if (response.IsSuccessStatusCode)
            return await response.Content.ReadFromJsonAsync<MeliPushResultDto>();
        await ThrowIfErrorAsync(response);
        return null;
    }

    /// <summary>2026-05-29: persiste el ajuste de precio (% / $ / redondeo) de una publicación en DB.
    /// LEGACY: queda hasta el paso 5 del refactor, no se usa más desde el frontend.</summary>
    public async Task SetMeliItemAjustePrecioAsync(int itemId, decimal? ajustePct, decimal? ajustePesos, string? ajusteRedondeo)
    {
        await SetAuthHeaderAsync();
        var body = new { ajustePctOverride = ajustePct, ajustePesosOverride = ajustePesos, ajusteRedondeoOverride = ajusteRedondeo };
        var response = await _http.PutAsJsonAsync($"/api/meli/items/{itemId}/ajuste-precio", body);
        if (!response.IsSuccessStatusCode) await ThrowIfErrorAsync(response);
    }

    /// <summary>2026-06-03: copia el ajuste del item id a todas las MLAs con el mismo FamilyId.
    /// Devuelve la cantidad de items hermanos a los que se propago.</summary>
    public async Task<int> PropagarAjusteAFamiliaAsync(int itemId)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsync($"/api/meli/items/{itemId}/propagar-ajuste-a-familia", null);
        if (!resp.IsSuccessStatusCode) { await ThrowIfErrorAsync(resp); return 0; }
        var body = await resp.Content.ReadFromJsonAsync<PropagarResp>();
        return body?.Propagados ?? 0;
    }
    private record PropagarResp(bool Ok, string FamilyId, int Propagados);

    // 2026-07-01: ajuste masivo (Fase B). Solo guarda en MeliItem_SyncConfig — NO pushea a MeLi.
    public record BulkAjusteRequest(
        List<int> ItemIds,
        decimal? AjustePct,
        decimal? AjusteFijo,
        string? AjusteRedondeo,
        bool RedondeoTocado,
        bool ModoBorrar,
        bool IncluirPrecioIndependiente);
    public record BulkAjusteResponse(int Modificados, int SaltadosPrecioIndependiente, int NoEncontrados);

    // 2026-07-02: refresh de comisiones SELECTIVO — solo las publis tildadas.
    public record RefreshSaleFeeSelectedResult(int Ok, int Fail, List<string> Errores);
    public async Task<(RefreshSaleFeeSelectedResult? resp, string? error)> RefreshSaleFeeSelectedAsync(List<int> itemIds)
    {
        await SetAuthHeaderAsync();
        try
        {
            var http = await _http.PostAsJsonAsync("/api/meli/items/refresh-salefee-selected", new { itemIds });
            if (http.IsSuccessStatusCode)
                return (await http.Content.ReadFromJsonAsync<RefreshSaleFeeSelectedResult>(), null);
            string err = "Error al refrescar";
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(await http.Content.ReadAsStringAsync());
                if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err;
            }
            catch { }
            return (null, err);
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    // 2026-07-01: masivo por ganancia — mismo motor que la ficha individual "¿Qué querés ganar?".
    public record BulkPrecioPorGananciaRequest(
        List<int> ItemIds, decimal GananciaPct, string? Redondeo,
        bool IncluirPrecioIndependiente, bool PublicarEnMeli,
        bool SoloPiso = false, bool DryRun = false);  // 2026-07-11: piso 50% + vista previa
    public record BulkPrecioPorGananciaDetail(
        int ItemId, string MeliItemId, string Titulo,
        decimal? Costo, decimal? PrecioBase, decimal? PrecioActual, decimal? PrecioNuevo,
        decimal? GananciaEstimada, decimal? MargenPct,
        bool Guardado, bool PusheadoOk, string? Mensaje);
    public record BulkPrecioPorGananciaResponse(
        int Total, int Guardados, int Pusheados, int SinCosto, int SaltadosPrecioIndep, int Errores,
        List<BulkPrecioPorGananciaDetail> Detalles);

    public async Task<(BulkPrecioPorGananciaResponse? resp, string? error)> BulkPrecioPorGananciaAsync(BulkPrecioPorGananciaRequest req)
    {
        await SetAuthHeaderAsync();
        try
        {
            var http = await _http.PostAsJsonAsync("/api/meli/items/bulk-precio-por-ganancia", req);
            if (http.IsSuccessStatusCode)
                return (await http.Content.ReadFromJsonAsync<BulkPrecioPorGananciaResponse>(), null);
            string err = "Error al aplicar";
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(await http.Content.ReadAsStringAsync());
                if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err;
            }
            catch { }
            return (null, err);
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    // 2026-07-01: Fase C — push masivo de precios cargados a MeLi.
    public record BulkPushPrecioDetail(int ItemId, string MeliItemId, bool Ok, string Message, decimal? PushedPrice);
    public record BulkPushPrecioResponse(int Total, int Pusheados, int SinAjuste, int Errores, List<BulkPushPrecioDetail> Detalles);

    public async Task<(BulkPushPrecioResponse? resp, string? error)> BulkPushPrecioAsync(List<int> itemIds)
    {
        await SetAuthHeaderAsync();
        try
        {
            var http = await _http.PostAsJsonAsync("/api/meli/items/bulk-push-precio", new { itemIds });
            if (http.IsSuccessStatusCode)
                return (await http.Content.ReadFromJsonAsync<BulkPushPrecioResponse>(), null);
            string err = "Error al pushear";
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(await http.Content.ReadAsStringAsync());
                if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err;
            }
            catch { }
            return (null, err);
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    // 2026-08-10: Piso de margen 50% MASIVO sobre TODAS las activas+pausadas.
    // Flujo: 1) preview (background, no toca precios) -> runId+progressId
    //        2) resultado (lee lo calculado, filtrable por accion)
    //        3) aplicar (background, pushea precios REALES a MeLi) -> progressId
    public record PisoMasivoPreviewResult(string? RunId, string? ProgressId);
    public record PisoMasivoDetalle(
        long Id, string? RunId, decimal GananciaPct, string? MeliItemId, int ItemDbId,
        string? Titulo, string? Sku, string? Status,
        decimal? Costo, decimal? PrecioBase, decimal? PrecioActual, decimal? PrecioNuevo,
        decimal? MargenActual, decimal? MargenNuevo, bool Confiable, string? Accion,
        string? Mensaje, bool AplicadoOk, DateTime? AplicadoAt, DateTime CreatedAt);
    public record PisoMasivoResumen(
        string? RunId, int Total, int Suben, int YaOk, int NoConfiable, int SinCosto,
        int SinBase, int Error, int Aplicadas, int ErroresAplicar, int SubenAplicables, int APerdida,
        decimal SumaHoy, decimal SumaNueva, List<PisoMasivoDetalle> Detalles);

    // Lanza la vista previa en background. NO toca precios. Devuelve runId + progressId.
    public async Task<PisoMasivoPreviewResult?> PisoMasivoPreviewAsync(decimal ganancia, bool refrescar)
    {
        await SetAuthHeaderAsync();
        var url = $"/api/meli/items/piso-masivo/preview?ganancia={ganancia.ToString(System.Globalization.CultureInfo.InvariantCulture)}"
                + $"&estados=active,paused&refrescar={(refrescar ? "true" : "false")}";
        var resp = await _http.PostAsync(url, null);
        if (!resp.IsSuccessStatusCode) { await ThrowIfErrorAsync(resp); return null; }
        return await resp.Content.ReadFromJsonAsync<PisoMasivoPreviewResult>();
    }

    // Lee el resultado ya calculado de una corrida. accion opcional filtra (SUBE, YA_OK, etc.).
    public async Task<PisoMasivoResumen?> PisoMasivoResultadoAsync(string runId, string? accion = null, int skip = 0, int take = 200)
    {
        var url = $"/api/meli/items/piso-masivo/resultado?runId={Uri.EscapeDataString(runId)}&skip={skip}&take={take}";
        if (!string.IsNullOrWhiteSpace(accion)) url += $"&accion={Uri.EscapeDataString(accion)}";
        return await GetAsync<PisoMasivoResumen>(url);
    }

    // Trae el resumen de la ULTIMA corrida (aunque la pantalla haya perdido el runId por timeout).
    // RunId viene null si no hay ninguna corrida guardada.
    public async Task<PisoMasivoResumen?> PisoMasivoUltimoAsync(string? accion = "SUBE", int take = 200)
    {
        var url = $"/api/meli/items/piso-masivo/ultimo?take={take}";
        if (!string.IsNullOrWhiteSpace(accion)) url += $"&accion={Uri.EscapeDataString(accion)}";
        return await GetAsync<PisoMasivoResumen>(url);
    }

    // Chequeo escalón $33k (SOLO LECTURA, no toca precios). Devuelve progressId; el resultado se sigue por progreso.
    public async Task<string?> PisoMasivoChequeoEscalonAsync(string runId)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsync($"/api/meli/items/piso-masivo/chequeo-escalon?runId={Uri.EscapeDataString(runId)}", null);
        if (!resp.IsSuccessStatusCode) { await ThrowIfErrorAsync(resp); return null; }
        var doc = await resp.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        return doc.TryGetProperty("progressId", out var pid) ? pid.GetString()
             : (doc.TryGetProperty("ProgressId", out var pid2) ? pid2.GetString() : null);
    }

    // Aplica SOLO las filas SUBE+confiables: pushea precios REALES a MeLi. Devuelve progressId.
    // incluirPerdida=false (default): NO toca las que hoy están a pérdida (margen < 0), quedan para después.
    public async Task<string?> PisoMasivoAplicarAsync(string runId, bool incluirPerdida = false)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsync($"/api/meli/items/piso-masivo/aplicar?runId={Uri.EscapeDataString(runId)}&incluirPerdida={(incluirPerdida ? "true" : "false")}", null);
        if (!resp.IsSuccessStatusCode) { await ThrowIfErrorAsync(resp); return null; }
        var doc = await resp.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        return doc.TryGetProperty("progressId", out var pid) ? pid.GetString()
             : (doc.TryGetProperty("ProgressId", out var pid2) ? pid2.GetString() : null);
    }

    public async Task<(BulkAjusteResponse? resp, string? error)> BulkAjustePrecioAsync(BulkAjusteRequest req)
    {
        await SetAuthHeaderAsync();
        try
        {
            var http = await _http.PostAsJsonAsync("/api/meli/items/bulk-ajuste-precio", req);
            if (http.IsSuccessStatusCode)
                return (await http.Content.ReadFromJsonAsync<BulkAjusteResponse>(), null);
            string err = "Error al guardar";
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(await http.Content.ReadAsStringAsync());
                if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err;
            }
            catch { }
            return (null, err);
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    public record PushPrecioAjustadoResultDto(bool Success, string Message, decimal? PushedPrice, decimal? PrecioBaseSistema);

    /// <summary>2026-05-29: pushea precio a MeLi calculado desde PrecioOtro del sistema + ajuste
    /// configurado en MeliItem_SyncConfig. Funciona para CUALQUIER publicación linkeada.</summary>
    public async Task<PushPrecioAjustadoResultDto?> PushPrecioAjustadoAsync(int itemId)
    {
        await SetAuthHeaderAsync();
        var response = await _http.PostAsync($"/api/meli/items/{itemId}/push-precio-ajustado", null);
        if (response.IsSuccessStatusCode)
            return await response.Content.ReadFromJsonAsync<PushPrecioAjustadoResultDto>();
        await ThrowIfErrorAsync(response);
        return null;
    }

    public record PushStockMeliItemResultDto(bool Success, string Message, int OkCount, int Skipped, int Errores);

    /// <summary>2026-05-29: push de stock para UNA publicación MeLi (legacy o componentes).
    /// Reemplaza el botón 📦 que antes usaba push-from-product (no soportaba componentes).</summary>
    public async Task<PushStockMeliItemResultDto?> PushStockMeliItemAsync(int itemId)
    {
        await SetAuthHeaderAsync();
        var response = await _http.PostAsync($"/api/meli/items/{itemId}/push-stock-meliitem", null);
        if (response.IsSuccessStatusCode)
            return await response.Content.ReadFromJsonAsync<PushStockMeliItemResultDto>();
        await ThrowIfErrorAsync(response);
        return null;
    }

    public async Task<BulkCreateProductResult?> CreateProductFromItemAsync(int itemId)
    {
        await SetAuthHeaderAsync();
        var response = await _http.PostAsync("/api/meli/items/" + itemId + "/create-product", null);

        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            await _authService.LogoutAsync();
            _navigation.NavigateTo("/login", forceLoad: true);
            return null;
        }

        if (!response.IsSuccessStatusCode)
        {
            var errorText = await response.Content.ReadAsStringAsync();
            throw new Exception(errorText);
        }

        return await response.Content.ReadFromJsonAsync<BulkCreateProductResult>();
    }

        public async Task<BulkCreateProductResult?> BulkCreateProductsAsync(List<int> ids)
    {
        await SetAuthHeaderAsync();
        var response = await _http.PostAsJsonAsync("/api/meli/items/bulk-create-products", new { ids });

        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            await _authService.LogoutAsync();
            _navigation.NavigateTo("/login", forceLoad: true);
            return null;
        }

        if (!response.IsSuccessStatusCode)
        {
            var errorText = await response.Content.ReadAsStringAsync();
            throw new Exception($"Error al crear productos ({response.StatusCode}): {errorText}");
        }

        return await response.Content.ReadFromJsonAsync<BulkCreateProductResult>();
    }


        // --- Audit Logs ---
    public async Task<AuditLogListResponse?> GetAuditLogsAsync(DateTime from, DateTime to, string? entityType = null, int page = 1)
    {
        var url = $"/api/audit-logs?from={from:yyyy-MM-ddTHH:mm:ss}&to={to:yyyy-MM-ddTHH:mm:ss}&page={page}";
        if (!string.IsNullOrEmpty(entityType))
            url += $"&entityType={entityType}";
        return await GetAsync<AuditLogListResponse>(url);
    }

    // --- MercadoLibre Order Detail ---
    public async Task<MeliOrderDetailResponse?> GetMeliOrderDetailAsync(long meliOrderId)
    {
        return await GetAsync<MeliOrderDetailResponse>($"/api/meli/orders/detail/{meliOrderId}");
    }

    public async Task<MeliOrderDetailResponse?> GetMeliPackDetailAsync(long packId)
    {
        return await GetAsync<MeliOrderDetailResponse>($"/api/meli/orders/pack-detail/{packId}");
    }

    // --- Scheduled Processes ---
    public async Task<List<ScheduledProcessDto>?> GetScheduledProcessesAsync()
    {
        return await GetAsync<List<ScheduledProcessDto>>("/api/scheduled-processes");
    }

    public async Task<ScheduledProcessDto?> UpdateProcessScheduleAsync(string code, UpdateScheduleRequest request)
    {
        return await PutAsync<ScheduledProcessDto>($"/api/scheduled-processes/{code}/schedule", request);
    }

    public async Task<RunProcessResponse?> RunProcessNowAsync(string code)
    {
        return await PostAsync<RunProcessResponse>($"/api/scheduled-processes/{code}/run", new { });
    }

    public async Task<ProcessLogListResponse?> GetProcessLogsAsync(string? code = null, int page = 1)
    {
        var url = code != null
            ? $"/api/scheduled-processes/{code}/logs?page={page}"
            : $"/api/scheduled-processes/logs?page={page}";
        return await GetAsync<ProcessLogListResponse>(url);
    }

    // --- MeLi Publish ---
    public async Task<List<CategoryPredictionDto>?> PredictCategoryAsync(string title, int accountId)
    {
        return await PostAsync<List<CategoryPredictionDto>>($"/api/meli/publish/predict-category?accountId={accountId}", new { title });
    }

    public async Task<List<CategoryAttributeDto>?> GetCategoryAttributesAsync(string categoryId)
    {
        return await GetAsync<List<CategoryAttributeDto>>($"/api/meli/publish/category-attributes/{categoryId}");
    }

    public async Task<List<SuggestedAttributeDto>?> SuggestAttributesAsync(object request)
    {
        return await PostAsync<List<SuggestedAttributeDto>>("/api/meli/publish/suggest-attributes", request);
    }

    public async Task<PublishItemResponse?> PublishItemAsync(PublishItemRequest request)
    {
        await SetAuthHeaderAsync();
        var response = await _http.PostAsJsonAsync("/api/meli/publish", request);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            await _authService.LogoutAsync();
            _navigation.NavigateTo("/login", forceLoad: true);
            return null;
        }
        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync();
            try
            {
                var doc = System.Text.Json.JsonDocument.Parse(errorBody);
                if (doc.RootElement.TryGetProperty("error", out var errorProp))
                    return new PublishItemResponse { Error = errorProp.GetString() };
            }
            catch (System.Text.Json.JsonException) { }
            return new PublishItemResponse { Error = $"Error del servidor ({response.StatusCode})" };
        }
        return await response.Content.ReadFromJsonAsync<PublishItemResponse>();
    }

    // --- Clonar publicaciones (2026-09-04) ---
    // Los tres endpoints devuelven SIEMPRE el DTO (tambien cuando la respuesta es 400 con el
    // motivo adentro), asi la pantalla puede mostrar el error tal cual lo cuenta MercadoLibre.
    public async Task<ClonPreviewDto?> ClonTraerAsync(string referencia)
    {
        await SetAuthHeaderAsync();
        var response = await _http.GetAsync($"/api/meli/clon/traer?referencia={Uri.EscapeDataString(referencia)}");
        if (response.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return null; }
        try { return await response.Content.ReadFromJsonAsync<ClonPreviewDto>(); }
        catch { return new ClonPreviewDto { Error = $"Error del servidor ({(int)response.StatusCode})" }; }
    }

    public async Task<ClonPublicarResponse?> ClonPublicarAsync(ClonPublicarRequest req)
        => await ClonPostAsync("/api/meli/clon/publicar", req);

    public async Task<ClonPublicarResponse?> ClonDuplicarAsync(ClonDuplicarRequest req)
        => await ClonPostAsync("/api/meli/clon/duplicar", req);

    private async Task<ClonPublicarResponse?> ClonPostAsync(string url, object req)
    {
        await SetAuthHeaderAsync();
        var response = await _http.PostAsJsonAsync(url, req);
        if (response.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return null; }
        try { return await response.Content.ReadFromJsonAsync<ClonPublicarResponse>(); }
        catch { return new ClonPublicarResponse { Error = $"Error del servidor ({(int)response.StatusCode})" }; }
    }

    // --- Settings ---
    public async Task<Dictionary<string, string>?> GetSettingsAsync()
    {
        return await GetAsync<Dictionary<string, string>>("/api/settings");
    }

    public async Task<bool> UpdateSettingAsync(string key, string value)
    {
        var result = await PutAsync<object>($"/api/settings/{key}", new { Value = value });
        return result != null;
    }

    /// <summary>2026-07-06: lee el valor de un setting por su key (null si no existe).</summary>
    public async Task<string?> GetSettingAsync(string key)
    {
        try
        {
            var r = await GetAsync<SettingKvDto>($"/api/settings/{Uri.EscapeDataString(key)}");
            return r?.Value;
        }
        catch { return null; }
    }
    private class SettingKvDto { public string? Key { get; set; } public string? Value { get; set; } }

    public async Task<string?> UploadLogoAsync(byte[] fileBytes, string fileName, string contentType)
    {
        try
        {
            await SetAuthHeaderAsync();
            using var content = new MultipartFormDataContent();
            var fileContent = new ByteArrayContent(fileBytes);
            fileContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
            content.Add(fileContent, "file", fileName);
            var response = await _http.PostAsync("/api/settings/logo", content);
            if (response.IsSuccessStatusCode)
            {
                var result = await response.Content.ReadFromJsonAsync<Dictionary<string, string>>();
                return result?.GetValueOrDefault("value");
            }
            return null;
        }
        catch { return null; }
    }

    public async Task<bool> DeleteLogoAsync()
    {
        try
        {
            await SetAuthHeaderAsync();
            var response = await _http.DeleteAsync("/api/settings/logo");
            return response.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    // --- Pricing por empresa ---
    public async Task<List<CompanyDto>?> GetCompaniesAsync()
        => await GetAsync<List<CompanyDto>>("/api/pricing/companies");

    public async Task<List<ProductCompanyPriceDto>?> GetProductPricesAsync(int productId)
        => await GetAsync<List<ProductCompanyPriceDto>>($"/api/pricing/products/{productId}/prices");

    public async Task<ProductCompanyPriceDto?> SetProductPriceAsync(SetProductCompanyPriceRequest req)
        => await PostAsync<ProductCompanyPriceDto>("/api/pricing/products/prices", req);

    public async Task<bool> DeleteProductPriceAsync(int productId, int companyId)
    {
        var resp = await _http.DeleteAsync($"/api/pricing/products/{productId}/prices/{companyId}");
        return resp.IsSuccessStatusCode;
    }

    public async Task<List<BrandCompanyMarkupDto>?> GetBrandMarkupsAsync(int brandId)
        => await GetAsync<List<BrandCompanyMarkupDto>>($"/api/pricing/brands/{brandId}/markups");

    public async Task<BrandCompanyMarkupDto?> SetBrandMarkupAsync(SetBrandCompanyMarkupRequest req)
        => await PostAsync<BrandCompanyMarkupDto>("/api/pricing/brands/markups", req);

    public async Task<bool> DeleteBrandMarkupAsync(int brandId, int companyId)
    {
        var resp = await _http.DeleteAsync($"/api/pricing/brands/{brandId}/markups/{companyId}");
        return resp.IsSuccessStatusCode;
    }

    public async Task<ResolvedPriceDto?> ResolvePriceAsync(int productId, int? companyId)
        => await GetAsync<ResolvedPriceDto>($"/api/pricing/resolve?productId={productId}{(companyId.HasValue ? $"&companyId={companyId}" : "")}");

    // --- WhatsApp ---
    public async Task<WhatsAppStatusDto?> GetWhatsAppStatusAsync()
    {
        return await GetAsync<WhatsAppStatusDto>("/api/whatsapp/status");
    }

    /// <summary>2026-06-23: Lista los chats del WhatsApp Web vinculado (scraping del sidebar).
    /// Si no hay sesion activa o falla, devuelve lista vacia.</summary>
    public async Task<List<WhatsAppChatDto>> GetWhatsAppChatsAsync(int limit = 50)
    {
        try
        {
            var dto = await GetAsync<ChatsResponse>($"/api/whatsapp/chats?limit={limit}");
            return dto?.Chats ?? new List<WhatsAppChatDto>();
        }
        catch { return new List<WhatsAppChatDto>(); }
    }
    private class ChatsResponse { public List<WhatsAppChatDto>? Chats { get; set; } }

    /// <summary>2026-06-23: Abre un chat por nombre (click en el sidebar) y devuelve los mensajes.</summary>
    public async Task<WhatsAppChatMessagesDto> OpenWhatsAppChatByNameAsync(string name)
    {
        await SetAuthHeaderAsync();
        try
        {
            var resp = await _http.PostAsJsonAsync("/api/whatsapp/chats/open", new { name });
            if (!resp.IsSuccessStatusCode) return new WhatsAppChatMessagesDto { Name = name };
            var dto = await resp.Content.ReadFromJsonAsync<WhatsAppChatMessagesDto>();
            return dto ?? new WhatsAppChatMessagesDto { Name = name };
        }
        catch { return new WhatsAppChatMessagesDto { Name = name }; }
    }

    /// <summary>2026-06-23: Abre el chat ubicado en `index` del sidebar (mas robusto que por nombre).</summary>
    public async Task<WhatsAppChatMessagesDto> OpenWhatsAppChatByIndexAsync(int index, string name)
    {
        await SetAuthHeaderAsync();
        try
        {
            var resp = await _http.PostAsJsonAsync("/api/whatsapp/chats/open-by-index", new { index, name });
            if (!resp.IsSuccessStatusCode) return new WhatsAppChatMessagesDto { Name = name };
            var dto = await resp.Content.ReadFromJsonAsync<WhatsAppChatMessagesDto>();
            return dto ?? new WhatsAppChatMessagesDto { Name = name };
        }
        catch { return new WhatsAppChatMessagesDto { Name = name }; }
    }

    /// <summary>2026-06-23: Manda mensaje al chat actualmente abierto.</summary>
    /// <summary>2026-08-31: manda un archivo al chat abierto en WhatsApp Web.
    /// Devuelve el motivo cuando falla: el robot ahora sabe distinguir "no salió" de "salió",
    /// y esa diferencia se le tiene que mostrar a la persona.</summary>
    public async Task<(bool Ok, string? Error)> SendFileToWhatsAppOpenChatAsync(
        byte[] contenido, string nombreArchivo, string? mimeType, string? caption)
    {
        await SetAuthHeaderAsync();
        try
        {
            var resp = await _http.PostAsJsonAsync("/api/whatsapp/chats/send-file", new
            {
                fileBase64 = Convert.ToBase64String(contenido),
                fileName = nombreArchivo,
                mimeType,
                caption
            });
            if (resp.IsSuccessStatusCode) return (true, null);
            var crudo = await resp.Content.ReadAsStringAsync();
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(crudo);
                if (doc.RootElement.TryGetProperty("error", out var e))
                    return (false, e.GetString());
            }
            catch { }
            return (false, string.IsNullOrWhiteSpace(crudo) ? "No se pudo mandar el archivo" : crudo);
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    /// <summary>2026-08-31: manda el comprobante de una venta al chat abierto en la línea por QR.
    /// El PDF lo arma el servidor (mismo comprobante que el envío por teléfono).</summary>
    public async Task<(bool Ok, string? Error)> SendVentaAlChatAbiertoAsync(int ventaId, string? caption = null)
    {
        await SetAuthHeaderAsync();
        try
        {
            var resp = await _http.PostAsJsonAsync($"/api/cafe/ventas/{ventaId}/send-whatsapp-chat-abierto", new { caption });
            if (resp.IsSuccessStatusCode) return (true, null);
            var crudo = await resp.Content.ReadAsStringAsync();
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(crudo);
                if (doc.RootElement.TryGetProperty("error", out var e)) return (false, e.GetString());
            }
            catch { }
            return (false, string.IsNullOrWhiteSpace(crudo) ? "No se pudo mandar el comprobante" : crudo);
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    /// <summary>2026-11-29: WhatsApp EN VIVO. Deja el comprobante de la venta listo para enviar en
    /// la ventana en vivo (sin apretar Enviar). abrirChatDelCliente: antes abre el chat del teléfono
    /// del cliente; si no, va al chat que esté abierto.</summary>
    public async Task<(bool Ok, string? Error)> PrepararVentaWhatsAppVivoAsync(int ventaId, bool abrirChatDelCliente)
    {
        await SetAuthHeaderAsync();
        try
        {
            var resp = await _http.PostAsJsonAsync($"/api/cafe/ventas/{ventaId}/whatsapp-vivo",
                new { AbrirChatDelCliente = abrirChatDelCliente });
            if (resp.IsSuccessStatusCode) return (true, null);
            var crudo = await resp.Content.ReadAsStringAsync();
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(crudo);
                if (doc.RootElement.TryGetProperty("error", out var e)) return (false, e.GetString());
            }
            catch { }
            return (false, string.IsNullOrWhiteSpace(crudo) ? "No se pudo preparar el comprobante" : crudo);
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    // ===== 2026-11-30: franja del sistema al costado de WhatsApp Web en vivo =====
    public record WaVivoClienteDto(string? Numero, int? ClienteId, bool Vinculado);
    public async Task<WaVivoClienteDto?> GetWaVivoClienteAsync(string tel)
    {
        try { return await _http.GetFromJsonAsync<WaVivoClienteDto>($"/api/whatsapp-vivo/cliente?tel={Uri.EscapeDataString(tel ?? "")}"); }
        catch { return null; }
    }

    public Task<(bool Ok, string? Error)> EscribirWaVivoAsync(string texto)
        => PostWaVivoAsync("/api/whatsapp-vivo/escribir", new { Texto = texto });

    public Task<(bool Ok, string? Error)> PrepararSubidoWaVivoAsync(string mediaUrl, string? caption)
        => PostWaVivoAsync("/api/whatsapp-vivo/preparar-subido", new { MediaUrl = mediaUrl, Caption = caption });

    private async Task<(bool Ok, string? Error)> PostWaVivoAsync(string url, object body)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync(url, body);
            if (resp.IsSuccessStatusCode) return (true, null);
            var crudo = await resp.Content.ReadAsStringAsync();
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(crudo);
                if (doc.RootElement.TryGetProperty("error", out var e)) return (false, e.GetString());
            }
            catch { }
            return (false, "No se pudo (" + (int)resp.StatusCode + ")");
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public async Task<bool> SendToWhatsAppOpenChatAsync(string text)
    {
        await SetAuthHeaderAsync();
        try
        {
            var resp = await _http.PostAsJsonAsync("/api/whatsapp/chats/send", new { text });
            return resp.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    public async Task<bool> StartWhatsAppLinkAsync()
    {
        await SetAuthHeaderAsync();
        var response = await _http.PostAsync("/api/whatsapp/link", null);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            await HandleUnauthorizedAsync();
            return false;
        }
        return response.IsSuccessStatusCode;
    }

    public async Task<bool> CheckWhatsAppLinkedAsync()
    {
        var dto = await GetAsync<WhatsAppLinkedDto>("/api/whatsapp/check-linked");
        return dto?.Linked ?? false;
    }

    public async Task<bool> UnlinkWhatsAppAsync()
    {
        await SetAuthHeaderAsync();
        var response = await _http.PostAsync("/api/whatsapp/unlink", null);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            await HandleUnauthorizedAsync();
            return false;
        }
        return response.IsSuccessStatusCode;
    }

    public async Task<bool> CancelWhatsAppLinkAsync()
    {
        await SetAuthHeaderAsync();
        var response = await _http.PostAsync("/api/whatsapp/cancel-link", null);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            await HandleUnauthorizedAsync();
            return false;
        }
        return response.IsSuccessStatusCode;
    }

    public async Task<WhatsAppSendResultDto?> SendWhatsAppTestAsync(string phone)
    {
        var appName = "AI-ML";
        var ts = DateTime.Now.ToString("dd/MM/yyyy HH:mm:ss");
        var message = $"Prueba de integración {appName} - {ts}";
        return await PostAsync<WhatsAppSendResultDto>("/api/whatsapp/send", new { phone, message });
    }

    /// <summary>Envía un mensaje cualquiera a un teléfono usando la sesión WhatsApp vinculada.</summary>
    public async Task<WhatsAppSendResultDto?> SendWhatsAppMessageAsync(string phone, string message)
    {
        return await PostAsync<WhatsAppSendResultDto>("/api/whatsapp/send", new { phone, message });
    }

    /// <summary>Re-vincula publicaciones ML huerfanas a productos por SKU u OEM exacto.</summary>
    public async Task<RelinkOrphansReportDto?> RelinkMeliOrphansAsync()
    {
        return await PostAsync<RelinkOrphansReportDto>("/api/products/relink-meli-orphans", new { });
    }

    public async Task<List<WhatsAppSendResultDto>?> SendWhatsAppTestBulkAsync(IEnumerable<string> phones)
    {
        var appName = "AI-ML";
        var ts = DateTime.Now.ToString("dd/MM/yyyy HH:mm:ss");
        var message = $"Prueba de integración {appName} - {ts}";
        var recipients = phones.Select(p => new { phone = p, name = (string?)null, message = (string?)null }).ToList();
        return await PostAsync<List<WhatsAppSendResultDto>>("/api/whatsapp/send-bulk", new { recipients, message });
    }

    // --- Archivos ---
    public async Task<FilesListResponse?> ListFilesAsync(string path)
    {
        var q = Uri.EscapeDataString(path ?? "");
        var ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return await GetAsync<FilesListResponse>($"/api/files/list?path={q}&_={ts}");
    }

    public async Task<FilesStatsDto?> GetFilesStatsAsync(string path)
    {
        var q = Uri.EscapeDataString(path ?? "");
        var ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return await GetAsync<FilesStatsDto>($"/api/files/stats?path={q}&_={ts}");
    }

    public async Task<StorageProviderResponse?> GetFilesProviderAsync()
    {
        return await GetAsync<StorageProviderResponse>("/api/files/provider");
    }

    public async Task<bool> SetFilesProviderAsync(string provider)
    {
        var result = await PostAsync<object>("/api/files/provider", new { provider });
        return result is not null;
    }

    public async Task<bool> CreateFolderAsync(string path, string name)
    {
        var result = await PostAsync<object>("/api/files/folder", new { path, name });
        return result is not null;
    }

    public async Task<List<FileDeleteResult>?> DeleteFilesAsync(IEnumerable<string> paths)
    {
        return await PostAsync<List<FileDeleteResult>>("/api/files/delete", new { paths });
    }

    public async Task<bool> RenameFileAsync(string path, string newName)
    {
        var result = await PostAsync<object>("/api/files/rename", new { path, newName });
        return result is not null;
    }

    public async Task<bool> SetFileMetaAsync(string path, string? color, string? iconEmoji)
    {
        var result = await PostAsync<object>("/api/files/meta", new { path, color, iconEmoji });
        return result is not null;
    }

    // ── Contabilium ──
    public record ContabiliumStatusDto(bool Connected, string? Email, DateTime? LastSyncAt, int? LastSyncCount, string? LastSyncError);
    public async Task<ContabiliumStatusDto?> GetContabiliumStatusAsync()
        => await GetAsync<ContabiliumStatusDto>("/api/contabilium/status");
    public async Task<(bool ok, string? error)> ConnectContabiliumAsync(string email, string apiKey)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync("/api/contabilium/connect", new { email, apiKey });
        if (resp.IsSuccessStatusCode) return (true, null);
        var body = await resp.Content.ReadAsStringAsync();
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var e)) return (false, e.GetString());
        }
        catch { }
        return (false, body);
    }
    public async Task<object?> PingContabiliumAsync() => await GetAsync<object>("/api/contabilium/ping");

    public record StockComparadoRowDto(string Sku, string? Nombre, decimal StockSistema, decimal? StockContabilium, decimal? Diferencia, DateTime? FechaSnapshot);
    public record StockComparadoResponse(List<StockComparadoRowDto> Rows, int Total, DateTime? LastSnapshotAt);
    public async Task<StockComparadoResponse?> GetStockComparadoAsync(string? filtro, bool soloDiferencias)
    {
        var f = string.IsNullOrWhiteSpace(filtro) ? "" : "filtro=" + Uri.EscapeDataString(filtro) + "&";
        return await GetAsync<StockComparadoResponse>($"/api/contabilium/stock-comparado?{f}soloDiferencias={(soloDiferencias ? "true" : "false")}");
    }
    public async Task<object?> RunContabiliumImportAsync() => await PostAsync<object>("/api/contabilium/import", new { });
    public record ContabiliumImportStatusDto(bool Running, DateTime? StartedAt, DateTime? FinishedAt, string? LastError, object? Result);
    public async Task<ContabiliumImportStatusDto?> GetContabiliumImportStatusAsync()
        => await GetAsync<ContabiliumImportStatusDto>("/api/contabilium/import/status");

    // ── MeLi cafe push ──
    public record CafePushPreviewRowDto(string MeliSku, string MeliItemId, string ProductoSku, string ProductoNombre,
        string Formato, decimal PrecioActualMeLi, decimal PrecioNuevoMeLi, decimal PrecioNetoSistema,
        decimal Ratio, int StockActualMeLi, int StockNuevoMeLi);
    public record CafePushPreviewResponse(List<CafePushPreviewRowDto> Rows, int Count);
    public async Task<CafePushPreviewResponse?> GetCafePushPreviewAsync()
        => await GetAsync<CafePushPreviewResponse>("/api/meli/cafe/push-preview");
    public async Task<object?> RunCafePushAsync() => await PostAsync<object>("/api/meli/cafe/push", new { });
    // 2026-06-01: push masivo agresivo de stock a TODAS las publicaciones MeLi con SyncStock=ON
    public async Task<Dictionary<string, object>?> DispararPushMasivoAgresivoAsync()
        => await PostAsync<Dictionary<string, object>>("/api/meli/items/push-stock-masivo-agresivo", new { });

    // ─── 2026-08-25: tipo de publicacion (Premium ↔ Clasica) ───
    public record ListingTypeCandidata(string MeliItemId, string? Sku, string? Title, decimal Precio,
        string? Cuotas, decimal? ComisionPct, string? UserProductId, bool VendioReciente);
    public record ListingTypeCandidatasDto(int Total, int ConCuotas, int SinCuotas, List<ListingTypeCandidata> Items);
    public async Task<ListingTypeCandidatasDto?> GetListingTypeCandidatasAsync(bool soloSinVentas = true, int dias = 90)
        => await GetAsync<ListingTypeCandidatasDto>($"/api/meli/listing-type/candidatas?soloSinVentas={soloSinVentas.ToString().ToLower()}&dias={dias}");
    public record ListingTypeCambioRow(string MeliItemId, bool Ok, string? TipoAnterior, string? TipoNuevo,
        decimal? PrecioAnterior, decimal? PrecioNuevo, string Mensaje);
    public record ListingTypeLoteDto(int Procesadas, int Ok, int Saltadas, int Errores, List<ListingTypeCambioRow> Detalle);
    /// <summary>2026-08-25: usa el cliente de timeout LARGO (4 min). Cada publicacion tarda hasta
    /// ~25 segundos porque hay que esperar a que MeLi actualice la comision antes de tocar el precio;
    /// con el cliente normal (100 s) la tanda se cortaba a la mitad.</summary>
    public async Task<ListingTypeLoteDto?> CambiarListingTypeAsync(List<string>? mlas, string nuevoTipo = "gold_special",
        bool recalcularPrecio = true, bool soloSinVentas = true, int dias = 90, int maximo = 0)
    {
        await SetAuthHeaderAsync();
        var resp = await _httpLong.PostAsJsonAsync("/api/meli/listing-type/cambiar",
            new { MeliItemIds = mlas, NuevoTipo = nuevoTipo, RecalcularPrecio = recalcularPrecio, SoloSinVentas = soloSinVentas, Dias = dias, Maximo = maximo });
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadFromJsonAsync<ListingTypeLoteDto>();
    }
    // ─── 2026-08-25: pantalla NUEVA de publicaciones (/publicaciones-nueva) ───
    public record PubV2Componente(string? Sku, string Nombre, decimal Cantidad, int Stock, int Alcanza, bool Frena,
        int Id = 0, int ProductoId = 0, decimal Costo = 0m,
        // 2026-09-28: solo café: 1KG / MEDIO / CUARTO.
        string? Formato = null);
    public record PubV2Fila(
        string MeliItemId, string? Sku, string Titulo, string? Thumbnail, string? Permalink,
        decimal Precio, string? Estado, string? Tipo, string? Cuotas, bool EnvioGratis, string? Envio,
        int StockMeli, int Vendidas,
        decimal? Costo, decimal? MargenPct, decimal? GananciaPesos, decimal? NetoSinIva,
        decimal? ComisionMonto, decimal? ComisionPct, decimal? ComisionPorcentaje, decimal? ComisionFija, decimal? ComisionEnvio,
        bool ComisionVieja, List<PubV2Componente> Receta, int? Arma,
        int PublisFamilia, decimal? PrecioMin, decimal? PrecioMax, bool VariosPrecios,
        bool SyncPrecio, bool SyncStock, decimal? ObjetivoPct, string? Cuenta,
        string? SkuAnterior,
        decimal? PromoPrecio = null, string? PromoNombre = null, DateTime? PromoHasta = null,
        decimal? PrecioOem = null, decimal? PrecioObjetivo = null,
        // 2026-09-28: última venta (hora argentina). Null = sin ventas desde el 13/04/2026.
        DateTime? UltimaVenta = null,
        // 2026-10-01: cambios de MeLi (envío) sin ver, ya en palabras.
        List<PubV2Cambio>? Cambios = null,
        // 10/2026: publicación con colores (null = común) y el rango de precios de los colores.
        List<PubV2Color>? Colores = null, decimal? PrecioColoresMin = null, decimal? PrecioColoresMax = null);
    /// <summary>10/2026: un color de una publicación con variantes.</summary>
    public record PubV2Color(string VariationId, string Nombre, string? Sku, int StockMeli, int? StockSistema,
        decimal Precio, string? Thumbnail, decimal? MargenPct);
    public record PubV2Cambio(int Id, string Tipo, string Texto, string? Detalle, DateTime DetectadoAt);
    /// <summary>2026-10-01: "✓ visto" de los cambios de MeLi de una publicación.</summary>
    public async Task<bool> MarcarCambiosVistosAsync(string mla)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync($"/api/meli/v2/publicaciones/{Uri.EscapeDataString(mla)}/cambios-vistos", new { });
        return resp.IsSuccessStatusCode;
    }
    public record PubV2Page(int Total, int Pagina, int PorPagina, List<PubV2Fila> Items, PubV2Grupo? Grupo = null,
        PubV2Conteos? Conteos = null);
    /// <summary>2026-09-24: cuántas hay de cada opción de los botones Precio y Envío.
    /// Rangos: hasta $10.000 · $10.000 a $33.000 · $33.000 a $100.000 · más de $100.000.</summary>
    public record PubV2Conteos(int[] Rangos, int EnvioGratis, int PagaComprador, Dictionary<string, int> Logistica,
        int BajoMiPct = 0,    // 2026-09-30: cuántas dejan menos que su %
        int ConCambios = 0);  // 2026-10-01: cuántas tienen cambios de MeLi sin ver
    /// <summary>2026-09-24: lo elegido en los botones Precio y Envío. Orden: null · precio_desc · precio_asc.
    /// Logistica: colecta, full, acordar, correo, flex.</summary>
    public record PubV2PrecioEnvio(string? Orden, decimal? Desde, decimal? Hasta, bool? EnvioGratis, IReadOnlyCollection<string> Logistica)
    {
        public void AgregarA(List<string> qs)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            if (!string.IsNullOrWhiteSpace(Orden)) qs.Add($"orden={Orden}");
            if (Desde is > 0) qs.Add($"precioDesde={Desde.Value.ToString(inv)}");
            if (Hasta is > 0) qs.Add($"precioHasta={Hasta.Value.ToString(inv)}");
            if (EnvioGratis.HasValue) qs.Add($"envioGratis={EnvioGratis.Value.ToString().ToLowerInvariant()}");
            if (Logistica.Count > 0) qs.Add($"logistica={string.Join(",", Logistica)}");
        }
    }
    /// <summary>Se buscó un número: Mla = la publicación buscada (null si era familia),
    /// Modo = sola · familia · producto, y cuántas hay si se amplía.</summary>
    public record PubV2Grupo(string? Mla, string Modo, int Familia, int Producto, string? FamiliaId = null);

    public async Task<PubV2Page?> GetPublicacionesV2Async(string? texto = null, string? sku = null,
        string? estado = null, decimal? comisionMinPct = null, string? cuotas = null, string? tipo = null,
        bool variosPrecios = false, bool precioAMano = false, bool sinCosto = false,
        decimal? noLleganAlPct = null, bool comisionVieja = false, int pagina = 1, int porPagina = 100,
        int? cuentaId = null, bool enPromo = false, string? ampliar = null, PubV2PrecioEnvio? pe = null,
        bool bajoMiPct = false, bool conCambios = false)
    {
        var qs = new List<string>();
        pe?.AgregarA(qs);
        if (bajoMiPct) qs.Add("bajoMiPct=true");
        if (conCambios) qs.Add("conCambios=true");
        if (!string.IsNullOrWhiteSpace(texto)) qs.Add($"texto={Uri.EscapeDataString(texto)}");
        if (!string.IsNullOrWhiteSpace(sku)) qs.Add($"sku={Uri.EscapeDataString(sku)}");
        if (!string.IsNullOrWhiteSpace(estado)) qs.Add($"estado={estado}");
        if (cuentaId.HasValue) qs.Add($"cuentaId={cuentaId.Value}");
        if (comisionMinPct.HasValue) qs.Add($"comisionMinPct={comisionMinPct.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
        if (!string.IsNullOrWhiteSpace(cuotas)) qs.Add($"cuotas={Uri.EscapeDataString(cuotas)}");
        if (!string.IsNullOrWhiteSpace(tipo)) qs.Add($"tipo={tipo}");
        if (variosPrecios) qs.Add("variosPrecios=true");
        if (precioAMano) qs.Add("precioAMano=true");
        if (sinCosto) qs.Add("sinCosto=true");
        if (comisionVieja) qs.Add("comisionVieja=true");
        if (enPromo) qs.Add("enPromo=true");
        if (noLleganAlPct.HasValue) qs.Add($"noLleganAlPct={noLleganAlPct.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
        qs.Add($"pagina={pagina}");
        qs.Add($"porPagina={porPagina}");
        if (!string.IsNullOrWhiteSpace(ampliar)) qs.Add($"ampliar={ampliar}");
        return await GetAsync<PubV2Page>("/api/meli/v2/publicaciones?" + string.Join("&", qs));
    }

    // ─── 2026-08-26 · acciones sobre lo tildado (etapa 2) ───
    public record PubV2AccionFila(string MeliItemId, bool Ok, string Mensaje);
    public record PubV2AccionResultado(int Pedidas, int Ok, int Errores, List<PubV2AccionFila> Detalle);

    private async Task<PubV2AccionResultado?> AccionAsync(string ruta, object body)
    {
        await SetAuthHeaderAsync();
        var resp = await _httpLong.PostAsJsonAsync($"/api/meli/v2/acciones/{ruta}", body);
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadFromJsonAsync<PubV2AccionResultado>();
    }

    public Task<PubV2AccionResultado?> AccionComisionesAsync(List<string> mlas)
        => AccionAsync("comisiones", new { Mlas = mlas });
    public Task<PubV2AccionResultado?> AccionSincroAsync(List<string> mlas, bool? precio, bool? stock)
        => AccionAsync("sincro", new { Mlas = mlas, Precio = precio, Stock = stock });
    public Task<PubV2AccionResultado?> AccionObjetivoAsync(List<string> mlas, decimal objetivoPct, bool aplicarAhora)
        => AccionAsync("objetivo", new { Mlas = mlas, ObjetivoPct = objetivoPct, AplicarAhora = aplicarAhora });
    public Task<PubV2AccionResultado?> AccionPrecioAsync(List<string> mlas)
        => AccionAsync("precio", new { Mlas = mlas });
    public Task<PubV2AccionResultado?> AccionStockAsync(List<string> mlas)
        => AccionAsync("stock", new { Mlas = mlas });

    // ─── 2026-08-26: peso y medidas del paquete (lo que define el envío) ───
    public record PubV2Medidas(string MeliItemId, string? Titulo, string? Sku,
        int? PesoGramos, decimal? LargoCm, decimal? AnchoCm, decimal? AltoCm,
        decimal? EnvioActual, decimal Precio, bool EnvioACargoNuestro,
        decimal? VolumenCm3, decimal? PesoVolumetricoKg, string? Mensaje);
    public record PubV2MedidasGuardado(bool Ok, string Mensaje, PubV2Medidas? Medidas,
        decimal? EnvioAntes, decimal? EnvioDespues, decimal? Diferencia);

    public async Task<PubV2Medidas?> GetMedidasAsync(string mla)
        => await GetAsync<PubV2Medidas>($"/api/meli/v2/publicaciones/{mla}/medidas");

    public async Task<(PubV2MedidasGuardado? res, string? error)> GuardarMedidasAsync(string mla,
        int? pesoGramos, decimal? largoCm, decimal? anchoCm, decimal? altoCm)
    {
        try
        {
            await SetAuthHeaderAsync();
            var resp = await _httpLong.PutAsJsonAsync($"/api/meli/v2/publicaciones/{mla}/medidas",
                new { PesoGramos = pesoGramos, LargoCm = largoCm, AnchoCm = anchoCm, AltoCm = altoCm });
            var body = await resp.Content.ReadFromJsonAsync<PubV2MedidasGuardado>();
            if (resp.IsSuccessStatusCode) return (body, null);
            return (body, body?.Mensaje ?? $"Error {(int)resp.StatusCode}");
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    // ─── 2026-09-25 · Botón Cuotas de la fila ───
    public record PubV2CuotaOpcion(string Clave, string Nombre, string Cuotas, bool Hoy,
        decimal? Comision, decimal? Envio, decimal? Queda, decimal? MargenPct);
    public record PubV2Cuotas(string MeliItemId, string? ClaveHoy, string TextoHoy, decimal Precio,
        bool TieneCosto, List<PubV2CuotaOpcion> Opciones, List<string> Cambios, string? Aviso);
    public record PubV2CuotasResultado(bool Ok, string Mensaje, PubV2Cuotas? Estado);

    /// <summary>Relee MeLi en el momento: tarda unos segundos (son 11 consultas a MeLi).</summary>
    public async Task<(PubV2Cuotas? res, string? error)> GetCuotasAsync(string mla, decimal precio)
    {
        try
        {
            await SetAuthHeaderAsync();
            var resp = await _httpLong.GetAsync($"/api/meli/v2/publicaciones/{mla}/cuotas?precio={precio.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            if (resp.IsSuccessStatusCode) return (await resp.Content.ReadFromJsonAsync<PubV2Cuotas>(), null);
            return (null, $"Error {(int)resp.StatusCode}");
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    public async Task<(PubV2CuotasResultado? res, string? error)> CambiarCuotasAsync(string mla, string opcion, decimal precio)
    {
        try
        {
            await SetAuthHeaderAsync();
            var resp = await _httpLong.PutAsJsonAsync($"/api/meli/v2/publicaciones/{mla}/cuotas",
                new { Opcion = opcion, Precio = precio });
            var body = await resp.Content.ReadFromJsonAsync<PubV2CuotasResultado>();
            if (resp.IsSuccessStatusCode) return (body, null);
            return (body, body?.Mensaje ?? $"Error {(int)resp.StatusCode}");
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    // ─── Fotos de la publicacion (pantalla nueva, etapa 3) ───
    public record PubV2Foto(string Id, string Url);
    public record PubV2Hermana(string MeliItemId, string? Titulo, int CantidadFotos, string? Estado,
        string? Thumbnail, bool DeCatalogo, int Vendidas);
    public record PubV2Fotos(string MeliItemId, string? Titulo, string? Sku, bool DeCatalogo,
        string? Permalink, List<PubV2Foto> Fotos, List<PubV2Hermana> Hermanas, string? Aviso,
        List<PubV2ColorFotos>? Colores = null);
    /// <summary>10/2026: las fotos de un color (ids de Fotos, en orden).</summary>
    public record PubV2ColorFotos(string VariationId, string Nombre, string? Thumbnail, List<string> PictureIds);
    public record PubV2FotosResultado(bool Ok, string Mensaje, PubV2Fotos? Fotos);

    public async Task<PubV2Fotos?> GetFotosV2Async(string mla)
        => await GetAsync<PubV2Fotos>($"/api/meli/v2/publicaciones/{mla}/fotos");

    /// <summary>Manda la lista final ORDENADA. Cada foto va con Id (una que ya estaba) o
    /// DataUri (una nueva en base64). La primera queda de portada; las que no van, se borran.</summary>
    public async Task<(PubV2FotosResultado? res, string? error)> GuardarFotosV2Async(string mla,
        List<object> fotos, string? variationId = null)
    {
        try
        {
            await SetAuthHeaderAsync();
            // 10/2026: VariationId = fotos de ese color (null = generales).
            var resp = await _httpLong.PutAsJsonAsync($"/api/meli/v2/publicaciones/{mla}/fotos",
                new { Fotos = fotos, VariationId = variationId });
            var body = await resp.Content.ReadFromJsonAsync<PubV2FotosResultado>();
            if (resp.IsSuccessStatusCode) return (body, null);
            return (body, body?.Mensaje ?? $"Error {(int)resp.StatusCode}");
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    public async Task<(PubV2FotosResultado? res, string? error)> CopiarFotosV2Async(string mla,
        List<string> destinos)
    {
        try
        {
            await SetAuthHeaderAsync();
            var resp = await _httpLong.PostAsJsonAsync($"/api/meli/v2/publicaciones/{mla}/fotos/copiar",
                new { Destinos = destinos });
            var body = await resp.Content.ReadFromJsonAsync<PubV2FotosResultado>();
            if (resp.IsSuccessStatusCode) return (body, null);
            return (body, body?.Mensaje ?? $"Error {(int)resp.StatusCode}");
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    // ─── 2026-09-21 · descripción de una publicación (pantalla nueva) ───
    public record PubV2Descripcion(string MeliItemId, string Texto, bool TieneDescripcion, string? Aviso);
    public record PubV2DescripcionResultado(bool Ok, string Mensaje, PubV2Descripcion? Descripcion);

    public async Task<PubV2Descripcion?> GetDescripcionV2Async(string mla)
        => await GetAsync<PubV2Descripcion>($"/api/meli/v2/publicaciones/{mla}/descripcion");

    public async Task<(PubV2DescripcionResultado? res, string? error)> GuardarDescripcionV2Async(string mla, string texto)
    {
        try
        {
            await SetAuthHeaderAsync();
            var resp = await _httpLong.PutAsJsonAsync($"/api/meli/v2/publicaciones/{mla}/descripcion", new { Texto = texto });
            var body = await resp.Content.ReadFromJsonAsync<PubV2DescripcionResultado>();
            if (resp.IsSuccessStatusCode) return (body, null);
            return (body, body?.Mensaje ?? $"Error {(int)resp.StatusCode}");
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    // ─── Precio a mano (pantalla nueva) ───
    public record PubV2Simulacion(string MeliItemId, decimal PrecioActual, decimal PrecioProbado,
        decimal Comision, decimal Envio, decimal? Costo, decimal? Ganancia, decimal? MargenPct,
        decimal? MargenActualPct, bool CruzaEscalonEnvio,
        decimal? MargenSiPagasElEnvioPct, decimal? GananciaSiPagasElEnvio,
        bool PagasElEnvioHoy, string? Aviso);
    public record PubV2PrecioResultado(bool Ok, string Mensaje, decimal? PrecioNuevo, bool ModoPrecio);

    public async Task<PubV2Simulacion?> SimularPrecioV2Async(string mla, decimal precio)
        => await GetAsync<PubV2Simulacion>(
            $"/api/meli/v2/publicaciones/{mla}/simular?precio={precio.ToString(System.Globalization.CultureInfo.InvariantCulture)}");

    public async Task<(PubV2PrecioResultado? res, string? error)> PonerPrecioV2Async(string mla, decimal precio, bool quedaFijo,
        decimal? objetivoPct = null, string? variationId = null)
    {
        try
        {
            await SetAuthHeaderAsync();
            // 10/2026: VariationId = sólo ese color (null = todos los colores).
            var resp = await _httpLong.PutAsJsonAsync($"/api/meli/v2/publicaciones/{mla}/precio",
                new { Precio = precio, QuedaFijo = quedaFijo, ObjetivoPct = objetivoPct, VariationId = variationId });
            var body = await resp.Content.ReadFromJsonAsync<PubV2PrecioResultado>();
            if (resp.IsSuccessStatusCode) return (body, null);
            return (body, body?.Mensaje ?? $"Error {(int)resp.StatusCode}");
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    // ─── 2026-08-27 · pausar y activar desde la fila ───
    public record PubV2EstadoResultado(bool Ok, string Mensaje, string? EstadoNuevo, string? Detalle);

    private async Task<(PubV2EstadoResultado? res, string? error)> CambiarEstadoAsync(string mla, string accion)
    {
        try
        {
            await SetAuthHeaderAsync();
            var resp = await _httpLong.PostAsJsonAsync($"/api/meli/v2/publicaciones/{mla}/{accion}", new { });
            var body = await resp.Content.ReadFromJsonAsync<PubV2EstadoResultado>();
            if (resp.IsSuccessStatusCode) return (body, null);
            return (body, body?.Mensaje ?? $"Error {(int)resp.StatusCode}");
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    public Task<(PubV2EstadoResultado? res, string? error)> PausarPublicacionAsync(string mla)
        => CambiarEstadoAsync(mla, "pausar");
    public Task<(PubV2EstadoResultado? res, string? error)> ActivarPublicacionV2Async(string mla)
        => CambiarEstadoAsync(mla, "activar");
    /// <summary>Le devuelve el SKU que tenía antes de marcarla. NO la activa.</summary>
    public Task<(PubV2EstadoResultado? res, string? error)> DevolverSkuAsync(string mla)
        => CambiarEstadoAsync(mla, "devolver-sku");

    /// <summary>2026-09-28 · Arma la foto de un pack repitiendo la de una unidad. No toca MeLi.</summary>
    public async Task<(string? dataUri, string? aviso, string? error)> ArmarFotoPackAsync(string dataUri, int cantidad)
    {
        try
        {
            await SetAuthHeaderAsync();
            var resp = await _httpLong.PostAsJsonAsync("/api/meli/v2/fotos/armar-pack", new { dataUri, cantidad });
            var el = await resp.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
            if (resp.IsSuccessStatusCode)
                return (el.GetProperty("dataUri").GetString(),
                        el.TryGetProperty("aviso", out var a) && a.ValueKind == System.Text.Json.JsonValueKind.String ? a.GetString() : null,
                        null);
            return (null, null, el.TryGetProperty("error", out var e) ? e.GetString() : $"Error {(int)resp.StatusCode}");
        }
        catch (Exception ex) { return (null, null, ex.Message); }
    }

    /// <summary>2026-09-28 · La saca de la venta (finalizada). Se vuelve a publicar sólo desde MeLi.</summary>
    public Task<(PubV2EstadoResultado? res, string? error)> FinalizarPublicacionAsync(string mla)
        => CambiarEstadoAsync(mla, "finalizar");

    public record PubV2EliminarFila(string Mla, bool Ok, string Mensaje, string? EstadoNuevo);
    public record PubV2EliminarResultado(int Ok, int Errores, List<PubV2EliminarFila> Filas);

    /// <summary>2026-09-28 · Finaliza y BORRA de MeLi (no se deshace). La API exige la palabra
    /// ELIMINAR + cantidad; si no coincide no borra nada.</summary>
    public async Task<(PubV2EliminarResultado? res, string? error)> EliminarPublicacionesAsync(List<string> mlas, string confirmacion)
    {
        try
        {
            await SetAuthHeaderAsync();
            var resp = await _httpLong.PostAsJsonAsync("/api/meli/v2/acciones/eliminar", new { mlas, confirmacion });
            if (resp.IsSuccessStatusCode) return (await resp.Content.ReadFromJsonAsync<PubV2EliminarResultado>(), null);
            var txt = await resp.Content.ReadAsStringAsync();
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(txt);
                if (doc.RootElement.TryGetProperty("error", out var e)) return (null, e.GetString());
            }
            catch { }
            return (null, $"Error {(int)resp.StatusCode}");
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    /// <summary>2026-09-28 · Cambia el SKU en MeLi desde la fila de la pantalla nueva. Mismo endpoint
    /// que la ficha de la vieja, pero devuelve el motivo si MeLi lo rechaza (la otra se lo come).</summary>
    public async Task<(string? sku, string? error)> CambiarSkuPublicacionAsync(string mla, string sku)
    {
        try
        {
            await SetAuthHeaderAsync();
            var resp = await _httpLong.PostAsJsonAsync($"/api/meli/items/{mla}/set-sku", new { sku });
            var txt = await resp.Content.ReadAsStringAsync();
            using var doc = System.Text.Json.JsonDocument.Parse(string.IsNullOrWhiteSpace(txt) ? "{}" : txt);
            if (resp.IsSuccessStatusCode && doc.RootElement.TryGetProperty("sku", out var s))
                return (s.GetString(), null);
            if (doc.RootElement.TryGetProperty("error", out var e)) return (null, e.GetString());
            return (null, $"Error {(int)resp.StatusCode}");
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    // ─── 2026-08-27 · EXCEL EDITABLE ───
    // Tres pasos y el del medio no se saltea: bajar → vista previa → aplicar lo tildado.

    public record PubV2ExcelCambio(
        string Mla, string? Sku, string Titulo,
        decimal? PrecioNuevo, decimal? PrecioHoy,
        decimal? ObjetivoNuevo, decimal? ObjetivoHoy,
        bool? SincPrecioNuevo, bool SincPrecioHoy,
        bool? SincStockNuevo, bool SincStockHoy,
        string Resumen, List<string> Avisos, bool Bloqueada, decimal? MargenEstimadoPct);

    public record PubV2ExcelPreview(
        int FilasLeidas, int SinCambios, int ConCambios, int Bloqueadas,
        int CambianPrecio, int CambianObjetivo, int CambianSincro,
        List<PubV2ExcelCambio> Cambios, List<string> Problemas, string? BajadoEl);

    public record PubV2ExcelFilaResultado(string Mla, bool Ok, string Mensaje);
    public record PubV2ExcelAplicado(int Pedidos, int Ok, int Errores, int Salteados,
        List<PubV2ExcelFilaResultado> Detalle);

    /// <summary>Baja el .xlsx con las publicaciones que matchean los mismos filtros de la pantalla.</summary>
    public async Task<(byte[]? bytes, string? error)> BajarExcelPublicacionesV2Async(
        string? texto = null, string? sku = null, string? estado = null, decimal? comisionMinPct = null,
        string? cuotas = null, string? tipo = null, bool variosPrecios = false, bool precioAMano = false,
        bool sinCosto = false, decimal? noLleganAlPct = null, bool comisionVieja = false, string? ampliar = null,
        PubV2PrecioEnvio? pe = null, bool bajoMiPct = false)
    {
        try
        {
            var qs = new List<string>();
            pe?.AgregarA(qs);
            if (bajoMiPct) qs.Add("bajoMiPct=true");
            if (!string.IsNullOrWhiteSpace(ampliar)) qs.Add($"ampliar={ampliar}");
            if (!string.IsNullOrWhiteSpace(texto)) qs.Add($"texto={Uri.EscapeDataString(texto)}");
            if (!string.IsNullOrWhiteSpace(sku)) qs.Add($"sku={Uri.EscapeDataString(sku)}");
            if (!string.IsNullOrWhiteSpace(estado)) qs.Add($"estado={estado}");
            if (comisionMinPct.HasValue) qs.Add($"comisionMinPct={comisionMinPct.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            if (!string.IsNullOrWhiteSpace(cuotas)) qs.Add($"cuotas={Uri.EscapeDataString(cuotas)}");
            if (!string.IsNullOrWhiteSpace(tipo)) qs.Add($"tipo={tipo}");
            if (variosPrecios) qs.Add("variosPrecios=true");
            if (precioAMano) qs.Add("precioAMano=true");
            if (sinCosto) qs.Add("sinCosto=true");
            if (comisionVieja) qs.Add("comisionVieja=true");
            if (noLleganAlPct.HasValue) qs.Add($"noLleganAlPct={noLleganAlPct.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}");

            await SetAuthHeaderAsync();
            var resp = await _httpLong.GetAsync("/api/meli/v2/excel?" + string.Join("&", qs));
            if (!resp.IsSuccessStatusCode)
                return (null, $"No se pudo armar el Excel (error {(int)resp.StatusCode}).");
            return (await resp.Content.ReadAsByteArrayAsync(), null);
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    /// <summary>Sube el Excel editado y devuelve qué cambiaría. NO cambia nada.</summary>
    public async Task<(PubV2ExcelPreview? res, string? error)> VistaPreviaExcelV2Async(
        Stream archivo, string nombre)
    {
        try
        {
            await SetAuthHeaderAsync();
            using var contenido = new MultipartFormDataContent();
            var parte = new StreamContent(archivo);
            parte.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
            contenido.Add(parte, "archivo", nombre);
            var resp = await _httpLong.PostAsync("/api/meli/v2/excel/vista-previa", contenido);
            if (!resp.IsSuccessStatusCode)
                return (null, $"No se pudo leer el archivo (error {(int)resp.StatusCode}).");
            return (await resp.Content.ReadFromJsonAsync<PubV2ExcelPreview>(), null);
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    /// <summary>Aplica los cambios elegidos. Los que traen precio tocan MercadoLibre.</summary>
    public async Task<(PubV2ExcelAplicado? res, string? error)> AplicarExcelV2Async(List<object> items)
    {
        try
        {
            await SetAuthHeaderAsync();
            var resp = await _httpLong.PostAsJsonAsync("/api/meli/v2/excel/aplicar", new { Items = items });
            if (!resp.IsSuccessStatusCode)
                return (null, $"No se pudieron aplicar los cambios (error {(int)resp.StatusCode}).");
            return (await resp.Content.ReadFromJsonAsync<PubV2ExcelAplicado>(), null);
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    // ─── 2026-08-31 · promociones ───
    public record PubV2PromosResultado(int Cuentas, int Campanias, int ConPromo, int Limpiadas, List<string> Detalle);

    /// <summary>Le pregunta a MercadoLibre qué publicaciones venden con descuento. Sólo mira.</summary>
    public async Task<(PubV2PromosResultado? res, string? error)> RefrescarPromocionesAsync()
    {
        try
        {
            await SetAuthHeaderAsync();
            var resp = await _httpLong.PostAsJsonAsync("/api/meli/v2/promociones/refrescar", new { });
            if (!resp.IsSuccessStatusCode) return (null, $"Error {(int)resp.StatusCode}");
            return (await resp.Content.ReadFromJsonAsync<PubV2PromosResultado>(), null);
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    public record PubV2PromoOpcion(
        string? Id, string Tipo, string Nombre, string Estado,
        DateTime? Desde, DateTime? Hasta,
        decimal? PrecioSugerido, decimal? PrecioMinimo, decimal? PrecioMaximo, decimal? PrecioActual,
        decimal? MargenSugeridoPct, decimal? MargenMinimoPct, decimal? MargenMaximoPct,
        decimal? PrecioParaElObjetivo, decimal? PoneMeliPct, decimal? PonesVosPct);

    public record PubV2PromosDeItem(string MeliItemId, decimal PrecioLista, decimal? Costo,
        decimal? ObjetivoPct, List<PubV2PromoOpcion> Opciones, string? Aviso);

    public record PubV2PromosDeItemExt(string MeliItemId, decimal PrecioLista, decimal? Costo,
        decimal? ObjetivoPct, List<PubV2PromoOpcion> Opciones, string? Aviso,
        decimal? ComisionPct, decimal? ComisionFija, decimal? Envio);

    public async Task<PubV2PromosDeItemExt?> GetPromocionesDeItemAsync(string mla)
        => await GetAsync<PubV2PromosDeItemExt>($"/api/meli/v2/publicaciones/{mla}/promociones");

    public record PubV2PromoAccion(bool Ok, string Mensaje, decimal? PrecioAplicado, decimal? MargenPct);

    private async Task<(PubV2PromoAccion? res, string? error)> PromoAccionAsync(
        string mla, string accion, string? promocionId, string tipo, decimal precio)
    {
        try
        {
            await SetAuthHeaderAsync();
            var resp = await _httpLong.PostAsJsonAsync(
                $"/api/meli/v2/publicaciones/{mla}/promociones/{accion}",
                new { PromocionId = promocionId, Tipo = tipo, Precio = precio });
            var body = await resp.Content.ReadFromJsonAsync<PubV2PromoAccion>();
            if (resp.IsSuccessStatusCode) return (body, null);
            return (body, body?.Mensaje ?? $"Error {(int)resp.StatusCode}");
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    public Task<(PubV2PromoAccion? res, string? error)> AplicarPromocionAsync(string mla, string? promocionId, string tipo, decimal precio)
        => PromoAccionAsync(mla, "aplicar", promocionId, tipo, precio);

    public Task<(PubV2PromoAccion? res, string? error)> SacarPromocionAsync(string mla, string? promocionId, string tipo)
        => PromoAccionAsync(mla, "sacar", promocionId, tipo, 0);

    public async Task<Dictionary<string, int>?> GetResumenV2Async()
        => await GetAsync<Dictionary<string, int>>("/api/meli/v2/resumen");

    public async Task<ListingTypeLoteDto?> RestaurarPreciosPisadosAsync()
        => await PostAsync<ListingTypeLoteDto>("/api/meli/listing-type/restaurar-precios", new { });
    public async Task<ListingTypeLoteDto?> RevertirListingTypeAsync(int maximo = 0)
        => await PostAsync<ListingTypeLoteDto>("/api/meli/listing-type/revertir", new { Maximo = maximo });
    public record CafePushOneResult(int Procesadas, int Ok, int Errores, List<string> Mensajes);
    public async Task<CafePushOneResult?> RunCafePushOneAsync(string meliItemId)
        => await PostAsync<CafePushOneResult>($"/api/meli/cafe/push-one/{meliItemId}", new { });
    public record CafePushStatusDto(bool Running, DateTime? StartedAt, DateTime? FinishedAt, string? Error, object? Result);
    public async Task<CafePushStatusDto?> GetCafePushStatusAsync()
        => await GetAsync<CafePushStatusDto>("/api/meli/cafe/push/status");

    // ─── Push de QUIETOS (sistema → MeLi, modo safeBulk) ───
    public record QuietoPreviewRow(int ProductoId, string? Sku, string Nombre, string? Categoria,
        decimal StockSistema, decimal? StockContab, string MeliItemId, string? VariationId,
        string TitulMeLi, int StockMeLiActual, string StatusMeLi, int Reserva, int APushear,
        decimal? Cantidad, string Diagnostico);
    public record QuietosPreviewResponse(List<QuietoPreviewRow> Rows, int Total);
    public async Task<QuietosPreviewResponse?> GetQuietosPreviewAsync(string fuente = "sistema", bool incluirCafe = false)
        => await GetAsync<QuietosPreviewResponse>($"/api/meli/quietos-preview?fuente={Uri.EscapeDataString(fuente)}&incluirCafe={incluirCafe}");

    public record QuietosPushResult(int Procesadas, int Ok, int Skipped, int Errores, List<string> Mensajes);
    public async Task<QuietosPushResult?> RunQuietosPushAsync(List<int> productoIds, string fuente = "sistema")
        => await PostAsync<QuietosPushResult>("/api/meli/quietos-push", new { ProductoIds = productoIds, Fuente = fuente });

    public async Task<List<FileDeleteResult>?> MoveFilesAsync(IEnumerable<string> paths, string targetPath)
    {
        return await PostAsync<List<FileDeleteResult>>("/api/files/move", new { paths, targetPath });
    }

    public async Task<List<FileUploadResult>?> UploadFilesAsync(string path, IEnumerable<(string name, Stream stream, long size)> files)
    {
        await SetAuthHeaderAsync();
        using var content = new MultipartFormDataContent();
        foreach (var (name, stream, size) in files)
        {
            var sc = new StreamContent(stream);
            sc.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
            content.Add(sc, "files", name);
        }
        var q = Uri.EscapeDataString(path ?? "");
        var response = await _http.PostAsync($"/api/files/upload?path={q}", content);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            await HandleUnauthorizedAsync();
            return null;
        }
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<FileUploadResult>>();
    }

    public string BuildFilesDownloadUrl(string path) =>
        $"/api/files/download?path={Uri.EscapeDataString(path)}";

    public async Task<(Stream stream, string fileName)?> DownloadFileAsync(string path)
    {
        await SetAuthHeaderAsync();
        var response = await _http.GetAsync(BuildFilesDownloadUrl(path), HttpCompletionOption.ResponseHeadersRead);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            await HandleUnauthorizedAsync();
            return null;
        }
        if (!response.IsSuccessStatusCode) return null;
        var name = response.Content.Headers.ContentDisposition?.FileNameStar
                   ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"')
                   ?? System.IO.Path.GetFileName(path);
        var stream = await response.Content.ReadAsStreamAsync();
        return (stream, name);
    }

    // --- Backups ---
    public async Task<List<BackupFileDto>?> ListBackupsAsync()
    {
        return await GetAsync<List<BackupFileDto>>("/api/backups");
    }

    public async Task<BackupSettingsDto?> GetBackupSettingsAsync()
    {
        return await GetAsync<BackupSettingsDto>("/api/backups/settings");
    }

    public async Task<BackupSettingsDto?> UpdateBackupSettingsAsync(UpdateBackupSettingsRequest request)
    {
        return await PutAsync<BackupSettingsDto>("/api/backups/settings", request);
    }

    public async Task<BackupFileDto?> CreateBackupAsync()
    {
        return await PostAsync<BackupFileDto>("/api/backups", new { });
    }

    public async Task<bool> DeleteBackupAsync(int id)
    {
        await SetAuthHeaderAsync();
        var response = await _http.DeleteAsync($"/api/backups/{id}");
        if (response.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return false; }
        return response.IsSuccessStatusCode;
    }

    public async Task<(bool ok, string? error)> RestoreBackupAsync(RestoreBackupRequest request)
    {
        await SetAuthHeaderAsync();
        var response = await _http.PostAsJsonAsync("/api/backups/restore", request);
        if (response.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return (false, "No autorizado"); }
        if (response.IsSuccessStatusCode) return (true, null);
        try
        {
            var err = await response.Content.ReadFromJsonAsync<Dictionary<string, string>>();
            return (false, err != null && err.TryGetValue("error", out var m) ? m : "Error al restaurar");
        }
        catch
        {
            return (false, "Error al restaurar");
        }
    }

    public async Task<BackupFileDto?> UploadBackupAsync(string fileName, Stream stream)
    {
        await SetAuthHeaderAsync();
        using var content = new MultipartFormDataContent();
        var sc = new StreamContent(stream);
        sc.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        content.Add(sc, "file", fileName);
        var response = await _http.PostAsync("/api/backups/upload", content);
        if (response.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return null; }
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadFromJsonAsync<BackupFileDto>();
    }

    public string BuildBackupDownloadUrl(int id) => $"/api/backups/{id}/download";

    public async Task<(Stream stream, string fileName)?> DownloadBackupAsync(int id, string fallbackName)
    {
        await SetAuthHeaderAsync();
        var response = await _http.GetAsync(BuildBackupDownloadUrl(id), HttpCompletionOption.ResponseHeadersRead);
        if (response.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return null; }
        if (!response.IsSuccessStatusCode) return null;
        var name = response.Content.Headers.ContentDisposition?.FileNameStar
                   ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"')
                   ?? fallbackName;
        var stream = await response.Content.ReadAsStreamAsync();
        return (stream, name);
    }

    // --- Changelog ---
    public async Task<ChangelogResponse?> GetChangelogAsync(int page = 1, int pageSize = 15)
    {
        return await GetAsync<ChangelogResponse>($"/api/changelog?page={page}&pageSize={pageSize}");
    }

    // --- HTTP helpers ---
    private bool IsOnLoginPage()
    {
        try { return _navigation.Uri.Contains("/login", StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    private async Task HandleUnauthorizedAsync()
    {
        await _authService.LogoutAsync();
        if (!IsOnLoginPage())
            _navigation.NavigateTo("/login", forceLoad: true);
    }

    /// <summary>2026-09-02 — El celular que entró con la HUELLA solo puede abrir WhatsApp; el
    /// resto del sistema le contesta 403 con la marca "X-Solo-Whatsapp".
    ///
    /// Antes cada pantalla hacía lo suyo con ese 403: el listado de ventas lo tragaba y mostraba
    /// "No hay ventas" — o sea, le decía al usuario que no tenía ventas cuando en realidad no lo
    /// habían dejado verlas. Ahora se atiende UNA sola vez acá y se lo manda a una pantalla que
    /// le explica qué pasó y cómo entrar bien. Devuelve true si era este caso.</summary>
    private bool EsBloqueoDeHuella(HttpResponseMessage response)
    {
        if (response.StatusCode != HttpStatusCode.Forbidden) return false;
        if (!response.Headers.Contains("X-Solo-Whatsapp")) return false;
        if (!_navigation.Uri.Contains("/solo-whatsapp", StringComparison.OrdinalIgnoreCase))
            _navigation.NavigateTo("/solo-whatsapp");
        return true;
    }

    // --- Banco Galicia (scraping Office Banking empresas) ---
    public async Task<Web.Models.GaliciaAccountDto?> GetGaliciaAccountAsync()
        => await GetAsync<Web.Models.GaliciaAccountDto>("/api/galicia/account");

    public async Task<Web.Models.GaliciaAccountDto?> SaveGaliciaAccountAsync(Web.Models.SaveGaliciaAccountRequest req)
        => await PutAsync<Web.Models.GaliciaAccountDto>("/api/galicia/account", req);

    /// <summary>Dispara la prueba de login. submit=false abre el form sin enviar. Lanza excepción con el error si falla.</summary>
    public async Task StartGaliciaTestAsync(bool submit)
        => await PostAsync<GaliciaOkResp>("/api/galicia/test", new { submit });

    public async Task<Web.Models.GaliciaTestStatusDto?> GetGaliciaTestStatusAsync()
        => await GetAsync<Web.Models.GaliciaTestStatusDto>("/api/galicia/test/status");

    /// <summary>Sincroniza movimientos (robot baja CSV + importa). Puede tardar ~1 min.</summary>
    // Timeout largo: si el banco está lento, el robot le tiene paciencia y puede tardar varios minutos.
    public async Task<Web.Models.GaliciaSincronizarResultDto?> SincronizarGaliciaAsync()
    {
        var resp = await _httpGalicia.PostAsJsonAsync("/api/galicia/sincronizar", new { });
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return null; }
        await ThrowIfErrorAsync(resp);
        return await resp.Content.ReadFromJsonAsync<Web.Models.GaliciaSincronizarResultDto>();
    }

    // Cheques: baja 3 listados, tarda más → cliente de timeout largo (10 min).
    public async Task<Web.Models.GaliciaChequesSincronizarResultDto?> SincronizarChequesGaliciaAsync()
    {
        var resp = await _httpGalicia.PostAsJsonAsync("/api/galicia/sincronizar-cheques", new { });
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return null; }
        await ThrowIfErrorAsync(resp);
        return await resp.Content.ReadFromJsonAsync<Web.Models.GaliciaChequesSincronizarResultDto>();
    }

    private class GaliciaOkResp { public bool Ok { get; set; } }

    // --- Ventanita de bienvenida (2026-10-29) ---
    public async Task<Web.Models.BienvenidaDto?> GetBienvenidaAsync(string persona)
        => await GetAsync<Web.Models.BienvenidaDto>($"/api/bienvenida?persona={Uri.EscapeDataString(persona)}");

    public async Task MarcarBienvenidaVistaAsync(string persona)
        => await PostAsync<object>($"/api/bienvenida/vista?persona={Uri.EscapeDataString(persona)}", new { });

    public async Task<List<Web.Models.BienvenidaRecordatorioDto>> GetBienvenidaRecordatoriosAsync(string persona)
        => await GetAsync<List<Web.Models.BienvenidaRecordatorioDto>>($"/api/bienvenida/recordatorios?persona={Uri.EscapeDataString(persona)}") ?? new();

    public async Task<Web.Models.BienvenidaRecordatorioDto?> AgregarBienvenidaRecordatorioAsync(string texto, DateTime? fecha, string? para, string de)
        => await PostAsync<Web.Models.BienvenidaRecordatorioDto>("/api/bienvenida/recordatorios", new { texto, fecha, para, de });

    public async Task MarcarBienvenidaRecordatorioAsync(int id, bool hecho, string persona)
        => await PostAsync<object>($"/api/bienvenida/recordatorios/{id}/hecho?hecho={hecho.ToString().ToLowerInvariant()}&persona={Uri.EscapeDataString(persona)}", new { });

    public async Task<bool> BorrarBienvenidaRecordatorioAsync(int id)
        => await DeleteAsync($"/api/bienvenida/recordatorios/{id}");

    // --- Shell Flota (saldo disponible) ---
    public async Task<Web.Models.ShellAccountDto?> GetShellAccountAsync()
        => await GetAsync<Web.Models.ShellAccountDto>("/api/shell/account");

    public async Task<Web.Models.ShellAccountDto?> SaveShellAccountAsync(Web.Models.SaveShellAccountRequest req)
        => await PutAsync<Web.Models.ShellAccountDto>("/api/shell/account", req);

    public async Task<Web.Models.ShellTestStatusDto?> GetShellTestStatusAsync()
        => await GetAsync<Web.Models.ShellTestStatusDto>("/api/shell/test/status");

    /// <summary>Lee el saldo ahora. Usa el cliente de timeout largo (el mail tarda). La cookie de auth viaja sola.</summary>
    public async Task<Web.Models.ShellSincronizarResultDto?> SincronizarShellAsync()
    {
        var resp = await _httpGalicia.PostAsJsonAsync("/api/shell/sincronizar", new { }); // 18/11: + lectura de cargas, puede pasar los 4 min
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return null; }
        await ThrowIfErrorAsync(resp);
        return await resp.Content.ReadFromJsonAsync<Web.Models.ShellSincronizarResultDto>();
    }

    /// <summary>18/11/2026: cargas de combustible de Shell (pantalla /combustible).</summary>
    public async Task<CombustibleDto?> GetCombustibleAsync(DateTime desde, DateTime hasta)
        => await GetAsync<CombustibleDto>($"/api/shell/cargas?desde={desde:yyyy-MM-dd}&hasta={hasta:yyyy-MM-dd}");

    // ─── 20/11/2026: vehículos. El repartidor elige con cuál sale (celu); la oficina sube fotos y autos propios. ───
    public record FlotaCocheDto(string Placa, string Nombre, int? Km, DateTime? UltimaCarga, bool Propio,
        int? RepartidorId, string? Repartidor, long? FotoVer, DateTime? KmAt = null);
    public record FlotaElegidoDto(string? Placa, string Nombre, string? Comentario, int? Km, long? FotoVer, DateTime ElegidoAt);
    public record MiCocheDto(FlotaElegidoDto? Elegido, List<FlotaCocheDto> Opciones);
    public record FlotaRepDto(int Id, string Nombre);
    public record FlotaAdminDto(List<FlotaCocheDto> Coches, List<FlotaRepDto> Repartidores, Dictionary<int, string>? Hoy);

    public async Task<MiCocheDto?> GetMiCocheAsync(string tokenRepartidor)
        => await GetAsync<MiCocheDto>($"/api/cafe/repartidor-public/mis-pedidos/{Uri.EscapeDataString(tokenRepartidor)}/coche");

    /// <summary>placa null = "Otro" con comentario. Tira HttpRequestException con el motivo si no se pudo.</summary>
    public async Task<FlotaElegidoDto?> ElegirMiCocheAsync(string tokenRepartidor, string? placa, string? comentario)
    {
        var resp = await _http.PostAsJsonAsync($"/api/cafe/repartidor-public/mis-pedidos/{Uri.EscapeDataString(tokenRepartidor)}/coche",
            new { Placa = placa, Comentario = comentario });
        await ThrowIfErrorAsync(resp);
        return await resp.Content.ReadFromJsonAsync<FlotaElegidoDto>();
    }

    public static string FotoMiCocheUrl(string tokenRepartidor, string placa, long? ver)
        => $"/api/cafe/repartidor-public/mis-pedidos/{Uri.EscapeDataString(tokenRepartidor)}/coche/foto/{Uri.EscapeDataString(placa)}?v={ver}";
    public static string FotoFlotaUrl(string placa, long? ver)
        => $"/api/shell/flota/{Uri.EscapeDataString(placa)}/foto?v={ver}";

    public async Task<FlotaAdminDto?> GetFlotaAsync() => await GetAsync<FlotaAdminDto>("/api/shell/flota");

    public async Task SubirFotoFlotaAsync(string placa, Stream foto, string fileName, string contentType)
    {
        await SetAuthHeaderAsync();
        using var content = new MultipartFormDataContent();
        var sc = new StreamContent(foto);
        sc.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(string.IsNullOrEmpty(contentType) ? "image/jpeg" : contentType);
        content.Add(sc, "file", fileName);
        var resp = await _http.PostAsync($"/api/shell/flota/{Uri.EscapeDataString(placa)}/foto", content);
        await ThrowIfErrorAsync(resp);
    }

    public async Task QuitarFotoFlotaAsync(string placa)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.DeleteAsync($"/api/shell/flota/{Uri.EscapeDataString(placa)}/foto");
        await ThrowIfErrorAsync(resp);
    }

    public async Task GuardarCochePropioAsync(string placa, string nombre, int repartidorId)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync("/api/shell/flota/propio", new { Placa = placa, Nombre = nombre, RepartidorId = repartidorId });
        await ThrowIfErrorAsync(resp);
    }

    public async Task BorrarCochePropioAsync(string placa)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.DeleteAsync($"/api/shell/flota/propio/{Uri.EscapeDataString(placa)}");
        await ThrowIfErrorAsync(resp);
    }

    // --- Mercado Pago (API oficial — saldo) ---
    public async Task<Web.Models.MpAccountDto?> GetMpAccountAsync()
        => await GetAsync<Web.Models.MpAccountDto>("/api/mercadopago/account");

    public async Task<Web.Models.MpAccountDto?> SaveMpAccountAsync(Web.Models.SaveMpAccountRequest req)
        => await PutAsync<Web.Models.MpAccountDto>("/api/mercadopago/account", req);

    /// <summary>Lee el saldo de Mercado Pago ahora (llamada HTTP directa a la API oficial, rapida).</summary>
    public async Task<Web.Models.MpSincronizarResultDto?> SincronizarMpAsync()
    {
        var resp = await _http.PostAsJsonAsync("/api/mercadopago/sincronizar", new { });
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return null; }
        await ThrowIfErrorAsync(resp);
        return await resp.Content.ReadFromJsonAsync<Web.Models.MpSincronizarResultDto>();
    }

    /// <summary>Trae los cobros de MP de los últimos N días y los guarda. Usa timeout largo (varias páginas).</summary>
    public async Task<Web.Models.MpSyncPagosResultDto?> SincronizarMpPagosAsync(int dias = 30)
    {
        var resp = await _httpLong.PostAsync($"/api/mercadopago/pagos/sincronizar?dias={dias}", null);
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return null; }
        await ThrowIfErrorAsync(resp);
        return await resp.Content.ReadFromJsonAsync<Web.Models.MpSyncPagosResultDto>();
    }

    public async Task<List<Web.Models.MpPagoDto>?> GetMpPagosAsync(DateTime? desde = null, DateTime? hasta = null, string? estado = "approved")
    {
        var qs = new List<string>();
        if (desde.HasValue) qs.Add($"desde={desde.Value:yyyy-MM-dd}");
        if (hasta.HasValue) qs.Add($"hasta={hasta.Value:yyyy-MM-dd}");
        if (!string.IsNullOrEmpty(estado)) qs.Add($"estado={estado}");
        var url = "/api/mercadopago/pagos" + (qs.Count > 0 ? "?" + string.Join("&", qs) : "");
        return await GetAsync<List<Web.Models.MpPagoDto>>(url);
    }

    public async Task<Web.Models.MpPagosResumenDto?> GetMpPagosResumenAsync(DateTime? desde = null, DateTime? hasta = null)
    {
        var qs = new List<string>();
        if (desde.HasValue) qs.Add($"desde={desde.Value:yyyy-MM-dd}");
        if (hasta.HasValue) qs.Add($"hasta={hasta.Value:yyyy-MM-dd}");
        var url = "/api/mercadopago/pagos/resumen" + (qs.Count > 0 ? "?" + string.Join("&", qs) : "");
        return await GetAsync<Web.Models.MpPagosResumenDto>(url);
    }

    /// <summary>Resumen de MP (últimos 30 días) para la tarjeta del dashboard. Lee lo guardado, rápido.</summary>
    public async Task<Web.Models.MpDashboardDto?> GetMpDashboardAsync()
        => await GetAsync<Web.Models.MpDashboardDto>("/api/mercadopago/dashboard");

    /// <summary>Guarda el disponible real (copiado de la app de MP) como punto de partida del estimado.</summary>
    public async Task<bool> SetMpSaldoInicialAsync(decimal monto)
    {
        var resp = await _http.PutAsJsonAsync("/api/mercadopago/saldo-inicial", new { monto });
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return false; }
        return resp.IsSuccessStatusCode;
    }

    // --- Movimientos por reportes (Parte B) ---
    /// <summary>Pide el reporte de movimientos a MP y lo procesa. Timeout largo (asincrónico, MP tarda).</summary>
    public async Task<Web.Models.MpSyncMovResultDto?> SincronizarMpMovimientosAsync(int dias = 30)
    {
        var resp = await _httpLong.PostAsync($"/api/mercadopago/movimientos/sincronizar?dias={dias}", null);
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return null; }
        await ThrowIfErrorAsync(resp);
        return await resp.Content.ReadFromJsonAsync<Web.Models.MpSyncMovResultDto>();
    }

    public async Task<List<Web.Models.MpMovimientoDto>?> GetMpMovimientosAsync(DateTime? desde = null, DateTime? hasta = null)
    {
        var qs = new List<string>();
        if (desde.HasValue) qs.Add($"desde={desde.Value:yyyy-MM-dd}");
        if (hasta.HasValue) qs.Add($"hasta={hasta.Value:yyyy-MM-dd}");
        var url = "/api/mercadopago/movimientos" + (qs.Count > 0 ? "?" + string.Join("&", qs) : "");
        return await GetAsync<List<Web.Models.MpMovimientoDto>>(url);
    }

    public async Task<Web.Models.MpMovResumenDto?> GetMpMovimientosResumenAsync(DateTime? desde = null, DateTime? hasta = null)
    {
        var qs = new List<string>();
        if (desde.HasValue) qs.Add($"desde={desde.Value:yyyy-MM-dd}");
        if (hasta.HasValue) qs.Add($"hasta={hasta.Value:yyyy-MM-dd}");
        var url = "/api/mercadopago/movimientos/resumen" + (qs.Count > 0 ? "?" + string.Join("&", qs) : "");
        return await GetAsync<Web.Models.MpMovResumenDto>(url);
    }

    // --- Mercado Pago: links de pago (2026-10-13) ---
    public async Task<List<Web.Models.MpLinkDto>?> GetMpLinksAsync(int dias = 60)
        => await GetAsync<List<Web.Models.MpLinkDto>>($"/api/mercadopago/links?dias={dias}");

    public async Task<Web.Models.MpLinkComisionDto?> GetMpLinkComisionAsync()
        => await GetAsync<Web.Models.MpLinkComisionDto>("/api/mercadopago/links/comision");

    public async Task<Web.Models.MpLinkComisionDto?> SaveMpLinkComisionAsync(decimal? pct)
        => await PutAsync<Web.Models.MpLinkComisionDto>("/api/mercadopago/links/comision", new { pct });

    public async Task<Web.Models.MpLinkDto?> CrearMpLinkAsync(decimal monto, string? concepto, string? cliente, string opcion)
        => await PostAsync<Web.Models.MpLinkDto>("/api/mercadopago/links", new { monto, concepto, cliente, opcion });

    /// <summary>Pregunta a MP si pagaron los links pendientes. Puede tardar (una consulta por link).</summary>
    public async Task RevisarMpLinksAsync()
    {
        var resp = await _httpLong.PostAsync("/api/mercadopago/links/revisar", null);
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return; }
        await ThrowIfErrorAsync(resp);
    }

    // --- Mercado Pago: Cobranzas (pantalla del menú MercadoLibre, 2026-10-13) ---
    private static string MpCobrosQs(DateTime desde, DateTime hasta, string origen, string? q)
        => $"?desde={desde:yyyy-MM-dd}&hasta={hasta:yyyy-MM-dd}&origen={Uri.EscapeDataString(origen)}"
           + (string.IsNullOrWhiteSpace(q) ? "" : "&q=" + Uri.EscapeDataString(q.Trim()));

    public async Task<Web.Models.MpCobrosDto?> GetMpCobrosAsync(DateTime desde, DateTime hasta, string origen, string? q)
        => await GetAsync<Web.Models.MpCobrosDto>("/api/mercadopago/cobros" + MpCobrosQs(desde, hasta, origen, q));

    /// <summary>Marca el cobro de MP como usado en la cobranza recién creada.</summary>
    public async Task AsociarMpCobroAsync(int mpPagoId, int cobranzaId)
        => await PostAsync<object>($"/api/mercadopago/cobros/{mpPagoId}/asociar", new { cobranzaId });

    public async Task<byte[]?> GetMpCobrosExcelAsync(DateTime desde, DateTime hasta, string origen, string? q)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.GetAsync("/api/mercadopago/cobros/excel" + MpCobrosQs(desde, hasta, origen, q));
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadAsByteArrayAsync();
    }

    // --- Cámaras EZVIZ (API oficial) ---
    public async Task<Web.Models.EzvizAccountDto?> GetEzvizAccountAsync()
        => await GetAsync<Web.Models.EzvizAccountDto>("/api/ezviz/account");

    public async Task<Web.Models.EzvizAccountDto?> SaveEzvizAccountAsync(Web.Models.SaveEzvizAccountRequest req)
        => await PutAsync<Web.Models.EzvizAccountDto>("/api/ezviz/account", req);

    /// <summary>Prueba la conexión con EZVIZ (pide un token con las credenciales guardadas).</summary>
    public async Task<Web.Models.EzvizProbarResultDto?> ProbarEzvizAsync()
        => await PostAsync<Web.Models.EzvizProbarResultDto>("/api/ezviz/probar", new { });

    /// <summary>Lista las cámaras de la cuenta. Lanza HttpRequestException con el mensaje del
    /// servidor si EZVIZ devuelve error (para mostrarlo tal cual en la pantalla).</summary>
    /// <summary>Cámaras del túnel propio (sin EZVIZ). Lista vacía si el túnel no responde.</summary>
    public async Task<List<Web.Models.CamaraTunelDto>> GetCamarasTunelAsync()
    {
        await SetAuthHeaderAsync();
        var resp = await _http.GetAsync("/api/camaras-tunel");
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return new(); }
        await ThrowIfErrorAsync(resp);
        return await resp.Content.ReadFromJsonAsync<List<Web.Models.CamaraTunelDto>>() ?? new();
    }

    public async Task<List<Web.Models.EzvizCamaraDto>> GetEzvizCamarasAsync()
    {
        await SetAuthHeaderAsync();
        var resp = await _http.GetAsync("/api/ezviz/camaras");
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return new(); }
        await ThrowIfErrorAsync(resp);
        return await resp.Content.ReadFromJsonAsync<List<Web.Models.EzvizCamaraDto>>() ?? new();
    }

    /// <summary>Trae el link HLS para ver una cámara en vivo.</summary>
    public async Task<Web.Models.EzvizLiveDto?> GetEzvizLiveAsync(string serial, int channel = 1)
        => await GetAsync<Web.Models.EzvizLiveDto>($"/api/ezviz/live?serial={Uri.EscapeDataString(serial)}&channel={channel}");

    /// <summary>Guarda el permiso de usuario a partir del link de "Authorization Succeeded".</summary>
    public async Task<Web.Models.EzvizAutorizarResultDto?> AutorizarEzvizAsync(string link)
        => await PostAsync<Web.Models.EzvizAutorizarResultDto>("/api/ezviz/autorizar", new { link });

    /// <summary>Saca una foto en el momento de la cámara.</summary>
    public async Task<Web.Models.EzvizFotoDto?> FotoEzvizAsync(string serial, int channel = 1)
        => await PostAsync<Web.Models.EzvizFotoDto>($"/api/ezviz/foto?serial={Uri.EscapeDataString(serial)}&channel={channel}", new { });

    // --- Bot de Telegram (avisos al celu + consultas + preventas). proposito = AVISOS | PREVENTAS ---
    public async Task<Web.Models.TelegramAccountDto?> GetTelegramAccountAsync(string proposito = "AVISOS")
        => await GetAsync<Web.Models.TelegramAccountDto>($"/api/telegram/account?proposito={proposito}");

    public async Task<Web.Models.TelegramAccountDto?> SaveTelegramAccountAsync(Web.Models.SaveTelegramAccountRequest req, string proposito = "AVISOS")
        => await PutAsync<Web.Models.TelegramAccountDto>($"/api/telegram/account?proposito={proposito}", req);

    /// <summary>Prueba el token (getMe), vincula el chat si puede y manda un mensaje de prueba.</summary>
    public async Task<Web.Models.TelegramProbarResultDto?> ProbarTelegramAsync(string proposito = "AVISOS")
        => await PostAsync<Web.Models.TelegramProbarResultDto>($"/api/telegram/probar?proposito={proposito}", new { });

    /// <summary>Vincula el chat del dueño mirando los mensajes que le escribió al bot.</summary>
    public async Task<Web.Models.TelegramVincularResultDto?> VincularTelegramAsync(string proposito = "AVISOS")
        => await PostAsync<Web.Models.TelegramVincularResultDto>($"/api/telegram/vincular?proposito={proposito}", new { });

    /// <summary>Desvincula el chat y devuelve la config con el código nuevo.</summary>
    public async Task<Web.Models.TelegramAccountDto?> DesvincularTelegramAsync(string proposito = "AVISOS")
        => await PostAsync<Web.Models.TelegramAccountDto>($"/api/telegram/desvincular?proposito={proposito}", new { });

    /// <summary>Manda un mensaje de prueba a todas las personas vinculadas al bot de Avisos.</summary>
    public async Task<Web.Models.TelegramTestMsgResultDto?> TestMensajeTelegramAsync()
        => await PostAsync<Web.Models.TelegramTestMsgResultDto>("/api/telegram/test-mensaje", new { });

    // --- Personas vinculadas a cada bot (2026-07-16: varias por bot) ---
    public async Task<List<Web.Models.TelegramChatDto>?> GetTelegramChatsAsync(string proposito = "AVISOS")
        => await GetAsync<List<Web.Models.TelegramChatDto>>($"/api/telegram/chats?proposito={proposito}");

    public async Task<Web.Models.TelegramChatDto?> UpdateTelegramChatAsync(int id, Web.Models.UpdateTelegramChatRequest req)
        => await PutAsync<Web.Models.TelegramChatDto>($"/api/telegram/chats/{id}", req);

    public async Task<bool> DeleteTelegramChatAsync(int id)
        => await DeleteAsync($"/api/telegram/chats/{id}");

    /// <summary>Genera un código de seguridad nuevo para vincular gente (el viejo deja de servir).</summary>
    public async Task<Web.Models.TelegramAccountDto?> RegenerarCodigoTelegramAsync(string proposito = "AVISOS")
        => await PostAsync<Web.Models.TelegramAccountDto>($"/api/telegram/regenerar-codigo?proposito={proposito}", new { });

    // ── 2026-11-23: alertas "entró stock y la publi MeLi no se activó / se activó con poco %" (solo admin) ──
    public record AlertaPausadaDto(int Id, string MeliItemId, string Tipo, string Estado, string? Titulo, string? Sku,
        string? Permalink, string? Motivo, decimal? PrecioActual, decimal? MargenPct, decimal? Precio40,
        decimal? Precio50, int Stock, DateTime? PospuestaHasta, DateTime CreatedAt, DateTime UpdatedAt);
    public record AlertaPausadaRespuesta(bool Ok, string Mensaje);
    public async Task<List<AlertaPausadaDto>> GetAlertasPausadasAsync()
        => await GetAsync<List<AlertaPausadaDto>>("/api/meli/alertas-pausadas") ?? new();
    public async Task<AlertaPausadaRespuesta?> ActivarAlertaPausadaAsync(int id, decimal? precio)
        => await PostAsync<AlertaPausadaRespuesta>($"/api/meli/alertas-pausadas/{id}/activar", new { precio });
    public async Task<AlertaPausadaRespuesta?> DejarAlertaPausadaAsync(int id)
        => await PostAsync<AlertaPausadaRespuesta>($"/api/meli/alertas-pausadas/{id}/dejar", new { });
    public async Task<AlertaPausadaRespuesta?> DespuesAlertaPausadaAsync(int id)
        => await PostAsync<AlertaPausadaRespuesta>($"/api/meli/alertas-pausadas/{id}/despues", new { });

    private async Task<T?> GetAsync<T>(string url)
    {
        await SetAuthHeaderAsync();
        var response = await _http.GetAsync(url);

        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            await HandleUnauthorizedAsync();
            return default;
        }

        if (EsBloqueoDeHuella(response)) return default;

        // 204 = el endpoint devolvió null (ej. un bot que todavía no existe). No hay JSON que leer.
        if (response.StatusCode == HttpStatusCode.NoContent)
            return default;

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>();
    }

    // Escaneo de etiqueta Flex: manda el texto del QR y suma la parada al mapa.
    // `fecha` = a qué día de reparto va la parada. null = hoy (como fue siempre).
    public async Task<ScanFlexResult?> ScanFlexAsync(string code, DateTime? fecha = null)
        => await PostAsync<ScanFlexResult>("/api/mapeo/stops/scan-flex", new { code, fecha });

    // Traer por NÚMERO (sin escanear): venta propia, alquiler o envío MeLi (nº de envío o de venta).
    public async Task<TraerPorNumeroResult?> TraerPorNumeroAsync(string number, DateTime? fecha = null)
        => await PostAsync<TraerPorNumeroResult>("/api/mapeo/stops/by-number", new { number, fecha });

    // Suma una venta al mapa de reparto. Si el cliente no tiene domicilio, se puede pasar
    // direccion/link para cargarlo en el momento (queda guardado en la ficha del cliente).
    public async Task<SumarAlMapaResult?> SumarVentaAlMapaAsync(int ventaId, string? direccion = null, string? link = null)
        => await PostAsync<SumarAlMapaResult>($"/api/cafe/ventas/{ventaId}/sumar-al-mapa", new { direccion, link });

    // Suma una reserva de alquiler al mapa de reparto (idem ventas).
    public async Task<SumarAlMapaResult?> SumarReservaAlMapaAsync(int reservaId, string? direccion = null, string? link = null)
        => await PostAsync<SumarAlMapaResult>($"/api/alquileres/reservas/{reservaId}/sumar-al-mapa", new { direccion, link });

    // Suma un envío ME1/Flex de MercadoLibre al mapa (botón "Al mapa" en la pantalla de ME1).
    public async Task<SumarAlMapaResult?> AgregarShipmentAlMapaAsync(int shipmentId, string? direccion = null, string? link = null, DateTime? fecha = null)
        => await PostAsync<SumarAlMapaResult>("/api/mapeo/stops/from-shipment", new { shipmentId, direccion, link, fecha });

    // 2026-08-13: resuelve un link de Google Maps (incluido el corto) a coordenadas, para el modo
    // "Corregir ubicación" del mapa (pegás el link y el pin salta ahí).
    public record ResolverLinkResult(bool Ok, double Lat, double Lng, string? Mensaje);
    public async Task<ResolverLinkResult?> ResolverMapeoLinkAsync(string link)
        => await PostAsync<ResolverLinkResult>("/api/mapeo/stops/resolver-link", new { link });

    // 2026-09-03: se sacó ClearStaleMapeoStopsAsync. Antes, al abrir el mapa se borraban las
    // paradas de días anteriores. Ahora cada parada tiene su día de reparto y los días pasados
    // SON el historial: no se borra nada.

    // 2026-11-06: orden del menú nuevo acomodado por el dueño (null = orden de fábrica).
    public async Task<Web.Shared.MenuNuevoCatalogo.Orden?> GetMenuConfigAsync()
    {
        try { return await GetAsync<Web.Shared.MenuNuevoCatalogo.Orden>("/api/menu-config"); }
        catch { return null; }
    }
    public async Task SaveMenuConfigAsync(Web.Shared.MenuNuevoCatalogo.Orden orden)
        => await PutAsync<object>("/api/menu-config", orden);
    public async Task ResetMenuConfigAsync() => await DeleteAsync("/api/menu-config");

    /// <summary>2026-11-07: orden y colores de las pestañas del depósito (null = como vienen).</summary>
    public class DepositoTabsConfig
    {
        public List<string> Orden { get; set; } = new();
        public Dictionary<string, string> Colores { get; set; } = new();
    }
    public async Task<DepositoTabsConfig?> GetDepositoTabsConfigAsync()
    {
        try { return await GetAsync<DepositoTabsConfig>("/api/menu-config/deposito"); }
        catch { return null; }
    }
    public async Task SaveDepositoTabsConfigAsync(DepositoTabsConfig cfg)
        => await PutAsync<object>("/api/menu-config/deposito", cfg);
    public async Task ResetDepositoTabsConfigAsync() => await DeleteAsync("/api/menu-config/deposito");

    // 2026-11-11: botón de abajo de cada persona (qué tiene y dónde está).
    /// <summary>2026-11-17: notas frecuentes de la venta de esta persona (operador o usuario).</summary>
    public async Task<List<string>?> GetNotasFrecuentesAsync(string? persona)
        => await GetAsync<List<string>>($"/api/menu-config/notas?persona={Uri.EscapeDataString(persona ?? "")}");
    public async Task<List<string>?> SaveNotasFrecuentesAsync(string? persona, List<string> notas)
        => await PutAsync<List<string>>("/api/menu-config/notas", new { persona, notas });
    public async Task<Dictionary<string, FlotantePersonaDto>?> GetFlotanteAsync()
        => await GetAsync<Dictionary<string, FlotantePersonaDto>>("/api/menu-config/flotante");
    public async Task<Dictionary<string, FlotantePersonaDto>?> SaveFlotanteAsync(string? persona, FlotantePersonaDto? config)
        => await PutAsync<Dictionary<string, FlotantePersonaDto>>("/api/menu-config/flotante", new { persona, config });

    // 2026-11-06: anota qué pantalla se abrió (para reordenar el menú por uso real).
    // Nunca molesta: si falla, se ignora.
    public async Task AnotarVisitaAsync(string ruta, string? operador)
    {
        try
        {
            await SetAuthHeaderAsync();
            await _http.PostAsJsonAsync("/api/uso/visita", new { ruta, operador });
        }
        catch { }
    }

    private async Task<T?> PostAsync<T>(string url, object data)
    {
        await SetAuthHeaderAsync();
        var response = await _http.PostAsJsonAsync(url, data);

        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            await HandleUnauthorizedAsync();
            return default;
        }

        if (EsBloqueoDeHuella(response)) return default;

        await ThrowIfErrorAsync(response);
        return await response.Content.ReadFromJsonAsync<T>();
    }

    private async Task<T?> PutAsync<T>(string url, object data)
    {
        await SetAuthHeaderAsync();
        var response = await _http.PutAsJsonAsync(url, data);

        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            await HandleUnauthorizedAsync();
            return default;
        }

        if (EsBloqueoDeHuella(response)) return default;

        await ThrowIfErrorAsync(response);
        return await response.Content.ReadFromJsonAsync<T>();
    }

    // Si la respuesta no es exitosa, lee el body buscando { "error": "..." } y lanza HttpRequestException con ese mensaje.
    private static async Task ThrowIfErrorAsync(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;
        string? message = null;
        try
        {
            var dict = await response.Content.ReadFromJsonAsync<Dictionary<string, string>>();
            if (dict is not null && dict.TryGetValue("error", out var msg)) message = msg;
        }
        catch { /* no era JSON con la forma esperada */ }
        if (string.IsNullOrEmpty(message))
            message = $"Error {(int)response.StatusCode}: {response.ReasonPhrase}";
        throw new HttpRequestException(message);
    }

    private async Task<bool> DeleteAsync(string url)
    {
        await SetAuthHeaderAsync();
        var response = await _http.DeleteAsync(url);

        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            await HandleUnauthorizedAsync();
            return false;
        }

        if (EsBloqueoDeHuella(response)) return false;

        return response.IsSuccessStatusCode;
    }

    private async Task<T?> DeleteWithBodyAsync<T>(string url)
    {
        await SetAuthHeaderAsync();
        var response = await _http.DeleteAsync(url);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            await HandleUnauthorizedAsync();
            return default;
        }
        await ThrowIfErrorAsync(response);
        return await response.Content.ReadFromJsonAsync<T>();
    }

    // El JWT viaja en una cookie httpOnly que el browser envia automaticamente
    // en cada request al mismo origen, asi que ya no hace falta setear Authorization.
    // Aprovechamos este hook para inyectar el header X-Operator-Name (operador
    // actual seleccionado en la UI) en cada request, y para refrescar el timestamp
    // de actividad del operador (asi solo se bloquea por inactividad REAL en la app).
    private async Task SetAuthHeaderAsync()
    {
        EnsureOperatorHeader();
        await MaybeTouchOperatorActivityAsync();
    }

    // 2026-06-24: cada llamada al backend cuenta como "actividad en la app" y refresca
    // el timestamp de inactividad. Con throttle para no escribir a localStorage cada vez:
    // basta con tocar 1 vez por minuto. Si no hay operador activo, no hace nada.
    private async Task MaybeTouchOperatorActivityAsync()
    {
        if (!_operator.HasOperator) return;
        var now = DateTime.UtcNow;
        if ((now - _lastOperatorTouchUtc).TotalSeconds < OperatorTouchThrottleSeconds) return;
        _lastOperatorTouchUtc = now;
        try { await _operator.TouchAsync(); } catch { /* no romper el request si falla el touch */ }
    }

    public async Task<BulkPublishResponse?> BulkPublishAsync(BulkPublishRequest request)
    {
        await SetAuthHeaderAsync();
        var response = await _http.PostAsJsonAsync("/api/meli/publish/bulk", request);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            await _authService.LogoutAsync();
            _navigation.NavigateTo("/login", forceLoad: true);
            return null;
        }
        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync();
            try
            {
                var doc = System.Text.Json.JsonDocument.Parse(errorBody);
                if (doc.RootElement.TryGetProperty("error", out var errorProp))
                    throw new Exception(errorProp.GetString());
            }
            catch (System.Text.Json.JsonException) { }
            throw new Exception("Error del servidor (" + response.StatusCode + ")");
        }
        return await response.Content.ReadFromJsonAsync<BulkPublishResponse>();
    }

    // ===== Cafe ↔ MeLi push =====
    // 2026-11-03: en qué publicaciones de MeLi está cada producto (listado, ficha y bandeja de preguntas).
    public async Task<List<MeliPublisConteoDto>> GetMeliPublisConteosAsync()
        => await GetAsync<List<MeliPublisConteoDto>>("/api/meli/publis-producto/conteos") ?? new();

    public async Task<MeliPublisDeProductoDto?> GetMeliPublisDeProductoAsync(int productoId)
        => await GetAsync<MeliPublisDeProductoDto>($"/api/meli/publis-producto/{productoId}");

    public async Task<MeliPublisBusquedaDto?> GetMeliPublisDePubliAsync(string meliItemId)
        => await GetAsync<MeliPublisBusquedaDto>($"/api/meli/publis-producto/de-publi/{Uri.EscapeDataString(meliItemId)}");

    public async Task<MeliPublisBusquedaDto?> BuscarMeliPublisPorCodigoAsync(string codigo)
        => await GetAsync<MeliPublisBusquedaDto>($"/api/meli/publis-producto/buscar?q={Uri.EscapeDataString(codigo)}");

    public async Task<CafeMeliPreviewDto?> GetCafeMeliPreviewAsync(int cafeProductoId)
        => await GetAsync<CafeMeliPreviewDto>($"/api/cafe/productos/{cafeProductoId}/meli-preview");

    public async Task<CafeMeliPushResultDto?> PushCafeToMeliAsync(int cafeProductoId, List<int>? meliItemIds = null, bool pushPrice = true, bool pushStock = true)
        => await PostAsync<CafeMeliPushResultDto>($"/api/cafe/productos/{cafeProductoId}/push-meli",
            new { meliItemIds, pushPrice, pushStock });

    public async Task<object?> RefreshCafeMeliLogisticAsync(int cafeProductoId)
        => await PostAsync<object>($"/api/cafe/productos/{cafeProductoId}/refresh-meli-logistic", new { });

    public async Task<RenameMeliSkuResultDto?> RenameMeliSkuAsync(int cafeProductoId, List<int>? meliItemIds = null)
        => await PostAsync<RenameMeliSkuResultDto>($"/api/cafe/productos/{cafeProductoId}/rename-meli-sku",
            new { meliItemIds });

    // ===== Tesoreria Cafe: Cajas =====
    public async Task<List<CafeCajaDto>?> GetCafeCajasAsync(bool incluirInactivas = false)
        => await GetAsync<List<CafeCajaDto>>($"/api/cafe/cajas?incluirInactivas={(incluirInactivas ? "true" : "false")}");
    public async Task<CafeCajaDto?> CrearCafeCajaAsync(string nombre, string tipo, decimal saldoInicial, int? orden = null, string? notas = null)
        => await PostAsync<CafeCajaDto>("/api/cafe/cajas", new { nombre, tipo, saldoInicial, orden, notas });
    public async Task<CafeCajaDto?> EditarCafeCajaAsync(int id, string nombre, string tipo, decimal saldoInicial, int? orden, bool isActive, string? notas)
        => await PutAsync<CafeCajaDto>($"/api/cafe/cajas/{id}", new { nombre, tipo, saldoInicial, orden, isActive, notas });
    public async Task<bool> EliminarCafeCajaAsync(int id)
        => await DeleteAsync($"/api/cafe/cajas/{id}");

    // Avisos que manda el repartidor desde su celu — 05/09/2026
    public async Task<List<ViajesReporteDto>?> GetViajesReportesAsync(bool incluirVistos = false)
        => await GetAsync<List<ViajesReporteDto>>($"/api/viajes/admin/reportes?incluirVistos={(incluirVistos ? "true" : "false")}");
    public async Task<bool> MarcarViajeReporteVistoAsync(int id)
        => (await PostAsync<CafeOkDto>($"/api/viajes/admin/reportes/{id}/visto", new { }))?.Ok == true;

    // Movimientos de caja (salidas, transferencias y arqueos) — 05/09/2026
    public async Task<List<CafeCajaMovimientoDto>?> GetCafeCajaMovimientosAsync(int? cajaId = null, int dias = 60)
        => await GetAsync<List<CafeCajaMovimientoDto>>($"/api/cafe/cajas/movimientos?dias={dias}" + (cajaId.HasValue ? $"&cajaId={cajaId}" : ""));
    public async Task<bool> CafeCajaSalidaAsync(int cajaId, DateTime fecha, decimal importe, string motivo)
        => (await PostAsync<CafeOkDto>($"/api/cafe/cajas/{cajaId}/salida", new { fechaStr = fecha.ToString("yyyy-MM-dd"), importe, motivo }))?.Ok == true;
    public async Task<bool> CafeCajaTransferenciaAsync(int desdeCajaId, int haciaCajaId, DateTime fecha, decimal importe, string? motivo)
        => (await PostAsync<CafeOkDto>("/api/cafe/cajas/transferencia", new { desdeCajaId, haciaCajaId, fechaStr = fecha.ToString("yyyy-MM-dd"), importe, motivo }))?.Ok == true;
    public async Task<CafeArqueoResultDto?> CafeCajaArqueoAsync(int cajaId, DateTime fecha, decimal contadoReal, string? notas)
        => await PostAsync<CafeArqueoResultDto>($"/api/cafe/cajas/{cajaId}/arqueo", new { fechaStr = fecha.ToString("yyyy-MM-dd"), contadoReal, notas });
    /// <summary>No borra el movimiento: lo anula (queda tachado en la lista).</summary>
    public async Task<bool> AnularCafeCajaMovimientoAsync(int id)
        => await DeleteAsync($"/api/cafe/cajas/movimientos/{id}");

    // ===== Tesoreria Cafe: Cobranzas =====
    public async Task<List<ComprobantePendienteDto>?> GetComprobantesPendientesAsync(int clienteId, bool incluirMismoCuit = false)
        => await GetAsync<List<ComprobantePendienteDto>>($"/api/cafe/cobranzas/comprobantes-pendientes/{clienteId}?incluirMismoCuit={incluirMismoCuit.ToString().ToLowerInvariant()}");

    /// <summary>2026-10-06: máquinas financiadas del cliente con saldo (para cobrar la cuota en Nueva cobranza).</summary>
    public async Task<List<MaquinaPendienteDto>?> GetMaquinasPendientesAsync(int clienteId)
        => await GetAsync<List<MaquinaPendienteDto>>($"/api/cafe/cobranzas/maquinas-pendientes/{clienteId}");

    /// <summary>25/11/2026: todas las máquinas financiadas que deben (botón Máquinas de Nueva cobranza).</summary>
    public async Task<List<MaquinaDeudorDto>?> GetMaquinasDeudoresAsync()
        => await GetAsync<List<MaquinaDeudorDto>>("/api/cafe/cobranzas/maquinas-deudores");

    /// <summary>Lista de otras sucursales que comparten el mismo CUIT con el cliente dado.</summary>
    public async Task<List<SucursalMismoCuitDto>?> GetSucursalesMismoCuitAsync(int clienteId)
        => await GetAsync<List<SucursalMismoCuitDto>>($"/api/cafe/cobranzas/sucursales-mismo-cuit/{clienteId}");
    // 2026-06-06: agregado parámetro `search` para que el buscador de la pantalla pegue al servidor
    // y encuentre cobranzas viejas que quedaron afuera del corte de 200.
    public async Task<List<CobranzaListDto>?> GetCafeCobranzasAsync(int? clienteId = null, DateTime? desde = null, DateTime? hasta = null, string? search = null)
    {
        var qs = new List<string>();
        if (clienteId.HasValue) qs.Add($"clienteId={clienteId.Value}");
        if (desde.HasValue) qs.Add($"desde={desde.Value:o}");
        if (hasta.HasValue) qs.Add($"hasta={hasta.Value:o}");
        if (!string.IsNullOrWhiteSpace(search)) qs.Add($"search={Uri.EscapeDataString(search)}");
        var url = "/api/cafe/cobranzas" + (qs.Count > 0 ? "?" + string.Join("&", qs) : "");
        return await GetAsync<List<CobranzaListDto>>(url);
    }
    public async Task<CobranzaDetalleDto?> GetCafeCobranzaAsync(int id)
        => await GetAsync<CobranzaDetalleDto>($"/api/cafe/cobranzas/{id}");

    // 2026-10-06: ComodatoId = cuota de máquina financiada; ImporteUsd si la máquina es en dólares (Importe va en pesos).
    public record CrearComprobanteItemRequest(int? VentaId, decimal Importe, int? ReservaId = null,
        int? ComodatoId = null, decimal? ImporteUsd = null, bool NosLoQuedamos = false);
    /// <summary>16/12/2026: plata a favor del cliente (a cuenta + pagado de más + NC).</summary>
    public async Task<AFavorDto?> GetAFavorClienteAsync(int clienteId, int? exceptoVentaId = null)
        => await GetAsync<AFavorDto>($"/api/cafe/cobranzas/a-favor/{clienteId}" + (exceptoVentaId is > 0 ? $"?exceptoVentaId={exceptoVentaId}" : ""));
    public async Task<List<DiferenciaCobranzaDto>?> GetDiferenciasCobranzasAsync()
        => await GetAsync<List<DiferenciaCobranzaDto>>("/api/cafe/cobranzas/diferencias");
    public record CrearChequeItemRequest(string Numero, string Banco, string? Emisor, decimal Importe, DateTime? FechaCobro, DateTime? FechaVencimiento, string? Observaciones);
    public record CrearMedioItemRequest(int CajaId, decimal Importe, string? Referencia, CrearChequeItemRequest? Cheque,
        // Cobro redirigido (05/09/2026): a qué empleado se le pasa y contra qué se imputa.
        int? RedirigidoEmpleadoId = null, string? RedirigidoDestino = null,
        // 09/09/2026: o a qué PROVEEDOR, y contra qué factura suya (null = "a cuenta").
        int? RedirigidoProveedorId = null, int? RedirigidoCompraId = null,
        // 17/09/2026: el documento de su cuenta corriente ("AFIP:..." / "DEU:..."). null = a cuenta.
        string? RedirigidoDocClave = null,
        // 2026-10-06: caja "Dólares (efectivo)": USD que entraron y el dólar del día.
        decimal? ImporteUsd = null, decimal? CotizacionUsd = null,
        // 19/12/2026: si supera lo que se le debe de sueldo: "otros" o "a_cuenta".
        string? RedirigidoSobrante = null);

    // ─── 09/09/2026: AVISO IMPORTANTE PARA DEPÓSITO ───────────────────────────────────────
    public class AvisoDepDto
    {
        public int Id { get; set; }
        public string Titulo { get; set; } = "";
        public string Texto { get; set; } = "";
        public string Origen { get; set; } = "";
        public string? Numero { get; set; }
        public string? Linea { get; set; }
        public string? CreadoPor { get; set; }
        public DateTime CreatedAt { get; set; }
        public string? VistoPor { get; set; }
        public DateTime? VistoAt { get; set; }
    }

    public async Task<List<AvisoDepDto>> GetAvisosDepositoPendientesAsync()
        => await GetAsync<List<AvisoDepDto>>("/api/whatsapp/twilio/avisos-deposito/pendientes") ?? new();

    // 2026-11-06: cartel URGENTE de publicación que MeLi pasó sola a envío gratis (guardián me1).
    public class EnvioGratisAvisoDto
    {
        public int Id { get; set; }
        public string MeliItemId { get; set; } = "";
        public string? Sku { get; set; }
        public string? Titulo { get; set; }
        public DateTime DetectedAt { get; set; }
        public string? Texto { get; set; }
        public decimal? PrecioAntes { get; set; }
        public decimal? PrecioAhora { get; set; }
    }
    public class EnvioGratisPendienteDto
    {
        public int Total { get; set; }
        public EnvioGratisAvisoDto? Aviso { get; set; }
    }
    public async Task<EnvioGratisPendienteDto?> GetEnvioGratisPendienteAsync()
        => await GetAsync<EnvioGratisPendienteDto>("/api/meli/envio-gratis/pendiente");
    public async Task MarcarEnvioGratisVistoAsync(int id, string? quien)
        => await PostAsync<object>($"/api/meli/envio-gratis/{id}/visto?quien={Uri.EscapeDataString(quien ?? "")}", new { });

    public async Task<AvisoDepDto?> GetAvisoDepositoAsync(int id)
        => await GetAsync<AvisoDepDto>($"/api/whatsapp/twilio/avisos-deposito/{id}");

    public async Task<AvisoDepDto?> MarcarAvisoDepositoVistoAsync(int id, string? quien)
        => await PostAsync<AvisoDepDto>($"/api/whatsapp/twilio/avisos-deposito/{id}/visto", new { quien });

    /// <summary>El botón de la oficina: les suena y les tapa la pantalla.</summary>
    public async Task<AvisoDepDto?> MandarAvisoDepositoAsync(string? numero, string? linea, string texto)
        => await PostAsync<AvisoDepDto>("/api/whatsapp/twilio/avisos-deposito", new { numero, linea, texto });

    public async Task<List<AvisoDepDto>> GetUltimosAvisosDepositoAsync(string? numero, string? linea, int limite = 5)
        => await GetAsync<List<AvisoDepDto>>($"/api/whatsapp/twilio/avisos-deposito/ultimos?numero={Uri.EscapeDataString(numero ?? "")}&linea={Uri.EscapeDataString(linea ?? "")}&limite={limite}") ?? new();

    /// <summary>A quién se le puede redirigir una cobranza (empleados activos).</summary>
    public async Task<List<CafeDestinatarioDto>?> GetCafeDestinatariosAsync()
        => await GetAsync<List<CafeDestinatarioDto>>("/api/cafe/cobranzas/destinatarios");

    // 09/09/2026: proveedores habilitados a recibir cobros redirigidos, y sus facturas impagas.
    public async Task<List<CafeProveedorRedirDto>> GetCafeProveedoresRedirigidoAsync()
        => await GetAsync<List<CafeProveedorRedirDto>>("/api/cafe/cobranzas/destinatarios-proveedores") ?? new();

    public async Task<List<CafeFacturaProvDto>> GetCafeFacturasPendientesProveedorAsync(int proveedorId)
        => await GetAsync<List<CafeFacturaProvDto>>($"/api/cafe/cobranzas/proveedor/{proveedorId}/facturas-pendientes") ?? new();
    public record CrearCobranzaResultDto(int Id, string Numero);

    // 2026-06-06: clienteId nullable para permitir cobrar "ventas ocasionales" (sin cliente
    // del catálogo). En ese caso el backend exige al menos un comprobante con VentaId.
    public async Task<CrearCobranzaResultDto?> CrearCafeCobranzaAsync(
        int? clienteId, decimal retenciones, string? operador, string? observaciones,
        List<CrearComprobanteItemRequest> comprobantes, List<CrearMedioItemRequest> medios, int? rediPendienteId = null,
        string? fecha = null)   // 2026-09-30: "yyyy-MM-dd" si el cobro fue otro día; null = hoy
    {
        // 16/12/2026: primero pide el aviso; si el servidor cree que ya está cargado NO la crea y pregunta.
        Task<CrearCobranzaRespuesta?> Mandar(bool pideAviso) => PostAsync<CrearCobranzaRespuesta>("/api/cafe/cobranzas",
            new { clienteId, retenciones, operador, observaciones, comprobantes, medios, rediPendienteId, fecha, pideAviso });
        var r = await Mandar(true);
        if (r?.Aviso is not null)
        {
            if (!await _avisos.ConfirmarCobroAsync(r.Aviso)) throw new AvisoCanceladoException("No se guardó la cobranza.");
            r = await Mandar(false);
        }
        return r is null || r.Id <= 0 ? null : new CrearCobranzaResultDto(r.Id, r.Numero);
    }

    private class CrearCobranzaRespuesta
    {
        public int Id { get; set; }
        public string Numero { get; set; } = "";
        public AvisoRepetidoService.AvisoCobro? Aviso { get; set; }
    }

    /// <summary>16/12/2026: el mismo aviso para las cobranzas que nacen de un cheque. true = seguir.</summary>
    private async Task<bool> SeguirConChequeAsync(AsociarECheqRequest req)
    {
        try
        {
            var r = await PostAsync<CrearCobranzaRespuesta>("/api/cafe/cobranzas/revisar-repetido",
                new { req.ClienteId, Total = req.Comprobantes.Sum(c => c.Importe), req.Comprobantes });
            return r?.Aviso is null || await _avisos.ConfirmarCobroAsync(r.Aviso);
        }
        catch { return true; }
    }
    // 2026-08-24: mandarle al cliente el recibo del pago + como le queda la cuenta.
    public record EnviarReciboResultDto(bool EmailOk, string? EmailError, bool WhatsappOk, string? WhatsappError);

    // 14/09/2026: desde el chat el recibo va al número del chat y por la línea del chat, no al de la ficha.
    public async Task<EnviarReciboResultDto?> EnviarReciboCobranzaAsync(int cobranzaId, bool email, bool whatsapp,
        string? whatsappDestino = null, string? lineaPhoneId = null)
        => await PostAsync<EnviarReciboResultDto>($"/api/cafe/cobranzas/{cobranzaId}/enviar",
            new { email, whatsapp, whatsappDestino, lineaPhoneId });

    // 14/09/2026: cobranza desde el chat de WhatsApp — la foto del pago queda adjunta.
    public record CajaChatDto(int Id, string Nombre, string Tipo);

    /// <summary>Efectivo y la de paso del redirigido, sin saldos (lo pide también el celular con la huella).</summary>
    public async Task<List<CajaChatDto>> GetCajasChatAsync()
        => await GetAsync<List<CajaChatDto>>("/api/cafe/cobranzas/cajas-chat") ?? new();

    public async Task<CobranzaAdjuntoDto?> AdjuntarCobranzaDesdeWhatsappAsync(int cobranzaId, string mediaUrl, string tipo)
        => await PostAsync<CobranzaAdjuntoDto>($"/api/cafe/cobranzas/{cobranzaId}/adjuntos/desde-whatsapp", new { mediaUrl, tipo });

    public async Task<bool> AnularCafeCobranzaAsync(int id)
    {
        var r = await PostAsync<object>($"/api/cafe/cobranzas/{id}/anular", new { });
        return r is not null;
    }

    // 2026-06-25: Adjuntos de cobranza (comprobante de retencion, transferencia, etc.)
    public record CobranzaAdjuntoDto(int Id, int CobranzaId, string Tipo, string NombreOriginal,
        string? MimeType, long Tamano, DateTime CreatedAt);

    public async Task<List<CobranzaAdjuntoDto>?> GetCobranzaAdjuntosAsync(int cobranzaId)
        => await GetAsync<List<CobranzaAdjuntoDto>>($"/api/cafe/cobranzas/{cobranzaId}/adjuntos");

    /// <summary>Sube un archivo adjunto. Devuelve el DTO del adjunto creado o null si falla.</summary>
    public async Task<CobranzaAdjuntoDto?> SubirCobranzaAdjuntoAsync(int cobranzaId, string tipo,
        Stream stream, string fileName, string? mimeType)
    {
        await SetAuthHeaderAsync();
        using var content = new MultipartFormDataContent();
        var streamContent = new StreamContent(stream);
        if (!string.IsNullOrEmpty(mimeType))
            streamContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(mimeType);
        content.Add(streamContent, "file", string.IsNullOrEmpty(fileName) ? "archivo" : fileName);
        content.Add(new StringContent(tipo), "tipo");
        var resp = await _http.PostAsync($"/api/cafe/cobranzas/{cobranzaId}/adjuntos", content);
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadFromJsonAsync<CobranzaAdjuntoDto>();
    }

    /// <summary>URL absoluta para descargar el adjunto (la cookie httpOnly viaja sola).</summary>
    public string BuildCobranzaAdjuntoDownloadUrl(int adjuntoId)
        => $"/api/cafe/cobranzas/adjuntos/{adjuntoId}/download";

    public async Task<bool> BorrarCobranzaAdjuntoAsync(int adjuntoId)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.DeleteAsync($"/api/cafe/cobranzas/adjuntos/{adjuntoId}");
        return resp.IsSuccessStatusCode;
    }

    /// <summary>Re-imputa una cobranza VIGENTE: reemplaza la lista de comprobantes (VentaId + Importe)
    /// manteniendo el mismo total. NO toca medios de cobro ni cheques. Devuelve (ok, error).</summary>
    /// <summary>Re-imputa una cobranza vigente. 2026-08-18: retenciones opcional — si viene, corrige
    /// el monto de retenciones de la cobranza (no mueve plata de cajas).</summary>
    public async Task<(bool ok, string? error)> EditarImputacionesCafeCobranzaAsync(int id, List<CrearComprobanteItemRequest> comprobantes, decimal? retenciones = null)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PutAsJsonAsync($"/api/cafe/cobranzas/{id}/imputaciones", new { comprobantes, retenciones });
        if (resp.IsSuccessStatusCode) return (true, null);
        var body = await resp.Content.ReadAsStringAsync();
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var e)) return (false, e.GetString());
        }
        catch { }
        return (false, "Error al editar imputaciones");
    }
    /// <summary>Eliminacion fisica de una cobranza ANULADA. Requiere la clave del usuario.
    /// Devuelve null en caso de error (clave incorrecta o cobranza no anulada).</summary>
    public async Task<(bool ok, string? error)> EliminarCafeCobranzaAsync(int id, string password)
    {
        try
        {
            using var msg = new HttpRequestMessage(HttpMethod.Delete, $"/api/cafe/cobranzas/{id}")
            {
                Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { password }), System.Text.Encoding.UTF8, "application/json")
            };
            var resp = await _http.SendAsync(msg);
            if (resp.IsSuccessStatusCode) return (true, null);
            var body = await resp.Content.ReadAsStringAsync();
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("error", out var e)) return (false, e.GetString());
            }
            catch { }
            return (false, "Error al eliminar");
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    // ===== Sincronizacion MeLi (publicaciones extendidas) =====
    public async Task<List<PublicacionExtendidaDto>?> GetPublicacionesSincroAsync(string? q = null, string? categoria = null, string? sortBy = null)
    {
        var qs = new List<string>();
        if (!string.IsNullOrWhiteSpace(q)) qs.Add("q=" + Uri.EscapeDataString(q));
        if (!string.IsNullOrWhiteSpace(categoria)) qs.Add("categoria=" + Uri.EscapeDataString(categoria));
        if (!string.IsNullOrWhiteSpace(sortBy)) qs.Add("sortBy=" + Uri.EscapeDataString(sortBy));
        var url = "/api/cafe/sincronizacion-meli/publicaciones" + (qs.Count > 0 ? "?" + string.Join("&", qs) : "");
        return await GetAsync<List<PublicacionExtendidaDto>>(url);
    }

    public async Task<(SyncConfigDto? config, string? error)> ActualizarSyncConfigAsync(string meliItemId, UpdateSyncConfigRequest req)
    {
        try
        {
            var resp = await _http.PutAsJsonAsync($"/api/cafe/sincronizacion-meli/{meliItemId}/config", req);
            if (resp.IsSuccessStatusCode) return (await resp.Content.ReadFromJsonAsync<SyncConfigDto>(), null);
            string err = "Error";
            try { using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                  if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err; }
            catch { }
            return (null, err);
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    // ── 2026-06-12: precios mayoristas (PxQ) + límites por compra ──
    public record MayoristaTierDto(int MinQty, decimal Amount);
    public record MayoristaInfoDto(List<MayoristaTierDto> Tiers, int? MinPorCompra, int? MaxPorCompra,
        decimal PrecioStandard, string? StandardPriceId, bool EsAlimentos = false);

    public async Task<(MayoristaInfoDto? info, string? error)> GetMayoristaAsync(string meliItemId)
    {
        try
        {
            var resp = await _http.GetAsync($"/api/meli/items/{meliItemId}/mayorista");
            if (resp.IsSuccessStatusCode) return (await resp.Content.ReadFromJsonAsync<MayoristaInfoDto>(), null);
            return (null, await LeerErrorMayoristaAsync(resp));
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    public async Task<(MayoristaInfoDto? info, string? error)> SaveMayoristaAsync(string meliItemId,
        List<MayoristaTierDto> tiers, int? minPorCompra, int? maxPorCompra)
    {
        try
        {
            var resp = await _http.PutAsJsonAsync($"/api/meli/items/{meliItemId}/mayorista",
                new { Tiers = tiers, MinPorCompra = minPorCompra, MaxPorCompra = maxPorCompra });
            if (resp.IsSuccessStatusCode) return (await resp.Content.ReadFromJsonAsync<MayoristaInfoDto>(), null);
            return (null, await LeerErrorMayoristaAsync(resp));
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    private static async Task<string> LeerErrorMayoristaAsync(HttpResponseMessage resp)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            if (doc.RootElement.TryGetProperty("error", out var e)) return e.GetString() ?? "Error";
        }
        catch { }
        return $"Error {(int)resp.StatusCode}";
    }

    public record StockFullResp(int? StockFull);

    /// <summary>2026-06-12: stock en bodega Full MeLi de los productos linkeados a la MLA (informativo).</summary>
    public async Task<int?> GetStockFullAsync(string meliItemId)
    {
        try
        {
            var r = await _http.GetFromJsonAsync<StockFullResp>($"/api/meli/items/{meliItemId}/stock-full");
            return r?.StockFull;
        }
        catch { return null; }
    }

    public async Task<(UpdatePrecioResultDto? result, string? error)> PushPrecioAMeliAsync(string meliItemId, decimal precio, decimal? gananciaObjetivoPct = null)
    {
        try
        {
            var body = new { precio, gananciaObjetivoPct };
            var resp = await _http.PutAsJsonAsync($"/api/cafe/sincronizacion-meli/{meliItemId}/precio", body);
            if (resp.IsSuccessStatusCode) return (await resp.Content.ReadFromJsonAsync<UpdatePrecioResultDto>(), null);
            string err = "Error";
            try { using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                  if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err; }
            catch { }
            return (null, err);
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    // ===== 2026-07-13: Objetivo de ganancia por publicación + vista previa =====
    public record SyncPrecioPreviewItem(
        int Id, string MeliItemId, string? Sku, string? Title, string Modalidad,
        decimal PrecioActual, decimal PisoSugerido, decimal? ObjetivoPct,
        decimal? PrecioObjetivo, decimal PrecioFinal, bool Cambia, string? Nota);

    public record SetObjetivoResult(decimal? ObjetivoPct, bool SyncPrecio, decimal? PrecioNuevo, string? PushError);

    /// <summary>Vista previa (no aplica): qué precio quedaría en cada publicación con su objetivo, respetando el piso.</summary>
    public async Task<(List<SyncPrecioPreviewItem>? items, string? error)> SyncPrecioPreviewAsync(List<int> itemIds)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync("/api/cafe/sincronizacion-meli/sync-precio-preview", new { itemIds });
            if (resp.IsSuccessStatusCode) return (await resp.Content.ReadFromJsonAsync<List<SyncPrecioPreviewItem>>(), null);
            string err = "Error";
            try { using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                  if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err; }
            catch { }
            return (null, err);
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    /// <summary>Guarda (o limpia con null) el objetivo de ganancia de una publicación. Si aplicar=true, además
    /// deja el precio sincronizado y pushea el precio nuevo a MeLi al toque.</summary>
    public async Task<(SetObjetivoResult? result, string? error)> SetObjetivoGananciaAsync(string meliItemId, decimal? gananciaObjetivoPct, bool aplicar = true, string? redondeo = null)
    {
        try
        {
            var resp = await _http.PutAsJsonAsync($"/api/cafe/sincronizacion-meli/{meliItemId}/objetivo",
                new { gananciaObjetivoPct, aplicar, redondeo });
            if (resp.IsSuccessStatusCode) return (await resp.Content.ReadFromJsonAsync<SetObjetivoResult>(), null);
            string err = "Error";
            try { using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                  if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err; }
            catch { }
            return (null, err);
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    // ===== Tesoreria Cafe: Bancos (catalogo) =====
    public async Task<List<CafeBancoDto>?> GetBancosAsync(bool incluirInactivos = false)
        => await GetAsync<List<CafeBancoDto>>($"/api/cafe/bancos?incluirInactivos={(incluirInactivos ? "true" : "false")}");

    public async Task<(CafeBancoDto? banco, string? error)> CrearBancoAsync(CreateBancoRequest req)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync("/api/cafe/bancos", req);
            if (resp.IsSuccessStatusCode)
                return (await resp.Content.ReadFromJsonAsync<CafeBancoDto>(), null);
            string err = "Error";
            try { using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                  if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err; }
            catch { }
            return (null, err);
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    public async Task<(CafeBancoDto? banco, string? error)> ActualizarBancoAsync(int id, UpdateBancoRequest req)
    {
        try
        {
            var resp = await _http.PutAsJsonAsync($"/api/cafe/bancos/{id}", req);
            if (resp.IsSuccessStatusCode)
                return (await resp.Content.ReadFromJsonAsync<CafeBancoDto>(), null);
            string err = "Error";
            try { using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                  if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err; }
            catch { }
            return (null, err);
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    public async Task<(bool ok, string? error)> EliminarBancoAsync(int id)
    {
        try
        {
            var resp = await _http.DeleteAsync($"/api/cafe/bancos/{id}");
            if (resp.IsSuccessStatusCode) return (true, null);
            string err = "Error";
            try { using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                  if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err; }
            catch { }
            return (false, err);
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    // ===== Rotulos Cafe: Transportes (catalogo) =====
    public async Task<List<CafeTransporteDto>?> GetTransportesAsync(bool incluirInactivos = false)
        => await GetAsync<List<CafeTransporteDto>>($"/api/cafe/transportes?incluirInactivos={(incluirInactivos ? "true" : "false")}");

    public async Task<(CafeTransporteDto? item, string? error)> CrearTransporteAsync(UpsertTransporteRequest req)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync("/api/cafe/transportes", req);
            if (resp.IsSuccessStatusCode)
                return (await resp.Content.ReadFromJsonAsync<CafeTransporteDto>(), null);
            string err = "Error";
            try { using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                  if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err; }
            catch { }
            return (null, err);
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    public async Task<(CafeTransporteDto? item, string? error)> ActualizarTransporteAsync(int id, UpsertTransporteRequest req)
    {
        try
        {
            var resp = await _http.PutAsJsonAsync($"/api/cafe/transportes/{id}", req);
            if (resp.IsSuccessStatusCode)
                return (await resp.Content.ReadFromJsonAsync<CafeTransporteDto>(), null);
            string err = "Error";
            try { using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                  if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err; }
            catch { }
            return (null, err);
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    public async Task<(bool ok, string? error)> EliminarTransporteAsync(int id)
    {
        try
        {
            var resp = await _http.DeleteAsync($"/api/cafe/transportes/{id}");
            if (resp.IsSuccessStatusCode) return (true, null);
            string err = "Error";
            try { using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                  if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err; }
            catch { }
            return (false, err);
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    // ===== Rotulos Cafe: Remitentes (catalogo) =====
    public async Task<List<CafeRemitenteDto>?> GetRemitentesAsync(bool incluirInactivos = false)
        => await GetAsync<List<CafeRemitenteDto>>($"/api/cafe/remitentes?incluirInactivos={(incluirInactivos ? "true" : "false")}");

    public async Task<(CafeRemitenteDto? item, string? error)> CrearRemitenteAsync(UpsertRemitenteRequest req)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync("/api/cafe/remitentes", req);
            if (resp.IsSuccessStatusCode)
                return (await resp.Content.ReadFromJsonAsync<CafeRemitenteDto>(), null);
            string err = "Error";
            try { using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                  if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err; }
            catch { }
            return (null, err);
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    public async Task<(CafeRemitenteDto? item, string? error)> ActualizarRemitenteAsync(int id, UpsertRemitenteRequest req)
    {
        try
        {
            var resp = await _http.PutAsJsonAsync($"/api/cafe/remitentes/{id}", req);
            if (resp.IsSuccessStatusCode)
                return (await resp.Content.ReadFromJsonAsync<CafeRemitenteDto>(), null);
            string err = "Error";
            try { using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                  if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err; }
            catch { }
            return (null, err);
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    public async Task<(bool ok, string? error)> EliminarRemitenteAsync(int id)
    {
        try
        {
            var resp = await _http.DeleteAsync($"/api/cafe/remitentes/{id}");
            if (resp.IsSuccessStatusCode) return (true, null);
            string err = "Error";
            try { using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                  if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err; }
            catch { }
            return (false, err);
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    // ===== Rotulos Cafe: URL del PDF del rotulo =====
    public string BuildRotuloUrl(int ventaId, string formato) =>
        $"/api/cafe/rotulo/{ventaId}?formato={Uri.EscapeDataString(formato)}";

    // ===== 2026-08-13: Etiquetas de envio de MercadoLibre (PDF oficial de MeLi, listo para imprimir) =====
    // formato: "termica" (Zebra .txt) | "termica-pdf" | "a4-1" | "a4-3". ids = numeros de envio (ShippingId).
    public string BuildEtiquetaMeliUrl(IEnumerable<long> shipmentIds, string formato) =>
        $"/api/meli/shipments/label?ids={string.Join(",", shipmentIds)}&formato={Uri.EscapeDataString(formato)}";

    // ===== 2026-06-15: PIN por operador =====
    /// <summary>Valida el PIN del operador. Devuelve (ok, mensajeError).</summary>
    public async Task<(bool ok, string? error)> ValidarOperadorPinAsync(string nombre, string pin)
    {
        try
        {
            await SetAuthHeaderAsync();
            var resp = await _http.PostAsJsonAsync("/api/operadores/pin/validar", new { Nombre = nombre, Pin = pin });
            if (resp.IsSuccessStatusCode) return (true, null);
            string msg = "PIN incorrecto";
            try
            {
                var body = await resp.Content.ReadAsStringAsync();
                using var doc = System.Text.Json.JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("error", out var e)) msg = e.GetString() ?? msg;
            }
            catch { }
            return (false, msg);
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    /// <summary>El operador cambia su propio PIN — pide el actual + el nuevo.</summary>
    public async Task<(bool ok, string? error)> CambiarOperadorPinAsync(string nombre, string pinActual, string pinNuevo)
    {
        try
        {
            await SetAuthHeaderAsync();
            var resp = await _http.PostAsJsonAsync("/api/operadores/pin/cambiar",
                new { Nombre = nombre, PinActual = pinActual, PinNuevo = pinNuevo });
            if (resp.IsSuccessStatusCode) return (true, null);
            string msg = "No se pudo cambiar";
            try
            {
                var body = await resp.Content.ReadAsStringAsync();
                using var doc = System.Text.Json.JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("error", out var e)) msg = e.GetString() ?? msg;
            }
            catch { }
            return (false, msg);
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public record OperadorPinInfoDto(string Nombre, bool TienePin, DateTime? UpdatedAt, string? UpdatedBy);

    public async Task<List<OperadorPinInfoDto>?> GetOperadoresPinListaAsync()
        => await GetAsync<List<OperadorPinInfoDto>>("/api/operadores/admin/lista");

    public async Task<(bool ok, string? error)> ResetOperadorPinAsync(string nombre, string pinNuevo)
    {
        try
        {
            await SetAuthHeaderAsync();
            var resp = await _http.PostAsJsonAsync("/api/operadores/admin/reset",
                new { Nombre = nombre, PinNuevo = pinNuevo });
            if (resp.IsSuccessStatusCode) return (true, null);
            string msg = "No se pudo resetear";
            try
            {
                var body = await resp.Content.ReadAsStringAsync();
                using var doc = System.Text.Json.JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("error", out var e)) msg = e.GetString() ?? msg;
            }
            catch { }
            return (false, msg);
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    // ===== 2026-06-15: Reportes de stock para reposición y ranking =====
    public record ReposicionRow(
        int ProductoId, string? Sku, string Nombre, string? Marca, string? OemCodigo, string? Categoria,
        int StockActual, int? StockMinimo,
        decimal Entradas, decimal Salidas, decimal Ajustes, decimal Neto,
        int VendidoUnidades, decimal FacturadoTotal,
        int SugeridoReponer);
    public record ReposicionResult(int Total, List<ReposicionRow> Filas);

    public record RankingRow(
        int ProductoId, string? Sku, string Nombre, string? Marca, string? OemCodigo, string? Categoria,
        int StockActual,
        int VendidoUnidades, decimal FacturadoTotal, decimal MargenTotal,
        int ClientesUnicos, int CantidadVentas);
    public record RankingResult(int Total, List<RankingRow> Filas);

    private static string BuildReporteQuery(DateTime? desde, DateTime? hasta, int? marcaId, string? marcaTexto,
        int? oemId, string? oemCodigo, string? sku, string? categoria, int? clienteId, string? tiposMov)
    {
        var qs = new List<string>();
        if (desde.HasValue) qs.Add($"desde={Uri.EscapeDataString(desde.Value.ToString("o"))}");
        if (hasta.HasValue) qs.Add($"hasta={Uri.EscapeDataString(hasta.Value.ToString("o"))}");
        if (marcaId.HasValue) qs.Add($"marcaId={marcaId}");
        if (!string.IsNullOrWhiteSpace(marcaTexto)) qs.Add($"marcaTexto={Uri.EscapeDataString(marcaTexto)}");
        if (oemId.HasValue) qs.Add($"oemId={oemId}");
        if (!string.IsNullOrWhiteSpace(oemCodigo)) qs.Add($"oemCodigo={Uri.EscapeDataString(oemCodigo)}");
        if (!string.IsNullOrWhiteSpace(sku)) qs.Add($"sku={Uri.EscapeDataString(sku)}");
        if (!string.IsNullOrWhiteSpace(categoria)) qs.Add($"categoria={Uri.EscapeDataString(categoria)}");
        if (clienteId.HasValue) qs.Add($"clienteId={clienteId}");
        if (!string.IsNullOrWhiteSpace(tiposMov)) qs.Add($"tiposMov={Uri.EscapeDataString(tiposMov)}");
        return qs.Count > 0 ? "?" + string.Join("&", qs) : "";
    }

    public async Task<ReposicionResult?> GetReposicionAsync(DateTime? desde = null, DateTime? hasta = null,
        int? marcaId = null, string? marcaTexto = null, int? oemId = null, string? oemCodigo = null,
        string? sku = null, string? categoria = null, int? clienteId = null, string? tiposMov = null)
    {
        var qs = BuildReporteQuery(desde, hasta, marcaId, marcaTexto, oemId, oemCodigo, sku, categoria, clienteId, tiposMov);
        return await GetAsync<ReposicionResult>("/api/stock/reportes/reposicion" + qs);
    }

    public async Task<RankingResult?> GetRankingAsync(DateTime? desde = null, DateTime? hasta = null,
        int? marcaId = null, string? marcaTexto = null, int? oemId = null, string? oemCodigo = null,
        string? sku = null, string? categoria = null, int? clienteId = null,
        string? orderBy = "unidades", int top = 50)
    {
        var qs = BuildReporteQuery(desde, hasta, marcaId, marcaTexto, oemId, oemCodigo, sku, categoria, clienteId, null);
        var sep = string.IsNullOrEmpty(qs) ? "?" : "&";
        qs += $"{sep}orderBy={Uri.EscapeDataString(orderBy ?? "unidades")}&top={top}";
        return await GetAsync<RankingResult>("/api/stock/reportes/ranking" + qs);
    }

    // ===== 2026-07-09: Valor de mi stock a costo =====
    public record ValuacionMarcaRow(int? MarcaId, string Marca, bool Cuenta, int Productos, decimal Valor);
    public record ValuacionExcluidoRow(int ProductoId, string? Sku, string Nombre, string? Marca, decimal Valor);
    public record ValuacionResult(
        decimal TotalContado, decimal TotalContadoConIva, int ProductosContados, int MarcasContadas,
        decimal TotalNoContado,
        List<ValuacionMarcaRow> Marcas,
        List<ValuacionMarcaRow> MarcasExcluidas,
        decimal ValorCafe, int ProductosCafe,
        List<ValuacionExcluidoRow> ProductosExcluidos);
    public record ValuacionProdRow(int Id, string? Sku, string Nombre, int Stock, decimal Costo, decimal Valor, bool Excluido);

    public async Task<ValuacionResult?> GetValuacionAsync()
        => await GetAsync<ValuacionResult>("/api/stock/valuacion");

    public async Task<List<ValuacionProdRow>?> GetValuacionProductosAsync(int? marcaId)
        => await GetAsync<List<ValuacionProdRow>>("/api/stock/valuacion/productos" + (marcaId.HasValue ? $"?marcaId={marcaId.Value}" : ""));

    public async Task<bool> SetMarcaValuacionAsync(int marcaId, bool cuenta)
    {
        var r = await PutAsync<object>($"/api/stock/valuacion/marca/{marcaId}", new { cuenta });
        return r is not null;
    }

    public async Task<bool> SetProductoValuacionAsync(int productoId, bool excluir)
    {
        var r = await PutAsync<object>($"/api/stock/valuacion/producto/{productoId}", new { excluir });
        return r is not null;
    }

    // ===== 2026-06-05: Validar clave para operador protegido (OSMAR) =====
    /// <summary>Devuelve true si la clave coincide con la de eliminar ventas (la misma se usa
    /// para activar OSMAR como operador). Si la clave es invalida o no esta configurada, false.</summary>
    public async Task<bool> ValidateProtectedOperatorAsync(string password)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync("/api/cafe/ventas/operador-protegido/validar",
                new { Password = password });
            return resp.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    // ===== 2026-06-05: Catalogo de Servicios (envio, mano de obra, etc) =====
    public async Task<List<CafeServicioDto>?> GetCafeServiciosAsync(bool incluirInactivos = false)
        => await GetAsync<List<CafeServicioDto>>($"/api/cafe/servicios?incluirInactivos={(incluirInactivos ? "true" : "false")}");

    public async Task<(CafeServicioDto? servicio, string? error)> CrearCafeServicioAsync(CafeServicioUpsertRequest req)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync("/api/cafe/servicios", req);
            if (resp.IsSuccessStatusCode)
                return (await resp.Content.ReadFromJsonAsync<CafeServicioDto>(), null);
            string err = "Error";
            try { using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                  if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err; }
            catch { }
            return (null, err);
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    public async Task<(CafeServicioDto? servicio, string? error)> UpdateCafeServicioAsync(int id, CafeServicioUpsertRequest req)
    {
        try
        {
            var resp = await _http.PutAsJsonAsync($"/api/cafe/servicios/{id}", req);
            if (resp.IsSuccessStatusCode)
                return (await resp.Content.ReadFromJsonAsync<CafeServicioDto>(), null);
            string err = "Error";
            try { using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                  if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err; }
            catch { }
            return (null, err);
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    public async Task<(bool ok, string? error)> EliminarCafeServicioAsync(int id)
    {
        try
        {
            var resp = await _http.DeleteAsync($"/api/cafe/servicios/{id}");
            if (resp.IsSuccessStatusCode) return (true, null);
            string err = "Error";
            try { using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                  if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err; }
            catch { }
            return (false, err);
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    // ===== 2026-08-18: avisos de WhatsApp con la pantalla cerrada (Web Push) =====
    public record WaPushClaveDto(string Clave, int Telefonos);
    public async Task<WaPushClaveDto?> GetWaPushClaveAsync()
        => await GetAsync<WaPushClaveDto>("/api/wa-push/clave-publica");
    public async Task<bool> WaPushSuscribirAsync(string endpoint, string? nombre)
        => await PostAsync<object>("/api/wa-push/suscribir", new { endpoint, nombre }) is not null;
    public async Task<bool> WaPushBajaAsync(string endpoint)
        => await PostAsync<object>("/api/wa-push/baja", new { endpoint, nombre = (string?)null }) is not null;

    // ===== Tesoreria Cafe: Cheques =====
    /// <summary>2026-08-18: crea la cobranza usando un cheque que YA esta en cartera (no crea uno nuevo)
    /// y la imputa a los comprobantes elegidos. Devuelve (numero de cobranza, error).</summary>
    public async Task<(string? numero, string? error)> CrearCobranzaDesdeChequeAsync(int chequeId, AsociarECheqRequest req)
    {
        if (!await SeguirConChequeAsync(req)) return (null, "No se guardó la cobranza.");
        try
        {
            var resp = await _http.PostAsJsonAsync($"/api/cafe/cheques/{chequeId}/cobranza", req);
            if (resp.IsSuccessStatusCode)
            {
                using var ok = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                return (ok.RootElement.TryGetProperty("numero", out var n) ? n.GetString() : null, null);
            }
            string err = "No se pudo crear la cobranza";
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err;
            }
            catch { }
            return (null, err);
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    // ===== Cheques: vista unificada (2026-09-10) =====
    /// <summary>Trae los cheques de las DOS tablas (cartera + banco) en una sola lista, filtrados
    /// por la vista (solapa) pedida. vista: EN_MANO | EN_BANCO | USADOS | RECHAZADOS | A_PAGAR.</summary>
    public async Task<ChequesUnificadoResponse?> GetChequesUnificadoAsync(string vista, string? q = null)
    {
        var url = $"/api/cafe/cheques-unificado?vista={Uri.EscapeDataString(vista)}";
        if (!string.IsNullOrWhiteSpace(q)) url += $"&q={Uri.EscapeDataString(q)}";
        return await GetAsync<ChequesUnificadoResponse>(url);
    }

    /// <summary>Trae un cheque del listado del banco a la cartera del sistema, sin imputarlo a
    /// ningun cliente. Hace falta para poder depositarlo, cobrarlo por ventanilla o endosarlo.
    /// Devuelve el id del cheque de cartera.</summary>
    public async Task<(int? chequeId, string? error)> TraerChequeACarteraAsync(int echeqId)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync($"/api/cafe/cheques-unificado/traer-a-cartera/{echeqId}", new { });
            var body = await resp.Content.ReadAsStringAsync();
            using var doc = System.Text.Json.JsonDocument.Parse(body);
            if (resp.IsSuccessStatusCode)
                return (doc.RootElement.TryGetProperty("chequeId", out var id) ? id.GetInt32() : null, null);
            return (null, doc.RootElement.TryGetProperty("error", out var e) ? e.GetString() : "No se pudo traer el cheque");
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    /// <summary>Une el cheque de cartera con su gemelo del banco (es el mismo papel cargado dos veces).</summary>
    public async Task<(bool ok, string? error)> UnirChequeDuplicadoAsync(int chequeCarteraId, int chequeBancoId)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync("/api/cafe/cheques-unificado/unir",
                new { chequeCarteraId, chequeBancoId });
            if (resp.IsSuccessStatusCode) return (true, null);
            string err = "No se pudieron unir";
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err;
            }
            catch { }
            return (false, err);
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public async Task<List<CafeChequeDto>?> GetCafeChequesAsync(string? estado = null)
        => await GetAsync<List<CafeChequeDto>>("/api/cafe/cheques" + (string.IsNullOrWhiteSpace(estado) ? "" : $"?estado={Uri.EscapeDataString(estado)}"));
    /// <summary>Alta manual de cheque (papel) que entra a cartera. Devuelve (cheque, error).
    /// El error se llena cuando el backend responde con un duplicado (409) o validación (400).</summary>
    public async Task<(CafeChequeDto? cheque, string? error)> CrearChequeAsync(CreateChequeRequest req)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync("/api/cafe/cheques", req);
            if (resp.IsSuccessStatusCode)
            {
                var ch = await resp.Content.ReadFromJsonAsync<CafeChequeDto>();
                return (ch, null);
            }
            string err = "Error";
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err;
            }
            catch { }
            return (null, err);
        }
        catch (Exception ex) { return (null, ex.Message); }
    }
    public async Task<bool> DepositarChequeAsync(int id, string? observaciones = null, int? cajaDestinoId = null)
    {
        var r = await PostAsync<object>($"/api/cafe/cheques/{id}/depositar", new { observaciones, cajaDestinoId });
        return r is not null;
    }
    /// <summary>2026-08-18: paso 1 del circuito en dos pasos — lo mandé al banco, falta que se acredite.</summary>
    public async Task<bool> MandarChequeAlBancoAsync(int id, string? observaciones = null)
    {
        var r = await PostAsync<object>($"/api/cafe/cheques/{id}/mandar-al-banco", new { observaciones });
        return r is not null;
    }
    /// <summary>2026-08-18: paso 2 — el banco lo acreditó.</summary>
    public async Task<bool> AcreditarChequeAsync(int id, string? observaciones = null)
    {
        var r = await PostAsync<object>($"/api/cafe/cheques/{id}/acreditar", new { observaciones });
        return r is not null;
    }
    public async Task<bool> CobrarChequeVentanillaAsync(int id, string? observaciones = null)
    {
        var r = await PostAsync<object>($"/api/cafe/cheques/{id}/cobrar-ventanilla", new { observaciones });
        return r is not null;
    }
    public async Task<bool> RechazarChequeAsync(int id, string? observaciones = null)
    {
        var r = await PostAsync<object>($"/api/cafe/cheques/{id}/rechazar", new { observaciones });
        return r is not null;
    }

    // ===== Estado de cuenta del cliente =====
    public async Task<EstadoCuentaDto?> GetEstadoCuentaClienteAsync(int clienteId)
        => await GetAsync<EstadoCuentaDto>($"/api/cafe/clientes/{clienteId}/estado-cuenta");

    /// <summary>URL para descargar el PDF del recibo de una cobranza.</summary>
    public string GetCobranzaPdfUrl(int cobranzaId) => $"/api/cafe/cobranzas/{cobranzaId}/pdf";

    /// <summary>Saldos pendientes de cobro por cada venta (para mostrar en el listado de ventas).</summary>
    public async Task<List<VentaSaldoDto>?> GetVentasSaldosAsync(DateTime? from = null, DateTime? to = null)
    {
        var qs = new List<string>();
        if (from.HasValue) qs.Add($"from={from.Value:o}");
        if (to.HasValue) qs.Add($"to={to.Value:o}");
        var url = "/api/cafe/ventas/saldos" + (qs.Count > 0 ? "?" + string.Join("&", qs) : "");
        return await GetAsync<List<VentaSaldoDto>>(url);
    }

    // ===== Tesoreria Cafe: Pagos a proveedores =====
    /// <summary>17/09/2026: lo que se le puede pagar (facturas de AFIP y cotizaciones de su cuenta corriente).</summary>
    public async Task<PendientesProveedorDto?> GetPendientesProveedorAsync(int proveedorId)
        => await GetAsync<PendientesProveedorDto>($"/api/cafe/pagos-proveedor/pendientes/{proveedorId}");
    public async Task<List<PagoListDto>?> GetCafePagosProveedorAsync(int? proveedorId = null, DateTime? desde = null, DateTime? hasta = null)
    {
        var qs = new List<string>();
        if (proveedorId.HasValue) qs.Add($"proveedorId={proveedorId.Value}");
        if (desde.HasValue) qs.Add($"desde={desde.Value:o}");
        if (hasta.HasValue) qs.Add($"hasta={hasta.Value:o}");
        var url = "/api/cafe/pagos-proveedor" + (qs.Count > 0 ? "?" + string.Join("&", qs) : "");
        return await GetAsync<List<PagoListDto>>(url);
    }
    /// <summary>ChequeBancoId (20/10/2026): se paga con un e-cheq PROPIO.</summary>
    public record CrearMedioPagoRequest(int CajaId, decimal Importe, string? Referencia, int? ChequeExistenteId, int? ChequeBancoId = null);
    /// <summary>20/10/2026: e-cheq que le firmamos al proveedor y todavía no se usaron en un pago.</summary>
    public record EcheqPropioDto(int Id, string Numero, DateTime? FechaPago, decimal Importe, string Estado, string? Beneficiario);
    public async Task<List<EcheqPropioDto>> GetEcheqsPropiosAsync(int proveedorId)
        => await GetAsync<List<EcheqPropioDto>>($"/api/cafe/pagos-proveedor/echeqs-propios/{proveedorId}") ?? new();
    // --- 16/11/2026: ventana Banco Galicia → ✍ Cheques emitidos (con "Asociar factura") ---
    public record ChequeEmitidoDto(int Id, string Numero, DateTime? Vence, decimal Importe, string Estado, string? A,
        int? ProveedorId, string? ProveedorNombre, bool CuentaCorriente, string? PagoNumero, string? Facturas);
    public async Task<List<ChequeEmitidoDto>?> GetChequesEmitidosAsync()
        => await GetAsync<List<ChequeEmitidoDto>>("/api/cafe/pagos-proveedor/cheques-emitidos");
    public class FacturasEmitidoDto
    {
        public int? ProveedorId { get; set; }
        public string? ProveedorNombre { get; set; }
        public bool CuentaCorriente { get; set; }
        public decimal TotalDeuda { get; set; }
        public List<CtaCteDocDto> Documentos { get; set; } = new();
    }
    public async Task<FacturasEmitidoDto?> GetFacturasParaEmitidoAsync(int chequeBancoId)
        => await GetAsync<FacturasEmitidoDto>($"/api/cafe/pagos-proveedor/cheques-emitidos/{chequeBancoId}/facturas");
    public async Task<(CrearPagoResultDto? result, string? error)> AsociarEmitidoAsync(int chequeBancoId, List<string> claves, string? operador)
    {
        await SetAuthHeaderAsync();
        var response = await _http.PostAsJsonAsync($"/api/cafe/pagos-proveedor/cheques-emitidos/{chequeBancoId}/asociar", new { claves, operador });
        if (response.IsSuccessStatusCode)
            return (await response.Content.ReadFromJsonAsync<CrearPagoResultDto>(), null);
        string error = "No se pudo asociar";
        try
        {
            var el = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
            if (el.TryGetProperty("error", out var e) && e.GetString() is string s && !string.IsNullOrWhiteSpace(s)) error = s;
        }
        catch { }
        return (null, error);
    }
    /// <summary>Clave = documento de la cuenta corriente ("AFIP:..." / "DEU:..."). Sin clave = a cuenta.</summary>
    public record CrearCompraItemRequest(int? CompraId, decimal Importe, string? Clave = null);
    public record CrearPagoResultDto(int Id, string Numero);
    public async Task<CrearPagoResultDto?> CrearCafePagoProveedorAsync(
        int proveedorId, decimal retenciones, string? operador, string? observaciones,
        List<CrearCompraItemRequest> comprobantes, List<CrearMedioPagoRequest> medios)
        => await PostAsync<CrearPagoResultDto>("/api/cafe/pagos-proveedor",
            new { proveedorId, retenciones, operador, observaciones, comprobantes, medios });
    public async Task<bool> AnularCafePagoProveedorAsync(int id)
    {
        var r = await PostAsync<object>($"/api/cafe/pagos-proveedor/{id}/anular", new { });
        return r is not null;
    }

    // ===== 17/11/2026: Pagos a proveedores PROGRAMADOS =====
    public record PagoProgramadoDto(int Id, int ProveedorId, string ProveedorNombre, DateTime Fecha, decimal Importe,
        string Medio, List<string> Claves, string? Nota, int Parte, int Partes, string Estado, int? PagoId, string? Operador,
        int? DiaMes = null, bool ImporteUltimaFactura = false, DateTime? TransferidoAt = null,
        string? Cuit = null, string? Alias = null, string? Cbu = null, string? FacturaTexto = null,
        int? BancoMovId = null, DateTime? BancoFecha = null, decimal? BancoImporte = null,
        DateTime? PagadoFecha = null, bool PagadoPorBanco = false);
    public record ProveedorBancoDto(int Id, string Nombre, string? Cuit, string? Alias, string? Cbu, decimal? UltimaFacturaImporte, string? UltimaFacturaTexto);
    public record PagoProgramadoParte(DateTime Fecha, decimal Importe);
    public async Task<List<PagoProgramadoDto>> GetPagosProgramadosAsync(DateTime? desde = null, DateTime? hasta = null, string estado = "PENDIENTE")
    {
        var url = $"/api/cafe/pagos-programados?estado={estado}";
        if (desde.HasValue) url += $"&desde={desde.Value:yyyy-MM-dd}";
        if (hasta.HasValue) url += $"&hasta={hasta.Value:yyyy-MM-dd}";
        return await GetAsync<List<PagoProgramadoDto>>(url) ?? new();
    }
    public async Task<PagoProgramadoDto?> GetPagoProgramadoAsync(int id)
        => await GetAsync<PagoProgramadoDto>($"/api/cafe/pagos-programados/{id}");
    public async Task<bool> CrearPagoProgramadoAsync(int proveedorId, string medio, List<string> claves, string? nota, List<PagoProgramadoParte> partes,
        int? diaMes = null, bool importeUltimaFactura = false, string? alias = null, string? cbu = null)
        => await PostAsync<object>("/api/cafe/pagos-programados", new { proveedorId, medio, claves, nota, partes, diaMes, importeUltimaFactura, alias, cbu }) is not null;
    public async Task<List<PagoProgramadoDto>> GetPagosProgramadosRecienPagadosAsync(int dias = 7)
        => await GetAsync<List<PagoProgramadoDto>>($"/api/cafe/pagos-programados/recien-pagados?dias={dias}") ?? new();
    public async Task<ProveedorBancoDto?> GetProveedorBancoAsync(int proveedorId)
        => await GetAsync<ProveedorBancoDto>($"/api/cafe/pagos-programados/proveedor/{proveedorId}");
    public async Task<bool> GuardarProveedorBancoAsync(int proveedorId, string? alias, string? cbu)
        => await PutAsync<object>($"/api/cafe/pagos-programados/proveedor/{proveedorId}/banco", new { alias, cbu }) is not null;
    public async Task<bool> AnularPagoProgramadoTodosAsync(int id)
        => await DeleteAsync($"/api/cafe/pagos-programados/{id}?todos=true");
    public async Task<bool> MarcarPagoProgramadoTransferidoAsync(int id, bool deshacer = false)
        => await PostAsync<object>($"/api/cafe/pagos-programados/{id}/transferido?deshacer={(deshacer ? "true" : "false")}", new { }) is not null;
    public async Task<(bool ok, string? error)> TomarPagoProgramadoDelBancoAsync(int id, int movId)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync($"/api/cafe/pagos-programados/{id}/tomar-banco", new { movId });
        if (resp.IsSuccessStatusCode) return (true, null);
        try { var err = await resp.Content.ReadFromJsonAsync<ErrorResp>(); return (false, err?.Error ?? "No se pudo"); }
        catch { return (false, "No se pudo"); }
    }
    public async Task<bool> EditarPagoProgramadoAsync(int id, DateTime fecha, decimal importe, string medio, string? nota)
        => await PutAsync<object>($"/api/cafe/pagos-programados/{id}", new { fecha, importe, medio, nota }) is not null;
    public async Task<bool> AnularPagoProgramadoAsync(int id)
        => await DeleteAsync($"/api/cafe/pagos-programados/{id}");
    public async Task<bool> MarcarPagoProgramadoPagadoAsync(int id, int pagoId)
        => await PostAsync<object>($"/api/cafe/pagos-programados/{id}/pagado", new { pagoId }) is not null;

    // ===== 17/11/2026: Impuestos y VEP (los manda la contadora; se tildan solos con el Galicia) =====
    public record ImpuestoDto(int Id, string? NroVep, string Entidad, string Concepto, string? Detalle, string? Periodo,
        decimal Importe, DateTime? Vence, string Origen, string? MailAsunto, DateTime? MailFecha, string Estado,
        DateTime? PagadoFecha, string? PagadoComo, bool TienePdf, string? Nota, bool DelBanco);
    public record ImpuestosAvisosDto(int Pendientes, decimal PendientesImporte, DateTime? ProximoVence, string? ProximoTexto,
        int VencidosSinPago, int PagadosMes, decimal PagadosMesImporte, bool SinVepsEsteMes,
        DateTime? UltimaRevision = null, string? ResultadoRevision = null, int VencenPronto = 0,
        List<VencimientoArcaDto>? Vencimientos = null, DateTime? AlmanaqueHasta = null);
    public record ImpuestosRevisionDto(int MailsLeidos, int Nuevos, int Pagados, int DelBanco, string? Error);
    public record ImpuestosSubidaDto(int Leidos, int Nuevos, int Pagados);
    public async Task<List<ImpuestoDto>> GetImpuestosAsync()
        => await GetAsync<List<ImpuestoDto>>("/api/impuestos") ?? new();
    public async Task<ImpuestosAvisosDto?> GetImpuestosAvisosAsync()
        => await GetAsync<ImpuestosAvisosDto>("/api/impuestos/avisos");
    public async Task<ImpuestosRevisionDto?> RevisarImpuestosAsync()
    {
        await SetAuthHeaderAsync();
        var resp = await _httpLong.PostAsync("/api/impuestos/revisar", null);
        await ThrowIfErrorAsync(resp);
        return await resp.Content.ReadFromJsonAsync<ImpuestosRevisionDto>();
    }
    public async Task<ImpuestosSubidaDto?> SubirVepAsync(string? nombre, string? base64, string? texto)
        => await PostAsync<ImpuestosSubidaDto>("/api/impuestos/subir", new { nombre, base64, texto });
    public async Task<bool> EditarImpuestoAsync(int id, string concepto, string entidad, decimal importe, DateTime? vence, string? nota)
        => await PutAsync<object>($"/api/impuestos/{id}", new { concepto, entidad, importe, vence, nota }) is not null;
    public async Task<bool> MarcarImpuestoPagadoAsync(int id, DateTime fecha, string como)
        => await PostAsync<object>($"/api/impuestos/{id}/pagado", new { fecha, como }) is not null;
    public async Task<bool> DesmarcarImpuestoPagadoAsync(int id)
        => await PostAsync<object>($"/api/impuestos/{id}/pendiente", new { }) is not null;
    public async Task<bool> DescartarImpuestoAsync(int id)
        => await DeleteAsync($"/api/impuestos/{id}");

    // ===== 17/09/2026: Cuenta corriente de proveedores =====
    public async Task<List<CtaCteResumenDto>> GetCtaCteProveedoresAsync()
        => await GetAsync<List<CtaCteResumenDto>>("/api/cafe/proveedores-ctacte") ?? new();
    public async Task<CtaCteCuentaDto?> GetCtaCteProveedorAsync(int proveedorId)
        => await GetAsync<CtaCteCuentaDto>($"/api/cafe/proveedores-ctacte/{proveedorId}");
    public async Task<List<CtaCteCandidatoDto>> BuscarCtaCteCandidatosAsync(string q)
        => await GetAsync<List<CtaCteCandidatoDto>>("/api/cafe/proveedores-ctacte/buscar?q=" + Uri.EscapeDataString(q)) ?? new();
    public record CtaCteIdResult(int ProveedorId, int Id);
    /// <summary>Prende la cuenta corriente (crea el proveedor desde AFIP si no existe) y deja el saldo inicial.</summary>
    public async Task<int> ActivarCtaCteProveedorAsync(int? proveedorId, string? cuit, string? nombre, DateTime? desde,
        decimal? saldoOficial, decimal? saldoNoOficial)
        => (await PostAsync<CtaCteIdResult>("/api/cafe/proveedores-ctacte/activar",
            new { proveedorId, cuit, nombre, desde, saldoOficial, saldoNoOficial }))?.ProveedorId ?? 0;
    public async Task DesactivarCtaCteProveedorAsync(int proveedorId)
        => await PostAsync<object>($"/api/cafe/proveedores-ctacte/{proveedorId}/desactivar", new { });
    public async Task SetSaldoInicialProveedorAsync(int proveedorId, decimal oficial, decimal noOficial)
        => await PostAsync<object>($"/api/cafe/proveedores-ctacte/{proveedorId}/saldo-inicial", new { oficial, noOficial });
    public async Task<int> CrearCotizacionProveedorAsync(int proveedorId, DateTime fecha, string? numero, decimal importe, string? observaciones)
        => (await PostAsync<CtaCteIdResult>($"/api/cafe/proveedores-ctacte/{proveedorId}/cotizaciones",
            new { fecha, numero, importe, observaciones }))?.Id ?? 0;
    public async Task EditarCotizacionProveedorAsync(int deudaId, DateTime fecha, string? numero, decimal importe, string? observaciones)
        => await PutAsync<object>($"/api/cafe/proveedores-ctacte/deudas/{deudaId}", new { fecha, numero, importe, observaciones });
    public async Task AnularDeudaProveedorAsync(int deudaId)
        => await PostAsync<object>($"/api/cafe/proveedores-ctacte/deudas/{deudaId}/anular", new { });
    /// <summary>Foto o PDF de la cotización (multipart, campo "archivo").</summary>
    public async Task SubirArchivoDeudaProveedorAsync(int deudaId, Stream archivo, string nombre, string contentType)
    {
        await SetAuthHeaderAsync();
        using var content = new MultipartFormDataContent();
        var sc = new StreamContent(archivo);
        if (!string.IsNullOrEmpty(contentType))
            sc.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
        content.Add(sc, "archivo", string.IsNullOrEmpty(nombre) ? "cotizacion" : nombre);
        var resp = await _http.PostAsync($"/api/cafe/proveedores-ctacte/deudas/{deudaId}/archivo", content);
        await ThrowIfErrorAsync(resp);
    }

    // ===== Pagos Movil (precargar desde el celu, confirmar en la PC) =====
    public async Task<List<EmpleadoActivoDto>?> GetPagosMovilEmpleadosActivosAsync()
        => await GetAsync<List<EmpleadoActivoDto>>("/api/pagos-movil/empleados-activos");
    public async Task<List<ProveedorConDeudaDto>?> GetPagosMovilProveedoresConDeudaAsync()
        => await GetAsync<List<ProveedorConDeudaDto>>("/api/pagos-movil/proveedores-con-deuda");
    public async Task<List<CompraPendientePagoDto>?> GetPagosMovilComprasPendientesAsync(int proveedorId)
        => await GetAsync<List<CompraPendientePagoDto>>($"/api/pagos-movil/proveedor/{proveedorId}/compras-pendientes");
    public async Task<bool> PrecargarPagoEmpleadoAsync(int empleadoId, string concepto, decimal monto, string medioPago, string? notas)
        => await PostAsync<object>("/api/pagos-movil/empleado",
            new { empleadoId, concepto, monto, medioPago, notas }) is not null;
    public async Task<bool> PrecargarPagoFacturaAsync(int proveedorId, List<PrecargarFacturaItem> comprobantes, string medioPago, string? notas)
        => await PostAsync<object>("/api/pagos-movil/factura",
            new { proveedorId, comprobantes, medioPago, notas }) is not null;
    public async Task<List<PendienteListDto>?> GetPagosMovilPendientesAsync()
        => await GetAsync<List<PendienteListDto>>("/api/pagos-movil/pendientes");
    public async Task<int?> GetPagosMovilPendientesCountAsync()
    {
        var r = await GetAsync<CountResult>("/api/pagos-movil/pendientes/count");
        return r?.Count;
    }
    public async Task<PendienteDetalleDto?> GetPagosMovilPendienteDetalleAsync(int id)
        => await GetAsync<PendienteDetalleDto>($"/api/pagos-movil/pendientes/{id}");
    public async Task<bool> ConfirmarPagoMovilAsync(int id, int? cajaId, DateTime? fechaPago)
        => await PostAsync<object>($"/api/pagos-movil/pendientes/{id}/confirmar",
            new { cajaId, fechaPago }) is not null;
    public async Task<bool> RechazarPagoMovilAsync(int id, string? motivo)
        => await PostAsync<object>($"/api/pagos-movil/pendientes/{id}/rechazar",
            new { motivo }) is not null;
    public async Task<bool> EditarPagoMovilAsync(int id, EditarPagoMovilRequest req)
        => await PutAsync<object>($"/api/pagos-movil/pendientes/{id}", req) is not null;
    // 2026-08-13: numeros autorizados a cargar pagos escribiendo "PAGO" por WhatsApp
    public async Task<List<WaAutorizadoDto>?> GetPagosWaAutorizadosAsync()
        => await GetAsync<List<WaAutorizadoDto>>("/api/pagos-movil/wa-autorizados");
    public async Task<bool> AgregarPagoWaAutorizadoAsync(string numero, string nombre)
        => await PostAsync<object>("/api/pagos-movil/wa-autorizados", new { numero, nombre }) is not null;
    public async Task<bool> BorrarPagoWaAutorizadoAsync(int id)
        => await DeleteAsync($"/api/pagos-movil/wa-autorizados/{id}");
    private record CountResult(int Count);

    // ===== Cafe: Depositos =====
    public async Task<List<CafeDepositoDto>?> GetCafeDepositosAsync(bool incluirInactivos = false)
        => await GetAsync<List<CafeDepositoDto>>($"/api/cafe/depositos?incluirInactivos={(incluirInactivos ? "true" : "false")}");
    public async Task<CafeDepositoDto?> CrearCafeDepositoAsync(string nombre, string? direccion, string? notas, int? orden)
        => await PostAsync<CafeDepositoDto>("/api/cafe/depositos", new { nombre, direccion, notas, orden });
    public async Task<CafeDepositoDto?> EditarCafeDepositoAsync(int id, string nombre, string? direccion, string? notas, int? orden, bool isActive)
        => await PutAsync<CafeDepositoDto>($"/api/cafe/depositos/{id}", new { nombre, direccion, notas, orden, isActive });
    public async Task<bool> EliminarCafeDepositoAsync(int id) => await DeleteAsync($"/api/cafe/depositos/{id}");

    // ===== Cafe: Stock masivo =====
    public async Task<List<StockProductoDto>?> GetStockEnDepositoAsync(int depositoId)
        => await GetAsync<List<StockProductoDto>>($"/api/cafe/stock-masivo/{depositoId}");
    public record LoteVencReq(decimal Cantidad, DateTime FechaVence);
    public record StockMasivoItemReq(int ProductoId, decimal StockGramos, int StockUnidades, List<LoteVencReq>? Vencimientos = null);
    /// <summary>2026-11-05: productos que ya tienen vencimientos (al cargarles stock la fecha es obligatoria).</summary>
    public async Task<List<int>?> GetProductosConVencimientoAsync() => await GetAsync<List<int>>("/api/cafe/stock-masivo/con-vencimiento");

    // 30/10/2026: planilla Excel que SUMA al stock (bajar → completar código y cantidad → subir).
    public record PlanillaLineaDto(string Codigo, string Nombre, string Categoria, decimal Antes, decimal Suma, decimal Despues, string Origen)
    {
        public string? Vence { get; init; }
    }
    public record PlanillaYaSubidaDto(DateTime Fecha, string? Usuario);
    public record PlanillaPreviewDto(int FilasLeidas, List<PlanillaLineaDto> Lineas, List<string> Errores, PlanillaYaSubidaDto? YaSubida);

    public async Task<byte[]?> BajarPlanillaStockAsync(int depositoId)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.GetAsync($"/api/cafe/stock-masivo/planilla/{depositoId}");
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadAsByteArrayAsync();
    }

    private static MultipartFormDataContent PlanillaContent(byte[] bytes, string fileName)
    {
        var content = new MultipartFormDataContent();
        var bc = new ByteArrayContent(bytes);
        bc.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        content.Add(bc, "file", fileName);
        return content;
    }

    public async Task<PlanillaPreviewDto?> PreviewPlanillaStockAsync(int depositoId, byte[] bytes, string fileName)
    {
        await SetAuthHeaderAsync();
        using var content = PlanillaContent(bytes, fileName);
        var resp = await _http.PostAsync($"/api/cafe/stock-masivo/planilla/{depositoId}/preview", content);
        await ThrowIfErrorAsync(resp);
        return await resp.Content.ReadFromJsonAsync<PlanillaPreviewDto>();
    }

    public async Task AplicarPlanillaStockAsync(int depositoId, byte[] bytes, string fileName, string? comentario, bool confirmarRepetida)
    {
        await SetAuthHeaderAsync();
        using var content = PlanillaContent(bytes, fileName);
        if (!string.IsNullOrWhiteSpace(comentario)) content.Add(new StringContent(comentario.Trim()), "comentario");
        content.Add(new StringContent(confirmarRepetida ? "true" : "false"), "confirmarRepetida");
        var resp = await _http.PostAsync($"/api/cafe/stock-masivo/planilla/{depositoId}/aplicar", content);
        await ThrowIfErrorAsync(resp);
    }
    // 02/12/2026: pantalla "Stock de café" (tolvas). Modo "sumar" (lo tostado) o "fijar" (conteo).
    public record CafeTolvaDto(int ProductoId, string Nombre, decimal Kg, DateTime? UltimoMovimiento);
    public record CafeTolvaCargaResp(decimal Kg, bool SinCambios);
    public async Task<List<CafeTolvaDto>?> GetCafeTolvasAsync()
        => await GetAsync<List<CafeTolvaDto>>("/api/cafe/stock-masivo/cafe-tolvas");
    public async Task<CafeTolvaCargaResp?> CargarCafeTolvaAsync(int productoId, decimal kg, string modo)
        => await PostAsync<CafeTolvaCargaResp>("/api/cafe/stock-masivo/cafe-tolvas/cargar", new { productoId, kg, modo });

    // 16/12/2026: bolsas de café crudo (solapa Crudo de la misma pantalla). Tipo: COMPRA | TUESTE.
    public record CafeCrudoDto(int Id, string Nombre, decimal KgBolsa, decimal Bolsas, DateTime? UltimoMovimiento, string? Tono = null,
        int? ProveedorId = null, string? Proveedor = null, List<CafeCrudoLugarDto>? Lugares = null, int Comentarios = 0, int Archivos = 0, bool Elaborado = false)
    {
        public List<CafeCrudoLugarDto> Lugares { get; init; } = Lugares ?? new();
        public decimal SinUbicar => Bolsas - Lugares.Sum(l => l.Bolsas);
    }
    public record CafeCrudoLugarDto(int Id, string Codigo, string Desglose, decimal Bolsas);
    // 30/12/2026: historial completo en kilos (ver CrudoHistorial en la API)
    public record CafeHistLinea(string Cafe, bool Elaborado, decimal Bolsas, decimal KgBolsa, decimal Kg, decimal Antes, decimal Despues, string? Detalle, decimal? Merma, decimal? MermaDe);
    public record CafeHistEvento(Guid Grupo, string Tipo, DateTime Fecha, string? Usuario, bool Deshecho, string? DeshechoPor, string? Tostadero, DateTime? Enviado, List<CafeHistLinea> Lineas, string? Quien = null, bool EnCurso = false, string? Comentario = null);
    public record CafeHistMerma(string Tostadero, decimal Kg, decimal De);
    public record CafeHistResumen(string Cafe, decimal Comprado, decimal Llego, decimal Corregido, decimal Crudo, decimal Afuera, decimal Elaborado,
        decimal Tostado, decimal Usado, decimal MermaKg, decimal MermaDe, decimal Diferencia, List<CafeHistMerma> Mermas, decimal Tostandose = 0);
    public record CafeHistDto(List<CafeHistResumen> Cafes, List<CafeHistEvento> Eventos);
    /// <summary>LugarId (Tosté): de qué estante salen, 0 = de las sin ubicar. Estante (Compré): dónde quedan, null = sin ubicar.</summary>
    public record CafeCrudoItem(int Id, decimal Bolsas, int? LugarId = null, string? Estante = null);
    public record CafeCrudoComentarioDto(int Id, string Texto, string? Usuario, DateTime Fecha);
    public record CafeCrudoArchivoDto(int Id, string Nombre, long Tamano, string? Usuario, DateTime Fecha);
    public record CafeCrudoFichaDto(List<CafeCrudoComentarioDto> Comentarios, List<CafeCrudoArchivoDto> Archivos);
    public record CafeCrudoProvDto(int Id, string Nombre);
    public const long MaxArchivoCrudo = 25 * 1024 * 1024;
    public async Task<CafeCrudoFichaDto?> GetCafeCrudoFichaAsync(int id) => await GetAsync<CafeCrudoFichaDto>($"/api/cafe/crudo/{id}/ficha");
    public async Task<List<CafeCrudoProvDto>?> GetCafeCrudoProveedoresAsync(string q, bool elaborado = false)
        => await GetAsync<List<CafeCrudoProvDto>>($"/api/cafe/crudo/proveedores?q={Uri.EscapeDataString(q)}&elaborado={(elaborado ? "true" : "false")}");
    public async Task<bool> PonerProveedorCafeCrudoAsync(int id, int? proveedorId)
        => await PutAsync<object>($"/api/cafe/crudo/{id}/proveedor", new { proveedorId }) is not null;
    public async Task<bool> MudarCafeCrudoAsync(int id, int desdeLugarId, string? estante, decimal bolsas)
        => await PostAsync<object>($"/api/cafe/crudo/{id}/mudar", new { desdeLugarId, estante, bolsas }) is not null;
    public async Task<bool> ComentarCafeCrudoAsync(int id, string texto)
        => await PostAsync<object>($"/api/cafe/crudo/{id}/comentarios", new { texto }) is not null;
    public async Task<bool> BorrarComentarioCafeCrudoAsync(int id) => await DeleteAsync($"/api/cafe/crudo/comentarios/{id}");
    public async Task<bool> BorrarArchivoCafeCrudoAsync(int id) => await DeleteAsync($"/api/cafe/crudo/archivos/{id}");
    public async Task SubirArchivoCafeCrudoAsync(int id, Microsoft.AspNetCore.Components.Forms.IBrowserFile archivo)
    {
        await SetAuthHeaderAsync();
        using var form = new MultipartFormDataContent();
        form.Add(new StreamContent(archivo.OpenReadStream(MaxArchivoCrudo)), "file", archivo.Name);
        await ThrowIfErrorAsync(await _http.PostAsync($"/api/cafe/crudo/{id}/archivos", form));
    }
    public async Task<List<CafeCrudoDto>?> GetCafeCrudosAsync()
        => await GetAsync<List<CafeCrudoDto>>("/api/cafe/crudo");
    public async Task<CafeHistDto?> GetCafeCrudoRecorridoAsync()
        => await GetAsync<CafeHistDto>("/api/cafe/crudo/recorrido");
    public async Task<bool> CrearCafeCrudoAsync(string nombre, decimal kgBolsa, string tono, bool elaborado = false)
        => await PostAsync<object>("/api/cafe/crudo", new { nombre, kgBolsa, tono, elaborado }) is not null;
    public async Task<bool> EditarCafeCrudoAsync(int id, string nombre, decimal kgBolsa, decimal? bolsas, string tono)
        => await PutAsync<object>($"/api/cafe/crudo/{id}", new { nombre, kgBolsa, bolsas, tono }) is not null;
    public async Task<bool> QuitarCafeCrudoAsync(int id) => await DeleteAsync($"/api/cafe/crudo/{id}");
    public record CafeCrudoGrupo(Guid Grupo);
    /// <summary>Devuelve el grupo de la carga (sirve para deshacerla) o null si no se guardó.</summary>
    public async Task<Guid?> MoverCafeCrudoAsync(string tipo, List<CafeCrudoItem> items, int? proveedorId = null, decimal? kgTostados = null)
        => (await PostAsync<CafeCrudoGrupo>("/api/cafe/crudo/mover", new { tipo, items, proveedorId, kgTostados }))?.Grupo;
    /// <summary>Bolsas elaboradas iguales: cuántas, de cuántos kilos y a qué estante (null = sin ubicar).</summary>
    /// <summary>31/12/2026: tostándose acá (Kg = crudo que se puso).</summary>
    public record CafeTostadaCafe(string Nombre, string? Tono, decimal Bolsas, decimal Kg);
    public record CafeTostadaDto(int Id, Guid Grupo, string Quien, DateTime Fecha, List<CafeTostadaCafe> Cafes);
    public async Task<List<CafeTostadaDto>?> GetCafeTostadasAsync() => await GetAsync<List<CafeTostadaDto>>("/api/cafe/crudo/tostadas");
    public async Task<Guid?> TostarCafeCrudoAsync(string quien, List<CafeCrudoItem> items)
        => (await PostAsync<CafeCrudoGrupo>("/api/cafe/crudo/tostadas", new { quien, items }))?.Grupo;
    /// <summary>kg null = no lo pesaron.</summary>
    public async Task<bool> TerminarCafeTostadaAsync(int id, List<CafeCrudoLinea>? lineas, string? comentario) => await PostAsync<object>($"/api/cafe/crudo/tostadas/{id}/termine", new { lineas, comentario }) is not null;
    public async Task<bool> OrdenarCafeCrudoAsync(List<int> ids) => await PostAsync<object>("/api/cafe/crudo/orden", new { ids }) is not null;

    public record CafeCrudoLinea(decimal Bolsas, decimal KgBolsa, string? Estante);
    /// <summary>Bolsas de crudo que están en otro tostadero (Pendientes = las que no volvieron).</summary>
    public record CafeCrudoEnvioDto(int Id, string Crudo, decimal Pendientes, decimal Bolsas, decimal KgBolsa, string Proveedor, Guid Grupo, DateTime Fecha);
    public async Task<List<CafeCrudoEnvioDto>?> GetCafeCrudoEnviosAsync() => await GetAsync<List<CafeCrudoEnvioDto>>("/api/cafe/crudo/envios");
    public async Task<Guid?> VolvioCafeCrudoAsync(int envioId, decimal mandadas, List<CafeCrudoLinea> lineas, string? comentario)
        => (await PostAsync<CafeCrudoGrupo>($"/api/cafe/crudo/envios/{envioId}/vuelta", new { mandadas, lineas, comentario }))?.Grupo;
    /// <summary>Café que ya está elaborado. bajanCrudo: bolsas que se descuentan de ese crudo (null = ninguna).</summary>
    public async Task<Guid?> CargarElaboradoAsync(int? crudoId, string? nombre, List<CafeCrudoLinea> lineas, decimal? bajanCrudo, int? lugarId, int? proveedorId)
        => (await PostAsync<CafeCrudoGrupo>("/api/cafe/crudo/elaborado", new { crudoId, nombre, lineas, bajanCrudo, lugarId, proveedorId }))?.Grupo;
    public async Task<bool> DeshacerCafeCrudoAsync(Guid grupo)
        => await PostAsync<object>($"/api/cafe/crudo/deshacer/{grupo}", new { }) is not null;

    public async Task<bool> ActualizarStockMasivoAsync(int depositoId, List<StockMasivoItemReq> items, string? comentario = null)
    {
        var r = await PostAsync<object>("/api/cafe/stock-masivo", new { depositoId, items, comentario });
        return r is not null;
    }

    // ===== MeLi Shipments (Mapeo Flex) =====
    public async Task<List<MeliShipmentDto>?> GetMeliFlexShipmentsAsync(string mode = "today", string? internalStatus = null, bool excludeDelivered = false)
    {
        var qs = new List<string> { $"mode={Uri.EscapeDataString(mode)}" };
        if (!string.IsNullOrWhiteSpace(internalStatus)) qs.Add($"internalStatus={Uri.EscapeDataString(internalStatus)}");
        if (excludeDelivered) qs.Add("excludeDelivered=true");
        return await GetAsync<List<MeliShipmentDto>>("/api/meli/shipments/flex?" + string.Join("&", qs));
    }

    // Fuerza el refresco de estados de entrega en MeLi (botón "Actualizar entregas"). Devuelve cuántos cambiaron.
    public async Task<int> RefreshPendingShipmentsAsync()
    {
        var r = await PostAsync<CountResultDto>("/api/meli/shipments/refresh-pending", new { });
        return r?.Count ?? 0;
    }

    // Contador "X entregados hoy" (Flex confirmados por MeLi hoy). Devuelve 0 si falla.
    public async Task<int> GetFlexDeliveredTodayCountAsync()
    {
        var r = await GetAsync<CountResultDto>("/api/meli/shipments/flex/delivered-today");
        return r?.Count ?? 0;
    }
    public async Task<MeliShipmentSyncResultDto?> SyncMeliFlexShipmentsAsync(int days = 7, int maxOrders = 200)
        => await PostAsync<MeliShipmentSyncResultDto>("/api/meli/shipments/sync-flex", new { days, maxOrders });

    // 2026-07-17: boton "Traer telefono ahora" — fuerza a preguntarle a MeLi el telefono de un envio.
    public async Task<TraerTelefonoResultDto?> TraerTelefonoAsync(long meliShipmentId)
        => await PostAsync<TraerTelefonoResultDto>($"/api/meli/shipments/traer-telefono/{meliShipmentId}", new { });

    // ===== 2026-07-17: Base propia de clientes de MercadoLibre (Telefonos) =====
    public async Task<MeliClientesListDto?> GetMeliClientesAsync(string? search, bool soloConTelefono, int page = 1, int pageSize = 50)
    {
        var qs = new List<string> { $"page={page}", $"pageSize={pageSize}" };
        if (!string.IsNullOrWhiteSpace(search)) qs.Add($"search={Uri.EscapeDataString(search)}");
        if (soloConTelefono) qs.Add("soloConTelefono=true");
        return await GetAsync<MeliClientesListDto>("/api/meli/clientes?" + string.Join("&", qs));
    }

    public async Task<List<MeliClienteCompraDto>?> GetMeliClienteComprasAsync(int id)
        => await GetAsync<List<MeliClienteCompraDto>>($"/api/meli/clientes/{id}/compras");

    public async Task<MeliClientesSyncResultDto?> SyncMeliClientesAsync()
        => await PostAsync<MeliClientesSyncResultDto>("/api/meli/clientes/sync", new { });

    public async Task<(byte[]? bytes, string? error)> DownloadMeliClientesExcelAsync(string? search, bool soloConTelefono)
    {
        var qs = new List<string>();
        if (!string.IsNullOrWhiteSpace(search)) qs.Add($"search={Uri.EscapeDataString(search)}");
        if (soloConTelefono) qs.Add("soloConTelefono=true");
        var url = "/api/meli/clientes/export-excel" + (qs.Count > 0 ? "?" + string.Join("&", qs) : "");
        await SetAuthHeaderAsync();
        var resp = await _http.GetAsync(url);
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return (null, "Sesión expirada"); }
        if (resp.IsSuccessStatusCode) return (await resp.Content.ReadAsByteArrayAsync(), null);
        return (null, $"Error {(int)resp.StatusCode}");
    }

    // ===== MeLi ME1 (envios manuales del vendedor) =====
    public async Task<List<MeliMe1ShipmentDto>?> GetMeliMe1ShipmentsAsync(string filter = "todos", int take = 500)
        => await GetAsync<List<MeliMe1ShipmentDto>>($"/api/meli/me1/shipments?filter={Uri.EscapeDataString(filter)}&take={take}");

    public async Task<MeliMe1SyncResultDto?> SyncMeliMe1ShipmentsAsync(int days = 30, int maxOrders = 300)
        => await PostAsync<MeliMe1SyncResultDto>("/api/meli/me1/sync", new { days, maxOrders });

    /// <summary>2026-06-17: asigna (o desasigna con null) un repartidor a un envio ME1.</summary>
    public async Task<bool> AsignarRepartidorMe1Async(int shipmentId, int? repartidorId)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.PostAsJsonAsync($"/api/meli/me1/shipments/{shipmentId}/asignar-repartidor",
            new { repartidorId });
        return resp.IsSuccessStatusCode;
    }

    /// <summary>2026-06-08: importa un envío puntual por número de ORDEN MeLi.
    /// Útil cuando el sync masivo no la trae por filtros.</summary>
    public async Task<(bool ok, string mensaje)> ImportMeliMe1ByOrderIdAsync(string orderId)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync("/api/meli/me1/import-by-order", new { orderId });
            var bodyTxt = await resp.Content.ReadAsStringAsync();
            using var doc = System.Text.Json.JsonDocument.Parse(bodyTxt);
            var root = doc.RootElement;
            if (resp.IsSuccessStatusCode)
            {
                var msg = root.TryGetProperty("mensaje", out var m) ? m.GetString() : "OK";
                return (true, msg ?? "Importado");
            }
            else
            {
                var err = root.TryGetProperty("error", out var e) ? e.GetString() : "Error desconocido";
                return (false, err ?? "Error");
            }
        }
        catch (Exception ex) { return (false, $"Error de conexión: {ex.Message}"); }
    }

    // ===== 2026-11-18: "¿Sale hoy?" al imprimir etiquetas ME1 =====
    public record Me1SinSalidaDto(long ShipmentId, string? Nombre, string? Localidad, string? Productos);
    public record Me1DiaSalidaResult(int Avisados, int Programados, List<string>? Errores);

    /// <summary>De los envíos impresos, los ME1 que todavía no salieron y no tienen día de salida.</summary>
    public async Task<List<Me1SinSalidaDto>> GetMe1SinDiaSalidaAsync(IEnumerable<long> shipmentIds)
    {
        try { return await GetAsync<List<Me1SinSalidaDto>>($"/api/meli/me1/sin-dia-salida?ids={string.Join(",", shipmentIds)}") ?? new(); }
        catch { return new(); }
    }

    /// <summary>Guarda el día en que salen; si es hoy, el backend avisa "En camino" a MeLi.</summary>
    public async Task<(Me1DiaSalidaResult? res, string? error)> SetMe1DiaSalidaAsync(List<long> shipmentIds, DateTime fecha)
    {
        try { return (await PostAsync<Me1DiaSalidaResult>("/api/meli/me1/dia-salida", new { shipmentIds, fecha = fecha.ToString("yyyy-MM-dd") }), null); }
        catch (Exception ex) { return (null, ex.Message); }
    }

    public async Task<(bool ok, string? error)> SetMeliMe1ShipmentStatusAsync(int id, string status, string? substatus, string? trackingNumber = null, string? trackingUrl = null, string? comment = null)
    {
        try
        {
            var r = await PostAsync<object>($"/api/meli/me1/shipments/{id}/status", new { status, substatus, trackingNumber, trackingUrl, comment });
            return (r is not null, null);
        }
        catch (HttpRequestException ex) { return (false, ex.Message); }
        catch (Exception ex) { return (false, ex.Message); }
    }

    /// <summary>
    /// Cambia el estado de un envio ME1 usando el MeliShipmentId (long). Si no esta en la base local,
    /// el backend lo sincroniza desde MeLi antes de cambiar el estado.
    /// </summary>
    public async Task<(bool ok, string? error)> SetMeliMe1ShipmentStatusByMeliIdAsync(long meliShipmentId, string status, string? substatus, string? trackingNumber = null, string? trackingUrl = null, string? comment = null)
    {
        try
        {
            var r = await PostAsync<object>($"/api/meli/me1/by-meli-id/{meliShipmentId}/status", new { status, substatus, trackingNumber, trackingUrl, comment });
            return (r is not null, null);
        }
        catch (HttpRequestException ex) { return (false, ex.Message); }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public async Task<bool> UpdateMeliShipmentInternalStatusAsync(int id, string internalStatus, string? notes = null)
    {
        var r = await PutAsync<object>($"/api/meli/shipments/{id}/internal-status", new { internalStatus, notes });
        return r is not null;
    }

    public async Task<StartPointDto?> GetMapeoStartPointAsync()
        => await GetAsync<StartPointDto>("/api/meli/shipments/start-point");

    public async Task<bool> SetMapeoStartPointAsync(string? address, decimal? lat, decimal? lng)
    {
        var r = await PutAsync<object>("/api/meli/shipments/start-point", new { address, lat, lng });
        return r is not null;
    }

    public async Task<List<GeocodeResultDto>?> GeocodeAsync(string query)
        => await GetAsync<List<GeocodeResultDto>>($"/api/meli/shipments/geocode?q={Uri.EscapeDataString(query)}");

    public async Task<PublicBaseUrlDto?> GetMapeoPublicBaseUrlAsync()
        => await GetAsync<PublicBaseUrlDto>("/api/meli/shipments/public-base-url");
    public async Task<bool> SetMapeoPublicBaseUrlAsync(string? url)
    {
        var r = await PutAsync<object>("/api/meli/shipments/public-base-url", new { url });
        return r is not null;
    }

    // ===== Mapeo: Drivers =====
    public async Task<List<MapeoDriverDto>?> GetMapeoDriversAsync()
        => await GetAsync<List<MapeoDriverDto>>("/api/mapeo/drivers");

    /// <summary>2026-09-17: "Por dónde van" — dónde está cada repartidor y por dónde fue ese día.
    /// Solo devuelve a los que tienen el seguimiento prendido en Administración → Repartidores.</summary>
    public async Task<List<UbicacionChoferDto>?> GetUbicacionesChoferesAsync(string dia)
        => await GetAsync<List<UbicacionChoferDto>>($"/api/mapeo/ubicaciones?dia={dia}");
    public async Task<MapeoDriverDto?> CreateMapeoDriverAsync(string nombre, string? telefono, string? color, int? cafeRepartidorId = null)
        => await PostAsync<MapeoDriverDto>("/api/mapeo/drivers", new { nombre, telefono, color, cafeRepartidorId });
    public async Task<MapeoDriverDto?> UpdateMapeoDriverAsync(int id, string? nombre, string? telefono, string? color, bool? isActive, int? cafeRepartidorId = null)
        => await PutAsync<MapeoDriverDto>($"/api/mapeo/drivers/{id}", new { nombre, telefono, color, isActive, cafeRepartidorId });
    // Paso 2: paradas del Mapeo (solo-lectura) para el teléfono del repartidor.
    public async Task<List<MisPedidosMapeoDto>?> GetMisPedidosMapeoAsync(string tokenRepartidor)
        => await GetAsync<List<MisPedidosMapeoDto>>($"/api/cafe/repartidor-public/mis-pedidos/{Uri.EscapeDataString(tokenRepartidor)}/mapeo");

    public async Task<bool> DeleteMapeoDriverAsync(int id)
        => await DeleteAsync($"/api/mapeo/drivers/{id}");
    public async Task<string?> GenerateMapeoDriverShareTokenAsync(int id, bool regenerate = false)
    {
        var r = await PostAsync<TokenResponse>($"/api/mapeo/drivers/{id}/share-token?regenerate={regenerate.ToString().ToLower()}", new { });
        return r?.Token;
    }
    private class TokenResponse { public string? Token { get; set; } }

    // Descargar / Compartir ruta: trae el listado de la ruta como texto plano (para pegar en WhatsApp).
    // El día del reparto viaja DENTRO de `query` (la pantalla del mapa lo arma con "fecha=aaaa-mm-dd"),
    // así el Excel/PDF y el texto de WhatsApp salen siempre del mismo día que estás mirando.
    public async Task<string?> GetMapeoRutaTextoAsync(string query)
    {
        await SetAuthHeaderAsync();
        var resp = await _http.GetAsync($"/api/mapeo/stops/export?format=text&{query}");
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadAsStringAsync();
    }

    // ===== Mapeo: Favoritos =====
    public async Task<List<MapeoFavoritoDto>?> GetMapeoFavoritosAsync(string? q = null)
        => await GetAsync<List<MapeoFavoritoDto>>("/api/mapeo/favoritos" + (string.IsNullOrWhiteSpace(q) ? "" : $"?q={Uri.EscapeDataString(q)}"));
    public async Task<MapeoFavoritoDto?> CreateMapeoFavoritoAsync(MapeoFavoritoDto f)
        => await PostAsync<MapeoFavoritoDto>("/api/mapeo/favoritos", new {
            alias = f.Alias, direccion = f.Direccion, latitude = f.Latitude, longitude = f.Longitude,
            contactName = f.ContactName, telefono = f.Telefono, notas = f.Notas
        });
    public async Task<MapeoFavoritoDto?> UpdateMapeoFavoritoAsync(int id, MapeoFavoritoDto f)
        => await PutAsync<MapeoFavoritoDto>($"/api/mapeo/favoritos/{id}", new {
            alias = f.Alias, direccion = f.Direccion, latitude = f.Latitude, longitude = f.Longitude,
            contactName = f.ContactName, telefono = f.Telefono, notas = f.Notas, isActive = f.IsActive
        });
    public async Task<bool> DeleteMapeoFavoritoAsync(int id)
        => await DeleteAsync($"/api/mapeo/favoritos/{id}");

    // ===== Mapeo: Snapshots (historial de rutas) =====
    public async Task<List<MapeoSnapshotListItemDto>?> GetMapeoSnapshotsAsync(int days = 30)
        => await GetAsync<List<MapeoSnapshotListItemDto>>($"/api/mapeo/snapshots?days={days}");
    public async Task<object?> CreateMapeoSnapshotAsync(string? notes = null)
        => await PostAsync<object>("/api/mapeo/snapshots", new { notes });
    public async Task<bool> DeleteMapeoSnapshotAsync(int id)
        => await DeleteAsync($"/api/mapeo/snapshots/{id}");
    public async Task<object?> GetMapeoSnapshotDetailAsync(int id)
        => await GetAsync<object>($"/api/mapeo/snapshots/{id}");

    // ===== Mapeo: Stops (paradas a repartir) =====
    // 2026-09-03: el mapa dejó de ser uno solo ("ahora"). Cada parada tiene su día de reparto, así
    // que todos estos métodos aceptan `fecha` al final. Si no se manda (null) el server usa HOY,
    // que es exactamente como se portaban antes: las pantallas que no eligen día (MapeoMovil, el
    // mapa flotante, el mini-mapa del Dashboard) siguen funcionando igual sin tocarlas.
    private static string FechaQs(DateTime? fecha, string sep = "&")
        => fecha.HasValue ? $"{sep}fecha={fecha.Value:yyyy-MM-dd}" : "";

    public async Task<List<MapeoStopDto>?> GetMapeoStopsAsync(int? driverId = null, string? internalStatus = null, DateTime? fecha = null)
    {
        var qs = new List<string>();
        if (driverId.HasValue) qs.Add($"driverId={driverId.Value}");
        if (!string.IsNullOrWhiteSpace(internalStatus)) qs.Add($"internalStatus={Uri.EscapeDataString(internalStatus)}");
        if (fecha.HasValue) qs.Add($"fecha={fecha.Value:yyyy-MM-dd}");
        var url = "/api/mapeo/stops" + (qs.Count > 0 ? "?" + string.Join("&", qs) : "");
        return await GetAsync<List<MapeoStopDto>>(url);
    }
    public async Task<MapeoStopDto?> CreateMapeoStopAsync(string origin, string? originRefId, string? alias,
        string direccion, decimal lat, decimal lng, string? contact, string? tel, string? notas, DateTime? fecha = null)
        => await PostAsync<MapeoStopDto>("/api/mapeo/stops", new {
            origin, originRefId, alias, direccion, latitude = lat, longitude = lng,
            contactName = contact, telefono = tel, notas, fecha
        });
    // Update / Delete / vehicle-slot / reorder / poner-en-puesto / ubicación / asignar-cliente y
    // armar-ruta-guiada NO llevan fecha: trabajan sobre paradas por Id, y cada parada ya sabe de
    // qué día es. El día sale de la parada, no del pedido.
    public async Task<MapeoStopDto?> UpdateMapeoStopAsync(int id, object req)
        => await PutAsync<MapeoStopDto>($"/api/mapeo/stops/{id}", req);
    public async Task<bool> DeleteMapeoStopAsync(int id)
        => await DeleteAsync($"/api/mapeo/stops/{id}");
    // Vacía un DÍA entero de paradas (el que se le pase; null = hoy).
    public async Task<bool> ClearMapeoStopsAsync(DateTime? fecha = null)
        => await DeleteAsync("/api/mapeo/stops" + FechaQs(fecha, "?"));
    // Importar Flex por período (hoy / mañana / atrasados / todos). 2026-09-03: la ventanita que
    // usaba esto se sacó del mapa (tenía una lista desplegable y el usuario las odia). El caso
    // normal lo cubren los tres botones "Traer" de acá abajo; se dejan estos dos por si algún día
    // hace falta volver a traer los ATRASADOS, que los botones nuevos no miran.
    public async Task<object?> ImportFlexAsStopsAsync(string mode = "today", DateTime? fecha = null)
        => await PostAsync<object>($"/api/mapeo/stops/import-flex?mode={Uri.EscapeDataString(mode)}{FechaQs(fecha)}", new { });
    public async Task<ImportFlexPreviewDto?> ImportFlexPreviewAsync(string mode = "today", DateTime? fecha = null)
        => await GetAsync<ImportFlexPreviewDto>($"/api/mapeo/stops/import-flex-preview?mode={Uri.EscapeDataString(mode)}{FechaQs(fecha)}");

    // ===== Mapeo: los tres botones de "Traer" (2026-09-03) =====
    // En vez de ir a buscar las cosas a cada pantalla, el mapa las trae de un toque PARA EL DÍA en
    // el que estás parado. Los tres POST son idempotentes: llamarlos de nuevo no duplica nada.

    /// <summary>Cuántos hay para traer de cada cosa, sin traer nada (alimenta el número del botón).</summary>
    public async Task<MapeoTraerEstadoDto?> GetMapeoTraerEstadoAsync(DateTime? fecha = null)
        => await GetAsync<MapeoTraerEstadoDto>("/api/mapeo/stops/traer/estado" + FechaQs(fecha, "?"));
    /// <summary>23/12/2026: qué hay para traer, con las ventas y alquileres uno por uno (ventana "Traer al mapa").</summary>
    public async Task<MapeoTraerListaDto?> GetMapeoTraerListaAsync(DateTime? fecha = null)
        => await GetAsync<MapeoTraerListaDto>("/api/mapeo/stops/traer/lista" + FechaQs(fecha, "?"));
    /// <summary>23/12/2026: armado automático del mapa de mañana (solo Flex).</summary>
    public async Task<MapeoAutoArmarDto?> GetMapeoAutoArmarAsync()
        => await GetAsync<MapeoAutoArmarDto>("/api/mapeo/stops/auto-armar/estado");
    public async Task<MapeoAutoArmarDto?> SetMapeoAutoArmarAsync(bool activo)
        => await PostAsync<MapeoAutoArmarDto>("/api/mapeo/stops/auto-armar/config", new { activo });
    /// <summary>Trae al mapa del día solo lo tildado.</summary>
    public async Task<MapeoTraerResult?> TraerElegidosAlMapaAsync(bool flex, bool atrasados, bool me1,
        List<int> ventas, List<int> alquileres, List<int> retiros, DateTime? fecha = null)
        => await PostAsync<MapeoTraerResult>("/api/mapeo/stops/traer/elegidos" + FechaQs(fecha, "?"), new { flex, atrasados, me1, ventas, alquileres, retiros });
    /// <summary>2026-09-24: todo lo que falta entregar (ventas + alquileres) con su estado, para el botón "Pendientes".</summary>
    public async Task<MapeoPendientesResp?> GetMapeoPendientesAsync(DateTime? fecha = null)
        => await GetAsync<MapeoPendientesResp>("/api/mapeo/stops/pendientes" + FechaQs(fecha, "?"));
    /// <summary>Suma al mapa del día las ventas y alquileres tildados en "Pendientes".</summary>
    public async Task<MapeoTraerResult?> SumarPendientesAlMapaAsync(List<int> ventas, List<int> alquileres, DateTime? fecha = null)
        => await PostAsync<MapeoTraerResult>("/api/mapeo/stops/pendientes/sumar" + FechaQs(fecha, "?"), new { ventas, alquileres });

    /// <summary>20/11/2026: lo que va entrando (Flex, ME1, ventas, alquileres) para la isla del Mapeo.</summary>
    public async Task<MapeoNovedadesResp?> GetMapeoNovedadesAsync(DateTime? fecha = null, string? buscar = null)
    {
        var url = "/api/mapeo/stops/novedades" + FechaQs(fecha, "?");
        if (!string.IsNullOrWhiteSpace(buscar)) url += (url.Contains('?') ? "&" : "?") + "q=" + Uri.EscapeDataString(buscar.Trim());
        return await GetAsync<MapeoNovedadesResp>(url);
    }
    public async Task<MapeoTraerResult?> TraerNovedadesAlMapaAsync(List<long> envios, List<int> ventas, List<int> alquileres, DateTime? fecha = null)
        => await PostAsync<MapeoTraerResult>("/api/mapeo/stops/novedades/traer" + FechaQs(fecha, "?"), new { envios, ventas, alquileres });

    public async Task<object?> AssignBulkStopsAsync(List<int> stopIds, int? driverId)
        => await PostAsync<object>("/api/mapeo/stops/assign-bulk", new { stopIds, driverId });

    // Reordena la ruta: manda los IDs de paradas en el orden deseado (arrastrar / flechitas).
    public async Task<object?> ReorderMapeoStopsAsync(List<int> stopIds)
        => await PostAsync<object>("/api/mapeo/stops/reorder", new { stopIds });

    // "Poner acá": mete la parada en el puesto pedido y renumera toda la zona en un solo guardado (server).
    public async Task<object?> PonerEnPuestoMapeoAsync(int id, int puesto)
        => await PostAsync<object>($"/api/mapeo/stops/{id}/poner-en-puesto", new { puesto });

    // "Armar ruta guiada": fija primera y última (y opcional algunas del medio) y ordena el resto con Google.
    public async Task<ArmarRutaGuiadaResult?> ArmarRutaGuiadaAsync(int primeraId, int ultimaId, List<FijaMedioDto>? fijasMedio = null)
        => await PostAsync<ArmarRutaGuiadaResult>("/api/mapeo/stops/armar-ruta-guiada",
            new { primeraId, ultimaId, fijasMedio });

    // Vincula una parada suelta con un cliente del sistema (opcionalmente le guarda la ubicación en su ficha).
    public async Task<AsignarClienteStopResult?> AsignarClienteAMapeoStopAsync(int id, int clienteId, bool guardarUbicacion)
        => await PostAsync<AsignarClienteStopResult>($"/api/mapeo/stops/{id}/asignar-cliente",
            new { clienteId, guardarUbicacion });

    // Fija la ubicación de una parada (elegida en el buscador del mapa) y la guarda en el cliente.
    public async Task<MapeoStopDto?> SetMapeoStopUbicacionAsync(int id, double lat, double lng, string? direccion, bool guardarEnCliente = true)
        => await PostAsync<MapeoStopDto>($"/api/mapeo/stops/{id}/ubicacion", new { lat, lng, direccion, guardarEnCliente });

    public async Task<object?> AutoAssignStopsAsync(bool reassignAll = false, DateTime? fecha = null)
        => await PostAsync<object>($"/api/mapeo/stops/auto-assign?reassignAll={reassignAll.ToString().ToLower()}{FechaQs(fecha)}", new { });

    public async Task<object?> OptimizeStopsOrderAsync(int? driverId = null, int? vehicleSlot = null, bool all = false, DateTime? fecha = null)
    {
        var qs = new List<string>();
        if (all) qs.Add("all=true");
        else
        {
            if (driverId.HasValue && driverId.Value > 0) qs.Add($"driverId={driverId.Value}");
            if (vehicleSlot.HasValue && vehicleSlot.Value > 0) qs.Add($"vehicleSlot={vehicleSlot.Value}");
        }
        if (fecha.HasValue) qs.Add($"fecha={fecha.Value:yyyy-MM-dd}");
        var url = "/api/mapeo/stops/optimize-order" + (qs.Count > 0 ? "?" + string.Join("&", qs) : "");
        return await PostAsync<object>(url, new { });
    }

    // refresh=true: ignora el recorrido guardado en el servidor y se lo vuelve a preguntar a Google
    // (cuesta plata). Solo cuando el usuario pide expresamente refrescar.
    public async Task<List<RutaOverviewDto>?> GetRoutesOverviewAsync(bool single = false, bool refresh = false, DateTime? fecha = null)
        => await GetAsync<List<RutaOverviewDto>>($"/api/mapeo/stops/routes-overview?single={(single ? "true" : "false")}&refresh={(refresh ? "true" : "false")}{FechaQs(fecha)}");

    public async Task<List<RutaAhorroDto>?> GetRoutesSavingsAsync(DateTime? fecha = null)
        => await GetAsync<List<RutaAhorroDto>>("/api/mapeo/stops/routes-savings" + FechaQs(fecha, "?"));

    public async Task<object?> AssignVehicleSlotAsync(int stopId, int? slot)
        => await PutAsync<object>($"/api/mapeo/stops/{stopId}/vehicle-slot", new { slot });

    public async Task<object?> ClearVehicleAssignmentsAsync(DateTime? fecha = null)
        => await PostAsync<object>("/api/mapeo/stops/clear-vehicle-assignments" + FechaQs(fecha, "?"), new { });

    public async Task<object?> AssignDriverToSlotAsync(int slot, int? driverId, DateTime? fecha = null)
        => await PostAsync<object>("/api/mapeo/stops/assign-driver-to-slot", new { slot, driverId, fecha });

    // ===== MeLi Questions =====
    public async Task<MeliQuestionsUnreadDto?> GetMeliQuestionsUnreadCountAsync()
        => await GetAsync<MeliQuestionsUnreadDto>("/api/meli/questions/unread-count");

    public async Task<List<MeliQuestionDto>?> GetMeliQuestionsAsync(string status = "UNANSWERED")
        => await GetAsync<List<MeliQuestionDto>>($"/api/meli/questions?status={status}");

    public async Task<List<MeliQuestionPrevDto>?> GetMeliQuestionsByBuyerAsync(long fromUserId, int excludeId)
        => await GetAsync<List<MeliQuestionPrevDto>>($"/api/meli/questions/by-buyer/{fromUserId}?excludeId={excludeId}");

    public async Task<MeliQuestionDetailDto?> GetMeliQuestionDetailAsync(int id)
        => await GetAsync<MeliQuestionDetailDto>($"/api/meli/questions/{id}/detail");

    public async Task<bool> AnswerMeliQuestionAsync(int id, string text)
    {
        var r = await PostAsync<object>($"/api/meli/questions/{id}/answer", new { text });
        return r is not null;
    }

    public async Task MarkMeliQuestionsSeenAsync()
    {
        await PostAsync<object>("/api/meli/questions/mark-seen", new { });
    }

    public async Task<object?> SyncMeliQuestionsNowAsync()
        => await PostAsync<object>("/api/meli/questions/sync-now", new { });

    // Respuestas rápidas propias de la bandeja (separadas de los mensajes del robot)
    public async Task<List<MeliQuickReplyDto>?> GetMeliQuickRepliesAsync()
        => await GetAsync<List<MeliQuickReplyDto>>("/api/meli/questions/quick-replies");

    public async Task<List<MeliQuickReplyDto>?> SaveMeliQuickRepliesAsync(List<MeliQuickReplyDto> items)
        => await PutAsync<List<MeliQuickReplyDto>>("/api/meli/questions/quick-replies", new { items });

    // ===== MeLi Respondedor automático =====
    public async Task<MeliAutoReplyConfigDto?> GetMeliAutoReplyConfigAsync()
        => await GetAsync<MeliAutoReplyConfigDto>("/api/meli/autoreply/config");

    public async Task SaveMeliAutoReplyConfigAsync(bool enabled, int delayMinutes, string signature)
        => await PutAsync<object>("/api/meli/autoreply/config", new { enabled, delayMinutes, signature });

    public async Task ToggleMeliAutoReplyAsync(bool enabled)
        => await PostAsync<object>("/api/meli/autoreply/toggle", new { enabled });

    public async Task SetMeliAutoReplyHolidayTodayAsync(bool enabled)
        => await PostAsync<object>("/api/meli/autoreply/holiday-today", new { enabled });

    public async Task<MeliAutoReplyMessageDto?> CreateMeliAutoReplyMessageAsync(string body, bool isActive)
        => await PostAsync<MeliAutoReplyMessageDto>("/api/meli/autoreply/messages", new { body, isActive });

    public async Task<MeliAutoReplyMessageDto?> UpdateMeliAutoReplyMessageAsync(int id, string body, bool isActive)
        => await PutAsync<MeliAutoReplyMessageDto>($"/api/meli/autoreply/messages/{id}", new { body, isActive });

    public async Task<bool> DeleteMeliAutoReplyMessageAsync(int id)
        => await DeleteAsync($"/api/meli/autoreply/messages/{id}");

    // ── Respondedor POST-VENTA de café (pregunta de molienda al comprador) ──
    public async Task<CafePostventaConfigDto?> GetCafePostventaConfigAsync()
        => await GetAsync<CafePostventaConfigDto>("/api/meli/postventa/config");

    public async Task SaveCafePostventaConfigAsync(bool enabled, List<string> mensajes, List<string> opciones, List<string> items)
        => await PutAsync<object>("/api/meli/postventa/config", new { enabled, mensajes, opciones, items });

    public async Task<CafePostventaProbarResultDto?> ProbarCafePostventaAsync(int orderId)
        => await PostAsync<CafePostventaProbarResultDto>($"/api/meli/postventa/probar/{orderId}", new { });

    public async Task<CafePostventaBuscarDto?> BuscarCafePostventaPublicacionesAsync(string q)
        => await GetAsync<CafePostventaBuscarDto>($"/api/meli/postventa/buscar?q={Uri.EscapeDataString(q)}");

    public async Task SaveMeliAutoReplyScheduleAsync(List<MeliAutoReplyScheduleDto> rows)
        => await PutAsync<object>("/api/meli/autoreply/schedule", rows);

    public async Task<MeliAutoReplyPreviewDto?> PreviewMeliAutoReplyAsync()
        => await GetAsync<MeliAutoReplyPreviewDto>("/api/meli/autoreply/preview");

    public async Task<List<MeliAutoReplyRecentDto>?> GetMeliAutoReplyRecentAsync()
        => await GetAsync<List<MeliAutoReplyRecentDto>>("/api/meli/autoreply/recent");

    // ===== Sitios (marcas / landings) =====
    public async Task<List<SitioDto>?> GetSitiosAsync()
        => await GetAsync<List<SitioDto>>("/api/sitios");

    public async Task<(SitioDto? sitio, string? error)> CrearSitioAsync(SitioUpsertRequest req)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync("/api/sitios", req);
            if (resp.IsSuccessStatusCode) return (await resp.Content.ReadFromJsonAsync<SitioDto>(), null);
            string err = "Error";
            try { using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                  if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err; }
            catch { }
            return (null, err);
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    public async Task<(SitioDto? sitio, string? error)> ActualizarSitioAsync(int id, SitioUpsertRequest req)
    {
        try
        {
            var resp = await _http.PutAsJsonAsync($"/api/sitios/{id}", req);
            if (resp.IsSuccessStatusCode) return (await resp.Content.ReadFromJsonAsync<SitioDto>(), null);
            string err = "Error";
            try { using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                  if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err; }
            catch { }
            return (null, err);
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    public async Task<bool> EliminarSitioAsync(int id)
    {
        var resp = await _http.DeleteAsync($"/api/sitios/{id}");
        return resp.IsSuccessStatusCode;
    }

    public async Task<List<SitioUploadDto>?> GetSitiosUploadsAsync()
        => await GetAsync<List<SitioUploadDto>>("/api/sitios/uploads");

    public async Task<(string? url, string? error)> SubirImagenSitioAsync(System.IO.Stream contenido, string filename, string? slug)
    {
        try
        {
            using var content = new MultipartFormDataContent();
            var streamContent = new StreamContent(contenido);
            content.Add(streamContent, "file", filename);
            if (!string.IsNullOrWhiteSpace(slug))
                content.Add(new StringContent(slug), "slug");
            var resp = await _http.PostAsync("/api/sitios/upload", content);
            if (resp.IsSuccessStatusCode)
            {
                var dto = await resp.Content.ReadFromJsonAsync<SitioUploadResponse>();
                return (dto?.Url, null);
            }
            string err = "Error";
            try { using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                  if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err; }
            catch { }
            return (null, err);
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    public async Task<bool> BorrarUploadSitioAsync(string filename)
    {
        var resp = await _http.DeleteAsync($"/api/sitios/uploads/{Uri.EscapeDataString(filename)}");
        return resp.IsSuccessStatusCode;
    }

    // 2026-08-06: QR de una URL (para "llevarse" la pantalla al celu). Devuelve un data URI PNG
    // listo para poner en <img src="...">. Null si falla.
    public async Task<string?> GetQrDataUriAsync(string url)
    {
        try
        {
            var bytes = await _http.GetByteArrayAsync($"/api/qr?url={Uri.EscapeDataString(url)}");
            if (bytes == null || bytes.Length == 0) return null;
            return "data:image/png;base64," + Convert.ToBase64String(bytes);
        }
        catch { return null; }
    }

    // 2026-08-06: candado de 4 dígitos del WhatsApp del celu. Devuelve el nombre (Osmar/Germán/Gabriel)
    // si el código es correcto, o null si no coincide.
    private class WaMovilVerifDto { public bool ok { get; set; } public string? nombre { get; set; } }
    public async Task<string?> VerificarCodigoWaMovilAsync(string codigo)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync("/api/wa-movil/verificar", new { Codigo = codigo });
            // 2026-08-26: el 401 NO es "código equivocado", es "no iniciaste sesión". Se devuelve
            // distinto para poder guiar a quien todavía no registró su huella (Germán, Gabriel).
            if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized) return "__SIN_SESION__";
            if (!resp.IsSuccessStatusCode) return null;
            var r = await resp.Content.ReadFromJsonAsync<WaMovilVerifDto>();
            return (r != null && r.ok && !string.IsNullOrWhiteSpace(r.nombre)) ? r.nombre : null;
        }
        catch { return null; }
    }

    // 2026-08-07: huella (WebAuthn) para /whatsapp-movil. Options se pasan tal cual al JS (webAuthnCreate/Get).
    public record WaHuellaBeginResp(bool Ok, string? Mensaje, object? Options, string? SessionId);
    public record WaHuellaRegCompleteResp(bool Ok, string? Mensaje);
    public record WaHuellaLoginCompleteResp(bool Ok, string? Mensaje, string? Nombre,
        bool TocaControlDeClave = false, string? CredencialId = null);

    public async Task<WaHuellaBeginResp?> WaHuellaRegBeginAsync(string codigo, string? device)
    {
        try { var r = await _http.PostAsJsonAsync("/api/wa-movil/huella/registro/begin", new { Codigo = codigo, DeviceName = device }); return await r.Content.ReadFromJsonAsync<WaHuellaBeginResp>(); }
        catch { return null; }
    }
    public async Task<WaHuellaRegCompleteResp?> WaHuellaRegCompleteAsync(object body)
    {
        try { var r = await _http.PostAsJsonAsync("/api/wa-movil/huella/registro/complete", body); return await r.Content.ReadFromJsonAsync<WaHuellaRegCompleteResp>(); }
        catch { return null; }
    }
    public async Task<WaHuellaBeginResp?> WaHuellaLoginBeginAsync()
    {
        try { var r = await _http.PostAsync("/api/wa-movil/huella/login/begin", null); return await r.Content.ReadFromJsonAsync<WaHuellaBeginResp>(); }
        catch { return null; }
    }
    public async Task<WaHuellaLoginCompleteResp?> WaHuellaLoginCompleteAsync(object body)
    {
        try { var r = await _http.PostAsJsonAsync("/api/wa-movil/huella/login/complete", body); return await r.Content.ReadFromJsonAsync<WaHuellaLoginCompleteResp>(); }
        catch { return null; }
    }

    /// <summary>Control de clave cada 30 días, hecho DENTRO de la pantalla del celu.</summary>
    public record WaRevalidarResp(bool Ok, string? Mensaje);
    public async Task<WaRevalidarResp?> WaRevalidarAsync(string credencialId, string usuario, string clave)
    {
        try
        {
            var r = await _http.PostAsJsonAsync("/api/wa-movil/revalidar",
                new { CredencialId = credencialId, Usuario = usuario, Clave = clave });
            return await r.Content.ReadFromJsonAsync<WaRevalidarResp>();
        }
        catch { return null; }
    }

    // ===== WhatsApp Twilio chat =====
    /// <summary>Linea/LineaNumero (2026-07-23): por qué número NUESTRO conversa este contacto —
    /// preparación multi-línea (id técnico + número visible). Null si todavía no se sabe.</summary>
    public record TwConvDto(string Numero, string? NombrePerfil, string? Rol, int? ClienteId, string? ClienteNombre, string? UltimoMensaje, string? UltimoDireccion, DateTime UltimoAt, int Total, string? Linea, string? LineaNumero, string? Canal = null,
        // 2026-08-04: estado + responsable de la conversación (pasar de uno a otro).
        string Estado = "nueva", string? AsignadoOperador = null, string? AsignadoPor = null, string? AsignadoNota = null, bool AsignadoVisto = true,
        // 2026-08-09: charla archivada (fuera del listado hasta que el cliente vuelva a escribir o la busquen).
        bool Archivado = false,
        // 2026-08-18: media del ultimo mensaje, para mostrar "📷 Foto" cuando no hay texto.
        string? UltimoMediaUrl = null,
        // 2026-08-19: charla FIJADA con el chinche 📌 (va arriba de todo en la lista). Hasta 5.
        bool Fijado = false, DateTime? FijadoAt = null,
        // 2026-08-19: sonido de aviso propio de esta charla. Null = usa el de la línea.
        string? Sonido = null,
        // 2026-08-20: cuándo escribió el cliente por última vez (UTC). Sirve para saber si la
        // ventana de 24 hs de Meta sigue abierta sin tener que abrir la charla.
        DateTime? UltimoEntranteAt = null,
        // 2026-08-20: TODAS las razones sociales colgadas de este teléfono. Hay clientas que manejan
        // 3 empresas y facturan a las tres desde el mismo WhatsApp: en el chat se ven las tres y
        // cada operador tilda con cuál está trabajando (ClienteId = la tildada por vos).
        List<TwClienteVinculadoDto>? Clientes = null,
        // 2026-10-07: el nombre que el cliente tiene puesto en SU WhatsApp. NombrePerfil trae el de la
        // agenda si lo agendamos; éste trae siempre el de WhatsApp, para mostrar los dos en el encabezado.
        string? NombreWhatsApp = null);
    /// <summary>2026-08-20: una razón social colgada de un teléfono de WhatsApp.</summary>
    public record TwClienteVinculadoDto(int Id, string Nombre, string? Codigo);
    // ── 2026-08-28: chats que ve Depósito (la lista se configura desde el menú ⋮ del chat) ──
    public record DepositoChatDto(string Numero, string Linea, string Titulo, string LineaNombre);

    public async Task<List<DepositoChatDto>?> GetDepositoChatsAsync()
    {
        try { return await _http.GetFromJsonAsync<List<DepositoChatDto>>("/api/whatsapp/twilio/deposito-chats"); }
        catch { return null; }
    }

    /// <summary>Asigna (o saca) un chat a Depósito. Devuelve la lista nueva, o null si falló.</summary>
    public async Task<List<DepositoChatDto>?> SetDepositoChatAsync(string numero, string linea, string? titulo, string? lineaNombre, bool asignado)
    {
        var resp = await _http.PostAsJsonAsync("/api/whatsapp/twilio/deposito-chats",
            new { Numero = numero, Linea = linea, Titulo = titulo, LineaNombre = lineaNombre, Asignado = asignado });
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadFromJsonAsync<List<DepositoChatDto>>();
    }

    // 2026-08-28: Firmas = quien(es) pusieron ese emoji ("os", "alex", o "os · ger" si fueron varios).
    // Viene vacio en los chats comunes, donde las reacciones siguen sin firma.
    public record TwReaccionDto(string Emoji, int Count, bool EsCliente = false, string? Firmas = null);
    // 2026-08-05: ReplyToSid/ReplyPreview/ReplyFromMe = "responder citando" (burbuja del mensaje citado).
    public record TwMsgDto(int Id, string Direccion, string Numero, string? NombrePerfil, string? Cuerpo, string? MediaUrl, string? MediaFilename, int? NumMedia, bool Procesado, string? RespuestaEnviada, DateTime CreatedAt, string? EstadoEntrega, List<TwReaccionDto>? Reacciones, string? ReplyToSid = null, string? ReplyPreview = null, bool ReplyFromMe = false, bool OcultoDeposito = false,
        // 2026-08-18: identificador propio del mensaje. Sirve para ubicar el mensaje citado al tocar la cajita gris.
        string? Sid = null,
        // 2026-08-19: mensaje ANULADO (se mandó una corrección). Se ve tachado SOLO de nuestro lado.
        bool Anulado = false, string? AnuladoPor = null,
        // 2026-08-22: cuando EstadoEntrega = "failed", POR QUE no llegó (ya traducido al castellano).
        string? EntregaError = null);

    // 2026-08-07: ocultar/mostrar un mensaje al usuario Depósito. Solo admin/oficina.
    public async Task<bool> OcultarMensajeDepositoAsync(int mensajeId, bool oculto)
    {
        try
        {
            var r = await _http.PostAsJsonAsync($"/api/whatsapp/twilio/mensajes/{mensajeId}/ocultar-deposito", new { Oculto = oculto });
            return r.IsSuccessStatusCode;
        }
        catch { return false; }
    }
    // 2026-09-04: Color = clave de la paleta del boton en el cajon del chat ("rojo", "verde", ...).
    // NULL o vacio = el celeste de siempre.
    public record TwRespRapidaDto(int Id, string Nombre, string Texto, int Orden, bool Activo, string? Color = null);
    public record TwContactoDto(int Id, string Numero, string Nombre, string Rol, string? Notas, bool Activo, int? ClienteId, string? ClienteNombre, string? ClienteCodigo);
    public record TwRespUpsert(string Nombre, string Texto, int Orden, bool Activo, string? Color = null);
    public record TwContactoUpsert(string Numero, string Nombre, string Rol, string? Notas, bool Activo, int? ClienteId);
    // 2026-08-25: DireccionEntrega = la direccion de ENTREGA que coincidio con lo que se busco
    // (un cliente puede tener varias). Viene solo cuando el match fue por ahi, para mostrarla.
    public record TwClienteBuscarDto(int Id, string Nombre, string? CodigoInterno, string? Telefono, string? Direccion = null, string? Localidad = null, string? DireccionEntrega = null,
                                     string? Tipo = null, string? Cuit = null, string? DomicilioEntrega = null, string? LocalidadEntrega = null, string? Ciudad = null, string? Cp = null,
                                     string? Codigo = null, string? RazonSocial = null);
    public record TwDestinatarioDto(string Nombre, string Numero, string Origen, bool Disponible = false,
                                    int? ClienteId = null, bool TieneChat = false);

    /// <summary>2026-08-31: el "quién es" del contacto elegido en "Nueva conversación": categoría,
    /// cuándo habló por última vez y si debe plata. Con 3.726 clientes hay homónimos.</summary>
    public record TwDestinatarioFichaDto(string Numero, string? Rol, string? Nombre, int? ClienteId,
                                         string? ClienteNombre, decimal? Deuda, DateTime? UltimoEntrante,
                                         bool TieneChat, string? NumeroChat, string? Linea, bool Disponible);

    public async Task<TwDestinatarioFichaDto?> GetTwDestinatarioFichaAsync(string numero, int? clienteId = null, string? linea = null)
    {
        try
        {
            return await _http.GetFromJsonAsync<TwDestinatarioFichaDto>(
                $"/api/whatsapp/twilio/destinatario-ficha?numero={Uri.EscapeDataString(numero ?? "")}"
                + (clienteId.HasValue ? $"&clienteId={clienteId.Value}" : "")
                + (string.IsNullOrEmpty(linea) ? "" : $"&linea={Uri.EscapeDataString(linea)}"));
        }
        catch { return null; }
    }
    /// <summary>
    /// 2026-08-20: <paramref name="linea"/> = por qué línea NUESTRA se le va a escribir. Sirve para
    /// que el "🟢 le podés escribir" mire la ventana de 24 hs DE ESA LÍNEA y no de cualquiera: si
    /// el contacto te escribió por FRIKAF y le vas a mandar por TRANSRADIO, Meta lo rechaza igual.
    /// Null = como siempre (cualquier línea).
    /// </summary>
    /// <summary>2026-08-31: <paramref name="q"/> vacío = las últimas charlas (el listado que se ve al
    /// abrir, sin escribir); una sola letra = los que EMPIEZAN con esa letra; 2+ = el buscador de
    /// siempre. <paramref name="skip"/> es para seguir cargando de a poco.</summary>
    public async Task<List<TwDestinatarioDto>> BuscarTwDestinatariosAsync(string q, string? linea = null, int top = 20, int skip = 0)
        => await _http.GetFromJsonAsync<List<TwDestinatarioDto>>(
               $"/api/whatsapp/twilio/destinatarios-buscar?q={Uri.EscapeDataString(q ?? "")}&top={top}&skip={skip}"
               + (string.IsNullOrEmpty(linea) ? "" : $"&linea={Uri.EscapeDataString(linea)}")) ?? new();
    public async Task<List<TwConvDto>> GetTwConversacionesAsync()
    {
        // 2026-08-20: el header dice QUIÉN pregunta, para que el servidor devuelva la razón social
        // que tildó ESE operador (cada uno tiene la suya en el mismo chat).
        EnsureOperatorHeader();
        return await _http.GetFromJsonAsync<List<TwConvDto>>("/api/whatsapp/twilio/conversaciones") ?? new();
    }

    /// <summary>2026-08-20: tildar con cuál de las razones sociales del teléfono estás trabajando
    /// ahora. Es tuyo: otro operador puede tener tildada otra en la misma charla.</summary>
    public async Task<bool> ElegirClienteChatAsync(string numero, int clienteId)
    {
        try
        {
            EnsureOperatorHeader();
            var r = await _http.PostAsJsonAsync("/api/whatsapp/twilio/contactos/elegir-cliente",
                new { Numero = numero, ClienteId = clienteId });
            return r.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    /// <summary>2026-08-20: sacar UNA razón social de la lista del teléfono (las otras quedan).</summary>
    public async Task<bool> DesvincularClienteChatAsync(string numero, int clienteId)
    {
        try
        {
            EnsureOperatorHeader();
            var r = await _http.PostAsJsonAsync("/api/whatsapp/twilio/contactos/desvincular-cliente",
                new { Numero = numero, ClienteId = clienteId });
            return r.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    // 2026-08-19: anular / desanular un mensaje NUESTRO (queda tachado solo en nuestras pantallas).
    public async Task<bool> AnularMensajeAsync(int id, bool anular)
    {
        try
        {
            var r = await _http.PostAsJsonAsync($"/api/whatsapp/twilio/mensajes/{id}/anular", new { Anular = anular });
            return r.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    // 2026-08-19: sonido de aviso PROPIO de una charla (le gana al de la línea). "" = volver al de la línea.
    public async Task<(bool Ok, string? Error)> GuardarConvSonidoAsync(string numero, string? linea, string? sonido)
    {
        try
        {
            var r = await _http.PostAsJsonAsync("/api/whatsapp/twilio/conversaciones/sonido",
                new { Numero = numero, LineaPhoneId = linea, Sonido = sonido });
            if (r.IsSuccessStatusCode) return (true, null);
            return (false, await ErrorDeRespuestaAsync(r, "No se pudo guardar el sonido"));
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    // 2026-08-19: fijar / sacar de fijados una charla (chinche 📌). Devuelve el mensaje de error
    // del servidor cuando ya hay 5 fijadas, para poder avisarlo tal cual en pantalla.
    public async Task<(bool Ok, string? Error)> FijarConversacionAsync(string numero, string? linea, bool fijar)
    {
        try
        {
            var r = await _http.PostAsJsonAsync("/api/whatsapp/twilio/conversaciones/fijar",
                new { Numero = numero, LineaPhoneId = linea, Fijar = fijar });
            if (r.IsSuccessStatusCode) return (true, null);
            try
            {
                var err = await r.Content.ReadFromJsonAsync<Dictionary<string, System.Text.Json.JsonElement>>();
                if (err != null && err.TryGetValue("error", out var e)) return (false, e.GetString());
            }
            catch { }
            return (false, null);
        }
        catch { return (false, null); }
    }

    // 2026-08-04: pasar/asignar una conversación a un operador + ponerle estado. linea puede ser null.
    public async Task<bool> AsignarConversacionAsync(string numero, string? linea, string? operador, string? nota)
    {
        try
        {
            var r = await _http.PostAsJsonAsync("/api/whatsapp/twilio/conversaciones/asignar",
                new { Numero = numero, LineaPhoneId = linea, Operador = operador, Nota = nota });
            return r.IsSuccessStatusCode;
        }
        catch { return false; }
    }
    // 2026-08-06: guardar/editar la nota (comentario) de la conversación, sin tocar responsable ni estado.
    public async Task<bool> GuardarNotaConversacionAsync(string numero, string? linea, string? nota)
    {
        try
        {
            var r = await _http.PostAsJsonAsync("/api/whatsapp/twilio/conversaciones/nota",
                new { Numero = numero, LineaPhoneId = linea, Nota = nota });
            return r.IsSuccessStatusCode;
        }
        catch { return false; }
    }
    public async Task<bool> CambiarEstadoConversacionAsync(string numero, string? linea, string estado)
    {
        try
        {
            var r = await _http.PostAsJsonAsync("/api/whatsapp/twilio/conversaciones/estado",
                new { Numero = numero, LineaPhoneId = linea, Estado = estado });
            return r.IsSuccessStatusCode;
        }
        catch { return false; }
    }
    // 2026-10-15: chats que ME pasaron y todavía no abrí (globito "Te pasaron un chat").
    public record ChatPasadoDto(string Numero, string? Linea, string Nombre, string? De, string? Nota,
        DateTime? AsignadoAt, string? UltimoMensaje);
    public async Task<List<ChatPasadoDto>> GetChatsPasadosPendientesAsync()
    {
        EnsureOperatorHeader();
        return await _http.GetFromJsonAsync<List<ChatPasadoDto>>("/api/whatsapp/twilio/conversaciones/pasadas-pendientes") ?? new();
    }
    public async Task MarcarConvVistoAsync(string numero, string? linea)
    {
        try { await _http.PostAsJsonAsync("/api/whatsapp/twilio/conversaciones/visto", new { Numero = numero, LineaPhoneId = linea }); }
        catch { }
    }
    // 2026-08-09: archivar/desarchivar una charla. archivar=true la saca del listado; false la devuelve.
    public async Task<bool> ArchivarConversacionAsync(string numero, string? linea, bool archivar)
    {
        try
        {
            var r = await _http.PostAsJsonAsync("/api/whatsapp/twilio/conversaciones/archivar",
                new { Numero = numero, LineaPhoneId = linea, Archivar = archivar });
            return r.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    // 2026-08-03: número de WhatsApp del chat vinculado a un cliente (para enviar el comprobante
    // desde una venta aunque la ficha del cliente no tenga teléfono cargado). Devuelve null si no hay.
    public async Task<string?> GetTwNumeroDeClienteAsync(int clienteId)
    {
        try
        {
            var r = await _http.GetFromJsonAsync<TwNumeroClienteDto>($"/api/whatsapp/twilio/contactos/numero-cliente/{clienteId}");
            return string.IsNullOrWhiteSpace(r?.numero) ? null : r!.numero;
        }
        catch { return null; }
    }
    private class TwNumeroClienteDto { public string? numero { get; set; } }

    // 2026-08-01: linea = filtrar el hilo por línea (para no cruzar el mismo contacto en 2 líneas).
    // Pasar "null" (sentinela) para la conversación de la línea sin registrar; null C# = no filtrar.
    // 2026-08-21: BUSCADOR GLOBAL — una palabra en los mensajes de TODAS las charlas.
    public record TwHitBusquedaDto(int Id, string Numero, string? Linea, string? LineaNombre,
        string Nombre, string Direccion, DateTime Fecha, string? Canal, string Extracto);
    public record TwBusquedaGlobalDto(int Total, List<TwHitBusquedaDto> Hits, bool Tope);

    public async Task<TwBusquedaGlobalDto?> BuscarMensajesGlobalAsync(string q, string? linea = null)
    {
        try
        {
            var url = $"/api/whatsapp/twilio/buscar-mensajes?q={Uri.EscapeDataString(q)}";
            if (!string.IsNullOrWhiteSpace(linea)) url += $"&linea={Uri.EscapeDataString(linea)}";
            return await _http.GetFromJsonAsync<TwBusquedaGlobalDto>(url);
        }
        catch { return null; }
    }

    // 2026-09-09: "top" = cuantos mensajes traer (los mas nuevos). Antes siempre traia los 200 que
    // pone la API por default; ahora la pantalla arranca pidiendo 100 y sube de a tandas cuando el
    // usuario toca "ver mensajes mas viejos". Menos burbujas dibujadas = pantalla mas liviana.
    public async Task<List<TwMsgDto>> GetTwMensajesAsync(string numero, string? linea = null, int? top = null)
        => await _http.GetFromJsonAsync<List<TwMsgDto>>(
               $"/api/whatsapp/twilio/mensajes?numero={Uri.EscapeDataString(numero)}"
               + (linea != null ? $"&linea={Uri.EscapeDataString(linea)}" : "")
               + (top != null ? $"&top={top}" : "")) ?? new();

    public async Task<(bool ok, string? error)> SendTwMensajeAsync(string numero, string mensaje, string? lineaPhoneId = null, int? replyToMensajeId = null)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync("/api/whatsapp/twilio/send", new { Numero = numero, Mensaje = mensaje, LineaPhoneId = lineaPhoneId, ReplyToMensajeId = replyToMensajeId });
            if (resp.IsSuccessStatusCode) return (true, null);
            string err = "Error enviando";
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err;
            }
            catch { }
            return (false, err);
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    // 2026-08-02: compartir una tarjeta de contacto dentro de un chat de WhatsApp
    public async Task<(bool ok, string? error)> EnviarTwContactoAsync(string numero, string contactoNombre, string contactoNumero, string? lineaPhoneId = null)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync("/api/whatsapp/twilio/send-contacto",
                new { Numero = numero, ContactoNombre = contactoNombre, ContactoNumero = contactoNumero, LineaPhoneId = lineaPhoneId });
            if (resp.IsSuccessStatusCode) return (true, null);
            string err = "Error enviando contacto";
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err;
            }
            catch { }
            return (false, err);
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public async Task<(bool ok, string? error)> SendTwMenuRolAsync(string numero, string? lineaPhoneId = null)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync("/api/whatsapp/twilio/menu-rol", new { Numero = numero, LineaPhoneId = lineaPhoneId });
            if (resp.IsSuccessStatusCode) return (true, null);
            string err = "Error enviando menú";
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err;
            }
            catch { }
            return (false, err);
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    // 2026-08-01: iniciar conversación nueva con plantilla aprobada
    // 2026-09-17: Alias = nombre a gusto que se ve en el sistema (en Meta sigue siendo Name).
    public record TwPlantillaDto(string Name, string Language, string Category, string BodyText, int VariableCount, string? Alias = null)
    {
        public string NombreVisible => string.IsNullOrWhiteSpace(Alias) ? Name.Replace("_", " ") : Alias!;
    }

    // ===== 2026-08-26: ALARMAS DEL RELOJ =====
    // No se manda "de quién son": el servidor lo deduce del usuario logueado y del PIN firmado
    // (header X-Operator-Name, que ya viaja solo en cada request).
    public record AlarmaDto(int Id, DateTime Cuando, string? Nota, string Sonido, string Estado,
        string? CreadaPor, bool Vencida);
    public record AlarmasResp(string Duenio, string? Quien, List<AlarmaDto> Alarmas);

    public async Task<AlarmasResp?> GetAlarmasAsync()
    {
        try { return await _http.GetFromJsonAsync<AlarmasResp>("/api/alarmas"); }
        catch { return null; }
    }

    public async Task<(bool ok, string? error)> PonerAlarmaAsync(DateTime cuandoUtc, string? nota, string? sonido)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync("/api/alarmas", new { Cuando = cuandoUtc, Nota = nota, Sonido = sonido });
            if (resp.IsSuccessStatusCode) return (true, null);
            return (false, ErrorDeJson(await resp.Content.ReadAsStringAsync(), "No se pudo poner la alarma"));
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public async Task<(bool ok, string? error)> BorrarAlarmaAsync(int id)
    {
        try
        {
            var resp = await _http.DeleteAsync($"/api/alarmas/{id}");
            if (resp.IsSuccessStatusCode) return (true, null);
            return (false, ErrorDeJson(await resp.Content.ReadAsStringAsync(), "No se pudo sacar la alarma"));
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public async Task<(bool ok, string? error)> ApagarAlarmaAsync(int id)
    {
        try
        {
            var resp = await _http.PostAsync($"/api/alarmas/{id}/apagar", null);
            if (resp.IsSuccessStatusCode) return (true, null);
            return (false, ErrorDeJson(await resp.Content.ReadAsStringAsync(), "No se pudo apagar"));
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    // ===== 2026-08-26: MENSAJES PROGRAMADOS ("escribile a la tarde") =====
    // ProgramadoPara viaja siempre en UTC: el servidor no tiene por que adivinar la zona del que
    // programo. La pantalla lo convierte a hora local para mostrarlo.
    public record TwProgramadoDto(int Id, string Numero, string? LineaPhoneId, string Tipo, string? Texto,
        string? MediaUrl, string? MediaFilename, string? Plantilla, string? Idioma, string? CuerpoPreview,
        DateTime ProgramadoPara, string Estado, DateTime? EnviadoAt, string? Error, string? CreadoPorNombre,
        DateTime CreatedAt);

    public record TwProgramadosResp(List<TwProgramadoDto> Pendientes, List<TwProgramadoDto> Resueltos,
        bool VentanaAbierta, DateTime? VentanaCierra);

    public async Task<TwProgramadosResp?> GetTwProgramadosAsync(string numero)
    {
        try
        {
            return await _http.GetFromJsonAsync<TwProgramadosResp>(
                $"/api/whatsapp/twilio/programados?numero={Uri.EscapeDataString(numero)}");
        }
        catch { return null; }
    }

    /// <summary>Agenda un mensaje. Devuelve tambien el "aviso" (ej: la hora cae fuera de las 24 hs),
    /// que NO es un error: el mensaje quedo programado igual y hay que mostrarselo al operador.</summary>
    public async Task<(bool ok, string? error, string? aviso)> ProgramarTwMensajeAsync(object body)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync("/api/whatsapp/twilio/programados", body);
            var txt = await resp.Content.ReadAsStringAsync();
            if (resp.IsSuccessStatusCode)
            {
                string? aviso = null;
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(txt);
                    if (doc.RootElement.TryGetProperty("aviso", out var a) && a.ValueKind == System.Text.Json.JsonValueKind.String)
                        aviso = a.GetString();
                }
                catch { }
                return (true, null, aviso);
            }
            return (false, ErrorDeJson(txt, "No se pudo programar"), null);
        }
        catch (Exception ex) { return (false, ex.Message, null); }
    }

    public async Task<(bool ok, string? error, string? aviso)> EditarTwProgramadoAsync(int id, string? texto, DateTime? programadoPara)
    {
        try
        {
            var resp = await _http.PutAsJsonAsync($"/api/whatsapp/twilio/programados/{id}",
                new { Texto = texto, ProgramadoPara = programadoPara });
            var txt = await resp.Content.ReadAsStringAsync();
            if (resp.IsSuccessStatusCode)
            {
                string? aviso = null;
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(txt);
                    if (doc.RootElement.TryGetProperty("aviso", out var a) && a.ValueKind == System.Text.Json.JsonValueKind.String)
                        aviso = a.GetString();
                }
                catch { }
                return (true, null, aviso);
            }
            return (false, ErrorDeJson(txt, "No se pudo cambiar"), null);
        }
        catch (Exception ex) { return (false, ex.Message, null); }
    }

    public async Task<(bool ok, string? error)> CancelarTwProgramadoAsync(int id)
    {
        try
        {
            var resp = await _http.DeleteAsync($"/api/whatsapp/twilio/programados/{id}");
            if (resp.IsSuccessStatusCode) return (true, null);
            return (false, ErrorDeJson(await resp.Content.ReadAsStringAsync(), "No se pudo cancelar"));
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public async Task<(bool ok, string? error)> EnviarYaTwProgramadoAsync(int id)
    {
        try
        {
            var resp = await _http.PostAsync($"/api/whatsapp/twilio/programados/{id}/ahora", null);
            if (resp.IsSuccessStatusCode) return (true, null);
            return (false, ErrorDeJson(await resp.Content.ReadAsStringAsync(), "No se pudo enviar"));
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    /// <summary>Saca el "error" del JSON que devuelve la API para mostrarlo tal cual al operador.</summary>
    private static string ErrorDeJson(string txt, string porDefecto)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(txt);
            if (doc.RootElement.TryGetProperty("error", out var e)) return e.GetString() ?? porDefecto;
        }
        catch { }
        return porDefecto;
    }
    public record TwLineaDto(string PhoneId, string Numero);

    public async Task<List<TwPlantillaDto>> GetTwPlantillasAsync()
        => await _http.GetFromJsonAsync<List<TwPlantillaDto>>("/api/whatsapp/twilio/plantillas") ?? new();

    /// <summary>2026-09-17: guarda el orden (la lista entera, como queda) y los nombres a gusto. true si se guardó.</summary>
    public async Task<bool> GuardarTwPlantillasConfigAsync(IEnumerable<TwPlantillaDto> enOrden)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync("/api/whatsapp/twilio/plantillas-config",
                enOrden.Select(p => new { p.Name, p.Alias }).ToList());
            return resp.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    public async Task<List<TwLineaDto>> GetTwLineasAsync()
        => await _http.GetFromJsonAsync<List<TwLineaDto>>("/api/whatsapp/twilio/lineas") ?? new();

    // 2026-08-01: nombre + imagen personalizados por línea (WhatsApp e Instagram)
    // 2026-08-15: Tema = "oscuro" para que la pantalla de WhatsApp se vea de noche con esta línea; null/"claro" = de siempre.
    public record TwLineaConfigDto(string LineaId, string? NumeroReal, bool EsInstagram, string? Nombre, string? ImagenDataUrl, string? Sonido = null, string? Tema = null);

    public async Task<List<TwLineaConfigDto>> GetTwLineasConfigAsync()
        => await _http.GetFromJsonAsync<List<TwLineaConfigDto>>("/api/whatsapp/twilio/lineas-config") ?? new();

    // 2026-08-01: solo sonidos por línea (liviano, para refrescar seguido sin traer imágenes)
    public record TwLineaSonidoDto(string LineaId, string? Sonido);
    public async Task<List<TwLineaSonidoDto>> GetTwLineaSonidosAsync()
        => await _http.GetFromJsonAsync<List<TwLineaSonidoDto>>("/api/whatsapp/twilio/lineas-sonidos") ?? new();

    // 2026-08-19: sonidos de aviso SUBIDOS por el usuario (se suman a los seis del sistema).
    public record TwSonidoDto(int Id, string Nombre, string Clave);

    /// <summary>Saca el mensaje lindo que manda la API cuando algo sale mal (el campo "error").</summary>
    private static async Task<string> ErrorDeRespuestaAsync(HttpResponseMessage resp, string porDefecto)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            if (doc.RootElement.TryGetProperty("error", out var e)) return e.GetString() ?? porDefecto;
        }
        catch { }
        return porDefecto;
    }

    public async Task<List<TwSonidoDto>> GetTwSonidosAsync()
    {
        try { return await _http.GetFromJsonAsync<List<TwSonidoDto>>("/api/whatsapp/twilio/sonidos") ?? new(); }
        catch { return new(); }
    }

    public async Task<(bool ok, string? error, TwSonidoDto? sonido)> SubirTwSonidoAsync(
        Stream fileStream, string fileName, string contentType, string nombre)
    {
        try
        {
            using var content = new MultipartFormDataContent();
            var sc = new StreamContent(fileStream);
            if (!string.IsNullOrEmpty(contentType))
                sc.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
            content.Add(sc, "file", string.IsNullOrEmpty(fileName) ? "sonido" : fileName);
            content.Add(new StringContent(nombre ?? ""), "nombre");
            var resp = await _http.PostAsync("/api/whatsapp/twilio/sonidos", content);
            if (!resp.IsSuccessStatusCode)
                return (false, await ErrorDeRespuestaAsync(resp, "No se pudo subir el sonido"), null);
            var dto = await resp.Content.ReadFromJsonAsync<TwSonidoDto>();
            return (true, null, dto);
        }
        catch (Exception ex) { return (false, ex.Message, null); }
    }

    public async Task<(bool ok, string? error)> BorrarTwSonidoAsync(int id)
    {
        try
        {
            var resp = await _http.DeleteAsync($"/api/whatsapp/twilio/sonidos/{id}");
            return resp.IsSuccessStatusCode ? (true, null) : (false, await ErrorDeRespuestaAsync(resp, "No se pudo borrar el sonido"));
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    /// <summary>tema: null = no tocar el tema (lo usa el modal de nombre/imagen), "oscuro" o "claro" = cambiarlo.</summary>
    public async Task<(bool ok, string? error)> GuardarTwLineaConfigAsync(string lineaId, string? nombre, string? imagenDataUrl, string? sonido = null, string? tema = null)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync("/api/whatsapp/twilio/lineas-config",
                new { LineaId = lineaId, Nombre = nombre, ImagenDataUrl = imagenDataUrl, Sonido = sonido, Tema = tema });
            if (resp.IsSuccessStatusCode) return (true, null);
            string err = "Error al guardar";
            try { using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync()); if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err; } catch { }
            return (false, err);
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    // 2026-08-06: mensajes editables del bot de bienvenida (⚙️ WhatsApp → "Mensajes del bot")
    public record BotCampoDto(string Clave, string Grupo, string Etiqueta, string Valor,
        string Default, bool EsDefault, bool Multilinea, int Max, string? Ayuda);

    public async Task<List<BotCampoDto>> GetBotMensajesAsync()
        => await _http.GetFromJsonAsync<List<BotCampoDto>>("/api/whatsapp/pedidos/bot-mensajes") ?? new();

    public async Task<(bool ok, string? error)> GuardarBotMensajesAsync(Dictionary<string, string> valores)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync("/api/whatsapp/pedidos/bot-mensajes", new { Valores = valores });
            if (resp.IsSuccessStatusCode) return (true, null);
            return (false, "Error al guardar");
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public async Task<(bool ok, string? error, string? numero)> IniciarTwConversacionAsync(string numero, string plantilla, string idioma, string? lineaPhoneId, List<string> variables, string cuerpoPreview)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync("/api/whatsapp/twilio/iniciar", new { Numero = numero, Plantilla = plantilla, Idioma = idioma, LineaPhoneId = lineaPhoneId, Variables = variables, CuerpoPreview = cuerpoPreview });
            if (resp.IsSuccessStatusCode)
            {
                string? num = null;
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                    if (doc.RootElement.TryGetProperty("numero", out var nu)) num = nu.GetString();
                }
                catch { }
                return (true, null, num);
            }
            string err = "Error iniciando la conversación";
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err;
            }
            catch { }
            return (false, err, null);
        }
        catch (Exception ex) { return (false, ex.Message, null); }
    }

    // 2026-08-04: corregir el número de un chat que quedó mal cargado (mueve mensajes + contacto).
    public async Task<(bool ok, string? error, string? numero)> CorregirTwNumeroAsync(string numeroViejo, string numeroNuevo)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync("/api/whatsapp/twilio/conversaciones/corregir-numero",
                new { NumeroViejo = numeroViejo, NumeroNuevo = numeroNuevo });
            using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            if (resp.IsSuccessStatusCode)
            {
                string? num = doc.RootElement.TryGetProperty("numero", out var nu) ? nu.GetString() : null;
                return (true, null, num);
            }
            string err = doc.RootElement.TryGetProperty("error", out var e) ? (e.GetString() ?? "No se pudo corregir") : "No se pudo corregir";
            return (false, err, null);
        }
        catch (Exception ex) { return (false, ex.Message, null); }
    }

    public async Task<List<TwRespRapidaDto>> GetTwRespuestasAsync()
        => await _http.GetFromJsonAsync<List<TwRespRapidaDto>>("/api/whatsapp/twilio/respuestas-rapidas") ?? new();
    public async Task<bool> CreateTwRespuestaAsync(TwRespUpsert r)
        => (await _http.PostAsJsonAsync("/api/whatsapp/twilio/respuestas-rapidas", r)).IsSuccessStatusCode;
    public async Task<bool> UpdateTwRespuestaAsync(int id, TwRespUpsert r)
        => (await _http.PutAsJsonAsync($"/api/whatsapp/twilio/respuestas-rapidas/{id}", r)).IsSuccessStatusCode;
    public async Task<bool> DeleteTwRespuestaAsync(int id)
        => (await _http.DeleteAsync($"/api/whatsapp/twilio/respuestas-rapidas/{id}")).IsSuccessStatusCode;

    // 2026-07-29: Datos bancarios / CBUs para pasarle al cliente desde el chat.
    public record TwCbuDto(int Id, string Nombre, string Banco, string TipoCuenta, string Titular, string Cuit, string Cbu, string Alias, string Mail, int Orden, bool Activo);
    public record TwCbuUpsert(string Nombre, string Banco, string TipoCuenta, string Titular, string Cuit, string Cbu, string Alias, string Mail, int Orden, bool Activo);
    public async Task<List<TwCbuDto>> GetTwDatosBancariosAsync()
        => await _http.GetFromJsonAsync<List<TwCbuDto>>("/api/whatsapp/twilio/datos-bancarios") ?? new();
    public async Task<bool> CreateTwCbuAsync(TwCbuUpsert c)
        => (await _http.PostAsJsonAsync("/api/whatsapp/twilio/datos-bancarios", c)).IsSuccessStatusCode;
    public async Task<bool> UpdateTwCbuAsync(int id, TwCbuUpsert c)
        => (await _http.PutAsJsonAsync($"/api/whatsapp/twilio/datos-bancarios/{id}", c)).IsSuccessStatusCode;
    public async Task<bool> DeleteTwCbuAsync(int id)
        => (await _http.DeleteAsync($"/api/whatsapp/twilio/datos-bancarios/{id}")).IsSuccessStatusCode;

    public async Task<List<TwContactoDto>> GetTwContactosAsync()
        => await _http.GetFromJsonAsync<List<TwContactoDto>>("/api/whatsapp/twilio/contactos") ?? new();
    public async Task<(bool ok, string? error)> CreateTwContactoAsync(TwContactoUpsert c)
    {
        var resp = await _http.PostAsJsonAsync("/api/whatsapp/twilio/contactos", c);
        if (resp.IsSuccessStatusCode) return (true, null);
        string err = "Error";
        try { using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync()); if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err; } catch { }
        return (false, err);
    }
    public async Task<bool> UpdateTwContactoAsync(int id, TwContactoUpsert c)
        => (await _http.PutAsJsonAsync($"/api/whatsapp/twilio/contactos/{id}", c)).IsSuccessStatusCode;
    // 2026-08-05: poner la categoría (rol) de un contacto directo desde la lista (crea o actualiza).
    public async Task<(bool ok, string? error)> SetTwContactoRolAsync(string numero, string rol, string? nombre)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync("/api/whatsapp/twilio/contacto-rol", new { Numero = numero, Rol = rol, Nombre = nombre });
            if (resp.IsSuccessStatusCode) return (true, null);
            string err = "Error";
            try { using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync()); if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err; } catch { }
            return (false, err);
        }
        catch (Exception ex) { return (false, ex.Message); }
    }
    public async Task<bool> DeleteTwContactoAsync(int id)
        => (await _http.DeleteAsync($"/api/whatsapp/twilio/contactos/{id}")).IsSuccessStatusCode;

    // 2026-08-21: top 30 (antes el server devolvia 15 por default). La API ya ordena por
    // relevancia, asi que las pantallas muestran todo lo que llega sin recortarlo de nuevo.
    public async Task<List<TwClienteBuscarDto>> BuscarTwClientesAsync(string q, int top = 30)
        => await _http.GetFromJsonAsync<List<TwClienteBuscarDto>>($"/api/whatsapp/twilio/clientes-buscar?q={Uri.EscapeDataString(q ?? "")}&top={top}") ?? new();

    // 2026-08-03: asociar un chat a un cliente del sistema en UN paso (o desvincular con clienteId=null).
    public record TwVincularResult(bool Ok, int? ClienteId, string? ClienteNombre, string? ClienteCodigo);
    public async Task<TwVincularResult?> VincularTwClienteAsync(string numero, int? clienteId)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync("/api/whatsapp/twilio/contactos/vincular-cliente", new { numero, clienteId });
            if (!resp.IsSuccessStatusCode) return null;
            return await resp.Content.ReadFromJsonAsync<TwVincularResult>();
        }
        catch { return null; }
    }

    // 2026-08-03: sugerencia automática de cliente por coincidencia de teléfono (para el cartelito).
    public record TwSugerenciaCliente(int Id, string Nombre, string? CodigoInterno);
    public async Task<TwSugerenciaCliente?> SugerenciaClienteAsync(string numero)
    {
        try { return await _http.GetFromJsonAsync<TwSugerenciaCliente?>($"/api/whatsapp/twilio/contactos/sugerencia-cliente?numero={Uri.EscapeDataString(numero ?? "")}"); }
        catch { return null; }
    }

    // 2026-07-29: saldo (deuda actual) de un cliente, para el botón "Enviar saldo" del chat.
    // Reusa el estado de cuenta ya existente; solo nos quedamos con el número final.
    public record ClienteSaldoDto(int ClienteId, string ClienteNombre, decimal Saldo);
    public async Task<ClienteSaldoDto?> GetClienteSaldoAsync(int clienteId)
    {
        try { return await _http.GetFromJsonAsync<ClienteSaldoDto>($"/api/cafe/clientes/{clienteId}/estado-cuenta"); }
        catch { return null; }
    }

    // 2026-08-05: ficha rápida del cliente para la tarjeta desplegable dentro del chat.
    public record FichaChatVentaDto(int Id, DateTime Fecha, string Numero, string? Tipo, decimal Total, decimal Pagado, decimal Saldo, string Estado);
    // 2026-09-12: Direccion/Localidad son las FISCALES (las de la factura) y DomicilioEntrega/
    // LocalidadEntrega son las de ENTREGA. En el chat mandan las de entrega: es a donde va el
    // reparto y es a donde apunta el MapeoLink.
    public record FichaChatDto(
        int ClienteId, string Nombre, string? RazonSocial, string? Cuit, string? CondicionIva,
        string? Telefono, string? Telefono2, string? Email, string? Direccion, string? Localidad,
        string? DomicilioEntrega, string? LocalidadEntrega,
        string? MapeoLink, string? Notas, string? ComentariosComprobante,
        int? CodigoInterno, decimal Saldo, List<FichaChatVentaDto> Ventas);
    // 2026-09-12: SOLO la ubicación de un cliente (domicilios + link de Maps). La usa el chat del
    // CELULAR, que entra con la huella y no tiene permiso para leer la ficha entera.
    public record UbicacionClienteDto(
        int ClienteId, string Nombre, string? Direccion, string? Localidad,
        string? DomicilioEntrega, string? LocalidadEntrega, string? MapeoLink);
    public async Task<UbicacionClienteDto?> GetUbicacionClienteAsync(int clienteId)
    {
        try { return await _http.GetFromJsonAsync<UbicacionClienteDto>($"/api/cafe/clientes/{clienteId}/ubicacion"); }
        catch { return null; }
    }

    // 2026-10-08: último comprobante emitido (VentaId 0 = nunca se le emitió nada). EmitidoAr ya viene en hora argentina.
    public record UltimoComprobanteDto(int VentaId, DateTime EmitidoAr, string? Numero, string? Tipo);
    public async Task<UltimoComprobanteDto?> GetUltimoComprobanteClienteAsync(int clienteId)
    {
        try { return await _http.GetFromJsonAsync<UltimoComprobanteDto>($"/api/cafe/clientes/{clienteId}/ultimo-comprobante"); }
        catch { return null; }
    }

    public async Task<FichaChatDto?> GetFichaChatAsync(int clienteId)
    {
        try { return await _http.GetFromJsonAsync<FichaChatDto>($"/api/cafe/clientes/{clienteId}/ficha-chat"); }
        catch { return null; }
    }

    // ===== 2026-08-21: MODO MELI — la ficha del comprador de MercadoLibre dentro del chat =====
    public record MeliFichaMatchDto(
        long BuyerId, string? Nickname, string? Nombre, string? Telefono, string? Ciudad, string? Provincia,
        int Compras, decimal TotalGastado, DateTime? UltimaCompra, string? UltimoItem, string PorQue);

    public record MeliFichaCompraDto(
        long OrderId, long? PackId, DateTime? Fecha, string Items, int Cantidad, decimal Total,
        string? Cuenta, string EstadoTexto, string? Seguimiento, string? TipoEnvio,
        DateTime? Entregado, DateTime? EstimadaHasta, string? Thumbnail, string? Permalink,
        string? ItemId, string RespuestaSugerida,
        string? DomicilioEntrega, string? ComentarioEntrega, string? MapsLink,
        string? EntregadoPor, string? RepartidorAsignado);

    public record MeliPreguntaDto(
        int Id, string ItemId, string? ItemTitulo, string? Thumbnail, string Texto,
        string? Respuesta, bool Contestada, DateTime Fecha, DateTime? FechaRespuesta,
        string? Cuenta, string? Permalink, decimal? Precio, int? Stock, string? EstadoPubli);

    public record MeliPublicacionDto(
        string ItemId, string Titulo, decimal Precio, int Stock, string EstadoTexto,
        string? Sku, string? Thumbnail, string? Permalink, string? Cuenta, string? TipoEnvio,
        int Vendidos, string? RespuestaSugerida);

    public record MeliUsuarioAtadoDto(long BuyerId, string? Nickname, DateTime CreatedAt, string? CreatedBy);

    public record MeliFichaDto(
        long BuyerId, string? Nickname, string? Nombre, string? Telefono, string? Direccion,
        string? Ciudad, string? Provincia, string? CodigoPostal, int Compras, decimal TotalGastado,
        DateTime? PrimeraCompra, DateTime? UltimaCompra,
        int? ClienteVinculadoId, string? ClienteVinculadoNombre,
        List<MeliFichaCompraDto> UltimasCompras, string? Aviso,
        List<MeliPreguntaDto> Preguntas, string? PerfilUrl);

    /// <summary>Buscador de una sola caja: usuario de MeLi, nombre, teléfono, número de venta o código MLA.</summary>
    public async Task<List<MeliFichaMatchDto>> BuscarMeliFichaAsync(string q)
    {
        try { return await _http.GetFromJsonAsync<List<MeliFichaMatchDto>>($"/api/meli/ficha/buscar?q={Uri.EscapeDataString(q)}") ?? new(); }
        catch { return new(); }
    }

    public async Task<MeliFichaDto?> GetMeliFichaAsync(long buyerId)
    {
        try { return await _http.GetFromJsonAsync<MeliFichaDto>($"/api/meli/ficha/{buyerId}"); }
        catch { return null; }
    }

    public record MeliAvisoDto(long BuyerId, string? Nickname, int Compras, DateTime? UltimaCompra,
        int PedidosEnCurso, int PreguntasSinContestar, bool Guardado, string Texto);

    /// <summary>El cartelito de arriba del chat: si el que escribe es comprador de MercadoLibre.
    /// Devuelve null cuando no lo reconocemos (que es lo normal en la mayoría de los chats).</summary>
    public async Task<MeliAvisoDto?> GetMeliAvisoAsync(string numero)
    {
        try { return await _http.GetFromJsonAsync<MeliAvisoDto?>($"/api/meli/ficha/aviso?numero={Uri.EscapeDataString(numero)}"); }
        catch { return null; }
    }

    /// <summary>La publicación como está hoy: precio, stock y si está activa o pausada.</summary>
    public async Task<MeliPublicacionDto?> GetMeliPublicacionAsync(string itemId)
    {
        try { return await _http.GetFromJsonAsync<MeliPublicacionDto>($"/api/meli/ficha/publicacion/{Uri.EscapeDataString(itemId)}"); }
        catch { return null; }
    }

    /// <summary>Los usuarios de MercadoLibre ya atados a este teléfono de WhatsApp.</summary>
    public async Task<List<MeliUsuarioAtadoDto>> GetMeliUsuariosDelTelefonoAsync(string numero)
    {
        try { return await _http.GetFromJsonAsync<List<MeliUsuarioAtadoDto>>($"/api/meli/ficha/por-telefono?numero={Uri.EscapeDataString(numero)}") ?? new(); }
        catch { return new(); }
    }

    /// <summary>Deja el usuario de MeLi atado a este teléfono (para que la ficha se abra sola).</summary>
    public async Task<(bool ok, string? error)> AsociarMeliUsuarioTelefonoAsync(long buyerId, string numero, string? nickname, string? quien)
    {
        try
        {
            var url = $"/api/meli/ficha/{buyerId}/asociar-telefono?numero={Uri.EscapeDataString(numero)}";
            if (!string.IsNullOrWhiteSpace(nickname)) url += $"&nickname={Uri.EscapeDataString(nickname)}";
            if (!string.IsNullOrWhiteSpace(quien)) url += $"&quien={Uri.EscapeDataString(quien)}";
            var resp = await _http.PostAsync(url, null);
            return resp.IsSuccessStatusCode ? (true, null) : (false, await ExtraerError(resp));
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    /// <summary>Suelta el usuario de MeLi de este teléfono.</summary>
    public async Task<bool> DesasociarMeliUsuarioTelefonoAsync(long buyerId, string numero)
    {
        try { return (await _http.DeleteAsync($"/api/meli/ficha/{buyerId}/asociar-telefono?numero={Uri.EscapeDataString(numero)}")).IsSuccessStatusCode; }
        catch { return false; }
    }

    /// <summary>Deja atado el comprador de MeLi al cliente del sistema (para reconocerlo la próxima vez).</summary>
    public async Task<(bool ok, string? error)> VincularMeliBuyerAsync(long buyerId, int clienteId, string? nickname)
    {
        try
        {
            var url = $"/api/meli/ficha/{buyerId}/vincular/{clienteId}";
            if (!string.IsNullOrWhiteSpace(nickname)) url += $"?nickname={Uri.EscapeDataString(nickname)}";
            var resp = await _http.PostAsync(url, null);
            if (resp.IsSuccessStatusCode) return (true, null);
            return (false, await ExtraerError(resp));
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public record TwReaccionResp(bool Ok, bool Removed, bool EnviadaAlCliente);
    public async Task<TwReaccionResp?> ToggleReaccionAsync(int mensajeId, string emoji, string? firma = null)
    {
        var resp = await _http.PostAsJsonAsync("/api/whatsapp/twilio/reacciones", new { MensajeId = mensajeId, Emoji = emoji, Firma = firma });
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadFromJsonAsync<TwReaccionResp>();
    }

    /// <summary>Borra una conversación completa del sistema (el chat del cliente no se toca).</summary>
    public async Task<bool> BorrarTwConversacionAsync(string numero)
        => (await _http.DeleteAsync($"/api/whatsapp/twilio/conversaciones?numero={Uri.EscapeDataString(numero)}")).IsSuccessStatusCode;

    public record TwUploadResp(string Token, string Url, string OriginalFilename, long SizeBytes, string ContentType, DateTime ExpiresAt);
    public async Task<(TwUploadResp? resp, string? error)> UploadTwArchivoAsync(System.IO.Stream stream, string filename, string contentType)
    {
        try
        {
            using var content = new MultipartFormDataContent();
            var file = new StreamContent(stream);
            file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(string.IsNullOrEmpty(contentType) ? "application/octet-stream" : contentType);
            content.Add(file, "file", filename);
            var resp = await _http.PostAsync("/api/whatsapp/twilio/upload", content);
            if (resp.IsSuccessStatusCode)
            {
                var dto = await resp.Content.ReadFromJsonAsync<TwUploadResp>();
                return (dto, null);
            }
            string err = "Error subiendo archivo";
            try { using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync()); if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err; } catch { }
            return (null, err);
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    // ── Catálogos permanentes (PDF/documentos/imágenes) ──
    public record TwCatalogoResp(int Id, string OriginalFilename, long SizeBytes, string ContentType, DateTime CreatedAt);
    public async Task<(TwCatalogoResp? resp, string? error)> UploadTwCatalogoAsync(System.IO.Stream stream, string filename, string contentType)
    {
        try
        {
            using var content = new MultipartFormDataContent();
            var file = new StreamContent(stream);
            file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(string.IsNullOrEmpty(contentType) ? "application/octet-stream" : contentType);
            content.Add(file, "file", filename);
            var resp = await _http.PostAsync("/api/whatsapp/twilio/catalogo-upload", content);
            if (resp.IsSuccessStatusCode)
                return (await resp.Content.ReadFromJsonAsync<TwCatalogoResp>(), null);
            string err = "Error subiendo catálogo";
            try { using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync()); if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err; } catch { }
            return (null, err);
        }
        catch (Exception ex) { return (null, ex.Message); }
    }

    // ── 2026-11-18: botón "Listas" de la barra (listas de precios + catálogos) ──
    public record LcItemDto(string Tipo, int Id, string Nombre, string Detalle, DateTime Fecha, string Extension);
    public record LcTodoDto(List<LcItemDto> Listas, List<LcItemDto> Catalogos);
    public record LcMailSugeridoDto(string Cliente, string Email);
    public static string LcArchivoUrl(string tipo, int id, bool descargar) => $"/api/listas-catalogos/{tipo}/{id}/archivo{(descargar ? "?descargar=1" : "")}";
    public async Task<LcTodoDto?> GetListasCatalogosAsync()
    {
        try { return await _http.GetFromJsonAsync<LcTodoDto>("/api/listas-catalogos"); } catch { return null; }
    }
    public async Task<List<LcMailSugeridoDto>> GetLcMailsAsync(string q)
    {
        try { return await _http.GetFromJsonAsync<List<LcMailSugeridoDto>>($"/api/listas-catalogos/mails?q={Uri.EscapeDataString(q)}") ?? new(); } catch { return new(); }
    }
    public async Task<(bool ok, string? error)> EnviarLcMailAsync(string tipo, int id, string para, string? mensaje)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync($"/api/listas-catalogos/{tipo}/{id}/mail", new { Para = para, Mensaje = mensaje });
            if (resp.IsSuccessStatusCode) return (true, null);
            string err = "No se pudo mandar";
            try { using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync()); if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err; } catch { }
            return (false, err);
        }
        catch (Exception ex) { return (false, ex.Message); }
    }
    public async Task<string?> CrearLcLinkAsync(string tipo, int id)
    {
        try
        {
            var resp = await _http.PostAsync($"/api/listas-catalogos/{tipo}/{id}/link", null);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            return doc.RootElement.TryGetProperty("url", out var u) ? u.GetString() : null;
        }
        catch { return null; }
    }

    public async Task<bool> DeleteTwCatalogoAsync(int id)
        => (await _http.DeleteAsync($"/api/whatsapp/twilio/catalogo/{id}")).IsSuccessStatusCode;

    public record TwServerFileDto(string Tipo, int Id, string Label, string? SubLabel, string? Info, DateTime Fecha, string? PreviewUrl = null, string? Icon = null);
    public async Task<List<TwServerFileDto>> GetTwServerFilesAsync(string tipo, string? search = null)
    {
        try
        {
            var url = $"/api/whatsapp/twilio/server-files?tipo={Uri.EscapeDataString(tipo)}";
            if (!string.IsNullOrWhiteSpace(search)) url += $"&search={Uri.EscapeDataString(search)}";
            var resp = await _http.GetAsync(url);
            if (!resp.IsSuccessStatusCode) return new();
            return await resp.Content.ReadFromJsonAsync<List<TwServerFileDto>>() ?? new();
        }
        catch { return new(); }
    }

    // 2026-08-06: aviso de venta a internos → resumen con 3 botones (comprobante/cuenta corriente/detalle).
    // Si el aviso está apagado en la config, el backend cae solo al PDF entero de siempre.
    public async Task<(bool ok, string? error)> SendVentaAvisoAsync(string numero, int ventaId, string? lineaPhoneId = null)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync("/api/whatsapp/twilio/send-venta-aviso",
                new { Numero = numero, VentaId = ventaId, LineaPhoneId = lineaPhoneId });
            if (resp.IsSuccessStatusCode) return (true, null);
            string err = "Error";
            try { using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync()); if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err; } catch { }
            return (false, err);
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    // 2026-08-06: interruptor on/off del aviso de venta a internos (⚙️ WhatsApp → "Mensajes del bot").
    public async Task<bool> GetVentaAvisoEnabledAsync()
    {
        try
        {
            var resp = await _http.GetAsync("/api/whatsapp/pedidos/venta-aviso-config");
            if (!resp.IsSuccessStatusCode) return true; // ante la duda, prendido (default)
            using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            return !doc.RootElement.TryGetProperty("enabled", out var e) || e.GetBoolean();
        }
        catch { return true; }
    }

    public async Task<(bool ok, string? error)> SetVentaAvisoEnabledAsync(bool enabled)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync("/api/whatsapp/pedidos/venta-aviso-config", new { Enabled = enabled });
            if (resp.IsSuccessStatusCode) return (true, null);
            return (false, "Error al guardar");
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    /// <summary>2026-08-26: arma el archivo del servidor (recibo, venta, lista…) y devuelve su
    /// dirección SIN mandarlo. Lo usa el programador: agenda el adjunto ya resuelto, y de ahí en
    /// más el robot lo manda igual que a un archivo subido con el clip.</summary>
    public async Task<(bool ok, string? error, string? mediaUrl, string? filename)> PrepararTwServerFileAsync(string numero, string tipo, int id, string? lineaPhoneId = null)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync("/api/whatsapp/twilio/send-server-file",
                new { Numero = numero, Tipo = tipo, Id = id, Caption = (string?)null, LineaPhoneId = lineaPhoneId, SoloPreparar = true });
            var body = await resp.Content.ReadAsStringAsync();
            using var doc = System.Text.Json.JsonDocument.Parse(body);
            if (resp.IsSuccessStatusCode)
            {
                var url = doc.RootElement.TryGetProperty("mediaUrl", out var u) ? u.GetString() : null;
                var fn = doc.RootElement.TryGetProperty("filename", out var f) ? f.GetString() : null;
                if (string.IsNullOrWhiteSpace(url)) return (false, "El servidor no devolvió el archivo", null, null);
                return (true, null, url, fn);
            }
            var err = doc.RootElement.TryGetProperty("error", out var e) ? e.GetString() ?? "Error" : "Error";
            return (false, err, null, null);
        }
        catch (Exception ex) { return (false, ex.Message, null, null); }
    }

    public async Task<(bool ok, string? error)> SendTwServerFileAsync(string numero, string tipo, int id, string? caption, string? lineaPhoneId = null)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync("/api/whatsapp/twilio/send-server-file",
                new { Numero = numero, Tipo = tipo, Id = id, Caption = caption, LineaPhoneId = lineaPhoneId });
            if (resp.IsSuccessStatusCode) return (true, null);
            string err = "Error";
            try { using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync()); if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err; } catch { }
            return (false, err);
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public async Task<(bool ok, string? error)> SendTwMediaAsync(string numero, string mediaUrl, string? caption, string? originalFilename, string? lineaPhoneId = null)
    {
        try
        {
            var resp = await _http.PostAsJsonAsync("/api/whatsapp/twilio/send-media",
                new { Numero = numero, MediaUrl = mediaUrl, Caption = caption, OriginalFilename = originalFilename, LineaPhoneId = lineaPhoneId });
            if (resp.IsSuccessStatusCode) return (true, null);
            string err = "Error";
            try { using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync()); if (doc.RootElement.TryGetProperty("error", out var e)) err = e.GetString() ?? err; } catch { }
            return (false, err);
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    // ───────── Contadora: ventas por jurisdiccion (Ingresos Brutos) ─────────
    public async Task<ContadoraJurisdiccionDto?> GetVentasJurisdiccionAsync(DateTime? desde, DateTime? hasta)
    {
        var qs = new List<string>();
        if (desde.HasValue) qs.Add($"desde={desde.Value:yyyy-MM-dd}");
        if (hasta.HasValue) qs.Add($"hasta={hasta.Value:yyyy-MM-dd}");
        var url = "/api/contadora/jurisdiccion" + (qs.Count > 0 ? "?" + string.Join("&", qs) : "");
        return await GetAsync<ContadoraJurisdiccionDto>(url);
    }

    public async Task<ContadoraBackfillResultDto?> BackfillProvinciasAsync(int lote = 150)
        => await PostAsync<ContadoraBackfillResultDto>($"/api/contadora/backfill-provincias?lote={lote}", new { });

    // ───────── Contadora etapa 2: Libro IVA Ventas ─────────
    private static string ContadoraQs(DateTime? desde, DateTime? hasta, string? empresa, int? puntoVenta, string? letra, string? provincia, string? search)
    {
        var qs = new List<string>();
        if (desde.HasValue) qs.Add($"desde={desde.Value:yyyy-MM-dd}");
        if (hasta.HasValue) qs.Add($"hasta={hasta.Value:yyyy-MM-dd}");
        if (!string.IsNullOrWhiteSpace(empresa)) qs.Add($"empresa={Uri.EscapeDataString(empresa)}");
        if (puntoVenta.HasValue) qs.Add($"puntoVenta={puntoVenta.Value}");
        if (!string.IsNullOrWhiteSpace(letra)) qs.Add($"letra={Uri.EscapeDataString(letra)}");
        if (!string.IsNullOrWhiteSpace(provincia)) qs.Add($"provincia={Uri.EscapeDataString(provincia)}");
        if (!string.IsNullOrWhiteSpace(search)) qs.Add($"search={Uri.EscapeDataString(search)}");
        return qs.Count > 0 ? "?" + string.Join("&", qs) : "";
    }

    public async Task<List<ContadoraEmpresaDto>?> GetContadoraEmpresasAsync()
        => await GetAsync<List<ContadoraEmpresaDto>>("/api/contadora/empresas");

    public async Task<ContadoraBackfillResultDto?> BackfillFacturasAsync(int lote = 120)
        => await PostAsync<ContadoraBackfillResultDto>($"/api/contadora/backfill-facturas?lote={lote}", new { });

    /// <summary>Dispara el robot en el servidor (provincias + facturas). Corre en segundo plano.</summary>
    public async Task<bool> RunContadoraRobotAsync()
    {
        try { await PostAsync<object>("/api/contadora/run-robot", new { }); return true; }
        catch { return false; }
    }

    public async Task<ContadoraLibroIvaDto?> GetLibroIvaAsync(DateTime? desde, DateTime? hasta, string? empresa, int? puntoVenta, string? letra, string? provincia, string? search)
        => await GetAsync<ContadoraLibroIvaDto>("/api/contadora/libro-iva" + ContadoraQs(desde, hasta, empresa, puntoVenta, letra, provincia, search));

    public async Task<ContadoraFacturasPageDto?> GetContadoraFacturasAsync(DateTime? desde, DateTime? hasta, string? empresa, int? puntoVenta, string? letra, string? provincia, string? search, int page = 1, int pageSize = 50)
    {
        var qs = ContadoraQs(desde, hasta, empresa, puntoVenta, letra, provincia, search);
        qs += (qs.Length > 0 ? "&" : "?") + $"page={page}&pageSize={pageSize}";
        return await GetAsync<ContadoraFacturasPageDto>("/api/contadora/facturas" + qs);
    }

    // ───────── Contadora etapa 3: importar reporte oficial de MeLi (con notas de credito) ─────────

    /// <summary>Importa los .xlsx que ya estan en la subcarpeta de la Carpeta Compartida.</summary>
    public async Task<ContadoraImportResultDto?> ImportarReporteCarpetaAsync(string? subcarpeta = null)
    {
        var url = "/api/contadora/importar-reporte-carpeta" + (string.IsNullOrWhiteSpace(subcarpeta) ? "" : "?subcarpeta=" + Uri.EscapeDataString(subcarpeta));
        return await PostAsync<ContadoraImportResultDto>(url, new { });
    }

    /// <summary>Importa archivos de reporte subidos por el usuario (multipart).</summary>
    public async Task<(ContadoraImportResultDto? result, string? error)> ImportarReporteArchivosAsync(IEnumerable<(string name, Stream stream)> archivos)
    {
        await SetAuthHeaderAsync();
        using var content = new MultipartFormDataContent();
        foreach (var f in archivos)
        {
            var sc = new StreamContent(f.stream);
            sc.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
            content.Add(sc, "archivos", f.name);
        }
        var resp = await _http.PostAsync("/api/contadora/importar-reporte", content);
        if (!resp.IsSuccessStatusCode)
        {
            var body = await resp.Content.ReadAsStringAsync();
            return (null, $"HTTP {(int)resp.StatusCode}: {body}");
        }
        var data = await resp.Content.ReadFromJsonAsync<ContadoraImportResultDto>();
        return (data, null);
    }

    private static string ConOrigen(string qs, string? origen)
        => string.IsNullOrWhiteSpace(origen) ? qs : qs + (qs.Length > 0 ? "&" : "?") + "origen=" + Uri.EscapeDataString(origen);

    public async Task<ContadoraReporteResumenDto?> GetContadoraReporteResumenAsync(DateTime? desde, DateTime? hasta, string? empresa, int? puntoVenta, string? letra, string? provincia, string? search, string? origen = null)
        => await GetAsync<ContadoraReporteResumenDto>("/api/contadora/reporte/resumen" + ConOrigen(ContadoraQs(desde, hasta, empresa, puntoVenta, letra, provincia, search), origen));

    public async Task<List<ContadoraCargaDto>?> GetContadoraReporteCargasAsync(string? empresa = null, string? origen = null)
    {
        var qs = string.IsNullOrWhiteSpace(empresa) ? "" : "?empresa=" + Uri.EscapeDataString(empresa);
        return await GetAsync<List<ContadoraCargaDto>>("/api/contadora/reporte/cargas" + ConOrigen(qs, origen));
    }

    public async Task<List<ContadoraEmpresaDto>?> GetContadoraReporteEmpresasAsync()
        => await GetAsync<List<ContadoraEmpresaDto>>("/api/contadora/reporte/empresas");

    public async Task<List<string>?> GetContadoraReporteProvinciasAsync()
        => await GetAsync<List<string>>("/api/contadora/reporte/provincias");

    /// <summary>Trae al Libro IVA las facturas propias del sistema (AFIP).</summary>
    public async Task<ContadoraImportResultDto?> SincronizarSistemaAsync()
        => await PostAsync<ContadoraImportResultDto>("/api/contadora/sincronizar-sistema", new { });

    public async Task<ContadoraComprobantesPageDto?> GetContadoraReporteComprobantesAsync(DateTime? desde, DateTime? hasta, string? empresa, int? puntoVenta, string? letra, string? provincia, string? search, int page = 1, int pageSize = 50, string? origen = null)
    {
        var qs = ContadoraQs(desde, hasta, empresa, puntoVenta, letra, provincia, search);
        qs += (qs.Length > 0 ? "&" : "?") + $"page={page}&pageSize={pageSize}";
        return await GetAsync<ContadoraComprobantesPageDto>("/api/contadora/reporte/comprobantes" + ConOrigen(qs, origen));
    }

    // ───────── Contadora: COMPRAS (AFIP recibidos) + BALANZA ─────────

    public async Task<ContadoraImportResultDto?> ImportarComprasCarpetaAsync(string? subcarpeta = null)
        => await PostAsync<ContadoraImportResultDto>("/api/contadora/importar-compras-carpeta" + (string.IsNullOrWhiteSpace(subcarpeta) ? "" : "?subcarpeta=" + Uri.EscapeDataString(subcarpeta)), new { });

    public async Task<(ContadoraImportResultDto? result, string? error)> ImportarComprasArchivosAsync(IEnumerable<(string name, Stream stream)> archivos)
    {
        await SetAuthHeaderAsync();
        using var content = new MultipartFormDataContent();
        foreach (var f in archivos)
        {
            var sc = new StreamContent(f.stream);
            sc.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
            content.Add(sc, "archivos", f.name);
        }
        var resp = await _http.PostAsync("/api/contadora/importar-compras", content);
        if (!resp.IsSuccessStatusCode) return (null, $"HTTP {(int)resp.StatusCode}: {await resp.Content.ReadAsStringAsync()}");
        return (await resp.Content.ReadFromJsonAsync<ContadoraImportResultDto>(), null);
    }

    public async Task<ContadoraImportResultDto?> ImportarVentasAfipCarpetaAsync(string? subcarpeta = null)
        => await PostAsync<ContadoraImportResultDto>("/api/contadora/importar-ventas-afip-carpeta" + (string.IsNullOrWhiteSpace(subcarpeta) ? "" : "?subcarpeta=" + Uri.EscapeDataString(subcarpeta)), new { });

    public async Task<ContadoraImportResultDto?> SincronizarMeliApiAsync()
        => await PostAsync<ContadoraImportResultDto>("/api/contadora/sincronizar-meli-api", new { });

    public async Task<ContadoraImportResultDto?> ImportarScrapeAfipAsync()
        => await PostAsync<ContadoraImportResultDto>("/api/contadora/importar-scrape-afip", new { });

    public async Task<ContadoraPdfResultDto?> ProcesarFacturasPdfAsync(string? subcarpeta = null)
        => await PostAsync<ContadoraPdfResultDto>("/api/contadora/procesar-facturas-pdf" + (string.IsNullOrWhiteSpace(subcarpeta) ? "" : "?subcarpeta=" + Uri.EscapeDataString(subcarpeta)), new { });

    public async Task<ConfigCorreoDto?> GetConfigCorreoAsync()
        => await GetAsync<ConfigCorreoDto>("/api/contadora/config-correo");

    public async Task<bool> GuardarConfigCorreoAsync(string host, int port, string usuario, string? password, string? carpeta, bool activo)
        => await PostAsync<object>("/api/contadora/config-correo", new { host, port, usuario, password, carpeta, activo }) is not null;

    public async Task<ContadoraPdfResultDto?> RevisarCorreoAsync()
        => await PostAsync<ContadoraPdfResultDto>("/api/contadora/revisar-correo", new { });

    /// <summary>Baja de MercadoLibre las facturas de compra y las matchea. Cliente de timeout largo (baja varios PDF).</summary>
    public async Task<ContadoraPdfResultDto?> BajarFacturasMeliAsync()
    {
        var resp = await _httpLong.PostAsJsonAsync("/api/contadora/bajar-facturas-meli", new { });
        if (resp.StatusCode == HttpStatusCode.Unauthorized) { await HandleUnauthorizedAsync(); return null; }
        await ThrowIfErrorAsync(resp);
        return await resp.Content.ReadFromJsonAsync<ContadoraPdfResultDto>();
    }

    /// <summary>Arranca (en segundo plano) la puesta al día de ARCA de los últimos N meses. Contesta al instante.</summary>
    public async Task<bool> PonerseAlDiaArcaAsync(int meses = 12)
        => await PostAsync<object>($"/api/contadora/ponerse-al-dia-arca?meses={meses}", new { }) is not null;

    public async Task<(ContadoraImportResultDto? result, string? error)> ImportarVentasAfipArchivosAsync(IEnumerable<(string name, Stream stream)> archivos)
    {
        await SetAuthHeaderAsync();
        using var content = new MultipartFormDataContent();
        foreach (var f in archivos)
        {
            var sc = new StreamContent(f.stream);
            sc.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
            content.Add(sc, "archivos", f.name);
        }
        var resp = await _http.PostAsync("/api/contadora/importar-ventas-afip", content);
        if (!resp.IsSuccessStatusCode) return (null, $"HTTP {(int)resp.StatusCode}: {await resp.Content.ReadAsStringAsync()}");
        return (await resp.Content.ReadFromJsonAsync<ContadoraImportResultDto>(), null);
    }

    private static string ComprasQs(DateTime? desde, DateTime? hasta, string? empresa, string? search)
    {
        var qs = new List<string>();
        if (desde.HasValue) qs.Add($"desde={desde.Value:yyyy-MM-dd}");
        if (hasta.HasValue) qs.Add($"hasta={hasta.Value:yyyy-MM-dd}");
        if (!string.IsNullOrWhiteSpace(empresa)) qs.Add($"empresa={Uri.EscapeDataString(empresa)}");
        if (!string.IsNullOrWhiteSpace(search)) qs.Add($"search={Uri.EscapeDataString(search)}");
        return qs.Count > 0 ? "?" + string.Join("&", qs) : "";
    }

    public async Task<ContadoraReporteResumenDto?> GetContadoraComprasResumenAsync(DateTime? desde, DateTime? hasta, string? empresa, string? search)
        => await GetAsync<ContadoraReporteResumenDto>("/api/contadora/compras/resumen" + ComprasQs(desde, hasta, empresa, search));

    public async Task<ContadoraComprobantesPageDto?> GetContadoraComprasComprobantesAsync(DateTime? desde, DateTime? hasta, string? empresa, string? search, int page = 1, int pageSize = 50, string? estadoPago = null, bool soloSinPdf = false)
    {
        var qs = ComprasQs(desde, hasta, empresa, search);
        qs += (qs.Length > 0 ? "&" : "?") + $"page={page}&pageSize={pageSize}";
        if (!string.IsNullOrWhiteSpace(estadoPago)) qs += "&estadoPago=" + Uri.EscapeDataString(estadoPago);
        if (soloSinPdf) qs += "&soloSinPdf=true";
        return await GetAsync<ContadoraComprobantesPageDto>("/api/contadora/compras/comprobantes" + qs);
    }

    public async Task<ContadoraBalanzaDto?> GetContadoraBalanzaAsync(DateTime? desde, DateTime? hasta, string? empresa)
    {
        var qs = new List<string>();
        if (desde.HasValue) qs.Add($"desde={desde.Value:yyyy-MM-dd}");
        if (hasta.HasValue) qs.Add($"hasta={hasta.Value:yyyy-MM-dd}");
        if (!string.IsNullOrWhiteSpace(empresa)) qs.Add($"empresa={Uri.EscapeDataString(empresa)}");
        return await GetAsync<ContadoraBalanzaDto>("/api/contadora/balanza" + (qs.Count > 0 ? "?" + string.Join("&", qs) : ""));
    }

    // ── Pagos de facturas de COMPRA (cuenta corriente de proveedores con CAE) ──
    public async Task<ContadoraFacturaPagosDto?> GetContadoraPagosCompraAsync(string idComprobante)
        => await GetAsync<ContadoraFacturaPagosDto>("/api/contadora/compras/pagos?id=" + Uri.EscapeDataString(idComprobante));

    public async Task<RegistrarPagoResultDto?> RegistrarPagoCompraAsync(RegistrarPagoCompraRequest req)
        => await PostAsync<RegistrarPagoResultDto>("/api/contadora/compras/pago", req);

    public async Task<ContadoraFacturaPagosDto?> AnularPagoCompraAsync(int pagoId)
        => await PostAsync<ContadoraFacturaPagosDto>($"/api/contadora/compras/pago/{pagoId}/anular", new { });

    public async Task<ContadoraDeudaProveedoresDto?> GetContadoraDeudaProveedoresAsync(DateTime? desde, DateTime? hasta, string? empresa, bool soloConDeuda = true)
    {
        var qs = ComprasQs(desde, hasta, empresa, null);
        qs += (qs.Length > 0 ? "&" : "?") + $"soloConDeuda={(soloConDeuda ? "true" : "false")}";
        return await GetAsync<ContadoraDeudaProveedoresDto>("/api/contadora/compras/deuda-proveedores" + qs);
    }

    // ── Cruce banco (Galicia) ↔ facturas de compra ──
    public async Task<List<FacturaCompraImpagaDto>?> GetFacturasImpagasProveedorAsync(string cuit)
        => await GetAsync<List<FacturaCompraImpagaDto>>("/api/contadora/compras/impagas-proveedor?cuit=" + Uri.EscapeDataString(cuit));

    public async Task<PagoBancoResultDto?> PagarComprasDesdeBancoAsync(int extractoMovId, List<string> idComprobantes, Dictionary<string, decimal>? importes = null)
        => await PostAsync<PagoBancoResultDto>("/api/contadora/compras/pagar-desde-banco",
            new { extractoMovId, idComprobantes, importes });

    public async Task<List<PagoBancoMovDto>?> GetPagosBancoAsync(IEnumerable<int> movIds)
        => await GetAsync<List<PagoBancoMovDto>>("/api/contadora/compras/pagos-banco?movIds=" + Uri.EscapeDataString(string.Join(",", movIds)));

    public async Task<bool> DesasociarPagoBancoAsync(int movId)
        => await PostAsync<object>($"/api/contadora/compras/desasociar-banco/{movId}", new { }) is not null;

    public async Task<List<CrucePropuestoDto>?> GetCruceBancoPreviewAsync()
        => await GetAsync<List<CrucePropuestoDto>>("/api/contadora/compras/cruce-banco/preview");

    public async Task<PagoBancoResultDto?> AplicarCruceBancoAsync(List<CruceAplicarItem> items)
        => await PostAsync<PagoBancoResultDto>("/api/contadora/compras/cruce-banco/aplicar", items);

    // ── Poner al día (migración) ──
    public async Task<int> GetMigracionCountAsync()
        => (await GetAsync<MigracionInfoDto>("/api/contadora/compras/migracion-info"))?.Cantidad ?? 0;

    public async Task<PagoBancoResultDto?> PonerAlDiaAsync()
        => await PostAsync<PagoBancoResultDto>("/api/contadora/compras/poner-al-dia", new { });

    public async Task<bool> DeshacerMigracionAsync()
        => await PostAsync<object>("/api/contadora/compras/deshacer-migracion", new { }) is not null;

    public class MigracionInfoDto { public int Cantidad { get; set; } }

    public async Task<List<ContadoraRetencionDto>?> GetContadoraRetencionesAsync(string empresa)
        => await GetAsync<List<ContadoraRetencionDto>>("/api/contadora/retenciones?empresa=" + Uri.EscapeDataString(empresa));

    public async Task<bool> GuardarRetencionAsync(string empresa, int anio, int mes, decimal monto, string? nota)
    {
        var r = await PostAsync<object>("/api/contadora/retenciones", new { empresa, anio, mes, monto, nota });
        return r is not null;
    }

    public async Task<ContadoraControlDto?> GetContadoraControlAsync(DateTime? desde, DateTime? hasta, string? empresa = null)
    {
        var qs = new List<string>();
        if (desde.HasValue) qs.Add($"desde={desde.Value:yyyy-MM-dd}");
        if (hasta.HasValue) qs.Add($"hasta={hasta.Value:yyyy-MM-dd}");
        if (!string.IsNullOrWhiteSpace(empresa)) qs.Add($"empresa={Uri.EscapeDataString(empresa)}");
        return await GetAsync<ContadoraControlDto>("/api/contadora/control" + (qs.Count > 0 ? "?" + string.Join("&", qs) : ""));
    }

    // ===== Centro de Automatizaciones (2026-07-23) =====
    public record AutoPersonaDto(int Id, string Nombre, long? TelegramChatId, string? WhatsAppNumero, string? Email, bool Activo);
    public record AutoAvisoDto(string Key, string Nombre, string Descripcion, bool Enabled, string Dias, int Hora,
        bool CanalCampanita, bool CanalTelegram, bool CanalWhatsApp, bool CanalEmail,
        List<int> Destinatarios, DateTime? LastRunAt, bool? LastRunOk, string? LastRunDetalle, string? LineaPhoneId = null);
    public record AutoRespondedorDto(string Key, string Nombre, string Descripcion, bool Enabled, string? LinkConfig);
    // 2026-08-03: línea de WhatsApp elegible para "sale desde" (PhoneId de Meta + número visible + nombre lindo).
    public record AutoLineaDto(string PhoneId, string Numero, string? Nombre);
    // 2026-08-03: menú interno de empleados por WhatsApp (palabra clave por persona → opciones).
    public record AutoMenuEmpleadoDto(int Id, string Codigo, string Nombre, bool OpStock, bool OpPrecios,
        bool OpPedidos, bool OpSaldos, bool OpFacturas, string? SoloDesdeNumero, bool Activo);
    public record AutoMenuEmpleadoUpsert(string Codigo, string Nombre, bool OpStock, bool OpPrecios,
        bool OpPedidos, bool OpSaldos, bool OpFacturas, string? SoloDesdeNumero, bool Activo);
    public record AutomatizacionesDto(List<AutoPersonaDto> Personas, List<AutoAvisoDto> Avisos, List<AutoRespondedorDto> Respondedores, List<AutoLineaDto>? Lineas = null, List<AutoMenuEmpleadoDto>? MenuEmpleados = null);
    public record AutoPersonaUpsert(string Nombre, long? TelegramChatId, string? WhatsAppNumero, string? Email, bool Activo);
    public record AutoAvisoConfigReq(bool Enabled, string Dias, int Hora,
        bool CanalCampanita, bool CanalTelegram, bool CanalWhatsApp, bool CanalEmail, List<int> Destinatarios, string? LineaPhoneId = null);

    public async Task<AutomatizacionesDto?> GetAutomatizacionesAsync()
        => await GetAsync<AutomatizacionesDto>("/api/automatizaciones");
    /// <summary>2026-07-24: lista de personas (para el selector "copia por WhatsApp" al emitir venta).</summary>
    public async Task<List<AutoPersonaDto>> GetAutoPersonasAsync()
        => await GetAsync<List<AutoPersonaDto>>("/api/automatizaciones/personas") ?? new();
    public async Task<bool> SaveAutoPersonaAsync(int? id, AutoPersonaUpsert p)
        => (await _http.PostAsJsonAsync(id.HasValue ? $"/api/automatizaciones/personas/{id}" : "/api/automatizaciones/personas", p)).IsSuccessStatusCode;
    public async Task<bool> SaveAutoAvisoAsync(string key, AutoAvisoConfigReq cfg)
        => (await _http.PostAsJsonAsync($"/api/automatizaciones/avisos/{key}", cfg)).IsSuccessStatusCode;
    public record AutoProbarResp(bool Ok, string? Detalle);
    public async Task<AutoProbarResp?> ProbarAutoAvisoAsync(string key)
    {
        var resp = await _http.PostAsync($"/api/automatizaciones/avisos/{key}/probar", null);
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadFromJsonAsync<AutoProbarResp>();
    }
    public async Task<bool> ToggleAutoRespondedorAsync(string key, bool enabled)
        => (await _http.PostAsJsonAsync($"/api/automatizaciones/respondedores/{key}/toggle", new { Enabled = enabled })).IsSuccessStatusCode;

    // 2026-08-03: menú de empleados por WhatsApp. Guardar devuelve (ok, error) para mostrar
    // mensajes como "ya existe esa palabra clave".
    public async Task<(bool Ok, string? Error)> SaveAutoMenuEmpleadoAsync(int? id, AutoMenuEmpleadoUpsert req)
    {
        var resp = await _http.PostAsJsonAsync(id.HasValue ? $"/api/automatizaciones/menu-empleado/{id}" : "/api/automatizaciones/menu-empleado", req);
        if (resp.IsSuccessStatusCode) return (true, null);
        try { var e = await resp.Content.ReadFromJsonAsync<ErrorResp>(); return (false, e?.Error); }
        catch { return (false, null); }
    }
    public async Task<bool> DeleteAutoMenuEmpleadoAsync(int id)
        => (await _http.DeleteAsync($"/api/automatizaciones/menu-empleado/{id}")).IsSuccessStatusCode;

    // ── 2026-08-13: Avisos de cierre de ventana de WhatsApp (24hs) ──
    public record AvisoVentanaReglaDto(int Id, string Nombre, bool Activa, string? WatchLineaPhoneId, string? SoloNumeros,
        List<int> UmbralesMin, string Destino, string? SaleLineaPhoneId, string Mensaje, List<int> Destinatarios);
    public record AvisoVentanaReglaUpsert(string Nombre, bool Activa, string? WatchLineaPhoneId, string? SoloNumeros,
        List<int> UmbralesMin, string Destino, string? SaleLineaPhoneId, string Mensaje, List<int> Destinatarios);
    public record AvisoVentanaBundleDto(List<AvisoVentanaReglaDto> Reglas, List<AutoLineaDto> Lineas, List<AutoPersonaDto> Personas);

    public async Task<AvisoVentanaBundleDto?> GetAvisoVentanaAsync()
        => await GetAsync<AvisoVentanaBundleDto>("/api/aviso-ventana");

    public async Task<(bool Ok, string? Error)> SaveAvisoVentanaAsync(int? id, AvisoVentanaReglaUpsert r)
    {
        var resp = await (id.HasValue
            ? _http.PutAsJsonAsync($"/api/aviso-ventana/{id}", r)
            : _http.PostAsJsonAsync("/api/aviso-ventana", r));
        if (resp.IsSuccessStatusCode) return (true, null);
        try { var e = await resp.Content.ReadFromJsonAsync<ErrorResp>(); return (false, e?.Error); }
        catch { return (false, null); }
    }
    public async Task<bool> ToggleAvisoVentanaAsync(int id)
        => (await _http.PostAsync($"/api/aviso-ventana/{id}/toggle", null)).IsSuccessStatusCode;
    public async Task<bool> DeleteAvisoVentanaAsync(int id)
        => (await _http.DeleteAsync($"/api/aviso-ventana/{id}")).IsSuccessStatusCode;
    public async Task<AutoProbarResp?> ProbarAvisoVentanaAsync(int id)
    {
        var resp = await _http.PostAsync($"/api/aviso-ventana/{id}/probar", null);
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadFromJsonAsync<AutoProbarResp>();
    }
    public async Task<(int Creadas, string? Detalle)> SeedAvisoVentanaAsync()
    {
        var resp = await _http.PostAsync("/api/aviso-ventana/seed", null);
        if (!resp.IsSuccessStatusCode) return (0, null);
        try { var r = await resp.Content.ReadFromJsonAsync<SeedAvisoVentanaResp>(); return (r?.Creadas ?? 0, r?.Detalle); }
        catch { return (0, null); }
    }
    private record SeedAvisoVentanaResp(int Creadas, string? Detalle);

    // ── 2026-08-31: Panorama (las 4 patas del negocio en una sola pantalla) ──
    // Trae TODO de una: resumen, serie de 12 meses, rankings y avisos. Cambiar de solapa
    // en la pantalla no vuelve a pegarle al servidor; cambiar de periodo si.
    // mes (yyyy-MM) opcional: planta la pantalla en ese mes calendario.
    public async Task<PanoramaDto?> GetPanoramaAsync(string periodo = "mes", int meses = 12, string? mes = null)
    {
        var url = $"/api/panorama?periodo={Uri.EscapeDataString(periodo)}&meses={meses}";
        if (!string.IsNullOrWhiteSpace(mes)) url += $"&mes={Uri.EscapeDataString(mes)}";
        return await GetAsync<PanoramaDto>(url);
    }

    // 2026-11-19: renglón de arriba de Reservas de Alquileres (mes en curso + el que viene).
    public async Task<AlqResumenMesesDto?> GetAlqResumenMesesAsync()
        => await GetAsync<AlqResumenMesesDto>("/api/alquileres/reservas/resumen-meses");

    // 2026-11-19: entregas de un repartidor (al tocar su barra en Logística del Panorama).
    public async Task<List<PanoramaEntregaDto>?> GetPanoramaEntregasAsync(string repartidor, string periodo, string? mes)
    {
        var url = $"/api/panorama/entregas?repartidor={Uri.EscapeDataString(repartidor)}&periodo={Uri.EscapeDataString(periodo)}";
        if (!string.IsNullOrWhiteSpace(mes)) url += $"&mes={Uri.EscapeDataString(mes)}";
        return await GetAsync<List<PanoramaEntregaDto>>(url);
    }

    public async Task<VisitasPaginasDto?> GetVisitasPaginasAsync()
        => await GetAsync<VisitasPaginasDto>("/api/panorama/visitas");

    public async Task<MeliReputacionDto?> GetReputacionMeliAsync()
        => await GetAsync<MeliReputacionDto>("/api/panorama/reputacion-meli");

    // ════════════════════════════════════════════════════════════════════════════════
    // 2026-11-10: Dashboard nuevo (admin) — "Equipo hoy" en rayitas. Mismo endpoint que
    // GetDashboardEquipoAsync, pero además devuelve la hora de cada entrega del día por
    // empleado (EntregasHoras, "HH:mm" hora Argentina) para dibujar los puntitos.
    // Una sola llamada: se lee el JSON una vez y se arma el equipo + las horas.
    // ════════════════════════════════════════════════════════════════════════════════
    private sealed record DashEquipoHorasItem(int NomEmpleadoId, List<string>? EntregasHoras);
    private sealed record DashEquipoHorasResp(List<DashEquipoHorasItem>? Items);

    public async Task<(DashboardEquipoResponse? Equipo, Dictionary<int, List<string>> Horas)> GetDashboardEquipoConHorasAsync()
    {
        var horas = new Dictionary<int, List<string>>();
        var el = await GetAsync<System.Text.Json.JsonElement?>("/api/dashboard/equipo-dia");
        if (el is null) return (null, horas);
        var opts = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
        var equipo = System.Text.Json.JsonSerializer.Deserialize<DashboardEquipoResponse>(el.Value, opts);
        var h = System.Text.Json.JsonSerializer.Deserialize<DashEquipoHorasResp>(el.Value, opts);
        foreach (var it in h?.Items ?? new())
            horas[it.NomEmpleadoId] = it.EntregasHoras ?? new();
        return (equipo, horas);
    }

    // ════════════════════════════════════════════════════════════════════════════════
    // 2026-11-18: interruptor general "📱 Avisos automáticos por WhatsApp" (Mis alertas).
    // Apagado = ningún robot manda WhatsApp; campanita, Telegram y mail siguen igual.
    // Leer: cualquiera con acceso a Mis alertas. Cambiar: solo admin.
    // ════════════════════════════════════════════════════════════════════════════════
    public sealed record WaAvisosAutomaticosDto(bool Prendidos);

    /// <summary>Null si no se pudo leer.</summary>
    public async Task<bool?> GetWaAvisosAutomaticosAsync()
        => (await GetAsync<WaAvisosAutomaticosDto>("/api/mis-alertas/wa-avisos-automaticos"))?.Prendidos;

    public async Task<(bool ok, string? error)> SetWaAvisosAutomaticosAsync(bool prendidos)
    {
        try
        {
            await SetAuthHeaderAsync();
            var resp = await _http.PutAsJsonAsync("/api/mis-alertas/wa-avisos-automaticos", new WaAvisosAutomaticosDto(prendidos));
            if (resp.StatusCode == System.Net.HttpStatusCode.Forbidden) return (false, "Solo el administrador puede cambiar esto.");
            return resp.IsSuccessStatusCode ? (true, null) : (false, await ExtraerError(resp));
        }
        catch (Exception ex) { return (false, ex.Message); }
    }
}

// 2026-08-03: resultado del borrado de cliente.
// Deleted = se borro de verdad. SoftDeleted = no se pudo borrar (tiene movimientos) y quedo Inactivo.
public record DeleteClienteResult(bool Deleted, bool SoftDeleted, string? Message);
public record UnificarClienteItemDto(string Que, int Cantidad);
public record UnificarClientePreviewDto(
    int QuedaId, string QuedaCodigo, string QuedaNombre, decimal QuedaSaldo,
    int OtroId, string OtroCodigo, string OtroNombre, decimal OtroSaldo,
    string? OtroTelefono, string? OtroDomicilio,
    List<UnificarClienteItemDto> Items);
public record UnificarClienteResult(bool Ok, int Movidos, string? Mensaje);

// 2026-09-03: los tres botones de "Traer" del mapa.
// Cuántos hay para traer de cada cosa en ese día (sin traer nada todavía).
public record MapeoTraerEstadoDto(int Flex, int Me1, int Ventas, int Atrasados, string? Dia);
// Qué pasó al traer: cuántas paradas entraron, cuántas quedaron sin ubicación (hay que buscarlas
// a mano en el mapa) y el mensaje listo para mostrarle al usuario.
public record MapeoTraerResult(int Creadas, int SinUbicacion, string? Mensaje);
public record MapeoAutoArmarDto(bool Automatico, string? Ultima);
public record MapeoTraerListaDto(int Flex, int Atrasados, int Me1, List<MapeoTraerItemDto> Items);
public record MapeoTraerItemDto(string Tipo, int Id, string Titulo, string? Direccion, string Detalle, string? OtroDia);
public record MapeoPendientesResp(string? Dia, List<MapeoPendienteDto> Items);
public record MapeoPendienteDto(string Tipo, int Id, string Numero, string Cliente, string? Localidad,
    string? Direccion, bool SinDireccion, string? Detalle, string Estado, DateTime Fecha,
    DateTime? FechaEntrega, int? DiasAtraso, bool ParaHoy,
    int? StopId, DateTime? EnMapaDia, string? Repartidor, string? RepartidorColor,
    List<string>? Lineas = null, decimal? Total = null, string? Nota = null,
    DateTime? Retiro = null, string? Horario = null, DateTime? CargadaAt = null);

// 20/11/2026: isla de novedades del Mapeo
public record MapeoNovedadDto(string Tipo, string Ref, string Titulo, string? Sub, DateTime EntroAt,
    DateTime? Entrega, string EntregaTexto, bool ParaElDia, bool EnMapa, string? Me1Estado = null, string? Detalle = null);
public record MapeoNovedadesResp(string Dia, List<MapeoNovedadDto> Items);

// 18/11/2026: combustible Shell
public record CombustibleCargaDto(int Id, string Placa, string Nombre, string? Vehiculo, string? Estacion, string? Producto,
    DateTime FechaHoraAr, decimal Litros, decimal Importe, decimal? PrecioLitro, int? Odometro,
    int? Anduvo, decimal? Rinde, List<string> Alarmas, DateTime DetectadaAt, bool Inicial);
public record CombustibleVehiculoDto(string Placa, string Nombre, string? Vehiculo, int Cargas, decimal Litros, decimal Importe,
    decimal? Rinde, int? UltimoKm, string? Alarma);
public record CombustibleDto(DateTime Desde, DateTime Hasta, int Cargas, decimal Litros, decimal Importe,
    List<CombustibleVehiculoDto> Vehiculos, List<CombustibleCargaDto> Lista, string? Saldo, DateTime? SaldoAt,
    List<CombustibleFlotaDto>? Flota = null);
// 19/11/2026: km de la última carga de cada vehículo (siempre, sin período)
public record CombustibleFlotaDto(string Placa, string Nombre, int? Km, DateTime UltimaCarga);
