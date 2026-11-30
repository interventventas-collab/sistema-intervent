namespace Web.Services;

/// <summary>2026-11-30: 📤 Compartir. Cualquier pantalla pide abrir la ventana de Compartir (o el menú ☁)
/// y la dibuja CompartirHost, que vive una sola vez en MainLayout.</summary>
public class CompartirService
{
    /// <summary>Qué se comparte. Tipo: archivo | venta | pantalla.</summary>
    /// Accion: con qué arranca elegido "Qué tienen que hacer" (ver | imprimir | instalar); null = según el archivo.
    public record Item(string Tipo, string Titulo, string? Detalle = null, string? Url = null, int? ArchivoId = null, int? VentaId = null,
        string? Accion = null);

    public event Action<Item?>? OnCompartir;
    public event Action? OnMenu;
    /// <summary>Avisa a la pantalla de la Nube que llegó/se vio algo (para refrescar "Compartido conmigo").</summary>
    public event Action? OnCambio;

    /// <summary>Abre la ventana de Compartir. null = "esta pantalla".</summary>
    public void Compartir(Item? item) => OnCompartir?.Invoke(item);
    /// <summary>El ☁ del panel mágico: menú chico con "Abrir la Nube" / "Compartir esta pantalla".</summary>
    public void AbrirMenu() => OnMenu?.Invoke();
    public void Cambio() => OnCambio?.Invoke();

    /// <summary>30/11: lo que el depósito tiene para imprimir/instalar (lo carga CompartidoParaHacer,
    /// lo muestra también la pastilla "📎 Compartido conmigo").</summary>
    public List<ApiClient.NubeRecibidoDto> ParaHacer { get; private set; } = new();
    public event Action? OnParaHacer;
    public void SetParaHacer(List<ApiClient.NubeRecibidoDto> l) { ParaHacer = l; OnParaHacer?.Invoke(); }
}
