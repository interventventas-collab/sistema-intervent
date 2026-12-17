namespace Web.Services;

/// <summary>2026-12-17: el stock nunca se muestra en negativo. Lo vendido sin tenerlo (productos con ∞)
/// se guarda negativo por dentro y en pantalla se lee "0 · conseguir N".</summary>
public static class StockVista
{
    private static readonly System.Globalization.CultureInfo Ar = new("es-AR");

    public static int AConseguir(int unidades) => Math.Max(0, -unidades);

    public static string Unidades(int unidades) =>
        unidades < 0 ? $"0 u. · conseguir {(-unidades).ToString("N0", Ar)}" : $"{unidades} u.";

    /// <summary>Stock después de sumar o restar a mano. Sumar primero tapa lo que falta conseguir;
    /// restar nunca deja menos de 0 ni borra ese faltante.</summary>
    public static int Sumar(int actual, int cantidad) =>
        cantidad >= 0 ? actual + cantidad : Math.Min(actual, Math.Max(0, actual + cantidad));
}
