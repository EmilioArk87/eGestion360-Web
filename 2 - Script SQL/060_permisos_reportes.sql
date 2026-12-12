-- ============================================================
-- Script   : 060_permisos_reportes.sql
-- Proposito: Etapa R2a de la Fase 2 del motor de reportes (ADR-031, decisiones RP10 y RP14; plan "Gestion de reportes").
--            Agrega al catalogo saas.permisos los 6 permisos de las pantallas de "Reportes y formatos":
--              Del operador (ambito plataforma; reportes globales):
--              * plataforma.reportes.ver          (orden 100): lista, detalle, versiones, bitacora y comparar.
--              * plataforma.reportes.editar       (orden 101): dar de alta reportes globales y disenar y probar su borrador.
--              * plataforma.reportes.publicar     (orden 102): publicar, revertir, archivar, activar y desactivar.
--              De la empresa (ambito empresa; reportes propios y personalizaciones del tenant):
--              * administracion.reportes.ver      (orden 103): lo mismo que el .ver del operador, para su empresa. Se puede dar a un rol.
--              * administracion.reportes.editar   (orden 104): alta de reportes propios, personalizar los globales y disenar el borrador.
--              * administracion.reportes.publicar (orden 105): publicar, revertir, archivar, activar y desactivar los de su empresa.
--            El operador recibe los 6 por la regla del evaluador (todo el catalogo, D60 y D66) y el administrador de la empresa los 3 de
--            administracion (D60). administracion.reportes.editar y .publicar los tiene SOLO el administrador de la empresa: la pantalla
--            de roles no los ofrece y el evaluador no los concede a un rol (CatalogoDePermisos.SoloDelAdministrador), porque cambian lo
--            que imprimen los demas usuarios. administracion.reportes.ver si se ofrece en la pantalla de roles.
--            No toca dbo.rol_permisos, saas.roles_plantilla ni saas.roles_plantilla_permisos: ningun rol ni ninguna plantilla cambia
--            (las plantillas son de modulo y estos permisos no lo son).
--            Choque conocido: en la rama de Facturacion (sin aplicar ni unir a dev) los scripts 054 y 059 usan los ordenes 100 a 111.
--            El que se aplique primero en produccion conserva sus ordenes y el otro corre los suyos antes de unirse a dev (RP14). Si se
--            intentara aplicar uno con el orden ya ocupado, su PRECHECK aborta sin cambiar nada.
-- Autor    : eGestion360-Web
-- Fecha    : 2026-12-11
-- BD       : eBD_SPD
-- Requiere : 041 aplicado (saas.permisos), 047 aplicado (las tablas rep_ que usan las pantallas) y 049 aplicado (ordenes hasta 99).
-- Rollback : ver la seccion ROLLBACK al final (la clave foranea de dbo.rol_permisos lo detiene si un rol ya tiene
--            administracion.reportes.ver).
-- ============================================================
-- Que hace:
--   1. PRECHECK (no cambia nada). Aborta, nombrando el problema, si:
--        a) faltan los scripts previos;
--        b) uno de los 6 permisos ya existe con otro modulo, ambito, casilla legada u orden;
--        c) un orden del 100 al 105 lo usa otro permiso.
--   2. CAMBIO (una sola transaccion): inserta los permisos que falten.
--   3. POSTCHECK dentro de la misma transaccion: los 6 permisos activos, con su ambito y su orden y sin casilla legada, y solo esos 6
--      del recurso reportes. Si algo no cuadra, se revierte todo. (Que ningun rol tenga los de administracion no se puede contar desde
--      aqui: dbo.rol_permisos tiene RLS y esta conexion no tiene tenant. Un permiso recien creado no lo tiene nadie.)
--
-- Seguridad de ejecucion:
--   * Ejecutar TODO el archivo en una sola sesion (el PRECHECK deja una marca temporal que el bloque siguiente exige).
--   * Idempotente: si todo ya esta aplicado, no hace nada y lo dice.
--   * ASCII puro: los textos con tilde se escriben con NCHAR(n).
--   * Solo toca el catalogo saas.permisos (plano de control, sin RLS): no depende del estado de la politica.
--   * El orden con el codigo es libre: sin estas filas las pantallas de reportes no las abre nadie (el evaluador lee el catalogo de
--     la base) y el codigo anterior ignora los permisos nuevos. Aplicado antes que las pantallas, la pantalla de roles ya ofrece
--     administracion.reportes.ver, que no abre nada hasta que existan.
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
IF OBJECT_ID(N'tempdb..#precheck_060') IS NOT NULL DROP TABLE #precheck_060;
IF OBJECT_ID(N'tempdb..#catalogo_060') IS NOT NULL DROP TABLE #catalogo_060;

-- Los permisos de reportes (fuente unica: Services/Permisos/CatalogoDePermisos.cs; una prueba compara los dos).
-- El orden sigue al del script 049 (99 permisos).
CREATE TABLE #catalogo_060 (
    orden          INT           NOT NULL PRIMARY KEY,
    modulo         VARCHAR(30)   COLLATE DATABASE_DEFAULT NOT NULL,
    recurso        VARCHAR(40)   COLLATE DATABASE_DEFAULT NOT NULL,
    accion         VARCHAR(30)   COLLATE DATABASE_DEFAULT NOT NULL,
    ambito         VARCHAR(12)   COLLATE DATABASE_DEFAULT NOT NULL,
    accion_legada  VARCHAR(10)   COLLATE DATABASE_DEFAULT NULL,
    descripcion    NVARCHAR(200) COLLATE DATABASE_DEFAULT NOT NULL
);
INSERT INTO #catalogo_060 (orden, modulo, recurso, accion, ambito, accion_legada, descripcion) VALUES
    (100, 'plataforma', 'reportes', 'ver', 'plataforma', NULL, N'Ver los reportes globales, sus versiones y su bit' + NCHAR(225) + N'cora, y comparar versiones'),
    (101, 'plataforma', 'reportes', 'editar', 'plataforma', NULL, N'Dar de alta reportes globales y dise' + NCHAR(241) + N'ar y probar su borrador'),
    (102, 'plataforma', 'reportes', 'publicar', 'plataforma', NULL, N'Publicar, revertir, archivar, activar y desactivar los reportes globales'),
    (103, 'administracion', 'reportes', 'ver', 'empresa', NULL, N'Ver los reportes y formatos de la empresa, sus versiones y su bit' + NCHAR(225) + N'cora'),
    (104, 'administracion', 'reportes', 'editar', 'empresa', NULL, N'Dar de alta reportes propios de la empresa, personalizar los globales y dise' + NCHAR(241) + N'ar y probar su borrador'),
    (105, 'administracion', 'reportes', 'publicar', 'empresa', NULL, N'Publicar, revertir, archivar, activar y desactivar los reportes de la empresa');

DECLARE @errores NVARCHAR(MAX) = N'';

-- a) scripts previos
IF OBJECT_ID(N'saas.permisos', N'U') IS NULL SET @errores += N' Falta la tabla saas.permisos (script 041).';
IF OBJECT_ID(N'dbo.rol_permisos', N'U') IS NULL SET @errores += N' Falta la tabla dbo.rol_permisos (script 041).';
IF OBJECT_ID(N'dbo.rep_reportes', N'U') IS NULL SET @errores += N' Falta la tabla dbo.rep_reportes (script 047).';

IF LEN(@errores) = 0
BEGIN
    IF NOT EXISTS (SELECT 1 FROM saas.permisos WHERE codigo = 'plataforma.accesos.editar' AND orden = 99)
        SET @errores += N' Falta el permiso plataforma.accesos.editar con orden 99 (script 049).';

    -- b) y c) lo que ya exista coincide con lo esperado
    SELECT @errores += N' El permiso ' + p.codigo + N' existe con otro modulo, ambito, casilla legada u orden.'
    FROM saas.permisos p
    JOIN #catalogo_060 c ON p.codigo = c.modulo + '.' + c.recurso + '.' + c.accion
    WHERE p.modulo <> c.modulo OR p.ambito <> c.ambito OR p.accion_legada IS NOT NULL OR p.orden <> c.orden;

    SELECT @errores += N' El orden ' + CAST(c.orden AS NVARCHAR(10)) + N' ya lo usa el permiso ' + p.codigo + N'.'
    FROM saas.permisos p
    JOIN #catalogo_060 c ON p.orden = c.orden
    WHERE p.codigo <> c.modulo + '.' + c.recurso + '.' + c.accion;
END

IF LEN(@errores) > 0
BEGIN
    DECLARE @mensaje NVARCHAR(2048) = LEFT(N'PRECHECK 060 no paso, no se cambio nada:' + @errores, 2048);
    THROW 50060, @mensaje, 1;
END

CREATE TABLE #precheck_060 (ok BIT NOT NULL);
INSERT INTO #precheck_060 (ok) VALUES (1);

DECLARE @existen INT = (SELECT COUNT(*) FROM saas.permisos p JOIN #catalogo_060 c ON p.codigo = c.modulo + '.' + c.recurso + '.' + c.accion);
DECLARE @totalPermisos INT = (SELECT COUNT(*) FROM saas.permisos);
PRINT CONCAT(N'PRECHECK 060 correcto. Permisos de reportes ya en el catalogo: ', @existen, N' de 6; permisos en total: ',
             @totalPermisos, N'.');
GO

-- ------------------------------------------------------------
-- CAMBIO (una transaccion) + POSTCHECK
-- ------------------------------------------------------------
IF OBJECT_ID(N'tempdb..#precheck_060') IS NULL
    THROW 50060, N'Falta la marca del PRECHECK: ejecute todo el archivo en una sola sesion. Abortar.', 1;

DECLARE @permisosNuevos INT = 0;
DECLARE @malas INT;

BEGIN TRY
    BEGIN TRANSACTION;

    -- 1. Permisos: solo se inserta lo que falta; no se toca nada que el operador ya haya editado.
    INSERT INTO saas.permisos (codigo, modulo, recurso, accion, ambito, accion_legada, descripcion, orden, creado_por)
    SELECT c.modulo + '.' + c.recurso + '.' + c.accion, c.modulo, c.recurso, c.accion, c.ambito, c.accion_legada, c.descripcion, c.orden, N'script:060'
    FROM #catalogo_060 c
    WHERE NOT EXISTS (SELECT 1 FROM saas.permisos p WHERE p.codigo = c.modulo + '.' + c.recurso + '.' + c.accion)
    ORDER BY c.orden;
    SET @permisosNuevos = @@ROWCOUNT;

    -- 2. POSTCHECK: si algo no cuadra, se revierte todo.
    SELECT @malas = COUNT(*)
    FROM #catalogo_060 c
    WHERE NOT EXISTS (SELECT 1 FROM saas.permisos p
                      WHERE p.codigo = c.modulo + '.' + c.recurso + '.' + c.accion AND p.modulo = c.modulo AND p.recurso = c.recurso
                        AND p.accion = c.accion AND p.ambito = c.ambito AND p.accion_legada IS NULL AND p.orden = c.orden AND p.activo = 1);
    IF @malas > 0
        THROW 50060, N'POSTCHECK: falta alguno de los 6 permisos de reportes, o quedo inactivo, con otro ambito u otro orden. Se revierte.', 1;

    IF (SELECT COUNT(*) FROM saas.permisos WHERE recurso = 'reportes') <> 6
        THROW 50060, N'POSTCHECK: el catalogo no tiene exactamente 6 permisos de reportes. Se revierte.', 1;

    COMMIT TRANSACTION;

    IF @permisosNuevos = 0
        PRINT N'Nada que hacer: el script 060 ya estaba aplicado.';
    ELSE
        PRINT CONCAT(N'CAMBIO 060 aplicado: ', @permisosNuevos, N' permiso(s) de reportes. Ningun rol ni ninguna plantilla cambio.');
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
GO

-- Resumen (solo lectura)
SELECT p.id_permiso, p.codigo, p.ambito, p.orden, p.activo, p.creado_por,
       (SELECT COUNT(*) FROM saas.permisos) AS permisos_en_total
FROM saas.permisos p
WHERE p.recurso = 'reportes'
ORDER BY p.orden;
GO

-- ------------------------------------------------------------
-- ROLLBACK (reversa; NO ejecutar sin aprobacion /alerta-bd)
--   Quita los 6 permisos. Publicar antes el codigo anterior a las pantallas de reportes: sin los permisos no las abre nadie.
--   La clave foranea de dbo.rol_permisos lo detiene (y se revierte todo) si un rol ya tiene administracion.reportes.ver: antes hay
--   que quitarselo a ese rol en la pantalla de roles.
-- ------------------------------------------------------------
/*
SET XACT_ABORT ON;
BEGIN TRANSACTION;

DELETE FROM saas.permisos
WHERE codigo IN ('plataforma.reportes.ver', 'plataforma.reportes.editar', 'plataforma.reportes.publicar',
                 'administracion.reportes.ver', 'administracion.reportes.editar', 'administracion.reportes.publicar');

COMMIT TRANSACTION;
PRINT N'ROLLBACK 060 aplicado: permisos de reportes retirados.';
*/
