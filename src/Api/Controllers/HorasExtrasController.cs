using Api.Data;
using Api.Models;
using ClosedXML.Excel;
using Fido2NetLib;
using Fido2NetLib.Objects;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Api.Controllers;

/// <summary>
/// Modulo de Horas Extras: cada empleado tiene un link publico con su token. Entra al link
/// y carga cuantas horas extras hizo cada dia. El admin ve todo en tiempo real desde el panel.
///
/// Estructura:
///   /api/horas-extras/admin/...   → requiere auth (admin)
///   /api/horas-extras/publica/... → AllowAnonymous, acceso por token
/// </summary>
[ApiController]
[Route("api/horas-extras")]
public class HorasExtrasController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly IFido2 _fido2;
    private readonly IMemoryCache _cache;
    private readonly Services.TelegramService _telegram;
    private readonly Services.WhatsAppOutboundService _wa;
    public HorasExtrasController(AppDbContext db, IFido2 fido2, IMemoryCache cache, Services.TelegramService telegram,
        Services.WhatsAppOutboundService wa)
    {
        _db = db;
        _fido2 = fido2;
        _cache = cache;
        _telegram = telegram;
        _wa = wa;
    }

    /// <summary>2026-07-10: avisa al Telegram del dueño cuando alguien ficha (entrada/salida). Si es
    /// SALIDA y el empleado es repartidor, suma cuánto tiene que rendir (cobranzas en efectivo
    /// pendientes). Nunca rompe la fichada si Telegram falla. Se prende/apaga en /integraciones/telegram.</summary>
    private async Task AvisarFichadaTelegramAsync(HorasExtrasEmpleado emp, string tipo, string horaTxt)
    {
        try
        {
            // 2026-07-11: el aviso de fichadas se configura desde "Mis Alertas" (alerta del sistema
            // FICHADA), con elección de canal: campanita 🔔 y/o Telegram 📲.
            var alerta = await _db.MisAlertas.FirstOrDefaultAsync(x => x.Tipo == "FICHADA");
            if (alerta is null || !alerta.Activa) return;
            if (!alerta.CanalTelegram && !alerta.CanalCampanita && !alerta.CanalWhatsApp) return;

            var texto = $"🕐 {emp.Nombre} fichó {tipo} — {horaTxt}";

            if (tipo == "SALIDA" && emp.NomEmpleadoId is not null)
            {
                var rep = await _db.CafeRepartidores
                    .FirstOrDefaultAsync(r => r.IsActive && r.NomEmpleadoId == emp.NomEmpleadoId);
                if (rep is not null)
                {
                    var porRendir = await _db.CafeCobranzasPendientes
                        .Where(p => p.Estado == "PENDIENTE" && p.RepartidorId == rep.Id)
                        .SumAsync(p => (decimal?)p.Importe) ?? 0m;
                    if (porRendir > 0)
                        texto += $"\n💵 Tiene que rendir: $" + porRendir.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("es-AR"));
                }
            }

            var detalleCorto = $"{emp.Nombre} fichó {tipo.ToLowerInvariant()} — {horaTxt}";

            // Telegram (si está tildado y el bot está vinculado).
            bool enviadoTg = false;
            if (alerta.CanalTelegram)
            {
                var cuenta = await _db.TelegramAccounts.Where(x => x.Proposito == "AVISOS")
                    .OrderBy(x => x.Id).FirstOrDefaultAsync();
                // 2026-07-16: multi-persona — la fichada le llega a cada vinculado con el tilde de Fichadas.
                if (cuenta is not null && cuenta.IsActive && !string.IsNullOrEmpty(cuenta.BotToken)
                    && await _db.TelegramChats.AnyAsync(c => c.TelegramAccountId == cuenta.Id && c.NotifFichadas))
                {
                    var (ok, _) = await _telegram.SendMessageAsync(texto, categoria: "FICHADAS");
                    enviadoTg = ok;
                }
            }

            // 2026-10-05: WhatsApp ya NO sale en cada fichada. Desde el 01/10 Meta cobra cada mensaje
            // (pasados 1.000/mes por línea) y las fichadas eran ~400/mes. Ahora va UN resumen por día
            // a las mismas personas tildadas: lo arma MisAlertasBackgroundService.ResumenFichadasWhatsAppAsync.

            // Campanita (si está tildada): queda encendida hasta que la mirás.
            if (alerta.CanalCampanita)
            {
                alerta.EstaDisparada = true;
                alerta.Vista = false;
                alerta.DisparadaAt = DateTime.UtcNow;
                alerta.UltimoDetalle = detalleCorto;
                alerta.UpdatedAt = DateTime.UtcNow;
            }

            // Historial de avisos: una fila por fichada (bitácora, aparece de a una).
            _db.MisAlertasHistorial.Add(new MisAlertaHistorial
            {
                AlertaId = alerta.Id,
                Tipo = "FICHADA",
                Mensaje = string.IsNullOrWhiteSpace(alerta.Mensaje) ? "Fichada de empleado" : alerta.Mensaje,
                Detalle = detalleCorto,
                Alcance = string.IsNullOrWhiteSpace(alerta.Alcance) ? "admin,oficina" : alerta.Alcance,
                PorTelegram = alerta.CanalTelegram,
                EnviadoTelegram = enviadoTg
            });
            await _db.SaveChangesAsync();
        }
        catch { /* nunca romper la fichada por un aviso */ }
    }

    // ============================================================
    // ENDPOINTS PUBLICOS (sin auth, por token)
    // ============================================================

    public record PublicRegistroDto(int Id, DateTime Fecha, decimal Cantidad, string? Observaciones,
        string? HoraEntrada, string? HoraSalida,
        // 2026-06-03: extras del dia (trabajadas - jornada del dia de la semana).
        // Positivo = extras (verde en UI). Negativo = falta de horas (rojo). null = no aplica (sin horario).
        decimal? ExtrasDia);
    public record PublicEmpleadoDto(string Nombre, DateTime HoyFecha, DateTime FechaSeleccionada,
        decimal? HorasSeleccionada, string? ObservacionesSeleccionada,
        string? HoraEntradaSeleccionada, string? HoraSalidaSeleccionada,
        List<PublicRegistroDto> Ultimos7Dias, decimal TotalSemana, decimal TotalMes,
        // 2026-06-03: ciclo de liquidacion del empleado (puede ser mes calendario o personalizado).
        // CicloLabel: "ESTE MES (junio)" o "CICLO 16/05 → 15/06".
        // TotalCiclo: suma de horas trabajadas dentro del ciclo. ExtrasCiclo: suma de extras (>=0).
        // MostrarExtras: si el admin tildo el checkbox para que el empleado vea sus extras (verde/rojo al lado del dia).
        // MostrarCuadroCiclo (v2): si el admin tildo el checkbox para que el empleado vea el cuadro grande del ciclo.
        // MostrarHorasTrabajadasDia (v2): si true, muestra "11,5 h" azul al lado de cada dia.
        DateTime CicloDesde, DateTime CicloHasta, string CicloLabel,
        decimal TotalCiclo, decimal ExtrasCiclo, bool MostrarExtras,
        bool MostrarCuadroCiclo, bool MostrarHorasTrabajadasDia,
        // 2026-06-08: si true, la pagina mobile oculta el form de carga (solo lectura).
        // El empleado debe fichar desde el kiosco /fichador (huella o PIN).
        bool SoloInformativo = false,
        // 2026-06-27: para el "kiosco personal" (fichar con huella desde el area personal).
        // EmpleadoId: necesario para los endpoints de huella. KioscoPersonal: si la funcion esta
        // activa para este empleado. TieneHuella: si ya registro al menos una huella.
        int EmpleadoId = 0, bool KioscoPersonal = false, bool TieneHuella = false,
        // 2026-07-31: si true, el celular muestra la pestaña "Mi legajo" (datos + recibos).
        bool MostrarAreaPersonal = false,
        // 23/12/2026: puede fichar la salida lejos del depósito (excepción) · hora de salida mandada hoy sin aprobar.
        bool FicharRemoto = false, string? SalidaPendienteHoy = null);

    /// <summary>Busca un empleado por slug del nombre + clave (últimos 3 del DNI). Helper
    /// usado por todos los endpoints públicos. Devuelve null si no coincide nada activo.</summary>
    private async Task<HorasExtrasEmpleado?> FindEmpleadoAsync(string slug, string clave)
    {
        if (string.IsNullOrWhiteSpace(slug) || string.IsNullOrWhiteSpace(clave)) return null;
        clave = clave.Trim();
        if (clave.Length != 3 || !clave.All(char.IsDigit)) return null;
        var slugNorm = Slugify(slug);
        // Comparamos en memoria — son pocos empleados, no vale la pena indexar el slug.
        var todos = await _db.HorasExtrasEmpleados.Where(e => e.IsActive && e.DniUltimos3 == clave).ToListAsync();
        return todos.FirstOrDefault(e => Slugify(e.Nombre) == slugNorm);
    }

    /// <summary>Convierte un nombre a slug seguro (lowercase, sin acentos, espacios → guion).
    /// Ej: "Pablo López" → "pablo-lopez".</summary>
    internal static string Slugify(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var n = s.Normalize(System.Text.NormalizationForm.FormD);
        var sb = new System.Text.StringBuilder();
        foreach (var c in n)
        {
            var uc = System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c);
            if (uc == System.Globalization.UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            else if (c == ' ' || c == '-' || c == '_') sb.Append('-');
        }
        return System.Text.RegularExpressions.Regex.Replace(sb.ToString(), "-{2,}", "-").Trim('-');
    }

    /// <summary>El empleado abre el link con su slug + clave y obtiene su nombre + carga del dia + historial.
    /// Opcional: ?fecha=YYYY-MM-DD para precargar los datos de una fecha pasada (carga atrasada).</summary>
    [HttpGet("publica/{slug}/{clave}")]
    [AllowAnonymous]
    public async Task<IActionResult> GetPublica(string slug, string clave, [FromQuery] string? fecha = null)
    {
        var emp = await FindEmpleadoAsync(slug, clave);
        if (emp is null) return NotFound(new { error = "Link inválido o empleado inactivo" });

        var hoy = FechaArgentinaHoy();
        // Si vino fecha, la parseamos; si no, hoy. Cap a hoy (no permitir futuro).
        var fechaSel = hoy;
        if (!string.IsNullOrWhiteSpace(fecha) && DateTime.TryParse(fecha, out var f))
        {
            fechaSel = f.Date;
            if (fechaSel > hoy) fechaSel = hoy;
        }
        var hace7 = hoy.AddDays(-6);
        // 2026-06-03: el ciclo de liquidacion ahora puede ser personalizado (Alexis 16→15).
        var ciclo = emp.CicloActual(hoy);

        // Traemos los registros del empleado desde el comienzo del ciclo o desde hace 7 dias
        // o desde la fecha seleccionada — lo que sea mas viejo (para cubrir todos los casos
        // que el frontend pueda necesitar mostrar).
        var desde = new[] { ciclo.Desde, hace7, fechaSel }.Min();
        var registros = await _db.HorasExtrasRegistros
            .Where(r => r.EmpleadoId == emp.Id && r.Fecha >= desde)
            .OrderByDescending(r => r.Fecha)
            .ToListAsync();

        // 2026-06-12: feriados del rango (los dias feriados NO suman al esperado — esos dias
        // valen 0 horas. Si el empleado igual trabaja, todas sus horas son extras).
        var feriados = await _db.HorasExtrasFeriados
            .Where(f => f.Fecha >= desde && f.Fecha <= ciclo.Hasta)
            .Select(f => f.Fecha.Date).ToListAsync();
        var feriadosSet = new HashSet<DateTime>(feriados);

        var registroSel = registros.FirstOrDefault(r => r.Fecha == fechaSel);
        // 2026-06-03 FIX: desde 02/06 el publico guarda Cantidad=0 y el calculo lo hace el admin.
        // Antes el mobile mostraba r.Cantidad → siempre 0 para registros nuevos. Ahora mostramos
        // las HORAS TRABAJADAS (Salida − Entrada) que es lo util para el empleado.
        decimal HorasTrabajadas(HorasExtrasRegistro r)
        {
            if (!r.HoraEntrada.HasValue || !r.HoraSalida.HasValue) return r.Cantidad; // fallback al campo viejo
            var dur = r.HoraSalida.Value - r.HoraEntrada.Value;
            if (dur.TotalMinutes <= 0) dur = dur.Add(TimeSpan.FromDays(1));            // cruza medianoche
            return Math.Round((decimal)dur.TotalHours, 2, MidpointRounding.AwayFromZero);
        }
        // Calcula extras del dia (trabajadas - jornada del dia de la semana). null si no hay horario cargado.
        // Positivo = extras (verde). Negativo = falto horas (rojo). 0 = justo (la UI lo oculta).
        decimal? ExtrasDelDia(HorasExtrasRegistro r)
        {
            if (!r.HoraEntrada.HasValue || !r.HoraSalida.HasValue) return null;
            var trab = HorasTrabajadas(r);
            // 2026-06-12: si es feriado, jornada esperada = 0 (todo es extra).
            var jornada = feriadosSet.Contains(r.Fecha.Date) ? 0m : emp.HorasParaDia(r.Fecha.DayOfWeek);
            return Math.Round(trab - jornada, 2, MidpointRounding.AwayFromZero);
        }
        var ultimos7 = registros.Where(r => r.Fecha >= hace7 && r.Fecha <= hoy).OrderByDescending(r => r.Fecha)
            .Select(r => new PublicRegistroDto(r.Id, r.Fecha, HorasTrabajadas(r), r.Observaciones,
                FormatHora(r.HoraEntrada), FormatHora(r.HoraSalida), ExtrasDelDia(r)))
            .Take(emp.DiasVisibles is { } nv and >= 0 ? nv : 7).ToList();
        var totalSemana = ultimos7.Sum(r => r.Cantidad); // legacy, no se muestra (se saco el cuadro "Esta semana")
        // Totales del CICLO (no del mes calendario, salvo que el empleado este en ciclo "mes calendario").
        var registrosCiclo = registros.Where(r => r.Fecha >= ciclo.Desde && r.Fecha <= ciclo.Hasta).ToList();
        var totalCiclo = registrosCiclo.Sum(r => HorasTrabajadas(r));
        // Extras del ciclo = SOLO POSITIVOS (no se compensan horas faltadas con extras).
        var extrasCiclo = registrosCiclo.Sum(r => Math.Max(0m, ExtrasDelDia(r) ?? 0m));

        // 2026-06-27: ¿el empleado ya registró alguna huella? (para el kiosco personal)
        bool tieneHuella = await _db.HorasExtrasWebAuthnCredentials.AnyAsync(c => c.EmpleadoId == emp.Id);

        return Ok(new PublicEmpleadoDto(emp.Nombre, hoy, fechaSel,
            registroSel?.Cantidad, registroSel?.Observaciones,
            FormatHora(registroSel?.HoraEntrada), FormatHora(registroSel?.HoraSalida),
            ultimos7, totalSemana, totalCiclo,
            ciclo.Desde, ciclo.Hasta, ciclo.Label,
            totalCiclo, extrasCiclo, emp.MostrarExtrasAlEmpleado,
            emp.MostrarCuadroCiclo, emp.MostrarHorasTrabajadasDia,
            emp.SoloInformativo,   // 2026-06-08
            emp.Id, emp.KioscoPersonal, tieneHuella,   // 2026-06-27
            emp.MostrarAreaPersonal,   // 2026-07-31
            emp.FicharRemoto,
            FormatHora(await _db.HorasExtrasPendientes.Where(p => p.EmpleadoId == emp.Id && p.Fecha == hoy && p.Tipo == "SALIDA" && p.Estado == "PENDIENTE")
                .OrderByDescending(p => p.Id).Select(p => (TimeSpan?)p.Hora).FirstOrDefaultAsync())));
    }

    // ════════════════════════════════════════════════════════════════════════════
    // "Mis horas" por MES (2026-07-31) — el empleado ve SOLO el horario entrada→salida
    // de cada día, navegando por mes (nombre + año). Solo puede ir hasta 2 meses para atrás.
    // ════════════════════════════════════════════════════════════════════════════
    // 2026-09-01: HorasDia vuelve a viajar al celular del empleado. Se habia perdido el 31/07 al
    // reemplazar "Ultimos 7 dias" por esta vista por mes: el tilde admin MostrarHorasTrabajadasDia
    // seguia existiendo pero el dato nunca llegaba a la pantalla. null = no se puede calcular
    // (falta entrada o salida) -> la UI no muestra nada en ese dia.
    // MinutosDia (no horas decimales): el usuario no queria leer "9,8 h" y hacer la cuenta mental.
    // Mandamos los minutos EXACTOS y la UI los muestra como "9h 48m".
    // 2026-09-01 (2): DiferenciaMin = trabajado - jornada esperada de ESE dia de la semana.
    // Positivo = le sobro, negativo = le falto, 0 = justo (la UI no muestra nada). null = no se
    // puede calcular. Feriado -> jornada esperada 0 (todo cuenta como excedente), igual criterio
    // que el cuadro del ciclo, para que los dos numeros no se contradigan.
    public record HorasMesDiaDto(DateTime Fecha, string? HoraEntrada, string? HoraSalida,
        int? MinutosDia, int? DiferenciaMin,
        // 23/12/2026: hora real fichada (si es otra que la que cuenta), lo que espera aprobación y si se cargó a mano.
        string? EntradaReal = null, string? SalidaReal = null, string? Pendiente = null, string? Nota = null);
    public record HorasMesDto(int Anio, int Mes, string MesLabel, bool PuedeAnterior, bool PuedeSiguiente,
        List<HorasMesDiaDto> Dias, bool MostrarHoras, bool MostrarExtras, int TotalDiferenciaMin,
        int? DiasVisibles = null);

    [HttpGet("publica/{slug}/{clave}/horas-mes")]
    [AllowAnonymous]
    public async Task<IActionResult> HorasMes(string slug, string clave, [FromQuery] int? anio = null, [FromQuery] int? mes = null)
    {
        var emp = await FindEmpleadoAsync(slug, clave);
        if (emp is null) return NotFound(new { error = "Link inválido o empleado inactivo" });

        var hoy = FechaArgentinaHoy();
        var mesActual = new DateTime(hoy.Year, hoy.Month, 1);
        var mesMin = emp.DiasVisibles == -1 ? mesActual : mesActual.AddMonths(-2);   // tope: hasta 2 meses para atrás
        int? ultimosN = emp.DiasVisibles >= 0 ? emp.DiasVisibles : null;   // 23/12/2026: solo los últimos N días trabajados

        // Mes pedido (default = actual), clampeado al rango permitido [mesMin, mesActual].
        var pedido = (anio.HasValue && mes.HasValue && mes.Value >= 1 && mes.Value <= 12)
            ? new DateTime(anio.Value, mes.Value, 1)
            : mesActual;
        if (pedido < mesMin) pedido = mesMin;
        if (pedido > mesActual) pedido = mesActual;

        var desde = pedido;
        var hasta = pedido.AddMonths(1).AddDays(-1);
        if (ultimosN.HasValue) { pedido = mesActual; desde = hoy.AddDays(-60); hasta = hoy; }

        // Solo días con horario marcado (entrada o salida). Los de carga manual sin horario no van.
        var regs = await _db.HorasExtrasRegistros
            .Where(r => r.EmpleadoId == emp.Id && r.Fecha >= desde && r.Fecha <= hasta
                        && (r.HoraEntrada != null || r.HoraSalida != null))
            .OrderByDescending(r => r.Fecha)
            .Take(ultimosN ?? 400)
            .ToListAsync();
        var pends = await _db.HorasExtrasPendientes.AsNoTracking()
            .Where(p => p.EmpleadoId == emp.Id && p.Fecha >= desde && p.Fecha <= hasta).OrderByDescending(p => p.Id).ToListAsync();
        string? PendienteDe(DateTime f) => pends.FirstOrDefault(p => p.Fecha == f && p.Estado == "PENDIENTE") is { } p
            ? $"{(p.Tipo == "SALIDA" ? "Salida" : "Entrada")} {FormatHora(p.Hora)} · falta que la aprueben" : null;
        string? NotaDe(HorasExtrasRegistro r)
        {
            var p = pends.FirstOrDefault(x => x.Fecha == r.Fecha && (x.Estado is "APROBADA" or "CORREGIDA"));
            if (p is not null) return p.Estado switch { "APROBADA" => "aprobada", "CORREGIDA" => $"corregida (pusiste {FormatHora(p.Hora)})", _ => null };
            return r.HoraSalida.HasValue && r.SalidaReal is null && r.EntradaReal.HasValue ? "salida cargada a mano" : null;
        }

        // Feriados del mes: ese dia la jornada esperada es 0, asi que TODO lo trabajado es excedente.
        var feriados = new HashSet<DateTime>(await _db.HorasExtrasFeriados
            .Where(f => f.Fecha >= desde && f.Fecha <= hasta)
            .Select(f => f.Fecha.Date).ToListAsync());

        // SEGURO PARA LOS SOCIOS: a los socios hermanos no se les controla el horario y por eso
        // tienen la jornada TODA en 0 (caso German). Con jornada 0 el sistema entiende "no trabaja
        // ese dia" y cada fichada contaria como excedente completo ("+10h todos los dias"). Si la
        // semana suma 0, no mostramos el +/- aunque el tilde este prendido.
        var jornadaSemanal = emp.HorasLunes + emp.HorasMartes + emp.HorasMiercoles + emp.HorasJueves
                           + emp.HorasViernes + emp.HorasSabado + emp.HorasDomingo;
        var mostrarExtras = emp.MostrarExtrasAlEmpleado && jornadaSemanal > 0m;

        // Diferencia del dia = trabajado - jornada esperada. Solo si se pudo calcular lo trabajado.
        int? DiferenciaDelDia(HorasExtrasRegistro r)
        {
            var trabajado = MinutosTrabajados(r);
            if (!trabajado.HasValue) return null;
            var jornadaHs = feriados.Contains(r.Fecha.Date) ? 0m : emp.HorasParaDia(r.Fecha.DayOfWeek);
            return trabajado.Value - (int)Math.Round(jornadaHs * 60m, MidpointRounding.AwayFromZero);
        }

        // Solo calculamos las horas del dia si estan las DOS puntas. Con una sola (todavia
        // trabajando, o se olvido de fichar la salida) HorasTrabajadas caeria a r.Cantidad = 0
        // y mostrariamos "0 h", que confunde. En ese caso va null y no se muestra nada.
        var dias = regs.Select(r => new HorasMesDiaDto(
                r.Fecha, FormatHora(r.HoraEntrada), FormatHora(r.HoraSalida),
                MinutosTrabajados(r), DiferenciaDelDia(r),
                r.EntradaReal != r.HoraEntrada ? FormatHora(r.EntradaReal) : null,
                r.SalidaReal != r.HoraSalida ? FormatHora(r.SalidaReal) : null, PendienteDe(r.Fecha), NotaDe(r)))
            .ToList();

        // Saldo del mes = suma NETA (lo que sobro menos lo que falto). Es un balance para que el
        // empleado se ubique, NO la liquidacion: el calculo de extras a pagar del ciclo suma solo
        // los positivos y sigue viviendo aparte, sin tocar.
        var totalDif = dias.Sum(d => d.DiferenciaMin ?? 0);
        var es = new System.Globalization.CultureInfo("es-AR");
        var label = pedido.ToString("MMMM yyyy", es);
        label = char.ToUpper(label[0]) + label.Substring(1);   // "Julio 2026"
        if (ultimosN.HasValue) label = ultimosN == 1 ? "Último día" : $"Últimos {ultimosN} días";
        return Ok(new HorasMesDto(pedido.Year, pedido.Month, label, !ultimosN.HasValue && pedido > mesMin, pedido < mesActual,
            dias, emp.MostrarHorasTrabajadasDia, mostrarExtras, totalDif, emp.DiasVisibles));
    }

    /// <summary>Devuelve "HH:mm" o null. Lo usamos en el JSON para que el input type=time del browser
    /// lo entienda sin conversion extra.</summary>
    private static string? FormatHora(TimeSpan? t) =>
        t.HasValue ? $"{t.Value.Hours:D2}:{t.Value.Minutes:D2}" : null;

    public class CargarHorasRequest
    {
        public decimal Cantidad { get; set; }
        public string? Observaciones { get; set; }
        /// <summary>Opcional. Si null, se usa la fecha de hoy (Argentina). Si viene, debe ser hoy o ayer.</summary>
        public DateTime? Fecha { get; set; }
        /// <summary>Opcionales. Formato "HH:mm" (lo que manda el input type=time). Null = no se carga.</summary>
        public string? HoraEntrada { get; set; }
        // 2026-06-03: piloto modo nuevo. Datos opcionales que el frontend puede mandar.
        // Solo se usan si el modo nuevo esta activo. El tipo indica si esta marcacion es de
        // ENTRADA o SALIDA (lo nuevo que se marco en esta llamada), para saber qué metadata loguear.
        public string? TipoMarcacionNueva { get; set; } // "ENTRADA" | "SALIDA" | null (si nada nuevo)
        public decimal? GpsLat { get; set; }
        public decimal? GpsLon { get; set; }
        public int? GpsAccuracy { get; set; }
        public string? HoraSalida { get; set; }
    }

    /// <summary>El empleado carga (o actualiza) sus horas extras del día. Si ya existe un registro
    /// para ese día, se actualiza. Si no, se crea. UPSERT.</summary>
    [HttpPost("publica/{slug}/{clave}")]
    [AllowAnonymous]
    public async Task<IActionResult> CargarPublica(string slug, string clave, [FromBody] CargarHorasRequest req)
    {
        var emp = await FindEmpleadoAsync(slug, clave);
        if (emp is null) return NotFound(new { error = "Link inválido o empleado inactivo" });

        // 2026-06-08: si el empleado está marcado como SoloInformativo, no puede fichar desde
        // su pagina personal. Tiene que ir al kiosco /fichador (huella o PIN).
        if (emp.SoloInformativo)
            return BadRequest(new { error = "Tenés que fichar desde el kiosco con huella o PIN. Esta pantalla es solo informativa." });

        // El campo en DB es decimal(5,2) → hasta 999.99. Antes limitabamos a 24 pensando en
        // 1 dia, pero el usuario carga acumulados (ej. 90hs para cerrar periodo) → permitido.
        if (req.Cantidad < 0 || req.Cantidad > 999)
            return BadRequest(new { error = "Cantidad inválida (0–999)" });

        // 2026-06-02: el empleado SOLO puede cargar el dia de hoy. Sin cargas atrasadas.
        var hoy = FechaArgentinaHoy();
        var fechaCarga = req.Fecha?.Date ?? hoy;
        if (fechaCarga != hoy)
            return BadRequest(new { error = "Solo podés cargar el día de hoy. Pedile al admin que corrija otros días." });

        // 2026-06-03: piloto modo nuevo de fichada. Activacion en 2 niveles:
        //   - GLOBAL (cfg.ActivarModoNuevo): aplica a todos los empleados
        //   - POR EMPLEADO (emp.ProbarModoNuevoFichada): solo este empleado pasa por validacion
        //                                                 (sirve para testear sin afectar a otros)
        // Si ninguno esta ON -> comportamiento exacto de antes (no validamos nada).
        var cfg = await _db.HorasExtrasConfigFichadas.FindAsync(1);
        bool globalActivo = cfg?.ActivarModoNuevo ?? false;
        bool flagEmpleado = emp.ProbarModoNuevoFichada;
        bool modoNuevoActivo = globalActivo || flagEmpleado;
        string? ipCliente = ResolverIpCliente();
        bool ipAutorizada = false;
        if (modoNuevoActivo)
        {
            var ipsPermitidas = new[] { cfg?.Wifi1Ip, cfg?.Wifi2Ip }
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => x!.Trim())
                .ToList();
            ipAutorizada = !string.IsNullOrEmpty(ipCliente) && ipsPermitidas.Any(p => IpCoincide(p, ipCliente));
            if (ipsPermitidas.Count > 0 && !ipAutorizada)
            {
                return BadRequest(new {
                    error = $"Tenés que estar conectado al WiFi del negocio para fichar. (Tu IP: {ipCliente ?? "desconocida"})"
                });
            }
        }

        // 2026-06-27: bloqueo por GPS (geocerca). Independiente del WiFi: solo aplica a los empleados
        // del piloto (ProbarGpsFichada) si el toggle maestro está ON y hay ubicación del negocio.
        bool gpsAplica = GpsAplica(cfg, emp);
        var gpsRechazo = EvaluarBloqueoGps(cfg, emp, req.GpsLat, req.GpsLon, req.GpsAccuracy);
        if (gpsRechazo is not null) return BadRequest(new { error = gpsRechazo });

        var horaEnt = ParseHora(req.HoraEntrada);
        var horaSal = ParseHora(req.HoraSalida);

        var existente = await _db.HorasExtrasRegistros.FirstOrDefaultAsync(r => r.EmpleadoId == emp.Id && r.Fecha == fechaCarga);
        // Detectar qué cambio (entrada/salida nuevos) para loguear meta solo de eso.
        var entradaAnterior = existente?.HoraEntrada;
        var salidaAnterior = existente?.HoraSalida;
        if (existente is null)
        {
            existente = new HorasExtrasRegistro
            {
                EmpleadoId = emp.Id,
                Fecha = fechaCarga,
                Cantidad = req.Cantidad,
                Observaciones = string.IsNullOrWhiteSpace(req.Observaciones) ? null : req.Observaciones.Trim(),
                CreatedAt = DateTime.UtcNow
            };
            _db.HorasExtrasRegistros.Add(existente);
        }
        else
        {
            existente.Cantidad = req.Cantidad;
            existente.Observaciones = string.IsNullOrWhiteSpace(req.Observaciones) ? null : req.Observaciones.Trim();
            existente.UpdatedAt = DateTime.UtcNow;
        }
        // 23/12/2026: la pantalla reenvía las dos horas; solo la que CAMBIÓ es una fichada nueva (real + la que cuenta).
        if (entradaAnterior != horaEnt)
        {
            if (horaEnt is { } he) Services.FichajeReglas.PonerEntrada(existente, emp, he);
            else { existente.HoraEntrada = null; existente.EntradaReal = null; }
        }
        if (salidaAnterior != horaSal)
        {
            if (horaSal is { } hs) Services.FichajeReglas.PonerSalida(existente, emp, hs);
            else { existente.HoraSalida = null; existente.SalidaReal = null; }
        }
        await _db.SaveChangesAsync();

        // 2026-07-13: avisar (Telegram/campanita) también cuando fichan desde el LINK PERSONAL.
        // Antes el aviso de fichada solo salía desde el kiosco /fichador, así que las fichadas de
        // los empleados que usan su página propia (ej. Alexis) nunca avisaban. Avisamos SOLO la
        // marcación realmente nueva (entrada y/o salida que cambió en este guardado).
        bool entradaNueva = horaEnt.HasValue && entradaAnterior != horaEnt;
        bool salidaNueva = horaSal.HasValue && salidaAnterior != horaSal;
        if (entradaNueva)
            await AvisarFichadaTelegramAsync(emp, "ENTRADA", $"{horaEnt!.Value.Hours:D2}:{horaEnt.Value.Minutes:D2}");
        if (salidaNueva)
            await AvisarFichadaTelegramAsync(emp, "SALIDA", $"{horaSal!.Value.Hours:D2}:{horaSal.Value.Minutes:D2}");

        // 2026-06-03: log de metadata para auditoria (IP + GPS) — si modo nuevo (WiFi) o GPS activo.
        // Loguea solo si esta marcacion (entrada o salida) es realmente nueva (no se repite).
        if (modoNuevoActivo || gpsAplica)
        {
            bool entradaCambio = entradaAnterior != horaEnt && horaEnt.HasValue;
            bool salidaCambio = salidaAnterior != horaSal && horaSal.HasValue;
            if (entradaCambio)
            {
                _db.HorasExtrasFichadaMetas.Add(new HorasExtrasFichadaMeta
                {
                    RegistroId = existente.Id,
                    Tipo = "ENTRADA",
                    Ip = ipCliente,
                    IpAutorizada = ipAutorizada,
                    Lat = req.GpsLat,
                    Lon = req.GpsLon,
                    GpsAccuracyMeters = req.GpsAccuracy,
                    HuellaVerificada = false,  // Fase 2
                    UsoFallbackPin = true       // por ahora siempre fallback PIN
                });
            }
            if (salidaCambio)
            {
                _db.HorasExtrasFichadaMetas.Add(new HorasExtrasFichadaMeta
                {
                    RegistroId = existente.Id,
                    Tipo = "SALIDA",
                    Ip = ipCliente,
                    IpAutorizada = ipAutorizada,
                    Lat = req.GpsLat,
                    Lon = req.GpsLon,
                    GpsAccuracyMeters = req.GpsAccuracy,
                    HuellaVerificada = false,
                    UsoFallbackPin = true
                });
            }
            if (entradaCambio || salidaCambio) await _db.SaveChangesAsync();
        }

        return Ok(new { ok = true, fecha = fechaCarga, cantidad = req.Cantidad });
    }

    // ════════════════════════════════════════════════════════════════════════════
    // "Mis cobros" — pestaña del area personal del empleado (2026-06-22)
    // Lista los pagos CONFIRMADOS de Nom_Pagos del empleado vinculado.
    // El empleado de HorasExtras debe tener NomEmpleadoId seteado por el admin.
    // ════════════════════════════════════════════════════════════════════════════

    public record MisCobrosItemDto(int Id, DateTime FechaPago, string Concepto, string? Detalle, decimal Monto, string Metodo);
    public record MisCobrosDto(bool Vinculado, string? NomEmpleadoNombre, decimal TotalMes, decimal TotalAnio, List<MisCobrosItemDto> Items);

    /// <summary>El empleado consulta sus pagos confirmados. Requiere que el admin haya
    /// vinculado el empleado de HorasExtras con su contraparte en Nom_Empleados (NomEmpleadoId).
    /// Si no esta vinculado, devuelve Vinculado=false (la UI esconde la pestaña).</summary>
    [HttpGet("publica/{slug}/{clave}/mis-cobros")]
    [AllowAnonymous]
    public async Task<IActionResult> MisCobros(string slug, string clave)
    {
        var emp = await FindEmpleadoAsync(slug, clave);
        if (emp is null) return NotFound(new { error = "Link inválido o empleado inactivo" });
        if (emp.NomEmpleadoId is null)
            return Ok(new MisCobrosDto(false, null, 0m, 0m, new List<MisCobrosItemDto>()));

        var nomEmp = await _db.NomEmpleados.FindAsync(emp.NomEmpleadoId.Value);
        // Traemos los pagos confirmados (con join a Liquidacion para filtrar por empleado)
        var pagos = await _db.NomPagos
            .Where(p => p.LiquidacionNav!.EmpleadoId == emp.NomEmpleadoId.Value)
            .OrderByDescending(p => p.FechaPago)
            .Take(200)
            .Select(p => new MisCobrosItemDto(
                p.Id, p.FechaPago, p.Concepto, p.Detalle, p.Monto, p.Metodo))
            .ToListAsync();

        var hoy = FechaArgentinaHoy();
        var inicioMes = new DateTime(hoy.Year, hoy.Month, 1);
        var inicioAnio = new DateTime(hoy.Year, 1, 1);
        var totalMes = pagos.Where(p => p.FechaPago >= inicioMes).Sum(p => p.Monto);
        var totalAnio = pagos.Where(p => p.FechaPago >= inicioAnio).Sum(p => p.Monto);

        return Ok(new MisCobrosDto(true, nomEmp?.Nombre, totalMes, totalAnio, pagos));
    }

    // ════════════════════════════════════════════════════════════════════════════
    // "Mi legajo" — pestaña del area personal del empleado (2026-07-31)
    // Muestra los DATOS del empleado (alta, banco, contacto) + sus RECIBOS de sueldo
    // descargables. Solo si el admin tildo MostrarAreaPersonal Y el empleado esta
    // vinculado a Nominas (NomEmpleadoId). Mismo acceso por slug + clave (ultimos 3 DNI).
    // ════════════════════════════════════════════════════════════════════════════

    public record MiLegajoArchivoDto(int Id, string FileName, string ContentType, long FileSize, DateTime UploadedAt);
    public record MiLegajoReciboDto(int LiquidacionId, int Anio, int Mes,
        decimal NetoAPagar, decimal TotalPagado, decimal Saldo, string Estado,
        List<MiLegajoArchivoDto> Archivos);
    public record MiLegajoDto(bool Habilitado, string Nombre, string? Puesto,
        DateTime FechaIngreso, DateTime? FechaAlta,
        string? Banco, string? Cbu, string? Alias,
        string? Domicilio, string? TelefonoContacto, string? TelefonoFamiliar, string? Email,
        List<MiLegajoReciboDto> Recibos);

    [HttpGet("publica/{slug}/{clave}/mi-legajo")]
    [AllowAnonymous]
    public async Task<IActionResult> MiLegajo(string slug, string clave)
    {
        var emp = await FindEmpleadoAsync(slug, clave);
        if (emp is null) return NotFound(new { error = "Link inválido o empleado inactivo" });
        // Debe estar habilitado por el admin Y vinculado a Nominas para tener datos/recibos.
        if (!emp.MostrarAreaPersonal || emp.NomEmpleadoId is null)
            return Ok(new MiLegajoDto(false, emp.Nombre, null, default, null, null, null, null, null, null, null, null, new List<MiLegajoReciboDto>()));

        var nom = await _db.NomEmpleados.FindAsync(emp.NomEmpleadoId.Value);
        if (nom is null)
            return Ok(new MiLegajoDto(false, emp.Nombre, null, default, null, null, null, null, null, null, null, null, new List<MiLegajoReciboDto>()));

        // Recibos = liquidaciones del empleado, con sus archivos adjuntos (recibo/nómina en PDF/foto).
        var liqs = await _db.NomLiquidaciones
            .Where(l => l.EmpleadoId == nom.Id)
            .Include(l => l.Pagos)
            .OrderByDescending(l => l.Anio).ThenByDescending(l => l.Mes)
            .ToListAsync();
        var liqIds = liqs.Select(l => l.Id).ToList();
        var archivos = await _db.NomNominaArchivos
            .Where(a => liqIds.Contains(a.LiquidacionId))
            .Select(a => new { a.Id, a.LiquidacionId, a.FileName, a.ContentType, a.FileSize, a.UploadedAt })
            .ToListAsync();

        var recibos = liqs.Select(l =>
        {
            var pagado = l.Pagos.Sum(p => p.Monto);
            var arch = archivos.Where(a => a.LiquidacionId == l.Id)
                .Select(a => new MiLegajoArchivoDto(a.Id, a.FileName, a.ContentType, a.FileSize, a.UploadedAt))
                .ToList();
            return new MiLegajoReciboDto(l.Id, l.Anio, l.Mes, l.NetoAPagar, pagado, l.NetoAPagar - pagado, l.Estado, arch);
        }).ToList();

        return Ok(new MiLegajoDto(true, nom.Nombre, nom.Puesto,
            nom.FechaIngreso, nom.FechaAlta,
            nom.Banco, nom.Cbu, nom.Alias,
            nom.Domicilio, nom.TelefonoContacto, nom.TelefonoFamiliar, nom.Email,
            recibos));
    }

    /// <summary>Descarga un recibo (archivo de una liquidación) desde el área personal.
    /// Valida slug+clave, que el empleado esté habilitado y vinculado, y que el archivo
    /// pertenezca a una liquidación DE ESE empleado (para que nadie baje recibos de otro).</summary>
    [HttpGet("publica/{slug}/{clave}/recibo/{archivoId:int}/download")]
    [AllowAnonymous]
    public async Task<IActionResult> DescargarRecibo(string slug, string clave, int archivoId)
    {
        var emp = await FindEmpleadoAsync(slug, clave);
        if (emp is null) return NotFound(new { error = "Link inválido o empleado inactivo" });
        if (!emp.MostrarAreaPersonal || emp.NomEmpleadoId is null)
            return Forbid();

        var a = await _db.NomNominaArchivos.FirstOrDefaultAsync(x => x.Id == archivoId);
        if (a is null) return NotFound(new { error = "Recibo no encontrado" });
        // El archivo debe colgar de una liquidación de ESTE empleado.
        var liq = await _db.NomLiquidaciones.FirstOrDefaultAsync(l => l.Id == a.LiquidacionId);
        if (liq is null || liq.EmpleadoId != emp.NomEmpleadoId.Value) return NotFound(new { error = "Recibo no encontrado" });

        return File(a.Contenido, string.IsNullOrWhiteSpace(a.ContentType) ? "application/octet-stream" : a.ContentType, a.FileName);
    }

    /// <summary>Resuelve la IP publica del cliente de la request. Cuando esta detras de Caddy/Nginx
    /// (prod), llega en X-Forwarded-For. Si no, toma la IP remota directa.</summary>
    private string? ResolverIpCliente()
    {
        var xff = Request.Headers["X-Forwarded-For"].FirstOrDefault();
        if (!string.IsNullOrEmpty(xff)) return xff.Split(',')[0].Trim();
        return Request.HttpContext.Connection.RemoteIpAddress?.ToString();
    }

    /// <summary>2026-06-20: matching IP configurada vs IP del cliente con soporte CIDR.
    /// Acepta 3 formatos en patron:
    ///   - IP exacta: "45.229.84.110" → matchea solo esa
    ///   - CIDR /N: "45.229.84.0/24" → matchea cualquier IP de esa subred (la mas comun para WiFi de negocio)
    ///   - Prefijo punto: "45.229.84." → matchea cualquier IP que empiece con eso (legacy / atajo)
    /// El ISP suele rotar el ultimo numero de la IP publica cuando se reinicia el modem,
    /// por eso CIDR /24 es la mejor opcion para no tener que actualizar a mano cada vez.</summary>
    private static bool IpCoincide(string patron, string? ipCliente)
    {
        if (string.IsNullOrWhiteSpace(patron) || string.IsNullOrWhiteSpace(ipCliente)) return false;
        patron = patron.Trim();
        ipCliente = ipCliente.Trim();
        // CIDR
        if (patron.Contains('/'))
        {
            try
            {
                var parts = patron.Split('/');
                if (parts.Length != 2) return false;
                if (!System.Net.IPAddress.TryParse(parts[0], out var net)) return false;
                if (!System.Net.IPAddress.TryParse(ipCliente, out var ip)) return false;
                if (!int.TryParse(parts[1], out var bits)) return false;
                if (net.AddressFamily != ip.AddressFamily) return false;
                var netBytes = net.GetAddressBytes();
                var ipBytes = ip.GetAddressBytes();
                int fullBytes = bits / 8, remBits = bits % 8;
                for (int i = 0; i < fullBytes; i++) if (netBytes[i] != ipBytes[i]) return false;
                if (remBits > 0)
                {
                    int mask = 0xFF << (8 - remBits) & 0xFF;
                    if ((netBytes[fullBytes] & mask) != (ipBytes[fullBytes] & mask)) return false;
                }
                return true;
            }
            catch { return false; }
        }
        // Prefijo: "X.X.X." matchea cualquier IP que empiece asi
        if (patron.EndsWith('.')) return ipCliente.StartsWith(patron);
        // IP exacta (legacy)
        return patron == ipCliente;
    }

    /// <summary>Parsea "HH:mm" o "HH:mm:ss" a TimeSpan. Strings vacios/invalidos → null.</summary>
    private static TimeSpan? ParseHora(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        return TimeSpan.TryParse(s.Trim(), out var t) ? t : null;
    }

    /// <summary>2026-06-27: distancia en metros entre dos puntos (lat/lon). Formula de Haversine.</summary>
    internal static double DistanciaMetros(decimal lat1, decimal lon1, decimal lat2, decimal lon2)
    {
        const double R = 6371000.0; // radio de la Tierra en metros
        double rad = Math.PI / 180.0;
        double dLat = (double)(lat2 - lat1) * rad;
        double dLon = (double)(lon2 - lon1) * rad;
        double a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
                 + Math.Cos((double)lat1 * rad) * Math.Cos((double)lat2 * rad)
                 * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        double c = 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
        return R * c;
    }

    /// <summary>2026-06-27: ¿este empleado está sujeto al bloqueo por GPS ahora mismo?
    /// Solo si el toggle maestro está ON, el empleado está en el piloto (ProbarGpsFichada)
    /// y hay ubicación del negocio cargada. Si no, GPS no bloquea nada.</summary>
    private static bool GpsAplica(HorasExtrasConfigFichada? cfg, HorasExtrasEmpleado emp)
        => cfg is not null && cfg.BloquearPorGps && emp.ProbarGpsFichada
           && cfg.NegocioLat.HasValue && cfg.NegocioLon.HasValue;

    /// <summary>2026-06-27: evalúa el bloqueo por GPS. Devuelve null si el empleado PUEDE fichar,
    /// o un mensaje de error si hay que rechazarlo (sin ubicación, o fuera del radio). Aplica
    /// una tolerancia según la precisión reportada por el GPS (tope 100 m) para no rechazar de
    /// más a quien sí está adentro pero con señal imprecisa.</summary>
    private static string? EvaluarBloqueoGps(HorasExtrasConfigFichada? cfg, HorasExtrasEmpleado emp,
        decimal? lat, decimal? lon, int? accuracy)
    {
        if (!GpsAplica(cfg, emp)) return null;
        if (!lat.HasValue || !lon.HasValue)
            return "Necesitamos tu ubicación para fichar. Activá el GPS del celular y dale permiso a la página.";
        double dist = DistanciaMetros(cfg!.NegocioLat!.Value, cfg.NegocioLon!.Value, lat.Value, lon.Value);
        double tolerancia = Math.Min(accuracy ?? 0, 100); // margen por imprecisión del GPS (tope 100 m)
        double radio = cfg.RadioMetros;
        if (dist - tolerancia > radio)
            return $"Estás lejos del negocio, no podés fichar desde acá. (A {Math.Round(dist)} m del local, máximo permitido {radio} m)";
        return null;
    }

    // ============================================================
    // ENDPOINTS ADMIN (con auth)
    // ============================================================

    public record AdminEmpleadoDto(int Id, string Nombre, string Token, bool IsActive,
        decimal TotalHoy, decimal TotalSemana, decimal TotalMes, DateTime? UltimaCargaAt, DateTime CreatedAt,
        string? UltimaHoraEntrada, string? UltimaHoraSalida,
        string? DniUltimos3, string Slug,
        // 2026-06-02: jornada configurable por dia de la semana + total semanal
        decimal HorasLunes, decimal HorasMartes, decimal HorasMiercoles, decimal HorasJueves,
        decimal HorasViernes, decimal HorasSabado, decimal HorasDomingo,
        decimal JornadaSemanal,
        // Acumulado real (horario marcado en los registros) vs esperado segun jornada
        decimal TrabajadoSemana, decimal EsperadoSemana, decimal DiferenciaSemana,
        decimal TrabajadoMes, decimal EsperadoMes, decimal DiferenciaMes,
        // 2026-06-03: flag para mostrar extras al empleado + ciclo de liquidacion personalizado
        bool MostrarExtrasAlEmpleado, int? CicloDiaInicio, int? CicloDiaFin,
        // Calculado: rango del ciclo actual + totales del ciclo
        DateTime CicloDesde, DateTime CicloHasta, string CicloLabel,
        decimal TrabajadoCiclo, decimal EsperadoCiclo, decimal DiferenciaCiclo,
        // 2026-06-03 v2: flags granulares de visibilidad
        bool MostrarCuadroCiclo, bool MostrarHorasTrabajadasDia,
        // 2026-06-03 v3: flag para probar el modo nuevo de fichada solo en este empleado
        bool ProbarModoNuevoFichada,
        // 2026-06-03 v4: flag para mostrar/ocultar este empleado en el kiosco /fichador
        bool MostrarEnFichador,
        // 2026-06-08: SoloInformativo — la pagina personal del empleado oculta el form de
        // marcar entrada/salida. Solo puede ver sus horas. Util para forzar fichaje por kiosko.
        bool SoloInformativo = false,
        // 2026-07-31: mostrar la pestaña "Mi legajo" (datos + recibos) en el celular del empleado.
        bool MostrarAreaPersonal = false);

    /// <summary>Lista de empleados con totales (hoy / semana / mes) y la última vez que cargaron.</summary>
    [HttpGet("admin/empleados")]
    [Authorize]
    public async Task<IActionResult> ListEmpleados()
    {
        var emps = await _db.HorasExtrasEmpleados.OrderBy(e => e.Nombre).ToListAsync();
        var hoy = FechaArgentinaHoy();
        var inicioSemana = hoy.AddDays(-6);
        var inicioMes = new DateTime(hoy.Year, hoy.Month, 1);

        var regs = await _db.HorasExtrasRegistros
            .Where(r => r.Fecha >= inicioMes)
            .ToListAsync();

        // 2026-06-12: feriados — usados para descontar dias del "esperado" en todos los calculos
        // de horas (semana / mes / ciclo). Traemos un rango amplio para cubrir ciclos personalizados
        // que arrancan en el mes anterior.
        var rangoFeriadosDesde = inicioMes.AddDays(-45);
        var feriados = await _db.HorasExtrasFeriados
            .Where(f => f.Fecha >= rangoFeriadosDesde && f.Fecha <= hoy.AddDays(60))
            .Select(f => f.Fecha.Date).ToListAsync();
        var feriadosSet = new HashSet<DateTime>(feriados);

        var ultimasCargas = await _db.HorasExtrasRegistros
            .GroupBy(r => r.EmpleadoId)
            .Select(g => new { EmpId = g.Key, Ult = g.Max(r => (DateTime?)(r.UpdatedAt ?? r.CreatedAt)) })
            .ToListAsync();
        var ultDic = ultimasCargas.ToDictionary(x => x.EmpId, x => x.Ult);

        // Para mostrar el horario en la card del empleado: traemos el registro MÁS RECIENTE
        // de cada empleado y guardamos sus HoraEntrada/HoraSalida.
        var ultRegPorEmp = await _db.HorasExtrasRegistros
            .GroupBy(r => r.EmpleadoId)
            .Select(g => g.OrderByDescending(r => r.UpdatedAt ?? r.CreatedAt).First())
            .ToListAsync();
        var ultRegDic = ultRegPorEmp.ToDictionary(r => r.EmpleadoId, r => r);

        var result = emps.Select(e => {
            ultRegDic.TryGetValue(e.Id, out var ultReg);
            // 2026-06-02: Calcular acumulados de horario marcado vs jornada esperada
            var regsDelEmp = regs.Where(r => r.EmpleadoId == e.Id).ToList();
            var regsSemana = regsDelEmp.Where(r => r.Fecha >= inicioSemana).ToList();
            var regsMes = regsDelEmp.ToList();
            decimal trabSemana = regsSemana.Sum(r => HorasTrabajadas(r));
            decimal trabMes = regsMes.Sum(r => HorasTrabajadas(r));
            // Esperado = sumar HorasParaDia para cada dia del rango (independiente de si cargo o no)
            decimal espSemana = 0m;
            for (var d = inicioSemana; d <= hoy; d = d.AddDays(1))
                if (!feriadosSet.Contains(d.Date)) espSemana += e.HorasParaDia(d.DayOfWeek);
            decimal espMes = 0m;
            for (var d = inicioMes; d <= hoy; d = d.AddDays(1))
                if (!feriadosSet.Contains(d.Date)) espMes += e.HorasParaDia(d.DayOfWeek);
            decimal jornadaSem = e.HorasLunes + e.HorasMartes + e.HorasMiercoles + e.HorasJueves
                               + e.HorasViernes + e.HorasSabado + e.HorasDomingo;
            // 2026-06-03: ciclo de liquidacion del empleado (puede ser personalizado o mes calendario).
            // Para el panel admin, mostramos totales del CICLO para que coincidan con lo que el empleado ve.
            var ciclo = e.CicloActual(hoy);
            // Necesitamos registros del ciclo, que puede arrancar mas atras que inicioMes (ej. ciclo 16/05→15/06).
            // En la query 'regs' arriba solo trajimos desde inicioMes, asi que para el ciclo recalculamos a partir
            // de regsDelEmp acotado por las fechas del ciclo. Si el ciclo arranca antes del 1ro del mes, las que
            // falten se filtraran con "false" (no estan en la lista) — el ciclo entonces puede subestimar el inicio.
            // Para ser exactos, la query principal arriba trae 'desde inicioMes'. Para ciclos personalizados que
            // arrancan en el mes anterior, traemos extra:
            decimal trabCiclo, espCiclo;
            if (ciclo.Desde < inicioMes)
            {
                // Caso ciclo personalizado que arranca el mes anterior. No esta cubierto por 'regs'.
                // Calculamos directamente con un sum scoped a ese empleado y rango (se hace fuera del Select por
                // perf — pero como pasa solo para empleados con ciclo personalizado, lo dejamos).
                var regsCiclo = _db.HorasExtrasRegistros
                    .Where(r => r.EmpleadoId == e.Id && r.Fecha >= ciclo.Desde && r.Fecha <= ciclo.Hasta)
                    .ToList();
                trabCiclo = regsCiclo.Sum(r => HorasTrabajadas(r));
            }
            else
            {
                trabCiclo = regsDelEmp.Where(r => r.Fecha >= ciclo.Desde && r.Fecha <= ciclo.Hasta).Sum(r => HorasTrabajadas(r));
            }
            espCiclo = 0m;
            var hastaCiclo = ciclo.Hasta < hoy ? ciclo.Hasta : hoy;  // no contar dias futuros del ciclo
            for (var d = ciclo.Desde; d <= hastaCiclo; d = d.AddDays(1))
                if (!feriadosSet.Contains(d.Date)) espCiclo += e.HorasParaDia(d.DayOfWeek);

            return new AdminEmpleadoDto(
                e.Id, e.Nombre, e.Token, e.IsActive,
                regs.Where(r => r.EmpleadoId == e.Id && r.Fecha == hoy).Sum(r => r.Cantidad),
                regs.Where(r => r.EmpleadoId == e.Id && r.Fecha >= inicioSemana).Sum(r => r.Cantidad),
                regs.Where(r => r.EmpleadoId == e.Id).Sum(r => r.Cantidad),
                ultDic.TryGetValue(e.Id, out var u) ? u : null,
                e.CreatedAt,
                FormatHora(ultReg?.HoraEntrada),
                FormatHora(ultReg?.HoraSalida),
                e.DniUltimos3,
                Slugify(e.Nombre),
                e.HorasLunes, e.HorasMartes, e.HorasMiercoles, e.HorasJueves,
                e.HorasViernes, e.HorasSabado, e.HorasDomingo,
                jornadaSem,
                trabSemana, espSemana, trabSemana - espSemana,
                trabMes, espMes, trabMes - espMes,
                e.MostrarExtrasAlEmpleado, e.CicloDiaInicio, e.CicloDiaFin,
                ciclo.Desde, ciclo.Hasta, ciclo.Label,
                trabCiclo, espCiclo, trabCiclo - espCiclo,
                e.MostrarCuadroCiclo, e.MostrarHorasTrabajadasDia,
                e.ProbarModoNuevoFichada,
                e.MostrarEnFichador,
                e.SoloInformativo,   // 2026-06-08
                e.MostrarAreaPersonal   // 2026-07-31
            );
        }).ToList();
        return Ok(result);
    }

    /// <summary>2026-06-02: calcula cuantas horas trabajo el empleado segun entrada/salida marcadas.
    /// Si falta alguna, devuelve 0. Si la salida es antes que la entrada (cruzo medianoche), suma 24.</summary>
    private static decimal HorasTrabajadas(HorasExtrasRegistro r)
    {
        // 2026-06-06: si no hay horario marcado pero hay carga manual (Cantidad > 0),
        // tratamos Cantidad como horas trabajadas del día. La "Carga manual" desde la UI
        // guarda en este campo cuando el empleado no fichó (ej: lunes que no fichó pero
        // el admin le pone 12.5h manualmente).
        if (!r.HoraEntrada.HasValue || !r.HoraSalida.HasValue) return r.Cantidad;
        var dur = r.HoraSalida.Value - r.HoraEntrada.Value;
        if (dur.TotalHours < 0) dur += TimeSpan.FromHours(24);
        return Math.Round((decimal)dur.TotalHours, 2, MidpointRounding.AwayFromZero);
    }

    /// <summary>2026-09-01: minutos trabajados EXACTOS (salida - entrada). Devuelve null si falta
    /// alguna de las dos puntas: con una sola (todavia trabajando, o se olvido de fichar la salida)
    /// no hay nada que calcular y la UI no muestra nada. A diferencia de HorasTrabajadas NO cae a
    /// r.Cantidad, asi que nunca muestra "0h" enganoso. Cruza medianoche = suma 24 hs.</summary>
    private static int? MinutosTrabajados(HorasExtrasRegistro r)
    {
        if (!r.HoraEntrada.HasValue || !r.HoraSalida.HasValue) return null;
        var dur = r.HoraSalida.Value - r.HoraEntrada.Value;
        if (dur.TotalMinutes < 0) dur += TimeSpan.FromHours(24);
        return (int)Math.Round(dur.TotalMinutes, MidpointRounding.AwayFromZero);
    }

    public class CreateEmpleadoRequest
    {
        public string Nombre { get; set; } = "";
        /// <summary>Últimos 3 dígitos del DNI — clave corta para el URL público.</summary>
        public string? DniUltimos3 { get; set; }
    }

    [HttpPost("admin/empleados")]
    [Authorize]
    public async Task<IActionResult> CreateEmpleado([FromBody] CreateEmpleadoRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Nombre)) return BadRequest(new { error = "Nombre obligatorio" });
        var dni3 = NormDni3(req.DniUltimos3);
        // Validar que el slug + clave no esté ya tomado por otro empleado activo.
        if (dni3 is not null)
        {
            var slugNuevo = Slugify(req.Nombre);
            var colision = await _db.HorasExtrasEmpleados
                .Where(e => e.IsActive && e.DniUltimos3 == dni3)
                .ToListAsync();
            if (colision.Any(e => Slugify(e.Nombre) == slugNuevo))
                return BadRequest(new { error = "Ya existe un empleado activo con ese nombre + DNI" });
        }
        var emp = new HorasExtrasEmpleado
        {
            Nombre = req.Nombre.Trim(),
            Token = Guid.NewGuid().ToString("N"),
            DniUltimos3 = dni3,
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        };
        _db.HorasExtrasEmpleados.Add(emp);
        await _db.SaveChangesAsync();
        return Ok(emp);
    }

    /// <summary>Normaliza los últimos 3 del DNI: trim, valida que sean 3 dígitos. Null o invalido → null.</summary>
    private static string? NormDni3(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim();
        if (s.Length != 3 || !s.All(char.IsDigit)) return null;
        return s;
    }

    public class UpdateEmpleadoRequest
    {
        public string? Nombre { get; set; }
        public bool? IsActive { get; set; }
        public string? DniUltimos3 { get; set; }
        public bool ClearDniUltimos3 { get; set; }
        /// <summary>Si true, regenera el token (legacy — ya no se usa en el URL).</summary>
        public bool RegenerarToken { get; set; }
        // 2026-06-02: jornada laboral por dia de la semana (opcional — si no se manda, no se toca)
        public decimal? HorasLunes { get; set; }
        public decimal? HorasMartes { get; set; }
        public decimal? HorasMiercoles { get; set; }
        public decimal? HorasJueves { get; set; }
        public decimal? HorasViernes { get; set; }
        public decimal? HorasSabado { get; set; }
        public decimal? HorasDomingo { get; set; }
        // 2026-06-03: flag para mostrar extras al empleado + ciclo de liquidacion
        public bool? MostrarExtrasAlEmpleado { get; set; }
        /// <summary>Si vienen ambos > 0 -> ciclo personalizado. Si vienen 0 o null -> mes calendario.
        /// Si solo viene ClearCiclo=true, se borran los dos (vuelve a mes calendario).</summary>
        public int? CicloDiaInicio { get; set; }
        public int? CicloDiaFin { get; set; }
        public bool ClearCiclo { get; set; }
        // 2026-06-03 v2: flags granulares de visibilidad
        public bool? MostrarCuadroCiclo { get; set; }
        public bool? MostrarHorasTrabajadasDia { get; set; }
        // 2026-06-03 v3: piloto - flag por empleado para probar el modo nuevo
        public bool? ProbarModoNuevoFichada { get; set; }
        // 2026-06-03 v4: mostrar este empleado en el kiosco /fichador
        public bool? MostrarEnFichador { get; set; }
        // 2026-06-08: si true, la pagina personal del empleado es solo informativa (no puede fichar)
        public bool? SoloInformativo { get; set; }
        // 2026-07-31: mostrar la pestaña "Mi legajo" (datos + recibos) en el celular del empleado
        public bool? MostrarAreaPersonal { get; set; }
    }

    [HttpPut("admin/empleados/{id:int}")]
    [Authorize]
    public async Task<IActionResult> UpdateEmpleado(int id, [FromBody] UpdateEmpleadoRequest req)
    {
        var emp = await _db.HorasExtrasEmpleados.FindAsync(id);
        if (emp is null) return NotFound();
        if (req.Nombre is not null)
        {
            if (string.IsNullOrWhiteSpace(req.Nombre)) return BadRequest(new { error = "Nombre no puede ser vacío" });
            emp.Nombre = req.Nombre.Trim();
        }
        if (req.IsActive.HasValue) emp.IsActive = req.IsActive.Value;
        if (req.DniUltimos3 is not null) emp.DniUltimos3 = NormDni3(req.DniUltimos3);
        else if (req.ClearDniUltimos3) emp.DniUltimos3 = null;
        if (req.RegenerarToken) emp.Token = Guid.NewGuid().ToString("N");
        // 2026-06-02: jornada por dia. Si vino el valor, lo aplico (clampeado 0-24).
        decimal Clamp(decimal v) => Math.Max(0m, Math.Min(24m, v));
        if (req.HorasLunes.HasValue) emp.HorasLunes = Clamp(req.HorasLunes.Value);
        if (req.HorasMartes.HasValue) emp.HorasMartes = Clamp(req.HorasMartes.Value);
        if (req.HorasMiercoles.HasValue) emp.HorasMiercoles = Clamp(req.HorasMiercoles.Value);
        if (req.HorasJueves.HasValue) emp.HorasJueves = Clamp(req.HorasJueves.Value);
        if (req.HorasViernes.HasValue) emp.HorasViernes = Clamp(req.HorasViernes.Value);
        if (req.HorasSabado.HasValue) emp.HorasSabado = Clamp(req.HorasSabado.Value);
        if (req.HorasDomingo.HasValue) emp.HorasDomingo = Clamp(req.HorasDomingo.Value);
        // 2026-06-03: flag mostrar extras + ciclo de liquidacion
        if (req.MostrarExtrasAlEmpleado.HasValue) emp.MostrarExtrasAlEmpleado = req.MostrarExtrasAlEmpleado.Value;
        // 2026-06-03 v2: flags granulares de visibilidad
        if (req.MostrarCuadroCiclo.HasValue) emp.MostrarCuadroCiclo = req.MostrarCuadroCiclo.Value;
        if (req.MostrarHorasTrabajadasDia.HasValue) emp.MostrarHorasTrabajadasDia = req.MostrarHorasTrabajadasDia.Value;
        if (req.ProbarModoNuevoFichada.HasValue) emp.ProbarModoNuevoFichada = req.ProbarModoNuevoFichada.Value;
        if (req.MostrarEnFichador.HasValue) emp.MostrarEnFichador = req.MostrarEnFichador.Value;
        if (req.SoloInformativo.HasValue) emp.SoloInformativo = req.SoloInformativo.Value;  // 2026-06-08
        if (req.MostrarAreaPersonal.HasValue) emp.MostrarAreaPersonal = req.MostrarAreaPersonal.Value;  // 2026-07-31
        if (req.ClearCiclo)
        {
            emp.CicloDiaInicio = null;
            emp.CicloDiaFin = null;
        }
        else
        {
            // Solo se actualizan si vienen los DOS valores (uno solo no tiene sentido).
            // Validamos que esten en 1-31.
            if (req.CicloDiaInicio.HasValue && req.CicloDiaFin.HasValue)
            {
                if (req.CicloDiaInicio.Value < 1 || req.CicloDiaInicio.Value > 31)
                    return BadRequest(new { error = "CicloDiaInicio debe estar entre 1 y 31" });
                if (req.CicloDiaFin.Value < 1 || req.CicloDiaFin.Value > 31)
                    return BadRequest(new { error = "CicloDiaFin debe estar entre 1 y 31" });
                emp.CicloDiaInicio = req.CicloDiaInicio.Value;
                emp.CicloDiaFin = req.CicloDiaFin.Value;
            }
        }
        emp.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return Ok(emp);
    }

    [HttpDelete("admin/empleados/{id:int}")]
    [Authorize]
    public async Task<IActionResult> DeleteEmpleado(int id)
    {
        var emp = await _db.HorasExtrasEmpleados.FindAsync(id);
        if (emp is null) return NotFound();
        _db.HorasExtrasEmpleados.Remove(emp);
        await _db.SaveChangesAsync();
        return Ok(new { ok = true });
    }

    public record AdminRegistroDto(int Id, int EmpleadoId, string EmpleadoNombre, DateTime Fecha,
        decimal Cantidad, string? Observaciones, string? HoraEntrada, string? HoraSalida,
        DateTime CreatedAt, DateTime? UpdatedAt,
        // 2026-06-02: calculado en backend para el reporte
        decimal HorasTrabajadas, decimal HorasEsperadas, decimal Diferencia, string DiaNombre,
        string? EntradaReal = null, string? SalidaReal = null, string? Aprobacion = null);

    /// <summary>Lista todos los registros, opcionalmente filtrando por rango y/o empleado.
    /// Por default devuelve los últimos 30 días. Si se filtra por empleado SIN pasar desde/hasta,
    /// usa el CICLO DE LIQUIDACION del empleado (2026-06-03), asi los totales del panel coinciden
    /// con lo que el empleado ve en su celular.</summary>
    // 21/10/2026: link del repartidor → Oficina → 🕐 Fichaje. Lo de la tarjeta "Equipo trabajando
    // ahora" del Dashboard, para cualquier día: quién entró, quién salió y quién no fichó. Solo mirar.
    // Entran TODOS los empleados activos (23/10: antes solo los del kiosco y quedaba afuera Alexis, que
    // ficha desde su celu); "sin fichar" solo si ese día le toca trabajar (horas del día > 0), si no
    // "no trabaja". "No ficha" (gris, al final): toda la semana en 0 o ninguna fichada en los 60 días
    // anteriores (Germán, Osmar, Nacho, Gabriel: trabajan pero no fichan).
    public record FichajeLinkItem(string Nombre, string Estado, string? Entrada, string? Salida, string? Trabajado);

    [AllowAnonymous]
    [HttpGet("repartidor/{token}/fichaje")]
    public async Task<IActionResult> FichajeParaRepartidor(string token, [FromQuery] DateTime? dia = null)
    {
        if (await Services.RepartidorOficina.ConPermisoAsync(_db, token, Services.RepartidorOficina.Fichaje) is null)
            return NotFound(new { error = "No tenés habilitado ver esto" });
        var hoy = FechaArgentinaHoy();
        var d = (dia ?? hoy).Date;
        var ahora = DateTime.UtcNow.AddHours(-3).TimeOfDay;
        var emps = await _db.HorasExtrasEmpleados.AsNoTracking()
            .Where(e => e.IsActive).ToListAsync();
        var empIds = emps.Select(e => e.Id).ToList();
        var regs = (await _db.HorasExtrasRegistros.AsNoTracking()
                .Where(r => r.Fecha == d && empIds.Contains(r.EmpleadoId)).ToListAsync())
            .GroupBy(r => r.EmpleadoId).ToDictionary(g => g.Key, g => g.First());
        var desde60 = d.AddDays(-60);
        var fichanSeguido = (await _db.HorasExtrasRegistros.AsNoTracking()
                .Where(r => empIds.Contains(r.EmpleadoId) && r.Fecha >= desde60 && r.Fecha < d && r.HoraEntrada != null)
                .Select(r => r.EmpleadoId).Distinct().ToListAsync())
            .ToHashSet();

        static string Dur(TimeSpan t) => t.TotalMinutes < 60 ? $"{t.Minutes} min" : $"{(int)t.TotalHours} h {t.Minutes} min";
        var items = emps.Select(e =>
        {
            regs.TryGetValue(e.Id, out var r);
            if (r?.HoraEntrada is TimeSpan ent)
            {
                if (r.HoraSalida is TimeSpan sal)
                    return new FichajeLinkItem(e.Nombre, "salio", FormatHora(ent), FormatHora(sal), sal > ent ? Dur(sal - ent) : null);
                if (d == hoy)
                    return new FichajeLinkItem(e.Nombre, "trabajando", FormatHora(ent), null, ahora > ent ? Dur(ahora - ent) : null);
                return new FichajeLinkItem(e.Nombre, "sin-salida", FormatHora(ent), null, null);
            }
            // Trabaja pero no ficha: no es "sin fichar" ni franco.
            var noFicha = Enum.GetValues<DayOfWeek>().All(dw => e.HorasParaDia(dw) <= 0) || !fichanSeguido.Contains(e.Id);
            return new FichajeLinkItem(e.Nombre,
                noFicha ? "no-ficha" : e.HorasParaDia(d.DayOfWeek) > 0 ? "sin-fichar" : "no-trabaja", null, null, null);
        })
        // Primero los que entraron (por hora de entrada), después los sin fichar y al final los que no fichan o no trabajan.
        .OrderBy(x => x.Estado switch { "no-ficha" => 3, "no-trabaja" => 2, "sin-fichar" => 1, _ => 0 })
        .ThenBy(x => x.Entrada ?? "")
        .ThenBy(x => x.Nombre)
        .ToList();
        return Ok(items);
    }

    [HttpGet("admin/registros")]
    [Authorize]
    public async Task<IActionResult> ListRegistros([FromQuery] DateTime? desde = null,
        [FromQuery] DateTime? hasta = null, [FromQuery] int? empleadoId = null)
    {
        var hoy = FechaArgentinaHoy();
        DateTime d, h;
        if (empleadoId.HasValue && !desde.HasValue && !hasta.HasValue)
        {
            // 2026-06-03: filtro por empleado sin rango -> usar SU ciclo
            var empCiclo = await _db.HorasExtrasEmpleados.FindAsync(empleadoId.Value);
            if (empCiclo is not null)
            {
                var ciclo = empCiclo.CicloActual(hoy);
                d = ciclo.Desde;
                h = ciclo.Hasta < hoy ? hoy : ciclo.Hasta; // no contar dias futuros del ciclo
            }
            else { d = hoy.AddDays(-30).Date; h = hoy.Date; }
        }
        else
        {
            d = (desde ?? hoy.AddDays(-30)).Date;
            h = (hasta ?? hoy).Date;
        }

        var q = _db.HorasExtrasRegistros.Include(r => r.Empleado).AsQueryable();
        q = q.Where(r => r.Fecha >= d && r.Fecha <= h);
        if (empleadoId.HasValue) q = q.Where(r => r.EmpleadoId == empleadoId.Value);
        var regs = await q.OrderByDescending(r => r.Fecha).ThenBy(r => r.Empleado!.Nombre).ToListAsync();
        var resueltos = await _db.HorasExtrasPendientes.AsNoTracking()
            .Where(p => p.Fecha >= d && p.Fecha <= h && (empleadoId == null || p.EmpleadoId == empleadoId)).OrderByDescending(p => p.Id).ToListAsync();
        string? ResueltoDe(HorasExtrasRegistro r) => resueltos.FirstOrDefault(p => p.EmpleadoId == r.EmpleadoId && p.Fecha == r.Fecha) is not { } p ? null
            : p.Estado == "PENDIENTE" ? $"por aprobar: {(p.Tipo == "SALIDA" ? "salida" : "entrada")} {FormatHora(p.Hora)}"
            : p.Estado is "APROBADA" or "CORREGIDA" ? $"{p.Estado.ToLowerInvariant()} por {p.ResueltoPor} el {p.ResueltoAt?.AddHours(-3):dd/MM HH:mm}" + (p.Estado == "CORREGIDA" ? $" (había puesto {FormatHora(p.Hora)})" : "")
            : null;
        string[] diasNom = { "Domingo", "Lunes", "Martes", "Miércoles", "Jueves", "Viernes", "Sábado" };
        var result = regs.Select(r => {
            decimal trab = HorasTrabajadas(r);
            decimal esp = r.Empleado is null ? 0m : r.Empleado.HorasParaDia(r.Fecha.DayOfWeek);
            return new AdminRegistroDto(r.Id, r.EmpleadoId, r.Empleado?.Nombre ?? "?",
                r.Fecha, r.Cantidad, r.Observaciones, FormatHora(r.HoraEntrada), FormatHora(r.HoraSalida),
                r.CreatedAt, r.UpdatedAt,
                trab, esp, trab - esp, diasNom[(int)r.Fecha.DayOfWeek],
                FormatHora(r.EntradaReal), FormatHora(r.SalidaReal), ResueltoDe(r));
        }).ToList();
        return Ok(result);
    }

    /// <summary>2026-06-17: descarga Excel con el mismo filtro de fechas + empleado.
    /// Columnas: Fecha, Día, Empleado, Entrada, Salida, Trabajadas, Esperadas, Diferencia, Observación.
    /// Al final una fila TOTALES con suma de trabajadas/esperadas/diferencia. Si hay empleado filtrado,
    /// el archivo se nombra con su nombre + rango.</summary>
    [HttpGet("admin/registros/excel")]
    [Authorize]
    public async Task<IActionResult> DescargarRegistrosExcel([FromQuery] DateTime? desde = null,
        [FromQuery] DateTime? hasta = null, [FromQuery] int? empleadoId = null)
    {
        var hoy = FechaArgentinaHoy();
        DateTime d, h;
        if (empleadoId.HasValue && !desde.HasValue && !hasta.HasValue)
        {
            var empCiclo = await _db.HorasExtrasEmpleados.FindAsync(empleadoId.Value);
            if (empCiclo is not null)
            {
                var ciclo = empCiclo.CicloActual(hoy);
                d = ciclo.Desde;
                h = ciclo.Hasta < hoy ? hoy : ciclo.Hasta;
            }
            else { d = hoy.AddDays(-30).Date; h = hoy.Date; }
        }
        else
        {
            d = (desde ?? hoy.AddDays(-30)).Date;
            h = (hasta ?? hoy).Date;
        }

        var q = _db.HorasExtrasRegistros.Include(r => r.Empleado).AsQueryable();
        q = q.Where(r => r.Fecha >= d && r.Fecha <= h);
        if (empleadoId.HasValue) q = q.Where(r => r.EmpleadoId == empleadoId.Value);
        var regs = await q.OrderBy(r => r.Fecha).ThenBy(r => r.Empleado!.Nombre).ToListAsync();

        string[] diasNom = { "Domingo", "Lunes", "Martes", "Miércoles", "Jueves", "Viernes", "Sábado" };
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Registros");

        // Encabezado del archivo
        ws.Cell(1, 1).Value = "Registros de horas extras";
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(1, 1).Style.Font.FontSize = 13;
        ws.Range(1, 1, 1, 9).Merge();
        ws.Cell(2, 1).Value = $"Período: {d:dd/MM/yyyy} → {h:dd/MM/yyyy}";
        ws.Range(2, 1, 2, 9).Merge();
        if (empleadoId.HasValue)
        {
            var empName = regs.FirstOrDefault()?.Empleado?.Nombre
                ?? (await _db.HorasExtrasEmpleados.FindAsync(empleadoId.Value))?.Nombre
                ?? "?";
            ws.Cell(3, 1).Value = $"Empleado: {empName}";
            ws.Cell(3, 1).Style.Font.Bold = true;
            ws.Range(3, 1, 3, 9).Merge();
        }

        int hdr = empleadoId.HasValue ? 5 : 4;
        string[] columnas = { "Fecha", "Día", "Empleado", "Entrada", "Salida", "Trabajadas", "Esperadas", "Diferencia", "Observación", "Fichó entrada (real)", "Fichó salida (real)" };
        for (int i = 0; i < columnas.Length; i++)
        {
            var c = ws.Cell(hdr, i + 1);
            c.Value = columnas[i];
            c.Style.Font.Bold = true;
            c.Style.Fill.BackgroundColor = XLColor.LightGray;
            c.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
        }

        decimal totalTrab = 0, totalEsp = 0, totalDif = 0;
        int fila = hdr + 1;
        foreach (var r in regs)
        {
            decimal trab = HorasTrabajadas(r);
            decimal esp = r.Empleado is null ? 0m : r.Empleado.HorasParaDia(r.Fecha.DayOfWeek);
            decimal dif = trab - esp;
            totalTrab += trab; totalEsp += esp; totalDif += dif;

            ws.Cell(fila, 1).Value = r.Fecha;
            ws.Cell(fila, 1).Style.NumberFormat.Format = "dd/MM/yyyy";
            ws.Cell(fila, 2).Value = diasNom[(int)r.Fecha.DayOfWeek];
            ws.Cell(fila, 3).Value = r.Empleado?.Nombre ?? "?";
            ws.Cell(fila, 4).Value = FormatHora(r.HoraEntrada) ?? "";
            ws.Cell(fila, 5).Value = FormatHora(r.HoraSalida) ?? "";
            ws.Cell(fila, 6).Value = trab;
            ws.Cell(fila, 7).Value = esp;
            ws.Cell(fila, 8).Value = dif;
            ws.Cell(fila, 9).Value = r.Observaciones ?? "";
            ws.Cell(fila, 10).Value = FormatHora(r.EntradaReal) ?? "";
            ws.Cell(fila, 11).Value = FormatHora(r.SalidaReal) ?? "";
            ws.Cell(fila, 6).Style.NumberFormat.Format = "0.##";
            ws.Cell(fila, 7).Style.NumberFormat.Format = "0.##";
            ws.Cell(fila, 8).Style.NumberFormat.Format = "0.##";
            if (dif > 0.05m) ws.Cell(fila, 8).Style.Font.FontColor = XLColor.Green;
            else if (dif < -0.05m) ws.Cell(fila, 8).Style.Font.FontColor = XLColor.Red;
            fila++;
        }

        // Totales
        ws.Cell(fila, 1).Value = "TOTALES";
        ws.Range(fila, 1, fila, 5).Merge();
        ws.Cell(fila, 1).Style.Font.Bold = true;
        ws.Cell(fila, 6).Value = totalTrab;
        ws.Cell(fila, 7).Value = totalEsp;
        ws.Cell(fila, 8).Value = totalDif;
        ws.Range(fila, 1, fila, 9).Style.Fill.BackgroundColor = XLColor.LightYellow;
        ws.Range(fila, 1, fila, 9).Style.Font.Bold = true;
        ws.Range(fila, 1, fila, 9).Style.Border.TopBorder = XLBorderStyleValues.Thin;
        ws.Cell(fila, 6).Style.NumberFormat.Format = "0.##";
        ws.Cell(fila, 7).Style.NumberFormat.Format = "0.##";
        ws.Cell(fila, 8).Style.NumberFormat.Format = "0.##";

        ws.Columns().AdjustToContents();

        using var stream = new MemoryStream();
        wb.SaveAs(stream);
        var bytes = stream.ToArray();
        var nombreEmp = empleadoId.HasValue
            ? (regs.FirstOrDefault()?.Empleado?.Nombre ?? "empleado")
            : "todos";
        var filename = $"horas-{nombreEmp}-{d:yyyyMMdd}-{h:yyyyMMdd}.xlsx";
        return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", filename);
    }

    [HttpDelete("admin/registros/{id:int}")]
    [Authorize]
    public async Task<IActionResult> DeleteRegistro(int id)
    {
        var r = await _db.HorasExtrasRegistros.FindAsync(id);
        if (r is null) return NotFound();
        _db.HorasExtrasRegistros.Remove(r);
        await _db.SaveChangesAsync();
        return Ok(new { ok = true });
    }

    /// <summary>2026-06-08: request para editar manualmente entrada/salida/observación.
    /// HoraEntrada y HoraSalida son strings "HH:mm" o null. Si HoraEntrada > HoraSalida,
    /// asumimos que la jornada cruzó medianoche (no validamos eso, solo guardamos).
    /// Cantidad se recalcula automáticamente desde el horario (hsEsperadas se calculan en GET).</summary>
    public class EditarRegistroRequest
    {
        public string? HoraEntrada { get; set; }
        public string? HoraSalida { get; set; }
        public string? Observaciones { get; set; }
        public decimal? Cantidad { get; set; }
    }

    [HttpPut("admin/registros/{id:int}")]
    [Authorize]
    public async Task<IActionResult> UpdateRegistro(int id, [FromBody] EditarRegistroRequest req)
    {
        var r = await _db.HorasExtrasRegistros.FindAsync(id);
        if (r is null) return NotFound();

        // Parsear horas (opcionales). Formato "HH:mm" o "HH:mm:ss".
        TimeSpan? parseHora(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            if (TimeSpan.TryParse(s, out var t)) return t;
            return null;
        }
        r.HoraEntrada = parseHora(req.HoraEntrada);
        r.HoraSalida = parseHora(req.HoraSalida);
        await CerrarResueltosAMano(r);

        // Si vinieron las dos, recalculamos Cantidad = horas trabajadas (puede cruzar medianoche)
        if (r.HoraEntrada.HasValue && r.HoraSalida.HasValue)
        {
            var diff = r.HoraSalida.Value - r.HoraEntrada.Value;
            if (diff.TotalMinutes < 0) diff = diff.Add(TimeSpan.FromHours(24));  // pasó medianoche
            r.Cantidad = (decimal)diff.TotalHours;
        }
        else if (req.Cantidad.HasValue)
        {
            r.Cantidad = req.Cantidad.Value;
        }

        // Observaciones (siempre se actualiza con lo que vino, aunque sea null)
        r.Observaciones = string.IsNullOrWhiteSpace(req.Observaciones) ? null : req.Observaciones.Trim();

        r.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return Ok(new { ok = true, cantidad = r.Cantidad });
    }

    public class CargarManualRequest
    {
        public int EmpleadoId { get; set; }
        // 2026-06-16: Fecha como string "yyyy-MM-dd" para evitar problemas de zona horaria.
        // Antes era DateTime y el server interpretaba el offset (-03:00) restando un dia.
        // Aceptamos tambien ISO 8601 con TZ por compatibilidad con clientes viejos cacheados.
        public string Fecha { get; set; } = "";
        public decimal Cantidad { get; set; }
        public string? Observaciones { get; set; }
        // 2026-07-24: opcional. Si el admin carga horario de entrada y salida ("HH:mm"),
        // la Cantidad se calcula sola desde la diferencia (igual que una fichada real).
        public string? HoraEntrada { get; set; }
        public string? HoraSalida { get; set; }
    }

    /// <summary>Endpoint admin para cargar un registro manualmente (sin pasar por horario).
    /// Pensado para acumulados o correcciones. UPSERT por (EmpleadoId, Fecha).</summary>
    [HttpPost("admin/registros/manual")]
    [Authorize]
    public async Task<IActionResult> CargarManual([FromBody] CargarManualRequest req)
    {
        if (req.EmpleadoId <= 0) return BadRequest(new { error = "Empleado obligatorio" });
        if (req.Cantidad < 0 || req.Cantidad > 999) return BadRequest(new { error = "Cantidad inválida (0–999)" });
        if (string.IsNullOrWhiteSpace(req.Fecha)) return BadRequest(new { error = "Fecha obligatoria" });

        // 2026-07-24: el admin puede marcar SOLO entrada, SOLO salida o AMBAS (o ninguna y usar
        // la cantidad de horas). Cada campo que venga vacío NO pisa lo que ya estaba cargado, así
        // se puede marcar la entrada ahora y completar la salida más tarde en otra carga.
        var horaEnt = ParseHora(req.HoraEntrada);
        var horaSal = ParseHora(req.HoraSalida);
        bool cargoHorario = horaEnt.HasValue || horaSal.HasValue;
        if (!cargoHorario && req.Cantidad <= 0)
            return BadRequest(new { error = "Cargá una hora (entrada y/o salida) o una cantidad de horas mayor a 0." });

        var emp = await _db.HorasExtrasEmpleados.FindAsync(req.EmpleadoId);
        if (emp is null) return NotFound(new { error = "Empleado no existe" });

        // Tomamos solo los primeros 10 chars (yyyy-MM-dd). Si vino con TZ tipo "2026-06-16T00:00:00-03:00",
        // descartamos la parte de hora+offset y NO convertimos zona horaria — la fecha es la que eligio
        // el admin en el picker, sin importar en que zona horaria este.
        var fechaIso = req.Fecha.Length >= 10 ? req.Fecha.Substring(0, 10) : req.Fecha;
        if (!DateTime.TryParseExact(fechaIso, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var fecha))
            return BadRequest(new { error = "Formato de fecha inválido (esperado: yyyy-MM-dd)" });
        var existente = await _db.HorasExtrasRegistros.FirstOrDefaultAsync(r => r.EmpleadoId == emp.Id && r.Fecha == fecha);
        if (existente is null)
        {
            existente = new HorasExtrasRegistro
            {
                EmpleadoId = emp.Id,
                Fecha = fecha,
                Cantidad = req.Cantidad,
                HoraEntrada = horaEnt,
                HoraSalida = horaSal,
                Observaciones = string.IsNullOrWhiteSpace(req.Observaciones) ? "Carga manual (admin)" : req.Observaciones.Trim(),
                CreatedAt = DateTime.UtcNow
            };
            _db.HorasExtrasRegistros.Add(existente);
        }
        else
        {
            // Solo pisamos el horario que realmente vino; si un campo quedó vacío, conservamos
            // lo que ya estaba (permite completar la salida sin borrar la entrada previa).
            if (horaEnt.HasValue) existente.HoraEntrada = horaEnt;
            if (horaSal.HasValue) existente.HoraSalida = horaSal;
            // Carga por cantidad pura (sin horario): actualizamos la cantidad directo.
            if (!cargoHorario) existente.Cantidad = req.Cantidad;
            if (!string.IsNullOrWhiteSpace(req.Observaciones)) existente.Observaciones = req.Observaciones.Trim();
            existente.UpdatedAt = DateTime.UtcNow;
        }

        // Si el registro quedó con entrada Y salida, la cantidad de horas se calcula sola
        // desde la diferencia (contempla cruce de medianoche). Si falta una, se deja como está.
        if (existente.HoraEntrada.HasValue && existente.HoraSalida.HasValue)
        {
            var diff = existente.HoraSalida.Value - existente.HoraEntrada.Value;
            if (diff.TotalMinutes < 0) diff = diff.Add(TimeSpan.FromHours(24)); // pasó medianoche
            existente.Cantidad = (decimal)diff.TotalHours;
        }

        if (cargoHorario) await CerrarResueltosAMano(existente);
        await _db.SaveChangesAsync();
        return Ok(new { ok = true });
    }

    /// <summary>23/12/2026: si se cargó la hora a mano, lo que esperaba aprobación de ese día queda reemplazado.</summary>
    private async Task CerrarResueltosAMano(HorasExtrasRegistro r)
    {
        var quien = Request.Headers["X-Operator-Name"].FirstOrDefault() is { Length: > 0 } op ? op.Trim() : User.Identity?.Name;
        if (r.HoraSalida.HasValue) await Services.FichajeReglas.CerrarPendientesAsync(_db, r.EmpleadoId, r.Fecha, quien, "SALIDA");
        if (r.HoraEntrada.HasValue) await Services.FichajeReglas.CerrarPendientesAsync(_db, r.EmpleadoId, r.Fecha, quien, "ENTRADA");
    }

    // ============================================================
    // Helpers
    // ============================================================

    /// <summary>Fecha "hoy" en horario Argentina (UTC-3).</summary>
    private static DateTime FechaArgentinaHoy()
    {
        return DateTime.UtcNow.AddHours(-3).Date;
    }

    // ============================================================
    // 2026-06-03: Endpoints de configuracion del modo nuevo de fichada
    // ============================================================

    public record ConfigFichadaDto(bool ActivarModoNuevo, string? Wifi1Ip, string? Wifi1Label,
        string? Wifi2Ip, string? Wifi2Label, bool RequiereHuella, bool LoguearGps,
        // 2026-06-27: bloqueo por GPS (geocerca)
        bool BloquearPorGps, decimal? NegocioLat, decimal? NegocioLon, int RadioMetros,
        DateTime? UpdatedAt, string? UpdatedBy);

    [HttpGet("admin/config-fichada")]
    [Authorize]
    public async Task<IActionResult> GetConfigFichada()
    {
        var cfg = await _db.HorasExtrasConfigFichadas.FindAsync(1);
        if (cfg is null)
        {
            cfg = new HorasExtrasConfigFichada { Id = 1 };
            _db.HorasExtrasConfigFichadas.Add(cfg);
            await _db.SaveChangesAsync();
        }
        return Ok(new ConfigFichadaDto(cfg.ActivarModoNuevo, cfg.Wifi1Ip, cfg.Wifi1Label,
            cfg.Wifi2Ip, cfg.Wifi2Label, cfg.RequiereHuella, cfg.LoguearGps,
            cfg.BloquearPorGps, cfg.NegocioLat, cfg.NegocioLon, cfg.RadioMetros,
            cfg.UpdatedAt, cfg.UpdatedBy));
    }

    public class UpdateConfigFichadaRequest
    {
        public bool? ActivarModoNuevo { get; set; }
        public string? Wifi1Ip { get; set; }
        public string? Wifi1Label { get; set; }
        public string? Wifi2Ip { get; set; }
        public string? Wifi2Label { get; set; }
        public bool? RequiereHuella { get; set; }
        public bool? LoguearGps { get; set; }
        // 2026-06-27: bloqueo por GPS
        public bool? BloquearPorGps { get; set; }
        public decimal? NegocioLat { get; set; }
        public decimal? NegocioLon { get; set; }
        public int? RadioMetros { get; set; }
        public string? UpdatedBy { get; set; }
    }

    [HttpPut("admin/config-fichada")]
    [Authorize]
    public async Task<IActionResult> UpdateConfigFichada([FromBody] UpdateConfigFichadaRequest req)
    {
        var cfg = await _db.HorasExtrasConfigFichadas.FindAsync(1);
        if (cfg is null) { cfg = new HorasExtrasConfigFichada { Id = 1 }; _db.HorasExtrasConfigFichadas.Add(cfg); }

        if (req.Wifi1Ip is not null) cfg.Wifi1Ip = string.IsNullOrWhiteSpace(req.Wifi1Ip) ? null : req.Wifi1Ip.Trim();
        if (req.Wifi1Label is not null) cfg.Wifi1Label = string.IsNullOrWhiteSpace(req.Wifi1Label) ? null : req.Wifi1Label.Trim();
        if (req.Wifi2Ip is not null) cfg.Wifi2Ip = string.IsNullOrWhiteSpace(req.Wifi2Ip) ? null : req.Wifi2Ip.Trim();
        if (req.Wifi2Label is not null) cfg.Wifi2Label = string.IsNullOrWhiteSpace(req.Wifi2Label) ? null : req.Wifi2Label.Trim();
        if (req.RequiereHuella.HasValue) cfg.RequiereHuella = req.RequiereHuella.Value;
        if (req.LoguearGps.HasValue) cfg.LoguearGps = req.LoguearGps.Value;

        // 2026-06-27: ubicacion del negocio + radio (geocerca). Lat/Lon llegan juntos al capturar.
        if (req.NegocioLat.HasValue) cfg.NegocioLat = req.NegocioLat.Value;
        if (req.NegocioLon.HasValue) cfg.NegocioLon = req.NegocioLon.Value;
        if (req.RadioMetros.HasValue) cfg.RadioMetros = Math.Max(20, Math.Min(5000, req.RadioMetros.Value));

        // VALIDACION: no se puede activar el modo nuevo si no hay al menos UNA IP configurada.
        // Asi evitamos que se prenda sin querer y bloquee a todos.
        if (req.ActivarModoNuevo == true)
        {
            if (string.IsNullOrWhiteSpace(cfg.Wifi1Ip) && string.IsNullOrWhiteSpace(cfg.Wifi2Ip))
                return BadRequest(new { error = "No podés activar el modo nuevo sin al menos una IP de WiFi configurada. Capturá la IP del WiFi del negocio primero." });
            cfg.ActivarModoNuevo = true;
        }
        else if (req.ActivarModoNuevo == false)
        {
            cfg.ActivarModoNuevo = false;
        }

        // 2026-06-27: no se puede activar el bloqueo por GPS sin la ubicacion del negocio capturada.
        if (req.BloquearPorGps == true)
        {
            if (!cfg.NegocioLat.HasValue || !cfg.NegocioLon.HasValue)
                return BadRequest(new { error = "No podés activar el bloqueo por GPS sin capturar primero la ubicación del negocio. Parate en el local y tocá 'Capturar ubicación del negocio'." });
            cfg.BloquearPorGps = true;
        }
        else if (req.BloquearPorGps == false)
        {
            cfg.BloquearPorGps = false;
        }

        cfg.UpdatedAt = DateTime.UtcNow;
        cfg.UpdatedBy = req.UpdatedBy?.Trim();
        await _db.SaveChangesAsync();
        return Ok(new ConfigFichadaDto(cfg.ActivarModoNuevo, cfg.Wifi1Ip, cfg.Wifi1Label,
            cfg.Wifi2Ip, cfg.Wifi2Label, cfg.RequiereHuella, cfg.LoguearGps,
            cfg.BloquearPorGps, cfg.NegocioLat, cfg.NegocioLon, cfg.RadioMetros,
            cfg.UpdatedAt, cfg.UpdatedBy));
    }

    // ─── 2026-06-27: piloto de fichada por empleado (WiFi + GPS) — TODO en la pantalla de config ───
    // Unifica lo que antes estaba partido: el flag WiFi vivía en la pantalla de Empleados y el de GPS acá.
    public record EmpleadoPilotoDto(int Id, string Nombre, bool ProbarWifi, bool ProbarGps, bool Kiosco, bool SoloInfo, bool KioscoPersonal);

    /// <summary>Lista de empleados activos con TODAS sus opciones de fichada (WiFi, GPS, aparece en
    /// kiosco, solo informativo, kiosco personal). Fuente única para configurar el fichaje.</summary>
    [HttpGet("admin/config-fichada/empleados-piloto")]
    [Authorize]
    public async Task<IActionResult> GetEmpleadosPiloto()
    {
        var emps = await _db.HorasExtrasEmpleados
            .Where(e => e.IsActive)
            .OrderBy(e => e.Nombre)
            .Select(e => new EmpleadoPilotoDto(e.Id, e.Nombre, e.ProbarModoNuevoFichada, e.ProbarGpsFichada, e.MostrarEnFichador, e.SoloInformativo, e.KioscoPersonal))
            .ToListAsync();
        return Ok(emps);
    }

    /// <summary>Setea uno o varios flags de fichada del empleado. Manda solo el que cambió (el resto va null).</summary>
    public class SetEmpleadoPilotoRequest
    {
        public bool? Wifi { get; set; }
        public bool? Gps { get; set; }
        public bool? Kiosco { get; set; }
        public bool? SoloInfo { get; set; }
        public bool? KioscoPersonal { get; set; }
    }

    [HttpPut("admin/config-fichada/empleados-piloto/{id:int}")]
    [Authorize]
    public async Task<IActionResult> SetEmpleadoPiloto(int id, [FromBody] SetEmpleadoPilotoRequest req)
    {
        var emp = await _db.HorasExtrasEmpleados.FindAsync(id);
        if (emp is null) return NotFound();
        if (req.Wifi.HasValue) emp.ProbarModoNuevoFichada = req.Wifi.Value;
        if (req.Gps.HasValue) emp.ProbarGpsFichada = req.Gps.Value;
        if (req.Kiosco.HasValue) emp.MostrarEnFichador = req.Kiosco.Value;
        if (req.SoloInfo.HasValue) emp.SoloInformativo = req.SoloInfo.Value;
        if (req.KioscoPersonal.HasValue) emp.KioscoPersonal = req.KioscoPersonal.Value;
        await _db.SaveChangesAsync();
        return Ok(new EmpleadoPilotoDto(emp.Id, emp.Nombre, emp.ProbarModoNuevoFichada, emp.ProbarGpsFichada, emp.MostrarEnFichador, emp.SoloInformativo, emp.KioscoPersonal));
    }

    /// <summary>Devuelve la IP publica del admin que esta llamando este endpoint. Sirve para
    /// que el admin (conectado al WiFi del negocio) capture la IP autorizada con un click.</summary>
    [HttpGet("admin/config-fichada/mi-ip")]
    [Authorize]
    public IActionResult MiIpActual()
    {
        return Ok(new { ip = ResolverIpCliente() });
    }

    // ============================================================
    // 2026-06-03: Endpoints del KIOSCO de fichada (/fichador)
    // El kiosco es una pantalla PUBLICA (sin login) pensada para correr en un celular
    // o tablet pegada a la pared del negocio. Los empleados tocan su nombre + PIN
    // (futuro: huella) para fichar. Misma logica de validacion de IP/GPS que el link individual.
    // ============================================================

    // 2026-06-03: el kiosco YA NO expone horarios (privacidad).
    // Solo color/estado: rojo (sin fichar), verde (trabajando), azul (salio).
    // Hora exacta solo se ve desde el admin /horas-extras.
    public record FichadorEmpleadoDto(int Id, string Nombre, string Slug,
        string Estado /* "sin-fichar" | "trabajando" | "salio" */,
        bool TieneHuella, bool FicharRemoto = false);

    /// <summary>Lista de empleados activos para mostrar en la pantalla del kiosco. Sin auth porque
    /// el kiosco no tiene sesion. Devuelve nombre, slug y estado de hoy (sin horas exactas).</summary>
    [HttpGet("fichador/empleados")]
    [AllowAnonymous]
    public async Task<IActionResult> FichadorEmpleados()
    {
        var hoyPend = FechaArgentinaHoy();
        var entradasPend = (await _db.HorasExtrasPendientes.Where(p => p.Fecha == hoyPend && p.Tipo == "ENTRADA" && p.Estado == "PENDIENTE")
            .Select(p => p.EmpleadoId).ToListAsync()).ToHashSet();
        var hoy = FechaArgentinaHoy();
        // 2026-06-03 v4: solo empleados con MostrarEnFichador=true (el admin elige cuales)
        var emps = await _db.HorasExtrasEmpleados.Where(e => e.IsActive && e.MostrarEnFichador).OrderBy(e => e.Nombre).ToListAsync();
        var regsHoy = await _db.HorasExtrasRegistros.Where(r => r.Fecha == hoy).ToListAsync();
        var regDic = regsHoy.ToDictionary(r => r.EmpleadoId);
        // Set de empleadoIds con al menos una huella registrada
        var conHuella = await _db.HorasExtrasWebAuthnCredentials.Select(c => c.EmpleadoId).Distinct().ToListAsync();
        var conHuellaSet = conHuella.ToHashSet();

        var result = emps.Select(e =>
        {
            regDic.TryGetValue(e.Id, out var r);
            string estado;
            if (r is null || !r.HoraEntrada.HasValue) estado = entradasPend.Contains(e.Id) ? "trabajando" : "sin-fichar";
            else if (r.HoraSalida.HasValue) estado = "salio";
            else estado = "trabajando";
            return new FichadorEmpleadoDto(e.Id, e.Nombre, Slugify(e.Nombre), estado, conHuellaSet.Contains(e.Id), e.FicharRemoto);
        }).ToList();
        return Ok(result);
    }

    public class FichadorMarcarRequest
    {
        public int EmpleadoId { get; set; }
        public string Pin { get; set; } = "";
        // 2026-06-03: GPS opcional (se guarda en HorasExtras_FichadaMeta para auditoria)
        public decimal? GpsLat { get; set; }
        public decimal? GpsLon { get; set; }
        public int? GpsAccuracy { get; set; }
    }

    public record FichadorMarcarResult(bool Ok, string? Mensaje, string? Tipo, string? Hora, string? NombreEmpleado,
        string? RepartidorToken = null, List<Api.Services.Me1AvisosService.Me1PendienteDto>? Me1Pendientes = null,
        // 23/12/2026: lo que hay que contestar después de fichar. Ticket = prueba (15 min) de que ya se identificó.
        string? Ticket = null, SalidaFaltanteDto? SalidaFaltante = null, string? LlegoAntesDe = null);
    public record SalidaFaltanteDto(DateTime Fecha, string HoraEntrada);

    /// <summary>23/12/2026: marca entrada o salida AHORA (la usan PIN y huella). Guarda la hora real y la que cuenta.
    /// Si repite dentro de los 2 minutos (doble toque, o reintento porque se perdió la respuesta) devuelve lo ya
    /// fichado en vez de marcar la salida por error.</summary>
    private async Task<IActionResult> MarcarAhoraAsync(HorasExtrasEmpleado emp, bool modoNuevoActivo, bool gpsAplica,
        string? ip, bool ipAutorizada, decimal? lat, decimal? lon, int? acc, bool huella)
    {
        var hoy = FechaArgentinaHoy();
        var ahora = DateTime.UtcNow.AddHours(-3); // ART
        var hora = new TimeSpan(ahora.Hour, ahora.Minute, 0);
        var reg = await _db.HorasExtrasRegistros.FirstOrDefaultAsync(r => r.EmpleadoId == emp.Id && r.Fecha == hoy);
        var entradaPend = await _db.HorasExtrasPendientes.AnyAsync(p => p.EmpleadoId == emp.Id && p.Fecha == hoy && p.Tipo == "ENTRADA" && p.Estado == "PENDIENTE");

        static bool Recien(TimeSpan? t, TimeSpan h) => t is { } v && h >= v && (h - v).TotalMinutes <= 2;
        string tipo;
        var repetida = false;
        if (reg?.SalidaReal is not null && reg.HoraSalida is not null && Recien(reg.SalidaReal, hora)) { tipo = "SALIDA"; hora = reg.SalidaReal.Value; repetida = true; }
        else if (reg is not null && reg.HoraSalida is null && Recien(reg.EntradaReal, hora)) { tipo = "ENTRADA"; hora = reg.EntradaReal!.Value; repetida = true; }
        else
        {
            if (reg is null)
            {
                reg = new HorasExtrasRegistro { EmpleadoId = emp.Id, Fecha = hoy, Cantidad = 0m, CreatedAt = DateTime.UtcNow };
                _db.HorasExtrasRegistros.Add(reg);
            }
            else reg.UpdatedAt = DateTime.UtcNow;

            if (!reg.HoraEntrada.HasValue && !entradaPend) { Services.FichajeReglas.PonerEntrada(reg, emp, hora); tipo = "ENTRADA"; }
            // Si ya tenía salida la pisamos: se fue, volvió y se va de nuevo.
            else
            {
                Services.FichajeReglas.PonerSalida(reg, emp, hora); tipo = "SALIDA";
                await Services.FichajeReglas.CerrarPendientesAsync(_db, emp.Id, hoy, "fichó en el depósito", "SALIDA");
            }
            await _db.SaveChangesAsync();

            if (modoNuevoActivo || gpsAplica)
            {
                _db.HorasExtrasFichadaMetas.Add(new HorasExtrasFichadaMeta
                {
                    RegistroId = reg.Id, Tipo = tipo, Ip = ip, IpAutorizada = ipAutorizada,
                    Lat = lat, Lon = lon, GpsAccuracyMeters = acc, HuellaVerificada = huella, UsoFallbackPin = !huella
                });
                await _db.SaveChangesAsync();
            }
        }

        var horaTxt = Services.FichajeReglas.Hhmm(hora);
        if (!repetida) await AvisarFichadaTelegramAsync(emp, tipo, horaTxt);
        var res = new FichadorMarcarResult(true, tipo == "ENTRADA" ? $"¡Buen día {emp.Nombre}!" : $"¡Hasta luego {emp.Nombre}!", tipo, horaTxt, emp.Nombre);

        var falta = await Services.FichajeReglas.SalidaFaltanteAsync(_db, emp.Id, hoy);
        string? antesDe = null;
        if (tipo == "ENTRADA" && Services.FichajeReglas.Entrada(emp, hoy, hora).Preguntar
            && !await _db.HorasExtrasPendientes.AnyAsync(p => p.EmpleadoId == emp.Id && p.Fecha == hoy && p.Tipo == "ENTRADA_ANTES"))
            antesDe = Services.FichajeReglas.Hhmm(Services.FichajeReglas.EntradaFija(emp, hoy)!.Value);
        if (falta is not null || antesDe is not null)
        {
            var ticket = Guid.NewGuid().ToString("N");
            _cache.Set($"fichaje:ticket:{ticket}", emp.Id, TimeSpan.FromMinutes(15));
            res = res with { Ticket = ticket, LlegoAntesDe = antesDe,
                SalidaFaltante = falta is null ? null : new SalidaFaltanteDto(falta.Fecha, Services.FichajeReglas.Hhmm(falta.EntradaReal ?? falta.HoraEntrada!.Value)) };
        }
        return Ok(await ConMe1PendientesAsync(res, emp, tipo));
    }

    /// <summary>2026-11-18: al fichar la SALIDA, si el empleado es repartidor (mismo NomEmpleadoId) y tiene
    /// envíos ME1 sin marcar, se los devolvemos para que el kiosco le muestre "Antes de irte…". Va el token
    /// de su /mis-pedidos para que pueda marcarlos ahí mismo (ya se identificó con PIN o huella).</summary>
    private async Task<FichadorMarcarResult> ConMe1PendientesAsync(FichadorMarcarResult res, HorasExtrasEmpleado emp, string tipo)
    {
        if (tipo != "SALIDA" || emp.NomEmpleadoId is null) return res;
        try
        {
            var rep = await _db.CafeRepartidores.AsNoTracking()
                .FirstOrDefaultAsync(r => r.IsActive && r.NomEmpleadoId == emp.NomEmpleadoId && r.PublicToken != null);
            if (rep is null) return res;
            var avisos = HttpContext.RequestServices.GetRequiredService<Api.Services.Me1AvisosService>();
            var pend = await avisos.PendientesDeRepartidorAsync(rep.Id);
            if (pend.Count == 0) return res;
            return res with { RepartidorToken = rep.PublicToken, Me1Pendientes = pend };
        }
        catch { return res; }   // nunca frenar la fichada por esto
    }

    /// <summary>Marca entrada o salida desde el kiosco. Detecta automaticamente cual segun
    /// si ya hay entrada cargada hoy. Valida PIN (3 ultimos del DNI). Respeta config de WiFi
    /// si el modo nuevo esta activo.</summary>
    [HttpPost("fichador/marcar")]
    [AllowAnonymous]
    public async Task<IActionResult> FichadorMarcar([FromBody] FichadorMarcarRequest req)
    {
        var emp = await _db.HorasExtrasEmpleados.FirstOrDefaultAsync(e => e.Id == req.EmpleadoId && e.IsActive);
        if (emp is null) return Ok(new FichadorMarcarResult(false, "Empleado no encontrado", null, null, null));
        if (string.IsNullOrEmpty(req.Pin) || req.Pin.Trim() != (emp.DniUltimos3 ?? ""))
            return Ok(new FichadorMarcarResult(false, "PIN incorrecto", null, null, emp.Nombre));

        // Validacion WiFi (mismo flujo que el endpoint del link individual)
        var cfg = await _db.HorasExtrasConfigFichadas.FindAsync(1);
        bool globalActivo = cfg?.ActivarModoNuevo ?? false;
        bool flagEmpleado = emp.ProbarModoNuevoFichada;
        bool modoNuevoActivo = globalActivo || flagEmpleado;
        string? ipCliente = ResolverIpCliente();
        bool ipAutorizada = false;
        if (modoNuevoActivo)
        {
            var ipsPermitidas = new[] { cfg?.Wifi1Ip, cfg?.Wifi2Ip }
                .Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim()).ToList();
            ipAutorizada = !string.IsNullOrEmpty(ipCliente) && ipsPermitidas.Any(p => IpCoincide(p, ipCliente));
            if (ipsPermitidas.Count > 0 && !ipAutorizada)
                return Ok(new FichadorMarcarResult(false,
                    $"Tenés que estar conectado al WiFi del negocio para fichar. (IP: {ipCliente ?? "?"})",
                    null, null, emp.Nombre));
        }

        // 2026-06-27: bloqueo por GPS (geocerca) — independiente del WiFi.
        bool gpsAplica = GpsAplica(cfg, emp);
        var gpsRechazo = EvaluarBloqueoGps(cfg, emp, req.GpsLat, req.GpsLon, req.GpsAccuracy);
        if (gpsRechazo is not null)
            return Ok(new FichadorMarcarResult(false, gpsRechazo, null, null, emp.Nombre));

        return await MarcarAhoraAsync(emp, modoNuevoActivo, gpsAplica, ipCliente, ipAutorizada,
            req.GpsLat, req.GpsLon, req.GpsAccuracy, huella: false);
    }

    // ============================================================
    // 2026-06-03: WebAuthn (huella biometrica) para el fichador
    // ============================================================
    // Flujo:
    // 1) Registro:  begin → browser muestra prompt huella → complete → guardamos credencial.
    //    Requiere PIN + empleadoId para asociar la huella al empleado correcto.
    // 2) Login:     begin (sin user) → browser pregunta cual huella → complete → identificamos
    //    empleado por la credencial y marcamos entrada/salida automaticamente.

    public class HuellaRegistroBeginRequest
    {
        public int EmpleadoId { get; set; }
        public string Pin { get; set; } = "";
        public string? DeviceName { get; set; }
    }

    public record HuellaRegistroBeginResult(bool Ok, string? Mensaje, CredentialCreateOptions? Options, string? SessionId);

    [HttpPost("fichador/huella/registro/begin")]
    [AllowAnonymous]
    public async Task<IActionResult> HuellaRegistroBegin([FromBody] HuellaRegistroBeginRequest req)
    {
        var emp = await _db.HorasExtrasEmpleados.FirstOrDefaultAsync(e => e.Id == req.EmpleadoId && e.IsActive);
        if (emp is null) return Ok(new HuellaRegistroBeginResult(false, "Empleado no encontrado", null, null));
        if (string.IsNullOrEmpty(req.Pin) || req.Pin.Trim() != (emp.DniUltimos3 ?? ""))
            return Ok(new HuellaRegistroBeginResult(false, "PIN incorrecto. No se puede registrar huella sin validar identidad.", null, null));

        // UserHandle determinista por empleado (UTF8 del Id). Asi el browser sabe que es el mismo "user"
        // si se intenta registrar de nuevo y puede pisar credenciales viejas si se quiere.
        var userHandle = System.Text.Encoding.UTF8.GetBytes($"emp-{emp.Id}");
        var user = new Fido2User
        {
            Id = userHandle,
            Name = $"empleado-{emp.Id}",
            DisplayName = emp.Nombre
        };

        // Credenciales que ya tenemos para este empleado (para que el browser no las re-registre).
        var existentes = await _db.HorasExtrasWebAuthnCredentials.Where(c => c.EmpleadoId == emp.Id).ToListAsync();
        var excludeList = existentes.Select(c => new PublicKeyCredentialDescriptor(Convert.FromBase64String(c.CredentialId))).ToList();

        var authSelection = new AuthenticatorSelection
        {
            UserVerification = UserVerificationRequirement.Required, // exige huella o PIN del dispositivo
            AuthenticatorAttachment = AuthenticatorAttachment.Platform // huella del celu, no llavero externo
        };

        var options = _fido2.RequestNewCredential(user, excludeList, authSelection, AttestationConveyancePreference.None);

        // Guardamos las options en cache (ID = guid corto) para validar en el complete.
        var sessionId = Guid.NewGuid().ToString("N").Substring(0, 16);
        _cache.Set($"webauthn:reg:{sessionId}", options.ToJson(), TimeSpan.FromMinutes(5));
        _cache.Set($"webauthn:reg:{sessionId}:empId", emp.Id, TimeSpan.FromMinutes(5));
        _cache.Set($"webauthn:reg:{sessionId}:device", req.DeviceName ?? "Dispositivo sin nombre", TimeSpan.FromMinutes(5));

        return Ok(new HuellaRegistroBeginResult(true, null, options, sessionId));
    }

    public class HuellaRegistroCompleteRequest
    {
        public string SessionId { get; set; } = "";
        public AuthenticatorAttestationRawResponse AttestationResponse { get; set; } = null!;
    }

    public record HuellaRegistroCompleteResult(bool Ok, string? Mensaje, string? DeviceName);

    [HttpPost("fichador/huella/registro/complete")]
    [AllowAnonymous]
    public async Task<IActionResult> HuellaRegistroComplete([FromBody] HuellaRegistroCompleteRequest req)
    {
        if (!_cache.TryGetValue<string>($"webauthn:reg:{req.SessionId}", out var optionsJson) || optionsJson is null)
            return Ok(new HuellaRegistroCompleteResult(false, "Sesion expirada. Volve a intentar.", null));
        if (!_cache.TryGetValue<int>($"webauthn:reg:{req.SessionId}:empId", out var empId))
            return Ok(new HuellaRegistroCompleteResult(false, "Sesion expirada (sin empleado).", null));
        var deviceName = _cache.Get<string>($"webauthn:reg:{req.SessionId}:device") ?? "Dispositivo";

        var options = CredentialCreateOptions.FromJson(optionsJson);

        // Callback: chequear que el CredentialId no este ya registrado.
        IsCredentialIdUniqueToUserAsyncDelegate callback = async (args, ct) =>
        {
            var b64 = Convert.ToBase64String(args.CredentialId);
            return !await _db.HorasExtrasWebAuthnCredentials.AnyAsync(c => c.CredentialId == b64, ct);
        };

        try
        {
            var success = await _fido2.MakeNewCredentialAsync(req.AttestationResponse, options, callback);
            if (success.Result is null)
                return Ok(new HuellaRegistroCompleteResult(false, "No se pudo registrar la huella.", null));

            var cred = new HorasExtrasWebAuthnCredential
            {
                EmpleadoId = empId,
                CredentialId = Convert.ToBase64String(success.Result.CredentialId),
                PublicKey = Convert.ToBase64String(success.Result.PublicKey),
                UserHandle = Convert.ToBase64String(success.Result.User.Id),
                AaGuid = success.Result.Aaguid.ToString(),
                SignatureCounter = success.Result.Counter,
                DeviceName = deviceName,
                CreatedAt = DateTime.UtcNow
            };
            _db.HorasExtrasWebAuthnCredentials.Add(cred);
            await _db.SaveChangesAsync();

            // Limpio cache
            _cache.Remove($"webauthn:reg:{req.SessionId}");
            _cache.Remove($"webauthn:reg:{req.SessionId}:empId");
            _cache.Remove($"webauthn:reg:{req.SessionId}:device");

            return Ok(new HuellaRegistroCompleteResult(true, "Huella registrada!", deviceName));
        }
        catch (Fido2VerificationException ex)
        {
            return Ok(new HuellaRegistroCompleteResult(false, $"Error de verificacion: {ex.Message}", null));
        }
    }

    public record HuellaLoginBeginResult(bool Ok, string? Mensaje, AssertionOptions? Options, string? SessionId);

    [HttpPost("fichador/huella/login/begin")]
    [AllowAnonymous]
    public async Task<IActionResult> HuellaLoginBegin([FromQuery] int? empleadoId = null)
    {
        // Si llega empleadoId, filtramos a las credenciales de ese empleado (UX: toco mi nombre y solo
        // me pide MI huella). Si no, devolvemos todas las credenciales del sistema (modo "boton global").
        var query = _db.HorasExtrasWebAuthnCredentials.AsQueryable();
        if (empleadoId.HasValue) query = query.Where(c => c.EmpleadoId == empleadoId.Value);
        var creds = await query.ToListAsync();
        var allowed = creds.Select(c => new PublicKeyCredentialDescriptor(Convert.FromBase64String(c.CredentialId))).ToList();

        if (allowed.Count == 0)
        {
            var msg = empleadoId.HasValue
                ? "Ese empleado todavia no registro su huella en este sistema."
                : "Todavia no hay huellas registradas en este sistema.";
            return Ok(new HuellaLoginBeginResult(false, msg, null, null));
        }

        var options = _fido2.GetAssertionOptions(allowed, UserVerificationRequirement.Required);

        var sessionId = Guid.NewGuid().ToString("N").Substring(0, 16);
        _cache.Set($"webauthn:auth:{sessionId}", options.ToJson(), TimeSpan.FromMinutes(5));

        return Ok(new HuellaLoginBeginResult(true, null, options, sessionId));
    }

    public class HuellaLoginCompleteRequest
    {
        public string SessionId { get; set; } = "";
        public AuthenticatorAssertionRawResponse AssertionResponse { get; set; } = null!;
        // GPS opcional, igual que en el endpoint con PIN
        public decimal? GpsLat { get; set; }
        public decimal? GpsLon { get; set; }
        public decimal? GpsAccuracy { get; set; }
    }

    [HttpPost("fichador/huella/login/complete")]
    [AllowAnonymous]
    public async Task<IActionResult> HuellaLoginComplete([FromBody] HuellaLoginCompleteRequest req)
    {
        if (!_cache.TryGetValue<string>($"webauthn:auth:{req.SessionId}", out var optionsJson) || optionsJson is null)
            return Ok(new FichadorMarcarResult(false, "Sesion expirada. Volve a intentar.", null, null, null));
        var options = AssertionOptions.FromJson(optionsJson);

        // Ubicar la credencial por su CredentialId
        var credIdB64 = Convert.ToBase64String(req.AssertionResponse.Id);
        var cred = await _db.HorasExtrasWebAuthnCredentials
            .Include(c => c.Empleado)
            .FirstOrDefaultAsync(c => c.CredentialId == credIdB64);
        if (cred is null || cred.Empleado is null || !cred.Empleado.IsActive)
            return Ok(new FichadorMarcarResult(false, "Huella no reconocida.", null, null, null));

        IsUserHandleOwnerOfCredentialIdAsync callback = async (args, ct) =>
        {
            var b64 = Convert.ToBase64String(args.CredentialId);
            return await _db.HorasExtrasWebAuthnCredentials.AnyAsync(c => c.CredentialId == b64
                && c.UserHandle == Convert.ToBase64String(args.UserHandle), ct);
        };

        AssertionVerificationResult verifyResult;
        try
        {
            verifyResult = await _fido2.MakeAssertionAsync(
                req.AssertionResponse,
                options,
                Convert.FromBase64String(cred.PublicKey),
                cred.SignatureCounter,
                callback);
        }
        catch (Fido2VerificationException ex)
        {
            return Ok(new FichadorMarcarResult(false, $"Error verificando huella: {ex.Message}", null, null, cred.Empleado.Nombre));
        }

        // Actualizar contador para detectar clones
        cred.SignatureCounter = verifyResult.Counter;
        cred.LastUsedAt = DateTime.UtcNow;

        var emp = cred.Empleado;
        _cache.Remove($"webauthn:auth:{req.SessionId}");

        // Validacion WiFi (misma que en el endpoint PIN)
        var cfg = await _db.HorasExtrasConfigFichadas.FindAsync(1);
        bool modoNuevoActivo = (cfg?.ActivarModoNuevo ?? false) || emp.ProbarModoNuevoFichada;
        string? ipCliente = ResolverIpCliente();
        bool ipAutorizada = false;
        if (modoNuevoActivo)
        {
            var ipsPermitidas = new[] { cfg?.Wifi1Ip, cfg?.Wifi2Ip }
                .Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim()).ToList();
            ipAutorizada = !string.IsNullOrEmpty(ipCliente) && ipsPermitidas.Any(p => IpCoincide(p, ipCliente));
            if (ipsPermitidas.Count > 0 && !ipAutorizada)
                return Ok(new FichadorMarcarResult(false,
                    $"Tenés que estar conectado al WiFi del negocio para fichar. (IP: {ipCliente ?? "?"})",
                    null, null, emp.Nombre));
        }

        // 2026-06-27: bloqueo por GPS (geocerca) — TAMBIÉN por huella (antes solo aplicaba al PIN).
        bool gpsAplica = GpsAplica(cfg, emp);
        var gpsRechazo = EvaluarBloqueoGps(cfg, emp, req.GpsLat, req.GpsLon, (int?)req.GpsAccuracy);
        if (gpsRechazo is not null)
            return Ok(new FichadorMarcarResult(false, gpsRechazo, null, null, emp.Nombre));

        await _db.SaveChangesAsync();   // contador de la huella
        return await MarcarAhoraAsync(emp, modoNuevoActivo, gpsAplica, ipCliente, ipAutorizada,
            req.GpsLat, req.GpsLon, (int?)req.GpsAccuracy, huella: true);
    }

    // Endpoint auxiliar: lista las huellas registradas (admin)
    public record HuellaRegistradaDto(int Id, int EmpleadoId, string EmpleadoNombre, string? DeviceName, DateTime CreatedAt, DateTime? LastUsedAt);

    [HttpGet("huellas")]
    [Authorize(Roles = "admin")]
    public async Task<IActionResult> ListHuellas()
    {
        var creds = await _db.HorasExtrasWebAuthnCredentials
            .Include(c => c.Empleado)
            .OrderByDescending(c => c.CreatedAt)
            .Select(c => new HuellaRegistradaDto(c.Id, c.EmpleadoId, c.Empleado!.Nombre, c.DeviceName, c.CreatedAt, c.LastUsedAt))
            .ToListAsync();
        return Ok(creds);
    }

    [HttpDelete("huellas/{id}")]
    [Authorize(Roles = "admin")]
    public async Task<IActionResult> DeleteHuella(int id)
    {
        var cred = await _db.HorasExtrasWebAuthnCredentials.FindAsync(id);
        if (cred is null) return NotFound();
        _db.HorasExtrasWebAuthnCredentials.Remove(cred);
        await _db.SaveChangesAsync();
        return Ok();
    }
}
