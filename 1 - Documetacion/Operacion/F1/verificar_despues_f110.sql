-- ============================================================
-- Archivo  : verificar_despues_f110.sql
-- Proposito: Comprobacion de SOLO LECTURA del estado de eBD_SPD DESPUES de los scripts de la F1.10c: el 052 (bloqueos en las tablas del
--            plano de control) y, si ya se aplico, el 053 (retiro de lo que la aplicacion no usa). Comprueba:
--              * 1xx: la funcion seg.fn_tenant_nuevo y los 16 bloqueos (4 en cada una de saas.tenants, saas.tenant_planes,
--                saas.membresias y saas.invitaciones), con su operacion y su funcion, y NINGUN filtro: leerlas sigue abierto;
--              * 2xx: que hacen esas funciones en una conexion sin suscriptor (como esta): fn_tenant_actual no deja escribir en las
--                filas de nadie; y que las tablas del inicio de sesion se siguen leyendo;
--              * 3xx: la politica encendida y con todas las tablas que ya cubria;
--              * 4xx: antes del 053, que dbo.empresa_roles.es_admin tiene su valor por defecto 0 (sin el, el codigo de la F1.10c no
--                podria crear roles); despues del 053, que no queda nada de lo retirado.
--            La fila 400 dice en cual de los dos momentos esta la base. Antes de aplicar el 052 da FALLA.
-- Salida   : una fila por comprobacion (comprobacion, esperado, obtenido, estado 'OK' o 'FALLA') y una fila final RESUMEN.
-- Uso      : ejecutar con ejecutar_verificacion.ps1 (ver LEEME_F110.md). No escribe nada.
-- BD       : eBD_SPD
-- ============================================================
SET NOCOUNT ON;

WITH
esp (tabla, operacion, funcion) AS (
    SELECT t.tabla, o.operacion, CASE WHEN t.tabla = N'saas.tenants' AND o.operacion = N'AFTER INSERT' THEN N'fn_tenant_nuevo' ELSE N'fn_tenant_actual' END
    FROM (VALUES (N'saas.tenants'), (N'saas.tenant_planes'), (N'saas.membresias'), (N'saas.invitaciones')) t (tabla)
    CROSS JOIN (VALUES (N'AFTER INSERT'), (N'AFTER UPDATE'), (N'BEFORE UPDATE'), (N'BEFORE DELETE')) o (operacion)
),
pred AS (
    SELECT p.target_object_id, p.predicate_type_desc AS tipo, p.operation_desc COLLATE DATABASE_DEFAULT AS operacion, p.predicate_definition AS definicion
    FROM sys.security_predicates p
    WHERE p.object_id = OBJECT_ID(N'seg.pol_tenant')
),
viejo (objeto) AS (
    SELECT v.objeto
    FROM (VALUES (N'retirado.EmailConfiguration'), (N'retirado.paises'), (N'retirado.usuarios'), (N'retirado.usuarios_empresas'),
                 (N'retirado.SP_ConfigurarHostingerEmail'), (N'retirado.sp_GetActiveEmailConfiguration'), (N'retirado.sp_SetDefaultEmailConfiguration'),
                 (N'retirado.sp_SetDefaultEmailConfigurationSafe'), (N'retirado.sp_UpdateEmailTestStats'), (N'retirado.TR_EmailConfiguration_UpdatedAt'),
                 (N'dbo.respaldo_personas_019'), (N'dbo.empresa_rol_permisos')) v (objeto)
),
c AS (
    SELECT CASE WHEN OBJECT_ID(N'dbo.empresa_rol_permisos', N'U') IS NULL THEN 1 ELSE 0 END AS con053,
           (SELECT COUNT(*) FROM esp e WHERE EXISTS (SELECT 1 FROM pred p WHERE p.target_object_id = OBJECT_ID(e.tabla) AND p.tipo = N'BLOCK'
                                                       AND p.operacion = e.operacion AND p.definicion LIKE N'%' + e.funcion + N'%')) AS bloqueos,
           (SELECT COUNT(*) FROM pred p WHERE p.target_object_id IN (SELECT OBJECT_ID(tabla) FROM esp)) AS pred_control,
           (SELECT COUNT(*) FROM pred p WHERE p.target_object_id IN (SELECT OBJECT_ID(tabla) FROM esp) AND p.tipo = N'FILTER') AS filtros_control,
           (SELECT COUNT(DISTINCT p.target_object_id) FROM pred p) AS tablas,
           (SELECT COUNT(*) FROM pred p WHERE p.target_object_id = OBJECT_ID(N'dbo.empresas')) AS pred_empresas,
           (SELECT COUNT(*) FROM sys.columns col JOIN sys.tables t ON t.object_id = col.object_id
            WHERE col.name = N'id_tenant' AND SCHEMA_NAME(t.schema_id) IN (N'dbo', N'psi') AND t.name <> N'domain_events') AS tablas_con_tenant,
           (SELECT COUNT(*) FROM viejo WHERE OBJECT_ID(objeto) IS NOT NULL) AS viejos,
           CASE WHEN SCHEMA_ID(N'retirado') IS NULL THEN 0 ELSE 1 END AS esquema_viejo,
           CASE WHEN COL_LENGTH(N'dbo.empresa_roles', N'es_admin') IS NULL THEN 0 ELSE 1 END AS columna_vieja,
           (SELECT d.definition FROM sys.default_constraints d
            WHERE d.name = N'DF_empresa_roles_es_admin' AND d.parent_object_id = OBJECT_ID(N'dbo.empresa_roles')) AS defecto
),
r (orden, comprobacion, esperado, obtenido) AS (
    SELECT v.orden, v.comprobacion, v.esperado, v.obtenido
    FROM c
    CROSS APPLY (VALUES
        -- 1xx: los bloqueos del 052
        (110, N'Funcion seg.fn_tenant_nuevo existe', N'1', CASE WHEN OBJECT_ID(N'seg.fn_tenant_nuevo', N'IF') IS NULL THEN N'0' ELSE N'1' END),
        (120, N'Bloqueos en saas.tenants, tenant_planes, membresias e invitaciones, con su operacion y su funcion', N'16 de 16', CONCAT(c.bloqueos, N' de 16')),
        (130, N'Predicados en total sobre esas 4 tablas', N'16', CAST(c.pred_control AS NVARCHAR(400))),
        (140, N'Filtros sobre esas 4 tablas (ninguno: el inicio de sesion las lee antes de conocer al suscriptor)', N'0', CAST(c.filtros_control AS NVARCHAR(400))),
        (150, N'Bloqueos de dbo.empresas (sin cambios)', N'4', CAST(c.pred_empresas AS NVARCHAR(400))),
        -- 2xx: lo que permiten en una conexion sin suscriptor
        (210, N'Contexto de sesion id_tenant de esta conexion (el ejecutor no lo fija)', N'sin contexto',
              CASE WHEN SESSION_CONTEXT(N'id_tenant') IS NULL THEN N'sin contexto' ELSE N'con contexto' END),
        (220, N'Suscriptores en cuyas filas se podria escribir desde una conexion sin suscriptor', N'0',
              CAST((SELECT COUNT(*) FROM saas.tenants t CROSS APPLY seg.fn_tenant_actual(t.id_tenant) f) AS NVARCHAR(400))),
        (230, N'Sin contexto se leen saas.tenants, saas.tenant_planes y saas.membresias (las usa el inicio de sesion)', N'3 de 3',
              CONCAT((SELECT COUNT(*) FROM (SELECT TOP (1) 1 AS x FROM saas.tenants UNION ALL SELECT TOP (1) 1 FROM saas.tenant_planes
                                            UNION ALL SELECT TOP (1) 1 FROM saas.membresias) l), N' de 3')),
        -- 3xx: el resto de la politica
        (310, N'Politica seg.pol_tenant ENCENDIDA', N'1',
              COALESCE((SELECT CAST(is_enabled AS NVARCHAR(400)) FROM sys.security_policies WHERE object_id = OBJECT_ID(N'seg.pol_tenant')), N'no existe')),
        (320, N'Tablas en la politica: todas las de dbo y psi con id_tenant (menos domain_events) y las 4 del plano de control',
              CAST(c.tablas_con_tenant + 4 AS NVARCHAR(400)), CAST(c.tablas AS NVARCHAR(400))),
        -- 4xx: lo que retira el 053
        (400, N'Momento de la base (informativo)', CASE WHEN c.con053 = 1 THEN N'053 aplicado' ELSE N'053 pendiente' END,
              CASE WHEN c.con053 = 1 THEN N'053 aplicado' ELSE N'053 pendiente' END),
        (410, N'Objetos de los 12 que retira el 053 que siguen en la base (todos antes del 053, ninguno despues)', CASE WHEN c.con053 = 1 THEN N'0' ELSE N'12' END, CAST(c.viejos AS NVARCHAR(400))),
        (420, N'Esquema retirado (existe antes del 053, no despues)', CASE WHEN c.con053 = 1 THEN N'0' ELSE N'1' END, CAST(c.esquema_viejo AS NVARCHAR(400))),
        (430, N'Columna dbo.empresa_roles.es_admin (existe antes del 053, no despues)', CASE WHEN c.con053 = 1 THEN N'0' ELSE N'1' END, CAST(c.columna_vieja AS NVARCHAR(400))),
        (440, N'Valor por defecto de es_admin (0 antes del 053; despues no hay columna)', CASE WHEN c.con053 = 1 THEN N'no existe' ELSE N'((0))' END, COALESCE(c.defecto, N'no existe'))
    ) v (orden, comprobacion, esperado, obtenido)
),
f AS (
    SELECT orden, comprobacion, esperado, obtenido, CASE WHEN esperado = obtenido THEN 1 ELSE 0 END AS ok
    FROM r
)
SELECT z.comprobacion, z.esperado, z.obtenido, z.estado
FROM (
    SELECT orden, comprobacion, esperado, obtenido, CASE WHEN ok = 1 THEN N'OK' ELSE N'FALLA' END AS estado
    FROM f
    UNION ALL
    SELECT 2147483647, N'RESUMEN', N'0 FALLA', CONCAT(SUM(ok), N' OK, ', COUNT(*) - SUM(ok), N' FALLA'),
           CASE WHEN SUM(ok) = COUNT(*) THEN N'OK' ELSE N'FALLA' END
    FROM f
) z
ORDER BY z.orden;
