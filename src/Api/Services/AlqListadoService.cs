using System.Globalization;
using Api.Models;
using ClosedXML.Excel;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Api.Services;

/// <summary>2026-12-04: descarga de la lista de alquileres (Excel o PDF) con las columnas que eligió el usuario.
/// Recibe las reservas ya filtradas por la pantalla; acá solo se ordenan por día y se arman los archivos.</summary>
public static class AlqListadoService
{
    static AlqListadoService() { QuestPDF.Settings.License = LicenseType.Community; }

    private static readonly CultureInfo Ar = new("es-AR");

    /// <summary>Clave, título y ancho relativo en el PDF. Las claves son las mismas que usa AlqReservas.razor.</summary>
    private static readonly (string Key, string Titulo, float Ancho)[] Columnas =
    {
        ("numero", "Número", 1.9f), ("evento", "Evento", 1.6f), ("entrega", "Entrega", 1.3f), ("retiro", "Retiro", 1.3f),
        ("cliente", "Cliente", 2.2f), ("telefono", "Teléfono", 1.5f), ("direccion", "Dirección", 2.4f),
        ("lleva", "Qué lleva", 3f), ("productos", "Cantidad por producto", 0f), ("comentarios", "Comentarios", 2f),
        ("total", "Total", 1.5f), ("cobrado", "Cobrado", 1.5f), ("falta", "Falta cobrar", 1.5f),
    };

    private static bool Cancelada(AlqReserva r) => r.Estado == "cancelado";
    private static decimal Cobrado(AlqReserva r) => r.Sena + r.MontoCobrado;
    private static decimal Falta(AlqReserva r) => Cancelada(r) ? 0m : Math.Max(0m, r.MontoTotal - Cobrado(r));
    private static DateTime Dia(AlqReserva r, bool porRetiro) => (porRetiro ? r.FechaRetiro : r.FechaEvento ?? r.FechaEntrega).Date;

    private static string HoraEvento(AlqReserva r)
    {
        var a = AlqTexto.Hora(r.HoraInicio); var b = AlqTexto.Hora(r.HoraFin);
        return a.Length > 0 && b.Length > 0 ? $"{a} a {b}" : a.Length > 0 ? a : b.Length > 0 ? $"hasta {b}" : "";
    }

    private static string Numero(AlqReserva r) => r.Numero + (Cancelada(r) ? " (cancelado)" : "");

    private static string Lleva(AlqReserva r, bool porRetiro) => string.Join(" · ", r.Items
        .Select(i => (Cant: porRetiro && i.EquipoId.HasValue ? i.Cantidad - i.CantidadDevuelta : i.Cantidad,
                      Nombre: i.EquipoId.HasValue ? i.EquipoNav?.Nombre ?? "—" : i.Descripcion ?? "—"))
        .Where(x => x.Cant > 0).Select(x => $"{x.Cant} {x.Nombre}"));

    private static string Comentarios(AlqReserva r) => string.Join(" · ", new[]
    {
        string.IsNullOrWhiteSpace(r.NotaEvento) ? null : "Evento: " + r.NotaEvento,
        string.IsNullOrWhiteSpace(r.NotaEntrega) ? null : "Entrega: " + r.NotaEntrega,
        string.IsNullOrWhiteSpace(r.NotaRetiro) ? null : "Retiro: " + r.NotaRetiro,
    }.Where(x => x is not null));

    /// <summary>2026-12-05: "Cantidad por producto" = una columna por equipo del catálogo, con el número solo para poder sumar.
    /// Mismo orden que Alquileres → Equipos (silla sin apoyabrazos primero); solo los que aparecen en lo que se baja.</summary>
    private static List<AlqEquipo> Productos(IEnumerable<AlqReserva> rs) => rs.SelectMany(r => r.Items)
        .Where(i => i.EquipoId.HasValue && i.EquipoNav is not null).Select(i => i.EquipoNav!)
        .GroupBy(e => e.Id).Select(g => g.First())
        .OrderBy(e => e.Orden == 0).ThenBy(e => e.Orden).ThenBy(e => e.Nombre).ToList();

    /// <summary>Cuántos de ese equipo lleva la reserva (en "Pendientes de retiro", los que faltan volver). Las canceladas no cuentan.</summary>
    private static int Cant(AlqReserva r, int equipoId, bool porRetiro) => Cancelada(r) ? 0 : r.Items
        .Where(i => i.EquipoId == equipoId).Sum(i => porRetiro ? i.Cantidad - i.CantidadDevuelta : i.Cantidad);

    private static List<AlqReserva> Ordenar(IEnumerable<AlqReserva> rs, bool porRetiro) =>
        rs.OrderBy(r => Dia(r, porRetiro)).ThenBy(r => AlqTexto.Hora(porRetiro ? r.HoraRetiro : r.HoraInicio) is { Length: > 0 } h ? h : "99").ThenBy(r => r.Id).ToList();

    private static List<(string Key, string Titulo, float Ancho)> Elegidas(IEnumerable<string> cols)
    {
        var set = cols.ToHashSet();
        return Columnas.Where(c => set.Contains(c.Key)).ToList();
    }

    public static byte[] Excel(IEnumerable<AlqReserva> reservas, IEnumerable<string> columnas, bool porRetiro)
    {
        var rs = Ordenar(reservas, porRetiro);
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Alquileres");
        var col = 0;
        var ultima = rs.Count + 1;

        void Columna(string titulo, Func<AlqReserva, XLCellValue> valor, string? formato = null, double? ancho = null)
        {
            col++;
            ws.Cell(1, col).Value = titulo;
            for (var i = 0; i < rs.Count; i++) ws.Cell(i + 2, col).Value = valor(rs[i]);
            if (formato is not null) ws.Column(col).Style.NumberFormat.Format = formato;
            if (ancho is double a) { ws.Column(col).Width = a; ws.Column(col).Style.Alignment.WrapText = true; }
            else ws.Column(col).AdjustToContents(1, ultima);
        }
        void Plata(string titulo, Func<AlqReserva, decimal> valor)
        {
            Columna(titulo, r => valor(r), "$ #,##0.00", 17);
            // Las canceladas se listan pero no suman.
            var t = ws.Cell(ultima + 1, col);
            t.Value = rs.Where(r => !Cancelada(r)).Sum(valor);
            t.Style.Font.Bold = true;
        }
        static XLCellValue Fecha(DateTime? d) => d.HasValue ? d.Value.Date : Blank.Value;

        foreach (var c in Elegidas(columnas))
        {
            switch (c.Key)
            {
                case "numero": Columna(c.Titulo, r => Numero(r)); break;
                case "evento":
                    Columna("Evento", r => Fecha(r.FechaEvento), "dd/mm/yyyy", 12);
                    Columna("Hora evento", r => HoraEvento(r), null, 15); break;
                case "entrega":
                    Columna("Entrega", r => r.EntregaSinFecha ? "a coordinar" : Fecha(r.FechaEntrega), "dd/mm/yyyy", 12);
                    Columna("Hora entrega", r => r.HoraEntrega ?? "", null, 13); break;
                case "retiro":
                    Columna("Retiro", r => r.RetiroSinFecha ? "a coordinar" : Fecha(r.FechaRetiro), "dd/mm/yyyy", 12);
                    Columna("Hora retiro", r => r.HoraRetiro ?? "", null, 13); break;
                case "cliente": Columna(c.Titulo, r => r.ClienteNav?.Nombre ?? "", null, 32); break;
                case "telefono": Columna(c.Titulo, r => r.ClienteNav?.Telefono ?? "", null, 18); break;
                case "direccion": Columna(c.Titulo, r => r.DireccionEvento ?? "", null, 38); break;
                case "lleva": Columna(c.Titulo, r => Lleva(r, porRetiro), null, 50); break;
                case "productos":
                    foreach (var e in Productos(rs))
                    {
                        Columna(e.Nombre, r => Cant(r, e.Id, porRetiro) is int n and > 0 ? (XLCellValue)n : Blank.Value, "#,##0", 14);
                        var t = ws.Cell(ultima + 1, col);
                        t.FormulaA1 = $"SUBTOTAL(109,{ws.Cell(2, col).Address}:{ws.Cell(ultima, col).Address})";
                        t.Style.Font.Bold = true; t.Style.NumberFormat.Format = "#,##0";
                    }
                    break;
                case "comentarios": Columna(c.Titulo, r => Comentarios(r), null, 36); break;
                case "total": Plata(c.Titulo, r => r.MontoTotal); break;
                case "cobrado": Plata(c.Titulo, Cobrado); break;
                case "falta": Plata(c.Titulo, Falta); break;
            }
        }
        ws.Row(1).Style.Font.Bold = true;
        ws.Row(1).Style.Alignment.WrapText = true;
        // Renglón de totales (plata y productos): se aclara en la primera columna si está libre.
        if (!ws.Row(ultima + 1).IsEmpty() && ws.Cell(ultima + 1, 1).IsEmpty())
        { ws.Cell(ultima + 1, 1).Value = "Total"; ws.Cell(ultima + 1, 1).Style.Font.Bold = true; }
        ws.Range(1, 1, 1, col).Style.Fill.BackgroundColor = XLColor.FromHtml("#F3F4F6");
        ws.Range(1, 1, ultima, col).Style.Alignment.Vertical = XLAlignmentVerticalValues.Top;
        ws.SheetView.FreezeRows(1);
        ws.Range(1, 1, ultima, col).SetAutoFilter();
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    public static byte[] Pdf(IEnumerable<AlqReserva> reservas, IEnumerable<string> columnas, bool porRetiro, string titulo)
    {
        var rs = Ordenar(reservas, porRetiro);
        // "productos" se abre en una columna por equipo (clave "p:{id}").
        var prods = Productos(rs);
        var cols = Elegidas(columnas).SelectMany(c => c.Key == "productos"
            ? prods.Select(e => (Key: $"p:{e.Id}", Titulo: e.Nombre, Ancho: 1.1f))
            : new[] { c }).ToList();
        if (cols.Count == 0) cols = Elegidas(new[] { "numero" });
        static string Pesos(decimal v) => "$" + v.ToString("N2", Ar);
        static string Con(DateTime? d, string? h) => d is null ? "" : d.Value.ToString("dd/MM", Ar) + (string.IsNullOrWhiteSpace(h) ? "" : " " + h);
        string Texto(string key, AlqReserva r) => key switch
        {
            "numero" => Numero(r),
            "evento" => Con(r.FechaEvento, HoraEvento(r)),
            "entrega" => r.EntregaSinFecha ? "a coordinar" : Con(r.FechaEntrega, r.HoraEntrega),
            "retiro" => r.RetiroSinFecha ? "a coordinar" : Con(r.FechaRetiro, r.HoraRetiro),
            "cliente" => r.ClienteNav?.Nombre ?? "",
            "telefono" => r.ClienteNav?.Telefono ?? "",
            "direccion" => r.DireccionEvento ?? "",
            "lleva" => Lleva(r, porRetiro),
            "comentarios" => Comentarios(r),
            "total" => Pesos(r.MontoTotal),
            "cobrado" => Pesos(Cobrado(r)),
            "falta" => Pesos(Falta(r)),
            _ when key.StartsWith("p:") => Cant(r, int.Parse(key[2..]), porRetiro) is int n and > 0 ? n.ToString("N0", Ar) : "",
            _ => ""
        };
        static bool EsPlata(string key) => key is "total" or "cobrado" or "falta";
        static bool Derecha(string key) => EsPlata(key) || key.StartsWith("p:");
        var vivas = rs.Where(r => !Cancelada(r)).ToList();
        var totales = cols.Where(c => EsPlata(c.Key)).Select(c => c.Titulo + " " + Pesos(vivas.Sum(r => c.Key switch
        {
            "total" => r.MontoTotal, "cobrado" => Cobrado(r), _ => Falta(r)
        }))).ToList();

        return Document.Create(d => d.Page(page =>
        {
            page.Size(PageSizes.A4.Landscape());
            page.Margin(1, Unit.Centimetre);
            page.DefaultTextStyle(x => x.FontSize(8).FontFamily("Helvetica"));
            page.Header().PaddingBottom(6).Text(t =>
            {
                t.Span("Alquileres").FontSize(14).Bold();
                t.Span($"   {titulo} · {rs.Count} {(rs.Count == 1 ? "reserva" : "reservas")}").FontSize(10);
            });
            page.Content().Column(column =>
            {
                column.Item().Table(table =>
                {
                    table.ColumnsDefinition(cd => { foreach (var c in cols) cd.RelativeColumn(c.Ancho); });
                    table.Header(h =>
                    {
                        foreach (var c in cols)
                        {
                            var celda = h.Cell().BorderBottom(1).BorderColor(Colors.Grey.Darken1).Padding(3);
                            (Derecha(c.Key) ? celda.AlignRight() : celda).Text(c.Titulo).Bold().FontSize(c.Key.StartsWith("p:") ? 6.5f : 8);
                        }
                    });
                    DateTime? dia = null;
                    foreach (var r in rs)
                    {
                        if (dia != Dia(r, porRetiro))
                        {
                            dia = Dia(r, porRetiro);
                            table.Cell().ColumnSpan((uint)cols.Count).Background(Colors.Grey.Lighten3).Padding(4)
                                .Text((porRetiro ? "Retiro " : "Evento ") + dia.Value.ToString("dddd dd/MM/yyyy", Ar)).FontSize(10).Bold();
                        }
                        foreach (var c in cols)
                        {
                            var celda = table.Cell().BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(3);
                            (Derecha(c.Key) ? celda.AlignRight() : celda).Text(Texto(c.Key, r));
                        }
                    }
                    // Total de cada producto al pie.
                    if (cols.Any(c => c.Key.StartsWith("p:")))
                        foreach (var c in cols)
                        {
                            var celda = table.Cell().BorderTop(1).BorderColor(Colors.Grey.Darken1).Padding(3);
                            if (c.Key.StartsWith("p:")) celda.AlignRight().Text(rs.Sum(r => Cant(r, int.Parse(c.Key[2..]), porRetiro)).ToString("N0", Ar)).Bold();
                            else if (c == cols[0]) celda.Text("Total").Bold();
                        }
                });
                if (totales.Count > 0)
                    column.Item().PaddingTop(8).AlignRight().Text(string.Join("     ", totales)).FontSize(10).Bold();
            });
            page.Footer().AlignRight().Text(t => { t.CurrentPageNumber(); t.Span(" / "); t.TotalPages(); });
        })).GeneratePdf();
    }
}
