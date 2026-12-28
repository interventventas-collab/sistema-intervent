-- 28/12/2026: ME1, nombre y DNI de quien recibió (los carga el repartidor al marcar entregado).
-- En PROD correr a mano ANTES de publicar la API. Idempotente.
IF COL_LENGTH('MeliShipments','RecibioNombre') IS NULL
    ALTER TABLE MeliShipments ADD RecibioNombre NVARCHAR(100) NULL, RecibioDni NVARCHAR(20) NULL;
GO
