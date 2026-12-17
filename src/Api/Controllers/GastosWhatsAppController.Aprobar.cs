using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Api.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Api.Controllers;

/// <summary>
/// 30/11/2026: pedido del dueño: "estos gastos son servicios, mantenimiento, comida… el 90 % sin factura.
/// Necesito aprobarlos, clasificarlos fácil y que me vayan haciendo una suma mensual por concepto".
/// - Aprobar = un toque: elige concepto ("Grupo › Detalle") y caja; crea una SALIDA en esa caja
///   (Cafe_CajaMovimientos) y el gasto queda APROBADO. Deshacer anula esa salida (no se borra).
/// - El concepto lo sugiere el sistema: primero por lo que ya se aprobó con palabras parecidas,
///   si no por palabras fijas (ferretería, service, logística…).
/// - La caja: la que dijo el texto (efectivo / MP / transferencia), si no la última que usó esa
///   persona, si no la de efectivo.
/// - Resumen del mes: SOLO lo APROBADO, por la fecha en que llegó el mensaje (hora argentina).
/// </summary>
public partial class GastosWhatsAppController
{
    /// <summary>Conceptos que salen siempre (además se suman los que se fueron creando con "otro…").</summary>
    public static readonly string[] ConceptosBase =
    {
        "Mantenimiento › Ferretería", "Service cafeteras", "Comida",
        "Mercadería", "Intereventos",
        "Fletes y logística", "Mantenimiento vehículos", "Limpieza", "Librería y oficina",
        "Servicios", // 01/12/2026: luz, gas, agua, internet, teléfono…
        "Varios",
    };

    private static readonly (string Regex, string Concepto)[] Palabras =
    {
        (@"mercader", "Mercadería"),
        (@"intereven|inter\s+eventos", "Intereventos"),
        (@"ferreter|tornill|bulon|pintur|cinta|candado|cerradur", "Mantenimiento › Ferretería"),
        (@"nafta|combustib|gasoil|diesel|\bypf\b|\bshell\b|axion|\bgnc\b|mecanic|gomer|cubierta|neumatic|\bvtv\b|camioneta|vehicul|\bauto\b|aceite", "Mantenimiento vehículos"),
        // 01/12/2026: va ANTES de "service" (cafeteras): luz, gas, agua, internet, teléfono.
        (@"servicios|edesur|edenor|metrogas|naturgy|camuzzi|aysa|\bluz\b|\bagua\b|internet|telefon|telecentro|fibertel|movistar|\bclaro\b|\bpersonal\b|abono", "Servicios"),
        (@"service|repar|arregl|tecnic|plomer|electric|gasista|pulid|caldera|presostato|sensor|mantenim|cafetera", "Service cafeteras"),
        (@"comida|supermercado|hamburgues|almuerz|cena|pizza|empanad|sandwich|sanguch|asado|milanes|gaseosa|\bcoca\b|galletit|medialun|panaderia|desayun|vianda", "Comida"),
        (@"flete|logistic|envio|cadete|\bmoto\b|uber|remis|taxi|peaje|estacionam", "Fletes y logística"),
        (@"limpiez|lavandin|detergent|trapo|escoba|desinfect", "Limpieza"),
        (@"librer|resma|papel|tinta|toner|birome|fotocop", "Librería y oficina"),
    };

    private static readonly HashSet<string> NoCuentan = new()
    {
        "total", "semana", "anterior", "lista", "para", "retirar", "pago", "pague", "gasto", "gastos",
        "pesos", "efectivo", "transferencia", "mercado", "hoy", "ayer", "anteayer", "con", "del", "los", "las",
        "parte", "cash", "diferencia", "especial", "comprobante", "grupo",   // 17/12/2026: no dicen de quién ni de qué es
    };

    private static string SinAcentos(string s)
    {
        var n = s.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();
        foreach (var c in n) if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        return sb.ToString();
    }

    private static IEnumerable<string> PalabrasDe(string texto) =>
        Regex.Matches(SinAcentos(texto), @"[a-zñ]{4,}").Select(m => m.Value).Where(w => !NoCuentan.Contains(w)).Distinct();

    private record ProvInfo(string Nombre, bool CuentaCorriente);
    private record Sugs(Dictionary<int, string> Concepto, Dictionary<int, int> Caja, Dictionary<int, string> Cajas,
        Dictionary<int, int> Proveedor, Dictionary<int, ProvInfo> Proveedores);

    /// <summary>Palabras de un nombre de proveedor que no lo identifican ("S.A.", "hermanos", "corporación"…).</summary>
    private static readonly HashSet<string> GenericasProv = new()
    {
        "corporacion", "distribuidora", "distribuciones", "comercial", "hermanos", "plasticos", "industrias", "industrial",
        "argentina", "servicios", "sociedad", "grupo", "empresa", "mayorista", "importadora", "insumos", "productos",
        "fabrica", "compania", "logistica", "trading", "global", "group", "store", "envases",
    };

    /// <summary>El teléfono, o el nombre si vino del grupo o se cargó a mano (ahí no hay teléfono).</summary>
    private static string DeQuien(string? numero, string? nombre)
        => Services.GastoWhatsAppService.Clave(numero) is { Length: > 0 } c ? c : "n:" + (nombre ?? "");

    private async Task<Sugs> SugerenciasAsync(List<GastoWhatsApp> gs)
    {
        var cajas = await _db.CafeCajas.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c);
        var nombres = cajas.ToDictionary(k => k.Key, v => v.Value.Nombre);
        var provs = await _db.CafeProveedores.AsNoTracking().Select(p => new { p.Id, p.Nombre, p.CuentaCorriente, p.IsActive }).ToListAsync();
        var res = new Sugs(new(), new(), nombres, new(), provs.ToDictionary(p => p.Id, p => new ProvInfo(p.Nombre, p.CuentaCorriente)));
        var pend = gs.Where(g => g.Estado == "PENDIENTE").ToList();
        if (pend.Count == 0) return res;

        // Lo ya aprobado enseña: palabra → concepto (cuántas veces) y número → última caja.
        var hechos = await _db.GastosWhatsApp.AsNoTracking().Where(g => g.Estado == "APROBADO" && g.Concepto != null)
            .OrderByDescending(g => g.Id).Take(2000).Select(g => new { g.Texto, g.Concepto, g.Numero, g.NombrePerfil, g.CajaId, g.ProveedorId }).ToListAsync();
        var aprendido = new Dictionary<string, Dictionary<string, int>>();
        var aprendidoProv = new Dictionary<string, Dictionary<int, int>>();
        foreach (var h in hechos)
            foreach (var w in PalabrasDe(h.Texto))
            {
                if (!aprendido.TryGetValue(w, out var d)) aprendido[w] = d = new();
                d[h.Concepto!] = d.GetValueOrDefault(h.Concepto!) + 1;
                if (h.ProveedorId is int pid)
                {
                    if (!aprendidoProv.TryGetValue(w, out var dp)) aprendidoProv[w] = dp = new();
                    dp[pid] = dp.GetValueOrDefault(pid) + 1;
                }
            }
        // Palabra distintiva del nombre del proveedor ("mascardi", "colombraro", "bosque") → proveedor.
        var porNombre = new Dictionary<string, int>();
        foreach (var pv in provs.Where(p => p.IsActive).OrderBy(p => p.Id))
            foreach (var w in Regex.Matches(SinAcentos(pv.Nombre), @"[a-zñ]{5,}").Select(m => m.Value))
                // 17/12/2026: "ferreteria" o "gomeria" dicen el rubro, no a quién: si no, cualquier ferretería iba a la misma.
                if (!GenericasProv.Contains(w) && !NoCuentan.Contains(w) && !Palabras.Any(p => Regex.IsMatch(w, p.Regex))) porNombre.TryAdd(w, pv.Id);
        var apodos = (await _db.GastosProveedorApodos.AsNoTracking().ToListAsync()).Where(a => res.Proveedores.ContainsKey(a.ProveedorId))
            .OrderByDescending(a => a.Apodo.Length).ToList();
        var ultimaCaja = new Dictionary<string, int>();
        foreach (var h in hechos) if (h.CajaId is int c) ultimaCaja.TryAdd(DeQuien(h.Numero, h.NombrePerfil), c);

        var activas = cajas.Values.Where(c => c.IsActive).OrderBy(c => c.Orden).ThenBy(c => c.Id).ToList();
        int? Primera(Func<CafeCaja, bool> f) => activas.FirstOrDefault(f)?.Id;
        var efectivo = Primera(c => c.Tipo == "EFECTIVO");

        foreach (var g in pend)
        {
            // Concepto: lo aprendido gana; si no, palabras fijas.
            var votos = new Dictionary<string, int>();
            foreach (var w in PalabrasDe(g.Texto))
                if (aprendido.TryGetValue(w, out var d)) foreach (var kv in d) votos[kv.Key] = votos.GetValueOrDefault(kv.Key) + kv.Value;
            string? con = votos.Count > 0 ? votos.OrderByDescending(kv => kv.Value).First().Key : null;
            if (con is null)
            {
                var t = SinAcentos(g.Texto);
                con = Palabras.FirstOrDefault(p => Regex.IsMatch(t, p.Regex)).Concepto;
            }
            // Proveedor: 1) el apodo que le pusieron; 2) lo aprendido, si esa palabra casi siempre fue de ese proveedor;
            // 3) su nombre escrito en el texto.
            var limpio = " " + Regex.Replace(SinAcentos(g.Texto), @"[^a-zñ0-9]+", " ") + " ";
            int? prov = apodos.FirstOrDefault(a => limpio.Contains(" " + a.Apodo + " "))?.ProveedorId;
            if (prov is null)
            {
                var votosP = new Dictionary<int, int>();
                foreach (var w in PalabrasDe(g.Texto))
                    if (aprendidoProv.TryGetValue(w, out var dp))
                        foreach (var kv in dp)
                            if (kv.Value >= 0.6 * aprendido[w].Values.Sum()) votosP[kv.Key] = votosP.GetValueOrDefault(kv.Key) + kv.Value;
                if (votosP.Count > 0) prov = votosP.OrderByDescending(kv => kv.Value).First().Key;
            }
            if (prov is null)
                foreach (var w in PalabrasDe(g.Texto))
                    if (porNombre.TryGetValue(w, out var pid)) { prov = pid; break; }
            if (prov is int pp)
            {
                res.Proveedor[g.Id] = pp;
                con ??= "Mercadería";   // si nombra a un proveedor y nada más, casi seguro es mercadería
            }
            if (con is not null) res.Concepto[g.Id] = con;

            int? caja = g.Medio switch
            {
                "EFECTIVO" => efectivo,
                "MERCADOPAGO" => Primera(c => c.Tipo == "BILLETERA_VIRTUAL" && SinAcentos(c.Nombre).Contains("mercado")) ?? Primera(c => c.Tipo == "BILLETERA_VIRTUAL"),
                "TRANSFERENCIA" => Primera(c => c.Tipo == "BANCO"),
                _ => null
            };
            if (caja is null && ultimaCaja.TryGetValue(DeQuien(g.Numero, g.NombrePerfil), out var uc) && cajas.TryGetValue(uc, out var ucj) && ucj.IsActive) caja = uc;
            caja ??= efectivo;
            if (caja is int cj) res.Caja[g.Id] = cj;
        }
        return res;
    }

    private async Task AnularMovimientoCajaAsync(GastoWhatsApp g)
    {
        // 01/12/2026: aprobado descontando de la cuenta corriente → se anula el pago a cuenta que se creó.
        if (g.Estado == "APROBADO" && g.PagoId is int pid)
        {
            var pago = await _db.CafePagosProveedor.FirstOrDefaultAsync(p => p.Id == pid);
            if (pago is not null && pago.Estado != "ANULADA") { pago.Estado = "ANULADA"; pago.UpdatedAt = DateTime.UtcNow; }
            g.PagoId = null; g.PagoNumero = null;
        }
        g.ProveedorId = null;
        if (g.CajaMovimientoId is int mid)
        {
            var mov = await _db.CafeCajaMovimientos.FirstOrDefaultAsync(m => m.Id == mid);
            if (mov is not null && mov.AnuladoAt is null) { mov.AnuladoAt = DateTime.UtcNow; mov.AnuladoPor = Quien(); mov.UpdatedAt = DateTime.UtcNow; }
        }
        g.CajaMovimientoId = null; g.CajaId = null; g.Concepto = null;
    }

    /// <summary>Cuántos hay para aprobar (numerito de la bolsita 💰).</summary>
    [HttpGet("count")]
    public async Task<IActionResult> Count() => Ok(await _db.GastosWhatsApp.CountAsync(g => g.Estado == "PENDIENTE"));

    public record CajaOpcionDto(int Id, string Nombre, string Tipo);
    public record OpcionesDto(List<string> Conceptos, List<CajaOpcionDto> Cajas);

    /// <summary>Conceptos (los fijos + los creados) y cajas activas (solo nombres, sin saldos).</summary>
    [HttpGet("opciones")]
    public async Task<IActionResult> Opciones()
    {
        var usados = await _db.GastosWhatsApp.AsNoTracking().Where(g => g.Concepto != null)
            .Select(g => g.Concepto!).Distinct().ToListAsync();
        var conceptos = ConceptosBase.Concat(usados.Where(u => !ConceptosBase.Contains(u)).OrderBy(u => u)).ToList();
        var cajas = await _db.CafeCajas.AsNoTracking().Where(c => c.IsActive && c.Tipo != "EFECTIVO_USD" && c.Tipo != "CHEQUES_CARTERA")
            .OrderBy(c => c.Orden).ThenBy(c => c.Id).Select(c => new CajaOpcionDto(c.Id, c.Nombre, c.Tipo)).ToListAsync();
        return Ok(new OpcionesDto(conceptos, cajas));
    }

    private static string? LimpiarConcepto(string? c)
    {
        var t = Regex.Replace((c ?? "").Trim(), @"\s+", " ");
        t = Regex.Replace(t, @"\s*(›|>)\s*", " › ");
        if (t.Length == 0) return null;
        return t.Length > 100 ? t[..100] : t;
    }

    /// <summary>ProveedorId: a quién (sobre todo en Mercadería). Descontar: null = solo queda anotado (pagó el remito
    /// en el momento) · "OFICIAL" = baja lo que le debo con factura · "NO_OFICIAL" = baja lo que le debo sin factura.</summary>
    public record AprobarRequest(string Concepto, int CajaId, decimal? Importe, int? ProveedorId = null, string? Descontar = null);

    /// <summary>Aprueba un gasto: concepto + caja. Sin "Descontar": SALIDA en la caja. Con "Descontar" (proveedor con
    /// cuenta corriente): pago a proveedor que tapa lo más viejo de ese lado (con o sin factura) y el resto a cuenta;
    /// la caja la descuenta el pago (no se crea SALIDA aparte para no contarla dos veces).</summary>
    [HttpPost("{id:int}/aprobar")]
    public async Task<IActionResult> Aprobar(int id, [FromBody] AprobarRequest r, [FromServices] Services.ProveedorCtaCteService ctacte)
    {
        var g = await _db.GastosWhatsApp.FirstOrDefaultAsync(x => x.Id == id);
        if (g is null) return NotFound();
        if (g.Estado != "PENDIENTE") return BadRequest(new { message = "Este gasto ya no está pendiente" });
        var concepto = LimpiarConcepto(r.Concepto);
        if (concepto is null) return BadRequest(new { message = "Elegí un concepto" });
        var importe = r.Importe ?? g.Importe;
        if (importe is not decimal imp || imp <= 0) return BadRequest(new { message = "Poné el importe" });
        var caja = await _db.CafeCajas.FirstOrDefaultAsync(c => c.Id == r.CajaId && c.IsActive);
        if (caja is null) return BadRequest(new { message = "Elegí de qué caja salió" });
        CafeProveedor? prov = null;
        if (r.ProveedorId is int pid)
        {
            prov = await _db.CafeProveedores.FirstOrDefaultAsync(p => p.Id == pid);
            if (prov is null) return BadRequest(new { message = "No encontré ese proveedor" });
        }
        var texto = Regex.Replace(g.Texto ?? "", @"\s+", " ").Trim();

        if (r.Descontar is "OFICIAL" or "NO_OFICIAL")
        {
            if (prov is null) return BadRequest(new { message = "Elegí el proveedor" });
            if (!prov.CuentaCorriente) return BadRequest(new { message = $"{prov.Nombre} no tiene cuenta corriente: aprobalo sin descontar" });
            var oficial = r.Descontar == "OFICIAL";
            var cuenta = await ctacte.GetCuentaAsync(prov.Id);
            var items = new List<Services.ProveedorCtaCteService.ItemPago>();
            var resto = imp;
            foreach (var d in (cuenta?.Pendientes ?? new()).Where(d => d.Oficial == oficial))
            {
                if (resto <= 0.005m) break;
                var parte = Math.Min(resto, d.Saldo);
                items.Add(new(d.Clave, null, parte));
                resto -= parte;
            }
            if (resto > 0.005m) items.Add(new(null, null, resto));   // lo que sobra queda a cuenta
            var obs = $"Gastos.com #{g.Id} · {concepto} · {texto}";
            var (error, pagoId, numero) = await ctacte.CrearPagoAsync(new Services.ProveedorCtaCteService.NuevoPago(
                prov.Id, 0m, Quien(), obs.Length > 500 ? obs[..500] : obs, items,
                new() { new Services.ProveedorCtaCteService.MedioPago(caja.Id, imp, null, null) }, g.CreatedAt));
            if (error is not null) return BadRequest(new { message = error });
            g.Estado = "APROBADO"; g.Concepto = concepto; g.CajaId = caja.Id; g.CajaMovimientoId = null;
            g.ProveedorId = prov.Id; g.PagoId = pagoId; g.PagoNumero = numero;
            g.Importe = imp; g.MotivoRechazo = null; g.ResueltoPor = Quien(); g.ResueltoAt = DateTime.UtcNow;
            g.Duda = null;
            await _db.SaveChangesAsync();
            await ReaccionarAsync(g, Services.GastoWhatsAppService.EmojiCargado);
            await Grupo.ReaccionarGastoAsync(_db, g.Id);
            return Ok(new { pago = numero });
        }

        var motivo = $"Gasto #{g.Id} · {concepto}{(prov is null ? "" : " · " + prov.Nombre)} · {texto}";
        var mov = new CafeCajaMovimiento
        {
            CajaId = caja.Id,
            Fecha = g.CreatedAt.AddHours(-3).Date,   // el día del gasto (hora argentina)
            Tipo = "SALIDA",
            Importe = -Math.Abs(imp),
            Motivo = motivo.Length > 300 ? motivo[..300] : motivo,
            CargadoPor = Quien(),
        };
        // Todo o nada, y solo uno gana: si dos personas lo aprueban a la vez, la caja sale una sola vez.
        var ganado = false; var quien = Quien();
        await _db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            _db.ChangeTracker.Clear(); ganado = false; mov.Id = 0;
            await using var tx = await _db.Database.BeginTransactionAsync();
            _db.CafeCajaMovimientos.Add(mov);
            await _db.SaveChangesAsync();
            ganado = await _db.GastosWhatsApp.Where(x => x.Id == id && x.Estado == "PENDIENTE").ExecuteUpdateAsync(u => u
                .SetProperty(x => x.Estado, "APROBADO").SetProperty(x => x.Concepto, concepto).SetProperty(x => x.CajaId, (int?)caja.Id)
                .SetProperty(x => x.CajaMovimientoId, (int?)mov.Id).SetProperty(x => x.ProveedorId, prov == null ? null : (int?)prov.Id)
                .SetProperty(x => x.Importe, (decimal?)imp).SetProperty(x => x.MotivoRechazo, (string?)null).SetProperty(x => x.Duda, (string?)null)
                .SetProperty(x => x.ResueltoPor, quien).SetProperty(x => x.ResueltoAt, (DateTime?)DateTime.UtcNow)) == 1;
            if (ganado) await tx.CommitAsync();
        });
        _db.ChangeTracker.Clear();
        if (!ganado) return BadRequest(new { message = "Este gasto ya no está pendiente" });
        await ReaccionarAsync(g, Services.GastoWhatsAppService.EmojiCargado);
        await Grupo.ReaccionarGastoAsync(_db, id);
        return Ok(new { pago = (string?)null });
    }

    // ---------- Proveedores (01/12/2026): los más usados primero ----------
    public record ProveedorOpcionDto(int Id, string Nombre, int Usos, bool CuentaCorriente);

    /// <summary>Sin q: los más usados en Gastos.com (y, para desempatar, los que más pagos tuvieron en 90 días).
    /// Con q: busca por nombre entre todos los activos, igual ordenados.</summary>
    [HttpGet("proveedores")]
    public async Task<IActionResult> Proveedores([FromQuery] string? q = null, [FromQuery] int take = 8, [FromQuery] int? id = null)
    {
        if (id is int unoId)
        {
            var uno = await _db.CafeProveedores.AsNoTracking().Where(p => p.Id == unoId).Select(p => new { p.Id, p.Nombre, p.CuentaCorriente }).FirstOrDefaultAsync();
            if (uno is null) return Ok(new List<ProveedorOpcionDto>());
            var n = await _db.GastosWhatsApp.CountAsync(g => g.ProveedorId == unoId && g.Estado == "APROBADO");
            return Ok(new List<ProveedorOpcionDto> { new(uno.Id, uno.Nombre, n, uno.CuentaCorriente) });
        }
        var usos = await _db.GastosWhatsApp.AsNoTracking().Where(g => g.ProveedorId != null && g.Estado == "APROBADO")
            .GroupBy(g => g.ProveedorId!.Value).Select(x => new { Id = x.Key, N = x.Count() }).ToDictionaryAsync(x => x.Id, x => x.N);
        var desde = DateTime.UtcNow.AddDays(-90);
        var pagos = await _db.CafePagosProveedor.AsNoTracking().Where(p => p.Estado == "VIGENTE" && p.Fecha >= desde)
            .GroupBy(p => p.ProveedorId).Select(x => new { Id = x.Key, N = x.Count() }).ToDictionaryAsync(x => x.Id, x => x.N);
        var qp = _db.CafeProveedores.AsNoTracking().Where(p => p.IsActive);
        var t = (q ?? "").Trim();
        if (t.Length > 0) qp = qp.Where(p => p.Nombre.Contains(t) || (p.Alias != null && p.Alias.Contains(t)) || (p.Cuit != null && p.Cuit.Contains(t)));
        var lista = await qp.Select(p => new { p.Id, p.Nombre, p.CuentaCorriente, p.Favorito }).ToListAsync();
        var res = lista
            .Select(p => new { p, u = usos.GetValueOrDefault(p.Id), pg = pagos.GetValueOrDefault(p.Id) })
            .Where(x => t.Length > 0 || x.u > 0 || x.pg > 0 || x.p.Favorito)
            .OrderByDescending(x => x.u).ThenByDescending(x => x.pg).ThenByDescending(x => x.p.Favorito).ThenBy(x => x.p.Nombre)
            .Take(Math.Clamp(take, 1, 30))
            .Select(x => new ProveedorOpcionDto(x.p.Id, x.p.Nombre, x.u, x.p.CuentaCorriente)).ToList();
        return Ok(res);
    }

    // ---------- Apodos (17/12/2026): "dlk" = Dulkre ----------
    public record ApodoDto(int Id, string Apodo, int ProveedorId, string Proveedor);
    [HttpGet("apodos")]
    public async Task<IActionResult> Apodos()
        => Ok(await (from a in _db.GastosProveedorApodos.AsNoTracking()
                     join p in _db.CafeProveedores.AsNoTracking() on a.ProveedorId equals p.Id
                     orderby p.Nombre, a.Apodo
                     select new ApodoDto(a.Id, a.Apodo, p.Id, p.Nombre)).ToListAsync());

    public record ApodoRequest(string Apodo, int ProveedorId);
    [HttpPost("apodos")]
    public async Task<IActionResult> GuardarApodo([FromBody] ApodoRequest r)
    {
        var t = Regex.Replace(SinAcentos(r.Apodo ?? ""), @"[^a-zñ0-9]+", " ").Trim();
        if (t.Length is < 2 or > 40 || !t.Any(char.IsLetter)) return BadRequest(new { message = "El apodo tiene que tener entre 2 y 40 letras" });
        if (NoCuentan.Contains(t) || Services.GastoWhatsAppService.PalabrasProhibidas.Contains(t)) return BadRequest(new { message = $"\"{t}\" es muy común: aparecería en cualquier gasto" });
        if (!await _db.CafeProveedores.AnyAsync(p => p.Id == r.ProveedorId)) return BadRequest(new { message = "No encontré ese proveedor" });
        var a = await _db.GastosProveedorApodos.FirstOrDefaultAsync(x => x.Apodo == t);
        if (a is null) _db.GastosProveedorApodos.Add(a = new GastoProveedorApodo { Apodo = t });
        a.ProveedorId = r.ProveedorId; a.Usuario = Quien(); a.CreatedAt = DateTime.UtcNow;   // si ya era de otro, pasa a este
        await _db.SaveChangesAsync();
        return Ok();
    }
    [HttpDelete("apodos/{id:int}")]
    public async Task<IActionResult> SacarApodo(int id)
    { await _db.GastosProveedorApodos.Where(a => a.Id == id).ExecuteDeleteAsync(); return Ok(); }

    // ---------- Cargar un gasto a mano desde la compu (01/12/2026) ----------
    public record ManualRequest(string Texto, decimal Importe, string? Fecha, string? MediaUrl, string? MediaFilename);

    [HttpPost("manual")]
    public async Task<IActionResult> Manual([FromBody] ManualRequest r)
    {
        var texto = (r.Texto ?? "").Trim();
        if (texto.Length == 0) return BadRequest(new { message = "Escribí qué fue el gasto" });
        if (r.Importe <= 0) return BadRequest(new { message = "Poné el importe" });
        // Fecha del gasto (día argentino, mediodía para que no se corra de día); sin fecha = ahora.
        var creado = DateTime.UtcNow;
        if (DateTime.TryParseExact(r.Fecha ?? "", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var f))
            creado = f.Date == DateTime.UtcNow.AddHours(-3).Date ? DateTime.UtcNow : f.Date.AddHours(12 + 3);
        var g = new GastoWhatsApp
        {
            Numero = "", NombrePerfil = Quien(), Texto = texto.Length > 1000 ? texto[..1000] : texto,
            Importe = r.Importe, Medio = Services.GastoWhatsAppService.LeerMedio(texto), Estado = "PENDIENTE",
            MediaUrl = string.IsNullOrWhiteSpace(r.MediaUrl) ? null : r.MediaUrl, MediaFilename = r.MediaFilename,
            Origen = "MANUAL", CreatedAt = creado,
        };
        _db.GastosWhatsApp.Add(g);
        await _db.SaveChangesAsync();
        return Ok(new { id = g.Id });
    }

    private const string UploadsDir = "/data/whatsapp-uploads";

    /// <summary>Ticket/foto de un gasto cargado a mano: va a la misma carpeta que los de WhatsApp, sin vencimiento.</summary>
    [HttpPost("subir")]
    [RequestSizeLimit(20 * 1024 * 1024)]
    public async Task<IActionResult> Subir([FromForm] IFormFile? file)
    {
        if (file is null || file.Length == 0) return BadRequest(new { message = "No llegó el archivo" });
        if (file.Length > 16 * 1024 * 1024) return BadRequest(new { message = "El archivo es muy grande (máximo 16 MB)" });
        Directory.CreateDirectory(UploadsDir);
        var token = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        var ext = Path.GetExtension(file.FileName);
        if (ext.Length > 8 || ext.Any(ch => !char.IsLetterOrDigit(ch) && ch != '.')) ext = "";
        var stored = token + ext;
        await using (var fs = System.IO.File.Create(Path.Combine(UploadsDir, stored))) await file.CopyToAsync(fs);
        _db.WhatsAppTwilioUploads.Add(new WhatsAppTwilioUpload
        {
            Token = token, OriginalFilename = file.FileName.Length > 255 ? file.FileName[..255] : file.FileName, StoredFilename = stored,
            ContentType = string.IsNullOrEmpty(file.ContentType) ? "application/octet-stream" : file.ContentType,
            SizeBytes = file.Length, CreatedAt = DateTime.UtcNow, ExpiresAt = DateTime.UtcNow.AddYears(50),
        });
        await _db.SaveChangesAsync();
        return Ok(new { url = $"/api/whatsapp/twilio/files/{token}{ext}", filename = file.FileName });   // relativa: sirve igual en dev y prod
    }

    public record ConceptoRequest(string Concepto);

    /// <summary>Cambia el concepto de un gasto ya aprobado (la caja no se toca).</summary>
    [HttpPut("{id:int}/concepto")]
    public async Task<IActionResult> CambiarConcepto(int id, [FromBody] ConceptoRequest r)
    {
        var g = await _db.GastosWhatsApp.FirstOrDefaultAsync(x => x.Id == id);
        if (g is null) return NotFound();
        if (g.Estado != "APROBADO") return BadRequest(new { message = "Solo se cambia en un gasto aprobado" });
        var concepto = LimpiarConcepto(r.Concepto);
        if (concepto is null) return BadRequest(new { message = "Elegí un concepto" });
        g.Concepto = concepto;
        if (g.CajaMovimientoId is int mid && await _db.CafeCajaMovimientos.FirstOrDefaultAsync(m => m.Id == mid) is { } mov)
        {
            var texto = Regex.Replace(g.Texto ?? "", @"\s+", " ").Trim();
            var motivo = $"Gasto WhatsApp #{g.Id} · {concepto} · {texto}";
            mov.Motivo = motivo.Length > 300 ? motivo[..300] : motivo; mov.UpdatedAt = DateTime.UtcNow;
        }
        await _db.SaveChangesAsync();
        return Ok();
    }

    public record ResumenItemDto(int Id, string Texto, decimal Importe, DateTime CreatedAt, string? Quien);
    public record ResumenConceptoDto(string Concepto, decimal Total, int Cantidad, List<ResumenItemDto> Items);
    public record ResumenDto(int Anio, int Mes, decimal Total, decimal TotalMesAnterior,
        List<ResumenConceptoDto> Conceptos, int PendientesCant, decimal PendientesTotal,
        List<ResumenConceptoDto>? Proveedores = null);

    /// <summary>Suma del mes por concepto (solo APROBADO, por el día en que llegó el mensaje, hora argentina).</summary>
    [HttpGet("resumen")]
    public async Task<IActionResult> Resumen([FromQuery] int? anio = null, [FromQuery] int? mes = null)
    {
        var hoy = DateTime.UtcNow.AddHours(-3);
        var a = anio ?? hoy.Year; var m = mes is >= 1 and <= 12 ? mes.Value : hoy.Month;
        var desdeAr = new DateTime(a, m, 1);
        var desde = desdeAr.AddHours(3); var hasta = desdeAr.AddMonths(1).AddHours(3); var antes = desdeAr.AddMonths(-1).AddHours(3);

        var gs = await _db.GastosWhatsApp.AsNoTracking()
            .Where(g => g.Estado == "APROBADO" && g.CreatedAt >= desde && g.CreatedAt < hasta).ToListAsync();
        var anterior = await _db.GastosWhatsApp.AsNoTracking()
            .Where(g => g.Estado == "APROBADO" && g.CreatedAt >= antes && g.CreatedAt < desde).SumAsync(g => g.Importe ?? 0);
        var pend = await _db.GastosWhatsApp.AsNoTracking().Where(g => g.Estado == "PENDIENTE")
            .Select(g => g.Importe ?? 0).ToListAsync();
        var nombres = await NombresAsync();

        // 01/12/2026: un concepto sin detalle con proveedor (Mercadería) se abre por proveedor: "Mercadería › Mascardi".
        var pids = gs.Where(g => g.ProveedorId != null).Select(g => g.ProveedorId!.Value).Distinct().ToList();
        var provN = await _db.CafeProveedores.AsNoTracking().Where(p => pids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Nombre);
        string Clave(GastoWhatsApp g)
        {
            var c = g.Concepto ?? "Sin concepto";
            return !c.Contains('›') && g.ProveedorId is int pv && provN.TryGetValue(pv, out var pn) ? $"{c} › {pn}" : c;
        }
        List<ResumenConceptoDto> Sumar(IEnumerable<GastoWhatsApp> lista, Func<GastoWhatsApp, string> por) => lista.GroupBy(por)
            .Select(x => new ResumenConceptoDto(x.Key, x.Sum(g => g.Importe ?? 0), x.Count(),
                x.OrderByDescending(g => g.CreatedAt).Select(g => new ResumenItemDto(g.Id, g.Texto, g.Importe ?? 0, g.CreatedAt,
                    nombres.TryGetValue(Services.GastoWhatsAppService.Clave(g.Numero), out var n) ? n : g.NombrePerfil)).ToList()))
            .OrderByDescending(c => c.Total).ToList();
        var conceptos = Sumar(gs, Clave);
        // 17/12/2026: todo lo de un proveedor junto, sea cual sea el concepto.
        var porProveedor = Sumar(gs.Where(g => g.ProveedorId is int p && provN.ContainsKey(p)), g => provN[g.ProveedorId!.Value]);
        return Ok(new ResumenDto(a, m, conceptos.Sum(c => c.Total), anterior, conceptos, pend.Count, pend.Sum(), porProveedor));
    }
}
