using Api.Data;
using Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Api.Services;

/// <summary>
/// 2026-12-30: historial completo del café en bolsas (crudo + elaborado), en KILOS, con la merma.
/// Un café = todas las filas de Cafe_Crudos con el mismo nombre (el crudo y sus elaborados de cada peso).
/// El resumen tiene que cerrar: lo que entró = lo que hay (crudo + tostándose + afuera + elaborado) + lo tostado acá + lo usado + la merma.
/// Si no cierra, Diferencia lo dice. Armar es puro (sin base) para poder probarlo.
/// </summary>
public static class CrudoHistorial
{
    public record Linea(string Cafe, bool Elaborado, decimal Bolsas, decimal KgBolsa, decimal Kg, decimal Antes, decimal Despues, string? Detalle, decimal? Merma, decimal? MermaDe);
    /// <summary>Enviado: solo en la vuelta, cuándo había salido. Quien / EnCurso: solo lo tostado acá.
    /// Una tostada propia son dos eventos: TUESTE (se puso, bajan las bolsas) y TERMINE (salió: kilos, merma y comentario; Enviado = cuándo empezó;
    /// los renglones elaborados son las bolsas que entraron a Elaborado).</summary>
    public record Evento(Guid Grupo, string Tipo, DateTime Fecha, string? Usuario, bool Deshecho, string? DeshechoPor, string? Tostadero, DateTime? Enviado, List<Linea> Lineas, string? Quien = null, bool EnCurso = false, string? Comentario = null);
    public record Merma(string Tostadero, decimal Kg, decimal De);
    /// <summary>Todo en kilos. Llego = elaborado cargado sin descontar crudo. Tostado = lo que salió de la tostadora propia y no quedó en Elaborado con su nombre (sin pesar, o fue a una mezcla); Tostandose = lo que está adentro ahora.</summary>
    public record Resumen(string Cafe, decimal Comprado, decimal Llego, decimal Corregido, decimal Crudo, decimal Afuera, decimal Elaborado,
        decimal Tostado, decimal Usado, decimal MermaKg, decimal MermaDe, decimal Diferencia, List<Merma> Mermas, decimal Tostandose = 0);
    public record Todo(List<Resumen> Cafes, List<Evento> Eventos);

    /// <summary>También es el nombre del "proveedor" que figura como tostador de lo elaborado acá.</summary>
    public const string Propio = "FRIKAF";

    public static async Task<Todo> ArmarAsync(AppDbContext db)
    {
        var filas = await db.CafeCrudos.AsNoTracking().ToListAsync();
        var movs = await db.CafeCrudoMovimientos.AsNoTracking().OrderBy(m => m.Id).ToListAsync();
        var envios = await db.CafeCrudoEnvios.AsNoTracking().ToListAsync();
        var ids = envios.Select(e => (int?)e.ProveedorId).Concat(filas.Select(f => f.ProveedorId)).Where(x => x != null).Distinct().ToList();
        var provs = await db.CafeProveedores.AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Nombre);
        var tostadas = await db.CafeCrudoTostadas.AsNoTracking().ToListAsync();
        return Armar(filas, movs, envios, tostadas, id => id is { } i && provs.TryGetValue(i, out var n) ? Controllers.CafeCrudoController.NombreCorto(n) : null);
    }

    public static Todo Armar(List<CafeCrudo> filas, List<CafeCrudoMovimiento> movs, List<CafeCrudoEnvio> envios, List<CafeCrudoTostada> tostadas, Func<int?, string?> proveedor)
    {
        var porId = filas.ToDictionary(f => f.Id);
        var envio = envios.ToDictionary(e => e.Id);
        var tostada = tostadas.ToDictionary(t => t.Grupo);
        var enCurso = tostadas.Where(t => t.TerminadaAt is null).Select(t => t.Grupo).ToHashSet();
        decimal KgDe(CafeCrudoMovimiento m) => m.Kg ?? (m.Despues - m.Antes) * porId[m.CrudoId].KgBolsa;
        var grupos = movs.GroupBy(m => m.Grupo).Select(g => g.ToList()).ToList();
        var eventos = new List<(int Orden, Evento E)>();

        foreach (var g in grupos)
        {
            var hechos = g.Where(m => m.Tipo is not ("DESHECHO" or "TOSTADO")).ToList();
            var deshecho = g.FirstOrDefault(m => m.Tipo == "DESHECHO");
            if (hechos.Count == 0) continue;
            // el elaborado manda: "cargar elaborado" anota también la salida del crudo en el mismo grupo
            var p = hechos.FirstOrDefault(m => porId[m.CrudoId].Elaborado) ?? hechos[0];
            var env = p.EnvioId is { } eid ? envio.GetValueOrDefault(eid) : envios.FirstOrDefault(e => e.Grupo == p.Grupo);
            var entro = hechos.Where(m => porId[m.CrudoId].Elaborado).Sum(KgDe);
            var lineas = hechos.Select(m =>
            {
                var c = porId[m.CrudoId];
                var kg = KgDe(m);
                decimal? de = m.Merma is null ? null : m.Tipo == "TUESTE" ? -kg : entro + m.Merma;
                // los movimientos viejos traían la merma escrita en el detalle: ahora va aparte
                var d = m.Detalle;
                if (d?.IndexOf(" · salieron ", StringComparison.Ordinal) is >= 0 and var i) d = d[..i];
                return new Linea(c.Nombre, c.Elaborado, m.Despues - m.Antes, m.KgBolsa ?? c.KgBolsa, kg, m.Antes, m.Despues, d, m.Merma, de);
            }).ToList();
            var tostadero = p.Tipo is "ENVIO" or "VUELTA" ? proveedor(env?.ProveedorId)
                : p.Tipo == "TUESTE" && !porId[p.CrudoId].Elaborado ? Propio
                : hechos.Any(m => m.Merma is not null) ? proveedor(porId[p.CrudoId].ProveedorId) : null;
            var nota = hechos.Select(m => m.Comentario).FirstOrDefault(x => x is not null);
            if (deshecho is null && tostada.GetValueOrDefault(p.Grupo) is { TerminadaAt: { } fin } tos)
            {
                eventos.Add((hechos[0].Id, new Evento(p.Grupo, "TERMINE", fin, null, false, null, Propio, tos.CreatedAt,
                    lineas.Select(l => l with { Bolsas = -l.Bolsas, Kg = l.Merma is { } me ? -l.Kg - me : 0, Detalle = null })
                        .Concat(g.Where(m => m.Tipo == "TOSTADO").Select(m => new Linea(porId[m.CrudoId].Nombre, true, m.Despues - m.Antes, m.KgBolsa ?? porId[m.CrudoId].KgBolsa, KgDe(m), m.Antes, m.Despues, m.Detalle, null, null))).ToList(), tos.Quien, false, nota)));
                lineas = lineas.Select(l => l with { Merma = null, MermaDe = null }).ToList();   // la merma va una sola vez, al terminar
                nota = null;
            }
            eventos.Add((hechos[0].Id, new Evento(p.Grupo, p.Tipo, hechos[0].CreatedAt, p.Usuario, deshecho is not null, deshecho?.Usuario,
                tostadero, p.Tipo == "VUELTA" ? env?.CreatedAt : null, lineas,
                tostada.GetValueOrDefault(p.Grupo)?.Quien, enCurso.Contains(p.Grupo), nota)));
        }

        var anulados = grupos.Where(g => g.Any(m => m.Tipo == "DESHECHO")).Select(g => g[0].Grupo).ToHashSet();
        var descuentaCrudo = grupos.Where(g => g.Any(m => m.Tipo == "ENVIO")).Select(g => g[0].Grupo).ToHashSet();
        var resumenes = filas.GroupBy(f => f.Nombre, StringComparer.OrdinalIgnoreCase).Select(f =>
        {
            var suyas = f.Select(x => x.Id).ToHashSet();
            var ms = movs.Where(m => suyas.Contains(m.CrudoId)).ToList();
            var vivos = ms.Where(m => !anulados.Contains(m.Grupo)).ToList();
            decimal Suma(string tipo, bool elab) => vivos.Where(m => m.Tipo == tipo && porId[m.CrudoId].Elaborado == elab).Sum(KgDe);
            var comprado = Suma("COMPRA", false);
            var llego = vivos.Where(m => m.Tipo == "COMPRA" && porId[m.CrudoId].Elaborado && !descuentaCrudo.Contains(m.Grupo)).Sum(KgDe);
            // lo deshecho queda en cero, salvo que en el medio se haya editado el peso de la bolsa: esa diferencia es una corrección
            var corregido = Suma("CORRECCION", false) + Suma("CORRECCION", true) + ms.Where(m => anulados.Contains(m.Grupo)).Sum(KgDe);
            var mermaPropia = vivos.Where(m => m.Tipo == "TUESTE").Sum(m => m.Merma ?? 0);
            var merma = vivos.Sum(m => m.Merma ?? 0);
            var tostandose = -vivos.Where(m => m.Tipo == "TUESTE" && enCurso.Contains(m.Grupo)).Sum(KgDe);
            // lo tostado acá que entró a Elaborado: si es el mismo café, pasó de crudo a elaborado; si salió de una mezcla con otro nombre, acá "llega"
            var suyosTost = vivos.Where(m => m.Tipo == "TUESTE").Select(m => m.Grupo).ToHashSet();
            var paso = vivos.Where(m => m.Tipo == "TOSTADO" && suyosTost.Contains(m.Grupo)).Sum(KgDe);
            llego += vivos.Where(m => m.Tipo == "TOSTADO" && !suyosTost.Contains(m.Grupo)).Sum(KgDe);
            var tostado = -Suma("TUESTE", false) - mermaPropia - tostandose - paso;
            var usado = -Suma("TUESTE", true);
            decimal crudo = f.Where(x => !x.Elaborado).Sum(x => x.Bolsas * x.KgBolsa), elab = f.Where(x => x.Elaborado).Sum(x => x.Bolsas * x.KgBolsa);
            var afuera = envios.Where(e => suyas.Contains(e.CrudoId)).Sum(e => e.Pendientes * e.KgBolsa);
            var mermas = eventos.Where(e => !e.E.Deshecho).SelectMany(e => e.E.Lineas.Where(l => l.Merma is not null && string.Equals(l.Cafe, f.Key, StringComparison.OrdinalIgnoreCase))
                    .Select(l => (T: e.E.Tostadero ?? "Sin tostadero", l)))
                .GroupBy(x => x.T).Select(x => new Merma(x.Key, x.Sum(y => y.l.Merma!.Value), x.Sum(y => y.l.MermaDe ?? 0))).OrderByDescending(x => x.De).ToList();
            return (Hay: ms.Count > 0, R: new Resumen(f.OrderBy(x => x.Elaborado).ThenByDescending(x => x.IsActive).First().Nombre, comprado, llego, corregido, crudo, afuera, elab, tostado, usado,
                merma, mermas.Sum(x => x.De), comprado + llego + corregido - (crudo + tostandose + afuera + elab + tostado + usado + merma), mermas, tostandose));
        }).Where(x => x.Hay).Select(x => x.R).OrderBy(r => r.Cafe).ToList();

        return new Todo(resumenes, eventos.OrderByDescending(e => e.E.Fecha).ThenByDescending(e => e.Orden).Select(e => e.E).ToList());
    }
}
