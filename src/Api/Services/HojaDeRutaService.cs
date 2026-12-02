using System.Globalization;
using Api.Data;
using Api.Models;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Api.Services;

/// <summary>
/// 02/12/2026 — HOJA DE RUTA impresa para el repartidor (pedido del dueño: "cuando se termina de
/// armar el mapeo, imprimir una hoja con el listado en orden y el total de mercadería, con el QR de
/// cada etiqueta o comprobante en chiquito, porque revisan lo que cargan y se piantan cosas").
///
/// Una hoja por repartidor, con tres partes:
///   1. "Lo que sube a la camioneta": todo sumado por producto (café, otros productos, alquiler,
///      paquetes de MercadoLibre) con casilleros Subió / Controló.
///   2. "Recorrido en orden": cada parada con lo que lleva, lo que hay que cobrar, el MISMO QR de su
///      etiqueta o comprobante (Flex, ME1, venta, remito de alquiler, visita) y casilleros
///      Subió / Entregó. Los retiros de alquiler van sombreados con "SE TRAE".
///   3. Pie: horas, plata que trae, lo que volvió y firmas.
///
/// El dueño pidió que arriba NO figure el total a cobrar (02/12): el importe va solo por parada.
/// Versión compacta a propósito: ~25 paradas entran en una hoja de las dos caras.
/// Solo lee la base: no cambia nada.
/// </summary>
public class HojaDeRutaService
{
    static HojaDeRutaService() { QuestPDF.Settings.License = LicenseType.Community; }

    private readonly AppDbContext _db;
    private readonly CobranzaVisitaService _cobranzas;
    private readonly IHttpClientFactory _http;
    private static readonly CultureInfo Es = new("es-AR");

    public HojaDeRutaService(AppDbContext db, CobranzaVisitaService cobranzas, IHttpClientFactory http)
    {
        _http = http;
        _db = db;
        _cobranzas = cobranzas;
    }

    // ───────────── Datos ─────────────

    public record Renglon(int Cant, string Nombre);
    public record Parada(int Nro, string Tipo, string Cliente, string Direccion, string? Telefono,
        List<Renglon> Lleva, string? Nota, string? Cobrar, string? Qr, string? QrTexto, bool EsRetiro, bool SinMercaderia,
        double Lat = 0, double Lng = 0);
    /// <summary>Un renglón de "Lo que sube". Café: Cant en KG (1 kg, ½ y ¼ juntos), por producto y molienda.
    /// Bonif = cuánto de eso es bonificación (renglón al 100% de descuento), que también se carga.</summary>
    public record Total(string Grupo, decimal Cant, string Nombre, SortedSet<int> VaA, string? Unidad = null, decimal Bonif = 0,
        Dictionary<string, int>? Bolsas = null);
    public record Hoja(string Repartidor, DateTime Dia, List<Parada> Paradas, List<Total> Totales, string? QrCelu, int Bultos = 0)
    {
        /// <summary>02/12/2026: mapa de la zona (PNG), solo si lo pidieron con el tilde "Incluir mapa".</summary>
        public byte[]? Mapa { get; set; }
    }

    private static string? Primero(params string?[] xs) => xs.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x))?.Trim();
    private static string Plata(decimal v) => "$ " + v.ToString("N0", Es);

    /// <summary>Arma las hojas del día: una por repartidor (o solo la del repartidor pedido).
    /// Las paradas sin repartidor no salen: la hoja es para el que sale a repartir.</summary>
    public async Task<List<Hoja>> ArmarAsync(DateTime dia, int? driverId)
    {
        var stops = await _db.MapeoStops.AsNoTracking().Include(s => s.AssignedDriver)
            .Where(s => s.FechaReparto == dia && s.AssignedDriverId != null)
            .Where(s => driverId == null || s.AssignedDriverId == driverId)
            .OrderBy(s => s.OrderInRoute ?? int.MaxValue).ThenBy(s => s.Id)
            .ToListAsync();
        if (stops.Count == 0) return new();

        var baseUrl = ((await _db.AppSettings.AsNoTracking().FirstOrDefaultAsync(a => a.Key == "mapeo.public_base_url"))?.Value
                       is { Length: > 0 } b ? b : "https://app.palanica.com.ar").TrimEnd('/');

        static List<long> Longs(IEnumerable<MapeoStop> ss) => ss
            .Select(s => long.TryParse(s.OriginRefId, out var v) ? v : 0L).Where(v => v != 0).Distinct().ToList();
        static List<int> Ints(IEnumerable<MapeoStop> ss) => ss
            .Select(s => int.TryParse(s.OriginRefId, out var v) ? v : 0).Where(v => v != 0).Distinct().ToList();

        // MercadoLibre (Flex y ME1): envío + cuenta (el QR de Flex lleva el número de usuario de la cuenta).
        var envios = Longs(stops.Where(s => s.Origin is "flex" or "me1"));
        var ships = envios.Count == 0 ? new()
            : await _db.MeliShipments.AsNoTracking().Include(m => m.MeliAccount)
                .Where(m => envios.Contains(m.MeliShipmentId)).ToDictionaryAsync(m => m.MeliShipmentId);

        var ventaIds = Ints(stops.Where(s => s.Origin == "venta_cafe"));
        var ventas = ventaIds.Count == 0 ? new()
            : await _db.CafeVentas.AsNoTracking().Include(v => v.Items)
                .Where(v => ventaIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id);

        var alqIds = Ints(stops.Where(s => s.Origin == "alquiler"));
        var alqs = alqIds.Count == 0 ? new()
            : await _db.AlqReservas.AsNoTracking().Include(r => r.ClienteNav)
                .Include(r => r.Items).ThenInclude(i => i.EquipoNav)
                .Where(r => alqIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id);

        var visitaIds = Ints(stops.Where(s => s.Origin == "visita"));
        var visitas = visitaIds.Count == 0 ? new()
            : await _db.Visitas.AsNoTracking().Where(v => visitaIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id);

        // QR "tu lista en el celu" de cada repartidor.
        var repIds = stops.Select(s => s.AssignedDriver?.CafeRepartidorId).Where(x => x != null).Select(x => x!.Value).Distinct().ToList();
        var tokens = repIds.Count == 0 ? new()
            : await _db.CafeRepartidores.AsNoTracking().Where(r => repIds.Contains(r.Id) && r.PublicToken != null)
                .ToDictionaryAsync(r => r.Id, r => r.PublicToken!);

        var hojas = new List<Hoja>();
        foreach (var g in stops.GroupBy(s => s.AssignedDriverId!.Value))
        {
            var drv = g.First().AssignedDriver;
            var paradas = new List<Parada>();
            var totales = new Dictionary<(string, string), Total>();
            int bultos = 0;
            void Sumar(string grupo, decimal cant, string nombre, int nro, string? clave = null, string? unidad = null,
                bool bonif = false, string? bolsa = null, int unidades = 0)
            {
                if (cant <= 0 || string.IsNullOrWhiteSpace(nombre)) return;
                bultos += unidades > 0 ? unidades : (int)Math.Ceiling(cant);
                var k = (grupo, (clave ?? nombre).Trim().ToUpperInvariant());
                if (!totales.TryGetValue(k, out var t))
                    totales[k] = t = new Total(grupo, 0, nombre.Trim(), new SortedSet<int>(), unidad, 0, bolsa is null ? null : new());
                totales[k] = t with { Cant = t.Cant + cant, Bonif = t.Bonif + (bonif ? cant : 0) };
                totales[k].VaA.Add(nro);
                if (bolsa is not null && totales[k].Bolsas is { } b) b[bolsa] = b.GetValueOrDefault(bolsa) + unidades;
            }

            int nro = 0;
            foreach (var s in g)
            {
                nro++;
                var lleva = new List<Renglon>();
                string tipo; string cliente = Primero(s.Alias, s.ContactName) ?? "(sin nombre)";
                string? nota = null, cobrar = null, qr = null, qrTexto = null;
                bool esRetiro = false, sinMerca = false;

                switch (s.Origin)
                {
                    case "flex":
                    case "me1":
                    {
                        long.TryParse(s.OriginRefId, out var envio);
                        ships.TryGetValue(envio, out var sh);
                        var cuenta = sh?.MeliAccount?.Nickname;
                        tipo = (s.Origin == "flex" ? "FLEX" : "ME1") + (string.IsNullOrWhiteSpace(cuenta) ? "" : " · " + cuenta);
                        cliente = Primero(sh?.ReceiverName, s.Alias, s.ContactName, sh?.BuyerNickname) ?? cliente;
                        var que = Primero(sh?.ItemsSummary) ?? "Paquete de MercadoLibre";
                        if (que.Length > 80) que = que[..78] + "…";
                        lleva.Add(new Renglon(1, "paquete cerrado — " + que));
                        // En el total van contados por cuenta ("16 paquetes Flex FRIKAF"): se suben cerrados,
                        // lo que hay adentro ya figura en cada parada del recorrido.
                        Sumar("Paquetes MercadoLibre (van cerrados)", 1,
                            $"Paquetes {(s.Origin == "flex" ? "Flex" : "ME1")}{(string.IsNullOrWhiteSpace(cuenta) ? "" : " " + cuenta)}", nro);
                        if (envio != 0)
                        {
                            // El MISMO QR de la etiqueta: Flex = el de la app de Flex; ME1 = el de nuestra etiqueta ME1.
                            qr = s.Origin == "flex" && sh?.MeliAccount is { MeliUserId: > 0 } acc
                                ? MeliEtiquetaMe1Service.QrFlex(envio, acc.MeliUserId)
                                : $"{baseUrl}/deposito/ordenes-meli?orden={envio}";
                            qrTexto = $"Envío {envio}";
                        }
                        break;
                    }
                    case "venta_cafe":
                    {
                        int.TryParse(s.OriginRefId, out var vid);
                        ventas.TryGetValue(vid, out var v);
                        tipo = v is null ? "VENTA" : $"VENTA Nº {v.Numero}";
                        cliente = Primero(v?.ClienteNombreSnapshot, s.Alias, s.ContactName) ?? cliente;
                        if (v is not null)
                        {
                            foreach (var it in v.Items.Where(i => i.Categoria != "SERVICIO" && i.Categoria != "LIBRE" && !i.EsConceptoLibre && i.ServicioId == null))
                            {
                                // 03/12/2026: lo BONIFICADO (100% de descuento) también se carga. Su nombre viene con
                                // "(bonificación consumo septiembre)": se le saca para que sume con lo pago del mismo
                                // producto (Núcleo: 15 kg pagos + 9 bonificados = 24 kg, y la hoja no los juntaba).
                                var bonif = it.DescuentoPct >= 100;
                                var nombre = NombreVenta(it);
                                lleva.Add(new Renglon(it.Cantidad, nombre + (bonif ? " — BONIFICACIÓN" : "")));
                                var limpio = SinBonif(it.ProductoNombreSnapshot);
                                if (it.Categoria == "CAFE" && KgDe(it.Formato) is decimal kg)
                                {
                                    var mol = string.IsNullOrWhiteSpace(it.Molienda) ? null : it.Molienda!.Trim().ToLowerInvariant();
                                    Sumar("Café", it.Cantidad * kg, limpio + (mol is null ? "" : " · " + mol), nro,
                                        clave: $"{it.ProductoId?.ToString() ?? limpio}|{mol}", unidad: "kg", bonif: bonif,
                                        bolsa: it.Formato, unidades: it.Cantidad);
                                }
                                else
                                    Sumar(it.Categoria == "CAFE" ? "Café" : "Otros productos", it.Cantidad, SinBonif(nombre), nro,
                                        clave: (it.ProductoId?.ToString() ?? "") + "|" + SinBonif(nombre), bonif: bonif);
                            }
                            var total = v.ArcaImpTotal is > 0 ? v.ArcaImpTotal.Value : v.Total;
                            cobrar = v.IsPaid ? "PAGADO" : Plata(total);
                            nota = Primero(v.ComentarioArmado);
                            if (!string.IsNullOrWhiteSpace(v.PublicToken)) { qr = $"{baseUrl}/repartidor/{v.PublicToken}"; qrTexto = $"Comprobante {v.Numero}"; }
                        }
                        break;
                    }
                    case "alquiler":
                    {
                        int.TryParse(s.OriginRefId, out var rid);
                        alqs.TryGetValue(rid, out var r);
                        // Retiro: ya se entregó, o la parada es del día del retiro (y no del de la entrega).
                        esRetiro = r is not null && (r.EntregadoAt != null
                                   || (s.FechaReparto == r.FechaRetiro.Date && r.FechaRetiro.Date != r.FechaEntrega.Date));
                        tipo = r is null ? "ALQUILER" : $"ALQUILER · {(esRetiro ? "RETIRO" : "ENTREGA")} {r.Numero}";
                        if (esRetiro) tipo += " — SE TRAE";
                        cliente = Primero(r?.ClienteNav?.Nombre, s.Alias, s.ContactName) ?? cliente;
                        if (r is not null)
                        {
                            // Solo equipos del catálogo: los renglones escritos a mano suelen ser fletes o conceptos.
                            foreach (var it in r.Items.Where(i => i.EquipoId != null && i.Cantidad > 0))
                            {
                                var cant = esRetiro ? Math.Max(0, it.Cantidad - it.CantidadDevuelta) : it.Cantidad;
                                if (cant <= 0) continue;
                                var nombre = Primero(it.EquipoNav?.Nombre, it.Descripcion) ?? "Equipo";
                                lleva.Add(new Renglon(cant, nombre));
                                if (!esRetiro) Sumar("Alquiler", cant, nombre, nro);
                            }
                            var saldo = Math.Max(0m, r.MontoTotal - r.Sena - r.MontoCobrado);
                            if (!esRetiro && saldo > 0.5m) cobrar = Plata(saldo) + " saldo";
                            var cuando = r.FechaEvento is { } fe ? $"evento {fe.ToString("ddd dd/MM", Es)}" : null;
                            nota = esRetiro ? "Contar antes de subir. Si falta algo, anotarlo: ____________" : cuando;
                            if (!string.IsNullOrWhiteSpace(r.PublicToken)) { qr = $"{baseUrl}/alquiler/{r.PublicToken}"; qrTexto = $"Remito {r.Numero}"; }
                        }
                        break;
                    }
                    case "visita":
                    {
                        int.TryParse(s.OriginRefId, out var vid);
                        visitas.TryGetValue(vid, out var v);
                        tipo = v is null ? "VISITA" : $"VISITA Nº {v.Numero:D4}";
                        nota = s.Notas;
                        sinMerca = true;
                        if (!string.IsNullOrWhiteSpace(v?.PublicToken)) { qr = $"{baseUrl}/visita/{v.PublicToken}"; qrTexto = "Recibo de visita"; }
                        break;
                    }
                    case "cobranza":
                    {
                        tipo = "COBRANZA";
                        sinMerca = true;
                        try
                        {
                            var ac = await _cobranzas.ACobrarAsync(s.OriginRefId);
                            if (ac.Pesos > 0.01m) cobrar = Plata(ac.Pesos);
                            if (ac.Usd is > 0m) cobrar = (cobrar is null ? "" : cobrar + " + ") + "USD " + ac.Usd.Value.ToString("N0", Es);
                            nota = "No lleva mercadería · " + ac.Detalle;
                        }
                        catch { nota = "No lleva mercadería"; }
                        break;
                    }
                    default:
                        tipo = "PARADA";
                        nota = s.Notas;
                        break;
                }

                var dir = string.IsNullOrWhiteSpace(s.Localidad) ? s.Direccion : $"{s.Direccion} · {s.Localidad}";
                paradas.Add(new Parada(nro, tipo, cliente, dir, s.Telefono, lleva, nota, cobrar, qr, qrTexto, esRetiro, sinMerca,
                    (double)s.Latitude, (double)s.Longitude));
            }

            string? qrCelu = drv?.CafeRepartidorId is int rid2 && tokens.TryGetValue(rid2, out var tok)
                ? $"{baseUrl}/mis-pedidos/{tok}" : null;
            var orden = new[] { "Café", "Otros productos", "Alquiler", "Paquetes MercadoLibre (van cerrados)" };
            var tots = totales.Values
                .OrderBy(t => Array.IndexOf(orden, t.Grupo)).ThenBy(t => t.VaA.Min).ThenBy(t => t.Nombre).ToList();
            hojas.Add(new Hoja(drv?.Nombre ?? "Repartidor", dia, paradas, tots, qrCelu, bultos));
        }
        return hojas.OrderBy(h => h.Repartidor).ToList();
    }

    private static readonly System.Text.RegularExpressions.Regex RxBonif =
        new(@"\s*\(bonificaci[oó]n[^)]*\)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    private static string SinBonif(string? n) => RxBonif.Replace(n ?? "", "").Trim();
    private static decimal? KgDe(string? formato) => (formato ?? "").ToUpperInvariant() switch
    {
        "1KG" => 1m, "MEDIO" => 0.5m, "CUARTO" => 0.25m, _ => null
    };
    private static string Num(decimal n) => n.ToString("0.##", Es);

    private static string NombreVenta(CafeVentaItem it)
    {
        var n = SinBonif(it.ProductoNombreSnapshot);
        if (it.Categoria == "CAFE")
        {
            var fmt = it.Formato switch { "1KG" => "1 kg", "MEDIO" => "½ kg", "CUARTO" => "¼ kg", _ => null };
            if (fmt is not null && !n.Contains(fmt, StringComparison.OrdinalIgnoreCase)) n += " " + fmt;
            if (!string.IsNullOrWhiteSpace(it.Molienda)) n += " · " + it.Molienda!.Trim().ToLowerInvariant();
        }
        return n;
    }

    // ───────────── PDF ─────────────

    private static byte[] QrPng(string texto)
    {
        using var gen = new QRCoder.QRCodeGenerator();
        using var data = gen.CreateQrCode(texto, QRCoder.QRCodeGenerator.ECCLevel.L);
        return new QRCoder.PngByteQRCode(data).GetGraphic(6, new byte[] { 0, 0, 0 }, new byte[] { 255, 255, 255 }, drawQuietZones: false);
    }

    private static void Casillero(IContainer c) => c.AlignCenter().Width(10).Height(10).Border(1).BorderColor(Colors.Black);

    /// <summary>02/12/2026: le pone a cada hoja el mapa de su zona (una página aparte, después del listado).</summary>
    public async Task AgregarMapasAsync(List<Hoja> hojas)
    {
        var http = _http.CreateClient();
        http.Timeout = TimeSpan.FromSeconds(20);
        foreach (var h in hojas)
            h.Mapa = await HojaDeRutaMapa.GenerarAsync(http,
                h.Paradas.Select(p => new HojaDeRutaMapa.Punto(p.Nro, p.Lat, p.Lng)).ToList(), 1100, 1520);
    }

    /// <param name="soloResumen">03/12/2026: solo el encabezado y "Lo que sube a la camioneta" (sin el recorrido).</param>
    public byte[] Generar(List<Hoja> hojas, bool soloResumen = false)
    {
        var doc = Document.Create(container =>
        {
            foreach (var h in hojas)
            {
                container.Page(page => Pagina(page, h, soloResumen));
                if (h.Mapa is not null) container.Page(page => PaginaMapa(page, h));
            }
        });
        return doc.GeneratePdf();
    }

    private static void PaginaMapa(PageDescriptor page, Hoja h)
    {
        page.Size(PageSizes.A4);
        page.Margin(26);
        page.DefaultTextStyle(x => x.FontSize(8.5f).FontColor(Colors.Black));
        var sinUbic = h.Paradas.Where(p => Math.Abs(p.Lat) < 0.0001 || Math.Abs(p.Lng) < 0.0001).Select(p => p.Nro).ToList();
        page.Content().Column(c =>
        {
            c.Item().Text(t =>
            {
                t.Span($"MAPA DE LA ZONA · {h.Repartidor.ToUpperInvariant()}").FontSize(13).Bold();
                t.Span($"   {h.Dia:dd/MM/yyyy} · los números son el orden del recorrido").FontSize(8.5f).FontColor(Colors.Grey.Darken1);
            });
            if (sinUbic.Count > 0)
                c.Item().Text($"Sin ubicación en el mapa: parada{(sinUbic.Count == 1 ? "" : "s")} {string.Join(", ", sinUbic)}.")
                    .FontSize(8).Italic().FontColor(Colors.Grey.Darken2);
            c.Item().PaddingTop(6).Border(0.5f).BorderColor(Colors.Grey.Medium).Image(h.Mapa!).FitArea();
        });
        page.Footer().AlignRight().Text($"{h.Repartidor} · {h.Dia:dd/MM} · mapa").FontSize(7).FontColor(Colors.Grey.Medium);
    }

    private static void Pagina(PageDescriptor page, Hoja h, bool soloResumen = false)
    {
        page.Size(PageSizes.A4);
        page.Margin(26);
        page.DefaultTextStyle(x => x.FontSize(8.5f).FontColor(Colors.Black));

        var entregas = h.Paradas.Count(p => !p.EsRetiro && !p.SinMercaderia);
        var retiros = h.Paradas.Count(p => p.EsRetiro);
        var otras = h.Paradas.Count(p => p.SinMercaderia);
        var bultos = h.Bultos;
        var diaTxt = h.Dia.ToString("dddd dd/MM/yyyy", Es);
        diaTxt = char.ToUpper(diaTxt[0]) + diaTxt[1..];

        page.Content().Column(todo =>
        {
        // El encabezado grande va solo arriba de la primera página (no se repite: ahorra lugar).
        todo.Item().PaddingBottom(4).BorderBottom(1.5f).PaddingBottom(6).Row(r =>
        {
            r.RelativeItem().Column(c =>
            {
                c.Item().Text($"HOJA DE RUTA · {h.Repartidor.ToUpperInvariant()}").FontSize(15).Bold();
                c.Item().Text($"{diaTxt} · {h.Paradas.Count} {(h.Paradas.Count == 1 ? "parada" : "paradas")}").FontSize(9).FontColor(Colors.Grey.Darken2);
                c.Item().PaddingTop(3).Text(t =>
                {
                    void Dato(int n, string que) { t.Span(n.ToString()).FontSize(12).Bold(); t.Span($" {que}     ").FontSize(9); }
                    Dato(entregas, entregas == 1 ? "entrega" : "entregas");
                    if (retiros > 0) Dato(retiros, retiros == 1 ? "retiro" : "retiros");
                    if (otras > 0) Dato(otras, otras == 1 ? "cobranza / visita" : "cobranzas / visitas");
                    Dato(bultos, "bultos a subir");
                });
            });
            if (h.QrCelu is not null)
                r.ConstantItem(62).Column(c =>
                {
                    c.Item().AlignRight().Width(50).Height(50).Image(QrPng(h.QrCelu)).FitArea();
                    c.Item().AlignRight().Text("Tu lista en el celu").FontSize(6.5f).FontColor(Colors.Grey.Darken1);
                });
        });

        todo.Item().PaddingTop(6).Column(col =>
        {
            // 1 · Lo que sube
            col.Item().Text(t =>
            {
                t.Span("1 · LO QUE SUBE A LA CAMIONETA").Bold().FontSize(10);
                t.Span("  — todo junto, para controlar antes de salir").FontSize(8).FontColor(Colors.Grey.Darken1);
            });
            if (h.Totales.Count == 0)
                col.Item().PaddingVertical(4).Text("No lleva mercadería.").Italic().FontColor(Colors.Grey.Darken1);
            else
                col.Item().PaddingTop(3).Table(tb =>
                {
                    tb.ColumnsDefinition(cd => { cd.ConstantColumn(48); cd.RelativeColumn(); cd.ConstantColumn(64); cd.ConstantColumn(42); cd.ConstantColumn(48); });
                    tb.Header(hd =>
                    {
                        static IContainer H(IContainer x) => x.BorderBottom(1).PaddingVertical(2).PaddingHorizontal(3);
                        hd.Cell().Element(H).AlignRight().Text("Cant.").FontSize(7.5f).FontColor(Colors.Grey.Darken1);
                        hd.Cell().Element(H).Text("Producto").FontSize(7.5f).FontColor(Colors.Grey.Darken1);
                        hd.Cell().Element(H).Text("Va a (parada)").FontSize(7.5f).FontColor(Colors.Grey.Darken1);
                        hd.Cell().Element(H).AlignCenter().Text("Subió").FontSize(7.5f).FontColor(Colors.Grey.Darken1);
                        hd.Cell().Element(H).AlignCenter().Text("Controló").FontSize(7.5f).FontColor(Colors.Grey.Darken1);
                    });
                    static IContainer C(IContainer x) => x.BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten1).PaddingVertical(2).PaddingHorizontal(3);
                    string? grupo = null;
                    foreach (var t in h.Totales)
                    {
                        if (t.Grupo != grupo)
                        {
                            grupo = t.Grupo;
                            // Café: el total de kg de todo el café del repartidor, al lado del título.
                            var kgCafe = h.Totales.Where(x => x.Grupo == grupo && x.Unidad == "kg").Sum(x => x.Cant);
                            tb.Cell().ColumnSpan(5).PaddingTop(4).PaddingLeft(37).Text(t2 =>
                            {
                                t2.Span(grupo.ToUpperInvariant()).FontSize(7.5f).Bold().FontColor(Colors.Grey.Darken2);
                                if (kgCafe > 0) t2.Span($"   —   {Num(kgCafe)} kg de café en total").FontSize(8.5f).Bold();
                            });
                        }
                        tb.Cell().Element(C).AlignRight().Text(Num(t.Cant) + (t.Unidad is null ? "" : " " + t.Unidad)).FontSize(11).Bold();
                        tb.Cell().Element(C).AlignMiddle().Column(cc =>
                        {
                            cc.Item().Text(t.Nombre);
                            var det = new List<string>();
                            // En qué bolsas va, si no es todo de 1 kg ("20 × 1 kg + 8 × ½ kg").
                            if (t.Bolsas is { Count: > 0 } bs && !(bs.Count == 1 && bs.ContainsKey("1KG")))
                                det.Add(string.Join(" + ", bs.OrderBy(b => b.Key switch { "1KG" => 0, "MEDIO" => 1, _ => 2 })
                                    .Select(b => $"{b.Value} × {b.Key switch { "1KG" => "1 kg", "MEDIO" => "½ kg", "CUARTO" => "¼ kg", _ => b.Key }}")));
                            if (t.Bonif > 0)
                                det.Add(t.Bonif >= t.Cant ? "todo bonificación"
                                    : $"{Num(t.Cant - t.Bonif)}{(t.Unidad is null ? "" : " " + t.Unidad)} pagos + {Num(t.Bonif)}{(t.Unidad is null ? "" : " " + t.Unidad)} BONIFICACIÓN");
                            if (det.Count > 0) cc.Item().Text(string.Join(" · ", det)).FontSize(7.5f).Bold();
                        });
                        tb.Cell().Element(C).AlignMiddle().Text(t.VaA.Count > 6 ? $"{t.VaA.Count} paradas" : string.Join(", ", t.VaA));
                        tb.Cell().Element(C).AlignMiddle().Element(Casillero);
                        tb.Cell().Element(C).AlignMiddle().Element(Casillero);
                    }
                });

            // 2 · Recorrido (no va si pidieron solo el resumen)
            if (!soloResumen)
            {
            col.Item().PaddingTop(10).Text(t =>
            {
                t.Span("2 · RECORRIDO EN ORDEN").Bold().FontSize(10);
                t.Span("  — con el QR de cada etiqueta o comprobante").FontSize(8).FontColor(Colors.Grey.Darken1);
            });
            col.Item().PaddingTop(3).Table(tb =>
            {
                tb.ColumnsDefinition(cd => { cd.ConstantColumn(22); cd.RelativeColumn(); cd.ConstantColumn(70); cd.ConstantColumn(46); cd.ConstantColumn(40); cd.ConstantColumn(44); });
                tb.Header(hd =>
                {
                    static IContainer H(IContainer x) => x.BorderBottom(1).PaddingVertical(2).PaddingHorizontal(3);
                    hd.Cell().Element(H).Text("#").FontSize(7.5f).FontColor(Colors.Grey.Darken1);
                    hd.Cell().Element(H).Text("Parada · qué lleva").FontSize(7.5f).FontColor(Colors.Grey.Darken1);
                    hd.Cell().Element(H).Text("Cobrar").FontSize(7.5f).FontColor(Colors.Grey.Darken1);
                    hd.Cell().Element(H).Text("QR").FontSize(7.5f).FontColor(Colors.Grey.Darken1);
                    hd.Cell().Element(H).AlignCenter().Text("Subió").FontSize(7.5f).FontColor(Colors.Grey.Darken1);
                    hd.Cell().Element(H).AlignCenter().Text("Entregó").FontSize(7.5f).FontColor(Colors.Grey.Darken1);
                });
                foreach (var p in h.Paradas)
                {
                    var fondo = p.EsRetiro ? Colors.Grey.Lighten3 : Colors.White;
                    IContainer C(IContainer x) => x.Background(fondo).BorderBottom(0.5f).BorderColor(Colors.Grey.Medium).PaddingVertical(3).PaddingHorizontal(3);
                    tb.Cell().Element(C).Text(p.Nro.ToString()).FontSize(13).Bold();
                    tb.Cell().Element(C).Column(c =>
                    {
                        c.Item().Text(t =>
                        {
                            t.Span(p.Tipo + "   ").FontSize(7).Bold().FontColor(Colors.Grey.Darken3);
                            t.Span(p.Cliente).FontSize(9.5f).Bold();
                            t.Span(" · " + p.Direccion + (string.IsNullOrWhiteSpace(p.Telefono) ? "" : " · " + p.Telefono)).FontColor(Colors.Grey.Darken2);
                        });
                        if (p.Lleva.Count > 0)
                            c.Item().Text(t =>
                            {
                                for (int i = 0; i < p.Lleva.Count; i++)
                                {
                                    t.Span(p.Lleva[i].Cant + " ").Bold();
                                    t.Span(p.Lleva[i].Nombre + (i < p.Lleva.Count - 1 ? "     " : ""));
                                }
                            });
                        if (!string.IsNullOrWhiteSpace(p.Nota))
                            c.Item().Text(p.Nota!).Italic().FontSize(7.5f).FontColor(Colors.Grey.Darken2);
                    });
                    tb.Cell().Element(C).Text(p.Cobrar ?? "—").Bold();
                    tb.Cell().Element(C).Column(c =>
                    {
                        if (p.Qr is null) { c.Item().Text(""); return; }
                        c.Item().Width(38).Height(38).Image(QrPng(p.Qr)).FitArea();
                    });
                    if (p.EsRetiro)
                    {
                        tb.Cell().ColumnSpan(2).Element(C).AlignCenter().Row(r =>
                        {
                            r.AutoItem().PaddingRight(4).Text("Trajo").FontSize(7.5f);
                            r.AutoItem().Element(Casillero);
                        });
                    }
                    else
                    {
                        if (p.SinMercaderia) tb.Cell().Element(C).AlignCenter().Text("—");
                        else tb.Cell().Element(C).Element(Casillero);
                        tb.Cell().Element(C).Element(Casillero);
                    }
                }
            });

            col.Item().PaddingTop(5).Text("Los QR son los mismos de la etiqueta o el comprobante: si el papel se rompe o se moja, se escanean desde esta hoja.")
                .FontSize(7).FontColor(Colors.Grey.Darken1);
            }

            // Pie para completar a mano
            col.Item().PaddingTop(12).ShowEntire().Column(c =>
            {
                c.Item().Text("Salió del depósito a las ________   ·   Volvió a las ________   ·   Plata que trae $ ______________").FontSize(9);
                c.Item().PaddingTop(8).Text("Volvió sin entregar: ______________________________________________________________").FontSize(9);
                c.Item().PaddingTop(26).Row(r =>
                {
                    r.RelativeItem().BorderTop(1).PaddingTop(2).Text("Firma de quien armó / controló").FontSize(7.5f).FontColor(Colors.Grey.Darken2);
                    r.ConstantItem(18);
                    r.RelativeItem().BorderTop(1).PaddingTop(2).Text("Firma del repartidor (salida)").FontSize(7.5f).FontColor(Colors.Grey.Darken2);
                    r.ConstantItem(18);
                    r.RelativeItem().BorderTop(1).PaddingTop(2).Text("Firma depósito (vuelta)").FontSize(7.5f).FontColor(Colors.Grey.Darken2);
                });
            });
        });
        });

        page.Footer().AlignRight().Text(t =>
        {
            t.Span($"{h.Repartidor} · {h.Dia:dd/MM} · página ").FontSize(7).FontColor(Colors.Grey.Medium);
            t.CurrentPageNumber().FontSize(7).FontColor(Colors.Grey.Medium);
            t.Span(" de ").FontSize(7).FontColor(Colors.Grey.Medium);
            t.TotalPages().FontSize(7).FontColor(Colors.Grey.Medium);
        });
    }
}
