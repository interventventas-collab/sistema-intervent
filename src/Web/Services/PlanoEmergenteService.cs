namespace Web.Services;

/// <summary>2026-11-27: abre el planito emergente (dónde está un estante) desde cualquier pantalla.
/// El planito se dibuja una sola vez en el layout (PlanoEmergenteHost), arriba de toda la página:
/// si se dibujara adentro de una tabla, una tabla con "contain" (ej. Productos, para que no se trabe)
/// lo deja encerrado y se abre fuera de la pantalla.</summary>
public class PlanoEmergenteService
{
    public string? Codigo { get; private set; }
    /// <summary>true cuando el layout tiene el lugar donde se dibuja el planito.</summary>
    public bool HayHost { get; set; }
    public event Action? Cambio;

    /// <summary>2026-11-30: el producto que se está mirando (para "Cambiar de lugar").</summary>
    public int? ProductoId { get; private set; }

    public void Abrir(string codigo, int? productoId = null) { Codigo = codigo; ProductoId = productoId; Cambio?.Invoke(); }
    public void Cerrar() { Codigo = null; ProductoId = null; Cambio?.Invoke(); }
}
