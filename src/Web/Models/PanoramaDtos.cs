namespace Web.Models;

// 2026-08-31 — Lo que devuelve /api/panorama. Espeja los records de Api/Services/PanoramaService.cs.
// Si allá cambia un nombre de campo, acá tiene que cambiar igual (el JSON se ata por nombre).

public record VisitasPaginaDto(string Dominio, int Hoy, int Ayer, int Semana);
public record VisitasPaginasDto(bool Conectado, string? Problema, List<VisitasPaginaDto> Paginas);

// 2026-11-12 — /api/panorama/reputacion-meli. Espeja Api/Services/MeliReputacionService.cs.
public record MeliMetricaDto(string Nombre, int Cantidad, decimal Porcentaje, decimal Tope, int TeEntran);
public record MeliReputacionCuentaDto(string Cuenta, string? Color, string? Lider, int Ventas, string? Periodo,
                                      List<MeliMetricaDto> Metricas, string? Problema);
public record MeliReputacionDto(DateTime ConsultadoAt, List<MeliReputacionCuentaDto> Cuentas);

public record PanoramaPataDto(
    string Clave, string Nombre, string Canal,
    decimal Facturado, decimal? Margen, decimal? MargenPct,
    int Operaciones, string UnidadOperacion,
    decimal? VarFacturado, string? SinMargenPorque,
    // Qué parte de lo facturado (0 a 100) se pudo juzgar con un costo confiable.
    // En MercadoLibre solo guardamos el costo de HOY: si el precio se movió mucho desde la
    // venta, esa venta no entra en el margen. Null = la pata no tiene margen.
    decimal? MargenCobertura = null);

// 2026-12-02: Ie = alquileres que YA pasaron; IeReservado = los que vienen. IvCafe/FkCafe = parte café.
// FkCom = venta directa sin factura (".COM"). IvaVenta/IvaCompra = balanza ARCA (null si no hay datos).
public record PanoramaPuntoDto(
    int Anio, int Mes, string Etiqueta,
    decimal Iv, decimal Ie, decimal Fk, decimal Lg,
    decimal MargenIv, decimal MargenFk,
    int OpsIv, int OpsIe, int OpsFk, int OpsLg,
    decimal KgCafe,
    List<PanoramaCuentaMeliDto>? Cuentas = null, decimal IvCafe = 0,
    decimal FkCom = 0, decimal FkCafe = 0,
    decimal IeReservado = 0, decimal IeConFactura = 0,
    decimal? IvaVenta = null, decimal? IvaCompra = null, decimal? Proyeccion = null);

public record PanoramaCuentaMeliDto(int Id, string Nombre, decimal Facturado, decimal Cafe);

public record PanoramaFilaDto(string Nombre, string Pata, decimal Valor, decimal? Margen,
    decimal? Var, string? Detalle);

public record PanoramaRankingDto(string Clave, string Titulo, string ColumnaNombre, string ColumnaValor,
    string? Nota, List<PanoramaFilaDto> Filas);

public record PanoramaAvisoDto(string Texto, string Detalle, bool EsAlarma, string? Link);

public record PanoramaDto(
    string Periodo, string Etiqueta, string Comparacion,
    DateTime Desde, DateTime Hasta,
    List<PanoramaPataDto> Patas,
    decimal TotalFacturado, decimal TotalMargen, decimal TotalMargenPct, string TotalMargenSobre,
    int TotalOperaciones, decimal? VarTotal,
    decimal KgCafe, decimal? KgCafeVar,
    List<PanoramaPuntoDto> Serie,
    List<PanoramaRankingDto> Rankings,
    List<PanoramaAvisoDto> Avisos,
    // Primer día del primer mes con datos cargados. Antes de eso la pantalla no deja ir.
    DateTime? PrimerMesConDatos,
    DateTime GeneradoAt,
    PanoramaAlquilerDto? Alquiler = null,
    PanoramaLogisticaDto? Logistica = null,
    string? ArcaEmpresa = null);

// 2026-11-19: detalle de las tarjetas Intereventos y Logística.
public record PanoramaParDto(string Nombre, int Cantidad);

public record PanoramaLogisticaDto(int Propias, List<PanoramaParDto> PorTipo, List<PanoramaRepartidorDto> PorRepartidor,
    int SinRepartidor, List<PanoramaParDto> NoNuestras, PanoramaCombustibleDto? Combustible = null);

public record PanoramaRepartidorDto(string Clave, string Nombre, bool Activo, int Total, List<PanoramaParDto> PorTipo);

public record PanoramaCombustibleDto(decimal? Saldo, DateTime? SaldoAt, decimal Gasto, decimal Litros, int Cargas,
    decimal? CostoPorEntrega);

public record PanoramaEntregaDto(DateTime FechaAr, string Tipo, string Texto, string Fuente);

public record PanoramaAlquilerDto(decimal Facturado, int EventosFacturados,
    decimal Reservado, int EventosReservados, decimal Cobrado, decimal FaltaCobrar);

public record AlqMesResumenDto(int Anio, int Mes, PanoramaAlquilerDto Detalle);
public record AlqResumenMesesDto(AlqMesResumenDto MesActual, AlqMesResumenDto MesSiguiente);
