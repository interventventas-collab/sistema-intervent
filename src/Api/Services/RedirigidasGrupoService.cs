using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Api.Data;
using Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Api.Services;

/// <summary>
/// 18/12/2026 — pedido del dueño: el grupo de WhatsApp Web "Voladoras…" trae las REDIRIGIDAS (el cliente le pagó directo
/// a un proveedor o a un empleado). Maqueta: scratchpad/Voladoras_redirigidas_PROPUESTA.png
/// Cómo escriben (visto en el grupo): primero la FOTO del comprobante y después "cliente o dirección a quién", por ej.
/// "Meeks 1100 a global food", "mailen a gf". El 1100 es la altura de la calle: el importe casi siempre está SOLO en la
/// foto, por eso se lee de ahí. Lo que se propone se puede cambiar, y nada se descuenta hasta guardar la cobranza.
/// </summary>
public static class RedirigidasGrupoService
{
    // ---------- Textos ----------
    public static string Norm(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var sb = new StringBuilder();
        foreach (var c in s.ToLowerInvariant().Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(char.IsLetterOrDigit(c) ? c : ' ');
        return Regex.Replace(sb.ToString(), " +", " ").Trim();
    }
    private static string? Corto(string? s, int max) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().Length <= max ? s.Trim() : s.Trim()[..max];

    /// <summary>"Meeks 1100 a global food" → (Meeks 1100, global food). "… 356. Gf" también. Sin receptor: Recibe = null.</summary>
    public static (string? Cliente, string? Recibe) Partir(string? texto)
    {
        var t = Regex.Replace(texto ?? "", @"\s+", " ").Trim().TrimEnd('.', ' ');
        var i = t.LastIndexOf(" a ", StringComparison.OrdinalIgnoreCase);
        if (i > 0 && i + 3 < t.Length)
        {
            // "a Marcelote por cafetera": lo de después de "por" es un comentario.
            var r = Regex.Split(t[(i + 3)..], @"\s+por\s+|\s*[,(]", RegexOptions.IgnoreCase)[0].Trim(' ', '.');
            if (r.Length is > 0 and <= 60 && r.Any(char.IsLetter)) return (SinImporte(t[..i]), r);
        }
        var m = Regex.Match(t, @"^(.+?)[\s.,]+(gf|global food)$", RegexOptions.IgnoreCase);
        return m.Success ? (SinImporte(m.Groups[1].Value), m.Groups[2].Value) : (null, null);
    }

    private static readonly Regex ReImporte = new(@"\$\s*(\d{1,3}(?:\.\d{3})+|\d+)(?:,\d{1,2})?|(?<![\d.])(\d{1,3}(?:\.\d{3})+)(?:,\d{1,2})?(?![\d.])|(?<![\d.])(\d+)\s*(mil|k|lucas?)\b", RegexOptions.IgnoreCase);
    /// <summary>Solo lo que es claramente plata ($, puntos de miles o "mil"): un número pelado es la altura de la calle.</summary>
    public static decimal? ImporteDelTexto(string? texto)
    {
        decimal? max = null;
        foreach (Match m in ReImporte.Matches(texto ?? ""))
        {
            var mil = m.Groups[3].Success;
            var n = (mil ? m.Groups[3] : m.Groups[1].Success ? m.Groups[1] : m.Groups[2]).Value.Replace(".", "");
            if (!decimal.TryParse(n, NumberStyles.None, CultureInfo.InvariantCulture, out var v)) continue;
            if (mil) v *= 1000;
            if (v is >= 100 and < 1_000_000_000 && (max is null || v > max)) max = v;
        }
        return max;
    }
    private static string? SinImporte(string s) => Corto(Regex.Replace(ReImporte.Replace(s, " "), @"\s+", " ").Trim(' ', '.', ',', '-'), 200);

    // ---------- La foto del comprobante ----------
    public record Comprobante(decimal? Importe, string? Pagador, string? PagadorCuit, string? Recibe, string? RecibeCuit, string? Operacion);

    public static bool CuitValido(string d)
    {
        if (d.Length != 11 || !d.All(char.IsDigit)) return false;
        int[] k = { 5, 4, 3, 2, 7, 6, 5, 4, 3, 2 };
        var r = 11 - Enumerable.Range(0, 10).Sum(i => (d[i] - '0') * k[i]) % 11;
        return (r == 11 ? 0 : r == 10 ? 9 : r) == d[10] - '0';
    }

    public static Comprobante LeerComprobante(string? texto)
    {
        if (string.IsNullOrWhiteSpace(texto)) return new(null, null, null, null, null, null);
        var lineas = texto.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        decimal? importe = null;
        foreach (var l in lineas)
        {
            // Los centavos chiquitos de arriba a la derecha a veces quedan pegados ("159.00050").
            var m = Regex.Match(l, @"\$\s*(\d{1,3}(?:\.\d{3})+|\d{1,7})(?:,(\d{2}))?(\d{2})?(?!\d)");
            if (!m.Success || !decimal.TryParse(m.Groups[1].Value.Replace(".", ""), NumberStyles.None, CultureInfo.InvariantCulture, out var v) || v < 1) continue;
            var cent = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Success && m.Groups[1].Value.Contains('.') ? m.Groups[3].Value : null;
            importe = v + (cent is null ? 0 : int.Parse(cent) / 100m);
            break;
        }
        var partes = new List<(string Cuit, string? Nombre)>();
        for (var i = 0; i < lineas.Count; i++)
        {
            var m = Regex.Match(lineas[i], @"(?<!\d)(\d{2})[- ]?(\d{8})[- ]?(\d)(?!\d)");
            if (!m.Success || !Regex.IsMatch(lineas[i], "CUI|DNI", RegexOptions.IgnoreCase)) continue;
            var cuit = m.Groups[1].Value + m.Groups[2].Value + m.Groups[3].Value;
            if (!CuitValido(cuit)) continue;
            string? nombre = null;
            for (var j = i - 1; j >= Math.Max(0, i - 4) && nombre is null; j--)
            {
                var l = lineas[j];
                if (Regex.IsMatch(l, @"\d{4}|\$|^(de|para|cuenta)\b|mercado\s*pago|banco|cvu|cbu|alias|origen|destin", RegexOptions.IgnoreCase)) continue;
                // El dibujito de Mercado Pago de adelante del nombre se lee como "<S" o "+.".
                l = Regex.Replace(Regex.Replace(l, @"^[^\p{L}]+\S?\s+(?=\p{L})", ""), @"[^\p{L}\d .&+']", "").Replace('+', ' ').Trim();
                if (l.Count(char.IsLetter) >= 4) nombre = Corto(l, 120);
            }
            partes.Add((cuit, nombre));
        }
        string? op = null;
        for (var i = 0; i < lineas.Count && op is null; i++)
        {
            if (!Regex.IsMatch(Norm(lineas[i]), @"operaci|comprobante|referencia|transaccion")) continue;
            var m = Regex.Match(lineas[i], @"(?<!\d)\d{8,20}(?!\d)");
            if (!m.Success && i + 1 < lineas.Count) m = Regex.Match(lineas[i + 1], @"^\s*(\d{8,20})\s*$");
            if (m.Success) op = m.Value.Trim();
        }
        // Con un solo CUIT no se sabe de quién es: no se usa.
        var dos = partes.Count >= 2 && partes[0].Cuit != partes[1].Cuit;
        return new(importe, dos ? partes[0].Nombre : null, dos ? partes[0].Cuit : null, dos ? partes[1].Nombre : null, dos ? partes[1].Cuit : null, op);
    }

    // ---------- Quién pagó y a quién le llegó ----------
    private sealed class Sabe
    {
        public Dictionary<string, int> ClientePorTexto = new(), ClientePorPagador = new();
        public Dictionary<string, (string Tipo, int? Emp, int? Prov, string? Destino)> RecibePorTexto = new();
        public List<(int Id, string? Cuit, HashSet<string> Palabras)> Clientes = new();
        public HashSet<int> Compradores = new();
        public List<(int Id, string Nombre, string? Cuit)> Proveedores = new();
        public List<(int Id, string Nombre)> Empleados = new();
        public Dictionary<string, int> Apodos = new();
    }
    /// <summary>CUIT (11) o DNI (7 u 8): en muchas fichas cargaron el DNI.</summary>
    private static string? Digitos(string? c) { var d = new string((c ?? "").Where(char.IsDigit).ToArray()); return d.Length == 11 ? d : d.Length is 7 or 8 ? d.PadLeft(8, '0') : null; }

    private static async Task<Sabe> CargarAsync(AppDbContext db)
    {
        var s = new Sabe();
        // Lo que ya se cargó antes manda: si "meeks 1100" terminó en un cliente, la próxima se propone ese.
        var hechas = await (from r in db.CafeRedirigidasPendientes.AsNoTracking()
                            join c in db.CafeCobranzas.AsNoTracking() on r.CobranzaCreadaId equals c.Id
                            where r.Estado == "APROBADA" && r.Origen == "GRUPO" && c.Estado == "VIGENTE"
                            orderby r.Id
                            select new { r.ClienteTexto, r.RecibeTexto, r.PagadorCuit, c.ClienteId, CobId = c.Id }).ToListAsync();
        var ids = hechas.Select(h => h.CobId).ToList();
        var medios = (await db.CafeCobranzasMedios.AsNoTracking().Where(m => ids.Contains(m.CobranzaId) && m.RedirigidoDestino != null)
            .Select(m => new { m.CobranzaId, m.RedirigidoEmpleadoId, m.RedirigidoProveedorId, m.RedirigidoDestino }).ToListAsync()).ToLookup(m => m.CobranzaId);
        foreach (var h in hechas)
        {
            if (h.ClienteId is int cli)
            {
                if (Norm(h.ClienteTexto) is { Length: > 2 } t) s.ClientePorTexto[t] = cli;
                if (h.PagadorCuit is { } pc) s.ClientePorPagador[pc] = cli;
            }
            // "A nadie" no enseña nada: una sola cargada así dejaba a "gf" como privada para siempre.
            if (Norm(h.RecibeTexto) is { Length: > 1 } rt && medios[h.CobId].ToList() is { Count: 1 } ms
                && (ms[0].RedirigidoProveedorId is not null || ms[0].RedirigidoEmpleadoId is not null))
                s.RecibePorTexto[rt] = ms[0].RedirigidoProveedorId is int p ? ("PROVEEDOR", null, p, null)
                    : ("EMPLEADO", ms[0].RedirigidoEmpleadoId, null, ms[0].RedirigidoDestino);
        }
        s.Clientes = (await db.CafeClientes.AsNoTracking().Where(c => c.IsActive)
                .Select(c => new { c.Id, c.Cuit, c.Nombre, c.RazonSocial, c.Direccion, c.DomicilioEntrega, c.Localidad, c.LocalidadEntrega }).ToListAsync())
            .Select(c => (c.Id, Digitos(c.Cuit), Norm($"{c.Nombre} {c.RazonSocial} {c.Direccion} {c.DomicilioEntrega} {c.Localidad} {c.LocalidadEntrega}").Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet())).ToList();
        var hace = DateTime.UtcNow.AddYears(-1);
        s.Compradores = (await db.CafeVentas.AsNoTracking().Where(v => v.ClienteId != null && v.Fecha >= hace).Select(v => v.ClienteId!.Value).Distinct().ToListAsync()).ToHashSet();
        s.Proveedores = (await db.CafeProveedores.AsNoTracking().Where(p => p.IsActive && p.AceptaRedirigido).Select(p => new { p.Id, p.Nombre, p.Cuit }).ToListAsync())
            .Select(p => (p.Id, p.Nombre, Digitos(p.Cuit))).ToList();
        s.Empleados = (await db.NomEmpleados.AsNoTracking().Where(e => e.IsActive).Select(e => new { e.Id, e.Nombre }).ToListAsync()).Select(e => (e.Id, e.Nombre)).ToList();
        s.Apodos = (await db.GastosProveedorApodos.AsNoTracking().ToListAsync()).ToDictionary(a => Norm(a.Apodo), a => a.ProveedorId);
        return s;
    }

    private static readonly HashSet<string> NoCuentan = new() { "av", "avda", "avenida", "calle", "alq", "alquiler", "el", "la", "de", "del", "los", "las", "y", "pago", "bar", "cafe" };
    private static int? UnoSolo(Sabe s, List<int> ids)
    {
        ids = ids.Distinct().ToList();
        if (ids.Count > 1) ids = ids.Where(s.Compradores.Contains).ToList();   // fichas repetidas: la que compra
        return ids.Count == 1 ? ids[0] : null;
    }
    private static int? Cliente(Sabe s, string? texto, string? pagadorCuit)
    {
        var t = Norm(texto);
        if (t.Length > 2 && s.ClientePorTexto.TryGetValue(t, out var a)) return a;
        var pal = t.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(p => !NoCuentan.Contains(p) && p.Length > 1).ToList();
        // Una palabra suelta ("mailen") la tiene cualquiera: hacen falta dos que coincidan en la misma ficha.
        if (pal.Count >= 2 && UnoSolo(s, s.Clientes.Where(c => pal.All(c.Palabras.Contains)).Select(c => c.Id).ToList()) is int b) return b;
        if (pagadorCuit is null) return null;
        // Por el CUIT del que pagó, solo si el texto no nombra a otro.
        if (t.Length == 0 && s.ClientePorPagador.TryGetValue(pagadorCuit, out var h)) return h;
        return UnoSolo(s, s.Clientes.Where(c => c.Cuit == pagadorCuit || c.Cuit == pagadorCuit.Substring(2, 8)).Select(c => c.Id).ToList());
    }
    private static (string Tipo, int? Emp, int? Prov, string? Destino)? Recibe(Sabe s, string? texto)
    {
        var t = Norm(texto);
        if (t.Length == 0) return null;
        if (s.RecibePorTexto.TryGetValue(t, out var r) && (r.Prov is not int rp || s.Proveedores.Any(p => p.Id == rp)) && (r.Emp is not int re || s.Empleados.Any(e => e.Id == re))) return r;
        if (s.Apodos.TryGetValue(t, out var ap) && s.Proveedores.Any(p => p.Id == ap)) return ("PROVEEDOR", null, ap, null);
        if (t == "gf") t = "global food";
        var pal = t.Split(' ');
        bool Va(string n) { var w = Norm(n).Split(' ').ToHashSet(); return pal.All(w.Contains); }
        var ps = s.Proveedores.Where(p => Va(p.Nombre)).ToList(); var es = s.Empleados.Where(e => Va(e.Nombre)).ToList();
        if (ps.Count == 1 && es.Count == 0) return ("PROVEEDOR", null, ps[0].Id, null);
        if (es.Count == 1 && ps.Count == 0) return ("EMPLEADO", es[0].Id, null, null);
        return null;
    }

    // ---------- Armar ----------
    private sealed class Entrada
    {
        public List<GastoGrupoMensaje> Msgs = new();
        public CafeRedirigidaPendiente? Redi;
        public GastoGrupoMensaje? Dice;          // el mensaje que dice de quién es
        public string? Duda;
        public DateTime Ultimo;
        public bool ConArchivo;
        public bool Cerrada;
    }
    private static bool Archivo(GastoGrupoMensaje m) => m.Fotos is not null || m.SinFoto || m.Documento is not null;
    private static string Persona(GastoGrupoMensaje m) => m.Grupo + "\u0001" + (m.Mio ? "\u0001yo" : m.Autor ?? "");
    private static bool EsCortesia(string t) => Regex.IsMatch(Norm(t), @"^(muchas )?(gracias|ok|okey|dale|listo|perfecto|genial|buenisimo|joya|si|no)\b");

    /// <summary>Pasa a la bolsita 💰 lo leído de los grupos de redirigidas. Devuelve cuántas entraron.</summary>
    public static async Task<int> EntrarAsync(AppDbContext db, List<string> grupos, Func<string, Task<string?>> leerFoto)
    {
        var nuevos = await db.GastosGrupoMensajes.Where(m => m.Estado == "NUEVO" && grupos.Contains(m.Grupo)).OrderBy(m => m.Cuando).ThenBy(m => m.Id).ToListAsync();
        if (nuevos.Count == 0) return 0;
        var ahora = DateTime.UtcNow;

        // Lo que ya entró hace poco: el texto puede llegar un rato (o un día) después que su foto.
        var desde = nuevos[0].Cuando.AddHours(-26);
        var viejos = await db.GastosGrupoMensajes.Where(m => m.RediId != null && grupos.Contains(m.Grupo) && m.Cuando >= desde).OrderBy(m => m.Cuando).ToListAsync();
        var vIds = viejos.Select(m => m.RediId!.Value).Distinct().ToList();
        var redis = await db.CafeRedirigidasPendientes.Include(r => r.Adjuntos).Where(r => vIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id);
        var todas = new List<Entrada>();
        foreach (var g in viejos.GroupBy(m => m.RediId!.Value))
            if (redis.TryGetValue(g.Key, out var r))
                todas.Add(new Entrada { Msgs = g.ToList(), Redi = r, Ultimo = g.Max(m => m.Cuando), ConArchivo = g.Any(Archivo),
                    Cerrada = r.Estado != "PENDIENTE" || g.Any(m => Partir(m.Texto).Recibe is not null) });

        var sabe = await CargarAsync(db);
        var charla = new List<GastoGrupoMensaje>(); var tocadas = new HashSet<Entrada>();
        Entrada Nueva(GastoGrupoMensaje m) { var e = new Entrada { Ultimo = m.Cuando, ConArchivo = Archivo(m) }; e.Msgs.Add(m); todas.Add(e); tocadas.Add(e); return e; }
        void Sumar(Entrada e, GastoGrupoMensaje m) { e.Msgs.Add(m); if (m.Cuando > e.Ultimo) e.Ultimo = m.Cuando; tocadas.Add(e); }

        foreach (var m in nuevos)
        {
            var (_, recibe) = Partir(m.Texto);
            if (Archivo(m)) { var e = Nueva(m); if (recibe is not null) { e.Dice = m; e.Cerrada = true; } continue; }
            if (string.IsNullOrWhiteSpace(m.Texto)) { charla.Add(m); continue; }

            var suyas = todas.Where(e => Persona(e.Msgs[0]) == Persona(m) && e.Ultimo <= m.Cuando).OrderByDescending(e => e.Ultimo).ThenByDescending(e => e.Msgs[0].Id).ToList();
            var ultima = suyas.FirstOrDefault();
            var espera = ultima is { Cerrada: false, ConArchivo: true } && (m.Cuando - ultima.Ultimo).TotalHours <= 26 ? ultima : null;
            if (recibe is not null)
            {
                // "vamos a ver": sin foto, sin importe y sin nadie conocido después de la "a" es charla.
                if (espera is null && ImporteDelTexto(m.Texto) is null && Recibe(sabe, recibe) is null) { charla.Add(m); continue; }
                if (espera is null) { var e = Nueva(m); e.Dice = m; e.Cerrada = true; continue; }
                if ((m.Cuando - espera.Ultimo).TotalHours > 3) espera.Duda = "La foto es de un rato antes que el texto: fijate que sean del mismo cobro";
                else if (suyas.Skip(1).FirstOrDefault() is { Cerrada: false, ConArchivo: true } otra && (espera.Ultimo - otra.Ultimo).TotalHours <= 3)
                    espera.Duda = "Mandaron más de una foto seguida: fijate que esta sea la de este cobro";
                Sumar(espera, m); espera.Dice = m; espera.Cerrada = true;
            }
            else if (EsCortesia(m.Texto)) charla.Add(m);
            else if (espera is not null && (m.Cuando - espera.Ultimo).TotalMinutes <= 30) { Sumar(espera, m); espera.Dice ??= m; }
            // "( máquina financiada)" un rato después: es un comentario de la anterior.
            else if (ultima is not null && (ultima.Redi is null || ultima.Redi.Estado == "PENDIENTE") && (m.Cuando - ultima.Ultimo).TotalMinutes <= 60) Sumar(ultima, m);
            else if (ImporteDelTexto(m.Texto) is not null) { var e = Nueva(m); e.Dice = m; e.Cerrada = true; }
            else charla.Add(m);
        }
        foreach (var c in charla) c.Estado = "CHARLA";
        await db.SaveChangesAsync();
        if (tocadas.Count == 0) return 0;

        var entraron = 0;
        foreach (var e in tocadas.OrderBy(e => e.Msgs[0].Cuando))
        {
            // Foto recién mandada y sin texto: el texto viene atrás. Se espera a la próxima lectura.
            if (e.Redi is null && e.Dice is null && e.Ultimo > ahora.AddMinutes(-12)) continue;
            if (await GuardarAsync(db, sabe, e, leerFoto)) entraron++;
        }
        return entraron;
    }

    private static async Task<bool> GuardarAsync(AppDbContext db, Sabe sabe, Entrada e, Func<string, Task<string?>> leerFoto)
    {
        var esNueva = e.Redi is null;
        var r = e.Redi ?? new CafeRedirigidaPendiente
        {
            Estado = "PENDIENTE", Origen = "GRUPO", CreatedAt = e.Msgs[0].Cuando,
            EnviadoPor = Corto(e.Msgs[0].Mio ? "Esta línea" : e.Msgs[0].Autor ?? "?", 80), EnviadoNumero = "grupo",
        };
        if (r.Estado != "PENDIENTE") { foreach (var m in e.Msgs) { m.Estado = "VOLCADO"; m.RediId = r.Id; } await db.SaveChangesAsync(); return false; }
        r.Mensaje = Corto(string.Join("\n", e.Msgs.Select(m => m.Texto.Trim()).Where(t => t.Length > 0 && !EsCortesia(t))), 1000);
        if (e.Dice is { } dice)
        {
            var (cli, rec) = Partir(dice.Texto);
            r.ClienteTexto = cli ?? SinImporte(dice.Texto); r.RecibeTexto = Corto(rec, 200);
        }
        foreach (var u in e.Msgs.SelectMany(GastosGrupoService.FotosDe)) Adjuntar(r, u);
        var deTexto = e.Msgs.Select(m => ImporteDelTexto(m.Texto)).FirstOrDefault(v => v is not null);
        if (r.Importe == 0 && deTexto is decimal dt) r.Importe = dt;
        if (esNueva) db.CafeRedirigidasPendientes.Add(r);
        // Primero la redirigida y después sus mensajes: si se corta en el medio, la próxima lectura la trae de nuevo pero
        // avisada como repetida (al revés se perdería).
        await db.SaveChangesAsync();
        foreach (var m in e.Msgs) { m.Estado = "VOLCADO"; m.RediId = r.Id; }
        await db.SaveChangesAsync();
        await CompletarAsync(db, sabe, r, deTexto, e.Duda, e.Msgs.Any(m => m.Documento is not null), leerFoto);
        return esNueva;
    }

    private static void Adjuntar(CafeRedirigidaPendiente r, string url)
    {
        var f = Path.GetFileName(url);
        if (r.Adjuntos.Any(a => a.StoredFilename == f)) return;
        var ext = Path.GetExtension(f); var info = new FileInfo(Path.Combine(GastosGrupoService.UploadsDir, f));
        r.Adjuntos.Add(new CafeRedirigidaPendienteAdjunto
        {
            StoredFilename = f, NombreOriginal = "comprobante" + ext, MimeType = ext == ".png" ? "image/png" : ext == ".webp" ? "image/webp" : "image/jpeg",
            Tamano = info.Exists ? info.Length : 0, CreatedAt = DateTime.UtcNow,
        });
    }

    /// <summary>La foto que no había bajado llegó en una lectura posterior.</summary>
    public static async Task CompletarFotoAsync(AppDbContext db, int rediId, List<string> urls, Func<string, Task<string?>> leerFoto)
    {
        var r = await db.CafeRedirigidasPendientes.Include(x => x.Adjuntos).FirstOrDefaultAsync(x => x.Id == rediId);
        if (r is null || r.Estado != "PENDIENTE") return;
        foreach (var u in urls) Adjuntar(r, u);
        await CompletarAsync(db, await CargarAsync(db), r, null, null, false, leerFoto);
    }

    /// <summary>Lee la foto, propone cliente y receptor, y avisa si parece repetida. No pisa lo que ya eligió una persona.</summary>
    private static async Task CompletarAsync(AppDbContext db, Sabe sabe, CafeRedirigidaPendiente r, decimal? deTexto, string? duda, bool pdf, Func<string, Task<string?>> leerFoto)
    {
        var c = new Comprobante(null, null, null, null, null, null);
        if (r.Operacion is null && r.PagadorCuit is null)
            foreach (var a in r.Adjuntos)
            {
                c = LeerComprobante(await leerFoto(a.StoredFilename));
                if (c.Importe is not null || c.Operacion is not null) break;
            }
        r.Operacion ??= Corto(c.Operacion, 40); r.PagadorCuit ??= c.PagadorCuit; r.PagadorNombre ??= c.Pagador;
        if (r.Importe == 0 && c.Importe is decimal ci) r.Importe = ci;
        else if (deTexto is decimal t && c.Importe is decimal x && t != x) duda ??= $"El mensaje dice ${t:N0} y la foto ${x:N0}: fijate cuál es".Replace(',', '.');
        r.ClienteId ??= Cliente(sabe, r.ClienteTexto, r.PagadorCuit);
        if (r.RecibeTipo is null or "TEXTO")
        {
            var porTexto = Recibe(sabe, r.RecibeTexto);
            var porFoto = c.RecibeCuit is null ? null : sabe.Proveedores.FirstOrDefault(p => p.Cuit == c.RecibeCuit) is { Id: > 0 } pv
                ? ("PROVEEDOR", (int?)null, (int?)pv.Id, (string?)null) : Recibe(sabe, c.Recibe);
            var q = porTexto ?? porFoto;
            if (q is { } z) { r.RecibeTipo = z.Tipo; r.EmpleadoId = z.Emp; r.ProveedorId = z.Prov; r.Destino = z.Destino; }
            if (porTexto is { Prov: int p1 } && porFoto is { Item3: int p2 } && p1 != p2)
                duda ??= $"El mensaje dice \"{r.RecibeTexto}\" pero en la foto la plata le llegó a {c.Recibe}";
        }
        if (pdf && r.Adjuntos.Count == 0) duda ??= "Mandaron un PDF: miralo en WhatsApp";
        await BuscarRepetidaAsync(db, r);
        if (r.RepetidaDeId is null && r.PosibleCobranzaId is null && duda is not null) r.Duda = Corto(duda, 250);
        r.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
    }

    private static async Task BuscarRepetidaAsync(AppDbContext db, CafeRedirigidaPendiente r)
    {
        if (r.RepetidaDeId is not null || r.PosibleCobranzaId is not null) return;
        static string Dia(DateTime utc) => utc.AddHours(-3).ToString("dd/MM");
        static string Como(CafeRedirigidaPendiente o) => o.Estado == "APROBADA" ? ", ya cargada" : o.Estado == "RECHAZADA" ? ", rechazada" : "";
        if (r.Operacion is { } op && await db.CafeRedirigidasPendientes.AsNoTracking()
                .Where(o => o.Id != r.Id && o.Operacion == op && o.Estado != "BORRADOR").OrderBy(o => o.Id).FirstOrDefaultAsync() is { } igual)
        { r.RepetidaDeId = igual.Id; r.Duda = Corto($"Es el mismo comprobante que mandaron el {Dia(igual.CreatedAt)}{Como(igual)}", 250); return; }
        if (r.Importe <= 0) return;
        var d1 = r.CreatedAt.AddDays(-5); var d2 = r.CreatedAt.AddDays(5); var imp = r.Importe;
        var otras = await db.CafeRedirigidasPendientes.AsNoTracking().Where(o => o.Id != r.Id && o.Importe == imp && o.CreatedAt >= d1 && o.CreatedAt <= d2
            && (o.Estado == "PENDIENTE" || o.Estado == "APROBADA")).ToListAsync();
        // Dos comprobantes con distinto número de operación son dos pagos, aunque el importe sea igual.
        var o2 = otras.FirstOrDefault(o => (o.Operacion is null || r.Operacion is null)
            && (o.Origen is null || (o.ClienteId != null && o.ClienteId == r.ClienteId) || Norm(o.ClienteTexto) == Norm(r.ClienteTexto)));
        if (o2 is not null)
        { r.RepetidaDeId = o2.Id; r.Duda = Corto($"Puede ser la misma que llegó el {Dia(o2.CreatedAt)} {(o2.Origen is null ? "por la línea fija" : "por el grupo")}{Como(o2)}", 250); return; }
        // ¿Ya la cargaron a mano como cobranza?
        var c1 = r.CreatedAt.AddDays(-3); var c2 = r.CreatedAt.AddDays(10); var cli = r.ClienteId;
        var cobs = await (from m in db.CafeCobranzasMedios.AsNoTracking()
                          join c in db.CafeCobranzas.AsNoTracking() on m.CobranzaId equals c.Id
                          where m.Importe == imp && c.Estado == "VIGENTE" && c.Fecha >= c1 && c.Fecha <= c2 && m.Caja!.Tipo == "V_PRIVADO"
                              && !db.CafeRedirigidasPendientes.Any(o => o.CobranzaCreadaId == c.Id)
                          select new { c.Id, c.Numero, c.Fecha, c.ClienteId, Nombre = c.Cliente != null ? c.Cliente.Nombre : null }).ToListAsync();
        var cob = cobs.FirstOrDefault(c => cli != null && c.ClienteId == cli) ?? cobs.OrderBy(c => Math.Abs((c.Fecha - r.CreatedAt).TotalHours)).FirstOrDefault();
        if (cob is not null) { r.PosibleCobranzaId = cob.Id; r.Duda = Corto($"Puede estar ya cargada: cobranza {cob.Numero} de {cob.Nombre ?? "venta sin cliente"}, por el mismo importe", 250); }
    }
}
