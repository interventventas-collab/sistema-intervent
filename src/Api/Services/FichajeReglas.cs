using Api.Data;
using Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Api.Services;

/// <summary>23/12/2026: hora que CUENTA para el pago según la hora fija del empleado. La hora real siempre queda
/// aparte (EntradaReal / SalidaReal). HoraEntrada / HoraSalida guardan la que cuenta, así sueldos, Excel y
/// extras siguen leyendo el mismo campo de siempre.</summary>
public static class FichajeReglas
{
    public const int DiasParaPedirSalida = 7;

    private static bool Rige(HorasExtrasEmpleado e, DateTime fecha)
        => e.HorasFijasDesde.HasValue && fecha.Date >= e.HorasFijasDesde.Value.Date;

    public static TimeSpan? EntradaFija(HorasExtrasEmpleado e, DateTime fecha)
        => !Rige(e, fecha) ? null : fecha.DayOfWeek == DayOfWeek.Saturday ? e.EntradaFijaSabado ?? e.EntradaFija : e.EntradaFija;

    public static TimeSpan? SalidaFija(HorasExtrasEmpleado e, DateTime fecha)
        => !Rige(e, fecha) ? null : fecha.DayOfWeek == DayOfWeek.Saturday ? e.SalidaFijaSabado ?? e.SalidaFija : e.SalidaFija;

    /// <summary>Si llegó antes de su hora cuenta la fija. Preguntar = llegó con más anticipación que el margen.</summary>
    public static (TimeSpan Cuenta, bool Preguntar) Entrada(HorasExtrasEmpleado e, DateTime fecha, TimeSpan real)
    {
        if (EntradaFija(e, fecha) is not { } fija || real >= fija) return (real, false);
        return (fija, (fija - real).TotalMinutes > e.AvisoAntesMin);
    }

    /// <summary>Hasta N minutos después de su hora cuenta la fija; antes o mucho después, la real.</summary>
    public static TimeSpan Salida(HorasExtrasEmpleado e, DateTime fecha, TimeSpan real)
    {
        if (SalidaFija(e, fecha) is not { } fija || real <= fija) return real;
        return (real - fija).TotalMinutes <= e.ToleranciaSalidaMin ? fija : real;
    }

    public static void PonerEntrada(HorasExtrasRegistro r, HorasExtrasEmpleado e, TimeSpan real)
    {
        r.EntradaReal = real;
        r.HoraEntrada = Entrada(e, r.Fecha, real).Cuenta;
    }

    public static void PonerSalida(HorasExtrasRegistro r, HorasExtrasEmpleado e, TimeSpan real)
    {
        r.SalidaReal = real;
        r.HoraSalida = Salida(e, r.Fecha, real);
        // Se fue antes de su hora fija de entrada (vino en otro turno): la fija no aplica. Sin esto la
        // salida quedaría antes que la entrada y se leería como jornada que cruza la medianoche.
        if (r.EntradaReal is { } er && r.HoraEntrada is { } he && he > r.HoraSalida && er <= real) r.HoraEntrada = er;
    }

    public static string Hhmm(TimeSpan t) => $"{t.Hours:D2}:{t.Minutes:D2}";

    /// <summary>Lo pendiente de ese día que una carga a mano ya resolvió deja de titilar.</summary>
    public static async Task CerrarPendientesAsync(AppDbContext db, int empleadoId, DateTime fecha, string? quien, params string[] tipos)
    {
        var pend = await db.HorasExtrasPendientes
            .Where(p => p.EmpleadoId == empleadoId && p.Fecha == fecha.Date && p.Estado == "PENDIENTE" && tipos.Contains(p.Tipo)).ToListAsync();
        foreach (var p in pend) { p.Estado = "REEMPLAZADA"; p.ResueltoPor = quien; p.ResueltoAt = DateTime.UtcNow; }
    }

    /// <summary>El día anterior más viejo (última semana) con entrada y sin salida, y sin nada ya mandado a aprobar.</summary>
    public static async Task<HorasExtrasRegistro?> SalidaFaltanteAsync(AppDbContext db, int empleadoId, DateTime hoy)
    {
        var desde = hoy.AddDays(-DiasParaPedirSalida);
        return await db.HorasExtrasRegistros.AsNoTracking()
            .Where(r => r.EmpleadoId == empleadoId && r.Fecha < hoy && r.Fecha >= desde && r.HoraEntrada != null && r.HoraSalida == null
                && !db.HorasExtrasPendientes.Any(p => p.EmpleadoId == empleadoId && p.Fecha == r.Fecha && p.Tipo == "SALIDA"))
            .OrderBy(r => r.Fecha).FirstOrDefaultAsync();
    }
}
