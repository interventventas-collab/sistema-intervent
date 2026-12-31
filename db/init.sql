USE master;
GO

IF NOT EXISTS (SELECT name FROM sys.databases WHERE name = 'AIml')
BEGIN
    CREATE DATABASE AIml;
END
GO

USE AIml;
GO

-- Roles table
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Roles' AND xtype='U')
BEGIN
    CREATE TABLE Roles (
        Id INT PRIMARY KEY IDENTITY(1,1),
        Name NVARCHAR(50) NOT NULL UNIQUE,
        Description NVARCHAR(255) NULL,
        CreatedAt DATETIME2 DEFAULT GETDATE()
    );
END
GO

-- Seed default roles
IF NOT EXISTS (SELECT * FROM Roles WHERE Name = 'admin')
BEGIN
    INSERT INTO Roles (Name, Description) VALUES ('admin', 'Administrador con acceso total');
END
GO

IF NOT EXISTS (SELECT * FROM Roles WHERE Name = 'usuario')
BEGIN
    INSERT INTO Roles (Name, Description) VALUES ('usuario', 'Usuario con acceso basico');
END
GO

-- 2026-11-26: tablet del tostadero. Solo ve /tostadero (pedidos para armar con el café primero);
-- la API le cierra todo lo demás (Api/Middleware/TostaderoScopeMiddleware.cs). Sin permisos de menú.
IF NOT EXISTS (SELECT * FROM Roles WHERE Name = 'tostadero')
BEGIN
    INSERT INTO Roles (Name, Description) VALUES ('tostadero', 'Tablet del tostadero: solo ve los pedidos para armar');
END
GO

-- Users table
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Users' AND xtype='U')
BEGIN
    CREATE TABLE Users (
        Id INT PRIMARY KEY IDENTITY(1,1),
        Username NVARCHAR(100) NOT NULL UNIQUE,
        Email NVARCHAR(255) NOT NULL UNIQUE,
        PasswordHash NVARCHAR(255) NOT NULL,
        FirstName NVARCHAR(100) NULL,
        LastName NVARCHAR(100) NULL,
        Phone NVARCHAR(50) NULL,
        Role NVARCHAR(50) NOT NULL DEFAULT 'usuario',
        RoleId INT NOT NULL DEFAULT 1,
        CreatedAt DATETIME2 DEFAULT GETDATE(),
        IsActive BIT DEFAULT 1,
        CONSTRAINT FK_Users_Roles FOREIGN KEY (RoleId) REFERENCES Roles(Id)
    );
END
GO

-- Add new columns if table already exists but columns don't
IF EXISTS (SELECT * FROM sysobjects WHERE name='Users' AND xtype='U')
   AND NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID('Users') AND name = 'FirstName')
BEGIN
    ALTER TABLE Users ADD FirstName NVARCHAR(100) NULL;
    ALTER TABLE Users ADD LastName NVARCHAR(100) NULL;
    ALTER TABLE Users ADD Phone NVARCHAR(50) NULL;
END
GO

-- Add RoleId column if it doesn't exist (step 1: add column)
IF EXISTS (SELECT * FROM sysobjects WHERE name='Users' AND xtype='U')
   AND NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID('Users') AND name = 'RoleId')
BEGIN
    ALTER TABLE Users ADD RoleId INT NULL;
END
GO

-- Add RoleId column (step 2: populate data - must be separate batch)
IF EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID('Users') AND name = 'RoleId')
   AND EXISTS (SELECT * FROM Users WHERE RoleId IS NULL)
BEGIN
    UPDATE Users SET RoleId = 1 WHERE Role = 'admin';
    UPDATE Users SET RoleId = 2 WHERE Role != 'admin' OR RoleId IS NULL;
END
GO

-- Add RoleId column (step 3: add constraints)
IF EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID('Users') AND name = 'RoleId')
   AND NOT EXISTS (SELECT * FROM sys.default_constraints WHERE name = 'DF_Users_RoleId')
BEGIN
    -- Make it not null with default
    IF NOT EXISTS (SELECT * FROM Users WHERE RoleId IS NULL)
    BEGIN
        ALTER TABLE Users ALTER COLUMN RoleId INT NOT NULL;
    END
    ALTER TABLE Users ADD CONSTRAINT DF_Users_RoleId DEFAULT 2 FOR RoleId;
END
GO

IF EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID('Users') AND name = 'RoleId')
   AND NOT EXISTS (SELECT * FROM sys.foreign_keys WHERE name = 'FK_Users_Roles')
BEGIN
    ALTER TABLE Users ADD CONSTRAINT FK_Users_Roles FOREIGN KEY (RoleId) REFERENCES Roles(Id);
END
GO

-- Integrations table
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Integrations' AND xtype='U')
BEGIN
    CREATE TABLE Integrations (
        Id INT PRIMARY KEY IDENTITY(1,1),
        Provider NVARCHAR(50) NOT NULL UNIQUE,
        AppId NVARCHAR(255) NULL,
        AppSecret NVARCHAR(255) NULL,
        RedirectUrl NVARCHAR(500) NULL,
    Settings NVARCHAR(MAX) NULL,
        IsActive BIT DEFAULT 0,
        CreatedAt DATETIME2 DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL
    );
END
GO

-- MeliAccounts table
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='MeliAccounts' AND xtype='U')
BEGIN
    CREATE TABLE MeliAccounts (
        Id INT PRIMARY KEY IDENTITY(1,1),
        MeliUserId BIGINT NOT NULL UNIQUE,
        Nickname NVARCHAR(255) NOT NULL,
        Email NVARCHAR(255) NULL,
        AccessToken NVARCHAR(MAX) NOT NULL,
        RefreshToken NVARCHAR(MAX) NULL,
        TokenExpiresAt DATETIME2 NOT NULL,
        CreatedAt DATETIME2 DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL
    );
END
GO

-- ArcaAccounts table — cuentas de ARCA (ex AFIP) para login automatizado por scraping.
-- Cada fila representa una combinación CUIT + CUIT Login (algunos usuarios loguean
-- con un CUIT y luego representan a otro). Si CuitLogin es NULL, loguea con el
-- mismo Cuit. La password se guarda en texto porque el scraper la usa en runtime.
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='ArcaAccounts' AND xtype='U')
BEGIN
    CREATE TABLE ArcaAccounts (
        Id INT PRIMARY KEY IDENTITY(1,1),
        Cuit NVARCHAR(11) NOT NULL,
        CuitLogin NVARCHAR(11) NULL,
        Alias NVARCHAR(100) NULL,
        Password NVARCHAR(MAX) NOT NULL,
        IsActive BIT NOT NULL DEFAULT 1,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL
    );
    CREATE INDEX IX_ArcaAccounts_Cuit ON ArcaAccounts (Cuit);
END
GO

-- GaliciaAccounts table — credenciales del Office Banking (empresas) de Banco Galicia
-- para login automatizado por scraping. Se usa una sola fila (una empresa). La clave
-- se guarda en texto porque el robot Playwright la usa en runtime.
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='GaliciaAccounts' AND xtype='U')
BEGIN
    CREATE TABLE GaliciaAccounts (
        Id INT PRIMARY KEY IDENTITY(1,1),
        Usuario NVARCHAR(100) NOT NULL,
        Password NVARCHAR(MAX) NOT NULL,
        Alias NVARCHAR(100) NULL,
        IsActive BIT NOT NULL DEFAULT 1,
        AutoSyncEnabled BIT NOT NULL DEFAULT 0,
        AutoSyncTimes NVARCHAR(200) NULL,
        LastAutoSyncAt DATETIME2 NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL
    );
END
GO

-- Migración: agregar columnas de auto-sync si la tabla ya existía sin ellas.
IF EXISTS (SELECT * FROM sysobjects WHERE name='GaliciaAccounts' AND xtype='U')
BEGIN
    IF COL_LENGTH('GaliciaAccounts','AutoSyncEnabled') IS NULL
        ALTER TABLE GaliciaAccounts ADD AutoSyncEnabled BIT NOT NULL DEFAULT 0;
    IF COL_LENGTH('GaliciaAccounts','AutoSyncTimes') IS NULL
        ALTER TABLE GaliciaAccounts ADD AutoSyncTimes NVARCHAR(200) NULL;
    IF COL_LENGTH('GaliciaAccounts','LastAutoSyncAt') IS NULL
        ALTER TABLE GaliciaAccounts ADD LastAutoSyncAt DATETIME2 NULL;
    -- 23/11/2026: última vez que el robot miró el banco (y si falló). ⚠ PROD: correr a mano antes de publicar la API.
    IF COL_LENGTH('GaliciaAccounts','UltimaLecturaAt') IS NULL
        ALTER TABLE GaliciaAccounts ADD UltimaLecturaAt DATETIME2 NULL, UltimaLecturaError NVARCHAR(500) NULL;
END
GO

-- ShellAccounts table — credenciales de Shell Flota + último saldo disponible leído.
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='ShellAccounts' AND xtype='U')
BEGIN
    CREATE TABLE ShellAccounts (
        Id INT PRIMARY KEY IDENTITY(1,1),
        Usuario NVARCHAR(100) NOT NULL,
        Password NVARCHAR(MAX) NOT NULL,
        Alias NVARCHAR(100) NULL,
        IsActive BIT NOT NULL DEFAULT 1,
        LastSaldo NVARCHAR(50) NULL,
        LastSaldoAt DATETIME2 NULL,
        LastSyncOk BIT NOT NULL DEFAULT 0,
        LastError NVARCHAR(500) NULL,
        AutoSyncEnabled BIT NOT NULL DEFAULT 0,
        AutoSyncTimes NVARCHAR(200) NULL,
        LastAutoSyncAt DATETIME2 NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL
    );
END
GO

-- MpAccounts table — cuenta de Mercado Pago conectada por API oficial. Guarda el
-- Access Token de produccion (APP_USR-...) + ultimo saldo leido. Etapa 1: solo saldo.
-- Pedido de Osmar 2026-07-04.
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='MpAccounts' AND xtype='U')
BEGIN
    CREATE TABLE MpAccounts (
        Id INT PRIMARY KEY IDENTITY(1,1),
        AccessToken NVARCHAR(MAX) NOT NULL,
        Alias NVARCHAR(100) NULL,
        IsActive BIT NOT NULL DEFAULT 1,
        MpUserId BIGINT NULL,
        Nickname NVARCHAR(120) NULL,
        SiteId NVARCHAR(10) NULL,
        LastSaldoDisponible DECIMAL(18,2) NULL,
        LastSaldoTotal DECIMAL(18,2) NULL,
        LastSaldoAt DATETIME2 NULL,
        LastSyncOk BIT NOT NULL DEFAULT 0,
        LastError NVARCHAR(500) NULL,
        AutoSyncEnabled BIT NOT NULL DEFAULT 0,
        AutoSyncTimes NVARCHAR(200) NULL,
        LastAutoSyncAt DATETIME2 NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL
    );
END
GO

-- Migración 2026-07-05: saldo disponible "estimado" (punto de partida manual + movimientos).
IF COL_LENGTH('MpAccounts','SaldoInicial') IS NULL
    ALTER TABLE MpAccounts ADD SaldoInicial DECIMAL(18,2) NULL;
GO
IF COL_LENGTH('MpAccounts','SaldoInicialFecha') IS NULL
    ALTER TABLE MpAccounts ADD SaldoInicialFecha DATETIME2 NULL;
GO

-- Migración 2026-10-13: Mp_Pagos con tipo de medio, cuotas y origen (link / meli / otro)
-- para la pantalla "Cobranzas Mercado Pago".
IF COL_LENGTH('Mp_Pagos','TipoMedio') IS NULL
    ALTER TABLE Mp_Pagos ADD TipoMedio NVARCHAR(30) NULL;
GO
IF COL_LENGTH('Mp_Pagos','Cuotas') IS NULL
    ALTER TABLE Mp_Pagos ADD Cuotas INT NULL;
GO
IF COL_LENGTH('Mp_Pagos','Origen') IS NULL
    ALTER TABLE Mp_Pagos ADD Origen NVARCHAR(20) NULL;
GO

-- Mp_LinksPago — links de pago de Mercado Pago creados desde el sistema (Checkout Pro).
-- El pago se encuentra por ReferenciaExterna ("AIML-LINK-{Id}"). Pedido 2026-10-13.
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Mp_LinksPago')
BEGIN
    CREATE TABLE Mp_LinksPago (
        Id INT PRIMARY KEY IDENTITY(1,1),
        Monto DECIMAL(18,2) NOT NULL,
        Concepto NVARCHAR(200) NOT NULL,
        Cliente NVARCHAR(200) NULL,
        Opcion NVARCHAR(10) NOT NULL DEFAULT '1',
        MpPreferenceId NVARCHAR(100) NULL,
        Link NVARCHAR(500) NULL,
        ReferenciaExterna NVARCHAR(60) NOT NULL DEFAULT '',
        Estado NVARCHAR(20) NOT NULL DEFAULT 'Pendiente',
        MpPaymentId BIGINT NULL,
        PagadoAt DATETIME2 NULL,
        MontoNeto DECIMAL(18,2) NULL,
        MedioPago NVARCHAR(50) NULL,
        TipoMedio NVARCHAR(30) NULL,
        Cuotas INT NULL,
        PagadorNombre NVARCHAR(200) NULL,
        UltimoIntento NVARCHAR(200) NULL,
        CreadoPor NVARCHAR(120) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETUTCDATE(),
        RevisadoAt DATETIME2 NULL
    );
    CREATE INDEX IX_Mp_LinksPago_CreatedAt ON Mp_LinksPago(CreatedAt DESC);
END
GO
IF COL_LENGTH('MpAccounts','LinkComisionPct') IS NULL
    ALTER TABLE MpAccounts ADD LinkComisionPct DECIMAL(6,2) NULL;
GO

-- EzvizAccounts table — cuenta de EZVIZ (cámaras) por API oficial. Guarda appKey/appSecret
-- + el accessToken cacheado (se renueva solo). Con eso lista las cámaras y arma el video en
-- vivo. Pedido de Osmar 2026-07-10 ("ver las cámaras del depósito en el dashboard").
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='EzvizAccounts' AND xtype='U')
BEGIN
    CREATE TABLE EzvizAccounts (
        Id INT PRIMARY KEY IDENTITY(1,1),
        AppKey NVARCHAR(200) NOT NULL,
        AppSecret NVARCHAR(MAX) NOT NULL,
        Alias NVARCHAR(120) NULL,
        IsActive BIT NOT NULL DEFAULT 1,
        ApiHost NVARCHAR(200) NOT NULL DEFAULT 'https://open.ezvizlife.com',
        AccessToken NVARCHAR(MAX) NULL,
        TokenExpiresAt DATETIME2 NULL,
        AreaDomain NVARCHAR(200) NULL,
        LastSyncOk BIT NOT NULL DEFAULT 0,
        LastError NVARCHAR(500) NULL,
        LastSyncAt DATETIME2 NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL
    );
END
GO

-- 2026-11-28: las cámaras están en la cuenta de la APP de Osmar, no en la de desarrollador.
-- El dueño autoriza por la página de EZVIZ (openauth) y pega el link que le queda: de ahí sale
-- un token de USUARIO (dura ~7 días) que es el que ve las cámaras.
IF COL_LENGTH('EzvizAccounts','UserAccessToken') IS NULL
    ALTER TABLE EzvizAccounts ADD UserAccessToken NVARCHAR(MAX) NULL;
IF COL_LENGTH('EzvizAccounts','UserTokenExpiresAt') IS NULL
    ALTER TABLE EzvizAccounts ADD UserTokenExpiresAt DATETIME2 NULL;
IF COL_LENGTH('EzvizAccounts','UserAreaDomain') IS NULL
    ALTER TABLE EzvizAccounts ADD UserAreaDomain NVARCHAR(200) NULL;
GO

-- TelegramAccounts table — bot de Telegram para avisos al celu + consultas. Guarda el token de
-- @BotFather y el chat del dueño. Pedido de Osmar 2026-07-10 (reemplazo de WhatsApp por Telegram).
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='TelegramAccounts' AND xtype='U')
BEGIN
    CREATE TABLE TelegramAccounts (
        Id INT PRIMARY KEY IDENTITY(1,1),
        BotToken NVARCHAR(MAX) NOT NULL,
        ChatId BIGINT NULL,
        BotUsername NVARCHAR(120) NULL,
        IsActive BIT NOT NULL DEFAULT 1,
        NotifVentas BIT NOT NULL DEFAULT 1,
        NotifAlertas BIT NOT NULL DEFAULT 1,
        LastUpdateId BIGINT NULL,
        LastSyncOk BIT NOT NULL DEFAULT 0,
        LastError NVARCHAR(500) NULL,
        LastSyncAt DATETIME2 NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL
    );
END
GO

-- Migración 2026-07-10: marca de "venta ya avisada por Telegram" en MeliOrders. Las ventas que
-- ya existían se marcan como avisadas (=1) para NO mandar una catarata de avisos de ventas viejas
-- la primera vez que se prende el bot. Las ventas nuevas entran con 0 (default del modelo).
IF COL_LENGTH('MeliOrders','NotifiedTelegram') IS NULL
BEGIN
    ALTER TABLE MeliOrders ADD NotifiedTelegram BIT NOT NULL DEFAULT 0;
    EXEC('UPDATE MeliOrders SET NotifiedTelegram = 1');
END
GO

-- Migración 2026-08-09: marca de "ya se le preguntó la molienda al comprador" (respondedor
-- post-venta de café). Las ventas que ya existían se marcan como avisadas (=1) para NO mandar
-- mensajes de molienda de ventas viejas al prender la función. Las nuevas entran con 0.
IF COL_LENGTH('MeliOrders','PostventaCafeMsgSent') IS NULL
BEGIN
    ALTER TABLE MeliOrders ADD PostventaCafeMsgSent BIT NOT NULL DEFAULT 0;
    EXEC('UPDATE MeliOrders SET PostventaCafeMsgSent = 1');
END
GO

-- Migración 2026-08-09 (b): fecha de envío REAL del mensaje de molienda. Se distingue del flag
-- PostventaCafeMsgSent (que arranca en 1 por backfill) para que "ya se le mandó" muestre solo
-- los envíos de verdad. Queda NULL en las ventas viejas backfilleadas.
IF COL_LENGTH('MeliOrders','PostventaCafeMsgSentAt') IS NULL
BEGIN
    ALTER TABLE MeliOrders ADD PostventaCafeMsgSentAt DATETIME NULL;
END
GO

-- Migración 2026-07-10: tilde de avisos de fichadas (entrada/salida + plata a rendir) por Telegram.
IF COL_LENGTH('TelegramAccounts','NotifFichadas') IS NULL
    ALTER TABLE TelegramAccounts ADD NotifFichadas BIT NOT NULL DEFAULT 1;
GO

-- Migración 2026-07-10: canal Telegram POR-ALERTA en Mis Alertas (se elige alerta por alerta si
-- además de la campanita se manda al Telegram del dueño).
IF COL_LENGTH('Mis_Alertas','CanalTelegram') IS NULL
    ALTER TABLE Mis_Alertas ADD CanalTelegram BIT NOT NULL DEFAULT 0;
GO

-- Migración 2026-07-10: soporte de un SEGUNDO bot de Telegram dedicado a PREVENTAS (chat aparte),
-- para que la carga de preventas no se mezcle con los avisos. Proposito distingue las filas
-- ("AVISOS" = bot principal, "PREVENTAS" = bot de preventas). ConvEstado/ConvCliente* guardan el
-- paso de la conversación de preventa en curso (bot single-user, un pedido a la vez).
IF COL_LENGTH('TelegramAccounts','Proposito') IS NULL
    ALTER TABLE TelegramAccounts ADD Proposito NVARCHAR(20) NOT NULL DEFAULT 'AVISOS';
GO
IF COL_LENGTH('TelegramAccounts','ConvEstado') IS NULL
    ALTER TABLE TelegramAccounts ADD ConvEstado NVARCHAR(20) NULL;
GO
IF COL_LENGTH('TelegramAccounts','ConvClienteId') IS NULL
    ALTER TABLE TelegramAccounts ADD ConvClienteId INT NULL;
GO
IF COL_LENGTH('TelegramAccounts','ConvClienteNombre') IS NULL
    ALTER TABLE TelegramAccounts ADD ConvClienteNombre NVARCHAR(200) NULL;
GO

-- Migración 2026-07-11: código de seguridad para vincular el bot la primera vez.
IF COL_LENGTH('TelegramAccounts','VinculacionCode') IS NULL
BEGIN
    ALTER TABLE TelegramAccounts ADD VinculacionCode NVARCHAR(20) NULL;
    -- Backfill: darle un código de 6 dígitos a las cuentas que ya existen.
    EXEC('UPDATE TelegramAccounts SET VinculacionCode = RIGHT(''00000'' + CAST(ABS(CHECKSUM(NEWID())) % 1000000 AS VARCHAR(6)), 6) WHERE VinculacionCode IS NULL');
END
GO

-- Migración 2026-07-11: carrito de la preventa (elegir productos desde el bot).
IF COL_LENGTH('TelegramAccounts','ConvItemsJson') IS NULL
    ALTER TABLE TelegramAccounts ADD ConvItemsJson NVARCHAR(MAX) NULL;
GO
IF COL_LENGTH('TelegramAccounts','ConvPendProductoId') IS NULL
    ALTER TABLE TelegramAccounts ADD ConvPendProductoId INT NULL;
GO
IF COL_LENGTH('TelegramAccounts','ConvPendProductoNombre') IS NULL
    ALTER TABLE TelegramAccounts ADD ConvPendProductoNombre NVARCHAR(200) NULL;
GO
IF COL_LENGTH('TelegramAccounts','ConvPendProductoSku') IS NULL
    ALTER TABLE TelegramAccounts ADD ConvPendProductoSku NVARCHAR(60) NULL;
GO

-- Mp_Pagos table — cobros recibidos por Mercado Pago (API /v1/payments/search).
-- "Lo cobrado por MP": ingresos a la cuenta, para ver y conciliar. Pedido 2026-07-05.
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Mp_Pagos')
BEGIN
    CREATE TABLE Mp_Pagos (
        Id INT PRIMARY KEY IDENTITY(1,1),
        MpPaymentId BIGINT NOT NULL,
        Fecha DATETIME2 NOT NULL,
        Estado NVARCHAR(30) NULL,
        EstadoDetalle NVARCHAR(50) NULL,
        Monto DECIMAL(18,2) NOT NULL DEFAULT 0,
        MontoNeto DECIMAL(18,2) NULL,
        Descripcion NVARCHAR(300) NULL,
        PayerEmail NVARCHAR(200) NULL,
        PayerNombre NVARCHAR(200) NULL,
        MedioPago NVARCHAR(50) NULL,
        TipoOperacion NVARCHAR(50) NULL,
        ReferenciaExterna NVARCHAR(200) NULL,
        VentaIdAsociada INT NULL,
        CobranzaUsadaId INT NULL,
        AsociadoPor NVARCHAR(120) NULL,
        AsociadoAt DATETIME2 NULL,
        ImportadoAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE()
    );
    CREATE UNIQUE INDEX UX_Mp_Pagos_MpPaymentId ON Mp_Pagos(MpPaymentId);
    CREATE INDEX IX_Mp_Pagos_Fecha ON Mp_Pagos(Fecha DESC);
END
GO

-- Migración 2026-07-05: estado de liberación del dinero (disponible aprox).
IF COL_LENGTH('Mp_Pagos','EstadoLiberacion') IS NULL
    ALTER TABLE Mp_Pagos ADD EstadoLiberacion NVARCHAR(20) NULL;
GO
IF COL_LENGTH('Mp_Pagos','FechaLiberacion') IS NULL
    ALTER TABLE Mp_Pagos ADD FechaLiberacion DATETIME2 NULL;
GO

-- Mp_Movimientos table — movimientos de la cuenta de MP traídos del Reporte oficial
-- "Dinero en la cuenta" (settlement report). SETTLEMENT_NET_AMOUNT = impacto real en saldo.
-- Parte B. Pedido 2026-07-05.
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Mp_Movimientos')
BEGIN
    CREATE TABLE Mp_Movimientos (
        Id INT PRIMARY KEY IDENTITY(1,1),
        SourceId NVARCHAR(60) NULL,
        Fecha DATETIME2 NOT NULL,
        FechaLiquidacion DATETIME2 NULL,
        TipoTransaccion NVARCHAR(60) NULL,
        Descripcion NVARCHAR(300) NULL,
        MontoBruto DECIMAL(18,2) NOT NULL DEFAULT 0,
        Comision DECIMAL(18,2) NOT NULL DEFAULT 0,
        MontoNeto DECIMAL(18,2) NOT NULL DEFAULT 0,
        Moneda NVARCHAR(10) NULL,
        MedioPago NVARCHAR(60) NULL,
        ReferenciaExterna NVARCHAR(200) NULL,
        OrderId NVARCHAR(60) NULL,
        HashUnico NVARCHAR(80) NOT NULL,
        VentaIdAsociada INT NULL,
        CobranzaUsadaId INT NULL,
        AsociadoPor NVARCHAR(120) NULL,
        AsociadoAt DATETIME2 NULL,
        ReporteArchivo NVARCHAR(200) NULL,
        ImportadoAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE()
    );
    CREATE UNIQUE INDEX UX_Mp_Movimientos_Hash ON Mp_Movimientos(HashUnico);
    CREATE INDEX IX_Mp_Movimientos_Fecha ON Mp_Movimientos(Fecha DESC);
END
GO

-- ArcaWebserviceAccounts table — certificados .pfx para autenticarse contra
-- los webservices de ARCA. Cada CUIT puede tener varios certificados (distintos
-- alias/ambientes). El archivo .pfx vive en disco bajo "Certificados ARCA/<cuit>/".
-- Aca solo guardamos el path relativo + metadata. Environment = production | homologation.
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='ArcaWebserviceAccounts' AND xtype='U')
BEGIN
    CREATE TABLE ArcaWebserviceAccounts (
        Id INT PRIMARY KEY IDENTITY(1,1),
        Cuit NVARCHAR(11) NOT NULL,
        Alias NVARCHAR(100) NULL,
        FileName NVARCHAR(255) NOT NULL,
        FilePath NVARCHAR(500) NOT NULL,
        Password NVARCHAR(500) NULL,
        Environment NVARCHAR(20) NOT NULL DEFAULT 'production',
        PtoVta INT NOT NULL DEFAULT 2,
        ExpiresAt DATETIME2 NULL,
        IsActive BIT NOT NULL DEFAULT 1,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT UQ_ArcaWS_CuitFile UNIQUE (Cuit, FileName)
    );
    CREATE INDEX IX_ArcaWS_Cuit ON ArcaWebserviceAccounts (Cuit);
END
GO

-- Migracion: si la tabla ArcaWebserviceAccounts ya existe pero le falta la
-- columna Environment (instalaciones que probaron una version intermedia),
-- agregarla con default 'production'.
IF EXISTS (SELECT * FROM sysobjects WHERE name='ArcaWebserviceAccounts' AND xtype='U')
   AND NOT EXISTS (SELECT * FROM sys.columns WHERE Name='Environment' AND Object_ID=OBJECT_ID('ArcaWebserviceAccounts'))
BEGIN
    ALTER TABLE ArcaWebserviceAccounts ADD Environment NVARCHAR(20) NOT NULL DEFAULT 'production';
END
GO

-- Migracion: punto de venta por certificado. Antes el PtoVta estaba fijo en 2
-- para todo el Cafe; ahora cada CUIT/certificado puede tener el suyo (asi se
-- puede facturar con varias sociedades, cada una con su punto de venta AFIP).
IF COL_LENGTH('ArcaWebserviceAccounts','PtoVta') IS NULL
    ALTER TABLE ArcaWebserviceAccounts ADD PtoVta INT NOT NULL DEFAULT 2;
GO

-- ArcaCsrRequests — pedidos de CSR temporales del wizard de generacion de
-- certificado. Cuando el usuario arranca el wizard se crea una clave privada
-- RSA + CSR aca; cuando vuelve con el .crt de ARCA, combinamos cert + key,
-- generamos el .pfx y BORRAMOS esta fila.
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='ArcaCsrRequests' AND xtype='U')
BEGIN
    CREATE TABLE ArcaCsrRequests (
        Id INT PRIMARY KEY IDENTITY(1,1),
        Cuit NVARCHAR(11) NOT NULL,
        Alias NVARCHAR(100) NOT NULL,
        PrivateKeyPem NVARCHAR(MAX) NOT NULL,
        CsrPem NVARCHAR(MAX) NOT NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE()
    );
    CREATE INDEX IX_ArcaCsr_Cuit ON ArcaCsrRequests (Cuit);
END
GO

-- ArcaEmisores — datos legales del emisor (Razón social, IIBB, Domicilio, etc.)
-- que van en el header del PDF. Una fila por CUIT (UNIQUE Cuit).
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='ArcaEmisores' AND xtype='U')
BEGIN
    CREATE TABLE ArcaEmisores (
        Id INT PRIMARY KEY IDENTITY(1,1),
        Cuit NVARCHAR(11) NOT NULL,
        RazonSocial NVARCHAR(200) NULL,
        CondicionIva NVARCHAR(50) NOT NULL DEFAULT 'Responsable Inscripto',
        Domicilio NVARCHAR(300) NULL,
        IIBBTipo NVARCHAR(20) NULL,
        IIBBNumero NVARCHAR(30) NULL,
        InicioActividades DATETIME2 NULL,
        LogoPath NVARCHAR(500) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT UQ_ArcaEmisores_Cuit UNIQUE (Cuit)
    );
END
GO

-- MeliOrders table
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='MeliOrders' AND xtype='U')
BEGIN
    CREATE TABLE MeliOrders (
        Id INT PRIMARY KEY IDENTITY(1,1),
        MeliOrderId BIGINT NOT NULL,
        MeliAccountId INT NOT NULL,
        Status NVARCHAR(50) NOT NULL,
        DateCreated DATETIME2 NOT NULL,
        DateClosed DATETIME2 NULL,
        TotalAmount DECIMAL(18,2) NOT NULL,
        CurrencyId NVARCHAR(10) NOT NULL,
        BuyerId BIGINT NOT NULL,
        BuyerNickname NVARCHAR(255) NOT NULL,
        ItemId NVARCHAR(50) NOT NULL,
        ItemTitle NVARCHAR(500) NOT NULL,
        Quantity INT NOT NULL,
        UnitPrice DECIMAL(18,2) NOT NULL,
        FullUnitPrice DECIMAL(18,2) NULL,
        ShippingId BIGINT NULL,
        PackId BIGINT NULL,
        ShippingStatus NVARCHAR(50) NULL,
        ShippingSubstatus NVARCHAR(100) NULL,
        CreatedAt DATETIME2 DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT FK_MeliOrders_MeliAccounts FOREIGN KEY (MeliAccountId) REFERENCES MeliAccounts(Id)
    );
    CREATE UNIQUE INDEX IX_MeliOrders_MeliOrderId_ItemId ON MeliOrders (MeliOrderId, ItemId);
    CREATE INDEX IX_MeliOrders_MeliAccountId ON MeliOrders (MeliAccountId);
    CREATE INDEX IX_MeliOrders_DateCreated ON MeliOrders (DateCreated);
    CREATE INDEX IX_MeliOrders_PackId ON MeliOrders (PackId);
END
GO

-- Add PackId column if table already exists
IF EXISTS (SELECT * FROM sysobjects WHERE name='MeliOrders' AND xtype='U')
   AND NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID('MeliOrders') AND name = 'PackId')
BEGIN
    ALTER TABLE MeliOrders ADD PackId BIGINT NULL;
    CREATE INDEX IX_MeliOrders_PackId ON MeliOrders (PackId);
END
GO

-- Add ShippingStatus column if table already exists
IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID('MeliOrders') AND name = 'ShippingStatus')
BEGIN
    ALTER TABLE MeliOrders ADD ShippingStatus NVARCHAR(50) NULL;
END
GO

-- Add ShippingSubstatus column if table already exists
IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID('MeliOrders') AND name = 'ShippingSubstatus')
BEGIN
    ALTER TABLE MeliOrders ADD ShippingSubstatus NVARCHAR(100) NULL;
END
GO

-- Add FullUnitPrice column if table already exists
IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID('MeliOrders') AND name = 'FullUnitPrice')
BEGIN
    ALTER TABLE MeliOrders ADD FullUnitPrice DECIMAL(18,2) NULL;
END
GO

-- Add ShippingMode column (me1, me2, custom, not_specified) para marcar ordenes ME1 en la grilla
IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID('MeliOrders') AND name = 'ShippingMode')
BEGIN
    ALTER TABLE MeliOrders ADD ShippingMode NVARCHAR(30) NULL;
END
GO
IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name='IX_MeliOrders_ShippingMode')
    CREATE INDEX IX_MeliOrders_ShippingMode ON MeliOrders(ShippingMode);
GO

-- Backfill ShippingMode desde MeliShipments para ordenes ya sincronizadas (matchea por ShippingId).
-- Solo corre cuando hay shipments con Mode populado (la pantalla me1 ya hizo al menos un sync).
UPDATE o SET o.ShippingMode = s.Mode
FROM MeliOrders o
JOIN MeliShipments s ON s.MeliShipmentId = o.ShippingId
WHERE o.ShippingMode IS NULL AND s.Mode IS NOT NULL;
GO

-- 2026-07-08: ProvinciaDestino en MeliOrders para el modulo "Contadora" (ventas por jurisdiccion / IIBB).
-- Guardamos la provincia en la ORDEN (no en MeliShipments) para no interferir con reparto/Flex/ME1.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID('MeliOrders') AND name = 'ProvinciaDestino')
BEGIN
    ALTER TABLE MeliOrders ADD ProvinciaDestino NVARCHAR(120) NULL;
END
GO
-- Prefill con la provincia que YA tenemos en MeliShipments (envios Flex/ME1 sincronizados).
-- El resto de las ordenes lo completa el backfill de ContadoraService (consulta a MeLi shipments).
UPDATE o SET o.ProvinciaDestino = s.State
FROM MeliOrders o
JOIN MeliShipments s ON s.MeliShipmentId = o.ShippingId
WHERE o.ProvinciaDestino IS NULL AND s.State IS NOT NULL AND s.State <> '';
GO

-- 2026-07-08: MeliFacturas — facturas de venta emitidas por MeLi (Libro IVA Ventas del modulo Contadora).
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='MeliFacturas' AND xtype='U')
BEGIN
    CREATE TABLE MeliFacturas (
        Id INT PRIMARY KEY IDENTITY(1,1),
        MeliOrderId BIGINT NOT NULL,
        MeliAccountId INT NOT NULL,
        InvoiceId BIGINT NOT NULL DEFAULT 0,
        EmisorCuit NVARCHAR(20) NULL,
        EmisorNombre NVARCHAR(200) NULL,
        PuntoVenta INT NULL,
        NumeroComprobante BIGINT NULL,
        FechaEmision DATETIME2 NULL,
        Letra NVARCHAR(4) NULL,
        ReceptorTaxType NVARCHAR(60) NULL,
        ReceptorNombre NVARCHAR(200) NULL,
        ReceptorDoc NVARCHAR(20) NULL,
        Neto DECIMAL(18,2) NOT NULL DEFAULT 0,
        Iva DECIMAL(18,2) NOT NULL DEFAULT 0,
        Total DECIMAL(18,2) NOT NULL DEFAULT 0,
        Provincia NVARCHAR(120) NULL,
        Status NVARCHAR(30) NULL,
        SyncedAt DATETIME2 NOT NULL DEFAULT GETUTCDATE()
    );
    CREATE UNIQUE INDEX IX_MeliFacturas_OrderId ON MeliFacturas (MeliOrderId);
    CREATE INDEX IX_MeliFacturas_Emisor ON MeliFacturas (EmisorCuit);
    CREATE INDEX IX_MeliFacturas_Fecha ON MeliFacturas (FechaEmision);
END
GO

-- 2026-07-08: ContadoraComprobantes — comprobantes (facturas + notas de credito) IMPORTADOS del
-- Excel oficial de MeLi "Reporte de facturas y notas de creditos". Incluye NC (que restan) y el
-- neto/IVA discriminado. Clave anti-duplicados: IdComprobante (unico).
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='ContadoraComprobantes' AND xtype='U')
BEGIN
    CREATE TABLE ContadoraComprobantes (
        Id INT PRIMARY KEY IDENTITY(1,1),
        Naturaleza NVARCHAR(10) NOT NULL DEFAULT 'VENTA',
        Origen NVARCHAR(30) NOT NULL DEFAULT 'MELI_REPORTE',
        Concepto INT NULL,
        EmisorCuit NVARCHAR(20) NULL,
        IdComprobante NVARCHAR(40) NOT NULL,
        NumeroVenta BIGINT NULL,
        NumeroEnvio BIGINT NULL,
        TipoOperacion NVARCHAR(30) NULL,
        TipoComprobante NVARCHAR(40) NULL,
        EsNotaCredito BIT NOT NULL DEFAULT 0,
        Letra NVARCHAR(4) NULL,
        PuntoVenta INT NULL,
        NumeroComprobante BIGINT NULL,
        Cae NVARCHAR(30) NULL,
        FechaEmision DATETIME2 NULL,
        Estado NVARCHAR(30) NULL,
        ReceptorTipoDoc NVARCHAR(20) NULL,
        ReceptorDoc NVARCHAR(30) NULL,
        ReceptorCondIva NVARCHAR(80) NULL,
        ReceptorNombre NVARCHAR(200) NULL,
        Provincia NVARCHAR(120) NULL,
        ProvinciaEnvio NVARCHAR(120) NULL,
        NetoGravado DECIMAL(18,2) NOT NULL DEFAULT 0,
        BaseIva105 DECIMAL(18,2) NOT NULL DEFAULT 0,
        Iva105 DECIMAL(18,2) NOT NULL DEFAULT 0,
        BaseIva21 DECIMAL(18,2) NOT NULL DEFAULT 0,
        Iva21 DECIMAL(18,2) NOT NULL DEFAULT 0,
        EnvioNeto DECIMAL(18,2) NOT NULL DEFAULT 0,
        EnvioIva DECIMAL(18,2) NOT NULL DEFAULT 0,
        EnvioTotal DECIMAL(18,2) NOT NULL DEFAULT 0,
        Conceptos DECIMAL(18,2) NOT NULL DEFAULT 0,
        OtrosImpuestos DECIMAL(18,2) NOT NULL DEFAULT 0,
        NoGravado DECIMAL(18,2) NOT NULL DEFAULT 0,
        Exento DECIMAL(18,2) NOT NULL DEFAULT 0,
        Total DECIMAL(18,2) NOT NULL DEFAULT 0,
        ArchivoOrigen NVARCHAR(255) NULL,
        ImportadoEn DATETIME2 NOT NULL DEFAULT GETUTCDATE()
    );
    CREATE UNIQUE INDEX IX_ContadoraComprobantes_IdComp ON ContadoraComprobantes (IdComprobante);
    CREATE INDEX IX_ContadoraComprobantes_Emisor ON ContadoraComprobantes (EmisorCuit);
    CREATE INDEX IX_ContadoraComprobantes_Fecha ON ContadoraComprobantes (FechaEmision);
END
GO

-- 2026-07-08: columna Concepto (Productos/Servicios/Ambos) en ContadoraComprobantes (idempotente).
IF COL_LENGTH('ContadoraComprobantes', 'Concepto') IS NULL
    ALTER TABLE ContadoraComprobantes ADD Concepto INT NULL;
GO

-- 2026-07-08: columna Naturaleza (VENTA/COMPRA) para la balanza de IVA (idempotente).
IF COL_LENGTH('ContadoraComprobantes', 'Naturaleza') IS NULL
    ALTER TABLE ContadoraComprobantes ADD Naturaleza NVARCHAR(10) NOT NULL DEFAULT 'VENTA';
GO

-- 2026-07-09: ruta al PDF de la factura adjunta (match por QR de AFIP), idempotente.
IF COL_LENGTH('ContadoraComprobantes', 'PdfPath') IS NULL
    ALTER TABLE ContadoraComprobantes ADD PdfPath NVARCHAR(500) NULL;
GO

-- 2026-07-21: pagos registrados sobre facturas de COMPRA con CAE (Contadora).
-- Cada factura de proveedor puede tener uno o varios pagos (transferencia/cheque/efectivo).
-- El saldo de una factura = Total - suma de los pagos no anulados. Idempotente.
IF OBJECT_ID('ContadoraComprobantePagos','U') IS NULL
CREATE TABLE ContadoraComprobantePagos (
    Id INT IDENTITY(1,1) PRIMARY KEY,
    IdComprobante NVARCHAR(40) NOT NULL,                 -- vincula a ContadoraComprobantes.IdComprobante
    Fecha DATETIME2 NOT NULL,
    Medio NVARCHAR(20) NOT NULL DEFAULT 'Transferencia', -- Transferencia / Cheque / Efectivo / Otro
    Referencia NVARCHAR(120) NULL,                       -- nro de transferencia, nro de cheque + banco, etc.
    Importe DECIMAL(18,2) NOT NULL DEFAULT 0,
    Operador NVARCHAR(120) NULL,
    Observaciones NVARCHAR(300) NULL,
    Anulado BIT NOT NULL DEFAULT 0,
    CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
);
GO
IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name='IX_ContadoraCompPagos_IdComp' AND object_id=OBJECT_ID('ContadoraComprobantePagos'))
    CREATE INDEX IX_ContadoraCompPagos_IdComp ON ContadoraComprobantePagos (IdComprobante);
GO

-- 2026-07-21: vincula el pago con el movimiento del extracto del banco (cuando se paga cruzando
-- una transferencia del Galicia con la factura). NULL = pago cargado a mano. Idempotente.
IF COL_LENGTH('ContadoraComprobantePagos', 'ExtractoMovId') IS NULL
    ALTER TABLE ContadoraComprobantePagos ADD ExtractoMovId INT NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name='IX_ContadoraCompPagos_ExtractoMov' AND object_id=OBJECT_ID('ContadoraComprobantePagos'))
    CREATE INDEX IX_ContadoraCompPagos_ExtractoMov ON ContadoraComprobantePagos (ExtractoMovId);
GO

-- 2026-07-09: config de la casilla de correo (IMAP) de facturas de proveedores.
IF OBJECT_ID('ConfigCorreoFacturas','U') IS NULL
CREATE TABLE ConfigCorreoFacturas (
    Id INT IDENTITY(1,1) PRIMARY KEY,
    Host NVARCHAR(120) NOT NULL DEFAULT 'imap.gmail.com',
    Port INT NOT NULL DEFAULT 993,
    Usuario NVARCHAR(200) NOT NULL DEFAULT '',
    Password NVARCHAR(300) NULL,
    Carpeta NVARCHAR(120) NULL,
    Activo BIT NOT NULL DEFAULT 1,
    UltimaCorrida DATETIME2 NULL,
    ActualizadoEn DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
);
GO

-- 2026-07-09: retenciones/percepciones de IVA por mes y empresa (para el IVA "a pagar" real).
IF OBJECT_ID('ContadoraRetenciones','U') IS NULL
CREATE TABLE ContadoraRetenciones (
    Id INT IDENTITY(1,1) PRIMARY KEY,
    EmpresaCuit NVARCHAR(20) NOT NULL,
    Anio INT NOT NULL,
    Mes INT NOT NULL,
    Monto DECIMAL(18,2) NOT NULL DEFAULT 0,
    Nota NVARCHAR(300) NULL,
    ActualizadoEn DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT UQ_ContadoraRetenciones UNIQUE (EmpresaCuit, Anio, Mes)
);
GO

-- MeliItems table
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='MeliItems' AND xtype='U')
BEGIN
    CREATE TABLE MeliItems (
        Id INT PRIMARY KEY IDENTITY(1,1),
        MeliItemId NVARCHAR(50) NOT NULL,
        MeliAccountId INT NOT NULL,
        Title NVARCHAR(500) NOT NULL,
        CategoryId NVARCHAR(50) NULL,
        Price DECIMAL(18,2) NOT NULL DEFAULT 0,
        OriginalPrice DECIMAL(18,2) NULL,
        CurrencyId NVARCHAR(10) NOT NULL DEFAULT 'ARS',
        AvailableQuantity INT NOT NULL DEFAULT 0,
        SoldQuantity INT NOT NULL DEFAULT 0,
        Status NVARCHAR(50) NOT NULL DEFAULT 'active',
        Condition NVARCHAR(20) NULL,
        ListingTypeId NVARCHAR(50) NULL,
        Thumbnail NVARCHAR(500) NULL,
        Permalink NVARCHAR(1000) NULL,
        Sku NVARCHAR(255) NULL,
        UserProductId NVARCHAR(100) NULL,
        FamilyId NVARCHAR(100) NULL,
        FamilyName NVARCHAR(500) NULL,
        DateCreated DATETIME2 NULL,
        LastUpdated DATETIME2 NULL,
        CreatedAt DATETIME2 DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT FK_MeliItems_MeliAccounts FOREIGN KEY (MeliAccountId) REFERENCES MeliAccounts(Id) ON DELETE CASCADE
    );
    CREATE UNIQUE INDEX IX_MeliItems_MeliItemId ON MeliItems (MeliItemId);
    CREATE INDEX IX_MeliItems_MeliAccountId ON MeliItems (MeliAccountId);
    CREATE INDEX IX_MeliItems_Status ON MeliItems (Status);
    CREATE INDEX IX_MeliItems_UserProductId ON MeliItems (UserProductId);
    CREATE INDEX IX_MeliItems_FamilyId ON MeliItems (FamilyId);
END
GO

-- Migracion: vincular publicaciones de MeLi tambien a Combos (no solo a Productos)
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = N'ComboId' AND Object_ID = Object_ID(N'MeliItems'))
BEGIN
    ALTER TABLE MeliItems ADD ComboId INT NULL;
    -- FK se agrega solo si la tabla Combos ya existe (puede correrse antes que Combos en init fresco).
    IF EXISTS (SELECT * FROM sysobjects WHERE name='Combos' AND xtype='U')
        EXEC('ALTER TABLE MeliItems ADD CONSTRAINT FK_MeliItems_Combo FOREIGN KEY (ComboId) REFERENCES Combos(Id) ON DELETE SET NULL');
    CREATE INDEX IX_MeliItems_ComboId ON MeliItems(ComboId);
END
GO

-- AuditLogs table
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='AuditLogs' AND xtype='U')
BEGIN
    CREATE TABLE AuditLogs (
        Id INT PRIMARY KEY IDENTITY(1,1),
        EntityType NVARCHAR(100) NOT NULL,
        EntityId NVARCHAR(100) NOT NULL,
        Action NVARCHAR(50) NOT NULL,
        Changes NVARCHAR(MAX) NULL,
        UserName NVARCHAR(100) NULL,
        CreatedAt DATETIME2 DEFAULT GETDATE()
    );
    CREATE INDEX IX_AuditLogs_EntityType_EntityId ON AuditLogs (EntityType, EntityId);
    CREATE INDEX IX_AuditLogs_CreatedAt ON AuditLogs (CreatedAt DESC);
END
GO

-- Seed admin user (password will be set by API on startup)
IF NOT EXISTS (SELECT * FROM Users WHERE Username = 'admin')
BEGIN
    INSERT INTO Users (Username, Email, PasswordHash, FirstName, LastName, Role, RoleId)
    VALUES ('admin', 'admin@template.local', 'placeholder', 'Admin', 'Sistema', 'admin', 1);
END
GO

PRINT 'Database initialized successfully';
GO

-- Add CategoryPath column to MeliItems
IF EXISTS (SELECT * FROM sysobjects WHERE name='MeliItems' AND xtype='U')
   AND NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID('MeliItems') AND name = 'CategoryPath')
BEGIN
    ALTER TABLE MeliItems ADD CategoryPath NVARCHAR(500) NULL;
END
GO

-- Add InstallmentTag column to MeliItems
IF EXISTS (SELECT * FROM sysobjects WHERE name='MeliItems' AND xtype='U')
   AND NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID('MeliItems') AND name = 'InstallmentTag')
BEGIN
    ALTER TABLE MeliItems ADD InstallmentTag NVARCHAR(50) NULL;
END
GO

-- Add FreeShipping column to MeliItems
IF EXISTS (SELECT * FROM sysobjects WHERE name='MeliItems' AND xtype='U')
   AND NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID('MeliItems') AND name = 'FreeShipping')
BEGIN
    ALTER TABLE MeliItems ADD FreeShipping BIT NOT NULL DEFAULT 0;
END
GO

-- ScheduledProcesses table
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='ScheduledProcesses' AND xtype='U')
BEGIN
    CREATE TABLE ScheduledProcesses (
        Id INT PRIMARY KEY IDENTITY(1,1),
        Code NVARCHAR(100) NOT NULL UNIQUE,
        Name NVARCHAR(255) NOT NULL,
        Description NVARCHAR(500) NULL,
        TriggerType NVARCHAR(20) NOT NULL DEFAULT 'Interval',
        IntervalMinutes INT NULL,
        DailyAtTime NVARCHAR(5) NULL,
        CronExpression NVARCHAR(100) NULL,
        IsEnabled BIT NOT NULL DEFAULT 0,
        LastRunAt DATETIME2 NULL,
        LastRunStatus NVARCHAR(20) NULL,
        LastRunDurationMs INT NULL,
        NextRunAt DATETIME2 NULL,
        CreatedAt DATETIME2 DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL
    );
END
GO

-- ProcessExecutionLogs table
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='ProcessExecutionLogs' AND xtype='U')
BEGIN
    CREATE TABLE ProcessExecutionLogs (
        Id INT PRIMARY KEY IDENTITY(1,1),
        ProcessCode NVARCHAR(100) NOT NULL,
        StartedAt DATETIME2 NOT NULL,
        FinishedAt DATETIME2 NULL,
        Status NVARCHAR(20) NOT NULL,
        DurationMs INT NULL,
        ResultSummary NVARCHAR(MAX) NULL,
        ErrorMessage NVARCHAR(MAX) NULL,
        CONSTRAINT FK_ProcessLogs_Process FOREIGN KEY (ProcessCode) REFERENCES ScheduledProcesses(Code) ON DELETE CASCADE
    );
    CREATE INDEX IX_ProcessLogs_ProcessCode ON ProcessExecutionLogs (ProcessCode);
    CREATE INDEX IX_ProcessLogs_StartedAt ON ProcessExecutionLogs (StartedAt DESC);
END
GO

-- Seed scheduled processes
IF NOT EXISTS (SELECT * FROM ScheduledProcesses WHERE Code = 'SyncMeliOrders')
BEGIN
    INSERT INTO ScheduledProcesses (Code, Name, Description, TriggerType, IntervalMinutes, IsEnabled)
    VALUES ('SyncMeliOrders', 'Sincronizar Ordenes', 'Sincroniza las ordenes de MercadoLibre de los ultimos 7 dias', 'Interval', 360, 0);
END
GO

IF NOT EXISTS (SELECT * FROM ScheduledProcesses WHERE Code = 'SyncMeliItems')
BEGIN
    INSERT INTO ScheduledProcesses (Code, Name, Description, TriggerType, IntervalMinutes, IsEnabled)
    VALUES ('SyncMeliItems', 'Sincronizar Publicaciones', 'Sincroniza las publicaciones activas de MercadoLibre', 'Interval', 360, 0);
END
GO

-- Products table
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Products' AND xtype='U')
BEGIN
    CREATE TABLE Products (
        Id INT PRIMARY KEY IDENTITY(1,1),
        Title NVARCHAR(200) NOT NULL,
        Description NVARCHAR(MAX) NULL,
        Brand NVARCHAR(100) NULL,
        Model NVARCHAR(100) NULL,
        Photo1 NVARCHAR(MAX) NULL,
        Photo2 NVARCHAR(MAX) NULL,
        Photo3 NVARCHAR(MAX) NULL,
        CostPrice DECIMAL(18,2) NOT NULL DEFAULT 0,
        RetailPrice DECIMAL(18,2) NOT NULL DEFAULT 0,
        Stock INT NOT NULL DEFAULT 0,
        CriticalStock INT DEFAULT 0,
        IsActive BIT NOT NULL DEFAULT 1,
        CreatedAt DATETIME2 DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL
    );
END
GO

-- Add ProductId FK to MeliItems (link publications to products)
IF EXISTS (SELECT * FROM sysobjects WHERE name='MeliItems' AND xtype='U')
   AND NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID('MeliItems') AND name = 'ProductId')
BEGIN
    ALTER TABLE MeliItems ADD ProductId INT NULL;
    ALTER TABLE MeliItems ADD CONSTRAINT FK_MeliItems_Products
        FOREIGN KEY (ProductId) REFERENCES Products(Id) ON DELETE SET NULL;
    CREATE INDEX IX_MeliItems_ProductId ON MeliItems (ProductId);
END
GO


-- Add StockDiscounted to MeliOrders
IF EXISTS (SELECT * FROM sysobjects WHERE name='MeliOrders' AND xtype='U')
   AND NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID('MeliOrders') AND name = 'StockDiscounted')
BEGIN
    ALTER TABLE MeliOrders ADD StockDiscounted BIT NOT NULL DEFAULT 0;
END
GO

-- Seed ProcessOrderStock scheduled process
IF NOT EXISTS (SELECT * FROM ScheduledProcesses WHERE Code = 'ProcessOrderStock')
BEGIN
    INSERT INTO ScheduledProcesses (Code, Name, Description, TriggerType, IntervalMinutes, IsEnabled)
    VALUES ('ProcessOrderStock', 'Descontar Stock por Ordenes', 'Descuenta el stock de los productos vinculados cuando entran ordenes nuevas y propaga el cambio a todas las cuentas', 'Interval', 360, 0);
END
GO

-- Add SKU to Products
IF EXISTS (SELECT * FROM sysobjects WHERE name='Products' AND xtype='U')
   AND NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID('Products') AND name = 'Sku')
BEGIN
    ALTER TABLE Products ADD Sku NVARCHAR(100) NULL;
END
GO

-- Add CriticalStock to Products
IF EXISTS (SELECT * FROM sysobjects WHERE name='Products' AND xtype='U')
   AND NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID('Products') AND name = 'CriticalStock')
BEGIN
    ALTER TABLE Products ADD CriticalStock INT DEFAULT 0;
END
GO

-- RolePermissions table
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='RolePermissions' AND xtype='U')
BEGIN
    CREATE TABLE RolePermissions (
        Id INT PRIMARY KEY IDENTITY(1,1),
        RoleId INT NOT NULL,
        MenuKey NVARCHAR(50) NOT NULL,
        CONSTRAINT FK_RolePermissions_Roles FOREIGN KEY (RoleId) REFERENCES Roles(Id) ON DELETE CASCADE,
        CONSTRAINT UQ_RolePermissions UNIQUE (RoleId, MenuKey)
    );
    CREATE INDEX IX_RolePermissions_RoleId ON RolePermissions (RoleId);
END
GO

-- Seed admin permissions (all menus)
IF NOT EXISTS (SELECT * FROM RolePermissions WHERE RoleId = 1)
BEGIN
    INSERT INTO RolePermissions (RoleId, MenuKey) VALUES
    (1, 'dashboard'), (1, 'publicaciones'), (1, 'ordenes'),
    (1, 'productos'), (1, 'usuarios'), (1, 'roles'),
    (1, 'integraciones'), (1, 'procesos'), (1, 'auditoria'), (1, 'config');
END
GO

-- Seed usuario permissions (basic menus)
IF NOT EXISTS (SELECT * FROM RolePermissions WHERE RoleId = 2)
BEGIN
    INSERT INTO RolePermissions (RoleId, MenuKey) VALUES
    (2, 'dashboard'), (2, 'publicaciones'), (2, 'ordenes'),
    (2, 'productos'), (2, 'config');
END
GO

-- 2026-07-06: permiso "compartido" (Carpeta compartida) para admin y deposito.
-- Idempotente y por nombre de rol: no rompe si el rol no existe todavia.
DECLARE @adminId INT = (SELECT Id FROM Roles WHERE Name = 'admin');
DECLARE @depId   INT = (SELECT Id FROM Roles WHERE Name = 'deposito');
IF @adminId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM RolePermissions WHERE RoleId = @adminId AND MenuKey = 'compartido')
    INSERT INTO RolePermissions (RoleId, MenuKey) VALUES (@adminId, 'compartido');
IF @depId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM RolePermissions WHERE RoleId = @depId AND MenuKey = 'compartido')
    INSERT INTO RolePermissions (RoleId, MenuKey) VALUES (@depId, 'compartido');
GO

-- App Settings table
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='AppSettings' AND xtype='U')
BEGIN
    CREATE TABLE AppSettings (
        [Key] NVARCHAR(100) PRIMARY KEY,
        [Value] NVARCHAR(MAX) NOT NULL,
        UpdatedAt DATETIME2 DEFAULT GETDATE()
    );
END
GO

-- Seed default brand name
IF NOT EXISTS (SELECT * FROM AppSettings WHERE [Key] = 'BrandName')
BEGIN
    INSERT INTO AppSettings ([Key], [Value]) VALUES ('BrandName', 'Tu Marca');
END
GO

IF NOT EXISTS (SELECT * FROM AppSettings WHERE [Key] = 'BrandIcon')
BEGIN
    INSERT INTO AppSettings ([Key], [Value]) VALUES ('BrandIcon', 'Brand');
END
GO

IF NOT EXISTS (SELECT * FROM AppSettings WHERE [Key] = 'PrimaryColor')
BEGIN
    INSERT INTO AppSettings ([Key], [Value]) VALUES ('PrimaryColor', '#10b981');
END
GO

IF NOT EXISTS (SELECT * FROM AppSettings WHERE [Key] = 'SidebarBgColor')
BEGIN
    INSERT INTO AppSettings ([Key], [Value]) VALUES ('SidebarBgColor', '#1a1a2e');
END
GO

-- 2026-07-06: cada cuántos días se borran los adjuntos viejos del chat (1 mes por default).
IF NOT EXISTS (SELECT * FROM AppSettings WHERE [Key] = 'chat.adjuntos.dias')
BEGIN
    INSERT INTO AppSettings ([Key], [Value]) VALUES ('chat.adjuntos.dias', '30');
END
GO

-- ============================================================
-- Backups
-- ============================================================

-- Tabla de archivos de backup
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='BackupFiles' AND xtype='U')
BEGIN
    CREATE TABLE BackupFiles (
        Id INT PRIMARY KEY IDENTITY(1,1),
        FileName NVARCHAR(255) NOT NULL UNIQUE,
        SizeBytes BIGINT NOT NULL DEFAULT 0,
        BackupType NVARCHAR(20) NOT NULL DEFAULT 'Manual', -- Manual | Programado | Subido
        Status NVARCHAR(20) NOT NULL DEFAULT 'Completed', -- InProgress | Completed | Failed
        ErrorMessage NVARCHAR(MAX) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        CreatedByUserId INT NULL
    );
    CREATE INDEX IX_BackupFiles_CreatedAt ON BackupFiles (CreatedAt DESC);
END
GO

-- Configuracion de retencion de backups (una sola fila)
IF NOT EXISTS (SELECT * FROM AppSettings WHERE [Key] = 'BackupRetentionDays')
BEGIN
    INSERT INTO AppSettings ([Key], [Value]) VALUES ('BackupRetentionDays', '7');
END
GO

-- Seed proceso programado de backup automatico
IF NOT EXISTS (SELECT * FROM ScheduledProcesses WHERE Code = 'BackupDatabase')
BEGIN
    INSERT INTO ScheduledProcesses (Code, Name, Description, TriggerType, IntervalMinutes, IsEnabled)
    VALUES ('BackupDatabase', 'Backup de Base de Datos', 'Genera un backup .bak y elimina los mas antiguos segun la retencion configurada', 'Interval', 1440, 1);
END
GO

-- Agregar permiso del menu backups al admin
IF NOT EXISTS (SELECT * FROM RolePermissions WHERE RoleId = 1 AND MenuKey = 'backups')
BEGIN
    INSERT INTO RolePermissions (RoleId, MenuKey) VALUES (1, 'backups');
END
GO

-- Agregar permiso del menu combos al admin
IF NOT EXISTS (SELECT * FROM RolePermissions WHERE RoleId = 1 AND MenuKey = 'combos')
BEGIN
    INSERT INTO RolePermissions (RoleId, MenuKey) VALUES (1, 'combos');
END
GO

-- Agregar columna BaseProductId a Products
-- (un producto puede basarse en otro: hereda costo y PVP del producto base)
IF NOT EXISTS (
    SELECT * FROM sys.columns
    WHERE Name = N'BaseProductId' AND Object_ID = Object_ID(N'Products')
)
BEGIN
    ALTER TABLE Products ADD BaseProductId INT NULL;
END
GO

IF NOT EXISTS (
    SELECT * FROM sys.foreign_keys WHERE name = 'FK_Products_BaseProduct'
)
BEGIN
    ALTER TABLE Products
        ADD CONSTRAINT FK_Products_BaseProduct
        FOREIGN KEY (BaseProductId) REFERENCES Products(Id) ON DELETE NO ACTION;
END
GO

IF NOT EXISTS (
    SELECT * FROM sys.indexes WHERE name = 'IX_Products_BaseProductId' AND object_id = Object_ID(N'Products')
)
BEGIN
    CREATE INDEX IX_Products_BaseProductId ON Products(BaseProductId);
END
GO

-- Suppliers (proveedores)
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Suppliers' AND xtype='U')
BEGIN
    CREATE TABLE Suppliers (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Code NVARCHAR(30) NOT NULL,
        Name NVARCHAR(200) NOT NULL,
        Cuit NVARCHAR(20) NULL,
        Phone NVARCHAR(50) NULL,
        Email NVARCHAR(255) NULL,
        Address NVARCHAR(500) NULL,
        ContactName NVARCHAR(150) NULL,
        Notes NVARCHAR(MAX) NULL,
        IsActive BIT NOT NULL DEFAULT 1,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT UQ_Suppliers_Code UNIQUE (Code)
    );
    CREATE INDEX IX_Suppliers_Name ON Suppliers (Name);
END
GO

-- Migracion: agregar columna Code a Suppliers si no existe (backfill incluido)
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = N'Code' AND Object_ID = Object_ID(N'Suppliers'))
BEGIN
    ALTER TABLE Suppliers ADD Code NVARCHAR(30) NULL;
    EXEC('UPDATE Suppliers SET Code = ''PROV-'' + RIGHT(''000'' + CAST(Id AS VARCHAR), 3) WHERE Code IS NULL');
    EXEC('ALTER TABLE Suppliers ALTER COLUMN Code NVARCHAR(30) NOT NULL');
    IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'UQ_Suppliers_Code')
        EXEC('ALTER TABLE Suppliers ADD CONSTRAINT UQ_Suppliers_Code UNIQUE (Code)');
END
GO

-- Brands (marcas)
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Brands' AND xtype='U')
BEGIN
    CREATE TABLE Brands (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Code NVARCHAR(30) NOT NULL,
        Name NVARCHAR(150) NOT NULL,
        Description NVARCHAR(500) NULL,
        IsActive BIT NOT NULL DEFAULT 1,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT UQ_Brands_Name UNIQUE (Name),
        CONSTRAINT UQ_Brands_Code UNIQUE (Code)
    );
END
GO

-- Migracion: agregar columna Code a Brands
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = N'Code' AND Object_ID = Object_ID(N'Brands'))
BEGIN
    ALTER TABLE Brands ADD Code NVARCHAR(30) NULL;
    EXEC('UPDATE Brands SET Code = ''MAR-'' + RIGHT(''000'' + CAST(Id AS VARCHAR), 3) WHERE Code IS NULL');
    EXEC('ALTER TABLE Brands ALTER COLUMN Code NVARCHAR(30) NOT NULL');
    IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'UQ_Brands_Code')
        EXEC('ALTER TABLE Brands ADD CONSTRAINT UQ_Brands_Code UNIQUE (Code)');
END
GO

-- Marcas con productos perecederos (manejan stock por lotes con fecha de vencimiento)
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = N'HasExpiry' AND Object_ID = Object_ID(N'Brands'))
BEGIN
    ALTER TABLE Brands ADD HasExpiry BIT NOT NULL DEFAULT 0;
END
GO

-- Empresas (CSV) en las que esta marca se muestra. NULL o '' = visible para todas las empresas.
-- Valores posibles separados por coma: INTERVENT, INTEREVENTOS, FRIKAF, PALANICA
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = N'Companies' AND Object_ID = Object_ID(N'Brands'))
BEGIN
    ALTER TABLE Brands ADD Companies NVARCHAR(200) NULL;
END
GO

-- Campos extendidos en Products (nombre para mostrar, codigos, IVA, cuentas contables)
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = N'DisplayName' AND Object_ID = Object_ID(N'Products'))
BEGIN
    ALTER TABLE Products ADD DisplayName NVARCHAR(200) NULL;
END
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = N'Barcode' AND Object_ID = Object_ID(N'Products'))
BEGIN
    ALTER TABLE Products ADD Barcode NVARCHAR(50) NULL;
END
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = N'OemCode' AND Object_ID = Object_ID(N'Products'))
BEGIN
    ALTER TABLE Products ADD OemCode NVARCHAR(100) NULL;
END
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = N'ImageUrl' AND Object_ID = Object_ID(N'Products'))
BEGIN
    ALTER TABLE Products ADD ImageUrl NVARCHAR(1000) NULL;
END
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = N'VatRate' AND Object_ID = Object_ID(N'Products'))
BEGIN
    ALTER TABLE Products ADD VatRate DECIMAL(5,2) NULL;
END
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = N'PurchaseAccount' AND Object_ID = Object_ID(N'Products'))
BEGIN
    ALTER TABLE Products ADD PurchaseAccount NVARCHAR(100) NULL;
END
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = N'SaleAccount' AND Object_ID = Object_ID(N'Products'))
BEGIN
    ALTER TABLE Products ADD SaleAccount NVARCHAR(100) NULL;
END
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = N'InventoryAccount' AND Object_ID = Object_ID(N'Products'))
BEGIN
    ALTER TABLE Products ADD InventoryAccount NVARCHAR(100) NULL;
END
GO

-- Flag explicito de "producto base" (independiente de tener derivados)
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = N'IsBase' AND Object_ID = Object_ID(N'Products'))
BEGIN
    ALTER TABLE Products ADD IsBase BIT NOT NULL CONSTRAINT DF_Products_IsBase DEFAULT 0;
END
GO

-- Backfill UNA SOLA VEZ: marcar como base a los productos sin padre que existian antes del flag.
IF NOT EXISTS (SELECT 1 FROM AppSettings WHERE [Key] = 'products_isbase_backfilled')
BEGIN
    UPDATE Products SET IsBase = 1 WHERE BaseProductId IS NULL;
    INSERT INTO AppSettings ([Key], [Value]) VALUES ('products_isbase_backfilled', '1');
END
GO

-- ===== VENTAS (comprobantes) =====
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Sales' AND xtype='U')
BEGIN
    CREATE TABLE Sales (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Number NVARCHAR(50) NOT NULL,
        Date DATETIME2 NOT NULL,
        DueDate DATETIME2 NULL,
        PeriodFrom DATETIME2 NULL,
        PeriodTo DATETIME2 NULL,
        ClientId INT NULL,
        ClientNameSnapshot NVARCHAR(200) NULL,
        ClientAddressSnapshot NVARCHAR(500) NULL,
        ClientCityLocationSnapshot NVARCHAR(200) NULL,
        ClientCuitSnapshot NVARCHAR(20) NULL,
        PaymentCondition NVARCHAR(50) NULL,
        IvaCondition NVARCHAR(50) NULL,
        Subtotal DECIMAL(18,2) NOT NULL,
        Discount DECIMAL(18,2) NOT NULL DEFAULT 0,
        Total DECIMAL(18,2) NOT NULL,
        AmountInWords NVARCHAR(500) NULL,
        Notes NVARCHAR(MAX) NULL,
        IsCancelled BIT NOT NULL DEFAULT 0,
        CancelledAt DATETIME2 NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT FK_Sales_Client FOREIGN KEY (ClientId) REFERENCES Clients(Id) ON DELETE SET NULL,
        CONSTRAINT UQ_Sales_Number UNIQUE (Number)
    );
    CREATE INDEX IX_Sales_Date ON Sales (Date);
    CREATE INDEX IX_Sales_ClientId ON Sales (ClientId);
END
GO

IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='SaleItems' AND xtype='U')
BEGIN
    CREATE TABLE SaleItems (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        SaleId INT NOT NULL,
        ProductId INT NULL,
        Code NVARCHAR(100) NULL,
        Description NVARCHAR(500) NOT NULL,
        Quantity DECIMAL(18,2) NOT NULL,
        UnitPrice DECIMAL(18,2) NOT NULL,
        VatRate DECIMAL(5,2) NULL,
        BonifPercent DECIMAL(5,2) NOT NULL DEFAULT 0,
        LineTotal DECIMAL(18,2) NOT NULL,
        CONSTRAINT FK_SaleItems_Sale FOREIGN KEY (SaleId) REFERENCES Sales(Id) ON DELETE CASCADE,
        CONSTRAINT FK_SaleItems_Product FOREIGN KEY (ProductId) REFERENCES Products(Id) ON DELETE NO ACTION
    );
    CREATE INDEX IX_SaleItems_SaleId ON SaleItems (SaleId);
END
GO

-- Settings de la empresa (para el comprobante)
IF NOT EXISTS (SELECT * FROM AppSettings WHERE [Key] = 'company.name')
    INSERT INTO AppSettings ([Key], [Value]) VALUES ('company.name', 'FRIKAF');
IF NOT EXISTS (SELECT * FROM AppSettings WHERE [Key] = 'company.cuit')
    INSERT INTO AppSettings ([Key], [Value]) VALUES ('company.cuit', '');
IF NOT EXISTS (SELECT * FROM AppSettings WHERE [Key] = 'company.address')
    INSERT INTO AppSettings ([Key], [Value]) VALUES ('company.address', '');
IF NOT EXISTS (SELECT * FROM AppSettings WHERE [Key] = 'company.phone')
    INSERT INTO AppSettings ([Key], [Value]) VALUES ('company.phone', '');
IF NOT EXISTS (SELECT * FROM AppSettings WHERE [Key] = 'company.email')
    INSERT INTO AppSettings ([Key], [Value]) VALUES ('company.email', '');
IF NOT EXISTS (SELECT * FROM AppSettings WHERE [Key] = 'company.web')
    INSERT INTO AppSettings ([Key], [Value]) VALUES ('company.web', '');
IF NOT EXISTS (SELECT * FROM AppSettings WHERE [Key] = 'company.iva_condition')
    INSERT INTO AppSettings ([Key], [Value]) VALUES ('company.iva_condition', 'Responsable Inscripto');
IF NOT EXISTS (SELECT * FROM AppSettings WHERE [Key] = 'company.iibb')
    INSERT INTO AppSettings ([Key], [Value]) VALUES ('company.iibb', '');
IF NOT EXISTS (SELECT * FROM AppSettings WHERE [Key] = 'company.activity_start')
    INSERT INTO AppSettings ([Key], [Value]) VALUES ('company.activity_start', '');
IF NOT EXISTS (SELECT * FROM AppSettings WHERE [Key] = 'sales.point_of_sale')
    INSERT INTO AppSettings ([Key], [Value]) VALUES ('sales.point_of_sale', '0001');
IF NOT EXISTS (SELECT * FROM AppSettings WHERE [Key] = 'sales.delete_password')
    INSERT INTO AppSettings ([Key], [Value]) VALUES ('sales.delete_password', 'Y2535007F');
IF NOT EXISTS (SELECT * FROM AppSettings WHERE [Key] = 'sales.delete_password_hint')
    INSERT INTO AppSettings ([Key], [Value]) VALUES ('sales.delete_password_hint', 'NIE');
IF NOT EXISTS (SELECT * FROM AppSettings WHERE [Key] = 'sales.delete_allowed_operator')
    INSERT INTO AppSettings ([Key], [Value]) VALUES ('sales.delete_allowed_operator', 'OSMAR');
GO

-- Permiso ventas
IF NOT EXISTS (SELECT * FROM RolePermissions WHERE RoleId = 1 AND MenuKey = 'ventas')
    INSERT INTO RolePermissions (RoleId, MenuKey) VALUES (1, 'ventas');
GO

-- Sales: dias de la semana visibles en el comprobante + flag pagado
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = N'WeekDays' AND Object_ID = Object_ID(N'Sales'))
BEGIN
    ALTER TABLE Sales ADD WeekDays NVARCHAR(40) NULL;
END
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = N'IsPaid' AND Object_ID = Object_ID(N'Sales'))
BEGIN
    ALTER TABLE Sales ADD IsPaid BIT NOT NULL CONSTRAINT DF_Sales_IsPaid DEFAULT 0;
END
GO
-- Sales: snapshot del nombre/marca de la empresa que aparece arriba del comprobante.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = N'CompanyNameSnapshot' AND Object_ID = Object_ID(N'Sales'))
BEGIN
    ALTER TABLE Sales ADD CompanyNameSnapshot NVARCHAR(100) NULL;
END
GO

-- Sales: nombre del operador que anulo el comprobante (auditoria visible)
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = N'CancelledByOperator' AND Object_ID = Object_ID(N'Sales'))
BEGIN
    ALTER TABLE Sales ADD CancelledByOperator NVARCHAR(50) NULL;
END
GO

-- Sales: flag para evitar descontar stock dos veces (idempotencia ante reintentos).
-- Se setea en true al crear la venta y se vuelve a false al anular.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = N'StockDiscounted' AND Object_ID = Object_ID(N'Sales'))
BEGIN
    ALTER TABLE Sales ADD StockDiscounted BIT NOT NULL CONSTRAINT DF_Sales_StockDiscounted DEFAULT 0;
END
GO

-- SaleItems: snapshot del precio base (sin lista de precios aplicada) y del % de
-- ajuste de la lista al momento de la venta. Sirve para mostrar el descuento
-- correctamente en el comprobante impreso aunque despues cambie el precio del producto.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = N'BasePrice' AND Object_ID = Object_ID(N'SaleItems'))
BEGIN
    ALTER TABLE SaleItems ADD BasePrice DECIMAL(18,2) NOT NULL CONSTRAINT DF_SaleItems_BasePrice DEFAULT 0;
END
GO

-- Sales: tipo de comprobante. 'X' es la cotizacion/remito interno (no fiscal, sin IVA).
-- A futuro entran 'FACTURA_A', 'FACTURA_B', 'FACTURA_C' cuando se enlace ARCA.
-- Cada tipo lleva su propio punto de venta y numeracion independiente.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = N'ComprobanteType' AND Object_ID = Object_ID(N'Sales'))
BEGIN
    ALTER TABLE Sales ADD ComprobanteType NVARCHAR(20) NOT NULL CONSTRAINT DF_Sales_ComprobanteType DEFAULT 'X';
END
GO

-- Sales: vendedor que emitio el comprobante (snapshot del usuario logueado al guardar).
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = N'VendedorName' AND Object_ID = Object_ID(N'Sales'))
BEGIN
    ALTER TABLE Sales ADD VendedorName NVARCHAR(150) NULL;
END
GO

-- Punto de venta por tipo de comprobante. Inicialmente: X = '0009' (cotizaciones/remitos),
-- factura A/B/C = '0001' por defecto (se va a configurar bien cuando ARCA este integrado).
IF NOT EXISTS (SELECT * FROM AppSettings WHERE [Key] = 'sales.pv.X')
    INSERT INTO AppSettings ([Key], [Value]) VALUES ('sales.pv.X', '0009');
IF NOT EXISTS (SELECT * FROM AppSettings WHERE [Key] = 'sales.pv.FACTURA_A')
    INSERT INTO AppSettings ([Key], [Value]) VALUES ('sales.pv.FACTURA_A', '0001');
IF NOT EXISTS (SELECT * FROM AppSettings WHERE [Key] = 'sales.pv.FACTURA_B')
    INSERT INTO AppSettings ([Key], [Value]) VALUES ('sales.pv.FACTURA_B', '0001');
IF NOT EXISTS (SELECT * FROM AppSettings WHERE [Key] = 'sales.pv.FACTURA_C')
    INSERT INTO AppSettings ([Key], [Value]) VALUES ('sales.pv.FACTURA_C', '0001');
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = N'TierAdjustmentPercent' AND Object_ID = Object_ID(N'SaleItems'))
BEGIN
    ALTER TABLE SaleItems ADD TierAdjustmentPercent DECIMAL(6,2) NOT NULL CONSTRAINT DF_SaleItems_TierAdjustmentPercent DEFAULT 0;
END
GO
-- Para items existentes (cargados antes de esta migracion), backfill: BasePrice = UnitPrice.
UPDATE SaleItems SET BasePrice = UnitPrice WHERE BasePrice = 0 AND UnitPrice > 0;
GO

-- ============================================================
-- TESORERIA (cuentas y movimientos)
-- ============================================================
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='TreasuryAccounts' AND xtype='U')
BEGIN
    CREATE TABLE TreasuryAccounts (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Code NVARCHAR(30) NOT NULL,
        Name NVARCHAR(150) NOT NULL,
        AccountType NVARCHAR(30) NOT NULL DEFAULT 'caja',
        Currency NVARCHAR(10) NOT NULL DEFAULT 'ARS',
        InitialBalance DECIMAL(18,2) NOT NULL DEFAULT 0,
        Notes NVARCHAR(500) NULL,
        IsActive BIT NOT NULL DEFAULT 1,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT UQ_TreasuryAccounts_Code UNIQUE (Code)
    );
END
GO

IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='TreasuryMovements' AND xtype='U')
BEGIN
    CREATE TABLE TreasuryMovements (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        AccountId INT NOT NULL,
        Date DATETIME2 NOT NULL,
        MovementType NVARCHAR(20) NOT NULL,
        Concept NVARCHAR(100) NULL,
        Description NVARCHAR(500) NULL,
        Amount DECIMAL(18,2) NOT NULL,
        RelatedAccountId INT NULL,
        RelatedSaleId INT NULL,
        RelatedEmployeeId INT NULL,
        TransferGroupId UNIQUEIDENTIFIER NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        CONSTRAINT FK_TreasuryMovements_Account FOREIGN KEY (AccountId) REFERENCES TreasuryAccounts(Id) ON DELETE CASCADE
    );
    CREATE INDEX IX_TreasuryMovements_AccountId ON TreasuryMovements (AccountId);
    CREATE INDEX IX_TreasuryMovements_Date ON TreasuryMovements (Date);
END
GO

-- ============================================================
-- EMPLEADOS y LIQUIDACIONES DE SUELDO
-- ============================================================
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Employees' AND xtype='U')
BEGIN
    CREATE TABLE Employees (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Code NVARCHAR(30) NOT NULL,
        FirstName NVARCHAR(100) NOT NULL,
        LastName NVARCHAR(100) NOT NULL,
        Dni NVARCHAR(20) NULL,
        Cuil NVARCHAR(20) NULL,
        Position NVARCHAR(100) NULL,
        HireDate DATE NULL,
        BaseSalary DECIMAL(18,2) NOT NULL DEFAULT 0,
        Bank NVARCHAR(100) NULL,
        Cbu NVARCHAR(30) NULL,
        Phone NVARCHAR(50) NULL,
        Email NVARCHAR(255) NULL,
        Address NVARCHAR(500) NULL,
        Notes NVARCHAR(MAX) NULL,
        IsActive BIT NOT NULL DEFAULT 1,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT UQ_Employees_Code UNIQUE (Code)
    );
END
GO

IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Payrolls' AND xtype='U')
BEGIN
    CREATE TABLE Payrolls (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        EmployeeId INT NOT NULL,
        Year INT NOT NULL,
        Month INT NOT NULL,
        BaseSalary DECIMAL(18,2) NOT NULL,
        Bonuses DECIMAL(18,2) NOT NULL DEFAULT 0,
        Deductions DECIMAL(18,2) NOT NULL DEFAULT 0,
        GrossTotal DECIMAL(18,2) NOT NULL,
        NetTotal DECIMAL(18,2) NOT NULL,
        Notes NVARCHAR(500) NULL,
        IsPaid BIT NOT NULL DEFAULT 0,
        PaidAt DATETIME2 NULL,
        PaidFromAccountId INT NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT FK_Payrolls_Employee FOREIGN KEY (EmployeeId) REFERENCES Employees(Id) ON DELETE CASCADE,
        CONSTRAINT FK_Payrolls_Account FOREIGN KEY (PaidFromAccountId) REFERENCES TreasuryAccounts(Id) ON DELETE SET NULL,
        CONSTRAINT UQ_Payrolls UNIQUE (EmployeeId, Year, Month)
    );
END
GO

-- Permisos para admin
IF NOT EXISTS (SELECT * FROM RolePermissions WHERE RoleId = 1 AND MenuKey = 'tesoreria')
    INSERT INTO RolePermissions (RoleId, MenuKey) VALUES (1, 'tesoreria');
IF NOT EXISTS (SELECT * FROM RolePermissions WHERE RoleId = 1 AND MenuKey = 'empleados')
    INSERT INTO RolePermissions (RoleId, MenuKey) VALUES (1, 'empleados');
IF NOT EXISTS (SELECT * FROM RolePermissions WHERE RoleId = 1 AND MenuKey = 'sueldos')
    INSERT INTO RolePermissions (RoleId, MenuKey) VALUES (1, 'sueldos');
GO

-- Servicios: productos con IsService=true, no manejan stock (infinitamente disponibles)
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = N'IsService' AND Object_ID = Object_ID(N'Products'))
BEGIN
    ALTER TABLE Products ADD IsService BIT NOT NULL DEFAULT 0;
END
GO
IF NOT EXISTS (SELECT * FROM RolePermissions WHERE RoleId = 1 AND MenuKey = 'servicios')
    INSERT INTO RolePermissions (RoleId, MenuKey) VALUES (1, 'servicios');
GO

-- UxB (unidades por bulto): informativo para armar pedidos a proveedor
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = N'UnitsPerPack' AND Object_ID = Object_ID(N'Products'))
BEGIN
    ALTER TABLE Products ADD UnitsPerPack INT NULL;
END
GO

-- Fraccionamiento padre/hijo: cada hijo representa una fraccion del padre + un recargo fijo.
-- Formula: precio_hijo = precio_padre * Fraction + MarkupAmount
-- Ej (cafe): hijo "1/2 kg" tiene Fraction=0.5 y MarkupAmount=1000 (recargo por fraccionar y envasar).
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = N'Fraction' AND Object_ID = Object_ID(N'Products'))
BEGIN
    ALTER TABLE Products ADD Fraction DECIMAL(10,4) NOT NULL CONSTRAINT DF_Products_Fraction DEFAULT 1.0;
END
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = N'MarkupAmount' AND Object_ID = Object_ID(N'Products'))
BEGIN
    ALTER TABLE Products ADD MarkupAmount DECIMAL(18,2) NOT NULL CONSTRAINT DF_Products_MarkupAmount DEFAULT 0;
END
GO

-- Stock decimal: cambiamos Products.Stock a DECIMAL(18,3) para soportar kg con fracciones (0.5 kg, 0.25 kg, etc).
-- Tambien agregamos StockUnit para distinguir productos vendidos por unidad vs por kg.
-- Al pasar a 'kg', el padre lleva el total del bulk y los hijos NO tienen stock propio:
-- al vender un hijo (1/2 kg), se descuentan kg del padre = quantity * Fraction.
IF EXISTS (SELECT * FROM sys.columns WHERE Name = N'Stock' AND Object_ID = Object_ID(N'Products') AND system_type_id = TYPE_ID('int'))
BEGIN
    -- Necesitamos dropear el default constraint antes de cambiar el tipo
    DECLARE @df_name NVARCHAR(200);
    SELECT @df_name = name FROM sys.default_constraints
        WHERE parent_object_id = OBJECT_ID('Products')
        AND parent_column_id = (SELECT column_id FROM sys.columns WHERE Name = 'Stock' AND Object_ID = Object_ID('Products'));
    IF @df_name IS NOT NULL
        EXEC('ALTER TABLE Products DROP CONSTRAINT ' + @df_name);
    ALTER TABLE Products ALTER COLUMN Stock DECIMAL(18,3) NOT NULL;
    ALTER TABLE Products ADD CONSTRAINT DF_Products_Stock DEFAULT 0 FOR Stock;
END
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = N'StockUnit' AND Object_ID = Object_ID(N'Products'))
BEGIN
    ALTER TABLE Products ADD StockUnit NVARCHAR(10) NOT NULL CONSTRAINT DF_Products_StockUnit DEFAULT 'unidad';
END
GO

-- Pagos parciales de sueldos (adelantos + pagos finales)
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='PayrollPayments' AND xtype='U')
BEGIN
    CREATE TABLE PayrollPayments (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        PayrollId INT NOT NULL,
        Date DATETIME2 NOT NULL,
        Amount DECIMAL(18,2) NOT NULL,
        AccountId INT NULL,
        PaymentMethod NVARCHAR(30) NOT NULL DEFAULT 'efectivo',
        Concept NVARCHAR(100) NULL,
        Notes NVARCHAR(500) NULL,
        TreasuryMovementId INT NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        CONSTRAINT FK_PayrollPayments_Payroll FOREIGN KEY (PayrollId) REFERENCES Payrolls(Id) ON DELETE CASCADE,
        CONSTRAINT FK_PayrollPayments_Account FOREIGN KEY (AccountId) REFERENCES TreasuryAccounts(Id) ON DELETE SET NULL
    );
    CREATE INDEX IX_PayrollPayments_PayrollId ON PayrollPayments (PayrollId);
END
GO

-- Asegurar que el nombre default tenga el simbolo de marca registrada
IF EXISTS (SELECT 1 FROM AppSettings WHERE [Key] = 'company.name' AND ([Value] = '' OR [Value] = 'FRIKAF'))
    UPDATE AppSettings SET [Value] = 'FRIKAF' + NCHAR(174), UpdatedAt = GETDATE() WHERE [Key] = 'company.name';
GO

-- Lotes de stock (cantidad + fecha de vencimiento por producto)
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='ProductStockBatches' AND xtype='U')
BEGIN
    CREATE TABLE ProductStockBatches (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        ProductId INT NOT NULL,
        Quantity INT NOT NULL,
        ExpiryDate DATE NOT NULL,
        Notes NVARCHAR(500) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT FK_ProductStockBatches_Product FOREIGN KEY (ProductId) REFERENCES Products(Id) ON DELETE CASCADE
    );
    CREATE INDEX IX_ProductStockBatches_ProductId ON ProductStockBatches (ProductId);
    CREATE INDEX IX_ProductStockBatches_ExpiryDate ON ProductStockBatches (ExpiryDate);
END
GO

-- ============================================================
-- INVENTARIOS: Depositos + Movimientos de stock
-- ============================================================
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Warehouses' AND xtype='U')
BEGIN
    CREATE TABLE Warehouses (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Code NVARCHAR(30) NOT NULL,
        Name NVARCHAR(150) NOT NULL,
        Address NVARCHAR(300) NULL,
        Notes NVARCHAR(500) NULL,
        IsDefault BIT NOT NULL DEFAULT 0,
        IsActive BIT NOT NULL DEFAULT 1,
        SortOrder INT NOT NULL DEFAULT 0,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT UQ_Warehouses_Code UNIQUE (Code)
    );
    CREATE INDEX IX_Warehouses_IsDefault ON Warehouses (IsDefault);
END
GO

-- Seed de depositos pedidos por el usuario: '9 de abril' (default) y 'Full'.
IF NOT EXISTS (SELECT * FROM Warehouses WHERE Code = '9DEABRIL')
    INSERT INTO Warehouses (Code, Name, IsDefault, IsActive, SortOrder, Notes)
    VALUES ('9DEABRIL', N'9 de abril', 1, 1, 1, N'Deposito principal. Por default toda la mercaderia se ubica aca.');
IF NOT EXISTS (SELECT * FROM Warehouses WHERE Code = 'FULL')
    INSERT INTO Warehouses (Code, Name, IsDefault, IsActive, SortOrder, Notes)
    VALUES ('FULL', N'Full', 0, 1, 2, N'Deposito Full (MercadoLibre / fulfillment).');
GO

-- Movimientos de stock: log de cada ajuste manual hecho desde "Modificacion de stock".
-- Tipo: 'ajuste' (cambia el stock al valor indicado), 'ingreso' (suma), 'egreso' (resta),
-- 'venta' (descuento por venta), 'devolucion', 'rotura', 'merma', etc. — texto libre por ahora.
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='StockMovements' AND xtype='U')
BEGIN
    CREATE TABLE StockMovements (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        ProductId INT NOT NULL,
        WarehouseId INT NOT NULL,
        MovementType NVARCHAR(30) NOT NULL,    -- 'ingreso', 'egreso', 'ajuste', 'rotura', 'merma', 'devolucion', 'conteo', 'otro'
        DeltaQuantity DECIMAL(18,3) NOT NULL,   -- decimal para soportar kg con fracciones
        StockBefore DECIMAL(18,3) NOT NULL,
        StockAfter DECIMAL(18,3) NOT NULL,
        Reason NVARCHAR(150) NULL,              -- motivo corto (texto)
        Notes NVARCHAR(500) NULL,               -- detalle opcional
        OperatorName NVARCHAR(100) NULL,        -- quien lo hizo (operador del sistema)
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        CONSTRAINT FK_StockMovements_Product FOREIGN KEY (ProductId) REFERENCES Products(Id) ON DELETE CASCADE,
        CONSTRAINT FK_StockMovements_Warehouse FOREIGN KEY (WarehouseId) REFERENCES Warehouses(Id) ON DELETE NO ACTION
    );
    CREATE INDEX IX_StockMovements_ProductId ON StockMovements (ProductId);
    CREATE INDEX IX_StockMovements_WarehouseId ON StockMovements (WarehouseId);
    CREATE INDEX IX_StockMovements_CreatedAt ON StockMovements (CreatedAt);
END
GO

-- Permiso para inventarios (admin lo recibe automatico via MenuDefinition).
-- Pre-cargamos por las dudas para roles existentes.
IF NOT EXISTS (SELECT * FROM RolePermissions WHERE RoleId = 1 AND MenuKey = 'modificacion-stock')
    INSERT INTO RolePermissions (RoleId, MenuKey) VALUES (1, 'modificacion-stock');
IF NOT EXISTS (SELECT * FROM RolePermissions WHERE RoleId = 1 AND MenuKey = 'depositos')
    INSERT INTO RolePermissions (RoleId, MenuKey) VALUES (1, 'depositos');
IF NOT EXISTS (SELECT * FROM RolePermissions WHERE RoleId = 1 AND MenuKey = 'movimientos-depositos')
    INSERT INTO RolePermissions (RoleId, MenuKey) VALUES (1, 'movimientos-depositos');
IF NOT EXISTS (SELECT * FROM RolePermissions WHERE RoleId = 1 AND MenuKey = 'import-productos')
    INSERT INTO RolePermissions (RoleId, MenuKey) VALUES (1, 'import-productos');
IF NOT EXISTS (SELECT * FROM RolePermissions WHERE RoleId = 1 AND MenuKey = 'actualizacion-stock')
    INSERT INTO RolePermissions (RoleId, MenuKey) VALUES (1, 'actualizacion-stock');
GO

-- Clients (clientes)
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Clients' AND xtype='U')
BEGIN
    CREATE TABLE Clients (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Code NVARCHAR(30) NOT NULL,
        Name NVARCHAR(200) NOT NULL,
        Cuit NVARCHAR(20) NULL,
        Phone NVARCHAR(50) NULL,
        Email NVARCHAR(255) NULL,
        Address NVARCHAR(500) NULL,
        ContactName NVARCHAR(150) NULL,
        Notes NVARCHAR(MAX) NULL,
        IsActive BIT NOT NULL DEFAULT 1,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT UQ_Clients_Code UNIQUE (Code)
    );
    CREATE INDEX IX_Clients_Name ON Clients (Name);
END
GO

-- Permiso de clientes para admin
IF NOT EXISTS (SELECT * FROM RolePermissions WHERE RoleId = 1 AND MenuKey = 'clientes')
BEGIN
    INSERT INTO RolePermissions (RoleId, MenuKey) VALUES (1, 'clientes');
END
GO

-- ============================================================
-- LISTAS DE PRECIOS POR TIPO DE CLIENTE
-- Cada cliente apunta a una lista. Cada lista tiene un % de ajuste
-- sobre el PVP base del producto. Por defecto: Bares -10%, Ventas 0%, MeLi +15%.
-- ============================================================
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='CustomerTiers' AND xtype='U')
BEGIN
    CREATE TABLE CustomerTiers (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Name NVARCHAR(60) NOT NULL,
        Code NVARCHAR(20) NOT NULL,           -- 'bares', 'ventas', 'meli', 'mayorista', etc.
        AdjustmentPercent DECIMAL(6,2) NOT NULL DEFAULT 0, -- ej: -10.00 / 0.00 / 15.00
        IsDefault BIT NOT NULL DEFAULT 0,
        IsActive BIT NOT NULL DEFAULT 1,
        SortOrder INT NOT NULL DEFAULT 0,
        Notes NVARCHAR(500) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT UQ_CustomerTiers_Code UNIQUE (Code)
    );
    CREATE INDEX IX_CustomerTiers_IsDefault ON CustomerTiers (IsDefault);
END
GO

-- Seed inicial de las 3 listas pedidas por el usuario
IF NOT EXISTS (SELECT * FROM CustomerTiers WHERE Code = 'bares')
BEGIN
    INSERT INTO CustomerTiers (Name, Code, AdjustmentPercent, IsDefault, IsActive, SortOrder, Notes)
    VALUES (N'Bares', 'bares', -10.00, 0, 1, 1, N'Precio para bares y locales gastronomicos. Ajuste por compra al por mayor.');
END
IF NOT EXISTS (SELECT * FROM CustomerTiers WHERE Code = 'ventas')
BEGIN
    INSERT INTO CustomerTiers (Name, Code, AdjustmentPercent, IsDefault, IsActive, SortOrder, Notes)
    VALUES (N'Ventas', 'ventas', 0.00, 1, 1, 2, N'Lista por defecto. Precio de venta al publico general.');
END
IF NOT EXISTS (SELECT * FROM CustomerTiers WHERE Code = 'meli')
BEGIN
    INSERT INTO CustomerTiers (Name, Code, AdjustmentPercent, IsDefault, IsActive, SortOrder, Notes)
    VALUES (N'MercadoLibre', 'meli', 15.00, 0, 1, 3, N'Precio que se sube a publicaciones de MeLi. Cubre comisiones y financiacion.');
END
GO

-- Vincular cliente con su lista de precios
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = N'CustomerTierId' AND Object_ID = Object_ID(N'Clients'))
BEGIN
    ALTER TABLE Clients ADD CustomerTierId INT NULL;
    EXEC('ALTER TABLE Clients ADD CONSTRAINT FK_Clients_CustomerTier FOREIGN KEY (CustomerTierId) REFERENCES CustomerTiers(Id) ON DELETE SET NULL');
    CREATE INDEX IX_Clients_CustomerTierId ON Clients (CustomerTierId);
END
GO

-- Companies en las que se muestra cada lista. CSV (ej "FRIKAF,PALANICA").
-- Empty/null = visible en todas las empresas. Mismo patron que Brands.Companies.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = N'Companies' AND Object_ID = Object_ID(N'CustomerTiers'))
BEGIN
    ALTER TABLE CustomerTiers ADD Companies NVARCHAR(200) NULL;
END
GO

-- Asignar la lista por defecto a clientes que no tengan una asignada
UPDATE Clients
SET CustomerTierId = (SELECT TOP 1 Id FROM CustomerTiers WHERE IsDefault = 1)
WHERE CustomerTierId IS NULL;
GO

-- Tabla de precios especiales (override) por producto + lista
-- Si existe una fila aca, gana sobre el calculo automatico (RetailPrice * (1 + Adjustment%)).
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='ProductPriceOverrides' AND xtype='U')
BEGIN
    CREATE TABLE ProductPriceOverrides (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        ProductId INT NOT NULL,
        CustomerTierId INT NOT NULL,
        Price DECIMAL(18,2) NOT NULL,         -- Precio sin IVA, mismo criterio que Products.RetailPrice
        Notes NVARCHAR(300) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT FK_PPO_Product FOREIGN KEY (ProductId) REFERENCES Products(Id) ON DELETE CASCADE,
        CONSTRAINT FK_PPO_Tier FOREIGN KEY (CustomerTierId) REFERENCES CustomerTiers(Id) ON DELETE CASCADE,
        CONSTRAINT UQ_PPO_ProductTier UNIQUE (ProductId, CustomerTierId)
    );
    CREATE INDEX IX_PPO_ProductId ON ProductPriceOverrides (ProductId);
    CREATE INDEX IX_PPO_CustomerTierId ON ProductPriceOverrides (CustomerTierId);
END
GO

-- Permiso para listas de precios (admin)
IF NOT EXISTS (SELECT * FROM RolePermissions WHERE RoleId = 1 AND MenuKey = 'listas-precios')
BEGIN
    INSERT INTO RolePermissions (RoleId, MenuKey) VALUES (1, 'listas-precios');
END
GO

-- Vincular productos con marca (FK opcional)
IF NOT EXISTS (
    SELECT * FROM sys.columns WHERE Name = N'BrandId' AND Object_ID = Object_ID(N'Products')
)
BEGIN
    ALTER TABLE Products ADD BrandId INT NULL;
END
GO

IF NOT EXISTS (SELECT * FROM sys.foreign_keys WHERE name = 'FK_Products_Brand')
BEGIN
    ALTER TABLE Products
        ADD CONSTRAINT FK_Products_Brand
        FOREIGN KEY (BrandId) REFERENCES Brands(Id) ON DELETE SET NULL;
END
GO

IF NOT EXISTS (
    SELECT * FROM sys.indexes WHERE name = 'IX_Products_BrandId' AND object_id = Object_ID(N'Products')
)
BEGIN
    CREATE INDEX IX_Products_BrandId ON Products(BrandId);
END
GO

-- Permisos de proveedores y marcas para admin
IF NOT EXISTS (SELECT * FROM RolePermissions WHERE RoleId = 1 AND MenuKey = 'proveedores')
BEGIN
    INSERT INTO RolePermissions (RoleId, MenuKey) VALUES (1, 'proveedores');
END
GO

IF NOT EXISTS (SELECT * FROM RolePermissions WHERE RoleId = 1 AND MenuKey = 'marcas')
BEGIN
    INSERT INTO RolePermissions (RoleId, MenuKey) VALUES (1, 'marcas');
END
GO

-- Combos (agrupacion de productos vendida como una unidad)
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Combos' AND xtype='U')
BEGIN
    CREATE TABLE Combos (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Name NVARCHAR(200) NOT NULL,
        Sku NVARCHAR(100) NULL,
        Description NVARCHAR(MAX) NULL,
        Photo NVARCHAR(MAX) NULL,
        PriceMode NVARCHAR(10) NOT NULL DEFAULT 'auto',
        ManualPrice DECIMAL(18,2) NULL,
        PercentAdjustment DECIMAL(8,2) NULL,
        IsActive BIT NOT NULL DEFAULT 1,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL
    );
    CREATE INDEX IX_Combos_Name ON Combos (Name);
END
GO

IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='ComboItems' AND xtype='U')
BEGIN
    CREATE TABLE ComboItems (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        ComboId INT NOT NULL,
        ProductId INT NOT NULL,
        Quantity INT NOT NULL DEFAULT 1,
        CONSTRAINT FK_ComboItems_Combo FOREIGN KEY (ComboId) REFERENCES Combos(Id) ON DELETE CASCADE,
        CONSTRAINT FK_ComboItems_Product FOREIGN KEY (ProductId) REFERENCES Products(Id) ON DELETE NO ACTION
    );
    CREATE INDEX IX_ComboItems_ComboId ON ComboItems (ComboId);
    CREATE INDEX IX_ComboItems_ProductId ON ComboItems (ProductId);
END
GO

-- Domicilio de entrega del cliente (opcional, distinto del fiscal/facturacion)
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = N'DeliveryAddress' AND Object_ID = Object_ID(N'Clients'))
BEGIN
    ALTER TABLE Clients ADD DeliveryAddress NVARCHAR(500) NULL;
END
GO

-- Snapshot del domicilio de entrega en cada venta (para que el comprobante quede inmutable)
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = N'ClientDeliveryAddressSnapshot' AND Object_ID = Object_ID(N'Sales'))
BEGIN
    ALTER TABLE Sales ADD ClientDeliveryAddressSnapshot NVARCHAR(500) NULL;
END
GO

-- ============================================================
-- ARQUITECTURA DE PRECIOS POR EMPRESA (Opcion B)
-- ============================================================

-- Tabla maestra de empresas (normaliza los strings hardcoded)
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Companies' AND xtype='U')
BEGIN
    CREATE TABLE Companies (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Code NVARCHAR(30) NOT NULL UNIQUE,
        Name NVARCHAR(100) NOT NULL,
        CanSell BIT NOT NULL DEFAULT 1,
        SortOrder INT NOT NULL DEFAULT 0,
        IsActive BIT NOT NULL DEFAULT 1,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL
    );
    INSERT INTO Companies (Code, Name, CanSell, SortOrder) VALUES
        ('INTERVENT', N'INTERVENT', 0, 1),
        ('INTEREVENTOS', N'INTEREVENTOS', 1, 2),
        ('FRIKAF', N'FRIKAF', 1, 3),
        ('PALANICA', N'PALANICA', 1, 4);
END
GO

-- Override de precio por producto+empresa (nivel 1: el mas especifico)
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='ProductCompanyPrices' AND xtype='U')
BEGIN
    CREATE TABLE ProductCompanyPrices (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        ProductId INT NOT NULL,
        CompanyId INT NOT NULL,
        RetailPrice DECIMAL(18,2) NOT NULL,
        UpdatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        CONSTRAINT FK_ProductCompanyPrices_Product FOREIGN KEY (ProductId) REFERENCES Products(Id) ON DELETE CASCADE,
        CONSTRAINT FK_ProductCompanyPrices_Company FOREIGN KEY (CompanyId) REFERENCES Companies(Id),
        CONSTRAINT UQ_ProductCompanyPrices_ProductCompany UNIQUE (ProductId, CompanyId)
    );
    CREATE INDEX IX_ProductCompanyPrices_Company ON ProductCompanyPrices (CompanyId);
END
GO

-- Markup por marca+empresa (nivel 2: si no hay override de producto, calcula con cost*markup)
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='BrandCompanyMarkups' AND xtype='U')
BEGIN
    CREATE TABLE BrandCompanyMarkups (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        BrandId INT NOT NULL,
        CompanyId INT NOT NULL,
        MarkupPercent DECIMAL(8,2) NOT NULL,
        UpdatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        CONSTRAINT FK_BrandCompanyMarkups_Brand FOREIGN KEY (BrandId) REFERENCES Brands(Id) ON DELETE CASCADE,
        CONSTRAINT FK_BrandCompanyMarkups_Company FOREIGN KEY (CompanyId) REFERENCES Companies(Id),
        CONSTRAINT UQ_BrandCompanyMarkups_BrandCompany UNIQUE (BrandId, CompanyId)
    );
    CREATE INDEX IX_BrandCompanyMarkups_Company ON BrandCompanyMarkups (CompanyId);
END
GO

-- FK explicito de Sales -> Company. Hasta hoy era solo CompanyNameSnapshot (texto).
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = N'CompanyId' AND Object_ID = Object_ID(N'Sales'))
BEGIN
    ALTER TABLE Sales ADD CompanyId INT NULL;
    EXEC('ALTER TABLE Sales ADD CONSTRAINT FK_Sales_Company FOREIGN KEY (CompanyId) REFERENCES Companies(Id)');
    CREATE INDEX IX_Sales_CompanyId ON Sales (CompanyId);
END
GO

-- Backfill: matchear ventas viejas con su empresa por el snapshot (ignorando ® y mayusculas)
IF EXISTS (SELECT 1 FROM Sales WHERE CompanyId IS NULL AND CompanyNameSnapshot IS NOT NULL)
BEGIN
    UPDATE s SET s.CompanyId = c.Id
      FROM Sales s
      JOIN Companies c
        ON UPPER(REPLACE(REPLACE(LTRIM(RTRIM(s.CompanyNameSnapshot)), N'®', ''), '''', '')) = UPPER(c.Code)
     WHERE s.CompanyId IS NULL AND s.CompanyNameSnapshot IS NOT NULL;
END
GO

-- BrandCompanyMarkups: agregar modo (PERCENT por default, o PVP para usar el RetailPrice del producto)
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'PriceMode' AND Object_ID = Object_ID('BrandCompanyMarkups'))
BEGIN
    ALTER TABLE BrandCompanyMarkups ADD PriceMode NVARCHAR(20) NOT NULL CONSTRAINT DF_BrandCompanyMarkups_PriceMode DEFAULT 'PERCENT';
END
GO

-- Products: PVP 2 (precio alternativo) y PVP 3 (% sobre costo)
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'RetailPrice2' AND Object_ID = Object_ID('Products'))
BEGIN
    ALTER TABLE Products ADD RetailPrice2 DECIMAL(18,2) NULL;
END
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'Pvp3MarkupPercent' AND Object_ID = Object_ID('Products'))
BEGIN
    ALTER TABLE Products ADD Pvp3MarkupPercent DECIMAL(8,2) NULL;
END
GO

-- ============================================================
-- MODULO ALQUILERES (independiente del resto)
-- Tablas prefijadas con Alq_ para no mezclar con el ERP principal.
-- ============================================================

IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Alq_Equipos' AND xtype='U')
BEGIN
    CREATE TABLE Alq_Equipos (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Sku NVARCHAR(50) NOT NULL,
        Nombre NVARCHAR(200) NOT NULL,
        Categoria NVARCHAR(80) NULL,
        Descripcion NVARCHAR(500) NULL,
        StockTotal INT NOT NULL DEFAULT 0,
        PrecioDiario DECIMAL(18,2) NOT NULL DEFAULT 0,
        PrecioReposicion DECIMAL(18,2) NULL,
        IsActive BIT NOT NULL DEFAULT 1,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT UQ_AlqEquipos_Sku UNIQUE (Sku)
    );
    CREATE INDEX IX_AlqEquipos_Categoria ON Alq_Equipos (Categoria);
END
GO

-- 2026-08-31: presupuestos de alquiler pasados por WhatsApp. Van pegados al TELEFONO
-- (muchos consultan sin ser clientes); los renglones guardan nombre y precio congelados.
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Alq_Cotizaciones' AND xtype='U')
BEGIN
    CREATE TABLE Alq_Cotizaciones (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Telefono NVARCHAR(30) NOT NULL,
        ClienteId INT NULL,
        FechaEvento DATETIME2 NULL,
        FleteZona NVARCHAR(200) NULL,
        FleteMonto DECIMAL(18,2) NOT NULL DEFAULT 0,
        Descuento DECIMAL(18,2) NOT NULL DEFAULT 0,
        Total DECIMAL(18,2) NOT NULL DEFAULT 0,
        Texto NVARCHAR(4000) NULL,
        Operador NVARCHAR(60) NULL,
        ReservaId INT NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE()
    );
    CREATE INDEX IX_AlqCotizaciones_Telefono ON Alq_Cotizaciones (Telefono);
END
GO

IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Alq_CotizacionItems' AND xtype='U')
BEGIN
    CREATE TABLE Alq_CotizacionItems (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        CotizacionId INT NOT NULL,
        EquipoId INT NULL,
        Nombre NVARCHAR(200) NOT NULL,
        Cantidad INT NOT NULL DEFAULT 0,
        PrecioUnitario DECIMAL(18,2) NOT NULL DEFAULT 0,
        CONSTRAINT FK_AlqCotizacionItems_Cotizacion FOREIGN KEY (CotizacionId)
            REFERENCES Alq_Cotizaciones(Id) ON DELETE CASCADE
    );
    CREATE INDEX IX_AlqCotizacionItems_Cotizacion ON Alq_CotizacionItems (CotizacionId);
END
GO

-- 2026-08-31: orden a mano de los equipos en el cotizador (0 = sin ordenar, va al final).
IF COL_LENGTH('Alq_Equipos','Orden') IS NULL
    ALTER TABLE Alq_Equipos ADD Orden INT NOT NULL DEFAULT 0;
GO

-- 2026-08-31: precios de flete por zona/localidad, para cotizar alquileres rapido.
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Alq_Fletes' AND xtype='U')
BEGIN
    CREATE TABLE Alq_Fletes (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Zona NVARCHAR(120) NOT NULL,
        Precio DECIMAL(18,2) NOT NULL DEFAULT 0,
        Notas NVARCHAR(300) NULL,
        IsActive BIT NOT NULL DEFAULT 1,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT UQ_AlqFletes_Zona UNIQUE (Zona)
    );
END
GO

IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Alq_Clientes' AND xtype='U')
BEGIN
    CREATE TABLE Alq_Clientes (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Nombre NVARCHAR(200) NOT NULL,
        Empresa NVARCHAR(200) NULL,
        Telefono NVARCHAR(50) NULL,
        Email NVARCHAR(200) NULL,
        DireccionDefault NVARCHAR(300) NULL,
        Notas NVARCHAR(1000) NULL,
        IsActive BIT NOT NULL DEFAULT 1,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL
    );
    CREATE INDEX IX_AlqClientes_Nombre ON Alq_Clientes (Nombre);
END
GO

IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Alq_Reservas' AND xtype='U')
BEGIN
    CREATE TABLE Alq_Reservas (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Numero NVARCHAR(20) NOT NULL,
        ClienteId INT NOT NULL,
        FechaEntrega DATE NOT NULL,
        FechaRetiro DATE NOT NULL,
        DireccionEvento NVARCHAR(300) NULL,
        LatitudEvento DECIMAL(10,7) NULL,
        LongitudEvento DECIMAL(10,7) NULL,
        MontoTotal DECIMAL(18,2) NOT NULL DEFAULT 0,
        Sena DECIMAL(18,2) NOT NULL DEFAULT 0,
        Estado NVARCHAR(30) NOT NULL DEFAULT 'reservado',
        Notas NVARCHAR(1000) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT FK_AlqReservas_Cliente FOREIGN KEY (ClienteId) REFERENCES Alq_Clientes(Id),
        CONSTRAINT UQ_AlqReservas_Numero UNIQUE (Numero)
    );
    CREATE INDEX IX_AlqReservas_Fechas ON Alq_Reservas (FechaEntrega, FechaRetiro);
    CREATE INDEX IX_AlqReservas_Estado ON Alq_Reservas (Estado);
END
GO

IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Alq_ReservaItems' AND xtype='U')
BEGIN
    CREATE TABLE Alq_ReservaItems (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        ReservaId INT NOT NULL,
        EquipoId INT NOT NULL,
        Cantidad INT NOT NULL,
        PrecioUnitario DECIMAL(18,2) NOT NULL DEFAULT 0,
        CONSTRAINT FK_AlqReservaItems_Reserva FOREIGN KEY (ReservaId) REFERENCES Alq_Reservas(Id) ON DELETE CASCADE,
        CONSTRAINT FK_AlqReservaItems_Equipo FOREIGN KEY (EquipoId) REFERENCES Alq_Equipos(Id)
    );
    CREATE INDEX IX_AlqReservaItems_Reserva ON Alq_ReservaItems (ReservaId);
    CREATE INDEX IX_AlqReservaItems_Equipo ON Alq_ReservaItems (EquipoId);
END
GO

-- Permiso del modulo (admin)
IF NOT EXISTS (SELECT * FROM RolePermissions WHERE RoleId = 1 AND MenuKey = 'alquileres')
BEGIN
    INSERT INTO RolePermissions (RoleId, MenuKey) VALUES (1, 'alquileres');
END
GO

-- Alq_Clientes: campos adicionales (DNI/CUIT, telefono 2, piso, depto, barrio, entre calles)
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'DniCuit' AND Object_ID = Object_ID('Alq_Clientes'))
    ALTER TABLE Alq_Clientes ADD DniCuit NVARCHAR(50) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'Telefono2' AND Object_ID = Object_ID('Alq_Clientes'))
    ALTER TABLE Alq_Clientes ADD Telefono2 NVARCHAR(50) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'Piso' AND Object_ID = Object_ID('Alq_Clientes'))
    ALTER TABLE Alq_Clientes ADD Piso NVARCHAR(20) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'Depto' AND Object_ID = Object_ID('Alq_Clientes'))
    ALTER TABLE Alq_Clientes ADD Depto NVARCHAR(20) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'Barrio' AND Object_ID = Object_ID('Alq_Clientes'))
    ALTER TABLE Alq_Clientes ADD Barrio NVARCHAR(100) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'EntreCalles' AND Object_ID = Object_ID('Alq_Clientes'))
    ALTER TABLE Alq_Clientes ADD EntreCalles NVARCHAR(200) NULL;
GO

-- Alq_Reservas: horarios del evento + descuento
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'HoraInicio' AND Object_ID = Object_ID('Alq_Reservas'))
    ALTER TABLE Alq_Reservas ADD HoraInicio NVARCHAR(8) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'HoraFin' AND Object_ID = Object_ID('Alq_Reservas'))
    ALTER TABLE Alq_Reservas ADD HoraFin NVARCHAR(8) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'Descuento' AND Object_ID = Object_ID('Alq_Reservas'))
    ALTER TABLE Alq_Reservas ADD Descuento DECIMAL(18,2) NOT NULL CONSTRAINT DF_AlqReservas_Descuento DEFAULT 0;
GO

-- Condiciones de servicio (texto editable, va al pie del PDF de la reserva)
IF NOT EXISTS (SELECT * FROM AppSettings WHERE [Key] = 'alq.condiciones')
BEGIN
    INSERT INTO AppSettings ([Key], Value, UpdatedAt)
    VALUES ('alq.condiciones',
'Las entregas y retiros son en puerta / planta baja / ascensor. No subimos escaleras. El servicio NO incluye acomodamiento.

Su reserva es confirmada una vez que le enviamos el archivo PDF. Es FUNDAMENTAL revisar que la fecha, cantidades e importe sean correctos.',
        GETDATE());
END
GO

-- ============================================================
-- MODULO NOMINAS (independiente del resto)
-- Tablas prefijadas con Nom_ para no mezclar con Empleados/Sueldos del ERP principal.
-- ============================================================

IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Nom_Empleados' AND xtype='U')
BEGIN
    CREATE TABLE Nom_Empleados (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Nombre NVARCHAR(200) NOT NULL,
        Documento NVARCHAR(50) NULL,
        Puesto NVARCHAR(100) NULL,
        FechaIngreso DATE NOT NULL,
        SueldoBase DECIMAL(18,2) NOT NULL DEFAULT 0,
        ValorHora DECIMAL(18,2) NOT NULL DEFAULT 0,
        ComisionPorcentaje DECIMAL(8,2) NULL,
        ComisionPorKg DECIMAL(18,2) NOT NULL DEFAULT 0,
        BonoFijo DECIMAL(18,2) NOT NULL DEFAULT 0,
        IsActive BIT NOT NULL DEFAULT 1,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL
    );
    CREATE INDEX IX_NomEmpleados_Nombre ON Nom_Empleados (Nombre);
END
GO

-- Migracion: agregar ComisionPorKg a Nom_Empleados (instalaciones existentes)
IF EXISTS (SELECT * FROM sysobjects WHERE name='Nom_Empleados' AND xtype='U')
   AND NOT EXISTS (SELECT * FROM sys.columns WHERE Name='ComisionPorKg' AND Object_ID=OBJECT_ID('Nom_Empleados'))
BEGIN
    ALTER TABLE Nom_Empleados ADD ComisionPorKg DECIMAL(18,2) NOT NULL DEFAULT 0;
END
GO

-- Migracion: agregar BonoFijo a Nom_Empleados (instalaciones existentes)
IF EXISTS (SELECT * FROM sysobjects WHERE name='Nom_Empleados' AND xtype='U')
   AND NOT EXISTS (SELECT * FROM sys.columns WHERE Name='BonoFijo' AND Object_ID=OBJECT_ID('Nom_Empleados'))
BEGIN
    ALTER TABLE Nom_Empleados ADD BonoFijo DECIMAL(18,2) NOT NULL DEFAULT 0;
END
GO

-- Migracion: agregar KgCafe a Nom_Liquidaciones (instalaciones existentes)
IF EXISTS (SELECT * FROM sysobjects WHERE name='Nom_Liquidaciones' AND xtype='U')
   AND NOT EXISTS (SELECT * FROM sys.columns WHERE Name='KgCafe' AND Object_ID=OBJECT_ID('Nom_Liquidaciones'))
BEGIN
    ALTER TABLE Nom_Liquidaciones ADD KgCafe DECIMAL(18,2) NOT NULL DEFAULT 0;
END
GO

-- 2026-06-08: Modalidad de sueldo (mensual / diario) + JornalDiario en Nom_Empleados
IF EXISTS (SELECT * FROM sysobjects WHERE name='Nom_Empleados' AND xtype='U')
   AND NOT EXISTS (SELECT * FROM sys.columns WHERE Name='ModalidadSueldo' AND Object_ID=OBJECT_ID('Nom_Empleados'))
BEGIN
    ALTER TABLE Nom_Empleados ADD ModalidadSueldo NVARCHAR(20) NOT NULL DEFAULT 'mensual';
END
GO
IF EXISTS (SELECT * FROM sysobjects WHERE name='Nom_Empleados' AND xtype='U')
   AND NOT EXISTS (SELECT * FROM sys.columns WHERE Name='JornalDiario' AND Object_ID=OBJECT_ID('Nom_Empleados'))
BEGIN
    ALTER TABLE Nom_Empleados ADD JornalDiario DECIMAL(18,2) NOT NULL DEFAULT 0;
END
GO

-- 2026-07-31: datos personales / administrativos en la ficha del empleado
-- (fecha de alta, datos bancarios, domicilio, teléfonos, mail). Todos opcionales (NULL).
IF EXISTS (SELECT * FROM sysobjects WHERE name='Nom_Empleados' AND xtype='U')
   AND NOT EXISTS (SELECT * FROM sys.columns WHERE Name='FechaAlta' AND Object_ID=OBJECT_ID('Nom_Empleados'))
BEGIN
    ALTER TABLE Nom_Empleados ADD FechaAlta DATE NULL;
END
GO
IF EXISTS (SELECT * FROM sysobjects WHERE name='Nom_Empleados' AND xtype='U')
   AND NOT EXISTS (SELECT * FROM sys.columns WHERE Name='Banco' AND Object_ID=OBJECT_ID('Nom_Empleados'))
BEGIN
    ALTER TABLE Nom_Empleados ADD Banco NVARCHAR(150) NULL;
END
GO
IF EXISTS (SELECT * FROM sysobjects WHERE name='Nom_Empleados' AND xtype='U')
   AND NOT EXISTS (SELECT * FROM sys.columns WHERE Name='Cbu' AND Object_ID=OBJECT_ID('Nom_Empleados'))
BEGIN
    ALTER TABLE Nom_Empleados ADD Cbu NVARCHAR(60) NULL;
END
GO
IF EXISTS (SELECT * FROM sysobjects WHERE name='Nom_Empleados' AND xtype='U')
   AND NOT EXISTS (SELECT * FROM sys.columns WHERE Name='Alias' AND Object_ID=OBJECT_ID('Nom_Empleados'))
BEGIN
    ALTER TABLE Nom_Empleados ADD Alias NVARCHAR(120) NULL;
END
GO
IF EXISTS (SELECT * FROM sysobjects WHERE name='Nom_Empleados' AND xtype='U')
   AND NOT EXISTS (SELECT * FROM sys.columns WHERE Name='Domicilio' AND Object_ID=OBJECT_ID('Nom_Empleados'))
BEGIN
    ALTER TABLE Nom_Empleados ADD Domicilio NVARCHAR(300) NULL;
END
GO
IF EXISTS (SELECT * FROM sysobjects WHERE name='Nom_Empleados' AND xtype='U')
   AND NOT EXISTS (SELECT * FROM sys.columns WHERE Name='TelefonoContacto' AND Object_ID=OBJECT_ID('Nom_Empleados'))
BEGIN
    ALTER TABLE Nom_Empleados ADD TelefonoContacto NVARCHAR(60) NULL;
END
GO
IF EXISTS (SELECT * FROM sysobjects WHERE name='Nom_Empleados' AND xtype='U')
   AND NOT EXISTS (SELECT * FROM sys.columns WHERE Name='TelefonoFamiliar' AND Object_ID=OBJECT_ID('Nom_Empleados'))
BEGIN
    ALTER TABLE Nom_Empleados ADD TelefonoFamiliar NVARCHAR(60) NULL;
END
GO
IF EXISTS (SELECT * FROM sysobjects WHERE name='Nom_Empleados' AND xtype='U')
   AND NOT EXISTS (SELECT * FROM sys.columns WHERE Name='Email' AND Object_ID=OBJECT_ID('Nom_Empleados'))
BEGIN
    ALTER TABLE Nom_Empleados ADD Email NVARCHAR(200) NULL;
END
GO

-- 2026-07-31: documentación personal adjunta por empleado (DNI, contrato, certificados...).
-- Contenido EN LA BASE (VARBINARY) para que entre en los backups. Borra en cascada con el empleado.
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Nom_EmpleadoArchivos' AND xtype='U')
BEGIN
    CREATE TABLE Nom_EmpleadoArchivos (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        EmpleadoId INT NOT NULL,
        FileName NVARCHAR(255) NOT NULL,
        ContentType NVARCHAR(120) NOT NULL DEFAULT 'application/pdf',
        FileSize BIGINT NOT NULL DEFAULT 0,
        Contenido VARBINARY(MAX) NOT NULL,
        UploadedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        UploadedBy NVARCHAR(120) NULL,
        CONSTRAINT FK_NomEmpArch_Emp FOREIGN KEY (EmpleadoId) REFERENCES Nom_Empleados(Id) ON DELETE CASCADE
    );
    CREATE INDEX IX_NomEmpArch_Emp ON Nom_EmpleadoArchivos (EmpleadoId);
END
GO

-- 2026-06-08: DiasTrabajados en Nom_Liquidaciones (solo se usa si empleado es modalidad diaria)
IF EXISTS (SELECT * FROM sysobjects WHERE name='Nom_Liquidaciones' AND xtype='U')
   AND NOT EXISTS (SELECT * FROM sys.columns WHERE Name='DiasTrabajados' AND Object_ID=OBJECT_ID('Nom_Liquidaciones'))
BEGIN
    ALTER TABLE Nom_Liquidaciones ADD DiasTrabajados DECIMAL(5,2) NOT NULL DEFAULT 0;
END
GO

IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Nom_Liquidaciones' AND xtype='U')
BEGIN
    CREATE TABLE Nom_Liquidaciones (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        EmpleadoId INT NOT NULL,
        Anio INT NOT NULL,
        Mes INT NOT NULL,
        HorasTrabajadas DECIMAL(8,2) NOT NULL DEFAULT 0,
        HorasExtra DECIMAL(8,2) NOT NULL DEFAULT 0,
        RecargoHsExtraPct DECIMAL(8,2) NOT NULL DEFAULT 0,
        DiasAusencia DECIMAL(5,2) NOT NULL DEFAULT 0,
        DiasVacaciones DECIMAL(5,2) NOT NULL DEFAULT 0,
        SueldoBase DECIMAL(18,2) NOT NULL DEFAULT 0,
        MontoHsExtra DECIMAL(18,2) NOT NULL DEFAULT 0,
        KgCafe DECIMAL(18,2) NOT NULL DEFAULT 0,
        Comision DECIMAL(18,2) NOT NULL DEFAULT 0,
        Bonos DECIMAL(18,2) NOT NULL DEFAULT 0,
        Aguinaldo DECIMAL(18,2) NOT NULL DEFAULT 0,
        DescuentoFaltas DECIMAL(18,2) NOT NULL DEFAULT 0,
        Adelantos DECIMAL(18,2) NOT NULL DEFAULT 0,
        OtrosDescuentos DECIMAL(18,2) NOT NULL DEFAULT 0,
        TotalGanado DECIMAL(18,2) NOT NULL DEFAULT 0,
        TotalDescuentos DECIMAL(18,2) NOT NULL DEFAULT 0,
        NetoAPagar DECIMAL(18,2) NOT NULL DEFAULT 0,
        Estado NVARCHAR(20) NOT NULL DEFAULT 'pendiente',
        Notas NVARCHAR(1000) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT FK_NomLiq_Empleado FOREIGN KEY (EmpleadoId) REFERENCES Nom_Empleados(Id),
        CONSTRAINT UQ_NomLiq_EmpleadoMes UNIQUE (EmpleadoId, Anio, Mes)
    );
    CREATE INDEX IX_NomLiq_AnioMes ON Nom_Liquidaciones (Anio, Mes);
    CREATE INDEX IX_NomLiq_Estado ON Nom_Liquidaciones (Estado);
END
GO

-- Migracion: si la tabla ya existia (instalacion vieja), agregar la columna
-- Aguinaldo. Default 0 asi liquidaciones existentes no se rompen.
IF EXISTS (SELECT * FROM sysobjects WHERE name='Nom_Liquidaciones' AND xtype='U')
   AND NOT EXISTS (SELECT * FROM sys.columns WHERE Name='Aguinaldo' AND Object_ID=OBJECT_ID('Nom_Liquidaciones'))
BEGIN
    ALTER TABLE Nom_Liquidaciones ADD Aguinaldo DECIMAL(18,2) NOT NULL DEFAULT 0;
END
GO

IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Nom_Pagos' AND xtype='U')
BEGIN
    CREATE TABLE Nom_Pagos (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        LiquidacionId INT NOT NULL,
        FechaPago DATE NOT NULL,
        Metodo NVARCHAR(50) NOT NULL,
        Monto DECIMAL(18,2) NOT NULL,
        Concepto NVARCHAR(30) NOT NULL DEFAULT 'sueldo',
        Detalle NVARCHAR(500) NULL,
        Notas NVARCHAR(500) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        CONSTRAINT FK_NomPago_Liq FOREIGN KEY (LiquidacionId) REFERENCES Nom_Liquidaciones(Id) ON DELETE CASCADE
    );
    CREATE INDEX IX_NomPago_Liq ON Nom_Pagos (LiquidacionId);
    CREATE INDEX IX_NomPago_Fecha ON Nom_Pagos (FechaPago);
END
GO

-- 2026-07-01: archivos adjuntos de una liquidacion (recibo, nomina, aguinaldo). Se pueden subir varios.
-- El contenido va EN LA BASE (VARBINARY) a proposito, para que entre en los backups de la DB.
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Nom_NominaArchivos' AND xtype='U')
BEGIN
    CREATE TABLE Nom_NominaArchivos (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        LiquidacionId INT NOT NULL,
        FileName NVARCHAR(255) NOT NULL,
        ContentType NVARCHAR(120) NOT NULL DEFAULT 'application/pdf',
        FileSize BIGINT NOT NULL DEFAULT 0,
        Contenido VARBINARY(MAX) NOT NULL,
        UploadedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        UploadedBy NVARCHAR(120) NULL,
        CONSTRAINT FK_NomArch_Liq FOREIGN KEY (LiquidacionId) REFERENCES Nom_Liquidaciones(Id) ON DELETE CASCADE
    );
    CREATE INDEX IX_NomArch_Liq ON Nom_NominaArchivos (LiquidacionId);
END
GO

-- Migracion: si la tabla Nom_Pagos ya existe (instalaciones viejas), agregamos
-- las columnas Concepto y Detalle. Concepto NOT NULL con default 'sueldo' asi
-- los pagos previos quedan etiquetados como sueldo (el usuario puede borrarlos
-- y recrearlos con el concepto correcto si necesita).
IF EXISTS (SELECT * FROM sysobjects WHERE name='Nom_Pagos' AND xtype='U')
   AND NOT EXISTS (SELECT * FROM sys.columns WHERE Name='Concepto' AND Object_ID=OBJECT_ID('Nom_Pagos'))
BEGIN
    ALTER TABLE Nom_Pagos ADD Concepto NVARCHAR(30) NOT NULL DEFAULT 'sueldo';
END
GO

IF EXISTS (SELECT * FROM sysobjects WHERE name='Nom_Pagos' AND xtype='U')
   AND NOT EXISTS (SELECT * FROM sys.columns WHERE Name='Detalle' AND Object_ID=OBJECT_ID('Nom_Pagos'))
BEGIN
    ALTER TABLE Nom_Pagos ADD Detalle NVARCHAR(500) NULL;
END
GO

IF NOT EXISTS (SELECT * FROM RolePermissions WHERE RoleId = 1 AND MenuKey = 'nominas')
BEGIN
    INSERT INTO RolePermissions (RoleId, MenuKey) VALUES (1, 'nominas');
END
GO

-- ============================================================
-- BOVEDA DE CONTRASEÑAS (modulo independiente, una bóveda compartida)
-- ============================================================

IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Vault_Settings' AND xtype='U')
BEGIN
    CREATE TABLE Vault_Settings (
        Id INT NOT NULL PRIMARY KEY,
        MasterPasswordHash NVARCHAR(255) NOT NULL,
        KdfSalt NVARCHAR(64) NOT NULL,
        AutoLockMinutes INT NOT NULL DEFAULT 5,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL
    );
END
GO

IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Vault_Entries' AND xtype='U')
BEGIN
    CREATE TABLE Vault_Entries (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Servicio NVARCHAR(200) NOT NULL,
        Categoria NVARCHAR(100) NULL,
        UsuarioEnc NVARCHAR(MAX) NOT NULL,
        OtroEnc NVARCHAR(MAX) NULL,
        PasswordEnc NVARCHAR(MAX) NOT NULL,
        PinEnc NVARCHAR(MAX) NULL,
        MailEnc NVARCHAR(MAX) NULL,
        EnlaceEnc NVARCHAR(MAX) NULL,
        NotasEnc NVARCHAR(MAX) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL
    );
    CREATE INDEX IX_VaultEntries_Servicio ON Vault_Entries (Servicio);
    CREATE INDEX IX_VaultEntries_Categoria ON Vault_Entries (Categoria);
END
ELSE
BEGIN
    -- Migración: agregar columnas nuevas si la tabla ya existía
    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='Categoria' AND Object_ID=Object_ID('Vault_Entries'))
        ALTER TABLE Vault_Entries ADD Categoria NVARCHAR(100) NULL;
    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='OtroEnc' AND Object_ID=Object_ID('Vault_Entries'))
        ALTER TABLE Vault_Entries ADD OtroEnc NVARCHAR(MAX) NULL;
    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='PinEnc' AND Object_ID=Object_ID('Vault_Entries'))
        ALTER TABLE Vault_Entries ADD PinEnc NVARCHAR(MAX) NULL;
    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='MailEnc' AND Object_ID=Object_ID('Vault_Entries'))
        ALTER TABLE Vault_Entries ADD MailEnc NVARCHAR(MAX) NULL;
    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='EnlaceEnc' AND Object_ID=Object_ID('Vault_Entries'))
        ALTER TABLE Vault_Entries ADD EnlaceEnc NVARCHAR(MAX) NULL;
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE Name='IX_VaultEntries_Categoria' AND Object_ID=Object_ID('Vault_Entries'))
        CREATE INDEX IX_VaultEntries_Categoria ON Vault_Entries (Categoria);
END
GO

IF NOT EXISTS (SELECT * FROM RolePermissions WHERE RoleId = 1 AND MenuKey = 'vault')
BEGIN
    INSERT INTO RolePermissions (RoleId, MenuKey) VALUES (1, 'vault');
END
GO

-- Postits del dashboard (block de notas compartido)
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Postits' AND xtype='U')
BEGIN
    CREATE TABLE Postits (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Texto NVARCHAR(MAX) NOT NULL,
        Color NVARCHAR(20) NOT NULL DEFAULT 'amarillo',
        CreadoPor NVARCHAR(100) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL
    );
    CREATE INDEX IX_Postits_CreatedAt ON Postits (CreatedAt DESC);
END
GO

-- ============================================================
-- VISITAS (2026-08-05): recibos de visita / cambio de producto.
-- Similar a una venta pero centrado en una descripcion libre, con QR,
-- firma del cliente y seguimiento (pendiente -> realizada).
-- ============================================================
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Visitas' AND xtype='U')
BEGIN
    CREATE TABLE Visitas (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        ClienteId INT NULL,
        ClienteNombre NVARCHAR(200) NOT NULL,
        Direccion NVARCHAR(500) NULL,
        Localidad NVARCHAR(150) NULL,
        Telefono NVARCHAR(50) NULL,
        Descripcion NVARCHAR(MAX) NOT NULL,
        Estado NVARCHAR(20) NOT NULL DEFAULT 'pendiente',
        FirmaBase64 NVARCHAR(MAX) NULL,
        NombreFirmante NVARCHAR(200) NULL,
        PublicToken NVARCHAR(64) NULL,
        ComentarioResolucion NVARCHAR(MAX) NULL,
        RealizadaAt DATETIME2 NULL,
        MapeoLat DECIMAL(10,7) NULL,
        MapeoLng DECIMAL(10,7) NULL,
        CreadoPor NVARCHAR(100) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL
    );
    CREATE INDEX IX_Visitas_CreatedAt ON Visitas (CreatedAt DESC);
    CREATE UNIQUE NONCLUSTERED INDEX IX_Visitas_PublicToken
        ON Visitas(PublicToken) WHERE PublicToken IS NOT NULL;
END
GO

-- 2026-08-05: numero de comprobante correlativo para las visitas ("Visita N° 0001")
IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id=OBJECT_ID('Visitas') AND name='Numero')
BEGIN
    ALTER TABLE Visitas ADD Numero INT NOT NULL DEFAULT 0;
END
GO
-- 2026-08-05: preparacion de pedidos (tablero de Osmar) para visitas
IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id=OBJECT_ID('Visitas') AND name='EnPreparacion')
BEGIN
    ALTER TABLE Visitas ADD EnPreparacion BIT NOT NULL DEFAULT 0;
END
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id=OBJECT_ID('Visitas') AND name='PreparadoAt')
BEGIN
    ALTER TABLE Visitas ADD PreparadoAt DATETIME2 NULL;
END
GO
-- Backfill de visitas viejas: numera por orden de creacion las que quedaron en 0
IF EXISTS (SELECT 1 FROM Visitas WHERE Numero = 0)
BEGIN
    ;WITH num AS (
        SELECT Id, ROW_NUMBER() OVER (ORDER BY CreatedAt, Id) AS rn
        FROM Visitas WHERE Numero = 0
    )
    UPDATE Visitas SET Numero = num.rn
    FROM Visitas v JOIN num ON v.Id = num.Id;
END
GO

-- ============================================================
-- MODULO CAFE (independiente del resto)
-- Negocio de venta de cafe e insumos. Tablas prefijadas con Cafe_.
-- ============================================================

IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Cafe_Clientes' AND xtype='U')
BEGIN
    CREATE TABLE Cafe_Clientes (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Nombre NVARCHAR(200) NOT NULL,
        Tipo NVARCHAR(20) NOT NULL DEFAULT 'OTRO',
        Telefono NVARCHAR(50) NULL,
        Direccion NVARCHAR(300) NULL,
        Notas NVARCHAR(500) NULL,
        IsActive BIT NOT NULL DEFAULT 1,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL
    );
    CREATE INDEX IX_CafeClientes_Tipo ON Cafe_Clientes (Tipo);
    CREATE INDEX IX_CafeClientes_Nombre ON Cafe_Clientes (Nombre);
END
GO

-- Migración: código interno correlativo + enlace de Google Maps
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='CodigoInterno' AND Object_ID=OBJECT_ID('Cafe_Clientes'))
    ALTER TABLE Cafe_Clientes ADD CodigoInterno INT NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='MapeoLink' AND Object_ID=OBJECT_ID('Cafe_Clientes'))
    ALTER TABLE Cafe_Clientes ADD MapeoLink NVARCHAR(500) NULL;
GO
-- Coordenadas extraídas del link de Google Maps (resuelve el redirect del link corto y
-- saca lat/lng). Se guardan para usar en el mapa Leaflet del Mapeo y para no depender
-- del link en el futuro (si Google cambia formato, ya tenemos las coords).
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='MapeoLat' AND Object_ID=OBJECT_ID('Cafe_Clientes'))
    ALTER TABLE Cafe_Clientes ADD MapeoLat DECIMAL(10,7) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='MapeoLng' AND Object_ID=OBJECT_ID('Cafe_Clientes'))
    ALTER TABLE Cafe_Clientes ADD MapeoLng DECIMAL(10,7) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name='IX_CafeClientes_CodigoInterno' AND object_id=OBJECT_ID('Cafe_Clientes'))
BEGIN
    CREATE INDEX IX_CafeClientes_CodigoInterno ON Cafe_Clientes (CodigoInterno) WHERE CodigoInterno IS NOT NULL;
END
GO

-- 2026-07-29: Direcciones de ENTREGA por cliente (varias por cliente). Al hacer una venta
-- se elige cuál es la de esa entrega. La columna vieja Cafe_Clientes.DomicilioEntrega queda
-- como fallback (dirección principal) para clientes que todavía no cargaron lista.
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Cafe_ClienteDirecciones' AND xtype='U')
BEGIN
    CREATE TABLE Cafe_ClienteDirecciones (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        ClienteId INT NOT NULL,
        Etiqueta NVARCHAR(120) NULL,
        Direccion NVARCHAR(300) NOT NULL,
        EntreCalles NVARCHAR(200) NULL,
        NotasInternas NVARCHAR(500) NULL,
        Localidad NVARCHAR(150) NULL,
        Ciudad NVARCHAR(150) NULL,
        Cp NVARCHAR(20) NULL,
        Telefono NVARCHAR(50) NULL,
        MapeoLink NVARCHAR(500) NULL,
        MapeoLat DECIMAL(10,7) NULL,
        MapeoLng DECIMAL(10,7) NULL,
        EsPrincipal BIT NOT NULL DEFAULT 0,
        IsActive BIT NOT NULL DEFAULT 1,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT FK_CafeClienteDirecciones_Cliente FOREIGN KEY (ClienteId) REFERENCES Cafe_Clientes(Id) ON DELETE CASCADE
    );
    CREATE INDEX IX_CafeClienteDirecciones_Cliente ON Cafe_ClienteDirecciones (ClienteId);
END
GO

-- 2026-07-30: notas internas por domicilio (para bases que ya tenían la tabla creada).
IF COL_LENGTH('Cafe_ClienteDirecciones', 'NotasInternas') IS NULL
    ALTER TABLE Cafe_ClienteDirecciones ADD NotasInternas NVARCHAR(500) NULL;
GO

IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Cafe_Productos' AND xtype='U')
BEGIN
    CREATE TABLE Cafe_Productos (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Nombre NVARCHAR(200) NOT NULL,
        Categoria NVARCHAR(20) NOT NULL DEFAULT 'CAFE',
        Costo DECIMAL(18,2) NOT NULL DEFAULT 0,
        PrecioPorKg DECIMAL(18,2) NULL,
        Pvp1 DECIMAL(18,2) NULL,
        Pvp2 DECIMAL(18,2) NULL,
        StockGramos DECIMAL(18,3) NOT NULL DEFAULT 0,
        StockUnidades INT NOT NULL DEFAULT 0,
        Notas NVARCHAR(500) NULL,
        IsActive BIT NOT NULL DEFAULT 1,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL
    );
    CREATE INDEX IX_CafeProductos_Categoria ON Cafe_Productos (Categoria);
    CREATE INDEX IX_CafeProductos_Nombre ON Cafe_Productos (Nombre);
END
GO

-- 2026-08-05: estado de la foto por producto (aprobada / reportada erronea) a nivel sistema.
-- No toca la foto de MeLi. Un registro por producto; apenas uno la marca lo ven todos.
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Cafe_ProductoFoto' AND xtype='U')
BEGIN
    CREATE TABLE Cafe_ProductoFoto (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        CafeProductoId INT NOT NULL,
        Estado NVARCHAR(20) NULL,
        Usuario NVARCHAR(100) NULL,
        Comentario NVARCHAR(500) NULL,
        UpdatedAt DATETIME2 NOT NULL DEFAULT GETDATE()
    );
    CREATE UNIQUE INDEX UX_CafeProductoFoto_Producto ON Cafe_ProductoFoto (CafeProductoId);
END
GO

-- 2026-08-05 (Paso 3): foto propia subida por el deposito (por QR). Columnas nuevas (guardadas).
IF COL_LENGTH('Cafe_ProductoFoto', 'FotoPropiaArchivo') IS NULL
    ALTER TABLE Cafe_ProductoFoto ADD FotoPropiaArchivo NVARCHAR(200) NULL;
GO
IF COL_LENGTH('Cafe_ProductoFoto', 'FotoPropiaAt') IS NULL
    ALTER TABLE Cafe_ProductoFoto ADD FotoPropiaAt DATETIME2 NULL;
GO

-- 2026-10-01: foto ORIGINAL (con la tela verde/azul) de la que salio la foto propia procesada
-- (Fotos chroma). Se guarda para poder reprocesarla con otra tolerancia sin volver a sacarla.
IF COL_LENGTH('Cafe_ProductoFoto', 'FotoOriginalArchivo') IS NULL
    ALTER TABLE Cafe_ProductoFoto ADD FotoOriginalArchivo NVARCHAR(200) NULL;
GO

-- 2026-10-01: GALERIA de fotos con tela verde/azul. Se sacan muchas seguidas desde el celu sin elegir
-- producto y despues se asignan a un producto, a una publicacion de MeLi, se descargan o se borran.
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Cafe_FotoGaleria' AND xtype='U')
BEGIN
    CREATE TABLE Cafe_FotoGaleria (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Archivo NVARCHAR(200) NULL,
        OriginalArchivo NVARCHAR(200) NOT NULL,
        Color NVARCHAR(10) NOT NULL DEFAULT 'auto',
        Tolerancia INT NOT NULL DEFAULT 50,
        Suavizado INT NOT NULL DEFAULT 40,
        ColorUsado NVARCHAR(10) NULL,
        Aviso NVARCHAR(600) NULL,
        Error NVARCHAR(300) NULL,
        Usuario NVARCHAR(100) NULL,
        ProductoId INT NULL,
        Publicaciones NVARCHAR(400) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETUTCDATE(),
        UpdatedAt DATETIME2 NOT NULL DEFAULT GETUTCDATE()
    );
END
GO

-- 2026-08-05 (Paso 3): token de un solo uso para subir la foto por QR desde el celu (sin login).
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Cafe_ProductoFotoToken' AND xtype='U')
BEGIN
    CREATE TABLE Cafe_ProductoFotoToken (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Token NVARCHAR(64) NOT NULL,
        CafeProductoId INT NOT NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        ExpiresAt DATETIME2 NOT NULL,
        UsedAt DATETIME2 NULL
    );
    CREATE UNIQUE INDEX UX_CafeProductoFotoToken_Token ON Cafe_ProductoFotoToken (Token);
END
GO

-- 2026-10-09: foto propia de los ARMADOS (tacho + tapa, etc.), solo en el sistema. Antes la pantalla de
-- Productos les mostraba la foto del producto que tenia el mismo numero (otra tabla) = foto de otra cosa.
IF COL_LENGTH('Cafe_Combos', 'FotoPropiaArchivo') IS NULL
    ALTER TABLE Cafe_Combos ADD FotoPropiaArchivo NVARCHAR(200) NULL;
GO
IF COL_LENGTH('Cafe_Combos', 'FotoPropiaAt') IS NULL
    ALTER TABLE Cafe_Combos ADD FotoPropiaAt DATETIME2 NULL;
GO
IF COL_LENGTH('Cafe_ProductoFotoToken', 'CafeComboId') IS NULL
    ALTER TABLE Cafe_ProductoFotoToken ADD CafeComboId INT NULL;
GO
-- 2026-10-09: X en Productos sobre la portada de MeLi de un armado = no mostrarla (no toca MeLi).
IF COL_LENGTH('Cafe_Combos', 'FotoMeliOculta') IS NULL
    ALTER TABLE Cafe_Combos ADD FotoMeliOculta BIT NOT NULL CONSTRAINT DF_CafeCombos_FotoMeliOculta DEFAULT 0;
GO

IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Cafe_Settings' AND xtype='U')
BEGIN
    CREATE TABLE Cafe_Settings (
        Id INT NOT NULL PRIMARY KEY,
        CostoFraccionamiento DECIMAL(18,2) NOT NULL DEFAULT 1000,
        RedondeoMultiplo DECIMAL(18,2) NOT NULL DEFAULT 1000,
        MargenOtrosBarPct DECIMAL(8,2) NOT NULL DEFAULT 40,
        MargenOtrosNoBarPct DECIMAL(8,2) NOT NULL DEFAULT 60,
        NegocioNombre NVARCHAR(200) NULL,
        NegocioTelefono NVARCHAR(50) NULL,
        NegocioWhatsappNumero NVARCHAR(50) NULL,
        NegocioDireccion NVARCHAR(300) NULL,
        NegocioCuit NVARCHAR(50) NULL,
        UpdatedAt DATETIME2 NULL
    );
    INSERT INTO Cafe_Settings (Id) VALUES (1);
END
GO

IF NOT EXISTS (SELECT * FROM RolePermissions WHERE RoleId = 1 AND MenuKey = 'cafe')
BEGIN
    INSERT INTO RolePermissions (RoleId, MenuKey) VALUES (1, 'cafe');
END
GO

-- Cafe: ventas y items
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Cafe_Ventas' AND xtype='U')
BEGIN
    CREATE TABLE Cafe_Ventas (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Numero NVARCHAR(20) NOT NULL,
        Fecha DATE NOT NULL,
        ClienteId INT NULL,
        ClienteNombreSnapshot NVARCHAR(200) NULL,
        ClienteTipoSnapshot NVARCHAR(20) NULL,
        Subtotal DECIMAL(18,2) NOT NULL DEFAULT 0,
        Descuento DECIMAL(18,2) NOT NULL DEFAULT 0,
        Total DECIMAL(18,2) NOT NULL DEFAULT 0,
        CostoTotal DECIMAL(18,2) NOT NULL DEFAULT 0,
        Margen DECIMAL(18,2) NOT NULL DEFAULT 0,
        Observaciones NVARCHAR(500) NULL,
        Estado NVARCHAR(20) NOT NULL DEFAULT 'emitido',
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT FK_CafeVentas_Cliente FOREIGN KEY (ClienteId) REFERENCES Cafe_Clientes(Id),
        CONSTRAINT UQ_CafeVentas_Numero UNIQUE (Numero)
    );
    CREATE INDEX IX_CafeVentas_Fecha ON Cafe_Ventas (Fecha);
    CREATE INDEX IX_CafeVentas_Cliente ON Cafe_Ventas (ClienteId);
    CREATE INDEX IX_CafeVentas_Estado ON Cafe_Ventas (Estado);
END
GO

-- Migracion: columnas ARCA en Cafe_Ventas (factura electronica emitida desde el modulo Cafe)
IF EXISTS (SELECT * FROM sysobjects WHERE name='Cafe_Ventas' AND xtype='U')
   AND NOT EXISTS (SELECT * FROM sys.columns WHERE Name='ArcaEstado' AND Object_ID=OBJECT_ID('Cafe_Ventas'))
BEGIN
    ALTER TABLE Cafe_Ventas ADD ArcaEstado NVARCHAR(20) NOT NULL DEFAULT 'no_aplica';
    ALTER TABLE Cafe_Ventas ADD ArcaCae NVARCHAR(20) NULL;
    ALTER TABLE Cafe_Ventas ADD ArcaCaeVto DATETIME2 NULL;
    ALTER TABLE Cafe_Ventas ADD ArcaPtoVta INT NULL;
    ALTER TABLE Cafe_Ventas ADD ArcaCbteNro INT NULL;
    ALTER TABLE Cafe_Ventas ADD ArcaCbteTipoNum INT NULL;
    ALTER TABLE Cafe_Ventas ADD ArcaError NVARCHAR(1000) NULL;
END
GO

-- Migracion: trazabilidad Proforma → Factura (vinculos entre ventas)
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='OrigenVentaId' AND Object_ID=OBJECT_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD OrigenVentaId INT NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='FacturadaComoVentaId' AND Object_ID=OBJECT_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD FacturadaComoVentaId INT NULL;
GO
-- 2026-06-09: Nota de Credito Fase 1
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='VentaOrigenNcId' AND Object_ID=OBJECT_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD VentaOrigenNcId INT NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='NotaCreditoVentaId' AND Object_ID=OBJECT_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD NotaCreditoVentaId INT NULL;
GO
-- 2026-07-03: con que certificado/CUIT se emitio la factura (multi-sociedad).
-- NULL = se uso el CUIT del negocio por default (comportamiento historico).
IF COL_LENGTH('Cafe_Ventas','ArcaWebserviceAccountId') IS NULL
    ALTER TABLE Cafe_Ventas ADD ArcaWebserviceAccountId INT NULL;
GO

-- 2026-08-03: Rotulos/etiquetas de transporte
-- Catalogo de transportes (empresas de transporte con su sucursal/datos)
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Cafe_Transportes' AND xtype='U')
BEGIN
    CREATE TABLE Cafe_Transportes (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Nombre NVARCHAR(150) NOT NULL,
        Direccion NVARCHAR(300) NULL,
        Telefono NVARCHAR(100) NULL,
        Localidad NVARCHAR(150) NULL,
        Provincia NVARCHAR(150) NULL,
        CodigoPostal NVARCHAR(20) NULL,
        PagoDestino BIT NOT NULL DEFAULT 1,
        Activo BIT NOT NULL DEFAULT 1,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL
    );
END
GO

-- Remitentes alternativos para el rotulo (por defecto se usan los Datos del negocio de Cafe_Settings)
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Cafe_Remitentes' AND xtype='U')
BEGIN
    CREATE TABLE Cafe_Remitentes (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Nombre NVARCHAR(200) NOT NULL,
        Cuit NVARCHAR(20) NULL,
        NombreFantasia NVARCHAR(150) NULL,
        Direccion NVARCHAR(300) NULL,
        Telefono NVARCHAR(100) NULL,
        Localidad NVARCHAR(150) NULL,
        Provincia NVARCHAR(150) NULL,
        CodigoPostal NVARCHAR(20) NULL,
        Activo BIT NOT NULL DEFAULT 1,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL
    );
END
GO

-- Campos de rotulo/transporte en la venta
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='TransporteId' AND Object_ID=OBJECT_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD TransporteId INT NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='RemitenteId' AND Object_ID=OBJECT_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD RemitenteId INT NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='CantidadBultos' AND Object_ID=OBJECT_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD CantidadBultos INT NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='EsFragil' AND Object_ID=OBJECT_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD EsFragil BIT NOT NULL DEFAULT 0;
GO

IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Cafe_VentaItems' AND xtype='U')
BEGIN
    CREATE TABLE Cafe_VentaItems (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        VentaId INT NOT NULL,
        ProductoId INT NULL,   -- nullable para soportar items de "concepto libre" sin producto del catalogo
        EsConceptoLibre BIT NOT NULL DEFAULT 0,
        ProductoNombreSnapshot NVARCHAR(200) NOT NULL,
        Categoria NVARCHAR(20) NOT NULL,
        Formato NVARCHAR(20) NOT NULL,
        Cantidad INT NOT NULL,
        PrecioUnitario DECIMAL(18,2) NOT NULL,
        CostoUnitario DECIMAL(18,2) NOT NULL,
        Subtotal DECIMAL(18,2) NOT NULL,
        GramosDescontados DECIMAL(18,3) NOT NULL DEFAULT 0,
        CONSTRAINT FK_CafeVentaItems_Venta FOREIGN KEY (VentaId) REFERENCES Cafe_Ventas(Id) ON DELETE CASCADE,
        CONSTRAINT FK_CafeVentaItems_Producto FOREIGN KEY (ProductoId) REFERENCES Cafe_Productos(Id)
    );
    CREATE INDEX IX_CafeVentaItems_Venta ON Cafe_VentaItems (VentaId);
    CREATE INDEX IX_CafeVentaItems_Producto ON Cafe_VentaItems (ProductoId);
END
GO

-- Cafe_Ventas: agregar WeekDays e IsPaid
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'WeekDays' AND Object_ID = Object_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD WeekDays NVARCHAR(50) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'IsPaid' AND Object_ID = Object_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD IsPaid BIT NOT NULL CONSTRAINT DF_CafeVentas_IsPaid DEFAULT 0;
GO

-- Cafe_Ventas: agregar EnRadar (interno - "cuando estemos por la zona")
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'EnRadar' AND Object_ID = Object_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD EnRadar BIT NOT NULL CONSTRAINT DF_CafeVentas_EnRadar DEFAULT 0;
GO

-- 2026-06-01: Cafe_Ventas: agregar Retira (el cliente retira la mercaderia en el local)
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'Retira' AND Object_ID = Object_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD Retira BIT NOT NULL CONSTRAINT DF_CafeVentas_Retira DEFAULT 0;
GO

-- 2026-06-02: Cafe_Ventas: agregar ComentarioArmado (nota interna para preparacion, se muestra en /cafe/preparacion)
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'ComentarioArmado' AND Object_ID = Object_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD ComentarioArmado NVARCHAR(MAX) NULL;
GO

-- Cafe_VentaItems: agregar Molienda y EsDoyPack
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'Molienda' AND Object_ID = Object_ID('Cafe_VentaItems'))
    ALTER TABLE Cafe_VentaItems ADD Molienda NVARCHAR(30) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'EsDoyPack' AND Object_ID = Object_ID('Cafe_VentaItems'))
    ALTER TABLE Cafe_VentaItems ADD EsDoyPack BIT NOT NULL CONSTRAINT DF_CafeVentaItems_EsDoyPack DEFAULT 0;
GO

-- Cafe_VentaItems: descuento porcentual por linea
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'DescuentoPct' AND Object_ID = Object_ID('Cafe_VentaItems'))
    ALTER TABLE Cafe_VentaItems ADD DescuentoPct DECIMAL(5,2) NOT NULL CONSTRAINT DF_CafeVentaItems_DescuentoPct DEFAULT 0;
GO

-- Cafe_VentaItems: soporte de "concepto libre" (items que no corresponden a un producto
-- del catalogo — servicios, otros conceptos manuales). Hacemos ProductoId nullable y
-- agregamos un flag EsConceptoLibre. Los items existentes quedan intactos (ProductoId no null).
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'EsConceptoLibre' AND Object_ID = Object_ID('Cafe_VentaItems'))
    ALTER TABLE Cafe_VentaItems ADD EsConceptoLibre BIT NOT NULL CONSTRAINT DF_CafeVentaItems_EsConceptoLibre DEFAULT 0;
GO
-- Hacer ProductoId nullable. Primero hay que dropear el FK y el index, modificar, recrear.
IF COL_LENGTH('Cafe_VentaItems', 'ProductoId') IS NOT NULL
    AND COLUMNPROPERTY(OBJECT_ID('Cafe_VentaItems'), 'ProductoId', 'AllowsNull') = 0
BEGIN
    -- Dropear FK + index para poder modificar la columna
    IF EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_CafeVentaItems_Producto')
        ALTER TABLE Cafe_VentaItems DROP CONSTRAINT FK_CafeVentaItems_Producto;
    IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_CafeVentaItems_Producto' AND object_id = OBJECT_ID('Cafe_VentaItems'))
        DROP INDEX IX_CafeVentaItems_Producto ON Cafe_VentaItems;
    -- Modificar a nullable
    ALTER TABLE Cafe_VentaItems ALTER COLUMN ProductoId INT NULL;
    -- Recrear FK + index (con OnDelete = NoAction para no cascadear borrados raros)
    ALTER TABLE Cafe_VentaItems ADD CONSTRAINT FK_CafeVentaItems_Producto
        FOREIGN KEY (ProductoId) REFERENCES Cafe_Productos(Id);
    CREATE INDEX IX_CafeVentaItems_Producto ON Cafe_VentaItems (ProductoId);
END
GO

-- Cafe_Settings: agregar template del mensaje de WhatsApp
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'WhatsappMensajeTemplate' AND Object_ID = Object_ID('Cafe_Settings'))
    ALTER TABLE Cafe_Settings ADD WhatsappMensajeTemplate NVARCHAR(500) NULL;
GO
UPDATE Cafe_Settings
   SET WhatsappMensajeTemplate = N'Hola! Te escribo por el comprobante {numero} (total ${total}). Gracias!'
 WHERE Id = 1 AND (WhatsappMensajeTemplate IS NULL OR LTRIM(RTRIM(WhatsappMensajeTemplate)) = '');
GO

-- Cafe_Ventas: snapshot del telefono del cliente al momento de emitir
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'ClienteTelefonoSnapshot' AND Object_ID = Object_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD ClienteTelefonoSnapshot NVARCHAR(50) NULL;
GO

-- Cafe_Settings: template del mensaje DESDE el negocio AL cliente (uso: repartidor)
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'WhatsappMensajeClienteTemplate' AND Object_ID = Object_ID('Cafe_Settings'))
    ALTER TABLE Cafe_Settings ADD WhatsappMensajeClienteTemplate NVARCHAR(500) NULL;
GO
UPDATE Cafe_Settings
   SET WhatsappMensajeClienteTemplate = N'Hola {cliente}! Te escribo del negocio por el comprobante {numero}.'
 WHERE Id = 1 AND (WhatsappMensajeClienteTemplate IS NULL OR LTRIM(RTRIM(WhatsappMensajeClienteTemplate)) = '');
GO

-- Postits: agregar Scope para permitir multiples boards (dashboard, nominas, ...)
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'Scope' AND Object_ID = Object_ID('Postits'))
    ALTER TABLE Postits ADD Scope NVARCHAR(50) NOT NULL CONSTRAINT DF_Postits_Scope DEFAULT N'dashboard';
GO

-- 2026-09-17: Postits: orden elegido a mano con las flechitas (NULL = nunca se ordeno, va arriba)
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'Orden' AND Object_ID = Object_ID('Postits'))
    ALTER TABLE Postits ADD Orden INT NULL;
GO

-- Cafe_Clientes: agregar Cuit y Email
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'Cuit' AND Object_ID = Object_ID('Cafe_Clientes'))
    ALTER TABLE Cafe_Clientes ADD Cuit NVARCHAR(20) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'Email' AND Object_ID = Object_ID('Cafe_Clientes'))
    ALTER TABLE Cafe_Clientes ADD Email NVARCHAR(255) NULL;
GO

-- Cafe_Productos: agregar Marca
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'Marca' AND Object_ID = Object_ID('Cafe_Productos'))
    ALTER TABLE Cafe_Productos ADD Marca NVARCHAR(100) NULL;
GO

-- Cafe_Clientes: codigo automatico (4 digitos)
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'Codigo' AND Object_ID = Object_ID('Cafe_Clientes'))
    ALTER TABLE Cafe_Clientes ADD Codigo NVARCHAR(20) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'IX_CafeClientes_Codigo' AND object_id = OBJECT_ID('Cafe_Clientes'))
BEGIN
    -- Backfill antes de crear el indice unico
    ;WITH ranked AS (
        SELECT Id, ROW_NUMBER() OVER (ORDER BY CreatedAt, Id) AS rn
        FROM Cafe_Clientes WHERE Codigo IS NULL OR Codigo = N''
    )
    UPDATE c SET Codigo = RIGHT(N'0000' + CAST(r.rn AS NVARCHAR(10)), 4)
    FROM Cafe_Clientes c JOIN ranked r ON r.Id = c.Id;
    CREATE UNIQUE INDEX IX_CafeClientes_Codigo ON Cafe_Clientes(Codigo);
END
GO

-- Cafe_Productos: agregar Sku y Barcode
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'Sku' AND Object_ID = Object_ID('Cafe_Productos'))
    ALTER TABLE Cafe_Productos ADD Sku NVARCHAR(50) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'Barcode' AND Object_ID = Object_ID('Cafe_Productos'))
    ALTER TABLE Cafe_Productos ADD Barcode NVARCHAR(100) NULL;
GO

-- Cafe_Ventas: tipo de comprobante, cond. IVA del cliente, cond. de pago
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'TipoComprobante' AND Object_ID = Object_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD TipoComprobante NVARCHAR(10) NOT NULL CONSTRAINT DF_CafeVentas_TipoComprobante DEFAULT 'X';
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'CondicionIva' AND Object_ID = Object_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD CondicionIva NVARCHAR(20) NOT NULL CONSTRAINT DF_CafeVentas_CondicionIva DEFAULT 'CF';
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'CondicionPago' AND Object_ID = Object_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD CondicionPago NVARCHAR(20) NOT NULL CONSTRAINT DF_CafeVentas_CondicionPago DEFAULT 'EFECTIVO';
GO

-- Cafe_Settings: branding extra para listas de precios (Email, Web, Logo)
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'NegocioEmail' AND Object_ID = Object_ID('Cafe_Settings'))
    ALTER TABLE Cafe_Settings ADD NegocioEmail NVARCHAR(200) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'NegocioWeb' AND Object_ID = Object_ID('Cafe_Settings'))
    ALTER TABLE Cafe_Settings ADD NegocioWeb NVARCHAR(200) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'NegocioLogoUrl' AND Object_ID = Object_ID('Cafe_Settings'))
    ALTER TABLE Cafe_Settings ADD NegocioLogoUrl NVARCHAR(500) NULL;
GO

-- Cafe_Combos: bundles de productos. El precio NO se guarda; se calcula en vivo
-- al cotizar (suma de PVP*cantidad de cada item). Cuando se selecciona en una
-- venta, se "expande" en N items de Cafe_VentaItems con la logica normal.
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Cafe_Combos' AND xtype='U')
BEGIN
    CREATE TABLE Cafe_Combos (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Nombre NVARCHAR(200) NOT NULL,
        Descripcion NVARCHAR(500) NULL,
        IsActive BIT NOT NULL DEFAULT 1,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETUTCDATE(),
        UpdatedAt DATETIME2 NULL
    );
    CREATE INDEX IX_CafeCombos_Nombre ON Cafe_Combos (Nombre);
    CREATE INDEX IX_CafeCombos_IsActive ON Cafe_Combos (IsActive);
END
GO

IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Cafe_ComboItems' AND xtype='U')
BEGIN
    CREATE TABLE Cafe_ComboItems (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        ComboId INT NOT NULL,
        ProductoId INT NOT NULL,
        Formato NVARCHAR(20) NOT NULL DEFAULT '1KG',  -- 1KG | MEDIO | CUARTO | UNIT
        Cantidad INT NOT NULL DEFAULT 1,
        Molienda NVARCHAR(30) NULL,                    -- solo CAFE
        EsDoyPack BIT NOT NULL DEFAULT 0,              -- solo CAFE
        SortOrder INT NOT NULL DEFAULT 0,
        CONSTRAINT FK_CafeComboItems_Combo FOREIGN KEY (ComboId) REFERENCES Cafe_Combos(Id) ON DELETE CASCADE,
        CONSTRAINT FK_CafeComboItems_Producto FOREIGN KEY (ProductoId) REFERENCES Cafe_Productos(Id)
    );
    CREATE INDEX IX_CafeComboItems_Combo ON Cafe_ComboItems (ComboId);
    CREATE INDEX IX_CafeComboItems_Producto ON Cafe_ComboItems (ProductoId);
END
GO

-- Cafe_Productos: PVP por producto + UxB (paso 1 OEM)
-- Para OTROS: Pvp2 = PVP fijo manual (lo paga OTRO), BarPctSobreCosto = % sobre costo (lo paga BAR si no es null).
-- Para CAFE: sin cambios, sigue usando Pvp1 (BAR) y Pvp2 (OTRO) como precio/kg.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'BarPctSobreCosto' AND Object_ID = Object_ID('Cafe_Productos'))
    ALTER TABLE Cafe_Productos ADD BarPctSobreCosto DECIMAL(7,2) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'UxB' AND Object_ID = Object_ID('Cafe_Productos'))
    ALTER TABLE Cafe_Productos ADD UxB INT NULL;
GO

-- Modelo NUEVO de precios para productos OTROS (2 precios directos, sin matriz).
-- Reemplaza la lógica de Pvp2 + matriz Cafe_ReglasPrecios para productos categoría OTROS.
-- Si están NULL, se cae al modelo legacy (compatibilidad hacia atrás).
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'PrecioOtro' AND Object_ID = Object_ID('Cafe_Productos'))
    ALTER TABLE Cafe_Productos ADD PrecioOtro DECIMAL(18,2) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'PrecioBar' AND Object_ID = Object_ID('Cafe_Productos'))
    ALTER TABLE Cafe_Productos ADD PrecioBar DECIMAL(18,2) NULL;
GO

-- Migracion one-shot para OTROS:
--  - Si Pvp2 (OTRO) viene NULL, lo seteo en costo*(1+MargenOtrosNoBarPct/100) para preservar el precio que el motor venia calculando.
--  - BarPctSobreCosto lo seteo en MargenOtrosBarPct para preservar el precio BAR.
--  - Solo OTROS, solo si todavia no se aplico esta migracion.
IF NOT EXISTS (SELECT 1 FROM AppSettings WHERE [Key] = 'cafe_productos_pvp_per_product_migrated')
BEGIN
    DECLARE @MargenOtroPct DECIMAL(7,2) = ISNULL((SELECT TOP 1 MargenOtrosNoBarPct FROM Cafe_Settings WHERE Id = 1), 0);
    DECLARE @MargenBarPct DECIMAL(7,2) = ISNULL((SELECT TOP 1 MargenOtrosBarPct FROM Cafe_Settings WHERE Id = 1), 0);

    -- Pvp2 = costo * (1 + margenOtro/100), solo si Pvp2 esta vacio
    UPDATE Cafe_Productos
    SET Pvp2 = ROUND(Costo * (1 + (@MargenOtroPct / 100.0)), 2)
    WHERE Categoria = 'OTROS' AND Pvp2 IS NULL;

    -- BarPctSobreCosto = margenBar (siempre, es campo nuevo sin data previa)
    UPDATE Cafe_Productos
    SET BarPctSobreCosto = @MargenBarPct
    WHERE Categoria = 'OTROS' AND BarPctSobreCosto IS NULL;

    INSERT INTO AppSettings ([Key], [Value]) VALUES ('cafe_productos_pvp_per_product_migrated', '1');
END
GO

-- Cafe_Oems: lista de codigos del proveedor con costo + pvp sugerido.
-- No tiene stock, no se vende. Sirve para alimentar precio a las variantes (Cafe_Productos)
-- via FK opcional Cafe_Productos.OemId. Ver paso 3 OEM.
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Cafe_Oems' AND xtype='U')
BEGIN
    CREATE TABLE Cafe_Oems (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Codigo NVARCHAR(50) NOT NULL,
        Descripcion NVARCHAR(500) NULL,
        Marca NVARCHAR(100) NULL,
        Costo DECIMAL(18,2) NOT NULL DEFAULT 0,
        PvpConIva DECIMAL(18,2) NULL,
        IvaPct DECIMAL(5,2) NULL,
        Barcode NVARCHAR(100) NULL,
        Proveedor NVARCHAR(100) NULL,    -- ej "COLOMBRARO"
        IsActive BIT NOT NULL DEFAULT 1,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETUTCDATE(),
        UpdatedAt DATETIME2 NULL,
        LastImportAt DATETIME2 NULL       -- timestamp de la ultima importacion que toco esta fila
    );
    CREATE UNIQUE INDEX IX_CafeOems_Codigo ON Cafe_Oems(Codigo);
    CREATE INDEX IX_CafeOems_Marca ON Cafe_Oems(Marca);
    CREATE INDEX IX_CafeOems_Proveedor ON Cafe_Oems(Proveedor);
END
GO

-- Cafe_Oems: UxB (unidades por bulto) — informativo, se autocompleta a la variante al vincular.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'UxB' AND Object_ID = Object_ID('Cafe_Oems'))
    ALTER TABLE Cafe_Oems ADD UxB INT NULL;
GO

-- ═══════════════ MODULO COMPRAS ═══════════════
-- Proveedores: entidad simple con datos de contacto.
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Cafe_Proveedores' AND xtype='U')
BEGIN
    CREATE TABLE Cafe_Proveedores (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Nombre NVARCHAR(200) NOT NULL,
        Contacto NVARCHAR(200) NULL,
        Telefono NVARCHAR(50) NULL,
        Email NVARCHAR(200) NULL,
        Notas NVARCHAR(500) NULL,
        IsActive BIT NOT NULL DEFAULT 1,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETUTCDATE(),
        UpdatedAt DATETIME2 NULL
    );
    CREATE INDEX IX_CafeProveedores_Nombre ON Cafe_Proveedores(Nombre);
    CREATE INDEX IX_CafeProveedores_IsActive ON Cafe_Proveedores(IsActive);
END
GO

-- Cafe_Proveedores: campos de identidad fiscal y direccion (importacion desde Contabilium).
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'Cuit' AND Object_ID = Object_ID('Cafe_Proveedores'))
    ALTER TABLE Cafe_Proveedores ADD Cuit NVARCHAR(20) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'CategoriaImpositiva' AND Object_ID = Object_ID('Cafe_Proveedores'))
    ALTER TABLE Cafe_Proveedores ADD CategoriaImpositiva NVARCHAR(20) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'Direccion' AND Object_ID = Object_ID('Cafe_Proveedores'))
    ALTER TABLE Cafe_Proveedores ADD Direccion NVARCHAR(300) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'CodigoPostal' AND Object_ID = Object_ID('Cafe_Proveedores'))
    ALTER TABLE Cafe_Proveedores ADD CodigoPostal NVARCHAR(20) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'Provincia' AND Object_ID = Object_ID('Cafe_Proveedores'))
    ALTER TABLE Cafe_Proveedores ADD Provincia NVARCHAR(100) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'Ciudad' AND Object_ID = Object_ID('Cafe_Proveedores'))
    ALTER TABLE Cafe_Proveedores ADD Ciudad NVARCHAR(100) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'Web' AND Object_ID = Object_ID('Cafe_Proveedores'))
    ALTER TABLE Cafe_Proveedores ADD Web NVARCHAR(200) NULL;
GO
SET QUOTED_IDENTIFIER ON;
GO
IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'IX_CafeProveedores_Cuit' AND object_id = OBJECT_ID('Cafe_Proveedores'))
    CREATE UNIQUE INDEX IX_CafeProveedores_Cuit ON Cafe_Proveedores(Cuit) WHERE Cuit IS NOT NULL;
GO

-- Compras (cabecera): Estados BORRADOR, CONFIRMADA, PAGADA, ANULADA.
-- Al confirmar incrementa stock y pisa el costo del producto.
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Cafe_Compras' AND xtype='U')
BEGIN
    CREATE TABLE Cafe_Compras (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Numero NVARCHAR(20) NOT NULL,                  -- COMPRA-AAAA-NNNN
        ProveedorId INT NULL,
        ProveedorNombreSnapshot NVARCHAR(200) NULL,
        Fecha DATETIME2 NOT NULL,
        NumeroComprobante NVARCHAR(50) NULL,           -- factura/remito del proveedor
        Estado NVARCHAR(20) NOT NULL DEFAULT 'BORRADOR',
        Total DECIMAL(18,2) NOT NULL DEFAULT 0,
        Observaciones NVARCHAR(500) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETUTCDATE(),
        UpdatedAt DATETIME2 NULL,
        ConfirmadaAt DATETIME2 NULL,
        PagadaAt DATETIME2 NULL,
        AnuladaAt DATETIME2 NULL,
        CONSTRAINT FK_CafeCompras_Proveedor FOREIGN KEY (ProveedorId) REFERENCES Cafe_Proveedores(Id)
    );
    CREATE UNIQUE INDEX IX_CafeCompras_Numero ON Cafe_Compras(Numero);
    CREATE INDEX IX_CafeCompras_Fecha ON Cafe_Compras(Fecha);
    CREATE INDEX IX_CafeCompras_Estado ON Cafe_Compras(Estado);
    CREATE INDEX IX_CafeCompras_Proveedor ON Cafe_Compras(ProveedorId);
END
GO

-- Items de compra: Cantidad en kg para CAFE, en unidades para OTROS.
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Cafe_CompraItems' AND xtype='U')
BEGIN
    CREATE TABLE Cafe_CompraItems (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        CompraId INT NOT NULL,
        ProductoId INT NOT NULL,
        ProductoNombreSnapshot NVARCHAR(200) NOT NULL,
        Categoria NVARCHAR(20) NOT NULL,
        Cantidad DECIMAL(18,3) NOT NULL,
        CostoUnitario DECIMAL(18,2) NOT NULL,
        Subtotal DECIMAL(18,2) NOT NULL,
        CONSTRAINT FK_CafeCompraItems_Compra FOREIGN KEY (CompraId) REFERENCES Cafe_Compras(Id) ON DELETE CASCADE,
        CONSTRAINT FK_CafeCompraItems_Producto FOREIGN KEY (ProductoId) REFERENCES Cafe_Productos(Id)
    );
    CREATE INDEX IX_CafeCompraItems_Compra ON Cafe_CompraItems(CompraId);
    CREATE INDEX IX_CafeCompraItems_Producto ON Cafe_CompraItems(ProductoId);
END
GO

-- ═══════════════ MARCAS (entidad propia con FK a proveedor) ═══════════════
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Cafe_Marcas' AND xtype='U')
BEGIN
    CREATE TABLE Cafe_Marcas (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Nombre NVARCHAR(100) NOT NULL,
        ProveedorId INT NULL,
        Notas NVARCHAR(500) NULL,
        IsActive BIT NOT NULL DEFAULT 1,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETUTCDATE(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT FK_CafeMarcas_Proveedor FOREIGN KEY (ProveedorId) REFERENCES Cafe_Proveedores(Id)
    );
    CREATE UNIQUE INDEX IX_CafeMarcas_Nombre ON Cafe_Marcas(Nombre);
    CREATE INDEX IX_CafeMarcas_Proveedor ON Cafe_Marcas(ProveedorId);
END
GO

-- Cafe_Productos.MarcaId (FK a Cafe_Marcas, reemplaza Marca texto)
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='MarcaId' AND Object_ID=Object_ID('Cafe_Productos'))
    ALTER TABLE Cafe_Productos ADD MarcaId INT NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.foreign_keys WHERE name='FK_CafeProductos_Marca')
    ALTER TABLE Cafe_Productos ADD CONSTRAINT FK_CafeProductos_Marca FOREIGN KEY (MarcaId) REFERENCES Cafe_Marcas(Id);
GO
IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name='IX_CafeProductos_MarcaId' AND object_id=OBJECT_ID('Cafe_Productos'))
    CREATE INDEX IX_CafeProductos_MarcaId ON Cafe_Productos(MarcaId);
GO

-- Cafe_Oems.MarcaId
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='MarcaId' AND Object_ID=Object_ID('Cafe_Oems'))
    ALTER TABLE Cafe_Oems ADD MarcaId INT NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.foreign_keys WHERE name='FK_CafeOems_Marca')
    ALTER TABLE Cafe_Oems ADD CONSTRAINT FK_CafeOems_Marca FOREIGN KEY (MarcaId) REFERENCES Cafe_Marcas(Id);
GO
IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name='IX_CafeOems_MarcaId' AND object_id=OBJECT_ID('Cafe_Oems'))
    CREATE INDEX IX_CafeOems_MarcaId ON Cafe_Oems(MarcaId);
GO

-- Migracion one-shot: poblar Cafe_Marcas con DISTINCT de Productos+OEMs y linkear FKs.
IF NOT EXISTS (SELECT 1 FROM AppSettings WHERE [Key] = 'cafe_marcas_migrated')
BEGIN
    INSERT INTO Cafe_Marcas (Nombre, IsActive, CreatedAt)
    SELECT DISTINCT LTRIM(RTRIM(Marca)), 1, GETUTCDATE()
    FROM (
        SELECT Marca FROM Cafe_Productos WHERE Marca IS NOT NULL AND LTRIM(RTRIM(Marca)) <> ''
        UNION
        SELECT Marca FROM Cafe_Oems WHERE Marca IS NOT NULL AND LTRIM(RTRIM(Marca)) <> ''
    ) t
    WHERE LTRIM(RTRIM(Marca)) NOT IN (SELECT Nombre FROM Cafe_Marcas);

    UPDATE p SET p.MarcaId = m.Id
    FROM Cafe_Productos p
    INNER JOIN Cafe_Marcas m ON m.Nombre = LTRIM(RTRIM(p.Marca))
    WHERE p.Marca IS NOT NULL AND p.MarcaId IS NULL;

    UPDATE o SET o.MarcaId = m.Id
    FROM Cafe_Oems o
    INNER JOIN Cafe_Marcas m ON m.Nombre = LTRIM(RTRIM(o.Marca))
    WHERE o.Marca IS NOT NULL AND o.MarcaId IS NULL;

    INSERT INTO AppSettings ([Key], [Value]) VALUES ('cafe_marcas_migrated', '1');
END
GO

-- Cafe_Productos: vinculo opcional al OEM origen.
-- 1 OEM puede alimentar a N variantes (ej OEM 8733 -> C8733BL, C8733NEG, etc).
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'OemId' AND Object_ID = Object_ID('Cafe_Productos'))
    ALTER TABLE Cafe_Productos ADD OemId INT NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.foreign_keys WHERE name = 'FK_CafeProductos_Oem')
    ALTER TABLE Cafe_Productos
        ADD CONSTRAINT FK_CafeProductos_Oem FOREIGN KEY (OemId) REFERENCES Cafe_Oems(Id);
GO
IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'IX_CafeProductos_OemId' AND object_id = OBJECT_ID('Cafe_Productos'))
    CREATE INDEX IX_CafeProductos_OemId ON Cafe_Productos(OemId);
GO

-- Cafe_Productos: IVA % por producto. Default 21%, opcional 10.5% para alimentos.
-- Convencion: Pvp1 y Pvp2 se guardan SIN IVA. El precio con IVA se calcula al mostrar.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'IvaPct' AND Object_ID = Object_ID('Cafe_Productos'))
    ALTER TABLE Cafe_Productos ADD IvaPct DECIMAL(5,2) NOT NULL DEFAULT 21;
GO

-- Cafe_Marcas: bloqueo de descuento. Marcas propias (Frikaf) nunca dan descuento.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'BloqueaDescuento' AND Object_ID = Object_ID('Cafe_Marcas'))
    ALTER TABLE Cafe_Marcas ADD BloqueaDescuento BIT NOT NULL DEFAULT 0;
GO
-- Cafe_Marcas: margen sobre costo (% para PVP automatico de productos OTROS).
-- Default 100% (PVP = costo × 2). Editable por marca.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'MargenPctSobreCosto' AND Object_ID = Object_ID('Cafe_Marcas'))
    ALTER TABLE Cafe_Marcas ADD MargenPctSobreCosto DECIMAL(7,2) NOT NULL DEFAULT 100;
GO

-- 2026-07-09: reporte "Valor de mi stock a costo".
-- Cafe_Marcas.CuentaEnValuacion: si 0, los productos de esa marca NO suman al valor de stock
-- (stock falso que en realidad tiene el proveedor). Default 1 (suma).
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'CuentaEnValuacion' AND Object_ID = Object_ID('Cafe_Marcas'))
    ALTER TABLE Cafe_Marcas ADD CuentaEnValuacion BIT NOT NULL DEFAULT 1;
GO

-- 2026-11-06: anotaciones internas de precio por marca (descuento del proveedor, cómo remarcamos, MeLi).
-- Se muestran en la ficha del producto y en la del proveedor.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'DescuentoProveedor' AND Object_ID = Object_ID('Cafe_Marcas'))
    ALTER TABLE Cafe_Marcas ADD DescuentoProveedor NVARCHAR(200) NULL;
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'ComoRemarcamos' AND Object_ID = Object_ID('Cafe_Marcas'))
    ALTER TABLE Cafe_Marcas ADD ComoRemarcamos NVARCHAR(200) NULL;
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'ReglaMeli' AND Object_ID = Object_ID('Cafe_Marcas'))
    ALTER TABLE Cafe_Marcas ADD ReglaMeli NVARCHAR(200) NULL;
GO
-- Cafe_Productos.ExcluirDeValuacion: excepcion por producto puntual (no suma aunque la marca si).
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'ExcluirDeValuacion' AND Object_ID = Object_ID('Cafe_Productos'))
    ALTER TABLE Cafe_Productos ADD ExcluirDeValuacion BIT NOT NULL DEFAULT 0;
GO

-- Reglas de precios: matriz tipo cliente x categoria (CAFE/OTROS) -> % descuento.
-- Opcionalmente con MarcaId para override puntual por marca.
-- Aplica sobre Pvp1 (lista 100%) del producto. Reemplaza Cafe_DescuentosCliente y MargenPctSobreCosto.
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Cafe_ReglasPrecios' AND xtype='U')
BEGIN
    CREATE TABLE Cafe_ReglasPrecios (
        Id INT PRIMARY KEY IDENTITY(1,1),
        TipoCliente NVARCHAR(20) NOT NULL,
        Categoria NVARCHAR(20) NOT NULL,
        MarcaId INT NULL,
        DescuentoPct DECIMAL(7,2) NOT NULL DEFAULT 0,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT FK_ReglasPrecios_Marca FOREIGN KEY (MarcaId) REFERENCES Cafe_Marcas(Id) ON DELETE CASCADE
    );
END
GO
SET QUOTED_IDENTIFIER ON;
GO
IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name='UX_ReglasPrecios_General' AND object_id=OBJECT_ID('Cafe_ReglasPrecios'))
    CREATE UNIQUE INDEX UX_ReglasPrecios_General ON Cafe_ReglasPrecios(TipoCliente, Categoria) WHERE MarcaId IS NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name='UX_ReglasPrecios_Override' AND object_id=OBJECT_ID('Cafe_ReglasPrecios'))
    CREATE UNIQUE INDEX UX_ReglasPrecios_Override ON Cafe_ReglasPrecios(TipoCliente, Categoria, MarcaId) WHERE MarcaId IS NOT NULL;
GO

-- Seed default de reglas: BAR/Comercial x CAFE/OTROS.
IF NOT EXISTS (SELECT 1 FROM Cafe_ReglasPrecios)
BEGIN
    INSERT INTO Cafe_ReglasPrecios (TipoCliente, Categoria, DescuentoPct) VALUES ('BAR',  'CAFE',  50);
    INSERT INTO Cafe_ReglasPrecios (TipoCliente, Categoria, DescuentoPct) VALUES ('BAR',  'OTROS', 50);
    INSERT INTO Cafe_ReglasPrecios (TipoCliente, Categoria, DescuentoPct) VALUES ('OTRO', 'CAFE',  40);
    INSERT INTO Cafe_ReglasPrecios (TipoCliente, Categoria, DescuentoPct) VALUES ('OTRO', 'OTROS', 50);
END
GO

-- =============================================================================
-- Kits del modulo Cafe (productos compuestos con BOM/Bill of Materials).
-- Distinto de Cafe_Combos que son "promos" de cafe fraccionado (1kg/medio/cuarto).
-- Cafe_Kits: SKU compuesto (ej: 1925 = cesto + tapa). Stock virtual = MIN(componente / cantidad).
-- Cafe_KitItems: lista de productos simples que conforman el kit, con cantidad cada uno.
-- =============================================================================
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Cafe_Kits' AND xtype='U')
BEGIN
    CREATE TABLE Cafe_Kits (
        Id INT PRIMARY KEY IDENTITY(1,1),
        Sku NVARCHAR(100) NOT NULL,
        Nombre NVARCHAR(500) NOT NULL,
        Descripcion NVARCHAR(MAX) NULL,
        Categoria NVARCHAR(20) NOT NULL DEFAULT 'OTROS',
        Marca NVARCHAR(100) NULL,
        MarcaId INT NULL,
        Pvp1 DECIMAL(18,2) NULL,
        Pvp2 DECIMAL(18,2) NULL,
        IvaPct DECIMAL(5,2) NOT NULL DEFAULT 21,
        Notas NVARCHAR(500) NULL,
        IsActive BIT NOT NULL DEFAULT 1,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT FK_CafeKits_Marca FOREIGN KEY (MarcaId) REFERENCES Cafe_Marcas(Id) ON DELETE SET NULL
    );
    CREATE UNIQUE INDEX UX_CafeKits_Sku ON Cafe_Kits(Sku);
    CREATE INDEX IX_CafeKits_MarcaId ON Cafe_Kits(MarcaId);
END
GO
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Cafe_KitItems' AND xtype='U')
BEGIN
    CREATE TABLE Cafe_KitItems (
        Id INT PRIMARY KEY IDENTITY(1,1),
        KitId INT NOT NULL,
        ProductoId INT NOT NULL,
        Cantidad DECIMAL(18,3) NOT NULL DEFAULT 1,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        CONSTRAINT FK_KitItems_Kit FOREIGN KEY (KitId) REFERENCES Cafe_Kits(Id) ON DELETE CASCADE,
        CONSTRAINT FK_KitItems_Producto FOREIGN KEY (ProductoId) REFERENCES Cafe_Productos(Id)
    );
    CREATE UNIQUE INDEX UX_CafeKitItems_KitProd ON Cafe_KitItems(KitId, ProductoId);
    CREATE INDEX IX_CafeKitItems_Producto ON Cafe_KitItems(ProductoId);
END
GO
-- MeliItems.CafeKitId: vinculacion publicacion MeLi -> Kit
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'CafeKitId' AND Object_ID = Object_ID('MeliItems'))
    ALTER TABLE MeliItems ADD CafeKitId INT NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.foreign_keys WHERE name = 'FK_MeliItems_CafeKit')
   AND EXISTS (SELECT * FROM sysobjects WHERE name='Cafe_Kits' AND xtype='U')
    ALTER TABLE MeliItems ADD CONSTRAINT FK_MeliItems_CafeKit FOREIGN KEY (CafeKitId) REFERENCES Cafe_Kits(Id) ON DELETE SET NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'IX_MeliItems_CafeKitId' AND object_id = OBJECT_ID('MeliItems'))
    CREATE INDEX IX_MeliItems_CafeKitId ON MeliItems(CafeKitId);
GO

-- Historial de cambios de precio por producto Cafe.
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Cafe_HistorialPrecios' AND xtype='U')
BEGIN
    CREATE TABLE Cafe_HistorialPrecios (
        Id INT PRIMARY KEY IDENTITY(1,1),
        ProductoId INT NOT NULL,
        Pvp1Anterior DECIMAL(18,2) NULL,
        Pvp2Anterior DECIMAL(18,2) NULL,
        CostoAnterior DECIMAL(18,2) NULL,
        IvaPctAnterior DECIMAL(5,2) NULL,
        Pvp1Nuevo DECIMAL(18,2) NULL,
        Pvp2Nuevo DECIMAL(18,2) NULL,
        CostoNuevo DECIMAL(18,2) NULL,
        IvaPctNuevo DECIMAL(5,2) NULL,
        ChangedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        ChangedBy NVARCHAR(100) NULL,
        Motivo NVARCHAR(500) NULL,
        CONSTRAINT FK_HistPrecios_Producto FOREIGN KEY (ProductoId) REFERENCES Cafe_Productos(Id) ON DELETE CASCADE
    );
    CREATE INDEX IX_HistPrecios_ProductoId ON Cafe_HistorialPrecios(ProductoId);
    CREATE INDEX IX_HistPrecios_ChangedAt ON Cafe_HistorialPrecios(ChangedAt DESC);
END
GO

-- Tabla de descuentos por tipo de cliente (BAR / OTRO) y opcionalmente por marca.
-- MarcaId NULL = descuento general para ese tipo (aplica a todas las marcas que no tengan override).
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Cafe_DescuentosCliente' AND xtype='U')
BEGIN
    CREATE TABLE Cafe_DescuentosCliente (
        Id INT PRIMARY KEY IDENTITY(1,1),
        TipoCliente NVARCHAR(20) NOT NULL,
        MarcaId INT NULL,
        DescuentoPct DECIMAL(7,2) NOT NULL DEFAULT 0,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT FK_DescCliente_Marca FOREIGN KEY (MarcaId) REFERENCES Cafe_Marcas(Id) ON DELETE CASCADE
    );
END
GO
SET QUOTED_IDENTIFIER ON;
GO
IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'UX_DescCliente_TipoMarca' AND object_id = OBJECT_ID('Cafe_DescuentosCliente'))
    CREATE UNIQUE INDEX UX_DescCliente_TipoMarca ON Cafe_DescuentosCliente(TipoCliente, MarcaId) WHERE MarcaId IS NOT NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'UX_DescCliente_TipoDefault' AND object_id = OBJECT_ID('Cafe_DescuentosCliente'))
    CREATE UNIQUE INDEX UX_DescCliente_TipoDefault ON Cafe_DescuentosCliente(TipoCliente) WHERE MarcaId IS NULL;
GO

-- Seed inicial: 25% para BAR y OTRO. Solo se carga si la tabla esta vacia.
IF NOT EXISTS (SELECT 1 FROM Cafe_DescuentosCliente)
BEGIN
    INSERT INTO Cafe_DescuentosCliente (TipoCliente, MarcaId, DescuentoPct) VALUES ('BAR', NULL, 25);
    INSERT INTO Cafe_DescuentosCliente (TipoCliente, MarcaId, DescuentoPct) VALUES ('OTRO', NULL, 25);
END
GO

-- =============================================================================
-- Contabilium: tablas de staging para cotejo SKU MeLi <-> Contabilium.
-- Solo guardan lo descargado de los Excels. Las tablas reales (Products, Combos)
-- se siguen creando aparte cuando el usuario decide vincular.
-- =============================================================================
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Contab_Productos' AND xtype='U')
BEGIN
    CREATE TABLE Contab_Productos (
        Id INT PRIMARY KEY IDENTITY(1,1),
        Sku NVARCHAR(100) NOT NULL,
        SkuPadre NVARCHAR(100) NULL,
        Tipo NVARCHAR(50) NULL,
        Nombre NVARCHAR(500) NULL,
        Atributo1 NVARCHAR(100) NULL,
        VarianteAtributo1 NVARCHAR(200) NULL,
        Atributo2 NVARCHAR(100) NULL,
        VarianteAtributo2 NVARCHAR(200) NULL,
        CodigoBarras NVARCHAR(100) NULL,
        CodigoOem NVARCHAR(100) NULL,
        Estado NVARCHAR(20) NULL,
        CostoInterno DECIMAL(18,4) NULL,
        Precio DECIMAL(18,4) NULL,
        Iva DECIMAL(18,4) NULL,
        PrecioFinal DECIMAL(18,4) NULL,
        Stock DECIMAL(18,4) NULL,
        Rubro NVARCHAR(200) NULL,
        SubRubro NVARCHAR(200) NULL,
        Proveedor NVARCHAR(200) NULL,
        Descripcion NVARCHAR(MAX) NULL,
        ImportedAt DATETIME2 NOT NULL DEFAULT GETDATE()
    );
    CREATE UNIQUE INDEX UX_ContabProductos_Sku ON Contab_Productos(Sku);
    CREATE INDEX IX_ContabProductos_SkuPadre ON Contab_Productos(SkuPadre);
END
GO

IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Contab_Combos' AND xtype='U')
BEGIN
    CREATE TABLE Contab_Combos (
        Id INT PRIMARY KEY IDENTITY(1,1),
        SkuCombo NVARCHAR(100) NOT NULL,
        Nombre NVARCHAR(500) NULL,
        Descripcion NVARCHAR(MAX) NULL,
        Estado NVARCHAR(20) NULL,
        CostoInterno DECIMAL(18,4) NULL,
        Rentabilidad DECIMAL(18,4) NULL,
        PrecioUnitario DECIMAL(18,4) NULL,
        Iva DECIMAL(18,4) NULL,
        PrecioFinal DECIMAL(18,4) NULL,
        PrecioAutomatico BIT NULL,
        ImportedAt DATETIME2 NOT NULL DEFAULT GETDATE()
    );
    CREATE UNIQUE INDEX UX_ContabCombos_Sku ON Contab_Combos(SkuCombo);
END
GO

IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Contab_ComboItems' AND xtype='U')
BEGIN
    CREATE TABLE Contab_ComboItems (
        Id INT PRIMARY KEY IDENTITY(1,1),
        SkuCombo NVARCHAR(100) NOT NULL,
        SkuComponente NVARCHAR(100) NOT NULL, -- corresponde a la columna "Codigo" de Contabilium
        NombreComponente NVARCHAR(500) NULL,
        Cantidad DECIMAL(18,4) NOT NULL DEFAULT 1,
        CostoInternoComponente DECIMAL(18,4) NULL,
        PrecioComponente DECIMAL(18,4) NULL,
        ImportedAt DATETIME2 NOT NULL DEFAULT GETDATE()
    );
    CREATE INDEX IX_ContabComboItems_Combo ON Contab_ComboItems(SkuCombo);
    CREATE INDEX IX_ContabComboItems_Comp ON Contab_ComboItems(SkuComponente);
END
GO

-- MeliItems: soporte de variantes.
-- Cuando una publicacion tiene variations en MeLi, cada variante se almacena como una
-- fila independiente combinando MeliItemId (padre) + VariationId. La fila padre (sin
-- variantes) o las publicaciones simples mantienen VariationId NULL.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'VariationId' AND Object_ID = Object_ID('MeliItems'))
    ALTER TABLE MeliItems ADD VariationId NVARCHAR(50) NULL;
GO
-- Atributos visibles de la variante (ej: "Negro", "Blanco / Talle XL").
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'VariationAttributes' AND Object_ID = Object_ID('MeliItems'))
    ALTER TABLE MeliItems ADD VariationAttributes NVARCHAR(500) NULL;
GO

-- El indice unico viejo (solo MeliItemId) debe pasar a (MeliItemId, VariationId).
IF EXISTS (SELECT * FROM sys.indexes WHERE name = 'IX_MeliItems_MeliItemId' AND object_id = OBJECT_ID('MeliItems'))
    DROP INDEX IX_MeliItems_MeliItemId ON MeliItems;
GO
-- Filtered indexes requieren QUOTED_IDENTIFIER ON.
SET QUOTED_IDENTIFIER ON;
GO
IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'IX_MeliItems_MeliItemId_VariationId' AND object_id = OBJECT_ID('MeliItems'))
    CREATE UNIQUE INDEX IX_MeliItems_MeliItemId_VariationId
        ON MeliItems (MeliItemId, VariationId)
        WHERE VariationId IS NOT NULL;
GO
-- Indice unico para filas sin variante (publicacion simple o registro padre).
IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'IX_MeliItems_MeliItemId_NoVariation' AND object_id = OBJECT_ID('MeliItems'))
    CREATE UNIQUE INDEX IX_MeliItems_MeliItemId_NoVariation
        ON MeliItems (MeliItemId)
        WHERE VariationId IS NULL;
GO

-- MeliItems: vinculo nuevo a Cafe_Productos / Cafe_Combos (la base "nueva" del modulo Cafe).
-- Coexiste con ProductId/ComboId (que apuntan al sistema generico legacy).
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'CafeProductoId' AND Object_ID = Object_ID('MeliItems'))
    ALTER TABLE MeliItems ADD CafeProductoId INT NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'CafeComboId' AND Object_ID = Object_ID('MeliItems'))
    ALTER TABLE MeliItems ADD CafeComboId INT NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.foreign_keys WHERE name = 'FK_MeliItems_CafeProducto')
   AND EXISTS (SELECT * FROM sysobjects WHERE name='Cafe_Productos' AND xtype='U')
    ALTER TABLE MeliItems ADD CONSTRAINT FK_MeliItems_CafeProducto FOREIGN KEY (CafeProductoId) REFERENCES Cafe_Productos(Id) ON DELETE SET NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'IX_MeliItems_CafeProductoId' AND object_id = OBJECT_ID('MeliItems'))
    CREATE INDEX IX_MeliItems_CafeProductoId ON MeliItems(CafeProductoId);
GO
IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'IX_MeliItems_CafeComboId' AND object_id = OBJECT_ID('MeliItems'))
    CREATE INDEX IX_MeliItems_CafeComboId ON MeliItems(CafeComboId);
GO

-- Cafe_Settings: campos fiscales del negocio para emitir comprobantes/facturas.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='NegocioRazonSocial' AND Object_ID=Object_ID('Cafe_Settings'))
    ALTER TABLE Cafe_Settings ADD NegocioRazonSocial NVARCHAR(200) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='NegocioCondicionIva' AND Object_ID=Object_ID('Cafe_Settings'))
    ALTER TABLE Cafe_Settings ADD NegocioCondicionIva NVARCHAR(50) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='NegocioIngresosBrutos' AND Object_ID=Object_ID('Cafe_Settings'))
    ALTER TABLE Cafe_Settings ADD NegocioIngresosBrutos NVARCHAR(50) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='NegocioInicioActividad' AND Object_ID=Object_ID('Cafe_Settings'))
    ALTER TABLE Cafe_Settings ADD NegocioInicioActividad DATE NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='NegocioLocalidad' AND Object_ID=Object_ID('Cafe_Settings'))
    ALTER TABLE Cafe_Settings ADD NegocioLocalidad NVARCHAR(150) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='NegocioCp' AND Object_ID=Object_ID('Cafe_Settings'))
    ALTER TABLE Cafe_Settings ADD NegocioCp NVARCHAR(20) NULL;
GO

-- Cafe_Clientes: campos extra para facturacion y comprobantes.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='RazonSocial' AND Object_ID=Object_ID('Cafe_Clientes'))
    ALTER TABLE Cafe_Clientes ADD RazonSocial NVARCHAR(200) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='Localidad' AND Object_ID=Object_ID('Cafe_Clientes'))
    ALTER TABLE Cafe_Clientes ADD Localidad NVARCHAR(150) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='Ciudad' AND Object_ID=Object_ID('Cafe_Clientes'))
    ALTER TABLE Cafe_Clientes ADD Ciudad NVARCHAR(150) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='Cp' AND Object_ID=Object_ID('Cafe_Clientes'))
    ALTER TABLE Cafe_Clientes ADD Cp NVARCHAR(20) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='CondicionIvaDefault' AND Object_ID=Object_ID('Cafe_Clientes'))
    ALTER TABLE Cafe_Clientes ADD CondicionIvaDefault NVARCHAR(20) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='DomicilioEntrega' AND Object_ID=Object_ID('Cafe_Clientes'))
    ALTER TABLE Cafe_Clientes ADD DomicilioEntrega NVARCHAR(500) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='ComentariosComprobante' AND Object_ID=Object_ID('Cafe_Clientes'))
    ALTER TABLE Cafe_Clientes ADD ComentariosComprobante NVARCHAR(MAX) NULL;
GO

-- Cafe_Ventas: snapshots de los nuevos campos del cliente (para que el comprobante
-- histórico no cambie si después editas el cliente).
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='ClienteRazonSocialSnapshot' AND Object_ID=Object_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD ClienteRazonSocialSnapshot NVARCHAR(200) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='ClienteDomicilioEntregaSnapshot' AND Object_ID=Object_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD ClienteDomicilioEntregaSnapshot NVARCHAR(500) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='ClienteComentariosComprobante' AND Object_ID=Object_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD ClienteComentariosComprobante NVARCHAR(MAX) NULL;
GO


-- Cafe_Ventas: snapshots fiscales del cliente al emitir (para comprobante completo).
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='ClienteCuitSnapshot' AND Object_ID=Object_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD ClienteCuitSnapshot NVARCHAR(50) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='ClienteDireccionSnapshot' AND Object_ID=Object_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD ClienteDireccionSnapshot NVARCHAR(300) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='ClienteLocalidadSnapshot' AND Object_ID=Object_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD ClienteLocalidadSnapshot NVARCHAR(150) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='ClienteCiudadSnapshot' AND Object_ID=Object_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD ClienteCiudadSnapshot NVARCHAR(150) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='ClienteCpSnapshot' AND Object_ID=Object_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD ClienteCpSnapshot NVARCHAR(20) NULL;
GO

-- ===== MeliQuestions: preguntas de MercadoLibre con notificacion + respuesta desde la app =====
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='MeliQuestions')
BEGIN
    CREATE TABLE MeliQuestions (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        MeliQuestionId BIGINT NOT NULL,
        MeliAccountId INT NOT NULL,
        ItemId NVARCHAR(50) NOT NULL,
        ItemTitle NVARCHAR(500) NULL,
        ItemThumbnail NVARCHAR(500) NULL,
        FromUserId BIGINT NOT NULL,
        FromNickname NVARCHAR(100) NULL,
        Text NVARCHAR(MAX) NOT NULL,
        AnswerText NVARCHAR(MAX) NULL,
        Status NVARCHAR(30) NOT NULL CONSTRAINT DF_MeliQuestions_Status DEFAULT 'UNANSWERED',
        DateCreated DATETIME2 NOT NULL,
        DateAnswered DATETIME2 NULL,
        SeenAt DATETIME2 NULL,
        LastSyncedAt DATETIME2 NOT NULL CONSTRAINT DF_MeliQuestions_LastSync DEFAULT SYSUTCDATETIME(),
        CONSTRAINT UQ_MeliQuestions_QuestionId UNIQUE (MeliQuestionId),
        CONSTRAINT FK_MeliQuestions_MeliAccount FOREIGN KEY (MeliAccountId) REFERENCES MeliAccounts(Id)
    );
    CREATE INDEX IX_MeliQuestions_Status ON MeliQuestions(Status);
    CREATE INDEX IX_MeliQuestions_DateCreated ON MeliQuestions(DateCreated DESC);
    CREATE INDEX IX_MeliQuestions_AccountId ON MeliQuestions(MeliAccountId);
END
GO

-- Job: sincronizar preguntas de MeLi (UNANSWERED) cada 1 minuto
IF NOT EXISTS (SELECT * FROM ScheduledProcesses WHERE Code = 'SyncMeliQuestions')
BEGIN
    INSERT INTO ScheduledProcesses (Code, Name, Description, TriggerType, IntervalMinutes, IsEnabled, NextRunAt)
    VALUES ('SyncMeliQuestions', 'Sincronizar Preguntas MeLi', 'Polea cada 1 minuto las preguntas sin responder de todas las cuentas conectadas, para que la campanita y el sonido avisen al usuario', 'Interval', 1, 1, SYSUTCDATETIME());
END
GO

-- ===== Respondedor automatico de preguntas MeLi (horario nocturno) =====
-- Marca las preguntas que respondio el robot (para distinguirlas de las respondidas por una persona).
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='AutoAnswered' AND Object_ID=Object_ID('MeliQuestions'))
    ALTER TABLE MeliQuestions ADD AutoAnswered BIT NOT NULL CONSTRAINT DF_MeliQuestions_AutoAnswered DEFAULT 0;
GO

-- Mensajes que rotan (sin la firma; la firma se agrega aparte y es configurable).
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='MeliAutoReplyMessages')
BEGIN
    CREATE TABLE MeliAutoReplyMessages (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Body NVARCHAR(MAX) NOT NULL,
        IsActive BIT NOT NULL CONSTRAINT DF_MeliAutoReplyMsg_Active DEFAULT 1,
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_MeliAutoReplyMsg_Created DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NULL
    );
END
GO

-- Carga inicial de los 14 mensajes (solo si la tabla esta vacia).
IF NOT EXISTS (SELECT 1 FROM MeliAutoReplyMessages)
BEGIN
    INSERT INTO MeliAutoReplyMessages (Body) VALUES
    (N'¡Hola! Gracias por tu consulta. En este momento no tenemos a nadie en el depósito para confirmarte ese dato. A partir de las 7 hs te podemos ayudar. ¡Saludos!'),
    (N'¡Buenas! En este horario no hay personal en el depósito para revisarlo. A partir de las 7 hs te lo confirmamos enseguida. ¡Gracias!'),
    (N'Hola, ¿cómo estás? Ahora mismo no tenemos a alguien que pueda confirmarte esa info. A partir de las 7 hs estamos con todo para ayudarte. ¡Gracias por tu paciencia!'),
    (N'¡Hola! Gracias por escribir. En este momento el depósito está cerrado y no podemos verificarlo. A partir de las 7 hs te respondemos sin problema. ¡Saludos!'),
    (N'¡Buenas! Justo ahora no hay nadie disponible para confirmarte eso. A partir de las 7 hs lo vemos al toque. ¡Gracias!'),
    (N'Hola, gracias por tu mensaje. A esta hora no tenemos personal para revisar el stock/la info. A partir de las 7 hs te lo confirmamos con gusto. ¡Saludos!'),
    (N'¡Hola! En este momento no estamos en el depósito, así que no podemos chequearlo. A partir de las 7 hs te ayudamos enseguida. ¡Muchas gracias!'),
    (N'¡Buenas! Gracias por tu consulta. Ahora no hay nadie que pueda confirmártelo, pero a partir de las 7 hs estamos para responderte. ¡Que tengas buena noche!'),
    (N'¡Hola! Te agradecemos la consulta. En este horario el equipo no está en el depósito para verificarlo. A partir de las 7 hs con gusto te damos una mano. ¡Saludos!'),
    (N'¡Buenas noches! Ahora no tenemos a nadie disponible para confirmarte ese dato. A partir de las 7 hs lo resolvemos enseguida. ¡Gracias!'),
    (N'Hola, gracias por tu interés. En este momento no podemos chequearlo porque el depósito está sin personal. A partir de las 7 hs te respondemos todo. ¡Saludos!'),
    (N'¡Hola! Disculpá la demora. A esta hora no hay nadie para confirmarte la info, pero apenas abramos (a partir de las 7 hs) te contestamos. ¡Gracias por esperar!'),
    (N'¡Buenas! Gracias por escribirnos. Ahora mismo no está el equipo en el depósito para verificarlo. A partir de las 7 hs quedamos a disposición. ¡Saludos!'),
    (N'Hola, ¿qué tal? En este horario no podemos confirmarte eso porque no hay nadie en el depósito. A partir de las 7 hs te ayudamos con todo gusto. ¡Gracias!');
END
GO

-- Horario por dia de la semana (0=Domingo .. 6=Sabado). Default: todos los dias 21:00 a 06:00.
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='MeliAutoReplySchedule')
BEGIN
    CREATE TABLE MeliAutoReplySchedule (
        DayOfWeek INT PRIMARY KEY,
        IsActive BIT NOT NULL CONSTRAINT DF_MeliAutoReplySch_Active DEFAULT 1,
        AllDay BIT NOT NULL CONSTRAINT DF_MeliAutoReplySch_AllDay DEFAULT 0,
        StartTime NVARCHAR(5) NOT NULL CONSTRAINT DF_MeliAutoReplySch_Start DEFAULT '21:00',
        EndTime NVARCHAR(5) NOT NULL CONSTRAINT DF_MeliAutoReplySch_End DEFAULT '06:00'
    );
END
GO

IF NOT EXISTS (SELECT 1 FROM MeliAutoReplySchedule)
BEGIN
    INSERT INTO MeliAutoReplySchedule (DayOfWeek, IsActive, AllDay, StartTime, EndTime) VALUES
    (0, 1, 0, '21:00', '06:00'),
    (1, 1, 0, '21:00', '06:00'),
    (2, 1, 0, '21:00', '06:00'),
    (3, 1, 0, '21:00', '06:00'),
    (4, 1, 0, '21:00', '06:00'),
    (5, 1, 0, '21:00', '06:00'),
    (6, 1, 0, '21:00', '06:00');
END
GO

-- Config del respondedor automatico. Arranca APAGADO (el usuario lo prende cuando quiere).
IF NOT EXISTS (SELECT 1 FROM AppSettings WHERE [Key] = 'meli.autoreply.enabled')
    INSERT INTO AppSettings ([Key], [Value]) VALUES ('meli.autoreply.enabled', '0');
IF NOT EXISTS (SELECT 1 FROM AppSettings WHERE [Key] = 'meli.autoreply.delayMinutes')
    INSERT INTO AppSettings ([Key], [Value]) VALUES ('meli.autoreply.delayMinutes', '30');
IF NOT EXISTS (SELECT 1 FROM AppSettings WHERE [Key] = 'meli.autoreply.signature')
    INSERT INTO AppSettings ([Key], [Value]) VALUES ('meli.autoreply.signature', N'Atte. Leandro de TIENDA FRIKAF');
IF NOT EXISTS (SELECT 1 FROM AppSettings WHERE [Key] = 'meli.autoreply.holidayDate')
    INSERT INTO AppSettings ([Key], [Value]) VALUES ('meli.autoreply.holidayDate', '');
GO

-- MeliItems: formato del cafe (1KG | MEDIO | CUARTO) que representa cada publicacion vinculada
-- a un CafeProducto. Sirve para el push de stock + precio desde el modulo cafe.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='CafeFormato' AND Object_ID=Object_ID('MeliItems'))
    ALTER TABLE MeliItems ADD CafeFormato NVARCHAR(10) NULL;
GO

-- MeliItems: tipo de logistica (fulfillment=Full / drop_off / cross_docking / etc.)
-- Sirve para no pushear stock a publicaciones Full (la API estandar no lo permite).
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='LogisticType' AND Object_ID=Object_ID('MeliItems'))
    ALTER TABLE MeliItems ADD LogisticType NVARCHAR(30) NULL;
GO

-- ===== MeliShipments: snapshot de envios para el mapa de rutas =====
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='MeliShipments')
BEGIN
    CREATE TABLE MeliShipments (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        MeliShipmentId BIGINT NOT NULL,
        MeliAccountId INT NOT NULL,
        MeliOrderId BIGINT NULL,
        Status NVARCHAR(40) NULL,
        Substatus NVARCHAR(40) NULL,
        LogisticType NVARCHAR(30) NULL,
        TrackingNumber NVARCHAR(60) NULL,
        ReceiverName NVARCHAR(200) NULL,
        ReceiverPhone NVARCHAR(50) NULL,
        AddressLine NVARCHAR(300) NULL,
        StreetName NVARCHAR(200) NULL,
        StreetNumber NVARCHAR(20) NULL,
        Neighborhood NVARCHAR(150) NULL,
        City NVARCHAR(150) NULL,
        State NVARCHAR(150) NULL,
        ZipCode NVARCHAR(20) NULL,
        Latitude DECIMAL(10,7) NULL,
        Longitude DECIMAL(10,7) NULL,
        GeolocationType NVARCHAR(50) NULL,
        Comment NVARCHAR(500) NULL,
        DeliveryPreference NVARCHAR(20) NULL,
        ItemsSummary NVARCHAR(500) NULL,
        OrderTotal DECIMAL(18,2) NULL,
        DateCreated DATETIME2 NULL,
        DateReadyToShip DATETIME2 NULL,
        DateShipped DATETIME2 NULL,
        DateDelivered DATETIME2 NULL,
        EstimatedDeliveryFinal DATETIME2 NULL,
        EstimatedDeliveryLimit DATETIME2 NULL,
        InternalStatus NVARCHAR(30) NOT NULL CONSTRAINT DF_MeliShipments_InternalStatus DEFAULT 'pending',
        Notes NVARCHAR(MAX) NULL,
        LastSyncedAt DATETIME2 NOT NULL CONSTRAINT DF_MeliShipments_LastSync DEFAULT SYSUTCDATETIME(),
        CONSTRAINT UQ_MeliShipments_ShipId UNIQUE (MeliShipmentId),
        CONSTRAINT FK_MeliShipments_Account FOREIGN KEY (MeliAccountId) REFERENCES MeliAccounts(Id)
    );
    CREATE INDEX IX_MeliShipments_LogisticType ON MeliShipments(LogisticType);
    CREATE INDEX IX_MeliShipments_Status ON MeliShipments(Status);
    CREATE INDEX IX_MeliShipments_DateCreated ON MeliShipments(DateCreated DESC);
END
GO

-- Permiso de menu para el modulo de mapeo (rutas Flex)
IF NOT EXISTS (SELECT * FROM RolePermissions WHERE RoleId=1 AND MenuKey='mapeo')
    INSERT INTO RolePermissions (RoleId, MenuKey) VALUES (1, 'mapeo');
GO

-- MeliShipments: nickname del comprador (para cotejar con el panel de MeLi)
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='BuyerNickname' AND Object_ID=Object_ID('MeliShipments'))
    ALTER TABLE MeliShipments ADD BuyerNickname NVARCHAR(100) NULL;
GO

-- MeliShipments: modo del envio (me1, me2, custom). Necesario para filtrar la pantalla me1/Entregas.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='Mode' AND Object_ID=Object_ID('MeliShipments'))
    ALTER TABLE MeliShipments ADD Mode NVARCHAR(30) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name='IX_MeliShipments_Mode')
    CREATE INDEX IX_MeliShipments_Mode ON MeliShipments(Mode);
GO

-- MeliShipments 2026-06-16: timestamp de cuando posteamos el link de Google Maps como nota interna en la orden de MeLi.
-- Para envios Flex (self_service). Si esta seteado, no volvemos a postear (evita duplicar).
-- Backfill: marcamos todos los shipments existentes como "ya enviado" para que NO se posteen notas en envios viejos al deployar.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='MapsNoteSentAt' AND Object_ID=Object_ID('MeliShipments'))
BEGIN
    ALTER TABLE MeliShipments ADD MapsNoteSentAt DATETIME2 NULL;
END
GO
-- Backfill: solo la primera vez (cuando todos estan null). Marcamos como ya enviado para evitar el spam de notas en envios viejos.
IF NOT EXISTS (SELECT TOP 1 1 FROM MeliShipments WHERE MapsNoteSentAt IS NOT NULL)
   AND EXISTS (SELECT TOP 1 1 FROM MeliShipments)
BEGIN
    UPDATE MeliShipments SET MapsNoteSentAt = SYSUTCDATETIME();
END
GO

-- 2026-09-03: PARA QUE DIA es cada parada del mapa. Antes el mapa era uno solo (siempre "hoy") y
-- lo de dias anteriores se borraba al abrirlo. Con esto se pueden ver los dias pasados y armar los
-- que vienen. OJO: en produccion este ALTER hay que correrlo A MANO antes de subir la API.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='FechaReparto' AND Object_ID=Object_ID('MapeoStops'))
BEGIN
    ALTER TABLE MapeoStops ADD FechaReparto DATE NULL;
END
GO
-- Backfill: las paradas que ya existian son del dia en que se cargaron (hora argentina).
UPDATE MapeoStops SET FechaReparto = CAST(DATEADD(hour,-3,CreatedAt) AS date) WHERE FechaReparto IS NULL;
GO
IF EXISTS (SELECT * FROM sys.columns WHERE Name='FechaReparto' AND Object_ID=Object_ID('MapeoStops') AND is_nullable=1)
BEGIN
    ALTER TABLE MapeoStops ALTER COLUMN FechaReparto DATE NOT NULL;
END
GO
IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name='IX_MapeoStops_FechaReparto' AND object_id=Object_ID('MapeoStops'))
    CREATE NONCLUSTERED INDEX IX_MapeoStops_FechaReparto ON MapeoStops (FechaReparto);
GO

-- 2026-09-02: tipo de domicilio que manda MercadoLibre ("residential" / "business"). Es lo que en
-- la etiqueta del Flex sale como COMERCIAL. Lo pidio el usuario para verlo en el mapa sin abrir nada.
-- OJO: en produccion este ALTER hay que correrlo A MANO (init.sql no se re-ejecuta sobre una base viva).
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='DeliveryPreference' AND Object_ID=Object_ID('MeliShipments'))
BEGIN
    ALTER TABLE MeliShipments ADD DeliveryPreference NVARCHAR(20) NULL;
END
GO

-- 2026-07-17: Nota con el TELEFONO del comprador en la orden de MeLi. MeLi ofusca el telefono hasta
-- que el envio avanza; en cuanto aparece, lo dejamos escrito en la nota de la venta (una sola vez).
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='PhoneNoteSentAt' AND Object_ID=Object_ID('MeliShipments'))
BEGIN
    ALTER TABLE MeliShipments ADD PhoneNoteSentAt DATETIME2 NULL;
END
GO
-- Backfill: solo la primera vez (cuando todos estan null). Marcamos como ya enviado para evitar el spam de notas en envios viejos.
IF NOT EXISTS (SELECT TOP 1 1 FROM MeliShipments WHERE PhoneNoteSentAt IS NOT NULL)
   AND EXISTS (SELECT TOP 1 1 FROM MeliShipments)
BEGIN
    UPDATE MeliShipments SET PhoneNoteSentAt = SYSUTCDATETIME();
END
GO

-- Permiso de menu para el modulo me1 (envios manuales tipo ME1)
IF NOT EXISTS (SELECT * FROM RolePermissions WHERE RoleId=1 AND MenuKey='me1')
    INSERT INTO RolePermissions (RoleId, MenuKey) VALUES (1, 'me1');
GO

-- ===== 2026-07-17: Base propia de clientes de MercadoLibre =====
-- MeliClientes: un registro por comprador (BuyerId). Se acumula solo con cada venta.
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='MeliClientes')
BEGIN
    CREATE TABLE MeliClientes (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        BuyerId BIGINT NOT NULL,
        Nickname NVARCHAR(255) NULL,
        ReceiverName NVARCHAR(200) NULL,
        Phone NVARCHAR(50) NULL,
        AddressLine NVARCHAR(300) NULL,
        Neighborhood NVARCHAR(150) NULL,
        City NVARCHAR(150) NULL,
        State NVARCHAR(150) NULL,
        ZipCode NVARCHAR(20) NULL,
        FirstPurchaseAt DATETIME2 NULL,
        LastPurchaseAt DATETIME2 NULL,
        LastContactAt DATETIME2 NULL,
        PhoneCheckedAt DATETIME2 NULL,
        OrdersCount INT NOT NULL DEFAULT 0,
        TotalSpent DECIMAL(18,2) NOT NULL DEFAULT 0,
        LastItems NVARCHAR(500) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NULL
    );
    CREATE UNIQUE INDEX UX_MeliClientes_BuyerId ON MeliClientes(BuyerId);
END
GO
-- Migracion para bases ya creadas: agregar PhoneCheckedAt.
IF COL_LENGTH('MeliClientes','PhoneCheckedAt') IS NULL
    ALTER TABLE MeliClientes ADD PhoneCheckedAt DATETIME2 NULL;
GO

-- MeliClienteCompras: una fila por VENTA (historial permanente de "que compro"). Dedup por SaleKey
-- (PackId si la venta es un paquete de varios productos, si no MeliOrderId).
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='MeliClienteCompras')
BEGIN
    CREATE TABLE MeliClienteCompras (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        MeliClienteId INT NOT NULL,
        BuyerId BIGINT NOT NULL,
        MeliOrderId BIGINT NOT NULL,
        PackId BIGINT NULL,
        SaleKey BIGINT NOT NULL,
        ShippingId BIGINT NULL,
        Fecha DATETIME2 NULL,
        Items NVARCHAR(500) NULL,
        Cantidad INT NOT NULL DEFAULT 0,
        Total DECIMAL(18,2) NOT NULL DEFAULT 0,
        Canal NVARCHAR(20) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_MeliClienteCompras_Cliente FOREIGN KEY (MeliClienteId) REFERENCES MeliClientes(Id)
    );
    CREATE UNIQUE INDEX UX_MeliClienteCompras_SaleKey ON MeliClienteCompras(SaleKey);
    CREATE INDEX IX_MeliClienteCompras_ClienteId ON MeliClienteCompras(MeliClienteId);
END
GO
-- Migracion para bases ya creadas: agregar PackId/SaleKey/ShippingId y pasar el indice unico a SaleKey.
IF COL_LENGTH('MeliClienteCompras','PackId') IS NULL
    ALTER TABLE MeliClienteCompras ADD PackId BIGINT NULL;
GO
IF COL_LENGTH('MeliClienteCompras','SaleKey') IS NULL
    ALTER TABLE MeliClienteCompras ADD SaleKey BIGINT NULL;
GO
IF COL_LENGTH('MeliClienteCompras','ShippingId') IS NULL
    ALTER TABLE MeliClienteCompras ADD ShippingId BIGINT NULL;
GO
-- La agrupacion por paquete cambia el sentido de las filas viejas: se vacia y el robot rearma la base bien.
-- (La base es 100% regenerable desde MeliOrders/MeliShipments; no se pierde nada.)
IF EXISTS (SELECT * FROM sys.indexes WHERE name='UX_MeliClienteCompras_OrderId' AND object_id=OBJECT_ID('MeliClienteCompras'))
BEGIN
    DELETE FROM MeliClienteCompras;
    UPDATE MeliClientes SET OrdersCount=0, TotalSpent=0, FirstPurchaseAt=NULL, LastPurchaseAt=NULL, LastItems=NULL;
    DROP INDEX UX_MeliClienteCompras_OrderId ON MeliClienteCompras;
END
GO
IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name='UX_MeliClienteCompras_SaleKey' AND object_id=OBJECT_ID('MeliClienteCompras'))
   AND COL_LENGTH('MeliClienteCompras','SaleKey') IS NOT NULL
    CREATE UNIQUE INDEX UX_MeliClienteCompras_SaleKey ON MeliClienteCompras(SaleKey);
GO

-- Permiso de menu para la base de clientes MeLi (admin)
IF NOT EXISTS (SELECT * FROM RolePermissions WHERE RoleId=1 AND MenuKey='cafe-telefonos-meli')
    INSERT INTO RolePermissions (RoleId, MenuKey) VALUES (1, 'cafe-telefonos-meli');
GO

-- ===== Mapeo: Repartidores y libreta de direcciones favoritas =====
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='MapeoDrivers')
BEGIN
    CREATE TABLE MapeoDrivers (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Nombre NVARCHAR(100) NOT NULL,
        Telefono NVARCHAR(50) NULL,
        Color NVARCHAR(10) NOT NULL CONSTRAINT DF_MapeoDrivers_Color DEFAULT '#1d4ed8',
        IsActive BIT NOT NULL CONSTRAINT DF_MapeoDrivers_Active DEFAULT 1,
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_MapeoDrivers_Created DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NULL
    );
END
GO
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='MapeoFavoritos')
BEGIN
    CREATE TABLE MapeoFavoritos (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Alias NVARCHAR(100) NOT NULL,
        Direccion NVARCHAR(300) NOT NULL,
        Latitude DECIMAL(10,7) NOT NULL,
        Longitude DECIMAL(10,7) NOT NULL,
        ContactName NVARCHAR(150) NULL,
        Telefono NVARCHAR(50) NULL,
        Notas NVARCHAR(500) NULL,
        IsActive BIT NOT NULL CONSTRAINT DF_MapeoFavoritos_Active DEFAULT 1,
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_MapeoFavoritos_Created DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NULL
    );
    CREATE INDEX IX_MapeoFavoritos_Alias ON MapeoFavoritos(Alias);
END
GO

-- ===== Mapeo: paradas (puede venir de Flex, favorito, venta cafe o manual) =====
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='MapeoStops')
BEGIN
    CREATE TABLE MapeoStops (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        -- Origen: 'flex' (referencia a MeliShipmentId), 'favorito', 'venta_cafe', 'manual'.
        Origin NVARCHAR(20) NOT NULL,
        OriginRefId NVARCHAR(50) NULL,
        Alias NVARCHAR(100) NULL,
        Direccion NVARCHAR(300) NOT NULL,
        Latitude DECIMAL(10,7) NOT NULL,
        Longitude DECIMAL(10,7) NOT NULL,
        ContactName NVARCHAR(150) NULL,
        Telefono NVARCHAR(50) NULL,
        Notas NVARCHAR(500) NULL,
        InternalStatus NVARCHAR(30) NOT NULL CONSTRAINT DF_MapeoStops_Status DEFAULT 'pending',
        AssignedDriverId INT NULL,
        OrderInRoute INT NULL,
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_MapeoStops_Created DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT FK_MapeoStops_Driver FOREIGN KEY (AssignedDriverId) REFERENCES MapeoDrivers(Id) ON DELETE SET NULL
    );
    CREATE INDEX IX_MapeoStops_Origin ON MapeoStops(Origin, OriginRefId);
    CREATE INDEX IX_MapeoStops_Driver ON MapeoStops(AssignedDriverId);
END
GO

-- MapeoStops: slot del vehículo del día (asignación visual ad-hoc, separa el "vehículo" del "chofer").
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='AssignedVehicleSlot' AND Object_ID=Object_ID('MapeoStops'))
    ALTER TABLE MapeoStops ADD AssignedVehicleSlot INT NULL;
GO

-- MapeoStops: Localidad para agrupar la lista lateral por zona/ciudad.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='Localidad' AND Object_ID=Object_ID('MapeoStops'))
    ALTER TABLE MapeoStops ADD Localidad NVARCHAR(150) NULL;
GO

-- MapeoDrivers: token compartible para que el chofer acceda a su ruta sin login
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='ShareToken' AND Object_ID=Object_ID('MapeoDrivers'))
    ALTER TABLE MapeoDrivers ADD ShareToken NVARCHAR(64) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name='UX_MapeoDrivers_ShareToken')
    CREATE UNIQUE INDEX UX_MapeoDrivers_ShareToken ON MapeoDrivers(ShareToken) WHERE ShareToken IS NOT NULL;
GO

-- MapeoDrivers: vinculo al repartidor REAL (Cafe_Repartidores) para que la ruta del mapa
-- le aparezca en el telefono del repartidor (unificar los dos grupos de repartidores).
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='CafeRepartidorId' AND Object_ID=Object_ID('MapeoDrivers'))
    ALTER TABLE MapeoDrivers ADD CafeRepartidorId INT NULL;
GO

-- ===== Mapeo: snapshots de rutas armadas (historial) =====
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='MapeoRouteSnapshots')
BEGIN
    CREATE TABLE MapeoRouteSnapshots (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Title NVARCHAR(200) NOT NULL,
        StopsCount INT NOT NULL,
        VehiclesCount INT NOT NULL,
        DriversCount INT NOT NULL,
        StopsJson NVARCHAR(MAX) NOT NULL,
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_MapeoSnap_Created DEFAULT SYSUTCDATETIME(),
        CreatedByUsername NVARCHAR(100) NULL,
        Notes NVARCHAR(500) NULL
    );
    CREATE INDEX IX_MapeoSnap_Created ON MapeoRouteSnapshots(CreatedAt DESC);
END
GO

-- ============================================================================
-- TESORERIA CAFE (Fase 1, 2026-05-12) — cajas, cobranzas, cheques
-- ============================================================================

-- Cafe_Cajas: lugares donde vive la plata real (efectivo, banco, MP, cheques, V)
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_Cajas')
BEGIN
    CREATE TABLE Cafe_Cajas (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Nombre NVARCHAR(100) NOT NULL,
        -- EFECTIVO | BANCO | BILLETERA_VIRTUAL | CHEQUES_CARTERA | V_PRIVADO
        Tipo NVARCHAR(30) NOT NULL,
        SaldoInicial DECIMAL(18,2) NOT NULL CONSTRAINT DF_CafeCajas_SaldoInicial DEFAULT 0,
        Orden INT NOT NULL CONSTRAINT DF_CafeCajas_Orden DEFAULT 0,
        IsActive BIT NOT NULL CONSTRAINT DF_CafeCajas_IsActive DEFAULT 1,
        Notas NVARCHAR(500) NULL,
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_CafeCajas_Created DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT UQ_CafeCajas_Nombre UNIQUE (Nombre)
    );
END
GO
-- 05/09/2026: el pago de sueldo dice de que caja salio y deja su renglon en la caja.
IF COL_LENGTH('Nom_Pagos','CajaId') IS NULL
    ALTER TABLE Nom_Pagos ADD CajaId INT NULL;
GO
IF COL_LENGTH('Nom_Pagos','CajaMovimientoId') IS NULL
    ALTER TABLE Nom_Pagos ADD CajaMovimientoId INT NULL;
GO
-- 05/09/2026: el pago de viajes dice de que caja salio y si el repartidor ya lo vio.
IF COL_LENGTH('Viajes_Pagos','CajaId') IS NULL
    ALTER TABLE Viajes_Pagos ADD CajaId INT NULL, CajaMovimientoId INT NULL,
        VistoPorEmpleadoAt DATETIME2 NULL;
GO
-- 05/09/2026: el dueño puede CONTESTAR el aviso del repartidor.
IF COL_LENGTH('Viajes_Reportes','Respuesta') IS NULL
    ALTER TABLE Viajes_Reportes ADD Respuesta NVARCHAR(500) NULL, RespuestaAt DATETIME2 NULL,
        RespuestaPor NVARCHAR(100) NULL, RespuestaVistaAt DATETIME2 NULL;
GO
-- 05/09/2026: avisos que manda el repartidor desde el celu cuando algo de su cuenta no cierra.
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Viajes_Reportes')
BEGIN
    CREATE TABLE Viajes_Reportes (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        EmpleadoId INT NOT NULL,
        Texto NVARCHAR(500) NOT NULL,
        Estado NVARCHAR(10) NOT NULL CONSTRAINT DF_ViajesReportes_Estado DEFAULT 'NUEVO',
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_ViajesReportes_Created DEFAULT SYSUTCDATETIME(),
        VistoAt DATETIME2 NULL,
        VistoPor NVARCHAR(100) NULL,
        CONSTRAINT FK_ViajesReportes_Empleado FOREIGN KEY (EmpleadoId) REFERENCES Viajes_Empleados(Id)
    );
END
GO
-- 05/09/2026: cobro REDIRIGIDO — el cliente paga y la plata se la queda un empleado.
-- Nacho es Walter Ignacio Carrizo: cobra sueldo fijo Y por entrega, por eso hay que saber
-- que la ficha de viajes y la de nomina son la misma persona.
IF COL_LENGTH('Viajes_Empleados','NomEmpleadoId') IS NULL
    ALTER TABLE Viajes_Empleados ADD NomEmpleadoId INT NULL;
GO
IF COL_LENGTH('Cafe_CobranzasMedios','RedirigidoEmpleadoId') IS NULL
    ALTER TABLE Cafe_CobranzasMedios ADD RedirigidoEmpleadoId INT NULL,
        RedirigidoDestino NVARCHAR(10) NULL, RedirigidoPagoId INT NULL,
        RedirigidoMovimientoId INT NULL;
GO
-- 05/09/2026: los movimientos de caja se anulan, no se borran (quedan tachados en la lista).
IF COL_LENGTH('Cafe_CajaMovimientos','AnuladoAt') IS NULL
    ALTER TABLE Cafe_CajaMovimientos ADD AnuladoAt DATETIME2 NULL, AnuladoPor NVARCHAR(100) NULL;
GO
-- Cafe_CajaMovimientos: todo lo que mueve plata en una caja y NO es una cobranza.
-- Sin esto la caja solo sumaba (el 04/09/2026 "Efectivo" mostraba $142.736.024 acumulados).
-- El Importe lleva el signo: negativo sale, positivo entra.
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_CajaMovimientos')
BEGIN
    CREATE TABLE Cafe_CajaMovimientos (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        CajaId INT NOT NULL,
        Fecha DATE NOT NULL,
        -- SALIDA | ENTRADA | TRANSFERENCIA | ARQUEO
        Tipo NVARCHAR(20) NOT NULL,
        Importe DECIMAL(18,2) NOT NULL,
        Motivo NVARCHAR(300) NOT NULL,
        TransferenciaGrupoId INT NULL,
        CargadoPor NVARCHAR(100) NULL,
        AnuladoAt DATETIME2 NULL,
        AnuladoPor NVARCHAR(100) NULL,
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_CafeCajaMov_Created DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT FK_CafeCajaMov_Caja FOREIGN KEY (CajaId) REFERENCES Cafe_Cajas(Id)
    );
    CREATE INDEX IX_CafeCajaMov_Caja_Fecha ON Cafe_CajaMovimientos (CajaId, Fecha DESC);
END
GO
-- Seed inicial: las 5 cajas acordadas con el usuario (idempotente)
IF NOT EXISTS (SELECT 1 FROM Cafe_Cajas WHERE Nombre='Efectivo')
    INSERT INTO Cafe_Cajas (Nombre, Tipo, Orden) VALUES ('Efectivo', 'EFECTIVO', 1);
IF NOT EXISTS (SELECT 1 FROM Cafe_Cajas WHERE Nombre='Mercado Pago')
    INSERT INTO Cafe_Cajas (Nombre, Tipo, Orden) VALUES ('Mercado Pago', 'BILLETERA_VIRTUAL', 2);
IF NOT EXISTS (SELECT 1 FROM Cafe_Cajas WHERE Nombre='Galicia Empresas')
    INSERT INTO Cafe_Cajas (Nombre, Tipo, Orden) VALUES ('Galicia Empresas', 'BANCO', 3);
IF NOT EXISTS (SELECT 1 FROM Cafe_Cajas WHERE Nombre='Cheques en cartera')
    INSERT INTO Cafe_Cajas (Nombre, Tipo, Orden) VALUES ('Cheques en cartera', 'CHEQUES_CARTERA', 4);
IF NOT EXISTS (SELECT 1 FROM Cafe_Cajas WHERE Nombre='V (Billetera Virtual)')
    INSERT INTO Cafe_Cajas (Nombre, Tipo, Orden) VALUES ('V (Billetera Virtual)', 'V_PRIVADO', 5);
GO

-- Cafe_Cheques: trackeo individual de cada cheque de terceros recibido
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_Cheques')
BEGIN
    CREATE TABLE Cafe_Cheques (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Numero NVARCHAR(50) NOT NULL,
        Banco NVARCHAR(150) NOT NULL,
        Emisor NVARCHAR(200) NULL,
        ClienteOrigenId INT NULL,
        Importe DECIMAL(18,2) NOT NULL,
        FechaCobro DATE NULL,
        FechaVencimiento DATE NULL,
        -- EN_CARTERA | DEPOSITADO | ACREDITADO | COBRADO_VENTANILLA | ENDOSADO | RECHAZADO
        Estado NVARCHAR(30) NOT NULL CONSTRAINT DF_CafeCheques_Estado DEFAULT 'EN_CARTERA',
        FechaCambioEstado DATETIME2 NULL,
        Observaciones NVARCHAR(500) NULL,
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_CafeCheques_Created DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT FK_CafeCheques_Cliente FOREIGN KEY (ClienteOrigenId) REFERENCES Cafe_Clientes(Id)
    );
    CREATE INDEX IX_CafeCheques_Estado ON Cafe_Cheques(Estado);
    CREATE INDEX IX_CafeCheques_FechaVto ON Cafe_Cheques(FechaVencimiento);
    CREATE INDEX IX_CafeCheques_Cliente ON Cafe_Cheques(ClienteOrigenId);
END
GO

-- Cafe_Cobranzas: cabecera del recibo de cobro
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_Cobranzas')
BEGIN
    CREATE TABLE Cafe_Cobranzas (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Numero NVARCHAR(20) NOT NULL,
        Fecha DATETIME2 NOT NULL CONSTRAINT DF_CafeCobranzas_Fecha DEFAULT SYSUTCDATETIME(),
        ClienteId INT NOT NULL,
        Total DECIMAL(18,2) NOT NULL,
        Retenciones DECIMAL(18,2) NOT NULL CONSTRAINT DF_CafeCobranzas_Retenciones DEFAULT 0,
        Operador NVARCHAR(100) NULL,
        Observaciones NVARCHAR(500) NULL,
        -- VIGENTE | ANULADA
        Estado NVARCHAR(20) NOT NULL CONSTRAINT DF_CafeCobranzas_Estado DEFAULT 'VIGENTE',
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_CafeCobranzas_Created DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT FK_CafeCobranzas_Cliente FOREIGN KEY (ClienteId) REFERENCES Cafe_Clientes(Id),
        CONSTRAINT UQ_CafeCobranzas_Numero UNIQUE (Numero)
    );
    CREATE INDEX IX_CafeCobranzas_Cliente ON Cafe_Cobranzas(ClienteId);
    CREATE INDEX IX_CafeCobranzas_Fecha ON Cafe_Cobranzas(Fecha DESC);
END
GO

-- Cafe_CobranzasComprobantes: detalle de a qué ventas se aplica la cobranza
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_CobranzasComprobantes')
BEGIN
    CREATE TABLE Cafe_CobranzasComprobantes (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        CobranzaId INT NOT NULL,
        VentaId INT NULL,     -- NULL = "a cuenta" (no asignado a una venta puntual)
        Importe DECIMAL(18,2) NOT NULL,
        CONSTRAINT FK_CafeCobComps_Cobranza FOREIGN KEY (CobranzaId) REFERENCES Cafe_Cobranzas(Id) ON DELETE CASCADE,
        CONSTRAINT FK_CafeCobComps_Venta FOREIGN KEY (VentaId) REFERENCES Cafe_Ventas(Id)
    );
    CREATE INDEX IX_CafeCobComps_Cobranza ON Cafe_CobranzasComprobantes(CobranzaId);
    CREATE INDEX IX_CafeCobComps_Venta ON Cafe_CobranzasComprobantes(VentaId);
END
GO

-- Cafe_CobranzasMedios: cómo se cobró (mix de medios — efectivo + transfer + cheque)
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_CobranzasMedios')
BEGIN
    CREATE TABLE Cafe_CobranzasMedios (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        CobranzaId INT NOT NULL,
        CajaId INT NOT NULL,
        Importe DECIMAL(18,2) NOT NULL,
        Referencia NVARCHAR(200) NULL,   -- nro de transferencia, nro de operacion MP, destinatario V, etc.
        ChequeId INT NULL,                -- si el medio fue un cheque, apunta al registro en Cafe_Cheques
        CONSTRAINT FK_CafeCobMedios_Cobranza FOREIGN KEY (CobranzaId) REFERENCES Cafe_Cobranzas(Id) ON DELETE CASCADE,
        CONSTRAINT FK_CafeCobMedios_Caja FOREIGN KEY (CajaId) REFERENCES Cafe_Cajas(Id),
        CONSTRAINT FK_CafeCobMedios_Cheque FOREIGN KEY (ChequeId) REFERENCES Cafe_Cheques(Id)
    );
    CREATE INDEX IX_CafeCobMedios_Cobranza ON Cafe_CobranzasMedios(CobranzaId);
    CREATE INDEX IX_CafeCobMedios_Caja ON Cafe_CobranzasMedios(CajaId);
END
GO

-- FK reverso: Cheque referencia a su cobranza origen (para trazabilidad)
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='CobranzaOrigenId' AND Object_ID=Object_ID('Cafe_Cheques'))
    ALTER TABLE Cafe_Cheques ADD CobranzaOrigenId INT NULL;
GO

-- 2026-06-25: Adjuntos de cobranza (comprobante de retenciones, transferencia, etc.)
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_CobranzaAdjuntos')
BEGIN
    CREATE TABLE Cafe_CobranzaAdjuntos (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        CobranzaId INT NOT NULL,
        Tipo NVARCHAR(30) NOT NULL,           -- RETENCION | TRANSFERENCIA | OTRO
        FilePath NVARCHAR(500) NOT NULL,      -- path relativo dentro de /data/files (cobranzas/{id}/uuid.ext)
        NombreOriginal NVARCHAR(255) NOT NULL,
        MimeType NVARCHAR(100) NULL,
        Tamano BIGINT NOT NULL,
        CreatedAt DATETIME2 NOT NULL,
        CONSTRAINT FK_CafeCobAdj_Cobranza FOREIGN KEY (CobranzaId) REFERENCES Cafe_Cobranzas(Id) ON DELETE CASCADE
    );
    CREATE INDEX IX_CafeCobAdj_Cobranza ON Cafe_CobranzaAdjuntos(CobranzaId);
END
GO
-- Nota: no agrego FK explicita para evitar ciclos en cascada con CobranzasMedios.ChequeId

-- Permisos sidebar para el grupo Tesoreria
IF NOT EXISTS (SELECT * FROM RolePermissions WHERE RoleId=1 AND MenuKey='cafe-tesoreria')
    INSERT INTO RolePermissions (RoleId, MenuKey) VALUES (1, 'cafe-tesoreria');
GO

-- ============================================================================
-- TESORERIA CAFE — Fase 2 (Pagos a proveedores)
-- ============================================================================

IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_PagosProveedor')
BEGIN
    CREATE TABLE Cafe_PagosProveedor (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Numero NVARCHAR(20) NOT NULL,
        Fecha DATETIME2 NOT NULL CONSTRAINT DF_CafePagosProv_Fecha DEFAULT SYSUTCDATETIME(),
        ProveedorId INT NOT NULL,
        Total DECIMAL(18,2) NOT NULL,
        Retenciones DECIMAL(18,2) NOT NULL CONSTRAINT DF_CafePagosProv_Reten DEFAULT 0,
        Operador NVARCHAR(100) NULL,
        Observaciones NVARCHAR(500) NULL,
        Estado NVARCHAR(20) NOT NULL CONSTRAINT DF_CafePagosProv_Estado DEFAULT 'VIGENTE',
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_CafePagosProv_Created DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT FK_CafePagosProv_Proveedor FOREIGN KEY (ProveedorId) REFERENCES Cafe_Proveedores(Id),
        CONSTRAINT UQ_CafePagosProv_Numero UNIQUE (Numero)
    );
    CREATE INDEX IX_CafePagosProv_Prov ON Cafe_PagosProveedor(ProveedorId);
    CREATE INDEX IX_CafePagosProv_Fecha ON Cafe_PagosProveedor(Fecha DESC);
END
GO

IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_PagosProveedorComprobantes')
BEGIN
    CREATE TABLE Cafe_PagosProveedorComprobantes (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        PagoId INT NOT NULL,
        CompraId INT NULL,   -- NULL = pago a cuenta
        Importe DECIMAL(18,2) NOT NULL,
        CONSTRAINT FK_CafePagosProvComps_Pago FOREIGN KEY (PagoId) REFERENCES Cafe_PagosProveedor(Id) ON DELETE CASCADE,
        CONSTRAINT FK_CafePagosProvComps_Compra FOREIGN KEY (CompraId) REFERENCES Cafe_Compras(Id)
    );
    CREATE INDEX IX_CafePagosProvComps_Pago ON Cafe_PagosProveedorComprobantes(PagoId);
    CREATE INDEX IX_CafePagosProvComps_Compra ON Cafe_PagosProveedorComprobantes(CompraId);
END
GO

IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_PagosProveedorMedios')
BEGIN
    CREATE TABLE Cafe_PagosProveedorMedios (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        PagoId INT NOT NULL,
        CajaId INT NOT NULL,
        Importe DECIMAL(18,2) NOT NULL,
        Referencia NVARCHAR(200) NULL,
        -- Si el medio fue un cheque endosado, apunta al registro en Cafe_Cheques (que cambia a ENDOSADO)
        ChequeId INT NULL,
        CONSTRAINT FK_CafePagosProvMedios_Pago FOREIGN KEY (PagoId) REFERENCES Cafe_PagosProveedor(Id) ON DELETE CASCADE,
        CONSTRAINT FK_CafePagosProvMedios_Caja FOREIGN KEY (CajaId) REFERENCES Cafe_Cajas(Id),
        CONSTRAINT FK_CafePagosProvMedios_Cheque FOREIGN KEY (ChequeId) REFERENCES Cafe_Cheques(Id)
    );
    CREATE INDEX IX_CafePagosProvMedios_Pago ON Cafe_PagosProveedorMedios(PagoId);
    CREATE INDEX IX_CafePagosProvMedios_Caja ON Cafe_PagosProveedorMedios(CajaId);
END
GO

-- Flag en Cafe_Cheques: si fue endosado, hacia que proveedor
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='ProveedorEndosoId' AND Object_ID=Object_ID('Cafe_Cheques'))
    ALTER TABLE Cafe_Cheques ADD ProveedorEndosoId INT NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='PagoOrigenId' AND Object_ID=Object_ID('Cafe_Cheques'))
    ALTER TABLE Cafe_Cheques ADD PagoOrigenId INT NULL;
GO

-- ============================================================================
-- CAFE Depositos + Stock por deposito (Fase 1 multi-deposito, 2026-05-13)
-- Permite que cada producto tenga stock distribuido en varios depositos.
-- Por defecto se crea "Depósito Principal" y se migra todo el stock actual ahi.
-- Cafe_Productos.StockGramos/StockUnidades sigue siendo el TOTAL (suma de todos los depositos),
-- para no romper ventas/compras que ya consultan ese campo.
-- ============================================================================

IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_Depositos')
BEGIN
    CREATE TABLE Cafe_Depositos (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Nombre NVARCHAR(100) NOT NULL,
        Direccion NVARCHAR(300) NULL,
        Notas NVARCHAR(500) NULL,
        IsDefault BIT NOT NULL CONSTRAINT DF_CafeDepositos_IsDefault DEFAULT 0,
        IsActive BIT NOT NULL CONSTRAINT DF_CafeDepositos_IsActive DEFAULT 1,
        Orden INT NOT NULL CONSTRAINT DF_CafeDepositos_Orden DEFAULT 0,
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_CafeDepositos_Created DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT UQ_CafeDepositos_Nombre UNIQUE (Nombre)
    );
END
GO
-- Seed: deposito principal (idempotente). Solo se siembra si la tabla está VACÍA.
-- (Antes chequeaba por Nombre='Depósito Principal', pero más abajo se renombra a '9 de Abril';
--  en re-runs volvía a insertarlo y el rename chocaba con el UNIQUE de '9 de Abril'.)
IF NOT EXISTS (SELECT 1 FROM Cafe_Depositos)
    INSERT INTO Cafe_Depositos (Nombre, IsDefault, Orden, Notas) VALUES ('Depósito Principal', 1, 1, 'Depósito por defecto. Todo el stock se carga aquí salvo que se elija otro.');
GO

IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_StockPorDeposito')
BEGIN
    CREATE TABLE Cafe_StockPorDeposito (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        ProductoId INT NOT NULL,
        DepositoId INT NOT NULL,
        StockGramos DECIMAL(18,3) NOT NULL CONSTRAINT DF_CafeStockDep_Gramos DEFAULT 0,
        StockUnidades INT NOT NULL CONSTRAINT DF_CafeStockDep_Unidades DEFAULT 0,
        UpdatedAt DATETIME2 NOT NULL CONSTRAINT DF_CafeStockDep_Updated DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_CafeStockDep_Producto FOREIGN KEY (ProductoId) REFERENCES Cafe_Productos(Id) ON DELETE CASCADE,
        CONSTRAINT FK_CafeStockDep_Deposito FOREIGN KEY (DepositoId) REFERENCES Cafe_Depositos(Id),
        CONSTRAINT UQ_CafeStockDep_ProdDep UNIQUE (ProductoId, DepositoId)
    );
    CREATE INDEX IX_CafeStockDep_Producto ON Cafe_StockPorDeposito(ProductoId);
    CREATE INDEX IX_CafeStockDep_Deposito ON Cafe_StockPorDeposito(DepositoId);
END
GO

-- Migracion idempotente: traer el stock actual de cada producto al deposito principal,
-- solo si todavia no esta cargado. Se ejecuta una sola vez en la practica.
DECLARE @DepositoDefault INT = (SELECT TOP 1 Id FROM Cafe_Depositos WHERE IsDefault=1 ORDER BY Id);
IF @DepositoDefault IS NOT NULL
BEGIN
    INSERT INTO Cafe_StockPorDeposito (ProductoId, DepositoId, StockGramos, StockUnidades)
    SELECT p.Id, @DepositoDefault, p.StockGramos, p.StockUnidades
    FROM Cafe_Productos p
    WHERE NOT EXISTS (
        SELECT 1 FROM Cafe_StockPorDeposito s WHERE s.ProductoId = p.Id AND s.DepositoId = @DepositoDefault
    );
END
GO

-- Permiso menu
IF NOT EXISTS (SELECT * FROM RolePermissions WHERE RoleId=1 AND MenuKey='cafe-depositos')
    INSERT INTO RolePermissions (RoleId, MenuKey) VALUES (1, 'cafe-depositos');
GO


-- ============================================================
-- Cafe_SaldosMigracion: tabla para importar y administrar los
-- saldos pendientes que vienen del sistema viejo (Contabilium).
-- Cada fila empieza como "pendiente" y el usuario la asocia
-- manualmente con un cliente de la base. Al asociar, se crea
-- una venta tipo "X" con el monto como saldo de migracion.
-- ============================================================
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_SaldosMigracion')
BEGIN
    CREATE TABLE Cafe_SaldosMigracion (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        RazonSocialOriginal NVARCHAR(500) NOT NULL,
        Tags NVARCHAR(200) NULL,
        TipoDocumento NVARCHAR(20) NULL,
        NroDocumento NVARCHAR(20) NULL,
        CondicionIva NVARCHAR(10) NULL,
        Saldo DECIMAL(18,2) NOT NULL,
        Moneda NVARCHAR(5) NOT NULL CONSTRAINT DF_CafeSaldosMig_Moneda DEFAULT '$',
        Estado NVARCHAR(20) NOT NULL CONSTRAINT DF_CafeSaldosMig_Estado DEFAULT 'pendiente',
        ClienteId INT NULL,
        VentaId INT NULL,
        Notas NVARCHAR(500) NULL,
        FechaImport DATE NOT NULL CONSTRAINT DF_CafeSaldosMig_FechaImport DEFAULT CAST(GETDATE() AS DATE),
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_CafeSaldosMig_Created DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT FK_CafeSaldosMig_Cliente FOREIGN KEY (ClienteId) REFERENCES Cafe_Clientes(Id),
        CONSTRAINT FK_CafeSaldosMig_Venta FOREIGN KEY (VentaId) REFERENCES Cafe_Ventas(Id)
    );
    CREATE INDEX IX_CafeSaldosMig_Estado ON Cafe_SaldosMigracion(Estado);
    CREATE INDEX IX_CafeSaldosMig_Cliente ON Cafe_SaldosMigracion(ClienteId);
END
GO

-- Permiso menu
IF NOT EXISTS (SELECT * FROM RolePermissions WHERE RoleId=1 AND MenuKey='cafe-saldos')
    INSERT INTO RolePermissions (RoleId, MenuKey) VALUES (1, 'cafe-saldos');
GO

-- ============================================================
-- Cafe_Comodatos: maquinas de cafe que tenemos colocadas en clientes.
-- Dos modalidades:
--   COMODATO  → maquina nuestra, cliente la usa, no nos paga por ella.
--   FINANCIADA → cliente la compro, paga en cuotas. Al terminar, es suya.
-- ============================================================
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_Comodatos')
BEGIN
    CREATE TABLE Cafe_Comodatos (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        ClienteId INT NOT NULL,
        Modalidad NVARCHAR(20) NOT NULL CONSTRAINT DF_CafeComodatos_Modalidad DEFAULT 'COMODATO',
            -- COMODATO | FINANCIADA
        Marca NVARCHAR(100) NULL,
        Modelo NVARCHAR(100) NULL,
        NumeroSerie NVARCHAR(100) NULL,
        FechaEntrega DATE NULL,
        Estado NVARCHAR(20) NOT NULL CONSTRAINT DF_CafeComodatos_Estado DEFAULT 'EN_CLIENTE',
            -- EN_CLIENTE | EN_TALLER | DEVUELTA | BAJA | PAGADA
        FechaDevolucion DATE NULL,
        Notas NVARCHAR(500) NULL,
        ValorEstimado DECIMAL(18,2) NULL,
        -- Campos solo aplican para FINANCIADA:
        PrecioVenta DECIMAL(18,2) NULL,
        CuotasTotales INT NULL,
        ValorCuota DECIMAL(18,2) NULL,
        DiaPagoMensual INT NULL,
        SaldoFinanciamiento DECIMAL(18,2) NULL,
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_CafeComodatos_Created DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT FK_CafeComodatos_Cliente FOREIGN KEY (ClienteId) REFERENCES Cafe_Clientes(Id)
    );
    CREATE INDEX IX_CafeComodatos_Cliente ON Cafe_Comodatos(ClienteId);
    CREATE INDEX IX_CafeComodatos_Estado ON Cafe_Comodatos(Estado);
    CREATE INDEX IX_CafeComodatos_Modalidad ON Cafe_Comodatos(Modalidad);
END
GO

-- Pagos de cuotas para las maquinas FINANCIADAS.
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_ComodatoPagos')
BEGIN
    CREATE TABLE Cafe_ComodatoPagos (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        ComodatoId INT NOT NULL,
        Fecha DATE NOT NULL,
        Importe DECIMAL(18,2) NOT NULL,
        MedioPago NVARCHAR(30) NULL,
            -- EFECTIVO | TRANSFERENCIA | MERCADOPAGO | CHEQUE | OTRO
        Notas NVARCHAR(300) NULL,
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_CafeComodatoPagos_Created DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_CafeComodatoPagos_Comodato FOREIGN KEY (ComodatoId) REFERENCES Cafe_Comodatos(Id) ON DELETE CASCADE
    );
    CREATE INDEX IX_CafeComodatoPagos_Comodato ON Cafe_ComodatoPagos(ComodatoId);
    CREATE INDEX IX_CafeComodatoPagos_Fecha ON Cafe_ComodatoPagos(Fecha);
END
GO

-- Permiso menu
IF NOT EXISTS (SELECT * FROM RolePermissions WHERE RoleId=1 AND MenuKey='cafe-maquinas')
    INSERT INTO RolePermissions (RoleId, MenuKey) VALUES (1, 'cafe-maquinas');
GO

-- Cafe_Comodatos: agregar columna Moneda (ARS|USD) — idempotente
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='Moneda' AND Object_ID=OBJECT_ID('Cafe_Comodatos'))
BEGIN
    ALTER TABLE Cafe_Comodatos ADD Moneda NVARCHAR(5) NOT NULL CONSTRAINT DF_CafeComodatos_Moneda DEFAULT 'ARS';
END
GO

-- Cafe_VentaItems / Cafe_ComboItems: agregar EsEnvasePlateado (default 0 = envase negro).
-- 3 opciones mutuamente excluyentes: envase negro (default), envase plateado, doy pack.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='EsEnvasePlateado' AND Object_ID=OBJECT_ID('Cafe_VentaItems'))
BEGIN
    ALTER TABLE Cafe_VentaItems ADD EsEnvasePlateado BIT NOT NULL CONSTRAINT DF_CafeVentaItems_EnvPlat DEFAULT 0;
END
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='EsEnvasePlateado' AND Object_ID=OBJECT_ID('Cafe_ComboItems'))
BEGIN
    ALTER TABLE Cafe_ComboItems ADD EsEnvasePlateado BIT NOT NULL CONSTRAINT DF_CafeComboItems_EnvPlat DEFAULT 0;
END
GO

-- Cafe_Productos: precio de bulto completo (descuento por volumen). Solo OTROS (no aplica a CAFE).
-- Si el cliente compra >= UxB unidades, el sistema aplica este precio en lugar del PrecioBar/PrecioOtro * cantidad.
-- Ejemplo P001 Collarin: UxB=1000, PrecioBar=40, PrecioBulto=35000. Si lleva 1000 sueltas pagaria $40k, pero el bulto sale $35k.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='PrecioBulto' AND Object_ID=OBJECT_ID('Cafe_Productos'))
BEGIN
    ALTER TABLE Cafe_Productos ADD PrecioBulto DECIMAL(18,2) NULL;
END
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='PrecioBultoOtro' AND Object_ID=OBJECT_ID('Cafe_Productos'))
BEGIN
    ALTER TABLE Cafe_Productos ADD PrecioBultoOtro DECIMAL(18,2) NULL;
END
GO

-- ===== Horas Extras de empleados (link publico tipo mapeo) =====
-- Cada empleado tiene un token unico que entra en el URL. Carga sus horas extras del dia.
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='HorasExtras_Empleados')
BEGIN
    CREATE TABLE HorasExtras_Empleados (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Nombre NVARCHAR(120) NOT NULL,
        Token NVARCHAR(64) NOT NULL,
        IsActive BIT NOT NULL DEFAULT 1,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NULL
    );
    CREATE UNIQUE INDEX UX_HorasExtrasEmpleados_Token ON HorasExtras_Empleados(Token);
END
GO
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='HorasExtras_Registros')
BEGIN
    CREATE TABLE HorasExtras_Registros (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        EmpleadoId INT NOT NULL,
        Fecha DATE NOT NULL,
        Cantidad DECIMAL(5,2) NOT NULL DEFAULT 0,
        Observaciones NVARCHAR(500) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT FK_HorasExtrasRegistros_Empleado FOREIGN KEY (EmpleadoId) REFERENCES HorasExtras_Empleados(Id) ON DELETE CASCADE,
        CONSTRAINT UX_HorasExtrasRegistros_EmpFecha UNIQUE (EmpleadoId, Fecha)
    );
END
GO

-- 2026-06-02: Jornada laboral configurable por dia de la semana para cada empleado.
-- Defaults: LUN-VIE 8h, SAB 5h, DOM 0h. El admin la edita en /horas-extras → ficha empleado.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'HorasLunes' AND Object_ID = Object_ID('HorasExtras_Empleados'))
BEGIN
    ALTER TABLE HorasExtras_Empleados ADD HorasLunes DECIMAL(4,2) NOT NULL CONSTRAINT DF_HorasExtras_Empleados_HorasLunes DEFAULT 8;
    ALTER TABLE HorasExtras_Empleados ADD HorasMartes DECIMAL(4,2) NOT NULL CONSTRAINT DF_HorasExtras_Empleados_HorasMartes DEFAULT 8;
    ALTER TABLE HorasExtras_Empleados ADD HorasMiercoles DECIMAL(4,2) NOT NULL CONSTRAINT DF_HorasExtras_Empleados_HorasMiercoles DEFAULT 8;
    ALTER TABLE HorasExtras_Empleados ADD HorasJueves DECIMAL(4,2) NOT NULL CONSTRAINT DF_HorasExtras_Empleados_HorasJueves DEFAULT 8;
    ALTER TABLE HorasExtras_Empleados ADD HorasViernes DECIMAL(4,2) NOT NULL CONSTRAINT DF_HorasExtras_Empleados_HorasViernes DEFAULT 8;
    ALTER TABLE HorasExtras_Empleados ADD HorasSabado DECIMAL(4,2) NOT NULL CONSTRAINT DF_HorasExtras_Empleados_HorasSabado DEFAULT 5;
    ALTER TABLE HorasExtras_Empleados ADD HorasDomingo DECIMAL(4,2) NOT NULL CONSTRAINT DF_HorasExtras_Empleados_HorasDomingo DEFAULT 0;
END
GO

-- ===== Viajes de empleados (carga diaria + pagos + saldo) =====
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Viajes_Empleados')
BEGIN
    CREATE TABLE Viajes_Empleados (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Nombre NVARCHAR(120) NOT NULL,
        Token NVARCHAR(64) NOT NULL,
        TarifaCABA DECIMAL(18,2) NOT NULL DEFAULT 6000,
        TarifaPCIA DECIMAL(18,2) NOT NULL DEFAULT 8000,
        IsActive BIT NOT NULL DEFAULT 1,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NULL
    );
    CREATE UNIQUE INDEX UX_ViajesEmpleados_Token ON Viajes_Empleados(Token);
END
GO
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Viajes_Registros')
BEGIN
    CREATE TABLE Viajes_Registros (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        EmpleadoId INT NOT NULL,
        Fecha DATE NOT NULL,
        CantidadCABA INT NOT NULL DEFAULT 0,
        CantidadPCIA INT NOT NULL DEFAULT 0,
        TarifaCABA DECIMAL(18,2) NOT NULL DEFAULT 0,
        TarifaPCIA DECIMAL(18,2) NOT NULL DEFAULT 0,
        Anotaciones NVARCHAR(500) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT FK_ViajesRegistros_Empleado FOREIGN KEY (EmpleadoId) REFERENCES Viajes_Empleados(Id) ON DELETE CASCADE,
        CONSTRAINT UX_ViajesRegistros_EmpFecha UNIQUE (EmpleadoId, Fecha)
    );
END
GO
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Viajes_Pagos')
BEGIN
    CREATE TABLE Viajes_Pagos (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        EmpleadoId INT NOT NULL,
        Fecha DATE NOT NULL,
        Descripcion NVARCHAR(300) NOT NULL,
        Importe DECIMAL(18,2) NOT NULL DEFAULT 0,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT FK_ViajesPagos_Empleado FOREIGN KEY (EmpleadoId) REFERENCES Viajes_Empleados(Id) ON DELETE CASCADE
    );
END
GO

-- Migracion: congelar la tarifa por viaje (para que cambiar la tarifa del empleado NO recalcule la deuda historica).
-- Se agregan las columnas si no existen y se rellenan los viajes ya cargados con la tarifa ACTUAL del empleado
-- (deja la deuda historica igual a como se venia mostrando; de aca en mas cada viaje congela su propia tarifa).
IF EXISTS (SELECT * FROM sysobjects WHERE name='Viajes_Registros' AND xtype='U')
   AND NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID('Viajes_Registros') AND name = 'TarifaCABA')
BEGIN
    ALTER TABLE Viajes_Registros ADD TarifaCABA DECIMAL(18,2) NOT NULL DEFAULT 0;
    ALTER TABLE Viajes_Registros ADD TarifaPCIA DECIMAL(18,2) NOT NULL DEFAULT 0;
END
GO
IF EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID('Viajes_Registros') AND name = 'TarifaCABA')
BEGIN
    UPDATE r
        SET r.TarifaCABA = e.TarifaCABA,
            r.TarifaPCIA = e.TarifaPCIA
    FROM Viajes_Registros r
    INNER JOIN Viajes_Empleados e ON e.Id = r.EmpleadoId
    WHERE r.TarifaCABA = 0 AND r.TarifaPCIA = 0;
END
GO

-- Cafe_Ventas: importes que ARCA registró efectivamente al emitir.
-- Antes los reconstruíamos en el PDF a partir de Subtotal/Total, lo cual era frágil cuando
-- había descuento global (ARCA y PDF podían terminar desfasados). Ahora guardamos lo que
-- ARCA devuelve en FECAESolicitar (ImpNeto, ImpIVA, ImpTotal) y el PDF lo lee textual.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='ArcaImpNeto' AND Object_ID=OBJECT_ID('Cafe_Ventas'))
BEGIN
    ALTER TABLE Cafe_Ventas ADD ArcaImpNeto DECIMAL(18,2) NULL;
END
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='ArcaImpIVA' AND Object_ID=OBJECT_ID('Cafe_Ventas'))
BEGIN
    ALTER TABLE Cafe_Ventas ADD ArcaImpIVA DECIMAL(18,2) NULL;
END
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='ArcaImpTotal' AND Object_ID=OBJECT_ID('Cafe_Ventas'))
BEGIN
    ALTER TABLE Cafe_Ventas ADD ArcaImpTotal DECIMAL(18,2) NULL;
END
GO

-- ===== Stock — carga rapida via link publico (mobile-first) =====
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Stock_Operadores')
BEGIN
    CREATE TABLE Stock_Operadores (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Nombre NVARCHAR(120) NOT NULL,
        IsActive BIT NOT NULL DEFAULT 1,
        Orden INT NOT NULL DEFAULT 0,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
    );
END
GO
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Stock_Movimientos')
BEGIN
    CREATE TABLE Stock_Movimientos (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        ProductoId INT NOT NULL,
        OperadorId INT NULL,
        OperadorNombreSnap NVARCHAR(120) NULL,
        DepositoId INT NULL,
        DepositoNombreSnap NVARCHAR(120) NULL,
        TipoMov NVARCHAR(10) NOT NULL,
        Cantidad INT NOT NULL,
        StockAntes INT NOT NULL,
        StockDespues INT NOT NULL,
        Comentario NVARCHAR(500) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_StockMov_Producto FOREIGN KEY (ProductoId) REFERENCES Cafe_Productos(Id),
        CONSTRAINT FK_StockMov_Operador FOREIGN KEY (OperadorId) REFERENCES Stock_Operadores(Id)
    );
    CREATE INDEX IX_StockMov_Created ON Stock_Movimientos(CreatedAt DESC);
    CREATE INDEX IX_StockMov_Operador ON Stock_Movimientos(OperadorId, CreatedAt DESC);
END
GO
IF NOT EXISTS (SELECT * FROM AppSettings WHERE [Key]='stock.public_token')
BEGIN
    INSERT INTO AppSettings ([Key], [Value]) VALUES ('stock.public_token', LOWER(REPLACE(NEWID(), '-', '')));
END
GO

-- HorasExtras_Registros: horario de entrada/salida opcional (pedido del usuario 2026-05-15).
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='HoraEntrada' AND Object_ID=OBJECT_ID('HorasExtras_Registros'))
BEGIN
    ALTER TABLE HorasExtras_Registros ADD HoraEntrada TIME NULL;
END
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='HoraSalida' AND Object_ID=OBJECT_ID('HorasExtras_Registros'))
BEGIN
    ALTER TABLE HorasExtras_Registros ADD HoraSalida TIME NULL;
END
GO

-- HorasExtras_Empleados: ultimos 3 del DNI (clave corta para link publico).
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='DniUltimos3' AND Object_ID=OBJECT_ID('HorasExtras_Empleados'))
BEGIN
    ALTER TABLE HorasExtras_Empleados ADD DniUltimos3 NVARCHAR(3) NULL;
END
GO

-- 2026-06-03: HorasExtras_Empleados — ciclo de liquidacion + flag de mostrar extras al empleado.
-- MostrarExtrasAlEmpleado: bool, default 0. Si es 1, en el celular del empleado se muestran las extras al lado.
-- CicloDiaInicio / CicloDiaFin: dias del mes (1-31). NULL = mes calendario (1 al fin del mes).
-- Ej: Alexis tiene 16/15 -> ciclo del 16 de cada mes al 15 del siguiente.
-- Si el dia configurado no existe en un mes (ej. 31 en febrero), se usa el ultimo dia del mes.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='MostrarExtrasAlEmpleado' AND Object_ID=OBJECT_ID('HorasExtras_Empleados'))
BEGIN
    ALTER TABLE HorasExtras_Empleados ADD MostrarExtrasAlEmpleado BIT NOT NULL CONSTRAINT DF_HorasExtras_Empleados_MostrarExtras DEFAULT 0;
END
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='CicloDiaInicio' AND Object_ID=OBJECT_ID('HorasExtras_Empleados'))
BEGIN
    ALTER TABLE HorasExtras_Empleados ADD CicloDiaInicio INT NULL;
END
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='CicloDiaFin' AND Object_ID=OBJECT_ID('HorasExtras_Empleados'))
BEGIN
    ALTER TABLE HorasExtras_Empleados ADD CicloDiaFin INT NULL;
END
GO

-- 2026-06-03 v2: flags granulares de visibilidad en el celular del empleado.
-- MostrarCuadroCiclo: muestra el cuadro grande con label del ciclo + total. Default 0.
-- MostrarHorasTrabajadasDia: muestra "11,5 h" azul a la derecha de cada dia en Ultimos 7 dias. Default 0.
-- (El flag MostrarExtrasAlEmpleado ya existe y controla las extras verdes/rojas al lado del dia)
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='MostrarCuadroCiclo' AND Object_ID=OBJECT_ID('HorasExtras_Empleados'))
BEGIN
    ALTER TABLE HorasExtras_Empleados ADD MostrarCuadroCiclo BIT NOT NULL CONSTRAINT DF_HorasExtras_Empleados_MostrarCuadro DEFAULT 0;
END
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='MostrarHorasTrabajadasDia' AND Object_ID=OBJECT_ID('HorasExtras_Empleados'))
BEGIN
    ALTER TABLE HorasExtras_Empleados ADD MostrarHorasTrabajadasDia BIT NOT NULL CONSTRAINT DF_HorasExtras_Empleados_MostrarHTrabDia DEFAULT 0;
END
GO

-- 2026-06-03: tabla de movimientos del extracto descartados por cliente puntual.
-- Cuando el usuario marca "este movimiento no es de Bree", se inserta una fila aca.
-- El endpoint AsociadosSinCobrar/{clienteId} filtra esos movimientos.
-- Es reversible: borrar la fila restaura el movimiento.
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_ExtractoMov_DescartadoPorCliente')
BEGIN
    CREATE TABLE Cafe_ExtractoMov_DescartadoPorCliente (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        MovimientoId INT NOT NULL,
        ClienteId INT NOT NULL,
        DescartadoAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        DescartadoPor NVARCHAR(120) NULL,
        CONSTRAINT FK_ExtractoMovDescartadoCliente_Mov FOREIGN KEY (MovimientoId) REFERENCES Cafe_ExtractoMovimientos(Id) ON DELETE CASCADE,
        CONSTRAINT FK_ExtractoMovDescartadoCliente_Cli FOREIGN KEY (ClienteId) REFERENCES Cafe_Clientes(Id) ON DELETE CASCADE
    );
    CREATE UNIQUE INDEX UX_ExtractoMovDescartadoCliente ON Cafe_ExtractoMov_DescartadoPorCliente(MovimientoId, ClienteId);
END
GO

-- 2026-06-03: Cafe_Ventas — flag para marcar que se edito un comprobante despues de armado.
-- Sirve para mostrar chip "PEDIDO MODIFICADO" en /cafe/preparacion al re-subir un comprobante
-- que ya habia sido marcado como LISTO/EN_CAMINO/ENTREGADO.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='ModificadoDespuesDeArmar' AND Object_ID=OBJECT_ID('Cafe_Ventas'))
BEGIN
    ALTER TABLE Cafe_Ventas ADD ModificadoDespuesDeArmar BIT NOT NULL CONSTRAINT DF_Cafe_Ventas_ModifDespArmar DEFAULT 0;
END
GO

-- Cafe_Ventas: nota tipo post-it pegada por el admin a cada venta (interna).
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='PinNota' AND Object_ID=OBJECT_ID('Cafe_Ventas'))
BEGIN
    ALTER TABLE Cafe_Ventas ADD PinNota NVARCHAR(1000) NULL;
END
GO

-- Cafe_Ventas: token aleatorio para link publico /comprobante/{token}. Permite que el
-- operador comparta el comprobante por WhatsApp/Email sin attachments — el cliente
-- abre el link y ve el comprobante online + boton para descargar PDF.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='PublicToken' AND Object_ID=OBJECT_ID('Cafe_Ventas'))
BEGIN
    ALTER TABLE Cafe_Ventas ADD PublicToken NVARCHAR(64) NULL;
END
GO
-- SET QUOTED_IDENTIFIER ON es requisito para crear indices FILTRADOS (WHERE...).
-- Sin esto, SQL Server tira Msg 1934. Idempotente: el SET es solo para esta batch.
SET QUOTED_IDENTIFIER ON
GO
IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name='IX_CafeVentas_PublicToken' AND object_id=OBJECT_ID('Cafe_Ventas'))
BEGIN
    CREATE UNIQUE NONCLUSTERED INDEX IX_CafeVentas_PublicToken
        ON Cafe_Ventas(PublicToken)
        WHERE PublicToken IS NOT NULL;
END
GO

-- Cafe_Ventas: quien entrega la venta (Gabriel, Nacho, Maxi, Alexis, Miguel, Rodrigo,
-- o 'Logistica tercerizada'). Opcional — null si no se asigna. Pedido del usuario 2026-05-20.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='EntregaPor' AND Object_ID=OBJECT_ID('Cafe_Ventas'))
BEGIN
    ALTER TABLE Cafe_Ventas ADD EntregaPor NVARCHAR(100) NULL;
END
GO

-- ===== Preventas / notas de pedido (vendedor en la calle) =====
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_PreventaVendedores')
BEGIN
    CREATE TABLE Cafe_PreventaVendedores (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Nombre NVARCHAR(120) NOT NULL,
        Token NVARCHAR(64) NOT NULL,
        IsActive BIT NOT NULL DEFAULT 1,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NULL
    );
    CREATE UNIQUE INDEX UX_CafePreventaVendedores_Token ON Cafe_PreventaVendedores(Token);
END
GO
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_Preventas')
BEGIN
    CREATE TABLE Cafe_Preventas (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Numero NVARCHAR(30) NOT NULL,
        Fecha DATE NOT NULL,
        VendedorId INT NULL,
        VendedorNombreSnap NVARCHAR(120) NULL,
        ClienteId INT NULL,
        ClienteNombreLibre NVARCHAR(200) NULL,
        ClienteTelefono NVARCHAR(60) NULL,
        Notas NVARCHAR(1000) NULL,
        FotoPath NVARCHAR(300) NULL,
        Estado NVARCHAR(20) NOT NULL DEFAULT 'pendiente',
        VentaIdFinal INT NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT FK_CafePreventas_Vendedor FOREIGN KEY (VendedorId) REFERENCES Cafe_PreventaVendedores(Id),
        CONSTRAINT FK_CafePreventas_Cliente FOREIGN KEY (ClienteId) REFERENCES Cafe_Clientes(Id),
        CONSTRAINT FK_CafePreventas_VentaFinal FOREIGN KEY (VentaIdFinal) REFERENCES Cafe_Ventas(Id)
    );
    CREATE INDEX IX_CafePreventas_Estado ON Cafe_Preventas(Estado, CreatedAt DESC);
    CREATE INDEX IX_CafePreventas_Vendedor ON Cafe_Preventas(VendedorId, CreatedAt DESC);
END
GO
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_PreventaItems')
BEGIN
    CREATE TABLE Cafe_PreventaItems (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        PreventaId INT NOT NULL,
        ProductoId INT NULL,
        ProductoNombreSnap NVARCHAR(200) NULL,
        DescripcionLibre NVARCHAR(300) NULL,
        Cantidad DECIMAL(18,3) NOT NULL DEFAULT 1,
        PrecioSugerido DECIMAL(18,2) NULL,
        Observaciones NVARCHAR(300) NULL,
        Orden INT NOT NULL DEFAULT 0,
        CONSTRAINT FK_CafePreventaItems_Preventa FOREIGN KEY (PreventaId) REFERENCES Cafe_Preventas(Id) ON DELETE CASCADE,
        CONSTRAINT FK_CafePreventaItems_Producto FOREIGN KEY (ProductoId) REFERENCES Cafe_Productos(Id)
    );
END
GO

-- ─── Modulo Preparacion de Pedidos (2026-05-19) ───
-- Columna EstadoPreparacion en Cafe_Ventas: null = no esta en el flujo de preparacion.
-- Valores: PARA_PREPARAR, EN_PREPARACION, LISTO, EN_CAMINO, ENTREGADO.
-- El usuario decide cuando una venta entra al flujo apretando "📦 A preparacion".
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='EstadoPreparacion' AND Object_ID=OBJECT_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD EstadoPreparacion NVARCHAR(20) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='PreparacionUpdatedAt' AND Object_ID=OBJECT_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD PreparacionUpdatedAt DATETIME2 NULL;
GO
-- Columna PreparacionOcultoAt: si !=null, la venta queda OCULTA del tablero de Preparacion
-- aunque tenga PDF en Drive. Se setea desde el boton X o el boton "Limpiar tablero".
-- La venta y el PDF siguen intactos — solo deja de mostrarse en /cafe/preparacion.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='PreparacionOcultoAt' AND Object_ID=OBJECT_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD PreparacionOcultoAt DATETIME2 NULL;
GO
-- 2026-05-28: Flag por cliente para mostrar boton "mini impresora" en cards del tablero
-- de Preparacion. Pensado para clientes mayoristas que necesitan imprimir ticket rapido.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='TieneMiniImpresora' AND Object_ID=OBJECT_ID('Cafe_Clientes'))
    ALTER TABLE Cafe_Clientes ADD TieneMiniImpresora BIT NOT NULL CONSTRAINT DF_CafeClientes_TieneMiniImpresora DEFAULT 0;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='SolicitarFirmaEntrega' AND Object_ID=OBJECT_ID('Cafe_Clientes'))
    ALTER TABLE Cafe_Clientes ADD SolicitarFirmaEntrega BIT NOT NULL CONSTRAINT DF_CafeClientes_SolicitarFirmaEntrega DEFAULT 0;
GO
-- 2026-05-28: Trackeo de impresiones desde el tablero de Preparacion. ImpresaAt = ultima
-- vez impresa. ImpresaCount = cuantas veces se imprimio. Permite chip "Impreso hace X" y reimprimir.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='ImpresaAt' AND Object_ID=OBJECT_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD ImpresaAt DATETIME2 NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='ImpresaCount' AND Object_ID=OBJECT_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD ImpresaCount INT NOT NULL CONSTRAINT DF_CafeVentas_ImpresaCount DEFAULT 0;
GO
IF NOT EXISTS (SELECT name FROM sys.indexes WHERE name='IX_CafeVentas_EstadoPreparacion' AND object_id=OBJECT_ID('Cafe_Ventas'))
    CREATE INDEX IX_CafeVentas_EstadoPreparacion ON Cafe_Ventas (EstadoPreparacion) WHERE EstadoPreparacion IS NOT NULL;
GO

-- Log de auditoria: quien y cuando cambio el estado de preparacion de cada venta.
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_VentaPreparacionLog')
BEGIN
    CREATE TABLE Cafe_VentaPreparacionLog (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        VentaId INT NOT NULL,
        EstadoAnterior NVARCHAR(20) NULL,
        EstadoNuevo NVARCHAR(20) NOT NULL,
        OperadorNombre NVARCHAR(120) NULL,
        Notas NVARCHAR(300) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_CafeVentaPreparacionLog_Venta FOREIGN KEY (VentaId) REFERENCES Cafe_Ventas(Id) ON DELETE CASCADE
    );
    CREATE INDEX IX_CafeVentaPreparacionLog_Venta ON Cafe_VentaPreparacionLog(VentaId, CreatedAt DESC);
END
GO

-- ─── Modulo Cheques Banco (2026-05-19) ───
-- Tabla que guarda los cheques tal cual los devuelve el banco al exportar el Excel.
-- IdBanco es el ID unico del cheque para el banco — clave para que el import sea
-- idempotente (sub-im el mismo archivo 10 veces, no duplica).
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_ChequesBanco')
BEGIN
    CREATE TABLE Cafe_ChequesBanco (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        IdBanco NVARCHAR(50) NOT NULL,
        Tipo NVARCHAR(20) NOT NULL,
        Numero NVARCHAR(50) NOT NULL,
        Cmc7 NVARCHAR(50) NULL,
        Clausula NVARCHAR(50) NULL,
        BancoEmisor NVARCHAR(200) NULL,
        FechaEmision DATE NULL,
        FechaPago DATE NULL,
        Importe DECIMAL(18,2) NOT NULL DEFAULT 0,
        Estado NVARCHAR(30) NOT NULL,
        Motivo NVARCHAR(500) NULL,
        CuentaLibradora NVARCHAR(50) NULL,
        CbuDeposito NVARCHAR(50) NULL,
        LibradorNombre NVARCHAR(200) NULL,
        LibradorCuit NVARCHAR(20) NULL,
        BeneficiarioActualNombre NVARCHAR(200) NULL,
        BeneficiarioActualCuit NVARCHAR(20) NULL,
        ContraparteNombre NVARCHAR(200) NULL,
        ContraparteCuit NVARCHAR(20) NULL,
        CantidadEndosos INT NOT NULL DEFAULT 0,
        CantidadCesiones INT NOT NULL DEFAULT 0,
        CantidadAvales INT NOT NULL DEFAULT 0,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NULL
    );
    CREATE UNIQUE INDEX UX_ChequesBanco_IdBanco ON Cafe_ChequesBanco(IdBanco);
    CREATE INDEX IX_ChequesBanco_Tipo_Estado ON Cafe_ChequesBanco(Tipo, Estado);
    CREATE INDEX IX_ChequesBanco_FechaPago ON Cafe_ChequesBanco(FechaPago);
END
GO

-- ─── Calendario Notas (2026-05-19) ───
-- Notas/eventos manuales que el usuario agrega al calendario del dashboard.
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_CalendarioNotas')
BEGIN
    CREATE TABLE Cafe_CalendarioNotas (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Fecha DATE NOT NULL,
        Titulo NVARCHAR(150) NOT NULL,
        Descripcion NVARCHAR(500) NULL,
        Importe DECIMAL(18,2) NULL,
        Color NVARCHAR(20) NULL,
        CreadoPor NVARCHAR(120) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
    );
    CREATE INDEX IX_CafeCalendarioNotas_Fecha ON Cafe_CalendarioNotas(Fecha);
END
GO

-- ─── Extracto bancario (2026-05-19) ───
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_ExtractoMovimientos')
BEGIN
    CREATE TABLE Cafe_ExtractoMovimientos (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Fecha DATE NOT NULL,
        Descripcion NVARCHAR(200) NULL,
        Origen NVARCHAR(50) NULL,
        Debitos DECIMAL(18,2) NOT NULL DEFAULT 0,
        Creditos DECIMAL(18,2) NOT NULL DEFAULT 0,
        Saldo DECIMAL(18,2) NOT NULL DEFAULT 0,
        GrupoConceptos NVARCHAR(100) NULL,
        Concepto NVARCHAR(100) NULL,
        NumeroTerminal NVARCHAR(50) NULL,
        ObservacionesCliente NVARCHAR(500) NULL,
        NumeroComprobante NVARCHAR(100) NULL,
        LeyendaAdicional1 NVARCHAR(200) NULL,
        LeyendaAdicional2 NVARCHAR(50) NULL,
        LeyendaAdicional3 NVARCHAR(50) NULL,
        LeyendaAdicional4 NVARCHAR(200) NULL,
        TipoMovimiento NVARCHAR(30) NULL,
        HashUnico NVARCHAR(80) NOT NULL,
        VentaIdAsociada INT NULL,
        AsociadoPor NVARCHAR(120) NULL,
        AsociadoAt DATETIME2 NULL,
        ArchivoOrigen NVARCHAR(200) NULL,
        ImportadoAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_Cafe_ExtractoMovimientos_Venta FOREIGN KEY (VentaIdAsociada) REFERENCES Cafe_Ventas(Id)
    );
    CREATE UNIQUE INDEX UX_ExtractoMovimientos_Hash ON Cafe_ExtractoMovimientos(HashUnico);
    CREATE INDEX IX_ExtractoMovimientos_Fecha ON Cafe_ExtractoMovimientos(Fecha DESC);
    CREATE INDEX IX_ExtractoMovimientos_Cuit ON Cafe_ExtractoMovimientos(LeyendaAdicional2);
END
GO

-- ─── Extracto: marca de cobranza consumida (2026-05-19) ───
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='CobranzaUsadaId' AND Object_ID=OBJECT_ID('Cafe_ExtractoMovimientos'))
    ALTER TABLE Cafe_ExtractoMovimientos ADD CobranzaUsadaId INT NULL;
GO

-- ─── Extracto: ignorar movimiento por carga manual (2026-08-10) ───
-- El usuario marca un movimiento como "ignorado" cuando lo va a resolver a mano
-- (ej: transferencia mal hecha). NO desaparece del historial: queda visible con el
-- cartelito "Ignorada por carga manual" + motivo. Reversible (deshacer).
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='IgnoradoAt' AND Object_ID=OBJECT_ID('Cafe_ExtractoMovimientos'))
    ALTER TABLE Cafe_ExtractoMovimientos ADD IgnoradoAt DATETIME2 NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='IgnoradoPor' AND Object_ID=OBJECT_ID('Cafe_ExtractoMovimientos'))
    ALTER TABLE Cafe_ExtractoMovimientos ADD IgnoradoPor NVARCHAR(120) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='IgnoradoMotivo' AND Object_ID=OBJECT_ID('Cafe_ExtractoMovimientos'))
    ALTER TABLE Cafe_ExtractoMovimientos ADD IgnoradoMotivo NVARCHAR(300) NULL;
GO

-- ─── Extracto: FK con ON DELETE SET NULL (2026-05-19) ───
-- Si se borra una venta, el movimiento del extracto queda sin asociacion (no se borra).
IF EXISTS (SELECT * FROM sys.foreign_keys WHERE name='FK_Cafe_ExtractoMovimientos_Venta' AND delete_referential_action_desc='NO_ACTION')
BEGIN
    ALTER TABLE Cafe_ExtractoMovimientos DROP CONSTRAINT FK_Cafe_ExtractoMovimientos_Venta;
    ALTER TABLE Cafe_ExtractoMovimientos ADD CONSTRAINT FK_Cafe_ExtractoMovimientos_Venta
        FOREIGN KEY (VentaIdAsociada) REFERENCES Cafe_Ventas(Id) ON DELETE SET NULL;
END
GO

-- ─── Modulo QR Repartidor (2026-05-19) ───
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_Repartidores')
BEGIN
    CREATE TABLE Cafe_Repartidores (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Nombre NVARCHAR(120) NOT NULL,
        DniUltimos3 NVARCHAR(3) NULL,
        IsActive BIT NOT NULL DEFAULT 1,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NULL
    );
END
GO
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_CobranzasPendientes')
BEGIN
    CREATE TABLE Cafe_CobranzasPendientes (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        VentaId INT NOT NULL,
        RepartidorId INT NOT NULL,
        Importe DECIMAL(18,2) NOT NULL DEFAULT 0,
        MarcadoEntregado BIT NOT NULL DEFAULT 0,
        Notas NVARCHAR(500) NULL,
        Estado NVARCHAR(20) NOT NULL DEFAULT 'PENDIENTE',
        CobranzaCreadaId INT NULL,
        RechazadaMotivo NVARCHAR(120) NULL,
        RevisadaPor NVARCHAR(120) NULL,
        RevisadaAt DATETIME2 NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_CobrPend_Venta FOREIGN KEY (VentaId) REFERENCES Cafe_Ventas(Id) ON DELETE CASCADE,
        CONSTRAINT FK_CobrPend_Repartidor FOREIGN KEY (RepartidorId) REFERENCES Cafe_Repartidores(Id)
    );
    CREATE INDEX IX_CobrPend_Estado ON Cafe_CobranzasPendientes(Estado, CreatedAt DESC);
END
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='EntregadoPorRepartidorId' AND Object_ID=OBJECT_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD EntregadoPorRepartidorId INT NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='EntregadoAt' AND Object_ID=OBJECT_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD EntregadoAt DATETIME2 NULL;
GO

-- ─── Precios futuros en Cafe_Productos (2026-05-20) ───
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='FechaAplicaPreciosFuturos' AND Object_ID=OBJECT_ID('Cafe_Productos'))
    ALTER TABLE Cafe_Productos ADD FechaAplicaPreciosFuturos DATE NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='PrecioPorKgFuturo' AND Object_ID=OBJECT_ID('Cafe_Productos'))
    ALTER TABLE Cafe_Productos ADD PrecioPorKgFuturo DECIMAL(18,2) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='PrecioBarFuturo' AND Object_ID=OBJECT_ID('Cafe_Productos'))
    ALTER TABLE Cafe_Productos ADD PrecioBarFuturo DECIMAL(18,2) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='PrecioOtroFuturo' AND Object_ID=OBJECT_ID('Cafe_Productos'))
    ALTER TABLE Cafe_Productos ADD PrecioOtroFuturo DECIMAL(18,2) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='PrecioBultoFuturo' AND Object_ID=OBJECT_ID('Cafe_Productos'))
    ALTER TABLE Cafe_Productos ADD PrecioBultoFuturo DECIMAL(18,2) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='PrecioBultoOtroFuturo' AND Object_ID=OBJECT_ID('Cafe_Productos'))
    ALTER TABLE Cafe_Productos ADD PrecioBultoOtroFuturo DECIMAL(18,2) NULL;
GO

-- 2026-05-20: costo de fraccionamiento futuro con fecha (ej: subir de $500 a $2000 el 01/06)
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='CostoFraccionamientoFuturo' AND Object_ID=OBJECT_ID('Cafe_Settings'))
    ALTER TABLE Cafe_Settings ADD CostoFraccionamientoFuturo DECIMAL(18,2) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='FechaAplicaFraccionamientoFuturo' AND Object_ID=OBJECT_ID('Cafe_Settings'))
    ALTER TABLE Cafe_Settings ADD FechaAplicaFraccionamientoFuturo DATE NULL;
GO

-- 2026-05-20: tabla FileMetadata para guardar color + emoji custom por carpeta/archivo
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='FileMetadata' AND xtype='U')
BEGIN
    CREATE TABLE FileMetadata (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Path NVARCHAR(800) NOT NULL UNIQUE,
        Color NVARCHAR(20) NULL,
        IconEmoji NVARCHAR(10) NULL,
        UpdatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
    );
    CREATE INDEX IX_FileMetadata_Path ON FileMetadata(Path);
END
GO

-- 2026-05-20 noche: imagen del header completo para PDF de listas de precios
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='ListaPreciosHeaderImageUrl' AND Object_ID=OBJECT_ID('Cafe_Settings'))
    ALTER TABLE Cafe_Settings ADD ListaPreciosHeaderImageUrl NVARCHAR(500) NULL;
GO

-- 2026-05-20 noche: integracion con Contabilium (API REST)
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='ContabiliumAccounts' AND xtype='U')
BEGIN
    CREATE TABLE ContabiliumAccounts (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Email NVARCHAR(200) NOT NULL,
        ApiKey NVARCHAR(200) NOT NULL,
        AccessToken NVARCHAR(MAX) NULL,
        AccessTokenExpiresAt DATETIME2 NULL,
        LastSyncAt DATETIME2 NULL,
        LastSyncError NVARCHAR(MAX) NULL,
        LastSyncCount INT NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NULL
    );
END
GO

-- 2026-05-21 madrugada: integracion MeLi/Contabilium - tablas de mapeo y snapshot
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='MeliItemComponentes' AND xtype='U')
BEGIN
    CREATE TABLE MeliItemComponentes (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        MeliItemId NVARCHAR(50) NOT NULL,
        CafeProductoId INT NOT NULL,
        Cantidad DECIMAL(18,4) NOT NULL DEFAULT 1,
        Formato NVARCHAR(20) NULL,
        Source NVARCHAR(40) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_MeliItemComponentes_CafeProducto FOREIGN KEY (CafeProductoId)
            REFERENCES Cafe_Productos(Id) ON DELETE CASCADE
    );
    CREATE INDEX IX_MeliItemComponentes_MeliItemId ON MeliItemComponentes(MeliItemId);
    CREATE INDEX IX_MeliItemComponentes_CafeProductoId ON MeliItemComponentes(CafeProductoId);
END
GO

IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='StockSnapshots' AND xtype='U')
BEGIN
    CREATE TABLE StockSnapshots (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Sku NVARCHAR(100) NOT NULL,
        Fecha DATETIME2 NOT NULL,
        StockContabilium DECIMAL(18,4) NOT NULL,
        Source NVARCHAR(40) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
    );
    CREATE INDEX IX_StockSnapshots_Sku ON StockSnapshots(Sku);
    CREATE INDEX IX_StockSnapshots_Fecha ON StockSnapshots(Fecha);
END
GO

-- 2026-05-21: ratio de precio MeLi sobre precio NETO+IVA (captura cuotas+envio+comision)
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='PriceRatioOverIva' AND Object_ID=OBJECT_ID('MeliItems'))
    ALTER TABLE MeliItems ADD PriceRatioOverIva DECIMAL(8,4) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='PriceRatioCapturedAt' AND Object_ID=OBJECT_ID('MeliItems'))
    ALTER TABLE MeliItems ADD PriceRatioCapturedAt DATETIME2 NULL;
GO

-- 2026-05-22: Clone Contabilium - extender Cafe_Productos con columnas para el clone
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='IsVisibleEnVentas' AND Object_ID=OBJECT_ID('Cafe_Productos'))
    ALTER TABLE Cafe_Productos ADD IsVisibleEnVentas BIT NOT NULL CONSTRAINT DF_CafeProductos_IsVisibleEnVentas DEFAULT 1;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='ImportSource' AND Object_ID=OBJECT_ID('Cafe_Productos'))
    ALTER TABLE Cafe_Productos ADD ImportSource NVARCHAR(80) NULL;
GO

-- 2026-05-22: Clone Contabilium - extender Cafe_Combos con columnas para el clone
-- Mantiene compatibilidad con el schema legacy (promos de cafe fraccionado).
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='Sku' AND Object_ID=OBJECT_ID('Cafe_Combos'))
    ALTER TABLE Cafe_Combos ADD Sku NVARCHAR(80) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='Marca' AND Object_ID=OBJECT_ID('Cafe_Combos'))
    ALTER TABLE Cafe_Combos ADD Marca NVARCHAR(80) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='Categoria' AND Object_ID=OBJECT_ID('Cafe_Combos'))
    ALTER TABLE Cafe_Combos ADD Categoria NVARCHAR(40) NOT NULL CONSTRAINT DF_CafeCombos_Categoria DEFAULT 'OTROS';
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='PrecioReferencia' AND Object_ID=OBJECT_ID('Cafe_Combos'))
    ALTER TABLE Cafe_Combos ADD PrecioReferencia DECIMAL(18,2) NOT NULL CONSTRAINT DF_CafeCombos_PrecioRef DEFAULT 0;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='ImportSource' AND Object_ID=OBJECT_ID('Cafe_Combos'))
    ALTER TABLE Cafe_Combos ADD ImportSource NVARCHAR(80) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='Notas' AND Object_ID=OBJECT_ID('Cafe_Combos'))
    ALTER TABLE Cafe_Combos ADD Notas NVARCHAR(MAX) NULL;
GO
-- Indice para buscar combos importados desde Contabilium por SKU (no UNIQUE porque pueden haber combos manuales sin SKU)
-- Nota: usa filtered index → requiere QUOTED_IDENTIFIER ON
SET QUOTED_IDENTIFIER ON;
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_CafeCombos_Sku')
    CREATE INDEX IX_CafeCombos_Sku ON Cafe_Combos(Sku) WHERE Sku IS NOT NULL;
GO

-- 2026-05-22: Clone Contabilium - variation_id en mappings y orders MeLi (bug variantes)
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='MeliVariationId' AND Object_ID=OBJECT_ID('MeliItemComponentes'))
    ALTER TABLE MeliItemComponentes ADD MeliVariationId NVARCHAR(40) NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_MeliItemComponentes_ItemVar')
    CREATE INDEX IX_MeliItemComponentes_ItemVar ON MeliItemComponentes(MeliItemId, MeliVariationId);
GO
-- MeliOrders ya tiene ItemId; agregamos VariationId para descontar la variante correcta
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='VariationId' AND Object_ID=OBJECT_ID('MeliOrders'))
    ALTER TABLE MeliOrders ADD VariationId NVARCHAR(40) NULL;
GO

-- 2026-05-22: Webhooks MeLi → sistema (event-driven, reemplaza polling como fuente principal)
-- Esta tabla loggea TODOS los webhooks que llegan a /api/meli/webhook (para debugging y auditoria).
SET QUOTED_IDENTIFIER ON;
GO
IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name='MeliWebhookLogs')
BEGIN
    CREATE TABLE MeliWebhookLogs (
        Id INT IDENTITY PRIMARY KEY,
        Topic NVARCHAR(40) NULL,
        Resource NVARCHAR(200) NULL,
        UserId BIGINT NULL,
        Attempts INT NULL,
        SentAt DATETIME2 NULL,
        ReceivedAt DATETIME2 NOT NULL CONSTRAINT DF_MeliWebhookLogs_ReceivedAt DEFAULT SYSUTCDATETIME(),
        ProcessedAt DATETIME2 NULL,
        ProcessedOk BIT NULL,
        ErrorMessage NVARCHAR(MAX) NULL,
        RawBody NVARCHAR(MAX) NULL
    );
    CREATE INDEX IX_MeliWebhookLogs_Topic ON MeliWebhookLogs(Topic);
    CREATE INDEX IX_MeliWebhookLogs_ReceivedAt ON MeliWebhookLogs(ReceivedAt DESC);
END
GO

-- 2026-05-22: Push event-driven sistema → MeLi (cuando cambia stock en sistema, pusheamos a MeLi)
-- Marca timestamp del ultimo push exitoso a MeLi para que el job de respaldo solo procese los pendientes.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='LastPushedToMeli' AND Object_ID=OBJECT_ID('Cafe_Productos'))
    ALTER TABLE Cafe_Productos ADD LastPushedToMeli DATETIME2 NULL;
GO
-- Marca cuando cambio el stock por ultima vez (lo setean los services que descuentan/devuelven stock).
-- Si StockChangedAt > LastPushedToMeli (o LastPushedToMeli IS NULL) → hay que pushear.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='StockChangedAt' AND Object_ID=OBJECT_ID('Cafe_Productos'))
    ALTER TABLE Cafe_Productos ADD StockChangedAt DATETIME2 NULL;
GO

-- 2026-05-30: Push event-driven de PRECIO (cuando cambia PrecioOtro o IvaPct, pusheamos a publicaciones "claimed").
-- "Claimed" = MeliItem_SyncConfig.SyncPrecio = true (lo setea el primer push manual).
-- Lo setea CafeProductosController al guardar. El MeliPriceAutoPushService lo usa para detectar pendientes.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='PriceChangedAt' AND Object_ID=OBJECT_ID('Cafe_Productos'))
    ALTER TABLE Cafe_Productos ADD PriceChangedAt DATETIME2 NULL;
GO

-- 2026-05-30: Modelo OEM-Multiplicador. Si OemId != null, el precio del producto =
-- OEM.PvpConIva × MultiplicadorOem (default 1). Permite que el OEM sea fuente de verdad
-- y propague precio a productos hijos. Si MultiplicadorOem es null, se asume 1.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='MultiplicadorOem' AND Object_ID=OBJECT_ID('Cafe_Productos'))
    ALTER TABLE Cafe_Productos ADD MultiplicadorOem DECIMAL(10,4) NULL;
GO

-- 2026-05-24: WhatsApp pedidos - multiples telefonos autorizados + auto-respuesta
IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name = 'WhatsAppPedidosTelefonos')
BEGIN
    CREATE TABLE [WhatsAppPedidosTelefonos] (
        [Id] INT IDENTITY(1,1) PRIMARY KEY,
        [Telefono] NVARCHAR(40) NOT NULL,
        [Etiqueta] NVARCHAR(80) NULL,
        [Activo] BIT NOT NULL DEFAULT 1,
        [LastMessageId] NVARCHAR(200) NULL,
        [CreatedAt] DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        [LastReadAt] DATETIME2 NULL
    );
    CREATE INDEX [IX_WhatsAppPedidosTelefonos_Telefono] ON [WhatsAppPedidosTelefonos]([Telefono]);
END
GO

-- Migracion soft: si habia un telefono legacy en AppSettings, lo movemos a la tabla
IF EXISTS (SELECT 1 FROM AppSettings WHERE [Key] = 'whatsapp.pedidos.vendedor_telefono')
BEGIN
    DECLARE @tel NVARCHAR(40), @cursor NVARCHAR(200);
    SELECT @tel = Value FROM AppSettings WHERE [Key] = 'whatsapp.pedidos.vendedor_telefono';
    SELECT @cursor = Value FROM AppSettings WHERE [Key] = 'whatsapp.pedidos.last_message_id';
    IF @tel IS NOT NULL AND LEN(@tel) > 0 AND NOT EXISTS (SELECT 1 FROM WhatsAppPedidosTelefonos WHERE Telefono = @tel)
        INSERT INTO WhatsAppPedidosTelefonos(Telefono, Etiqueta, Activo, LastMessageId) VALUES (@tel, 'Vendedor (legacy)', 1, @cursor);
END
GO

-- AppSetting: auto-respuesta activada por default
IF NOT EXISTS (SELECT 1 FROM AppSettings WHERE [Key] = 'whatsapp.pedidos.auto_responder_enabled')
    INSERT INTO AppSettings([Key], Value, UpdatedAt) VALUES ('whatsapp.pedidos.auto_responder_enabled', 'true', SYSUTCDATETIME());
GO

-- 2026-05-25: Auditoría de stock (conteo manual masivo desde Stock móvil)
IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name = 'Stock_Auditorias')
BEGIN
    CREATE TABLE [Stock_Auditorias] (
        [Id] INT IDENTITY(1,1) PRIMARY KEY,
        [IniciadaAt] DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        [IniciadaPorOperadorId] INT NULL,
        [IniciadaPorNombre] NVARCHAR(120) NULL,
        [CerradaAt] DATETIME2 NULL,
        [CerradaPorNombre] NVARCHAR(120) NULL,
        [Notas] NVARCHAR(500) NULL,
        CONSTRAINT FK_StockAuditorias_Operador FOREIGN KEY (IniciadaPorOperadorId) REFERENCES Stock_Operadores(Id)
    );
    CREATE INDEX IX_StockAuditorias_CerradaAt ON Stock_Auditorias(CerradaAt);
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name = 'AuditoriaId' AND Object_ID = OBJECT_ID('Stock_Movimientos'))
    ALTER TABLE Stock_Movimientos ADD AuditoriaId INT NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name = 'Reverted' AND Object_ID = OBJECT_ID('Stock_Movimientos'))
    ALTER TABLE Stock_Movimientos ADD Reverted BIT NOT NULL CONSTRAINT DF_StockMov_Reverted DEFAULT 0;
GO

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_StockMov_Auditoria')
    ALTER TABLE Stock_Movimientos WITH CHECK ADD CONSTRAINT FK_StockMov_Auditoria FOREIGN KEY (AuditoriaId) REFERENCES Stock_Auditorias(Id);
GO

-- 2026-05-25: Depósito Full + LogisticType en órdenes MeLi (para descontar bien Full vs propio)
-- Renombrar Depósito Principal → 9 de Abril (era nombre genérico).
-- Solo si NO existe ya un '9 de Abril' (evita chocar con el UNIQUE si quedó un 'Depósito Principal' duplicado).
IF NOT EXISTS (SELECT 1 FROM Cafe_Depositos WHERE Nombre = '9 de Abril')
    UPDATE Cafe_Depositos SET Nombre = '9 de Abril' WHERE Nombre = 'Depósito Principal';
-- Crear depósito virtual Full MeLi (solo-lectura; se sincroniza desde MeLi)
IF NOT EXISTS (SELECT 1 FROM Cafe_Depositos WHERE Nombre = 'Full MeLi')
    INSERT INTO Cafe_Depositos (Nombre, IsDefault, IsActive, Orden) VALUES ('Full MeLi', 0, 1, 99);
GO

IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='LogisticType' AND object_id=OBJECT_ID('MeliOrders'))
    ALTER TABLE MeliOrders ADD LogisticType NVARCHAR(40) NULL;
GO

-- 2026-05-25: Stock mínimo MeLi por producto (override del global reserva_interna)
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='StockMinimoMeLi' AND object_id=OBJECT_ID('Cafe_Productos'))
    ALTER TABLE Cafe_Productos ADD StockMinimoMeLi INT NULL;

-- 2026-09-02: "Stock ideal" = cuantas unidades queremos tener siempre de cada producto.
-- Se usa para armar pedidos al proveedor (pantalla /stock/ideal). Null = no se controla.
-- Ojo: es OTRO numero, distinto de StockMinimoMeLi (ese es la reserva que se le esconde a MeLi).
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='StockIdeal' AND object_id=OBJECT_ID('Cafe_Productos'))
    ALTER TABLE Cafe_Productos ADD StockIdeal INT NULL;

-- 2026-09-02: "Stock piso" = el punto de pedido. Mientras el stock este por encima, el producto
-- no aparece; cuando lo cruza para abajo, entra a faltantes y se pide hasta llegar al ideal.
-- Null = sin piso: dispara con el ideal, como venia funcionando.
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='StockPiso' AND object_id=OBJECT_ID('Cafe_Productos'))
    ALTER TABLE Cafe_Productos ADD StockPiso INT NULL;

-- 2026-09-07: costo del producto en DOLARES, solo como referencia.
-- El costo que usa TODO el sistema (margenes MeLi, valuacion de stock, listas de precios,
-- panorama) sigue siendo la columna Costo, en pesos. Estas tres columnas no participan de
-- ningun calculo: solo permiten mostrar a cuanto equivale hoy el costo en dolares y avisar
-- cuando el costo en pesos quedo viejo. Pasar el valor al costo es siempre manual.
-- CostoUsd           = lo que cotiza el proveedor en U$D. NULL = el producto se compra en pesos.
-- CostoUsdCotizacion = a cuanto estaba el dolar cuando se cargo/actualizo el costo.
-- CostoUsdFecha      = cuando se cargo por ultima vez (fecha argentina).
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='CostoUsd' AND object_id=OBJECT_ID('Cafe_Productos'))
    ALTER TABLE Cafe_Productos ADD CostoUsd DECIMAL(18,2) NULL;
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='CostoUsdCotizacion' AND object_id=OBJECT_ID('Cafe_Productos'))
    ALTER TABLE Cafe_Productos ADD CostoUsdCotizacion DECIMAL(18,2) NULL;
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='CostoUsdFecha' AND object_id=OBJECT_ID('Cafe_Productos'))
    ALTER TABLE Cafe_Productos ADD CostoUsdFecha DATE NULL;
GO

-- 2026-09-02: lista de "para pedir". Cuando un producto queda por debajo de su StockIdeal se
-- le anota un renglon aca y QUEDA hasta que alguien lo marque como pedido (no se borra solo
-- cuando vuelve a entrar stock: si no, entran 5 unidades sueltas y nadie se acuerda de pedirlo).
-- El indice filtrado (WHERE Estado='PENDIENTE') exige QUOTED_IDENTIFIER ON, si no falla con
-- "CREATE INDEX failed because the following SET options have incorrect settings".
SET QUOTED_IDENTIFIER ON;
GO

IF NOT EXISTS (SELECT 1 FROM sysobjects WHERE name='Cafe_StockFaltantes' AND xtype='U')
BEGIN
    CREATE TABLE Cafe_StockFaltantes (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        ProductoId INT NOT NULL,
        DetectadoAt DATETIME2 NOT NULL CONSTRAINT DF_CafeStockFaltantes_Detectado DEFAULT SYSUTCDATETIME(),
        StockAlDetectar DECIMAL(18,3) NOT NULL CONSTRAINT DF_CafeStockFaltantes_Stock DEFAULT 0,
        IdealAlDetectar INT NOT NULL CONSTRAINT DF_CafeStockFaltantes_Ideal DEFAULT 0,
        Estado NVARCHAR(20) NOT NULL CONSTRAINT DF_CafeStockFaltantes_Estado DEFAULT 'PENDIENTE',
        ResueltoAt DATETIME2 NULL,
        ResueltoPor NVARCHAR(120) NULL,
        CantidadPedida DECIMAL(18,3) NULL,
        CONSTRAINT FK_CafeStockFaltantes_Producto FOREIGN KEY (ProductoId)
            REFERENCES Cafe_Productos(Id) ON DELETE CASCADE
    );
    -- Un producto no puede estar anotado dos veces al mismo tiempo.
    CREATE UNIQUE INDEX UX_CafeStockFaltantes_ProductoPendiente
        ON Cafe_StockFaltantes(ProductoId) WHERE Estado = 'PENDIENTE';
    CREATE INDEX IX_CafeStockFaltantes_Estado ON Cafe_StockFaltantes(Estado, DetectadoAt DESC);
END
GO

-- 2026-05-28: Integración Google Drive — track de cuándo se subió el PDF
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='DriveFileId' AND Object_ID=OBJECT_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD DriveFileId NVARCHAR(100) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='DriveSubidoAt' AND Object_ID=OBJECT_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD DriveSubidoAt DATETIME2 NULL;
GO

-- 2026-05-28: Integrations.AppSecret necesita más espacio que 255 chars.
-- Google Drive Service Account JSON tiene ~2500 chars (private_key larga).
IF EXISTS (SELECT 1 FROM sys.columns WHERE name='AppSecret' AND object_id=OBJECT_ID('Integrations') AND max_length = 510 /*nvarchar(255)*/)
    ALTER TABLE Integrations ALTER COLUMN AppSecret NVARCHAR(MAX) NULL;
GO

-- 2026-05-28: Contador de subidas a Drive. UI usa esto para distinguir visualmente
-- venta nunca subida (icono gris) vs subida 1 vez (color normal) vs re-subida (badge naranja).
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='DriveSubidasCount' AND Object_ID=OBJECT_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD DriveSubidasCount INT NOT NULL CONSTRAINT DF_CafeVentas_DriveSubidasCount DEFAULT 0;
GO

-- 2026-05-28: Tabla MenuVisibility - controla qué items del sidebar ve cada rol no-admin.
-- El admin tiene UI para tildar/destildar items por rol (DEPOSITO, OFICINA) sin tocar codigo.
-- Pedido del usuario "ME GUSTARIA Q LOGUEADO CON ADMIN, ME DEJE TODOS LO VISIBLE,
-- ACTIVAR O NO EN CADA UNO DE LOS OTROS DOS USUARIOS".
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='MenuVisibility')
BEGIN
    CREATE TABLE MenuVisibility (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        RoleName NVARCHAR(50) NOT NULL,
        MenuKey NVARCHAR(200) NOT NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETUTCDATE(),
        CONSTRAINT UQ_MenuVisibility_RoleKey UNIQUE (RoleName, MenuKey)
    );
END;
GO
-- Pre-carga: el rol deposito y oficina arrancan con los items que tenian hardcoded
IF NOT EXISTS (SELECT 1 FROM MenuVisibility WHERE RoleName='deposito' AND MenuKey='cafe/productos') INSERT INTO MenuVisibility (RoleName, MenuKey) VALUES ('deposito', 'cafe/productos');
IF NOT EXISTS (SELECT 1 FROM MenuVisibility WHERE RoleName='deposito' AND MenuKey='cafe/stock-masivo') INSERT INTO MenuVisibility (RoleName, MenuKey) VALUES ('deposito', 'cafe/stock-masivo');
IF NOT EXISTS (SELECT 1 FROM MenuVisibility WHERE RoleName='deposito' AND MenuKey='cafe/preparacion') INSERT INTO MenuVisibility (RoleName, MenuKey) VALUES ('deposito', 'cafe/preparacion');
IF NOT EXISTS (SELECT 1 FROM MenuVisibility WHERE RoleName='oficina' AND MenuKey='cafe/productos') INSERT INTO MenuVisibility (RoleName, MenuKey) VALUES ('oficina', 'cafe/productos');
IF NOT EXISTS (SELECT 1 FROM MenuVisibility WHERE RoleName='oficina' AND MenuKey='cafe/stock-masivo') INSERT INTO MenuVisibility (RoleName, MenuKey) VALUES ('oficina', 'cafe/stock-masivo');
IF NOT EXISTS (SELECT 1 FROM MenuVisibility WHERE RoleName='oficina' AND MenuKey='cafe/preparacion') INSERT INTO MenuVisibility (RoleName, MenuKey) VALUES ('oficina', 'cafe/preparacion');
IF NOT EXISTS (SELECT 1 FROM MenuVisibility WHERE RoleName='oficina' AND MenuKey='cafe/tesoreria/cobranzas') INSERT INTO MenuVisibility (RoleName, MenuKey) VALUES ('oficina', 'cafe/tesoreria/cobranzas');
IF NOT EXISTS (SELECT 1 FROM MenuVisibility WHERE RoleName='oficina' AND MenuKey='mapeo') INSERT INTO MenuVisibility (RoleName, MenuKey) VALUES ('oficina', 'mapeo');
GO

-- 2026-05-29: Ajustes de precio por publicacion para el push a MeLi (Contabilium-style).
-- Cada fila de /publicaciones puede tener un ajuste cargado: % + $ + redondeo.
-- Antes vivian en localStorage del navegador, ahora se persisten en DB para que se
-- vean desde cualquier dispositivo y sobrevivan a limpiezas de cache.
-- Aplicacion: precio_final = precio_base * (1 + Pct/100) + Pesos -> redondear hacia arriba.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='AjustePctOverride' AND Object_ID=OBJECT_ID('MeliItems'))
    ALTER TABLE MeliItems ADD AjustePctOverride DECIMAL(18,4) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='AjustePesosOverride' AND Object_ID=OBJECT_ID('MeliItems'))
    ALTER TABLE MeliItems ADD AjustePesosOverride DECIMAL(18,2) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='AjusteRedondeoOverride' AND Object_ID=OBJECT_ID('MeliItems'))
    ALTER TABLE MeliItems ADD AjusteRedondeoOverride NVARCHAR(8) NULL;
GO

-- 2026-05-29 (continuación): Unificación de ajustes de precio MeLi.
-- MeliItem_SyncConfig pasa a ser la ÚNICA tabla de ajustes. Agregamos AjusteRedondeo
-- para que la pantalla "Sincro precio + stock" y la columna AJUSTE de /publicaciones
-- usen la misma fuente de verdad. Reemplaza las 3 columnas que se agregaron antes a
-- MeliItems (que serán eliminadas en el paso 5 del refactor).
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='AjusteRedondeo' AND Object_ID=OBJECT_ID('MeliItem_SyncConfig'))
    ALTER TABLE MeliItem_SyncConfig ADD AjusteRedondeo NVARCHAR(8) NULL;
GO

-- 2026-06-01: KitId en Cafe_VentaItems para vender productos compuestos (Kits)
-- como UNA línea de venta (sin expandir en componentes). Al guardar la venta, el
-- stock se descuenta de los componentes del Kit (Cafe_KitItems), no del Kit en sí.
-- Distinto del Combo (Cafe_Combos): el Combo se expande en N líneas; el Kit queda
-- como 1 sola línea con su nombre, pero descuenta componentes igual.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='KitId' AND Object_ID=OBJECT_ID('Cafe_VentaItems'))
BEGIN
    ALTER TABLE Cafe_VentaItems ADD KitId INT NULL;
END
GO
IF NOT EXISTS (SELECT * FROM sys.foreign_keys WHERE name='FK_CafeVentaItems_Kit')
   AND EXISTS (SELECT * FROM sysobjects WHERE name='Cafe_Kits' AND xtype='U')
    ALTER TABLE Cafe_VentaItems ADD CONSTRAINT FK_CafeVentaItems_Kit FOREIGN KEY (KitId) REFERENCES Cafe_Kits(Id);
GO
IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name='IX_CafeVentaItems_KitId' AND object_id=OBJECT_ID('Cafe_VentaItems'))
    CREATE INDEX IX_CafeVentaItems_KitId ON Cafe_VentaItems(KitId);
GO

-- 2026-06-01: marcar combos como "Producto Compuesto" (ej: C9172NEG = cesto = recipiente+tapa)
-- para que aparezcan también en la pestaña "Producto" del buscador de venta. Hace la venta
-- mucho más rápida porque no hay que cambiar de pestaña para los items individuales.
-- Pre-marcamos como compuestos los SKUs que NO contienen X[0-9]+ ni '+' ni '-'.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='EsCompuesto' AND Object_ID=OBJECT_ID('Cafe_Combos'))
BEGIN
    ALTER TABLE Cafe_Combos ADD EsCompuesto BIT NOT NULL CONSTRAINT DF_CafeCombos_EsCompuesto DEFAULT 0;
END
GO
-- Pre-marcar combos individuales (heuristica: no termina en X<numero> y no tiene + ni -)
UPDATE Cafe_Combos
   SET EsCompuesto = 1
 WHERE EsCompuesto = 0
   AND Sku IS NOT NULL
   AND Sku NOT LIKE '%X[0-9]%'
   AND Sku NOT LIKE '%+%'
   AND Sku NOT LIKE '%-%';
GO

-- 2026-06-03: piloto modo nuevo de fichada (WiFi + huella + GPS).
-- Toggle maestro queda dormido (false) hasta que el admin lo prenda desde la UI.
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='HorasExtras_ConfigFichada')
BEGIN
    CREATE TABLE HorasExtras_ConfigFichada (
        Id INT NOT NULL PRIMARY KEY,
        ActivarModoNuevo BIT NOT NULL DEFAULT 0,
        Wifi1Ip NVARCHAR(64) NULL,
        Wifi1Label NVARCHAR(80) NULL,
        Wifi2Ip NVARCHAR(64) NULL,
        Wifi2Label NVARCHAR(80) NULL,
        RequiereHuella BIT NOT NULL DEFAULT 0,
        LoguearGps BIT NOT NULL DEFAULT 0,
        BloquearPorGps BIT NOT NULL DEFAULT 0,
        NegocioLat DECIMAL(10,7) NULL,
        NegocioLon DECIMAL(10,7) NULL,
        RadioMetros INT NOT NULL DEFAULT 150,
        UpdatedAt DATETIME2 NULL,
        UpdatedBy NVARCHAR(120) NULL
    );
    -- Insertar la fila singleton (Id=1)
    INSERT INTO HorasExtras_ConfigFichada (Id, ActivarModoNuevo, RequiereHuella, LoguearGps) VALUES (1, 0, 0, 0);
END
GO

-- 2026-06-27: bloqueo por GPS (geocerca) — columnas nuevas para DBs ya existentes.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='BloquearPorGps' AND Object_ID=OBJECT_ID('HorasExtras_ConfigFichada'))
    ALTER TABLE HorasExtras_ConfigFichada ADD BloquearPorGps BIT NOT NULL CONSTRAINT DF_HE_ConfigFichada_BloquearGps DEFAULT 0;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='NegocioLat' AND Object_ID=OBJECT_ID('HorasExtras_ConfigFichada'))
    ALTER TABLE HorasExtras_ConfigFichada ADD NegocioLat DECIMAL(10,7) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='NegocioLon' AND Object_ID=OBJECT_ID('HorasExtras_ConfigFichada'))
    ALTER TABLE HorasExtras_ConfigFichada ADD NegocioLon DECIMAL(10,7) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='RadioMetros' AND Object_ID=OBJECT_ID('HorasExtras_ConfigFichada'))
    ALTER TABLE HorasExtras_ConfigFichada ADD RadioMetros INT NOT NULL CONSTRAINT DF_HE_ConfigFichada_RadioMetros DEFAULT 150;
GO

-- Credenciales WebAuthn por empleado (Fase 2 - huella). Tabla armada por adelantado.
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='HorasExtras_WebAuthnCredentials')
BEGIN
    CREATE TABLE HorasExtras_WebAuthnCredentials (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        EmpleadoId INT NOT NULL,
        CredentialId NVARCHAR(MAX) NOT NULL,
        PublicKey NVARCHAR(MAX) NOT NULL,
        UserHandle NVARCHAR(200) NOT NULL,
        AaGuid NVARCHAR(64) NULL,
        SignatureCounter BIGINT NOT NULL DEFAULT 0,
        DeviceName NVARCHAR(120) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        LastUsedAt DATETIME2 NULL,
        CONSTRAINT FK_WebAuthnCred_Empleado FOREIGN KEY (EmpleadoId) REFERENCES HorasExtras_Empleados(Id) ON DELETE CASCADE
    );
    CREATE INDEX IX_WebAuthnCred_EmpleadoId ON HorasExtras_WebAuthnCredentials(EmpleadoId);
END
GO

-- Metadata por evento de fichada (IP / GPS / huella verificada).
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='HorasExtras_FichadaMeta')
BEGIN
    CREATE TABLE HorasExtras_FichadaMeta (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        RegistroId INT NOT NULL,
        Tipo NVARCHAR(10) NOT NULL,
        Ip NVARCHAR(64) NULL,
        IpAutorizada BIT NOT NULL DEFAULT 0,
        Lat DECIMAL(10,7) NULL,
        Lon DECIMAL(10,7) NULL,
        GpsAccuracyMeters INT NULL,
        HuellaVerificada BIT NOT NULL DEFAULT 0,
        UsoFallbackPin BIT NOT NULL DEFAULT 0,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_FichadaMeta_Registro FOREIGN KEY (RegistroId) REFERENCES HorasExtras_Registros(Id) ON DELETE CASCADE
    );
    CREATE INDEX IX_FichadaMeta_Registro ON HorasExtras_FichadaMeta(RegistroId);
END
GO

-- 2026-06-03 v3: piloto modo nuevo fichada - flag por empleado para testear sin afectar a otros
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='ProbarModoNuevoFichada' AND Object_ID=OBJECT_ID('HorasExtras_Empleados'))
BEGIN
    ALTER TABLE HorasExtras_Empleados ADD ProbarModoNuevoFichada BIT NOT NULL CONSTRAINT DF_HorasExtras_Empleados_ProbarModoNuevo DEFAULT 0;
END
GO

-- 2026-06-03 v4: flag para mostrar/ocultar empleados en el kiosco /fichador
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='MostrarEnFichador' AND Object_ID=OBJECT_ID('HorasExtras_Empleados'))
BEGIN
    ALTER TABLE HorasExtras_Empleados ADD MostrarEnFichador BIT NOT NULL CONSTRAINT DF_HorasExtras_Empleados_MostrarFichador DEFAULT 1;
END
GO

-- 2026-06-27: piloto bloqueo por GPS - flag por empleado para testear con pocos sin afectar a todos
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='ProbarGpsFichada' AND Object_ID=OBJECT_ID('HorasExtras_Empleados'))
BEGIN
    ALTER TABLE HorasExtras_Empleados ADD ProbarGpsFichada BIT NOT NULL CONSTRAINT DF_HorasExtras_Empleados_ProbarGps DEFAULT 0;
END
GO

-- 2026-06-08: SoloInformativo faltaba en init.sql (estaba solo en el modelo C#). Para DBs nuevas.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='SoloInformativo' AND Object_ID=OBJECT_ID('HorasExtras_Empleados'))
BEGIN
    ALTER TABLE HorasExtras_Empleados ADD SoloInformativo BIT NOT NULL CONSTRAINT DF_HorasExtras_Empleados_SoloInformativo DEFAULT 0;
END
GO

-- 2026-06-27: KioscoPersonal - si true, el area personal del empleado funciona como kiosco completo
-- (puede fichar con huella desde su propio celu). Convive con el kiosco compartido /fichador.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='KioscoPersonal' AND Object_ID=OBJECT_ID('HorasExtras_Empleados'))
BEGIN
    ALTER TABLE HorasExtras_Empleados ADD KioscoPersonal BIT NOT NULL CONSTRAINT DF_HorasExtras_Empleados_KioscoPersonal DEFAULT 0;
END
GO

-- ─── 2026-06-05: Proyecto "Mis Pedidos" del repartidor ───
-- 1) PublicToken para el enlace fijo /mis-pedidos/{token}
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='PublicToken' AND Object_ID=OBJECT_ID('Cafe_Repartidores'))
BEGIN
    ALTER TABLE Cafe_Repartidores ADD PublicToken NVARCHAR(64) NULL;
    CREATE UNIQUE INDEX IX_Cafe_Repartidores_PublicToken ON Cafe_Repartidores(PublicToken) WHERE PublicToken IS NOT NULL;
END
GO

-- 2) Sesiones del repartidor en el celu (token para escanear sin re-tipear PIN)
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_RepartidorSesiones')
BEGIN
    CREATE TABLE Cafe_RepartidorSesiones (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        RepartidorId INT NOT NULL,
        SessionToken NVARCHAR(80) NOT NULL,
        DeviceInfo NVARCHAR(200) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        ExpiresAt DATETIME2 NOT NULL,
        LastUsedAt DATETIME2 NULL,
        Revoked BIT NOT NULL DEFAULT 0,
        CONSTRAINT FK_RepartidorSesion_Repartidor FOREIGN KEY (RepartidorId) REFERENCES Cafe_Repartidores(Id)
    );
    CREATE UNIQUE INDEX IX_Cafe_RepartidorSesiones_Token ON Cafe_RepartidorSesiones(SessionToken);
    CREATE INDEX IX_Cafe_RepartidorSesiones_RepartidorId ON Cafe_RepartidorSesiones(RepartidorId);
END
GO

-- 3) Log de escaneos de QR (auditoria + ficha de venta muestra quien escaneo)
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_QrEscaneos')
BEGIN
    CREATE TABLE Cafe_QrEscaneos (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        VentaId INT NOT NULL,
        RepartidorId INT NOT NULL,
        Accion NVARCHAR(20) NOT NULL DEFAULT N'cargado',
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        Ip NVARCHAR(64) NULL,
        CONSTRAINT FK_QrEscaneo_Repartidor FOREIGN KEY (RepartidorId) REFERENCES Cafe_Repartidores(Id)
    );
    CREATE INDEX IX_Cafe_QrEscaneos_VentaId ON Cafe_QrEscaneos(VentaId);
    CREATE INDEX IX_Cafe_QrEscaneos_RepartidorId_CreatedAt ON Cafe_QrEscaneos(RepartidorId, CreatedAt DESC);
END
GO

-- 4) Generar PublicToken para repartidores existentes (32 chars random hex)
UPDATE Cafe_Repartidores
SET PublicToken = LOWER(REPLACE(CONVERT(NVARCHAR(36), NEWID()), '-', ''))
WHERE PublicToken IS NULL;
GO

-- 2026-08-12: rechazos de envíos hechos por el repartidor desde el celu (con motivo obligatorio).
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_RepartidorRechazos')
BEGIN
    CREATE TABLE Cafe_RepartidorRechazos (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        RepartidorId INT NOT NULL,
        Origen NVARCHAR(20) NOT NULL,
        ReferenciaId INT NOT NULL,
        Motivo NVARCHAR(500) NOT NULL,
        Descripcion NVARCHAR(300) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_RepartidorRechazo_Repartidor FOREIGN KEY (RepartidorId) REFERENCES Cafe_Repartidores(Id)
    );
    CREATE INDEX IX_Cafe_RepartidorRechazos_Rep_Origen ON Cafe_RepartidorRechazos(RepartidorId, Origen, ReferenciaId);
END
GO

-- ─── 2026-06-05: Catálogo de Servicios + Transporte ───
-- 1) Tabla Cafe_Servicios (catálogo de servicios cobrables: envío, mano de obra, etc)
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_Servicios')
BEGIN
    CREATE TABLE Cafe_Servicios (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Nombre NVARCHAR(120) NOT NULL,
        Descripcion NVARCHAR(400) NULL,
        Precio DECIMAL(14,2) NOT NULL DEFAULT 0,
        IvaPct DECIMAL(5,2) NOT NULL DEFAULT 21,
        IsActive BIT NOT NULL DEFAULT 1,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NULL
    );
    CREATE INDEX IX_Cafe_Servicios_IsActive_Nombre ON Cafe_Servicios(IsActive, Nombre);
END
GO

-- 2) ServicioId en Cafe_VentaItems (FK opcional, análogo a KitId)
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='ServicioId' AND Object_ID=OBJECT_ID('Cafe_VentaItems'))
BEGIN
    ALTER TABLE Cafe_VentaItems ADD ServicioId INT NULL
        CONSTRAINT FK_Cafe_VentaItems_Servicio FOREIGN KEY (ServicioId) REFERENCES Cafe_Servicios(Id);
    CREATE INDEX IX_Cafe_VentaItems_ServicioId ON Cafe_VentaItems(ServicioId) WHERE ServicioId IS NOT NULL;
END
GO

-- 3) Transporte: PorTransporte + TransporteEmpresa + TransporteDestino en Cafe_Ventas
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='PorTransporte' AND Object_ID=OBJECT_ID('Cafe_Ventas'))
BEGIN
    ALTER TABLE Cafe_Ventas ADD PorTransporte BIT NOT NULL CONSTRAINT DF_Cafe_Ventas_PorTransporte DEFAULT 0;
END
GO

IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='TransporteEmpresa' AND Object_ID=OBJECT_ID('Cafe_Ventas'))
BEGIN
    ALTER TABLE Cafe_Ventas ADD TransporteEmpresa NVARCHAR(120) NULL;
END
GO

IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='TransporteDestino' AND Object_ID=OBJECT_ID('Cafe_Ventas'))
BEGIN
    ALTER TABLE Cafe_Ventas ADD TransporteDestino NVARCHAR(200) NULL;
END
GO

-- ─── 2026-06-05: Operador que cargó la venta (para iniciales OS/GE/GA en listado) ───
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='CreadoPorOperador' AND Object_ID=OBJECT_ID('Cafe_Ventas'))
BEGIN
    ALTER TABLE Cafe_Ventas ADD CreadoPorOperador NVARCHAR(20) NULL;
END
GO

-- ─── 2026-06-06: ClienteId nullable en Cafe_Cobranzas (cobrar ventas ocasionales) ───
IF EXISTS (SELECT * FROM sys.columns WHERE Name='ClienteId' AND Object_ID=OBJECT_ID('Cafe_Cobranzas')
           AND is_nullable = 0)
BEGIN
    -- Drop FK temporalmente para poder alterar
    DECLARE @fkName NVARCHAR(200) = (SELECT name FROM sys.foreign_keys
        WHERE parent_object_id = OBJECT_ID('Cafe_Cobranzas')
        AND name LIKE '%ClienteId%');
    IF @fkName IS NOT NULL
        EXEC('ALTER TABLE Cafe_Cobranzas DROP CONSTRAINT ' + @fkName);
    ALTER TABLE Cafe_Cobranzas ALTER COLUMN ClienteId INT NULL;
    ALTER TABLE Cafe_Cobranzas ADD CONSTRAINT FK_Cafe_Cobranzas_Cliente
        FOREIGN KEY (ClienteId) REFERENCES Cafe_Clientes(Id);
END
GO

-- ─── 2026-06-08: ComboOrigenId en Cafe_VentaItems ───
-- Marca qué combo originó cada item cuando se agrega un combo en una venta.
-- Permite que en el PDF/factura los items que vinieron del mismo combo se muestren
-- agrupados como UNA sola línea con el nombre del combo (el cliente no ve el desglose).
-- En la pantalla de carga y en /cafe/preparacion siguen viéndose desglosados.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='ComboOrigenId' AND Object_ID=OBJECT_ID('Cafe_VentaItems'))
BEGIN
    ALTER TABLE Cafe_VentaItems ADD ComboOrigenId INT NULL
        CONSTRAINT FK_Cafe_VentaItems_ComboOrigen FOREIGN KEY (ComboOrigenId) REFERENCES Cafe_Combos(Id);
    CREATE INDEX IX_Cafe_VentaItems_ComboOrigenId ON Cafe_VentaItems(ComboOrigenId) WHERE ComboOrigenId IS NOT NULL;
END
GO

-- ─── 2026-06-08: Cafe_ClienteProductoDescartado ───
-- Cuando el operador aprieta "×" en un producto de "Más comprados" para un cliente,
-- queda registrado acá. Mientras el descarte exista (y la última compra del producto
-- haya sido ANTES del descarte), el producto NO aparece en sugerencias.
-- Si el cliente vuelve a comprar el producto después del descarte → automáticamente
-- vuelve a aparecer (se ignora el registro porque LastPurchase > DescartadoAt).
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Cafe_ClienteProductoDescartado' AND xtype='U')
BEGIN
    CREATE TABLE Cafe_ClienteProductoDescartado (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        ClienteId INT NOT NULL CONSTRAINT FK_CafeClienteProductoDescartado_Cliente FOREIGN KEY (ClienteId) REFERENCES Cafe_Clientes(Id),
        ProductoId INT NOT NULL CONSTRAINT FK_CafeClienteProductoDescartado_Producto FOREIGN KEY (ProductoId) REFERENCES Cafe_Productos(Id),
        DescartadoAt DATETIME NOT NULL DEFAULT GETUTCDATE(),
        DescartadoPor NVARCHAR(50) NULL
    );
    CREATE UNIQUE INDEX UX_CafeClienteProductoDescartado_ClienteProducto
        ON Cafe_ClienteProductoDescartado (ClienteId, ProductoId);
    CREATE INDEX IX_CafeClienteProductoDescartado_Cliente
        ON Cafe_ClienteProductoDescartado (ClienteId);
END
GO

-- ═══════════════════════════════════════════════════════════════════════════
-- Listas de Precios Personalizadas (Fase 1: 2026-06-09)
-- El usuario arma listas con selección manual de productos/combos/packs
-- organizadas en secciones con título. Cada lista guardada se "refresca" sola
-- cuando cambian los precios de los productos (no congela snapshot).
-- ═══════════════════════════════════════════════════════════════════════════

IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Cafe_ListasPreciosCustom' AND xtype='U')
BEGIN
    CREATE TABLE Cafe_ListasPreciosCustom (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Nombre NVARCHAR(200) NOT NULL,
        ClienteId INT NULL CONSTRAINT FK_CafeListasPreciosCustom_Cliente FOREIGN KEY (ClienteId) REFERENCES Cafe_Clientes(Id),
        TipoCliente NVARCHAR(20) NULL, -- 'BAR' / 'OTRO' override manual (sino toma del cliente)
        Observaciones NVARCHAR(1000) NULL,
        NumeroLista NVARCHAR(50) NULL,
        IsActive BIT NOT NULL DEFAULT 1,
        CreatedAt DATETIME NOT NULL DEFAULT GETUTCDATE(),
        UpdatedAt DATETIME NOT NULL DEFAULT GETUTCDATE()
    );
    CREATE INDEX IX_CafeListasPreciosCustom_Nombre ON Cafe_ListasPreciosCustom (Nombre);
    CREATE INDEX IX_CafeListasPreciosCustom_Cliente ON Cafe_ListasPreciosCustom (ClienteId);
END
GO

IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Cafe_ListasPreciosCustomSeccion' AND xtype='U')
BEGIN
    CREATE TABLE Cafe_ListasPreciosCustomSeccion (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        ListaId INT NOT NULL CONSTRAINT FK_CafeListasPreciosCustomSeccion_Lista FOREIGN KEY (ListaId) REFERENCES Cafe_ListasPreciosCustom(Id) ON DELETE CASCADE,
        Titulo NVARCHAR(200) NOT NULL,
        Orden INT NOT NULL DEFAULT 0,
        CreatedAt DATETIME NOT NULL DEFAULT GETUTCDATE()
    );
    CREATE INDEX IX_CafeListasPreciosCustomSeccion_Lista ON Cafe_ListasPreciosCustomSeccion (ListaId, Orden);
END
GO

IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Cafe_ListasPreciosCustomItem' AND xtype='U')
BEGIN
    CREATE TABLE Cafe_ListasPreciosCustomItem (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        SeccionId INT NOT NULL CONSTRAINT FK_CafeListasPreciosCustomItem_Seccion FOREIGN KEY (SeccionId) REFERENCES Cafe_ListasPreciosCustomSeccion(Id) ON DELETE CASCADE,
        TipoItem NVARCHAR(20) NOT NULL, -- 'PRODUCTO' / 'COMBO' / 'PACK'
        RefId INT NOT NULL, -- Id de CafeProducto / CafeCombo / CafeProductoPack
        Orden INT NOT NULL DEFAULT 0,
        Notas NVARCHAR(500) NULL,
        CreatedAt DATETIME NOT NULL DEFAULT GETUTCDATE()
    );
    CREATE INDEX IX_CafeListasPreciosCustomItem_Seccion ON Cafe_ListasPreciosCustomItem (SeccionId, Orden);
    CREATE INDEX IX_CafeListasPreciosCustomItem_Ref ON Cafe_ListasPreciosCustomItem (TipoItem, RefId);
END
GO

-- 2026-06-16: Fase 2 — flag NOVEDAD por item de la lista (chip rojo "NOVEDAD" en el PDF tipo TAKE AWAY)
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='EsNovedad' AND object_id=OBJECT_ID('Cafe_ListasPreciosCustomItem'))
    ALTER TABLE Cafe_ListasPreciosCustomItem ADD EsNovedad BIT NOT NULL CONSTRAINT DF_CafeListasPreciosCustomItem_EsNovedad DEFAULT 0;
GO

-- 2026-06-16: Fase 3 — fondo (SVG/PNG) opcional para el PDF estilo TAKE AWAY
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='BackgroundUrl' AND object_id=OBJECT_ID('Cafe_ListasPreciosCustom'))
    ALTER TABLE Cafe_ListasPreciosCustom ADD BackgroundUrl NVARCHAR(500) NULL;
GO

-- 2026-06-17: color del cuadradito "LISTA / nro" en el PDF + flag mostrar marca por lista
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='BadgeColor' AND object_id=OBJECT_ID('Cafe_ListasPreciosCustom'))
    ALTER TABLE Cafe_ListasPreciosCustom ADD BadgeColor NVARCHAR(20) NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='MostrarMarca' AND object_id=OBJECT_ID('Cafe_ListasPreciosCustom'))
    ALTER TABLE Cafe_ListasPreciosCustom ADD MostrarMarca BIT NOT NULL CONSTRAINT DF_CafeListasPreciosCustom_MostrarMarca DEFAULT 1;
GO

-- 2026-06-10: Flag "este producto NO tiene precio diferenciado para BAR" —
-- cuando es true, el motor de precios usa PrecioOtro a TODOS los clientes
-- (BAR y OTRO). Util para productos cuyo OEM define un unico precio sin
-- distincion de tipo de cliente (linea blanca, rodados, etc).
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='SinPrecioBar' AND object_id=OBJECT_ID('Cafe_Productos'))
    ALTER TABLE Cafe_Productos ADD SinPrecioBar BIT NOT NULL CONSTRAINT DF_CafeProductos_SinPrecioBar DEFAULT 0;
GO

-- 2026-07-07: formato que sale por defecto al cargar el producto en una venta.
-- null/'UNIT' = Suelto; 'PACK_{N}' = un pack prearmado; 'BULTO'; o CAFE '1KG'/'MEDIO'/'CUARTO'.
-- Pedido de Osmar: ej. los vasos casi siempre se venden por pack de 100, no por unidad.
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='FormatoPorDefecto' AND object_id=OBJECT_ID('Cafe_Productos'))
    ALTER TABLE Cafe_Productos ADD FormatoPorDefecto NVARCHAR(20) NULL;
GO

-- 2026-06-10: URL web del producto Colombraro (de la lista oficial)
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='UrlWeb' AND object_id=OBJECT_ID('Cafe_Oems'))
    ALTER TABLE Cafe_Oems ADD UrlWeb NVARCHAR(500) NULL;
GO

-- 2026-06-11: campos de scraping de la pagina del proveedor (imagen + descripcion + ficha tecnica)
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='ImagenUrl' AND object_id=OBJECT_ID('Cafe_Oems'))
    ALTER TABLE Cafe_Oems ADD ImagenUrl NVARCHAR(500) NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='DescripcionWeb' AND object_id=OBJECT_ID('Cafe_Oems'))
    ALTER TABLE Cafe_Oems ADD DescripcionWeb NVARCHAR(2000) NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='EspecificacionesJson' AND object_id=OBJECT_ID('Cafe_Oems'))
    ALTER TABLE Cafe_Oems ADD EspecificacionesJson NVARCHAR(2000) NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='ScrapedAt' AND object_id=OBJECT_ID('Cafe_Oems'))
    ALTER TABLE Cafe_Oems ADD ScrapedAt DATETIME2 NULL;
GO

-- 2026-06-11: Manejo de "precio independiente" por MLA (estrategia familias con cuotas distintas)
-- Cuando PrecioIndependiente=1, el push usa Factor x PrecioOtro en vez de la formula AjustePct/AjusteFijo.
-- Ver MeliItemSyncConfig.cs para la documentacion completa.
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='PrecioIndependiente' AND object_id=OBJECT_ID('MeliItem_SyncConfig'))
    ALTER TABLE MeliItem_SyncConfig ADD PrecioIndependiente BIT NOT NULL CONSTRAINT DF_MeliItemSC_PrecioIndep DEFAULT 0;
GO
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='PrecioFactor' AND object_id=OBJECT_ID('MeliItem_SyncConfig'))
    ALTER TABLE MeliItem_SyncConfig ADD PrecioFactor DECIMAL(10,4) NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='PrecioBaseRef' AND object_id=OBJECT_ID('MeliItem_SyncConfig'))
    ALTER TABLE MeliItem_SyncConfig ADD PrecioBaseRef DECIMAL(18,2) NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='ListingType' AND object_id=OBJECT_ID('MeliItem_SyncConfig'))
    ALTER TABLE MeliItem_SyncConfig ADD ListingType NVARCHAR(40) NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='InstallmentConfig' AND object_id=OBJECT_ID('MeliItem_SyncConfig'))
    ALTER TABLE MeliItem_SyncConfig ADD InstallmentConfig NVARCHAR(80) NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='FreeShipping' AND object_id=OBJECT_ID('MeliItem_SyncConfig'))
    ALTER TABLE MeliItem_SyncConfig ADD FreeShipping BIT NULL;
GO

-- 2026-07-02: objetivo de ganancia. Se graba al pushear precio (individual o masivo)
-- con modo "%". Sirve para chequear despues si el precio publicado sigue dando esa
-- ganancia, o si comisiones/envio la corrieron mas de +-2 puntos.
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='GananciaObjetivoPct' AND object_id=OBJECT_ID('MeliItem_SyncConfig'))
    ALTER TABLE MeliItem_SyncConfig ADD GananciaObjetivoPct DECIMAL(6,2) NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='GananciaObjetivoAt' AND object_id=OBJECT_ID('MeliItem_SyncConfig'))
    ALTER TABLE MeliItem_SyncConfig ADD GananciaObjetivoAt DATETIME2 NULL;
GO

-- 2026-06-16: contacto + datos bancarios en ArcaEmisores (van en franja gris y pie de los PDFs de factura).
-- Telefono/Telefono2 = WhatsApp con logo. Email = centro. Web/Web2 = pie del PDF.
-- BancoNombre/BancoCbu/BancoAlias = franja de transferencia (SOLO en facturas con CAE).
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='Telefono' AND object_id=OBJECT_ID('ArcaEmisores'))
    ALTER TABLE ArcaEmisores ADD Telefono NVARCHAR(50) NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='Telefono2' AND object_id=OBJECT_ID('ArcaEmisores'))
    ALTER TABLE ArcaEmisores ADD Telefono2 NVARCHAR(50) NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='Email' AND object_id=OBJECT_ID('ArcaEmisores'))
    ALTER TABLE ArcaEmisores ADD Email NVARCHAR(200) NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='Web' AND object_id=OBJECT_ID('ArcaEmisores'))
    ALTER TABLE ArcaEmisores ADD Web NVARCHAR(200) NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='Web2' AND object_id=OBJECT_ID('ArcaEmisores'))
    ALTER TABLE ArcaEmisores ADD Web2 NVARCHAR(200) NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='BancoNombre' AND object_id=OBJECT_ID('ArcaEmisores'))
    ALTER TABLE ArcaEmisores ADD BancoNombre NVARCHAR(100) NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='BancoCbu' AND object_id=OBJECT_ID('ArcaEmisores'))
    ALTER TABLE ArcaEmisores ADD BancoCbu NVARCHAR(40) NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='BancoAlias' AND object_id=OBJECT_ID('ArcaEmisores'))
    ALTER TABLE ArcaEmisores ADD BancoAlias NVARCHAR(40) NULL;
GO

-- 2026-06-16: telefono y web extra para Cafe_Settings (cotizaciones tipo X usan la misma franja).
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='NegocioTelefono2' AND object_id=OBJECT_ID('Cafe_Settings'))
    ALTER TABLE Cafe_Settings ADD NegocioTelefono2 NVARCHAR(50) NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='NegocioWeb2' AND object_id=OBJECT_ID('Cafe_Settings'))
    ALTER TABLE Cafe_Settings ADD NegocioWeb2 NVARCHAR(200) NULL;
GO

-- 2026-06-18: OEM en productos compuestos. Cuando el fabricante (Colombraro, etc.) vende el
-- producto armado con su propio codigo y precio mayorista, lo cargamos en el OEM del combo.
-- El sistema usa OEM.PvpConIva × MultiplicadorOem como precio del compuesto, ignorando la suma
-- de componentes. Solo aplica si EsCompuesto=true. Null = no usa OEM.
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='OemId' AND object_id=OBJECT_ID('Cafe_Combos'))
    ALTER TABLE Cafe_Combos ADD OemId INT NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='MultiplicadorOem' AND object_id=OBJECT_ID('Cafe_Combos'))
    ALTER TABLE Cafe_Combos ADD MultiplicadorOem DECIMAL(10,4) NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name='FK_CafeCombos_Oems')
    ALTER TABLE Cafe_Combos ADD CONSTRAINT FK_CafeCombos_Oems FOREIGN KEY (OemId) REFERENCES Cafe_Oems(Id);
GO

-- 2026-06-19: Marcas / Sitios. Permite gestionar varios dominios con su logo,
-- frase, contacto y colores. Las landings estáticas (frikaf, etc.) consultan
-- el endpoint público para obtener su data según el host.
IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name='Cafe_Marcas')
CREATE TABLE Cafe_Marcas (
    Id INT IDENTITY(1,1) PRIMARY KEY,
    Nombre NVARCHAR(120) NOT NULL,
    Slug NVARCHAR(60) NOT NULL UNIQUE,
    Dominios NVARCHAR(500) NULL,
    LogoUrl NVARCHAR(400) NULL,
    Eyebrow NVARCHAR(120) NULL,
    Frase NVARCHAR(200) NULL,
    WhatsApp NVARCHAR(40) NULL,
    WhatsApp2 NVARCHAR(40) NULL,
    Instagram NVARCHAR(200) NULL,
    Facebook NVARCHAR(200) NULL,
    ColorPrimario NVARCHAR(20) NULL,
    ColorAcento NVARCHAR(20) NULL,
    IsActive BIT NOT NULL DEFAULT 1,
    CreatedAt DATETIME2 NOT NULL DEFAULT GETUTCDATE(),
    UpdatedAt DATETIME2 NULL
);
GO

-- 2026-08-04: estado + responsable por conversación de WhatsApp/Instagram (pasar de uno a otro).
-- Una conversación = (Numero + LineaPhoneId). Solo hay fila si alguien le puso estado o la pasó.
IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name='WhatsApp_Conversaciones')
CREATE TABLE WhatsApp_Conversaciones (
    Id INT IDENTITY(1,1) PRIMARY KEY,
    Numero NVARCHAR(30) NOT NULL,
    LineaPhoneId NVARCHAR(30) NULL,
    Estado NVARCHAR(20) NOT NULL DEFAULT 'nueva',   -- nueva | en_curso | esperando | finalizada
    AsignadoOperador NVARCHAR(40) NULL,             -- OSMAR/GERMAN/GABRIEL/DEPOSITO (firma del operador)
    AsignadoPor NVARCHAR(40) NULL,                  -- quién la pasó (aviso "te la pasó X")
    AsignadoNota NVARCHAR(300) NULL,
    AsignadoAt DATETIME2 NULL,
    AsignadoVisto BIT NOT NULL DEFAULT 0,           -- el que la recibió ya la abrió
    UpdatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
);
GO
IF EXISTS (SELECT 1 FROM sys.tables WHERE name='WhatsApp_Conversaciones')
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='UX_WaConv_NumeroLinea')
    CREATE UNIQUE INDEX UX_WaConv_NumeroLinea ON WhatsApp_Conversaciones (Numero, LineaPhoneId);
GO
-- 2026-08-09: archivar chat. Saca la charla del listado hasta que el cliente vuelva a escribir
-- (si entra un mensaje entrante más nuevo que ArchivadoAt, reaparece sola) o hasta que la busquen.
IF EXISTS (SELECT 1 FROM sys.tables WHERE name='WhatsApp_Conversaciones')
   AND NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='ArchivadoAt' AND Object_ID=Object_ID('WhatsApp_Conversaciones'))
    ALTER TABLE WhatsApp_Conversaciones ADD ArchivadoAt DATETIME2 NULL;
GO

-- 2026-08-19: FIJAR chat (chinche 📌). Los fijados van arriba de todo en la lista, hasta 5 a la vez.
-- Es compartido para todo el equipo (igual que el estado y el archivado). Null = no fijado.
IF EXISTS (SELECT 1 FROM sys.tables WHERE name='WhatsApp_Conversaciones')
   AND NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='FijadoAt' AND Object_ID=Object_ID('WhatsApp_Conversaciones'))
    ALTER TABLE WhatsApp_Conversaciones ADD FijadoAt DATETIME2 NULL;
GO

-- 2026-08-19: mensaje ANULADO. Un mensaje enviado no se puede borrar del celular del cliente,
-- asi que al mandar la correccion marcamos el equivocado: de NUESTRO lado se ve tachado y en gris.
IF EXISTS (SELECT 1 FROM sys.tables WHERE name='WhatsApp_TwilioMensajes')
   AND NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='AnuladoAt' AND Object_ID=Object_ID('WhatsApp_TwilioMensajes'))
    ALTER TABLE WhatsApp_TwilioMensajes ADD AnuladoAt DATETIME2 NULL, AnuladoPor NVARCHAR(60) NULL;
GO

-- 2026-08-19: sonido de aviso PROPIO de esta charla. Le gana al de la linea, para que un cliente
-- importante suene distinto al resto. Null = usa el de la linea (y si la linea no tiene, la campanita).
-- Guarda la misma clave que la linea: chime/msn/coin/powerup/laser/levelup o 'subido:{id}'.
IF EXISTS (SELECT 1 FROM sys.tables WHERE name='WhatsApp_Conversaciones')
   AND NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='Sonido' AND Object_ID=Object_ID('WhatsApp_Conversaciones'))
    ALTER TABLE WhatsApp_Conversaciones ADD Sonido NVARCHAR(30) NULL;
GO

-- 2026-06-20: WhatsApp - Sectores + Operarios. Permite derivar conversaciones del chat
-- entrante a un sector (Cafe, Ventas, Alquileres, etc) y opcionalmente a un operario
-- especifico. Cada usuario del sistema puede pertenecer a varios sectores.
IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name='WhatsApp_Sectores')
CREATE TABLE WhatsApp_Sectores (
    Id INT IDENTITY(1,1) PRIMARY KEY,
    Nombre NVARCHAR(80) NOT NULL,
    Emoji NVARCHAR(10) NULL,
    Descripcion NVARCHAR(300) NULL,
    Orden INT NOT NULL DEFAULT 0,
    Activo BIT NOT NULL DEFAULT 1,
    CreatedAt DATETIME2 NOT NULL DEFAULT GETUTCDATE()
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name='WhatsApp_SectorOperarios')
CREATE TABLE WhatsApp_SectorOperarios (
    Id INT IDENTITY(1,1) PRIMARY KEY,
    SectorId INT NOT NULL,
    UsuarioId INT NOT NULL,
    CreatedAt DATETIME2 NOT NULL DEFAULT GETUTCDATE(),
    CONSTRAINT FK_WaSectorOp_Sector FOREIGN KEY (SectorId) REFERENCES WhatsApp_Sectores(Id) ON DELETE CASCADE,
    CONSTRAINT FK_WaSectorOp_Usuario FOREIGN KEY (UsuarioId) REFERENCES Users(Id) ON DELETE CASCADE,
    CONSTRAINT UQ_WaSectorOp UNIQUE (SectorId, UsuarioId)
);
GO

-- Seed inicial de sectores (solo si esta vacia)
IF NOT EXISTS (SELECT 1 FROM WhatsApp_Sectores)
BEGIN
    INSERT INTO WhatsApp_Sectores (Nombre, Emoji, Orden, Activo) VALUES
        (N'Cafe',       N'☕', 1, 1),
        (N'Ventas',     N'🛒', 2, 1),
        (N'Alquileres', N'🏠', 3, 1),
        (N'Deposito',   N'📦', 4, 1),
        (N'Oficina',    N'🏢', 5, 1),
        (N'Otros',      N'❓', 99, 1);
END
GO

-- 2026-08-02: WhatsApp - Llamadas de voz (Meta Business Calling API). PRIMER LADRILLO:
-- solo registramos cada evento de llamada que llega al webhook (value.calls[]). Todavia
-- NO se atiende audio en vivo. Ver Api/Models/WhatsAppLlamada.cs y el proyecto de voz.
IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name='WhatsApp_Llamadas')
CREATE TABLE WhatsApp_Llamadas (
    Id INT IDENTITY(1,1) PRIMARY KEY,
    CallId NVARCHAR(120) NULL,
    Numero NVARCHAR(30) NULL,
    LineaPhoneId NVARCHAR(40) NULL,
    LineaNumero NVARCHAR(30) NULL,
    Evento NVARCHAR(40) NULL,
    Direccion NVARCHAR(30) NULL,
    Estado NVARCHAR(60) NULL,
    DuracionSegundos INT NULL,
    TimestampEvento DATETIME2 NULL,
    RecibidoAt DATETIME2 NOT NULL DEFAULT GETUTCDATE(),
    RawJson NVARCHAR(MAX) NULL
);
GO

IF EXISTS (SELECT 1 FROM sys.tables WHERE name='WhatsApp_Llamadas')
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_WaLlamadas_CallId')
    CREATE INDEX IX_WaLlamadas_CallId ON WhatsApp_Llamadas(CallId);
GO

-- 2026-06-22: Modulo Pagos Movil. Bandeja de "precarga" de pagos hecha desde el celu
-- por Osmar/German/Gabriel mientras estan fuera de la oficina. Una vez precargado,
-- el pago queda en estado PENDIENTE hasta que alguien lo confirma desde la PC.
-- Al confirmar -> se crea el registro real en Nom_Pagos (empleados) o en
-- Cafe_PagosProveedor + Comprobantes + Medios (proveedores). NO duplicamos tablas.
IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name='PagosMovil_Pendientes')
CREATE TABLE PagosMovil_Pendientes (
    Id INT IDENTITY(1,1) PRIMARY KEY,
    Tipo NVARCHAR(20) NOT NULL,                -- 'empleado' | 'proveedor'

    -- Solo se llena si Tipo='empleado'
    EmpleadoId INT NULL,                       -- FK Nom_Empleados
    LiquidacionId INT NULL,                    -- FK opcional Nom_Liquidaciones (si hay una abierta del mes)

    -- Solo se llena si Tipo='proveedor'
    ProveedorId INT NULL,                      -- FK Cafe_Proveedores

    -- Comunes
    Concepto NVARCHAR(60) NOT NULL,            -- sueldo / adelanto / aguinaldo / bono / vacaciones / otro: xxx
    Monto DECIMAL(18,2) NOT NULL,
    MedioPago NVARCHAR(30) NOT NULL,           -- efectivo / transferencia / mp / cheque / etc
    Notas NVARCHAR(500) NULL,

    Estado NVARCHAR(20) NOT NULL DEFAULT N'PENDIENTE',  -- PENDIENTE / CONFIRMADO / RECHAZADO

    CreadoPorUsuarioId INT NOT NULL,           -- FK Users (quien lo precargo desde el movil)
    CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),

    ConfirmadoPorUsuarioId INT NULL,           -- FK Users
    ConfirmadoAt DATETIME2 NULL,
    MotivoRechazo NVARCHAR(300) NULL,

    -- Apuntan al pago real ya creado (cuando se confirma)
    NomPagoId INT NULL,                        -- FK Nom_Pagos (si Tipo='empleado' confirmado)
    CafePagoProveedorId INT NULL,              -- FK Cafe_PagosProveedor (si Tipo='proveedor' confirmado)

    CONSTRAINT FK_PagosMovilPend_Empleado FOREIGN KEY (EmpleadoId) REFERENCES Nom_Empleados(Id),
    CONSTRAINT FK_PagosMovilPend_Liquidacion FOREIGN KEY (LiquidacionId) REFERENCES Nom_Liquidaciones(Id),
    CONSTRAINT FK_PagosMovilPend_Proveedor FOREIGN KEY (ProveedorId) REFERENCES Cafe_Proveedores(Id),
    CONSTRAINT FK_PagosMovilPend_Usuario FOREIGN KEY (CreadoPorUsuarioId) REFERENCES Users(Id),
    CONSTRAINT FK_PagosMovilPend_UsuarioConf FOREIGN KEY (ConfirmadoPorUsuarioId) REFERENCES Users(Id),
    CONSTRAINT FK_PagosMovilPend_NomPago FOREIGN KEY (NomPagoId) REFERENCES Nom_Pagos(Id),
    CONSTRAINT FK_PagosMovilPend_CafePagoProv FOREIGN KEY (CafePagoProveedorId) REFERENCES Cafe_PagosProveedor(Id)
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_PagosMovilPend_Estado')
CREATE INDEX IX_PagosMovilPend_Estado ON PagosMovil_Pendientes(Estado, CreatedAt DESC);
GO

-- Detalle de comprobantes (facturas) a pagar cuando Tipo='proveedor'.
-- Cuando se confirma, se replica como Cafe_PagosProveedorComprobantes.
IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name='PagosMovil_PendientesComprobantes')
CREATE TABLE PagosMovil_PendientesComprobantes (
    Id INT IDENTITY(1,1) PRIMARY KEY,
    PendienteId INT NOT NULL,
    CompraId INT NOT NULL,                     -- FK Cafe_Compras
    Importe DECIMAL(18,2) NOT NULL,
    CONSTRAINT FK_PagosMovilPendComp_Pend FOREIGN KEY (PendienteId) REFERENCES PagosMovil_Pendientes(Id) ON DELETE CASCADE,
    CONSTRAINT FK_PagosMovilPendComp_Compra FOREIGN KEY (CompraId) REFERENCES Cafe_Compras(Id)
);
GO

-- 2026-06-22: vinculo opcional entre el empleado de HorasExtras (la pantalla publica /he/{slug}/horario)
-- y el empleado de Nominas (Nom_Empleados). Permite que en el area personal del empleado
-- aparezca la pestaña "Mis cobros" con sus pagos confirmados de Nom_Pagos.
-- Si esta NULL, el empleado solo ve sus horas; si esta vinculado, ve tambien sus cobros.
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='NomEmpleadoId' AND Object_ID=Object_ID('HorasExtras_Empleados'))
BEGIN
    ALTER TABLE HorasExtras_Empleados ADD NomEmpleadoId INT NULL;
    ALTER TABLE HorasExtras_Empleados ADD CONSTRAINT FK_HeEmpleado_NomEmpleado FOREIGN KEY (NomEmpleadoId) REFERENCES Nom_Empleados(Id);
END
GO

-- 2026-07-31: flag por empleado — si TRUE, el area personal muestra la pestaña "Mi legajo"
-- (datos del empleado + recibos de sueldo descargables). El admin lo prende desde la ficha de Horario.
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='MostrarAreaPersonal' AND Object_ID=Object_ID('HorasExtras_Empleados'))
BEGIN
    ALTER TABLE HorasExtras_Empleados ADD MostrarAreaPersonal BIT NOT NULL CONSTRAINT DF_HorasExtras_Empleados_MostrarAreaPersonal DEFAULT 0;
END
GO

-- 2026-06-25: vinculo opcional entre Cafe_Repartidores y Nom_Empleados (paralelo al de HorasExtras).
-- Permite que el dashboard cruce rendiciones del repartidor con sueldo del mismo empleado en nominas.
-- NULL = no vinculado (solo aparece como repartidor). Vinculado = el dashboard sabe que es la misma persona.
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='NomEmpleadoId' AND Object_ID=Object_ID('Cafe_Repartidores'))
BEGIN
    ALTER TABLE Cafe_Repartidores ADD NomEmpleadoId INT NULL;
    ALTER TABLE Cafe_Repartidores ADD CONSTRAINT FK_CafeRepartidores_NomEmpleados FOREIGN KEY (NomEmpleadoId) REFERENCES Nom_Empleados(Id);
END
GO

-- 2026-06-23: Concepto AFIP en Cafe_Ventas. 1=Productos (default), 2=Servicios, 3=Productos y Servicios.
-- Cuando es 2 o 3, ARCA exige las fechas de prestacion (desde/hasta). Internamente FchVtoPago = ConceptoServHasta.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='Concepto' AND Object_ID=OBJECT_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD Concepto INT NOT NULL CONSTRAINT DF_CafeVentas_Concepto DEFAULT 1;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='ConceptoServDesde' AND Object_ID=OBJECT_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD ConceptoServDesde DATE NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='ConceptoServHasta' AND Object_ID=OBJECT_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD ConceptoServHasta DATE NULL;
GO
-- 2026-07-14: elección con/sin IVA para PRESUPUESTOS (PRO). true (1, default) = PDF con desglose de
-- IVA 21% estimado; false (0) = presupuesto con total SIN IVA (neto pelado). Solo afecta el PDF de PRO.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='MostrarIvaProforma' AND Object_ID=OBJECT_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD MostrarIvaProforma BIT NOT NULL CONSTRAINT DF_CafeVentas_MostrarIvaProforma DEFAULT 1;
GO
-- 2026-07-14: borradores de venta COMPARTIDOS (servidor, hasta 10). Reemplazan al borrador
-- que vivía en el localStorage del navegador. Visibles/retomables desde cualquier PC por todo el equipo.
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Cafe_VentaBorradores' AND xtype='U')
BEGIN
    CREATE TABLE Cafe_VentaBorradores (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        PayloadJson NVARCHAR(MAX) NOT NULL,
        ClienteNombre NVARCHAR(200) NULL,
        ItemsCount INT NOT NULL DEFAULT 0,
        Total DECIMAL(18,2) NOT NULL DEFAULT 0,
        CreadoPorOperador NVARCHAR(60) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        UpdatedAt DATETIME2 NOT NULL DEFAULT GETDATE()
    );
    CREATE INDEX IX_CafeVentaBorradores_UpdatedAt ON Cafe_VentaBorradores (UpdatedAt DESC);
END
GO

-- Altas de cliente cargadas por el propio cliente desde el enlace publico (sin login).
-- Quedan como 'pendiente' hasta que el operador las revisa y las da de alta de verdad.
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Cafe_ClienteAltas' AND xtype='U')
BEGIN
    CREATE TABLE Cafe_ClienteAltas (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        NombreFantasia NVARCHAR(200) NOT NULL,
        RazonSocial NVARCHAR(200) NULL,
        Cuit NVARCHAR(20) NULL,
        CondicionIva NVARCHAR(20) NULL,
        ContactoNombre NVARCHAR(150) NULL,
        Telefono NVARCHAR(50) NOT NULL,
        Email NVARCHAR(255) NULL,
        DireccionFiscal NVARCHAR(300) NULL,
        Direccion NVARCHAR(300) NULL,
        EntreCalles NVARCHAR(200) NULL,
        Localidad NVARCHAR(150) NULL,
        MapeoLink NVARCHAR(500) NULL,
        Comentarios NVARCHAR(1000) NULL,
        Estado NVARCHAR(20) NOT NULL DEFAULT 'pendiente',
        ClienteIdCreado INT NULL,
        MotivoRechazo NVARCHAR(300) NULL,
        ProcesadoPor NVARCHAR(100) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        ProcesadoAt DATETIME2 NULL
    );
    CREATE INDEX IX_CafeClienteAltas_Estado ON Cafe_ClienteAltas (Estado, CreatedAt DESC);
END
GO

-- ============================================================================
-- 2026-06-26: Modulo QR + Repartidor para ALQUILERES (calcado del de Ventas).
-- Reusa Cafe_Repartidores + Cafe_RepartidorSesiones (mismos repartidores, misma app).
-- A la reserva se le agrega: token publico para el QR, datos de entrega y de
-- retiro (quien/cuando/comentario) y el monto cobrado en mano por repartidores.
-- ============================================================================
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='PublicToken' AND Object_ID=OBJECT_ID('Alq_Reservas'))
    ALTER TABLE Alq_Reservas ADD PublicToken NVARCHAR(64) NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_AlqReservas_PublicToken' AND object_id=OBJECT_ID('Alq_Reservas'))
    CREATE UNIQUE INDEX IX_AlqReservas_PublicToken ON Alq_Reservas(PublicToken) WHERE PublicToken IS NOT NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='EntregadoPorRepartidorId' AND Object_ID=OBJECT_ID('Alq_Reservas'))
    ALTER TABLE Alq_Reservas ADD EntregadoPorRepartidorId INT NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='EntregadoAt' AND Object_ID=OBJECT_ID('Alq_Reservas'))
    ALTER TABLE Alq_Reservas ADD EntregadoAt DATETIME2 NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='ComentarioEntrega' AND Object_ID=OBJECT_ID('Alq_Reservas'))
    ALTER TABLE Alq_Reservas ADD ComentarioEntrega NVARCHAR(500) NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='RetiradoPorRepartidorId' AND Object_ID=OBJECT_ID('Alq_Reservas'))
    ALTER TABLE Alq_Reservas ADD RetiradoPorRepartidorId INT NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='RetiradoAt' AND Object_ID=OBJECT_ID('Alq_Reservas'))
    ALTER TABLE Alq_Reservas ADD RetiradoAt DATETIME2 NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='ComentarioRetiro' AND Object_ID=OBJECT_ID('Alq_Reservas'))
    ALTER TABLE Alq_Reservas ADD ComentarioRetiro NVARCHAR(500) NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='MontoCobrado' AND Object_ID=OBJECT_ID('Alq_Reservas'))
    ALTER TABLE Alq_Reservas ADD MontoCobrado DECIMAL(18,2) NOT NULL CONSTRAINT DF_AlqReservas_MontoCobrado DEFAULT 0;
GO

-- 2026-07-04: facturación electrónica AFIP de las reservas (mismo esquema que Cafe_Ventas).
-- Todas las columnas son opcionales/con default → una reserva sin facturar queda en "no_aplica".
IF COL_LENGTH('Alq_Reservas','TipoComprobante') IS NULL
    ALTER TABLE Alq_Reservas ADD TipoComprobante NVARCHAR(10) NOT NULL CONSTRAINT DF_AlqReservas_TipoComprobante DEFAULT 'X';
GO
IF COL_LENGTH('Alq_Reservas','CondicionIva') IS NULL
    ALTER TABLE Alq_Reservas ADD CondicionIva NVARCHAR(20) NOT NULL CONSTRAINT DF_AlqReservas_CondicionIva DEFAULT 'CF';
GO
IF COL_LENGTH('Alq_Reservas','Concepto') IS NULL
    ALTER TABLE Alq_Reservas ADD Concepto INT NOT NULL CONSTRAINT DF_AlqReservas_Concepto DEFAULT 2;
GO
IF COL_LENGTH('Alq_Reservas','ArcaEstado') IS NULL
    ALTER TABLE Alq_Reservas ADD ArcaEstado NVARCHAR(20) NOT NULL CONSTRAINT DF_AlqReservas_ArcaEstado DEFAULT 'no_aplica';
GO
IF COL_LENGTH('Alq_Reservas','ArcaCae') IS NULL ALTER TABLE Alq_Reservas ADD ArcaCae NVARCHAR(20) NULL;
GO
IF COL_LENGTH('Alq_Reservas','ArcaCaeVto') IS NULL ALTER TABLE Alq_Reservas ADD ArcaCaeVto DATETIME2 NULL;
GO
IF COL_LENGTH('Alq_Reservas','ArcaFecha') IS NULL ALTER TABLE Alq_Reservas ADD ArcaFecha DATETIME2 NULL;
GO
IF COL_LENGTH('Alq_Reservas','ArcaPtoVta') IS NULL ALTER TABLE Alq_Reservas ADD ArcaPtoVta INT NULL;
GO
IF COL_LENGTH('Alq_Reservas','ArcaWebserviceAccountId') IS NULL ALTER TABLE Alq_Reservas ADD ArcaWebserviceAccountId INT NULL;
GO
IF COL_LENGTH('Alq_Reservas','ArcaCbteNro') IS NULL ALTER TABLE Alq_Reservas ADD ArcaCbteNro INT NULL;
GO
IF COL_LENGTH('Alq_Reservas','ArcaCbteTipoNum') IS NULL ALTER TABLE Alq_Reservas ADD ArcaCbteTipoNum INT NULL;
GO
IF COL_LENGTH('Alq_Reservas','ArcaError') IS NULL ALTER TABLE Alq_Reservas ADD ArcaError NVARCHAR(1000) NULL;
GO
IF COL_LENGTH('Alq_Reservas','ArcaImpNeto') IS NULL ALTER TABLE Alq_Reservas ADD ArcaImpNeto DECIMAL(18,2) NULL;
GO
IF COL_LENGTH('Alq_Reservas','ArcaImpIVA') IS NULL ALTER TABLE Alq_Reservas ADD ArcaImpIVA DECIMAL(18,2) NULL;
GO
IF COL_LENGTH('Alq_Reservas','ArcaImpTotal') IS NULL ALTER TABLE Alq_Reservas ADD ArcaImpTotal DECIMAL(18,2) NULL;
GO
-- 2026-07-04: forma de pago de la reserva.
IF COL_LENGTH('Alq_Reservas','FormaPago') IS NULL ALTER TABLE Alq_Reservas ADD FormaPago NVARCHAR(30) NULL;
GO

-- Escaneos de QR de reservas por repartidor. Asignacion estilo ventas:
-- "el ultimo que escanea se lo queda" (dueño = repartidor del ultimo 'cargado').
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Alq_QrEscaneos' AND xtype='U')
BEGIN
    CREATE TABLE Alq_QrEscaneos (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        ReservaId INT NOT NULL,
        RepartidorId INT NOT NULL,
        Accion NVARCHAR(20) NOT NULL DEFAULT 'cargado',  -- cargado, entregado, retirado, cobrado
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        Ip NVARCHAR(64) NULL,
        CONSTRAINT FK_AlqQrEscaneo_Reserva FOREIGN KEY (ReservaId) REFERENCES Alq_Reservas(Id) ON DELETE CASCADE,
        CONSTRAINT FK_AlqQrEscaneo_Repartidor FOREIGN KEY (RepartidorId) REFERENCES Cafe_Repartidores(Id)
    );
    CREATE INDEX IX_AlqQrEscaneos_ReservaId ON Alq_QrEscaneos(ReservaId);
    CREATE INDEX IX_AlqQrEscaneos_RepartidorId_CreatedAt ON Alq_QrEscaneos(RepartidorId, CreatedAt DESC);
END
GO

-- 2026-06-29: día del evento (la fiesta), aparte de entrega/retiro. Opcional.
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='FechaEvento' AND Object_ID=OBJECT_ID('Alq_Reservas'))
    ALTER TABLE Alq_Reservas ADD FechaEvento DATE NULL;
GO

-- Cobranzas precargadas por el repartidor en alquileres (efectivo en mano).
-- PENDIENTE hasta que el admin apruebe -> suma a Alq_Reservas.MontoCobrado (baja el saldo).
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Alq_CobranzasPendientes' AND xtype='U')
BEGIN
    CREATE TABLE Alq_CobranzasPendientes (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        ReservaId INT NOT NULL,
        RepartidorId INT NOT NULL,
        Importe DECIMAL(18,2) NOT NULL DEFAULT 0,
        Tipo NVARCHAR(20) NOT NULL DEFAULT 'entrega',     -- entrega | retiro (momento del cobro)
        MarcadoEntregado BIT NOT NULL DEFAULT 0,
        MarcadoRetirado BIT NOT NULL DEFAULT 0,
        Notas NVARCHAR(500) NULL,
        Estado NVARCHAR(20) NOT NULL DEFAULT 'PENDIENTE',  -- PENDIENTE | APROBADA | RECHAZADA
        RechazadaMotivo NVARCHAR(120) NULL,
        RevisadaPor NVARCHAR(120) NULL,
        RevisadaAt DATETIME2 NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_AlqCobrPend_Reserva FOREIGN KEY (ReservaId) REFERENCES Alq_Reservas(Id) ON DELETE CASCADE,
        CONSTRAINT FK_AlqCobrPend_Repartidor FOREIGN KEY (RepartidorId) REFERENCES Cafe_Repartidores(Id)
    );
    CREATE INDEX IX_AlqCobrPend_Estado ON Alq_CobranzasPendientes(Estado, CreatedAt DESC);
END
GO

-- 2026-07-01: Clientes generales — teléfono 2 y entre calles (sirven para ventas y alquileres).
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='Telefono2' AND Object_ID=OBJECT_ID('Cafe_Clientes'))
    ALTER TABLE Cafe_Clientes ADD Telefono2 NVARCHAR(50) NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='EntreCalles' AND Object_ID=OBJECT_ID('Cafe_Clientes'))
    ALTER TABLE Cafe_Clientes ADD EntreCalles NVARCHAR(200) NULL;
GO

-- 2026-08-14: vínculo del cliente del sistema con un comprador de MercadoLibre (usuario de ML).
-- Se carga desde el buscador de la ficha del cliente para no darlo de alta dos veces.
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='MeliBuyerId' AND Object_ID=OBJECT_ID('Cafe_Clientes'))
    ALTER TABLE Cafe_Clientes ADD MeliBuyerId BIGINT NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='MeliNickname' AND Object_ID=OBJECT_ID('Cafe_Clientes'))
    ALTER TABLE Cafe_Clientes ADD MeliNickname NVARCHAR(255) NULL;
GO

-- 2026-07-02: Chat interno entre usuarios del sistema.
-- Un canal "Grupo general" (ParaUserId NULL) + mensajes privados uno-a-uno (ParaUserId = destinatario).
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Chat_Mensajes' AND xtype='U')
BEGIN
    CREATE TABLE Chat_Mensajes (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        DeUserId INT NOT NULL,                 -- quien lo envió
        DeNombre NVARCHAR(120) NULL,           -- nombre para mostrar (guardado al enviar)
        ParaUserId INT NULL,                   -- NULL = Grupo general; con valor = mensaje privado a ese usuario
        Cuerpo NVARCHAR(MAX) NOT NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
    );
    CREATE INDEX IX_ChatMensajes_Para ON Chat_Mensajes(ParaUserId, CreatedAt DESC);
    CREATE INDEX IX_ChatMensajes_De ON Chat_Mensajes(DeUserId, CreatedAt DESC);
END
GO

-- 2026-07-06: adjuntos del chat (foto/archivo/audio). Idempotente para DBs existentes.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id=OBJECT_ID('Chat_Mensajes') AND name='AdjuntoArchivo')
    ALTER TABLE Chat_Mensajes ADD AdjuntoArchivo NVARCHAR(255) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id=OBJECT_ID('Chat_Mensajes') AND name='AdjuntoNombre')
    ALTER TABLE Chat_Mensajes ADD AdjuntoNombre NVARCHAR(255) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id=OBJECT_ID('Chat_Mensajes') AND name='AdjuntoTipo')
    ALTER TABLE Chat_Mensajes ADD AdjuntoTipo NVARCHAR(20) NULL;
GO

-- Control de "hasta dónde leyó" cada usuario en cada conversación.
-- Conversacion = 'grupo'  ó  'u:{idDelOtroUsuario}'.
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Chat_Lecturas' AND xtype='U')
BEGIN
    CREATE TABLE Chat_Lecturas (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        UserId INT NOT NULL,
        Conversacion NVARCHAR(40) NOT NULL,
        LastReadAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        CONSTRAINT UQ_ChatLecturas UNIQUE (UserId, Conversacion)
    );
END
GO

-- 2026-07-02: Alquileres usa la base de clientes GENERAL (Cafe_Clientes), unificado con ventas.
-- Cambia el vínculo de Alq_Reservas.ClienteId (antes -> Alq_Clientes) a Cafe_Clientes.
-- (La migración de datos de clientes viejos de alquiler se corre aparte, una sola vez por entorno.)
IF EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_AlqReservas_Cliente')
    ALTER TABLE Alq_Reservas DROP CONSTRAINT FK_AlqReservas_Cliente;
GO
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_AlqReservas_CafeCliente')
   AND OBJECT_ID('Cafe_Clientes') IS NOT NULL
    ALTER TABLE Alq_Reservas ADD CONSTRAINT FK_AlqReservas_CafeCliente
        FOREIGN KEY (ClienteId) REFERENCES Cafe_Clientes(Id);
GO

-- 2026-07-02: Link de Google Maps del lugar del evento en cada reserva de alquiler.
-- Prioridad al mostrarlo al repartidor: el de la reserva; si no tiene, el del cliente (Cafe_Clientes.MapeoLink).
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='MapeoLink' AND Object_ID=OBJECT_ID('Alq_Reservas'))
    ALTER TABLE Alq_Reservas ADD MapeoLink NVARCHAR(500) NULL;
GO

-- 2026-07-02: Cafe_Ventas — link de Google Maps del domicilio de entrega (override por venta).
-- Prioridad al mostrarlo al repartidor: venta.MapeoLink -> cliente.MapeoLink -> búsqueda por dirección.
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='MapeoLink' AND Object_ID=OBJECT_ID('Cafe_Ventas'))
    ALTER TABLE Cafe_Ventas ADD MapeoLink NVARCHAR(500) NULL;
GO

-- 2026-07-06: Alq_ReservaItems — permitir items de "descripción libre" (texto sin equipo del catálogo).
-- EquipoId pasa a NULLable y se agrega Descripcion. El FK sigue existiendo (los NULL no lo violan).
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='Descripcion' AND Object_ID=OBJECT_ID('Alq_ReservaItems'))
    ALTER TABLE Alq_ReservaItems ADD Descripcion NVARCHAR(300) NULL;
GO
IF EXISTS (SELECT 1 FROM sys.columns WHERE Name='EquipoId' AND Object_ID=OBJECT_ID('Alq_ReservaItems') AND is_nullable=0)
    ALTER TABLE Alq_ReservaItems ALTER COLUMN EquipoId INT NULL;
GO

-- 2026-07-06: Alq_Reservas — factura resumida (un solo renglón con el resumen de equipos + total).
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='FacturaResumida' AND Object_ID=OBJECT_ID('Alq_Reservas'))
    ALTER TABLE Alq_Reservas ADD FacturaResumida BIT NOT NULL CONSTRAINT DF_AlqReservas_FacturaResumida DEFAULT 0;
GO
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='ResumenDescripcion' AND Object_ID=OBJECT_ID('Alq_Reservas'))
    ALTER TABLE Alq_Reservas ADD ResumenDescripcion NVARCHAR(500) NULL;
GO

-- 2026-08-05: Alq_Reservas — notas internas (uso interno, NO se imprimen). Separadas de Observaciones (Notas), que sí sale en el comprobante.
IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='NotasInternas' AND Object_ID=OBJECT_ID('Alq_Reservas'))
    ALTER TABLE Alq_Reservas ADD NotasInternas NVARCHAR(1000) NULL;
GO

-- 2026-07-08: avisos/novedades ocultados por cada usuario ("No volver a mostrar"), por cuenta.
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='User_NoticeDismissals' AND xtype='U')
BEGIN
    CREATE TABLE User_NoticeDismissals (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        UserId INT NOT NULL,
        NoticeKey NVARCHAR(80) NOT NULL,
        DismissedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        CONSTRAINT UQ_UserNoticeDismissals UNIQUE (UserId, NoticeKey)
    );
END
GO

-- 2026-07-10: Motor de alertas configurables ("Mis Alertas"). Cada fila es una regla que el
-- usuario arma solo (SI pasa esto -> avisame). Un robot las revisa y las "dispara".
IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name='Mis_Alertas')
CREATE TABLE Mis_Alertas (
    Id INT IDENTITY(1,1) PRIMARY KEY,
    UserId INT NOT NULL,
    Tipo NVARCHAR(30) NOT NULL,           -- SHELL_BAJO | BANCO_BAJO | CHEQUE_VENCE | FECHA_MES
    Umbral DECIMAL(18,2) NULL,            -- monto, cantidad de dias, o dia del mes segun Tipo
    Mensaje NVARCHAR(300) NOT NULL,
    CanalCampanita BIT NOT NULL DEFAULT 1,
    CanalWhatsApp BIT NOT NULL DEFAULT 0,
    CanalCorreo BIT NOT NULL DEFAULT 0,
    Activa BIT NOT NULL DEFAULT 1,
    EstaDisparada BIT NOT NULL DEFAULT 0,
    Vista BIT NOT NULL DEFAULT 0,
    DisparadaAt DATETIME2 NULL,
    UltimoDetalle NVARCHAR(300) NULL,
    CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    UpdatedAt DATETIME2 NULL
);
GO

-- 2026-07-10: Mis_Alertas ahora son COMPARTIDAS por rol. Alcance = CSV de roles que la ven.
IF COL_LENGTH('Mis_Alertas','Alcance') IS NULL
    ALTER TABLE Mis_Alertas ADD Alcance NVARCHAR(100) NOT NULL CONSTRAINT DF_MisAlertas_Alcance DEFAULT 'admin,oficina';
GO

-- 2026-07-10: Mis_Alertas — tipo EMAIL_REMITENTE guarda el remitente a vigilar en TextoParam.
IF COL_LENGTH('Mis_Alertas','TextoParam') IS NULL
    ALTER TABLE Mis_Alertas ADD TextoParam NVARCHAR(300) NULL;
GO

-- 2026-08-03: selector de LÍNEA de WhatsApp por aviso/alerta (desde cuál de las líneas con API
-- oficial de Meta sale). NULL = línea por defecto (META_WA_PHONE_ID). Aplica al canal 📱 WhatsApp.
IF COL_LENGTH('Mis_Alertas','LineaPhoneId') IS NULL
    ALTER TABLE Mis_Alertas ADD LineaPhoneId NVARCHAR(40) NULL;
GO
IF OBJECT_ID('dbo.Auto_Config') IS NOT NULL AND COL_LENGTH('Auto_Config','LineaPhoneId') IS NULL
    ALTER TABLE dbo.Auto_Config ADD LineaPhoneId NVARCHAR(40) NULL;
GO

-- 2026-08-03: Menú interno de empleados por WhatsApp. Cada empleado tiene SU palabra clave
-- (identidad) y qué opciones puede consultar. Auto_MenuEstado = memoria corta del bot.
IF OBJECT_ID('dbo.Auto_MenuEmpleado') IS NULL
CREATE TABLE dbo.Auto_MenuEmpleado (
    Id INT IDENTITY(1,1) PRIMARY KEY,
    Codigo NVARCHAR(30) NOT NULL,
    Nombre NVARCHAR(80) NOT NULL,
    OpStock BIT NOT NULL DEFAULT 1,
    OpPrecios BIT NOT NULL DEFAULT 1,
    OpPedidos BIT NOT NULL DEFAULT 1,
    OpSaldos BIT NOT NULL DEFAULT 1,
    OpFacturas BIT NOT NULL DEFAULT 1,
    SoloDesdeNumero NVARCHAR(40) NULL,
    Activo BIT NOT NULL DEFAULT 1,
    CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    UpdatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
);
GO
IF OBJECT_ID('dbo.Auto_MenuEstado') IS NULL
CREATE TABLE dbo.Auto_MenuEstado (
    Numero NVARCHAR(60) NOT NULL PRIMARY KEY,
    Codigo NVARCHAR(30) NOT NULL DEFAULT '',
    Esperando NVARCHAR(20) NOT NULL DEFAULT '',
    UltimoClienteId INT NULL,
    ExpiraAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    UpdatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
);
GO
IF OBJECT_ID('dbo.Auto_MenuEstado') IS NOT NULL AND COL_LENGTH('Auto_MenuEstado','UltimoClienteId') IS NULL
    ALTER TABLE dbo.Auto_MenuEstado ADD UltimoClienteId INT NULL;
GO

-- 2026-07-10: correos detectados por alertas EMAIL_REMITENTE (para la card "Correos importantes").
IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name='Mis_Alertas_Correos')
CREATE TABLE Mis_Alertas_Correos (
    Id INT IDENTITY(1,1) PRIMARY KEY,
    AlertaId INT NOT NULL,
    MessageId NVARCHAR(400) NOT NULL,
    Remitente NVARCHAR(300) NULL,
    RemitenteEmail NVARCHAR(300) NULL,
    Asunto NVARCHAR(500) NULL,
    Adelanto NVARCHAR(1000) NULL,
    FechaRecibido DATETIME2 NULL,
    TieneAdjuntos BIT NOT NULL DEFAULT 0,
    Adjuntos NVARCHAR(500) NULL,
    GmailLink NVARCHAR(800) NULL,
    DetectadoAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT FK_MisAlertasCorreos_Alerta FOREIGN KEY (AlertaId) REFERENCES Mis_Alertas(Id) ON DELETE CASCADE
);
GO

-- 2026-07-13: historial de avisos (bitácora). Cada fila = UNA notificación concreta que emitió el
-- robot (un correo nuevo, o una alerta disparada). Snapshot de Tipo/Mensaje/Alcance para que el
-- historial sobreviva aunque se borre la alerta (por eso AlertaId no tiene FK).
IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name='Mis_Alertas_Historial')
CREATE TABLE Mis_Alertas_Historial (
    Id INT IDENTITY(1,1) PRIMARY KEY,
    AlertaId INT NULL,
    Tipo NVARCHAR(30) NOT NULL,
    Mensaje NVARCHAR(300) NOT NULL,
    Detalle NVARCHAR(500) NULL,
    Alcance NVARCHAR(100) NOT NULL DEFAULT 'admin,oficina',
    RemitenteEmail NVARCHAR(300) NULL,
    GmailLink NVARCHAR(800) NULL,
    PorTelegram BIT NOT NULL DEFAULT 0,
    EnviadoTelegram BIT NOT NULL DEFAULT 0,
    CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
);
GO
IF EXISTS (SELECT 1 FROM sys.tables WHERE name='Mis_Alertas_Historial')
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_MisAlertasHistorial_CreatedAt')
    CREATE INDEX IX_MisAlertasHistorial_CreatedAt ON Mis_Alertas_Historial (CreatedAt DESC);
GO

-- 2026-07-16: publicaciones MeLi a revisar (pausadas con stock / reactivadas). El robot de stock
-- ya NO despierta publicaciones pausadas: registra un cambio PAUSADA_CON_STOCK y avisa por
-- Mis Alertas. NotifiedAt = cuándo se mandó el aviso (Telegram/campanita); NULL = pendiente.
IF COL_LENGTH('MeliCambiosDetectados','NotifiedAt') IS NULL
    ALTER TABLE MeliCambiosDetectados ADD NotifiedAt DATETIME2 NULL;
GO

-- 2026-07-17: código de autorización del día para colectas/devoluciones de MercadoLibre.
-- MeLi lo manda por mail cada mañana; el robot MeliCodigoColectaBackgroundService lo lee de la
-- casilla, guarda UNA fila por día y lo muestra en el Dashboard + lo avisa por Telegram.
IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name='Meli_CodigoColecta')
CREATE TABLE Meli_CodigoColecta (
    Id INT IDENTITY(1,1) PRIMARY KEY,
    Codigo NVARCHAR(20) NOT NULL,
    FechaCodigo DATE NOT NULL,
    FechaMail DATETIME2 NULL,
    MessageId NVARCHAR(400) NULL,
    EnviadoTelegram BIT NOT NULL DEFAULT 0,
    CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    UpdatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
);
GO
IF EXISTS (SELECT 1 FROM sys.tables WHERE name='Meli_CodigoColecta')
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='UX_MeliCodigoColecta_Fecha')
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='UX_MeliCodigoColecta_FechaCuenta')
    CREATE UNIQUE INDEX UX_MeliCodigoColecta_Fecha ON Meli_CodigoColecta (FechaCodigo);
GO
-- 2026-07-17: horario (franja) de la colecta del día + si quedó cancelada. Sale de los mails de MeLi.
IF COL_LENGTH('Meli_CodigoColecta','HorarioColecta') IS NULL
    ALTER TABLE Meli_CodigoColecta ADD HorarioColecta NVARCHAR(60) NULL;
GO
IF COL_LENGTH('Meli_CodigoColecta','ColectaCancelada') IS NULL
    ALTER TABLE Meli_CodigoColecta ADD ColectaCancelada BIT NOT NULL DEFAULT 0;
GO
IF COL_LENGTH('Meli_CodigoColecta','HorarioMailAt') IS NULL
    ALTER TABLE Meli_CodigoColecta ADD HorarioMailAt DATETIME2 NULL;
GO
IF COL_LENGTH('Meli_CodigoColecta','HorarioAvisado') IS NULL
    ALTER TABLE Meli_CodigoColecta ADD HorarioAvisado NVARCHAR(80) NULL;
GO
-- 2026-11-20: dos cuentas con colecta (TIENDA FRIKAF + GROVAS), cada una con su casilla y su código.
-- Una fila por día Y por cuenta: el índice único pasa de (FechaCodigo) a (FechaCodigo, Cuenta).
IF COL_LENGTH('Meli_CodigoColecta','Cuenta') IS NULL
    ALTER TABLE Meli_CodigoColecta ADD Cuenta NVARCHAR(40) NOT NULL CONSTRAINT DF_MeliCodigoColecta_Cuenta DEFAULT 'principal';
GO
IF EXISTS (SELECT 1 FROM sys.indexes WHERE name='UX_MeliCodigoColecta_Fecha')
    DROP INDEX UX_MeliCodigoColecta_Fecha ON Meli_CodigoColecta;
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='UX_MeliCodigoColecta_FechaCuenta')
    CREATE UNIQUE INDEX UX_MeliCodigoColecta_FechaCuenta ON Meli_CodigoColecta (FechaCodigo, Cuenta);
GO

-- 2026-07-16: VARIAS PERSONAS por bot de Telegram (pedido de Osmar: ir dándole acceso a las
-- notificaciones a los empleados de a poco). Antes cada bot tenía UN dueño (TelegramAccounts.ChatId);
-- ahora las personas vinculadas viven en TelegramChats (una fila por persona y bot), cada una con
-- sus tildes de qué avisos recibe. El dueño actual se migra solo con todo prendido.
-- TelegramAccounts.ChatId queda como legacy (el bot de PREVENTAS lo sigue usando, single-user).
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='TelegramChats' AND xtype='U')
BEGIN
    CREATE TABLE TelegramChats (
        Id INT PRIMARY KEY IDENTITY(1,1),
        TelegramAccountId INT NOT NULL,
        ChatId BIGINT NOT NULL,
        Nombre NVARCHAR(120) NULL,
        NotifVentas BIT NOT NULL DEFAULT 0,
        NotifAlertas BIT NOT NULL DEFAULT 0,
        NotifFichadas BIT NOT NULL DEFAULT 0,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NULL
    );
    CREATE INDEX IX_TelegramChats_Account ON TelegramChats (TelegramAccountId, ChatId);

    -- Migrar el dueño actual de cada bot (menos Preventas, que sigue single-user con ChatId).
    EXEC('INSERT INTO TelegramChats (TelegramAccountId, ChatId, Nombre, NotifVentas, NotifAlertas, NotifFichadas)
          SELECT Id, ChatId, N''Dueño'', 1, 1, 1
          FROM TelegramAccounts
          WHERE ChatId IS NOT NULL AND Proposito <> ''PREVENTAS''');
END
GO

-- ============================================================================
-- CAMINO AL PICKING (2026-08-02) — escalon 1
-- Listas de picking CONGELADAS (foto de productos sumados) + items tildables +
-- el celu del deposito habilitado para armar. Acceso publico por token (QR),
-- pero solo desde el aparato habilitado.
-- ============================================================================
IF OBJECT_ID('Cafe_PickingLista','U') IS NULL
CREATE TABLE Cafe_PickingLista (
    Id INT IDENTITY(1,1) PRIMARY KEY,
    Token NVARCHAR(64) NOT NULL,
    CreadaPor NVARCHAR(120) NULL,
    VentaNumeros NVARCHAR(2000) NULL,
    CantidadPedidos INT NOT NULL DEFAULT 0,
    CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
);
GO
IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name='UX_CafePickingLista_Token')
    CREATE UNIQUE INDEX UX_CafePickingLista_Token ON Cafe_PickingLista(Token) WHERE Token IS NOT NULL;
GO

IF OBJECT_ID('Cafe_PickingItem','U') IS NULL
CREATE TABLE Cafe_PickingItem (
    Id INT IDENTITY(1,1) PRIMARY KEY,
    PickingListaId INT NOT NULL,
    Orden INT NOT NULL DEFAULT 0,
    ProductoNombre NVARCHAR(300) NOT NULL,
    Formato NVARCHAR(50) NULL,
    Molienda NVARCHAR(50) NULL,
    Sku NVARCHAR(100) NULL,
    Categoria NVARCHAR(50) NULL,
    Cantidad INT NOT NULL DEFAULT 0,
    Tildado BIT NOT NULL DEFAULT 0,
    TildadoAt DATETIME2 NULL
);
GO
IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name='IX_CafePickingItem_Lista' AND object_id=OBJECT_ID('Cafe_PickingItem'))
    CREATE INDEX IX_CafePickingItem_Lista ON Cafe_PickingItem (PickingListaId);
GO

IF OBJECT_ID('Cafe_PickingDispositivo','U') IS NULL
CREATE TABLE Cafe_PickingDispositivo (
    Id INT IDENTITY(1,1) PRIMARY KEY,
    DeviceId NVARCHAR(80) NOT NULL,
    Nombre NVARCHAR(160) NULL,
    Activo BIT NOT NULL DEFAULT 1,
    CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    LastSeenAt DATETIME2 NULL
);
GO
IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name='UX_CafePickingDispositivo_DeviceId')
    CREATE UNIQUE INDEX UX_CafePickingDispositivo_DeviceId ON Cafe_PickingDispositivo(DeviceId) WHERE DeviceId IS NOT NULL;
GO

-- Mapeo: caché del tipo de calle (asfalto/tierra/empedrado) deducido por IA sobre Street View.
-- Se calcula una vez por punto (lat,lng redondeado) y se guarda para no re-pagar la consulta.
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='MapeoSurfaceCache')
BEGIN
    CREATE TABLE MapeoSurfaceCache (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        PointKey NVARCHAR(40) NOT NULL,
        Tipo NVARCHAR(20) NOT NULL CONSTRAINT DF_MapeoSurface_Tipo DEFAULT 'no_seguro',
        Confianza NVARCHAR(10) NULL,
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_MapeoSurface_Created DEFAULT SYSUTCDATETIME()
    );
    CREATE UNIQUE INDEX UX_MapeoSurfaceCache_Point ON MapeoSurfaceCache(PointKey);
END
GO

-- 2026-08-10: Piso de margen 50% masivo — resultados de cada corrida (vista previa y aplicación).
-- Una fila por publicación evaluada, agrupada por RunId. Permite mostrar el informe paginado,
-- desacoplar la vista previa de la aplicación (aplicar reusa lo previsualizado) y auditar qué se tocó.
-- Accion: 'SUBE' (está bajo el piso, hay precio nuevo) | 'YA_OK' (≥ piso, no se toca) |
--         'NO_CONFIABLE' (no se pudo calcular con confianza) | 'SIN_COSTO' | 'SIN_BASE' | 'ERROR'.
IF OBJECT_ID('dbo.Cafe_PisoMasivo_Resultado','U') IS NULL
BEGIN
    CREATE TABLE Cafe_PisoMasivo_Resultado (
        Id            BIGINT IDENTITY(1,1) PRIMARY KEY,
        RunId         NVARCHAR(32) NOT NULL,
        GananciaPct   DECIMAL(8,4) NOT NULL,
        MeliItemId    NVARCHAR(50) NOT NULL,
        ItemDbId      INT NOT NULL,
        Titulo        NVARCHAR(300) NULL,
        Sku           NVARCHAR(120) NULL,
        Status        NVARCHAR(30) NULL,
        Costo         DECIMAL(18,2) NULL,
        PrecioBase    DECIMAL(18,2) NULL,
        PrecioActual  DECIMAL(18,2) NULL,
        PrecioNuevo   DECIMAL(18,2) NULL,
        MargenActual  DECIMAL(9,2) NULL,
        MargenNuevo   DECIMAL(9,2) NULL,
        Confiable     BIT NOT NULL CONSTRAINT DF_PisoMasivo_Confiable DEFAULT 0,
        Accion        NVARCHAR(20) NOT NULL,
        Mensaje       NVARCHAR(400) NULL,
        AplicadoOk    BIT NULL,          -- NULL = todavía no aplicado; 1 = pusheado ok; 0 = falló al aplicar
        AplicadoAt    DATETIME2 NULL,
        CreatedAt     DATETIME2 NOT NULL CONSTRAINT DF_PisoMasivo_Created DEFAULT SYSUTCDATETIME()
    );
    CREATE INDEX IX_PisoMasivo_Run ON Cafe_PisoMasivo_Resultado(RunId, Accion);
END
GO

-- ============================================================================
-- 2026-08-13: AVISOS DE CIERRE DE VENTANA DE WHATSAPP (24hs)
-- Reglas configurables que vigilan las conversaciones abiertas y avisan (al equipo interno
-- o al mismo cliente) cuando falta poco para que se cierre la ventana de 24hs de la Cloud API.
-- Los destinatarios internos se guardan en Auto_Destinatarios con clave "waventana:{ReglaId}".
-- ============================================================================
-- 2026-08-19: sonidos de aviso SUBIDOS por el usuario (mp3/wav cortos), para sumarlos a los seis
-- que trae el sistema hechos por codigo. Se guardan acá adentro para que los vea todo el equipo.
-- En WhatsApp_LineasConfig.Sonido se referencian como 'subido:{Id}'.
IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name='WhatsApp_Sonidos')
CREATE TABLE WhatsApp_Sonidos (
    Id        INT IDENTITY(1,1) PRIMARY KEY,
    Nombre    NVARCHAR(80) NOT NULL,
    Mime      NVARCHAR(60) NOT NULL DEFAULT 'audio/mpeg',
    Datos     VARBINARY(MAX) NOT NULL,
    CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    CreadoPor NVARCHAR(120) NULL
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name='WhatsApp_AvisoVentana_Reglas')
CREATE TABLE WhatsApp_AvisoVentana_Reglas (
    Id                INT IDENTITY(1,1) PRIMARY KEY,
    Nombre            NVARCHAR(80) NOT NULL,
    Activa            BIT NOT NULL DEFAULT 1,
    WatchLineaPhoneId NVARCHAR(40) NULL,        -- línea que vigila (NULL = todas)
    SoloNumeros       NVARCHAR(2000) NULL,      -- vigilar solo estos números (CSV); NULL = todas
    UmbralesMin       NVARCHAR(200) NOT NULL DEFAULT '720,360,120,60,15',  -- 12h,6h,2h,1h,15min
    Destino           NVARCHAR(10) NOT NULL DEFAULT 'INTERNO',  -- INTERNO | CLIENTE
    SaleLineaPhoneId  NVARCHAR(40) NULL,        -- desde qué línea sale (solo INTERNO); NULL = default
    Mensaje           NVARCHAR(500) NOT NULL,   -- admite comodines {cliente} {tiempo} {linea}
    CreatedAt         DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    UpdatedAt         DATETIME2 NULL
);
GO

IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name='WhatsApp_AvisoVentana_Enviados')
CREATE TABLE WhatsApp_AvisoVentana_Enviados (
    Id            INT IDENTITY(1,1) PRIMARY KEY,
    ReglaId       INT NOT NULL,
    Numero        NVARCHAR(40) NOT NULL,
    LineaPhoneId  NVARCHAR(40) NULL,
    VentanaInicio DATETIME2 NOT NULL,   -- inicio de la ventana (último entrante); re-arma los avisos
    UmbralMin     INT NOT NULL,
    EnviadoAt     DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
);
GO
IF EXISTS (SELECT 1 FROM sys.tables WHERE name='WhatsApp_AvisoVentana_Enviados')
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_AvisoVentanaEnviados_Dedup')
    CREATE INDEX IX_AvisoVentanaEnviados_Dedup
        ON WhatsApp_AvisoVentana_Enviados (ReglaId, Numero, LineaPhoneId, VentanaInicio, UmbralMin);
GO

-- ============================================================================
-- 2026-08-13: Cargar un pago escribiendo "PAGO" por WhatsApp.
-- El asistente por chat pregunta empleado/proveedor, a quién, cuánto y cómo,
-- y deja el pago como PENDIENTE en PagosMovil_Pendientes (se confirma en la PC).
-- Como es plata, solo lo pueden hacer numeros AUTORIZADOS (esta tabla).
-- ============================================================================
IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name='PagosMovil_WaAutorizados')
CREATE TABLE PagosMovil_WaAutorizados (
    Id INT IDENTITY(1,1) PRIMARY KEY,
    Numero NVARCHAR(60) NOT NULL,              -- 'whatsapp:+549...'
    Nombre NVARCHAR(80) NOT NULL,              -- referencia visual (ej 'Osmar')
    UserId INT NOT NULL,                       -- FK Users: a nombre de quien queda el pendiente
    Activo BIT NOT NULL DEFAULT 1,
    CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT FK_PagosMovilWaAut_User FOREIGN KEY (UserId) REFERENCES Users(Id)
);
GO
IF EXISTS (SELECT 1 FROM sys.tables WHERE name='PagosMovil_WaAutorizados')
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='UX_PagosMovilWaAut_Numero')
    CREATE UNIQUE INDEX UX_PagosMovilWaAut_Numero ON PagosMovil_WaAutorizados(Numero);
GO

-- Memoria corta del asistente (una fila por numero). Expira sola a los minutos.
IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name='PagosMovil_WaEstado')
CREATE TABLE PagosMovil_WaEstado (
    Numero NVARCHAR(60) NOT NULL PRIMARY KEY,  -- 'whatsapp:+549...'
    Paso NVARCHAR(30) NOT NULL DEFAULT N'',    -- tipo | emp_concepto | emp_concepto_texto | emp_monto | emp_medio | prov_factura | prov_monto | prov_medio
    Tipo NVARCHAR(15) NULL,                    -- empleado | proveedor
    EmpleadoId INT NULL,
    ProveedorId INT NULL,
    CompraId INT NULL,                         -- factura (Cafe_Compras) a pagar si Tipo=proveedor
    CompraSaldo DECIMAL(18,2) NULL,
    Concepto NVARCHAR(60) NULL,
    Monto DECIMAL(18,2) NULL,
    ExpiraAt DATETIME2 NOT NULL,
    UpdatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
);
GO

-- ═══════════════════════════════════════════════════════════════════════════════
-- 2026-08-20: ENVIO DEL COMPROBANTE AL CLIENTE (mail / WhatsApp)
--   1) Cafe_Clientes: dos tildes "mandarle SIEMPRE" (uno por canal). Cuando estan
--      prendidos, al elegir el cliente en la venta el canal ya viene tildado.
--   2) Cafe_VentasEnvios: una fila por venta+canal con el estado del envio. Es a la
--      vez la COLA (sale N minutos despues de emitir, por si hay que corregir algo)
--      y el HISTORIAL que pintan los cartelitos del listado de ventas.
-- ═══════════════════════════════════════════════════════════════════════════════
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='EnviarSiempreEmail' AND Object_ID=OBJECT_ID('Cafe_Clientes'))
    ALTER TABLE Cafe_Clientes ADD EnviarSiempreEmail BIT NOT NULL DEFAULT 0;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='EnviarSiempreWhatsapp' AND Object_ID=OBJECT_ID('Cafe_Clientes'))
    ALTER TABLE Cafe_Clientes ADD EnviarSiempreWhatsapp BIT NOT NULL DEFAULT 0;
GO

IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name='Cafe_VentasEnvios')
CREATE TABLE Cafe_VentasEnvios (
    Id INT IDENTITY(1,1) PRIMARY KEY,
    VentaId INT NOT NULL,
    Canal NVARCHAR(10) NOT NULL,               -- EMAIL | WHATSAPP
    Estado NVARCHAR(12) NOT NULL,              -- PENDIENTE | ENVIADO | ERROR | CANCELADO
    Destino NVARCHAR(150) NULL,                -- correo o telefono al que sale/salio
    LineaPhoneId NVARCHAR(40) NULL,            -- solo WhatsApp: desde que linea sale
    ProgramadoPara DATETIME2 NULL,             -- UTC. Cuando le toca salir (emision + demora)
    EnviadoAt DATETIME2 NULL,                  -- UTC. Cuando salio de verdad
    Error NVARCHAR(400) NULL,                  -- por que no salio (lo muestra el cartelito)
    Intentos INT NOT NULL DEFAULT 0,
    Automatico BIT NOT NULL DEFAULT 0,         -- 1 = lo disparo el tilde "siempre" del cliente
    CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    UpdatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
);
GO
-- Una sola fila por venta+canal: reenviar PISA el estado anterior (el cartelito muestra el ultimo).
IF EXISTS (SELECT 1 FROM sys.tables WHERE name='Cafe_VentasEnvios')
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='UX_CafeVentasEnvios_VentaCanal')
    CREATE UNIQUE INDEX UX_CafeVentasEnvios_VentaCanal ON Cafe_VentasEnvios(VentaId, Canal);
GO
-- 2026-08-20 (mismo dia, pedido del dueño): poder escribirle un texto propio al cliente.
--   Mensaje       = reemplaza el texto que acompaña al comprobante.
--   MensajeAparte = va como un SEGUNDO mensaje, despues del comprobante.
IF EXISTS (SELECT 1 FROM sys.tables WHERE name='Cafe_VentasEnvios')
   AND NOT EXISTS (SELECT * FROM sys.columns WHERE Name='Mensaje' AND Object_ID=OBJECT_ID('Cafe_VentasEnvios'))
    ALTER TABLE Cafe_VentasEnvios ADD Mensaje NVARCHAR(1000) NULL;
GO
IF EXISTS (SELECT 1 FROM sys.tables WHERE name='Cafe_VentasEnvios')
   AND NOT EXISTS (SELECT * FROM sys.columns WHERE Name='MensajeAparte' AND Object_ID=OBJECT_ID('Cafe_VentasEnvios'))
    ALTER TABLE Cafe_VentasEnvios ADD MensajeAparte NVARCHAR(1000) NULL;
GO

-- El robot busca por estado + hora: indice para que no escanee la tabla entera cada minuto.
IF EXISTS (SELECT 1 FROM sys.tables WHERE name='Cafe_VentasEnvios')
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_CafeVentasEnvios_Pendientes')
    CREATE INDEX IX_CafeVentasEnvios_Pendientes ON Cafe_VentasEnvios(Estado, ProgramadoPara);
GO

-- ============================================================================
-- 2026-08-20: UN MISMO TELEFONO CON VARIAS RAZONES SOCIALES
-- ----------------------------------------------------------------------------
-- Pedido del dueño: hay clientas (ej. el +5491121620104) que manejan 3 empresas
-- distintas y le factura a las tres desde el MISMO WhatsApp. Antes el contacto
-- tenia UN solo ClienteId (WhatsApp_TwilioContactos.ClienteId) asi que el chat
-- mostraba una sola razon social y la venta salia siempre a esa.
--
-- Ahora: el numero puede tener VARIOS clientes colgados (tabla de abajo) y en el
-- chat aparecen los tres a la vista; cada operador TILDA con cual esta trabajando
-- en ese momento, y el tilde es de cada uno (Osmar puede estar en ACOYTE y German
-- en AVENIDA LA PLATA a la vez, sin pisarse).
--
-- WhatsApp_TwilioContactos.ClienteId se mantiene como el "principal" (el que se usa
-- si nadie tildo nada, y el que siguen leyendo las pantallas viejas).
-- ============================================================================
IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name='WhatsApp_ContactoClientes')
CREATE TABLE WhatsApp_ContactoClientes (
    Id INT IDENTITY(1,1) PRIMARY KEY,
    Numero NVARCHAR(30) NOT NULL,              -- "whatsapp:+549..." (igual que WhatsApp_TwilioContactos)
    ClienteId INT NOT NULL,                    -- Cafe_Clientes.Id
    Orden INT NOT NULL DEFAULT 0,              -- para que salgan siempre en el mismo orden
    CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
);
GO
-- El mismo cliente no se puede colgar dos veces del mismo numero.
IF EXISTS (SELECT 1 FROM sys.tables WHERE name='WhatsApp_ContactoClientes')
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='UX_WaContactoClientes_NumCli')
    CREATE UNIQUE INDEX UX_WaContactoClientes_NumCli ON WhatsApp_ContactoClientes(Numero, ClienteId);
GO
-- Migracion: los vinculos que YA existian (uno por numero) pasan a la tabla nueva.
-- Se corre sola y una sola vez (el NOT EXISTS la hace idempotente).
IF EXISTS (SELECT 1 FROM sys.tables WHERE name='WhatsApp_ContactoClientes')
   AND EXISTS (SELECT 1 FROM sys.tables WHERE name='WhatsApp_TwilioContactos')
    INSERT INTO WhatsApp_ContactoClientes (Numero, ClienteId, Orden)
    SELECT c.Numero, c.ClienteId, 0
    FROM WhatsApp_TwilioContactos c
    WHERE c.ClienteId IS NOT NULL
      AND NOT EXISTS (SELECT 1 FROM WhatsApp_ContactoClientes v
                      WHERE v.Numero = c.Numero AND v.ClienteId = c.ClienteId);
GO
-- Que tildo CADA operador en cada chat. Sin fila = usa el principal del contacto.
IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name='WhatsApp_ClienteElegido')
CREATE TABLE WhatsApp_ClienteElegido (
    Id INT IDENTITY(1,1) PRIMARY KEY,
    Numero NVARCHAR(30) NOT NULL,
    Quien NVARCHAR(40) NOT NULL,               -- firma del operador (OSMAR/GERMAN/...) o 'user:{id}'
    ClienteId INT NOT NULL,
    UpdatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
);
GO
IF EXISTS (SELECT 1 FROM sys.tables WHERE name='WhatsApp_ClienteElegido')
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='UX_WaClienteElegido_NumQuien')
    CREATE UNIQUE INDEX UX_WaClienteElegido_NumQuien ON WhatsApp_ClienteElegido(Numero, Quien);
GO

-- ============================================================================
-- 2026-08-21: MODO MELI en el chat — que usuario de MercadoLibre escribe desde
-- cada telefono de WhatsApp. Lo ata el operador desde el panel 🟡 del chat y a
-- partir de ahi la ficha del comprador se abre sola cuando ese numero escribe.
-- Va aparte del vinculo con el cliente del sistema (Cafe_Clientes.MeliBuyerId):
-- el que pregunta por una publicacion muchas veces todavia NO es cliente.
-- ============================================================================
IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name='WhatsApp_MeliUsuarios')
CREATE TABLE WhatsApp_MeliUsuarios (
    Id INT IDENTITY(1,1) PRIMARY KEY,
    Numero NVARCHAR(30) NOT NULL,              -- "whatsapp:+549..." (igual que WhatsApp_TwilioContactos)
    BuyerId BIGINT NOT NULL,                   -- id del comprador en MercadoLibre
    Nickname NVARCHAR(255) NULL,
    CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    CreatedBy NVARCHAR(60) NULL                -- firma del operador o 'user:{id}'
);
GO
-- El mismo usuario de MeLi no se cuelga dos veces del mismo telefono.
IF EXISTS (SELECT 1 FROM sys.tables WHERE name='WhatsApp_MeliUsuarios')
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='UX_WaMeliUsuarios_NumBuyer')
    CREATE UNIQUE INDEX UX_WaMeliUsuarios_NumBuyer ON WhatsApp_MeliUsuarios(Numero, BuyerId);
GO

-- 2026-08-22: POR QUE no se entrego un mensaje. Meta manda el motivo del rechazo en el webhook de
-- estados (errors[0]) pero lo tirabamos: en la pantalla quedaba un ⚠ mudo y el operador no sabia si
-- el problema era el numero, la plantilla o la cuenta. Ahora se guarda traducido al castellano.
IF EXISTS (SELECT 1 FROM sys.tables WHERE name='WhatsApp_TwilioMensajes')
   AND NOT EXISTS (SELECT 1 FROM sys.columns WHERE Name='EntregaError' AND Object_ID=Object_ID('WhatsApp_TwilioMensajes'))
    ALTER TABLE WhatsApp_TwilioMensajes ADD EntregaError NVARCHAR(300) NULL, EntregaErrorCodigo INT NULL;
GO

-- ============================================================================
-- 2026-08-26: MENSAJES PROGRAMADOS (WhatsApp) — "escribile a la tarde"
-- ----------------------------------------------------------------------------
-- Un operador deja escrito un mensaje y a que hora tiene que salir. Un robot
-- (WhatsAppProgramadosBackgroundService) mira cada minuto si a alguno le llego
-- la hora y lo manda. La espera vive ACA y no en el navegador: si la contara la
-- pantalla, se moriria al cerrar la pestaña y el mensaje no saldria nunca.
--
-- La fila es cola e historial a la vez: nace PENDIENTE y termina ENVIADO (con la
-- hora real) o ERROR (con el motivo). CANCELADO = lo freno una persona.
--
-- Tipo:
--   TEXTO     — texto libre. OJO: solo sale si al llegar la hora la ventana de
--               24 hs sigue abierta (regla de WhatsApp, no nuestra).
--   ADJUNTO   — una foto/PDF ya subido, con pie de foto opcional.
--   PLANTILLA — plantilla aprobada por Meta. Es la UNICA que sale igual con la
--               ventana cerrada, asi que sirve para agendar a varios dias.
-- ============================================================================
IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name='WhatsApp_MensajesProgramados')
CREATE TABLE WhatsApp_MensajesProgramados (
    Id INT IDENTITY(1,1) PRIMARY KEY,
    Numero NVARCHAR(40) NOT NULL,              -- destino (o "ig:{IGSID}")
    LineaPhoneId NVARCHAR(40) NULL,            -- linea por la que sale (NULL = la default)
    Tipo NVARCHAR(10) NOT NULL,                -- TEXTO | ADJUNTO | PLANTILLA
    Texto NVARCHAR(MAX) NULL,                  -- mensaje, o pie de foto si es ADJUNTO
    MediaUrl NVARCHAR(500) NULL,               -- ADJUNTO: /api/whatsapp/twilio/files/{token}
    MediaFilename NVARCHAR(255) NULL,          -- ADJUNTO: nombre original (define foto vs documento)
    UploadId INT NULL,                         -- ADJUNTO: fila de WhatsApp_TwilioUploads (para estirar su vencimiento)
    Plantilla NVARCHAR(120) NULL,              -- PLANTILLA: nombre en Meta
    Idioma NVARCHAR(20) NULL,                  -- PLANTILLA: ej es_AR
    VariablesJson NVARCHAR(MAX) NULL,          -- PLANTILLA: lista JSON de variables
    CuerpoPreview NVARCHAR(MAX) NULL,          -- PLANTILLA: como queda el texto ya reemplazado
    ProgramadoPara DATETIME2 NOT NULL,         -- UTC. Cuando le toca salir
    Estado NVARCHAR(12) NOT NULL,              -- PENDIENTE | ENVIADO | ERROR | CANCELADO
    EnviadoAt DATETIME2 NULL,                  -- UTC. Cuando salio de verdad
    Error NVARCHAR(400) NULL,                  -- por que no salio, en castellano
    Intentos INT NOT NULL DEFAULT 0,
    MensajeId INT NULL,                        -- fila que quedo en WhatsApp_TwilioMensajes al enviarse
    CreadoPorUserId INT NULL,
    CreadoPorNombre NVARCHAR(120) NULL,
    CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    UpdatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
);
GO
-- El robot busca siempre "pendientes cuya hora ya llego": ese es el indice que necesita.
IF EXISTS (SELECT 1 FROM sys.tables WHERE name='WhatsApp_MensajesProgramados')
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_WaProgramados_EstadoHora')
    CREATE INDEX IX_WaProgramados_EstadoHora ON WhatsApp_MensajesProgramados(Estado, ProgramadoPara);
GO
-- La pantalla del chat pregunta "que tiene pendiente ESTE numero".
IF EXISTS (SELECT 1 FROM sys.tables WHERE name='WhatsApp_MensajesProgramados')
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_WaProgramados_Numero')
    CREATE INDEX IX_WaProgramados_Numero ON WhatsApp_MensajesProgramados(Numero, Estado);
GO

-- ============================================================================
-- 2026-08-26: ALARMAS DEL RELOJ. "A las 15:00 acordate de llamar a Qualitat".
-- ----------------------------------------------------------------------------
-- De quien es cada alarma (columna Duenio):
--   op:NOMBRE      -> la PERSONA del PIN. Los tres hermanos comparten los usuarios
--                     `admin` y `OFICINA`, asi que si colgaramos la alarma del usuario
--                     tendrian una sola lista entre los tres. Con el PIN, Osmar ve las
--                     suyas en las dos pantallas y no las de German ni Gabriel.
--   cuenta:USUARIO -> UNA sola lista por pantalla. Es el caso de DEPOSITO y CONTADORA:
--                     ahi tambien hay PIN, pero el dueño pidio una sola lista para el
--                     deposito, porque la alarma es del TURNO y no de la persona.
--
-- No la dispara ningun robot: la hace sonar el reloj de la pantalla cuando el dueño esta
-- presente. Si a la hora no habia nadie, queda PENDIENTE y suena cuando esa persona vuelve.
-- ============================================================================
IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name='Reloj_Alarmas')
CREATE TABLE Reloj_Alarmas (
    Id INT IDENTITY(1,1) PRIMARY KEY,
    Duenio NVARCHAR(60) NOT NULL,              -- op:OSMAR | cuenta:DEPOSITO
    Cuando DATETIME2 NOT NULL,                 -- UTC. La pantalla la elige en hora argentina
    Nota NVARCHAR(300) NULL,                   -- que hay que hacer
    Sonido NVARCHAR(40) NOT NULL DEFAULT 'despertador',
    Estado NVARCHAR(12) NOT NULL,              -- PENDIENTE | APAGADA
    ApagadaAt DATETIME2 NULL,
    CreadaPor NVARCHAR(60) NULL,
    CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    UpdatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
);
GO
-- El reloj pregunta todo el tiempo "que tengo yo pendiente": ese es el indice que hace falta.
IF EXISTS (SELECT 1 FROM sys.tables WHERE name='Reloj_Alarmas')
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_RelojAlarmas_DuenioEstado')
    CREATE INDEX IX_RelojAlarmas_DuenioEstado ON Reloj_Alarmas(Duenio, Estado, Cuando);
GO

-- ============================================================================
-- 2026-08-26: la huella abre sola la pantalla de WhatsApp del celu.
-- Cada 30 dias se vuelve a pedir usuario y clave, pero DENTRO de la misma
-- pantalla (antes te mandaba al login del sistema y por eso se quejaban).
-- Esta columna guarda cuando fue la ultima confirmacion en ese telefono.
-- ============================================================================
IF EXISTS (SELECT 1 FROM sys.tables WHERE name='WaMovil_WebAuthnCredentials')
   AND NOT EXISTS (SELECT 1 FROM sys.columns
                   WHERE Name='PasswordCheckedAt' AND Object_ID=Object_ID('WaMovil_WebAuthnCredentials'))
    ALTER TABLE WaMovil_WebAuthnCredentials ADD PasswordCheckedAt DATETIME2 NULL;
GO

-- ============================================================================
-- 2026-08-27: NOTA DE CREDITO de reservas de alquiler.
-- Una factura con CAE no se puede borrar ni cambiar de empresa; para revertirla hay que
-- emitir una NC contra ARCA apuntando al comprobante original. Estas columnas guardan la NC
-- vigente de la reserva, y Alq_ReservaComprobantes el historial completo (facturas + NCs),
-- que permite re-facturar sin perder el rastro de lo ya declarado.
-- ============================================================================
IF COL_LENGTH('Alq_Reservas','NcEstado') IS NULL
    ALTER TABLE Alq_Reservas ADD NcEstado NVARCHAR(20) NOT NULL CONSTRAINT DF_AlqReservas_NcEstado DEFAULT 'no_aplica';
GO
IF COL_LENGTH('Alq_Reservas','NcCae') IS NULL ALTER TABLE Alq_Reservas ADD NcCae NVARCHAR(20) NULL;
GO
IF COL_LENGTH('Alq_Reservas','NcCaeVto') IS NULL ALTER TABLE Alq_Reservas ADD NcCaeVto DATETIME2 NULL;
GO
IF COL_LENGTH('Alq_Reservas','NcFecha') IS NULL ALTER TABLE Alq_Reservas ADD NcFecha DATETIME2 NULL;
GO
IF COL_LENGTH('Alq_Reservas','NcPtoVta') IS NULL ALTER TABLE Alq_Reservas ADD NcPtoVta INT NULL;
GO
IF COL_LENGTH('Alq_Reservas','NcCbteNro') IS NULL ALTER TABLE Alq_Reservas ADD NcCbteNro INT NULL;
GO
IF COL_LENGTH('Alq_Reservas','NcCbteTipoNum') IS NULL ALTER TABLE Alq_Reservas ADD NcCbteTipoNum INT NULL;
GO
IF COL_LENGTH('Alq_Reservas','NcImpNeto') IS NULL ALTER TABLE Alq_Reservas ADD NcImpNeto DECIMAL(18,2) NULL;
GO
IF COL_LENGTH('Alq_Reservas','NcImpIVA') IS NULL ALTER TABLE Alq_Reservas ADD NcImpIVA DECIMAL(18,2) NULL;
GO
IF COL_LENGTH('Alq_Reservas','NcImpTotal') IS NULL ALTER TABLE Alq_Reservas ADD NcImpTotal DECIMAL(18,2) NULL;
GO
IF COL_LENGTH('Alq_Reservas','NcError') IS NULL ALTER TABLE Alq_Reservas ADD NcError NVARCHAR(1000) NULL;
GO
IF COL_LENGTH('Alq_Reservas','NcMotivo') IS NULL ALTER TABLE Alq_Reservas ADD NcMotivo NVARCHAR(300) NULL;
GO
IF COL_LENGTH('Alq_Reservas','NcEmitidaAt') IS NULL ALTER TABLE Alq_Reservas ADD NcEmitidaAt DATETIME2 NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name='Alq_ReservaComprobantes')
BEGIN
    CREATE TABLE Alq_ReservaComprobantes (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        ReservaId INT NOT NULL,
        Clase NVARCHAR(20) NOT NULL DEFAULT 'factura',
        TipoComprobante NVARCHAR(10) NOT NULL DEFAULT '',
        CbteTipoNum INT NOT NULL DEFAULT 0,
        PtoVta INT NOT NULL DEFAULT 0,
        CbteNro INT NOT NULL DEFAULT 0,
        Cae NVARCHAR(20) NULL,
        CaeVto DATETIME2 NULL,
        Fecha DATETIME2 NULL,
        ImpNeto DECIMAL(18,2) NULL,
        ImpIVA DECIMAL(18,2) NULL,
        ImpTotal DECIMAL(18,2) NULL,
        ArcaWebserviceAccountId INT NULL,
        CuitEmisor NVARCHAR(20) NULL,
        Motivo NVARCHAR(300) NULL,
        Operador NVARCHAR(40) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE(),
        CONSTRAINT FK_AlqReservaComprobantes_Reserva FOREIGN KEY (ReservaId) REFERENCES Alq_Reservas(Id) ON DELETE CASCADE
    );
    CREATE INDEX IX_AlqReservaComprobantes_Reserva ON Alq_ReservaComprobantes (ReservaId, Id);
END
GO

-- ============================================================================
-- 2026-08-27: cobrar RESERVAS DE ALQUILER desde Tesoreria (mismo circuito que las ventas).
-- Una imputacion de cobranza ahora puede apuntar a una venta O a una reserva facturada.
-- ============================================================================
IF COL_LENGTH('Cafe_CobranzasComprobantes','ReservaId') IS NULL
    ALTER TABLE Cafe_CobranzasComprobantes ADD ReservaId INT NULL;
GO
IF COL_LENGTH('Cafe_CobranzasComprobantes','ReservaId') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_CafeCobranzasComprobantes_Reserva')
    CREATE INDEX IX_CafeCobranzasComprobantes_Reserva ON Cafe_CobranzasComprobantes (ReservaId);
GO

-- ============================================================================
-- 2026-09-04: VIAJES QUE SE CUENTAN SOLOS (pedido por Nacho, que reparte con su propio auto
-- y cobra $8.500 por cada entrega). Antes el repartidor tenia que entrar a su link y tipear
-- cuantos viajes habia hecho — nadie lo hacia. Ahora cada parada del mapa que queda ENTREGADA
-- le suma un viaje sola, y el dueno liquida cada tantos dias.
-- ⚠ En PRODUCCION estos ALTER hay que correrlos A MANO (init.sql solo corre en base nueva).
-- ============================================================================
IF COL_LENGTH('Viajes_Empleados','ModoAutomatico') IS NULL
    ALTER TABLE Viajes_Empleados ADD ModoAutomatico BIT NOT NULL DEFAULT 0;
GO
IF COL_LENGTH('Viajes_Empleados','MapeoDriverId') IS NULL
    ALTER TABLE Viajes_Empleados ADD MapeoDriverId INT NULL;
GO
IF COL_LENGTH('Viajes_Empleados','TarifaViaje') IS NULL
    ALTER TABLE Viajes_Empleados ADD TarifaViaje DECIMAL(18,2) NOT NULL DEFAULT 8500;
GO

IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Viajes_Entregas')
BEGIN
    CREATE TABLE Viajes_Entregas (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        EmpleadoId INT NOT NULL,
        -- Parada del mapa que genero el viaje. NULL = ajuste cargado a mano.
        StopId INT NULL,
        -- Dia del REPARTO (no el dia en que MeLi confirmo la entrega).
        Fecha DATE NOT NULL,
        -- Tarifa CONGELADA: cambiarle el precio al empleado no recalcula lo viejo.
        Tarifa DECIMAL(18,2) NOT NULL DEFAULT 0,
        Origen NVARCHAR(20) NOT NULL DEFAULT 'manual',
        Direccion NVARCHAR(300) NULL,
        Cliente NVARCHAR(150) NULL,
        EntregadoAt DATETIME2 NULL,
        Detalle NVARCHAR(300) NULL,
        -- Pago con el que se liquido. NULL = todavia se le debe.
        LiquidadoPagoId INT NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT FK_ViajesEntregas_Empleado FOREIGN KEY (EmpleadoId) REFERENCES Viajes_Empleados(Id) ON DELETE CASCADE
    );
END
GO
-- Los indices van aparte: el UNIQUE es FILTRADO (ignora los ajustes a mano, que tienen StopId NULL)
-- y SQL Server solo deja crear indices filtrados con QUOTED_IDENTIFIER ON. Corriendo init.sql por
-- sqlcmd la opcion viene apagada y el CREATE INDEX falla en silencio si esta pegado al CREATE TABLE.
SET QUOTED_IDENTIFIER ON;
GO
-- Una parada suma UNA sola vez por empleado.
IF OBJECT_ID('Viajes_Entregas') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='UX_ViajesEntregas_EmpStop')
    CREATE UNIQUE INDEX UX_ViajesEntregas_EmpStop ON Viajes_Entregas(EmpleadoId, StopId) WHERE StopId IS NOT NULL;
GO
IF OBJECT_ID('Viajes_Entregas') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_ViajesEntregas_EmpFecha')
    CREATE INDEX IX_ViajesEntregas_EmpFecha ON Viajes_Entregas(EmpleadoId, Fecha);
GO

-- ─────────────────────────────────────────────────────────────────────────────
-- 08/09/2026 — Quien cargo cada movimiento de viajes (OSMAR / GABRIEL / GERMAN).
-- Sale del header X-Operator-Name, el mismo que usa la auditoria. Las entregas que
-- cuenta el mapa quedan en NULL: esas no las carga una persona.
-- ⚠ En PROD estos ALTER hay que correrlos a mano (init.sql solo corre en base nueva).
-- ─────────────────────────────────────────────────────────────────────────────
IF OBJECT_ID('Viajes_Pagos') IS NOT NULL AND COL_LENGTH('Viajes_Pagos','CargadoPor') IS NULL
    ALTER TABLE Viajes_Pagos ADD CargadoPor NVARCHAR(100) NULL;
GO
IF OBJECT_ID('Viajes_Entregas') IS NOT NULL AND COL_LENGTH('Viajes_Entregas','CargadoPor') IS NULL
    ALTER TABLE Viajes_Entregas ADD CargadoPor NVARCHAR(100) NULL;
GO
IF OBJECT_ID('Viajes_Registros') IS NOT NULL AND COL_LENGTH('Viajes_Registros','CargadoPor') IS NULL
    ALTER TABLE Viajes_Registros ADD CargadoPor NVARCHAR(100) NULL;
GO

-- ─────────────────────────────────────────────────────────────────────────────
-- 30/09/2026 — Entregas que "no suman" (dos en el mismo lugar el mismo día y el
-- repartidor cobra una). La entrega queda con Tarifa = 0 y la original en TarifaNoSuma.
-- ⚠ En PROD estos ALTER hay que correrlos a mano (init.sql solo corre en base nueva).
-- ─────────────────────────────────────────────────────────────────────────────
IF OBJECT_ID('Viajes_Entregas') IS NOT NULL AND COL_LENGTH('Viajes_Entregas','TarifaNoSuma') IS NULL
    ALTER TABLE Viajes_Entregas ADD TarifaNoSuma DECIMAL(18,2) NULL, NoSumaPor NVARCHAR(100) NULL, NoSumaAt DATETIME2 NULL;
GO

-- ─────────────────────────────────────────────────────────────────────────────
-- 08/09/2026 — El repartidor da el VISTO BUENO de cada pago.
-- Sobre todo por las cobranzas redirigidas: esa plata nunca pasa por la empresa, se la queda el
-- repartidor de mano del cliente, y hasta hoy nadie chequeaba que le hubiera llegado de verdad.
--   Confirmado: NULL = no contesto todavia | 1 = "si, la recibi" | 0 = "no me llego"
--   PideConfirmacion: solo los pagos nuevos se le preguntan; los viejos quedan como estan.
-- ⚠ Su respuesta NO mueve ningun numero: es un visto bueno, no una operacion.
-- ⚠ En PROD estos ALTER hay que correrlos a mano.
-- ─────────────────────────────────────────────────────────────────────────────
IF OBJECT_ID('Viajes_Pagos') IS NOT NULL AND COL_LENGTH('Viajes_Pagos','Confirmado') IS NULL
    ALTER TABLE Viajes_Pagos ADD Confirmado BIT NULL;
GO
IF OBJECT_ID('Viajes_Pagos') IS NOT NULL AND COL_LENGTH('Viajes_Pagos','ConfirmadoAt') IS NULL
    ALTER TABLE Viajes_Pagos ADD ConfirmadoAt DATETIME2 NULL;
GO
IF OBJECT_ID('Viajes_Pagos') IS NOT NULL AND COL_LENGTH('Viajes_Pagos','PideConfirmacion') IS NULL
    ALTER TABLE Viajes_Pagos ADD PideConfirmacion BIT NOT NULL DEFAULT 0;
GO
-- Historial: si dice "no me llego" y despues entra la plata, quedan las DOS respuestas.
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Viajes_PagoConfirmaciones')
BEGIN
    CREATE TABLE Viajes_PagoConfirmaciones (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        PagoId INT NOT NULL,
        Recibio BIT NOT NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_ViajesPagoConf_Pago FOREIGN KEY (PagoId) REFERENCES Viajes_Pagos(Id) ON DELETE CASCADE
    );
END
GO

-- ─────────────────────────────────────────────────────────────────────────────
-- 08/09/2026 — PRECIOS ESPECIALES POR CLIENTE.
-- Osmar: "algunos clientes tienen un precio pactado en productos puntuales, por ejemplo
-- Nucleo si compra vasos VT120 x bulto".
-- Hasta hoy el precio salia SOLO de (tipo de cliente x formato), y lo unico que se podia
-- hacer era pisarlo a mano en cada venta — y acordarse la proxima vez.
--   Una fila = un cliente + un producto + un FORMATO puntual (UNIT / BULTO / PACK_100 /
--   1KG / MEDIO / CUARTO). El formato importa: el pacto es "x bulto", no "el producto".
--   Precio: SIN IVA, igual que Cafe_Productos.PrecioBar / PrecioOtro.
--   Decision del usuario: el pactado MANDA siempre, aunque la lista quede mas barata.
-- ⚠ En PROD esta tabla hay que crearla a mano.
-- ─────────────────────────────────────────────────────────────────────────────
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_PreciosEspecialesCliente')
BEGIN
    CREATE TABLE Cafe_PreciosEspecialesCliente (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        ClienteId INT NOT NULL,
        ProductoId INT NOT NULL,
        Formato NVARCHAR(20) NOT NULL,
        Precio DECIMAL(18,2) NOT NULL,
        Notas NVARCHAR(300) NULL,
        IsActive BIT NOT NULL DEFAULT 1,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NULL,
        CreatedBy NVARCHAR(100) NULL,
        CONSTRAINT FK_CafePreciosEsp_Cliente FOREIGN KEY (ClienteId) REFERENCES Cafe_Clientes(Id) ON DELETE CASCADE,
        CONSTRAINT FK_CafePreciosEsp_Producto FOREIGN KEY (ProductoId) REFERENCES Cafe_Productos(Id) ON DELETE CASCADE
    );
    CREATE INDEX IX_CafePreciosEsp_Cliente ON Cafe_PreciosEspecialesCliente (ClienteId) WHERE IsActive = 1;
    CREATE UNIQUE INDEX UX_CafePreciosEsp_Cli_Prod_Fmt
        ON Cafe_PreciosEspecialesCliente (ClienteId, ProductoId, Formato) WHERE IsActive = 1;
END
GO
-- ─────────────────────────────────────────────────────────────────────────────
-- 09/09/2026 — COBRO REDIRIGIDO A UN PROVEEDOR.
-- Hasta hoy el redirigido solo podia terminar en un EMPLEADO (o en "la privada").
-- Osmar: "quiero poder pasarle plata a un proveedor".
--
--   Cafe_Proveedores.AceptaRedirigido: el tilde de la ficha. Sin esto habria que
--   elegir entre los 560 proveedores activos en cada cobranza. Ademas es un control:
--   la plata solo puede terminar en uno que el habilito a mano.
--
--   Cafe_CobranzasMedios.RedirigidoProveedorId: a que proveedor se le paso.
--   Cafe_CobranzasMedios.RedirigidoCompraId: contra que factura. NULL = "a cuenta"
--   (el caso normal HOY, porque todavia no carga las compras).
--
-- RedirigidoPagoId se reusa para el id del Cafe_PagosProveedor; se distingue por
-- RedirigidoDestino = 'proveedor'.
--
-- ⚠ Correr A MANO en PROD antes de publicar. Es idempotente y NO corta nada.
-- ─────────────────────────────────────────────────────────────────────────────
IF COL_LENGTH('Cafe_Proveedores','AceptaRedirigido') IS NULL
    ALTER TABLE Cafe_Proveedores ADD AceptaRedirigido BIT NOT NULL DEFAULT 0;
GO
IF COL_LENGTH('Cafe_CobranzasMedios','RedirigidoProveedorId') IS NULL
    ALTER TABLE Cafe_CobranzasMedios ADD RedirigidoProveedorId INT NULL;
GO
IF COL_LENGTH('Cafe_CobranzasMedios','RedirigidoCompraId') IS NULL
    ALTER TABLE Cafe_CobranzasMedios ADD RedirigidoCompraId INT NULL;
GO
-- ─────────────────────────────────────────────────────────────────────────────
-- 09/09/2026 — AVISO IMPORTANTE PARA DEPOSITO.
-- Osmar: "si Gaby escribe @ojo que les aparezca en la pantalla y les suene, que
-- lo tengan que ver si o si. Y yo, desde mi sesion, un boton que les de un zumbido".
--
--   Origen: 'mensaje' (lo disparo una palabra clave de Gaby) | 'boton' (lo mando la oficina).
--   VistoPor / VistoAt: quien lo vio y cuando. Es la vuelta que hoy no existe:
--   sin esto no hay forma de saber si el mensaje se leyo o quedo enterrado.
--
-- ⚠ Correr A MANO en PROD antes de publicar. Idempotente y NO corta nada.
-- ─────────────────────────────────────────────────────────────────────────────
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='WhatsApp_AvisosDeposito')
BEGIN
    CREATE TABLE WhatsApp_AvisosDeposito (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Numero NVARCHAR(60) NULL,
        LineaPhoneId NVARCHAR(60) NULL,
        Titulo NVARCHAR(120) NOT NULL,
        Texto NVARCHAR(1000) NOT NULL,
        Origen NVARCHAR(20) NOT NULL,
        CreadoPor NVARCHAR(100) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        VistoPor NVARCHAR(100) NULL,
        VistoAt DATETIME2 NULL
    );
    CREATE INDEX IX_WaAvisosDeposito_Pendientes ON WhatsApp_AvisosDeposito (CreatedAt) WHERE VistoAt IS NULL;
END
GO

-- ─────────────────────────────────────────────────────────────────────────────
-- 2026-09-09 · INDICE de la tabla de mensajes de WhatsApp (la mas grande del sistema).
-- El problema: la lista de chats se arma agrupando la tabla ENTERA por (Numero + Linea)
-- y sacando el ultimo mensaje de cada grupo; y abrir un chat pide sus mensajes ordenados
-- por fecha. Sin indice, las dos cosas leian la tabla completa cada vez. La pantalla de
-- la compu ademas repetia las dos cada 10 segundos: de ahi que "el WhatsApp va lento".
-- Este indice le da el orden ya hecho a las dos consultas.
-- NO incluye Cuerpo a proposito (es texto libre sin tope): incluirlo duplicaria en disco
-- todos los mensajes de la historia para ganar muy poco.
-- ⚠ Correr A MANO en PROD. Idempotente, se hace en caliente y NO corta nada.
-- ─────────────────────────────────────────────────────────────────────────────
IF EXISTS (SELECT 1 FROM sys.tables WHERE name='WhatsApp_TwilioMensajes')
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_WaMensajes_NumLinea_Fecha'
                     AND object_id=OBJECT_ID('WhatsApp_TwilioMensajes'))
    CREATE NONCLUSTERED INDEX IX_WaMensajes_NumLinea_Fecha
        ON WhatsApp_TwilioMensajes (Numero, LineaPhoneId, CreatedAt DESC)
        INCLUDE (Direccion);
GO
-- ─────────────────────────────────────────────────────────────────────────────
-- 09/09/2026 — El costo en DOLARES guardaba solo 2 decimales y para productos
-- de centavos eso rompe la cuenta.
--
-- Medido en PROD: VT120 ($41), VT180 ($46) y VT240 ($52) quedaron los TRES en
-- US$ 0,03 — el mismo numero para tres productos distintos. Al volver a pesos,
-- 0,03 x 1530 = $45,90 contra los $41 reales del VT120: 12% de error solo por
-- el redondeo.
--
-- Peor: el aviso de "dolar desactualizado" salta al 15% de desvio, y el error
-- del redondeo en estos productos llega al 18%. O sea que el aviso podia
-- prenderse (o quedarse callado) por el redondeo, no por el precio.
--
-- 6 decimales: US$ 0,026797 x 1530 = $41,00 exacto.
-- La COTIZACION queda en 2 decimales: un dolar a 1530,00 no necesita mas.
--
-- ⚠ Correr A MANO en PROD. Ampliar la precision NO pierde datos y NO corta nada.
-- ─────────────────────────────────────────────────────────────────────────────
IF EXISTS (SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id=c.user_type_id
           WHERE c.object_id=OBJECT_ID('Cafe_Productos') AND c.name='CostoUsd' AND c.scale < 6)
    ALTER TABLE Cafe_Productos ALTER COLUMN CostoUsd DECIMAL(18,6) NULL;
GO
-- ─────────────────────────────────────────────────────────────────────────────
-- 10/09/2026 — El stock que se le manda a MeLi se marcaba POR PRODUCTO, no por publicacion.
--
-- El problema, medido en PROD el 10/09: el cesto C1924NEG (producto 373) tiene 72 unidades
-- en el sistema, pero en MeLi sus publicaciones decian 5, 12, 12 y 72. MercadoLibre le resta
-- 1 a SU contador por cada venta, y nosotros solo le mandamos el numero real cuando cambia el
-- stock del producto aca. Hasta ahi, esperable.
--
-- Lo que lo hacia permanente: al mandar el stock de UNA sola publicacion, el codigo marcaba
-- Cafe_Productos.LastPushedToMeli del producto entero. El job de respaldo (cada 15 min) busca
-- productos con StockChangedAt > LastPushedToMeli, veia el producto marcado, y NO volvia a
-- mirar a las publicaciones hermanas que habian quedado sin mandar. Quedaban desfasadas para
-- siempre, hasta que alguien tocara el stock del producto otra vez.
--
-- El arreglo necesita saber, publicacion por publicacion, cuando se le mando el stock.
--
-- El relleno inicial corre UNA sola vez (adentro del IF que crea la columna): hereda la fecha
-- del producto, asi el dia que se publica esto el job NO sale a pushear 6.000 publicaciones
-- de golpe. Las desfasadas se emparejan aparte, a mano y mirando la lista.
--
-- ⚠ Correr A MANO en PROD. Agregar una columna vacia NO pierde datos y NO corta nada.
-- ─────────────────────────────────────────────────────────────────────────────
IF COL_LENGTH('MeliItems','LastStockPushedAt') IS NULL
BEGIN
    ALTER TABLE MeliItems ADD LastStockPushedAt DATETIME2 NULL;

    -- Relleno inicial: la fecha mas nueva entre el producto linkeado directo y los componentes.
    EXEC('
    WITH UltimoPorItem AS (
        SELECT mi.MeliItemId, MAX(p.LastPushedToMeli) AS Ultimo
          FROM MeliItems mi
          JOIN Cafe_Productos p ON p.Id = mi.CafeProductoId
         WHERE p.LastPushedToMeli IS NOT NULL
         GROUP BY mi.MeliItemId
        UNION ALL
        SELECT mc.MeliItemId, MAX(p.LastPushedToMeli) AS Ultimo
          FROM MeliItemComponentes mc
          JOIN Cafe_Productos p ON p.Id = mc.CafeProductoId
         WHERE p.LastPushedToMeli IS NOT NULL
         GROUP BY mc.MeliItemId
    )
    UPDATE mi
       SET LastStockPushedAt = x.Ultimo
      FROM MeliItems mi
      JOIN (SELECT MeliItemId, MAX(Ultimo) AS Ultimo FROM UltimoPorItem GROUP BY MeliItemId) x
        ON x.MeliItemId = mi.MeliItemId;
    ');
END
GO

-- ============================================================
-- 2026-09-10: ALQUILER POR VARIOS DIAS
-- El primer dia se cobra entero y cada dia extra a un porcentaje (por default 50%).
-- El FLETE no se multiplica: va una sola vez, sean 1 o 5 dias.
--
-- Los dias NO se deducen de FechaEntrega/FechaRetiro: esas son logistica nuestra (cuando
-- conviene dejar y retirar el equipo) y no tienen nada que ver con lo que se le cobra al
-- cliente. Los dias cobrados son un numero aparte que se elige a mano, y arranca en 1.
-- ============================================================

IF COL_LENGTH('Alq_Cotizaciones','Dias') IS NULL
    ALTER TABLE Alq_Cotizaciones ADD Dias INT NOT NULL CONSTRAINT DF_AlqCotizaciones_Dias DEFAULT 1 WITH VALUES;
GO

IF COL_LENGTH('Alq_Reservas','Dias') IS NULL
    ALTER TABLE Alq_Reservas ADD Dias INT NOT NULL CONSTRAINT DF_AlqReservas_Dias DEFAULT 1 WITH VALUES;
GO

-- El tilde por renglon. Arranca en 1 (se multiplica) para TODOS, que es lo correcto para un
-- equipo. El flete lo marca en 0 quien arma la reserva: al pasar un presupuesto ya entra
-- destildado solo (AlqReservas.razor::AplicarCotizacionAsync), y a mano se destilda con el tilde.
--
-- 2026-09-11: ACA HABIA un UPDATE que apagaba el multiplicador en TODOS los renglones de texto
-- libre que ya existian, dando por hecho que "texto libre = flete". En la base de produccion es
-- al reves: los 3 renglones a mano que hay son EQUIPOS de verdad (banquetas negras, un mantel,
-- un contenedor), y apagarselos los habria cobrado por 1 dia aunque el alquiler fuera de 5.
-- Fletes cargados como renglon no habia ninguno. Se saco: el default 1 ya es el correcto.
IF COL_LENGTH('Alq_ReservaItems','MultiplicaPorDias') IS NULL
    ALTER TABLE Alq_ReservaItems ADD MultiplicaPorDias BIT NOT NULL CONSTRAINT DF_AlqReservaItems_MultDias DEFAULT 1 WITH VALUES;
GO

-- El porcentaje del dia extra, editable desde Alquileres -> Equipos. 50 = mitad de precio.
IF NOT EXISTS (SELECT 1 FROM AppSettings WHERE [Key] = 'alq.dias.porcentaje')
    INSERT INTO AppSettings ([Key], [Value]) VALUES ('alq.dias.porcentaje', '50');
GO

-- ============================================================
-- 2026-09-14: los cobros de ALQUILER del repartidor se procesan igual que los de VENTAS.
-- "Procesar cobranza ->" abre la cobranza de Tesoreria con la reserva tildada: sale recibo y la
-- plata entra a la caja Efectivo. Esta columna guarda que cobranza se hizo con cada cobro
-- (espejo de Cafe_CobranzasPendientes.CobranzaCreadaId). Null = aprobado con el boton viejo.
-- ============================================================
IF COL_LENGTH('Alq_CobranzasPendientes','CobranzaCreadaId') IS NULL
    ALTER TABLE Alq_CobranzasPendientes ADD CobranzaCreadaId INT NULL;
GO

-- ============================================================
-- 2026-09-17: CUENTA CORRIENTE DE PROVEEDORES.
-- La deuda OFICIAL sale de las facturas de AFIP (ContadoraComprobantes, Naturaleza='COMPRA'),
-- que el robot baja solo. La NO OFICIAL (cotizaciones que le pasan los proveedores) se carga a
-- mano en Cafe_ProveedorDeudas, sin productos: el stock se carga aparte y no se toca.
-- Solo cuentan los proveedores con el tilde, y desde la fecha en que se tildaron: lo anterior se
-- da por pagado y lo que se debia ese dia se carga como SALDO_INICIAL.
-- Los pagos siguen siendo Cafe_PagosProveedor (descuentan de la caja); cada renglon imputado dice
-- si fue contra una factura de AFIP, una deuda de la tabla nueva o "a cuenta".
-- ============================================================
IF COL_LENGTH('Cafe_Proveedores','CuentaCorriente') IS NULL
    ALTER TABLE Cafe_Proveedores ADD CuentaCorriente BIT NOT NULL CONSTRAINT DF_CafeProveedores_CtaCte DEFAULT 0 WITH VALUES;
GO
IF COL_LENGTH('Cafe_Proveedores','CuentaCorrienteDesde') IS NULL
    ALTER TABLE Cafe_Proveedores ADD CuentaCorrienteDesde DATETIME2 NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_ProveedorDeudas')
BEGIN
    CREATE TABLE Cafe_ProveedorDeudas (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        ProveedorId INT NOT NULL,
        Tipo NVARCHAR(20) NOT NULL,              -- COTIZACION | SALDO_INICIAL
        Oficial BIT NOT NULL CONSTRAINT DF_CafeProvDeudas_Oficial DEFAULT 0,
        Fecha DATETIME2 NOT NULL,                -- dia argentino, sin hora
        Numero NVARCHAR(50) NULL,
        Importe DECIMAL(18,2) NOT NULL,
        Observaciones NVARCHAR(500) NULL,
        ArchivoPath NVARCHAR(500) NULL,
        ArchivoNombre NVARCHAR(200) NULL,
        Estado NVARCHAR(20) NOT NULL CONSTRAINT DF_CafeProvDeudas_Estado DEFAULT 'VIGENTE',
        Operador NVARCHAR(100) NULL,
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_CafeProvDeudas_Created DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT FK_CafeProvDeudas_Proveedor FOREIGN KEY (ProveedorId) REFERENCES Cafe_Proveedores(Id)
    );
    CREATE INDEX IX_CafeProvDeudas_Prov ON Cafe_ProveedorDeudas(ProveedorId);
END
GO
IF COL_LENGTH('Cafe_PagosProveedorComprobantes','AfipIdComprobante') IS NULL
    ALTER TABLE Cafe_PagosProveedorComprobantes ADD AfipIdComprobante NVARCHAR(40) NULL;
GO
IF COL_LENGTH('Cafe_PagosProveedorComprobantes','DeudaId') IS NULL
    ALTER TABLE Cafe_PagosProveedorComprobantes ADD DeudaId INT NULL;
GO
IF COL_LENGTH('Cafe_PagosProveedor','ExtractoMovId') IS NULL
    ALTER TABLE Cafe_PagosProveedor ADD ExtractoMovId INT NULL;
GO
-- 2026-10-20: pagar a un proveedor con un e-cheq PROPIO (Cafe_ChequesBanco Tipo=EMITIDO). La
-- factura queda paga el dia que se le da el cheque; la caja del banco baja recien cuando el banco
-- lo debita (Estado=Pagado).
IF COL_LENGTH('Cafe_PagosProveedorMedios','ChequeBancoId') IS NULL
    ALTER TABLE Cafe_PagosProveedorMedios ADD ChequeBancoId INT NULL;
GO

-- ============================================================
-- 2026-09-17 — SESIONES ABIERTAS (ver quien esta adentro y poder echarlo)
-- Cada pase (JWT) lleva un numero unico (Jti) que apunta a una fila de aca. En cada pedido se
-- chequea que la fila siga viva, asi que "Cerrar sesion" hace efecto en segundos.
-- Una fila por (persona, aparato): volver a entrar desde la misma compu reusa la fila.
-- ============================================================
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Users_Sesiones')
BEGIN
    CREATE TABLE Users_Sesiones (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Jti NVARCHAR(40) NOT NULL,
        UserId INT NULL,                          -- NULL en las sesiones de huella del celu
        Nombre NVARCHAR(100) NOT NULL,
        Tipo NVARCHAR(10) NOT NULL CONSTRAINT DF_UsersSesiones_Tipo DEFAULT 'WEB',  -- WEB | HUELLA
        UserAgent NVARCHAR(400) NULL,
        Dispositivo NVARCHAR(80) NOT NULL CONSTRAINT DF_UsersSesiones_Disp DEFAULT '',
        Huella NVARCHAR(80) NOT NULL CONSTRAINT DF_UsersSesiones_Huella DEFAULT '',
        Apodo NVARCHAR(80) NULL,
        IpCreacion NVARCHAR(60) NULL,
        IpUltima NVARCHAR(60) NULL,
        AparatoNuevo BIT NOT NULL CONSTRAINT DF_UsersSesiones_Nuevo DEFAULT 0,
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_UsersSesiones_Created DEFAULT SYSUTCDATETIME(),
        ExpiraAt DATETIME2 NOT NULL,
        UltimaActividadAt DATETIME2 NOT NULL CONSTRAINT DF_UsersSesiones_UltAct DEFAULT SYSUTCDATETIME(),
        CerradaAt DATETIME2 NULL,
        CerradaPor NVARCHAR(100) NULL,
        CerradaMotivo NVARCHAR(120) NULL
    );
    CREATE UNIQUE INDEX UX_UsersSesiones_Jti ON Users_Sesiones(Jti);
    CREATE INDEX IX_UsersSesiones_User ON Users_Sesiones(UserId, CerradaAt);
END
GO

-- ============================================================
-- 2026-09-17 — HISTORIAL DE ENTRADAS
-- Users_Sesiones muestra el estado de AHORA (un renglon por aparato). Esta tabla guarda la
-- HISTORIA: cada vez que alguien entro. Pedido del dueno: "si entro 5 veces, quiero ver mis 5".
-- ============================================================
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Users_SesionesEntradas')
BEGIN
    CREATE TABLE Users_SesionesEntradas (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        SesionId INT NOT NULL,
        Nombre NVARCHAR(100) NOT NULL,
        CuandoAt DATETIME2 NOT NULL CONSTRAINT DF_UsersSesEntradas_Cuando DEFAULT SYSUTCDATETIME(),
        Ip NVARCHAR(60) NULL,
        Tipo NVARCHAR(10) NOT NULL CONSTRAINT DF_UsersSesEntradas_Tipo DEFAULT 'WEB'
    );
    CREATE INDEX IX_UsersSesEntradas_Sesion ON Users_SesionesEntradas(SesionId, CuandoAt);
END
GO
-- La ULTIMA vez que entro desde ese aparato. Antes la pantalla mostraba CreatedAt y decia "Entro",
-- pero CreatedAt es la PRIMERA vez que se vio el aparato: alguien que entraba hoy veia una fecha
-- de hace dias. Las filas viejas arrancan con su CreatedAt, que es lo mas cercano a la verdad.
IF COL_LENGTH('Users_Sesiones','UltimaEntradaAt') IS NULL
BEGIN
    ALTER TABLE Users_Sesiones ADD UltimaEntradaAt DATETIME2 NULL;
END
GO
UPDATE Users_Sesiones SET UltimaEntradaAt = CreatedAt WHERE UltimaEntradaAt IS NULL;
GO
IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID('Users_Sesiones') AND name='UltimaEntradaAt' AND is_nullable=1)
    ALTER TABLE Users_Sesiones ALTER COLUMN UltimaEntradaAt DATETIME2 NOT NULL;
GO

-- ============================================================
-- 2026-09-17: VER POR DONDE VA CADA REPARTIDOR ("Por donde van").
-- Lo pidio Gabriel. El celu del repartidor manda su ubicacion cada 15 minutos y
-- cada vez que toca la pantalla (abre sus pedidos, marca una entrega, escanea un QR).
-- En el mapa de la oficina, un boton apagado por default muestra donde esta cada uno
-- y por donde fue hoy. Solo manda el que tiene SeguirUbicacion=1 (lo prende la oficina
-- en Administracion -> Repartidores). Los puntos de mas de 30 dias se borran solos.
-- ============================================================
IF COL_LENGTH('Cafe_Repartidores','SeguirUbicacion') IS NULL
    ALTER TABLE Cafe_Repartidores ADD SeguirUbicacion BIT NOT NULL CONSTRAINT DF_CafeRepartidores_SeguirUbic DEFAULT 0 WITH VALUES;
GO

IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_RepartidorUbicaciones')
BEGIN
    CREATE TABLE Cafe_RepartidorUbicaciones (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        RepartidorId INT NOT NULL,
        Lat DECIMAL(9,6) NOT NULL,
        Lng DECIMAL(9,6) NOT NULL,
        Accuracy INT NULL,                       -- precision en metros que informa el celu
        Fuente NVARCHAR(20) NULL,                -- auto | apertura | entrega | escaneo
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_CafeRepUbic_Created DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_CafeRepUbic_Repartidor FOREIGN KEY (RepartidorId) REFERENCES Cafe_Repartidores(Id)
    );
    CREATE INDEX IX_CafeRepUbic_Rep_Fecha ON Cafe_RepartidorUbicaciones(RepartidorId, CreatedAt);
END
GO

-- ============================================================
-- 2026-09-18 — ULTIMA VEZ QUE CADA REPARTIDOR ABRIO SU LINK
-- Los repartidores entran por link, sin clave: no aparecen en Sesiones abiertas. Esto es lo
-- unico que dice si su link se esta usando, y desde que aparato.
-- ============================================================
IF COL_LENGTH('Cafe_Repartidores','UltimoUsoAt') IS NULL
    ALTER TABLE Cafe_Repartidores ADD UltimoUsoAt DATETIME2 NULL;
GO
IF COL_LENGTH('Cafe_Repartidores','UltimoUsoAparato') IS NULL
    ALTER TABLE Cafe_Repartidores ADD UltimoUsoAparato NVARCHAR(80) NULL;
GO
IF COL_LENGTH('Cafe_Repartidores','UltimoUsoIp') IS NULL
    ALTER TABLE Cafe_Repartidores ADD UltimoUsoIp NVARCHAR(60) NULL;
GO
-- 2026-09-24: hora en que se imprimio la etiqueta de envio MeLi (sistema o historial de MeLi)
IF COL_LENGTH('MeliOrders','EtiquetaImpresaAt') IS NULL
    ALTER TABLE MeliOrders ADD EtiquetaImpresaAt DATETIME2 NULL;
GO
GO
-- ============================================================
-- 2026-09-24 — UBICACION DE LOS PRODUCTOS EN EL DEPOSITO
-- Primero la PLANTA (PB / P1 / OTRO), despues una ZONA corta opcional (ej. TOST = Tostadero).
-- Se carga de a poco, a mano. Mas adelante se agregan pasillo y estante sin rehacer lo cargado.
-- "Dudosa" = alguien fue a buscarlo y no estaba ahi.
-- ============================================================
IF COL_LENGTH('Cafe_Productos','UbicacionPlanta') IS NULL
    ALTER TABLE Cafe_Productos ADD UbicacionPlanta NVARCHAR(10) NULL;
GO
IF COL_LENGTH('Cafe_Productos','UbicacionZona') IS NULL
    ALTER TABLE Cafe_Productos ADD UbicacionZona NVARCHAR(30) NULL;
GO
IF COL_LENGTH('Cafe_Productos','UbicacionAt') IS NULL
    ALTER TABLE Cafe_Productos ADD UbicacionAt DATETIME2 NULL;
GO
IF COL_LENGTH('Cafe_Productos','UbicacionPor') IS NULL
    ALTER TABLE Cafe_Productos ADD UbicacionPor NVARCHAR(100) NULL;
GO
IF COL_LENGTH('Cafe_Productos','UbicacionDudosaAt') IS NULL
    ALTER TABLE Cafe_Productos ADD UbicacionDudosaAt DATETIME2 NULL;
GO
IF COL_LENGTH('Cafe_Productos','UbicacionDudosaPor') IS NULL
    ALTER TABLE Cafe_Productos ADD UbicacionDudosaPor NVARCHAR(100) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_UbicacionZonas')
BEGIN
    CREATE TABLE Cafe_UbicacionZonas (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Planta NVARCHAR(10) NOT NULL,
        Codigo NVARCHAR(30) NOT NULL,          -- lo que se ve en etiquetas y en el celu: TOST
        Nombre NVARCHAR(100) NULL,             -- el nombre largo: Tostadero
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_CafeUbicZonas_Created DEFAULT SYSUTCDATETIME(),
        CONSTRAINT UQ_CafeUbicZonas_Planta_Codigo UNIQUE (Planta, Codigo)
    );
END
GO

-- 2026-09-26: REDIRIGIDAS por WhatsApp ("redi" a la línea FRIKAF) → bolsita de Cobranzas a aprobar.
IF EXISTS (SELECT 1 FROM sys.tables WHERE name='PagosMovil_WaAutorizados')
   AND NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID('PagosMovil_WaAutorizados') AND name='SoloRedirigida')
    ALTER TABLE PagosMovil_WaAutorizados ADD SoloRedirigida BIT NOT NULL CONSTRAINT DF_PagosMovilWaAut_SoloRedi DEFAULT 0;
GO
IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name='Cafe_RedirigidasPendientes')
CREATE TABLE Cafe_RedirigidasPendientes (
    Id INT IDENTITY(1,1) PRIMARY KEY,
    Estado NVARCHAR(20) NOT NULL DEFAULT N'BORRADOR',   -- BORRADOR | PENDIENTE | APROBADA | RECHAZADA
    Paso NVARCHAR(20) NULL,
    ExpiraAt DATETIME2 NULL,
    ClienteId INT NULL,
    ClienteTexto NVARCHAR(200) NULL,
    RecibeTipo NVARCHAR(15) NULL,                       -- EMPLEADO | PROVEEDOR | PRIVADA | TEXTO
    EmpleadoId INT NULL,
    ProveedorId INT NULL,
    RecibeTexto NVARCHAR(200) NULL,
    Destino NVARCHAR(15) NULL,                          -- viajes | sueldo
    Importe DECIMAL(18,2) NOT NULL DEFAULT 0,
    EnviadoPor NVARCHAR(80) NULL,
    EnviadoNumero NVARCHAR(60) NULL,
    CobranzaCreadaId INT NULL,
    RechazadaMotivo NVARCHAR(200) NULL,
    RevisadaPor NVARCHAR(120) NULL,
    RevisadaAt DATETIME2 NULL,
    CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    UpdatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT FK_RediPend_Cliente FOREIGN KEY (ClienteId) REFERENCES Cafe_Clientes(Id)
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name='Cafe_RedirigidasPendientesAdjuntos')
CREATE TABLE Cafe_RedirigidasPendientesAdjuntos (
    Id INT IDENTITY(1,1) PRIMARY KEY,
    PendienteId INT NOT NULL,
    StoredFilename NVARCHAR(200) NOT NULL,              -- archivo en /data/whatsapp-uploads
    NombreOriginal NVARCHAR(260) NOT NULL,
    MimeType NVARCHAR(120) NULL,
    Tamano BIGINT NOT NULL DEFAULT 0,
    CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT FK_RediPendAdj_Pend FOREIGN KEY (PendienteId) REFERENCES Cafe_RedirigidasPendientes(Id)
);
GO
-- 2026-09-26: redirigida SIMPLE: el mensaje que escribieron por WhatsApp (cliente y receptor se eligen en la PC)
IF EXISTS (SELECT 1 FROM sys.tables WHERE name='Cafe_RedirigidasPendientes')
   AND NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID('Cafe_RedirigidasPendientes') AND name='Mensaje')
    ALTER TABLE Cafe_RedirigidasPendientes ADD Mensaje NVARCHAR(1000) NULL;
GO

-- 2026-09-28: cuánto deja cada venta de MeLi, según el pago de Mercado Pago (lo completa MeliOrderFinanzasService)
IF COL_LENGTH('MeliOrders','MpPaymentId') IS NULL ALTER TABLE MeliOrders ADD MpPaymentId BIGINT NULL;
IF COL_LENGTH('MeliOrders','FinComision') IS NULL ALTER TABLE MeliOrders ADD FinComision DECIMAL(18,2) NULL;
IF COL_LENGTH('MeliOrders','FinEnvio') IS NULL ALTER TABLE MeliOrders ADD FinEnvio DECIMAL(18,2) NULL;
IF COL_LENGTH('MeliOrders','FinRetenciones') IS NULL ALTER TABLE MeliOrders ADD FinRetenciones DECIMAL(18,2) NULL;
IF COL_LENGTH('MeliOrders','FinOtros') IS NULL ALTER TABLE MeliOrders ADD FinOtros DECIMAL(18,2) NULL;
IF COL_LENGTH('MeliOrders','FinNeto') IS NULL ALTER TABLE MeliOrders ADD FinNeto DECIMAL(18,2) NULL;
IF COL_LENGTH('MeliOrders','FinConsultadoAt') IS NULL ALTER TABLE MeliOrders ADD FinConsultadoAt DATETIME2 NULL;
GO

-- 2026-09-29: café tercerizado (no suma a kilos vendidos) + precio propio de ½ y ¼ kg.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'Tercerizado' AND Object_ID = Object_ID('Cafe_Productos'))
    ALTER TABLE Cafe_Productos ADD Tercerizado BIT NOT NULL DEFAULT 0;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'PrecioMedioKg' AND Object_ID = Object_ID('Cafe_Productos'))
    ALTER TABLE Cafe_Productos ADD PrecioMedioKg DECIMAL(18,2) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'PrecioCuartoKg' AND Object_ID = Object_ID('Cafe_Productos'))
    ALTER TABLE Cafe_Productos ADD PrecioCuartoKg DECIMAL(18,2) NULL;
GO

-- 2026-09-29: molienda y envase fijos por café (ej. FT: MOLIDO FILTRO + NEGRO).
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'MoliendaFija' AND Object_ID = Object_ID('Cafe_Productos'))
    ALTER TABLE Cafe_Productos ADD MoliendaFija NVARCHAR(60) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'EnvaseFijo' AND Object_ID = Object_ID('Cafe_Productos'))
    ALTER TABLE Cafe_Productos ADD EnvaseFijo NVARCHAR(20) NULL;
GO
-- ─────────────────────────────────────────────────────────────────────────────
-- 29/09/2026 — PLAN DE BONIFICACION POR CLIENTE (Nucleo).
-- Cada 5 kg de F1 pagados en una venta -> 1 caja D401 bonificada, y a fin de mes
-- el 10% de los kg de F1 del mes en kg de F1 (redondeado para arriba, editable).
-- Lo bonificado (renglon con 100% de descuento) NO suma kg.
-- Cafe_BonificacionesMes guarda solo los meses que se cambiaron a mano.
-- ─────────────────────────────────────────────────────────────────────────────
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_PlanesBonificacion')
BEGIN
    CREATE TABLE Cafe_PlanesBonificacion (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        ClienteId INT NOT NULL,
        Activo BIT NOT NULL DEFAULT 1,
        ProductoKgId INT NOT NULL,
        KgPorRegalo DECIMAL(18,3) NOT NULL DEFAULT 5,
        ProductoRegaloId INT NULL,
        CantidadRegalo INT NOT NULL DEFAULT 1,
        PctMensual DECIMAL(5,2) NOT NULL DEFAULT 10,
        Desde DATETIME2 NOT NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NULL,
        UpdatedBy NVARCHAR(100) NULL,
        CONSTRAINT FK_CafePlanesBonif_Cliente FOREIGN KEY (ClienteId) REFERENCES Cafe_Clientes(Id) ON DELETE CASCADE
    );
    CREATE UNIQUE INDEX UX_CafePlanesBonif_Cliente ON Cafe_PlanesBonificacion (ClienteId);
END
GO
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_BonificacionesMes')
BEGIN
    CREATE TABLE Cafe_BonificacionesMes (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        ClienteId INT NOT NULL,
        Anio INT NOT NULL,
        Mes INT NOT NULL,
        KgOtorgado DECIMAL(18,3) NOT NULL,
        Nota NVARCHAR(300) NULL,
        UpdatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        UpdatedBy NVARCHAR(100) NULL,
        CONSTRAINT FK_CafeBonifMes_Cliente FOREIGN KEY (ClienteId) REFERENCES Cafe_Clientes(Id) ON DELETE CASCADE
    );
    CREATE UNIQUE INDEX UX_CafeBonifMes_Cli_Mes ON Cafe_BonificacionesMes (ClienteId, Anio, Mes);
END
GO
-- 29/09/2026 (2) — AVISOS POR WHATSAPP A LOS INTERNOS (Gabriel):
--   * en cada venta de un cliente con plan de bonificacion: lo que lleva + la bonificacion.
--   * lo que debe un cliente, programado desde la ficha (una vez / semanal / mensual).
--   A quien: Auto_Destinatarios ("bonif-venta:{clienteId}" / "deuda-cli:{avisoId}").
--   WhatsApp_MensajesProgramados.EsperarVentana: si la persona no escribio en 24 hs, el
--   mensaje queda esperando en vez de fallar.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'AvisarEnCadaVenta' AND Object_ID = Object_ID('Cafe_PlanesBonificacion'))
    ALTER TABLE Cafe_PlanesBonificacion ADD AvisarEnCadaVenta BIT NOT NULL CONSTRAINT DF_CafePlanesBonif_Avisar DEFAULT 0;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'EsperarVentana' AND Object_ID = Object_ID('WhatsApp_MensajesProgramados'))
    ALTER TABLE WhatsApp_MensajesProgramados ADD EsperarVentana BIT NOT NULL CONSTRAINT DF_WaProg_EsperarVentana DEFAULT 0;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'Origen' AND Object_ID = Object_ID('WhatsApp_MensajesProgramados'))
    ALTER TABLE WhatsApp_MensajesProgramados ADD Origen NVARCHAR(60) NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_AvisosDeuda')
BEGIN
    CREATE TABLE Cafe_AvisosDeuda (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        ClienteId INT NOT NULL,
        Frecuencia NVARCHAR(10) NOT NULL,
        Fecha DATETIME2 NULL,
        DiaSemana INT NULL,
        DiaMes INT NULL,
        HoraMin INT NOT NULL DEFAULT 600,
        ProximoEnvio DATETIME2 NULL,
        Activo BIT NOT NULL DEFAULT 1,
        UltimoEnvioAt DATETIME2 NULL,
        UltimoResultado NVARCHAR(400) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        CreatedBy NVARCHAR(100) NULL,
        CONSTRAINT FK_CafeAvisosDeuda_Cliente FOREIGN KEY (ClienteId) REFERENCES Cafe_Clientes(Id) ON DELETE CASCADE
    );
    CREATE INDEX IX_CafeAvisosDeuda_Cliente ON Cafe_AvisosDeuda (ClienteId);
END
GO
-- 2026-09-30: respaldo automático de todos los comprobantes en Google Drive.
-- Una fila por comprobante subido (Tipo + EntidadId único). Ver Models/DriveRespaldo.cs.
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Drive_Respaldos')
BEGIN
    CREATE TABLE Drive_Respaldos (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Tipo NVARCHAR(20) NOT NULL,
        EntidadId INT NOT NULL,
        DriveFileId NVARCHAR(200) NULL,
        NombreArchivo NVARCHAR(260) NULL,
        Carpeta NVARCHAR(200) NULL,
        MarcaSubida DATETIME2 NULL,
        SubidoAt DATETIME2 NULL,
        UltimoError NVARCHAR(1000) NULL,
        Intentos INT NOT NULL DEFAULT 0,
        UltimoIntentoAt DATETIME2 NULL
    );
    CREATE UNIQUE INDEX UX_DriveRespaldos_TipoEntidad ON Drive_Respaldos (Tipo, EntidadId);
END
GO
-- 2026-10-05: me1 — códigos postales que se dejan de ofrecer + ubicación de localidades para el mapa
-- + registro de cada tarifario enviado a MeLi por API. Ver Models/Me1CodigoPostal.cs.
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Me1_CpExcluidos')
BEGIN
    CREATE TABLE Me1_CpExcluidos (
        Cp INT NOT NULL PRIMARY KEY,
        ExcluidoAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        ExcluidoPor NVARCHAR(100) NULL
    );
END
GO
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Me1_LocalidadUbicaciones')
BEGIN
    CREATE TABLE Me1_LocalidadUbicaciones (
        Clave NVARCHAR(150) NOT NULL PRIMARY KEY,
        Lat DECIMAL(9,6) NULL,
        Lng DECIMAL(9,6) NULL,
        Encontrado BIT NOT NULL DEFAULT 0,
        BuscadoAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
    );
END
GO
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Me1_TarifaEnvios')
BEGIN
    CREATE TABLE Me1_TarifaEnvios (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        MeliUserId BIGINT NOT NULL,
        Cuenta NVARCHAR(100) NULL,
        ResourceId NVARCHAR(100) NULL,
        Estado NVARCHAR(30) NOT NULL DEFAULT 'enviado',
        Detalle NVARCHAR(2000) NULL,
        CantidadCps INT NOT NULL DEFAULT 0,
        EnviadoAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        EnviadoPor NVARCHAR(100) NULL,
        ActualizadoAt DATETIME2 NULL
    );
    CREATE INDEX IX_Me1TarifaEnvios_Resource ON Me1_TarifaEnvios (ResourceId);
END
GO
-- 2026-10-05: me1 — precio especial por CP, precio por zona editable y km por calle desde el depósito.
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Me1_CpPrecios')
BEGIN
    CREATE TABLE Me1_CpPrecios (
        Cp INT NOT NULL PRIMARY KEY,
        Precio DECIMAL(18,2) NOT NULL,
        CambiadoAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        CambiadoPor NVARCHAR(100) NULL
    );
END
GO
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Me1_ZonaPrecios')
BEGIN
    CREATE TABLE Me1_ZonaPrecios (
        ZonaId NVARCHAR(30) NOT NULL PRIMARY KEY,
        Precio DECIMAL(18,2) NOT NULL,
        CambiadoAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        CambiadoPor NVARCHAR(100) NULL
    );
END
GO
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Me1_CpDistancias')
BEGIN
    CREATE TABLE Me1_CpDistancias (
        Cp INT NOT NULL PRIMARY KEY,
        Metros INT NULL,
        Segundos INT NULL,
        DepositoLat DECIMAL(9,6) NOT NULL,
        DepositoLng DECIMAL(9,6) NOT NULL,
        CalculadoAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
    );
END
GO
-- 2026-10-06: Cafe_Ventas.LeyendaMaquinas — renglones de las máquinas del cliente (comodato / financiada)
-- que el operador tildó "que salga en el comprobante" en Nueva Venta. Foto del texto del momento; sale en el PDF.
IF COL_LENGTH('Cafe_Ventas','LeyendaMaquinas') IS NULL
    ALTER TABLE Cafe_Ventas ADD LeyendaMaquinas NVARCHAR(1000) NULL;
GO

-- ============================================================================
-- 2026-10-06: el pago de la cuota de una MAQUINA FINANCIADA entra como cobranza comun (caja +
-- recibo), igual que las señas de alquiler. La imputacion puede apuntar a una maquina (ComodatoId).
-- Maquina en dolares: Importe va SIEMPRE en pesos (asi todos los totales siguen en pesos) y
-- ImporteUsd guarda los dolares aplicados. Caja nueva "Dólares (efectivo)": el medio guarda
-- Importe en pesos + ImporteUsd + CotizacionUsd (el dolar del dia).
-- ============================================================================
IF COL_LENGTH('Cafe_CobranzasComprobantes','ComodatoId') IS NULL
    ALTER TABLE Cafe_CobranzasComprobantes ADD ComodatoId INT NULL;
GO
IF COL_LENGTH('Cafe_CobranzasComprobantes','ImporteUsd') IS NULL
    ALTER TABLE Cafe_CobranzasComprobantes ADD ImporteUsd DECIMAL(18,2) NULL;
GO
IF COL_LENGTH('Cafe_CobranzasComprobantes','ComodatoId') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_CafeCobranzasComprobantes_Comodato')
    CREATE INDEX IX_CafeCobranzasComprobantes_Comodato ON Cafe_CobranzasComprobantes (ComodatoId);
GO
IF COL_LENGTH('Cafe_CobranzasMedios','ImporteUsd') IS NULL
    ALTER TABLE Cafe_CobranzasMedios ADD ImporteUsd DECIMAL(18,2) NULL;
GO
IF COL_LENGTH('Cafe_CobranzasMedios','CotizacionUsd') IS NULL
    ALTER TABLE Cafe_CobranzasMedios ADD CotizacionUsd DECIMAL(18,2) NULL;
GO
IF NOT EXISTS (SELECT 1 FROM Cafe_Cajas WHERE Tipo='EFECTIVO_USD' OR Nombre=N'Dólares (efectivo)')
    INSERT INTO Cafe_Cajas (Nombre, Tipo, Orden) VALUES (N'Dólares (efectivo)', 'EFECTIVO_USD', 6);
GO

-- ============================================================
-- 16/10/2026: "Comprobantes" en el link del repartidor. Con el tilde prendido ve los
-- ultimos 50 comprobantes de venta para bajarlos o mandarlos por WhatsApp. Lo prende la
-- oficina en Administracion -> Repartidores (Gabriel, German y Osmar).
-- ============================================================
IF COL_LENGTH('Cafe_Repartidores','VerComprobantes') IS NULL
    ALTER TABLE Cafe_Repartidores ADD VerComprobantes BIT NOT NULL CONSTRAINT DF_CafeRepartidores_VerComprob DEFAULT 0 WITH VALUES;
GO

-- ============================================================
-- 16/10/2026: comprobante que se le hace SIEMPRE a un cliente (null = se elige cada vez,
-- FACTURA = la letra la pone el sistema segun IVA, X = cotizacion, PRO = presupuesto).
-- Se prende desde la ficha o con el tilde "Siempre asi con este cliente" de la venta.
-- ============================================================
IF COL_LENGTH('Cafe_Clientes','ComprobantePreferido') IS NULL
    ALTER TABLE Cafe_Clientes ADD ComprobantePreferido NVARCHAR(10) NULL;
GO

-- 02/12/2026: la maquina en comodato / financiada del cliente sale o no en el comprobante
-- (NULL = si, lo de siempre · 0 = no). Se guarda al tocar el boton del cafe en la venta.
IF COL_LENGTH('Cafe_Clientes','MaquinasEnComprobante') IS NULL
    ALTER TABLE Cafe_Clientes ADD MaquinasEnComprobante BIT NULL;
GO

-- ============================================================
-- 17/10/2026: presupuestos de PRODUCTOS pasados por el chat (boton Cotizar productos).
-- Pegados al TELEFONO como los de alquiler. Se guardan solos al tocar "Pasar al chat" y
-- desde ahi se pasan al modo venta del chat. VentaId = en que venta se convirtio.
-- Los renglones van en ItemsJson (producto, formato, cantidad, precio congelado del dia).
-- ============================================================
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Cafe_CotizacionesChat' AND xtype='U')
BEGIN
    CREATE TABLE Cafe_CotizacionesChat (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Telefono NVARCHAR(30) NOT NULL,
        ClienteId INT NULL,
        Total DECIMAL(18,2) NOT NULL DEFAULT 0,
        ConIva BIT NOT NULL DEFAULT 0,
        Texto NVARCHAR(4000) NULL,
        ItemsJson NVARCHAR(MAX) NOT NULL,
        Operador NVARCHAR(60) NULL,
        VentaId INT NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT GETUTCDATE()
    );
    CREATE INDEX IX_CafeCotizacionesChat_Telefono ON Cafe_CotizacionesChat (Telefono);
END
GO

-- ─────────────────────────────────────────────────────────────────────────────
-- 19/10/2026 — Viajes: por qué no se cobra una entrega (el repartidor lo tiene que
-- escribir desde el celu) y "pedir que me sumen una entrega" (aviso tipo SUMA que la
-- oficina aprueba o rechaza). ⚠ En PROD correr a mano.
-- ─────────────────────────────────────────────────────────────────────────────
IF OBJECT_ID('Viajes_Entregas') IS NOT NULL AND COL_LENGTH('Viajes_Entregas','NoSumaMotivo') IS NULL
    ALTER TABLE Viajes_Entregas ADD NoSumaMotivo NVARCHAR(200) NULL;
GO
IF OBJECT_ID('Viajes_Reportes') IS NOT NULL AND COL_LENGTH('Viajes_Reportes','Tipo') IS NULL
    ALTER TABLE Viajes_Reportes ADD Tipo NVARCHAR(10) NULL, SumaFecha DATE NULL,
        SumaCliente NVARCHAR(150) NULL, SumaAprobada BIT NULL, SumaEntregaId INT NULL;
GO

-- ─────────────────────────────────────────────────────────────────────────────
-- 20/10/2026 — Presupuestos de la calculadora (alquiler y productos) con NOMBRE.
-- Sin WhatsApp no siempre hay teléfono: se guarda con nombre O teléfono y se busca
-- por cualquiera de los dos en el historial. ⚠ En PROD correr a mano.
-- ─────────────────────────────────────────────────────────────────────────────
IF OBJECT_ID('Alq_Cotizaciones') IS NOT NULL AND COL_LENGTH('Alq_Cotizaciones','Nombre') IS NULL
    ALTER TABLE Alq_Cotizaciones ADD Nombre NVARCHAR(150) NULL;
GO
IF OBJECT_ID('Cafe_CotizacionesChat') IS NOT NULL AND COL_LENGTH('Cafe_CotizacionesChat','Nombre') IS NULL
    ALTER TABLE Cafe_CotizacionesChat ADD Nombre NVARCHAR(150) NULL;
GO

-- ─────────────────────────────────────────────────────────────────────────────
-- 20/10/2026 — Link del repartidor: sección "Oficina" (cobranzas, cheques a pagar,
-- listas, stock, alquileres, banco). Un tilde por cosa, guardados juntos separados
-- por coma. ⚠ En PROD correr a mano.
-- ─────────────────────────────────────────────────────────────────────────────
IF COL_LENGTH('Cafe_Repartidores','Oficina') IS NULL
    ALTER TABLE Cafe_Repartidores ADD Oficina NVARCHAR(300) NULL;
GO

-- ─────────────────────────────────────────────────────────────────────────────
-- 26/10/2026 — LISTAS de precios especiales (pantalla Ventas → Precios especiales).
-- Una lista (ej: "Lista clientes especiales", vasos y tapas) tiene productos con su
-- precio pactado y se aplica a varios clientes. Lo que cobra la venta sigue saliendo
-- de Cafe_PreciosEspecialesCliente: cada cambio en la lista se copia a las filas de
-- sus clientes, marcadas con ListaId. Las filas con ListaId NULL son pactos sueltos
-- de un solo cliente (los de la ficha).
-- ⚠ En PROD correr a mano (con -I):
--   sudo docker compose -f docker-compose.prod.yml exec -T sqlserver-prod \
--     /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P "$SQL_SA_PASSWORD" -C -I \
--     -d AIml -i /dev/stdin < db/patch_listas_precios_especiales.sql
-- Es idempotente.
-- ─────────────────────────────────────────────────────────────────────────────
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_ListasEspeciales')
BEGIN
    CREATE TABLE Cafe_ListasEspeciales (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Nombre NVARCHAR(100) NOT NULL,
        Notas NVARCHAR(300) NULL,
        IsActive BIT NOT NULL DEFAULT 1,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NULL,
        CreatedBy NVARCHAR(100) NULL
    );
END
GO
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_ListasEspecialesItems')
BEGIN
    CREATE TABLE Cafe_ListasEspecialesItems (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        ListaId INT NOT NULL,
        ProductoId INT NOT NULL,
        Formato NVARCHAR(20) NOT NULL,
        Precio DECIMAL(18,2) NOT NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT FK_CafeListasEspItems_Lista FOREIGN KEY (ListaId) REFERENCES Cafe_ListasEspeciales(Id) ON DELETE CASCADE,
        CONSTRAINT FK_CafeListasEspItems_Producto FOREIGN KEY (ProductoId) REFERENCES Cafe_Productos(Id) ON DELETE CASCADE
    );
    CREATE UNIQUE INDEX UX_CafeListasEspItems ON Cafe_ListasEspecialesItems (ListaId, ProductoId, Formato);
END
GO
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_ListasEspecialesClientes')
BEGIN
    CREATE TABLE Cafe_ListasEspecialesClientes (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        ListaId INT NOT NULL,
        ClienteId INT NOT NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_CafeListasEspCli_Lista FOREIGN KEY (ListaId) REFERENCES Cafe_ListasEspeciales(Id) ON DELETE CASCADE,
        CONSTRAINT FK_CafeListasEspCli_Cliente FOREIGN KEY (ClienteId) REFERENCES Cafe_Clientes(Id) ON DELETE CASCADE
    );
    CREATE UNIQUE INDEX UX_CafeListasEspCli ON Cafe_ListasEspecialesClientes (ListaId, ClienteId);
END
GO
IF COL_LENGTH('Cafe_PreciosEspecialesCliente','ListaId') IS NULL
    ALTER TABLE Cafe_PreciosEspecialesCliente ADD ListaId INT NULL;
GO
-- La lista de vasos y tapas que se le cargó a Núcleo el 21/09 (Notas = 'Lista clientes
-- especiales 21/09') pasa a ser la primera lista. Solo si todavía no existe.
IF NOT EXISTS (SELECT 1 FROM Cafe_ListasEspeciales)
   AND EXISTS (SELECT 1 FROM Cafe_PreciosEspecialesCliente WHERE IsActive = 1 AND Notas LIKE 'Lista clientes especiales%')
BEGIN
    DECLARE @lista INT;
    INSERT INTO Cafe_ListasEspeciales (Nombre, Notas, CreatedBy)
    VALUES ('Lista clientes especiales', 'vasos y tapas', 'migracion 26/10');
    SET @lista = SCOPE_IDENTITY();

    INSERT INTO Cafe_ListasEspecialesItems (ListaId, ProductoId, Formato, Precio)
    SELECT @lista, ProductoId, Formato, Precio FROM (
        SELECT ProductoId, Formato, Precio,
               ROW_NUMBER() OVER (PARTITION BY ProductoId, Formato ORDER BY ClienteId) rn
        FROM Cafe_PreciosEspecialesCliente
        WHERE IsActive = 1 AND Notas LIKE 'Lista clientes especiales%') x
    WHERE rn = 1;

    INSERT INTO Cafe_ListasEspecialesClientes (ListaId, ClienteId)
    SELECT DISTINCT @lista, ClienteId FROM Cafe_PreciosEspecialesCliente
    WHERE IsActive = 1 AND Notas LIKE 'Lista clientes especiales%';

    UPDATE p SET ListaId = @lista
    FROM Cafe_PreciosEspecialesCliente p
    JOIN Cafe_ListasEspecialesItems i ON i.ListaId = @lista AND i.ProductoId = p.ProductoId
                                     AND i.Formato = p.Formato AND i.Precio = p.Precio
    WHERE p.IsActive = 1 AND p.Notas LIKE 'Lista clientes especiales%';
END
GO

-- 27/10/2026: historial de cada venta (cambios, a quién se asignó o se pasó, entregas, anular/recuperar).
-- Lo escribe la API sola al guardar. Sin FK a propósito: si se borra la venta, el historial queda.
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Cafe_VentaHistorial')
BEGIN
    CREATE TABLE Cafe_VentaHistorial (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        VentaId INT NOT NULL,
        Tipo NVARCHAR(20) NOT NULL,
        Quien NVARCHAR(100) NULL,
        Desde NVARCHAR(20) NULL,
        Detalle NVARCHAR(2000) NOT NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
    );
    CREATE INDEX IX_CafeVentaHistorial_Venta ON Cafe_VentaHistorial(VentaId, CreatedAt);
END
GO

-- ============================================================
-- 28/10/2026: CP y provincia del domicilio de ENTREGA (los fiscales son Cp/Ciudad).
-- Se completan solos al elegir la localidad de la lista oficial (data/localidades-ar.json).
-- ============================================================
IF COL_LENGTH('Cafe_Clientes','CpEntrega') IS NULL
    ALTER TABLE Cafe_Clientes ADD CpEntrega NVARCHAR(10) NULL;
GO
IF COL_LENGTH('Cafe_Clientes','ProvinciaEntrega') IS NULL
    ALTER TABLE Cafe_Clientes ADD ProvinciaEntrega NVARCHAR(100) NULL;
GO
-- 05/11/2026: piso / depto del domicilio de ENTREGA, aparte para que no estorbe al buscar la
-- dirección en Google. Se suma al domicilio de cada venta nueva ("Larrea 322 · 5º I").
IF COL_LENGTH('Cafe_Clientes','PisoDeptoEntrega') IS NULL
    ALTER TABLE Cafe_Clientes ADD PisoDeptoEntrega NVARCHAR(60) NULL;
GO

-- 2026-10-29: ventanita de bienvenida — recordatorios entre el equipo + último día que se abrió sola
IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name='Bienvenida_Recordatorios')
    CREATE TABLE Bienvenida_Recordatorios (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Texto NVARCHAR(500) NOT NULL,
        Fecha DATE NULL,
        Para NVARCHAR(30) NULL,
        De NVARCHAR(30) NOT NULL,
        Hecho BIT NOT NULL CONSTRAINT DF_BienvRec_Hecho DEFAULT 0,
        HechoAt DATETIME2 NULL,
        HechoPor NVARCHAR(30) NULL,
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_BienvRec_Created DEFAULT SYSUTCDATETIME()
    );
GO
IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name='Bienvenida_Vistas')
    CREATE TABLE Bienvenida_Vistas (
        Persona NVARCHAR(30) NOT NULL PRIMARY KEY,
        UltimaFecha DATE NOT NULL
    );
GO

-- 2026-10-30: fichas técnicas de café (una por café; puede haber fichas sin producto)
IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE name='Cafe_FichasTecnicas')
    CREATE TABLE Cafe_FichasTecnicas (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        CafeProductoId INT NULL,
        Nombre NVARCHAR(150) NOT NULL,
        Tipo NVARCHAR(10) NOT NULL CONSTRAINT DF_FichaTec_Tipo DEFAULT 'ORIGEN',
        Especie NVARCHAR(30) NULL,
        Perfil NVARCHAR(30) NULL,
        Pais NVARCHAR(80) NULL,
        Region NVARCHAR(150) NULL,
        Finca NVARCHAR(150) NULL,
        Altura NVARCHAR(80) NULL,
        Variedad NVARCHAR(150) NULL,
        Proceso NVARCHAR(150) NULL,
        Tueste NVARCHAR(60) NULL,
        IdealPara NVARCHAR(150) NULL,
        Puntaje NVARCHAR(20) NULL,
        Descripcion NVARCHAR(2000) NULL,
        FraganciaAroma NVARCHAR(300) NULL,
        Sabor NVARCHAR(300) NULL,
        Retrogusto NVARCHAR(300) NULL,
        Rueda NVARCHAR(300) NULL,
        Cuerpo DECIMAL(3,1) NULL,
        Acidez DECIMAL(3,1) NULL,
        Dulzor DECIMAL(3,1) NULL,
        ComponentesJson NVARCHAR(MAX) NULL,
        NoAplica NVARCHAR(400) NULL,
        FotoCafeArchivo NVARCHAR(200) NULL,
        FotoEtiquetaArchivo NVARCHAR(200) NULL,
        IsActive BIT NOT NULL CONSTRAINT DF_FichaTec_Active DEFAULT 1,
        UpdatedBy NVARCHAR(100) NULL,
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_FichaTec_Created DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NOT NULL CONSTRAINT DF_FichaTec_Updated DEFAULT SYSUTCDATETIME()
    );
GO
-- (una ficha activa por producto: lo controla la API; un índice filtrado acá falla con el sqlcmd del init)
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_FichaTec_Producto')
    CREATE INDEX IX_FichaTec_Producto ON Cafe_FichasTecnicas(CafeProductoId);
GO

-- 2026-10-30: fichas técnicas — foto del empaque (al medio) y cartel "contiene / no contiene azúcar"
IF COL_LENGTH('Cafe_FichasTecnicas','FotoEmpaqueArchivo') IS NULL
    ALTER TABLE Cafe_FichasTecnicas ADD FotoEmpaqueArchivo NVARCHAR(200) NULL;
GO
IF COL_LENGTH('Cafe_FichasTecnicas','ContieneAzucar') IS NULL
    ALTER TABLE Cafe_FichasTecnicas ADD ContieneAzucar BIT NOT NULL CONSTRAINT DF_FichaTec_Azucar DEFAULT 0;
GO

-- 2026-10-30: fichas técnicas — intensidad de 1 a 10 (fila de granos; el tostado sale de Tueste)
IF COL_LENGTH('Cafe_FichasTecnicas','Intensidad') IS NULL
    ALTER TABLE Cafe_FichasTecnicas ADD Intensidad INT NULL;
GO

-- 2026-11-02: fichas técnicas — sabores puntuales marcados (JSON ["cacao:Avellana","dulce:Miel"]).
-- La lista de sabores para elegir vive en AppSettings 'fichas.sabores'. ⚠ En PROD correr a mano.
IF COL_LENGTH('Cafe_FichasTecnicas','Sabores') IS NULL
    ALTER TABLE Cafe_FichasTecnicas ADD Sabores NVARCHAR(2000) NULL;
GO

-- 2026-11-02: fichas técnicas — malla (tamaño del grano, ej "17/18"). ⚠ En PROD correr a mano.
IF COL_LENGTH('Cafe_FichasTecnicas','Malla') IS NULL
    ALTER TABLE Cafe_FichasTecnicas ADD Malla NVARCHAR(30) NULL;
GO

-- 2026-11-02: vacaciones de los empleados (almanaque en Empleados -> Vacaciones).
-- Periodo = de qué año son esas vacaciones (las de enero 2027 corresponden a 2026).
-- Estado: 'aprobada' o 'pedida' (pedida = falta que el dueño la apruebe).
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Nom_Vacaciones' AND xtype='U')
BEGIN
    CREATE TABLE Nom_Vacaciones (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        EmpleadoId INT NOT NULL,
        Desde DATE NOT NULL,
        Hasta DATE NOT NULL,
        Periodo INT NOT NULL,
        Estado NVARCHAR(20) NOT NULL DEFAULT 'aprobada',
        Nota NVARCHAR(300) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        CreatedBy NVARCHAR(120) NULL,
        UpdatedAt DATETIME2 NULL,
        CONSTRAINT FK_NomVac_Emp FOREIGN KEY (EmpleadoId) REFERENCES Nom_Empleados(Id) ON DELETE CASCADE
    );
    CREATE INDEX IX_NomVac_Emp ON Nom_Vacaciones (EmpleadoId, Desde);
END
GO

-- 2026-11-03: Tareas del depósito (/deposito/tareas en la compu, "Tareas pendientes" en el celu).
-- ⚠ En PROD correr a mano (tablas + columna TareasToken).
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Dep_Tareas' AND xtype='U')
BEGIN
    CREATE TABLE Dep_Tareas (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Tipo NVARCHAR(20) NOT NULL,
        Titulo NVARCHAR(200) NOT NULL,
        Comentario NVARCHAR(1000) NULL,
        EmpleadoId INT NULL,
        Para NVARCHAR(20) NOT NULL DEFAULT 'HOY',
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        CreatedBy NVARCHAR(120) NULL,
        TerminadaAt DATETIME2 NULL,
        TerminadaPor NVARCHAR(200) NULL,
        CanceladaAt DATETIME2 NULL
    );
    CREATE INDEX IX_DepTareas_Emp ON Dep_Tareas (EmpleadoId, TerminadaAt);
END
GO
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Dep_TareaItems' AND xtype='U')
BEGIN
    CREATE TABLE Dep_TareaItems (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        TareaId INT NOT NULL,
        ProductoId INT NOT NULL,
        Orden INT NOT NULL DEFAULT 0,
        HechoAt DATETIME2 NULL,
        HechoPor NVARCHAR(200) NULL,
        Contado INT NULL,
        StockAlContar INT NULL,
        NoEncontrado BIT NOT NULL DEFAULT 0,
        Valor NVARCHAR(100) NULL,
        Revision NVARCHAR(20) NULL,
        RevisionAt DATETIME2 NULL,
        RevisionPor NVARCHAR(120) NULL,
        CONSTRAINT FK_DepTareaItems_Tarea FOREIGN KEY (TareaId) REFERENCES Dep_Tareas(Id) ON DELETE CASCADE
    );
    CREATE INDEX IX_DepTareaItems_Tarea ON Dep_TareaItems (TareaId, Orden);
END
GO
IF COL_LENGTH('Nom_Empleados','TareasToken') IS NULL
    ALTER TABLE Nom_Empleados ADD TareasToken NVARCHAR(40) NULL;
GO

-- 2026-11-03: Tareas del depósito — nombre nuevo propuesto desde el depósito (espera aprobación).
-- ⚠ En PROD correr a mano ANTES de publicar.
IF COL_LENGTH('Dep_TareaItems','NombreSugerido') IS NULL
    ALTER TABLE Dep_TareaItems ADD NombreSugerido NVARCHAR(300) NULL, NombreSugeridoPor NVARCHAR(200) NULL,
        NombreSugeridoAt DATETIME2 NULL, NombreRevision NVARCHAR(20) NULL, NombreRevisionAt DATETIME2 NULL,
        NombreRevisionPor NVARCHAR(120) NULL;
GO

-- 2026-11-03: Tareas del depósito — el dueño ya vio la tarea terminada (botón flotante 📋).
-- ⚠ En PROD correr a mano ANTES de publicar.
IF COL_LENGTH('Dep_Tareas','VistaAt') IS NULL
    ALTER TABLE Dep_Tareas ADD VistaAt DATETIME2 NULL;
GO

-- 2026-11-03: Tareas del depósito — "la foto está mal" + foto nueva propuesta (espera aprobación).
-- ⚠ En PROD correr a mano ANTES de publicar.
IF COL_LENGTH('Dep_TareaItems','FotoReportadaAt') IS NULL
    ALTER TABLE Dep_TareaItems ADD FotoReportadaAt DATETIME2 NULL, FotoReportadaPor NVARCHAR(200) NULL,
        FotoMotivo NVARCHAR(300) NULL, FotoPropuestaArchivo NVARCHAR(200) NULL, FotoRevision NVARCHAR(20) NULL,
        FotoRevisionAt DATETIME2 NULL, FotoRevisionPor NVARCHAR(120) NULL;
GO

-- 2026-11-04: packs armados en ESTUCHE (cápsulas x10 con estuche). Formato de venta "PACK_10E".
-- ⚠ En PROD correr a mano ANTES de publicar.
IF COL_LENGTH('Cafe_ProductoPacks','ConEstuche') IS NULL
    ALTER TABLE Cafe_ProductoPacks ADD ConEstuche BIT NOT NULL CONSTRAINT DF_Cafe_ProductoPacks_ConEstuche DEFAULT 0;
GO

-- ─────────────────────────────────────────────────────────────────────────────
-- 2026-11-04: VENCIMIENTOS por producto ("Asignar vencimiento"). Cada fila = una cantidad
-- con su fecha. Lo que QUEDA de cada fecha no se guarda: se calcula con el stock actual
-- suponiendo que siempre sale primero lo que vence antes (lo que se le indica al depósito).
-- Café: Cantidad en kg. ⚠ En PROD correr a mano ANTES de publicar.
-- ─────────────────────────────────────────────────────────────────────────────
IF NOT EXISTS (SELECT * FROM sysobjects WHERE name='Cafe_ProductoVencimientos' AND xtype='U')
BEGIN
    CREATE TABLE Cafe_ProductoVencimientos (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        ProductoId INT NOT NULL,
        Cantidad DECIMAL(18,3) NOT NULL,
        FechaVence DATE NOT NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        CreatedBy NVARCHAR(200) NULL,
        UpdatedAt DATETIME2 NULL
    );
    CREATE INDEX IX_CafeProductoVencimientos_Producto ON Cafe_ProductoVencimientos (ProductoId, FechaVence);
END
GO

-- 2026-11-04: nota de vencimiento en las órdenes de MeLi ("📅 VENCE → … Sacar el que vence …").
-- ⚠ En PROD correr a mano ANTES de publicar (sin la columna la API rompe al leer MeliOrders).
IF COL_LENGTH('MeliOrders','VencNoteSentAt') IS NULL
    ALTER TABLE MeliOrders ADD VencNoteSentAt DATETIME2 NULL;
GO

-- 2026-11-04: nota de ganancia en las órdenes de MeLi ("💲 Cobrás … → gana $X (N%)").
-- ⚠ En PROD correr a mano ANTES de publicar.
IF COL_LENGTH('MeliOrders','GananciaNoteSentAt') IS NULL
    ALTER TABLE MeliOrders ADD GananciaNoteSentAt DATETIME2 NULL;
GO

-- 2026-11-06: anota qué pantalla abre cada uno (para reordenar el menú por uso real).
-- La API también la crea sola si falta (UsoPantallasController), así que en PROD no hace falta a mano.
IF OBJECT_ID('Uso_Pantallas') IS NULL
BEGIN
    CREATE TABLE Uso_Pantallas (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Ruta NVARCHAR(200) NOT NULL,
        Usuario NVARCHAR(100) NOT NULL CONSTRAINT DF_UsoPantallas_Usuario DEFAULT '',
        Operador NVARCHAR(60) NOT NULL CONSTRAINT DF_UsoPantallas_Operador DEFAULT '',
        CuandoAt DATETIME2 NOT NULL CONSTRAINT DF_UsoPantallas_Cuando DEFAULT SYSUTCDATETIME()
    );
    CREATE INDEX IX_UsoPantallas_Cuando ON Uso_Pantallas(CuandoAt);
END
GO

-- 2026-11-06: orden del menú nuevo acomodado por el dueño (✏ Acomodar). La API también la crea sola.
IF OBJECT_ID('Menu_Config') IS NULL
    CREATE TABLE Menu_Config (
        Id INT NOT NULL PRIMARY KEY,
        Json NVARCHAR(MAX) NOT NULL,
        ActualizadoAt DATETIME2 NOT NULL CONSTRAINT DF_MenuConfig_At DEFAULT SYSUTCDATETIME(),
        ActualizadoPor NVARCHAR(100) NOT NULL CONSTRAINT DF_MenuConfig_Por DEFAULT ''
    );
GO

-- ============================================================
-- 10/11/2026: pedidos a proveedor que se arman de a poco (botón Pedir) y se cierran por marca.
-- ⚠ En PROD correr a mano ANTES de publicar la API.
-- ============================================================
SET QUOTED_IDENTIFIER ON;
GO
IF COL_LENGTH('Cafe_StockFaltantes','ArmadoPor') IS NULL
    ALTER TABLE Cafe_StockFaltantes ADD ArmadoPor NVARCHAR(120) NULL;
GO
IF COL_LENGTH('Cafe_StockFaltantes','PedidoProveedorId') IS NULL
    ALTER TABLE Cafe_StockFaltantes ADD PedidoProveedorId INT NULL;
GO
IF OBJECT_ID('Cafe_PedidosProveedor') IS NULL
    CREATE TABLE Cafe_PedidosProveedor (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Marca NVARCHAR(200) NULL,
        CerradoAt DATETIME2 NOT NULL,
        CerradoPor NVARCHAR(120) NULL,
        UltimoEmail NVARCHAR(254) NULL,
        UltimoEmailAt DATETIME2 NULL
    );
GO

-- ============================================================
-- 10/11/2026: cartel "OJO, X está modificando este pedido" y aviso de qué cambió en Preparación.
-- ⚠ En PROD correr a mano ANTES de publicar la API.
-- ============================================================
IF COL_LENGTH('Cafe_Ventas','EditandoPor') IS NULL
    ALTER TABLE Cafe_Ventas ADD EditandoPor NVARCHAR(100) NULL;
GO
IF COL_LENGTH('Cafe_Ventas','EditandoAt') IS NULL
    ALTER TABLE Cafe_Ventas ADD EditandoAt DATETIME2 NULL;
GO
IF COL_LENGTH('Cafe_Ventas','CambioAvisoDesde') IS NULL
    ALTER TABLE Cafe_Ventas ADD CambioAvisoDesde DATETIME2 NULL;
GO

-- ============================================================
-- 11/11/2026: Horas extras, Comisiones, Feriados, Aguinaldo y Plus en módulos aparte.
-- ⚠ En PROD correr a mano ANTES de publicar la API.
-- ============================================================
IF COL_LENGTH('Nom_Liquidaciones','MontoExtras') IS NULL
    ALTER TABLE Nom_Liquidaciones ADD MontoExtras DECIMAL(18,2) NOT NULL CONSTRAINT DF_NomLiq_MontoExtras DEFAULT 0;
GO
IF COL_LENGTH('Nom_Pagos','ExtraId') IS NULL
    ALTER TABLE Nom_Pagos ADD ExtraId INT NULL;
GO
IF OBJECT_ID('Nom_Extras') IS NULL
    CREATE TABLE Nom_Extras (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        LiquidacionId INT NOT NULL REFERENCES Nom_Liquidaciones(Id),
        EmpleadoId INT NOT NULL REFERENCES Nom_Empleados(Id),
        Tipo NVARCHAR(20) NOT NULL,
        Fecha DATE NULL,
        Cantidad DECIMAL(10,2) NOT NULL DEFAULT 0,
        Monto DECIMAL(18,2) NOT NULL DEFAULT 0,
        Detalle NVARCHAR(300) NULL,
        FeriadoId INT NULL,
        CargadoPor NVARCHAR(120) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NULL
    );
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_NomExtras_Tipo_Liq')
    CREATE INDEX IX_NomExtras_Tipo_Liq ON Nom_Extras(Tipo, LiquidacionId);
GO

-- 11/11/2026 (2ª): fecha de pago de cada extra (aparece en Equipo hoy ese día).
-- ⚠ En PROD correr a mano ANTES de publicar la API.
IF COL_LENGTH('Nom_Extras','FechaPago') IS NULL
    ALTER TABLE Nom_Extras ADD FechaPago DATE NULL;
GO

-- 16/11/2026: fechas de pago del SUELDO (en partes). Salen en Sueldos y en "Pagos al equipo" del inicio.
-- ⚠ En PROD correr a mano ANTES de publicar la API.
IF OBJECT_ID('Nom_SueldoFechas') IS NULL
    CREATE TABLE Nom_SueldoFechas (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        LiquidacionId INT NOT NULL REFERENCES Nom_Liquidaciones(Id),
        Fecha DATE NOT NULL,
        Monto DECIMAL(18,2) NOT NULL DEFAULT 0,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
    );
GO

-- 16/11/2026: Tareas del depósito: "Preparar alquiler" (tarea atada a una reserva de alquiler).
-- ⚠ En PROD correr a mano ANTES de publicar la API.
IF COL_LENGTH('Dep_Tareas','AlqReservaId') IS NULL
    ALTER TABLE Dep_Tareas ADD AlqReservaId INT NULL;
GO

-- 17/11/2026: "Sumar tapas" en Nueva venta: qué tapa va con cada vaso (un vaso puede tener varias).
-- Los pares se cargan por SKU (los Id de dev y prod no coinciden). Si falta un SKU, ese par no se carga.
-- ⚠ En PROD correr a mano ANTES de publicar la API.
IF OBJECT_ID('Cafe_ProductoTapas') IS NULL
    CREATE TABLE Cafe_ProductoTapas (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        VasoProductoId INT NOT NULL REFERENCES Cafe_Productos(Id),
        TapaProductoId INT NOT NULL REFERENCES Cafe_Productos(Id),
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        CONSTRAINT UQ_Cafe_ProductoTapas UNIQUE (VasoProductoId, TapaProductoId)
    );
GO
INSERT INTO Cafe_ProductoTapas (VasoProductoId, TapaProductoId)
SELECT v.Id, t.Id
FROM (VALUES
    ('VP8','T-VP8NEG'),('VP8','T-VP8BL'),('PFVC08-G/10','T-VP8NEG'),('PFVC08-G/10','T-VP8BL'),
    ('VP12','T-VP12NEG'),('VP12','T-VP12BL'),('PFVC12-G9','T-VP12NEG'),('PFVC12-G9','T-VP12BL'),
    ('VP16','T-VP16NEG'),('VP16','T-VP16BL'),('PFVC16-6/2','T-VP16NEG'),('PFVC16-6/2','T-VP16BL'),
    ('VT180','TPV180DUOMO-N'),
    ('VT240','TPV240DUOMO-N'),('VT240','TPV240C/R'),
    ('VT300','TPV300DUOMO-N'),
    ('VA/WC/008/BL','TA/WC/D24/NE'),('VA/WC/008/KF','TA/WC/D24/NE'),
    ('VA/WC/012/BL','TA/WC/D24/NE'),('VA/WC/012/KF','TA/WC/D24/NE'),
    ('VA/WC/120/TE','TA/WC/4JL/BL'),
    ('VA440TAI','TA440TAI')
) AS x(VasoSku, TapaSku)
JOIN Cafe_Productos v ON v.Sku = x.VasoSku
JOIN Cafe_Productos t ON t.Sku = x.TapaSku
WHERE NOT EXISTS (SELECT 1 FROM Cafe_ProductoTapas pt WHERE pt.VasoProductoId = v.Id AND pt.TapaProductoId = t.Id);
GO

-- 17/11/2026: pagos a proveedores PROGRAMADOS (fecha + importe, no mueven plata).
-- Se ven en "¿A quién le debo?", en el Almanaque y en la tarjeta Compras del inicio.
-- ⚠ En PROD correr a mano ANTES de publicar la API.
IF OBJECT_ID('Cafe_PagosProgramados') IS NULL
    CREATE TABLE Cafe_PagosProgramados (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        ProveedorId INT NOT NULL REFERENCES Cafe_Proveedores(Id),
        Fecha DATE NOT NULL,
        Importe DECIMAL(18,2) NOT NULL DEFAULT 0,
        Medio NVARCHAR(20) NOT NULL DEFAULT 'TRANSFERENCIA',
        Claves NVARCHAR(2000) NULL,
        Nota NVARCHAR(500) NULL,
        Parte INT NOT NULL DEFAULT 1,
        Partes INT NOT NULL DEFAULT 1,
        Estado NVARCHAR(20) NOT NULL DEFAULT 'PENDIENTE',
        PagoId INT NULL,
        Operador NVARCHAR(100) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NULL
    );
GO

-- 17/11/2026: Impuestos / VEP. Los lee un robot de los mails de la contadora y se cruzan con
-- los débitos "IMP.AFIP" del extracto del Galicia. Pantalla /impuestos (solo admin).
-- ⚠ En PROD correr a mano ANTES de publicar la API.
IF OBJECT_ID('Impuestos_Veps') IS NULL
    CREATE TABLE Impuestos_Veps (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        NroVep NVARCHAR(30) NULL,
        Cuit NVARCHAR(13) NULL,
        Entidad NVARCHAR(80) NOT NULL DEFAULT 'SRL',
        Concepto NVARCHAR(80) NOT NULL DEFAULT 'Otro',
        Detalle NVARCHAR(300) NULL,
        Periodo NVARCHAR(20) NULL,
        Importe DECIMAL(18,2) NOT NULL DEFAULT 0,
        Vence DATE NULL,
        Origen NVARCHAR(10) NOT NULL DEFAULT 'MAIL',
        MailMessageId NVARCHAR(300) NULL,
        MailAsunto NVARCHAR(200) NULL,
        MailFecha DATETIME2 NULL,
        Estado NVARCHAR(12) NOT NULL DEFAULT 'PENDIENTE',
        PagadoFecha DATE NULL,
        PagadoComo NVARCHAR(40) NULL,
        ExtractoMovimientoId INT NULL,
        Pdf VARBINARY(MAX) NULL,
        PdfNombre NVARCHAR(200) NULL,
        Nota NVARCHAR(500) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NULL
    );
GO

-- 17/11/2026: pagos programados "todos los meses" + alias/CBU del proveedor.
-- ⚠ En PROD correr a mano ANTES de publicar la API.
IF COL_LENGTH('Cafe_PagosProgramados','DiaMes') IS NULL
    ALTER TABLE Cafe_PagosProgramados ADD DiaMes INT NULL, SerieId INT NULL,
        ImporteUltimaFactura BIT NOT NULL CONSTRAINT DF_CafePagProg_UltFac DEFAULT 0,
        TransferidoAt DATETIME2 NULL, AvisoVistoAt DATETIME2 NULL;
GO
IF COL_LENGTH('Cafe_Proveedores','Alias') IS NULL
    ALTER TABLE Cafe_Proveedores ADD Alias NVARCHAR(100) NULL, Cbu NVARCHAR(30) NULL;
GO

-- 18/11/2026: facturas recibidas "nuevas" (cuándo entró cada comprobante por primera vez).
-- ⚠ En PROD correr a mano ANTES de publicar la API (sqlcmd con -I).
IF COL_LENGTH('ContadoraComprobantes','PrimeraVezEn') IS NULL
BEGIN
    ALTER TABLE ContadoraComprobantes ADD PrimeraVezEn DATETIME2 NOT NULL
        CONSTRAINT DF_ContadoraComprobantes_PrimeraVez DEFAULT SYSUTCDATETIME();
    EXEC('UPDATE ContadoraComprobantes SET PrimeraVezEn = CASE WHEN FechaEmision IS NOT NULL AND DATEADD(day,1,FechaEmision) < ImportadoEn THEN DATEADD(hour,10,FechaEmision) ELSE ImportadoEn END');
END
GO

-- 18/11/2026: Facturas recibidas — categoría y "cómo se paga" por PROVEEDOR (por CUIT), y por
-- FACTURA un comentario y el pago marcado (a mano o confirmando la sugerencia de Mercado Pago /
-- banco Galicia). Las sugerencias que se dicen "No" quedan en Rechazados ("MP:123,BCO:45").
-- ⚠ En PROD correr a mano ANTES de publicar la API (sqlcmd con -I). Idempotente.
IF OBJECT_ID('Compras_ProveedorConfig','U') IS NULL
CREATE TABLE Compras_ProveedorConfig (
    Cuit NVARCHAR(30) NOT NULL PRIMARY KEY,
    Categoria NVARCHAR(60) NULL,
    ReglaPago NVARCHAR(30) NULL,          -- DEBITO / TARJETA / MP / EFECTIVO (todas sus facturas salen pagadas)
    UpdatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    UpdatedBy NVARCHAR(120) NULL
);
GO
IF OBJECT_ID('Compras_FacturaExtra','U') IS NULL
CREATE TABLE Compras_FacturaExtra (
    IdComprobante NVARCHAR(40) NOT NULL PRIMARY KEY,   -- ContadoraComprobantes.IdComprobante
    Comentario NVARCHAR(500) NULL,
    PagoMedio NVARCHAR(30) NULL,          -- Mercado Pago / Transferencia / Débito / Tarjeta / Efectivo
    PagoFecha DATETIME2 NULL,
    PagoMpMovId INT NULL,                 -- Mp_Movimientos.Id si se confirmó la sugerencia
    PagoExtractoMovId INT NULL,           -- Cafe_ExtractoMovimientos.Id si se confirmó la sugerencia
    Rechazados NVARCHAR(1000) NULL,
    UpdatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    UpdatedBy NVARCHAR(120) NULL
);
GO

-- 18/11/2026: devolución parcial de alquileres ("Volvió parte…" en Pendientes de retiro).
-- ⚠ En PROD correr a mano ANTES de publicar la API (sqlcmd con -I).
IF COL_LENGTH('Alq_ReservaItems','CantidadDevuelta') IS NULL
    ALTER TABLE Alq_ReservaItems ADD CantidadDevuelta INT NOT NULL
        CONSTRAINT DF_AlqReservaItems_Devuelta DEFAULT 0;
GO

-- 18/11/2026: medidas y peso del producto (una unidad y el bulto/caja) + si se encastran.
-- Pedido del dueño: "ver medidas y peso del producto y del bulto, y que se aclare si es encastrable
-- para entender volúmenes". Se cargan en Productos → Editar, debajo del UxB. Todo opcional (NULL).
-- ⚠ En PROD correr a mano ANTES de publicar la API (sqlcmd con -I). Idempotente.
IF COL_LENGTH('Cafe_Productos','UnidadAltoCm') IS NULL
    ALTER TABLE Cafe_Productos ADD UnidadAltoCm DECIMAL(8,2) NULL, UnidadAnchoCm DECIMAL(8,2) NULL,
        UnidadLargoCm DECIMAL(8,2) NULL, UnidadPesoG DECIMAL(10,2) NULL,
        BultoLargoCm DECIMAL(8,2) NULL, BultoAnchoCm DECIMAL(8,2) NULL, BultoAltoCm DECIMAL(8,2) NULL,
        BultoPesoKg DECIMAL(10,3) NULL, Encastrable BIT NULL;
GO

-- 18/11/2026: "#gasto" por WhatsApp. Se escribe "#gasto ..." al fijo Transradio (sin respuesta, para no
-- pagar mensajes) y aparece en Compras / campanita; al tocarlo abre Nuevo pago con el mensaje.
-- ⚠ En PROD correr a mano ANTES de publicar la API (sqlcmd con -I). Idempotente.
IF OBJECT_ID('Gastos_WhatsApp','U') IS NULL
CREATE TABLE Gastos_WhatsApp (
    Id INT IDENTITY(1,1) PRIMARY KEY,
    MensajeId INT NULL,
    Numero NVARCHAR(30) NOT NULL,
    NombrePerfil NVARCHAR(120) NULL,
    Texto NVARCHAR(1000) NOT NULL,
    MediaUrl NVARCHAR(500) NULL,
    MediaFilename NVARCHAR(300) NULL,
    Importe DECIMAL(18,2) NULL,
    Medio NVARCHAR(20) NULL,
    Estado NVARCHAR(15) NOT NULL CONSTRAINT DF_GastosWa_Estado DEFAULT 'PENDIENTE',
    PagoId INT NULL,
    PagoNumero NVARCHAR(30) NULL,
    MotivoRechazo NVARCHAR(300) NULL,
    ResueltoPor NVARCHAR(120) NULL,
    ResueltoAt DATETIME2 NULL,
    CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_GastosWa_Created DEFAULT SYSUTCDATETIME()
);
GO
IF OBJECT_ID('Gastos_WhatsApp_Comentarios','U') IS NULL
CREATE TABLE Gastos_WhatsApp_Comentarios (
    Id INT IDENTITY(1,1) PRIMARY KEY,
    GastoId INT NOT NULL,
    Texto NVARCHAR(1000) NOT NULL,
    Usuario NVARCHAR(120) NULL,
    CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_GastosWaCom_Created DEFAULT SYSUTCDATETIME()
);
GO
-- 28/11/2026: más de un comprobante por gasto (reenvíos, "Responder" con "gas", fotos antes o después).
-- ⚠ En PROD correr a mano ANTES de publicar la API. Idempotente.
IF OBJECT_ID('Gastos_WhatsApp_Adjuntos','U') IS NULL
CREATE TABLE Gastos_WhatsApp_Adjuntos (
    Id INT IDENTITY(1,1) PRIMARY KEY,
    GastoId INT NOT NULL,
    MensajeId INT NULL,
    MediaUrl NVARCHAR(500) NOT NULL,
    MediaFilename NVARCHAR(300) NULL,
    CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_GastosWaAdj_Created DEFAULT SYSUTCDATETIME()
);
GO
-- 01/12/2026: a qué fue a parar cada mensaje de gastos/redirigidas (marcas en el chat, "sin cargar").
-- ⚠ En PROD correr a mano ANTES de publicar la API. Idempotente.
IF OBJECT_ID('WhatsApp_MensajesCargados','U') IS NULL
CREATE TABLE WhatsApp_MensajesCargados (
    Id INT IDENTITY(1,1) PRIMARY KEY,
    MensajeId INT NOT NULL,
    Tipo NVARCHAR(10) NOT NULL,
    RefId INT NULL,
    Usuario NVARCHAR(120) NULL,
    CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_WaMsgCargados_Created DEFAULT SYSUTCDATETIME()
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_WaMsgCargados_Mensaje')
CREATE UNIQUE INDEX UX_WaMsgCargados_Mensaje ON WhatsApp_MensajesCargados(MensajeId);
GO
-- 01/12/2026: la redirigida guarda el mensaje "red ..." que la armó.
IF OBJECT_ID('Cafe_RedirigidasPendientes','U') IS NOT NULL AND COL_LENGTH('Cafe_RedirigidasPendientes','MensajeWaId') IS NULL
ALTER TABLE Cafe_RedirigidasPendientes ADD MensajeWaId INT NULL;
GO
-- 30/11/2026: aprobar gastos sin factura con un concepto (suma mensual) y que salgan de una caja.
-- ⚠ En PROD correr a mano ANTES de publicar la API. Idempotente.
IF COL_LENGTH('Gastos_WhatsApp','Concepto') IS NULL
    ALTER TABLE Gastos_WhatsApp ADD Concepto NVARCHAR(100) NULL, CajaId INT NULL, CajaMovimientoId INT NULL;
GO
-- 01/12/2026 (Gastos.com): proveedor del gasto (Mercadería) y origen (NULL = WhatsApp, 'MANUAL' = cargado en la compu).
-- ⚠ En PROD correr a mano ANTES de publicar la API. Idempotente.
IF COL_LENGTH('Gastos_WhatsApp','ProveedorId') IS NULL
    ALTER TABLE Gastos_WhatsApp ADD ProveedorId INT NULL, Origen NVARCHAR(10) NULL;
GO
-- 16/12/2026: mensajes leídos del grupo de gastos (WhatsApp Web) → Gastos.com "Del grupo".
-- ⚠ En PROD correr a mano ANTES de publicar la API. Idempotente.
IF OBJECT_ID('Gastos_GrupoMensajes','U') IS NULL
CREATE TABLE Gastos_GrupoMensajes (
    Id INT IDENTITY(1,1) PRIMARY KEY,
    Grupo NVARCHAR(120) NOT NULL,
    Clave NVARCHAR(200) NOT NULL,
    Autor NVARCHAR(120) NULL,
    Mio BIT NOT NULL,
    Texto NVARCHAR(1000) NOT NULL,
    Cuando DATETIME2 NOT NULL,
    Fotos NVARCHAR(MAX) NULL,
    SinFoto BIT NOT NULL,
    Documento NVARCHAR(200) NULL,
    Estado NVARCHAR(12) NOT NULL,
    GastoId INT NULL,
    UnidoA INT NULL,
    Reaccion NVARCHAR(10) NULL,
    ReaccionDetalle NVARCHAR(200) NULL,
    Usuario NVARCHAR(120) NULL,
    CreatedAt DATETIME2 NOT NULL,
    CONSTRAINT UX_GastosGrupo_Clave UNIQUE (Grupo, Clave)
);
GO
-- 17/12/2026: gastos del grupo directo a "Para aprobar" (dudas, llegó por los dos lados) y apodos de proveedores.
-- ⚠ En PROD correr a mano ANTES de publicar la API. Idempotente.
IF COL_LENGTH('Gastos_WhatsApp','Duda') IS NULL
    ALTER TABLE Gastos_WhatsApp ADD Duda NVARCHAR(200) NULL, TambienEn NVARCHAR(10) NULL;
GO
-- 19/12/2026: "Ya está cargado" (gasto asociado a otro que ya estaba). ⚠ En PROD correr a mano ANTES de publicar la API.
IF COL_LENGTH('Gastos_WhatsApp','AsociadoTipo') IS NULL
    ALTER TABLE Gastos_WhatsApp ADD AsociadoTipo NVARCHAR(10) NULL, AsociadoId INT NULL, AsociadoDetalle NVARCHAR(200) NULL,
        NoEsRepetido BIT NOT NULL CONSTRAINT DF_GastosWa_NoEsRepetido DEFAULT 0;
GO
IF OBJECT_ID('Gastos_ProveedorApodos','U') IS NULL
CREATE TABLE Gastos_ProveedorApodos (
    Id INT IDENTITY(1,1) PRIMARY KEY,
    Apodo NVARCHAR(40) NOT NULL CONSTRAINT UX_GastosApodo UNIQUE,
    ProveedorId INT NOT NULL,
    Usuario NVARCHAR(120) NULL,
    CreatedAt DATETIME2 NOT NULL
);
GO

-- 2026-11-18: segunda sociedad en el Galicia. Cada movimiento/cheque del banco dice de qué
-- cuenta (GaliciaAccounts.Id) vino. NULL = la cuenta principal (Palanica): todo lo viejo queda así.
IF COL_LENGTH('Cafe_ExtractoMovimientos','GaliciaAccountId') IS NULL
    ALTER TABLE Cafe_ExtractoMovimientos ADD GaliciaAccountId INT NULL;
GO
IF COL_LENGTH('Cafe_ChequesBanco','GaliciaAccountId') IS NULL
    ALTER TABLE Cafe_ChequesBanco ADD GaliciaAccountId INT NULL;
GO

-- 18/11/2026: cargas de combustible de Shell Flota (las trae el robot del saldo). Pantalla /combustible.
IF OBJECT_ID('Shell_Cargas','U') IS NULL
BEGIN
    CREATE TABLE Shell_Cargas (
        Id INT PRIMARY KEY IDENTITY(1,1),
        Clave NVARCHAR(120) NOT NULL,
        Placa NVARCHAR(20) NOT NULL DEFAULT '',
        Vehiculo NVARCHAR(120) NULL,
        Tarjeta NVARCHAR(30) NULL,
        Estacion NVARCHAR(150) NULL,
        Producto NVARCHAR(60) NULL,
        Transaccion NVARCHAR(30) NULL,
        Conductor NVARCHAR(100) NULL,
        FechaHoraAr DATETIME2 NOT NULL,
        Litros DECIMAL(18,2) NOT NULL DEFAULT 0,
        Importe DECIMAL(18,2) NOT NULL DEFAULT 0,
        PrecioLitro DECIMAL(18,2) NULL,
        Odometro INT NULL,
        DetectadaAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        Inicial BIT NOT NULL DEFAULT 0
    );
    CREATE UNIQUE INDEX IX_Shell_Cargas_Clave ON Shell_Cargas(Clave);
    CREATE INDEX IX_Shell_Cargas_Fecha ON Shell_Cargas(FechaHoraAr);
END
GO

-- 2026-11-18: ME1 — estados para MercadoLibre: día en que sale (pregunta "¿Sale hoy?" al imprimir),
-- último "Salió a distribución" avisado y última visita fallida.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='Me1SaleFecha' AND Object_ID=Object_ID('MeliShipments'))
    ALTER TABLE MeliShipments ADD Me1SaleFecha DATE NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='Me1SalioDistribucionFecha' AND Object_ID=Object_ID('MeliShipments'))
    ALTER TABLE MeliShipments ADD Me1SalioDistribucionFecha DATE NULL;
GO
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='Me1VisitaFallidaAt' AND Object_ID=Object_ID('MeliShipments'))
    ALTER TABLE MeliShipments ADD Me1VisitaFallidaAt DATETIME2 NULL;
GO

-- 2026-11-19: Proveedores ⭐ — el dueño marca a mano los que quiere ver siempre arriba (Frecuentes).
-- ⚠ PROD: correr a mano ANTES de publicar la API (init.sql no se re-ejecuta en prod).
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='Favorito' AND Object_ID=Object_ID('Cafe_Proveedores'))
    ALTER TABLE Cafe_Proveedores ADD Favorito BIT NOT NULL CONSTRAINT DF_CafeProveedores_Favorito DEFAULT 0;
GO

-- 2026-11-20: Vehículos — foto de cada uno + autos propios de repartidores (Siena de Nacho),
-- y con qué vehículo sale cada repartidor cada día (lo elige en /mis-pedidos).
-- ⚠ PROD: correr a mano ANTES de publicar la API.
IF OBJECT_ID('Flota_Vehiculos','U') IS NULL
BEGIN
    CREATE TABLE Flota_Vehiculos (
        Id INT PRIMARY KEY IDENTITY(1,1),
        Placa NVARCHAR(20) NOT NULL,
        Nombre NVARCHAR(60) NULL,
        RepartidorId INT NULL,
        Foto VARBINARY(MAX) NULL,
        FotoAt DATETIME2 NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
    );
    CREATE UNIQUE INDEX IX_Flota_Vehiculos_Placa ON Flota_Vehiculos(Placa);
END
GO
IF OBJECT_ID('Rep_CocheDia','U') IS NULL
BEGIN
    CREATE TABLE Rep_CocheDia (
        Id INT PRIMARY KEY IDENTITY(1,1),
        RepartidorId INT NOT NULL,
        FechaAr DATE NOT NULL,
        Placa NVARCHAR(20) NULL,
        Nombre NVARCHAR(80) NOT NULL,
        Comentario NVARCHAR(200) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
    );
    CREATE INDEX IX_Rep_CocheDia_Fecha ON Rep_CocheDia(FechaAr, RepartidorId);
END
GO

-- 2026-11-20 (2ª): el repartidor anota los km de SU auto propio desde el celu.
-- ⚠ PROD: correr a mano ANTES de publicar la API.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='KmManual' AND Object_ID=Object_ID('Flota_Vehiculos'))
    ALTER TABLE Flota_Vehiculos ADD KmManual INT NULL, KmManualAt DATETIME2 NULL;
GO

-- 2026-11-20 (3ª): el repartidor cambia el orden de su ruta desde el celu; queda anotado quién y cuándo.
-- ⚠ PROD: correr a mano ANTES de publicar la API.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='MovidaTexto' AND Object_ID=Object_ID('MapeoStops'))
    ALTER TABLE MapeoStops ADD MovidaTexto NVARCHAR(120) NULL, MovidaAt DATETIME2 NULL;
GO

-- 2026-11-23: alertas de publicaciones MeLi que quedaron pausadas (o se activaron con poco %)
-- cuando entró stock. Una fila ABIERTA por publicación; salta al centro de la pantalla del admin.
-- ⚠ PROD: correr a mano ANTES de publicar la API.
IF OBJECT_ID('Meli_AlertasPausadas','U') IS NULL
BEGIN
    CREATE TABLE Meli_AlertasPausadas (
        Id INT PRIMARY KEY IDENTITY(1,1),
        MeliItemId NVARCHAR(30) NOT NULL,
        MeliAccountId INT NULL,
        Tipo NVARCHAR(20) NOT NULL,            -- NO_ACTIVADA | ACTIVADA_POCO | SACAR_FULL
        Estado NVARCHAR(20) NOT NULL,          -- ABIERTA | AUTORIZADA | RESUELTA | DEJADA
        Titulo NVARCHAR(300) NULL,
        Sku NVARCHAR(100) NULL,
        Permalink NVARCHAR(400) NULL,
        Motivo NVARCHAR(400) NULL,
        PrecioActual DECIMAL(18,2) NULL,
        MargenPct DECIMAL(9,2) NULL,
        Costo DECIMAL(18,2) NULL,
        Precio40 DECIMAL(18,2) NULL,
        Precio50 DECIMAL(18,2) NULL,
        Stock INT NOT NULL DEFAULT 0,
        PospuestaHasta DATETIME2 NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        ResueltaAt DATETIME2 NULL,
        ResueltaPor NVARCHAR(100) NULL,
        Accion NVARCHAR(200) NULL
    );
    CREATE INDEX IX_Meli_AlertasPausadas_Estado ON Meli_AlertasPausadas(Estado, MeliItemId);
END
GO

-- ─────────────────────────────────────────────────────────────────────────────
-- 25/11/2026 — Etiqueta ORIGINAL de MeLi guardada al imprimirla, para "Recuperar etiqueta
-- impresa" cuando MeLi ya no la da (envío despachado). Se borran solas a los 60 días.
-- ⚠ PROD: correr a mano ANTES de publicar la API (si falta, imprimir sigue andando, solo no guarda).
-- ─────────────────────────────────────────────────────────────────────────────
IF OBJECT_ID('Meli_EtiquetasGuardadas','U') IS NULL
BEGIN
    CREATE TABLE Meli_EtiquetasGuardadas (
        MeliShipmentId BIGINT NOT NULL PRIMARY KEY,
        MeliAccountId INT NOT NULL,
        Zpl NVARCHAR(MAX) NULL,
        Pdf VARBINARY(MAX) NULL,
        GuardadaAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
    );
    CREATE INDEX IX_Meli_EtiquetasGuardadas_GuardadaAt ON Meli_EtiquetasGuardadas(GuardadaAt);
END
GO

-- ============================================================
-- 26/11/2026 — Telefono (central de internos, carpeta telefonia/).
-- Telefono_Llamadas: la central avisa cada llamada al cortar (llamadas perdidas del 📞).
-- Telefono_Mensajes: mensajes programados que el sistema llama y lee en voz alta.
-- ⚠ PROD: correr a mano ANTES de publicar la API.
-- ============================================================
IF OBJECT_ID('Telefono_Llamadas','U') IS NULL
BEGIN
    CREATE TABLE Telefono_Llamadas (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        De NVARCHAR(10) NOT NULL,
        DeNombre NVARCHAR(60) NULL,
        A NVARCHAR(10) NOT NULL,
        Busca NVARCHAR(30) NULL,
        Estado NVARCHAR(20) NOT NULL,
        Segundos INT NOT NULL DEFAULT 0,
        FechaUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        Vista BIT NOT NULL DEFAULT 0
    );
    CREATE INDEX IX_Telefono_Llamadas_A_Fecha ON Telefono_Llamadas(A, FechaUtc);
END
GO
IF OBJECT_ID('Telefono_Mensajes','U') IS NULL
BEGIN
    CREATE TABLE Telefono_Mensajes (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Texto NVARCHAR(500) NOT NULL,
        Destino NVARCHAR(10) NOT NULL,
        Hora NVARCHAR(5) NOT NULL,
        Dias NVARCHAR(7) NOT NULL DEFAULT '',
        Fecha DATETIME2 NULL,
        Activo BIT NOT NULL DEFAULT 1,
        UltimoEnvioAr DATETIME2 NULL,
        UltimoEscuchadoAr DATETIME2 NULL,
        CreadoPor NVARCHAR(50) NULL,
        CreadoUtc DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
    );
END
GO

-- ============================================================
-- 26/11/2026: tablet del tostadero — "Café listo" por pedido (VENTA = CafeVentas.Id,
-- MELI = numero de envío/pack/orden). El depósito lo ve en su tarjeta. ⚠ En PROD correr a mano.
-- ============================================================
IF OBJECT_ID('Tostadero_CafeListo','U') IS NULL
BEGIN
    CREATE TABLE Tostadero_CafeListo (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Tipo NVARCHAR(10) NOT NULL,
        Ref BIGINT NOT NULL,
        ListoAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        Quien NVARCHAR(60) NULL
    );
    CREATE UNIQUE INDEX UX_Tostadero_CafeListo ON Tostadero_CafeListo(Tipo, Ref);
END
GO

-- ============================================================
-- 26/11/2026: PLANO DEL DEPÓSITO — elementos dibujados (terreno, zonas, puertas, ventanas,
-- vehículos, racks...) en metros (X desde la pared izquierda 0..10, Y desde la calle 0..42.1)
-- y qué producto hay en cada estante de un rack (rack + posición + nivel, ej. "B-3-2").
-- Racks con Rotacion 0: si Largo ≥ Ancho las posiciones corren sobre Y (posición 1 = la punta
-- más cerca de la calle); si no, sobre X (posición 1 = X más chica). Nivel 1 = el piso.
-- Trae la planta baja (PB) cargada como semilla. ⚠ En PROD correr a mano.
-- ============================================================
IF OBJECT_ID('Deposito_PlanoElementos','U') IS NULL
BEGIN
    CREATE TABLE Deposito_PlanoElementos (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Planta NVARCHAR(10) NOT NULL,
        Tipo NVARCHAR(20) NOT NULL,
        Codigo NVARCHAR(10) NULL,
        Nombre NVARCHAR(100) NULL,
        X DECIMAL(7,2) NOT NULL,
        Y DECIMAL(7,2) NOT NULL,
        Ancho DECIMAL(7,2) NOT NULL,
        Largo DECIMAL(7,2) NOT NULL,
        Alto DECIMAL(5,2) NULL,
        Rotacion INT NOT NULL DEFAULT 0,
        Posiciones INT NULL,
        Niveles INT NULL,
        Color NVARCHAR(9) NULL,
        Puntos NVARCHAR(MAX) NULL,
        Notas NVARCHAR(300) NULL,
        Orden INT NOT NULL DEFAULT 0,
        CreadoAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        ModificadoAt DATETIME2 NULL,
        ModificadoPor NVARCHAR(100) NULL
    );
    CREATE INDEX IX_Deposito_PlanoElementos_Planta ON Deposito_PlanoElementos(Planta, Orden);
END
GO
-- Filtered index: requiere QUOTED_IDENTIFIER ON.
SET QUOTED_IDENTIFIER ON;
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_Deposito_PlanoElementos_RackCodigo')
    CREATE UNIQUE INDEX UX_Deposito_PlanoElementos_RackCodigo ON Deposito_PlanoElementos(Codigo)
        WHERE Tipo = 'rack' AND Codigo IS NOT NULL;
GO
IF OBJECT_ID('Deposito_EstanteProductos','U') IS NULL
BEGIN
    CREATE TABLE Deposito_EstanteProductos (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        ElementoId INT NOT NULL CONSTRAINT FK_Deposito_EstanteProductos_Elemento REFERENCES Deposito_PlanoElementos(Id),
        Posicion INT NOT NULL,
        Nivel INT NOT NULL,
        ProductoId INT NOT NULL CONSTRAINT FK_Deposito_EstanteProductos_Producto REFERENCES Cafe_Productos(Id),
        Cantidad NVARCHAR(50) NULL,
        Nota NVARCHAR(200) NULL,
        At DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        Por NVARCHAR(100) NULL
    );
    CREATE UNIQUE INDEX UX_Deposito_EstanteProductos ON Deposito_EstanteProductos(ElementoId, Posicion, Nivel, ProductoId);
    CREATE INDEX IX_Deposito_EstanteProductos_Producto ON Deposito_EstanteProductos(ProductoId);
END
GO
-- Semilla: planta baja (solo si el plano está vacío). Orden = orden de dibujo (el fondo primero).
IF NOT EXISTS (SELECT 1 FROM Deposito_PlanoElementos)
BEGIN
    INSERT INTO Deposito_PlanoElementos (Planta, Tipo, Codigo, Nombre, X, Y, Ancho, Largo, Posiciones, Niveles, Color, Puntos, Notas, Orden, ModificadoPor) VALUES
    ('PB','terreno',NULL,N'Terreno',0,0,10,42.1,NULL,NULL,NULL,NULL,NULL,0,N'semilla'),
    ('PB','zona',NULL,N'Coches',0,0,5.15,7.55,NULL,NULL,'#EAF3DE',N'[[0,0],[5.15,0],[5.15,6.3],[3,6.3],[3,7.55],[0,7.55]]',NULL,10,N'semilla'),
    ('PB','zona',NULL,N'Casa (mamá · aparte)',3,0,7,21.3,NULL,NULL,'#E4E2DA',N'[[5.15,0],[10,0],[10,21.3],[3,21.3],[3,6.3],[5.15,6.3]]',N'aparte',11,N'semilla'),
    ('PB','zona',NULL,N'Pasillo techado',0,7.55,3,23.75,NULL,NULL,'#FFFFFF',NULL,N'arriba planta alta',12,N'semilla'),
    ('PB','zona',NULL,N'Pasillo',3,21.3,7,1.5,NULL,NULL,NULL,NULL,NULL,13,N'semilla'),
    ('PB','zona',NULL,N'Oficina',3,22.8,7,5.75,NULL,NULL,'#E1F5EE',N'[[3,22.8],[10,22.8],[10,28.55],[7.5,28.55],[7.5,26.3],[3,26.3]]',NULL,14,N'semilla'),
    ('PB','zona',NULL,N'Baño',7.9,22.8,2.1,1.7,NULL,NULL,NULL,NULL,NULL,15,N'semilla'),
    ('PB','zona',NULL,N'Taller máquinas',3,26.3,1,2.25,NULL,NULL,'#FAEEDA',NULL,NULL,16,N'semilla'),
    ('PB','zona',NULL,N'Habitación',4,26.3,3.5,2.25,NULL,NULL,'#F1EFE8',NULL,NULL,17,N'semilla'),
    ('PB','zona',NULL,N'Cocina',7.5,26.3,2.5,2.25,NULL,NULL,'#FBEAF0',NULL,NULL,18,N'semilla'),
    ('PB','zona',NULL,N'Tostadero',3,28.55,7,2.75,NULL,NULL,'#FAECE7',NULL,NULL,19,N'semilla'),
    ('PB','zona',NULL,N'Depósito',0,31.3,10,10.8,NULL,NULL,'#EEEDFE',NULL,NULL,20,N'semilla'),
    ('PB','techo',NULL,N'Empieza el techo',0,7.55,3,0.05,NULL,NULL,NULL,NULL,NULL,30,N'semilla'),
    ('PB','porton',NULL,N'Portón negro',0.05,8.43,2.9,0.24,NULL,NULL,NULL,NULL,NULL,31,N'semilla'),
    ('PB','puerta',NULL,N'Casa → pasillo techado',2.93,13.5,0.15,0.8,NULL,NULL,NULL,NULL,NULL,40,N'semilla'),
    ('PB','puerta',NULL,N'Casa → pasillo',8.5,21.23,0.8,0.15,NULL,NULL,NULL,NULL,NULL,41,N'semilla'),
    ('PB','puerta',NULL,N'Pasillo techado → oficina',2.93,25.0,0.15,0.8,NULL,NULL,NULL,NULL,NULL,42,N'semilla'),
    ('PB','puerta',NULL,N'Baño → oficina',8.5,24.43,0.8,0.15,NULL,NULL,NULL,NULL,NULL,43,N'semilla'),
    ('PB','puerta',NULL,N'Habitación → cocina',7.43,26.8,0.15,0.8,NULL,NULL,NULL,NULL,NULL,44,N'semilla'),
    ('PB','ventana',NULL,N'Ventana casa',2.93,12.3,0.15,0.9,NULL,NULL,NULL,NULL,NULL,50,N'semilla'),
    ('PB','ventana',NULL,N'Ventana oficina',2.93,22.95,0.15,0.9,NULL,NULL,NULL,NULL,NULL,51,N'semilla'),
    ('PB','ventana',NULL,N'Ventana cocina → tostadero',8.6,28.48,1.0,0.15,NULL,NULL,NULL,NULL,NULL,52,N'semilla'),
    ('PB','ventanal',NULL,N'Ventanal transparente',2.93,28.6,0.15,2.65,NULL,NULL,NULL,NULL,NULL,53,N'semilla'),
    ('PB','vehiculo',NULL,N'Camioneta',0.63,0.65,1.35,2.7,NULL,NULL,NULL,NULL,NULL,60,N'semilla'),
    ('PB','vehiculo',NULL,N'Camioneta',2.93,0.6,1.35,2.7,NULL,NULL,NULL,NULL,NULL,61,N'semilla'),
    ('PB','vehiculo',NULL,N'Camioneta',0.73,4.05,1.35,2.7,NULL,NULL,NULL,NULL,NULL,62,N'semilla'),
    ('PB','contenedor',NULL,N'Contenedor de residuos',3.45,5.0,1.4,1.05,NULL,NULL,NULL,NULL,NULL,63,N'semilla'),
    ('PB','sillas',NULL,N'Sillas · 2 filas de 13 pilas',0.06,8.85,1.0,7.95,NULL,NULL,NULL,NULL,NULL,70,N'semilla'),
    ('PB','rack','P1',N'Rack P1',0,16.8,1.1,2.55,3,4,NULL,NULL,N'niveles a confirmar',80,N'semilla'),
    ('PB','montacargas',NULL,N'Montacargas',0,20.8,1.1,2.1,NULL,NULL,NULL,NULL,NULL,81,N'semilla'),
    ('PB','rack','P2',N'Rack P2',0,24.2,1.1,3.4,4,4,NULL,NULL,N'largo y niveles a confirmar',82,N'semilla'),
    ('PB','rack','P3',N'Rack P3',0,27.6,1.1,2.55,3,4,NULL,NULL,N'largo y niveles a confirmar',83,N'semilla');
END
GO

-- 26/11/2026: PLANO DEL DEPÓSITO — "Estilo" (JSON chico: dónde va el nombre y de qué tamaño).
-- ⚠ En PROD correr a mano.
IF OBJECT_ID('Deposito_PlanoElementos','U') IS NOT NULL AND COL_LENGTH('Deposito_PlanoElementos','Estilo') IS NULL
    ALTER TABLE Deposito_PlanoElementos ADD Estilo NVARCHAR(400) NULL;
GO

-- 27/11/2026: PLANO DEL DEPÓSITO — CALLES. Cada rack tiene hasta dos lados con calle + número
-- (estante C3-R4-A3) y cada producto guardado recuerda de qué lado está (Cara 1/2).
-- ⚠ En PROD correr a mano ANTES de publicar la API.
IF OBJECT_ID('Deposito_PlanoElementos','U') IS NOT NULL AND COL_LENGTH('Deposito_PlanoElementos','Calle1') IS NULL
    ALTER TABLE Deposito_PlanoElementos ADD Calle1 INT NULL, Nro1 INT NULL, Calle2 INT NULL, Nro2 INT NULL;
GO
IF OBJECT_ID('Deposito_EstanteProductos','U') IS NOT NULL AND COL_LENGTH('Deposito_EstanteProductos','Cara') IS NULL
    ALTER TABLE Deposito_EstanteProductos ADD Cara INT NOT NULL CONSTRAINT DF_Deposito_EstanteProductos_Cara DEFAULT 1;
GO
IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_Deposito_EstanteProductos'
           AND object_id = OBJECT_ID('Deposito_EstanteProductos'))
   AND NOT EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                   JOIN sys.indexes i ON i.object_id = ic.object_id AND i.index_id = ic.index_id
                   WHERE i.name = 'UX_Deposito_EstanteProductos' AND c.name = 'Cara')
BEGIN
    DROP INDEX UX_Deposito_EstanteProductos ON Deposito_EstanteProductos;
    CREATE UNIQUE INDEX UX_Deposito_EstanteProductos ON Deposito_EstanteProductos(ElementoId, Cara, Posicion, Nivel, ProductoId);
END
GO

-- 27/11/2026: RECORRER ESTANTES (celu del depósito) — conteo por estante y estantes revisados.
-- ⚠ En PROD correr a mano ANTES de publicar la API.
IF OBJECT_ID('Deposito_EstanteProductos','U') IS NOT NULL AND COL_LENGTH('Deposito_EstanteProductos','CantidadNum') IS NULL
    ALTER TABLE Deposito_EstanteProductos ADD CantidadNum INT NULL, ContadoAt DATETIME2 NULL, ContadoPor NVARCHAR(100) NULL;
GO
IF OBJECT_ID('Deposito_EstanteRevisiones','U') IS NULL
BEGIN
    CREATE TABLE Deposito_EstanteRevisiones (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        ElementoId INT NOT NULL,
        Cara INT NOT NULL CONSTRAINT DF_Deposito_EstanteRevisiones_Cara DEFAULT 1,
        Posicion INT NOT NULL CONSTRAINT DF_Deposito_EstanteRevisiones_Pos DEFAULT 1,
        Nivel INT NOT NULL,
        At DATETIME2 NOT NULL CONSTRAINT DF_Deposito_EstanteRevisiones_At DEFAULT SYSUTCDATETIME(),
        OperadorId INT NULL,
        Por NVARCHAR(100) NULL,
        Productos INT NOT NULL CONSTRAINT DF_Deposito_EstanteRevisiones_Prod DEFAULT 0,
        Ajustes INT NOT NULL CONSTRAINT DF_Deposito_EstanteRevisiones_Aj DEFAULT 0
    );
    CREATE INDEX IX_Deposito_EstanteRevisiones_Estante ON Deposito_EstanteRevisiones(ElementoId, Cara, Posicion, Nivel, At);
END
GO

-- 27/11/2026: PLANO DEL DEPÓSITO — CALLE-FILA-RACK-ALTURA (C3-F4-R2-A3). Fila = línea física de
-- estanterías y NroFila = qué rack de esa fila. ⚠ En PROD correr a mano ANTES de publicar la API.
IF OBJECT_ID('Deposito_PlanoElementos','U') IS NOT NULL AND COL_LENGTH('Deposito_PlanoElementos','Fila') IS NULL
    ALTER TABLE Deposito_PlanoElementos ADD Fila INT NULL, NroFila INT NULL;
GO

-- 27/11/2026: comentario libre por estante (Recorrer estantes / plano). ⚠ En PROD correr a mano ANTES de publicar la API.
IF OBJECT_ID('Deposito_EstanteNotas','U') IS NULL
BEGIN
    CREATE TABLE Deposito_EstanteNotas (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        ElementoId INT NOT NULL,
        Cara INT NOT NULL CONSTRAINT DF_Deposito_EstanteNotas_Cara DEFAULT 1,
        Posicion INT NOT NULL CONSTRAINT DF_Deposito_EstanteNotas_Pos DEFAULT 1,
        Nivel INT NOT NULL,
        Nota NVARCHAR(500) NOT NULL,
        At DATETIME2 NOT NULL CONSTRAINT DF_Deposito_EstanteNotas_At DEFAULT SYSUTCDATETIME(),
        Por NVARCHAR(100) NULL
    );
    CREATE UNIQUE INDEX UX_Deposito_EstanteNotas_Estante ON Deposito_EstanteNotas(ElementoId, Cara, Posicion, Nivel);
END
GO
-- 27/11/2026: lugares que no son racks: "piso" (lugar en el piso de una calle, C3-PISO1) y
-- "estanteria" (estantería suelta con nombre corto, TOST-A3; Elevacion = a qué altura del piso empieza si está amurada).
IF COL_LENGTH('Deposito_PlanoElementos', 'Forma') IS NULL
    ALTER TABLE Deposito_PlanoElementos ADD Forma NVARCHAR(12) NULL, Elevacion DECIMAL(5,2) NULL;
GO

-- 28/11/2026: las PUNTAS (cabeceras) del rack también pueden dar a una calle y llevar mercadería:
-- CallePunta1 = la punta del lado de la entrada (o pared izq. si está girado) = cara 3; CallePunta2 = la otra = cara 4.
IF COL_LENGTH('Deposito_PlanoElementos', 'CallePunta1') IS NULL
    ALTER TABLE Deposito_PlanoElementos ADD CallePunta1 INT NULL, CallePunta2 INT NULL;
GO

-- 28/11/2026: dibujo de lo que hay en el estante aunque no tenga stock (bolsas de café crudo, cajas, bidones…)
-- y una foto del estante. ⚠ En PROD correr a mano ANTES de la API.
IF COL_LENGTH('Deposito_EstanteNotas', 'Dibujo') IS NULL
    ALTER TABLE Deposito_EstanteNotas ADD Dibujo NVARCHAR(20) NULL, DibujoCant INT NULL, DibujoTexto NVARCHAR(100) NULL, Foto NVARCHAR(100) NULL;
GO

-- 28/11/2026: alto de cada altura del rack en cm, de abajo hacia arriba ("136,100,60"). Null = todas iguales.
-- ⚠ En PROD correr a mano ANTES de la API.
IF COL_LENGTH('Deposito_PlanoElementos', 'AlturasCm') IS NULL
    ALTER TABLE Deposito_PlanoElementos ADD AlturasCm NVARCHAR(80) NULL;
GO
-- 28/11/2026: ajustes sueltos del depósito (PIN del QR del estante para los que no tienen usuario).
-- ⚠ En PROD correr a mano ANTES de publicar la API. El PIN arranca en 6138 (se cambia desde el plano).
IF OBJECT_ID('Deposito_Ajustes','U') IS NULL
BEGIN
    CREATE TABLE Deposito_Ajustes (
        Clave NVARCHAR(50) NOT NULL PRIMARY KEY,
        Valor NVARCHAR(200) NOT NULL,
        At DATETIME2 NOT NULL CONSTRAINT DF_Deposito_Ajustes_At DEFAULT SYSUTCDATETIME(),
        Por NVARCHAR(100) NULL
    );
END
GO
IF NOT EXISTS (SELECT 1 FROM Deposito_Ajustes WHERE Clave = 'PinEstantePublico')
    INSERT INTO Deposito_Ajustes (Clave, Valor, Por) VALUES ('PinEstantePublico', '6138', 'sistema');
GO

-- 29/11/2026: Tienda web (frikaf.com.ar) manejada desde el sistema: lo que el dueño cambia por producto
-- (ocultar, destacar, precio propio, oferta), las tarjetas del 🔥 Remate y los ajustes (portada, colores,
-- precios automáticos). ⚠ En PROD correr a mano ANTES de publicar la API.
IF OBJECT_ID('Tienda_Productos','U') IS NULL
BEGIN
    CREATE TABLE Tienda_Productos (
        ProductoId INT NOT NULL PRIMARY KEY,
        Oculto BIT NOT NULL CONSTRAINT DF_Tienda_Productos_Oculto DEFAULT 0,
        Destacado BIT NOT NULL CONSTRAINT DF_Tienda_Productos_Destacado DEFAULT 0,
        PrecioPropio DECIMAL(18,2) NULL,
        Oferta BIT NOT NULL CONSTRAINT DF_Tienda_Productos_Oferta DEFAULT 0,
        UpdatedAt DATETIME2 NOT NULL CONSTRAINT DF_Tienda_Productos_At DEFAULT SYSUTCDATETIME(),
        Por NVARCHAR(100) NULL
    );
END
GO
IF OBJECT_ID('Tienda_Remate','U') IS NULL
BEGIN
    CREATE TABLE Tienda_Remate (
        Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
        Codigos NVARCHAR(500) NOT NULL,
        Titulo NVARCHAR(200) NULL,
        Frase NVARCHAR(300) NULL,
        Precio DECIMAL(18,2) NOT NULL,
        PrecioAntes DECIMAL(18,2) NULL,
        Quedan INT NULL,
        Total INT NULL,
        Hasta DATETIME2 NULL,
        Visible BIT NOT NULL CONSTRAINT DF_Tienda_Remate_Visible DEFAULT 1,
        Fotos NVARCHAR(MAX) NULL,
        Orden INT NOT NULL CONSTRAINT DF_Tienda_Remate_Orden DEFAULT 0,
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_Tienda_Remate_Created DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NOT NULL CONSTRAINT DF_Tienda_Remate_Updated DEFAULT SYSUTCDATETIME(),
        Por NVARCHAR(100) NULL
    );
END
GO
IF OBJECT_ID('Tienda_Ajustes','U') IS NULL
BEGIN
    CREATE TABLE Tienda_Ajustes (
        Clave NVARCHAR(50) NOT NULL PRIMARY KEY,
        Valor NVARCHAR(MAX) NOT NULL,
        At DATETIME2 NOT NULL CONSTRAINT DF_Tienda_Ajustes_At DEFAULT SYSUTCDATETIME(),
        Por NVARCHAR(100) NULL
    );
END
GO
-- 2026-11-30: ☁ Nube (archivos por secciones) + 📤 Compartir (tarjeta que le salta al otro)
IF OBJECT_ID('Nube_Secciones','U') IS NULL
BEGIN
    CREATE TABLE Nube_Secciones (
        Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
        Nombre NVARCHAR(80) NOT NULL,
        Emoji NVARCHAR(16) NULL,
        Orden INT NOT NULL CONSTRAINT DF_Nube_Secciones_Orden DEFAULT 0,
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_Nube_Secciones_Created DEFAULT SYSUTCDATETIME()
    );
    INSERT INTO Nube_Secciones (Nombre, Emoji, Orden) VALUES (N'Programas', N'💻', 1), (N'Para depósito', N'📄', 2), (N'Varios', N'📁', 3);
END
GO
IF OBJECT_ID('Nube_Archivos','U') IS NULL
BEGIN
    CREATE TABLE Nube_Archivos (
        Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
        SeccionId INT NOT NULL,
        Nombre NVARCHAR(255) NOT NULL,
        Archivo NVARCHAR(400) NOT NULL,
        Tamano BIGINT NOT NULL CONSTRAINT DF_Nube_Archivos_Tamano DEFAULT 0,
        Nota NVARCHAR(1000) NULL,
        SubidoPor NVARCHAR(120) NULL,
        SubidoAt DATETIME2 NOT NULL CONSTRAINT DF_Nube_Archivos_At DEFAULT SYSUTCDATETIME(),
        Descargas INT NOT NULL CONSTRAINT DF_Nube_Archivos_Desc DEFAULT 0
    );
END
GO
IF OBJECT_ID('Compartidos','U') IS NULL
BEGIN
    CREATE TABLE Compartidos (
        Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
        DeUserId INT NOT NULL,
        DeNombre NVARCHAR(120) NOT NULL,
        Tipo NVARCHAR(20) NOT NULL,
        Titulo NVARCHAR(200) NOT NULL,
        Detalle NVARCHAR(2000) NULL,
        Url NVARCHAR(500) NULL,
        ArchivoId INT NULL,
        VentaId INT NULL,
        Mensaje NVARCHAR(1000) NULL,
        Urgente BIT NOT NULL CONSTRAINT DF_Compartidos_Urgente DEFAULT 0,
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_Compartidos_Created DEFAULT SYSUTCDATETIME()
    );
END
GO
IF OBJECT_ID('Compartidos_Destinos','U') IS NULL
BEGIN
    CREATE TABLE Compartidos_Destinos (
        Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
        CompartidoId INT NOT NULL,
        UserId INT NOT NULL,
        VistoAt DATETIME2 NULL,
        VistoPor NVARCHAR(120) NULL
    );
    CREATE INDEX IX_Compartidos_Destinos_User ON Compartidos_Destinos (UserId, VistoAt);
END
GO

-- 30/11/2026: qué tienen que hacer con lo compartido (ver/imprimir/instalar) + ✓ Listo del depósito
IF COL_LENGTH('Compartidos','Accion') IS NULL
    ALTER TABLE Compartidos ADD Accion NVARCHAR(20) NOT NULL CONSTRAINT DF_Compartidos_Accion DEFAULT 'ver';
GO
IF COL_LENGTH('Compartidos','Copias') IS NULL
    ALTER TABLE Compartidos ADD Copias INT NULL;
GO
IF COL_LENGTH('Compartidos_Destinos','HechoAt') IS NULL
    ALTER TABLE Compartidos_Destinos ADD HechoAt DATETIME2 NULL, HechoPor NVARCHAR(120) NULL;
GO

-- 30/11/2026: comprobantes de pago y nóminas vinculados al pago.
-- Nom_NominaArchivos: Tipo ('nomina' / 'comprobante' / 'otro'; NULL = viejo, se muestra como "otro")
-- y PagoId (el pago de Nom_Pagos al que pertenece el comprobante). Si se borra el pago, el archivo
-- queda en la liquidación (la API le saca el PagoId).
-- ⚠ En PROD correr a mano ANTES de publicar la API (sqlcmd con -I).
IF COL_LENGTH('Nom_NominaArchivos','Tipo') IS NULL
    ALTER TABLE Nom_NominaArchivos ADD Tipo NVARCHAR(20) NULL;
GO
IF COL_LENGTH('Nom_NominaArchivos','PagoId') IS NULL
    ALTER TABLE Nom_NominaArchivos ADD PagoId INT NULL;
GO
-- Comprobantes de los pagos a proveedores. El contenido va EN LA BASE para que entre en los backups.
IF OBJECT_ID('Cafe_PagoProveedorArchivos','U') IS NULL
BEGIN
    CREATE TABLE Cafe_PagoProveedorArchivos (
        Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
        PagoId INT NOT NULL,
        FileName NVARCHAR(255) NOT NULL,
        ContentType NVARCHAR(120) NOT NULL DEFAULT 'application/pdf',
        FileSize BIGINT NOT NULL DEFAULT 0,
        Contenido VARBINARY(MAX) NOT NULL,
        UploadedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        UploadedBy NVARCHAR(120) NULL,
        CONSTRAINT FK_CafePagoProvArch_Pago FOREIGN KEY (PagoId) REFERENCES Cafe_PagosProveedor(Id) ON DELETE CASCADE
    );
    CREATE INDEX IX_CafePagoProvArch_Pago ON Cafe_PagoProveedorArchivos (PagoId);
END
GO

-- 30/11/2026: DINA (ahorro). Todo va cifrado en DatosEnc con la clave de Nitro (AES-256-GCM).
-- ⚠ En PROD correr a mano ANTES de publicar la API (sqlcmd con -I).
IF OBJECT_ID('Dina_Movimientos','U') IS NULL
BEGIN
    CREATE TABLE Dina_Movimientos (
        Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
        DatosEnc NVARCHAR(MAX) NOT NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        CreatedBy NVARCHAR(120) NULL,
        UpdatedAt DATETIME2 NULL
    );
END
GO

-- 01/12/2026: sellos del cierre de la venta (SOLO ENTREGAR, URGENTE, frases propias) + sellos propios guardados.
-- ⚠ En PROD correr a mano ANTES de publicar la API.
IF COL_LENGTH('Cafe_Ventas','Sellos') IS NULL
    ALTER TABLE Cafe_Ventas ADD Sellos NVARCHAR(500) NULL;
GO
IF COL_LENGTH('Cafe_Settings','SellosGuardados') IS NULL
    ALTER TABLE Cafe_Settings ADD SellosGuardados NVARCHAR(2000) NULL;
GO

-- 02/12/2026: "Vuelven al depósito" (Stock). Ventas MeLi devueltas o no entregadas, con todo lo que informa MeLi
-- (reclamo, motivo, envío de vuelta, mensajes) y lo que hizo el depósito al recibirlas.
-- ⚠ En PROD correr a mano ANTES de publicar la API (sqlcmd con -I).
IF OBJECT_ID('Meli_Devoluciones','U') IS NULL
BEGIN
    CREATE TABLE Meli_Devoluciones (
        Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
        MeliOrderId BIGINT NOT NULL,
        MeliAccountId INT NOT NULL,
        ItemId NVARCHAR(40) NOT NULL,
        ItemTitle NVARCHAR(300) NULL,
        Cantidad INT NOT NULL,
        UnitPrice DECIMAL(18,2) NOT NULL DEFAULT 0,
        BuyerNickname NVARCHAR(120) NULL,
        VentaFecha DATETIME2 NOT NULL,
        PackId BIGINT NULL,
        ShippingId BIGINT NULL,
        Origen NVARCHAR(20) NOT NULL DEFAULT 'DEVOLUCION',
        EntregadaCompradorAt DATETIME2 NULL,
        ClaimId BIGINT NULL,
        ClaimTipo NVARCHAR(30) NULL,
        ClaimEstado NVARCHAR(30) NULL,
        ReasonId NVARCHAR(30) NULL,
        ReasonTexto NVARCHAR(300) NULL,
        CantidadReclamada INT NULL,
        ReclamoAt DATETIME2 NULL,
        Resolucion NVARCHAR(60) NULL,
        ResueltoPor NVARCHAR(30) NULL,
        ResueltoAt DATETIME2 NULL,
        Cobertura BIT NULL,
        ConDevolucion BIT NULL,
        ReturnId BIGINT NULL,
        ReturnEstado NVARCHAR(40) NULL,
        PlataEstado NVARCHAR(40) NULL,
        VueltaShipmentId BIGINT NULL,
        VueltaTracking NVARCHAR(80) NULL,
        VueltaDestino NVARCHAR(300) NULL,
        VueltaCreadaAt DATETIME2 NULL,
        VueltaSalioAt DATETIME2 NULL,
        VueltaLlegoAt DATETIME2 NULL,
        MensajesJson NVARCHAR(MAX) NULL,
        Estado NVARCHAR(20) NOT NULL DEFAULT 'POR_RECIBIR',
        CantidadOk INT NULL,
        ConfirmadoPor NVARCHAR(120) NULL,
        ConfirmadoAt DATETIME2 NULL,
        Nota NVARCHAR(500) NULL,
        SyncAt DATETIME2 NULL,
        SyncError NVARCHAR(300) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NULL
    );
    CREATE UNIQUE INDEX UX_MeliDevoluciones_OrdenItem ON Meli_Devoluciones (MeliOrderId, ItemId);
    CREATE INDEX IX_MeliDevoluciones_Estado ON Meli_Devoluciones (Estado);
END
GO

-- 2026-12-04: alquileres, horario y comentario de la entrega y del retiro (opcionales)
IF COL_LENGTH('Alq_Reservas','HoraEntrega') IS NULL ALTER TABLE Alq_Reservas ADD HoraEntrega NVARCHAR(8) NULL;
GO
IF COL_LENGTH('Alq_Reservas','HoraRetiro') IS NULL ALTER TABLE Alq_Reservas ADD HoraRetiro NVARCHAR(8) NULL;
GO
IF COL_LENGTH('Alq_Reservas','NotaEntrega') IS NULL ALTER TABLE Alq_Reservas ADD NotaEntrega NVARCHAR(300) NULL;
GO
IF COL_LENGTH('Alq_Reservas','NotaRetiro') IS NULL ALTER TABLE Alq_Reservas ADD NotaRetiro NVARCHAR(300) NULL;
GO

-- 2026-12-04: alquileres, comentario corto del evento + entrega y retiro sin fecha cargada
IF COL_LENGTH('Alq_Reservas','NotaEvento') IS NULL ALTER TABLE Alq_Reservas ADD NotaEvento NVARCHAR(300) NULL;
GO
IF COL_LENGTH('Alq_Reservas','EntregaSinFecha') IS NULL ALTER TABLE Alq_Reservas ADD EntregaSinFecha BIT NOT NULL CONSTRAINT DF_AlqReservas_EntregaSinFecha DEFAULT 0;
GO
IF COL_LENGTH('Alq_Reservas','RetiroSinFecha') IS NULL ALTER TABLE Alq_Reservas ADD RetiroSinFecha BIT NOT NULL CONSTRAINT DF_AlqReservas_RetiroSinFecha DEFAULT 0;
GO

-- 15/12/2026: quién tuvo cada alquiler y de quién pasó a quién (lo escribe la API sola al guardar).
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='Alq_RepartoHistorial')
BEGIN
    CREATE TABLE Alq_RepartoHistorial (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        ReservaId INT NOT NULL,
        Quien NVARCHAR(100) NULL,
        Desde NVARCHAR(20) NULL,
        Detalle NVARCHAR(500) NOT NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
    );
    CREATE INDEX IX_AlqRepartoHistorial_Reserva ON Alq_RepartoHistorial(ReservaId, CreatedAt);
END
GO

-- 16/12/2026: lo que el cliente pagó de más y nos quedamos nosotros (no le queda a favor).
IF COL_LENGTH('Cafe_CobranzasComprobantes','NosLoQuedamos') IS NULL
    ALTER TABLE Cafe_CobranzasComprobantes ADD NosLoQuedamos BIT NOT NULL CONSTRAINT DF_CafeCobComps_NosLoQuedamos DEFAULT 0;
GO

-- 16/12/2026: bolsas de café crudo (solapa Crudo de /cafe/stock-cafe) y su historial.
-- ⚠ En PROD correr a mano ANTES de publicar la API.
IF OBJECT_ID('Cafe_Crudos','U') IS NULL
BEGIN
    CREATE TABLE Cafe_Crudos (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Nombre NVARCHAR(30) NOT NULL,
        KgBolsa DECIMAL(6,2) NOT NULL CONSTRAINT DF_CafeCrudos_Kg DEFAULT 60,
        Bolsas DECIMAL(9,2) NOT NULL CONSTRAINT DF_CafeCrudos_Bolsas DEFAULT 0,
        IsActive BIT NOT NULL CONSTRAINT DF_CafeCrudos_Activo DEFAULT 1,
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_CafeCrudos_Created DEFAULT SYSUTCDATETIME(),
        UltimoMovimientoAt DATETIME2 NULL
    );
END
GO
IF OBJECT_ID('Cafe_CrudoMovimientos','U') IS NULL
BEGIN
    CREATE TABLE Cafe_CrudoMovimientos (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        CrudoId INT NOT NULL CONSTRAINT FK_CafeCrudoMov_Crudo REFERENCES Cafe_Crudos(Id),
        Tipo NVARCHAR(12) NOT NULL,   -- COMPRA | TUESTE | CORRECCION
        Antes DECIMAL(9,2) NOT NULL,
        Despues DECIMAL(9,2) NOT NULL,
        Grupo UNIQUEIDENTIFIER NOT NULL,
        Usuario NVARCHAR(100) NULL,
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_CafeCrudoMov_Created DEFAULT SYSUTCDATETIME()
    );
    CREATE INDEX IX_CafeCrudoMov_Crudo ON Cafe_CrudoMovimientos(CrudoId, Id);
END
GO
-- 24/12/2026: tono de la bolsa. ⚠ En PROD correr a mano ANTES de publicar la API. Idempotente.
IF COL_LENGTH('Cafe_Crudos','Tono') IS NULL
    ALTER TABLE Cafe_Crudos ADD Tono NVARCHAR(12) NULL;
GO

-- 2026-12-17: "∞" por producto (MeLi ve siempre 100; StockUnidades negativo = falta conseguir)
IF COL_LENGTH('Cafe_Productos','StockInfinito') IS NULL
    ALTER TABLE Cafe_Productos ADD StockInfinito BIT NOT NULL CONSTRAINT DF_CafeProductos_StockInfinito DEFAULT 0;
GO

-- 18/12/2026: redirigidas leídas del grupo de WhatsApp Web (Voladoras): lo que dice el comprobante, dudas y repetidas.
-- ⚠ En PROD correr a mano ANTES de publicar la API. Idempotente.
IF COL_LENGTH('Cafe_RedirigidasPendientes','Origen') IS NULL
    ALTER TABLE Cafe_RedirigidasPendientes ADD Origen NVARCHAR(10) NULL, Duda NVARCHAR(250) NULL, RepetidaDeId INT NULL,
        PosibleCobranzaId INT NULL, Operacion NVARCHAR(40) NULL, PagadorNombre NVARCHAR(120) NULL, PagadorCuit NVARCHAR(11) NULL;
GO
IF COL_LENGTH('Gastos_GrupoMensajes','RediId') IS NULL
    ALTER TABLE Gastos_GrupoMensajes ADD RediId INT NULL;
GO

-- 19/12/2026: sueldos — plata a cuenta de un empleado y pagos repartidos entre conceptos.
-- ⚠ En PROD correr a mano ANTES de publicar la API. Idempotente.
IF COL_LENGTH('Nom_Pagos','Grupo') IS NULL
    ALTER TABLE Nom_Pagos ADD Grupo UNIQUEIDENTIFIER NULL, CobranzaMedioId INT NULL, ACuentaId INT NULL;
GO
IF OBJECT_ID('Nom_ACuenta','U') IS NULL
BEGIN
    CREATE TABLE Nom_ACuenta (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        EmpleadoId INT NOT NULL CONSTRAINT FK_NomACuenta_Emp REFERENCES Nom_Empleados(Id),
        Fecha DATE NOT NULL,
        Monto DECIMAL(18,2) NOT NULL,
        Metodo NVARCHAR(50) NOT NULL,
        Detalle NVARCHAR(500) NULL,
        CajaId INT NULL,
        CajaMovimientoId INT NULL,
        Grupo UNIQUEIDENTIFIER NULL,
        CobranzaMedioId INT NULL,
        CargadoPor NVARCHAR(120) NULL,
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_NomACuenta_Created DEFAULT SYSUTCDATETIME()
    );
    CREATE INDEX IX_NomACuenta_Emp ON Nom_ACuenta(EmpleadoId);
END
GO
-- 21/12/2026: mensajes del grupo de pedidos de WhatsApp ("Imprimir pedidos de Osmar") → ventanita en Nueva venta y Depósito.
-- ⚠ En PROD correr a mano ANTES de publicar la API. Idempotente.
IF OBJECT_ID('Ventas_PedidosGrupo','U') IS NULL
CREATE TABLE Ventas_PedidosGrupo (
    Id INT IDENTITY(1,1) PRIMARY KEY,
    Grupo NVARCHAR(120) NOT NULL,
    Clave NVARCHAR(200) NOT NULL,
    Autor NVARCHAR(120) NULL,
    Mio BIT NOT NULL,
    Texto NVARCHAR(2000) NOT NULL,
    Cuando DATETIME2 NOT NULL,
    Fotos NVARCHAR(MAX) NULL,
    SinFoto BIT NOT NULL,
    Documento NVARCHAR(200) NULL,
    Estado NVARCHAR(10) NULL,
    VentaId INT NULL,
    MarcadoPor NVARCHAR(120) NULL,
    MarcadoAt DATETIME2 NULL,
    Reaccion NVARCHAR(10) NULL,
    ReaccionDetalle NVARCHAR(200) NULL,
    CreatedAt DATETIME2 NOT NULL,
    CONSTRAINT UX_PedidosGrupo_Clave UNIQUE (Grupo, Clave)
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_PedidosGrupo_Cuando')
    CREATE INDEX IX_PedidosGrupo_Cuando ON Ventas_PedidosGrupo(Cuando);
GO
-- 22/12/2026: botón "Sugerir" de los pedidos del grupo: qué producto se aceptó para cada forma de escribirlo.
-- ⚠ En PROD correr a mano ANTES de publicar la API. Idempotente.
IF OBJECT_ID('Ventas_PedidosGrupoAprendido','U') IS NULL
CREATE TABLE Ventas_PedidosGrupoAprendido (
    Id INT IDENTITY(1,1) PRIMARY KEY,
    Clave NVARCHAR(200) NOT NULL,
    ClienteId INT NOT NULL,
    ProductoId INT NOT NULL,
    Formato NVARCHAR(20) NOT NULL,
    Molienda NVARCHAR(40) NULL,
    UpdatedAt DATETIME2 NOT NULL,
    CONSTRAINT UX_PedidosGrupoAprendido UNIQUE (Clave, ClienteId)
);
GO
-- 23/12/2026: Mapeo, quién puso cada parada y con qué botón ("DARIO · Traer masivo").
-- ⚠ En PROD correr a mano ANTES de publicar la API. Idempotente.
IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name='TraidaPor' AND Object_ID=Object_ID('MapeoStops'))
    ALTER TABLE MapeoStops ADD TraidaPor NVARCHAR(80) NULL;
GO

-- 23/12/2026: fichaje. Horas fijas para el pago (la real queda aparte), salidas por aprobar y días visibles.
-- ⚠ En PROD correr a mano ANTES de publicar la API (db/patch_fichaje_salidas.sql). Idempotente.
IF COL_LENGTH('HorasExtras_Registros','EntradaReal') IS NULL ALTER TABLE HorasExtras_Registros ADD EntradaReal TIME NULL, SalidaReal TIME NULL;
GO
IF COL_LENGTH('HorasExtras_Empleados','EntradaFija') IS NULL
    ALTER TABLE HorasExtras_Empleados ADD EntradaFija TIME NULL, SalidaFija TIME NULL, EntradaFijaSabado TIME NULL, SalidaFijaSabado TIME NULL,
        ToleranciaSalidaMin INT NOT NULL CONSTRAINT DF_HE_Emp_TolSalida DEFAULT 15,
        AvisoAntesMin INT NOT NULL CONSTRAINT DF_HE_Emp_AvisoAntes DEFAULT 30,
        HorasFijasDesde DATE NULL, DiasVisibles INT NULL,
        FicharRemoto BIT NOT NULL CONSTRAINT DF_HE_Emp_FicharRemoto DEFAULT 0;
GO
IF NOT EXISTS (SELECT * FROM sys.tables WHERE name='HorasExtras_Pendientes')
BEGIN
    CREATE TABLE HorasExtras_Pendientes (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        EmpleadoId INT NOT NULL CONSTRAINT FK_HEPendientes_Empleado REFERENCES HorasExtras_Empleados(Id) ON DELETE CASCADE,
        Fecha DATE NOT NULL,
        Tipo NVARCHAR(20) NOT NULL,
        Hora TIME NOT NULL,
        Origen NVARCHAR(20) NOT NULL,
        Motivo NVARCHAR(80) NULL,
        Comentario NVARCHAR(400) NULL,
        Lat DECIMAL(10,7) NULL, Lon DECIMAL(10,7) NULL, DistanciaM INT NULL,
        Estado NVARCHAR(20) NOT NULL DEFAULT 'PENDIENTE',
        HoraFinal TIME NULL,
        ResueltoPor NVARCHAR(120) NULL, ResueltoAt DATETIME2 NULL,
        ClienteId NVARCHAR(64) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
    );
    CREATE INDEX IX_HEPendientes_Estado ON HorasExtras_Pendientes(Estado, Fecha);
    CREATE INDEX IX_HEPendientes_EmpFecha ON HorasExtras_Pendientes(EmpleadoId, Fecha);
END
GO

-- 24/12/2026: ficha de cada bolsa de crudo (proveedor, comentarios, documentos) y bolsas por estante del plano.
-- ⚠ En PROD correr a mano ANTES de publicar la API. Idempotente.
IF COL_LENGTH('Cafe_Crudos','ProveedorId') IS NULL
    ALTER TABLE Cafe_Crudos ADD ProveedorId INT NULL CONSTRAINT FK_CafeCrudos_Proveedor REFERENCES Cafe_Proveedores(Id);
GO
IF COL_LENGTH('Cafe_Crudos','Version') IS NULL
    ALTER TABLE Cafe_Crudos ADD Version ROWVERSION;
GO
IF COL_LENGTH('Cafe_CrudoMovimientos','Detalle') IS NULL
    ALTER TABLE Cafe_CrudoMovimientos ADD Detalle NVARCHAR(300) NULL, Lugares NVARCHAR(MAX) NULL;
GO
IF OBJECT_ID('Cafe_CrudoUbicaciones','U') IS NULL
BEGIN
    CREATE TABLE Cafe_CrudoUbicaciones (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        CrudoId INT NOT NULL CONSTRAINT FK_CafeCrudoUbi_Crudo REFERENCES Cafe_Crudos(Id),
        ElementoId INT NOT NULL CONSTRAINT FK_CafeCrudoUbi_Elemento REFERENCES Deposito_PlanoElementos(Id),
        Cara INT NOT NULL,
        Posicion INT NOT NULL,
        Nivel INT NOT NULL,
        Bolsas DECIMAL(9,2) NOT NULL CONSTRAINT CK_CafeCrudoUbi_Bolsas CHECK (Bolsas > 0)
    );
    CREATE UNIQUE INDEX UX_CafeCrudoUbi ON Cafe_CrudoUbicaciones(CrudoId, ElementoId, Cara, Posicion, Nivel);
    CREATE INDEX IX_CafeCrudoUbi_Elemento ON Cafe_CrudoUbicaciones(ElementoId);
END
GO
IF OBJECT_ID('Cafe_CrudoComentarios','U') IS NULL
BEGIN
    CREATE TABLE Cafe_CrudoComentarios (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        CrudoId INT NOT NULL CONSTRAINT FK_CafeCrudoCom_Crudo REFERENCES Cafe_Crudos(Id),
        Texto NVARCHAR(500) NOT NULL,
        Usuario NVARCHAR(100) NULL,
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_CafeCrudoCom_Created DEFAULT SYSUTCDATETIME()
    );
    CREATE INDEX IX_CafeCrudoCom_Crudo ON Cafe_CrudoComentarios(CrudoId);
END
GO
IF OBJECT_ID('Cafe_CrudoArchivos','U') IS NULL
BEGIN
    CREATE TABLE Cafe_CrudoArchivos (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        CrudoId INT NOT NULL CONSTRAINT FK_CafeCrudoArc_Crudo REFERENCES Cafe_Crudos(Id),
        Nombre NVARCHAR(200) NOT NULL,
        Archivo NVARCHAR(60) NOT NULL,
        Tamano BIGINT NOT NULL,
        Usuario NVARCHAR(100) NULL,
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_CafeCrudoArc_Created DEFAULT SYSUTCDATETIME()
    );
    CREATE INDEX IX_CafeCrudoArc_Crudo ON Cafe_CrudoArchivos(CrudoId);
END
GO

-- 24/12/2026: café ELABORADO (crudo que se manda a tostar afuera, ej. Cartujano, y vuelve en las mismas bolsas).
-- ⚠ En PROD correr a mano ANTES de publicar la API. Idempotente.
IF COL_LENGTH('Cafe_Crudos','Elaborado') IS NULL
    ALTER TABLE Cafe_Crudos ADD Elaborado BIT NOT NULL CONSTRAINT DF_CafeCrudos_Elaborado DEFAULT 0;
GO
-- el elaborado se puede llamar igual que su crudo, y repetirse con otro peso de bolsa
IF INDEXPROPERTY(OBJECT_ID('Cafe_Crudos'),'UX_CafeCrudos_Nombre','IndexID') IS NOT NULL
    DROP INDEX UX_CafeCrudos_Nombre ON Cafe_Crudos;
GO
IF INDEXPROPERTY(OBJECT_ID('Cafe_Crudos'),'UX_CafeCrudos_NombreTipo','IndexID') IS NULL
   AND INDEXPROPERTY(OBJECT_ID('Cafe_Crudos'),'UX_CafeCrudos_NombreTipoProv','IndexID') IS NULL   -- 31/12: lo reemplaza
    CREATE UNIQUE INDEX UX_CafeCrudos_NombreTipo ON Cafe_Crudos(Elaborado, Nombre, KgBolsa);
GO
IF OBJECT_ID('Cafe_CrudoEnvios','U') IS NULL
BEGIN
    CREATE TABLE Cafe_CrudoEnvios (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        CrudoId INT NOT NULL CONSTRAINT FK_CafeCrudoEnv_Crudo REFERENCES Cafe_Crudos(Id),
        ProveedorId INT NOT NULL CONSTRAINT FK_CafeCrudoEnv_Prov REFERENCES Cafe_Proveedores(Id),
        Bolsas DECIMAL(9,2) NOT NULL,
        Pendientes DECIMAL(9,2) NOT NULL CONSTRAINT CK_CafeCrudoEnv_Pend CHECK (Pendientes >= 0),
        KgBolsa DECIMAL(6,2) NOT NULL,
        Grupo UNIQUEIDENTIFIER NOT NULL,
        Usuario NVARCHAR(100) NULL,
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_CafeCrudoEnv_Created DEFAULT SYSUTCDATETIME(),
        Version ROWVERSION
    );
    CREATE INDEX IX_CafeCrudoEnv_Crudo ON Cafe_CrudoEnvios(CrudoId);
END
GO
IF COL_LENGTH('Cafe_CrudoMovimientos','EnvioId') IS NULL
    ALTER TABLE Cafe_CrudoMovimientos ADD EnvioId INT NULL, EnvioBolsas DECIMAL(9,2) NULL;
GO

-- ============================================================
-- 2026-12-26: editor de etiquetas térmicas (/etiquetas): modelos compartidos. Medidas en mm.
-- Los dos modelos de arranque se cargan solo al crear la tabla.
-- ============================================================
IF OBJECT_ID('Etiquetas_Modelos','U') IS NULL
BEGIN
    CREATE TABLE Etiquetas_Modelos (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Nombre NVARCHAR(100) NOT NULL,
        Ancho DECIMAL(6,1) NOT NULL,
        Alto DECIMAL(6,1) NOT NULL,
        Troquel DECIMAL(6,1) NOT NULL CONSTRAINT DF_EtiqMod_Troquel DEFAULT 0,
        Diseno NVARCHAR(MAX) NOT NULL,
        Version INT NOT NULL CONSTRAINT DF_EtiqMod_Version DEFAULT 1,
        Activo BIT NOT NULL CONSTRAINT DF_EtiqMod_Activo DEFAULT 1,
        CreadoPor NVARCHAR(100) NULL,
        EditadoPor NVARCHAR(100) NULL,
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_EtiqMod_Created DEFAULT SYSUTCDATETIME(),
        UpdatedAt DATETIME2 NOT NULL CONSTRAINT DF_EtiqMod_Updated DEFAULT SYSUTCDATETIME()
    );
    INSERT INTO Etiquetas_Modelos (Nombre, Ancho, Alto, Troquel, Diseno) VALUES
    (N'Vencimiento', 50, 25, 0, N'[{"t":"texto","x":2,"y":1.6,"w":46,"h":4.8,"txt":"{Producto}","tam":4.2,"negrita":true,"al":"i","giro":0},{"t":"linea","x":2,"y":7,"w":46,"h":0.4,"gr":0.4},{"t":"texto","x":2,"y":8.2,"w":46,"h":3.4,"txt":"VENCE","tam":3,"al":"i","giro":0},{"t":"texto","x":2,"y":11,"w":46,"h":9,"txt":"{Vence}","tam":8,"negrita":true,"al":"i","giro":0},{"t":"texto","x":2,"y":20.8,"w":46,"h":2.7,"txt":"Lote {Lote} · Envasado {Envasado}","tam":2.4,"al":"i","giro":0}]'),
    (N'Frágil con contenido', 100, 150, 0, N'[{"t":"caja","x":4,"y":4,"w":92,"h":142,"gr":0.8,"redondo":true},{"t":"texto","x":10,"y":12,"w":64,"h":19,"txt":"FRÁGIL","tam":17,"negrita":true,"al":"i","giro":0},{"t":"simbolo","x":76,"y":10,"w":15,"h":20,"id":"copa"},{"t":"linea","x":4,"y":35,"w":92,"h":0.8,"gr":0.8},{"t":"texto","x":10,"y":41,"w":80,"h":6.7,"txt":"Contenido","tam":6,"al":"i","giro":0},{"t":"texto","x":10,"y":50,"w":80,"h":22.4,"txt":"{Contenido}","tam":10,"negrita":true,"al":"i","giro":0},{"t":"linea","x":10,"y":82,"w":80,"h":0.5,"gr":0.5,"punt":true},{"t":"simbolo","x":36,"y":92,"w":28,"h":30,"id":"arriba"},{"t":"texto","x":10,"y":126,"w":80,"h":7.8,"txt":"este lado para arriba","tam":7,"al":"c","giro":0}]');
END
GO

-- 28/12/2026: ME1, nombre y DNI de quien recibió (los carga el repartidor al marcar entregado).
-- En PROD correr a mano ANTES de publicar la API. Idempotente.
IF COL_LENGTH('MeliShipments','RecibioNombre') IS NULL
    ALTER TABLE MeliShipments ADD RecibioNombre NVARCHAR(100) NULL, RecibioDni NVARCHAR(20) NULL;
GO

-- 28/12/2026: pedidos del grupo: cuántas veces falló poner el 💻 (se reintenta solo en la lectura siguiente, hasta 3 veces).
-- ⚠ En PROD correr a mano ANTES de publicar la API. Idempotente.
IF COL_LENGTH('Ventas_PedidosGrupo','ReaccionIntentos') IS NULL
    ALTER TABLE Ventas_PedidosGrupo ADD ReaccionIntentos INT NOT NULL CONSTRAINT DF_PedidosGrupo_ReacInt DEFAULT 0;
GO
-- Emoji puesto a mano en un pedido sin cargar (❌ no se puede / ⏳ después). NULL = el 💻 de cargado.
IF COL_LENGTH('Ventas_PedidosGrupo','ReaccionEmoji') IS NULL
    ALTER TABLE Ventas_PedidosGrupo ADD ReaccionEmoji NVARCHAR(8) COLLATE Latin1_General_BIN2 NULL;
GO

-- 30/12/2026: facturas que emitimos nosotros para ventas de MercadoLibre que MeLi no facturó (botón Facturar en Órdenes).
-- ⚠ En PROD correr a mano ANTES de publicar la API. Idempotente.
IF OBJECT_ID('Meli_FacturasPropias','U') IS NULL
BEGIN
    CREATE TABLE Meli_FacturasPropias (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        SaleKey BIGINT NOT NULL,
        MeliAccountId INT NOT NULL,
        OrderIds NVARCHAR(MAX) NOT NULL,
        Estado NVARCHAR(20) NOT NULL,
        ArcaWebserviceAccountId INT NOT NULL,
        CbteTipo INT NOT NULL,
        PtoVta INT NOT NULL,
        CbteNro INT NULL,
        Cae NVARCHAR(20) NULL,
        CaeVto NVARCHAR(8) NULL,
        Fecha DATETIME2 NOT NULL,
        DocTipo INT NOT NULL,
        DocNro NVARCHAR(20) NOT NULL,
        ReceptorNombre NVARCHAR(200) NOT NULL,
        ReceptorDomicilio NVARCHAR(300) NULL,
        CondicionIvaId INT NOT NULL,
        ImpNeto DECIMAL(18,2) NOT NULL DEFAULT 0,
        ImpIva DECIMAL(18,2) NOT NULL DEFAULT 0,
        ImpTotal DECIMAL(18,2) NOT NULL DEFAULT 0,
        ItemsJson NVARCHAR(MAX) NOT NULL,
        CreadoPor NVARCHAR(100) NULL,
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
    );
    CREATE UNIQUE INDEX UX_MeliFacturasPropias_SaleKey ON Meli_FacturasPropias (SaleKey);
END
GO

-- 30/12/2026: PDF de esas facturas adjuntado a la venta en MercadoLibre.
-- ⚠ En PROD correr a mano ANTES de publicar la API. Idempotente.
IF COL_LENGTH('Meli_FacturasPropias','MeliSubidaAt') IS NULL
    ALTER TABLE Meli_FacturasPropias ADD MeliSubidaAt DATETIME2 NULL, MeliSubidaError NVARCHAR(300) NULL;
GO

-- 30/12/2026: PDF de esas facturas mandado al comprador por los mensajes de la venta.
-- ⚠ En PROD correr a mano ANTES de publicar la API. Idempotente.
IF COL_LENGTH('Meli_FacturasPropias','MensajeEnviadoAt') IS NULL
    ALTER TABLE Meli_FacturasPropias ADD MensajeEnviadoAt DATETIME2 NULL, MensajeError NVARCHAR(300) NULL;
GO

-- 30/12/2026: "Devolver a Colombraro" (Stock). Mercadería que nosotros le devolvemos al proveedor: se va cargando
-- de a poco (una sola abierta por proveedor), se baja el Excel código+cantidad y la hoja para firmar.
-- ⚠ En PROD correr a mano ANTES de publicar la API (sqlcmd con -I). Idempotente.
IF OBJECT_ID('Devoluciones_Proveedor','U') IS NULL
BEGIN
    CREATE TABLE Devoluciones_Proveedor (
        Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
        Proveedor NVARCHAR(60) NOT NULL DEFAULT 'Colombraro',
        Estado NVARCHAR(20) NOT NULL DEFAULT 'ABIERTA',   -- ABIERTA | CERRADA
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        CreatedBy NVARCHAR(120) NULL,
        CerradaAt DATETIME2 NULL,
        CerradaPor NVARCHAR(120) NULL,
        NotaCreditoAt DATETIME2 NULL,
        NotaCreditoPor NVARCHAR(120) NULL
    );
END
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='UX_DevolucionesProveedor_Abierta')
    CREATE UNIQUE INDEX UX_DevolucionesProveedor_Abierta ON Devoluciones_Proveedor (Proveedor) WHERE Estado = 'ABIERTA';
GO
IF OBJECT_ID('Devoluciones_ProveedorItems','U') IS NULL
BEGIN
    CREATE TABLE Devoluciones_ProveedorItems (
        Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
        DevolucionId INT NOT NULL REFERENCES Devoluciones_Proveedor(Id),
        ProductoId INT NULL,
        ComboId INT NULL,
        Codigo NVARCHAR(50) NOT NULL,          -- el del proveedor (número solo): es lo que va al Excel
        Nombre NVARCHAR(300) NULL,
        Variante NVARCHAR(100) NULL,           -- color
        Cantidad INT NOT NULL,                 -- lo que se devuelve
        Descontado INT NOT NULL DEFAULT 0,     -- cuántas de esas se sacaron del stock
        PiezasJson NVARCHAR(1000) NULL,        -- qué productos descuenta cada unidad (los armados tienen varias)
        CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
        CreatedBy NVARCHAR(120) NULL,
        UpdatedAt DATETIME2 NULL
    );
    CREATE INDEX IX_DevolucionesProveedorItems_Dev ON Devoluciones_ProveedorItems (DevolucionId);
END
GO
IF NOT EXISTS (SELECT 1 FROM MenuVisibility WHERE RoleName='deposito' AND MenuKey='stock/devolver-colombraro') INSERT INTO MenuVisibility (RoleName, MenuKey) VALUES ('deposito', 'stock/devolver-colombraro');
GO

-- 30/12/2026: historial del café en kilos (peso de la bolsa en ese momento, kilos que entran/salen y merma al tostar).
-- ⚠ En PROD correr a mano ANTES de publicar la API. Idempotente: solo completa lo que está vacío.
IF COL_LENGTH('Cafe_CrudoMovimientos','Kg') IS NULL
    ALTER TABLE Cafe_CrudoMovimientos ADD KgBolsa DECIMAL(6,2) NULL, Kg DECIMAL(10,2) NULL, Merma DECIMAL(10,2) NULL;
GO
UPDATE m SET KgBolsa = c.KgBolsa, Kg = (m.Despues - m.Antes) * c.KgBolsa
FROM Cafe_CrudoMovimientos m JOIN Cafe_Crudos c ON c.Id = m.CrudoId WHERE m.Kg IS NULL;
GO
-- lo que ya había vuelto: lo que salió − lo que llegó
UPDATE m SET Merma = m.EnvioBolsas * e.KgBolsa - m.Kg
FROM Cafe_CrudoMovimientos m JOIN Cafe_CrudoEnvios e ON e.Id = m.EnvioId
WHERE m.Tipo = 'VUELTA' AND m.Merma IS NULL AND m.EnvioBolsas > 0;
GO
-- elaborado cargado a mano que descontó crudo en el mismo paso
UPDATE m SET Merma = -x.Kg - m.Kg
FROM Cafe_CrudoMovimientos m JOIN Cafe_CrudoMovimientos x ON x.Grupo = m.Grupo AND x.Tipo = 'ENVIO'
WHERE m.Tipo = 'COMPRA' AND m.Merma IS NULL
  AND (SELECT COUNT(*) FROM Cafe_CrudoMovimientos y WHERE y.Grupo = m.Grupo AND y.Tipo = 'COMPRA') = 1;
GO

-- 31/12/2026: "Devolver a Colombraro": cada carga por separado ("5+3") para señalar repetidos.
-- ⚠ En PROD correr a mano ANTES de publicar la API. Idempotente.
IF COL_LENGTH('Devoluciones_ProveedorItems','Cargas') IS NULL
    ALTER TABLE Devoluciones_ProveedorItems ADD Cargas NVARCHAR(400) NULL, UltimaCargaAt DATETIME2 NULL;
GO

-- 31/12/2026: café que se está tostando ACÁ (botón "Tostar" y tablet del tostadero): quién, desde cuándo y cuántos kilos salieron.
-- El Grupo es el de sus movimientos TUESTE. TerminadaAt NULL = está en la tostadora.
-- ⚠ En PROD correr a mano ANTES de publicar la API. Idempotente. Ariel se crea una sola vez, junto con la tabla.
SET QUOTED_IDENTIFIER ON;   -- Cafe_Proveedores tiene un índice filtrado
GO
IF OBJECT_ID('Cafe_CrudoTostadas','U') IS NULL
BEGIN
    CREATE TABLE Cafe_CrudoTostadas (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Grupo UNIQUEIDENTIFIER NOT NULL,
        Quien NVARCHAR(60) NOT NULL,
        KgTostados DECIMAL(10,2) NULL,
        TerminadaAt DATETIME2 NULL,
        Usuario NVARCHAR(100) NULL,
        CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_CafeCrudoTos_Created DEFAULT SYSUTCDATETIME(),
        Version ROWVERSION
    );
    CREATE UNIQUE INDEX UX_CafeCrudoTos_Grupo ON Cafe_CrudoTostadas(Grupo);
    IF NOT EXISTS (SELECT 1 FROM Cafe_Proveedores WHERE Nombre = 'ARIEL')
        INSERT INTO Cafe_Proveedores (Nombre) VALUES ('ARIEL');
END
GO
-- el mismo elaborado, con el mismo peso de bolsa, puede venir de dos tostaderos (Cartujano y Ariel): van separados
IF INDEXPROPERTY(OBJECT_ID('Cafe_Crudos'),'UX_CafeCrudos_NombreTipoProv','IndexID') IS NULL
    CREATE UNIQUE INDEX UX_CafeCrudos_NombreTipoProv ON Cafe_Crudos(Elaborado, Nombre, KgBolsa, ProveedorId);
GO
IF INDEXPROPERTY(OBJECT_ID('Cafe_Crudos'),'UX_CafeCrudos_NombreTipo','IndexID') IS NOT NULL
    DROP INDEX UX_CafeCrudos_NombreTipo ON Cafe_Crudos;
GO

-- 31/12/2026 (2): café crudo: comentario al terminar de tostar / al volver, y orden de las bolsas en la pantalla (NULL = al final, por nombre).
-- ⚠ En PROD correr a mano ANTES de publicar la API. Idempotente.
IF COL_LENGTH('Cafe_CrudoMovimientos','Comentario') IS NULL
    ALTER TABLE Cafe_CrudoMovimientos ADD Comentario NVARCHAR(500) NULL;
GO
IF COL_LENGTH('Cafe_Crudos','Orden') IS NULL
    ALTER TABLE Cafe_Crudos ADD Orden INT NULL;
GO

-- 31/12/2026 (3): Posventa MeLi: mensajes de compradores sin responder y reclamos abiertos (solo avisa; se responde en MeLi). Fechas en UTC.
-- ⚠ En PROD correr a mano ANTES de publicar la API. Idempotente.
IF OBJECT_ID('Meli_Posventa','U') IS NULL
BEGIN
    CREATE TABLE Meli_Posventa (
        Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
        MeliAccountId INT NOT NULL,
        Tipo NVARCHAR(10) NOT NULL,
        Clave BIGINT NOT NULL,
        VentaId BIGINT NULL,
        Texto NVARCHAR(1000) NOT NULL,
        Situacion NVARCHAR(200) NULL,
        Responsable NVARCHAR(30) NULL,
        NosToca BIT NOT NULL,
        Desde DATETIME2 NOT NULL,
        UltimoAt DATETIME2 NULL,
        VenceAt DATETIME2 NULL,
        Abierto BIT NOT NULL,
        DescartadoHasta DATETIME2 NULL,
        DescartadoPor NVARCHAR(100) NULL,
        CreatedAt DATETIME2 NOT NULL,
        UpdatedAt DATETIME2 NOT NULL
    );
    CREATE UNIQUE INDEX UX_MeliPosventa_Clave ON Meli_Posventa (MeliAccountId, Tipo, Clave);
    CREATE INDEX IX_MeliPosventa_Abierto ON Meli_Posventa (Abierto);
END
GO
