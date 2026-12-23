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
