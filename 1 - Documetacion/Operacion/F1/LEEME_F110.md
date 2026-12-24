# Aplicación y verificación de F1.10c (cierre de la base de la Fase 1)

Complemento de [`LEEME.md`](LEEME.md). Decisiones D90 y D91 del plan de cierre de la Fase 1; el detalle de la política está en el anexo de
[ADR-023](../../Arquitectura/ADR-023-politica-rls-por-tenant.md).

## Qué cambia

| Pieza | Qué hace | ¿Se puede deshacer? |
|---|---|---|
| `2 - Script SQL/052_bloqueos_plano_de_control.sql` | La base solo acepta escribir en `saas.tenants`, `saas.tenant_planes`, `saas.membresias` y `saas.invitaciones` en las filas del suscriptor que la conexión tiene fijado, como ya hace con `dbo.empresas`. Leer sigue abierto. Además pone el valor por defecto 0 a `dbo.empresa_roles.es_admin` | Sí, con su bloque ROLLBACK. No pierde datos |
| Código de F1.10c | Deja de conocer `empresa_rol_permisos` y `es_admin`, y al guardar un usuario fija su suscriptor antes de escribir la membresía | Sí, con `REVERTIR.bat`, **solo mientras no se aplique el 053** |
| `2 - Script SQL/053_retirar_legado.sql` | Retira el esquema `retirado`, `dbo.respaldo_personas_019`, `dbo.empresa_rol_permisos` y `dbo.empresa_roles.es_admin` | **No.** Solo con la copia previa de la base |

La tabla vieja `dbo.Users` no se toca: se queda hasta la Fase 2 (D89).

| Momento | Predicados de `seg.pol_tenant` | Tablas | Claves foráneas |
|---|---|---|---|
| Antes | 329 | 104 | 235 |
| Con el 052 | 345 | 104 | 235 |
| Con el 053 | 340 | 98 | 230 |

## Orden de aplicación

Cada script pasa por `/alerta-bd`. No juntar los pasos 2 y 6 en una sola aprobación: entre ellos va la comprobación del código.

| # | Paso | Cómo saber que salió bien | Si falla |
|---|---|---|---|
| 1 | Copia de la base, con el procedimiento del proyecto (con la RLS encendida una exportación común sale sin las filas de los suscriptores) | La copia se comprobó: las tablas de los suscriptores traen sus filas | No seguir |
| 2 | Aplicar el **052**, con el sitio en marcha | El script termina con su resumen: 329 antes y 345 después | Se revierte solo, sin cambiar nada; dice qué encontró. Si fue por espera de tablas en uso, repetirlo |
| 3 | `verificar_despues_f110.sql` y, con el código anterior todavía publicado, entrar y guardar un usuario | 15 OK; la fila 400 dice que falta el 053 | Ejecutar el bloque ROLLBACK del 052 (vuelve a 329) y avisar |
| 4 | Publicar el código de F1.10c | El sitio responde; entrar, abrir «Roles y permisos», guardar un usuario y crear un rol de prueba | `REVERTIR.bat`: el paquete anterior funciona con el 052 puesto |
| 5 | Dejar el código en uso y mirar el registro de errores | Ningún error 33504 ni «Invalid column name» | Corregir antes de seguir. El 053 puede esperar los días que haga falta |
| 6 | Copia nueva de la base, del mismo día, y aplicar el **053** | El script termina con su resumen: 345 antes y 340 después | Se revierte solo, sin cambiar nada; dice qué encontró. No forzar: revisar la causa |
| 7 | `verificar_despues_f110.sql`, `verificar_despues_f15.sql`, `verificar_despues_f17.sql`, `verificar_despues_041.sql` y la comprobación diaria | 15 OK en el de F1.10; en los demás, ninguna FALLA nueva respecto de las ya conocidas | Si la aplicación falla, **no usar `REVERTIR.bat`** (ver abajo) |

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File ".\1 - Documetacion\Operacion\F1\ejecutar_verificacion.ps1" -Archivo ".\1 - Documetacion\Operacion\F1\verificar_despues_f110.sql" -Destino Produccion
```

## Después del 053 no se vuelve atrás

- **`REVERTIR.bat` deja de valer** para los paquetes anteriores a F1.10c: su modelo pide `dbo.empresa_roles.es_admin` y las
  pantallas de usuarios y de roles dan error 500 (comprobado en local). Un problema del código se corrige publicando hacia adelante. Los paquetes posteriores a F1.10c sí se pueden revertir
  entre ellos.
- Restaurar la copia previa devuelve toda la base a ese momento: se pierde lo escrito después. Es el último recurso.
- La copia del paso 6 contiene los datos personales de `dbo.respaldo_personas_019`. Se guarda como las demás copias de producción y se borra
  cuando venza su plazo.

## Escribir a mano en esas tablas

Desde el 052, un script que escriba en las cuatro tablas fija antes el suscriptor en su sesión:

```sql
EXEC sys.sp_set_session_context @key = N'id_tenant', @value = 5;   -- el id del suscriptor de la fila
-- ... UPDATE / INSERT / DELETE de ese suscriptor ...
EXEC sys.sp_set_session_context @key = N'id_tenant', @value = NULL;
```

Sin eso la base responde con el error 33504 («block predicate») y no cambia nada. La fila de un suscriptor **nuevo** en `saas.tenants` es la
excepción: se inserta sin ninguno fijado. Las altas se hacen desde la consola (`/Admin/Suscriptores/Nuevo`), no a mano.

- `emergencia_derechos_abrir.sql` ya fija cada suscriptor. **Usar la versión de este repositorio**, no una copia guardada antes del
  2026-12-24.
- `alta_operador_admin_capae.sql` ya fijaba el suyo: no cambia.
- `emergencia_mfa_desactivar.sql` y el 051 no escriben en estas tablas: no cambian.

## Ensayo en local (2026-12-24)

Sobre una base de ensayo con la política encendida, en navegador y con el mismo recorrido de 26 pasos cada vez (entrar con cada tipo de
cuenta, invitar y aceptar, dar de alta un suscriptor, cambiar su plan, suspenderlo y reactivarlo, dar y suspender un acceso, soporte con
motivo, crear y editar empresas y usuarios, crear un rol):

| Momento | Resultado |
|---|---|
| 052 con el código anterior | 26 de 26 |
| 052 con el código de F1.10c | 26 de 26 |
| 053 con el código de F1.10c | 26 de 26 |
| 053 con el código anterior (control) | Error 500 en usuarios y roles: por eso el 053 va al final |

## Eventos de auditoría anteriores

Los eventos guardados antes de F1.10c pueden traer el dato `esAdmin` en el detalle de un rol. Se conservan y se siguen viendo en
`/Admin/Auditoria` tal como se guardaron; los nuevos ya no lo llevan.
