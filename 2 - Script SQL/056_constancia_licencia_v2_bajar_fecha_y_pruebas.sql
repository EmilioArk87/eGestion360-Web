-- ============================================================
-- Script   : 056_constancia_licencia_v2_bajar_fecha_y_pruebas.sql
-- Proposito: Version 2 del reporte GLOBAL psi_constancia_licencia (constancia de examen psicologico para licencia de conducir) en el
--            motor de reportes (047, ADR-031), a pedido de Emilio el 2026-12-07:
--              * la fecha ("__ de ________ del 20__") baja 0.5 mm: fecha.base_mm     35  -> 35.5
--              * el renglon de las pruebas psicologicas baja 0.5 mm: pruebas.arriba_mm 204 -> 204.5
--            La plantilla (contenido_plantilla) se copia tal cual de la version activa; solo cambia configuracion_json.
--            La version 2 nace PUBLICADA y queda ACTIVA; la version 1 sigue publicada (inmutable) para poder volver a ella.
--            No hay pantalla de gestion de reportes todavia (Fase 2 del plan del motor): por eso va por script.
--            Pages/Psicologia/Constancias/Imprimir.cshtml (la hoja de respaldo si el motor falla) lleva las mismas medidas.
-- Autor    : eGestion360-Web
-- Fecha    : 2026-12-07
-- BD       : eBD_SPD
-- Requiere : 047 aplicado (tablas rep_, disparadores y la semilla psi_constancia_licencia v1 activa).
-- Rollback : ver la seccion ROLLBACK al final (vuelve a activar la version 1; la 2 queda publicada sin usar).
-- ============================================================
-- Que hace:
--   1. PRECHECK (no cambia nada). Aborta, nombrando el problema, si:
--        a) no existe el reporte global psi_constancia_licencia o no tiene version activa publicada;
--        b) hay un borrador abierto del reporte;
--        c) la version activa no tiene las medidas de partida (35 y 204) ni las de destino (35.5 y 204.5): alguien la cambio y hay
--           que revisarlo antes.
--      Si la version activa ya tiene 35.5 y 204.5, no hace nada y lo dice (idempotente).
--   2. CAMBIO (una transaccion): inserta la version siguiente PUBLICADA (copia de la plantilla, configuracion con JSON_MODIFY,
--      id_version_origen = la activa), la deja como activa y escribe PUBLICAR y ACTIVAR en la bitacora.
--   3. POSTCHECK dentro de la misma transaccion: la activa es la nueva, publicada, con 35.5 y 204.5, misma plantilla que la anterior
--      y el resto de la configuracion identico. Si algo no cuadra, se revierte todo.
--
-- Seguridad de ejecucion:
--   * Ejecutar TODO el archivo en una sola sesion (el PRECHECK deja una marca temporal que el bloque siguiente exige).
--   * Las filas globales se escriben con SESSION_CONTEXT ambito = 'plataforma' (lo exige seg.fn_mixta_escritura); el valor anterior
--     se restituye al terminar, tambien si falla.
--   * El motor guarda en cache cada version por su id: la nueva se usa en la siguiente impresion, sin reiniciar el sitio.
--   * Antes de ejecutar contra eBD_SPD se requiere aprobacion (/alerta-bd).
-- ============================================================

SET NOCOUNT ON;
SET XACT_ABORT ON;
GO

-- ------------------------------------------------------------
-- PRECHECK (solo lectura)
-- ------------------------------------------------------------
IF OBJECT_ID(N'tempdb..#precheck_056') IS NOT NULL DROP TABLE #precheck_056;

DECLARE @idReporte INT, @idActiva INT, @estado VARCHAR(15), @cfg NVARCHAR(MAX);
DECLARE @fecha DECIMAL(9,2), @pruebas DECIMAL(9,2);

SELECT @idReporte = r.id_reporte, @idActiva = r.id_version_activa
FROM dbo.rep_reportes r
WHERE r.id_tenant IS NULL AND r.codigo = 'psi_constancia_licencia';

IF @idReporte IS NULL
    THROW 50056, N'PRECHECK 056: no existe el reporte global psi_constancia_licencia (falta el 047). Abortar.', 1;
IF @idActiva IS NULL
    THROW 50056, N'PRECHECK 056: el reporte psi_constancia_licencia no tiene version activa. Abortar.', 1;

SELECT @estado = v.estado, @cfg = v.configuracion_json
FROM dbo.rep_reporte_versiones v
WHERE v.id_version = @idActiva AND v.id_reporte = @idReporte;

IF ISNULL(@estado, '') <> 'publicada'
    THROW 50056, N'PRECHECK 056: la version activa no esta publicada. Abortar.', 1;
IF EXISTS (SELECT 1 FROM dbo.rep_reporte_versiones WHERE id_reporte = @idReporte AND estado = 'borrador')
    THROW 50056, N'PRECHECK 056: el reporte tiene un borrador abierto; resolverlo antes. Abortar.', 1;

SET @fecha   = TRY_CAST(JSON_VALUE(@cfg, '$.fecha.base_mm') AS DECIMAL(9,2));
SET @pruebas = TRY_CAST(JSON_VALUE(@cfg, '$.pruebas.arriba_mm') AS DECIMAL(9,2));

IF NOT ((@fecha = 35 AND @pruebas = 204) OR (@fecha = 35.5 AND @pruebas = 204.5))
    THROW 50056, N'PRECHECK 056: la version activa no tiene las medidas esperadas (35/204 o 35.5/204.5); alguien la cambio. Revisar antes de seguir.', 1;

CREATE TABLE #precheck_056 (ya_aplicado BIT NOT NULL);
INSERT INTO #precheck_056 (ya_aplicado) VALUES (CASE WHEN @fecha = 35.5 AND @pruebas = 204.5 THEN 1 ELSE 0 END);

PRINT N'PRECHECK 056 OK: version activa id ' + CAST(@idActiva AS NVARCHAR(10)) + N', fecha ' + CAST(@fecha AS NVARCHAR(10))
    + N' mm, pruebas ' + CAST(@pruebas AS NVARCHAR(10)) + N' mm.';
GO

-- ------------------------------------------------------------
-- CAMBIO (una transaccion) + POSTCHECK
-- ------------------------------------------------------------
IF OBJECT_ID(N'tempdb..#precheck_056') IS NULL
    THROW 50056, N'Falta la marca del PRECHECK: ejecute todo el archivo en una sola sesion. Abortar.', 1;

IF EXISTS (SELECT 1 FROM #precheck_056 WHERE ya_aplicado = 1)
BEGIN
    PRINT N'056: la version activa ya tiene 35.5 y 204.5 mm. No se hace nada.';
    RETURN;
END

DECLARE @ambitoOriginal SQL_VARIANT = SESSION_CONTEXT(N'ambito');
DECLARE @idReporte INT, @idAnterior INT, @idNueva INT, @numero INT;
DECLARE @plantilla NVARCHAR(MAX), @cfgAnterior NVARCHAR(MAX), @cfgNueva NVARCHAR(MAX);

BEGIN TRY
    BEGIN TRANSACTION;

    EXEC sys.sp_set_session_context @key = N'ambito', @value = N'plataforma';

    SELECT @idReporte = r.id_reporte, @idAnterior = r.id_version_activa
    FROM dbo.rep_reportes r WITH (UPDLOCK, HOLDLOCK)
    WHERE r.id_tenant IS NULL AND r.codigo = 'psi_constancia_licencia';

    SELECT @plantilla = v.contenido_plantilla, @cfgAnterior = v.configuracion_json
    FROM dbo.rep_reporte_versiones v
    WHERE v.id_version = @idAnterior;

    SELECT @numero = MAX(numero_version) + 1 FROM dbo.rep_reporte_versiones WITH (UPDLOCK, HOLDLOCK) WHERE id_reporte = @idReporte;

    SET @cfgNueva = JSON_MODIFY(JSON_MODIFY(@cfgAnterior, '$.fecha.base_mm', 35.5), '$.pruebas.arriba_mm', 204.5);

    INSERT INTO dbo.rep_reporte_versiones (id_reporte, id_tenant, numero_version, estado, contenido_plantilla, configuracion_json,
                                           motivo_cambio, id_version_origen, creado_por, fecha_publicacion)
    VALUES (@idReporte, NULL, @numero, 'publicada', @plantilla, @cfgNueva,
            N'A pedido de Emilio (2026-12-07): fecha y renglon de pruebas psicologicas 0.5 mm mas abajo (fecha.base_mm 35 -> 35.5, pruebas.arriba_mm 204 -> 204.5).',
            @idAnterior, N'script_056', SYSUTCDATETIME());
    SET @idNueva = SCOPE_IDENTITY();

    UPDATE dbo.rep_reportes SET id_version_activa = @idNueva WHERE id_reporte = @idReporte;

    INSERT INTO dbo.rep_reporte_bitacora (id_tenant, id_reporte, codigo_reporte, accion, id_version_anterior, id_version_nueva, observaciones,
                                          detalle_json, usuario)
    VALUES (NULL, @idReporte, 'psi_constancia_licencia', 'PUBLICAR', @idAnterior, @idNueva,
            N'Version ' + CAST(@numero AS NVARCHAR(10)) + N': fecha y pruebas 0.5 mm mas abajo.',
            N'{"fecha.base_mm":{"antes":35,"despues":35.5},"pruebas.arriba_mm":{"antes":204,"despues":204.5}}', N'script_056'),
           (NULL, @idReporte, 'psi_constancia_licencia', 'ACTIVAR', @idAnterior, @idNueva,
            N'Version ' + CAST(@numero AS NVARCHAR(10)) + N' activa.', NULL, N'script_056');

    -- POSTCHECK
    IF NOT EXISTS (SELECT 1 FROM dbo.rep_reportes r JOIN dbo.rep_reporte_versiones v ON v.id_version = r.id_version_activa
                   WHERE r.id_reporte = @idReporte AND v.id_version = @idNueva AND v.estado = 'publicada' AND v.fecha_publicacion IS NOT NULL
                     AND TRY_CAST(JSON_VALUE(v.configuracion_json, '$.fecha.base_mm') AS DECIMAL(9,2)) = 35.5
                     AND TRY_CAST(JSON_VALUE(v.configuracion_json, '$.pruebas.arriba_mm') AS DECIMAL(9,2)) = 204.5
                     AND v.contenido_plantilla = @plantilla)
        THROW 50056, N'POSTCHECK 056: la version activa no es la nueva con 35.5 y 204.5 mm y la misma plantilla. Se revierte.', 1;

    -- El resto de la configuracion queda identico: se devuelven los dos valores a los de antes y se compara el JSON entero.
    IF JSON_MODIFY(JSON_MODIFY(@cfgNueva, '$.fecha.base_mm', 35), '$.pruebas.arriba_mm', 204) <> @cfgAnterior
        THROW 50056, N'POSTCHECK 056: la configuracion nueva cambia algo mas que las dos medidas. Se revierte.', 1;

    IF (SELECT COUNT(*) FROM dbo.rep_reporte_bitacora WHERE id_reporte = @idReporte AND id_version_nueva = @idNueva AND usuario = N'script_056') <> 2
        THROW 50056, N'POSTCHECK 056: faltan las filas de la bitacora. Se revierte.', 1;

    EXEC sys.sp_set_session_context @key = N'ambito', @value = @ambitoOriginal;
    COMMIT TRANSACTION;

    PRINT N'056 APLICADO: version ' + CAST(@numero AS NVARCHAR(10)) + N' (id ' + CAST(@idNueva AS NVARCHAR(10))
        + N') publicada y activa; la anterior (id ' + CAST(@idAnterior AS NVARCHAR(10)) + N') queda publicada sin usar.';
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    EXEC sys.sp_set_session_context @key = N'ambito', @value = @ambitoOriginal;
    THROW;
END CATCH;
GO

IF OBJECT_ID(N'tempdb..#precheck_056') IS NOT NULL DROP TABLE #precheck_056;
GO

/*
-- ============================================================
-- ROLLBACK (reversa; NO ejecutar sin aprobacion /alerta-bd)
-- Vuelve a activar la version de la que salio la del 056 (id_version_origen). La version del 056 queda publicada (las versiones
-- publicadas son inmutables y no se borran); se puede archivar despues si se quiere.
-- ============================================================
SET XACT_ABORT ON;
DECLARE @ambitoOriginal SQL_VARIANT = SESSION_CONTEXT(N'ambito');
DECLARE @idReporte INT, @idActiva INT, @idOrigen INT;
BEGIN TRY
    BEGIN TRANSACTION;
    EXEC sys.sp_set_session_context @key = N'ambito', @value = N'plataforma';

    SELECT @idReporte = r.id_reporte, @idActiva = r.id_version_activa, @idOrigen = v.id_version_origen
    FROM dbo.rep_reportes r JOIN dbo.rep_reporte_versiones v ON v.id_version = r.id_version_activa
    WHERE r.id_tenant IS NULL AND r.codigo = 'psi_constancia_licencia' AND v.creado_por = N'script_056';

    IF @idReporte IS NULL OR @idOrigen IS NULL
        THROW 50056, N'ROLLBACK 056 detenido: la version activa no es la del 056. Revisar antes de seguir.', 1;

    UPDATE dbo.rep_reportes SET id_version_activa = @idOrigen WHERE id_reporte = @idReporte;

    INSERT INTO dbo.rep_reporte_bitacora (id_tenant, id_reporte, codigo_reporte, accion, id_version_anterior, id_version_nueva, observaciones, usuario)
    VALUES (NULL, @idReporte, 'psi_constancia_licencia', 'REVERTIR', @idActiva, @idOrigen, N'Rollback del 056: vuelve la version anterior.', N'script_056_rollback');

    EXEC sys.sp_set_session_context @key = N'ambito', @value = @ambitoOriginal;
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    EXEC sys.sp_set_session_context @key = N'ambito', @value = @ambitoOriginal;
    THROW;
END CATCH;
*/
