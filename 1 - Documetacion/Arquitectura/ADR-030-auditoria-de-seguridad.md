# ADR-030 · Auditoría de seguridad y de plataforma (F1.8)

- **Estado:** Aceptada por Emilio el 2026-11-18 (decisiones D70 a D76 del plan de la etapa F1.8, sin cambios sobre lo recomendado). F1.8a (tablas, servicio y eventos de entrada) completa y publicada el 2026-11-19; F1.8b (administración, soporte y plataforma, solo código) publicada y probada en producción el 2026-11-23. F1.8c (pantallas, exportación y script 046): 046 aplicado y código publicado el 2026-11-23; exportaciones verificadas con sesión (empresa el 2026-11-23, plataforma el 2026-11-25).
- **Fecha:** 2026-11-18
- **Decidió:** Emilio (D70 a D76). Diseño y ejecución de Claude
- **Fase:** F1.8
- **Desarrolla:** [ADR-001](ADR-001-aislamiento-multitenant.md) (acceso de soporte con motivo y bitácora), [ADR-015](ADR-015-predicados-rls-solo-por-tenant.md) (RLS solo por tenant) y [ADR-025](ADR-025-tenant-de-soporte.md) (soporte del operador)

## Contexto

Hoy el sistema solo guarda quién cambió los datos de una persona (`bitacora_cambios`, 10 entidades, por campo, inmutable). Una entrada, un fallo de clave, un bloqueo, un cambio de permisos de un rol, un usuario creado o un operador que entra a un tenant solo dejan una línea en el log de consola, que en Somee probablemente no se conserva. `saas.cuenta_intentos` cuenta fallos para bloquear una cuenta, pero no es un historial. La bitácora de cambios tampoco guarda quién fue (la cuenta) ni con qué petición.

## Decisión

| # | Decisión | Cómo queda |
|---|----------|------------|
| D70 | **Dos tablas**: una de tenant y una de plataforma | `dbo.auditoria_seguridad` (tenant: `id_tenant` obligatorio, RLS, inmutable) para lo que ocurre dentro de un tenant; `saas.auditoria_plataforma` (global: sin RLS, inmutable) para lo de las cuentas y del operador. Un evento del operador sobre un tenant (soporte) va a las dos, para que el tenant lo vea |
| D71 | **Catálogo de eventos** `grupo.accion`; los intentos con una cuenta que no existe se agregan | F1.8a registra: `sesion.entrada`, `sesion.salida`, `sesion.bloqueo`, `mfa.verificada`, `mfa.alta`, `mfa.recuperacion`, `mfa.desactivada`, `clave.cambiada`, `clave.restablecida`, `invitacion.aceptada` y `contexto.elegido`. F1.8b agrega los de administración y soporte. Un fallo con una cuenta inexistente deja **una fila por dirección y por hora**, con el correo enmascarado y la cuenta de intentos omitidos en el detalle |
| D72 | **Qué lleva cada fila y qué nunca** | Lleva fecha UTC, tipo, resultado, cuenta, nombre, si es operador, tenant, empresa, objeto, detalle JSON, dirección completa, agente recortado a 200 caracteres e id de correlación. Nunca lleva contraseñas ni su hash, códigos de segundo factor o de recuperación, tokens de invitación, cadenas de conexión ni documentos completos |
| D73 | **Si falla la auditoría** | Los eventos de entrada se intentan (en un contexto aparte, con su propia conexión) y, si fallan, se anota en el log y la persona entra igual. Los cambios de seguridad (F1.8b) se auditan en la misma transacción: si no se puede dejar la fila, el cambio no se hace |
| D74 | **Pantallas y permisos** | F1.8c: «Auditoría» del administrador de la empresa (`administracion.auditoria.ver`, solo su tenant) y «Auditoría de la plataforma» del operador (`plataforma.auditoria.ver`), de solo lectura. Los permisos entran por el script 046 |
| D75 | **Conservación** | 24 meses, sin purga automática. Pasado ese tiempo la purga es un script con aprobación que levanta la inmutabilidad solo dentro de la purga; F1.8 documenta el procedimiento y no lo programa |
| D76 | **Cobertura vigilada por una prueba** | F1.8b: una prueba de arquitectura exige que toda pantalla de administración o plataforma que escribe deje una fila o esté en una lista revisada de excepciones |

## F1.8a: las tablas

Las dos tablas tienen las mismas columnas y se diferencian en `id_tenant` (obligatorio en la de tenant, nulo en la de plataforma, donde significa «el tenant sobre el que se actuó» y puede faltar):

| Columna | Tipo | Qué guarda |
|---|---|---|
| `id_evento` | `BIGINT` identidad | Clave; crece en orden |
| `fecha_hora` | `DATETIME2(3)` UTC | Cuándo ocurrió (el reloj del servicio; la columna también tiene `SYSUTCDATETIME()` por omisión, para quien inserte sin fecha) |
| `tipo` | `VARCHAR(60)` | `grupo.accion` |
| `resultado` | `VARCHAR(10)` | `ok`, `fallo` o `denegado` (CHECK) |
| `id_cuenta` | `INT` nulo | Cuenta global de quien lo hizo; nulo si no se sabe (cuenta inexistente). Sin clave foránea: el registro no puede bloquear ni ser afectado por otra tabla |
| `usuario` | `NVARCHAR(100)` nulo | Con qué nombre entró o se intentó entrar (enmascarado si la cuenta no existe) |
| `es_operador` | `BIT` | Si la cuenta es del personal de la plataforma |
| `id_tenant` | `INT` | Tenant; clave foránea a `saas.tenants` |
| `id_empresa` | `INT` nulo | Empresa, si la hay |
| `objeto_tipo`, `objeto_id` | `VARCHAR(40)`, `NVARCHAR(60)` nulos | Sobre qué (por ejemplo `invitacion` y su id) |
| `detalle` | `NVARCHAR(2000)` nulo | JSON breve (CHECK `ISJSON`), sin secretos |
| `ip`, `agente` | `VARCHAR(45)`, `NVARCHAR(200)` nulos | Dirección de red y agente |
| `id_correlacion` | `VARCHAR(64)` | `HttpContext.TraceIdentifier` (el mismo valor de `X-Correlation-Id` y de los logs) |

- Un disparador `INSTEAD OF UPDATE, DELETE` rechaza cualquier modificación o borrado, igual que `TR_bitacora_cambios_inmutable`. EF lo declara (`HasTrigger`) para no usar `OUTPUT` directo.
- `dbo.auditoria_seguridad` entra a `seg.pol_tenant` con las mismas funciones que las demás tablas de tenant (1 filtro y 4 bloqueos); `saas.auditoria_plataforma` no (plano de control, ADR-013).
- `dbo.bitacora_cambios` recibe dos columnas nulas, `id_cuenta` e `id_correlacion`, que el interceptor de la bitácora llena desde ahora. Las filas anteriores quedan sin ellas.
- Script **045** (solo agrega; PRECHECK, CAMBIO en una transacción, POSTCHECK y ROLLBACK). El código viejo ignora todo lo nuevo, así que se aplica antes de publicar.

## F1.8a: el servicio

`IAuditoriaDeSeguridad.RegistrarAsync(evento)`:

1. **Contexto de la petición**: cuenta, nombre y si es operador salen de la cookie; la dirección, el agente y el id de correlación, de `HttpContext`. Cuando el evento ocurre **antes** de que la cookie lleve el contexto nuevo (la entrada y el cambio de sitio), el evento trae su tenant y su empresa explícitos.
2. **Destino** según el catálogo: plataforma, tenant, o las dos. `contexto.elegido` va al tenant elegido, o a la plataforma si el operador entra sin empresa.
3. **Escritura aparte**: abre un ámbito de servicios nuevo (`IServiceScopeFactory`, igual que el validador de identidad), fija en él el tenant del evento y guarda con su propio `ApplicationDbContext` y su propia conexión. Así RLS comprueba el tenant del evento (que puede ser distinto del de la petición), un fallo de la auditoría no deja entidades a medias en el contexto de la petición y la auditoría no guarda por accidente otros cambios pendientes.
4. **Mejor esfuerzo** (D73): captura cualquier excepción menos la cancelación, la anota en el log y sigue.
5. **Agregación** (D71): los fallos con cuenta inexistente guardan una fila por dirección y hora; el servicio lleva en memoria cuántos omitió y lo anota en el detalle de la siguiente. Un tope por hora protege la tabla de un ataque desde muchas direcciones.

### La clave correcta sin sitio donde trabajar (corrección del 2026-11-30, solo código)

La prueba en producción de F1.9d mostró un hueco: una cuenta con la contraseña **correcta** pero sin ningún sitio donde trabajar (acceso suspendido, o accesos sin persona vinculada) no dejaba fila; solo un aviso en el log. La verificación de la clave no registra nada cuando acierta, porque la entrada se registra al emitir la cookie, y a eso no se llegaba.

- Se registra como `sesion.entrada` con resultado `fallo`, la cuenta y el motivo `sin_acceso` o `sin_persona` (el mismo criterio con el que se elige el mensaje que ve la persona). No hay tipo nuevo ni script.
- Se registra en los dos puntos donde una entrada con la clave aceptada puede quedarse sin sitio: al probar la clave (`/Login`) y al elegir dónde trabajar (`/SeleccionarContexto`), si entre ambos pasos la cuenta deja de estar activa (`cuenta_<estado>`) o pierde todos sus sitios. Lo hace `IAutenticador.RegistrarEntradaSinSitioAsync`.
- **Es agregable: una fila por cuenta, dirección y hora** (y por motivo). El bloqueo cuenta fallos, así que no frena a quien insiste con la clave correcta, y la tabla no se puede borrar. La cuenta va en la clave de agregación para no perder a la segunda persona rechazada desde la misma oficina. Comparte el tope por hora de las demás filas agregables, así que un ataque que lo agote también dejaría fuera estas filas durante esa hora.
- **No se registra** la sesión ya iniciada que se corta porque se perdió el acceso (el validador de identidad y el cambio de sitio): no es una entrada y el cambio que la causa se audita donde se hace. Tampoco la entrada abandonada o vencida.

Decisión de Emilio del 2026-11-30 sobre el alcance: `/Login` y `/SeleccionarContexto`.

Publicada el 2026-11-30 (commit `295d546`). Ese día se comprobó en producción que un acceso suspendido y una cuenta sin ningún sitio, con la clave correcta, dejan `sesion.entrada` fallido con motivo `sin_acceso`. El motivo `sin_persona` y los cortes al elegir el sitio no se probaron en producción.

## F1.8b: administración, soporte y plataforma

F1.8b es **solo código**: usa las tablas del 045, no hay script ni `/alerta-bd`. Aplica las decisiones D70 a D73 así:

1. **Los cambios de administración van en el mismo guardado y la misma transacción** (D73). `AuditoriaCambiosInterceptor`, que ya guardaba la bitácora por campo con ese mismo mecanismo, ahora también arma las filas de auditoría de seguridad con `ConstructorDeEventosDeAdministracion` y las agrega al contexto que guarda el cambio. Las modificaciones, las bajas y los permisos de un rol (que no generan clave en la base) se arman antes de guardar; las altas, justo después del primer guardado, cuando ya tienen su id, dentro de la misma transacción. Si la fila no se puede armar o guardar, el cambio se revierte entero.
2. **Qué se audita ahí**: usuarios (`usuario.creado`, `usuario.editado`, `usuario.eliminado`), roles (`rol.creado`, `rol.editado`, `rol.eliminado`), los permisos de un rol (`rol.permisos`, una sola fila por rol con lo concedido y lo retirado por código), los módulos de una empresa y el catálogo global de módulos (`modulo.cambiado`), los accesos a una empresa (`acceso.cambiado`) y las empresas (`empresa.creada`, `empresa.editada`, `empresa.eliminada`). Cada edición lleva el antes y el después de lo que cambió.
3. **A qué tabla**: a `dbo.auditoria_seguridad` cuando se sabe de qué tenant es el cambio, y a `saas.auditoria_plataforma` cuando lo hace el personal de la plataforma (D70: lo que el operador hace dentro de un tenant también lo ve la plataforma) o cuando el cambio no tiene tenant (un usuario del personal de la plataforma no tiene empresa; el catálogo global de módulos tampoco).
4. **Qué nunca se guarda** (D72): de una contraseña solo dice que cambió (`claveCambiada`); de un correo, igual (`correoCambiado`), y en las invitaciones va enmascarado; de la descripción de un rol y del RTN de una empresa, solo que cambiaron; el enlace de una invitación y el motivo de un rechazo de tasa no se guardan.
5. **Soporte** (`soporte.entrada`, `soporte.salida`): la entrada es **estricta**. `RegistrarEstrictoAsync` guarda las dos filas (tenant y plataforma) en un solo guardado y, si no puede, lanza `AuditoriaNoDisponibleException`: la pantalla no entra al tenant y lo avisa. La salida es de mejor esfuerzo: nunca se impide salir por un problema de la auditoría.
6. **Acciones del operador sobre la plataforma** (`correo.configurado`, `tasas.configurada`, `tasas.ejecutada`, `tasas.oficial_aprobada`, `tasas.oficial_rechazada`, `cola.reintento`, `cola.procesado_manual`) y las invitaciones (`invitacion.enviada`, `invitacion.anulada`): de mejor esfuerzo, **después** de que la acción se hizo, porque no son cambios de seguridad en el sentido de D73 y sus servicios guardan con su propio contexto. Nunca llevan servidor, usuario ni contraseña de correo.
7. **Accesos denegados** (`acceso.denegado`): el filtro de permisos deja una fila cuando niega una pantalla por falta de permiso. Es agregable: una fila por dirección, permiso y hora, con el tope por hora de toda la aplicación. No cubre la negación por módulo o por derechos del tenant, que redirige a «Sin acceso» y no es un 403.

**La petición tiene que estar en el tenant de la fila** (corrección del 2026-11-27): como la fila va en el mismo guardado y en la misma conexión que el cambio, una pantalla sin tenant (sin sesión, o la del operador) o con otro no puede guardarla: el predicado de bloqueo de RLS rechaza el guardado entero. Desde F1.8b hasta esta corrección no se podía restablecer la clave de un usuario con empresa. Toda pantalla que cambie una clave llama antes a `ISincronizadorDeCuentas.FijarTenantDelUsuarioAsync` (`/ResetPassword`, `/Admin/ResetPassword`, `/UserManagement` y `/ChangePassword`); lo vigilan `ClavesYTenantTests` y, con la política encendida, `ClavesConRlsSqlServerTests`. Las pruebas sobre SQLite no ven la política: lo que cambie datos de un tenant desde una pantalla sin él necesita una prueba sobre SQL Server.

**Cobertura (D76)**: `CoberturaDeAuditoriaTests` recorre las pantallas de administración o plataforma que tienen un handler `OnPost*`, `OnPut*` u `OnDelete*` y exige que cada una esté en la lista de las auditadas (con cómo: interceptor, pantalla, servicio o bitácora por campo) o en la de excepciones revisadas, con su motivo. Una pantalla nueva que escribe y no está en ninguna de las dos hace fallar la prueba.

**Una diferencia con el checklist del plan**: el plan decía que la bitácora de cambios cubriría usuarios, roles, módulos, accesos y empresas. Se usaron las tablas de auditoría de seguridad en su lugar, por tres razones: es lo que D70 y D71 definen y lo que mostrarán las pantallas de F1.8c; `bitacora_cambios` está hecha para el historial de una persona y exige un tenant en cada fila, que un usuario del personal de la plataforma no tiene; y los eventos con tipo (`usuario.editado`) se filtran y se cuentan mejor que filas por campo.

**Límites**: solo ve lo que se guarda con EF Core (un script SQL o un `ExecuteUpdate` no pasan por el interceptor; cada script que toque estos datos debe dejar su propia fila); los cambios de la cuenta global y de la membresía que hace el sincronizador siguen a los del usuario y no se auditan aparte; el registro manual de una tasa de cambio es un dato del catálogo con su «creado por».

## F1.8c: las pantallas

F1.8c agrega dos pantallas de **solo lectura** sobre lo que ya escriben F1.8a y F1.8b, y los dos permisos de D74 (script **046**, con `/alerta-bd`). No cambia las tablas ni lo que se registra, salvo la fila de cada exportación. Decisiones de Emilio del 2026-11-21:

| Pregunta | Decisión | Cómo queda |
|---|---|---|
| ¿Quién ve la auditoría del tenant? | Solo el administrador del tenant | `administracion.auditoria.ver` lo recibe el administrador de la empresa por la regla del evaluador (D60) y el operador por la suya (D66). Está en `CatalogoDePermisos.SoloDelAdministrador`: la pantalla de roles no lo ofrece y el evaluador no lo concede a un rol aunque esté en `rol_permisos` |
| ¿Exportar desde la primera versión? | Sí, a Excel y a PDF | Excel con ClosedXML (ya estaba en el proyecto). El PDF es una hoja para imprimir que el navegador guarda como PDF, igual que las constancias de Psicología: sin librería nueva |
| ¿Correo completo o enmascarado? | Enmascarado | En pantalla y en lo exportado, todo correo completo del usuario o del detalle sale como `ma***@e***.hn` (`EnmascaradoDeAuditoria`) |

| Pantalla | Ruta | Permiso | Tabla |
|---|---|---|---|
| Auditoría | `/Admin/Auditoria` (y `/Admin/Auditoria/Imprimir`) | `administracion.auditoria.ver` | `dbo.auditoria_seguridad`, siempre filtrada por el tenant de la petición además del filtro de EF y de la RLS: un operador sin tenant ve un aviso, no la de todos |
| Auditoría de la plataforma | `/Admin/AuditoriaPlataforma` (y `/Imprimir`) | `plataforma.auditoria.ver` | `saas.auditoria_plataforma`, con filtro por el tenant sobre el que se actuó |

- **Filtros**: días de Honduras (por omisión, los últimos 7), evento, resultado, parte del usuario y, en la de plataforma, tenant. 50 filas por página, lo más reciente primero.
- **Exportar** (Excel o la hoja para imprimir): como mucho 5 000 filas, las más recientes; si hay más, la hoja lo avisa. Cada exportación deja su fila: `auditoria.exportada` en la tabla del tenant y `auditoria.plataforma_exportada` en la de la plataforma, con el formato, las filas y los filtros (el usuario, enmascarado). Ver la pantalla no deja fila.
- **Orden**: el 046 va **antes** del código, porque el evaluador lee el catálogo de la base: sin las filas, nadie abre las pantallas nuevas. Al revés no pasa nada.

## F1.9a: suscriptores

La consola del operador ([ADR-032](ADR-032-consola-del-operador.md)) suma dos tipos de evento. Los deja el interceptor en la misma transacción que el cambio, y van a las **dos** tablas, para que el suscriptor también los vea:

| Evento | Cuándo | Detalle |
|---|---|---|
| `tenant.estado` | Suspender, cambiar el modo, reactivar, cancelar o recuperar un suscriptor | Código del suscriptor, estado y modo (antes y después) y el motivo |
| `tenant.plan` | Cambiar el plan de un suscriptor | Código del suscriptor, plan anterior y nuevo y el motivo |

A diferencia del resto de la auditoría, el **motivo** que escribe el operador sí se guarda, porque es parte del hecho (D80). Los correos que contenga se enmascaran.

## F1.9b: alta de un suscriptor

Un evento más, en las **dos** tablas. No lo saca el interceptor al insertar el suscriptor, porque en ese momento la conexión todavía no tiene el tenant nuevo y la base rechazaría la fila: lo agrega el servicio de alta cuando ya lo tiene, dentro de la misma transacción. Si no se puede dejar, no hay suscriptor.

| Evento | Cuándo | Detalle |
|---|---|---|
| `tenant.creado` | Dar de alta un suscriptor | Código y tipo del suscriptor, plan, código de la primera empresa, módulos y cuántos roles se crearon |

El mismo guardado deja además `tenant.plan` (sin plan anterior), `empresa.creada`, los módulos, los roles con sus permisos y `usuario.creado` del primer administrador. La invitación (`invitacion.enviada`) queda al enviarla, con el correo enmascarado. Ningún evento lleva el documento ni el correo completo.

## F1.9c: soporte con motivo y vencimiento

Los dos eventos de soporte de F1.8b dicen más ([ADR-032](ADR-032-consola-del-operador.md), D82 y D83). No cambian ni las tablas ni a cuáles
van:

| Evento | Cuándo | Detalle |
|---|---|---|
| `soporte.entrada` | Entrar a un suscriptor. Sigue siendo estricta | Código y estado del suscriptor, el motivo, los minutos pedidos y la hora UTC en que vence |
| `soporte.salida` | Dejar de dar soporte. Sigue siendo de mejor esfuerzo | Código del suscriptor y cómo: `manual`, `cambio` (se entró a otro) o `vencido` |

El **motivo** se guarda por la misma razón que en `tenant.estado`: es parte del hecho. Los correos que contenga se enmascaran. Cerrar sesión o
dejarla caducar no deja `soporte.salida`.

## F1.9d: accesos de las personas

Tres eventos más, en las **dos** tablas ([ADR-032](ADR-032-consola-del-operador.md), D85 a D88). Los agrega el servicio de accesos en la misma
transacción que el cambio: la membresía no la mira el interceptor. Si no se pueden dejar, el cambio no se hace.

| Evento | Cuándo | Detalle |
|---|---|---|
| `acceso.suspendido` | La consola suspende el acceso de una persona a un suscriptor | Código del suscriptor, número de la cuenta, usuario (el correo, enmascarado), estado en que queda y el motivo |
| `acceso.reactivado` | La consola quita su suspensión | Lo mismo; el estado puede seguir en `suspendida` si a la persona le falta algo más para entrar |
| `acceso.concedido` | La consola da acceso a una cuenta que ya existía | Lo mismo, más el rol, el número del rol de empresa y el número de la persona |

Dar un acceso deja además `acceso.cambiado` (el alta de su fila en la empresa), que saca el interceptor.

## Configuración fiscal de Facturación (script 054)

Seis eventos del **tenant**, de mejor esfuerzo y ya hecho el cambio. El CAI y el RTN son datos impresos en cada factura, no secretos.

| Evento | Cuándo | Detalle |
|---|---|---|
| `fiscal.emisor` | Guardar los datos del emisor de una empresa | RTN y razón social |
| `fiscal.establecimiento` | Crear o cambiar un establecimiento | Código fiscal, nombre y si está activo |
| `fiscal.punto_emision` | Crear o cambiar un punto de emisión | Códigos, nombre, tipo y si está activo |
| `fiscal.cai_registrado` | Registrar una autorización | CAI, tipo de documento, modalidad, rango, correlativo que sigue y fecha límite |
| `fiscal.cai_cancelado` | Cancelar una autorización | CAI, correlativo en el que quedó y el motivo |
| `fiscal.formulario_anulado` | Anular un formulario preimpreso | Número de 16 dígitos, CAI y el motivo |

## Reportes: los cambios que alteran lo que se imprime

Cuatro eventos más, de la Fase 2 del motor de reportes ([ADR-031](ADR-031-reportes-versionados-en-bd.md), RP15 y RP21). Los agrega el servicio de gestión de reportes en la misma transacción que el cambio. El de un reporte global queda en la plataforma; el de un reporte propio de una empresa, en su tenant (y también en la plataforma si lo hizo el operador). Guardar, descartar o archivar una versión no cambia lo que se imprime: queda solo en `rep_reporte_bitacora`.

| Evento | Cuándo | Detalle |
|---|---|---|
| `reporte.creado` | Se da de alta un reporte | Código del reporte, nombre y fuente de datos |
| `reporte.publicado` | Se publica un borrador, que pasa a ser la versión activa | Código del reporte, versión, versión anterior y motivo |
| `reporte.revertido` | Se vuelve a una versión publicada antes | Lo mismo |
| `reporte.estado` | Se activa o se desactiva un reporte | Código del reporte, cómo queda y el motivo si lo hay |

Los correos que lleve el motivo se enmascaran. No hace falta script: la columna `tipo` solo comprueba la forma del nombre.

## Alternativas consideradas

| # | Alternativa | Por qué no |
|---|-------------|-----------|
| 1 | Una sola tabla en `saas` sin RLS | El tenant vería su auditoría solo por un filtro de código, sin la segunda barrera de las demás tablas de tenant |
| 2 | Escribir con el `ApplicationDbContext` de la petición | Un `SaveChanges` de auditoría guardaría cambios pendientes que no le tocan, un fallo dejaría entidades inválidas rastreadas y RLS rechazaría el evento de un tenant distinto del de la petición |
| 3 | Conexión `SqlConnection` directa | Evita EF, pero obliga a copiar a mano el contexto de sesión de RLS y a ampliar la lista de conexiones directas revisadas |
| 4 | Guardar cada intento con cuenta inexistente | Un ataque anónimo haría crecer la tabla sin límite |

## Consecuencias

- El 045 agrega una tabla de tenant: los verificadores de la comprobación diaria aceptan las cifras con y sin el 045 (+5 predicados, +1 tabla, +1 clave foránea hacia `saas.tenants`), como hicieron con el 041 y el 042.
- La dirección de red es la de la conexión directa (Somee). Detrás de un proxy (Azure) habrá que configurar los encabezados reenviados en el paso de migración.
- Las dos tablas son datos personales (dirección, nombre) y no se pueden borrar: la regla de conservación (D75) y la lista de lo que nunca se guarda (D72) son parte del diseño.
- Si algo falla: el bloque ROLLBACK del 045 quita las dos tablas, sus predicados y las dos columnas de la bitácora, y se detiene si alguna tabla de auditoría tiene filas (no se descarta una auditoría sin una decisión expresa).
