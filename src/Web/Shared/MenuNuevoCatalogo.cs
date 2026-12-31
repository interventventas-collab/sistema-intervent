namespace Web.Shared;

/// <summary>
/// 2026-11-06: menú nuevo ordenado según las 5 partes del negocio (pedido del dueño):
/// Ventas por fuera · Frikaf · MercadoLibre · Intereventos · Logística, y aparte lo que
/// comparten todas (Stock y compras, Productos y precios, Plata, Empleados).
/// Por ahora lo ve SOLO el usuario admin (MainLayout.MenuNuevo); los demás siguen con el menú
/// de siempre. Cada pantalla está en UN solo lugar: lo que está acá no se repite en el costado.
/// </summary>
public static class MenuNuevoCatalogo
{
    /// <summary>Un renglón del menú. Seccion != null = título chiquito antes del renglón.
    /// Permiso null = lo ve cualquiera que vea el menú. Externo = abre la página entera (mapa).
    /// Nuevo = con botón + pegado que carga uno nuevo (venta, cobranza, alquiler, pago).
    /// SoloCelu = en compu ya está a la vista en la barra, así que no se repite en el cajón.</summary>
    public record Item(string Label, string Href, string? Permiso = null, string? Seccion = null, bool Externo = false,
                       string? Nuevo = null, bool SoloCelu = false);

    /// <summary>Nuevo = el desplegable lleva un + pegado que carga uno nuevo (alquiler, stock, compra).</summary>
    /// <summary>13/11/2026: Directo = la sección es UN renglón que lleva a esa pantalla (ej. Stock → /cafe/stock,
    /// que tiene botones a sus pantallas). Los Items siguen en el catálogo (buscador, íconos, favoritos).</summary>
    public record Grupo(string Titulo, string Subtitulo, bool DelNegocio, Item[] Items, string? Nuevo = null, string? Directo = null);

    /// <summary>Botones directos de todos los días (un clic, sin abrir nada).</summary>
    public static readonly Item[] Directos =
    {
        // 2026-11-10: la barra de arriba queda con estos 5 solos, en este orden (pedido del dueño).
        new("Preparación", "/cafe/preparacion"),
        new("Ventas", "/cafe/ventas", Nuevo: "venta"),
        new("Cobranzas", "/cafe/tesoreria/cobranzas", Nuevo: "cobranza"),
        new("Pagos", "/cafe/tesoreria/pagos", Nuevo: "pago"),
        new("MAPEO", "/mapeo?full=1", Externo: true),
    };

    /// <summary>Tienen su + en el desplegable (Stock, Intereventos): no vuelven como botón suelto,
    /// aunque el orden guardado en la base todavía los traiga.</summary>
    public static readonly HashSet<string> NoDirectos = new(StringComparer.OrdinalIgnoreCase)
    {
        "/cafe/stock-masivo",
        "/alquileres/reservas",
    };

    /// <summary>"Clientes" antes se llamaba así: lo acomodado y su color siguen guardados con ese nombre.</summary>
    private const string TITULO_VIEJO_CLIENTES = "Ventas por fuera";

    public static readonly Grupo[] Grupos =
    {
        new("Clientes", "WhatsApp, teléfono, en persona", true, new Item[]
        {
            new("Ventas", "/cafe/ventas"),
            new("Cobranzas", "/cafe/tesoreria/cobranzas"),
            new("¿Quién me debe?", "/cafe/clientes/panel-deudas"),
            new("Presupuestos", "/cafe/presupuestos"),
            new("Pedidos de Gaby", "/cafe/preventas"),
            new("Pedidos de WhatsApp", "/cafe/pedidos-whatsapp"),
            new("Visitas", "/visitas"),
            new("Clientes", "/cafe/clientes"),
            new("Precios y descuentos especiales", "/cafe/precios-especiales"),
        }),
        // 2026-11-29: 📨 Comunicaciones = sección con sus canales (pedido del dueño: tarjeta en el medio,
        // al lado de Clientes). Título → /comunicaciones; cada canal abre su pantalla con la columna de canales.
        new("Comunicaciones", "WhatsApp, preguntas, correos y chat", true, new Item[]
        {
            new("WhatsApp", "/whatsapp", "cafe-depositos"),
            new("WhatsApp Web", "/whatsapp-web"),
            new("Preguntas MeLi", "/meli/preguntas", "publicaciones"),
            new("Posventa MeLi", "/meli/posventa", "publicaciones"),
            new("Correos", "/mis-alertas?tipo=EMAIL_REMITENTE"),
            new("Llamadas", "/llamadas", "cafe-depositos"),
            new("Chat del equipo", "/chat"),
        }, Directo: "/comunicaciones"),
        new("Frikaf", "solo café", true, new Item[]
        {
            // 2026-12-02: ☕ Stock de café (tolvas): ver los kilos de cada café y cargar lo tostado.
            new("Stock de café", "/cafe/stock-cafe", "cafe-depositos"),
            new("Kilos de café vendidos", "/panorama?ver=kg"),
            new("Máquinas (comodato y financiación)", "/cafe/maquinas"),
            new("Fichas técnicas de café", "/cafe/fichas-tecnicas"),
            new("Post-venta café (molienda)", "/meli/postventa-cafe", "publicaciones"),
        }),
        new("MercadoLibre", "las 2 cuentas", true, new Item[]
        {
            new("Publicaciones", "/publicaciones-nueva", "publicaciones"),
            new("Órdenes", "/ordenes", "ordenes"),
            // 2026-11-29: "Preguntas" se mudó a 💬 Comunicaciones (ver Canales).
            new("Respuestas automáticas", "/meli/respuestas-automaticas", "publicaciones"),
            new("Clonar publicación", "/meli/clonar", "publicaciones"),
            new("SKUs MeLi", "/cafe/skus-meli"),
            new("Reservados MeLi", "/cafe/reservados"),
            new("Cobros Mercado Pago", "/mercadopago/cobranzas", "cafe-tesoreria"),
            new("Teléfonos clientes MeLi", "/cafe/telefonos-clientes-meli", "cafe-telefonos-meli"),
        }),
        new("Intereventos", "alquileres", true, new Item[]
        {
            new("Inicio", "/alquileres", "alquileres"),
            new("Reservas", "/alquileres/reservas", "alquileres"),
            new("Calendario", "/alquileres/calendario", "alquileres"),
            new("Equipos", "/alquileres/equipos", "alquileres"),
            new("Fletes", "/alquileres/fletes", "alquileres"),
            new("Texto del presupuesto", "/alquileres/texto", "alquileres"),
        }, Nuevo: "alquiler"),
        new("Logística", "armado y reparto", true, new Item[]
        {
            new("Preparación de pedidos", "/cafe/preparacion"),
            new("Mapa de reparto", "/mapeo?full=1", Externo: true),
            new("Clientes mapeados", "/cafe/clientes-mapeados"),
            new("Repartidores", "/cafe/repartidores"),
            new("Viajes Nacho", "/viajes"),
            // 18/11/2026: cargas de Shell Flota por vehículo (las trae el robot del saldo). Solo admin.
            // 19/11: pasa de Plata a Logística (pedido del dueño: el combustible es del reparto).
            new("Combustible", "/combustible"),
            new("Arqueo repartidor", "/cafe/arqueo-repartidor"),
            new("Entregas me1", "/meli/me1/entregas", "me1"),
            new("Códigos postales me1", "/meli/me1/codigos-postales", "me1"),
        }),
        new("Stock", "", false, new Item[]
        {
            // 13/11/2026: la pantalla de entrada también es una pantalla del catálogo, así se puede
            // elegir en los botones grandes, el botón de abajo y el buscador (en el menú es el renglón Stock).
            new("Stock", "/cafe/stock"),
            new("Cargar stock", "/cafe/stock-masivo"),
            // 02/12/2026: devoluciones de MeLi que vuelven al depósito (el stock se suma al confirmar).
            new("Devoluciones MeLi", "/stock/devoluciones"),
            // 30/12/2026: lo que nosotros le devolvemos al proveedor.
            new("Devolver a Colombraro", "/stock/devolver-colombraro"),
            new("Vencimientos", "/cafe/vencimientos"),
            // 26/12/2026: editor de etiquetas térmicas con modelos guardados.
            new("Crear etiquetas", "/etiquetas"),
            new("Historial stock", "/cafe/historial-stock"),
            new("Faltantes para pedir", "/stock/ideal"),
            new("Reposición / pedidos", "/stock/reposicion"),
            new("Ubicaciones", "/cafe/ubicaciones"),
            new("Plano del depósito", "/deposito/plano"),
            new("Tareas del depósito", "/deposito/tareas"),
            new("Valor de stock", "/stock/valuacion"),
        }, Nuevo: "stock", Directo: "/cafe/stock"),
        new("Compras", "", false, new Item[]
        {
            new("Proveedores", "/cafe/proveedores"),
            new("¿A quién le debo?", "/cafe/proveedores-ctacte"),
            // 18/11/2026: "Facturas de compra" (pestaña de Contadora) → lista propia con las nuevas marcadas.
            new("Facturas recibidas", "/compras/facturas-recibidas", "contadora"),
            new("Pagos a proveedores", "/cafe/tesoreria/pagos"),
            new("Compras", "/cafe/compras"),
            // 18/11/2026: "#gasto" por WhatsApp (pendientes, aplicados con ✅, rechazados, comentarios).
            new("Gastos.com", "/compras/gastos-whatsapp", "contadora"),
        }, Nuevo: "compra"),
        new("Productos y precios", "", false, new Item[]
        {
            new("Productos", "/cafe/productos"),
            new("Listas de precios", "/cafe/listas-precios"),
            new("Listas personalizadas", "/cafe/listas-precios-custom"),
            new("Precios de packs", "/cafe/packs-control"),
            // 2026-11-29: frikaf.com.ar manejada desde el sistema (precios, ocultar/destacar, portada, colores) + 🔥 Rematar.
            new("Tienda web", "/tienda-web"),
            new("🔥 Rematar", "/tienda-web?tab=rematar"),
        }),
        new("Plata", "", false, new Item[]
        {
            new("Cajas", "/cafe/tesoreria/cajas", "cafe-tesoreria"),
            new("Cheques", "/cafe/tesoreria/cheques-todos", "cafe-tesoreria"),
            new("Plata que entró", "/plata-que-entro", "cafe-tesoreria"),
            new("Cobranzas a aprobar", "/cafe/cobranzas-pendientes", "cafe-tesoreria"),
            new("Pagos a confirmar", "/tesoreria/pagos-pendientes", "cafe-tesoreria"),
            new("Extracto banco", "/cafe/tesoreria/extracto-banco", "cafe-tesoreria"),
            new("Resumen tesorería", "/cafe/tesoreria/resumen", "cafe-tesoreria"),
            new("Nitro", "/vault"),
            new("DINA", "/dina"),   // 30/11/2026: ahorro cifrado (clave de Nitro)
        }),
        // 18/11/2026: tarjeta propia de Impuestos (antes "Impuestos y VEP" estaba en Plata). Solo admin.
        new("Impuestos", "", false, new Item[]
        {
            new("Impuestos y VEP", "/impuestos"),
            new("ARCA (AFIP)", "/impuestos?ver=AFIP"),
            new("Ingresos brutos", "/impuestos?ver=IIBB"),
        }),
        new("Empleados", "", false, new Item[]
        {
            new("Horario", "/horas-extras"),
            new("Ficha empleados", "/nominas/empleados", "nominas"),
            new("Vacaciones", "/nominas/vacaciones", "nominas"),
            new("¿Cuánto debo pagar?", "/nominas/panel", "nominas"),
            new("Liquidaciones", "/nominas/liquidaciones", "nominas"),
            // 2026-11-16: Horas extras, Comisiones, Feriados, Aguinaldo y Plus ahora se cargan desde
            // Liquidaciones (botones "+ ..." que abren una ventana). Las direcciones viejas llevan ahí.
        }),
    };

    // ───────────── Orden acomodado por el dueño (✏ Acomodar) ─────────────
    // Se guarda en la base (api/menu-config) como listas de direcciones. Las etiquetas y permisos
    // salen siempre de este archivo, así que un cambio de nombre acá no rompe lo acomodado.

    public record GrupoOrden(string Titulo, List<string> Items);
    /// <summary>Colores: clave = título de sección o dirección de pantalla → nombre de pastel.</summary>
    /// <summary>Iconos (2026-11-10): clave = título de sección o dirección de pantalla → emoji que eligió el dueño.</summary>
    public record Orden(List<string> Directos, List<GrupoOrden> Grupos, List<string> Mas,
                        Dictionary<string, string>? Colores = null, List<string>? Costado = null,
                        Dictionary<string, string>? Iconos = null, List<string>? Pastillas = null,
                        Dictionary<string, List<string>>? Favoritos = null, Dictionary<string, string>? FavEstilo = null);

    /// <summary>Clave de "grupo de fábrica" para lo del costado suelto ("" = Más pantallas).</summary>
    public const string CLAVE_COSTADO = "◧";

    /// <summary>2026-11-06: colores pastel que el dueño puede ponerle a secciones y pantallas.
    /// Fondo suave + borde un poco más fuerte (para la rayita de la sección).</summary>
    public static readonly (string Clave, string Nombre, string Fondo, string Borde)[] Pasteles =
    {
        ("rosa", "Rosa", "#fce7f3", "#f9a8d4"),
        ("durazno", "Durazno", "#ffedd5", "#fdba74"),
        ("amarillo", "Amarillo", "#fef9c3", "#facc15"),
        ("verde", "Verde", "#dcfce7", "#86efac"),
        ("menta", "Menta", "#ccfbf1", "#5eead4"),
        ("celeste", "Celeste", "#dbeafe", "#93c5fd"),
        ("lavanda", "Lavanda", "#ede9fe", "#c4b5fd"),
        ("cafe", "Café con leche", "#efe4d6", "#c8a27c"),
        // 2026-11-07: más variedad (pedido del dueño). Siguen siendo suaves para que el texto se lea.
        ("rojo", "Rojo suave", "#fee2e2", "#fca5a5"),
        ("coral", "Coral", "#ffe4d6", "#fb923c"),
        ("mostaza", "Mostaza", "#fdf0c4", "#eab308"),
        ("lima", "Lima", "#ecfccb", "#a3e635"),
        ("salvia", "Salvia", "#e3ede4", "#9cb8a0"),
        ("turquesa", "Turquesa", "#cffafe", "#22d3ee"),
        ("azul", "Azul", "#e0e7ff", "#818cf8"),
        ("violeta", "Violeta", "#f3e8ff", "#c084fc"),
        ("fucsia", "Fucsia", "#fae8ff", "#e879f9"),
        ("gris", "Gris", "#f1f5f9", "#94a3b8"),
        ("arena", "Arena", "#f5f0e6", "#d6c7a1"),
        ("plomo", "Plomo", "#e5e7eb", "#4b5563"),
    };

    public static (string Fondo, string Borde)? Pastel(string? clave)
    {
        if (string.IsNullOrEmpty(clave)) return null;
        foreach (var p in Pasteles) if (p.Clave == clave) return (p.Fondo, p.Borde);
        return null;
    }

    public static bool EsDirectoDeFabrica(string href)
        => Directos.Any(d => string.Equals(d.Href, href, StringComparison.OrdinalIgnoreCase));

    /// <summary>Cómo queda el menú para mostrar: grupos con sus renglones ya ordenados.</summary>
    public record GrupoArmado(Grupo Grupo, List<Item> Items);
    public record Armado(List<Item> Directos, List<GrupoArmado> Grupos, List<Item> Mas,
                         Dictionary<string, string> Colores, List<Item> Costado,
                         Dictionary<string, string>? Iconos = null, List<string>? Pastillas = null,
                         Dictionary<string, List<string>>? Favoritos = null, Dictionary<string, string>? FavEstilo = null);

    /// <summary>2026-11-10: emojis para elegir en ✏ Acomodar (pedido del dueño: "poner íconos yo").</summary>
    /// <summary>2026-11-10 (2ª): más emojis y ordenados por tema del negocio (café, envases y
    /// limpieza, eventos, ventas, plata, reparto, oficina, colores). Pedido del dueño.</summary>
    public static readonly (string Tema, string[] Lista)[] EmojiGrupos =
    {
        ("Café", new[] { "☕","🫘","🫖","🍵","🧋","🥛","🍫","🍪","🥐","🧁","🍰","🍩","🥤","🧃","🍦","🍨","🧉","🍯","🧂","🍬" }),
        ("Envases y limpieza", new[] { "📦","🫙","🥫","🧴","🧽","🧻","🪣","🧺","🗑","🛍","🥡","🍽","🥄","🍴","🧊","🧤","🧹","🧼","🪥","🫧" }),
        ("Eventos y alquileres", new[] { "🎪","🎉","🎈","🪑","🛋","⛺","💡","🔌","🎤","🎶","🥂","🍾","🎂","🎁","🎊","🪅" }),
        ("Ventas y MercadoLibre", new[] { "🛒","🏷","💲","🧾","📈","📉","⭐","🤝","📣","🆕","🔖","🏪" }),
        ("Plata", new[] { "💵","💰","💳","🏦","💸","🪙","🧮","📊","⛽" }),
        ("Reparto", new[] { TaxiAr,"🚕","🚚","🛵","🚐","🚗","📍","🗺","🧭","🏠","🏬","🏭" }),
        ("Oficina y equipo", new[] { "📋","📝","📁","🗂","📅","⏰","📞","📱","💬","✉","🔔","👥","👤","🔧","⚙","🔑","🔒","🔍","📸","🖨" }),
        ("Colores y avisos", new[] { "🟢","🟡","🔴","🔵","🟣","🟠","⚫","⚪","🔥","❤","✅","⚠","🚨","💯" }),
    };
    public static readonly string[] Emojis = EmojiGrupos.SelectMany(g => g.Lista).Distinct().ToArray();
    /// <summary>2026-11-13: ícono dibujado (no es emoji): taxi argentino negro con techo amarillo
    /// (pedido del dueño). Se guarda como esta palabra y se pinta con <see cref="Pintar"/>.</summary>
    public const string TaxiAr = "taxi-ar";
    public const string TaxiArSvg =
        "<svg class=\"ico-dibujo\" viewBox=\"0 0 64 40\" width=\"1.25em\" height=\"1em\" style=\"vertical-align:-0.15em\" aria-label=\"Taxi\">" +
        "<rect x=\"25\" y=\"2\" width=\"14\" height=\"6\" rx=\"1.5\" fill=\"#fde047\" stroke=\"#111\" stroke-width=\"1.2\"/>" +
        "<text x=\"32\" y=\"6.8\" font-size=\"4.6\" font-weight=\"700\" font-family=\"Arial,sans-serif\" text-anchor=\"middle\" fill=\"#111\">TAXI</text>" +
        "<path d=\"M15 18 L21 9 Q22 8 24 8 L42 8 Q44 8 45 9 L51 18 Z\" fill=\"#facc15\" stroke=\"#111\" stroke-width=\"1.5\" stroke-linejoin=\"round\"/>" +
        "<path d=\"M22 17 L25 11 L31 11 L31 17 Z M34 17 L34 11 L41 11 L45 17 Z\" fill=\"#bfdbfe\" stroke=\"#111\" stroke-width=\"1\"/>" +
        "<path d=\"M4 29 Q4 20 13 18 L53 18 Q61 20 61 29 L61 31 Q61 33 59 33 L5 33 Q4 33 4 31 Z\" fill=\"#1f2937\" stroke=\"#9ca3af\" stroke-width=\"1.5\"/>" +
        "<rect x=\"57\" y=\"22\" width=\"4\" height=\"3\" rx=\"1\" fill=\"#fef08a\"/>" +
        "<rect x=\"4\" y=\"22\" width=\"3\" height=\"3\" rx=\"1\" fill=\"#ef4444\"/>" +
        "<line x1=\"32\" y1=\"19\" x2=\"32\" y2=\"31\" stroke=\"#4b5563\" stroke-width=\"1\"/>" +
        "<circle cx=\"17\" cy=\"33\" r=\"6\" fill=\"#111\" stroke=\"#9ca3af\" stroke-width=\"1.2\"/><circle cx=\"17\" cy=\"33\" r=\"2.6\" fill=\"#d1d5db\"/>" +
        "<circle cx=\"48\" cy=\"33\" r=\"6\" fill=\"#111\" stroke=\"#9ca3af\" stroke-width=\"1.2\"/><circle cx=\"48\" cy=\"33\" r=\"2.6\" fill=\"#d1d5db\"/>" +
        "</svg>";
    /// <summary>Pinta un ícono del menú: el dibujo si es uno propio (taxi), o el emoji tal cual.</summary>
    public static Microsoft.AspNetCore.Components.MarkupString Pintar(string? icono)
        => new(icono == TaxiAr ? TaxiArSvg : System.Net.WebUtility.HtmlEncode(icono ?? ""));
    /// <summary>Para lugares donde va texto solo (títulos, avisos): el taxi como emoji 🚕.</summary>
    public static string ComoTexto(string? icono) => icono == TaxiAr ? "🚕" : icono ?? "";
    /// <summary>13/11/2026: cada sección tiene su pantalla de entrada. Stock usa la suya propia (Directo);
    /// las demás, la genérica /seccion/{nombre} (Pages/Seccion.razor) con todos sus botones arriba.</summary>
    /// <summary>13/11/2026: TODO lo de una sección (pantalla de sección y tarjetas del Inicio): el orden
    /// acomodado + lo que el menú saca por tener botón propio arriba (Preparación, Mapa…), sin la
    /// propia pantalla de entrada (ej. "Stock" dentro de Stock).</summary>
    public static List<Item> TodoDeSeccion(Grupo g, IEnumerable<Item>? armados)
    {
        var lista = (armados ?? g.Items).ToList();
        var directos = Directos.Select(d => d.Href).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var it in g.Items.Where(i => directos.Contains(i.Href)).Reverse())
            if (!lista.Any(x => string.Equals(x.Href, it.Href, StringComparison.OrdinalIgnoreCase)))
                lista.Insert(0, it);
        var propia = HrefSeccion(g);
        return lista.Where(i => !string.Equals(i.Href, propia, StringComparison.OrdinalIgnoreCase)).ToList();
    }
    public static string HrefSeccion(Grupo g) => g.Directo ?? "/seccion/" + Slug(g.Titulo);
    public static Grupo? GrupoPorSlug(string slug)
        => Grupos.FirstOrDefault(g => string.Equals(Slug(g.Titulo), slug, StringComparison.OrdinalIgnoreCase));
    public static string Slug(string titulo)
    {
        var t = titulo.Trim().ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormD);
        var sb = new System.Text.StringBuilder();
        foreach (var ch in t)
        {
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch) == System.Globalization.UnicodeCategory.NonSpacingMark) continue;
            sb.Append(char.IsLetterOrDigit(ch) ? ch : '-');
        }
        return System.Text.RegularExpressions.Regex.Replace(sb.ToString(), "-+", "-").Trim('-');
    }
    public static string? IconoDe(Dictionary<string, string>? iconos, string clave)
        => iconos != null && iconos.TryGetValue(clave, out var e) && !string.IsNullOrWhiteSpace(e) ? e : null;

    private static Dictionary<string, Item>? _porHref;
    private static Dictionary<string, string>? _grupoDeFabrica;

    /// <summary>Cada pantalla una sola vez, por dirección (la primera vez que aparece).</summary>
    public static Dictionary<string, Item> PorHref
    {
        get
        {
            if (_porHref != null) return _porHref;
            var d = new Dictionary<string, Item>(StringComparer.OrdinalIgnoreCase);
            foreach (var it in Grupos.SelectMany(g => g.Items).Concat(MasPantallas).Concat(Costado).Concat(Directos))
                d.TryAdd(it.Href, it);
            return _porHref = d;
        }
    }

    /// <summary>En qué grupo venía cada pantalla de fábrica ("" = Más pantallas). Sirve para
    /// mostrar los subtítulos (Stock / Compras) solo mientras la pantalla siga en su lugar.</summary>
    public static Dictionary<string, string> GrupoDeFabrica
    {
        get
        {
            if (_grupoDeFabrica != null) return _grupoDeFabrica;
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var g in Grupos) foreach (var it in g.Items) d.TryAdd(it.Href, g.Titulo);
            foreach (var it in MasPantallas) d.TryAdd(it.Href, "");
            foreach (var it in Costado) d.TryAdd(it.Href, CLAVE_COSTADO);
            return _grupoDeFabrica = d;
        }
    }

    public static Orden OrdenDeFabrica() => new(
        Directos.Select(i => i.Href).ToList(),
        Grupos.Select(g => new GrupoOrden(g.Titulo, g.Items.Select(i => i.Href).ToList())).ToList(),
        MasPantallas.Select(i => i.Href).ToList(),
        null,
        Costado.Select(i => i.Href).ToList());

    /// <summary>Junta lo acomodado con el catálogo: lo que ya no existe se descarta, y una
    /// pantalla nueva que el dueño todavía no acomodó aparece en su grupo de fábrica.</summary>
    public static Armado Armar(Orden? o)
    {
        o ??= OrdenDeFabrica();
        var usados = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<Item> Tomar(IEnumerable<string>? hrefs, bool marcar = true, bool conCanales = false)
        {
            var r = new List<Item>();
            foreach (var h in hrefs ?? Enumerable.Empty<string>())
                // 2026-11-29: los canales de Comunicaciones no se muestran sueltos aunque estuvieran acomodados.
                if ((conCanales || !CanalesHref.Contains(h)) && PorHref.TryGetValue(h, out var it) && (!marcar || usados.Add(it.Href)))
                    r.Add(it);
            return r;
        }
        // Los directos usan su nombre corto si lo tienen ("Preparación" y no "Preparación de pedidos").
        var guardados = Tomar(o.Directos, marcar: false).DistinctBy(i => i.Href)
            .Where(i => !NoDirectos.Contains(i.Href))
            .Select(i => Directos.FirstOrDefault(d => string.Equals(d.Href, i.Href, StringComparison.OrdinalIgnoreCase)) ?? i)
            .ToList();
        // 2026-11-10: los 5 de fábrica van siempre primero y en su orden; después, si el dueño
        // marcó alguno más con ★, ese también.
        var directos = Directos.Concat(guardados.Where(i => i.Nuevo == null && !EsDirectoDeFabrica(i.Href))).ToList();
        // Cada pantalla una sola vez: lo que tiene botón directo no se repite en los desplegables.
        foreach (var d in directos) usados.Add(d.Href);
        // 18/11/2026: si aparece una sección nueva que el dueño todavía no acomodó (ej. "Impuestos"),
        // sus pantallas se mudan a ella aunque lo guardado las tuviera en otra sección.
        if (o.Grupos is { Count: > 0 })
        {
            var reservados = Grupos
                .Where(g => !o.Grupos.Any(x => x.Titulo == g.Titulo || (g.Titulo == "Clientes" && x.Titulo == TITULO_VIEJO_CLIENTES)))
                .SelectMany(g => g.Items.Select(i => i.Href))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (reservados.Count > 0)
                o = o with { Grupos = o.Grupos.Select(go => new GrupoOrden(go.Titulo, (go.Items ?? new()).Where(h => !reservados.Contains(h)).ToList())).ToList() };
        }
        var grupos = Grupos.Select(g =>
        {
            var go = o.Grupos?.FirstOrDefault(x => x.Titulo == g.Titulo)
                     ?? (g.Titulo == "Clientes" ? o.Grupos?.FirstOrDefault(x => x.Titulo == TITULO_VIEJO_CLIENTES) : null);
            return new GrupoArmado(g, Tomar(go?.Items, conCanales: g.Titulo == SECCION_COM));
        }).ToList();
        var mas = Tomar(o.Mas);
        // Lo guardado antes de que existiera el "Costado" no lo trae: va el de fábrica.
        var costado = Tomar(o.Costado ?? Costado.Select(i => i.Href).ToList());
        // Pantallas que no estaban en lo guardado (agregadas después): a su lugar de fábrica.
        foreach (var (href, it) in PorHref)
        {
            if (usados.Contains(href)) continue;
            if (!GrupoDeFabrica.TryGetValue(href, out var gt)) continue; // solo-directo
            usados.Add(href);
            if (gt == "") mas.Add(it);
            else if (gt == CLAVE_COSTADO) costado.Add(it);
            else grupos.First(x => x.Grupo.Titulo == gt).Items.Add(it);
        }
        var colores = new Dictionary<string, string>(o.Colores ?? new(), StringComparer.OrdinalIgnoreCase);
        if (colores.Remove(TITULO_VIEJO_CLIENTES, out var colorClientes)) colores.TryAdd("Clientes", colorClientes);
        // "Stock y compras" se separó en dos: cada mitad hereda el color que tenía.
        if (colores.Remove("Stock y compras", out var colorStock))
        {
            colores.TryAdd("Stock", colorStock);
            colores.TryAdd("Compras", colorStock);
        }
        var iconos = new Dictionary<string, string>(o.Iconos ?? new(), StringComparer.OrdinalIgnoreCase);
        return new Armado(directos, grupos, mas, colores, costado, iconos, o.Pastillas, o.Favoritos, o.FavEstilo);
    }

    public static Orden AOrden(Armado a) => new(
        a.Directos.Select(i => i.Href).ToList(),
        a.Grupos.Select(g => new GrupoOrden(g.Grupo.Titulo, g.Items.Select(i => i.Href).ToList())).ToList(),
        a.Mas.Select(i => i.Href).ToList(),
        new Dictionary<string, string>(a.Colores),
        a.Costado.Select(i => i.Href).ToList(),
        a.Iconos == null ? null : new Dictionary<string, string>(a.Iconos),
        a.Pastillas?.ToList(),
        a.Favoritos?.ToDictionary(k => k.Key, k => k.Value.ToList()),
        a.FavEstilo == null ? null : new Dictionary<string, string>(a.FavEstilo));

    // ───────── Favoritos (2026-11-10) ─────────
    /// <summary>Lista de arranque si el dueño todavía no armó la suya: lo de todos los días que no está en la barra.</summary>
    public static readonly string[] FavoritosDeFabrica =
    {
        "/cafe/stock-masivo", "/cafe/productos", "/cafe/catalogo", "/cafe/clientes",
        "/cafe/listas-precios", "/publicaciones-nueva", "/cafe/presupuestos", "/cafe/proveedores",
    };
    /// <summary>Clave de la lista base (la que arma el dueño) dentro de Favoritos.</summary>
    public const string FAV_BASE = "";
    /// <summary>El dueño: puede cambiar la lista base y la de los demás.</summary>
    public const string FAV_DUENO = "OSMAR";
    /// <summary>2026-11-11: prefijo de los 8 favoritos grandes del Dashboard dentro de Favoritos.</summary>
    public const string GRANDES = "GRANDES:";
    public const int CANT_GRANDES = 12;
    /// <summary>2026-11-11: los primeros 8 van arriba de Equipo hoy; los otros 4, entre Equipo hoy y Panorama.</summary>
    public const int GRANDES_ARRIBA = 8;
    public const int MAX_SUBS = 6;
    public static readonly (string Clave, string Nombre)[] FavEstilos =
    {
        ("texto", "Franja finita (texto)"),
        ("tarjetas", "Franja con tarjetitas"),
        ("menu", "En el menú de la izquierda"),
    };
    /// <summary>Ícono por defecto de cada pantalla para los favoritos (si no le pusieron uno con el lápiz).</summary>
    public static string IconoFavorito(string href) => href.ToLowerInvariant() switch
    {
        var h when h.Contains("stock") => "📦",
        var h when h.Contains("producto") => "🏷",
        var h when h.Contains("catalogo") => "📚",
        var h when h.Contains("cliente") => "👥",
        var h when h.Contains("listas-precios") => "💲",
        var h when h.Contains("publicacion") => "🛒",
        var h when h.Contains("presupuesto") => "📝",
        var h when h.Contains("comunicaciones") => "📨",
        var h when h.Contains("proveedor") => "🏭",
        var h when h.Contains("compras") => "🧾",
        var h when h.Contains("cheque") => "📄",
        var h when h.Contains("caja") => "💰",
        var h when h.Contains("alquiler") => "🎪",
        var h when h.Contains("mapeo") || h.Contains("reparto") => "🗺",
        var h when h.Contains("meli") || h.Contains("ordenes") => "🛍",
        var h when h.Contains("ventas") => "🧾",
        var h when h.Contains("horas") || h.Contains("nominas") => "🕘",
        _ => "⭐",
    };

    /// <summary>2026-11-06: lo que va suelto en el menú del costado (arriba de "Más pantallas").
    /// También se puede mover a las secciones de arriba con ✏ Acomodar, y al revés.</summary>
    public static readonly Item[] Costado =
    {
        new("Dashboard", "/", "dashboard"),
        new("Panorama", "/panorama", "dashboard"),
        // 2026-11-29: WhatsApp, Llamadas y Chat se mudaron a la sección 📨 Comunicaciones.
        new("Mis alertas", "/mis-alertas", SoloCelu: true),
        new("Automatizaciones y alertas", "/automatizaciones"),
        // 30/11/2026: "Compartido" ahora es la sección 📂 Carpetas de la ☁ Nube.
        new("Nube", "/nube?ver=carpetas", "compartido"),
        new("Documentación", "/documentacion"),
    };

    /// <summary>2026-11-29: los canales de 💬 Comunicaciones. NO van sueltos en el menú (se entra por
    /// Comunicaciones y se elige el canal en su columna), pero siguen en el catálogo para que el buscador,
    /// los íconos y los favoritos/botones que ya los tenían los sigan reconociendo.</summary>
    public static Item[] Canales => Grupos.First(g => g.Titulo == SECCION_COM).Items;
    public const string SECCION_COM = "Comunicaciones";
    private static HashSet<string>? _canalesHref;
    public static HashSet<string> CanalesHref
        => _canalesHref ??= Canales.Select(c => c.Href).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Lo que casi no se usa: queda en el costado, adentro de "Más pantallas".</summary>
    public static readonly Item[] MasPantallas =
    {
        new("Inicio café", "/cafe"),
        new("Consultas", "/cafe/consultas"),
        new("Todos los códigos", "/cafe/catalogo"),
        new("Combos MeLi", "/cafe/combos"),
        new("Kits", "/cafe/kits"),
        new("Servicios", "/cafe/servicios"),
        new("OEMs", "/cafe/oems"),
        new("Marcas", "/cafe/marcas"),
        new("Fotos fondo verde/azul", "/cafe/fotos-chroma"),
        new("Ranking productos", "/stock/ranking"),
        new("Depósitos", "/cafe/depositos", "cafe-depositos"),
        new("Pagos rápidos (celu)", "/pagos-movil", "cafe-tesoreria"),
        new("Catálogo de bancos", "/cafe/configuracion/bancos", "cafe-tesoreria"),
        new("Cobrar con Mercado Pago", "/mercadopago/cobrar", "cafe-tesoreria"),
        new("Publicaciones (vieja)", "/publicaciones", "publicaciones"),
        new("Publicaciones ME1", "/meli/me1/publicaciones", "me1"),
        new("Re-vincular publicaciones", "/relink-meli-orphans", "import-productos"),
        new("Push de stock (lote seguro)", "/cafe/push-quietos", "publicaciones"),
        new("Inicio nóminas", "/nominas", "nominas"),
        new("Configuración del sistema", "/cafe/configuracion"),
        new("Errores ARCA", "/cafe/arca/errores"),
        new("Cotejo MeLi", "/cafe/cotejo"),
        new("Saldos migración", "/cafe/saldos"),
    };
}
