-- ============================================================
-- Script   : 061_constancia_licencia_v3_bajar_5mm.sql
-- Proposito: Publica y activa una version nueva (la 3 en produccion) del reporte GLOBAL psi_constancia_licencia (motor de reportes,
--            ADR-031). Es igual a la version activa (la 2, del script 056) salvo dos medidas de configuracion_json, a pedido de
--            Emilio el 2026-12-08:
--              * fecha.base_mm      35.5 -> 40.5   (la fecha baja 5 mm)
--              * pruebas.arriba_mm 204.5 -> 209.5  (el renglon de las pruebas aplicadas baja 5 mm; su etiqueta de la hoja de prueba, igual)
--            Reemplaza al 052_constancia_licencia_v2.sql, que nunca se aplico: partia de la version 1 (35 y 204) sin contar con el
--            056 ya aplicado (version 2, 35.5 y 204.5) y su PRECHECK no habria pasado en produccion. Los 5 mm se cuentan desde lo
--            que imprime hoy la version 2.
--            La plantilla (contenido_plantilla) se copia tal cual de la version activa y el resto del JSON no cambia (JSON_MODIFY de
--            esas dos rutas). La version 2 queda publicada, sin archivar, para poder volver a ella con el ROLLBACK.
--            Deja 2 filas en dbo.rep_reporte_bitacora (PUBLICAR y ACTIVAR).
--            Efecto: la siguiente impresion de la constancia de licencia de conducir sale con la version nueva en todas las empresas
--            que usan la version global. El motor busca la version activa en cada impresion y compila cada version una sola vez
--            (cache por id_version): no hace falta publicar codigo. Las impresiones ya registradas conservan su version
--            (psi.impresiones, dbo.rep_ejecuciones).
--            La hoja en Razor (Pages/Psicologia/Constancias/Imprimir.cshtml), que solo se usa si el motor no tiene version activa,
--            lleva las mismas medidas.
--            Solo AGREGA filas (1 version y 2 de bitacora) y cambia dbo.rep_reportes.id_version_activa de ese reporte. No toca
--            estructura, politica RLS ni ninguna otra fila.
-- Autor    : eGestion360-Web
-- Fecha    : 2026-12-08
-- BD       : eBD_SPD
-- Requiere : 047 aplicado (tablas rep_, disparadores, semilla psi_constancia_licencia) y 056 aplicado (version 2 activa, 35.5 y 204.5).
-- Rollback : ver la seccion ROLLBACK al final: vuelve a activar la version de origen (la 2) y archiva la del 061. Las ejecuciones que
--            ya usaron la version del 061 se conservan (son inmutables).
-- ============================================================
-- Que hace:
--   1. PRECHECK (no cambia nada). Aborta, nombrando el problema, si:
--        a) faltan las tablas del 047 o el reporte global psi_constancia_licencia, el reporte esta desactivado o tiene un borrador;
--        b) la version activa no esta publicada o no tiene fecha.base_mm = 35.5 y pruebas.arriba_mm = 204.5 (no esta el 056 o
--           alguien la cambio: revisar);
--        c) la ultima version del 061 esta publicada pero no es la activa (se cambio a mano: decidirlo antes de repetir).
--      Si la ultima version del 061 ya es la activa, no hay nada que hacer. Si se revirtio con el ROLLBACK (quedo archivada), se
--      puede volver a aplicar: crea otra version.
--   2. CAMBIO (una sola transaccion): inserta la version nueva como publicada (id_version_origen = la activa), la deja activa y
--      escribe la bitacora.
--   3. POSTCHECK dentro de la misma transaccion: la activa es la del 061, publicada, global y con huella valida; su plantilla es
--      identica a la de origen, que sigue publicada; las dos medidas tienen el valor nuevo; al devolverlas a 35.5 y 204.5 el JSON
--      queda identico al de origen (nada mas cambio); y la bitacora tiene sus 2 filas. Si algo no cuadra, se revierte todo.
--
-- Seguridad de ejecucion:
--   * Ejecutar TODO el archivo en una sola sesion (el PRECHECK deja una marca temporal que el bloque siguiente exige).
--   * Idempotente: si la version del 061 ya es la activa, no hace nada y lo dice.
--   * Las filas globales se escriben con SESSION_CONTEXT ambito = 'plataforma' (lo exige seg.fn_mixta_escritura con la politica
--     encendida); el valor anterior se restituye al terminar, tambien si falla.
--   * Con la RLS, este script solo ve el reporte global. Un tenant con version propia de este reporte (Fase 2, aun no construida)
--     seguiria con la suya.
--   * Las medidas se comparan como DECIMAL (JSON_VALUE + TRY_CAST), igual que el 056; no usa OPENJSON (exige compatibilidad 130).
--   * ASCII puro.
--   * Antes de ejecutar contra eBD_SPD se requiere aprobacion (/alerta-bd).
-- ============================================================

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET ARITHABORT ON;
SET NUMERIC_ROUNDABORT OFF;
GO

-- ------------------------------------------------------------
-- PRECHECK (validaciones previas; no cambia nada)
-- ------------------------------------------------------------
IF OBJECT_ID(N'tempdb..#precheck_061') IS NOT NULL DROP TABLE #precheck_061;

DECLARE @errores NVARCHAR(MAX) = N'';
DECLARE @idReporte INT, @activo BIT, @idActiva INT, @numeroActiva INT, @estadoActiva VARCHAR(15);
DECLARE @baseTexto NVARCHAR(4000), @arribaTexto NVARCHAR(4000);
DECLARE @id061 INT, @numero061 INT, @estado061 VARCHAR(15), @origen061 INT;
DECLARE @yaAplicado BIT = 0;
DECLARE @idOrigen INT;
DECLARE @mensaje NVARCHAR(2048);

IF OBJECT_ID(N'dbo.rep_reportes', N'U') IS NULL OR OBJECT_ID(N'dbo.rep_reporte_versiones', N'U') IS NULL
   OR OBJECT_ID(N'dbo.rep_reporte_bitacora', N'U') IS NULL
    SET @errores += N' Faltan las tablas rep_ del motor de reportes (script 047).';
ELSE
BEGIN
    SELECT @idReporte = r.id_reporte, @activo = r.activo, @idActiva = r.id_version_activa
    FROM dbo.rep_reportes r
    WHERE r.id_tenant IS NULL AND r.codigo = 'psi_constancia_licencia';

    IF @idReporte IS NULL
        SET @errores += N' No existe el reporte global psi_constancia_licencia (semilla del script 047).';
    ELSE
    BEGIN
        IF @activo = 0
            SET @errores += N' El reporte global psi_constancia_licencia esta desactivado.';

        IF EXISTS (SELECT 1 FROM dbo.rep_reporte_versiones WHERE id_reporte = @idReporte AND estado = 'borrador')
            SET @errores += N' El reporte global psi_constancia_licencia tiene un borrador abierto: resolverlo antes.';

        SELECT @numeroActiva = v.numero_version, @estadoActiva = v.estado,
               @baseTexto = JSON_VALUE(v.configuracion_json, '$.fecha.base_mm'),
               @arribaTexto = JSON_VALUE(v.configuracion_json, '$.pruebas.arriba_mm')
        FROM dbo.rep_reporte_versiones v
        WHERE v.id_version = @idActiva AND v.id_reporte = @idReporte;

        -- La ultima version que dejo este script (si se revirtio, quedo archivada y se puede volver a aplicar)
        SELECT TOP (1) @id061 = v.id_version, @numero061 = v.numero_version, @estado061 = v.estado, @origen061 = v.id_version_origen
        FROM dbo.rep_reporte_versiones v
        WHERE v.id_reporte = @idReporte AND v.creado_por = N'script_061'
        ORDER BY v.id_version DESC;

        IF @id061 IS NOT NULL AND @id061 = @idActiva
        BEGIN
            SET @yaAplicado = 1;
            SET @idOrigen = @origen061;
        END
        ELSE IF @id061 IS NOT NULL AND @estado061 <> 'archivada'
            SET @errores += CONCAT(N' La version ', @numero061, N' del script 061 existe (', @estado061,
                                   N') pero no es la activa: se cambio a mano. Decidirlo antes de repetir.');
        ELSE IF @idActiva IS NULL OR @estadoActiva IS NULL
            SET @errores += N' El reporte global psi_constancia_licencia no tiene una version activa.';
        ELSE
        BEGIN
            SET @idOrigen = @idActiva;
            IF @estadoActiva <> 'publicada'
                SET @errores += CONCAT(N' La version activa (', @numeroActiva, N') no esta publicada: ', @estadoActiva, N'.');
            IF ISNULL(TRY_CAST(@baseTexto AS DECIMAL(9,2)), -1) <> 35.5 OR ISNULL(TRY_CAST(@arribaTexto AS DECIMAL(9,2)), -1) <> 204.5
                SET @errores += CONCAT(N' La version activa (', @numeroActiva, N') no tiene las medidas esperadas: fecha.base_mm = ',
                                       ISNULL(@baseTexto, N'(nada)'), N' (se esperaba 35.5, la version del 056) y pruebas.arriba_mm = ',
                                       ISNULL(@arribaTexto, N'(nada)'), N' (se esperaba 204.5). Revisar a mano.');
        END
    END
END

IF LEN(@errores) > 0
BEGIN
    SET @mensaje = LEFT(N'PRECHECK 061 no paso, no se cambio nada:' + @errores, 2048);
    THROW 50061, @mensaje, 1;
END

CREATE TABLE #precheck_061 (id_reporte INT NOT NULL, id_origen INT NOT NULL, ya_aplicado BIT NOT NULL);
INSERT INTO #precheck_061 (id_reporte, id_origen, ya_aplicado) VALUES (@idReporte, @idOrigen, @yaAplicado);

IF @yaAplicado = 1
    PRINT CONCAT(N'PRECHECK 061 correcto: la version ', @numero061, N' del 061 ya es la activa (nada que hacer).');
ELSE
    PRINT CONCAT(N'PRECHECK 061 correcto: la version activa es la ', @numeroActiva, N', con fecha.base_mm = ', @baseTexto,
                 N' y pruebas.arriba_mm = ', @arribaTexto, N'.');
GO

-- ------------------------------------------------------------
-- CAMBIO (una transaccion) + POSTCHECK
-- ------------------------------------------------------------
IF OBJECT_ID(N'tempdb..#precheck_061') IS NULL
    THROW 50061, N'Falta la marca del PRECHECK: ejecute todo el archivo en una sola sesion. Abortar.', 1;

DECLARE @idReporte INT = (SELECT id_reporte FROM #precheck_061);
DECLARE @idOrigen INT = (SELECT id_origen FROM #precheck_061);
DECLARE @yaAplicado BIT = (SELECT ya_aplicado FROM #precheck_061);
DECLARE @ambitoOriginal SQL_VARIANT = SESSION_CONTEXT(N'ambito');
DECLARE @idNueva INT, @numeroNueva INT, @numeroOrigen INT;
DECLARE @cfgOrigen NVARCHAR(MAX), @cfgNueva NVARCHAR(MAX);
DECLARE @malas INT;

BEGIN TRY
    BEGIN TRANSACTION;

    IF @yaAplicado = 0
    BEGIN
        -- Se relee dentro de la transaccion, con bloqueo, por si algo cambio desde el PRECHECK
        IF NOT EXISTS (SELECT 1 FROM dbo.rep_reportes WITH (UPDLOCK, HOLDLOCK)
                       WHERE id_reporte = @idReporte AND id_tenant IS NULL AND id_version_activa = @idOrigen)
            THROW 50061, N'La version activa de psi_constancia_licencia cambio desde el PRECHECK. No se cambio nada.', 1;

        SELECT @numeroOrigen = numero_version, @cfgOrigen = configuracion_json
        FROM dbo.rep_reporte_versiones
        WHERE id_version = @idOrigen;

        SET @cfgNueva = JSON_MODIFY(JSON_MODIFY(@cfgOrigen, '$.fecha.base_mm', 40.5), '$.pruebas.arriba_mm', 209.5);
        SET @numeroNueva = (SELECT MAX(numero_version) + 1 FROM dbo.rep_reporte_versiones WITH (UPDLOCK, HOLDLOCK) WHERE id_reporte = @idReporte);

        -- Las filas globales solo se escriben con ambito = plataforma (seg.fn_mixta_escritura)
        EXEC sys.sp_set_session_context @key = N'ambito', @value = N'plataforma';

        INSERT INTO dbo.rep_reporte_versiones (id_reporte, id_tenant, numero_version, estado, contenido_plantilla, configuracion_json,
                                               motivo_cambio, id_version_origen, creado_por, fecha_publicacion)
        SELECT v.id_reporte, NULL, @numeroNueva, 'publicada', v.contenido_plantilla, @cfgNueva,
               N'Bajar 5 mm la fecha (fecha.base_mm 35.5 -> 40.5) y las pruebas (pruebas.arriba_mm 204.5 -> 209.5), a pedido de Emilio el 2026-12-08.',
               v.id_version, N'script_061', SYSUTCDATETIME()
        FROM dbo.rep_reporte_versiones v
        WHERE v.id_version = @idOrigen;
        SET @idNueva = SCOPE_IDENTITY();

        UPDATE dbo.rep_reportes
        SET id_version_activa = @idNueva
        WHERE id_reporte = @idReporte AND id_version_activa = @idOrigen;

        INSERT INTO dbo.rep_reporte_bitacora (id_tenant, id_reporte, codigo_reporte, accion, id_version_anterior, id_version_nueva,
                                              observaciones, detalle_json, usuario)
        VALUES (NULL, @idReporte, 'psi_constancia_licencia', 'PUBLICAR', @idOrigen, @idNueva,
                CONCAT(N'Version ', @numeroNueva, N' publicada a partir de la ', @numeroOrigen, N': la fecha y las pruebas bajan 5 mm.'),
                N'{"script":"061","cambios":{"fecha.base_mm":{"antes":35.5,"despues":40.5},"pruebas.arriba_mm":{"antes":204.5,"despues":209.5}}}',
                N'script_061'),
               (NULL, @idReporte, 'psi_constancia_licencia', 'ACTIVAR', @idOrigen, @idNueva,
                CONCAT(N'Version ', @numeroNueva, N' activa en lugar de la ', @numeroOrigen, N'.'), NULL, N'script_061');

        EXEC sys.sp_set_session_context @key = N'ambito', @value = @ambitoOriginal;
    END

    -- POSTCHECK (dentro de la transaccion: si algo no cuadra, se revierte todo)
    -- a) la activa es la del 061: global, publicada, a partir de la de origen y con huella valida
    SET @idNueva = NULL;
    SELECT @idNueva = r.id_version_activa
    FROM dbo.rep_reportes r
    WHERE r.id_reporte = @idReporte AND r.id_tenant IS NULL AND r.activo = 1;

    IF NOT EXISTS (SELECT 1 FROM dbo.rep_reporte_versiones v
                   WHERE v.id_version = @idNueva AND v.id_reporte = @idReporte AND v.id_tenant IS NULL AND v.estado = 'publicada'
                     AND v.creado_por = N'script_061' AND v.id_version_origen = @idOrigen AND v.fecha_publicacion IS NOT NULL
                     AND v.hash_sha256 = CONVERT(CHAR(64), HASHBYTES('SHA2_256', v.contenido_plantilla + N'|' + ISNULL(v.configuracion_json, N'')), 2)
                     AND ISJSON(v.configuracion_json) = 1)
        THROW 50061, N'POSTCHECK: la version activa no es la publicada por el 061 a partir de la de origen. Se revierte.', 1;

    -- b) la plantilla es identica a la de origen, que sigue publicada (para poder volver a ella)
    IF NOT EXISTS (SELECT 1 FROM dbo.rep_reporte_versiones n
                   JOIN dbo.rep_reporte_versiones o ON o.id_version = n.id_version_origen
                   WHERE n.id_version = @idNueva AND o.estado = 'publicada'
                     AND HASHBYTES('SHA2_256', n.contenido_plantilla) = HASHBYTES('SHA2_256', o.contenido_plantilla))
        THROW 50061, N'POSTCHECK: la plantilla nueva no es igual a la de origen, o la de origen ya no esta publicada. Se revierte.', 1;

    -- c) las dos medidas tienen el valor nuevo (y la de origen, el de partida) y nada mas cambio en el JSON
    SELECT @numeroNueva = numero_version, @cfgNueva = configuracion_json FROM dbo.rep_reporte_versiones WHERE id_version = @idNueva;
    SELECT @numeroOrigen = numero_version, @cfgOrigen = configuracion_json FROM dbo.rep_reporte_versiones WHERE id_version = @idOrigen;

    IF ISNULL(TRY_CAST(JSON_VALUE(@cfgNueva, '$.fecha.base_mm') AS DECIMAL(9,2)), -1) <> 40.5
       OR ISNULL(TRY_CAST(JSON_VALUE(@cfgNueva, '$.pruebas.arriba_mm') AS DECIMAL(9,2)), -1) <> 209.5
       OR ISNULL(TRY_CAST(JSON_VALUE(@cfgOrigen, '$.fecha.base_mm') AS DECIMAL(9,2)), -1) <> 35.5
       OR ISNULL(TRY_CAST(JSON_VALUE(@cfgOrigen, '$.pruebas.arriba_mm') AS DECIMAL(9,2)), -1) <> 204.5
        THROW 50061, N'POSTCHECK: la version nueva no tiene fecha.base_mm = 40.5 y pruebas.arriba_mm = 209.5 (o la de origen no tiene 35.5 y 204.5). Se revierte.', 1;

    -- Se devuelven las dos medidas a las de origen y se compara el JSON entero, byte a byte
    IF JSON_MODIFY(JSON_MODIFY(@cfgNueva, '$.fecha.base_mm', 35.5), '$.pruebas.arriba_mm', 204.5) COLLATE Latin1_General_100_BIN2
       <> @cfgOrigen COLLATE Latin1_General_100_BIN2
        THROW 50061, N'POSTCHECK: la configuracion nueva cambia algo mas que las dos medidas previstas. Se revierte.', 1;

    -- d) la bitacora tiene sus 2 filas
    SELECT @malas = 2 - COUNT(DISTINCT b.accion)
    FROM dbo.rep_reporte_bitacora b
    WHERE b.id_reporte = @idReporte AND b.id_tenant IS NULL AND b.id_version_nueva = @idNueva AND b.usuario = N'script_061'
      AND b.accion IN ('PUBLICAR', 'ACTIVAR');
    IF @malas <> 0 THROW 50061, N'POSTCHECK: faltan las filas PUBLICAR y ACTIVAR de la bitacora. Se revierte.', 1;

    COMMIT TRANSACTION;

    IF @yaAplicado = 1
        PRINT N'Nada que hacer: la version del 061 ya es la activa de psi_constancia_licencia.';
    ELSE
        PRINT CONCAT(N'CAMBIO 061 aplicado: psi_constancia_licencia version ', @numeroNueva, N' publicada y activa (fecha.base_mm 40.5, ',
                     N'pruebas.arriba_mm 209.5); la version ', @numeroOrigen, N' sigue publicada.');
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    EXEC sys.sp_set_session_context @key = N'ambito', @value = @ambitoOriginal;
    THROW;
END CATCH;
GO

IF OBJECT_ID(N'tempdb..#precheck_061') IS NOT NULL DROP TABLE #precheck_061;
GO

-- Resultado: las versiones del reporte global, cual es la activa y sus dos medidas
SELECT v.numero_version, v.estado, CASE WHEN r.id_version_activa = v.id_version THEN 'si' ELSE '' END AS activa,
       JSON_VALUE(v.configuracion_json, '$.fecha.base_mm') AS fecha_base_mm,
       JSON_VALUE(v.configuracion_json, '$.pruebas.arriba_mm') AS pruebas_arriba_mm,
       v.creado_por, v.fecha_publicacion, v.hash_sha256
FROM dbo.rep_reportes r
JOIN dbo.rep_reporte_versiones v ON v.id_reporte = r.id_reporte
WHERE r.id_tenant IS NULL AND r.codigo = 'psi_constancia_licencia'
ORDER BY v.numero_version;
GO

-- ------------------------------------------------------------
-- ROLLBACK (reversa; NO ejecutar sin aprobacion /alerta-bd)
--   Vuelve a activar la version de origen (la 2) y archiva la del 061 (una version publicada no se borra: RP5). Deja 2 filas en la
--   bitacora (REVERTIR y ARCHIVAR). Las ejecuciones que usaron la version del 061 se conservan. Se detiene si la activa no es la
--   del 061 o si la de origen ya no esta publicada. Despues del ROLLBACK el 061 se puede volver a aplicar: crea otra version.
-- ------------------------------------------------------------
/*
SET XACT_ABORT ON;
DECLARE @ambitoOriginal SQL_VARIANT = SESSION_CONTEXT(N'ambito');
DECLARE @idReporte INT, @idNueva INT, @idOrigen INT, @numeroNueva INT, @numeroOrigen INT;

BEGIN TRY
    BEGIN TRANSACTION;

    SELECT @idReporte = r.id_reporte, @idNueva = v.id_version, @idOrigen = v.id_version_origen, @numeroNueva = v.numero_version
    FROM dbo.rep_reportes r WITH (UPDLOCK, HOLDLOCK)
    JOIN dbo.rep_reporte_versiones v ON v.id_version = r.id_version_activa
    WHERE r.id_tenant IS NULL AND r.codigo = 'psi_constancia_licencia' AND v.creado_por = N'script_061';

    IF @idNueva IS NULL
        THROW 50061, N'ROLLBACK 061 detenido: la version activa no es la del 061 (ya se revirtio o se cambio a mano). No se cambio nada.', 1;

    SELECT @numeroOrigen = numero_version FROM dbo.rep_reporte_versiones WHERE id_version = @idOrigen AND estado = 'publicada';
    IF @numeroOrigen IS NULL
        THROW 50061, N'ROLLBACK 061 detenido: la version de origen ya no esta publicada. No se cambio nada.', 1;

    EXEC sys.sp_set_session_context @key = N'ambito', @value = N'plataforma';

    UPDATE dbo.rep_reportes SET id_version_activa = @idOrigen WHERE id_reporte = @idReporte;
    UPDATE dbo.rep_reporte_versiones SET estado = 'archivada' WHERE id_version = @idNueva;

    INSERT INTO dbo.rep_reporte_bitacora (id_tenant, id_reporte, codigo_reporte, accion, id_version_anterior, id_version_nueva,
                                          observaciones, detalle_json, usuario)
    VALUES (NULL, @idReporte, 'psi_constancia_licencia', 'REVERTIR', @idNueva, @idOrigen,
            CONCAT(N'ROLLBACK 061: vuelve a estar activa la version ', @numeroOrigen, N'.'), NULL, N'script_061_rollback'),
           (NULL, @idReporte, 'psi_constancia_licencia', 'ARCHIVAR', @idNueva, NULL,
            CONCAT(N'ROLLBACK 061: version ', @numeroNueva, N' archivada.'), NULL, N'script_061_rollback');

    EXEC sys.sp_set_session_context @key = N'ambito', @value = @ambitoOriginal;
    COMMIT TRANSACTION;
    PRINT CONCAT(N'ROLLBACK 061 aplicado: la version ', @numeroOrigen, N' vuelve a ser la activa y la ', @numeroNueva, N' queda archivada.');
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    EXEC sys.sp_set_session_context @key = N'ambito', @value = @ambitoOriginal;
    THROW;
END CATCH;
*/
