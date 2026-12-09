# ADR-032 · Consola del operador (D77 a D88)

- **Estado:** Aceptada (Emilio: D77 a D84 el 2026-11-25 y D85 a D88 el 2026-11-29, las recomendaciones del plan de F1.9)
- **Fecha:** 2026-11-25
- **Decidió:** Emilio (D77 a D88); Claude (detalles de implementación, marcados como tales y confirmados por Emilio el 2026-11-30)
- **Fase:** F1.9
- **Completa:** [ADR-025](ADR-025-tenant-de-soporte.md) (soporte), [ADR-026](ADR-026-derechos-de-uso-y-estado-del-tenant.md) (derechos y estado) y
  [ADR-030](ADR-030-auditoria-de-seguridad.md) (auditoría)

## Contexto

La aplicación ya hace cumplir el estado de un suscriptor (en el código, tenant) y su plan, pero ninguna pantalla los cambiaba: dar de alta un
cliente, suspenderlo o cambiarle el plan exigía un script contra la base. F1.9 lo lleva a pantallas que solo usa el operador de la plataforma.

## Decisión

| # | Decisión | Detalle |
|---|----------|---------|
| D77 | Cuatro entregas | F1.9a estado y plan; F1.9b alta de un suscriptor; F1.9c soporte con motivo, vencimiento y aviso; F1.9d accesos de las personas. |
| D78 | El alta crea lo necesario para trabajar | Suscriptor, plan, primera empresa, módulos del plan, roles de las plantillas de esos módulos y catálogos de partida según el módulo (F1.9b). |
| D79 | El primer administrador entra por invitación | La invitación por correo registra a su persona en el mismo paso; nadie más conoce su contraseña (F1.9b). |
| D80 | Suspender y cancelar piden motivo y confirmación | Motivo obligatorio y escribir el código del suscriptor. El interno no se suspende ni se cancela. Cancelar solo desde suspendido, sin borrar datos, y se puede volver a suspendido. |
| D81 | Los planes siguen creándose por script | La consola asigna versiones de plan que ya existen. Crear planes o cambiar sus topes espera a que haya cobro (F4). |
| D82 | El soporte vence | 1 hora por defecto, a elegir 30 minutos, 1 hora o 4 horas; al vencer se sale solo (F1.9c). |
| D83 | El suscriptor se entera del soporte | La entrada queda en su auditoría con el motivo y sus administradores reciben un correo de mejor esfuerzo; sin correo para el interno y el de demostración (F1.9c). |
| D84 | En pantalla se llaman «Suscriptores» | Así no se confunden con los clientes de una empresa ni con las cuentas de usuario. |
| D85 | La suspensión de la consola es una marca propia | Script 050: dos columnas en `saas.membresias`. Guardar un usuario no la quita (F1.9d). |
| D86 | La persona de un acceso nuevo se elige o se escribe | Una ya registrada en ese suscriptor, o sus datos; nunca se copia de otro (F1.9d). |
| D87 | La consola explica por qué alguien no entra | Y enlaza a «Usuarios» dentro del soporte, que es donde se corrige (F1.9d). |
| D88 | No se suspende a la última persona que administra | Para suspenderla hay que dar antes a otra un acceso que administre (F1.9d). |

## F1.9a: estado y plan

- **Pantallas:** `/Admin/Suscriptores` (lista con estado, plan, empresas y usuarios activos frente a su tope) y `/Admin/Suscriptores/Detalle`.
  Corren en ámbito de plataforma y piden permisos de plataforma, que solo tiene el operador.
- **Permisos** (script 049, orden 94 a 99): `plataforma.suscriptores.ver`, `.crear`, `.estado`, `.plan` y `plataforma.accesos.ver`, `.editar`. Van
  los seis juntos para no repetir la alerta de base de datos; `crear` y los de accesos esperan sus pantallas.
- **Estado:** de activo a suspendido (solo lectura o bloqueo); de suspendido a activo, al otro modo o a cancelado; de cancelado a suspendido.
- **Plan:** se revisa antes (qué se gana, qué se pierde, qué topes quedarían superados) y se cambia cerrando la fila vigente de
  `saas.tenant_planes` y abriendo la nueva en una transacción. Ningún dato se borra.
- **Auditoría:** `tenant.estado` y `tenant.plan`, en las dos tablas y en la misma transacción que el cambio (ADR-030).
- **Efecto inmediato:** al guardar se olvida lo recordado del suscriptor (D55); en otras instancias, 30 segundos como máximo.

### Detalles de implementación decididos por Claude (publicados el 2026-11-27; confirmados el 2026-11-30)

- El plan del suscriptor **interno** tampoco se cambia desde la consola: es el que sostiene al operador.
- Un suscriptor **cancelado** no cambia de plan hasta recuperarlo.
- Si otra persona cambió el suscriptor mientras tanto, el cambio se rechaza y se pide volver a cargar la página.

## F1.9b: alta de un suscriptor

- **Pantalla:** `/Admin/Suscriptores/Nuevo`, con el permiso `plataforma.suscriptores.crear` (ya estaba en el 049: **sin script**). Se revisa
  antes (qué se va a crear) y se confirma escribiendo el código, porque un suscriptor no se borra.
- **Qué crea, en una sola transacción:** el suscriptor y su plan; la primera empresa; los módulos del plan; los roles copiados de las
  plantillas de esos módulos, con sus permisos; los catálogos de partida; y el primer administrador (usuario sin activar, su persona, su
  cuenta, su acceso y la invitación). El correo sale después de confirmar; si falla, el alta queda hecha y la invitación se reenvía.
- **Aislamiento:** las tablas `saas` no tienen política, las del suscriptor sí, y el tenant nuevo no existe cuando se abre la conexión. La
  conexión se abre sin `id_tenant` (no ve ni escribe ningún tenant) y lo recibe **una sola vez**, dentro de la transacción, con
  `ContextoDeSesionInterceptor.FijarTenantNuevoAsync`; queda de solo lectura, como siempre (ADR-024).
- **Auditoría:** `tenant.creado` en las dos tablas, en la misma transacción (ADR-030).

### Detalles de implementación decididos por Claude (publicados el 2026-11-28; confirmados el 2026-11-30)

- **Roles:** se llaman «Módulo - Plantilla» (por ejemplo «Control de Flota - Operador»), porque las tres plantillas se repiten por módulo.
- **Catálogos:** con Flota, los cinco cargos del script 015 y las 17 categorías de repuesto; sin Flota, solo «Supervisor» y «Otro».
- **Administrador:** su correo no puede tener ya un usuario. Dar acceso a quien ya tiene cuenta es de F1.9d.
- **Tipo:** el alta crea siempre un suscriptor de tipo «cliente».
- **Empresa nueva** (pantalla de Empresas): propone Honduras, lempira y su zona horaria. Sigue sembrando las categorías de repuesto como antes.

## F1.9c: soporte con motivo, vencimiento y aviso

- **Pantalla:** la misma `/Admin/Soporte` y los mismos permisos (`plataforma.soporte.ver` y `.entrar`): **sin script**.
- **Entrar:** «Trabajar aquí» abre un formulario con el motivo (obligatorio, hasta 300 caracteres) y la duración (30 minutos, 1 hora —por
  defecto— o 4 horas). Desde la lista de empresas, «Módulos» y «Roles» piden lo mismo si todavía no se está en ese suscriptor y después
  abren la pantalla pedida; si ya se está, la abren directo.
- **Vencimiento (D82):** la sesión guarda a qué hora vence. Un soporte vencido deja de entregarse como tenant de soporte (`AuthHelper`), así
  que ni `TenantMiddleware` ni las pantallas lo usan. `SoporteVencidoMiddleware`, antes de `TenantMiddleware`, lo retira, deja la salida y
  lo anota para avisarlo en pantalla una vez. El menú muestra los minutos que quedan.
- **Auditoría (D73, ADR-030):** `soporte.entrada` sigue siendo estricta y ahora lleva el motivo, la duración y la hora de vencimiento;
  `soporte.salida` dice cómo se salió.
- **Aviso (D83):** después de entrar, un correo a quienes administran el suscriptor con la fecha, la duración y el motivo. De mejor
  esfuerzo: la pantalla dice cuántos salieron. El interno y el de demostración no lo reciben.

### Detalles de implementación decididos por Claude (publicados el 2026-11-29; confirmados el 2026-11-30)

- **El vencimiento se mira al empezar cada petición:** la que empezó a tiempo termina con su soporte, así no se corta un guardado a la
  mitad. Un formulario enviado después de vencer no se guarda: lleva a Soporte y hay que escribirlo otra vez.
- **A quién se avisa:** cuentas activas, con membresía activa y acceso activo de administrador (`empresa_admin`) a alguna empresa del
  suscriptor; un correo para cada una, menos para quien entra.
- **El correo lleva el motivo tal como se escribió**; en la auditoría los correos que contenga se ocultan.
- **El correo sale antes de abrir la pantalla pedida:** si el servidor de correo tarda, la entrada tarda.
- **Cerrar sesión o dejarla caducar** (30 minutos sin actividad) no deja `soporte.salida`: la elección desaparece con la sesión y la
  entrada ya dice hasta cuándo podía durar.
- **La salida por vencimiento se escribe en la primera petición posterior**, así que su hora puede ser posterior a la de vencimiento.
- **No hay botón para extender:** la fila del suscriptor en uso dice «Tenant actual»; para otro plazo se sale y se entra de nuevo.

## F1.9d: accesos de las personas

- **Pantallas:** `/Admin/Suscriptores/Accesos` (permiso `plataforma.accesos.ver`; suspender y quitar la suspensión piden `.editar`) y
  `/Admin/Suscriptores/DarAcceso` (`.editar`). Los permisos vinieron en el 049. Todo dato personal viaja por POST, nunca en la dirección.
- **Script 050 (D85), antes que el código:** `saas.membresias.suspendida_plataforma_en` y `motivo_suspension_plataforma`, con una
  restricción que obliga a que vayan juntas y a que una membresía marcada esté `suspendida`. El sincronizador de cuentas respeta la marca.
- **Por qué no entra (D87):** suscriptor cancelado, cuenta inactiva, suspensión de la consola, usuario inactivo, sin persona o sin acceso
  encendido a una empresa activa.
- **Dar acceso (D86):** a una cuenta que ya existe. Crea su membresía y su acceso a una empresa, como administradora o con un rol activo.
- **Auditoría:** `acceso.suspendido`, `acceso.reactivado` y `acceso.concedido`, en las dos tablas y en la misma transacción (ADR-030).
- **Efecto inmediato:** al guardar se olvida lo recordado de la identidad; en otras instancias, 30 segundos como máximo.

### Detalles de implementación decididos por Claude (publicados el 2026-11-30; confirmados ese día)

- **La suspensión es por suscriptor:** la cuenta y los accesos de la persona en otros suscriptores no cambian. La consola muestra el estado
  de la cuenta, pero no lo cambia.
- **Solo se suspende un acceso activo**, y quitar la suspensión solo borra la marca: si además falta algo (usuario inactivo o sin persona),
  sigue sin entrar y la pantalla lo dice.
- **Quién cuenta como administrador (D88):** membresía activa, cuenta activa que no sea del operador, persona vigente y acceso de
  administrador a una empresa activa. Al operador sí se le puede suspender en un suscriptor; su acceso de plataforma no cambia.
- **Dar acceso** solo en un suscriptor activo; suspender y quitar la suspensión, también en uno suspendido; en uno cancelado, nada.
- **Una persona, una cuenta por suscriptor:** no se da acceso con una persona que ya entra ahí con otra cuenta.
- **Tope de usuarios:** los accesos que da la consola cuentan para el plan (los del operador no), y quitar una suspensión también lo revisa.
- **Lo que no hace:** un acceso dado desde la consola no crea un usuario, así que no aparece en la pantalla «Usuarios» del suscriptor (sí en
  su auditoría); no se manda correo a la persona, y un acceso no se borra, se suspende.

## Cierre de la etapa (2026-11-30)

- Los seis criterios de salida de F1.9 se cumplen. La evidencia, y lo que no se probó en producción, está en
  `1 - Documetacion/Operacion/F1/LEEME_F19.md`.
- **Aislamiento (criterio 6):** la base separa las tablas de trabajo de cada suscriptor. `dbo.empresas` rechaza escrituras ajenas pero se
  lee; `dbo.domain_events` y las tablas de `saas` con `id_tenant` (suscriptores, planes asignados, membresías, invitaciones y auditoría de
  plataforma) no tienen política y las protege la aplicación. Emilio dio el criterio por cumplido y pidió revisar esas tablas en F1.10.

## Alternativas consideradas

| # | Alternativa | Por qué no |
|---|-------------|-----------|
| D77 | Dejar los accesos para F1.10 | El acceso de una persona ya pidió un script una vez; la consola quedaría incompleta. |
| D78 | Alta solo de suscriptor y empresa | El resto volvería a hacerse a mano, que es lo que se quiere evitar. |
| D79 | Contraseña temporal escrita por el operador | La conocería otra persona. |
| D80 | Sin botón de cancelar | Seguiría exigiendo SQL. |
| D81 | Editor de planes | Suma pantallas, un script y control de concurrencia antes de que haya cobro. |
| D82 | Soporte sin vencimiento | Una sesión olvidada seguiría viendo datos del suscriptor. |
| D83 | Solo auditoría | El suscriptor tendría que ir a buscarlo. |
| D84 | «Cuentas de cliente» | Se confunde con las cuentas de usuario. |
| D85 | Apagar el usuario desde la consola, sin marca | Cualquiera con permiso sobre «Usuarios» lo volvería a encender. |
| D86 | Copiar la persona desde otro suscriptor | Mezclaría datos de un cliente en otro. |
| D87 | Corregir usuarios y personas desde la consola | Duplicaría pantallas y escribiría datos de un suscriptor sin soporte ni su aviso. |
| D88 | Permitirlo con un aviso | El suscriptor quedaría sin nadie que lo administre. |

## Cómo se verifica

- `Services/Plataforma/ServicioDeSuscriptoresTests`: transiciones, motivo y confirmación, suscriptor interno, concurrencia, planes disponibles,
  las dos filas de auditoría y que sin auditoría no hay cambio.
- `Paginas/SuscriptoresPaginasTests` y `Services/Permisos/PermisosPageFilterTests`: las pantallas y quién las abre.
- `Services/Plataforma/ServicioDeAltaDeSuscriptoresTests` (qué crea el alta, que un fallo en el último paso no deja nada y qué se
  rechaza) y `SqlServer/Rls/AltaDeSuscriptorConRlsSqlServerTests` (el alta con la política encendida y la conexión que recibe el tenant).
- F1.9c: `Paginas/SoporteTests` (motivo, duración, auditoría, aviso y salidas), `Services/Tenancy/SoporteVencidoTests` y
  `TenantDeSoporteTests` (el vencimiento), `Services/Plataforma/AvisoDeSoporteTests` y `SqlServer/Rls/SoporteConRlsSqlServerTests` (con la
  política encendida: el aviso encuentra a quien administra y el soporte vencido ya no entrega datos).
- F1.9d: `Services/Plataforma/ServicioDeAccesosTests` (motivos, suspensión que sobrevive a guardar el usuario, último administrador,
  quitar la suspensión, dar acceso, rechazos sin dejar nada y tope de usuarios), `SqlServer/Rls/AccesosConRlsSqlServerTests` (con la
  política encendida) y el ensayo del script 050 en una copia local.
- Recorrido en navegador sobre SQL Server con la política de aislamiento encendida (ver `1 - Documetacion/Operacion/F1/LEEME_F19.md`).
