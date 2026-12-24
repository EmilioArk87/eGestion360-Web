-- ============================================================
-- Script   : 053_retirar_legado.sql
-- Proposito: Paso F1.10c, segunda parte (decision D91 del plan de cierre de la Fase 1): retira de la base lo que la aplicacion ya no
--            usa y se conservaba solo como respaldo:
--              * el esquema retirado completo (lo creo el script 023): tablas retirado.EmailConfiguration, retirado.paises,
--                retirado.usuarios y retirado.usuarios_empresas, 5 procedimientos y 1 disparador;
--              * dbo.respaldo_personas_019, la copia de datos personales que dejo el script 019;
--              * dbo.empresa_rol_permisos (las cuatro casillas por modulo de antes de la F1.6, que reemplazo dbo.rol_permisos en el
--                script 041), con sus 5 predicados de seg.pol_tenant;
--              * la columna dbo.empresa_roles.es_admin, que no concede nada desde la F1.6, con el valor por defecto que le puso el 052.
--            La tabla dbo.Users NO se toca: se queda hasta la Fase 2 (decision D89).
-- Autor    : eGestion360-Web
-- Fecha    : 2026-12-23
-- BD       : eBD_SPD
-- Requiere : 052 aplicado, el codigo de la F1.10c YA PUBLICADO y funcionando, y una copia de la base hecha ese mismo dia.
-- Rollback : NO TIENE. Borra tablas y una columna: la unica vuelta atras es la copia previa de la base. Ver la seccion al final.
-- ============================================================
-- ATENCION
--   * SIN REVERSA: despues de este script solo se vuelve atras restaurando la copia previa. Comprobarla ANTES de ejecutar. Con la RLS
--     encendida una exportacion comun sale sin las filas de los suscriptores: usar el procedimiento de copia del proyecto.
--   * Los paquetes publicados ANTES de la F1.10c dejan de funcionar: su modelo pide dbo.empresa_roles.es_admin y las pantallas de
--     usuarios y de roles dan error 500 (comprobado en local). Por eso REVERTIR.bat DEJA DE VALER desde este momento: un problema del codigo se corrige
--     publicando hacia adelante.
--   * No ejecutar mientras la aplicacion publicada sea anterior a la F1.10c.
--
-- Que hace:
--   1. PRECHECK (no cambia nada). Se niega a seguir, nombrando el problema, si el 052 no esta aplicado; si lo que se retira existe a
--      medias; si las filas no son las medidas en produccion el 2026-12-23 (EmailConfiguration 4, paises 193, usuarios 0,
--      usuarios_empresas 0, respaldo_personas_019 90, empresa_rol_permisos 7 y como mucho un rol con es_admin = 1); si en el esquema
--      retirado hay algo no previsto; o si algun objeto que se queda depende de lo que se retira.
--   2. CAMBIO (una sola transaccion): predicados, tablas, procedimientos, esquema y columna.
--   3. POSTCHECK dentro de la misma transaccion: no queda nada de lo retirado, siguen TODOS los demas objetos de la base y la
--      politica perdio exactamente 5 predicados. Si algo no cuadra, se revierte todo.
--
-- Predicados de seg.pol_tenant: 345 antes (con el 052) y 340 despues, segun lo medido el 2026-12-23.
--
-- Seguridad de ejecucion:
--   * Ejecutar TODO el archivo en una sola sesion (el PRECHECK deja una marca temporal que el bloque siguiente exige).
--   * Idempotente: si todo ya esta retirado, no hace nada y lo dice.
--   * Las filas se cuentan una por una. dbo.empresa_rol_permisos y dbo.empresa_roles estan filtradas por suscriptor: se cuentan
--     suscriptor por suscriptor fijando el contexto de la sesion, que al terminar queda como estaba.
--   * Deja la politica encendida o apagada, como la encuentra.
--   * Espera como mucho 30 segundos por las tablas en uso; si no las consigue, se detiene sin cambiar nada y se puede repetir.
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
IF OBJECT_ID(N'tempdb..#precheck_053') IS NOT NULL DROP TABLE #precheck_053;
IF OBJECT_ID(N'tempdb..#retirar_053') IS NOT NULL DROP TABLE #retirar_053;
IF OBJECT_ID(N'tempdb..#quedan_053') IS NOT NULL DROP TABLE #quedan_053;

-- Lo que se retira, con las filas esperadas de cada tabla (nulo: no es una tabla).
CREATE TABLE #retirar_053 (
    objeto NVARCHAR(200) COLLATE DATABASE_DEFAULT NOT NULL PRIMARY KEY,
    tipo   CHAR(2)       COLLATE DATABASE_DEFAULT NOT NULL,
    filas  BIGINT        NULL
);
INSERT INTO #retirar_053 (objeto, tipo, filas) VALUES
    (N'retirado.EmailConfiguration', 'U', 4),
    (N'retirado.paises', 'U', 193),
    (N'retirado.usuarios', 'U', 0),
    (N'retirado.usuarios_empresas', 'U', 0),
    (N'retirado.SP_ConfigurarHostingerEmail', 'P', NULL),
    (N'retirado.sp_GetActiveEmailConfiguration', 'P', NULL),
    (N'retirado.sp_SetDefaultEmailConfiguration', 'P', NULL),
    (N'retirado.sp_SetDefaultEmailConfigurationSafe', 'P', NULL),
    (N'retirado.sp_UpdateEmailTestStats', 'P', NULL),
    (N'retirado.TR_EmailConfiguration_UpdatedAt', 'TR', NULL),
    (N'dbo.respaldo_personas_019', 'U', 90),
    (N'dbo.empresa_rol_permisos', 'U', 7);

DECLARE @errores NVARCHAR(MAX) = N'';
DECLARE @existen INT = (SELECT COUNT(*) FROM #retirar_053 r WHERE OBJECT_ID(r.objeto, RTRIM(r.tipo)) IS NOT NULL);
DECLARE @hayColumna INT = CASE WHEN COL_LENGTH(N'dbo.empresa_roles', N'es_admin') IS NULL THEN 0 ELSE 1 END;
DECLARE @hayEsquema INT = CASE WHEN SCHEMA_ID(N'retirado') IS NULL THEN 0 ELSE 1 END;
DECLARE @yaRetirado BIT = CASE WHEN @existen = 0 AND @hayColumna = 0 AND @hayEsquema = 0 THEN 1 ELSE 0 END;

-- a) scripts previos
IF OBJECT_ID(N'dbo.empresa_roles', N'U') IS NULL SET @errores += N' Falta la tabla dbo.empresa_roles.';
IF OBJECT_ID(N'dbo.rol_permisos', N'U') IS NULL SET @errores += N' Falta la tabla dbo.rol_permisos (script 041).';
IF OBJECT_ID(N'seg.pol_tenant') IS NULL SET @errores += N' Falta la politica seg.pol_tenant (script 036).';
IF OBJECT_ID(N'seg.fn_tenant_nuevo', N'IF') IS NULL
   OR (SELECT COUNT(*) FROM sys.security_predicates p
       WHERE p.object_id = OBJECT_ID(N'seg.pol_tenant') AND p.predicate_type_desc = N'BLOCK'
         AND p.target_object_id IN (OBJECT_ID(N'saas.tenants'), OBJECT_ID(N'saas.tenant_planes'), OBJECT_ID(N'saas.membresias'), OBJECT_ID(N'saas.invitaciones'))) <> 16
    SET @errores += N' El script 052 no esta aplicado (faltan sus bloqueos en las tablas del plano de control).';

IF @yaRetirado = 0
BEGIN
    IF @hayColumna = 1 AND NOT EXISTS (SELECT 1 FROM sys.default_constraints WHERE name = N'DF_empresa_roles_es_admin' AND parent_object_id = OBJECT_ID(N'dbo.empresa_roles'))
        SET @errores += N' El script 052 no esta aplicado (dbo.empresa_roles.es_admin no tiene su valor por defecto).';

    -- b) todo o nada: a medias, no
    IF @hayEsquema = 0 OR @hayColumna = 0
        SET @errores += CONCAT(N' Lo que se retira existe a medias (esquema retirado: ', @hayEsquema, N', columna es_admin: ', @hayColumna, N').');
    SELECT @errores += N' No existe ' + r.objeto + N'.' FROM #retirar_053 r WHERE OBJECT_ID(r.objeto, RTRIM(r.tipo)) IS NULL;

    -- c) nada imprevisto en el esquema retirado (las restricciones se van con su tabla)
    SELECT @errores += N' Hay un objeto no previsto en el esquema retirado: ' + o.name + N' (' + o.type_desc COLLATE DATABASE_DEFAULT + N').'
    FROM sys.objects o
    WHERE o.schema_id = SCHEMA_ID(N'retirado')
      AND o.type NOT IN ('PK', 'UQ', 'C', 'D', 'F')
      AND NOT EXISTS (SELECT 1 FROM #retirar_053 r WHERE OBJECT_ID(r.objeto) = o.object_id);
    IF EXISTS (SELECT 1 FROM sys.types WHERE schema_id = SCHEMA_ID(N'retirado')) SET @errores += N' Hay tipos de datos en el esquema retirado.';

    -- d) las filas son las medidas. Las tablas de retirado y el respaldo no estan en la politica; empresa_rol_permisos y los roles con la
    --    marca es_admin se cuentan suscriptor por suscriptor porque la politica los filtra.
    DECLARE @objeto NVARCHAR(200), @esperadas BIGINT, @reales BIGINT, @sql NVARCHAR(MAX);
    DECLARE tablas CURSOR LOCAL STATIC READ_ONLY FOR
        SELECT objeto, filas FROM #retirar_053 WHERE filas IS NOT NULL AND objeto <> N'dbo.empresa_rol_permisos' AND OBJECT_ID(objeto, N'U') IS NOT NULL ORDER BY objeto;
    OPEN tablas; FETCH NEXT FROM tablas INTO @objeto, @esperadas;
    WHILE @@FETCH_STATUS = 0
    BEGIN
        SET @sql = N'SELECT @n = COUNT_BIG(*) FROM ' + @objeto + N';';
        EXEC sys.sp_executesql @sql, N'@n BIGINT OUTPUT', @n = @reales OUTPUT;
        IF @reales <> @esperadas SET @errores += CONCAT(N' ', @objeto, N' tiene ', @reales, N' fila(s) y se esperaban ', @esperadas, N'.');
        FETCH NEXT FROM tablas INTO @objeto, @esperadas;
    END
    CLOSE tablas; DEALLOCATE tablas;

    DECLARE @previo SQL_VARIANT = SESSION_CONTEXT(N'id_tenant'), @t INT, @casillas BIGINT = 0, @conMarca BIGINT = 0;
    DECLARE suscriptores CURSOR LOCAL STATIC READ_ONLY FOR SELECT id_tenant FROM saas.tenants ORDER BY id_tenant;
    OPEN suscriptores; FETCH NEXT FROM suscriptores INTO @t;
    WHILE @@FETCH_STATUS = 0
    BEGIN
        EXEC sys.sp_set_session_context @key = N'id_tenant', @value = @t;
        IF OBJECT_ID(N'dbo.empresa_rol_permisos', N'U') IS NOT NULL
        BEGIN
            EXEC sys.sp_executesql N'SELECT @n = COUNT_BIG(*) FROM dbo.empresa_rol_permisos WHERE id_tenant = @t;', N'@t INT, @n BIGINT OUTPUT', @t = @t, @n = @reales OUTPUT;
            SET @casillas += @reales;
        END
        IF @hayColumna = 1
        BEGIN
            EXEC sys.sp_executesql N'SELECT @n = COUNT_BIG(*) FROM dbo.empresa_roles WHERE id_tenant = @t AND es_admin = 1;', N'@t INT, @n BIGINT OUTPUT', @t = @t, @n = @reales OUTPUT;
            SET @conMarca += @reales;
        END
        FETCH NEXT FROM suscriptores INTO @t;
    END
    CLOSE suscriptores; DEALLOCATE suscriptores;
    EXEC sys.sp_set_session_context @key = N'id_tenant', @value = @previo;

    SET @esperadas = (SELECT filas FROM #retirar_053 WHERE objeto = N'dbo.empresa_rol_permisos');
    IF OBJECT_ID(N'dbo.empresa_rol_permisos', N'U') IS NOT NULL AND @casillas <> @esperadas
        SET @errores += CONCAT(N' dbo.empresa_rol_permisos tiene ', @casillas, N' fila(s) y se esperaban ', @esperadas, N'.');
    IF @conMarca > 1
        SET @errores += CONCAT(N' Hay ', @conMarca, N' roles con es_admin = 1 y se esperaba uno como mucho.');

    -- e) los predicados de empresa_rol_permisos: el filtro y los 4 bloqueos del script 036
    DECLARE @predicadosViejos INT = (SELECT COUNT(*) FROM sys.security_predicates
                                     WHERE object_id = OBJECT_ID(N'seg.pol_tenant') AND target_object_id = OBJECT_ID(N'dbo.empresa_rol_permisos'));
    IF @predicadosViejos <> 5
        SET @errores += CONCAT(N' dbo.empresa_rol_permisos tiene ', @predicadosViejos, N' predicados en seg.pol_tenant y se esperaban 5.');
    -- En una base hecha con DBCC CLONEDATABASE la politica guarda cada dependencia dos veces y, aun sin predicados, no deja borrar la tabla.
    ELSE IF (SELECT COUNT(*) FROM sys.sql_expression_dependencies WHERE referencing_id = OBJECT_ID(N'seg.pol_tenant')
                AND referenced_id = OBJECT_ID(N'dbo.empresa_rol_permisos') AND referenced_minor_id = 0) > 5
        SET @errores += N' seg.pol_tenant guarda dependencias repetidas de dbo.empresa_rol_permisos (base clonada): hay que rehacer la politica antes.';

    -- f) nada de lo que se queda depende de lo que se retira
    SELECT @errores += CONCAT(N' La clave foranea ', f.name, N' de ', OBJECT_SCHEMA_NAME(f.parent_object_id), N'.', OBJECT_NAME(f.parent_object_id), N' apunta a una tabla que se retira.')
    FROM sys.foreign_keys f
    WHERE f.referenced_object_id IN (SELECT OBJECT_ID(objeto) FROM #retirar_053)
      AND f.parent_object_id NOT IN (SELECT OBJECT_ID(objeto) FROM #retirar_053 WHERE OBJECT_ID(objeto) IS NOT NULL);

    SELECT @errores += CONCAT(N' ', x.quien, N' depende de ', x.deQue, N'.')
    FROM (SELECT DISTINCT CONCAT(OBJECT_SCHEMA_NAME(d.referencing_id), N'.', OBJECT_NAME(d.referencing_id)) AS quien,
                 CONCAT(COALESCE(d.referenced_schema_name, OBJECT_SCHEMA_NAME(d.referenced_id)), N'.', d.referenced_entity_name) AS deQue
          FROM sys.sql_expression_dependencies d
          WHERE (d.referenced_schema_name = N'retirado' OR d.referenced_id IN (SELECT OBJECT_ID(objeto) FROM #retirar_053))
            AND d.referencing_id <> OBJECT_ID(N'seg.pol_tenant')
            AND COALESCE(OBJECT_SCHEMA_NAME(d.referencing_id), N'') <> N'retirado'
            AND COALESCE((SELECT o.parent_object_id FROM sys.objects o WHERE o.object_id = d.referencing_id), 0)
                NOT IN (SELECT OBJECT_ID(objeto) FROM #retirar_053 WHERE OBJECT_ID(objeto) IS NOT NULL)) x;

    -- El texto de los modulos cubre tambien el SQL dinamico, que las dependencias no ven.
    SELECT @errores += CONCAT(N' El codigo de ', OBJECT_SCHEMA_NAME(m.object_id), N'.', OBJECT_NAME(m.object_id), N' nombra algo que se retira.')
    FROM sys.sql_modules m
    WHERE COALESCE(OBJECT_SCHEMA_NAME(m.object_id), N'') <> N'retirado'
      AND (m.definition LIKE N'%retirado.%' OR m.definition LIKE N'%[[]retirado]%' OR m.definition LIKE N'%respaldo[_]personas[_]019%'
           OR m.definition LIKE N'%empresa[_]rol[_]permisos%' OR m.definition LIKE N'%es[_]admin%');

    SELECT @errores += CONCAT(N' El sinonimo ', SCHEMA_NAME(s.schema_id), N'.', s.name, N' apunta a algo que se retira.')
    FROM sys.synonyms s
    WHERE s.base_object_name LIKE N'%retirado%' OR s.base_object_name LIKE N'%respaldo[_]personas[_]019%' OR s.base_object_name LIKE N'%empresa[_]rol[_]permisos%';

    -- g) nada usa la columna es_admin (indices, claves, CHECK, columnas calculadas, estadisticas creadas a mano, predicados)
    IF @hayColumna = 1
    BEGIN
        DECLARE @columna INT = COLUMNPROPERTY(OBJECT_ID(N'dbo.empresa_roles'), N'es_admin', 'ColumnId');
        IF EXISTS (SELECT 1 FROM sys.index_columns WHERE object_id = OBJECT_ID(N'dbo.empresa_roles') AND column_id = @columna)
            SET @errores += N' Un indice usa dbo.empresa_roles.es_admin.';
        IF EXISTS (SELECT 1 FROM sys.foreign_key_columns WHERE (parent_object_id = OBJECT_ID(N'dbo.empresa_roles') AND parent_column_id = @columna)
                                                            OR (referenced_object_id = OBJECT_ID(N'dbo.empresa_roles') AND referenced_column_id = @columna))
            SET @errores += N' Una clave foranea usa dbo.empresa_roles.es_admin.';
        IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID(N'dbo.empresa_roles') AND definition LIKE N'%es[_]admin%')
           OR EXISTS (SELECT 1 FROM sys.computed_columns WHERE object_id = OBJECT_ID(N'dbo.empresa_roles') AND definition LIKE N'%es[_]admin%')
            SET @errores += N' Una restriccion CHECK o una columna calculada usa dbo.empresa_roles.es_admin.';
        IF EXISTS (SELECT 1 FROM sys.stats s JOIN sys.stats_columns c ON c.object_id = s.object_id AND c.stats_id = s.stats_id
                   WHERE s.object_id = OBJECT_ID(N'dbo.empresa_roles') AND c.column_id = @columna AND s.auto_created = 0)
            SET @errores += N' Una estadistica creada a mano usa dbo.empresa_roles.es_admin.';
        IF EXISTS (SELECT 1 FROM sys.security_predicates WHERE predicate_definition LIKE N'%es[_]admin%')
            SET @errores += N' Un predicado de seguridad usa dbo.empresa_roles.es_admin.';
    END
END

IF LEN(@errores) > 0
BEGIN
    DECLARE @mensaje NVARCHAR(2048) = LEFT(N'PRECHECK 053 no paso, no se cambio nada:' + @errores, 2048);
    THROW 50053, @mensaje, 1;
END

-- Para el POSTCHECK: todos los objetos que tienen que seguir.
SELECT o.object_id, o.schema_id, o.name
INTO #quedan_053
FROM sys.objects o
WHERE o.is_ms_shipped = 0
  AND COALESCE(SCHEMA_NAME(o.schema_id), N'') <> N'retirado'
  AND o.object_id NOT IN (SELECT OBJECT_ID(objeto) FROM #retirar_053 WHERE OBJECT_ID(objeto) IS NOT NULL)
  AND o.parent_object_id NOT IN (SELECT OBJECT_ID(objeto) FROM #retirar_053 WHERE OBJECT_ID(objeto) IS NOT NULL)
  AND o.name <> N'DF_empresa_roles_es_admin';

CREATE TABLE #precheck_053 (pendiente BIT NOT NULL, predicados INT NOT NULL, encendida BIT NOT NULL);
INSERT INTO #precheck_053 (pendiente, predicados, encendida)
SELECT CASE WHEN @yaRetirado = 1 THEN 0 ELSE 1 END,
       (SELECT COUNT(*) FROM sys.security_predicates WHERE object_id = OBJECT_ID(N'seg.pol_tenant')), p.is_enabled
FROM sys.security_policies p
WHERE p.object_id = OBJECT_ID(N'seg.pol_tenant');

DECLARE @antes INT = (SELECT predicados FROM #precheck_053);
PRINT CONCAT(N'PRECHECK 053 correcto. Objetos por retirar: ', @existen, N' de 12. Columna es_admin: ', CASE WHEN @hayColumna = 1 THEN N'existe' ELSE N'ya retirada' END,
             N'. Predicados en seg.pol_tenant: ', @antes, N'.');
IF @yaRetirado = 0 PRINT CONCAT(N'Roles con la marca es_admin (no concede nada; se pierde con la columna): ', @conMarca, N'.');
GO

-- ------------------------------------------------------------
-- CAMBIO (una transaccion) + POSTCHECK
-- ------------------------------------------------------------
IF OBJECT_ID(N'tempdb..#precheck_053') IS NULL
    THROW 50053, N'Falta la marca del PRECHECK: ejecute todo el archivo en una sola sesion. Abortar.', 1;

IF (SELECT pendiente FROM #precheck_053) = 0
    PRINT N'053: nada que hacer, ya estaba aplicado.';
ELSE
BEGIN
    DECLARE @msg NVARCHAR(2048), @n INT;

    BEGIN TRY
        BEGIN TRANSACTION;

        -- 1. las casillas por modulo de antes de la F1.6: primero salen de la politica, despues la tabla
        EXEC sys.sp_executesql N'ALTER SECURITY POLICY seg.pol_tenant
    DROP FILTER PREDICATE ON dbo.empresa_rol_permisos,
    DROP BLOCK PREDICATE ON dbo.empresa_rol_permisos AFTER INSERT,
    DROP BLOCK PREDICATE ON dbo.empresa_rol_permisos AFTER UPDATE,
    DROP BLOCK PREDICATE ON dbo.empresa_rol_permisos BEFORE UPDATE,
    DROP BLOCK PREDICATE ON dbo.empresa_rol_permisos BEFORE DELETE;';
        DROP TABLE dbo.empresa_rol_permisos;

        -- 2. la copia de datos personales del script 019
        DROP TABLE dbo.respaldo_personas_019;

        -- 3. el esquema retirado (el disparador se va con su tabla; usuarios_empresas apunta a usuarios, por eso va antes)
        DROP PROCEDURE retirado.SP_ConfigurarHostingerEmail, retirado.sp_GetActiveEmailConfiguration, retirado.sp_SetDefaultEmailConfiguration,
                       retirado.sp_SetDefaultEmailConfigurationSafe, retirado.sp_UpdateEmailTestStats;
        DROP TABLE retirado.usuarios_empresas;
        DROP TABLE retirado.usuarios;
        DROP TABLE retirado.paises;
        DROP TABLE retirado.EmailConfiguration;
        EXEC sys.sp_executesql N'DROP SCHEMA retirado;';

        -- 4. la columna es_admin, con su valor por defecto
        EXEC sys.sp_executesql N'ALTER TABLE dbo.empresa_roles DROP CONSTRAINT DF_empresa_roles_es_admin;';
        EXEC sys.sp_executesql N'ALTER TABLE dbo.empresa_roles DROP COLUMN es_admin;';

        -- POSTCHECK
        -- a) no queda nada de lo retirado
        SELECT @n = COUNT(*) FROM #retirar_053 WHERE OBJECT_ID(objeto) IS NOT NULL;
        IF @n > 0 OR SCHEMA_ID(N'retirado') IS NOT NULL OR COL_LENGTH(N'dbo.empresa_roles', N'es_admin') IS NOT NULL
            THROW 50053, N'POSTCHECK 053: quedo algo sin retirar. Se revierte todo.', 1;

        -- b) sigue todo lo demas
        SELECT @n = COUNT(*) FROM #quedan_053 q WHERE NOT EXISTS (SELECT 1 FROM sys.objects o WHERE o.object_id = q.object_id AND o.schema_id = q.schema_id);
        IF @n > 0
        BEGIN
            SET @msg = CONCAT(N'POSTCHECK 053: desaparecieron ', @n, N' objeto(s) que no se retiraban. Se revierte todo.');
            THROW 50053, @msg, 1;
        END

        -- c) la politica perdio exactamente los 5 predicados de empresa_rol_permisos y conserva su estado
        DECLARE @total INT = (SELECT COUNT(*) FROM sys.security_predicates WHERE object_id = OBJECT_ID(N'seg.pol_tenant'));
        IF @total <> (SELECT predicados FROM #precheck_053) - 5
        BEGIN
            SET @msg = CONCAT(N'POSTCHECK 053: seg.pol_tenant tiene ', @total, N' predicados y se esperaban ', (SELECT predicados FROM #precheck_053) - 5, N'. Se revierte todo.');
            THROW 50053, @msg, 1;
        END
        IF (SELECT is_enabled FROM sys.security_policies WHERE object_id = OBJECT_ID(N'seg.pol_tenant')) <> (SELECT encendida FROM #precheck_053)
            THROW 50053, N'POSTCHECK 053: cambio el estado (encendida o apagada) de seg.pol_tenant. Se revierte todo.', 1;

        COMMIT TRANSACTION;
        PRINT CONCAT(N'053 aplicado. Predicados en seg.pol_tenant: ', @total, N' (el 2026-12-23 se esperaban 340). REVERTIR.bat ya no vale: solo la copia previa.');
    END TRY
    BEGIN CATCH
        IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
        THROW;
    END CATCH;
END
GO

IF OBJECT_ID(N'tempdb..#precheck_053') IS NOT NULL DROP TABLE #precheck_053;
IF OBJECT_ID(N'tempdb..#retirar_053') IS NOT NULL DROP TABLE #retirar_053;
IF OBJECT_ID(N'tempdb..#quedan_053') IS NOT NULL DROP TABLE #quedan_053;
GO

-- ------------------------------------------------------------
-- ROLLBACK: NO EXISTE
-- ------------------------------------------------------------
-- Este script borra tablas y una columna con sus datos. Si hay que volver atras, se restaura la copia de la base hecha justo antes.
-- Volver a crear a mano las estructuras vacias no recupera los datos ni hace falta: el codigo de la F1.10c no usa nada de lo retirado.
