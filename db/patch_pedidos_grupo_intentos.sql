-- 28/12/2026: pedidos del grupo: cuántas veces falló poner el 💻 (se reintenta solo en la lectura siguiente, hasta 3 veces).
-- ⚠ En PROD correr a mano ANTES de publicar la API. Idempotente.
IF COL_LENGTH('Ventas_PedidosGrupo','ReaccionIntentos') IS NULL
    ALTER TABLE Ventas_PedidosGrupo ADD ReaccionIntentos INT NOT NULL CONSTRAINT DF_PedidosGrupo_ReacInt DEFAULT 0;
GO
-- Emoji puesto a mano en un pedido sin cargar (❌ no se puede / ⏳ después). NULL = el 💻 de cargado.
IF COL_LENGTH('Ventas_PedidosGrupo','ReaccionEmoji') IS NULL
    ALTER TABLE Ventas_PedidosGrupo ADD ReaccionEmoji NVARCHAR(8) COLLATE Latin1_General_BIN2 NULL;
GO
