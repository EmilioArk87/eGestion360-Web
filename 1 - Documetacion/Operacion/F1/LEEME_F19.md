# Verificación y operación de F1.9 (consola del operador)

Complemento de [`LEEME.md`](LEEME.md). Decisiones en [ADR-032](../../Arquitectura/ADR-032-consola-del-operador.md) (D77 a D84, aceptadas el
2026-11-25; D85 a D88, el 2026-11-29).

## Cierre de F1.9 (2026-11-30)

Los seis criterios de salida se cumplen. Se revisaron sobre `db4146e` (el código publicado de F1.9d más el login nuevo y documentación):
suite de **1928 de 1928** pruebas, sin omitidas, y un recorrido local en navegador y por SQL con dos suscriptores nuevos y la política de
aislamiento encendida. En producción solo se consultó la auditoría; lo probado allí es de las publicaciones de cada entrega.

| Criterio | En local (2026-11-30) | En producción |
|---|---|---|
| 1. La consola crea un suscriptor sin SQL y su primer administrador entra | Dos altas; cada administrador acepta su invitación, activa su segundo factor y ve Flota | Probado el 29 |
| 2. Suspender, reactivar, cancelar y cambiar de plan desde la pantalla, con motivo, en menos de un minuto | Solo lectura (se nota en 4 s), bloqueo, reactivación, cambio de plan y vuelta, cancelar y recuperar (1 s), sin perder datos | Suspender, reactivar y cancelar. **Sin probar:** cambiar el plan de un suscriptor existente y recuperar un cancelado |
| 3. Cada acción queda en la auditoría de la plataforma, con quién y por qué | 7 filas de estado y 3 de plan (una es la del alta), iguales en las dos auditorías, todas con operador, usuario y motivo | Cumple en las filas de la versión actual |
| 4. El soporte exige motivo, vence solo y el suscriptor lo ve | Sin motivo no se entra; su administrador ve la entrada y el motivo, y otro suscriptor no. El vencimiento real de 30 minutos se probó el 29 | Entrada y salida el 29. **Sin probar:** el vencimiento y la pantalla vista por el suscriptor |
| 5. Solo el operador abre la consola; los demás reciben 403 | 7 pantallas y 6 envíos de formulario, con un administrador de suscriptor y con una cuenta sin administración: todo 403 y nada cambió; sin sesión pide entrar | El administrador del suscriptor de prueba no pudo abrirla |
| 6. Lo creado en un suscriptor no aparece en otro, por la aplicación y por SQL directo | Por la aplicación, ni en la lista ni pidiéndolo por su número (404). Por SQL, en las 58 tablas con filtro: nada se lee, modifica ni borra desde el otro ni sin contexto, y escribir a nombre del otro se rechaza | No se probó |

- **Alcance del criterio 6:** `dbo.empresas` se lee desde cualquier contexto y rechaza escrituras ajenas; `dbo.domain_events` y las tablas
  de `saas` con `id_tenant` (suscriptores, planes asignados, membresías, invitaciones y auditoría de plataforma) no tienen política, y las
  protege la aplicación (la auditoría, además, no se cambia ni se borra). Se dio por cumplido; **esas tablas se revisan en F1.10** (hecho en F1.10c: [`LEEME_F110.md`](LEEME_F110.md)).
- **Detalles de implementación** de las cuatro entregas ([ADR-032](../../Arquitectura/ADR-032-consola-del-operador.md)): confirmados por
  Emilio ese día, sin cambios.
- **Pendiente fuera de F1.9:** entrar con la clave correcta y sin ningún acceso no queda en la auditoría de seguridad.

## F1.9d: accesos de las personas

| Pantalla | Ruta | Quién la abre |
|---|---|---|
| Accesos de un suscriptor | `/Admin/Suscriptores/Accesos?id=N` | El operador (`plataforma.accesos.ver`; suspender y quitar la suspensión piden `.editar`) |
| Dar acceso | `/Admin/Suscriptores/DarAcceso?id=N` | El operador (`plataforma.accesos.editar`) |

**Lleva el script 050**, y va **antes** que el código.

### Script 050 (con `/alerta-bd`)

- Agrega a `saas.membresias` las columnas `suspendida_plataforma_en` y `motivo_suspension_plataforma` y su restricción. No modifica filas.
- Sin el script, **nadie podría iniciar sesión** con el código nuevo: la aplicación lee esas columnas.
- Reversa: el bloque `ROLLBACK` del script, después de publicar el código anterior. Se detiene si alguien está suspendido por la consola.

### Orden de publicación

1. Aprobar la alerta y aplicar el 050 en producción.
2. `verificar_despues_f15.sql`: la comprobación 170 espera 2 columnas más; no deben aparecer fallas nuevas.
3. Publicar el código desde `dev` (el sitio entra en mantenimiento).
4. Verificar sin sesión: las dos pantallas nuevas piden iniciar sesión.

### Cómo se usa

1. Suscriptores → un suscriptor → **Accesos**. Cada persona dice si puede entrar y, si no, por qué.
2. **Suspender:** motivo y código del suscriptor. Deja de entrar en menos de un minuto y guardar su usuario no la vuelve a encender. A la
   única persona que administra no se la puede suspender.
3. **Quitar la suspensión:** igual, con motivo y código.
4. **Dar acceso:** la cuenta (correo o usuario), la empresa, si administra o con qué rol, y quién es esa persona ahí (una ya registrada o
   sus datos). El acceso así dado no aparece en «Usuarios» del suscriptor: se maneja desde aquí.

**El motivo lo lee el suscriptor** en su auditoría. No escribas en él datos personales ni nada que no le dirías.

### Qué verificar después de publicar

1. Como operador, abrir los accesos del suscriptor de **demostración**: la lista coincide con sus usuarios.
2. Suspender y quitar la suspensión de un acceso de ese suscriptor que no sea su única administración, y ver `acceso.suspendido` y
   `acceso.reactivado` en las dos auditorías.
3. No suspender a nadie de un cliente real solo para probar.

### Si algo sale mal

- Un acceso suspendido por error: «Quitar la suspensión».
- La aplicación da error al iniciar sesión: comprobar que el 050 está aplicado; si no se puede, `REVERTIR.bat` vuelve al código anterior,
  que ignora las columnas.

### En producción (hora de Honduras)

- **2026-11-29, 23:24**, aplicado el script 050 (detalle en el índice de scripts).
- **2026-11-30, 14:34 a 14:41**, publicado `7264713` con el kit `eGestion360-publish-20261129c-f19d` (reversa: su `REVERTIR.bat`, a
  `973bc83`, que ignora las columnas del 050). El sitio estuvo en mantenimiento de 14:38 a 14:41 y volvió poco después de que el publicador
  terminara: conviene esperar un minuto y volver a leer antes de darlo por fallido. Suite desde el código del paquete: 1928 de 1928.
- **Sin sesión:** las dos pantallas nuevas pasaron de «no existe» a pedir iniciar sesión. Comprobación diaria solo con las 4 FALLA ya
  conocidas.
- **17:26 a 17:29, con sesiones reales en el suscriptor de demostración** (17 de 17):
  - La lista mostraba un acceso y 1 de 10 usuarios.
  - Se suspendió el acceso de la cuenta de demostración: su sesión abierta lo perdió en 1 segundo y, con la clave correcta, no pudo entrar
    («no tiene acceso a ninguna empresa»). Al quitar la suspensión volvió a entrar.
  - Se dio acceso a la cuenta de prueba de F1.9b (no administra, rol de empresa «Flota», una persona ya registrada): apareció en la lista,
    el conteo pasó a 2 de 10 y, al suspenderlo, volvió a 1 de 10.
  - La comprobación diaria posterior siguió solo con las 4 FALLA ya conocidas.
- **Auditoría:** `acceso.suspendido` (dos), `acceso.reactivado`, `acceso.concedido` y `acceso.cambiado` en las filas 168, 169 y 172 a 174 de
  `saas.auditoria_plataforma` y 72, 73 y 75 a 77 de `dbo.auditoria_seguridad` del suscriptor de demostración. Ningún otro suscriptor tuvo
  filas.
- **Queda así:** la cuenta de prueba conserva un acceso suspendido en el suscriptor de demostración (los accesos no se borran).
- **Pendiente encontrado:** entrar con la clave correcta y sin ningún acceso no deja fila en la auditoría de seguridad, solo una línea en el
  registro del servidor. Es anterior a F1.9d.
- **Sin comprobar en producción:** que no se pueda suspender a la única persona que administra (el suscriptor de demostración no tiene
  ninguna), dar acceso como administrador o con una persona nueva, y entrar con la cuenta que recibió el acceso. Están cubiertos por las
  pruebas y el recorrido local.

## F1.9c: soporte con motivo, vencimiento y aviso

| Pantalla | Ruta | Quién la abre |
|---|---|---|
| Soporte por tenant | `/Admin/Soporte` | El operador de la plataforma (`plataforma.soporte.ver`; entrar pide `.entrar`) |

**Sin script de base de datos.** Solo hay que publicar el código desde `dev`.

### Cómo se usa

1. Soporte → «Trabajar aquí» (o «Módulos» / «Roles» en la lista de empresas).
2. Escribe el motivo, elige 30 minutos, 1 hora o 4 horas y pulsa «Entrar». Quienes administran el suscriptor reciben un correo con ese
   motivo, salvo en el interno y el de demostración. La pantalla dice cuántos salieron.
3. El menú muestra los minutos que quedan. Al vencer se sale solo; para seguir se entra de nuevo con motivo.

**El motivo lo lee el suscriptor.** No escribas en él nada que no le dirías.

### Qué verificar después de publicar

1. Como operador, entrar al suscriptor de **demostración** 30 minutos: pide motivo, el menú cuenta los minutos y la pantalla dice que no
   hay aviso por correo.
2. Salir y ver en «Auditoría de la plataforma» las filas `soporte.entrada` (con motivo, duración y vencimiento) y `soporte.salida`.
3. El correo a un suscriptor cliente solo se comprueba con un destinatario propio: no entres a un cliente real para probar.

### En producción (2026-11-29, hora de Honduras)

- **12:43 a 13:34**, publicado `10ed3f6` con el kit `eGestion360-publish-20261129-f19c` (reversa: su `REVERTIR.bat`, a `25b25e2`). El sitio
  estuvo en mantenimiento de 13:03 a 13:34; la subida terminó a las 13:05 y volvió solo, sin tocar nada. Es el corte más largo hasta ahora.
  Suite desde el código del paquete: 1880 de 1880. Sin script de base de datos.
- **Sin sesión:** la portada, el inicio de sesión, la recuperación de clave y la aceptación de invitaciones responden; Soporte y las demás
  pantallas protegidas piden iniciar sesión. Comprobación diaria solo con las 4 FALLA ya conocidas.
- **13:41, con la sesión del operador** (10 de 10): «Trabajar aquí» pidió motivo y duración; se entró 30 minutos al suscriptor de
  demostración; la pantalla dio la hora de vencimiento y dijo que no recibe correo; el menú mostró los minutos; una pantalla de datos abrió
  dentro del soporte; al salir, volvió a pedirlo. No se guardó nada en el suscriptor.
- **Auditoría:** `soporte.entrada` (con motivo, 30 minutos y vencimiento) y `soporte.salida` (`manual`) en las filas 152 y 153 de
  `saas.auditoria_plataforma` y 68 y 69 de `dbo.auditoria_seguridad` del suscriptor de demostración. Ningún otro suscriptor tuvo filas.
- **Sin comprobar en producción:** el vencimiento (comprobado en local con los 30 minutos reales), el correo a un suscriptor cliente y la
  entrada desde la lista de empresas.

### Si algo sale mal

- Si el correo no sale, se entra igual y la pantalla lo dice; revisa «Correo corporativo».
- Si no se puede dejar la auditoría, no se entra (como desde F1.8b).
- Para volver atrás basta el `REVERTIR.bat` del kit: no hay cambios en la base.

### Recorrido local (2026-11-29)

SQL Server local con la política de aislamiento encendida y correo simulado, en navegador: 17 de 17 (motivo y duración, rechazo sin motivo,
regreso a la pantalla pedida, minutos en el menú, un correo a quien administra, auditoría en las dos tablas, entrada desde la lista de
empresas, cambio de suscriptor, demostración sin aviso, salida a mano y vista de teléfono). Aparte, 10 de 10 con el **vencimiento real**
de 30 minutos, sin tocar relojes (los minutos bajan en el menú; un alta de usuario enviada ya vencido no guarda nada y lleva a Soporte, que
lo avisa una vez; queda una sola salida «vencido» en las dos auditorías) y 4 de 4 con el indicador en los tres estilos de menú.

## F1.9b: alta de un suscriptor

| Pantalla | Ruta | Quién la abre |
|---|---|---|
| Nuevo suscriptor | `/Admin/Suscriptores/Nuevo` | El operador de la plataforma (`plataforma.suscriptores.crear`) |

**Sin script de base de datos**: el permiso llegó con el 049. Solo hay que publicar el código desde `dev`.

### Cómo se usa

1. Suscriptores → «Nuevo suscriptor». Código, nombre y plan; datos de la primera empresa (propone Honduras); correo, nombre y documento de
   quien la administrará.
2. «Revisar» muestra qué se va a crear. Escribe el código y pulsa «Crear suscriptor».
3. El administrador recibe la invitación, elige su contraseña y activa su segundo factor al entrar.

Si el correo no sale, el aviso lo dice: entra en soporte a ese suscriptor → Invitaciones → «Reenviar».

### Antes de crear uno en producción

- **Un suscriptor no se borra.** Para probar, usa uno real o uno de prueba que quedará cancelado (estado «Cancelado» desde su detalle,
  pasando antes por «Suspendido»).
- El correo del administrador debe ser uno que reciba mensajes y que no tenga ya un usuario.

### En producción (2026-11-28 y 29, hora de Honduras)

- **28, 22:36 a 22:55**, publicado `25b25e2` (F1.9b y una corrección de ayudas de Psicología) con el kit
  `eGestion360-publish-20261128b-f19b-psi` (reversa: su `REVERTIR.bat`, a `bef6a05`). El sitio estuvo en mantenimiento de 22:40 a 22:55.
  Suite desde el código del paquete: 1844 de 1844. Sin script de base de datos.
- **Sin sesión:** la portada, el inicio de sesión, la recuperación de clave y la aceptación de invitaciones responden;
  `/Admin/Suscriptores/Nuevo` pasó de 404 a pedir inicio de sesión. Comprobación diaria solo con las 4 FALLA ya conocidas.
- **29, 10:36 a 10:49, con la sesión del operador:** se creó el suscriptor de prueba `PRUEBA-F19B` (número 6, plan `flota v1`) con 1
  empresa, 3 roles y 65 permisos, 5 cargos, 17 categorías de repuesto y 1 persona. El correo de la invitación salió; quien administra la
  aceptó, activó su segundo factor y entró: vio Flota y sus categorías, no Psicología ni Suscriptores, y la consola le negó el paso.
  Después se suspendió en solo lectura y se canceló. En CAPAE, la ayuda de Jornadas muestra el enlace a Profesionales.
- **Auditoría:** en `saas.auditoria_plataforma`, filas 117 a 129 (el alta; `tenant.creado` es la 129), 130 (invitación aceptada) y 140 y
  141 (cambios de estado); en `dbo.auditoria_seguridad` del suscriptor, filas 47 a 66, con el acceso denegado en la 64.
- **Comprobación diaria:** tras el alta, la 410 de `verificar_despues_041.sql` alertó porque esperaba 143 permisos de roles y había 208
  (los 65 nuevos). Desde este cambio exige **al menos 143**.
- **Sin comprobar en producción:** un plan sin Flota, el reenvío de la invitación desde soporte y la ayuda de «Emitir constancia».
- **Quedó en la base:** el suscriptor cancelado y el usuario de su administrador. El correo usado no sirve para otra alta mientras no
  exista la pantalla de accesos (F1.9d).

### Recorrido local (2026-11-28)

SQL Server local con la política de aislamiento encendida, en navegador: 19 de 19 en el alta (valores por defecto, errores y documento mal
escrito sin escribir nada, confirmación, filas en el suscriptor nuevo, invisibles para otro, auditoría en las dos tablas, quién no puede
entrar y vista de teléfono) y 6 de 6 con el administrador nuevo (acepta la invitación, da de alta el segundo factor, entra, ve Flota y sus
categorías, y no abre la consola del operador).

## F1.9a: suscriptores, estado y plan

| Pantalla | Ruta | Quién la abre |
|---|---|---|
| Suscriptores | `/Admin/Suscriptores` | El operador de la plataforma, en el sitio de plataforma |
| Un suscriptor | `/Admin/Suscriptores/Detalle?id=N` | El mismo; cambiar el estado y el plan piden su propio permiso |

Cada cambio pide un **motivo** y escribir el **código** del suscriptor. Queda en `dbo.auditoria_seguridad` del suscriptor y en
`saas.auditoria_plataforma` (`tenant.estado`, `tenant.plan`).

### Script 049 (con `/alerta-bd`)

`2 - Script SQL/049_permisos_consola_operador.sql` agrega a `saas.permisos` 6 permisos de plataforma (orden 94 a 99). No toca roles ni
plantillas. Se verifica con `verificar_despues_041.sql`, que acepta las cifras con o sin el 049:

| Comprobación | Sin el 049 | Con el 049 |
|---|---|---|
| 210 Permisos en el catálogo | 93 | 99 |
| 230 De plataforma (por módulo) | 18 | 24 |
| 240 De plataforma (por ámbito) | 18 | 24 |

### Orden de publicación

1. Ensayar el 049 en la copia local: aplicar, repetir («Nada que hacer»), revertir, PRECHECK que falla y reaplicar. **Hecho el 2026-11-25**
   en `egestion_f18c_union`, con `verificar_despues_041.sql`, `f17` y `045` sin fallas.
2. `/alerta-bd` y aprobación expresa; aplicar el 049. **Hecho el 2026-11-27.**
3. `verificar_despues_041.sql` con las cifras de «Con el 049» y la comprobación diaria. **Hecho el 2026-11-27.**
4. Publicar el código desde `dev`. **Hecho el 2026-11-27** (`cb64866`).

**El 049 va ANTES del código**: sin las filas nadie abre las pantallas nuevas. Al revés no pasa nada: el código anterior ignora los permisos
nuevos y la pantalla de roles no ofrece permisos de plataforma.

### Qué verificar después de publicar

1. Como operador, en el sitio de plataforma, abrir «Suscriptores»: salen todos, con su estado y su plan.
2. En el de **demostración**: suspender en solo lectura, comprobar el aviso y reactivar.
3. Ver las dos filas en «Auditoría de la plataforma».
4. Con un usuario de una empresa, «Suscriptores» no aparece en el menú.

### En producción (2026-11-27, hora de Honduras)

- **09:27**, script 049 aplicado con aprobación: de 93 a 99 permisos (de plataforma, de 18 a 24); ni los roles ni las plantillas cambiaron.
  `verificar_despues_041.sql` 24 de 24 y comprobación diaria solo con las 4 FALLA ya conocidas de `verificar_despues_f15.sql`.
- **09:38 a 09:42**, publicado `cb64866` con el kit `eGestion360-publish-20261127-f19a` (reversa: su `REVERTIR.bat`, a `f222fc1`). La ventana
  se cerró con el sitio aún en mantenimiento y volvió 43 segundos después sin tocar nada.
- **Sin sesión:** la portada y el inicio de sesión responden; `/Admin/Suscriptores` pasó de 404 a pedir inicio de sesión, igual que las demás
  pantallas protegidas.
- **Con la sesión del operador:** a las 09:47 se suspendió en solo lectura el suscriptor de demostración y a las 09:50 se reactivó, cada vez
  con motivo. Quedaron las filas `tenant.estado` 75 y 77 en `saas.auditoria_plataforma` y 27 y 28 en `dbo.auditoria_seguridad` de ese
  suscriptor. Quedó activo y ningún otro suscriptor cambió de estado ni de plan.
- **Con un usuario de empresa** (punto 4): Emilio lo probó con `cliente_demo`, que entró a las 10:26 (fila 78 de la plataforma y 35 de su
  suscriptor). La auditoría no tiene una fila de acceso denegado, así que no deja constancia de un intento escribiendo la dirección; ese
  bloqueo está cubierto por las pruebas y el recorrido local.
- **Sin comprobar en producción:** el cambio de plan y cancelar o recuperar. Están cubiertos por las pruebas y el recorrido local.

### Si algo sale mal

- Un suscriptor suspendido por error se reactiva desde la misma pantalla; se nota en menos de un minuto.
- Si la consola no abre y hay que reactivar a un cliente, es un `UPDATE` de `saas.tenants` (con `/alerta-bd`).
- `2 - Script SQL/emergencia_derechos_abrir.sql` sigue sirviendo si un plan dejara a alguien sin acceso.

### Recorrido local (2026-11-25)

SQL Server local con la política de aislamiento encendida: 33 de 33 comprobaciones en navegador (lista, suscriptor interno sin cambios,
confirmación equivocada, suspensión en lectura y en bloqueo vista por su usuario, reactivación, dos pestañas a la vez, cambio de plan con su
revisión, cancelar y recuperar, las filas de auditoría en las dos tablas, quién no puede entrar y vista de teléfono).
