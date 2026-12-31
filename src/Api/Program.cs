using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Api.BackgroundJobs;
using Api.Controllers;
using Api.Data;
using Api.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using Microsoft.OpenApi.Models;
using Fido2NetLib;

var builder = WebApplication.CreateBuilder(args);

// Database
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection"),
        sql => sql
            .CommandTimeout(180)   // 2026-06-11: 180s para queries pesadas de /api/meli/items con sync configs
            // 2026-08-15: reintentos automáticos ante errores PASAJEROS de conexión. Al publicar, la
            // base queda ocupada (arranca el script de init, hay varias apps pegándole a la vez) y una
            // consulta puede irse de tiempo. Antes eso reventaba la API entera al arrancar: se moría,
            // Docker la reiniciaba, y el frontend nunca levantaba -> el sistema quedaba caído.
            .EnableRetryOnFailure(maxRetryCount: 6, maxRetryDelay: TimeSpan.FromSeconds(10), errorNumbersToAdd: null)));

// Authentication
var jwtSecret = builder.Configuration["Jwt:Secret"];
if (string.IsNullOrWhiteSpace(jwtSecret))
    throw new InvalidOperationException("JWT Secret no configurado. Definir JWT_SECRET en el archivo .env (minimo 32 caracteres).");
if (jwtSecret.Length < 32)
    throw new InvalidOperationException("JWT Secret demasiado corto. Debe tener al menos 32 caracteres.");

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
if (string.IsNullOrWhiteSpace(connectionString))
    throw new InvalidOperationException("ConnectionString no configurada. Revisar SQL_SA_PASSWORD en .env.");

builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
})
.AddJwtBearer(options =>
{
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidateAudience = true,
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,
        ValidIssuer = builder.Configuration["Jwt:Issuer"],
        ValidAudience = builder.Configuration["Jwt:Audience"],
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSecret)),
        ClockSkew = TimeSpan.Zero
    };

    // Permitir leer el JWT desde la cookie httpOnly ademas del header Authorization.
    // Esto evita que el frontend tenga que guardar el token en localStorage (riesgo XSS).
    options.Events = new JwtBearerEvents
    {
        OnMessageReceived = context =>
        {
            if (string.IsNullOrEmpty(context.Token)
                && context.Request.Cookies.TryGetValue(AuthController.AccessTokenCookieName, out var cookieToken)
                && !string.IsNullOrEmpty(cookieToken))
            {
                context.Token = cookieToken;
            }
            return Task.CompletedTask;
        },

        // 2026-09-17 — El pase ya no vale solo por estar firmado: tiene que seguir vivo en la lista
        // de sesiones. Esto es lo que permite cerrarle la sesion a alguien a distancia y lo que hace
        // que poner un usuario en "Inactivo" lo saque en el momento (antes seguia adentro 24 h).
        //
        // Un pase SIN numero (jti) es de antes de este cambio: se rechaza, y esa persona vuelve a
        // poner usuario y clave una vez. Es a proposito: un pase que no se puede cortar no sirve.
        OnTokenValidated = async context =>
        {
            // Se lee del token en crudo y no de los claims, porque ASP.NET renombra varios claims al
            // vuelo y el jti podria no llamarse "jti" del otro lado.
            // OJO: en .NET 8 el token que llega aca es un JsonWebToken, NO un JwtSecurityToken (el
            // handler cambio). Se prueban los dos: con uno solo, TODAS las sesiones rebotaban.
            var jti = (context.SecurityToken as Microsoft.IdentityModel.JsonWebTokens.JsonWebToken)?.Id
                      ?? (context.SecurityToken as System.IdentityModel.Tokens.Jwt.JwtSecurityToken)?.Id
                      ?? context.Principal?.FindFirst(JwtRegisteredClaimNames.Jti)?.Value;

            if (string.IsNullOrEmpty(jti))
            {
                context.Fail("Sesion sin numero (pase viejo): hay que volver a entrar.");
                return;
            }

            var sesiones = context.HttpContext.RequestServices.GetRequiredService<SesionesService>();
            var viva = await sesiones.EstaVivaAsync(jti, SesionesService.IpDe(context.HttpContext));
            if (!viva)
            {
                context.Fail("La sesion fue cerrada.");
                return;
            }

            // Dejarlo a mano en un claim nuestro: "jti" a secas puede venir renombrado, y los
            // controladores necesitan saber CUAL es su propia sesion (para "salir", por ejemplo).
            (context.Principal!.Identity as System.Security.Claims.ClaimsIdentity)
                ?.AddClaim(new System.Security.Claims.Claim(SesionesService.ClaimJti, jti));
        }
    };
});

builder.Services.AddAuthorization();

// Forwarded headers: detras de Caddy/Nginx la IP real viene en X-Forwarded-For.
// Sin esto, el rate limiter ve la IP del proxy (siempre la misma) y limita a todos juntos.
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    // Confiar en cualquier proxy interno (estamos siempre detras de uno en Docker).
    options.KnownNetworks.Clear();
    options.KnownProxies.Clear();

    // 2026-09-17 — CUANTOS INTERMEDIARIOS HAY ADELANTE. Esto no es un detalle: por default
    // ASP.NET cuenta UNO solo, y en produccion hay DOS (Caddy -> nginx -> API). Con el default,
    // la IP que quedaba registrada era la del nginx interno (172.19.0.x) en vez de la de la
    // persona. Sintoma visible: en "Sesiones abiertas" todos salian desde el mismo numero raro y
    // siempre como "Afuera". Y peor, sin ruido: el limite de 5 intentos de login por minuto
    // quedaba compartido por TODOS, porque para la API todos venian de la misma IP.
    //
    // Desarrollo tiene un solo intermediario (nginx), asi que el default alcanza. El numero se
    // configura por entorno con FORWARDED_PROXY_COUNT (ForwardedHeaders__ProxyCount).
    //
    // ⚠ No conviene poner un numero mas alto que la cantidad real de intermediarios: de mas,
    // empieza a leer lo que mando el navegador, que se puede falsificar.
    options.ForwardLimit = builder.Configuration.GetValue<int?>("ForwardedHeaders:ProxyCount") ?? 1;
});

// Rate limiting para /api/auth/login: 5 intentos por minuto por IP.
// Bloquea brute-force sin afectar uso normal.
builder.Services.AddRateLimiter(options =>
{
    options.AddPolicy("login", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "anonymous",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
    // 2026-11-10: la clave del día del celu del depósito no se puede probar de a miles.
    options.AddPolicy("clave-celu", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "anonymous",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
});

// 2026-06-03: Fido2 (WebAuthn) - huella biometrica para fichador
builder.Services.AddMemoryCache();
builder.Services.AddFido2(options =>
{
    options.ServerDomain = builder.Configuration["WebAuthn:ServerDomain"] ?? "app.palanica.com.ar";
    options.ServerName = builder.Configuration["WebAuthn:ServerName"] ?? "Inter Vent Fichador";
    options.Origins = (builder.Configuration["WebAuthn:Origins"] ?? "https://app.palanica.com.ar,http://localhost:3000")
        .Split(',').Select(s => s.Trim()).ToHashSet();
    options.TimestampDriftTolerance = 300000;
});

// Services
// 2026-08-06: SignalR para PRESENCIA en la bandeja de WhatsApp (quién mira/escribe cada chat, en vivo,
// para no pisarse entre agentes). Estado en memoria (singleton) + barredora de expirados. NO toca envío.
builder.Services.AddSignalR();
builder.Services.AddSingleton<Api.Hubs.PresenceTracker>();
// 2026-08-18: aviso en vivo de mensajes de WhatsApp (para que el celu no tenga que preguntar cada 12 s).
builder.Services.AddSingleton<Api.Services.WaLiveNotifier>();
// 2026-09-09: el aviso que le tapa la pantalla a Deposito (@ojo / 🔴 y el boton de la oficina).
builder.Services.AddScoped<Api.Services.AvisoDepositoService>();
// 2026-08-18: avisos de WhatsApp con la pantalla cerrada (Web Push).
builder.Services.AddScoped<Api.Services.WaPushService>();
builder.Services.AddHostedService<Api.Hubs.PresenceSweeper>();
builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<SesionesService>();
// 2026-09-17: ciudad aproximada a partir de la IP, con base propia en el servidor (no se le manda
// el numero de conexion de nadie a ninguna empresa de afuera). El lector se comparte (singleton)
// porque abrir el archivo en cada pedido seria carisimo; el robot la renueva una vez por mes.
builder.Services.AddSingleton<GeoIpService>();
// 2026-11-10: clave del día del celu del depósito (/depo, stock ideal, preparación).
builder.Services.AddSingleton<ClaveDiaCeluService>();
builder.Services.AddHostedService<GeoIpDownloader>();
builder.Services.AddScoped<TwilioWhatsAppService>();
builder.Services.AddScoped<MetaWhatsAppService>();
builder.Services.AddScoped<InstagramDmService>();
builder.Services.AddScoped<WhatsAppOutboundService>();
builder.Services.AddScoped<WhatsAppEmpleadoBotService>();
builder.Services.AddScoped<WhatsAppPagoBotService>();
builder.Services.AddScoped<WhatsAppRedirigidaBotService>();
builder.Services.AddScoped<UserService>();
builder.Services.AddScoped<RoleService>();
builder.Services.AddScoped<IntegrationService>();
builder.Services.AddScoped<GoogleDriveService>();
builder.Services.AddHttpClient();
builder.Services.AddScoped<GoogleRoutesService>();
builder.Services.AddScoped<VentaMapeoService>();
builder.Services.AddScoped<AlqMapeoService>();
builder.Services.AddScoped<RepartidorEscaneoService>();
builder.Services.AddScoped<VisitaMapeoService>();
// Un solo lugar que sabe si una parada ya se entregó (lo usan el mapa y el dashboard, así los
// números de las dos pantallas siempre coinciden).
builder.Services.AddScoped<MapeoEntregasService>();
// 2026-09-04: cuenta solo los viajes del repartidor que cobra por entrega (Nacho).
builder.Services.AddScoped<ViajesAutoService>();
// Un solo lugar que lleva lo que se asigna en el mapa al celular del repartidor (ventas, alquileres
// y ME1). Sin esto, elegir los choferes por zona armaba la ruta pero no le cargaba nada al celu.
builder.Services.AddScoped<MapeoAsignacionService>();
builder.Services.AddScoped<VisitaReciboPdfService>();
builder.Services.AddScoped<MeliAccountService>();
builder.Services.AddScoped<ArcaAccountService>();
builder.Services.AddSingleton<ArcaScrapingService>();
builder.Services.AddScoped<GaliciaAccountService>();
builder.Services.AddSingleton<GaliciaScrapingService>();
builder.Services.AddScoped<ExtractoBancoImportService>();
builder.Services.AddScoped<ImpuestosService>(); // 17/11/2026 impuestos / VEP
builder.Services.AddScoped<PagosProgramadosService>(); // 17/11/2026 pagos programados todos los meses + cruce banco
builder.Services.AddScoped<ChequesBancoImportService>();
builder.Services.AddScoped<GaliciaSyncService>();
builder.Services.AddScoped<ShellAccountService>();
builder.Services.AddSingleton<ShellScrapingService>();
builder.Services.AddScoped<ShellSyncService>();
builder.Services.AddScoped<ShellCargasService>();
builder.Services.AddScoped<FlotaService>();
// 2026-10-29: ventanita de bienvenida. Para sumar un bloque nuevo: otra clase en BienvenidaService.cs + una línea acá.
builder.Services.AddScoped<BienvenidaService>();
builder.Services.AddScoped<IBienvenidaBloque, BienvenidaBloqueTraerBancos>();
builder.Services.AddScoped<IBienvenidaBloque, BienvenidaBloqueHoy>();
builder.Services.AddScoped<IBienvenidaBloque, BienvenidaBloqueRecordatorios>();
builder.Services.AddScoped<MpAccountService>();
// 2026-11-18: Facturas recibidas — compras MeLi como comprador + descripción de pagos MP (solo lectura, en memoria).
builder.Services.AddScoped<ComprasPagosOrigenService>();
builder.Services.AddScoped<MpSyncService>();
// 2026-07-10: cámaras EZVIZ (API oficial). Config en /integraciones/camaras.
builder.Services.AddScoped<EzvizAccountService>();
builder.Services.AddScoped<EzvizService>();
// 2026-07-10: bot de Telegram (avisos al celu + consultas). Config en /integraciones/telegram.
builder.Services.AddScoped<TelegramAccountService>();
builder.Services.AddScoped<TelegramService>();
builder.Services.AddHostedService<TelegramPollerService>();
builder.Services.AddScoped<MpPagosService>();
builder.Services.AddScoped<MpLinksService>();
builder.Services.AddScoped<MpReportesService>();
builder.Services.AddScoped<ArcaWebserviceAccountService>();
builder.Services.AddSingleton<ArcaWsTokenCache>();
builder.Services.AddScoped<ArcaWsService>();
builder.Services.AddScoped<ArcaInvoiceService>();
builder.Services.AddScoped<ArcaPadronService>();
builder.Services.AddSingleton<ArcaInvoicePdfService>();
builder.Services.AddScoped<ArcaEmisorService>();
builder.Services.AddScoped<CafeCotizacionPdfService>();
builder.Services.AddScoped<CafeRotuloPdfService>();
builder.Services.AddScoped<AlqReservaPdfService>();
builder.Services.AddScoped<CafeComodatoPdfService>();
builder.Services.AddScoped<CafeReciboVisitaCobranzaPdfService>();
builder.Services.AddScoped<CobranzaVisitaService>();
builder.Services.AddScoped<CafeListaPreciosPdfService>();
builder.Services.AddScoped<CafePedidoProveedorPdfService>();
builder.Services.AddScoped<CafeFichaTecnicaPdfService>();
builder.Services.AddScoped<CafeListaCustomPdfService>();
// 17/09/2026: el reporte de la cuenta del repartidor (PDF para él, PDF y Excel para la oficina).
builder.Services.AddScoped<ViajesCuentaReporteService>();
builder.Services.AddScoped<ContabiliumService>();
builder.Services.AddScoped<ContabiliumImportService>();
builder.Services.AddScoped<CloneContabiliumService>();
builder.Services.AddScoped<OemWebScrapingService>();
builder.Services.AddSingleton<OemMassiveScrapeState>();
builder.Services.AddScoped<MeliStockSyncService>();
builder.Services.AddScoped<MeliCafePricePushService>();
builder.Services.AddScoped<MeliStockPushService>();
builder.Services.AddScoped<MeliPausadasAlertaService>(); // 2026-11-23: alertas de pausadas con stock (centro de la pantalla)
// 2026-05-30: push event-driven de PRECIO (paralelo al de stock).
builder.Services.AddScoped<MeliPricePushService>();
builder.Services.AddScoped<MeliListingTypeService>();
builder.Services.AddScoped<MeliPublicacionesV2Service>();
builder.Services.AddScoped<MeliClonService>();
builder.Services.AddScoped<MeliMedidasService>();
builder.Services.AddScoped<MeliAccionesLoteService>();
builder.Services.AddScoped<MeliFotosService>();
builder.Services.AddScoped<FotoProductoService>(); // 2026-11-16: una sola regla de foto de producto
builder.Services.AddScoped<MeliDescripcionService>();
builder.Services.AddScoped<MeliPrecioManualService>();
builder.Services.AddScoped<MeliCuotasService>();
// 2026-08-27: Excel editable de publicaciones (bajar → editar → vista previa → aplicar).
builder.Services.AddScoped<MeliPublicacionesExcelService>();
// 2026-08-27: pausar y activar desde la fila (el cartelito Activa/Pausada se toca).
builder.Services.AddScoped<MeliEstadoService>();
// 2026-11-12: dar de baja un producto pausa sus publicaciones de MeLi (y opcionalmente stock en 0).
builder.Services.AddScoped<ProductoBajaService>();
// 2026-08-31: promociones — saber qué publicaciones venden con descuento (el margen dependía de esto).
builder.Services.AddScoped<MeliPromocionesService>();
builder.Services.AddScoped<MeliPisoMasivoService>();
builder.Services.AddScoped<MeliFullStockSyncService>();
builder.Services.AddHostedService<MeliAutoSyncBackgroundService>();
// 2026-11-29: Tienda web (frikaf.com.ar): catálogo con precios que se actualizan solos cada noche.
builder.Services.AddScoped<TiendaWebService>();
builder.Services.AddHostedService<TiendaWebBackgroundService>();
// 2026-07-08: trae los envios ME1 (manuales) solos cada 1 hora, ultimos 30 dias.
builder.Services.AddHostedService<Me1AutoSyncBackgroundService>();
builder.Services.AddHostedService<MeliDevolucionesBackgroundService>();   // 2026-12-02: junta devoluciones MeLi y las actualiza cada 30 min
builder.Services.AddHostedService<MeliPosventaBackgroundService>();   // 2026-12-31: mensajes sin responder y reclamos MeLi, cada 3 min
builder.Services.AddHostedService<Me1AvisosBackgroundService>();   // 2026-11-18: En camino / Salió a distribución automáticos (ME1)
// 2026-09-03: arma solo el mapa de MAÑANA con los envios que MeLi promete para mañana.
// ARRANCA APAGADO: mira la clave 'mapeo.autoarmar.activo' en AppSettings cada vuelta.
builder.Services.AddHostedService<MapeoAutoArmarBackgroundService>();
builder.Services.AddHostedService<MeliClientesBackgroundService>();
builder.Services.AddHostedService<GaliciaAutoSyncBackgroundService>();
builder.Services.AddHostedService<ShellAutoSyncBackgroundService>();
builder.Services.AddHostedService<MpAutoSyncBackgroundService>();
builder.Services.AddHostedService<MpCobrosAutoService>();
// 2026-07-10: motor de alertas configurables ("Mis Alertas"). Revisa las reglas cada 5 min.
builder.Services.AddHostedService<MisAlertasBackgroundService>();
// 2026-09-02: arma sola la lista de "para pedir" (productos por debajo del stock ideal). Cada 10 min.
builder.Services.AddScoped<StockFaltantesService>();
builder.Services.AddHostedService<StockFaltantesBackgroundService>();
// 2026-08-13: avisos de cierre de ventana de WhatsApp (24hs). Vigila las conversaciones abiertas
// y avisa (al equipo o al cliente) cuando falta poco para que se cierre la ventana. Revisa cada 2 min.
builder.Services.AddHostedService<AvisoVentanaBackgroundService>();
// 2026-07-22: resumen diario por Telegram de lo que debe cada cliente (cuenta corriente), 08:00 ART.
builder.Services.AddScoped<CafeSaldosService>();
builder.Services.AddScoped<RepetidosService>();   // 16/12/2026: aviso de cobro o cliente repetido
// 2026-08-31: motor de la pantalla "Panorama" (las 4 patas del negocio en una sola vista).
builder.Services.AddScoped<PanoramaService>();
builder.Services.AddScoped<VisitasPaginasService>();
builder.Services.AddScoped<MeliReputacionService>();
builder.Services.AddScoped<DeudoresDiarioNotifier>();
builder.Services.AddHostedService<DeudoresDiarioService>();
// 2026-07-23: resumen financiero de la mañana por Telegram (Galicia + Shell + cheques), 08:00 ART.
builder.Services.AddScoped<ResumenFinancieroNotifier>();
builder.Services.AddHostedService<ResumenFinancieroDiarioService>();
// 2026-07-23: Centro de Automatizaciones — despachador multi-canal (campanita/Telegram/WhatsApp/correo)
builder.Services.AddScoped<AutoAvisoSender>();
builder.Services.AddHostedService<MeliCodigoColectaBackgroundService>();
builder.Services.AddSingleton<ComprasAfipRobot>(); // 18/11/2026 facturas de ARCA a las 7 + Traer ahora
builder.Services.AddHostedService<ComprasAfipDiarioService>();
builder.Services.AddHostedService<PagosProgramadosBackgroundService>(); // 17/11/2026
builder.Services.AddHostedService<ImpuestosBackgroundService>(); // 17/11/2026 lee VEP de la contadora + cruza con Galicia
// 2026-06-12: reactivado. Solo LECTURA informativa: pobla Cafe_StockPorDeposito[Full MeLi]
// con lo que MeLi reporta en su bodega. No toca stock propio (9 de Abril) ni pushes.
// Lo usan /cafe/stock-comparado, /cafe/stock-masivo y el cartelito "Stock Full" de la ficha.
builder.Services.AddHostedService<MeliFullStockSyncBackgroundService>();
builder.Services.AddHostedService<MeliStockPushBackgroundService>();
// 2026-11-04: nota "📅 VENCE → … Sacar el que vence …" en las órdenes de MeLi (solo producción)
builder.Services.AddHostedService<MeliVencimientoNotasService>();
builder.Services.AddHostedService<MeliPricePushBackgroundService>();
// 2026-09-28: cuánto deja cada venta de MeLi (lee el pago de Mercado Pago de cada orden)
builder.Services.AddScoped<MeliOrderFinanzasService>();
builder.Services.AddHostedService<MeliOrderFinanzasBackgroundService>();
// 2026-08-25: refresco nocturno de comisiones (03:00 ARG) — sin datos frescos, los márgenes mienten.
builder.Services.AddHostedService<MeliComisionesNocturnoService>();
// 2026-10-07: re-consulta comisión/envío al cambiar precio, tipo o cuotas (al toque, 1 min y 5 min).
builder.Services.AddSingleton<MeliComisionRefrescoService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<MeliComisionRefrescoService>());
// 2026-08-25: vigilante de margen (04:00 ARG) — avisa las que caen abajo del 50%, no toca precios.
builder.Services.AddHostedService<MeliMargenVigilanteService>();
// 2026-09-26: relee de noche comisión + envío de todas las activas y avisa si MeLi cambió el envío.
builder.Services.AddHostedService<MeliEnviosNocturnoService>();
// 2026-11-06: si MeLi pasa sola una publi de me1 a me2, la vuelve a me1 y avisa (interruptor meli.guardian_me1.enabled)
builder.Services.AddHostedService<MeliEnvioMe1GuardianService>();
builder.Services.AddHostedService<ContabiliumNightlySnapshotService>();
builder.Services.AddScoped<CafePreciosFuturosService>();
builder.Services.AddHostedService<CafePreciosFuturosBackgroundService>();
// 2026-07-06: limpieza diaria de adjuntos viejos del chat (default 30 días, config en AppSettings)
builder.Services.AddHostedService<Api.BackgroundJobs.ChatAdjuntosCleanupService>();
builder.Services.AddScoped<QrRepartidorService>();
builder.Services.AddScoped<CafeReciboCobranzaPdfService>();
// 2026-06-22: Recibo de entrega PDF (cuando el repartidor confirma entrega)
builder.Services.AddScoped<CafeReciboEntregaPdfService>();
builder.Services.AddScoped<Me1ReciboEntregaPdfService>();
// 2026-07-31: PDF del listado de ruta del Mapeo (Descargar / Compartir ruta)
builder.Services.AddScoped<MapeoRutaPdfService>();
builder.Services.AddScoped<HojaDeRutaService>();   // 02/12/2026: hoja de ruta impresa del repartidor
// 2026-06-22: CafeVentasController registrado en DI para poder reusar GenerarPdfBytesAsync/BuildPdfFilename
// desde WhatsAppTwilioController (Fase 2.5 adjuntos: mandar factura/cotizacion por WhatsApp).
// Solo los metodos publicos GenerarPdfBytesAsync/BuildArcaPdf/HydrateCfgFromEmisorAsync se llaman como service.
builder.Services.AddScoped<Api.Controllers.CafeVentasController>();

// 2026-08-20: envío del comprobante al cliente (mail / WhatsApp) + robot de la cola que lo
// manda N minutos después de emitir, para dar tiempo a corregir la venta antes de que salga.
builder.Services.AddScoped<EnvioComprobanteService>();
// 2026-08-24: manda al cliente el recibo del pago + como le queda la cuenta (mail / WhatsApp).
builder.Services.AddScoped<EnvioReciboCobranzaService>();
builder.Services.AddHostedService<EnvioComprobanteBackgroundService>();
// 2026-08-26: mensajes de WhatsApp agendados para salir mas tarde ("escribile a la tarde") +
// el robot que cada minuto manda los que ya cumplieron la hora.
builder.Services.AddScoped<WhatsAppProgramadosService>();
builder.Services.AddHostedService<WhatsAppProgramadosBackgroundService>();
// 2026-11-26: telefono (central de internos): estado, llamar y leer, y el robot de mensajes programados.
builder.Services.AddScoped<TelefonoCentralService>();
builder.Services.AddHostedService<TelefonoMensajesBackgroundService>();
// 2026-09-29: plan de bonificación por cliente + avisos por WhatsApp a los internos (Gabriel).
builder.Services.AddScoped<CafeBonificacionService>();
builder.Services.AddScoped<ClienteAvisosWaService>();
builder.Services.AddHostedService<AvisosDeudaBackgroundService>();
// 2026-07-23: CafeListasCustomController en DI para mandar listas de precios por el chat WhatsApp
builder.Services.AddScoped<Api.Controllers.CafeListasCustomController>();
// 2026-08-05: AlqReservasController y VisitasController en DI para adjuntar reservas de alquiler
// y recibos de visita por el chat WhatsApp (reusan su PDF via GenerarPdfBytesAsync/GenerarReciboPdfBytesAsync).
builder.Services.AddScoped<Api.Controllers.AlqReservasController>();
builder.Services.AddScoped<Api.Controllers.VisitasController>();
// 2026-09-30: respaldo automático de TODOS los comprobantes en Google Drive (Facturas, X, presupuestos,
// recibos, alquileres, comodatos). Cobranzas y Comodatos en DI para reusar el PDF de su botón Descargar.
builder.Services.AddScoped<Api.Controllers.CafeCobranzasController>();
builder.Services.AddScoped<Api.Controllers.CafeComodatosController>();
builder.Services.AddScoped<DriveRespaldoService>();
builder.Services.AddHostedService<DriveRespaldoBackgroundService>();
// 2026-08-06: CafeClientesController + VentaAvisoWhatsAppService para el AVISO DE VENTA a internos
// (mensajito con botones al emitir → comprobante / cuenta corriente / detalle). El aviso lo usan el
// endpoint de emisión (WhatsAppTwilioController) y el webhook (para atender el botón).
builder.Services.AddScoped<Api.Controllers.CafeClientesController>();
builder.Services.AddScoped<VentaAvisoWhatsAppService>();
builder.Services.AddScoped<MeliOrderService>();
builder.Services.AddScoped<MeliLabelService>();
builder.Services.AddScoped<MeliEtiquetaMe1Service>();   // 2026-09-24: etiqueta propia de los envíos ME1
builder.Services.AddScoped<MeliItemService>();
builder.Services.AddScoped<MeliQuestionService>();
builder.Services.AddScoped<MeliShipmentService>();
builder.Services.AddScoped<DevolucionProveedorService>();   // 2026-12-30: Stock → Devolver a Colombraro
builder.Services.AddScoped<MeliDevolucionesService>();   // 2026-12-02: Stock → Vuelven al depósito
builder.Services.AddScoped<MeliPosventaService>();   // 2026-12-31: Posventa MeLi
builder.Services.AddScoped<Me1AvisosService>();   // 2026-11-18: avisos de estado ME1 a MeLi
builder.Services.AddScoped<MeliClientesService>();
builder.Services.AddSingleton<FacturaQrService>();
builder.Services.AddScoped<FacturasEmailService>();
builder.Services.AddScoped<ContadoraService>();
builder.Services.AddScoped<MeliFacturacionPropiaService>(); // 30/12/2026: facturar ventas MeLi desde Órdenes
builder.Services.AddScoped<ProveedorCtaCteService>();
builder.Services.AddSingleton<ContadoraAutoBackfillService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ContadoraAutoBackfillService>());
builder.Services.AddScoped<ContabiliumStagingService>();
builder.Services.AddScoped<CafeKitService>();
builder.Services.AddScoped<ContabiliumCotejoService>();
builder.Services.AddScoped<AuditLogService>();
builder.Services.AddScoped<ScheduledProcessService>();
builder.Services.AddScoped<ProductService>();
builder.Services.AddScoped<PricingService>();
builder.Services.AddScoped<SupplierService>();
builder.Services.AddScoped<BrandService>();
builder.Services.AddScoped<ClientService>();
builder.Services.AddScoped<CustomerTierService>();
builder.Services.AddScoped<ComboService>();
builder.Services.AddScoped<StockBatchService>();
builder.Services.AddScoped<StockMovementService>();
builder.Services.AddScoped<CafeStockLogger>();
builder.Services.AddScoped<StockReservaService>();
builder.Services.AddScoped<MeliReactivacionService>();
builder.Services.AddScoped<MeliCambioDetectadoService>();
builder.Services.AddScoped<WhatsAppPedidoService>();
builder.Services.AddHostedService<WhatsAppPedidosPollerService>();
builder.Services.AddScoped<SaleService>();
builder.Services.AddScoped<TreasuryService>();
builder.Services.AddScoped<EmployeeService>();
builder.Services.AddScoped<PayrollService>();
builder.Services.AddScoped<FiscalLookupService>();
builder.Services.AddScoped<GoogleMapsLinkResolverService>();
builder.Services.AddScoped<SurfaceClassifierService>();
builder.Services.AddScoped<QuotesService>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<BulkImportService>();
builder.Services.AddScoped<AiService>();
builder.Services.AddSingleton<SyncProgressService>();
builder.Services.AddSingleton<WhatsAppService>();
builder.Services.AddSingleton<GastosGrupoService>(); // 16/12/2026 gastos del grupo de WhatsApp Web
builder.Services.AddHostedService<GastosGrupoAutoService>(); // 17/12/2026 lo lee solo cada 1 hora (8 a 21)
builder.Services.AddSingleton<PedidosGrupoService>(); // 21/12/2026 grupo de pedidos (Osmar) en Nueva venta y Depósito
builder.Services.AddHostedService(sp => sp.GetRequiredService<PedidosGrupoService>());
builder.Services.AddScoped<PedidoGrupoSugeridorService>(); // 22/12/2026 botón Sugerir: mensaje del grupo → renglones para aceptar
builder.Services.AddScoped<FileStorageService>();
builder.Services.AddScoped<BackupService>();
builder.Services.AddScoped<VaultService>();
builder.Services.AddScoped<AssistantService>();

// Permitir subidas grandes para Archivos (2 GB)
builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = 2L * 1024 * 1024 * 1024;
    options.ValueLengthLimit = int.MaxValue;
    options.MultipartHeadersLengthLimit = int.MaxValue;
});

// Background Jobs
builder.Services.AddSingleton<IScheduledJob, SyncMeliOrdersJob>();
builder.Services.AddSingleton<IScheduledJob, SyncMeliItemsJob>();
builder.Services.AddSingleton<IScheduledJob, SyncMeliQuestionsJob>();
builder.Services.AddSingleton<IScheduledJob, ProcessOrderStockJob>();
builder.Services.AddSingleton<IScheduledJob, BackupDatabaseJob>();
builder.Services.AddHostedService<ProcessSchedulerService>();

// CORS
// En produccion solo se aceptan los origenes definidos en CORS_ALLOWED_ORIGINS
// (lista separada por coma). En desarrollo, si la variable esta vacia, se cae a
// localhost para que la experiencia de dev no requiera configuracion extra.
// Importante: AllowCredentials() es necesario para que las cookies httpOnly
// (donde vive el JWT) se envien con cada request cross-origin.
var corsAllowedOrigins = (builder.Configuration["Cors:AllowedOrigins"]
                         ?? Environment.GetEnvironmentVariable("CORS_ALLOWED_ORIGINS")
                         ?? string.Empty)
    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

if (corsAllowedOrigins.Length == 0 && builder.Environment.IsDevelopment())
{
    corsAllowedOrigins = new[]
    {
        "http://localhost:3000",
        "http://127.0.0.1:3000"
    };
}

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        if (corsAllowedOrigins.Length > 0)
        {
            policy.WithOrigins(corsAllowedOrigins)
                  .AllowAnyHeader()
                  .AllowAnyMethod()
                  .AllowCredentials();
        }
        // Si no hay origenes configurados (ej. produccion sin la env definida),
        // CORS queda cerrado a proposito: la app sigue funcionando para requests
        // del mismo origen (sirve mediante el reverse proxy).
    });
});

// Controllers + JSON
builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        options.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
    });

// Swagger
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    // Nombres unicos por clase: hay varios controllers con clases internas del mismo nombre.
    options.CustomSchemaIds(Api.SwaggerSchemaIds.For);

    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Template API",
        Version = "v1"
    });

    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "Enter your JWT token"
    });

    options.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference
                {
                    Type = ReferenceType.SecurityScheme,
                    Id = "Bearer"
                }
            },
            Array.Empty<string>()
        }
    });
});

// Increase request body size for base64 photo uploads
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 2L * 1024 * 1024 * 1024);

var app = builder.Build();

// Seed del admin:
// - Si el hash es el placeholder del init.sql (primer arranque) o un hash invalido,
//   setear la clave desde DEFAULT_ADMIN_PASSWORD.
// - Si el admin ya tiene un hash BCrypt valido (o sea, la clave se cambio o ya se
//   seteo antes), NO se toca aunque DEFAULT_ADMIN_PASSWORD siga definida en .env.
// - Si se necesita forzar un reseteo (ej. olvido de clave), setear FORCE_RESET_ADMIN_PASSWORD=true.
// 2026-08-15: ESPERAR A QUE LA BASE ESTE LISTA antes de tocarla.
// Al publicar, la base queda ocupada (corre el script de init, hay varias apps pegandole) y la
// primera consulta se iba de tiempo. Como el bloque de abajo no tenia red de contencion, esa
// excepcion mataba la API entera: Docker la reiniciaba, y el frontend -que espera a que la API
// este sana- nunca arrancaba, asi que el sistema quedaba CAIDO. Medido dos veces el 15/08.
// Ahora esperamos hasta 2 minutos a que conteste, y si igual no contesta seguimos arrancando:
// la API prende, sirve, y estas tareas de arranque (que son idempotentes) se rehacen al proximo
// reinicio. Mejor arriba sin sembrar que muerta.
{
    using var scopeWait = app.Services.CreateScope();
    var dbWait = scopeWait.ServiceProvider.GetRequiredService<AppDbContext>();
    var logWait = scopeWait.ServiceProvider.GetRequiredService<ILogger<Program>>();
    var reloj = System.Diagnostics.Stopwatch.StartNew();
    while (reloj.Elapsed < TimeSpan.FromMinutes(2))
    {
        try { if (await dbWait.Database.CanConnectAsync()) break; }
        catch (Exception ex) { logWait.LogWarning("Esperando a la base... ({Msg})", ex.Message); }
        await Task.Delay(TimeSpan.FromSeconds(3));
    }
}

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    var admin = await db.Users.FirstOrDefaultAsync(u => u.Username == "admin");
    if (admin is not null)
    {
        var defaultAdminPassword = Environment.GetEnvironmentVariable("DEFAULT_ADMIN_PASSWORD");
        var forceReset = string.Equals(Environment.GetEnvironmentVariable("FORCE_RESET_ADMIN_PASSWORD"), "true", StringComparison.OrdinalIgnoreCase);

        var hashIsInvalid = string.IsNullOrWhiteSpace(admin.PasswordHash)
                            || admin.PasswordHash == "placeholder"
                            || !admin.PasswordHash.StartsWith("$2", StringComparison.Ordinal);

        if (hashIsInvalid || forceReset)
        {
            if (string.IsNullOrWhiteSpace(defaultAdminPassword))
            {
                logger.LogWarning("El admin no tiene clave valida y DEFAULT_ADMIN_PASSWORD no esta definida. El login no va a funcionar hasta configurarla.");
            }
            else
            {
                admin.PasswordHash = BCrypt.Net.BCrypt.HashPassword(defaultAdminPassword);
                await db.SaveChangesAsync();
                logger.LogInformation("Clave del admin {Action} desde DEFAULT_ADMIN_PASSWORD.", forceReset ? "reseteada" : "inicializada");
            }
        }
    }
}

// Inicializar la bóveda de contraseñas con la maestra por defecto si todavía no existe.
// La password viene de VAULT_DEFAULT_PASSWORD (en .env). Una vez creada, podés vaciar esa variable —
// la bóveda solo la usa para el primer arranque.
{
    using var scope = app.Services.CreateScope();
    var vault = scope.ServiceProvider.GetRequiredService<VaultService>();
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    var defaultVaultPwd = Environment.GetEnvironmentVariable("VAULT_DEFAULT_PASSWORD");
    if (!string.IsNullOrWhiteSpace(defaultVaultPwd))
    {
        try { await vault.InitializeIfMissingAsync(defaultVaultPwd); }
        catch (Exception ex) { logger.LogWarning(ex, "No se pudo inicializar la bóveda con la maestra por defecto."); }
    }
}

// 2026-09-25: al arrancar, la cartera de cheques se pone al dia con lo que ya bajo el banco
// (despues lo hace el robot en cada pasada). Si falla, se avisa y se sigue.
{
    using var scope = app.Services.CreateScope();
    var chequesImport = scope.ServiceProvider.GetRequiredService<ChequesBancoImportService>();
    var logCheques = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    try { await chequesImport.SincronizarCarteraConBancoAsync(); }
    catch (Exception ex) { logCheques.LogWarning(ex, "No se pudo poner la cartera de cheques al dia con el banco al arrancar"); }
}

// Sync admin permissions with MenuDefinition
{
    using var scope = app.Services.CreateScope();
    var roleService = scope.ServiceProvider.GetRequiredService<RoleService>();
    var logRoles = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    // Si la base tropieza justo acá, se avisa y se sigue: se rehace al proximo arranque.
    // Antes esta linea sin proteger podia tumbar la API entera durante una publicacion.
    try { await roleService.SyncAdminPermissionsAsync(); }
    catch (Exception ex) { logRoles.LogWarning(ex, "No se pudieron sincronizar los permisos del admin al arrancar; se reintenta en el proximo arranque."); }
}

// 2026-07-11: Alertas del sistema unificadas en "Mis Alertas" (Ventas MeLi + Fichadas).
// Se siembran una sola vez. Migran las preferencias viejas del bot de Telegram
// (NotifVentas/NotifFichadas → canal Telegram). La campanita arranca APAGADA para no
// cambiar el comportamiento actual (hoy esos avisos van solo por Telegram).
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    try
    {
        var adminId = (await db.Users.FirstOrDefaultAsync(u => u.Username == "admin"))?.Id ?? 0;
        var tg = await db.TelegramAccounts.Where(x => x.Proposito == "AVISOS")
            .OrderBy(x => x.Id).FirstOrDefaultAsync();

        // activaPorDefecto = el flag viejo del bot (si hoy el aviso está apagado, queda apagado).
        // El canal histórico era Telegram; la campanita arranca desactivada.
        async Task EnsureSistemaAlerta(string tipo, string mensaje, bool activaPorDefecto, bool canalCampanita = false)
        {
            if (await db.MisAlertas.AnyAsync(a => a.Tipo == tipo)) return;
            db.MisAlertas.Add(new Api.Models.MisAlerta
            {
                UserId = adminId,
                Tipo = tipo,
                Mensaje = mensaje,
                CanalCampanita = canalCampanita,
                CanalTelegram = true,
                Activa = activaPorDefecto,
                Alcance = "admin,oficina",
                CreatedAt = DateTime.UtcNow
            });
        }

        await EnsureSistemaAlerta("VENTA_MELI", "🛒 Venta nueva en MercadoLibre", tg?.NotifVentas ?? true);
        await EnsureSistemaAlerta("FICHADA", "🕐 Fichada de empleado", tg?.NotifFichadas ?? true);
        // 2026-07-16 (incidente cápsulas KDOR): publicación pausada con stock / reactivada → revisar precio.
        // Arranca con Telegram + campanita prendidos: es la alerta que evita vender a precio viejo.
        await EnsureSistemaAlerta("PUBLI_MELI", "⚠️ Publicación MeLi para revisar (precio)", true, canalCampanita: true);
        // 2026-07-20: un cliente cargó sus datos desde el enlace público → hay que darlo de alta.
        await EnsureSistemaAlerta("ALTA_CLIENTE", "🆕 Nuevo cliente para dar de alta", true, canalCampanita: true);
        // 2026-08-12: un repartidor rechazó (con motivo) un envío que le asignaron.
        await EnsureSistemaAlerta("ENVIO_RECHAZADO", "🚫 Repartidor rechazó un envío", true, canalCampanita: true);
        await EnsureSistemaAlerta("UBICACION_ERRONEA", "📍 Repartidor reportó ubicación mal cargada", true, canalCampanita: true);
        // 2026-08-13: alguien cargó un pago escribiendo "PAGO" por WhatsApp → falta confirmarlo en Tesorería.
        await EnsureSistemaAlerta("PAGO_WHATSAPP", "💵 Pago cargado por WhatsApp para confirmar", true, canalCampanita: true);
        // 2026-09-09: Google le vence/revoca el permiso a Drive cada tanto y los PDF dejan de guardarse
        // sin que nadie se entere hasta que falta un comprobante. Arranca prendida con campanita.
        await EnsureSistemaAlerta("DRIVE_CAIDO", "☁️ Google Drive desconectado — los PDF no se guardan", true, canalCampanita: true);
        // 2026-09-29: un aviso automático a Gabriel (venta de Núcleo / lo que debe un cliente) no pudo
        // salir porque él no escribió en 24 hs: queda esperando y sale apenas escriba.
        // 17/12/2026: la lectura automática del grupo de gastos no anda (WhatsApp Web desvinculado, etc.).
        await EnsureSistemaAlerta("GRUPO_GASTOS", "👥 No se puede leer el grupo de gastos", true, canalCampanita: true);
        await EnsureSistemaAlerta("WA_ESPERANDO", "⏳ Aviso por WhatsApp esperando que la persona escriba", true, canalCampanita: true);
        await db.SaveChangesAsync();
    }
    catch (Exception ex) { logger.LogWarning(ex, "No se pudieron sembrar las alertas del sistema (Ventas/Fichadas)."); }
}

// Middleware pipeline
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// ForwardedHeaders debe ir antes que cualquier middleware que mire RemoteIpAddress
// (CORS, rate limit, auth, etc.).
app.UseForwardedHeaders();

// 2026-11-28: video en vivo de las cámaras del túnel (puente WebSocket en CamarasTunelController).
app.UseWebSockets();

app.UseCors();
app.UseRateLimiter();
app.UseAuthentication();

// 2026-08-26: la sesión que entrega la huella del celu solo puede abrir el WhatsApp móvil.
// Va DESPUÉS de UseAuthentication (necesita saber quién es) y ANTES de UseAuthorization.
app.UseMiddleware<Api.Middleware.WaMovilScopeMiddleware>();
// 2026-11-26: el usuario "tostadero" (tablet del tostadero) solo puede leer el tablero de armado.
app.UseMiddleware<Api.Middleware.TostaderoScopeMiddleware>();

app.UseAuthorization();
app.MapControllers();
// 2026-08-06: hub de presencia de WhatsApp. Bajo /api/hubs/ para que caiga en el proxy /api de nginx.
app.MapHub<Api.Hubs.PresenceHub>("/api/hubs/presence");

app.Run();
