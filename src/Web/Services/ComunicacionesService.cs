namespace Web.Services;

/// <summary>
/// 2026-11-29: 💬 COMUNICACIONES. Todo lo que habla con clientes y con el equipo en un solo lugar
/// (pedido del dueño: "siempre me mareo para encontrar cosas"). Este servicio cuenta lo que espera
/// respuesta en cada canal, una sola vez para todo el sistema (la pastilla del Inicio, el botón 💬
/// de arriba, la columna de canales y los botones redondos usan los mismos números).
///
/// Cuenta lo mismo que contaban las piezas viejas que reemplaza:
///   WhatsApp  = chats de la línea FIJO TRANSRADIO cuyo último mensaje es del cliente (no los #gasto),
///               igual que la pastilla "WhatsApp Fijo".
///   Preguntas = preguntas de MeLi sin responder (las 2 cuentas).
///   Posventa  = mensajes de compradores sin responder y reclamos donde nos toca a nosotros.
///   Correos   = correos importantes sin leer.
///   Chat      = mensajes del chat del equipo sin leer.
///   WhatsApp Web (QR) no suma: muestra si está conectado.
/// Se refresca cada 30 s mientras alguien lo esté usando.
/// </summary>
public class ComunicacionesService : IDisposable
{
    public const string LineaFijo = "1195191513683780"; // FIJO TRANSRADIO 11 2081-2933

    private readonly ApiClient _api;
    private readonly MenuNuevoService _menu;
    private System.Threading.Timer? _timer;
    private bool _cargando;

    public ComunicacionesService(ApiClient api, MenuNuevoService menu)
    {
        _api = api;
        _menu = menu;
    }

    public int WhatsApp { get; private set; }
    /// <summary>Primer chat sin responder del Fijo (para abrirlo directo).</summary>
    public string? WhatsAppPrimero { get; private set; }
    public int Preguntas { get; private set; }
    /// <summary>2026-12-31: 📮 Posventa MeLi. null = todavía no se sabe.</summary>
    public ApiClient.PosventaDto? PosventaDatos { get; private set; }
    /// <summary>Lo que hay que responder nosotros (mensajes + reclamos donde nos toca). Lo demás se ve pero no suma.</summary>
    public int Posventa => PosventaDatos?.Filas.Count(f => f.NosToca) ?? 0;
    public int Correos { get; private set; }
    public int Chat { get; private set; }
    /// <summary>null = todavía no se sabe.</summary>
    public bool? WhatsAppWebConectado { get; private set; }
    public bool Cargado { get; private set; }

    public int Total => WhatsApp + Preguntas + Posventa + Correos + Chat;

    public event Action? OnChange;

    /// <summary>Arranca el conteo (una sola vez; las demás llamadas no hacen nada).</summary>
    public void Arrancar()
    {
        if (_timer != null) return;
        _timer = new System.Threading.Timer(async _ => await CargarAsync(), null, 0, 30_000);
    }

    /// <summary>Volver a contar ya (al entrar a un canal, por ejemplo).</summary>
    public Task RefrescarAsync() => CargarAsync();

    private async Task CargarAsync()
    {
        if (_cargando) return;
        _cargando = true;
        try
        {
            var tWa = Seguro(async () =>
            {
                var convs = await _api.GetTwConversacionesAsync();
                var sin = convs.Where(c => c.Linea == LineaFijo && !c.Archivado
                        && string.Equals(c.UltimoDireccion, "INCOMING", StringComparison.OrdinalIgnoreCase)
                        && !(c.UltimoMensaje ?? "").TrimStart().StartsWith("#gasto", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(c => c.UltimoAt).ToList();
                WhatsApp = sin.Count;
                WhatsAppPrimero = sin.FirstOrDefault()?.Numero;
            });
            var tPre = Seguro(async () => Preguntas = (await _api.GetMeliQuestionsAsync("UNANSWERED"))?.Count ?? 0);
            var tPos = Seguro(async () => PosventaDatos = await _api.GetPosventaAsync() ?? PosventaDatos);
            var tCor = Seguro(async () => Correos = (await _api.GetCorreosImportantesAsync()).Count);
            var tChat = Seguro(async () => Chat = (await _api.GetChatNoLeidosAsync())?.Total ?? 0);
            var tWeb = Seguro(async () => WhatsAppWebConectado = (await _api.GetWhatsAppStatusAsync())?.Linked);
            await Task.WhenAll(tWa, tPre, tPos, tCor, tChat, tWeb);
            Cargado = true;
            // Los números en rojo de los botones de la tarjeta 📨 Comunicaciones (Inicio y menú).
            Numero("/whatsapp", WhatsApp);
            Numero("/meli/preguntas", Preguntas);
            Numero("/meli/posventa", Posventa);
            Numero("/mis-alertas?tipo=EMAIL_REMITENTE", Correos);
            Numero("/chat", Chat);
        }
        finally { _cargando = false; }
        _menu.AvisarNumeros();
        OnChange?.Invoke();
    }

    private void Numero(string href, int n)
    {
        if (n > 0) _menu.Numeros[href] = n; else _menu.Numeros.Remove(href);
    }

    // Si un canal falla, los demás siguen contando (se queda con el último número que tenía).
    private static async Task Seguro(Func<Task> f)
    {
        try { await f(); } catch { }
    }

    public void Dispose() => _timer?.Dispose();
}
