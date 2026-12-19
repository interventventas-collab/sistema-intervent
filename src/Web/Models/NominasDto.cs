namespace Web.Models;

public class NomEmpleadoDto
{
    public int Id { get; set; }
    public string Nombre { get; set; } = "";
    public string? Documento { get; set; }
    public string? Puesto { get; set; }
    public DateTime FechaIngreso { get; set; }
    public decimal SueldoBase { get; set; }
    public decimal ValorHora { get; set; }
    public decimal? ComisionPorcentaje { get; set; }
    public decimal ComisionPorKg { get; set; }
    public decimal BonoFijo { get; set; }
    // 2026-06-08: modalidad de pago ("mensual" o "diario") + jornal diario
    public string ModalidadSueldo { get; set; } = "mensual";
    public decimal JornalDiario { get; set; }
    public bool IsActive { get; set; }
    // 2026-07-31: datos personales / administrativos
    public DateTime? FechaAlta { get; set; }
    public string? Banco { get; set; }
    public string? Cbu { get; set; }
    public string? Alias { get; set; }
    public string? Domicilio { get; set; }
    public string? TelefonoContacto { get; set; }
    public string? TelefonoFamiliar { get; set; }
    public string? Email { get; set; }
    public int ArchivosCount { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    // 2026-06-25: cómo aparece esta misma persona en otros módulos
    // (kiosko de fichaje + módulo de repartidores). Null si no está vinculado allá.
    public string? ApodoKiosko { get; set; }
    public string? ApodoRepartidor { get; set; }
}

public class CreateNomEmpleadoRequest
{
    public string Nombre { get; set; } = "";
    public string? Documento { get; set; }
    public string? Puesto { get; set; }
    public DateTime? FechaIngreso { get; set; }
    public decimal SueldoBase { get; set; }
    public decimal ValorHora { get; set; }
    public decimal? ComisionPorcentaje { get; set; }
    public decimal ComisionPorKg { get; set; }
    public decimal BonoFijo { get; set; }
    public string? ModalidadSueldo { get; set; }
    public decimal JornalDiario { get; set; }
    // 2026-07-31: datos personales / administrativos
    public DateTime? FechaAlta { get; set; }
    public string? Banco { get; set; }
    public string? Cbu { get; set; }
    public string? Alias { get; set; }
    public string? Domicilio { get; set; }
    public string? TelefonoContacto { get; set; }
    public string? TelefonoFamiliar { get; set; }
    public string? Email { get; set; }
}

public class UpdateNomEmpleadoRequest
{
    public string? Nombre { get; set; }
    public string? Documento { get; set; }
    public string? Puesto { get; set; }
    public DateTime? FechaIngreso { get; set; }
    public decimal? SueldoBase { get; set; }
    public decimal? ValorHora { get; set; }
    public decimal? ComisionPorcentaje { get; set; }
    public decimal? ComisionPorKg { get; set; }
    public decimal? BonoFijo { get; set; }
    public string? ModalidadSueldo { get; set; }
    public decimal? JornalDiario { get; set; }
    public bool? IsActive { get; set; }
    // 2026-07-31: datos personales / administrativos
    public DateTime? FechaAlta { get; set; }
    public string? Banco { get; set; }
    public string? Cbu { get; set; }
    public string? Alias { get; set; }
    public string? Domicilio { get; set; }
    public string? TelefonoContacto { get; set; }
    public string? TelefonoFamiliar { get; set; }
    public string? Email { get; set; }
}

// 2026-07-31: metadata de un documento personal del empleado — sin el contenido binario.
public class NomEmpleadoArchivoDto
{
    public int Id { get; set; }
    public int EmpleadoId { get; set; }
    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "application/pdf";
    public long FileSize { get; set; }
    public DateTime UploadedAt { get; set; }
    public string? UploadedBy { get; set; }
}

public class NomPagoDto
{
    public int Id { get; set; }
    public int LiquidacionId { get; set; }
    public DateTime FechaPago { get; set; }
    public string Metodo { get; set; } = "";
    public decimal Monto { get; set; }
    public string Concepto { get; set; } = "sueldo";
    public string? Detalle { get; set; }
    public string? Notas { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class NomLiquidacionDto
{
    public int Id { get; set; }
    public int EmpleadoId { get; set; }
    public string EmpleadoNombre { get; set; } = "";
    public string? EmpleadoPuesto { get; set; }
    public int Anio { get; set; }
    public int Mes { get; set; }
    public decimal HorasTrabajadas { get; set; }
    public decimal HorasExtra { get; set; }
    public decimal RecargoHsExtraPct { get; set; }
    public decimal DiasAusencia { get; set; }
    public decimal DiasVacaciones { get; set; }
    public decimal KgCafe { get; set; }
    public decimal DiasTrabajados { get; set; }  // 2026-06-08
    public decimal SueldoBase { get; set; }
    public decimal MontoHsExtra { get; set; }
    public decimal Comision { get; set; }
    public decimal Bonos { get; set; }
    public decimal Aguinaldo { get; set; }
    public decimal DescuentoFaltas { get; set; }
    public decimal Adelantos { get; set; }
    public decimal OtrosDescuentos { get; set; }
    public decimal TotalGanado { get; set; }
    public decimal TotalDescuentos { get; set; }
    public decimal NetoAPagar { get; set; }
    public string Estado { get; set; } = "pendiente";
    public string? Notas { get; set; }
    public decimal TotalPagado { get; set; }
    public decimal Saldo { get; set; }
    // 2026-06-08: datos del empleado para que el frontend muestre la UI correcta
    public string EmpleadoModalidadSueldo { get; set; } = "mensual";
    public decimal EmpleadoJornalDiario { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public List<NomPagoDto> Pagos { get; set; } = new();
    // 2026-07-01: cantidad de recibos/nóminas adjuntas (para mostrar 📎N en la lista)
    public int ArchivosCount { get; set; }
    // 2026-11-11: lo cargado aparte en los módulos (Horas extras, Comisiones, Feriados, Aguinaldo, Plus)
    public decimal MontoExtras { get; set; }
    public List<NomExtraResumenDto>? ExtrasResumen { get; set; }
    public decimal ExtraDeTipo(string tipo) => ExtrasResumen?.Where(x => x.Tipo == tipo).Sum(x => x.Monto) ?? 0m;
    public decimal ExtraPagadoDeTipo(string tipo) => ExtrasResumen?.Where(x => x.Tipo == tipo).Sum(x => x.Pagado) ?? 0m;
}

// ===== 2026-11-11: módulos aparte (Horas extras, Comisiones, Feriados, Aguinaldo, Plus) =====
public class NomExtraResumenDto { public string Tipo { get; set; } = ""; public decimal Monto { get; set; } public decimal Pagado { get; set; } }
public class NomExtraDto
{
    public int Id { get; set; }
    public int LiquidacionId { get; set; }
    public int EmpleadoId { get; set; }
    public string EmpleadoNombre { get; set; } = "";
    public string Tipo { get; set; } = "";
    public int Anio { get; set; }
    public int Mes { get; set; }
    public DateTime? Fecha { get; set; }
    public decimal Cantidad { get; set; }
    public decimal Monto { get; set; }
    public string? Detalle { get; set; }
    public int? FeriadoId { get; set; }
    public decimal Pagado { get; set; }
    public decimal Debe { get; set; }
    public string? CargadoPor { get; set; }
    public DateTime CreatedAt { get; set; }
    public List<NomPagoDto> Pagos { get; set; } = new();
    public DateTime? FechaPago { get; set; }
}
public class NomExtraSugerenciaDto
{
    public int EmpleadoId { get; set; }
    public string EmpleadoNombre { get; set; } = "";
    public DateTime? Fecha { get; set; }
    public int? FeriadoId { get; set; }
    public decimal Cantidad { get; set; }
    public decimal Monto { get; set; }
    public string? Detalle { get; set; }
    public string Explicacion { get; set; } = "";
}
public class NomFeriadoDto { public int Id { get; set; } public DateTime Fecha { get; set; } public string Descripcion { get; set; } = ""; }
public class NomExtraEmpleadoDto
{
    public int Id { get; set; }
    public string Nombre { get; set; } = "";
    public decimal SueldoBase { get; set; }
    public decimal ValorHora { get; set; }
    public decimal ComisionPorKg { get; set; }
    public string ModalidadSueldo { get; set; } = "mensual";
    public decimal JornalDiario { get; set; }
}
public class NomExtrasModuloDto
{
    public string Tipo { get; set; } = "";
    public int Anio { get; set; }
    public int Mes { get; set; }
    public List<NomExtraDto> Cargados { get; set; } = new();
    public List<NomExtraSugerenciaDto> Sugerencias { get; set; } = new();
    public List<NomFeriadoDto> Feriados { get; set; } = new();
    public List<NomExtraEmpleadoDto> Empleados { get; set; } = new();
    public List<NomBalanzaMesDto> Balanza { get; set; } = new();
}
public class NomBalanzaMesDto { public int Anio { get; set; } public int Mes { get; set; } public decimal Kg { get; set; } public bool Cargado { get; set; } public bool Pagado { get; set; } }

// 2026-07-01: metadata de un archivo adjunto (recibo/nómina) — sin el contenido binario.
public class NomNominaArchivoDto
{
    public int Id { get; set; }
    public int LiquidacionId { get; set; }
    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "application/pdf";
    public long FileSize { get; set; }
    public DateTime UploadedAt { get; set; }
    public string? UploadedBy { get; set; }
    /// <summary>30/11/2026: "nomina" / "comprobante" / "otro".</summary>
    public string Tipo { get; set; } = "otro";
    /// <summary>30/11/2026: pago al que pertenece (comprobante de ese pago).</summary>
    public int? PagoId { get; set; }
}

/// <summary>30/11/2026: pago de sueldo para la lista general de Pagos (pestaña Sueldos).</summary>
public class NomPagoListaDto
{
    public int Id { get; set; }
    public int LiquidacionId { get; set; }
    public int EmpleadoId { get; set; }
    public string Empleado { get; set; } = "";
    public int Anio { get; set; }
    public int Mes { get; set; }
    public DateTime FechaPago { get; set; }
    public string Concepto { get; set; } = "";
    public string Metodo { get; set; } = "";
    public string? CajaNombre { get; set; }
    public decimal Monto { get; set; }
    public string? Detalle { get; set; }
    public List<NomPagoListaArchivoDto> Archivos { get; set; } = new();
}
public class NomPagoListaArchivoDto
{
    public int Id { get; set; }
    public string Tipo { get; set; } = "otro";
    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "";
}

public class CreateNomLiquidacionRequest
{
    public int EmpleadoId { get; set; }
    public int Anio { get; set; }
    public int Mes { get; set; }
    public decimal HorasTrabajadas { get; set; }
    public decimal HorasExtra { get; set; }
    public decimal? RecargoHsExtraPct { get; set; }
    public decimal DiasAusencia { get; set; }
    public decimal DiasVacaciones { get; set; }
    public decimal KgCafe { get; set; }
    public decimal DiasTrabajados { get; set; }  // 2026-06-08
    public decimal Bonos { get; set; }
    public decimal Aguinaldo { get; set; }
    public decimal Adelantos { get; set; }
    public decimal OtrosDescuentos { get; set; }
    public string? Notas { get; set; }
}

public class UpdateNomLiquidacionRequest
{
    public decimal? SueldoBase { get; set; }  // 2026-07-01: sueldo base editable/congelado por liquidación
    public decimal? HorasTrabajadas { get; set; }
    public decimal? HorasExtra { get; set; }
    public decimal? RecargoHsExtraPct { get; set; }
    public decimal? DiasAusencia { get; set; }
    public decimal? DiasVacaciones { get; set; }
    public decimal? KgCafe { get; set; }
    public decimal? DiasTrabajados { get; set; }  // 2026-06-08
    public decimal? Bonos { get; set; }
    public decimal? Aguinaldo { get; set; }
    public decimal? Adelantos { get; set; }
    public decimal? OtrosDescuentos { get; set; }
    public string? Estado { get; set; }
    public string? Notas { get; set; }
}

public class CreateNomPagoRequest
{
    /// <summary>De qué caja sale la plata (05/09/2026). NULL = no descontar de ninguna.</summary>
    public int? CajaId { get; set; }
    public int LiquidacionId { get; set; }
    public DateTime? FechaPago { get; set; }
    public string? FechaPagoStr { get; set; }  // 2026-07-01: fecha "yyyy-MM-dd" sin zona horaria
    public string Metodo { get; set; } = "efectivo";
    public decimal Monto { get; set; }
    public string Concepto { get; set; } = "sueldo";
    public string? Detalle { get; set; }
    public string? Notas { get; set; }
}

/// <summary>Editar un pago existente. Requiere operador + clave.</summary>
public class UpdateNomPagoRequest
{
    public DateTime? FechaPago { get; set; }
    public string? FechaPagoStr { get; set; }  // 2026-07-01: fecha "yyyy-MM-dd" sin zona horaria
    public string? Metodo { get; set; }
    public decimal? Monto { get; set; }
    public string? Concepto { get; set; }
    public string? Detalle { get; set; }
    public string? Notas { get; set; }
    public string? Operator { get; set; }
    public string? Password { get; set; }
}

public class NomResumenMensualDto
{
    public int Anio { get; set; }
    public int Mes { get; set; }
    public int CantidadEmpleados { get; set; }
    public decimal TotalGanado { get; set; }
    public decimal TotalDescuentos { get; set; }
    public decimal TotalNeto { get; set; }
    public decimal TotalPagado { get; set; }
    public decimal SaldoPendiente { get; set; }
}

// ===== Panel "¿Cuánto debo pagar?" =====

public class DashboardConceptoDto
{
    public string Concepto { get; set; } = "";
    public decimal Presupuestado { get; set; }
    public decimal Pagado { get; set; }
    public decimal Pendiente { get; set; }
}

public class DashboardLiquidacionDto
{
    public int LiquidacionId { get; set; }
    public int Anio { get; set; }
    public int Mes { get; set; }
    public decimal NetoAPagar { get; set; }
    public decimal TotalPagado { get; set; }
    public decimal Saldo { get; set; }
    public DateTime FechaVencimiento { get; set; }
    public int DiasParaVencer { get; set; }
    public List<DashboardConceptoDto> Conceptos { get; set; } = new();
}

public class DashboardEmpleadoDto
{
    public int EmpleadoId { get; set; }
    public string Nombre { get; set; } = "";
    public decimal TotalDebe { get; set; }
    public bool TieneVencido { get; set; }
    public int DiasParaVencerMasUrgente { get; set; }
    public List<DashboardLiquidacionDto> Liquidaciones { get; set; } = new();
}

public class DashboardDeudasDto
{
    public decimal TotalAPagar { get; set; }
    public decimal TotalVencido { get; set; }
    public int CantidadConDeuda { get; set; }
    public int CantidadVencidos { get; set; }
    public List<DashboardEmpleadoDto> Empleados { get; set; } = new();
}

public class DashboardPagarRequest
{
    public int LiquidacionId { get; set; }
    /// <summary>De qué caja sale la plata (05/09/2026). NULL = no descontar de ninguna.</summary>
    public int? CajaId { get; set; }
    public string Concepto { get; set; } = "sueldo";
    public decimal Monto { get; set; }
    public string Metodo { get; set; } = "efectivo";
    public DateTime? FechaPago { get; set; }
    public string? FechaPagoStr { get; set; }  // 2026-07-01: fecha "yyyy-MM-dd" sin zona horaria
    public string? Detalle { get; set; }
    public string? Notas { get; set; }
    public string? Operator { get; set; }
    public string? Password { get; set; }
}

public class NomExtraCreadoDto
{
    public int Id { get; set; }
    public int LiquidacionId { get; set; }
}

// 2026-11-16: Sueldos centralizado
public class SueldoMesConceptoDto
{
    public string Tipo { get; set; } = "";
    public decimal Cargado { get; set; }
    public decimal Pagado { get; set; }
    public decimal Debe { get; set; }
    public string? Info { get; set; }
    public DateTime? ProximaFecha { get; set; }
    public decimal ProximaMonto { get; set; }
    public DateTime? UltimoPago { get; set; }
    public bool SinFecha { get; set; }
}
public class SueldoMesEmpleadoDto
{
    public int EmpleadoId { get; set; }
    public string Nombre { get; set; } = "";
    public string? Puesto { get; set; }
    public int? LiquidacionId { get; set; }
    public List<SueldoMesConceptoDto> Conceptos { get; set; } = new();
    /// <summary>19/12/2026: "Lo que ya recibió" y lo que tiene a cuenta.</summary>
    public List<MovSueldoDto> Movimientos { get; set; } = new();
    public List<ACuentaEmpleadoDto> ACuenta { get; set; } = new();
}
public record MovParteDto(string Tipo, int Mes, decimal Monto);
public record MovSueldoDto(DateTime Fecha, string Metodo, string? Detalle, decimal Monto, decimal Total, List<MovParteDto> Partes);
public record ACuentaEmpleadoDto(int Id, DateTime Fecha, decimal Monto, decimal Queda, string? Detalle, bool SePuedeBorrar);
public record DeudaEmpleadoDto(int Anio, int Mes, string Tipo, decimal Debe);
public record DeudasEmpleadoDto(List<DeudaEmpleadoDto> Deudas, decimal ACuenta);
public class SueldoFechaDto
{
    public int Id { get; set; }
    public int LiquidacionId { get; set; }
    public DateTime Fecha { get; set; }
    public decimal Monto { get; set; }
    public decimal Falta { get; set; }
}
public class PendienteAnteriorDto
{
    public int EmpleadoId { get; set; }
    public string Nombre { get; set; } = "";
    public string Tipo { get; set; } = "";
    public int Anio { get; set; }
    public int Mes { get; set; }
    public decimal Debe { get; set; }
    public DateTime? ProximaFecha { get; set; }
    public int? LiquidacionId { get; set; }
}
public class ProximoPagoDto
{
    public int EmpleadoId { get; set; }
    public string Nombre { get; set; } = "";
    public string Tipo { get; set; } = "";
    public DateTime Fecha { get; set; }
    public decimal Monto { get; set; }
    public int Anio { get; set; }
    public int Mes { get; set; }
    public int LiquidacionId { get; set; }
}
