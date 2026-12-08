-- ============================================================
-- Script   : 055_facturacion_adquirente.sql
-- Proposito: Fase C del plan de cumplimiento fiscal de Facturacion: los datos del adquirente que pide el Art. 11 del
--            Reglamento del Regimen de Facturacion (con credito fiscal, consumidor final o exonerado) y la separacion de los
--            importes exentos, exonerados y de alicuota cero.
--              * dbo.clientes      : tipo de adquirente por defecto y sus numeros de exoneracion.
--              * dbo.impuestos     : marca de alicuota cero (para distinguirla de exento).
--              * dbo.facturas      : copia de los datos del adquirente tal como salen en la factura e importes exonerado y de
--                                    alicuota cero.
--              * dbo.factura_detalle     : clase de cada linea frente al ISV (gravado, exento, exonerado o tasa_cero).
--              * dbo.fiscal_datos_emisor : monto en lempiras desde el que hay que identificar al consumidor final (L 10,000).
--            Solo AGREGA columnas y restricciones: no borra ni modifica ningun dato existente. Las columnas son NULAS o tienen
--            un valor por defecto, asi que la aplicacion publicada las ignora.
--            El codigo de la fase C las NECESITA: se aplica ANTES de publicarlo.
-- Autor    : eGestion360-Web
-- Fecha    : 2026-12-07
-- BD       : eBD_SPD
-- Requiere : 054 (tablas fiscales y numero fiscal en dbo.facturas).
-- Rollback : ver la seccion ROLLBACK al final (se detiene si ya hay facturas con datos del adquirente).
-- ============================================================
-- Que hace:
--   1. PRECHECK (no cambia nada). Aborta, nombrando el problema, si falta el 054 o si las columnas nuevas existen a medias.
--   2. CAMBIO (una sola transaccion): columnas, valores por defecto y restricciones CHECK. Solo crea lo que falta.
--   3. POSTCHECK dentro de la misma transaccion. Si algo no cuadra, se revierte todo.
--
-- Seguridad de ejecucion:
--   * Ejecutar TODO el archivo en una sola sesion (el PRECHECK deja una marca temporal que el bloque siguiente exige).
--   * Idempotente: si todo ya esta aplicado, no hace nada y lo dice.
--   * No crea tablas: la politica seg.pol_tenant no se toca y sigue protegiendo estas tablas igual que antes.
--   * ASCII puro.
--   * Antes de ejecutar contra eBD_SPD se requiere aprobacion (/alerta-bd).
-- ============================================================

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
GO

-- ------------------------------------------------------------
-- PRECHECK (validaciones previas; no cambia nada)
-- ------------------------------------------------------------
IF OBJECT_ID(N'tempdb..#precheck_055') IS NOT NULL DROP TABLE #precheck_055;
IF OBJECT_ID(N'tempdb..#columnas_055') IS NOT NULL DROP TABLE #columnas_055;

-- Columnas que agrega este script (una prueba las compara con el modelo de EF).
CREATE TABLE #columnas_055 (
    tabla    SYSNAME COLLATE DATABASE_DEFAULT NOT NULL,
    columna  SYSNAME COLLATE DATABASE_DEFAULT NOT NULL,
    PRIMARY KEY (tabla, columna)
);
INSERT INTO #columnas_055 (tabla, columna) VALUES
    (N'dbo.clientes', N'tipo_adquirente'), (N'dbo.clientes', N'constancia_exonerado'), (N'dbo.clientes', N'registro_agroindustrial'),
    (N'dbo.impuestos', N'es_tasa_cero'),
    (N'dbo.facturas', N'tipo_adquirente'), (N'dbo.facturas', N'adquirente_nombre'), (N'dbo.facturas', N'adquirente_tipo_documento'),
    (N'dbo.facturas', N'adquirente_documento'), (N'dbo.facturas', N'orden_compra_exenta'), (N'dbo.facturas', N'constancia_exonerado'),
    (N'dbo.facturas', N'registro_agroindustrial'), (N'dbo.facturas', N'exonerado'), (N'dbo.facturas', N'tasa_cero'),
    (N'dbo.factura_detalle', N'clase_isv'),
    (N'dbo.fiscal_datos_emisor', N'monto_identificacion_consumidor');

DECLARE @errores NVARCHAR(MAX) = N'';

-- a) scripts previos
SELECT @errores += N' Falta la tabla ' + t.tabla + N'.'
FROM (SELECT DISTINCT tabla FROM #columnas_055) t
WHERE OBJECT_ID(t.tabla, N'U') IS NULL;

IF OBJECT_ID(N'dbo.facturas', N'U') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.facturas') AND name = N'numero_fiscal')
    SET @errores += N' dbo.facturas no tiene numero_fiscal (script 054).';

-- b) estado de las columnas nuevas: ninguna (primera vez) o todas (ya aplicado); a medias, no
DECLARE @total INT = (SELECT COUNT(*) FROM #columnas_055);
DECLARE @existen INT = (SELECT COUNT(*) FROM #columnas_055 x
                        WHERE EXISTS (SELECT 1 FROM sys.columns c WHERE c.object_id = OBJECT_ID(x.tabla) AND c.name = x.columna));
IF @existen NOT IN (0, @total)
    SET @errores += CONCAT(N' Las columnas de este script existen a medias (', @existen, N' de ', @total, N'). Revisar a mano antes de seguir.');

IF LEN(@errores) > 0
BEGIN
    DECLARE @mensaje NVARCHAR(2048) = LEFT(N'PRECHECK 055 no paso, no se cambio nada:' + @errores, 2048);
    THROW 50055, @mensaje, 1;
END

CREATE TABLE #precheck_055 (ok BIT NOT NULL);
INSERT INTO #precheck_055 (ok) VALUES (1);

DECLARE @facturasExistentes BIGINT;
SELECT @facturasExistentes = SUM(p.rows) FROM sys.partitions p WHERE p.object_id = OBJECT_ID(N'dbo.facturas') AND p.index_id IN (0, 1);
PRINT CONCAT(N'PRECHECK 055 correcto. Columnas ya existentes: ', @existen, N' de ', @total, N'. Facturas existentes (quedan sin datos del adquirente): ',
             COALESCE(@facturasExistentes, 0), N'.');
GO

-- ------------------------------------------------------------
-- CAMBIO (una transaccion) + POSTCHECK
-- ------------------------------------------------------------
IF OBJECT_ID(N'tempdb..#precheck_055') IS NULL
    THROW 50055, N'Falta la marca del PRECHECK: ejecute todo el archivo en una sola sesion. Abortar.', 1;

DECLARE @columnasNuevas INT = (SELECT COUNT(*) FROM #columnas_055 x
                               WHERE NOT EXISTS (SELECT 1 FROM sys.columns c WHERE c.object_id = OBJECT_ID(x.tabla) AND c.name = x.columna));
DECLARE @malas INT;
DECLARE @filasAntes BIGINT = (SELECT SUM(p.rows) FROM sys.partitions p WHERE p.index_id IN (0, 1)
                              AND p.object_id IN (SELECT OBJECT_ID(tabla) FROM #columnas_055));
DECLARE @filasDespues BIGINT;

BEGIN TRY
    BEGIN TRANSACTION;

    -- 1. Clientes: como se le factura por defecto (nulo = segun tenga RTN o no) y sus numeros de exoneracion
    IF COL_LENGTH(N'dbo.clientes', N'tipo_adquirente') IS NULL
    BEGIN
        EXEC sys.sp_executesql N'ALTER TABLE dbo.clientes ADD tipo_adquirente VARCHAR(20) NULL,
            constancia_exonerado NVARCHAR(40) NULL, registro_agroindustrial NVARCHAR(40) NULL;';
        EXEC sys.sp_executesql N'ALTER TABLE dbo.clientes WITH CHECK ADD
            CONSTRAINT CK_clientes_tipo_adquirente CHECK (tipo_adquirente IS NULL OR tipo_adquirente IN (''consumidor_final'', ''credito_fiscal'', ''exonerado''));';
    END

    -- 2. Impuestos: alicuota cero (solo con tasa 0); las filas existentes quedan en 0, es decir, exentas como hasta ahora
    IF COL_LENGTH(N'dbo.impuestos', N'es_tasa_cero') IS NULL
    BEGIN
        EXEC sys.sp_executesql N'ALTER TABLE dbo.impuestos ADD es_tasa_cero BIT NOT NULL CONSTRAINT DF_impuestos_es_tasa_cero DEFAULT 0;';
        EXEC sys.sp_executesql N'ALTER TABLE dbo.impuestos WITH CHECK ADD
            CONSTRAINT CK_impuestos_tasa_cero CHECK (es_tasa_cero = 0 OR tasa = 0);';
    END

    -- 3. Facturas: los datos del adquirente tal como se imprimen y los importes separados
    IF COL_LENGTH(N'dbo.facturas', N'tipo_adquirente') IS NULL
    BEGIN
        EXEC sys.sp_executesql N'ALTER TABLE dbo.facturas ADD tipo_adquirente VARCHAR(20) NULL,
            adquirente_nombre NVARCHAR(200) NULL, adquirente_tipo_documento VARCHAR(20) NULL, adquirente_documento NVARCHAR(50) NULL,
            orden_compra_exenta NVARCHAR(40) NULL, constancia_exonerado NVARCHAR(40) NULL, registro_agroindustrial NVARCHAR(40) NULL,
            exonerado DECIMAL(18,2) NOT NULL CONSTRAINT DF_facturas_exonerado DEFAULT 0,
            tasa_cero DECIMAL(18,2) NOT NULL CONSTRAINT DF_facturas_tasa_cero DEFAULT 0;';
        EXEC sys.sp_executesql N'ALTER TABLE dbo.facturas WITH CHECK ADD
            CONSTRAINT CK_facturas_tipo_adquirente CHECK (tipo_adquirente IS NULL OR tipo_adquirente IN (''consumidor_final'', ''credito_fiscal'', ''exonerado'')),
            CONSTRAINT CK_facturas_adquirente_completo CHECK (tipo_adquirente IS NULL OR adquirente_nombre IS NOT NULL),
            CONSTRAINT CK_facturas_adquirente_rtn CHECK (tipo_adquirente IS NULL OR tipo_adquirente = ''consumidor_final'' OR adquirente_documento IS NOT NULL),
            CONSTRAINT CK_facturas_exoneracion CHECK (tipo_adquirente IS NULL OR tipo_adquirente <> ''exonerado''
                OR COALESCE(orden_compra_exenta, constancia_exonerado, registro_agroindustrial) IS NOT NULL);';
    END

    -- 4. Lineas: como cuenta cada una frente al ISV
    IF COL_LENGTH(N'dbo.factura_detalle', N'clase_isv') IS NULL
    BEGIN
        EXEC sys.sp_executesql N'ALTER TABLE dbo.factura_detalle ADD clase_isv VARCHAR(10) NULL;';
        EXEC sys.sp_executesql N'ALTER TABLE dbo.factura_detalle WITH CHECK ADD
            CONSTRAINT CK_factura_detalle_clase_isv CHECK (clase_isv IS NULL OR clase_isv IN (''gravado'', ''exento'', ''exonerado'', ''tasa_cero''));';
    END

    -- 5. Emisor: monto desde el que se identifica al consumidor final (Art. 11; Finanzas puede cambiarlo por acuerdo)
    IF COL_LENGTH(N'dbo.fiscal_datos_emisor', N'monto_identificacion_consumidor') IS NULL
    BEGIN
        EXEC sys.sp_executesql N'ALTER TABLE dbo.fiscal_datos_emisor ADD
            monto_identificacion_consumidor DECIMAL(18,2) NOT NULL CONSTRAINT DF_fiscal_datos_emisor_monto_id DEFAULT 10000;';
        EXEC sys.sp_executesql N'ALTER TABLE dbo.fiscal_datos_emisor WITH CHECK ADD
            CONSTRAINT CK_fiscal_datos_emisor_monto_id CHECK (monto_identificacion_consumidor > 0);';
    END

    -- POSTCHECK (dentro de la transaccion: si algo no cuadra, se revierte todo)
    SELECT @malas = COUNT(*)
    FROM #columnas_055 x
    WHERE NOT EXISTS (SELECT 1 FROM sys.columns c WHERE c.object_id = OBJECT_ID(x.tabla) AND c.name = x.columna);
    IF @malas > 0 THROW 50055, N'POSTCHECK: falta alguna de las columnas nuevas. Se revierte.', 1;

    SELECT @malas = COUNT(*)
    FROM (VALUES (N'CK_clientes_tipo_adquirente'), (N'CK_impuestos_tasa_cero'), (N'CK_facturas_tipo_adquirente'),
                 (N'CK_facturas_adquirente_completo'), (N'CK_facturas_adquirente_rtn'), (N'CK_facturas_exoneracion'),
                 (N'CK_factura_detalle_clase_isv'), (N'CK_fiscal_datos_emisor_monto_id')) v (nombre)
    WHERE NOT EXISTS (SELECT 1 FROM sys.check_constraints k WHERE k.name = v.nombre AND k.is_disabled = 0 AND k.is_not_trusted = 0);
    IF @malas > 0 THROW 50055, N'POSTCHECK: alguna restriccion CHECK falta o no es confiable. Se revierte.', 1;

    SELECT @filasDespues = SUM(p.rows) FROM sys.partitions p WHERE p.index_id IN (0, 1)
        AND p.object_id IN (SELECT OBJECT_ID(tabla) FROM #columnas_055);
    IF COALESCE(@filasAntes, 0) <> COALESCE(@filasDespues, 0)
        THROW 50055, N'POSTCHECK: alguna tabla cambio de numero de filas. Se revierte.', 1;

    COMMIT TRANSACTION;

    IF @columnasNuevas = 0
        PRINT N'Nada que hacer: el script 055 ya estaba aplicado.';
    ELSE
        PRINT CONCAT(N'CAMBIO 055 aplicado: ', @columnasNuevas, N' columna(s). Ningun dato existente cambio.');
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
GO

-- Resumen (solo lectura)
SELECT x.tabla, x.columna, TYPE_NAME(c.user_type_id) AS tipo, c.is_nullable
FROM #columnas_055 x
JOIN sys.columns c ON c.object_id = OBJECT_ID(x.tabla) AND c.name = x.columna
ORDER BY x.tabla, c.column_id;
GO

-- ------------------------------------------------------------
-- ROLLBACK (reversa; NO ejecutar sin aprobacion /alerta-bd)
--   Quita las restricciones y las columnas. Publicar antes el codigo anterior.
--   Se detiene si hay alguna factura (sys.partitions no pasa por la RLS: cuenta las filas reales).
--   SE PIERDEN el tipo de adquirente y los numeros de exoneracion de los clientes, las marcas de alicuota cero y el monto
--   configurado en los datos del emisor: anotarlos antes si hacen falta.
-- ------------------------------------------------------------
/*
SET XACT_ABORT ON;
BEGIN TRY
    BEGIN TRANSACTION;

    IF EXISTS (SELECT 1 FROM sys.partitions p WHERE p.object_id = OBJECT_ID(N'dbo.facturas') AND p.index_id IN (0, 1) AND p.rows > 0)
        THROW 50055, N'ROLLBACK 055 detenido: hay facturas y sus datos del adquirente se perderian. Decidirlo expresamente antes de seguir.', 1;

    EXEC sys.sp_executesql N'ALTER TABLE dbo.facturas DROP CONSTRAINT CK_facturas_exoneracion, CK_facturas_adquirente_rtn,
            CK_facturas_adquirente_completo, CK_facturas_tipo_adquirente, DF_facturas_exonerado, DF_facturas_tasa_cero;
        ALTER TABLE dbo.facturas DROP COLUMN tipo_adquirente, adquirente_nombre, adquirente_tipo_documento, adquirente_documento,
            orden_compra_exenta, constancia_exonerado, registro_agroindustrial, exonerado, tasa_cero;
        ALTER TABLE dbo.factura_detalle DROP CONSTRAINT CK_factura_detalle_clase_isv;
        ALTER TABLE dbo.factura_detalle DROP COLUMN clase_isv;
        ALTER TABLE dbo.clientes DROP CONSTRAINT CK_clientes_tipo_adquirente;
        ALTER TABLE dbo.clientes DROP COLUMN tipo_adquirente, constancia_exonerado, registro_agroindustrial;
        ALTER TABLE dbo.impuestos DROP CONSTRAINT CK_impuestos_tasa_cero, DF_impuestos_es_tasa_cero;
        ALTER TABLE dbo.impuestos DROP COLUMN es_tasa_cero;
        ALTER TABLE dbo.fiscal_datos_emisor DROP CONSTRAINT CK_fiscal_datos_emisor_monto_id, DF_fiscal_datos_emisor_monto_id;
        ALTER TABLE dbo.fiscal_datos_emisor DROP COLUMN monto_identificacion_consumidor;';

    COMMIT TRANSACTION;
    PRINT N'ROLLBACK 055 aplicado.';
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
*/
