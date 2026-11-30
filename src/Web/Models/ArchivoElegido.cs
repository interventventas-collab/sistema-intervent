namespace Web.Models;

/// <summary>30/11/2026: un archivo elegido en un formulario que todavía no se subió (se sube después de
/// registrar el pago, cuando ya se sabe a qué pago va). Se lee entero al elegirlo (máx. 10 MB).</summary>
public class ArchivoElegido
{
    public string Nombre { get; set; } = "";
    public string ContentType { get; set; } = "application/octet-stream";
    public long Tamano { get; set; }
    public string Base64 { get; set; } = "";
}
