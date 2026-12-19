using Api.Controllers;
using Api.Data;
using Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Api.Services;

/// <summary>
/// 19/12/2026 — Reparte la plata que recibe un empleado entre lo que se le debe, concepto por concepto.
///
/// Antes se miraba la deuda TOTAL del mes: una redirigida de $380.000 a Germán entró entera como sueldo
/// cuando al sueldo le faltaban $142.500, y el aguinaldo seguía diciendo que se debía completo.
/// Ahora cada concepto recibe hasta lo que se le debe; lo que sobra va a otra deuda o queda a cuenta
/// (Nom_ACuenta), y eso lo elige quien carga: sin esa respuesta no se guarda nada.
///
/// ⚠ RepartirAsync y UsarACuentaAsync hay que llamarlos DENTRO de una transacción.
/// </summary>
public static class SueldoReparto
{
    public const string Otros = "otros", ACuenta = "a_cuenta";
    /// <summary>El chat de WhatsApp reconoce este texto para mostrar las dos opciones: no cambiarlo sin cambiar CobranzaChat.</summary>
    public const string FaltaElegir = "Es más de lo que se le debe de ese concepto: elegí qué hacer con lo que sobra.";

    public record Deuda(int LiquidacionId, int Anio, int Mes, string Tipo, int? ExtraId, decimal Debe);

    public class Plata
    {
        public int EmpleadoId { get; set; }
        public decimal Monto { get; set; }
        public string Metodo { get; set; } = "efectivo";
        public DateTime Fecha { get; set; }
        public string? Detalle { get; set; }
        public int? CajaId { get; set; }
        public int? CobranzaMedioId { get; set; }
        public string? Quien { get; set; }
    }

    /// <summary>Todo lo que se le debe, de lo más viejo a lo más nuevo. Mismas cuentas que la pantalla de Sueldos.</summary>
    public static async Task<List<Deuda>> DeudasAsync(AppDbContext db, int empleadoId)
    {
        var liqs = await db.NomLiquidaciones.AsNoTracking()
            .Where(l => l.EmpleadoId == empleadoId && l.Estado != "anulada"
                        && l.Anio * 100 + l.Mes >= NomSueldosMesController.PrimerPeriodoVista)
            .OrderBy(l => l.Anio).ThenBy(l => l.Mes).ToListAsync();
        var ids = liqs.Select(l => l.Id).ToList();
        var pagos = await db.NomPagos.AsNoTracking().Where(p => ids.Contains(p.LiquidacionId)).ToListAsync();
        var extras = await db.NomExtras.AsNoTracking().Where(x => ids.Contains(x.LiquidacionId)).OrderBy(x => x.Id).ToListAsync();
        var pagadoExtra = new Dictionary<int, decimal>();
        foreach (var tipo in NomExtrasController.Tipos)
            foreach (var kv in await NomExtrasController.PagadoPorExtraAsync(db, ids, tipo)) pagadoExtra[kv.Key] = kv.Value;

        var res = new List<Deuda>();
        foreach (var l in liqs)
        {
            var debe = Math.Max(0m, l.NetoAPagar - l.MontoExtras)
                     - pagos.Where(p => p.LiquidacionId == l.Id && EsDeSueldo(p, l)).Sum(p => p.Monto);
            if (debe > 0.01m) res.Add(new Deuda(l.Id, l.Anio, l.Mes, "sueldo", null, debe));
            foreach (var x in extras.Where(x => x.LiquidacionId == l.Id))
            {
                var d = x.Monto - pagadoExtra.GetValueOrDefault(x.Id);
                if (d > 0.01m) res.Add(new Deuda(l.Id, l.Anio, l.Mes, x.Tipo, x.Id, d));
            }
        }
        return res;
    }

    /// <summary>Antes de nov 2026 la liquidación traía adentro aguinaldo/bono/comisión: ahí cuenta todo pago suelto.</summary>
    private static bool EsDeSueldo(NomPago p, NomLiquidacion l) => p.ExtraId == null
        && (l.Anio * 100 + l.Mes < 202611 || !NomExtrasController.Tipos.Contains(p.Concepto));

    /// <summary>Cuánta plata a cuenta le queda a cada empleado.</summary>
    public static async Task<Dictionary<int, decimal>> ACuentaPorEmpleadoAsync(AppDbContext db)
    {
        var entro = await db.NomACuentas.GroupBy(a => a.EmpleadoId).Select(g => new { g.Key, T = g.Sum(a => a.Monto) }).ToListAsync();
        if (entro.Count == 0) return new();
        var uso = await (from p in db.NomPagos
                         join a in db.NomACuentas on p.ACuentaId equals a.Id
                         group p.Monto by a.EmpleadoId into g
                         select new { g.Key, T = g.Sum() }).ToListAsync();
        return entro.ToDictionary(e => e.Key, e => e.T - (uso.FirstOrDefault(u => u.Key == e.Key)?.T ?? 0m));
    }

    /// <summary>Dos personas cargando a la vez al mismo empleado: la segunda espera y ve lo que cargó la primera.</summary>
    private static Task TrabarEmpleadoAsync(AppDbContext db, int empleadoId)
        => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE Nom_Empleados SET UpdatedAt = UpdatedAt WHERE Id = {empleadoId}");

    /// <param name="primero">Las deudas a las que va dirigida la plata (ej. el sueldo de diciembre).</param>
    /// <param name="sobrante">Qué hacer con lo que sobra: "otros" (otra cosa que se le deba; si aún sobra, a cuenta),
    /// "a_cuenta", o null = todavía no eligió (devuelve error si sobra).</param>
    public static async Task<(string? Error, List<NomPago> Pagos, NomACuenta? Queda)> RepartirAsync(
        AppDbContext db, Plata plata, Func<Deuda, bool> primero, string? sobrante)
    {
        var pagos = new List<NomPago>();
        var emp = await db.NomEmpleados.FindAsync(plata.EmpleadoId);
        if (emp is null) return ("El empleado no existe", pagos, null);
        if (plata.Monto <= 0m) return ("El importe debe ser mayor a 0", pagos, null);
        if (plata.CajaId is int cid && !await db.CafeCajas.AnyAsync(c => c.Id == cid)) return ("La caja elegida no existe", pagos, null);
        await TrabarEmpleadoAsync(db, emp.Id);

        var deudas = await DeudasAsync(db, emp.Id);
        var directas = deudas.Where(primero).ToList();
        var resto = Math.Round(plata.Monto, 2);
        var partes = new List<(Deuda D, decimal Monto)>();
        void Cubrir(IEnumerable<Deuda> ds)
        {
            foreach (var d in ds)
            {
                if (resto <= 0.01m) break;
                var parte = Math.Min(resto, d.Debe);
                partes.Add((d, parte));
                resto -= parte;
            }
        }
        Cubrir(directas);
        if (resto > 0.01m && sobrante is not (Otros or ACuenta)) return (FaltaElegir, pagos, null);
        if (resto > 0.01m && sobrante == Otros)
        {
            var mismoMes = directas.Select(d => d.LiquidacionId).ToHashSet();
            Cubrir(deudas.Except(directas).OrderBy(d => mismoMes.Contains(d.LiquidacionId) ? 0 : 1));
        }

        Guid? grupo = partes.Count + (resto > 0.01m ? 1 : 0) > 1 ? Guid.NewGuid() : null;
        foreach (var (d, monto) in partes)
        {
            var pago = new NomPago
            {
                LiquidacionId = d.LiquidacionId, ExtraId = d.ExtraId, Concepto = d.Tipo, Monto = monto,
                FechaPago = plata.Fecha.Date, Metodo = plata.Metodo, Detalle = plata.Detalle,
                Grupo = grupo, CobranzaMedioId = plata.CobranzaMedioId, CajaId = plata.CajaId, CreatedAt = DateTime.UtcNow
            };
            pago.CajaMovimientoId = await SacarDeCajaAsync(db, plata, monto,
                $"{(d.Tipo == "sueldo" ? "Sueldo" : NomExtrasController.TipoLabel(d.Tipo))} de {emp.Nombre} · {d.Mes:00}/{d.Anio}");
            db.NomPagos.Add(pago);
            pagos.Add(pago);
        }
        NomACuenta? queda = null;
        if (resto > 0.01m)
        {
            queda = new NomACuenta
            {
                EmpleadoId = emp.Id, Fecha = plata.Fecha.Date, Monto = resto, Metodo = plata.Metodo, Detalle = plata.Detalle,
                Grupo = grupo, CobranzaMedioId = plata.CobranzaMedioId, CajaId = plata.CajaId,
                CargadoPor = plata.Quien, CreatedAt = DateTime.UtcNow
            };
            queda.CajaMovimientoId = await SacarDeCajaAsync(db, plata, resto, $"A cuenta de {emp.Nombre}");
            db.NomACuentas.Add(queda);
        }
        await db.SaveChangesAsync();
        await AcomodarEstadoAsync(db, pagos.Select(p => p.LiquidacionId));
        return (null, pagos, queda);
    }

    private static async Task<int?> SacarDeCajaAsync(AppDbContext db, Plata plata, decimal monto, string motivo)
    {
        if (plata.CajaId is not int cajaId) return null;
        var mov = new CafeCajaMovimiento
        {
            CajaId = cajaId, Fecha = plata.Fecha.Date, Tipo = "SUELDO", Importe = -Math.Abs(monto), Motivo = motivo, CargadoPor = plata.Quien
        };
        db.CafeCajaMovimientos.Add(mov);
        await db.SaveChangesAsync();
        return mov.Id;
    }

    /// <summary>Usa la plata a cuenta en lo que se le debe de ese mes. No mueve ninguna caja: esa plata ya la recibió.</summary>
    public static async Task<(string? Error, decimal Usado)> UsarACuentaAsync(AppDbContext db, int empleadoId, int anio, int mes)
    {
        await TrabarEmpleadoAsync(db, empleadoId);
        var deudas = (await DeudasAsync(db, empleadoId)).Where(d => d.Anio == anio && d.Mes == mes).ToList();
        if (deudas.Count == 0) return ("No hay nada pendiente ese mes para usarla", 0m);
        var creditos = await db.NomACuentas.Where(a => a.EmpleadoId == empleadoId).OrderBy(a => a.Fecha).ThenBy(a => a.Id).ToListAsync();
        var ids = creditos.Select(c => c.Id).ToList();
        var usos = await db.NomPagos.Where(p => p.ACuentaId != null && ids.Contains(p.ACuentaId.Value)).ToListAsync();
        var falta = deudas.Select(d => d.Debe).ToArray();
        decimal usado = 0m;
        foreach (var c in creditos)
        {
            var queda = c.Monto - usos.Where(u => u.ACuentaId == c.Id).Sum(u => u.Monto);
            for (var i = 0; i < deudas.Count && queda > 0.01m; i++)
            {
                var parte = Math.Min(queda, falta[i]);
                if (parte <= 0.01m) continue;
                db.NomPagos.Add(new NomPago
                {
                    LiquidacionId = deudas[i].LiquidacionId, ExtraId = deudas[i].ExtraId, Concepto = deudas[i].Tipo, Monto = parte,
                    FechaPago = DateTime.UtcNow.AddHours(-3).Date, Metodo = "a_cuenta", ACuentaId = c.Id, CreatedAt = DateTime.UtcNow,
                    Detalle = Cortar($"Tenía a cuenta del {c.Fecha:dd/MM}" + (string.IsNullOrWhiteSpace(c.Detalle) ? "" : $" · {c.Detalle}"))
                });
                falta[i] -= parte; queda -= parte; usado += parte;
            }
        }
        if (usado <= 0.01m) return ("No tiene plata a cuenta", 0m);
        await db.SaveChangesAsync();
        await AcomodarEstadoAsync(db, deudas.Select(d => d.LiquidacionId));
        return (null, usado);
    }

    private static string Cortar(string s) => s.Length > 500 ? s[..500] : s;

    /// <summary>Se anuló la cobranza redirigida: se van todas sus partes, y si algo quedó a cuenta, también lo que se usó de ahí.</summary>
    public static async Task DeshacerRedirigidaAsync(AppDbContext db, int medioId, int? pagoId)
    {
        var creditos = await db.NomACuentas.Where(a => a.CobranzaMedioId == medioId).ToListAsync();
        var ids = creditos.Select(c => c.Id).ToList();
        var pagos = await db.NomPagos.Where(p => p.CobranzaMedioId == medioId || (pagoId != null && p.Id == pagoId)
                                              || (p.ACuentaId != null && ids.Contains(p.ACuentaId.Value))).ToListAsync();
        var pagoIds = pagos.Select(p => p.Id).ToList();
        await db.NomNominaArchivos.Where(a => a.PagoId != null && pagoIds.Contains(a.PagoId.Value))
            .ExecuteUpdateAsync(u => u.SetProperty(a => a.PagoId, (int?)null));
        db.NomPagos.RemoveRange(pagos);
        db.NomACuentas.RemoveRange(creditos);
        await db.SaveChangesAsync();
        await AcomodarEstadoAsync(db, pagos.Select(p => p.LiquidacionId));
    }

    private static async Task AcomodarEstadoAsync(AppDbContext db, IEnumerable<int> liqIds)
    {
        foreach (var id in liqIds.Distinct().ToList())
        {
            var liq = await db.NomLiquidaciones.FindAsync(id);
            if (liq is null || liq.Estado == "anulada") continue;
            var pagado = await db.NomPagos.Where(p => p.LiquidacionId == id).SumAsync(p => (decimal?)p.Monto) ?? 0m;
            liq.Estado = liq.NetoAPagar > 0m && pagado >= liq.NetoAPagar - 0.01m ? "pagado" : "pendiente";
            liq.UpdatedAt = DateTime.UtcNow;
        }
        await db.SaveChangesAsync();
    }
}
