-- ============================================================
-- Script   : 059_permisos_catalogos_facturacion.sql
-- Proposito: Entrega E1 del plan de catalogos de Facturacion (decision K7): agrega al catalogo saas.permisos los 10 permisos de
--            los catalogos que la factura usa (impuestos, formas de pago, condiciones de pago y productos) y los reparte en las
--            3 plantillas de rol del modulo catalogos:
--              * catalogos_administrador : los 10.
--              * catalogos_operador      : ver los 4 catalogos y, ademas, crear y editar productos (6).
--              * catalogos_consulta      : ver los 4 catalogos (4).
--            No crea ni cambia tablas (las de estos catalogos existen desde F0_Catalogos_Transversales). Solo AGREGA filas en
--            saas.permisos y saas.roles_plantilla_permisos. No toca ningun rol de empresa (dbo.rol_permisos): el operador de la
--            plataforma y el administrador de empresa reciben los permisos solos; a los demas roles hay que marcarlos.
--            La aplicacion publicada ignora los permisos que no conoce. El codigo de E1 los NECESITA: se aplica ANTES de publicarlo.
-- Autor    : eGestion360-Web
-- Fecha    : 2026-12-08
-- BD       : eBD_SPD
-- Requiere : 041 (saas.permisos y plantillas) y 054 (ordenes 106 y 107).
-- Rollback : ver la seccion ROLLBACK al final (se detiene si un rol de empresa recibio alguno de los permisos).
-- ============================================================
-- Que hace:
--   1. PRECHECK (no cambia nada). Aborta, nombrando el problema, si faltan los scripts previos, si alguno de los permisos existe
--      distinto, si un orden (108 a 117) lo usa otro permiso o si falta alguna de las 3 plantillas.
--   2. CAMBIO (una sola transaccion): inserta solo los permisos y las filas de plantilla que faltan.
--   3. POSTCHECK dentro de la misma transaccion. Si algo no cuadra, se revierte todo.
--
-- Seguridad de ejecucion:
--   * Ejecutar TODO el archivo en una sola sesion (el PRECHECK deja una marca temporal que el bloque siguiente exige).
--   * Idempotente: si todo ya esta aplicado, no hace nada y lo dice.
--   * No depende de la politica de seguridad por filas: las tablas que toca son del plano de control (sin RLS).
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
IF OBJECT_ID(N'tempdb..#precheck_059') IS NOT NULL DROP TABLE #precheck_059;
IF OBJECT_ID(N'tempdb..#catalogo_059') IS NOT NULL DROP TABLE #catalogo_059;
IF OBJECT_ID(N'tempdb..#plantillas_059') IS NOT NULL DROP TABLE #plantillas_059;

-- Los permisos (fuente unica: Services/Permisos/CatalogoDePermisos.cs; una prueba compara los dos).
-- El orden sigue al del script 054 (106 y 107); los ordenes 100 a 105 son del 060. Sin casilla legada: son permisos nuevos.
CREATE TABLE #catalogo_059 (
    orden          INT           NOT NULL PRIMARY KEY,
    modulo         VARCHAR(30)   COLLATE DATABASE_DEFAULT NOT NULL,
    recurso        VARCHAR(40)   COLLATE DATABASE_DEFAULT NOT NULL,
    accion         VARCHAR(30)   COLLATE DATABASE_DEFAULT NOT NULL,
    ambito         VARCHAR(12)   COLLATE DATABASE_DEFAULT NOT NULL,
    accion_legada  VARCHAR(10)   COLLATE DATABASE_DEFAULT NULL,
    descripcion    NVARCHAR(200) COLLATE DATABASE_DEFAULT NOT NULL
);
INSERT INTO #catalogo_059 (orden, modulo, recurso, accion, ambito, accion_legada, descripcion) VALUES
    (108, 'catalogos', 'impuestos', 'ver', 'modulo', NULL, N'Ver los impuestos'),
    (109, 'catalogos', 'impuestos', 'editar', 'modulo', NULL, N'Crear, cambiar y desactivar impuestos'),
    (110, 'catalogos', 'formas_pago', 'ver', 'modulo', NULL, N'Ver las formas de pago'),
    (111, 'catalogos', 'formas_pago', 'editar', 'modulo', NULL, N'Crear, cambiar y desactivar formas de pago'),
    (112, 'catalogos', 'condiciones_pago', 'ver', 'modulo', NULL, N'Ver las condiciones de pago'),
    (113, 'catalogos', 'condiciones_pago', 'editar', 'modulo', NULL, N'Crear, cambiar y desactivar condiciones de pago'),
    (114, 'catalogos', 'productos', 'ver', 'modulo', NULL, N'Ver los productos y servicios'),
    (115, 'catalogos', 'productos', 'crear', 'modulo', NULL, N'Crear productos y servicios'),
    (116, 'catalogos', 'productos', 'editar', 'modulo', NULL, N'Editar y desactivar productos y servicios'),
    (117, 'catalogos', 'productos', 'eliminar', 'modulo', NULL, N'Eliminar productos y servicios');

-- Que permiso lleva cada plantilla del modulo.
CREATE TABLE #plantillas_059 (
    plantilla  VARCHAR(60)  COLLATE DATABASE_DEFAULT NOT NULL,
    codigo     VARCHAR(80)  COLLATE DATABASE_DEFAULT NOT NULL,
    PRIMARY KEY (plantilla, codigo)
);
INSERT INTO #plantillas_059 (plantilla, codigo)
SELECT 'catalogos_administrador', modulo + '.' + recurso + '.' + accion FROM #catalogo_059
UNION ALL
SELECT 'catalogos_operador', modulo + '.' + recurso + '.' + accion FROM #catalogo_059
WHERE accion = 'ver' OR (recurso = 'productos' AND accion IN ('crear', 'editar'))
UNION ALL
SELECT 'catalogos_consulta', modulo + '.' + recurso + '.' + accion FROM #catalogo_059
WHERE accion = 'ver';

DECLARE @errores NVARCHAR(MAX) = N'';

IF OBJECT_ID(N'saas.permisos', N'U') IS NULL SET @errores += N' Falta la tabla saas.permisos (script 041).';
IF OBJECT_ID(N'saas.roles_plantilla', N'U') IS NULL SET @errores += N' Falta la tabla saas.roles_plantilla (script 041).';
IF OBJECT_ID(N'saas.roles_plantilla_permisos', N'U') IS NULL SET @errores += N' Falta la tabla saas.roles_plantilla_permisos (script 041).';

IF LEN(@errores) = 0
BEGIN
    IF NOT EXISTS (SELECT 1 FROM saas.permisos WHERE codigo = 'facturacion.fiscal.editar' AND orden = 107)
        SET @errores += N' Falta el permiso facturacion.fiscal.editar con orden 107 (script 054).';

    SELECT @errores += N' El permiso ' + p.codigo + N' existe con otro modulo, ambito, casilla legada u orden.'
    FROM saas.permisos p
    JOIN #catalogo_059 c ON p.codigo = c.modulo + '.' + c.recurso + '.' + c.accion
    WHERE p.modulo <> c.modulo OR p.ambito <> c.ambito OR p.accion_legada IS NOT NULL OR p.orden <> c.orden;

    SELECT @errores += N' El orden ' + CAST(c.orden AS NVARCHAR(10)) + N' ya lo usa el permiso ' + p.codigo + N'.'
    FROM saas.permisos p
    JOIN #catalogo_059 c ON p.orden = c.orden
    WHERE p.codigo <> c.modulo + '.' + c.recurso + '.' + c.accion;

    SELECT @errores += N' Falta la plantilla de rol ' + x.plantilla + N' (script 041).'
    FROM (SELECT DISTINCT plantilla FROM #plantillas_059) x
    WHERE NOT EXISTS (SELECT 1 FROM saas.roles_plantilla r WHERE r.codigo = x.plantilla AND r.modulo = 'catalogos');
END

IF LEN(@errores) > 0
BEGIN
    DECLARE @mensaje NVARCHAR(2048) = LEFT(N'PRECHECK 059 no paso, no se cambio nada:' + @errores, 2048);
    THROW 50059, @mensaje, 1;
END

CREATE TABLE #precheck_059 (ok BIT NOT NULL);
INSERT INTO #precheck_059 (ok) VALUES (1);

DECLARE @yaEstan INT = (SELECT COUNT(*) FROM saas.permisos p JOIN #catalogo_059 c ON p.codigo = c.modulo + '.' + c.recurso + '.' + c.accion);
PRINT CONCAT(N'PRECHECK 059 correcto. Permisos de estos catalogos ya existentes: ', @yaEstan, N' de 10.');
GO

-- ------------------------------------------------------------
-- CAMBIO (una transaccion) + POSTCHECK
-- ------------------------------------------------------------
IF OBJECT_ID(N'tempdb..#precheck_059') IS NULL
    THROW 50059, N'Falta la marca del PRECHECK: ejecute todo el archivo en una sola sesion. Abortar.', 1;

DECLARE @permisosNuevos INT = 0;
DECLARE @plantillaNuevos INT = 0;
DECLARE @malas INT;

BEGIN TRY
    BEGIN TRANSACTION;

    INSERT INTO saas.permisos (codigo, modulo, recurso, accion, ambito, accion_legada, descripcion, orden, creado_por)
    SELECT c.modulo + '.' + c.recurso + '.' + c.accion, c.modulo, c.recurso, c.accion, c.ambito, c.accion_legada, c.descripcion, c.orden, N'script:059'
    FROM #catalogo_059 c
    WHERE NOT EXISTS (SELECT 1 FROM saas.permisos p WHERE p.codigo = c.modulo + '.' + c.recurso + '.' + c.accion)
    ORDER BY c.orden;
    SET @permisosNuevos = @@ROWCOUNT;

    INSERT INTO saas.roles_plantilla_permisos (id_rol_plantilla, id_permiso, modulo, creado_por)
    SELECT rp.id_rol_plantilla, p.id_permiso, p.modulo, N'script:059'
    FROM #plantillas_059 x
    JOIN saas.roles_plantilla rp ON rp.codigo = x.plantilla
    JOIN saas.permisos p ON p.codigo = x.codigo
    WHERE NOT EXISTS (SELECT 1 FROM saas.roles_plantilla_permisos y WHERE y.id_rol_plantilla = rp.id_rol_plantilla AND y.id_permiso = p.id_permiso);
    SET @plantillaNuevos = @@ROWCOUNT;

    -- POSTCHECK (dentro de la transaccion: si algo no cuadra, se revierte todo)
    SELECT @malas = COUNT(*)
    FROM #catalogo_059 c
    WHERE NOT EXISTS (SELECT 1 FROM saas.permisos p
                      WHERE p.codigo = c.modulo + '.' + c.recurso + '.' + c.accion AND p.ambito = c.ambito AND p.accion_legada IS NULL
                        AND p.orden = c.orden AND p.activo = 1);
    IF @malas > 0 THROW 50059, N'POSTCHECK: falta alguno de los 10 permisos, o quedo inactivo, con otro ambito u otro orden. Se revierte.', 1;

    SELECT @malas = COUNT(*)
    FROM #plantillas_059 x
    WHERE NOT EXISTS (SELECT 1 FROM saas.roles_plantilla_permisos y
                      JOIN saas.roles_plantilla rp ON rp.id_rol_plantilla = y.id_rol_plantilla AND rp.codigo = x.plantilla
                      JOIN saas.permisos p ON p.id_permiso = y.id_permiso AND p.codigo = x.codigo);
    IF @malas > 0 THROW 50059, N'POSTCHECK: a alguna plantilla le falta un permiso. Se revierte.', 1;

    SELECT @malas = COUNT(*)
    FROM saas.roles_plantilla_permisos y
    JOIN saas.roles_plantilla rp ON rp.id_rol_plantilla = y.id_rol_plantilla
    JOIN saas.permisos p ON p.id_permiso = y.id_permiso
    JOIN #catalogo_059 c ON p.codigo = c.modulo + '.' + c.recurso + '.' + c.accion
    WHERE NOT EXISTS (SELECT 1 FROM #plantillas_059 x WHERE x.plantilla = rp.codigo AND x.codigo = p.codigo);
    IF @malas > 0 THROW 50059, N'POSTCHECK: una plantilla tiene un permiso de estos catalogos que no le toca. Se revierte.', 1;

    COMMIT TRANSACTION;

    IF @permisosNuevos = 0 AND @plantillaNuevos = 0
        PRINT N'Nada que hacer: el script 059 ya estaba aplicado.';
    ELSE
        PRINT CONCAT(N'CAMBIO 059 aplicado: ', @permisosNuevos, N' permiso(s) y ', @plantillaNuevos, N' fila(s) en las plantillas de rol. Ningun rol de empresa cambio.');
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
GO

-- Resumen (solo lectura)
SELECT p.codigo, p.orden, p.activo, p.creado_por,
       (SELECT COUNT(*) FROM saas.roles_plantilla_permisos y WHERE y.id_permiso = p.id_permiso) AS plantillas
FROM saas.permisos p
WHERE p.modulo = 'catalogos' AND p.recurso IN ('impuestos', 'formas_pago', 'condiciones_pago', 'productos')
ORDER BY p.orden;
GO

-- ------------------------------------------------------------
-- ROLLBACK (reversa; NO ejecutar sin aprobacion /alerta-bd)
--   Quita las filas de plantilla y los 10 permisos. Publicar antes el codigo anterior. Si un rol de empresa recibio alguno,
--   la clave foranea de dbo.rol_permisos detiene el borrado y se revierte todo: quitarlos primero desde la pantalla de roles.
-- ------------------------------------------------------------
/*
SET XACT_ABORT ON;
BEGIN TRY
    BEGIN TRANSACTION;

    DELETE y FROM saas.roles_plantilla_permisos y JOIN saas.permisos p ON p.id_permiso = y.id_permiso
    WHERE p.modulo = 'catalogos' AND p.recurso IN ('impuestos', 'formas_pago', 'condiciones_pago', 'productos');

    DELETE FROM saas.permisos WHERE modulo = 'catalogos' AND recurso IN ('impuestos', 'formas_pago', 'condiciones_pago', 'productos');

    COMMIT TRANSACTION;
    PRINT N'ROLLBACK 059 aplicado.';
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
*/
