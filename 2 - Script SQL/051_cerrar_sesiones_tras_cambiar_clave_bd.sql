-- ============================================================
-- Script   : 051_cerrar_sesiones_tras_cambiar_clave_bd.sql
-- Proposito: Deja sin valor lo que dependa de las llaves de proteccion guardadas en la base. Borra las llaves de ASP.NET Core Data
--            Protection (saas.llaves_proteccion_datos) y la verificacion en dos pasos de TODAS las cuentas (saas.cuenta_mfa y
--            saas.cuenta_mfa_recuperacion). Se usa despues de cambiar la clave de la base de datos, cuando se supone que alguien
--            pudo leerla: con esas llaves se puede fabricar una sesion y leer los secretos del segundo factor.
--            NO borra cuentas ni cambia claves, estados, membresias o permisos. No cambia la estructura.
-- Autor    : eGestion360-Web
-- Fecha    : 2026-11-29
-- BD       : eBD_SPD
-- Requiere : 038 aplicado y /alerta-bd aprobada. Ademas, en este orden:
--              1) la clave de la base de datos ya esta cambiada (si no, quien la tenga lee tambien las llaves nuevas);
--              2) las claves del operador y de los administradores ya estan cambiadas (quien conozca una clave anterior podria activar
--                 el segundo factor con su telefono antes que su duenio);
--              3) el sitio esta en mantenimiento (app_offline.htm): con el sitio en marcha las llaves viejas siguen en memoria.
-- Efecto   : todas las sesiones se cierran. Al volver, el operador y los administradores a quienes se les exige activan de nuevo la
--            verificacion en dos pasos en su primer inicio de sesion (hacerlo de inmediato). Quien la tenia por voluntad propia debe
--            volver a activarla: no se le pedira. Los codigos de recuperacion anteriores dejan de servir.
-- Rollback : no hay reversa dentro del script, porque restaurar las llaves viejas anula su proposito. Antes de aplicar, respaldo de
--            la base; restaurarlo solo si el sitio no pudiera arrancar.
-- Ejecucion: por omision solo cuenta y muestra (@confirmar = 0). Para aplicar, poner @confirmar = 1. Se puede repetir.
--            Al terminar, reiniciar el sitio (quitar app_offline.htm): la aplicacion crea una llave nueva sola.
-- ============================================================
SET NOCOUNT ON;
SET XACT_ABORT ON;
-- saas.cuentas tiene indices filtrados: sin estas opciones (por ejemplo con sqlcmd) el UPDATE falla.
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;

-- >>> 0 = solo mirar. 1 = aplicar. <<<
DECLARE @confirmar BIT = 0;

-- ------------------------------------------------------------
-- PRECHECK (no cambia nada)
-- ------------------------------------------------------------
IF OBJECT_ID(N'saas.cuentas', N'U') IS NULL OR OBJECT_ID(N'saas.cuenta_mfa', N'U') IS NULL
   OR OBJECT_ID(N'saas.cuenta_mfa_recuperacion', N'U') IS NULL OR OBJECT_ID(N'saas.llaves_proteccion_datos', N'U') IS NULL
    THROW 50051, N'051: faltan las tablas de identidad (script 038). No se cambio nada.', 1;

DECLARE @llaves INT, @mfa INT, @codigos INT, @operadores INT;
SELECT @llaves     = COUNT(*) FROM saas.llaves_proteccion_datos;
SELECT @mfa        = COUNT(*) FROM saas.cuenta_mfa;
SELECT @codigos    = COUNT(*) FROM saas.cuenta_mfa_recuperacion;
SELECT @operadores = COUNT(*) FROM saas.cuentas WHERE es_operador = 1;

PRINT CONCAT(N'051 PRECHECK: ', @llaves, N' llave(s), ', @mfa, N' verificacion(es) en dos pasos y ', @codigos,
             N' codigo(s) de recuperacion. Cuentas de operador: ', @operadores, N' (revise que todas sean suyas).');

-- Revision a ojo: las cuentas de operador y las que tendran que activar de nuevo el segundo factor.
SELECT c.id_cuenta, c.nombre_usuario, c.estado, c.es_operador, c.fecha_creacion, c.fecha_modificacion, c.fecha_ultimo_acceso,
       CASE WHEN EXISTS (SELECT 1 FROM saas.cuenta_mfa m WHERE m.id_cuenta = c.id_cuenta) THEN 1 ELSE 0 END AS tiene_mfa
FROM saas.cuentas c
WHERE c.es_operador = 1 OR EXISTS (SELECT 1 FROM saas.cuenta_mfa m WHERE m.id_cuenta = c.id_cuenta)
ORDER BY c.es_operador DESC, c.id_cuenta;

-- ------------------------------------------------------------
-- CAMBIO
-- ------------------------------------------------------------
IF @confirmar = 0
BEGIN
    PRINT N'051: SOLO LECTURA, no se cambio nada. Para aplicar, ponga @confirmar = 1.';
END
ELSE
BEGIN
    BEGIN TRY
        BEGIN TRANSACTION;

        -- Rastro en la cuenta: quien pierde su segundo factor por este script.
        UPDATE saas.cuentas SET modificado_por = N'script:051', fecha_modificacion = SYSUTCDATETIME()
        WHERE id_cuenta IN (SELECT id_cuenta FROM saas.cuenta_mfa);

        DELETE FROM saas.cuenta_mfa_recuperacion;
        DELETE FROM saas.cuenta_mfa;
        DELETE FROM saas.llaves_proteccion_datos;

        IF EXISTS (SELECT 1 FROM saas.cuenta_mfa) OR EXISTS (SELECT 1 FROM saas.cuenta_mfa_recuperacion)
           OR EXISTS (SELECT 1 FROM saas.llaves_proteccion_datos)
            THROW 50051, N'051: quedaron filas sin borrar. Se revierte.', 1;

        COMMIT TRANSACTION;

        PRINT CONCAT(N'051 APLICADO: borradas ', @llaves, N' llave(s), ', @mfa, N' verificacion(es) en dos pasos y ', @codigos,
                     N' codigo(s). Reinicie el sitio y active de nuevo la verificacion del operador.');
    END TRY
    BEGIN CATCH
        IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
        THROW;
    END CATCH;
END

-- ------------------------------------------------------------
-- POSTCHECK (con @confirmar = 1 las tres cuentas deben dar 0 antes de reiniciar el sitio)
-- ------------------------------------------------------------
SELECT (SELECT COUNT(*) FROM saas.llaves_proteccion_datos)  AS llaves,
       (SELECT COUNT(*) FROM saas.cuenta_mfa)               AS verificaciones_en_dos_pasos,
       (SELECT COUNT(*) FROM saas.cuenta_mfa_recuperacion)  AS codigos_de_recuperacion;
