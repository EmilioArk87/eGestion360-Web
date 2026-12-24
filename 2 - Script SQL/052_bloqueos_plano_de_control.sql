-- ============================================================
-- Script   : 052_bloqueos_plano_de_control.sql
-- Proposito: Paso F1.10c, primera parte (decisiones D90 y D91 del plan de cierre de la Fase 1):
--              * D90: agrega a la politica seg.pol_tenant 4 predicados de BLOQUEO (sin filtro) en cada una de las 4 tablas del plano de
--                control que se escriben trabajando para un suscriptor: saas.tenants, saas.tenant_planes, saas.membresias y
--                saas.invitaciones. Es el mismo trato que ya tiene dbo.empresas: la base solo acepta escribir en las filas del
--                suscriptor que la conexion tiene fijado (SESSION_CONTEXT 'id_tenant'). LEER sigue abierto: el inicio de sesion
--                necesita estas tablas antes de saber de que suscriptor se trata.
--              * Crea la funcion seg.fn_tenant_nuevo, que usa solo el bloqueo AFTER INSERT de saas.tenants. La fila de un suscriptor
--                nuevo nace antes de que exista su id, asi que no puede estar ya en la sesion: la acepta una conexion que todavia no
--                trabaja para ningun suscriptor (la del alta) y la rechaza una que ya trabaja para otro.
--              * D91: agrega el valor por defecto 0 a dbo.empresa_roles.es_admin. Sin el, el codigo que ya no conoce esa columna no
--                podria crear roles hasta que el script 053 la retire. Con el, el orden 052 -> codigo -> 053 es seguro en cada momento.
--            Solo AGREGA: no borra ni modifica ninguna fila. Funciona con el codigo publicado antes y despues de la F1.10c.
-- Autor    : eGestion360-Web
-- Fecha    : 2026-12-23
-- BD       : eBD_SPD
-- Requiere : 025 (saas.tenants), 036 y 037 (seg.pol_tenant), 038 (saas.membresias y saas.invitaciones) y 040 (saas.tenant_planes).
-- Rollback : ver la seccion ROLLBACK al final. No pierde datos.
-- ============================================================
-- Que hace:
--   1. PRECHECK (no cambia nada). Aborta, nombrando el problema, si faltan los scripts previos, si alguna de las 4 tablas tiene
--      id_tenant opcional o si ya tiene predicados distintos de los que pone este script.
--   2. CAMBIO (una sola transaccion): la funcion, los 16 bloqueos (4 por tabla) y el valor por defecto. Solo crea lo que falta.
--   3. POSTCHECK dentro de la misma transaccion. Si algo no cuadra, se revierte todo.
--
-- Predicados de seg.pol_tenant: 329 antes (medido el 2026-12-23) y 345 despues. El script compara contra lo que encuentra al empezar
-- (antes + los que crea) y muestra las dos cifras; no exige que sean exactamente esas.
--
-- Seguridad de ejecucion:
--   * Ejecutar TODO el archivo en una sola sesion (el PRECHECK deja una marca temporal que el bloque siguiente exige).
--   * Idempotente: si todo ya esta aplicado, no hace nada y lo dice. Si la columna es_admin ya no existe (script 053), omite su parte.
--   * Funciona con la politica encendida o apagada y la deja como estaba (ALTER SECURITY POLICY ... ADD no cambia el estado).
--   * Espera como mucho 30 segundos por las tablas en uso; si no las consigue, se detiene sin cambiar nada y se puede repetir.
--   * Desde este script, quien escriba A MANO en esas 4 tablas tiene que fijar antes el suscriptor en su sesion:
--         EXEC sys.sp_set_session_context @key = N'id_tenant', @value = <id del suscriptor>;
--     Si no lo hace, la base responde con el error 33504 y no cambia nada.
--   * Si algo de la aplicacion dejara de poder escribir: el bloque ROLLBACK de este archivo quita solo estos 16 bloqueos;
--     emergencia_rls_apagar.sql apaga toda la politica.
--   * ASCII puro.
--   * Antes de ejecutar contra eBD_SPD se requiere aprobacion (/alerta-bd).
-- ============================================================

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET LOCK_TIMEOUT 30000;
GO

-- ------------------------------------------------------------
-- PRECHECK (validaciones previas; no cambia nada)
-- ------------------------------------------------------------
IF OBJECT_ID(N'tempdb..#precheck_052') IS NOT NULL DROP TABLE #precheck_052;
IF OBJECT_ID(N'tempdb..#esperados_052') IS NOT NULL DROP TABLE #esperados_052;

-- Los 16 bloqueos: tabla, operacion y funcion.
CREATE TABLE #esperados_052 (
    tabla     SYSNAME      COLLATE DATABASE_DEFAULT NOT NULL,
    operacion NVARCHAR(60) COLLATE DATABASE_DEFAULT NOT NULL,
    funcion   SYSNAME      COLLATE DATABASE_DEFAULT NOT NULL,
    PRIMARY KEY (tabla, operacion)
);
INSERT INTO #esperados_052 (tabla, operacion, funcion)
SELECT t.tabla, o.operacion, CASE WHEN t.tabla = N'saas.tenants' AND o.operacion = N'AFTER INSERT' THEN N'fn_tenant_nuevo' ELSE N'fn_tenant_actual' END
FROM (VALUES (N'saas.tenants'), (N'saas.tenant_planes'), (N'saas.membresias'), (N'saas.invitaciones')) t (tabla)
CROSS JOIN (VALUES (N'AFTER INSERT'), (N'AFTER UPDATE'), (N'BEFORE UPDATE'), (N'BEFORE DELETE')) o (operacion);

DECLARE @errores NVARCHAR(MAX) = N'';

-- a) scripts previos
IF NOT EXISTS (SELECT 1 FROM sys.security_policies WHERE name = N'pol_tenant' AND schema_id = SCHEMA_ID(N'seg'))
    SET @errores += N' Falta la politica seg.pol_tenant (script 036).';
IF OBJECT_ID(N'seg.fn_tenant_actual', N'IF') IS NULL SET @errores += N' Falta la funcion seg.fn_tenant_actual (script 036).';
IF OBJECT_ID(N'seg.fn_tenant_nuevo') IS NOT NULL AND OBJECT_ID(N'seg.fn_tenant_nuevo', N'IF') IS NULL
    SET @errores += N' Existe seg.fn_tenant_nuevo, pero no es la funcion de este script.';

SELECT @errores += N' Falta la tabla ' + t.tabla + N' (scripts 025, 038 y 040).'
FROM (SELECT DISTINCT tabla FROM #esperados_052) t
WHERE OBJECT_ID(t.tabla, N'U') IS NULL;

SELECT @errores += N' ' + t.tabla + N' no tiene id_tenant obligatorio.'
FROM (SELECT DISTINCT tabla FROM #esperados_052) t
WHERE OBJECT_ID(t.tabla, N'U') IS NOT NULL
  AND NOT EXISTS (SELECT 1 FROM sys.columns c WHERE c.object_id = OBJECT_ID(t.tabla) AND c.name = N'id_tenant' AND c.is_nullable = 0);

IF OBJECT_ID(N'dbo.empresa_roles', N'U') IS NULL SET @errores += N' Falta la tabla dbo.empresa_roles.';

-- b) cada tabla: sin predicados (primera vez) o con los 4 de este script (ya aplicado); cualquier otra cosa se revisa a mano
SELECT @errores += CONCAT(N' ', x.tabla, N' tiene ', x.reales, N' predicado(s) en seg.pol_tenant y ', x.iguales, N' de los 4 de este script.')
FROM (SELECT t.tabla,
             (SELECT COUNT(*) FROM sys.security_predicates p
              WHERE p.object_id = OBJECT_ID(N'seg.pol_tenant') AND p.target_object_id = OBJECT_ID(t.tabla)) AS reales,
             (SELECT COUNT(*) FROM sys.security_predicates p JOIN #esperados_052 e ON e.tabla = t.tabla AND e.operacion = p.operation_desc COLLATE DATABASE_DEFAULT
              WHERE p.object_id = OBJECT_ID(N'seg.pol_tenant') AND p.target_object_id = OBJECT_ID(t.tabla)
                AND p.predicate_type_desc = N'BLOCK' AND p.predicate_definition LIKE N'%' + e.funcion + N'%') AS iguales
      FROM (SELECT DISTINCT tabla FROM #esperados_052) t) x
WHERE NOT (x.reales = 0 OR (x.reales = 4 AND x.iguales = 4));

-- c) el valor por defecto de es_admin: ninguno (primera vez) o el de este script
DECLARE @columnaEsAdmin BIT = CASE WHEN COL_LENGTH(N'dbo.empresa_roles', N'es_admin') IS NULL THEN 0 ELSE 1 END;
IF EXISTS (SELECT 1 FROM sys.default_constraints d
           JOIN sys.columns c ON c.object_id = d.parent_object_id AND c.column_id = d.parent_column_id
           WHERE d.parent_object_id = OBJECT_ID(N'dbo.empresa_roles') AND c.name = N'es_admin' AND d.name <> N'DF_empresa_roles_es_admin')
    SET @errores += N' dbo.empresa_roles.es_admin ya tiene otro valor por defecto.';

IF LEN(@errores) > 0
BEGIN
    DECLARE @mensaje NVARCHAR(2048) = LEFT(N'PRECHECK 052 no paso, no se cambio nada:' + @errores, 2048);
    THROW 50052, @mensaje, 1;
END

CREATE TABLE #precheck_052 (predicados INT NOT NULL, encendida BIT NOT NULL);
INSERT INTO #precheck_052 (predicados, encendida)
SELECT (SELECT COUNT(*) FROM sys.security_predicates WHERE object_id = OBJECT_ID(N'seg.pol_tenant')), p.is_enabled
FROM sys.security_policies p
WHERE p.name = N'pol_tenant' AND p.schema_id = SCHEMA_ID(N'seg');

DECLARE @antes INT = (SELECT predicados FROM #precheck_052);
PRINT CONCAT(N'PRECHECK 052 correcto. Predicados en seg.pol_tenant: ', @antes, N'. Columna es_admin: ',
             CASE WHEN @columnaEsAdmin = 1 THEN N'existe' ELSE N'ya retirada (se omite su valor por defecto)' END, N'.');
GO

-- ------------------------------------------------------------
-- CAMBIO (una transaccion) + POSTCHECK
-- ------------------------------------------------------------
IF OBJECT_ID(N'tempdb..#precheck_052') IS NULL
    THROW 50052, N'Falta la marca del PRECHECK: ejecute todo el archivo en una sola sesion. Abortar.', 1;

DECLARE @creados INT = 0, @tablas INT = 0, @malos INT, @msg NVARCHAR(2048);

BEGIN TRY
    BEGIN TRANSACTION;

    IF OBJECT_ID(N'seg.fn_tenant_nuevo', N'IF') IS NULL
    BEGIN
        EXEC sys.sp_executesql N'CREATE FUNCTION seg.fn_tenant_nuevo (@id_tenant INT)
RETURNS TABLE WITH SCHEMABINDING AS
RETURN SELECT 1 AS permitido
       WHERE SESSION_CONTEXT(N''id_tenant'') IS NULL
          OR @id_tenant = CAST(SESSION_CONTEXT(N''id_tenant'') AS INT);';
        SET @creados += 1;
    END

    IF NOT EXISTS (SELECT 1 FROM sys.security_predicates WHERE object_id = OBJECT_ID(N'seg.pol_tenant') AND target_object_id = OBJECT_ID(N'saas.tenants'))
    BEGIN
        EXEC sys.sp_executesql N'ALTER SECURITY POLICY seg.pol_tenant
    ADD BLOCK PREDICATE seg.fn_tenant_nuevo(id_tenant) ON saas.tenants AFTER INSERT,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON saas.tenants AFTER UPDATE,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON saas.tenants BEFORE UPDATE,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON saas.tenants BEFORE DELETE;';
        SET @tablas += 1;
    END

    IF NOT EXISTS (SELECT 1 FROM sys.security_predicates WHERE object_id = OBJECT_ID(N'seg.pol_tenant') AND target_object_id = OBJECT_ID(N'saas.tenant_planes'))
    BEGIN
        EXEC sys.sp_executesql N'ALTER SECURITY POLICY seg.pol_tenant
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON saas.tenant_planes AFTER INSERT,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON saas.tenant_planes AFTER UPDATE,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON saas.tenant_planes BEFORE UPDATE,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON saas.tenant_planes BEFORE DELETE;';
        SET @tablas += 1;
    END

    IF NOT EXISTS (SELECT 1 FROM sys.security_predicates WHERE object_id = OBJECT_ID(N'seg.pol_tenant') AND target_object_id = OBJECT_ID(N'saas.membresias'))
    BEGIN
        EXEC sys.sp_executesql N'ALTER SECURITY POLICY seg.pol_tenant
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON saas.membresias AFTER INSERT,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON saas.membresias AFTER UPDATE,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON saas.membresias BEFORE UPDATE,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON saas.membresias BEFORE DELETE;';
        SET @tablas += 1;
    END

    IF NOT EXISTS (SELECT 1 FROM sys.security_predicates WHERE object_id = OBJECT_ID(N'seg.pol_tenant') AND target_object_id = OBJECT_ID(N'saas.invitaciones'))
    BEGIN
        EXEC sys.sp_executesql N'ALTER SECURITY POLICY seg.pol_tenant
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON saas.invitaciones AFTER INSERT,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON saas.invitaciones AFTER UPDATE,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON saas.invitaciones BEFORE UPDATE,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON saas.invitaciones BEFORE DELETE;';
        SET @tablas += 1;
    END

    IF COL_LENGTH(N'dbo.empresa_roles', N'es_admin') IS NOT NULL
       AND NOT EXISTS (SELECT 1 FROM sys.default_constraints WHERE name = N'DF_empresa_roles_es_admin' AND parent_object_id = OBJECT_ID(N'dbo.empresa_roles'))
    BEGIN
        EXEC sys.sp_executesql N'ALTER TABLE dbo.empresa_roles ADD CONSTRAINT DF_empresa_roles_es_admin DEFAULT (0) FOR es_admin;';
        SET @creados += 1;
    END

    -- POSTCHECK
    -- a) los 16 bloqueos, con su operacion y su funcion, y ningun filtro
    SELECT @malos = COUNT(*)
    FROM #esperados_052 e
    WHERE NOT EXISTS (SELECT 1 FROM sys.security_predicates p
                      WHERE p.object_id = OBJECT_ID(N'seg.pol_tenant') AND p.target_object_id = OBJECT_ID(e.tabla)
                        AND p.predicate_type_desc = N'BLOCK' AND p.operation_desc COLLATE DATABASE_DEFAULT = e.operacion
                        AND p.predicate_definition LIKE N'%' + e.funcion + N'%');
    IF @malos > 0
    BEGIN
        SET @msg = CONCAT(N'POSTCHECK 052: faltan ', @malos, N' de los 16 bloqueos. Se revierte todo.');
        THROW 50052, @msg, 1;
    END
    IF (SELECT COUNT(*) FROM sys.security_predicates p WHERE p.object_id = OBJECT_ID(N'seg.pol_tenant')
          AND p.target_object_id IN (SELECT OBJECT_ID(tabla) FROM #esperados_052)) <> 16
        THROW 50052, N'POSTCHECK 052: las 4 tablas no tienen exactamente 16 predicados. Se revierte todo.', 1;

    -- b) el resto de la politica no cambio: total = lo que habia + 4 por cada tabla agregada, y el mismo estado
    DECLARE @total INT = (SELECT COUNT(*) FROM sys.security_predicates WHERE object_id = OBJECT_ID(N'seg.pol_tenant'));
    IF @total <> (SELECT predicados FROM #precheck_052) + 4 * @tablas
    BEGIN
        SET @msg = CONCAT(N'POSTCHECK 052: seg.pol_tenant tiene ', @total, N' predicados y se esperaban ', (SELECT predicados FROM #precheck_052) + 4 * @tablas, N'. Se revierte todo.');
        THROW 50052, @msg, 1;
    END
    IF (SELECT is_enabled FROM sys.security_policies WHERE object_id = OBJECT_ID(N'seg.pol_tenant')) <> (SELECT encendida FROM #precheck_052)
        THROW 50052, N'POSTCHECK 052: cambio el estado (encendida o apagada) de seg.pol_tenant. Se revierte todo.', 1;

    -- c) es_admin: el valor por defecto existe y es 0 (si la columna sigue)
    IF COL_LENGTH(N'dbo.empresa_roles', N'es_admin') IS NOT NULL
       AND NOT EXISTS (SELECT 1 FROM sys.default_constraints d
                       JOIN sys.columns c ON c.object_id = d.parent_object_id AND c.column_id = d.parent_column_id
                       WHERE d.name = N'DF_empresa_roles_es_admin' AND d.parent_object_id = OBJECT_ID(N'dbo.empresa_roles')
                         AND c.name = N'es_admin' AND d.definition = N'((0))')
        THROW 50052, N'POSTCHECK 052: dbo.empresa_roles.es_admin no quedo con el valor por defecto 0. Se revierte todo.', 1;

    COMMIT TRANSACTION;

    IF @creados = 0 AND @tablas = 0
        PRINT CONCAT(N'052: nada que hacer, ya estaba aplicado. Predicados en seg.pol_tenant: ', @total, N'.');
    ELSE
        PRINT CONCAT(N'052 aplicado. Tablas agregadas a la politica: ', @tablas, N' de 4. Predicados en seg.pol_tenant: ', @total,
                     N' (el 2026-12-23 se esperaban 345).');
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
GO

IF OBJECT_ID(N'tempdb..#precheck_052') IS NOT NULL DROP TABLE #precheck_052;
IF OBJECT_ID(N'tempdb..#esperados_052') IS NOT NULL DROP TABLE #esperados_052;
GO

-- ------------------------------------------------------------
-- ROLLBACK (ejecutar SOLO si hace falta; quitar los comentarios de bloque)
-- ------------------------------------------------------------
-- Quita los 16 bloqueos y la funcion seg.fn_tenant_nuevo: la politica vuelve a quedar como antes de este script. No toca ninguna fila.
-- El valor por defecto de es_admin se deja: no estorba al codigo anterior y el codigo nuevo lo necesita mientras exista la columna.
-- Si el 053 ya se aplico, este bloque tambien funciona (los bloqueos no dependen de lo que retira el 053).
/*
SET XACT_ABORT ON;
SET LOCK_TIMEOUT 30000;
BEGIN TRY
    BEGIN TRANSACTION;

    DECLARE @tabla NVARCHAR(200), @sql NVARCHAR(MAX);
    DECLARE c CURSOR LOCAL FAST_FORWARD FOR
        SELECT v.t FROM (VALUES (N'saas.tenants'), (N'saas.tenant_planes'), (N'saas.membresias'), (N'saas.invitaciones')) v (t);
    OPEN c; FETCH NEXT FROM c INTO @tabla;
    WHILE @@FETCH_STATUS = 0
    BEGIN
        IF EXISTS (SELECT 1 FROM sys.security_predicates WHERE object_id = OBJECT_ID(N'seg.pol_tenant') AND target_object_id = OBJECT_ID(@tabla))
        BEGIN
            SET @sql = N'ALTER SECURITY POLICY seg.pol_tenant DROP BLOCK PREDICATE ON ' + @tabla + N' AFTER INSERT, DROP BLOCK PREDICATE ON ' + @tabla
                     + N' AFTER UPDATE, DROP BLOCK PREDICATE ON ' + @tabla + N' BEFORE UPDATE, DROP BLOCK PREDICATE ON ' + @tabla + N' BEFORE DELETE;';
            EXEC sys.sp_executesql @sql;
        END
        FETCH NEXT FROM c INTO @tabla;
    END
    CLOSE c; DEALLOCATE c;

    IF OBJECT_ID(N'seg.fn_tenant_nuevo', N'IF') IS NOT NULL DROP FUNCTION seg.fn_tenant_nuevo;

    COMMIT TRANSACTION;
    DECLARE @quedan INT = (SELECT COUNT(*) FROM sys.security_predicates WHERE object_id = OBJECT_ID(N'seg.pol_tenant'));
    PRINT CONCAT(N'ROLLBACK 052 aplicado. Predicados en seg.pol_tenant: ', @quedan, N'.');
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
*/
