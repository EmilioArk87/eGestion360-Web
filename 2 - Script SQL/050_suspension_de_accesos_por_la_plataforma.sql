-- ============================================================
-- Script   : 050_suspension_de_accesos_por_la_plataforma.sql
-- Proposito: F1.9d "Accesos de las personas" (ADR-032, decision D85):
--              * Agrega a saas.membresias la marca de que la CONSOLA DEL OPERADOR suspendio a esa persona en ese suscriptor:
--                suspendida_plataforma_en DATETIME2(3) NULL y motivo_suspension_plataforma NVARCHAR(300) NULL.
--              * Agrega CK_membresias_suspension_plataforma: las dos columnas van juntas y, con la marca puesta, la membresia solo
--                puede estar 'suspendida'. Asi, guardar un usuario (que recalcula la membresia desde dbo.Users) no puede reactivar lo
--                que suspendio la plataforma, ni con el codigo nuevo ni con uno anterior.
--            Las membresias que ya existen quedan sin marca. Solo AGREGA: no borra ni modifica ninguna fila ni ningun objeto existente.
-- Autor    : eGestion360-Web
-- Fecha    : 2026-11-29
-- BD       : eBD_SPD
-- Requiere : 038 aplicado (saas.membresias).
-- Rollback : ver la seccion ROLLBACK al final. Se detiene si hay alguna persona suspendida por la plataforma.
-- ============================================================
-- Que hace:
--   1. PRECHECK (no cambia nada). Aborta, nombrando el problema, si:
--        a) no existe saas.membresias (falta el 038);
--        b) los objetos nuevos existen A MEDIAS (alguna columna o la restriccion sin las demas) o una columna existe con otro tipo,
--           otro largo o no nulable.
--   2. CAMBIO (una sola transaccion): las dos columnas y la restriccion CHECK.
--   3. POSTCHECK dentro de la misma transaccion: tipos y nulabilidad, CHECK confiable y habilitado, ninguna membresia con marca y el
--      mismo numero de membresias que antes. Si algo no cuadra, se revierte todo.
--
-- Seguridad de ejecucion:
--   * Ejecutar TODO el archivo en una sola sesion (el PRECHECK deja una marca temporal que el bloque siguiente exige).
--   * Idempotente: si todo ya esta aplicado, no hace nada y lo dice.
--   * ASCII puro.
--   * Aplicar ANTES de publicar el codigo de F1.9d: el modelo Membresia lee las dos columnas y, sin ellas, el inicio de sesion falla.
--     El codigo anterior las ignora.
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
IF OBJECT_ID(N'tempdb..#precheck_050') IS NOT NULL DROP TABLE #precheck_050;
CREATE TABLE #precheck_050 (estado VARCHAR(20) NOT NULL, membresias INT NOT NULL);

DECLARE @problemas NVARCHAR(MAX) = N'';

IF OBJECT_ID(N'saas.membresias', N'U') IS NULL
    SET @problemas += N'Falta saas.membresias (aplicar antes el 038). ';

DECLARE @hay_fecha BIT = CASE WHEN COL_LENGTH(N'saas.membresias', N'suspendida_plataforma_en') IS NOT NULL THEN 1 ELSE 0 END;
DECLARE @hay_motivo BIT = CASE WHEN COL_LENGTH(N'saas.membresias', N'motivo_suspension_plataforma') IS NOT NULL THEN 1 ELSE 0 END;
DECLARE @hay_check BIT = CASE WHEN EXISTS (SELECT 1 FROM sys.check_constraints
                                           WHERE name = N'CK_membresias_suspension_plataforma' AND parent_object_id = OBJECT_ID(N'saas.membresias'))
                              THEN 1 ELSE 0 END;

IF @problemas = N'' AND NOT ((@hay_fecha = 0 AND @hay_motivo = 0 AND @hay_check = 0)
                          OR (@hay_fecha = 1 AND @hay_motivo = 1 AND @hay_check = 1))
    SET @problemas += CONCAT(N'El cambio esta a medias: fecha=', @hay_fecha, N', motivo=', @hay_motivo, N', CHECK=', @hay_check,
                             N'. Revisar a mano antes de seguir. ');

IF @problemas = N'' AND @hay_fecha = 1
   AND NOT EXISTS (SELECT 1 FROM sys.columns c
                   WHERE c.object_id = OBJECT_ID(N'saas.membresias') AND c.name = N'suspendida_plataforma_en'
                     AND TYPE_NAME(c.user_type_id) = N'datetime2' AND c.scale = 3 AND c.is_nullable = 1)
    SET @problemas += N'saas.membresias.suspendida_plataforma_en existe pero no es DATETIME2(3) NULL. ';

IF @problemas = N'' AND @hay_motivo = 1
   AND NOT EXISTS (SELECT 1 FROM sys.columns c
                   WHERE c.object_id = OBJECT_ID(N'saas.membresias') AND c.name = N'motivo_suspension_plataforma'
                     AND TYPE_NAME(c.user_type_id) = N'nvarchar' AND c.max_length = 600 AND c.is_nullable = 1)
    SET @problemas += N'saas.membresias.motivo_suspension_plataforma existe pero no es NVARCHAR(300) NULL. ';

IF @problemas <> N''
BEGIN
    RAISERROR(N'PRECHECK 050 fallido: %s', 16, 1, @problemas);
    RETURN;
END;

INSERT INTO #precheck_050 (estado, membresias)
SELECT CASE WHEN @hay_fecha = 1 THEN 'aplicado' ELSE 'pendiente' END, COUNT(*) FROM saas.membresias;

PRINT CASE WHEN @hay_fecha = 1 THEN N'PRECHECK 050 correcto: el cambio ya esta aplicado; no se hara nada.'
           ELSE N'PRECHECK 050 correcto: se agregara la marca de suspension por la plataforma a saas.membresias.' END;
GO

-- ------------------------------------------------------------
-- CAMBIO + POSTCHECK (una sola transaccion)
-- ------------------------------------------------------------
IF OBJECT_ID(N'tempdb..#precheck_050') IS NULL OR NOT EXISTS (SELECT 1 FROM #precheck_050)
BEGIN
    RAISERROR(N'050: el PRECHECK no se ejecuto o fallo en esta sesion. Ejecutar el archivo completo.', 16, 1);
    RETURN;
END;

IF EXISTS (SELECT 1 FROM #precheck_050 WHERE estado = 'aplicado')
BEGIN
    PRINT N'050: nada que hacer.';
    RETURN;
END;

DECLARE @membresias_antes INT = (SELECT membresias FROM #precheck_050);

BEGIN TRANSACTION;

    ALTER TABLE saas.membresias
        ADD suspendida_plataforma_en     DATETIME2(3)  NULL,
            motivo_suspension_plataforma NVARCHAR(300) NULL;

    -- En otro lote para que las columnas ya existan al compilar la restriccion.
    EXEC (N'ALTER TABLE saas.membresias WITH CHECK
              ADD CONSTRAINT CK_membresias_suspension_plataforma CHECK (
                  (suspendida_plataforma_en IS NULL AND motivo_suspension_plataforma IS NULL)
                  OR (suspendida_plataforma_en IS NOT NULL AND motivo_suspension_plataforma IS NOT NULL AND estado = ''suspendida''));');

    -- POSTCHECK
    DECLARE @fallas NVARCHAR(MAX) = N'';

    IF NOT EXISTS (SELECT 1 FROM sys.columns c
                   WHERE c.object_id = OBJECT_ID(N'saas.membresias') AND c.name = N'suspendida_plataforma_en'
                     AND TYPE_NAME(c.user_type_id) = N'datetime2' AND c.scale = 3 AND c.is_nullable = 1)
        SET @fallas += N'columna de fecha; ';

    IF NOT EXISTS (SELECT 1 FROM sys.columns c
                   WHERE c.object_id = OBJECT_ID(N'saas.membresias') AND c.name = N'motivo_suspension_plataforma'
                     AND TYPE_NAME(c.user_type_id) = N'nvarchar' AND c.max_length = 600 AND c.is_nullable = 1)
        SET @fallas += N'columna de motivo; ';

    IF NOT EXISTS (SELECT 1 FROM sys.check_constraints k
                   WHERE k.name = N'CK_membresias_suspension_plataforma' AND k.parent_object_id = OBJECT_ID(N'saas.membresias')
                     AND k.is_disabled = 0 AND k.is_not_trusted = 0)
        SET @fallas += N'CHECK; ';

    DECLARE @marcadas INT;
    EXEC sp_executesql N'SELECT @n = COUNT(*) FROM saas.membresias WHERE suspendida_plataforma_en IS NOT NULL;',
                       N'@n INT OUTPUT', @n = @marcadas OUTPUT;
    IF @marcadas <> 0 SET @fallas += CONCAT(N'membresias con marca: ', @marcadas, N'; ');

    IF (SELECT COUNT(*) FROM saas.membresias) <> @membresias_antes
        SET @fallas += N'cambio el numero de membresias; ';

    IF @fallas <> N''
    BEGIN
        ROLLBACK TRANSACTION;
        RAISERROR(N'POSTCHECK 050 fallido (se revirtio todo): %s', 16, 1, @fallas);
        RETURN;
    END;

COMMIT TRANSACTION;

PRINT CONCAT(N'050 aplicado: marca de suspension por la plataforma agregada; ', @membresias_antes, N' membresias quedan sin marca.');
GO

-- ------------------------------------------------------------
-- ROLLBACK (comentado; ejecutar solo con aprobacion)
-- Publicar ANTES el codigo anterior a F1.9d (el modelo Membresia de este cambio lee las columnas). Se detiene si la plataforma
-- tiene a alguien suspendido: sin la marca, guardar su usuario volveria a activarlo, y eso no se decide solo.
-- ------------------------------------------------------------
/*
SET XACT_ABORT ON;
IF COL_LENGTH(N'saas.membresias', N'suspendida_plataforma_en') IS NOT NULL
BEGIN
    DECLARE @marcadas INT;
    EXEC sp_executesql N'SELECT @n = COUNT(*) FROM saas.membresias WHERE suspendida_plataforma_en IS NOT NULL;',
                       N'@n INT OUTPUT', @n = @marcadas OUTPUT;
    IF @marcadas > 0
    BEGIN
        RAISERROR(N'ROLLBACK 050 detenido: hay %d personas suspendidas por la plataforma. Decidir que hacer con ellas antes.', 16, 1, @marcadas);
        RETURN;
    END;
END;

BEGIN TRANSACTION;
    IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_membresias_suspension_plataforma' AND parent_object_id = OBJECT_ID(N'saas.membresias'))
        ALTER TABLE saas.membresias DROP CONSTRAINT CK_membresias_suspension_plataforma;
    IF COL_LENGTH(N'saas.membresias', N'suspendida_plataforma_en') IS NOT NULL
        ALTER TABLE saas.membresias DROP COLUMN suspendida_plataforma_en;
    IF COL_LENGTH(N'saas.membresias', N'motivo_suspension_plataforma') IS NOT NULL
        ALTER TABLE saas.membresias DROP COLUMN motivo_suspension_plataforma;
COMMIT TRANSACTION;
*/
