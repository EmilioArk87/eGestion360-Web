-- ============================================================
-- Script   : 057_facturacion_notas_completas.sql
-- Proposito: Fase D del plan de cumplimiento fiscal de Facturacion (brechas B4 y B8; decision D4: notas con lineas): notas de
--            credito y de debito completas, con CAI propio, lineas, ISV por tarifa y saldo a favor del cliente.
--              * Crea 2 tablas de TENANT (id_tenant obligatorio y politica RLS): dbo.nota_detalles (las lineas de la nota, con su ISV)
--                y dbo.nota_aplicaciones (el saldo a favor de una nota de credito aplicado a otra factura del mismo cliente).
--              * Agrega a dbo.notas 24 columnas, todas nulas o con valor por defecto: autorizacion (CAI), numero fiscal de 16 digitos,
--                copia de los datos impresos (JSON), comprobante de origen (numero, CAI y fecha), adquirente copiado de la factura,
--                quien recibe la nota de credito, importes por tarifa (base, ISV 15 y 18, exento, exonerado, alicuota cero), tipo de
--                cambio y el reparto del dinero de la nota de credito (lo que bajo el saldo de la factura, el saldo a favor que dejo y
--                lo que queda por aplicar).
--              * Agrega dos indices unicos de apoyo (UX_notas_tenant_id_nota y UX_factura_detalle_tenant_id_detalle) para las claves
--                foraneas compuestas, y el indice unico del numero fiscal de la nota por empresa.
--            No agrega permisos: aplicar el saldo a favor de una nota usa facturacion.pago.aplicar.
--            Solo AGREGA: no borra ni modifica ninguna fila existente. Se detiene si dbo.notas ya tiene filas (las notas del modelo
--            anterior no tienen lineas ni CAI y habria que migrarlas a mano; en produccion hay 0).
--            El codigo de la fase D lo NECESITA: se aplica ANTES de publicarlo. La aplicacion publicada ignora las columnas y tablas
--            nuevas.
-- Autor    : eGestion360-Web
-- Fecha    : 2026-12-16
-- BD       : eBD_SPD
-- Requiere : 025 a 037 (id_tenant, claves compuestas y seg.pol_tenant), 054 (fiscal_autorizaciones y numero fiscal) y 055 (clase de ISV).
-- Rollback : ver la seccion ROLLBACK al final (se detiene si hay notas, lineas o aplicaciones nuevas).
-- ============================================================
-- Que hace:
--   1. PRECHECK (no cambia nada). Aborta, nombrando el problema, si faltan los scripts previos, si los objetos nuevos existen a
--      medias, si una tabla existe con columnas distintas o si dbo.notas tiene filas antes de agregarle las columnas.
--   2. CAMBIO (una sola transaccion): tablas, columnas, restricciones, indices y predicados de RLS. Solo crea lo que falta.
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
IF OBJECT_ID(N'tempdb..#precheck_057') IS NOT NULL DROP TABLE #precheck_057;
IF OBJECT_ID(N'tempdb..#columnas_057') IS NOT NULL DROP TABLE #columnas_057;
IF OBJECT_ID(N'tempdb..#nuevas_notas_057') IS NOT NULL DROP TABLE #nuevas_notas_057;

-- Columnas esperadas de las dos tablas nuevas (una prueba las compara con el modelo de EF).
CREATE TABLE #columnas_057 (
    tabla    SYSNAME COLLATE DATABASE_DEFAULT NOT NULL,
    columna  SYSNAME COLLATE DATABASE_DEFAULT NOT NULL,
    PRIMARY KEY (tabla, columna)
);
INSERT INTO #columnas_057 (tabla, columna) VALUES
    (N'dbo.nota_detalles', N'id_nota_detalle'), (N'dbo.nota_detalles', N'id_tenant'), (N'dbo.nota_detalles', N'id_nota'),
    (N'dbo.nota_detalles', N'numero_linea'), (N'dbo.nota_detalles', N'id_factura_detalle'), (N'dbo.nota_detalles', N'id_producto'),
    (N'dbo.nota_detalles', N'descripcion'), (N'dbo.nota_detalles', N'cantidad'), (N'dbo.nota_detalles', N'precio_unitario'),
    (N'dbo.nota_detalles', N'id_impuesto'), (N'dbo.nota_detalles', N'impuesto_tasa'), (N'dbo.nota_detalles', N'clase_isv'),
    (N'dbo.nota_detalles', N'base_imponible'), (N'dbo.nota_detalles', N'monto_impuesto'), (N'dbo.nota_detalles', N'total_linea'),
    (N'dbo.nota_aplicaciones', N'id_aplicacion'), (N'dbo.nota_aplicaciones', N'id_tenant'), (N'dbo.nota_aplicaciones', N'id_nota'),
    (N'dbo.nota_aplicaciones', N'id_factura'), (N'dbo.nota_aplicaciones', N'monto'), (N'dbo.nota_aplicaciones', N'fecha_aplicacion'),
    (N'dbo.nota_aplicaciones', N'creado_por');

-- Las 24 columnas que se agregan a dbo.notas (una prueba las compara con el modelo de EF).
CREATE TABLE #nuevas_notas_057 (columna SYSNAME COLLATE DATABASE_DEFAULT NOT NULL PRIMARY KEY);
INSERT INTO #nuevas_notas_057 (columna) VALUES
    (N'id_autorizacion'), (N'numero_fiscal'), (N'cai_numero'), (N'datos_fiscales'), (N'tipo_cambio'),
    (N'origen_numero'), (N'origen_cai'), (N'origen_fecha'),
    (N'tipo_adquirente'), (N'adquirente_nombre'), (N'adquirente_tipo_documento'), (N'adquirente_documento'),
    (N'receptor_nombre'), (N'receptor_tipo_documento'), (N'receptor_documento'),
    (N'base_imponible'), (N'isv_15'), (N'isv_18'), (N'exento'), (N'exonerado'), (N'tasa_cero'),
    (N'aplicado_a_factura'), (N'saldo_favor_inicial'), (N'saldo_favor');

DECLARE @errores NVARCHAR(MAX) = N'';

-- a) scripts previos
IF OBJECT_ID(N'saas.tenants', N'U') IS NULL SET @errores += N' Falta la tabla saas.tenants (script 025).';
IF OBJECT_ID(N'dbo.notas', N'U') IS NULL SET @errores += N' Falta la tabla dbo.notas.';
ELSE IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.notas') AND name = N'id_tenant' AND is_nullable = 0)
    SET @errores += N' dbo.notas no tiene id_tenant obligatorio (scripts 029 y 034).';
IF OBJECT_ID(N'dbo.factura_detalle', N'U') IS NULL SET @errores += N' Falta la tabla dbo.factura_detalle.';
IF OBJECT_ID(N'dbo.facturas', N'U') IS NULL SET @errores += N' Falta la tabla dbo.facturas.';
ELSE IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_facturas_tenant_id_factura' AND object_id = OBJECT_ID(N'dbo.facturas'))
    SET @errores += N' Falta el indice unico UX_facturas_tenant_id_factura (script 034).';
IF OBJECT_ID(N'dbo.productos_servicios', N'U') IS NULL OR OBJECT_ID(N'dbo.impuestos', N'U') IS NULL
    SET @errores += N' Faltan las tablas dbo.productos_servicios o dbo.impuestos.';
IF OBJECT_ID(N'dbo.fiscal_autorizaciones', N'U') IS NULL SET @errores += N' Falta la tabla dbo.fiscal_autorizaciones (script 054).';
IF COL_LENGTH(N'dbo.factura_detalle', N'clase_isv') IS NULL SET @errores += N' Falta la columna dbo.factura_detalle.clase_isv (script 055).';
IF OBJECT_ID(N'seg.fn_tenant_actual') IS NULL SET @errores += N' Falta la funcion seg.fn_tenant_actual (script 036).';
IF NOT EXISTS (SELECT 1 FROM sys.security_policies WHERE name = N'pol_tenant' AND schema_id = SCHEMA_ID(N'seg'))
    SET @errores += N' Falta la politica seg.pol_tenant (script 036).';

-- b) estado de los objetos nuevos: ninguno (primera vez) o todos (ya aplicado); a medias, no
DECLARE @tablasExisten INT = (SELECT COUNT(*) FROM (SELECT DISTINCT tabla FROM #columnas_057) t WHERE OBJECT_ID(t.tabla, N'U') IS NOT NULL);
DECLARE @columnasNotas INT = (SELECT COUNT(*) FROM sys.columns c JOIN #nuevas_notas_057 n ON n.columna = c.name WHERE c.object_id = OBJECT_ID(N'dbo.notas'));
IF NOT ((@tablasExisten = 0 AND @columnasNotas = 0) OR (@tablasExisten = 2 AND @columnasNotas = 24))
    SET @errores += CONCAT(N' Los objetos de este script existen a medias (', @tablasExisten, N' de 2 tablas y ', @columnasNotas,
                           N' de 24 columnas de dbo.notas). Revisar a mano antes de seguir.');

SELECT @errores += N' La tabla ' + x.tabla + N' no tiene la columna ' + x.columna + N'.'
FROM #columnas_057 x
WHERE OBJECT_ID(x.tabla, N'U') IS NOT NULL
  AND NOT EXISTS (SELECT 1 FROM sys.columns c WHERE c.object_id = OBJECT_ID(x.tabla) AND c.name = x.columna);

SELECT @errores += N' La tabla ' + SCHEMA_NAME(o.schema_id) + N'.' + o.name + N' tiene una columna no prevista: ' + c.name + N'.'
FROM sys.objects o
JOIN sys.columns c ON c.object_id = o.object_id
WHERE o.type = 'U'
  AND (SCHEMA_NAME(o.schema_id) + N'.' + o.name) IN (SELECT DISTINCT tabla FROM #columnas_057)
  AND NOT EXISTS (SELECT 1 FROM #columnas_057 x WHERE x.tabla = (SCHEMA_NAME(o.schema_id) + N'.' + o.name) AND x.columna = c.name);

-- c) las notas del modelo anterior no tienen lineas ni CAI: este script no las migra. sys.partitions no pasa por la RLS (cuenta las
--    filas reales aunque la politica este encendida y la sesion no tenga tenant).
DECLARE @notasExistentes BIGINT = (SELECT SUM(p.rows) FROM sys.partitions p WHERE p.object_id = OBJECT_ID(N'dbo.notas') AND p.index_id IN (0, 1));
IF @columnasNotas = 0 AND COALESCE(@notasExistentes, 0) > 0
    SET @errores += CONCAT(N' dbo.notas tiene ', @notasExistentes, N' fila(s) del modelo anterior (sin lineas ni CAI). Este script no las migra: decidir a mano antes de seguir.');

IF LEN(@errores) > 0
BEGIN
    DECLARE @mensaje NVARCHAR(2048) = LEFT(N'PRECHECK 057 no paso, no se cambio nada:' + @errores, 2048);
    THROW 50057, @mensaje, 1;
END

CREATE TABLE #precheck_057 (ok BIT NOT NULL);
INSERT INTO #precheck_057 (ok) VALUES (1);

PRINT CONCAT(N'PRECHECK 057 correcto. Tablas nuevas ya existentes: ', @tablasExisten, N' de 2. Columnas nuevas en dbo.notas: ', @columnasNotas,
             N' de 24. Notas existentes: ', COALESCE(@notasExistentes, 0), N'.');
GO

-- ------------------------------------------------------------
-- CAMBIO (una transaccion) + POSTCHECK
-- ------------------------------------------------------------
IF OBJECT_ID(N'tempdb..#precheck_057') IS NULL
    THROW 50057, N'Falta la marca del PRECHECK: ejecute todo el archivo en una sola sesion. Abortar.', 1;

DECLARE @tablasNuevas INT = (SELECT COUNT(*) FROM (SELECT DISTINCT tabla FROM #columnas_057) t WHERE OBJECT_ID(t.tabla, N'U') IS NULL);
DECLARE @predicadosNuevos INT = 0;
DECLARE @columnasNuevas INT = 0;
DECLARE @indicesNuevos INT = 0;
DECLARE @malas INT;
DECLARE @filasNotasAntes BIGINT = (SELECT SUM(p.rows) FROM sys.partitions p WHERE p.object_id = OBJECT_ID(N'dbo.notas') AND p.index_id IN (0, 1));
DECLARE @filasNotasDespues BIGINT;
DECLARE @filasFacturasAntes BIGINT = (SELECT SUM(p.rows) FROM sys.partitions p WHERE p.object_id = OBJECT_ID(N'dbo.facturas') AND p.index_id IN (0, 1));
DECLARE @filasFacturasDespues BIGINT;

BEGIN TRY
    BEGIN TRANSACTION;

    -- 1. Indices unicos de apoyo para las claves foraneas compuestas (el id ya es unico: no pueden fallar)
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_notas_tenant_id_nota' AND object_id = OBJECT_ID(N'dbo.notas'))
    BEGIN
        EXEC sys.sp_executesql N'CREATE UNIQUE INDEX UX_notas_tenant_id_nota ON dbo.notas (id_tenant, id_nota);';
        SET @indicesNuevos += 1;
    END
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_factura_detalle_tenant_id_detalle' AND object_id = OBJECT_ID(N'dbo.factura_detalle'))
    BEGIN
        EXEC sys.sp_executesql N'CREATE UNIQUE INDEX UX_factura_detalle_tenant_id_detalle ON dbo.factura_detalle (id_tenant, id_factura_detalle);';
        SET @indicesNuevos += 1;
    END

    -- 2. dbo.notas: autorizacion, numero fiscal, copia de lo impreso, origen, adquirente, receptor, importes y reparto del dinero
    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.notas') AND name = N'id_autorizacion')
    BEGIN
        EXEC sys.sp_executesql N'ALTER TABLE dbo.notas ADD
            id_autorizacion            INT            NULL,
            numero_fiscal              VARCHAR(19)    NULL,
            cai_numero                 VARCHAR(50)    NULL,
            datos_fiscales             NVARCHAR(MAX)  NULL,
            tipo_cambio                DECIMAL(18,8)  NOT NULL CONSTRAINT DF_notas_tipo_cambio DEFAULT 1,
            origen_numero              NVARCHAR(30)   NULL,
            origen_cai                 VARCHAR(50)    NULL,
            origen_fecha               DATE           NULL,
            tipo_adquirente            VARCHAR(20)    NULL,
            adquirente_nombre          NVARCHAR(200)  NULL,
            adquirente_tipo_documento  VARCHAR(20)    NULL,
            adquirente_documento       NVARCHAR(50)   NULL,
            receptor_nombre            NVARCHAR(200)  NULL,
            receptor_tipo_documento    VARCHAR(20)    NULL,
            receptor_documento         NVARCHAR(50)   NULL,
            base_imponible             DECIMAL(18,2)  NOT NULL CONSTRAINT DF_notas_base_imponible DEFAULT 0,
            isv_15                     DECIMAL(18,2)  NOT NULL CONSTRAINT DF_notas_isv_15 DEFAULT 0,
            isv_18                     DECIMAL(18,2)  NOT NULL CONSTRAINT DF_notas_isv_18 DEFAULT 0,
            exento                     DECIMAL(18,2)  NOT NULL CONSTRAINT DF_notas_exento DEFAULT 0,
            exonerado                  DECIMAL(18,2)  NOT NULL CONSTRAINT DF_notas_exonerado DEFAULT 0,
            tasa_cero                  DECIMAL(18,2)  NOT NULL CONSTRAINT DF_notas_tasa_cero DEFAULT 0,
            aplicado_a_factura         DECIMAL(18,2)  NOT NULL CONSTRAINT DF_notas_aplicado_a_factura DEFAULT 0,
            saldo_favor_inicial        DECIMAL(18,2)  NOT NULL CONSTRAINT DF_notas_saldo_favor_inicial DEFAULT 0,
            saldo_favor                DECIMAL(18,2)  NOT NULL CONSTRAINT DF_notas_saldo_favor DEFAULT 0;';
        SET @columnasNuevas = 24;
    END

    -- 3. Restricciones de dbo.notas (en un lote aparte: las columnas nuevas ya existen)
    IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_notas_numero_fiscal' AND parent_object_id = OBJECT_ID(N'dbo.notas'))
        EXEC sys.sp_executesql N'ALTER TABLE dbo.notas WITH CHECK ADD
            CONSTRAINT CK_notas_numero_fiscal CHECK (numero_fiscal IS NULL OR numero_fiscal LIKE ''[0-9][0-9][0-9]-[0-9][0-9][0-9]-[0-9][0-9]-[0-9][0-9][0-9][0-9][0-9][0-9][0-9][0-9]''),
            CONSTRAINT CK_notas_datos_fiscales CHECK (datos_fiscales IS NULL OR ISJSON(datos_fiscales) = 1),
            CONSTRAINT CK_notas_fiscal_completo CHECK ((id_autorizacion IS NULL AND numero_fiscal IS NULL AND cai_numero IS NULL)
                                                    OR (id_autorizacion IS NOT NULL AND numero_fiscal IS NOT NULL AND cai_numero IS NOT NULL)),
            CONSTRAINT CK_notas_tipo_cambio CHECK (tipo_cambio > 0),
            CONSTRAINT CK_notas_importes CHECK (base_imponible >= 0 AND isv_15 >= 0 AND isv_18 >= 0 AND exento >= 0 AND exonerado >= 0 AND tasa_cero >= 0),
            CONSTRAINT CK_notas_total_con_lineas CHECK (id_autorizacion IS NULL OR monto = base_imponible + isv_15 + isv_18),
            CONSTRAINT CK_notas_saldos CHECK (aplicado_a_factura >= 0 AND saldo_favor_inicial >= 0 AND saldo_favor >= 0
                                          AND saldo_favor <= saldo_favor_inicial AND aplicado_a_factura + saldo_favor_inicial <= monto),
            CONSTRAINT CK_notas_saldos_solo_credito CHECK (tipo = ''credito'' OR (aplicado_a_factura = 0 AND saldo_favor_inicial = 0 AND saldo_favor = 0));';

    IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FKT_notas_fiscal_autorizaciones' AND parent_object_id = OBJECT_ID(N'dbo.notas'))
        EXEC sys.sp_executesql N'ALTER TABLE dbo.notas ADD CONSTRAINT FKT_notas_fiscal_autorizaciones FOREIGN KEY (id_tenant, id_empresa, id_autorizacion)
            REFERENCES dbo.fiscal_autorizaciones (id_tenant, id_empresa, id_autorizacion);';

    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_notas_empresa_numero_fiscal' AND object_id = OBJECT_ID(N'dbo.notas'))
        EXEC sys.sp_executesql N'CREATE UNIQUE INDEX UX_notas_empresa_numero_fiscal ON dbo.notas (id_empresa, numero_fiscal) WHERE numero_fiscal IS NOT NULL;';

    -- 4. Lineas de la nota
    IF OBJECT_ID(N'dbo.nota_detalles', N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.nota_detalles (
            id_nota_detalle     INT            IDENTITY(1,1) NOT NULL,
            id_tenant           INT            NOT NULL,
            id_nota             INT            NOT NULL,
            numero_linea        INT            NOT NULL,
            id_factura_detalle  INT            NULL,
            id_producto         INT            NULL,
            descripcion         NVARCHAR(300)  NOT NULL,
            cantidad            DECIMAL(18,4)  NOT NULL,
            precio_unitario     DECIMAL(18,4)  NOT NULL,
            id_impuesto         INT            NULL,
            impuesto_tasa       DECIMAL(9,4)   NOT NULL,
            clase_isv           VARCHAR(10)    NOT NULL,
            base_imponible      DECIMAL(18,2)  NOT NULL,
            monto_impuesto      DECIMAL(18,2)  NOT NULL,
            total_linea         DECIMAL(18,2)  NOT NULL,
            CONSTRAINT PK_nota_detalles PRIMARY KEY CLUSTERED (id_nota_detalle),
            CONSTRAINT UX_nota_detalles_nota_linea UNIQUE (id_nota, numero_linea),
            CONSTRAINT CK_nota_detalles_linea CHECK (numero_linea >= 1),
            CONSTRAINT CK_nota_detalles_cantidad CHECK (cantidad >= 0 AND precio_unitario >= 0),
            CONSTRAINT CK_nota_detalles_importes CHECK (base_imponible > 0 AND monto_impuesto >= 0 AND total_linea = base_imponible + monto_impuesto),
            CONSTRAINT CK_nota_detalles_clase CHECK (clase_isv IN ('gravado', 'exento', 'exonerado', 'tasa_cero')),
            CONSTRAINT FKT_nota_detalles_notas_id_nota FOREIGN KEY (id_tenant, id_nota) REFERENCES dbo.notas (id_tenant, id_nota),
            CONSTRAINT FKT_nota_detalles_factura_detalle FOREIGN KEY (id_tenant, id_factura_detalle) REFERENCES dbo.factura_detalle (id_tenant, id_factura_detalle),
            CONSTRAINT FKT_nota_detalles_productos_servicios_id_producto FOREIGN KEY (id_tenant, id_producto) REFERENCES dbo.productos_servicios (id_tenant, id_producto),
            CONSTRAINT FKT_nota_detalles_impuestos_id_impuesto FOREIGN KEY (id_tenant, id_impuesto) REFERENCES dbo.impuestos (id_tenant, id_impuesto)
        );
        CREATE INDEX IX_nota_detalles_tenant ON dbo.nota_detalles (id_tenant);
        CREATE INDEX IX_nota_detalles_factura_detalle ON dbo.nota_detalles (id_factura_detalle) WHERE id_factura_detalle IS NOT NULL;
    END

    -- 5. Aplicaciones del saldo a favor de una nota de credito a otra factura
    IF OBJECT_ID(N'dbo.nota_aplicaciones', N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.nota_aplicaciones (
            id_aplicacion     INT            IDENTITY(1,1) NOT NULL,
            id_tenant         INT            NOT NULL,
            id_nota           INT            NOT NULL,
            id_factura        INT            NOT NULL,
            monto             DECIMAL(18,2)  NOT NULL,
            fecha_aplicacion  DATETIME2(3)   NOT NULL CONSTRAINT DF_nota_aplicaciones_fecha DEFAULT SYSUTCDATETIME(),
            creado_por        NVARCHAR(100)  NOT NULL,
            CONSTRAINT PK_nota_aplicaciones PRIMARY KEY CLUSTERED (id_aplicacion),
            CONSTRAINT CK_nota_aplicaciones_monto CHECK (monto > 0),
            CONSTRAINT FKT_nota_aplicaciones_notas_id_nota FOREIGN KEY (id_tenant, id_nota) REFERENCES dbo.notas (id_tenant, id_nota),
            CONSTRAINT FKT_nota_aplicaciones_facturas_id_factura FOREIGN KEY (id_tenant, id_factura) REFERENCES dbo.facturas (id_tenant, id_factura)
        );
        CREATE INDEX IX_nota_aplicaciones_tenant ON dbo.nota_aplicaciones (id_tenant);
        CREATE INDEX IX_nota_aplicaciones_nota ON dbo.nota_aplicaciones (id_nota);
        CREATE INDEX IX_nota_aplicaciones_factura ON dbo.nota_aplicaciones (id_factura);
    END

    -- 6. Politica: cada tabla nueva entra con las mismas funciones que las demas de tenant (1 filtro y 4 bloqueos).
    --    ALTER SECURITY POLICY ... ADD no cambia el estado (encendida o apagada) de la politica.
    IF NOT EXISTS (SELECT 1 FROM sys.security_predicates WHERE object_id = OBJECT_ID(N'seg.pol_tenant') AND target_object_id = OBJECT_ID(N'dbo.nota_detalles'))
    BEGIN
        EXEC sys.sp_executesql N'ALTER SECURITY POLICY seg.pol_tenant
    ADD FILTER PREDICATE seg.fn_tenant_actual(id_tenant) ON dbo.nota_detalles,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON dbo.nota_detalles AFTER INSERT,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON dbo.nota_detalles AFTER UPDATE,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON dbo.nota_detalles BEFORE UPDATE,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON dbo.nota_detalles BEFORE DELETE;';
        SET @predicadosNuevos += 5;
    END
    IF NOT EXISTS (SELECT 1 FROM sys.security_predicates WHERE object_id = OBJECT_ID(N'seg.pol_tenant') AND target_object_id = OBJECT_ID(N'dbo.nota_aplicaciones'))
    BEGIN
        EXEC sys.sp_executesql N'ALTER SECURITY POLICY seg.pol_tenant
    ADD FILTER PREDICATE seg.fn_tenant_actual(id_tenant) ON dbo.nota_aplicaciones,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON dbo.nota_aplicaciones AFTER INSERT,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON dbo.nota_aplicaciones AFTER UPDATE,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON dbo.nota_aplicaciones BEFORE UPDATE,
    ADD BLOCK PREDICATE seg.fn_tenant_actual(id_tenant) ON dbo.nota_aplicaciones BEFORE DELETE;';
        SET @predicadosNuevos += 5;
    END

    -- 7. POSTCHECK (dentro de la transaccion: si algo no cuadra, se revierte todo)
    SELECT @malas = COUNT(*)
    FROM #columnas_057 x
    WHERE NOT EXISTS (SELECT 1 FROM sys.columns c WHERE c.object_id = OBJECT_ID(x.tabla) AND c.name = x.columna);
    IF @malas > 0 THROW 50057, N'POSTCHECK: a alguna tabla nueva le falta una columna. Se revierte.', 1;

    SELECT @malas = COUNT(*)
    FROM #nuevas_notas_057 n
    WHERE NOT EXISTS (SELECT 1 FROM sys.columns c WHERE c.object_id = OBJECT_ID(N'dbo.notas') AND c.name = n.columna);
    IF @malas > 0 THROW 50057, N'POSTCHECK: a dbo.notas le falta alguna de las 24 columnas nuevas. Se revierte.', 1;

    SELECT @malas = COUNT(*)
    FROM (SELECT DISTINCT tabla FROM #columnas_057) t
    WHERE (SELECT COUNT(*) FROM sys.security_predicates p WHERE p.object_id = OBJECT_ID(N'seg.pol_tenant') AND p.target_object_id = OBJECT_ID(t.tabla)
             AND p.predicate_definition LIKE N'%fn_tenant_actual%') <> 5
       OR (SELECT COUNT(*) FROM sys.security_predicates p WHERE p.object_id = OBJECT_ID(N'seg.pol_tenant') AND p.target_object_id = OBJECT_ID(t.tabla)
             AND p.predicate_type_desc = N'FILTER') <> 1;
    IF @malas > 0 THROW 50057, N'POSTCHECK: alguna tabla nueva no tiene su filtro y sus cuatro bloqueos de seg.fn_tenant_actual. Se revierte.', 1;

    SELECT @malas = COUNT(*)
    FROM (VALUES (N'CK_notas_numero_fiscal'), (N'CK_notas_datos_fiscales'), (N'CK_notas_fiscal_completo'), (N'CK_notas_tipo_cambio'),
                 (N'CK_notas_importes'), (N'CK_notas_total_con_lineas'), (N'CK_notas_saldos'), (N'CK_notas_saldos_solo_credito')) v (nombre)
    WHERE NOT EXISTS (SELECT 1 FROM sys.check_constraints k WHERE k.name = v.nombre AND k.parent_object_id = OBJECT_ID(N'dbo.notas')
                      AND k.is_disabled = 0 AND k.is_not_trusted = 0);
    IF @malas > 0 THROW 50057, N'POSTCHECK: alguna restriccion CHECK de dbo.notas falta o no es confiable. Se revierte.', 1;

    SELECT @malas = COUNT(*)
    FROM (VALUES (N'FKT_notas_fiscal_autorizaciones', N'notas'), (N'FKT_nota_detalles_notas_id_nota', N'nota_detalles'),
                 (N'FKT_nota_detalles_factura_detalle', N'nota_detalles'), (N'FKT_nota_detalles_productos_servicios_id_producto', N'nota_detalles'),
                 (N'FKT_nota_detalles_impuestos_id_impuesto', N'nota_detalles'), (N'FKT_nota_aplicaciones_notas_id_nota', N'nota_aplicaciones'),
                 (N'FKT_nota_aplicaciones_facturas_id_factura', N'nota_aplicaciones')) v (nombre, tabla)
    WHERE NOT EXISTS (SELECT 1 FROM sys.foreign_keys f WHERE f.name = v.nombre AND f.parent_object_id = OBJECT_ID(N'dbo.' + v.tabla)
                      AND f.is_disabled = 0 AND f.is_not_trusted = 0);
    IF @malas > 0 THROW 50057, N'POSTCHECK: alguna de las 7 claves foraneas compuestas falta o no es confiable. Se revierte.', 1;

    SELECT @malas = COUNT(*)
    FROM (VALUES (N'UX_notas_tenant_id_nota', N'notas'), (N'UX_factura_detalle_tenant_id_detalle', N'factura_detalle'), (N'UX_notas_empresa_numero_fiscal', N'notas')) v (nombre, tabla)
    WHERE NOT EXISTS (SELECT 1 FROM sys.indexes i WHERE i.name = v.nombre AND i.object_id = OBJECT_ID(N'dbo.' + v.tabla) AND i.is_unique = 1);
    IF @malas > 0 THROW 50057, N'POSTCHECK: falta alguno de los indices unicos. Se revierte.', 1;

    SELECT @filasNotasDespues = SUM(p.rows) FROM sys.partitions p WHERE p.object_id = OBJECT_ID(N'dbo.notas') AND p.index_id IN (0, 1);
    IF COALESCE(@filasNotasAntes, 0) <> COALESCE(@filasNotasDespues, 0)
        THROW 50057, N'POSTCHECK: dbo.notas cambio de numero de filas. Se revierte.', 1;
    SELECT @filasFacturasDespues = SUM(p.rows) FROM sys.partitions p WHERE p.object_id = OBJECT_ID(N'dbo.facturas') AND p.index_id IN (0, 1);
    IF COALESCE(@filasFacturasAntes, 0) <> COALESCE(@filasFacturasDespues, 0)
        THROW 50057, N'POSTCHECK: dbo.facturas cambio de numero de filas. Se revierte.', 1;

    COMMIT TRANSACTION;

    IF @tablasNuevas = 0 AND @predicadosNuevos = 0 AND @columnasNuevas = 0 AND @indicesNuevos = 0
        PRINT N'Nada que hacer: el script 057 ya estaba aplicado.';
    ELSE
        PRINT CONCAT(N'CAMBIO 057 aplicado: ', @tablasNuevas, N' tabla(s), ', @predicadosNuevos, N' predicado(s) RLS, ', @columnasNuevas,
                     N' columna(s) en dbo.notas y ', @indicesNuevos, N' indice(s) de apoyo. Ninguna fila existente cambio.');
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
WHERE t.schema_id = SCHEMA_ID(N'dbo') AND t.name IN (N'notas', N'nota_detalles', N'nota_aplicaciones')
ORDER BY t.name;
GO

-- ------------------------------------------------------------
-- ROLLBACK (reversa; NO ejecutar sin aprobacion /alerta-bd)
--   Quita las 2 tablas, las 24 columnas de dbo.notas, sus restricciones, los indices de apoyo y los predicados. Publicar antes el
--   codigo anterior. Se detiene si hay lineas, aplicaciones o notas con CAI (sys.partitions no pasa por la RLS: cuenta las filas
--   reales): esos datos fiscales no se borran sin una decision expresa.
-- ------------------------------------------------------------
/*
SET XACT_ABORT ON;
BEGIN TRY
    BEGIN TRANSACTION;

    IF EXISTS (SELECT 1 FROM sys.tables t JOIN sys.partitions p ON p.object_id = t.object_id AND p.index_id IN (0, 1)
               WHERE t.schema_id = SCHEMA_ID(N'dbo') AND t.name IN (N'nota_detalles', N'nota_aplicaciones') AND p.rows > 0)
        THROW 50057, N'ROLLBACK 057 detenido: hay lineas o aplicaciones de notas y se perderian. Decidirlo expresamente antes de seguir.', 1;
    IF COL_LENGTH(N'dbo.notas', N'numero_fiscal') IS NOT NULL
    BEGIN
        DECLARE @conCai INT;
        EXEC sys.sp_executesql N'SELECT @n = COUNT(*) FROM dbo.notas WHERE numero_fiscal IS NOT NULL;', N'@n INT OUTPUT', @n = @conCai OUTPUT;
        -- Con la RLS encendida y sin tenant la cuenta sale en cero: por eso tambien se mira el total de filas.
        IF @conCai > 0 OR EXISTS (SELECT 1 FROM sys.partitions p WHERE p.object_id = OBJECT_ID(N'dbo.notas') AND p.index_id IN (0, 1) AND p.rows > 0)
            THROW 50057, N'ROLLBACK 057 detenido: dbo.notas tiene filas (posibles notas con CAI). Decidirlo expresamente antes de seguir.', 1;
    END

    DECLARE @tabla SYSNAME, @sql NVARCHAR(MAX);
    DECLARE c CURSOR LOCAL FAST_FORWARD FOR
        SELECT v.t FROM (VALUES (1, N'nota_aplicaciones'), (2, N'nota_detalles')) v (orden, t) ORDER BY v.orden;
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

    IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_notas_empresa_numero_fiscal' AND object_id = OBJECT_ID(N'dbo.notas'))
        DROP INDEX UX_notas_empresa_numero_fiscal ON dbo.notas;
    IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.notas') AND name = N'id_autorizacion')
        EXEC sys.sp_executesql N'ALTER TABLE dbo.notas DROP CONSTRAINT FKT_notas_fiscal_autorizaciones, CK_notas_saldos_solo_credito, CK_notas_saldos,
            CK_notas_total_con_lineas, CK_notas_importes, CK_notas_tipo_cambio, CK_notas_fiscal_completo, CK_notas_datos_fiscales, CK_notas_numero_fiscal,
            DF_notas_tipo_cambio, DF_notas_base_imponible, DF_notas_isv_15, DF_notas_isv_18, DF_notas_exento, DF_notas_exonerado, DF_notas_tasa_cero,
            DF_notas_aplicado_a_factura, DF_notas_saldo_favor_inicial, DF_notas_saldo_favor;
            ALTER TABLE dbo.notas DROP COLUMN id_autorizacion, numero_fiscal, cai_numero, datos_fiscales, tipo_cambio, origen_numero, origen_cai,
                origen_fecha, tipo_adquirente, adquirente_nombre, adquirente_tipo_documento, adquirente_documento, receptor_nombre,
                receptor_tipo_documento, receptor_documento, base_imponible, isv_15, isv_18, exento, exonerado, tasa_cero,
                aplicado_a_factura, saldo_favor_inicial, saldo_favor;';

    IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_notas_tenant_id_nota' AND object_id = OBJECT_ID(N'dbo.notas'))
        DROP INDEX UX_notas_tenant_id_nota ON dbo.notas;
    IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_factura_detalle_tenant_id_detalle' AND object_id = OBJECT_ID(N'dbo.factura_detalle'))
        DROP INDEX UX_factura_detalle_tenant_id_detalle ON dbo.factura_detalle;

    COMMIT TRANSACTION;
    PRINT N'ROLLBACK 057 aplicado.';
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
*/
