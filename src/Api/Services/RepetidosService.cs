using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Api.Services;

/// <summary>
/// 16/12/2026 — Avisos para no cargar dos veces la misma plata ni el mismo cliente.
///
/// Sale del repaso de saldos a favor: $653.025 en efectivo que no existían, cargados porque el pago
/// estaba suelto "a cuenta" o en OTRA ficha del mismo cliente y la deuda seguía a la vista.
/// Nunca bloquea: la pantalla pregunta y la persona decide.
/// </summary>
public class RepetidosService
{
    /// <summary>Hasta cuántos días de diferencia un cobro del mismo importe puede ser el mismo.</summary>
    private const int Dias = 15;

    private readonly AppDbContext _db;
    public RepetidosService(AppDbContext db) => _db = db;

    public record CobroParecido(int CobranzaId, string Numero, DateTime Fecha, decimal Importe, string Cliente, string? CargadoPor, string? Medio, bool OtraFicha);
    public record FichaConPlata(int ClienteId, string Nombre, decimal AFavor);
    public record AvisoCobro(List<CobroParecido> Cobros, List<FichaConPlata> Fichas);
    public record FichaParecida(int Id, string Nombre, string? RazonSocial, string? Telefono, string? Cuit, string? Domicilio, string Motivo);

    private record Datos(int Id, string Nombre, string? Telefono, string? Telefono2, string? Cuit);

    /// <summary>¿Este cobro puede estar ya cargado? null = nada raro. `sueltoNuevo` = parte queda a cuenta.
    /// Mismo importe NO alcanza: desde octubre hubo 42 casos y eran casi todos alquileres pagados mitad y
    /// mitad. Lo sospechoso es que uno de los dos haya quedado SUELTO, o que sea el mismo día por otra cosa.</summary>
    public async Task<AvisoCobro?> RevisarCobroAsync(int clienteId, decimal total, DateTime fecha, bool sueltoNuevo, List<int> ventas, List<int> reservas)
    {
        if (total <= 0.01m) return null;
        var yo = await _db.CafeClientes.AsNoTracking().Where(c => c.Id == clienteId)
            .Select(c => new Datos(c.Id, c.Nombre, c.Telefono, c.Telefono2, c.Cuit)).FirstOrDefaultAsync();
        // CONSUMIDOR FINAL junta a mucha gente distinta: ahí todo se repite.
        if (yo is null || Controllers.CafeVentasController.EsClienteConsumidorFinal(yo.Nombre)) return null;

        var desde = fecha.AddDays(-Dias - 1);
        var hasta = fecha.AddDays(Dias + 1);
        var mismos = await _db.CafeCobranzas.AsNoTracking()
            .Where(c => c.Estado == "VIGENTE" && c.ClienteId != null && c.Fecha >= desde && c.Fecha <= hasta
                     && c.Total + c.Retenciones == total)
            .Select(c => new
            {
                c.Id, c.Numero, c.Fecha, c.Operador,
                Cliente = new Datos(c.Cliente!.Id, c.Cliente.Nombre, c.Cliente.Telefono, c.Cliente.Telefono2, c.Cliente.Cuit),
                Suelto = c.Comprobantes.Any(x => x.VentaId == null && x.ReservaId == null && x.ComodatoId == null && !x.NosLoQuedamos && x.Importe > 0m),
                Ventas = c.Comprobantes.Where(x => x.VentaId != null).Select(x => x.VentaId!.Value).ToList(),
                Reservas = c.Comprobantes.Where(x => x.ReservaId != null).Select(x => x.ReservaId!.Value).ToList(),
                Medio = c.Medios.Select(m => m.Caja!.Nombre).FirstOrDefault()
            })
            .ToListAsync();

        var cobros = mismos
            .Where(c => c.Cliente.Id == clienteId || MismaPersona(yo, c.Cliente))
            .Where(c =>
            {
                if (c.Suelto || sueltoNuevo) return true;
                // La segunda mitad de la misma venta o alquiler es un pago normal (el saldo ya lo limita).
                if (c.Ventas.Intersect(ventas).Any() || c.Reservas.Intersect(reservas).Any()) return false;
                return Math.Abs((c.Fecha - fecha).TotalHours) <= 24;
            })
            .OrderByDescending(c => c.Fecha).Take(4).ToList();

        // Plata suelta en OTRA ficha que parece ser la misma persona. Son pocas en todo el sistema.
        var sueltas = await _db.CafeCobranzasComprobantes.AsNoTracking()
            .Where(x => x.VentaId == null && x.ReservaId == null && x.ComodatoId == null && !x.NosLoQuedamos
                     && x.Cobranza!.Estado == "VIGENTE" && x.Cobranza.ClienteId != null && x.Cobranza.ClienteId != clienteId)
            .GroupBy(x => x.Cobranza!.ClienteId!.Value)
            .Select(g => new { ClienteId = g.Key, Total = g.Sum(x => x.Importe) })
            .Where(g => g.Total >= 1m)
            .ToListAsync();
        var fichas = new List<FichaConPlata>();
        if (sueltas.Count > 0)
        {
            var ids = sueltas.Select(s => s.ClienteId).ToList();
            var datos = await _db.CafeClientes.AsNoTracking().Where(c => ids.Contains(c.Id))
                .Select(c => new Datos(c.Id, c.Nombre, c.Telefono, c.Telefono2, c.Cuit)).ToListAsync();
            fichas = datos.Where(d => MismaPersona(yo, d))
                .Select(d => new FichaConPlata(d.Id, d.Nombre, sueltas.First(s => s.ClienteId == d.Id).Total))
                .OrderByDescending(f => f.AFavor).Take(4).ToList();
        }
        if (cobros.Count == 0 && fichas.Count == 0) return null;

        // Quién lo cargó: el registro de auditoría (Operador viene vacío desde la pantalla de Cobranzas).
        var idsTxt = cobros.Select(c => c.Id.ToString()).ToList();
        var quien = (await _db.AuditLogs.AsNoTracking()
                .Where(a => a.EntityType == "CafeCobranza" && a.Action == "CREATE" && idsTxt.Contains(a.EntityId))
                .Select(a => new { a.EntityId, a.UserName }).ToListAsync())
            .GroupBy(a => a.EntityId).ToDictionary(g => g.Key, g => g.First().UserName);
        return new AvisoCobro(cobros.Select(c => new CobroParecido(c.Id, c.Numero, c.Fecha, total, c.Cliente.Nombre,
            quien.GetValueOrDefault(c.Id.ToString()) ?? c.Operador, c.Medio, c.Cliente.Id != clienteId)).ToList(), fichas);
    }

    /// <summary>Fichas activas con el mismo teléfono, CUIT o el nombre exactamente igual.</summary>
    public async Task<List<FichaParecida>> FichasParecidasAsync(string? nombre, string? telefono, string? telefono2, string? cuit)
    {
        var tels = Telefonos(telefono, telefono2);
        var cu = Cuit(cuit);
        var nom = Plano(nombre);
        if (tels.Count == 0 && cu is null && nom.Length < 4) return new();
        var todos = await _db.CafeClientes.AsNoTracking().Where(c => c.IsActive)
            .Select(c => new { c.Id, c.Nombre, c.RazonSocial, c.Telefono, c.Telefono2, c.Cuit, c.DomicilioEntrega, c.Direccion })
            .ToListAsync();
        return todos
            .Where(c => !Controllers.CafeVentasController.EsClienteConsumidorFinal(c.Nombre))
            .Select(c => new
            {
                c,
                Motivo = cu is not null && Cuit(c.Cuit) == cu ? "mismo CUIT"
                       : tels.Count > 0 && Telefonos(c.Telefono, c.Telefono2).Overlaps(tels) ? "mismo teléfono"
                       : nom.Length >= 4 && Plano(c.Nombre) == nom ? "mismo nombre" : null
            })
            .Where(x => x.Motivo is not null)
            .OrderBy(x => x.Motivo == "mismo nombre" ? 1 : 0).ThenBy(x => x.c.Nombre)
            .Take(6)
            .Select(x => new FichaParecida(x.c.Id, x.c.Nombre, x.c.RazonSocial, x.c.Telefono, x.c.Cuit,
                string.IsNullOrWhiteSpace(x.c.DomicilioEntrega) ? x.c.Direccion : x.c.DomicilioEntrega, x.Motivo!))
            .ToList();
    }

    private static bool MismaPersona(Datos a, Datos b)
    {
        if (a.Id == b.Id) return true;
        if (Cuit(a.Cuit) is string ca && ca == Cuit(b.Cuit)) return true;
        if (Telefonos(a.Telefono, a.Telefono2).Overlaps(Telefonos(b.Telefono, b.Telefono2))) return true;
        // "Graciela Neira" / "graciela neira alq formosa 147": todas las palabras de la corta están en la larga.
        var pa = Palabras(a.Nombre); var pb = Palabras(b.Nombre);
        var (corta, larga) = pa.Count <= pb.Count ? (pa, pb) : (pb, pa);
        return corta.Count >= 2 && corta.IsSubsetOf(larga);
    }

    /// <summary>Los teléfonos que haya en el texto ("angie 1126518305 / fran 11 4915-9427"), por sus últimos
    /// 8 números: así no importa si está con +549, 15 o sin nada.</summary>
    internal static HashSet<string> Telefonos(params string?[] textos)
    {
        var r = new HashSet<string>();
        foreach (var t in textos)
            foreach (var parte in Regex.Split(t ?? "", @"[^\d\s\-\+\(\)\.]+"))
            {
                var d = new string(parte.Where(char.IsDigit).ToArray());
                if (d.Length < 8) continue;
                var ult = d[^8..];
                if (ult.Distinct().Count() > 2) r.Add(ult);   // 00000000 y parecidos son relleno
            }
        return r;
    }

    private static string? Cuit(string? c)
    {
        var d = new string((c ?? "").Where(char.IsDigit).ToArray());
        return d.Length == 11 && d.Distinct().Count() > 2 ? d : null;
    }

    private static string Plano(string? s)
    {
        var sb = new StringBuilder();
        foreach (var ch in (s ?? "").Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                sb.Append(char.IsLetterOrDigit(ch) ? char.ToLowerInvariant(ch) : ' ');
        return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
    }

    private static HashSet<string> Palabras(string? s)
        => Plano(s).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(p => p.Length >= 3 && !p.All(char.IsDigit)).ToHashSet();
}
