using Microsoft.JSInterop;

namespace Web.Services;

/// <summary>
/// 2026-12-22: mandar etiquetas MeLi a imprimir, igual para Órdenes, Órdenes MeLi del depósito y la ventana
/// Ventas MeLi. "Térmica directa" va derecho a la impresora (js/zebra-print.js: Zebra Browser Print o QZ Tray)
/// y, si esa compu no tiene ninguno, baja el .txt. Los demás formatos abren el PDF en otra pestaña.
/// Si salieron algunas y otras no, muestra un cartel que queda hasta tocar Aceptar.
/// </summary>
public static class EtiquetaImpresora
{
    private const string ConAviso = "ok-aviso:";

    public static async Task AbrirAsync(IJSRuntime js, ToastService toast, string url, string formato)
    {
        if (formato != "termica")
        {
            await js.InvokeVoidAsync("window.open", url, "_blank");
            return;
        }
        string r;
        var bajada = false;
        try { r = await js.InvokeAsync<string>("zebraImprimir", url); } catch { r = "sin-zebra"; }
        if (r == "sin-zebra")
        {
            toast.Warning("No encontré el programa de la impresora (Zebra Browser Print o QZ Tray) en esta compu: te bajo el archivo .txt");
            bajada = true;
            try { r = await js.InvokeAsync<string>("zebraBajarEtiquetas", url); } catch { r = "error:No se pudo bajar el archivo de la etiqueta."; }
        }
        if (r.StartsWith("error:")) { toast.Error(r[6..]); return; }
        if (!bajada) toast.Success("Etiqueta enviada a la impresora");
        if (r.StartsWith(ConAviso)) await js.InvokeVoidAsync("alert", r[ConAviso.Length..]);
    }
}
