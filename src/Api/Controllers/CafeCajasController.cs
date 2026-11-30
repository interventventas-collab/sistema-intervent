using Api.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Api.Controllers;

/// <summary>
/// CRUD de Cajas (Cafe → Tesorería → Cajas).
/// Una "caja" es un lugar donde vive plata: Efectivo, MP, Banco Galicia, Cheques en cartera, V_PRIVADO.
/// Configurables por el usuario. Cada caja tiene un saldo inicial editable.
/// El saldo CURRENT se calcula sumando saldo inicial + movimientos (Cobranzas + Egresos).
/// </summary>
[ApiController]
[Route("api/cafe/cajas")]
[Authorize]
public class CafeCajasController : ControllerBase
{
    private readonly AppDbContext _db;

    public CafeCajasController(AppDbContext db) { _db = db; }

    public record CajaDto(
        int Id, string Nombre, string Tipo, decimal SaldoInicial, int Orden,
        bool IsActive, string? Notas, decimal SaldoActual,
        // 2026-09-30: día del último arqueo vigente. La cobranza no deja fechar un cobro antes de eso.
        DateTime? UltimoArqueo = null,
        // 2026-10-06: true en la caja "Dólares (efectivo)": su SaldoInicial, SaldoActual y movimientos van
        // en DÓLARES y no se suman con las cajas en pesos.
        bool EnDolares = false,
        // 30/11/2026: true = cerrada con clave (sin token de Nitro): SaldoActual/SaldoInicial vienen en 0.
        bool Oculto = false);

    /// <summary>2026-10-06: la caja de dólares (pagos de máquinas en USD, muy raros, siempre efectivo).</summary>
    public const string TipoCajaUsd = "EFECTIVO_USD";

    public record CrearCajaRequest(string Nombre, string Tipo, decimal SaldoInicial, int? Orden, string? Notas);
    public record EditarCajaRequest(string Nombre, string Tipo, decimal SaldoInicial, int? Orden, bool IsActive, string? Notas);

    /// <summary>Lista todas las cajas con su saldo actual calculado.</summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] bool incluirInactivas = false, [FromServices] Api.Services.VaultService? vault = null)
    {
        // 30/11/2026: los saldos solo con la clave de Nitro (header X-Vault-Token). Sin ella la lista
        // sirve igual para ELEGIR caja (cobrar, pagar), pero sin plata.
        var abierto = vault?.SesionAbierta(Request.Headers.TryGetValue("X-Vault-Token", out var tk) ? tk.ToString() : null) ?? false;
        var query = _db.CafeCajas.AsQueryable();
        if (!incluirInactivas) query = query.Where(c => c.IsActive);
        var cajas = await query.OrderBy(c => c.Orden).ThenBy(c => c.Nombre).ToListAsync();

        var saldos = await SaldosPorCajaAsync();
        var arqueos = await _db.CafeCajaMovimientos
            .Where(m => m.Tipo == "ARQUEO" && m.AnuladoAt == null)
            .GroupBy(m => m.CajaId)
            .Select(g => new { CajaId = g.Key, Fecha = g.Max(m => m.Fecha) })
            .ToDictionaryAsync(x => x.CajaId, x => x.Fecha);
        var result = cajas.Select(c => new CajaDto(
            c.Id, c.Nombre, c.Tipo, abierto ? c.SaldoInicial : 0m, c.Orden, c.IsActive, c.Notas,
            abierto ? c.SaldoInicial + (saldos.TryGetValue(c.Id, out var t) ? t : 0m) : 0m,
            arqueos.TryGetValue(c.Id, out var fa) ? fa : null,
            c.Tipo == TipoCajaUsd,
            !abierto
        )).ToList();
        return Ok(result);
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(int id)
    {
        var c = await _db.CafeCajas.FindAsync(id);
        if (c is null) return NotFound();
        c.SaldoInicial = 0m;   // 30/11/2026: sin plata por acá (los saldos van con la clave de Nitro)
        return Ok(c);
    }

    [HttpPost]
    public async Task<IActionResult> Crear([FromBody] CrearCajaRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Nombre)) return BadRequest(new { error = "Nombre vacio" });
        if (await _db.CafeCajas.AnyAsync(c => c.Nombre == req.Nombre))
            return BadRequest(new { error = "Ya existe una caja con ese nombre" });
        var c = new Models.CafeCaja
        {
            Nombre = req.Nombre.Trim(),
            Tipo = (req.Tipo ?? "EFECTIVO").Trim().ToUpperInvariant(),
            SaldoInicial = req.SaldoInicial,
            Orden = req.Orden ?? 0,
            Notas = req.Notas
        };
        _db.CafeCajas.Add(c);
        await _db.SaveChangesAsync();
        return Ok(c);
    }

    [HttpPut("{id:int}")]
    public async Task<IActionResult> Editar(int id, [FromBody] EditarCajaRequest req, [FromServices] Api.Services.VaultService? vault = null)
    {
        var abierto = vault?.SesionAbierta(Request.Headers.TryGetValue("X-Vault-Token", out var tk) ? tk.ToString() : null) ?? false;
        var c = await _db.CafeCajas.FindAsync(id);
        if (c is null) return NotFound();
        if (string.IsNullOrWhiteSpace(req.Nombre)) return BadRequest(new { error = "Nombre vacio" });
        // Verificar duplicado de nombre (excluyendo a si mismo)
        if (await _db.CafeCajas.AnyAsync(x => x.Nombre == req.Nombre && x.Id != id))
            return BadRequest(new { error = "Ya existe otra caja con ese nombre" });
        c.Nombre = req.Nombre.Trim();
        c.Tipo = (req.Tipo ?? c.Tipo).Trim().ToUpperInvariant();
        if (abierto) c.SaldoInicial = req.SaldoInicial;   // 30/11/2026: cerrada no se toca (viene en 0)
        if (req.Orden.HasValue) c.Orden = req.Orden.Value;
        c.IsActive = req.IsActive;
        c.Notas = req.Notas;
        c.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return Ok(c);
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Eliminar(int id)
    {
        var c = await _db.CafeCajas.FindAsync(id);
        if (c is null) return NotFound();
        // No permitir eliminar si tiene movimientos
        var tieneMovs = await _db.CafeCobranzasMedios.AnyAsync(m => m.CajaId == id);
        if (tieneMovs) return BadRequest(new { error = "La caja tiene movimientos. Desactivala en vez de eliminar." });
        _db.CafeCajas.Remove(c);
        await _db.SaveChangesAsync();
        return Ok(new { ok = true });
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // Movimientos de caja (05/09/2026)
    //
    // ⚠ Hasta hoy la caja SOLO SUMABA: entraban las cobranzas y no salia nada nunca, asi que el
    // saldo era un acumulado historico sin sentido ("Efectivo" mostraba $142.736.024). El dueño
    // pidio explicitamente "quiero saber cuanta plata tengo en cada caja", asi que el saldo pasa a
    // ser: saldo inicial + cobranzas − pagos a proveedor − salidas + entradas ± ajustes de arqueo.
    // ─────────────────────────────────────────────────────────────────────────────

    // CreatedAt (07/09/2026): la Fecha del movimiento es solo el dia (se puede antedatar), asi que
    // la HORA real de carga vive aca. Va al listado junto con quien lo cargo.
    public record MovimientoDto(
        int Id, int CajaId, string CajaNombre, DateTime Fecha, string Tipo,
        decimal Importe, string Motivo, int? TransferenciaGrupoId, string? CargadoPor,
        bool Anulado, string? AnuladoPor, DateTime CreatedAt);

    public record SalidaRequest(DateTime? Fecha, decimal Importe, string Motivo, string? FechaStr = null);
    public record TransferenciaRequest(int DesdeCajaId, int HaciaCajaId, DateTime? Fecha, decimal Importe, string? Motivo, string? FechaStr = null);
    public record ArqueoRequest(DateTime? Fecha, decimal ContadoReal, string? Notas, string? FechaStr = null);

    /// <summary>Fecha argentina de hoy: el servidor va en UTC y a la noche ya esta en el dia siguiente.</summary>
    private static DateTime HoyAr() => DateTime.UtcNow.AddHours(-3).Date;

    /// <summary>
    /// ⚠ 05/09/2026: la fecha se manda como texto "yyyy-MM-dd". Como DateTime el navegador la
    /// serializa con SU zona y el dia se corre — el dueño trabaja desde España (UTC+2) y todo lo
    /// que cargaba quedaba guardado el dia anterior.
    /// </summary>
    private static DateTime LeerFecha(string? txt, DateTime? fecha)
    {
        if (!string.IsNullOrWhiteSpace(txt) &&
            DateTime.TryParseExact(txt.Trim(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var d))
            return d.Date;
        return (fecha ?? HoyAr()).Date;
    }

    /// <summary>08/09/2026: el login es "admin" para todos, así que el nombre de verdad (OSMAR /
    /// GABRIEL / GERMÁN) sale del operador elegido en la pantalla, igual que en la auditoría.</summary>
    private string? QuienSoy()
    {
        var op = Request?.Headers["X-Operator-Name"].FirstOrDefault();
        return string.IsNullOrWhiteSpace(op) ? User?.Identity?.Name : op.Trim();
    }

    /// <summary>
    /// Lo que cada caja movio desde su saldo inicial: cobranzas que entraron, pagos a proveedor que
    /// salieron y los movimientos cargados a mano (que ya vienen con signo).
    /// </summary>
    private async Task<Dictionary<int, decimal>> SaldosPorCajaAsync()
    {
        var acum = new Dictionary<int, decimal>();

        void Sumar(int cajaId, decimal importe)
            => acum[cajaId] = (acum.TryGetValue(cajaId, out var v) ? v : 0m) + importe;

        // ⚠ 05/09/2026: sólo las cobranzas VIGENTES. Una cobranza anulada deja sus renglones en
        // Cafe_CobranzasMedios (no se borran), asi que sin este filtro la caja seguia contando
        // plata que ya se habia dado de baja: el dueño anuló dos cobranzas de $37.000 y el saldo
        // no bajó.
        // 2026-10-06: la caja de DÓLARES cuenta en dólares (ImporteUsd); Importe de ese medio son los pesos
        // equivalentes, que sirven para que cuadre el recibo pero no son plata que haya en esa caja.
        var cobranzas = await _db.CafeCobranzasMedios
            .Where(m => m.Cobranza!.Estado == "VIGENTE")
            .GroupBy(m => new { m.CajaId, EnDolares = m.Caja!.Tipo == TipoCajaUsd })
            .Select(g => new
            {
                g.Key.CajaId, g.Key.EnDolares,
                Total = g.Sum(x => x.Importe),
                TotalUsd = g.Sum(x => x.ImporteUsd ?? 0m)
            })
            .ToListAsync();
        foreach (var x in cobranzas) Sumar(x.CajaId, x.EnDolares ? x.TotalUsd : x.Total);

        // Los pagos a proveedor todavia no se usan (0 al 05/09/2026), pero si algun dia se cargan
        // tienen que restar solos, sin que haya que acordarse de tocar esto.
        // 20/10/2026: un pago con e-cheq PROPIO recién sale del banco cuando el banco lo debita.
        var pagos = await _db.CafePagosProveedorMedios
            .Where(m => m.Pago!.Estado == "VIGENTE"
                && (m.ChequeBancoId == null || m.ChequeBanco!.Estado == "Pagado"))
            .GroupBy(m => m.CajaId)
            .Select(g => new { CajaId = g.Key, Total = g.Sum(x => x.Importe) })
            .ToListAsync();
        foreach (var x in pagos) Sumar(x.CajaId, -x.Total);

        var movs = await _db.CafeCajaMovimientos
            .Where(m => m.AnuladoAt == null)
            .GroupBy(m => m.CajaId)
            .Select(g => new { CajaId = g.Key, Total = g.Sum(x => x.Importe) })
            .ToListAsync();
        foreach (var x in movs) Sumar(x.CajaId, x.Total);

        return acum;
    }

    /// <summary>Movimientos cargados a mano, el mas nuevo primero.</summary>
    [HttpGet("movimientos")]
    public async Task<IActionResult> Movimientos([FromQuery] int? cajaId = null, [FromQuery] int dias = 60, [FromServices] Api.Services.VaultService? vault = null)
    {
        // 30/11/2026: los movimientos (con importes) también, solo con la clave de Nitro. 423 = cerrada.
        if (!(vault?.SesionAbierta(Request.Headers.TryGetValue("X-Vault-Token", out var tk) ? tk.ToString() : null) ?? false))
            return StatusCode(423, new { error = "Cajas cerradas: poné la clave de Nitro." });
        var desde = HoyAr().AddDays(-Math.Max(1, dias));
        var q = _db.CafeCajaMovimientos.Include(m => m.Caja).Where(m => m.Fecha >= desde);
        if (cajaId.HasValue) q = q.Where(m => m.CajaId == cajaId.Value);
        var movs = await q.OrderByDescending(m => m.Fecha).ThenByDescending(m => m.Id).Take(500).ToListAsync();
        return Ok(movs.Select(m => new MovimientoDto(
            m.Id, m.CajaId, m.Caja?.Nombre ?? "", m.Fecha, m.Tipo, m.Importe, m.Motivo,
            m.TransferenciaGrupoId, m.CargadoPor, m.AnuladoAt != null, m.AnuladoPor, m.CreatedAt)));
    }

    /// <summary>Plata que sale de una caja: nafta, un adelanto, lo que sea.</summary>
    [HttpPost("{id:int}/salida")]
    public async Task<IActionResult> Salida(int id, [FromBody] SalidaRequest req)
    {
        var caja = await _db.CafeCajas.FindAsync(id);
        if (caja is null) return NotFound(new { error = "No existe esa caja" });
        if (req.Importe <= 0) return BadRequest(new { error = "El importe tiene que ser mayor a cero" });
        if (string.IsNullOrWhiteSpace(req.Motivo)) return BadRequest(new { error = "Poné para qué fue la plata" });

        var mov = new Models.CafeCajaMovimiento
        {
            CajaId = id,
            Fecha = LeerFecha(req.FechaStr, req.Fecha),
            Tipo = "SALIDA",
            Importe = -Math.Abs(req.Importe),   // el signo lo pone el servidor, no la pantalla
            Motivo = req.Motivo.Trim(),
            CargadoPor = QuienSoy()
        };
        _db.CafeCajaMovimientos.Add(mov);
        await _db.SaveChangesAsync();
        return Ok(new { ok = true, id = mov.Id });
    }

    /// <summary>Pasar plata de una caja a otra (tipico: del efectivo al banco). Son dos renglones.</summary>
    [HttpPost("transferencia")]
    public async Task<IActionResult> Transferencia([FromBody] TransferenciaRequest req)
    {
        if (req.DesdeCajaId == req.HaciaCajaId) return BadRequest(new { error = "Elegí dos cajas distintas" });
        if (req.Importe <= 0) return BadRequest(new { error = "El importe tiene que ser mayor a cero" });
        var desde = await _db.CafeCajas.FindAsync(req.DesdeCajaId);
        var hacia = await _db.CafeCajas.FindAsync(req.HaciaCajaId);
        if (desde is null || hacia is null) return NotFound(new { error = "No existe alguna de las cajas" });
        // 2026-10-06: la caja de dólares cuenta en USD; pasar de ahí a una de pesos (o al revés) mezclaría
        // monedas con el mismo número. Se hace con una salida en una y una entrada en la otra.
        if ((desde.Tipo == TipoCajaUsd) != (hacia.Tipo == TipoCajaUsd))
            return BadRequest(new { error = "La caja de dólares va en USD: no se puede transferir a una caja en pesos. Cargá una salida de dólares y la entrada en pesos aparte." });

        var fecha = LeerFecha(req.FechaStr, req.Fecha);
        var quien = QuienSoy();
        var detalle = string.IsNullOrWhiteSpace(req.Motivo) ? "" : $" · {req.Motivo.Trim()}";

        var salida = new Models.CafeCajaMovimiento
        {
            CajaId = desde.Id, Fecha = fecha, Tipo = "TRANSFERENCIA",
            Importe = -Math.Abs(req.Importe),
            Motivo = $"A {hacia.Nombre}{detalle}", CargadoPor = quien
        };
        var entrada = new Models.CafeCajaMovimiento
        {
            CajaId = hacia.Id, Fecha = fecha, Tipo = "TRANSFERENCIA",
            Importe = Math.Abs(req.Importe),
            Motivo = $"De {desde.Nombre}{detalle}", CargadoPor = quien
        };
        _db.CafeCajaMovimientos.Add(salida);
        await _db.SaveChangesAsync();          // necesito el Id de la salida para atar las dos patas

        salida.TransferenciaGrupoId = salida.Id;
        entrada.TransferenciaGrupoId = salida.Id;
        _db.CafeCajaMovimientos.Add(entrada);
        await _db.SaveChangesAsync();

        return Ok(new { ok = true, grupoId = salida.Id });
    }

    /// <summary>
    /// "Hoy conté $X en el cajón": anota la diferencia contra lo que decia el sistema y el saldo
    /// queda clavado en lo que realmente hay. Es la red de seguridad para cuando alguien se olvida
    /// de cargar una salida.
    /// </summary>
    [HttpPost("{id:int}/arqueo")]
    public async Task<IActionResult> Arqueo(int id, [FromBody] ArqueoRequest req, [FromServices] Api.Services.VaultService? vault = null)
    {
        // 30/11/2026: el arqueo devuelve cuánto dice el sistema: también va con la clave de Nitro.
        if (!(vault?.SesionAbierta(Request.Headers.TryGetValue("X-Vault-Token", out var tk) ? tk.ToString() : null) ?? false))
            return StatusCode(423, new { error = "Cajas cerradas: poné la clave de Nitro." });
        var caja = await _db.CafeCajas.FindAsync(id);
        if (caja is null) return NotFound(new { error = "No existe esa caja" });

        var saldos = await SaldosPorCajaAsync();
        var saldoSistema = caja.SaldoInicial + (saldos.TryGetValue(id, out var t) ? t : 0m);
        var diferencia = req.ContadoReal - saldoSistema;
        if (diferencia == 0m)
            return Ok(new { ok = true, sinCambios = true, saldoSistema, diferencia = 0m });

        var falta = diferencia < 0;
        var nota = string.IsNullOrWhiteSpace(req.Notas) ? "" : $" · {req.Notas.Trim()}";
        // 2026-10-06: en la caja de dólares todo va en USD.
        var usd = caja.Tipo == TipoCajaUsd;
        string PlataCaja(decimal v) => usd ? (v < 0 ? "-USD " : "USD ") + Math.Abs(v).ToString("N0", new System.Globalization.CultureInfo("es-AR")) : CafeCajasController.Plata(v);
        var mov = new Models.CafeCajaMovimiento
        {
            CajaId = id,
            Fecha = LeerFecha(req.FechaStr, req.Fecha),
            Tipo = "ARQUEO",
            Importe = diferencia,
            Motivo = $"Arqueo: contaste {PlataCaja(req.ContadoReal)} y el sistema decía {PlataCaja(saldoSistema)}"
                   + $" ({(falta ? "faltaban" : "sobraban")} {PlataCaja(Math.Abs(diferencia))}){nota}",
            CargadoPor = QuienSoy()
        };
        _db.CafeCajaMovimientos.Add(mov);
        await _db.SaveChangesAsync();
        return Ok(new { ok = true, saldoSistema, diferencia, id = mov.Id });
    }

    /// <summary>
    /// Anula un movimiento: el saldo lo deja de contar pero el renglon queda, tachado en la lista.
    /// El dueño lo pidio asi (05/09/2026) para no perder el rastro de lo que se dio de baja.
    /// Si es una transferencia se anulan las dos patas juntas.
    /// </summary>
    [HttpDelete("movimientos/{id:int}")]
    public async Task<IActionResult> AnularMovimiento(int id)
    {
        var mov = await _db.CafeCajaMovimientos.FindAsync(id);
        if (mov is null) return NotFound();
        if (mov.AnuladoAt != null) return Ok(new { ok = true, yaEstaba = true });

        var aAnular = mov.TransferenciaGrupoId.HasValue
            ? await _db.CafeCajaMovimientos
                .Where(m => m.TransferenciaGrupoId == mov.TransferenciaGrupoId && m.AnuladoAt == null)
                .ToListAsync()
            : new List<Models.CafeCajaMovimiento> { mov };

        foreach (var m in aAnular)
        {
            m.AnuladoAt = DateTime.UtcNow;
            m.AnuladoPor = User?.Identity?.Name;
            m.UpdatedAt = DateTime.UtcNow;
        }
        await _db.SaveChangesAsync();
        return Ok(new { ok = true, anulados = aAnular.Count });
    }

    /// <summary>Plata como la escribimos acá: $34.000. El contenedor corre en formato invariante.</summary>
    private static string Plata(decimal v)
    {
        var ar = new System.Globalization.CultureInfo("es-AR");
        return (v < 0 ? "-$" : "$") + Math.Abs(v).ToString("N0", ar);
    }
}
