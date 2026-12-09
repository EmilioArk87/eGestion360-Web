-- ============================================================
-- Script   : 052_constancia_licencia_v2.sql
-- Proposito: Publica y activa la version 2 del reporte GLOBAL psi_constancia_licencia (motor de reportes, ADR-031). Es igual a la
--            version activa (la 1, sembrada por el script 047) salvo dos medidas de configuracion_json, a pedido de Emilio el
--            2026-12-09:
--              * fecha.base_mm      35 -> 40   (la fecha baja 5 mm)
--              * pruebas.arriba_mm 204 -> 209  (el renglon de las pruebas aplicadas baja 5 mm; su etiqueta de la hoja de prueba, igual)
--            La plantilla (contenido_plantilla) se copia tal cual de la version activa y el resto del JSON no cambia (JSON_MODIFY de
--            esas dos rutas). La version 1 queda publicada, sin archivar, para poder volver a ella con el ROLLBACK.
--            Deja 2 filas en dbo.rep_reporte_bitacora (PUBLICAR y ACTIVAR).
--            Efecto: la siguiente impresion de la constancia de licencia de conducir sale con la version 2 en todas las empresas que
--            usan la version global. El motor busca la version activa en cada impresion y compila cada version una sola vez (cache
--            por id_version): no hace falta publicar codigo. Las impresiones ya registradas conservan su version (psi.impresiones,
--            dbo.rep_ejecuciones).
--            La hoja en Razor (Pages/Psicologia/Constancias/Imprimir.cshtml), que solo se usa si el motor no tiene version activa,
--            ya lleva las mismas medidas (commit a2055ca).
--            Solo AGREGA filas (1 version y 2 de bitacora) y cambia dbo.rep_reportes.id_version_activa de ese reporte. No toca
--            estructura, politica RLS ni ninguna otra fila.
-- Autor    : eGestion360-Web
-- Fecha    : 2026-12-09
-- BD       : eBD_SPD
-- Requiere : 047 aplicado (tablas rep_, disparadores y la semilla psi_constancia_licencia v1 publicada y activa).
-- Rollback : ver la seccion ROLLBACK al final: vuelve a activar la version de origen (la 1) y archiva la del 052. Las ejecuciones que
--            ya usaron la version del 052 se conservan (son inmutables).
-- ============================================================
-- Que hace:
--   1. PRECHECK (no cambia nada). Aborta, nombrando el problema, si:
--        a) faltan las tablas del 047 o el reporte global psi_constancia_licencia, o el reporte esta desactivado;
--        b) la version activa no esta publicada o no tiene fecha.base_mm = 35 y pruebas.arriba_mm = 204 (alguien la cambio: revisar);
--        c) la version del 052 ya existe pero no es la activa (se revirtio o se cambio a mano: decidirlo antes de repetir).
--      Si la version del 052 ya es la activa, no hay nada que hacer.
--   2. CAMBIO (una sola transaccion): inserta la version nueva como publicada (id_version_origen = la activa), la deja activa y
--      escribe la bitacora.
--   3. POSTCHECK dentro de la misma transaccion: la activa es la del 052, publicada, global y con huella valida; su plantilla es
--      identica a la de origen, que sigue publicada; las dos medidas tienen el valor nuevo y las demas (27) el de origen; y la
--      bitacora tiene sus 2 filas. Si algo no cuadra, se revierte todo.
--
-- Seguridad de ejecucion:
--   * Ejecutar TODO el archivo en una sola sesion (el PRECHECK deja una marca temporal que el bloque siguiente exige).
--   * Idempotente: si la version del 052 ya es la activa, no hace nada y lo dice.
--   * Las filas globales se escriben con SESSION_CONTEXT ambito = 'plataforma' (lo exige seg.fn_mixta_escritura con la politica
--     encendida); el valor anterior se restituye al terminar, tambien si falla.
--   * Con la RLS, este script solo ve el reporte global. Un tenant con version propia de este reporte (Fase 2, aun no construida)
--     seguiria con la suya.
--   * No usa OPENJSON (exige nivel de compatibilidad 130): compara las medidas una por una con JSON_VALUE.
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
IF OBJECT_ID(N'tempdb..#precheck_052') IS NOT NULL DROP TABLE #precheck_052;

DECLARE @errores NVARCHAR(MAX) = N'';
DECLARE @idReporte INT, @activo BIT, @idActiva INT, @numeroActiva INT, @estadoActiva VARCHAR(15);
DECLARE @baseActiva NVARCHAR(4000), @arribaActiva NVARCHAR(4000);
DECLARE @id052 INT, @numero052 INT, @estado052 VARCHAR(15), @origen052 INT;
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

        SELECT @numeroActiva = v.numero_version, @estadoActiva = v.estado,
               @baseActiva = JSON_VALUE(v.configuracion_json, '$.fecha.base_mm'),
               @arribaActiva = JSON_VALUE(v.configuracion_json, '$.pruebas.arriba_mm')
        FROM dbo.rep_reporte_versiones v
        WHERE v.id_version = @idActiva AND v.id_reporte = @idReporte;

        SELECT TOP (1) @id052 = v.id_version, @numero052 = v.numero_version, @estado052 = v.estado, @origen052 = v.id_version_origen
        FROM dbo.rep_reporte_versiones v
        WHERE v.id_reporte = @idReporte AND v.creado_por = N'script_052'
        ORDER BY v.id_version;

        IF @id052 IS NOT NULL AND @id052 = @idActiva
        BEGIN
            SET @yaAplicado = 1;
            SET @idOrigen = @origen052;
        END
        ELSE IF @id052 IS NOT NULL
            SET @errores += CONCAT(N' La version ', @numero052, N' del script 052 ya existe (', @estado052,
                                   N') pero no es la activa: se revirtio o se cambio a mano. Decidirlo antes de repetir.');
        ELSE IF @idActiva IS NULL OR @estadoActiva IS NULL
            SET @errores += N' El reporte global psi_constancia_licencia no tiene una version activa.';
        ELSE
        BEGIN
            SET @idOrigen = @idActiva;
            IF @estadoActiva <> 'publicada'
                SET @errores += CONCAT(N' La version activa (', @numeroActiva, N') no esta publicada: ', @estadoActiva, N'.');
            IF ISNULL(@baseActiva, N'?') <> N'35' OR ISNULL(@arribaActiva, N'?') <> N'204'
                SET @errores += CONCAT(N' La version activa (', @numeroActiva, N') no tiene las medidas esperadas: fecha.base_mm = ',
                                       ISNULL(@baseActiva, N'(nada)'), N' (se esperaba 35) y pruebas.arriba_mm = ',
                                       ISNULL(@arribaActiva, N'(nada)'), N' (se esperaba 204). Revisar a mano.');
        END
    END
END

IF LEN(@errores) > 0
BEGIN
    SET @mensaje = LEFT(N'PRECHECK 052 no paso, no se cambio nada:' + @errores, 2048);
    THROW 50052, @mensaje, 1;
END

CREATE TABLE #precheck_052 (id_reporte INT NOT NULL, id_origen INT NOT NULL, ya_aplicado BIT NOT NULL);
INSERT INTO #precheck_052 (id_reporte, id_origen, ya_aplicado) VALUES (@idReporte, @idOrigen, @yaAplicado);

IF @yaAplicado = 1
    PRINT CONCAT(N'PRECHECK 052 correcto: la version ', @numero052, N' del 052 ya es la activa (nada que hacer).');
ELSE
    PRINT CONCAT(N'PRECHECK 052 correcto: la version activa es la ', @numeroActiva, N', con fecha.base_mm = 35 y pruebas.arriba_mm = 204.');
GO

-- ------------------------------------------------------------
-- CAMBIO (una transaccion) + POSTCHECK
-- ------------------------------------------------------------
IF OBJECT_ID(N'tempdb..#precheck_052') IS NULL
    THROW 50052, N'Falta la marca del PRECHECK: ejecute todo el archivo en una sola sesion. Abortar.', 1;

DECLARE @idReporte INT = (SELECT id_reporte FROM #precheck_052);
DECLARE @idOrigen INT = (SELECT id_origen FROM #precheck_052);
DECLARE @yaAplicado BIT = (SELECT ya_aplicado FROM #precheck_052);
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
            THROW 50052, N'La version activa de psi_constancia_licencia cambio desde el PRECHECK. No se cambio nada.', 1;

        SELECT @numeroOrigen = numero_version, @cfgOrigen = configuracion_json
        FROM dbo.rep_reporte_versiones
        WHERE id_version = @idOrigen;

        SET @cfgNueva = JSON_MODIFY(JSON_MODIFY(@cfgOrigen, '$.fecha.base_mm', 40), '$.pruebas.arriba_mm', 209);
        SET @numeroNueva = (SELECT MAX(numero_version) + 1 FROM dbo.rep_reporte_versiones WHERE id_reporte = @idReporte);

        -- Las filas globales solo se escriben con ambito = plataforma (seg.fn_mixta_escritura)
        EXEC sys.sp_set_session_context @key = N'ambito', @value = N'plataforma';

        INSERT INTO dbo.rep_reporte_versiones (id_reporte, id_tenant, numero_version, estado, contenido_plantilla, configuracion_json,
                                               motivo_cambio, id_version_origen, creado_por, fecha_publicacion)
        SELECT v.id_reporte, NULL, @numeroNueva, 'publicada', v.contenido_plantilla, @cfgNueva,
               N'Bajar 5 mm la fecha (fecha.base_mm 35 -> 40) y las pruebas (pruebas.arriba_mm 204 -> 209), a pedido de Emilio el 2026-12-09.',
               v.id_version, N'script_052', SYSUTCDATETIME()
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
                N'{"script":"052","cambios":{"fecha.base_mm":{"antes":35,"despues":40},"pruebas.arriba_mm":{"antes":204,"despues":209}}}',
                N'script_052'),
               (NULL, @idReporte, 'psi_constancia_licencia', 'ACTIVAR', @idOrigen, @idNueva,
                CONCAT(N'Version ', @numeroNueva, N' activa en lugar de la ', @numeroOrigen, N'.'), NULL, N'script_052');

        EXEC sys.sp_set_session_context @key = N'ambito', @value = @ambitoOriginal;
    END

    -- POSTCHECK (dentro de la transaccion: si algo no cuadra, se revierte todo)
    -- a) la activa es la del 052: global, publicada, a partir de la de origen y con huella valida
    SET @idNueva = NULL;
    SELECT @idNueva = r.id_version_activa
    FROM dbo.rep_reportes r
    WHERE r.id_reporte = @idReporte AND r.id_tenant IS NULL AND r.activo = 1;

    IF NOT EXISTS (SELECT 1 FROM dbo.rep_reporte_versiones v
                   WHERE v.id_version = @idNueva AND v.id_reporte = @idReporte AND v.id_tenant IS NULL AND v.estado = 'publicada'
                     AND v.creado_por = N'script_052' AND v.id_version_origen = @idOrigen
                     AND v.hash_sha256 = CONVERT(CHAR(64), HASHBYTES('SHA2_256', v.contenido_plantilla + N'|' + ISNULL(v.configuracion_json, N'')), 2)
                     AND ISJSON(v.configuracion_json) = 1)
        THROW 50052, N'POSTCHECK: la version activa no es la publicada por el 052 a partir de la de origen. Se revierte.', 1;

    -- b) la plantilla es identica a la de origen, que sigue publicada (para poder volver a ella)
    IF NOT EXISTS (SELECT 1 FROM dbo.rep_reporte_versiones n
                   JOIN dbo.rep_reporte_versiones o ON o.id_version = n.id_version_origen
                   WHERE n.id_version = @idNueva AND o.estado = 'publicada'
                     AND HASHBYTES('SHA2_256', n.contenido_plantilla) = HASHBYTES('SHA2_256', o.contenido_plantilla))
        THROW 50052, N'POSTCHECK: la plantilla nueva no es igual a la de origen, o la de origen ya no esta publicada. Se revierte.', 1;

    -- c) las dos medidas tienen el valor nuevo y las otras 27 el de origen
    SELECT @cfgNueva = configuracion_json FROM dbo.rep_reporte_versiones WHERE id_version = @idNueva;
    SELECT @cfgOrigen = configuracion_json FROM dbo.rep_reporte_versiones WHERE id_version = @idOrigen;

    IF ISNULL(JSON_VALUE(@cfgNueva, '$.fecha.base_mm'), N'?') <> N'40' OR ISNULL(JSON_VALUE(@cfgNueva, '$.pruebas.arriba_mm'), N'?') <> N'209'
       OR ISNULL(JSON_VALUE(@cfgOrigen, '$.fecha.base_mm'), N'?') <> N'35' OR ISNULL(JSON_VALUE(@cfgOrigen, '$.pruebas.arriba_mm'), N'?') <> N'204'
        THROW 50052, N'POSTCHECK: la version nueva no tiene fecha.base_mm = 40 y pruebas.arriba_mm = 209 (o la de origen no tiene 35 y 204). Se revierte.', 1;

    SELECT @malas = COUNT(*)
    FROM (VALUES
        (JSON_VALUE(@cfgNueva, '$.tamano_papel'),                  JSON_VALUE(@cfgOrigen, '$.tamano_papel')),
        (JSON_VALUE(@cfgNueva, '$.pide_resultado'),                JSON_VALUE(@cfgOrigen, '$.pide_resultado')),
        (JSON_VALUE(@cfgNueva, '$.hoja.ancho_mm'),                 JSON_VALUE(@cfgOrigen, '$.hoja.ancho_mm')),
        (JSON_VALUE(@cfgNueva, '$.hoja.alto_mm'),                  JSON_VALUE(@cfgOrigen, '$.hoja.alto_mm')),
        (JSON_VALUE(@cfgNueva, '$.hoja.fuente'),                   JSON_VALUE(@cfgOrigen, '$.hoja.fuente')),
        (JSON_VALUE(@cfgNueva, '$.fecha.dia_desde_mm'),            JSON_VALUE(@cfgOrigen, '$.fecha.dia_desde_mm')),
        (JSON_VALUE(@cfgNueva, '$.fecha.dia_hasta_mm'),            JSON_VALUE(@cfgOrigen, '$.fecha.dia_hasta_mm')),
        (JSON_VALUE(@cfgNueva, '$.fecha.mes_desde_mm'),            JSON_VALUE(@cfgOrigen, '$.fecha.mes_desde_mm')),
        (JSON_VALUE(@cfgNueva, '$.fecha.mes_hasta_mm'),            JSON_VALUE(@cfgOrigen, '$.fecha.mes_hasta_mm')),
        (JSON_VALUE(@cfgNueva, '$.fecha.anio_desde_mm'),           JSON_VALUE(@cfgOrigen, '$.fecha.anio_desde_mm')),
        (JSON_VALUE(@cfgNueva, '$.fecha.anio_hasta_mm'),           JSON_VALUE(@cfgOrigen, '$.fecha.anio_hasta_mm')),
        (JSON_VALUE(@cfgNueva, '$.fecha.tamano_pt'),               JSON_VALUE(@cfgOrigen, '$.fecha.tamano_pt')),
        (JSON_VALUE(@cfgNueva, '$.fecha.tamano_guia_pt'),          JSON_VALUE(@cfgOrigen, '$.fecha.tamano_guia_pt')),
        (JSON_VALUE(@cfgNueva, '$.cuerpo.arriba_mm'),              JSON_VALUE(@cfgOrigen, '$.cuerpo.arriba_mm')),
        (JSON_VALUE(@cfgNueva, '$.cuerpo.izquierda_mm'),           JSON_VALUE(@cfgOrigen, '$.cuerpo.izquierda_mm')),
        (JSON_VALUE(@cfgNueva, '$.cuerpo.ancho_mm'),               JSON_VALUE(@cfgOrigen, '$.cuerpo.ancho_mm')),
        (JSON_VALUE(@cfgNueva, '$.cuerpo.renglon_mm'),             JSON_VALUE(@cfgOrigen, '$.cuerpo.renglon_mm')),
        (JSON_VALUE(@cfgNueva, '$.cuerpo.tamano_pt'),              JSON_VALUE(@cfgOrigen, '$.cuerpo.tamano_pt')),
        (JSON_VALUE(@cfgNueva, '$.cuerpo.tamano_minimo_junto_pt'), JSON_VALUE(@cfgOrigen, '$.cuerpo.tamano_minimo_junto_pt')),
        (JSON_VALUE(@cfgNueva, '$.pruebas.izquierda_mm'),          JSON_VALUE(@cfgOrigen, '$.pruebas.izquierda_mm')),
        (JSON_VALUE(@cfgNueva, '$.pruebas.ancho_mm'),              JSON_VALUE(@cfgOrigen, '$.pruebas.ancho_mm')),
        (JSON_VALUE(@cfgNueva, '$.pruebas.sangria_mm'),            JSON_VALUE(@cfgOrigen, '$.pruebas.sangria_mm')),
        (JSON_VALUE(@cfgNueva, '$.pruebas.renglon_mm'),            JSON_VALUE(@cfgOrigen, '$.pruebas.renglon_mm')),
        (JSON_VALUE(@cfgNueva, '$.pruebas.tamano_pt'),             JSON_VALUE(@cfgOrigen, '$.pruebas.tamano_pt')),
        (JSON_VALUE(@cfgNueva, '$.textos.conclusion_apto'),        JSON_VALUE(@cfgOrigen, '$.textos.conclusion_apto')),
        (JSON_VALUE(@cfgNueva, '$.textos.conclusion_no_apto'),     JSON_VALUE(@cfgOrigen, '$.textos.conclusion_no_apto')),
        (JSON_VALUE(@cfgNueva, '$.textos.dni_vacio'),              JSON_VALUE(@cfgOrigen, '$.textos.dni_vacio'))
    ) c (nuevo, origen)
    WHERE ISNULL(c.nuevo, N'(nulo)') COLLATE Latin1_General_100_BIN2 <> ISNULL(c.origen, N'(nulo)') COLLATE Latin1_General_100_BIN2;
    IF @malas > 0 THROW 50052, N'POSTCHECK: alguna medida o texto distinto de las dos previstas cambio respecto de la version de origen. Se revierte.', 1;

    -- d) la bitacora tiene sus 2 filas
    SELECT @malas = 2 - COUNT(DISTINCT b.accion)
    FROM dbo.rep_reporte_bitacora b
    WHERE b.id_reporte = @idReporte AND b.id_tenant IS NULL AND b.id_version_nueva = @idNueva AND b.usuario = N'script_052'
      AND b.accion IN ('PUBLICAR', 'ACTIVAR');
    IF @malas <> 0 THROW 50052, N'POSTCHECK: faltan las filas PUBLICAR y ACTIVAR de la bitacora. Se revierte.', 1;

    COMMIT TRANSACTION;

    IF @yaAplicado = 1
        PRINT N'Nada que hacer: la version del 052 ya es la activa de psi_constancia_licencia.';
    ELSE
        PRINT CONCAT(N'CAMBIO 052 aplicado: psi_constancia_licencia version ', @numeroNueva, N' publicada y activa (fecha.base_mm 40, ',
                     N'pruebas.arriba_mm 209); la version ', @numeroOrigen, N' sigue publicada.');
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    EXEC sys.sp_set_session_context @key = N'ambito', @value = @ambitoOriginal;
    THROW;
END CATCH;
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
--   Vuelve a activar la version de origen y archiva la del 052 (una version publicada no se borra: RP5). Deja 2 filas en la
--   bitacora (REVERTIR y ARCHIVAR). Las ejecuciones que usaron la version del 052 se conservan. Se detiene si la activa no es la
--   del 052 o si la de origen ya no esta publicada. Despues del ROLLBACK, el PRECHECK del 052 no deja repetirlo sin revisar.
-- ------------------------------------------------------------
/*
DECLARE @ambitoOriginal SQL_VARIANT = SESSION_CONTEXT(N'ambito');
DECLARE @idReporte INT, @idNueva INT, @idOrigen INT, @numeroNueva INT, @numeroOrigen INT;

BEGIN TRY
    BEGIN TRANSACTION;

    SELECT @idReporte = r.id_reporte, @idNueva = v.id_version, @idOrigen = v.id_version_origen, @numeroNueva = v.numero_version
    FROM dbo.rep_reportes r WITH (UPDLOCK, HOLDLOCK)
    JOIN dbo.rep_reporte_versiones v ON v.id_version = r.id_version_activa
    WHERE r.id_tenant IS NULL AND r.codigo = 'psi_constancia_licencia' AND v.creado_por = N'script_052';

    IF @idNueva IS NULL
        THROW 50052, N'ROLLBACK 052 detenido: la version activa no es la del 052 (ya se revirtio o se cambio a mano). No se cambio nada.', 1;

    SELECT @numeroOrigen = numero_version FROM dbo.rep_reporte_versiones WHERE id_version = @idOrigen AND estado = 'publicada';
    IF @numeroOrigen IS NULL
        THROW 50052, N'ROLLBACK 052 detenido: la version de origen ya no esta publicada. No se cambio nada.', 1;

    EXEC sys.sp_set_session_context @key = N'ambito', @value = N'plataforma';

    UPDATE dbo.rep_reportes SET id_version_activa = @idOrigen WHERE id_reporte = @idReporte;
    UPDATE dbo.rep_reporte_versiones SET estado = 'archivada' WHERE id_version = @idNueva;

    INSERT INTO dbo.rep_reporte_bitacora (id_tenant, id_reporte, codigo_reporte, accion, id_version_anterior, id_version_nueva,
                                          observaciones, detalle_json, usuario)
    VALUES (NULL, @idReporte, 'psi_constancia_licencia', 'REVERTIR', @idNueva, @idOrigen,
            CONCAT(N'ROLLBACK 052: vuelve a estar activa la version ', @numeroOrigen, N'.'), NULL, N'script_052_rollback'),
           (NULL, @idReporte, 'psi_constancia_licencia', 'ARCHIVAR', @idNueva, NULL,
            CONCAT(N'ROLLBACK 052: version ', @numeroNueva, N' archivada.'), NULL, N'script_052_rollback');

    EXEC sys.sp_set_session_context @key = N'ambito', @value = @ambitoOriginal;
    COMMIT TRANSACTION;
    PRINT CONCAT(N'ROLLBACK 052 aplicado: la version ', @numeroOrigen, N' vuelve a ser la activa y la ', @numeroNueva, N' queda archivada.');
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    EXEC sys.sp_set_session_context @key = N'ambito', @value = @ambitoOriginal;
    THROW;
END CATCH;
*/
