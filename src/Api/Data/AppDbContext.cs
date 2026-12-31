using Api.Models;
using Api.Services;
using Microsoft.EntityFrameworkCore;

namespace Api.Data;

public class AppDbContext : DbContext
{
    // 27/10/2026: para saber quién hace cada cambio de una venta (historial). Null fuera de un pedido web.
    private readonly IHttpContextAccessor? _http;

    /// <summary>27/10/2026: cambios de renglones de venta juntados entre guardados de una misma transacción.</summary>
    internal object? HistorialPendiente { get; set; }

    public AppDbContext(DbContextOptions<AppDbContext> options, IHttpContextAccessor? http = null) : base(options)
    {
        _http = http;
    }

    /// <summary>27/10/2026: antes de guardar, anota en el historial de la venta lo que cambió.</summary>
    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        VentaHistorialRecorder.Capturar(this, _http);
        AlqRepartoRecorder.Capturar(this, _http);
        AnotarQuienTrajoParadas();
        bool me1 = HayParadaMe1Tocada();
        var r = base.SaveChanges(acceptAllChangesOnSuccess);
        if (me1) Me1AvisosBackgroundService.Despertar();
        return r;
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        VentaHistorialRecorder.Capturar(this, _http);
        AlqRepartoRecorder.Capturar(this, _http);
        AnotarQuienTrajoParadas();
        if (!HayParadaMe1Tocada()) return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        return GuardarYDespertarMe1Async(acceptAllChangesOnSuccess, cancellationToken);
    }

    /// <summary>23/12/2026: cada parada nueva del Mapeo guarda quién la puso y con qué botón. Nunca frena el guardado.</summary>
    private void AnotarQuienTrajoParadas()
    {
        try
        {
            var nuevas = ChangeTracker.Entries<MapeoStop>()
                .Where(e => e.State == EntityState.Added && e.Entity.TraidaPor is null).ToList();
            if (nuevas.Count == 0) return;
            var (quien, _) = VentaHistorialRecorder.Actor(this, _http);
            var texto = $"{quien} · {BotonDelMapeo(_http?.HttpContext?.Request.Path.Value)}";
            if (texto.Length > 80) texto = texto[..80];
            foreach (var e in nuevas) e.Entity.TraidaPor = texto;
        }
        catch { /* es solo una anotación */ }
    }

    private static string BotonDelMapeo(string? ruta)
    {
        var r = (ruta ?? "").ToLowerInvariant();
        if (r.Length == 0) return "automático";
        if (r.Contains("/stops/traer/")) return "Traer masivo";
        if (r.Contains("/novedades/traer")) return "Novedades";
        if (r.Contains("/pendientes/sumar")) return "Órdenes pendientes";
        if (r.Contains("/scan") || r.Contains("/escanear")) return "escaneo";
        if (r.Contains("/cafe/ventas/")) return "desde la venta";
        if (r.Contains("/alquileres/")) return "desde el alquiler";
        if (r.Contains("/visitas/")) return "desde la visita";
        return r.Contains("/mapeo/") ? "a mano en el Mapeo" : "desde el sistema";
    }

    private async Task<int> GuardarYDespertarMe1Async(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken)
    {
        var r = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        Me1AvisosBackgroundService.Despertar();
        return r;
    }

    /// <summary>2026-11-20: si se suma (o se le cambia el chofer) una parada ME1 al mapeo, el robot de avisos
    /// ME1 se despierta en el acto y le avisa a MeLi "En camino" sin esperar su vuelta de 10 minutos.</summary>
    private bool HayParadaMe1Tocada()
    {
        foreach (var e in ChangeTracker.Entries<MapeoStop>())
            if ((e.State == EntityState.Added || e.State == EntityState.Modified) && e.Entity.Origin == "me1")
                return true;
        return false;
    }

    public DbSet<User> Users => Set<User>();
    /// <summary>2026-09-17: sesiones abiertas (ver quién está adentro y poder echarlo).</summary>
    public DbSet<UserSession> UserSessions => Set<UserSession>();
    /// <summary>2026-09-17: cada vez que alguien entro (la historia, no el estado de ahora).</summary>
    public DbSet<UserSessionEntrada> UserSessionEntradas => Set<UserSessionEntrada>();
    public DbSet<UserNoticeDismissal> UserNoticeDismissals => Set<UserNoticeDismissal>();
    public DbSet<CafeOperadorPin> CafeOperadoresPin => Set<CafeOperadorPin>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<Integration> Integrations => Set<Integration>();
    public DbSet<MeliAccount> MeliAccounts => Set<MeliAccount>();
    public DbSet<ArcaAccount> ArcaAccounts => Set<ArcaAccount>();
    public DbSet<ArcaWebserviceAccount> ArcaWebserviceAccounts => Set<ArcaWebserviceAccount>();
    public DbSet<ArcaCsrRequest> ArcaCsrRequests => Set<ArcaCsrRequest>();
    public DbSet<ArcaEmisor> ArcaEmisores => Set<ArcaEmisor>();
    public DbSet<GaliciaAccount> GaliciaAccounts => Set<GaliciaAccount>();
    public DbSet<ShellAccount> ShellAccounts => Set<ShellAccount>();
    public DbSet<MpAccount> MpAccounts => Set<MpAccount>();
    public DbSet<EzvizAccount> EzvizAccounts => Set<EzvizAccount>();
    public DbSet<TelegramAccount> TelegramAccounts => Set<TelegramAccount>();
    public DbSet<TelegramChat> TelegramChats => Set<TelegramChat>();
    public DbSet<MpPago> MpPagos => Set<MpPago>();
    public DbSet<MpLinkPago> MpLinksPago => Set<MpLinkPago>();
    public DbSet<MpMovimiento> MpMovimientos => Set<MpMovimiento>();
    public DbSet<MeliOrder> MeliOrders => Set<MeliOrder>();
    public DbSet<MeliItem> MeliItems => Set<MeliItem>();
    public DbSet<MeliCambioDetectado> MeliCambiosDetectados => Set<MeliCambioDetectado>();
    public DbSet<WhatsAppPedidoRecibido> WhatsAppPedidosRecibidos => Set<WhatsAppPedidoRecibido>();
    // 2026-07-23: Centro de Automatizaciones (personas + config + destinatarios)
    public DbSet<AutoPersona> AutoPersonas => Set<AutoPersona>();
    public DbSet<AutoConfig> AutoConfigs => Set<AutoConfig>();
    public DbSet<AutoDestinatario> AutoDestinatarios => Set<AutoDestinatario>();
    public DbSet<AutoMenuEmpleado> AutoMenuEmpleados => Set<AutoMenuEmpleado>();
    public DbSet<AutoMenuEstado> AutoMenuEstados => Set<AutoMenuEstado>();
    public DbSet<WhatsAppPedidosTelefono> WhatsAppPedidosTelefonos => Set<WhatsAppPedidosTelefono>();
    public DbSet<MeliQuestion> MeliQuestions => Set<MeliQuestion>();
    public DbSet<MeliAutoReplyMessage> MeliAutoReplyMessages => Set<MeliAutoReplyMessage>();
    public DbSet<MeliAutoReplySchedule> MeliAutoReplySchedule => Set<MeliAutoReplySchedule>();
    public DbSet<MeliShipment> MeliShipments => Set<MeliShipment>();
    public DbSet<MeliCliente> MeliClientes => Set<MeliCliente>();
    public DbSet<MeliClienteCompra> MeliClienteCompras => Set<MeliClienteCompra>();
    public DbSet<MeliFactura> MeliFacturas => Set<MeliFactura>();
    public DbSet<MeliFacturaPropia> MeliFacturasPropias => Set<MeliFacturaPropia>();
    public DbSet<ContadoraComprobante> ContadoraComprobantes => Set<ContadoraComprobante>();
    public DbSet<ComprasProveedorConfig> ComprasProveedorConfigs => Set<ComprasProveedorConfig>();
    public DbSet<ComprasFacturaExtra> ComprasFacturaExtras => Set<ComprasFacturaExtra>();
    public DbSet<ContadoraComprobantePago> ContadoraComprobantePagos => Set<ContadoraComprobantePago>();
    public DbSet<ContadoraRetencion> ContadoraRetenciones => Set<ContadoraRetencion>();
    public DbSet<ConfigCorreoFacturas> ConfigCorreoFacturas => Set<ConfigCorreoFacturas>();
    public DbSet<MapeoDriver> MapeoDrivers => Set<MapeoDriver>();
    public DbSet<MapeoFavorito> MapeoFavoritos => Set<MapeoFavorito>();
    public DbSet<MapeoStop> MapeoStops => Set<MapeoStop>();
    public DbSet<MapeoRouteSnapshot> MapeoRouteSnapshots => Set<MapeoRouteSnapshot>();
    public DbSet<MapeoSurfaceCache> MapeoSurfaceCache => Set<MapeoSurfaceCache>();
    public DbSet<ContabProducto> ContabProductos => Set<ContabProducto>();
    public DbSet<ContabCombo> ContabCombos => Set<ContabCombo>();
    public DbSet<ContabComboItem> ContabComboItems => Set<ContabComboItem>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<Supplier> Suppliers => Set<Supplier>();
    public DbSet<Brand> Brands => Set<Brand>();
    public DbSet<Combo> Combos => Set<Combo>();
    public DbSet<ComboItem> ComboItems => Set<ComboItem>();
    public DbSet<Client> Clients => Set<Client>();
    public DbSet<CustomerTier> CustomerTiers => Set<CustomerTier>();
    public DbSet<ProductPriceOverride> ProductPriceOverrides => Set<ProductPriceOverride>();
    public DbSet<Company> Companies => Set<Company>();
    public DbSet<ProductCompanyPrice> ProductCompanyPrices => Set<ProductCompanyPrice>();
    public DbSet<BrandCompanyMarkup> BrandCompanyMarkups => Set<BrandCompanyMarkup>();
    public DbSet<ProductStockBatch> ProductStockBatches => Set<ProductStockBatch>();
    public DbSet<Warehouse> Warehouses => Set<Warehouse>();
    public DbSet<StockMovement> StockMovements => Set<StockMovement>();
    public DbSet<Sale> Sales => Set<Sale>();
    public DbSet<SaleItem> SaleItems => Set<SaleItem>();
    public DbSet<TreasuryAccount> TreasuryAccounts => Set<TreasuryAccount>();
    public DbSet<TreasuryMovement> TreasuryMovements => Set<TreasuryMovement>();
    public DbSet<Employee> Employees => Set<Employee>();
    public DbSet<Payroll> Payrolls => Set<Payroll>();
    public DbSet<PayrollPayment> PayrollPayments => Set<PayrollPayment>();
    public DbSet<ScheduledProcess> ScheduledProcesses => Set<ScheduledProcess>();
    public DbSet<ProcessExecutionLog> ProcessExecutionLogs => Set<ProcessExecutionLog>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<AppSetting> AppSettings => Set<AppSetting>();
    public DbSet<BackupFile> BackupFiles => Set<BackupFile>();
    // Modulo Alquileres (independiente)
    public DbSet<AlqEquipo> AlqEquipos => Set<AlqEquipo>();
    public DbSet<AlqCliente> AlqClientes => Set<AlqCliente>();
    public DbSet<AlqReserva> AlqReservas => Set<AlqReserva>();
    public DbSet<AlqReservaItem> AlqReservaItems => Set<AlqReservaItem>();
    // 2026-08-27: historial de facturas y notas de credito de cada reserva.
    public DbSet<AlqReservaComprobante> AlqReservaComprobantes => Set<AlqReservaComprobante>();
    public DbSet<AlqQrEscaneo> AlqQrEscaneos => Set<AlqQrEscaneo>();
    public DbSet<AlqRepartoHistorial> AlqRepartoHistorial => Set<AlqRepartoHistorial>();
    public DbSet<AlqCobranzaPendiente> AlqCobranzasPendientes => Set<AlqCobranzaPendiente>();
    // 2026-08-31: precios de flete por zona, para cotizar alquileres desde la calculadora.
    public DbSet<AlqFlete> AlqFletes => Set<AlqFlete>();
    // 2026-08-31: presupuestos de alquiler pasados por WhatsApp, pegados al telefono.
    public DbSet<AlqCotizacion> AlqCotizaciones => Set<AlqCotizacion>();
    public DbSet<AlqCotizacionItem> AlqCotizacionItems => Set<AlqCotizacionItem>();
    public DbSet<CafeCotizacionChat> CafeCotizacionesChat => Set<CafeCotizacionChat>();
    // Modulo Nominas (independiente)
    public DbSet<NomEmpleado> NomEmpleados => Set<NomEmpleado>();
    public DbSet<NomLiquidacion> NomLiquidaciones => Set<NomLiquidacion>();
    public DbSet<NomPago> NomPagos => Set<NomPago>();
    public DbSet<NomExtra> NomExtras => Set<NomExtra>();
    public DbSet<NomSueldoFecha> NomSueldoFechas => Set<NomSueldoFecha>();
    public DbSet<NomACuenta> NomACuentas => Set<NomACuenta>();
    public DbSet<NomNominaArchivo> NomNominaArchivos => Set<NomNominaArchivo>();
    public DbSet<CafePagoProveedorArchivo> CafePagoProveedorArchivos => Set<CafePagoProveedorArchivo>();  // 30/11/2026
    public DbSet<NomEmpleadoArchivo> NomEmpleadoArchivos => Set<NomEmpleadoArchivo>();
    public DbSet<NomVacacion> NomVacaciones => Set<NomVacacion>();
    // Modulo Pagos Movil (bandeja precarga -> confirmar en PC)
    public DbSet<PagosMovilPendiente> PagosMovilPendientes => Set<PagosMovilPendiente>();
    public DbSet<PagosMovilPendienteComprobante> PagosMovilPendientesComprobantes => Set<PagosMovilPendienteComprobante>();
    // Cargar un pago escribiendo "PAGO" por WhatsApp (numeros autorizados + memoria del asistente)
    public DbSet<PagosMovilWaAutorizado> PagosMovilWaAutorizados => Set<PagosMovilWaAutorizado>();
    public DbSet<PagosMovilWaEstado> PagosMovilWaEstados => Set<PagosMovilWaEstado>();
    // Boveda de contraseñas (independiente)
    public DbSet<VaultSetting> VaultSettings => Set<VaultSetting>();
    public DbSet<VaultEntry> VaultEntries => Set<VaultEntry>();
    public DbSet<DinaMovimiento> DinaMovimientos => Set<DinaMovimiento>();  // 30/11/2026 DINA (ahorro cifrado)
    // Postits del dashboard
    public DbSet<Postit> Postits => Set<Postit>();
    public DbSet<EtiquetaTermicaModelo> EtiquetasModelos => Set<EtiquetaTermicaModelo>();
    // Recibos de Visita / cambios (2026-08-05)
    public DbSet<Visita> Visitas => Set<Visita>();
    // Chat interno entre usuarios (2026-07-02)
    public DbSet<ChatMensaje> ChatMensajes => Set<ChatMensaje>();
    public DbSet<ChatLectura> ChatLecturas => Set<ChatLectura>();
    // 2026-11-30: ☁ Nube + 📤 Compartir
    public DbSet<NubeSeccion> NubeSecciones => Set<NubeSeccion>();
    public DbSet<NubeArchivo> NubeArchivos => Set<NubeArchivo>();
    public DbSet<Compartido> Compartidos => Set<Compartido>();
    public DbSet<CompartidoDestino> CompartidosDestinos => Set<CompartidoDestino>();
    // Visibilidad granular del sidebar por rol — admin controla qué ven los demás (2026-05-28)
    public DbSet<MenuVisibility> MenuVisibility => Set<MenuVisibility>();
    // Modulo Cafe (independiente)
    public DbSet<CafeCliente> CafeClientes => Set<CafeCliente>();
    public DbSet<CafeClienteDireccion> CafeClienteDirecciones => Set<CafeClienteDireccion>();
    public DbSet<CafeClienteAlta> CafeClienteAltas => Set<CafeClienteAlta>();
    public DbSet<CafeProducto> CafeProductos => Set<CafeProducto>();
    // 2026-09-24: zonas del depósito (código corto + nombre largo) para la ubicación de productos
    public DbSet<CafeUbicacionZona> CafeUbicacionZonas => Set<CafeUbicacionZona>();
    // 2026-11-26: plano del depósito (zonas, puertas, racks...) y qué producto hay en cada estante
    public DbSet<DepositoPlanoElemento> DepositoPlanoElementos => Set<DepositoPlanoElemento>();
    public DbSet<DepositoEstanteProducto> DepositoEstanteProductos => Set<DepositoEstanteProducto>();
    public DbSet<DepositoEstanteRevision> DepositoEstanteRevisiones => Set<DepositoEstanteRevision>();
    public DbSet<DepositoEstanteNota> DepositoEstanteNotas => Set<DepositoEstanteNota>();
    public DbSet<DepositoAjuste> DepositoAjustes => Set<DepositoAjuste>(); // 2026-11-28: PIN del QR público
    public DbSet<DepTarea> DepTareas => Set<DepTarea>();
    public DbSet<DepTareaItem> DepTareaItems => Set<DepTareaItem>();
    // 2026-08-05: estado de la foto por producto (aprobada / reportada errónea) — a nivel sistema
    public DbSet<CafeProductoFoto> CafeProductoFotos => Set<CafeProductoFoto>();
    // 2026-10-30: fichas técnicas de café (una por café, editable desde Productos o Catálogo)
    public DbSet<CafeFichaTecnica> CafeFichasTecnicas => Set<CafeFichaTecnica>();
    // 2026-08-05 (Paso 3): tokens de un solo uso para subir la foto propia por QR desde el celu
    public DbSet<CafeProductoFotoToken> CafeProductoFotoTokens => Set<CafeProductoFotoToken>();
    public DbSet<CafeFotoGaleria> CafeFotoGaleria => Set<CafeFotoGaleria>();
    public DbSet<CafeSetting> CafeSettings => Set<CafeSetting>();
    public DbSet<CafeVenta> CafeVentas => Set<CafeVenta>();
    /// <summary>2026-08-20: estado del envío del comprobante al cliente (cola + historial).</summary>
    public DbSet<CafeVentaEnvio> CafeVentasEnvios => Set<CafeVentaEnvio>();
    public DbSet<DriveRespaldo> DriveRespaldos => Set<DriveRespaldo>();
    public DbSet<CafeVentaItem> CafeVentaItems => Set<CafeVentaItem>();
    // 2026-07-14: borradores de venta compartidos (servidor, hasta 10)
    public DbSet<CafeVentaBorradorServer> CafeVentaBorradores => Set<CafeVentaBorradorServer>();
    public DbSet<CafeVentaPreparacionLog> CafeVentaPreparacionLogs => Set<CafeVentaPreparacionLog>();
    public DbSet<CafeVentaHistorial> CafeVentaHistorial => Set<CafeVentaHistorial>();
    public DbSet<CafeChequeBanco> CafeChequesBanco => Set<CafeChequeBanco>();
    public DbSet<CafeCalendarioNota> CafeCalendarioNotas => Set<CafeCalendarioNota>();
    public DbSet<CafeExtractoMovimiento> CafeExtractoMovimientos => Set<CafeExtractoMovimiento>();
    // 2026-06-03: movimientos del extracto descartados por cliente puntual (no aparecen mas en su modal de cobranzas).
    public DbSet<CafeExtractoMovDescartadoPorCliente> CafeExtractoMovDescartadosPorCliente => Set<CafeExtractoMovDescartadoPorCliente>();
    public DbSet<CafeRepartidor> CafeRepartidores => Set<CafeRepartidor>();
    public DbSet<CafeRepartidorSesion> CafeRepartidorSesiones => Set<CafeRepartidorSesion>();
    // 2026-09-17: rastro de ubicacion del repartidor (boton "Por donde van" del mapa).
    public DbSet<CafeRepartidorUbicacion> CafeRepartidorUbicaciones => Set<CafeRepartidorUbicacion>();
    public DbSet<CafeQrEscaneo> CafeQrEscaneos => Set<CafeQrEscaneo>();
    // 2026-08-12: rechazos de envíos hechos por el repartidor desde el celu (con motivo).
    public DbSet<CafeRepartidorRechazo> CafeRepartidorRechazos => Set<CafeRepartidorRechazo>();
    public DbSet<CafeCobranzaPendiente> CafeCobranzasPendientes => Set<CafeCobranzaPendiente>();
    public DbSet<CafeSaldoMigracion> CafeSaldosMigracion => Set<CafeSaldoMigracion>();
    public DbSet<CafeComodato> CafeComodatos => Set<CafeComodato>();
    public DbSet<CafeComodatoPago> CafeComodatoPagos => Set<CafeComodatoPago>();
    public DbSet<CafeCombo> CafeCombos => Set<CafeCombo>();
    public DbSet<CafeComboItem> CafeComboItems => Set<CafeComboItem>();
    public DbSet<CafeClienteProductoDescartado> CafeClienteProductosDescartados => Set<CafeClienteProductoDescartado>();
    public DbSet<CafeProductoPack> CafeProductoPacks => Set<CafeProductoPack>();
    // 2026-11-04: "Asignar vencimiento" (cantidad + fecha por producto)
    public DbSet<CafeProductoVencimiento> CafeProductoVencimientos => Set<CafeProductoVencimiento>();
    public DbSet<CafeProductoTapa> CafeProductoTapas => Set<CafeProductoTapa>();
    public DbSet<CafePrecioEspecialCliente> CafePreciosEspecialesCliente => Set<CafePrecioEspecialCliente>();
    public DbSet<CafeListaEspecial> CafeListasEspeciales => Set<CafeListaEspecial>();
    public DbSet<CafeListaEspecialItem> CafeListasEspecialesItems => Set<CafeListaEspecialItem>();
    public DbSet<CafeListaEspecialCliente> CafeListasEspecialesClientes => Set<CafeListaEspecialCliente>();
    public DbSet<CafeDescuentoMarcaCliente> CafeDescuentosMarcaCliente => Set<CafeDescuentoMarcaCliente>();
    public DbSet<CafePlanBonificacion> CafePlanesBonificacion => Set<CafePlanBonificacion>();
    public DbSet<CafeBonificacionMes> CafeBonificacionesMes => Set<CafeBonificacionMes>();
    public DbSet<CafeAvisoDeuda> CafeAvisosDeuda => Set<CafeAvisoDeuda>();
    public DbSet<CafeListaPreciosCustom> CafeListasPreciosCustom => Set<CafeListaPreciosCustom>();
    public DbSet<CafeListaPreciosCustomSeccion> CafeListasPreciosCustomSecciones => Set<CafeListaPreciosCustomSeccion>();
    public DbSet<CafeListaPreciosCustomItem> CafeListasPreciosCustomItems => Set<CafeListaPreciosCustomItem>();
    public DbSet<CafeBanco> CafeBancos => Set<CafeBanco>();
    public DbSet<CafeTransporte> CafeTransportes => Set<CafeTransporte>();
    public DbSet<CafeRemitente> CafeRemitentes => Set<CafeRemitente>();
    public DbSet<CafeSitio> CafeSitios => Set<CafeSitio>();
    // 2026-11-29: Tienda web (frikaf.com.ar) manejada desde el sistema: ajustes por producto, remate y portada.
    public DbSet<TiendaProducto> TiendaProductos => Set<TiendaProducto>();
    public DbSet<TiendaRemate> TiendaRemates => Set<TiendaRemate>();
    public DbSet<TiendaAjuste> TiendaAjustes => Set<TiendaAjuste>();
    public DbSet<MeliItemSyncConfig> MeliItemSyncConfigs => Set<MeliItemSyncConfig>();
    public DbSet<MeliPisoMasivoResultado> MeliPisoMasivoResultados => Set<MeliPisoMasivoResultado>();
    public DbSet<MeliCommissionRate> MeliCommissionRates => Set<MeliCommissionRate>();
    public DbSet<CafeOem> CafeOems => Set<CafeOem>();
    public DbSet<CafeMarca> CafeMarcas => Set<CafeMarca>();
    public DbSet<CafeDescuentoCliente> CafeDescuentosCliente => Set<CafeDescuentoCliente>();
    public DbSet<CafeReglaPrecio> CafeReglasPrecios => Set<CafeReglaPrecio>();

    // Horas Extras de empleados (link publico tipo mapeo)
    public DbSet<HorasExtrasEmpleado> HorasExtrasEmpleados => Set<HorasExtrasEmpleado>();
    public DbSet<HorasExtrasRegistro> HorasExtrasRegistros => Set<HorasExtrasRegistro>();
    // 2026-06-03: piloto del modo nuevo de fichada (WiFi + huella + GPS). Dormido por default.
    public DbSet<HorasExtrasConfigFichada> HorasExtrasConfigFichadas => Set<HorasExtrasConfigFichada>();
    public DbSet<HorasExtrasWebAuthnCredential> HorasExtrasWebAuthnCredentials => Set<HorasExtrasWebAuthnCredential>();
    public DbSet<WaMovilWebAuthnCredential> WaMovilWebAuthnCredentials => Set<WaMovilWebAuthnCredential>();
    public DbSet<HorasExtrasFichadaMeta> HorasExtrasFichadaMetas => Set<HorasExtrasFichadaMeta>();
    public DbSet<HorasExtrasPendiente> HorasExtrasPendientes => Set<HorasExtrasPendiente>();
    public DbSet<HorasExtrasFeriado> HorasExtrasFeriados => Set<HorasExtrasFeriado>();

    // Viajes de empleados (carga diaria + pagos + saldo, similar a horas extras)
    public DbSet<ViajesEmpleado> ViajesEmpleados => Set<ViajesEmpleado>();
    public DbSet<ViajesRegistro> ViajesRegistros => Set<ViajesRegistro>();
    public DbSet<ViajesPago> ViajesPagos => Set<ViajesPago>();
    /// <summary>08/09/2026: el historial de "sí la recibí / no me llegó" de cada pago.</summary>
    public DbSet<ViajesPagoConfirmacion> ViajesPagoConfirmaciones => Set<ViajesPagoConfirmacion>();
    public DbSet<ViajesReporte> ViajesReportes => Set<ViajesReporte>();
    // 2026-09-04: viajes contados solos desde las entregas del mapa (Nacho cobra por entrega).
    public DbSet<ViajesEntrega> ViajesEntregas => Set<ViajesEntrega>();

    // Stock — carga rapida via link publico (mobile-first, escaneo de codigos)
    public DbSet<StockOperador> StockOperadores => Set<StockOperador>();
    public DbSet<StockMovimiento> StockMovimientos => Set<StockMovimiento>();
    public DbSet<StockAuditoria> StockAuditorias => Set<StockAuditoria>();

    // Preventas / Pedidos de vendedor — link publico para que vendedor en la calle (Gaby)
    // cargue pedidos desde el celular sin lidiar con codigos/precios/stock.
    public DbSet<CafePreventaVendedor> CafePreventaVendedores => Set<CafePreventaVendedor>();
    public DbSet<CafePreventa> CafePreventas => Set<CafePreventa>();
    public DbSet<CafePreventaItem> CafePreventaItems => Set<CafePreventaItem>();
    public DbSet<CafeHistorialPrecio> CafeHistorialPrecios => Set<CafeHistorialPrecio>();
    public DbSet<CafeKit> CafeKits => Set<CafeKit>();
    public DbSet<CafeKitItem> CafeKitItems => Set<CafeKitItem>();
    // Camino al picking (2026-08-02): listas congeladas + items tildables + celu del deposito
    public DbSet<CafePickingLista> CafePickingListas => Set<CafePickingLista>();
    public DbSet<CafePickingItem> CafePickingItems => Set<CafePickingItem>();
    public DbSet<CafePickingDispositivo> CafePickingDispositivos => Set<CafePickingDispositivo>();
    public DbSet<CafeServicio> CafeServicios => Set<CafeServicio>();
    public DbSet<CafeProveedor> CafeProveedores => Set<CafeProveedor>();
    public DbSet<CafeCompra> CafeCompras => Set<CafeCompra>();
    public DbSet<CafeCompraItem> CafeCompraItems => Set<CafeCompraItem>();
    // Tesoreria (Fase 1, 2026-05-12)
    public DbSet<CafeCaja> CafeCajas => Set<CafeCaja>();
    public DbSet<CafeCajaMovimiento> CafeCajaMovimientos => Set<CafeCajaMovimiento>();
    public DbSet<CafeCheque> CafeCheques => Set<CafeCheque>();
    public DbSet<CafeCobranza> CafeCobranzas => Set<CafeCobranza>();
    public DbSet<CafeCobranzaComprobante> CafeCobranzasComprobantes => Set<CafeCobranzaComprobante>();
    public DbSet<CafeCobranzaMedio> CafeCobranzasMedios => Set<CafeCobranzaMedio>();
    public DbSet<CafeCobranzaAdjunto> CafeCobranzaAdjuntos => Set<CafeCobranzaAdjunto>();
    // 2026-09-26: redirigidas cargadas por WhatsApp ("redi") → bolsita
    public DbSet<CafeRedirigidaPendiente> CafeRedirigidasPendientes => Set<CafeRedirigidaPendiente>();
    public DbSet<CafeRedirigidaPendienteAdjunto> CafeRedirigidasPendientesAdjuntos => Set<CafeRedirigidaPendienteAdjunto>();
    public DbSet<CafePagoProveedor> CafePagosProveedor => Set<CafePagoProveedor>();
    public DbSet<CafePagoProveedorComprobante> CafePagosProveedorComprobantes => Set<CafePagoProveedorComprobante>();
    public DbSet<CafePagoProveedorMedio> CafePagosProveedorMedios => Set<CafePagoProveedorMedio>();
    public DbSet<CafeProveedorDeuda> CafeProveedorDeudas => Set<CafeProveedorDeuda>();
    public DbSet<CafePagoProgramado> CafePagosProgramados => Set<CafePagoProgramado>();
    public DbSet<ImpuestoVep> ImpuestosVeps => Set<ImpuestoVep>();
    public DbSet<CafeDeposito> CafeDepositos => Set<CafeDeposito>();
    public DbSet<CafeStockPorDeposito> CafeStockPorDeposito => Set<CafeStockPorDeposito>();
    // 2026-09-02: la lista de "para pedir" (productos que cruzaron por debajo del stock ideal)
    public DbSet<CafeStockFaltante> CafeStockFaltantes => Set<CafeStockFaltante>();
    public DbSet<CafePedidoProveedor> CafePedidosProveedor => Set<CafePedidoProveedor>();
    public DbSet<FileMetadata> FileMetadata => Set<FileMetadata>();
    public DbSet<ContabiliumAccount> ContabiliumAccounts => Set<ContabiliumAccount>();
    public DbSet<MeliItemComponente> MeliItemComponentes => Set<MeliItemComponente>();
    public DbSet<StockSnapshot> StockSnapshots => Set<StockSnapshot>();
    public DbSet<MeliWebhookLog> MeliWebhookLogs => Set<MeliWebhookLog>();
    public DbSet<WhatsAppTwilioMensaje> WhatsAppTwilioMensajes => Set<WhatsAppTwilioMensaje>();
    public DbSet<WhatsAppAvisoDeposito> WhatsAppAvisosDeposito => Set<WhatsAppAvisoDeposito>();
    public DbSet<WhatsAppTwilioRespuestaRapida> WhatsAppTwilioRespuestasRapidas => Set<WhatsAppTwilioRespuestaRapida>();
    public DbSet<WhatsAppTwilioContacto> WhatsAppTwilioContactos => Set<WhatsAppTwilioContacto>();
    // 2026-08-20: un mismo telefono con VARIAS razones sociales + que tildo cada operador.
    public DbSet<WhatsAppContactoCliente> WhatsAppContactoClientes => Set<WhatsAppContactoCliente>();
    public DbSet<WhatsAppClienteElegido> WhatsAppClientesElegidos => Set<WhatsAppClienteElegido>();
    // 2026-08-21: qué usuario de MercadoLibre escribe desde cada teléfono (Modo MeLi del chat).
    public DbSet<WhatsAppMeliUsuario> WhatsAppMeliUsuarios => Set<WhatsAppMeliUsuario>();
    public DbSet<WhatsAppTwilioReaccion> WhatsAppTwilioReacciones => Set<WhatsAppTwilioReaccion>();
    public DbSet<WhatsAppTwilioDatoBancario> WhatsAppTwilioDatosBancarios => Set<WhatsAppTwilioDatoBancario>();
    public DbSet<WhatsAppTwilioUpload> WhatsAppTwilioUploads => Set<WhatsAppTwilioUpload>();
    public DbSet<WhatsAppCatalogo> WhatsAppCatalogos => Set<WhatsAppCatalogo>();
    // 2026-08-26: alarmas del reloj (por persona del PIN, o por pantalla en Deposito/Contadora).
    public DbSet<Alarma> Alarmas => Set<Alarma>();
    // 2026-08-26: mensajes agendados para salir mas tarde (cola + historial).
    public DbSet<WhatsAppMensajeProgramado> WhatsAppMensajesProgramados => Set<WhatsAppMensajeProgramado>();
    public DbSet<WhatsAppLineaConfig> WhatsAppLineasConfig => Set<WhatsAppLineaConfig>();
    // 18/11/2026: "#gasto" por WhatsApp (ver Models/GastoWhatsApp.cs)
    public DbSet<GastoWhatsApp> GastosWhatsApp => Set<GastoWhatsApp>();
    public DbSet<GastoWhatsAppComentario> GastosWhatsAppComentarios => Set<GastoWhatsAppComentario>();
    public DbSet<GastoWhatsAppAdjunto> GastosWhatsAppAdjuntos => Set<GastoWhatsAppAdjunto>();
    public DbSet<WhatsAppMensajeCargado> WhatsAppMensajesCargados => Set<WhatsAppMensajeCargado>();
    public DbSet<GastoProveedorApodo> GastosProveedorApodos => Set<GastoProveedorApodo>();
    public DbSet<GastoGrupoMensaje> GastosGrupoMensajes => Set<GastoGrupoMensaje>();
    public DbSet<PedidoGrupoMensaje> PedidosGrupo => Set<PedidoGrupoMensaje>(); // 21/12/2026 grupo de pedidos (Osmar)
    public DbSet<PedidoGrupoAprendido> PedidosGrupoAprendido => Set<PedidoGrupoAprendido>(); // 22/12/2026 botón Sugerir
    public DbSet<ShellCarga> ShellCargas => Set<ShellCarga>();
    public DbSet<FlotaVehiculo> FlotaVehiculos => Set<FlotaVehiculo>();
    public DbSet<RepCocheDia> RepCocheDias => Set<RepCocheDia>();
    public DbSet<WhatsAppSonido> WhatsAppSonidos => Set<WhatsAppSonido>();
    public DbSet<WhatsAppSector> WhatsAppSectores => Set<WhatsAppSector>();
    public DbSet<WhatsAppSectorOperario> WhatsAppSectorOperarios => Set<WhatsAppSectorOperario>();
    public DbSet<WhatsAppLlamada> WhatsAppLlamadas => Set<WhatsAppLlamada>();
    public DbSet<WhatsAppConversacion> WhatsAppConversaciones => Set<WhatsAppConversacion>();
    public DbSet<MisAlerta> MisAlertas => Set<MisAlerta>();
    public DbSet<MisAlertaCorreo> MisAlertasCorreos => Set<MisAlertaCorreo>();
    public DbSet<MisAlertaHistorial> MisAlertasHistorial => Set<MisAlertaHistorial>();
    // 2026-10-29: ventanita de bienvenida (recordatorios entre el equipo + "ya la vio hoy").
    public DbSet<BienvenidaRecordatorio> BienvenidaRecordatorios => Set<BienvenidaRecordatorio>();
    public DbSet<BienvenidaVista> BienvenidaVistas => Set<BienvenidaVista>();
    // 2026-08-13: avisos de cierre de ventana de WhatsApp (24hs).
    public DbSet<WhatsAppAvisoVentanaRegla> WhatsAppAvisoVentanaReglas => Set<WhatsAppAvisoVentanaRegla>();
    public DbSet<WhatsAppAvisoVentanaEnviado> WhatsAppAvisoVentanaEnviados => Set<WhatsAppAvisoVentanaEnviado>();
    public DbSet<MeliCodigoColecta> MeliCodigosColecta => Set<MeliCodigoColecta>();
    public DbSet<Me1CpExcluido> Me1CpExcluidos => Set<Me1CpExcluido>();
    public DbSet<Me1LocalidadUbicacion> Me1LocalidadUbicaciones => Set<Me1LocalidadUbicacion>();
    public DbSet<Me1TarifaEnvio> Me1TarifaEnvios => Set<Me1TarifaEnvio>();
    public DbSet<Me1CpPrecio> Me1CpPrecios => Set<Me1CpPrecio>();
    public DbSet<Me1ZonaPrecio> Me1ZonaPrecios => Set<Me1ZonaPrecio>();
    public DbSet<Me1CpDistancia> Me1CpDistancias => Set<Me1CpDistancia>();
    public DbSet<MeliAlertaPausada> MeliAlertasPausadas => Set<MeliAlertaPausada>();
    public DbSet<MeliEtiquetaGuardada> MeliEtiquetasGuardadas => Set<MeliEtiquetaGuardada>();   // 2026-11-25: etiqueta original para "Recuperar etiqueta impresa"
    // 2026-11-26: telefono (central de internos): registro de llamadas y mensajes programados
    public DbSet<TelefonoLlamada> TelefonoLlamadas => Set<TelefonoLlamada>();
    // 2026-11-26: "Café listo" que marca la tablet del tostadero (/tostadero)
    public DbSet<TostaderoCafeListo> TostaderoCafeListos => Set<TostaderoCafeListo>();
    public DbSet<TelefonoMensaje> TelefonoMensajes => Set<TelefonoMensaje>();
    public DbSet<MeliDevolucion> MeliDevoluciones => Set<MeliDevolucion>();   // 2026-12-02: Vuelven al depósito
    public DbSet<MeliPosventa> MeliPosventas => Set<MeliPosventa>();   // 2026-12-31: Posventa MeLi (mensajes sin responder y reclamos)
    public DbSet<DevolucionProveedor> DevolucionesProveedor => Set<DevolucionProveedor>();   // 2026-12-30: Devolver a Colombraro
    public DbSet<DevolucionProveedorItem> DevolucionesProveedorItems => Set<DevolucionProveedorItem>();
    public DbSet<CafeCrudo> CafeCrudos => Set<CafeCrudo>();   // 2026-12-16: bolsas de café crudo
    public DbSet<CafeCrudoMovimiento> CafeCrudoMovimientos => Set<CafeCrudoMovimiento>();
    public DbSet<CafeCrudoUbicacion> CafeCrudoUbicaciones => Set<CafeCrudoUbicacion>();   // 2026-12-24: bolsas por estante
    public DbSet<CafeCrudoComentario> CafeCrudoComentarios => Set<CafeCrudoComentario>();
    public DbSet<CafeCrudoEnvio> CafeCrudoEnvios => Set<CafeCrudoEnvio>();   // 2026-12-24: afuera, elaborándose
    public DbSet<CafeCrudoTostada> CafeCrudoTostadas => Set<CafeCrudoTostada>();   // 2026-12-31: tostándose acá
    public DbSet<CafeCrudoArchivo> CafeCrudoArchivos => Set<CafeCrudoArchivo>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Comparación exacta: con la de la base, dos emojis distintos pueden dar iguales.
        modelBuilder.Entity<PedidoGrupoMensaje>().Property(m => m.ReaccionEmoji).UseCollation("Latin1_General_BIN2");
        base.OnModelCreating(modelBuilder);

        // 2026-11-18: segunda sociedad en el Galicia. Todo lo que ya existe (cobranzas, Salieron,
        // saldo, cheques, impuestos...) ve SOLO la cuenta principal (GaliciaAccountId NULL).
        // Lo de las otras cuentas se lee a propósito con IgnoreQueryFilters().
        modelBuilder.Entity<CafeExtractoMovimiento>().HasQueryFilter(m => m.GaliciaAccountId == null);
        modelBuilder.Entity<CafeChequeBanco>().HasQueryFilter(c => c.GaliciaAccountId == null);

        modelBuilder.Entity<User>(entity =>
        {
            entity.HasIndex(u => u.Username).IsUnique();
            entity.HasIndex(u => u.Email).IsUnique();
            entity.HasOne(u => u.RoleNav)
                  .WithMany(r => r.Users)
                  .HasForeignKey(u => u.RoleId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<UserSessionEntrada>(entity =>
        {
            entity.HasIndex(e => new { e.SesionId, e.CuandoAt });
        });

        modelBuilder.Entity<UserSession>(entity =>
        {
            // El chequeo de cada pedido busca por Jti: sin este indice seria un scan por request.
            entity.HasIndex(s => s.Jti).IsUnique();
            entity.HasIndex(s => new { s.UserId, s.CerradaAt });
        });

        modelBuilder.Entity<Role>(entity =>
        {
            entity.HasIndex(r => r.Name).IsUnique();
        });

        modelBuilder.Entity<RolePermission>(entity =>
        {
            entity.HasIndex(rp => new { rp.RoleId, rp.MenuKey }).IsUnique();
            entity.HasOne(rp => rp.Role)
                  .WithMany(r => r.Permissions)
                  .HasForeignKey(rp => rp.RoleId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AppSetting>().HasKey(a => a.Key);

        // Respondedor automático MeLi: la fila de horario usa el día de la semana como PK (no identity).
        modelBuilder.Entity<MeliAutoReplySchedule>()
            .Property(s => s.DayOfWeek).ValueGeneratedNever();

        modelBuilder.Entity<Integration>(entity =>
        {
            entity.HasIndex(i => i.Provider).IsUnique();
        });

        modelBuilder.Entity<MeliAccount>(entity =>
        {
            entity.HasIndex(a => a.MeliUserId).IsUnique();
        });

        modelBuilder.Entity<MeliOrder>(entity =>
        {
            entity.HasIndex(o => new { o.MeliOrderId, o.ItemId }).IsUnique();
            entity.HasIndex(o => o.MeliAccountId);
            entity.HasIndex(o => o.DateCreated);
            entity.HasIndex(o => o.PackId);
            entity.HasOne(o => o.MeliAccount)
                  .WithMany()
                  .HasForeignKey(o => o.MeliAccountId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ContadoraComprobante>(entity =>
        {
            // ID del comprobante de MeLi es unico -> clave anti-duplicados al re-importar.
            entity.HasIndex(c => c.IdComprobante).IsUnique();
            entity.HasIndex(c => c.EmisorCuit);
            entity.HasIndex(c => c.FechaEmision);
            entity.Property(c => c.NetoGravado).HasColumnType("decimal(18,2)");
            entity.Property(c => c.BaseIva105).HasColumnType("decimal(18,2)");
            entity.Property(c => c.Iva105).HasColumnType("decimal(18,2)");
            entity.Property(c => c.BaseIva21).HasColumnType("decimal(18,2)");
            entity.Property(c => c.Iva21).HasColumnType("decimal(18,2)");
            entity.Property(c => c.EnvioNeto).HasColumnType("decimal(18,2)");
            entity.Property(c => c.EnvioIva).HasColumnType("decimal(18,2)");
            entity.Property(c => c.EnvioTotal).HasColumnType("decimal(18,2)");
            entity.Property(c => c.Conceptos).HasColumnType("decimal(18,2)");
            entity.Property(c => c.OtrosImpuestos).HasColumnType("decimal(18,2)");
            entity.Property(c => c.NoGravado).HasColumnType("decimal(18,2)");
            entity.Property(c => c.Exento).HasColumnType("decimal(18,2)");
            entity.Property(c => c.Total).HasColumnType("decimal(18,2)");
        });

        modelBuilder.Entity<MeliItem>(entity =>
        {
            // Index no-unique: una publicacion puede tener varias filas (una por variante).
            // La unicidad real (MeliItemId + VariationId) se maneja con indices filtrados en init.sql.
            entity.HasIndex(i => i.MeliItemId);
            entity.HasIndex(i => i.MeliAccountId);
            entity.HasIndex(i => i.Status);
            entity.HasIndex(i => i.UserProductId);
            entity.HasIndex(i => i.FamilyId);
            entity.HasOne(i => i.MeliAccount)
                  .WithMany()
                  .HasForeignKey(i => i.MeliAccountId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(i => i.ProductId);
            entity.HasOne(i => i.Product)
                  .WithMany(p => p.MeliItems)
                  .HasForeignKey(i => i.ProductId)
                  .OnDelete(DeleteBehavior.SetNull);
            entity.HasIndex(i => i.CafeProductoId);
            entity.HasOne(i => i.CafeProducto)
                  .WithMany()
                  .HasForeignKey(i => i.CafeProductoId)
                  .OnDelete(DeleteBehavior.SetNull);
            entity.HasIndex(i => i.CafeComboId);
            entity.HasIndex(i => i.CafeKitId);
            entity.HasOne(i => i.CafeKit)
                  .WithMany()
                  .HasForeignKey(i => i.CafeKitId)
                  .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<ContabProducto>(entity =>
        {
            entity.ToTable("Contab_Productos");
            entity.HasIndex(p => p.Sku).IsUnique();
            entity.HasIndex(p => p.SkuPadre);
        });

        modelBuilder.Entity<ContabCombo>(entity =>
        {
            entity.ToTable("Contab_Combos");
            entity.HasIndex(c => c.SkuCombo).IsUnique();
        });

        modelBuilder.Entity<ContabComboItem>(entity =>
        {
            entity.ToTable("Contab_ComboItems");
            entity.HasIndex(i => i.SkuCombo);
            entity.HasIndex(i => i.SkuComponente);
        });

        modelBuilder.Entity<Product>(entity =>
        {
            entity.HasIndex(p => p.BaseProductId);
            entity.HasOne(p => p.BaseProduct)
                  .WithMany(p => p.DerivedProducts)
                  .HasForeignKey(p => p.BaseProductId)
                  .OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(p => p.BrandId);
            entity.HasOne(p => p.BrandNav)
                  .WithMany()
                  .HasForeignKey(p => p.BrandId)
                  .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<Supplier>(entity =>
        {
            entity.HasIndex(s => s.Name);
            entity.HasIndex(s => s.Code).IsUnique();
        });

        modelBuilder.Entity<Brand>(entity =>
        {
            entity.HasIndex(b => b.Name).IsUnique();
            entity.HasIndex(b => b.Code).IsUnique();
        });

        modelBuilder.Entity<Client>(entity =>
        {
            entity.HasIndex(c => c.Name);
            entity.HasIndex(c => c.Code).IsUnique();
        });

        modelBuilder.Entity<ProductStockBatch>(entity =>
        {
            entity.HasIndex(b => b.ProductId);
            entity.HasIndex(b => b.ExpiryDate);
            entity.HasOne(b => b.Product)
                  .WithMany()
                  .HasForeignKey(b => b.ProductId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Sale>(entity =>
        {
            entity.HasIndex(s => s.Number).IsUnique();
            entity.HasIndex(s => s.Date);
            entity.HasIndex(s => s.ClientId);
            entity.HasOne(s => s.Client)
                  .WithMany()
                  .HasForeignKey(s => s.ClientId)
                  .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<SaleItem>(entity =>
        {
            entity.HasIndex(si => si.SaleId);
            entity.HasOne(si => si.Sale)
                  .WithMany(s => s.Items)
                  .HasForeignKey(si => si.SaleId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(si => si.Product)
                  .WithMany()
                  .HasForeignKey(si => si.ProductId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<TreasuryAccount>(entity =>
        {
            entity.HasIndex(a => a.Code).IsUnique();
            entity.HasIndex(a => a.Name);
        });

        modelBuilder.Entity<TreasuryMovement>(entity =>
        {
            entity.HasIndex(m => m.AccountId);
            entity.HasIndex(m => m.Date);
            entity.HasOne(m => m.Account)
                  .WithMany()
                  .HasForeignKey(m => m.AccountId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Employee>(entity =>
        {
            entity.HasIndex(e => e.Code).IsUnique();
            entity.HasIndex(e => new { e.LastName, e.FirstName });
        });

        modelBuilder.Entity<Payroll>(entity =>
        {
            entity.HasIndex(p => new { p.EmployeeId, p.Year, p.Month }).IsUnique();
            entity.HasOne(p => p.Employee)
                  .WithMany()
                  .HasForeignKey(p => p.EmployeeId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(p => p.PaidFromAccount)
                  .WithMany()
                  .HasForeignKey(p => p.PaidFromAccountId)
                  .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<PayrollPayment>(entity =>
        {
            entity.HasIndex(pp => pp.PayrollId);
            entity.HasOne(pp => pp.Payroll)
                  .WithMany(p => p.Payments)
                  .HasForeignKey(pp => pp.PayrollId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(pp => pp.Account)
                  .WithMany()
                  .HasForeignKey(pp => pp.AccountId)
                  .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<Combo>(entity =>
        {
            entity.HasIndex(c => c.Name);
        });

        modelBuilder.Entity<ComboItem>(entity =>
        {
            entity.HasIndex(ci => ci.ComboId);
            entity.HasIndex(ci => ci.ProductId);
            entity.HasOne(ci => ci.Combo)
                  .WithMany(c => c.Items)
                  .HasForeignKey(ci => ci.ComboId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(ci => ci.Product)
                  .WithMany()
                  .HasForeignKey(ci => ci.ProductId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<AuditLog>(entity =>
        {
            entity.HasIndex(a => new { a.EntityType, a.EntityId });
            entity.HasIndex(a => a.CreatedAt);
        });

        modelBuilder.Entity<ScheduledProcess>(entity =>
        {
            entity.HasIndex(p => p.Code).IsUnique();
        });

        modelBuilder.Entity<BackupFile>(entity =>
        {
            entity.HasIndex(b => b.FileName).IsUnique();
            entity.HasIndex(b => b.CreatedAt);
        });

        modelBuilder.Entity<ProcessExecutionLog>(entity =>
        {
            entity.HasIndex(l => l.ProcessCode);
            entity.HasIndex(l => l.StartedAt);
            entity.HasOne(l => l.Process)
                  .WithMany()
                  .HasForeignKey(l => l.ProcessCode)
                  .HasPrincipalKey(p => p.Code)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        // ===== Tesoreria Cafe (Fase 1, 2026-05-12) =====
        modelBuilder.Entity<CafeCaja>(entity =>
        {
            entity.HasIndex(c => c.Nombre).IsUnique();
        });

        modelBuilder.Entity<CafeCheque>(entity =>
        {
            entity.HasIndex(c => c.Estado);
            entity.HasIndex(c => c.FechaVencimiento);
            entity.HasOne(c => c.ClienteOrigen)
                  .WithMany()
                  .HasForeignKey(c => c.ClienteOrigenId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<CafeCobranza>(entity =>
        {
            entity.HasIndex(c => c.Numero).IsUnique();
            entity.HasIndex(c => c.ClienteId);
            entity.HasIndex(c => c.Fecha);
            entity.HasOne(c => c.Cliente)
                  .WithMany()
                  .HasForeignKey(c => c.ClienteId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<CafeCobranzaComprobante>(entity =>
        {
            entity.HasOne(c => c.Cobranza)
                  .WithMany(p => p.Comprobantes)
                  .HasForeignKey(c => c.CobranzaId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(c => c.Venta)
                  .WithMany()
                  .HasForeignKey(c => c.VentaId)
                  .OnDelete(DeleteBehavior.Restrict);
            // 2026-10-06: cuota de maquina financiada. En la base no hay FK (la columna se agrego a mano).
            entity.HasOne(c => c.Comodato)
                  .WithMany()
                  .HasForeignKey(c => c.ComodatoId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<CafeCobranzaMedio>(entity =>
        {
            entity.HasOne(c => c.Cobranza)
                  .WithMany(p => p.Medios)
                  .HasForeignKey(c => c.CobranzaId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(c => c.Caja)
                  .WithMany()
                  .HasForeignKey(c => c.CajaId)
                  .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(c => c.Cheque)
                  .WithMany()
                  .HasForeignKey(c => c.ChequeId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<CafePagoProveedor>(entity =>
        {
            entity.HasIndex(p => p.Numero).IsUnique();
            entity.HasIndex(p => p.ProveedorId);
            entity.HasOne(p => p.Proveedor)
                  .WithMany()
                  .HasForeignKey(p => p.ProveedorId)
                  .OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<CafePagoProveedorComprobante>(entity =>
        {
            entity.HasOne(c => c.Pago)
                  .WithMany(p => p.Comprobantes)
                  .HasForeignKey(c => c.PagoId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(c => c.Compra)
                  .WithMany()
                  .HasForeignKey(c => c.CompraId)
                  .OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<CafePagoProveedorMedio>(entity =>
        {
            entity.HasOne(c => c.Pago)
                  .WithMany(p => p.Medios)
                  .HasForeignKey(c => c.PagoId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(c => c.Caja)
                  .WithMany()
                  .HasForeignKey(c => c.CajaId)
                  .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(c => c.Cheque)
                  .WithMany()
                  .HasForeignKey(c => c.ChequeId)
                  .OnDelete(DeleteBehavior.Restrict);
        });
    }
}
