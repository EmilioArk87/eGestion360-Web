-- ============================================================
-- Script   : 054_facturacion_fiscal_cai.sql
-- Proposito: Fase B del plan de cumplimiento fiscal de Facturacion (emisor, establecimientos, puntos de emision, CAI y numero
--            de 16 digitos; decisiones D1 y D2):
--              * Crea 5 tablas de TENANT (id_tenant obligatorio y politica RLS): dbo.fiscal_datos_emisor, dbo.fiscal_establecimientos,
--                dbo.fiscal_puntos_emision, dbo.fiscal_autorizaciones (el CAI, con su modalidad imprenta o autoimpresor) y
--                dbo.fiscal_numeros_anulados (formularios preimpresos danados).
--              * Agrega a dbo.facturas 3 columnas NULAS: id_autorizacion, numero_fiscal (NNN-NNN-NN-NNNNNNNN, unico por empresa) y
--                datos_fiscales (JSON con la copia de lo que se imprime).
--              * Agrega al catalogo saas.permisos los permisos facturacion.fiscal.ver y facturacion.fiscal.editar, y los suma a la
--                plantilla facturacion_administrador. No toca ningun rol de empresa (dbo.rol_permisos).
--            Solo AGREGA: no borra ni modifica ninguna fila existente. La aplicacion publicada ignora las tablas y columnas nuevas.
--            El codigo de la fase B las NECESITA: sin autorizacion registrada no emite facturas. Se aplica ANTES de publicarlo.
-- Autor    : eGestion360-Web
-- Fecha    : 2026-12-07
-- BD       : eBD_SPD
-- Requiere : 025 a 037 (id_tenant, claves compuestas y seg.pol_tenant), 041 (saas.permisos y plantillas) y 049 (ordenes hasta 99).
-- Rollback : ver la seccion ROLLBACK al final (se detiene si alguna de las 5 tablas tiene filas).
-- ============================================================
-- Que hace:
--   1. PRECHECK (no cambia nada). Aborta, nombrando el problema, si faltan los scripts previos, si los objetos nuevos existen a
--      medias, si una tabla existe con columnas distintas o si un orden de permiso (106 o 107) lo usa otro permiso.
--   2. CAMBIO (una sola transaccion): tablas con sus restricciones e indices, 5 predicados RLS por tabla, columnas de facturas,
--      permisos y plantilla. Solo crea lo que falta.
--   3. POSTCHECK dentro de la misma transaccion. Si algo no cuadra, se revierte todo.
--
-- Seguridad de ejecucion:
--   * Ejecutar TODO el archivo en una sola sesion (el PRECHECK deja una marca temporal que el bloque siguiente exige).
--   * Idempotente: si todo ya esta aplicado, no hace nada y lo dice.
--   * Funciona con la politica encendida o apagada y la deja como estaba (ALTER SECURITY POLICY ... ADD no cambia el estado).
--   * ASCII puro: los textos con tilde se escriben con NCHAR(n).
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
IF OBJECT_ID(N'tempdb..#precheck_054') IS NOT NULL DROP TABLE #precheck_054;
IF OBJECT_ID(N'tempdb..#columnas_054') IS NOT NULL DROP TABLE #columnas_054;
IF OBJECT_ID(N'tempdb..#catalogo_054') IS NOT NULL DROP TABLE #catalogo_054;

-- Columnas esperadas de cada tabla nueva (una prueba las compara con el modelo de EF).
CREATE TABLE #columnas_054 (
    tabla    SYSNAME COLLATE DATABASE_DEFAULT NOT NULL,
    columna  SYSNAME COLLATE DATABASE_DEFAULT NOT NULL,
    PRIMARY KEY (tabla, columna)
);
INSERT INTO #columnas_054 (tabla, columna) VALUES
    (N'dbo.fiscal_datos_emisor', N'id_datos_emisor'), (N'dbo.fiscal_datos_emisor', N'id_tenant'), (N'dbo.fiscal_datos_emisor', N'id_empresa'),
    (N'dbo.fiscal_datos_emisor', N'rtn'), (N'dbo.fiscal_datos_emisor', N'razon_social'), (N'dbo.fiscal_datos_emisor', N'nombre_comercial'),
    (N'dbo.fiscal_datos_emisor', N'direccion'), (N'dbo.fiscal_datos_emisor', N'telefono'), (N'dbo.fiscal_datos_emisor', N'correo'),
    (N'dbo.fiscal_datos_emisor', N'creado_por'), (N'dbo.fiscal_datos_emisor', N'fecha_creacion'),
    (N'dbo.fiscal_datos_emisor', N'modificado_por'), (N'dbo.fiscal_datos_emisor', N'fecha_modificacion'),
    (N'dbo.fiscal_establecimientos', N'id_establecimiento'), (N'dbo.fiscal_establecimientos', N'id_tenant'), (N'dbo.fiscal_establecimientos', N'id_empresa'),
    (N'dbo.fiscal_establecimientos', N'codigo'), (N'dbo.fiscal_establecimientos', N'nombre'), (N'dbo.fiscal_establecimientos', N'direccion'),
    (N'dbo.fiscal_establecimientos', N'telefono'), (N'dbo.fiscal_establecimientos', N'activo'), (N'dbo.fiscal_establecimientos', N'creado_por'),
    (N'dbo.fiscal_establecimientos', N'fecha_creacion'), (N'dbo.fiscal_establecimientos', N'modificado_por'), (N'dbo.fiscal_establecimientos', N'fecha_modificacion'),
    (N'dbo.fiscal_puntos_emision', N'id_punto_emision'), (N'dbo.fiscal_puntos_emision', N'id_tenant'), (N'dbo.fiscal_puntos_emision', N'id_empresa'),
    (N'dbo.fiscal_puntos_emision', N'id_establecimiento'), (N'dbo.fiscal_puntos_emision', N'codigo'), (N'dbo.fiscal_puntos_emision', N'nombre'),
    (N'dbo.fiscal_puntos_emision', N'tipo'), (N'dbo.fiscal_puntos_emision', N'activo'), (N'dbo.fiscal_puntos_emision', N'creado_por'),
    (N'dbo.fiscal_puntos_emision', N'fecha_creacion'), (N'dbo.fiscal_puntos_emision', N'modificado_por'), (N'dbo.fiscal_puntos_emision', N'fecha_modificacion'),
    (N'dbo.fiscal_autorizaciones', N'id_autorizacion'), (N'dbo.fiscal_autorizaciones', N'id_tenant'), (N'dbo.fiscal_autorizaciones', N'id_empresa'),
    (N'dbo.fiscal_autorizaciones', N'id_punto_emision'), (N'dbo.fiscal_autorizaciones', N'tipo_documento'), (N'dbo.fiscal_autorizaciones', N'modalidad'),
    (N'dbo.fiscal_autorizaciones', N'cai'), (N'dbo.fiscal_autorizaciones', N'rango_inicial'), (N'dbo.fiscal_autorizaciones', N'rango_final'),
    (N'dbo.fiscal_autorizaciones', N'proximo_numero'), (N'dbo.fiscal_autorizaciones', N'fecha_limite_emision'), (N'dbo.fiscal_autorizaciones', N'activa'),
    (N'dbo.fiscal_autorizaciones', N'motivo_cancelacion'), (N'dbo.fiscal_autorizaciones', N'cancelada_por'), (N'dbo.fiscal_autorizaciones', N'fecha_cancelacion'),
    (N'dbo.fiscal_autorizaciones', N'creado_por'), (N'dbo.fiscal_autorizaciones', N'fecha_creacion'),
    (N'dbo.fiscal_numeros_anulados', N'id_anulado'), (N'dbo.fiscal_numeros_anulados', N'id_tenant'), (N'dbo.fiscal_numeros_anulados', N'id_empresa'),
    (N'dbo.fiscal_numeros_anulados', N'id_autorizacion'), (N'dbo.fiscal_numeros_anulados', N'numero'), (N'dbo.fiscal_numeros_anulados', N'numero_fiscal'),
    (N'dbo.fiscal_numeros_anulados', N'fecha_documento'), (N'dbo.fiscal_numeros_anulados', N'motivo'), (N'dbo.fiscal_numeros_anulados', N'creado_por'),
    (N'dbo.fiscal_numeros_anulados', N'fecha_creacion');

-- Los permisos de la configuracion fiscal (fuente unica: Services/Permisos/CatalogoDePermisos.cs; una prueba compara los dos).
-- Los ordenes 100 a 105 son del script 060 (reportes), que puede aplicarse antes o despues de este.
CREATE TABLE #catalogo_054 (
    orden          INT           NOT NULL PRIMARY KEY,
    modulo         VARCHAR(30)   COLLATE DATABASE_DEFAULT NOT NULL,
    recurso        VARCHAR(40)   COLLATE DATABASE_DEFAULT NOT NULL,
    accion         VARCHAR(30)   COLLATE DATABASE_DEFAULT NOT NULL,
    ambito         VARCHAR(12)   COLLATE DATABASE_DEFAULT NOT NULL,
    accion_legada  VARCHAR(10)   COLLATE DATABASE_DEFAULT NULL,
    descripcion    NVARCHAR(200) COLLATE DATABASE_DEFAULT NOT NULL
);
INSERT INTO #catalogo_054 (orden, modulo, recurso, accion, ambito, accion_legada, descripcion) VALUES
    (106, 'facturacion', 'fiscal', 'ver', 'modulo', NULL, N'Ver la configuraci' + NCHAR(243) + N'n fiscal: emisor, establecimientos, puntos de emisi' + NCHAR(243) + N'n y CAI'),
    (107, 'facturacion', 'fiscal', 'editar', 'modulo', NULL, N'Cambiar la configuraci' + NCHAR(243) + N'n fiscal y registrar o cancelar CAI');

DECLARE @errores NVARCHAR(MAX) = N'';

-- a) scripts previos
IF OBJECT_ID(N'saas.tenants', N'U') IS NULL SET @errores += N' Falta la tabla saas.tenants (script 025).';
IF OBJECT_ID(N'dbo.facturas', N'U') IS NULL SET @errores += N' Falta la tabla dbo.facturas.';
ELSE IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.facturas') AND name = N'id_tenant' AND is_nullable = 0)
    SET @errores += N' dbo.facturas no tiene id_tenant obligatorio (scripts 029 y 034).';
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_empresas_tenant_id_empresa' AND object_id = OBJECT_ID(N'dbo.empresas'))
    SET @errores += N' Falta el indice unico UX_empresas_tenant_id_empresa (script 031).';
IF OBJECT_ID(N'seg.fn_tenant_actual') IS NULL SET @errores += N' Falta la funcion seg.fn_tenant_actual (script 036).';
IF NOT EXISTS (SELECT 1 FROM sys.security_policies WHERE name = N'pol_tenant' AND schema_id = SCHEMA_ID(N'seg'))
    SET @errores += N' Falta la politica seg.pol_tenant (script 036).';
IF OBJECT_ID(N'saas.permisos', N'U') IS NULL SET @errores += N' Falta la tabla saas.permisos (script 041).';
IF OBJECT_ID(N'saas.roles_plantilla_permisos', N'U') IS NULL SET @errores += N' Falta la tabla saas.roles_plantilla_permisos (script 041).';

IF LEN(@errores) = 0
BEGIN
    IF NOT EXISTS (SELECT 1 FROM saas.permisos WHERE codigo = 'plataforma.accesos.editar' AND orden = 99)
        SET @errores += N' Falta el permiso plataforma.accesos.editar con orden 99 (script 049).';

    SELECT @errores += N' El permiso ' + p.codigo + N' existe con otro modulo, ambito o casilla legada.'
    FROM saas.permisos p
    JOIN #catalogo_054 c ON p.codigo = c.modulo + '.' + c.recurso + '.' + c.accion
    WHERE p.modulo <> c.modulo OR p.ambito <> c.ambito OR p.accion_legada IS NOT NULL;

    SELECT @errores += N' El orden ' + CAST(c.orden AS NVARCHAR(10)) + N' ya lo usa el permiso ' + p.codigo + N'.'
    FROM saas.permisos p
    JOIN #catalogo_054 c ON p.orden = c.orden
    WHERE p.codigo <> c.modulo + '.' + c.recurso + '.' + c.accion;
END

-- b) estado de los objetos nuevos: ninguno (primera vez) o todos (ya aplicado); a medias, no
DECLARE @tablasExisten INT = (SELECT COUNT(*) FROM (SELECT DISTINCT tabla FROM #columnas_054) t WHERE OBJECT_ID(t.tabla, N'U') IS NOT NULL);
DECLARE @columnasFacturas INT = (SELECT COUNT(*) FROM sys.columns
                                 WHERE object_id = OBJECT_ID(N'dbo.facturas') AND name IN (N'id_autorizacion', N'numero_fiscal', N'datos_fiscales'));
IF NOT ((@tablasExisten = 0 AND @columnasFacturas = 0) OR (@tablasExisten = 5 AND @columnasFacturas = 3))
    SET @errores += CONCAT(N' Los objetos de este script existen a medias (', @tablasExisten, N' de 5 tablas y ', @columnasFacturas,
                           N' de 3 columnas de dbo.facturas). Revisar a mano antes de seguir.');

SELECT @errores += N' La tabla ' + x.tabla + N' no tiene la columna ' + x.columna + N'.'
FROM #columnas_054 x
WHERE OBJECT_ID(x.tabla, N'U') IS NOT NULL
  AND NOT EXISTS (SELECT 1 FROM sys.columns c WHERE c.object_id = OBJECT_ID(x.tabla) AND c.name = x.columna);

SELECT @errores += N' La tabla ' + SCHEMA_NAME(o.schema_id) + N'.' + o.name + N' tiene una columna no prevista: ' + c.name + N'.'
FROM sys.objects o
JOIN sys.columns c ON c.object_id = o.object_id
WHERE o.type = 'U'
  AND (SCHEMA_NAME(o.schema_id) + N'.' + o.name) IN (SELECT DISTINCT tabla FROM #columnas_054)
  AND NOT EXISTS (SELECT 1 FROM #columnas_054 x WHERE x.tabla = (SCHEMA_NAME(o.schema_id) + N'.' + o.name) AND x.columna = c.name)
  -- Columnas que agregan scripts posteriores (055): volver a ejecutar este script despues de ellos no debe fallar.
  AND NOT (o.name = N'fiscal_datos_emisor' AND c.name = N'monto_identificacion_consumidor');

IF LEN(@errores) > 0
BEGIN
    DECLARE @mensaje NVARCHAR(2048) = LEFT(N'PRECHECK 054 no paso, no se cambio nada:' + @errores, 2048);
    THROW 50054, @mensaje, 1;
END

CREATE TABLE #precheck_054 (ok BIT NOT NULL);
INSERT INTO #precheck_054 (ok) VALUES (1);

DECLARE @facturasExistentes BIGINT;
SELECT @facturasExistentes = SUM(p.rows) FROM sys.partitions p WHERE p.object_id = OBJECT_ID(N'dbo.facturas') AND p.index_id IN (0, 1);
PRINT CONCAT(N'PRECHECK 054 correcto. Tablas nuevas ya existentes: ', @tablasExisten, N' de 5. Facturas existentes (quedan sin numero fiscal): ',
             COALESCE(@facturasExistentes, 0), N'.');
GO

-- ------------------------------------------------------------
-- CAMBIO (una transaccion) + POSTCHECK
-- ------------------------------------------------------------
IF OBJECT_ID(N'tempdb..#precheck_054') IS NULL
    THROW 50054, N'Falta la marca del PRECHECK: ejecute todo el archivo en una sola sesion. Abortar.', 1;

DECLARE @tablasNuevas INT = (SELECT COUNT(*) FROM (SELECT DISTINCT tabla FROM #columnas_054) t WHERE OBJECT_ID(t.tabla, N'U') IS NULL);
DECLARE @predicadosNuevos INT = 0;
DECLARE @columnasNuevas INT = 0;
DECLARE @permisosNuevos INT = 0;
DECLARE @plantillaNuevos INT = 0;
DECLARE @malas INT;
DECLARE @filasFacturasAntes BIGINT = (SELECT SUM(p.rows) FROM sys.partitions p WHERE p.object_id = OBJECT_ID(N'dbo.facturas') AND p.index_id IN (0, 1));
DECLARE @filasFacturasDespues BIGINT;

BEGIN TRY
    BEGIN TRANSACTION;

    -- 1. Datos del emisor: una fila por empresa
    IF OBJECT_ID(N'dbo.fiscal_datos_emisor', N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.fiscal_datos_emisor (
            id_datos_emisor     INT            IDENTITY(1,1) NOT NULL,
            id_tenant           INT            NOT NULL,
            id_empresa          INT            NOT NULL,
            rtn                 VARCHAR(14)    NOT NULL,
            razon_social        NVARCHAR(200)  NOT NULL,
            nombre_comercial    NVARCHAR(200)  NULL,
            direccion           NVARCHAR(300)  NOT NULL,
            telefono            NVARCHAR(30)   NULL,
            correo              NVARCHAR(150)  NULL,
            creado_por          NVARCHAR(100)  NOT NULL,
            fecha_creacion      DATETIME2(3)   NOT NULL CONSTRAINT DF_fiscal_datos_emisor_fecha DEFAULT SYSUTCDATETIME(),
            modificado_por      NVARCHAR(100)  NULL,
            fecha_modificacion  DATETIME2(3)   NULL,
            CONSTRAINT PK_fiscal_datos_emisor PRIMARY KEY CLUSTERED (id_datos_emisor),
            CONSTRAINT UX_fiscal_datos_emisor_empresa UNIQUE (id_empresa),
            CONSTRAINT CK_fiscal_datos_emisor_rtn CHECK (LEN(rtn) = 14 AND rtn NOT LIKE '%[^0-9]%'),
            CONSTRAINT FKT_fiscal_datos_emisor_empresas_id_empresa FOREIGN KEY (id_tenant, id_empresa) REFERENCES dbo.empresas (id_tenant, id_empresa)
        );
        CREATE INDEX IX_fiscal_datos_emisor_tenant ON dbo.fiscal_datos_emisor (id_tenant);
    END

    -- 2. Establecimientos (000 es la casa matriz)
    IF OBJECT_ID(N'dbo.fiscal_establecimientos', N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.fiscal_establecimientos (
            id_establecimiento  INT            IDENTITY(1,1) NOT NULL,
            id_tenant           INT            NOT NULL,
            id_empresa          INT            NOT NULL,
            codigo              CHAR(3)        NOT NULL,
            nombre              NVARCHAR(100)  NOT NULL,
            direccion           NVARCHAR(300)  NOT NULL,
            telefono            NVARCHAR(30)   NULL,
            activo              BIT            NOT NULL CONSTRAINT DF_fiscal_establecimientos_activo DEFAULT 1,
            creado_por          NVARCHAR(100)  NOT NULL,
            fecha_creacion      DATETIME2(3)   NOT NULL CONSTRAINT DF_fiscal_establecimientos_fecha DEFAULT SYSUTCDATETIME(),
            modificado_por      NVARCHAR(100)  NULL,
            fecha_modificacion  DATETIME2(3)   NULL,
            CONSTRAINT PK_fiscal_establecimientos PRIMARY KEY CLUSTERED (id_establecimiento),
            CONSTRAINT UX_fiscal_establecimientos_empresa_codigo UNIQUE (id_empresa, codigo),
            CONSTRAINT UX_fiscal_establecimientos_tenant_empresa_id UNIQUE (id_tenant, id_empresa, id_establecimiento),
            CONSTRAINT CK_fiscal_establecimientos_codigo CHECK (codigo LIKE '[0-9][0-9][0-9]'),
            CONSTRAINT FKT_fiscal_establecimientos_empresas_id_empresa FOREIGN KEY (id_tenant, id_empresa) REFERENCES dbo.empresas (id_tenant, id_empresa)
        );
    END

    -- 3. Puntos de emision
    IF OBJECT_ID(N'dbo.fiscal_puntos_emision', N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.fiscal_puntos_emision (
            id_punto_emision    INT            IDENTITY(1,1) NOT NULL,
            id_tenant           INT            NOT NULL,
            id_empresa          INT            NOT NULL,
            id_establecimiento  INT            NOT NULL,
            codigo              CHAR(3)        NOT NULL,
            nombre              NVARCHAR(100)  NOT NULL,
            tipo                VARCHAR(5)     NOT NULL,
            activo              BIT            NOT NULL CONSTRAINT DF_fiscal_puntos_emision_activo DEFAULT 1,
            creado_por          NVARCHAR(100)  NOT NULL,
            fecha_creacion      DATETIME2(3)   NOT NULL CONSTRAINT DF_fiscal_puntos_emision_fecha DEFAULT SYSUTCDATETIME(),
            modificado_por      NVARCHAR(100)  NULL,
            fecha_modificacion  DATETIME2(3)   NULL,
            CONSTRAINT PK_fiscal_puntos_emision PRIMARY KEY CLUSTERED (id_punto_emision),
            CONSTRAINT UX_fiscal_puntos_emision_establecimiento_codigo UNIQUE (id_establecimiento, codigo),
            CONSTRAINT UX_fiscal_puntos_emision_tenant_empresa_id UNIQUE (id_tenant, id_empresa, id_punto_emision),
            CONSTRAINT CK_fiscal_puntos_emision_codigo CHECK (codigo LIKE '[0-9][0-9][0-9]'),
            CONSTRAINT CK_fiscal_puntos_emision_tipo CHECK (tipo IN ('fijo', 'movil')),
            CONSTRAINT FKT_fiscal_puntos_emision_establecimientos FOREIGN KEY (id_tenant, id_empresa, id_establecimiento)
                REFERENCES dbo.fiscal_establecimientos (id_tenant, id_empresa, id_establecimiento)
        );
    END

    -- 4. Autorizaciones (CAI): una por punto de emision y tipo de documento, con su modalidad
    IF OBJECT_ID(N'dbo.fiscal_autorizaciones', N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.fiscal_autorizaciones (
            id_autorizacion       INT            IDENTITY(1,1) NOT NULL,
            id_tenant             INT            NOT NULL,
            id_empresa            INT            NOT NULL,
            id_punto_emision      INT            NOT NULL,
            tipo_documento        VARCHAR(20)    NOT NULL,
            modalidad             VARCHAR(12)    NOT NULL,
            cai                   VARCHAR(50)    NOT NULL,
            rango_inicial         INT            NOT NULL,
            rango_final           INT            NOT NULL,
            proximo_numero        INT            NOT NULL,
            fecha_limite_emision  DATE           NOT NULL,
            activa                BIT            NOT NULL CONSTRAINT DF_fiscal_autorizaciones_activa DEFAULT 1,
            motivo_cancelacion    NVARCHAR(300)  NULL,
            cancelada_por         NVARCHAR(100)  NULL,
            fecha_cancelacion     DATETIME2(3)   NULL,
            creado_por            NVARCHAR(100)  NOT NULL,
            fecha_creacion        DATETIME2(3)   NOT NULL CONSTRAINT DF_fiscal_autorizaciones_fecha DEFAULT SYSUTCDATETIME(),
            CONSTRAINT PK_fiscal_autorizaciones PRIMARY KEY CLUSTERED (id_autorizacion),
            CONSTRAINT UX_fiscal_autorizaciones_tenant_empresa_id UNIQUE (id_tenant, id_empresa, id_autorizacion),
            CONSTRAINT CK_fiscal_autorizaciones_tipo CHECK (tipo_documento IN ('factura', 'nota_credito', 'nota_debito')),
            CONSTRAINT CK_fiscal_autorizaciones_modalidad CHECK (modalidad IN ('autoimpresor', 'imprenta')),
            CONSTRAINT CK_fiscal_autorizaciones_cai CHECK (LEN(cai) >= 6 AND cai COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^A-Z0-9-]%'),
            -- El correlativo tiene 8 digitos; proximo_numero llega hasta uno mas que el final cuando el rango se agota.
            CONSTRAINT CK_fiscal_autorizaciones_rango CHECK (rango_inicial >= 1 AND rango_final >= rango_inicial AND rango_final <= 99999999),
            CONSTRAINT CK_fiscal_autorizaciones_proximo CHECK (proximo_numero >= rango_inicial AND proximo_numero <= rango_final + 1),
            CONSTRAINT FKT_fiscal_autorizaciones_puntos_emision FOREIGN KEY (id_tenant, id_empresa, id_punto_emision)
                REFERENCES dbo.fiscal_puntos_emision (id_tenant, id_empresa, id_punto_emision)
        );
        CREATE INDEX IX_fiscal_autorizaciones_punto ON dbo.fiscal_autorizaciones (id_punto_emision, tipo_documento, rango_inicial);
    END

    -- 5. Formularios preimpresos anulados (danados o mal llenados): consumen su numero
    IF OBJECT_ID(N'dbo.fiscal_numeros_anulados', N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.fiscal_numeros_anulados (
            id_anulado       INT            IDENTITY(1,1) NOT NULL,
            id_tenant        INT            NOT NULL,
            id_empresa       INT            NOT NULL,
            id_autorizacion  INT            NOT NULL,
            numero           INT            NOT NULL,
            numero_fiscal    VARCHAR(19)    NOT NULL,
            fecha_documento  DATE           NOT NULL,
            motivo           NVARCHAR(300)  NOT NULL,
            creado_por       NVARCHAR(100)  NOT NULL,
            fecha_creacion   DATETIME2(3)   NOT NULL CONSTRAINT DF_fiscal_numeros_anulados_fecha DEFAULT SYSUTCDATETIME(),
            CONSTRAINT PK_fiscal_numeros_anulados PRIMARY KEY CLUSTERED (id_anulado),
            CONSTRAINT UX_fiscal_numeros_anulados_empresa_numero UNIQUE (id_empresa, numero_fiscal),
            CONSTRAINT CK_fiscal_numeros_anulados_numero CHECK (numero_fiscal LIKE '[0-9][0-9][0-9]-[0-9][0-9][0-9]-[0-9][0-9]-[0-9][0-9][0-9][0-9][0-9][0-9][0-9][0-9]'),
            CONSTRAINT FKT_fiscal_numeros_anulados_autorizaciones FOREIGN KEY (id_tenant, id_empresa, id_autorizacion)
                REFERENCES dbo.fiscal_autorizaciones (id_tenant, id_empresa, id_autorizacion)
        );
        CREATE INDEX IX_fiscal_numeros_anulados_autorizacion ON dbo.fiscal_numeros_anulados (id_autorizacion, numero);
    END

    -- 6. Politica: cada tabla nueva entra con las mismas funciones que las demas de tenant (1 filtro y 4 bloqueos).
    --    ALTER SECURITY POLICY ... ADD no cambia el estado (encendida o apagada) de la politica.
    IF NOT EXISTS (SELECT 1 FROM sys.security_predicates WHERE object_id = OBJECT_ID(N'seg.pol_tenant') AND target_object_id = OBJECT_ID(N'dbo.fiscal_datos_emisor'))
    BEGIN
        EXEC sys.sp_executesql N'ALTER SECURITY POLICY seg.pol_tenant
    ADD FILTER PREDICATE seg.fn_tenant_actual(id_tenant) ON dbo.fiscal_datos_emisor,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON dbo.fiscal_datos_emisor AFTER INSERT,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON dbo.fiscal_datos_emisor AFTER UPDATE,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON dbo.fiscal_datos_emisor BEFORE UPDATE,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON dbo.fiscal_datos_emisor BEFORE DELETE;';
        SET @predicadosNuevos += 5;
    END
    IF NOT EXISTS (SELECT 1 FROM sys.security_predicates WHERE object_id = OBJECT_ID(N'seg.pol_tenant') AND target_object_id = OBJECT_ID(N'dbo.fiscal_establecimientos'))
    BEGIN
        EXEC sys.sp_executesql N'ALTER SECURITY POLICY seg.pol_tenant
    ADD FILTER PREDICATE seg.fn_tenant_actual(id_tenant) ON dbo.fiscal_establecimientos,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON dbo.fiscal_establecimientos AFTER INSERT,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON dbo.fiscal_establecimientos AFTER UPDATE,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON dbo.fiscal_establecimientos BEFORE UPDATE,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON dbo.fiscal_establecimientos BEFORE DELETE;';
        SET @predicadosNuevos += 5;
    END
    IF NOT EXISTS (SELECT 1 FROM sys.security_predicates WHERE object_id = OBJECT_ID(N'seg.pol_tenant') AND target_object_id = OBJECT_ID(N'dbo.fiscal_puntos_emision'))
    BEGIN
        EXEC sys.sp_executesql N'ALTER SECURITY POLICY seg.pol_tenant
    ADD FILTER PREDICATE seg.fn_tenant_actual(id_tenant) ON dbo.fiscal_puntos_emision,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON dbo.fiscal_puntos_emision AFTER INSERT,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON dbo.fiscal_puntos_emision AFTER UPDATE,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON dbo.fiscal_puntos_emision BEFORE UPDATE,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON dbo.fiscal_puntos_emision BEFORE DELETE;';
        SET @predicadosNuevos += 5;
    END
    IF NOT EXISTS (SELECT 1 FROM sys.security_predicates WHERE object_id = OBJECT_ID(N'seg.pol_tenant') AND target_object_id = OBJECT_ID(N'dbo.fiscal_autorizaciones'))
    BEGIN
        EXEC sys.sp_executesql N'ALTER SECURITY POLICY seg.pol_tenant
    ADD FILTER PREDICATE seg.fn_tenant_actual(id_tenant) ON dbo.fiscal_autorizaciones,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON dbo.fiscal_autorizaciones AFTER INSERT,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON dbo.fiscal_autorizaciones AFTER UPDATE,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON dbo.fiscal_autorizaciones BEFORE UPDATE,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON dbo.fiscal_autorizaciones BEFORE DELETE;';
        SET @predicadosNuevos += 5;
    END
    IF NOT EXISTS (SELECT 1 FROM sys.security_predicates WHERE object_id = OBJECT_ID(N'seg.pol_tenant') AND target_object_id = OBJECT_ID(N'dbo.fiscal_numeros_anulados'))
    BEGIN
        EXEC sys.sp_executesql N'ALTER SECURITY POLICY seg.pol_tenant
    ADD FILTER PREDICATE seg.fn_tenant_actual(id_tenant) ON dbo.fiscal_numeros_anulados,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON dbo.fiscal_numeros_anulados AFTER INSERT,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON dbo.fiscal_numeros_anulados AFTER UPDATE,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON dbo.fiscal_numeros_anulados BEFORE UPDATE,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON dbo.fiscal_numeros_anulados BEFORE DELETE;';
        SET @predicadosNuevos += 5;
    END

    -- 7. Facturas: autorizacion usada, numero de 16 digitos y copia de los datos impresos (las filas existentes quedan sin ellos)
    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.facturas') AND name = N'id_autorizacion')
    BEGIN
        EXEC sys.sp_executesql N'ALTER TABLE dbo.facturas ADD id_autorizacion INT NULL, numero_fiscal VARCHAR(19) NULL, datos_fiscales NVARCHAR(MAX) NULL;';
        SET @columnasNuevas = 3;

        EXEC sys.sp_executesql N'ALTER TABLE dbo.facturas WITH CHECK ADD
            CONSTRAINT CK_facturas_numero_fiscal CHECK (numero_fiscal IS NULL OR numero_fiscal LIKE ''[0-9][0-9][0-9]-[0-9][0-9][0-9]-[0-9][0-9]-[0-9][0-9][0-9][0-9][0-9][0-9][0-9][0-9]''),
            CONSTRAINT CK_facturas_datos_fiscales CHECK (datos_fiscales IS NULL OR ISJSON(datos_fiscales) = 1),
            CONSTRAINT CK_facturas_fiscal_completo CHECK ((id_autorizacion IS NULL AND numero_fiscal IS NULL) OR (id_autorizacion IS NOT NULL AND numero_fiscal IS NOT NULL)),
            CONSTRAINT FKT_facturas_fiscal_autorizaciones FOREIGN KEY (id_tenant, id_empresa, id_autorizacion)
                REFERENCES dbo.fiscal_autorizaciones (id_tenant, id_empresa, id_autorizacion);';

        EXEC sys.sp_executesql N'CREATE UNIQUE INDEX UX_facturas_empresa_numero_fiscal ON dbo.facturas (id_empresa, numero_fiscal) WHERE numero_fiscal IS NOT NULL;';
    END

    -- 8. Permisos: solo se inserta lo que falta
    INSERT INTO saas.permisos (codigo, modulo, recurso, accion, ambito, accion_legada, descripcion, orden, creado_por)
    SELECT c.modulo + '.' + c.recurso + '.' + c.accion, c.modulo, c.recurso, c.accion, c.ambito, c.accion_legada, c.descripcion, c.orden, N'script:054'
    FROM #catalogo_054 c
    WHERE NOT EXISTS (SELECT 1 FROM saas.permisos p WHERE p.codigo = c.modulo + '.' + c.recurso + '.' + c.accion)
    ORDER BY c.orden;
    SET @permisosNuevos = @@ROWCOUNT;

    -- 9. La plantilla de administrador del modulo lleva todos los permisos del modulo (regla del script 041)
    INSERT INTO saas.roles_plantilla_permisos (id_rol_plantilla, id_permiso, modulo, creado_por)
    SELECT rp.id_rol_plantilla, p.id_permiso, p.modulo, N'script:054'
    FROM saas.roles_plantilla rp
    JOIN saas.permisos p ON p.modulo = rp.modulo AND p.ambito = 'modulo'
    JOIN #catalogo_054 c ON p.codigo = c.modulo + '.' + c.recurso + '.' + c.accion
    WHERE rp.codigo = 'facturacion_administrador'
      AND NOT EXISTS (SELECT 1 FROM saas.roles_plantilla_permisos x WHERE x.id_rol_plantilla = rp.id_rol_plantilla AND x.id_permiso = p.id_permiso);
    SET @plantillaNuevos = @@ROWCOUNT;

    -- 10. POSTCHECK (dentro de la transaccion: si algo no cuadra, se revierte todo)
    SELECT @malas = COUNT(*)
    FROM #columnas_054 x
    WHERE NOT EXISTS (SELECT 1 FROM sys.columns c WHERE c.object_id = OBJECT_ID(x.tabla) AND c.name = x.columna);
    IF @malas > 0 THROW 50054, N'POSTCHECK: a alguna tabla nueva le falta una columna. Se revierte.', 1;

    SELECT @malas = COUNT(*)
    FROM (SELECT DISTINCT tabla FROM #columnas_054) t
    WHERE (SELECT COUNT(*) FROM sys.security_predicates p WHERE p.object_id = OBJECT_ID(N'seg.pol_tenant') AND p.target_object_id = OBJECT_ID(t.tabla)
             AND p.predicate_definition LIKE N'%fn_tenant_actual%') <> 5
       OR (SELECT COUNT(*) FROM sys.security_predicates p WHERE p.object_id = OBJECT_ID(N'seg.pol_tenant') AND p.target_object_id = OBJECT_ID(t.tabla)
             AND p.predicate_type_desc = N'FILTER') <> 1;
    IF @malas > 0 THROW 50054, N'POSTCHECK: alguna tabla nueva no tiene su filtro y sus cuatro bloqueos de seg.fn_tenant_actual. Se revierte.', 1;

    SELECT @malas = COUNT(*) FROM (VALUES (N'CK_facturas_numero_fiscal'), (N'CK_facturas_datos_fiscales'), (N'CK_facturas_fiscal_completo')) v (nombre)
    WHERE NOT EXISTS (SELECT 1 FROM sys.check_constraints k WHERE k.name = v.nombre AND k.is_disabled = 0 AND k.is_not_trusted = 0);
    IF @malas > 0 THROW 50054, N'POSTCHECK: alguna restriccion CHECK de dbo.facturas falta o no es confiable. Se revierte.', 1;

    IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FKT_facturas_fiscal_autorizaciones' AND is_disabled = 0 AND is_not_trusted = 0)
        THROW 50054, N'POSTCHECK: la clave foranea de dbo.facturas a la autorizacion falta o no es confiable. Se revierte.', 1;

    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_facturas_empresa_numero_fiscal' AND object_id = OBJECT_ID(N'dbo.facturas') AND is_unique = 1)
        THROW 50054, N'POSTCHECK: falta el indice unico del numero fiscal. Se revierte.', 1;

    SELECT @malas = COUNT(*)
    FROM #catalogo_054 c
    WHERE NOT EXISTS (SELECT 1 FROM saas.permisos p
                      WHERE p.codigo = c.modulo + '.' + c.recurso + '.' + c.accion AND p.ambito = c.ambito AND p.accion_legada IS NULL AND p.activo = 1);
    IF @malas > 0 THROW 50054, N'POSTCHECK: falta alguno de los 2 permisos fiscales, o quedo inactivo o con otro ambito. Se revierte.', 1;

    IF EXISTS (SELECT 1 FROM saas.roles_plantilla WHERE codigo = 'facturacion_administrador')
       AND (SELECT COUNT(*) FROM saas.roles_plantilla_permisos x
            JOIN saas.roles_plantilla rp ON rp.id_rol_plantilla = x.id_rol_plantilla AND rp.codigo = 'facturacion_administrador'
            JOIN saas.permisos p ON p.id_permiso = x.id_permiso AND p.recurso = 'fiscal') <> 2
        THROW 50054, N'POSTCHECK: la plantilla facturacion_administrador no tiene los 2 permisos fiscales. Se revierte.', 1;

    SELECT @filasFacturasDespues = SUM(p.rows) FROM sys.partitions p WHERE p.object_id = OBJECT_ID(N'dbo.facturas') AND p.index_id IN (0, 1);
    IF COALESCE(@filasFacturasAntes, 0) <> COALESCE(@filasFacturasDespues, 0)
        THROW 50054, N'POSTCHECK: dbo.facturas cambio de numero de filas. Se revierte.', 1;

    COMMIT TRANSACTION;

    IF @tablasNuevas = 0 AND @predicadosNuevos = 0 AND @columnasNuevas = 0 AND @permisosNuevos = 0 AND @plantillaNuevos = 0
        PRINT N'Nada que hacer: el script 054 ya estaba aplicado.';
    ELSE
        PRINT CONCAT(N'CAMBIO 054 aplicado: ', @tablasNuevas, N' tabla(s), ', @predicadosNuevos, N' predicado(s) RLS, ', @columnasNuevas,
                     N' columna(s) en dbo.facturas, ', @permisosNuevos, N' permiso(s) y ', @plantillaNuevos, N' en la plantilla. Ninguna fila existente cambio.');
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
GO

-- Resumen (solo lectura)
SELECT t.name AS tabla,
       (SELECT SUM(p.rows) FROM sys.partitions p WHERE p.object_id = t.object_id AND p.index_id IN (0, 1)) AS filas,
       (SELECT COUNT(*) FROM sys.security_predicates s WHERE s.object_id = OBJECT_ID(N'seg.pol_tenant') AND s.target_object_id = t.object_id) AS predicados
FROM sys.tables t
WHERE t.schema_id = SCHEMA_ID(N'dbo') AND t.name LIKE N'fiscal[_]%'
ORDER BY t.name;

SELECT p.codigo, p.orden, p.activo, p.creado_por FROM saas.permisos p WHERE p.recurso = 'fiscal' ORDER BY p.orden;
GO

-- ------------------------------------------------------------
-- ROLLBACK (reversa; NO ejecutar sin aprobacion /alerta-bd)
--   Quita las columnas de dbo.facturas, los predicados, las 5 tablas y los 2 permisos. Publicar antes el codigo anterior.
--   Se detiene si alguna de las tablas tiene filas (sys.partitions no pasa por la RLS: cuenta las filas reales); sin filas en
--   dbo.fiscal_autorizaciones ninguna factura puede tener numero fiscal (clave foranea y CHECK). Si un rol de empresa recibio
--   alguno de los permisos, la clave foranea de dbo.rol_permisos detiene el borrado y se revierte todo.
-- ------------------------------------------------------------
/*
SET XACT_ABORT ON;
BEGIN TRY
    BEGIN TRANSACTION;

    IF EXISTS (SELECT 1 FROM sys.tables t JOIN sys.partitions p ON p.object_id = t.object_id AND p.index_id IN (0, 1)
               WHERE t.schema_id = SCHEMA_ID(N'dbo') AND t.name LIKE N'fiscal[_]%' AND p.rows > 0)
        THROW 50054, N'ROLLBACK 054 detenido: hay datos fiscales y se perderian. Decidirlo expresamente antes de seguir.', 1;

    IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_facturas_empresa_numero_fiscal' AND object_id = OBJECT_ID(N'dbo.facturas'))
        DROP INDEX UX_facturas_empresa_numero_fiscal ON dbo.facturas;
    IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.facturas') AND name = N'id_autorizacion')
        EXEC sys.sp_executesql N'ALTER TABLE dbo.facturas DROP CONSTRAINT FKT_facturas_fiscal_autorizaciones, CK_facturas_fiscal_completo,
            CK_facturas_datos_fiscales, CK_facturas_numero_fiscal;
            ALTER TABLE dbo.facturas DROP COLUMN id_autorizacion, numero_fiscal, datos_fiscales;';

    DECLARE @tabla SYSNAME, @sql NVARCHAR(MAX);
    DECLARE c CURSOR LOCAL FAST_FORWARD FOR
        SELECT v.t FROM (VALUES (1, N'fiscal_numeros_anulados'), (2, N'fiscal_autorizaciones'), (3, N'fiscal_puntos_emision'),
                                (4, N'fiscal_establecimientos'), (5, N'fiscal_datos_emisor')) v (orden, t) ORDER BY v.orden;
    OPEN c; FETCH NEXT FROM c INTO @tabla;
    WHILE @@FETCH_STATUS = 0
    BEGIN
        IF EXISTS (SELECT 1 FROM sys.security_predicates WHERE object_id = OBJECT_ID(N'seg.pol_tenant') AND target_object_id = OBJECT_ID(N'dbo.' + @tabla))
        BEGIN
            SET @sql = N'ALTER SECURITY POLICY seg.pol_tenant DROP FILTER PREDICATE ON dbo.' + @tabla
                     + N', DROP BLOCK PREDICATE ON dbo.' + @tabla + N' AFTER INSERT, DROP BLOCK PREDICATE ON dbo.' + @tabla
                     + N' AFTER UPDATE, DROP BLOCK PREDICATE ON dbo.' + @tabla + N' BEFORE UPDATE, DROP BLOCK PREDICATE ON dbo.' + @tabla + N' BEFORE DELETE;';
            EXEC sys.sp_executesql @sql;
        END
        IF OBJECT_ID(N'dbo.' + @tabla, N'U') IS NOT NULL
        BEGIN
            SET @sql = N'DROP TABLE dbo.' + @tabla + N';';
            EXEC sys.sp_executesql @sql;
        END
        FETCH NEXT FROM c INTO @tabla;
    END
    CLOSE c; DEALLOCATE c;

    DELETE x FROM saas.roles_plantilla_permisos x JOIN saas.permisos p ON p.id_permiso = x.id_permiso
    WHERE p.codigo IN ('facturacion.fiscal.ver', 'facturacion.fiscal.editar');
    DELETE FROM saas.permisos WHERE codigo IN ('facturacion.fiscal.ver', 'facturacion.fiscal.editar');

    COMMIT TRANSACTION;
    PRINT N'ROLLBACK 054 aplicado.';
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
*/
