namespace Api.DTOs;

// ===== Empleados =====
// 2026-06-08: agregado ModalidadSueldo ("mensual" | "diario") + JornalDiario.
// 2026-07-31: agregados datos personales/administrativos (FechaAlta, banco, contacto, mail).
public record NomEmpleadoDto(
    int Id, string Nombre, string? Documento, string? Puesto,
    DateTime FechaIngreso,
    decimal SueldoBase, decimal ValorHora, decimal? ComisionPorcentaje,
    decimal ComisionPorKg, decimal BonoFijo,
    string ModalidadSueldo, decimal JornalDiario,
    bool IsActive,
    DateTime? FechaAlta, string? Banco, string? Cbu, string? Alias,
    string? Domicilio, string? TelefonoContacto, string? TelefonoFamiliar, string? Email,
    int ArchivosCount,
    DateTime CreatedAt, DateTime? UpdatedAt,
    string? ApodoKiosko = null, string? ApodoRepartidor = null);

public class CreateNomEmpleadoRequest
{
    public string Nombre { get; set; } = string.Empty;
    public string? Documento { get; set; }
    public string? Puesto { get; set; }
    public DateTime? FechaIngreso { get; set; }
    public decimal SueldoBase { get; set; }
    public decimal ValorHora { get; set; }
    public decimal? ComisionPorcentaje { get; set; }
    public decimal ComisionPorKg { get; set; }
    public decimal BonoFijo { get; set; }
    // 2026-06-08: modalidad de pago ("mensual" o "diario") + jornal diario en $.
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
    // 2026-07-31: datos personales / administrativos (partial patch, null = no tocar)
    public DateTime? FechaAlta { get; set; }
    public string? Banco { get; set; }
    public string? Cbu { get; set; }
    public string? Alias { get; set; }
    public string? Domicilio { get; set; }
    public string? TelefonoContacto { get; set; }
    public string? TelefonoFamiliar { get; set; }
    public string? Email { get; set; }
}

// 2026-07-31: metadata de un documento personal del empleado (sin el contenido binario).
public record NomEmpleadoArchivoDto(
    int Id, int EmpleadoId, string FileName, string ContentType, long FileSize,
    DateTime UploadedAt, string? UploadedBy);

// ===== Liquidaciones =====
public record NomPagoDto(
    int Id, int LiquidacionId, DateTime FechaPago, string Metodo, decimal Monto,
    string Concepto, string? Detalle,
    string? Notas, DateTime CreatedAt);

// 2026-06-08: agregado DiasTrabajados + datos del empleado (ModalidadSueldo, JornalDiario)
// para que el frontend sepa si tiene que mostrar "Sueldo base" o "Días trabajados".
public record NomLiquidacionDto(
    int Id, int EmpleadoId, string EmpleadoNombre, string? EmpleadoPuesto,
    int Anio, int Mes,
    decimal HorasTrabajadas, decimal HorasExtra, decimal RecargoHsExtraPct,
    decimal DiasAusencia, decimal DiasVacaciones,
    decimal KgCafe, decimal DiasTrabajados,
    decimal SueldoBase, decimal MontoHsExtra, decimal Comision, decimal Bonos,
    decimal Aguinaldo,
    decimal DescuentoFaltas, decimal Adelantos, decimal OtrosDescuentos,
    decimal TotalGanado, decimal TotalDescuentos, decimal NetoAPagar,
    string Estado, string? Notas,
    decimal TotalPagado, decimal Saldo,
    string EmpleadoModalidadSueldo, decimal EmpleadoJornalDiario,
    DateTime CreatedAt, DateTime? UpdatedAt,
    List<NomPagoDto> Pagos,
    // 2026-07-01: recibos/nóminas adjuntas
    int ArchivosCount = 0,
    // 2026-11-11: extras cargados aparte (Horas extras, Comisiones, Feriados, Aguinaldo, Plus)
    decimal MontoExtras = 0,
    List<NomExtraResumenDto>? ExtrasResumen = null);

// 2026-11-11: módulos aparte de la liquidación
public record NomExtraResumenDto(string Tipo, decimal Monto, decimal Pagado);
public record NomExtraDto(
    int Id, int LiquidacionId, int EmpleadoId, string EmpleadoNombre, string Tipo,
    int Anio, int Mes, DateTime? Fecha, decimal Cantidad, decimal Monto, string? Detalle, int? FeriadoId,
    decimal Pagado, decimal Debe, string? CargadoPor, DateTime CreatedAt, List<NomPagoDto> Pagos,
    DateTime? FechaPago = null);
public record NomExtraSugerenciaDto(
    int EmpleadoId, string EmpleadoNombre, DateTime? Fecha, int? FeriadoId,
    decimal Cantidad, decimal Monto, string? Detalle, string Explicacion);
public record NomFeriadoDto(int Id, DateTime Fecha, string Descripcion);
public record NomExtraEmpleadoDto(int Id, string Nombre, decimal SueldoBase, decimal ValorHora,
    decimal ComisionPorKg, string ModalidadSueldo, decimal JornalDiario);
public record NomExtrasModuloDto(
    string Tipo, int Anio, int Mes,
    List<NomExtraDto> Cargados, List<NomExtraSugerenciaDto> Sugerencias,
    List<NomFeriadoDto> Feriados, List<NomExtraEmpleadoDto> Empleados,
    List<NomBalanzaMesDto>? Balanza = null);
// 2026-11-11 (2ª): kg de café de la balanza por mes, para el módulo Comisiones.
public record NomBalanzaMesDto(int Anio, int Mes, decimal Kg, bool Cargado, bool Pagado);

// 2026-07-01: metadata de un archivo adjunto (sin el contenido binario).
public record NomNominaArchivoDto(
    int Id, int LiquidacionId, string FileName, string ContentType, long FileSize,
    DateTime UploadedAt, string? UploadedBy, string? Tipo = null, int? PagoId = null);

// Subida de un archivo en base64 (el frontend lee el archivo y lo manda así — sirve para PDF e imágenes).
public class UploadNominaArchivoRequest
{
    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "application/pdf";
    public string Base64 { get; set; } = "";
    /// <summary>30/11/2026: "nomina" / "comprobante" / "otro". Vacío = "otro".</summary>
    public string? Tipo { get; set; }
    /// <summary>30/11/2026: pago (Nom_Pagos) al que queda vinculado. Tiene que ser de la misma liquidación.</summary>
    public int? PagoId { get; set; }
}

// 30/11/2026: cambiar la etiqueta de un archivo (y/o a qué pago pertenece).
public class UpdateNominaArchivoRequest
{
    public string? Tipo { get; set; }
    public int? PagoId { get; set; }
    public bool CambiarPago { get; set; }
}

// 30/11/2026: un pago de sueldo para la lista general de Pagos (pestaña Sueldos).
public record NomPagoListaDto(
    int Id, int LiquidacionId, int EmpleadoId, string Empleado, int Anio, int Mes,
    DateTime FechaPago, string Concepto, string Metodo, string? CajaNombre, decimal Monto,
    string? Detalle, List<NomPagoListaArchivoDto> Archivos);
public record NomPagoListaArchivoDto(int Id, string Tipo, string FileName, string ContentType);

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
    public decimal DiasTrabajados { get; set; }  // 2026-06-08: solo se usa si empleado es diario
    public decimal Bonos { get; set; }
    public decimal Aguinaldo { get; set; }
    public decimal Adelantos { get; set; }
    public decimal OtrosDescuentos { get; set; }
    public string? Notas { get; set; }
}

public class UpdateNomLiquidacionRequest
{
    // 2026-07-01: sueldo base editable por liquidación (mensual). Queda congelado en ese mes.
    public decimal? SueldoBase { get; set; }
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

// ===== Pagos =====
public class CreateNomPagoRequest
{
    public int LiquidacionId { get; set; }
    public DateTime? FechaPago { get; set; }
    // 2026-07-01: fecha como texto "yyyy-MM-dd" (sin zona horaria) para evitar el corrimiento de día
    // cuando el navegador está en otra zona (ej: admin en España). Si viene, tiene prioridad.
    public string? FechaPagoStr { get; set; }
    public string Metodo { get; set; } = "efectivo";
    public decimal Monto { get; set; }
    public string Concepto { get; set; } = "sueldo";
    public string? Detalle { get; set; }
    public string? Notas { get; set; }
    /// <summary>De qué caja sale la plata. NULL = no descontar de ninguna.</summary>
    public int? CajaId { get; set; }
}

/// <summary>Editar un pago existente. Requiere operador + clave (misma password global
/// que las acciones criticas — sales.delete_password).</summary>
public class UpdateNomPagoRequest
{
    public DateTime? FechaPago { get; set; }
    public string? FechaPagoStr { get; set; }  // 2026-07-01: fecha "yyyy-MM-dd" sin zona (prioridad)
    public string? Metodo { get; set; }
    public decimal? Monto { get; set; }
    public string? Concepto { get; set; }
    public string? Detalle { get; set; }
    public string? Notas { get; set; }
    /// <summary>De qué caja sale. Si cambia, el movimiento viejo se borra y se hace uno nuevo.</summary>
    public int? CajaId { get; set; }
    /// <summary>Nombre del operador autorizado (sales.delete_allowed_operator, default OSMAR).</summary>
    public string? Operator { get; set; }
    /// <summary>Clave de seguridad (sales.delete_password). Sin esto no se ejecuta el update.</summary>
    public string? Password { get; set; }
}

// ===== Reportes =====
public record NomResumenMensualDto(
    int Anio, int Mes,
    int CantidadEmpleados,
    decimal TotalGanado, decimal TotalDescuentos, decimal TotalNeto,
    decimal TotalPagado, decimal SaldoPendiente);
