using Api.Models;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Api.Services;

/// <summary>28/12/2026: recibo de entrega de un envío ME1 de MercadoLibre (qué, dónde, cuándo, quién lo
/// entregó y nombre y DNI de quien lo recibió). Lo que falta sale con renglón para completar a mano.</summary>
public class Me1ReciboEntregaPdfService
{
    private readonly ArcaEmisorService _emisorService;

    public Me1ReciboEntregaPdfService(ArcaEmisorService emisorService) => _emisorService = emisorService;

    public async Task<byte[]> GenerarAsync(MeliShipment s, string? repartidor, CafeSetting? cfg)
    {
        const string raya = "______________________________";
        const string gris = "#6b7280";
        static string? T(params string?[] xs) => xs.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x))?.Trim();
        static string Ar(DateTime utc) => utc.AddHours(-3).ToString("dd/MM/yyyy HH:mm");   // el servidor está en UTC

        ArcaEmisor? ficha = null;
        byte[]? logo = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(cfg?.NegocioCuit))
            {
                ficha = await _emisorService.GetEntityByCuitAsync(cfg.NegocioCuit);
                logo = _emisorService.TryGetLogoBytes(ficha?.LogoPath);
            }
        }
        catch { /* sin logo si falla */ }
        var emisor = T(cfg?.NegocioRazonSocial, ficha?.RazonSocial, cfg?.NegocioNombre) ?? "Frikaf";
        var emisorDir = T(cfg?.NegocioDireccion, ficha?.Domicilio);
        var emisorTel = T(cfg?.NegocioTelefono, ficha?.Telefono);

        var entregado = s.Status == "delivered";
        var fecha = entregado ? s.EntregadoPorRepartidorAt ?? s.DateDelivered : null;
        var localidad = string.Join(", ", new[] { s.Neighborhood, s.City, s.State }
            .Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim()).Distinct());

        return Document.Create(doc => doc.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(2, Unit.Centimetre);
            page.DefaultTextStyle(x => x.FontSize(10));

            page.Header().Row(row =>
            {
                if (logo is { Length: > 0 }) row.ConstantItem(80).PaddingRight(8).Image(logo).FitArea();
                row.RelativeItem().Column(c =>
                {
                    c.Item().Text(emisor).FontSize(14).Bold();
                    if (emisorDir is not null) c.Item().Text(emisorDir).FontSize(9);
                    if (!string.IsNullOrWhiteSpace(cfg?.NegocioCuit)) c.Item().Text($"CUIT: {cfg.NegocioCuit}").FontSize(9);
                    if (emisorTel is not null) c.Item().Text($"Tel: {emisorTel}").FontSize(9);
                });
                row.ConstantItem(190).Column(c =>
                {
                    c.Item().AlignRight().Text("RECIBO DE ENTREGA").FontSize(13).Bold();
                    c.Item().AlignRight().Text("Venta de MercadoLibre").FontSize(9);
                    if (s.MeliOrderId.HasValue) c.Item().AlignRight().Text($"Venta N° {s.MeliOrderId}").FontSize(10);
                    c.Item().AlignRight().Text($"Envío N° {s.MeliShipmentId}").FontSize(10);
                    if (s.DateCreated.HasValue) c.Item().AlignRight().Text($"Fecha venta: {s.DateCreated.Value.AddHours(-3):dd/MM/yyyy}").FontSize(9);
                });
            });

            page.Content().PaddingVertical(16).Column(col =>
            {
                col.Item().Background("#f4f6fa").Padding(10).Column(c =>
                {
                    c.Item().Text("COMPRADOR").FontSize(9).FontColor(gris).Bold();
                    c.Item().Text(T(s.ReceiverName, s.BuyerNickname) ?? "—").FontSize(12).Bold();
                    if (!string.IsNullOrWhiteSpace(s.BuyerNickname)) c.Item().Text($"Usuario de MercadoLibre: {s.BuyerNickname}").FontSize(9);
                    if (!string.IsNullOrWhiteSpace(s.AddressLine)) c.Item().Text(s.AddressLine);
                    if (localidad != "") c.Item().Text(localidad + (string.IsNullOrWhiteSpace(s.ZipCode) ? "" : $" ({s.ZipCode})"));
                });

                col.Item().PaddingTop(14).PaddingBottom(4).Text("PRODUCTOS").FontSize(9).FontColor(gris).Bold();
                col.Item().Border(0.5f).BorderColor("#d1d5db").Padding(10).Text(T(s.ItemsSummary) ?? "—");

                col.Item().PaddingTop(14).PaddingBottom(4).Text("CONFIRMACIÓN DE ENTREGA").FontSize(9).FontColor(gris).Bold();
                col.Item().Border(0.5f).BorderColor("#d1d5db").Padding(10).Column(c =>
                {
                    c.Spacing(4);
                    c.Item().Text($"Fecha y hora: {(fecha is DateTime f ? Ar(f) : raya)}");
                    c.Item().Text($"Entregado por: {T(repartidor) ?? raya}");
                    c.Item().Text($"Recibido por: {T(s.RecibioNombre) ?? raya}").Bold();
                    c.Item().Text($"DNI: {T(s.RecibioDni) ?? raya}").Bold();
                });

                col.Item().PaddingTop(14).PaddingBottom(4).Text("FIRMA DE QUIEN RECIBE").FontSize(9).FontColor(gris).Bold();
                col.Item().Border(0.5f).BorderColor("#d1d5db").Height(80);
            });

            page.Footer().AlignCenter().Text($"Generado el {Ar(DateTime.UtcNow)}").FontSize(8).FontColor("#9ca3af");
        })).GeneratePdf();
    }
}
