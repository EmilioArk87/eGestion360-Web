# Arquitectura SaaS multi-tenant — eGestion360

Registro de las decisiones de arquitectura (ADR) que convierten eGestion360 en una plataforma ERP + CRM SaaS
multi-tenant. Las 14 decisiones del plan se aprobaron el **2026-10-10**, y ese mismo día la decimoquinta (ADR-015),
que salió de la prueba de concepto de RLS, y las dos que salieron de la comparación de hosting (ADR-016 y ADR-017). La
comparación está en https://claude.ai/artifact/XBhZiWF8A8GEtK8nEUMQQG. El análisis completo (diagnóstico, diagramas,
dependencias, MVP y roadmap) está en el artifact del plan:
https://claude.ai/artifact/DCHBZVf4QPoqkdLBJ5xmEt (privado; solo lo abre quien tenga acceso).

> Esta carpeta describe el **modelo objetivo**. Mientras una fase no se implemente, el código sigue funcionando como
> describe [ESTANDARES_ERP.md](../ESTANDARES_ERP.md). Cada ADR dice en qué fase se aplica.

---

## Resumen de la arquitectura aprobada

**Monolito modular**: una sola aplicación desplegable, dividida en módulos con fronteras explícitas. Tres piezas:

| Pieza | Responsabilidad | Ejemplos |
|---|---|---|
| **Core SaaS** (plano de control, esquema `saas`) | Administrar la plataforma y cobrar a los tenants | Tenants y su estado, planes y versiones, suscripciones, facturas SaaS, cobros y pagos, puerto de pasarelas |
| **Kernel compartido** | Infraestructura transversal, sin dominio | Aislamiento, identidad, autorización, derechos de uso, auditoría, outbox, catálogos globales |
| **Core ERP/CRM** (por tenant) | Maestros que usan todos los módulos | Empresas, sucursales, puntos de emisión, terceros, productos, impuestos, monedas, numeraciones, periodos, dimensiones |

Reglas de convivencia entre módulos:

1. Cada módulo es dueño de sus tablas; ningún módulo escribe en tablas de otro.
2. Las lecturas entre módulos pasan por servicios de consulta con interfaz pública.
3. Las reacciones entre módulos pasan por eventos del outbox (`domain_events`): asíncronos, idempotentes y versionados.
4. Lo transversal (tenant, permisos, auditoría, numeración, impuestos, conversión de moneda) se usa desde el kernel o el
   Core ERP; no se reimplementa en cada módulo.
5. El código nunca pregunta por el nombre de un plan; pregunta por un derecho de uso.

### Roadmap

| Fase | Contenido | Hito |
|---|---|---|
| F0 | Fundamentos: ADR, CI, LocalDB y prueba de concepto de RLS, saneamiento, comparación de hosting | |
| F1 | Kernel: tenancy, aislamiento, identidad, autorización, derechos de uso, auditoría | |
| F2 | Core ERP/CRM: maestros, sucursales, numeraciones, periodos, dimensiones | |
| F3 | Contabilidad automática | MVP técnico |
| F4 | Comercialización SaaS: planes, suscripciones, cobro con pago manual (requiere migrar hosting) | MVP comercial |
| F5 | Bancos y Tesorería, Compras básicas y CxP | |
| F6 | CRM y Servicios | |
| F7 | Inventarios y Activos fijos | |
| F8 | Presupuesto y aprovisionamiento, Talento Humano | |
| F9 | Finanzas gerenciales, analítica, automatización, escala | |

CRM y Talento Humano pueden avanzar en paralelo desde F2; las pasarelas de pago, desde F4. Cada fase cierra con
pruebas, QA con el rol real, informe y autorización de Emilio.

### Regla de aislamiento de cada tabla

Cada tabla tiene su categoría (tenant, mixta, infraestructura, global, plataforma o legado) en
`eGestion360Web.Tests/Arquitectura/ClasificacionDeTablas.cs`. El arnés `ArnesAislamientoTests` falla si se agrega una
tabla sin clasificar o si una tabla de tenant nueva nace sin `id_tenant`. La lista de tablas que aún no tienen
`id_tenant` solo puede bajar; F1 termina cuando queda vacía. Ver
[PRUEBAS_AUTOMATIZADAS.md](../PRUEBAS_AUTOMATIZADAS.md).

---

## Índice de ADR

| ADR | Decisión | Fase | Estado |
|---|---|---|---|
| [ADR-001](ADR-001-aislamiento-multitenant.md) | Base compartida con `id_tenant` y Row-Level Security | F0–F1 | Aceptada 2026-10-10; un punto reemplazado por ADR-015 |
| [ADR-002](ADR-002-jerarquia-organizativa.md) | Tenant → Empresa → Sucursal → Punto de emisión; dimensiones fuera del árbol | F1–F2 | Aceptada 2026-10-10 |
| [ADR-003](ADR-003-identidad-y-membresias.md) | Cuenta de acceso global con membresías por tenant | F1 | Aceptada 2026-10-10 |
| [ADR-004](ADR-004-persona-maestra-por-tenant.md) | Persona maestra acotada al tenant | F1–F2 | Aceptada 2026-10-10 |
| [ADR-005](ADR-005-catalogo-contable-por-empresa.md) | Catálogo contable por empresa, creado desde plantilla | F3 | Aceptada 2026-10-10 |
| [ADR-006](ADR-006-factura-fiscal-de-la-plataforma.md) | La factura fiscal SaaS la emite el tenant interno de SIP | F4 | Aceptada 2026-10-10 |
| [ADR-007](ADR-007-hosting.md) | Somee para desarrollo; migrar antes del primer cliente externo | F0, antes de F4 | Aceptada 2026-10-10 |
| [ADR-008](ADR-008-autenticacion-cookie-claims.md) | Autenticación por cookie con claims y políticas de autorización | F1 | Aceptada 2026-10-10 |
| [ADR-009](ADR-009-alcance-del-mvp.md) | El MVP incluye Contabilidad automática | F3–F4 | Aceptada 2026-10-10 |
| [ADR-010](ADR-010-orden-contabilidad-y-cobro-saas.md) | Contabilidad (F3) antes del cobro SaaS (F4) | F3–F4 | Aceptada 2026-10-10 |
| [ADR-011](ADR-011-claves-primarias.md) | Claves INT/BIGINT más `uid_publico` donde se expone | F1 en adelante | Aceptada 2026-10-10 |
| [ADR-012](ADR-012-pasarela-de-pago-inicial.md) | Solo pago manual en el MVP; pasarelas por puerto y adaptador | F4 | Aceptada 2026-10-10 |
| [ADR-013](ADR-013-esquemas-sql.md) | Esquemas `saas` y `seg`; módulos ERP en `dbo` con prefijo | F1 en adelante | Aceptada 2026-10-10 |
| [ADR-014](ADR-014-script-010-en-espera.md) | El script 010 no se aplica hasta rediseñarlo | F1–F3 | Aceptada 2026-10-10 |
| [ADR-015](ADR-015-predicados-rls-solo-por-tenant.md) | Predicados de RLS solo por tenant; la plataforma no lee datos de tenants (resultado de la PoC F0.5) | F1 | Aceptada 2026-10-10 |
| [ADR-016](ADR-016-hosting-azure.md) | Producción en Azure App Service Linux (B1) y Azure SQL Database (S0); staging en el mismo plan | Staging en F1, corte antes de F4 | Aceptada 2026-10-10 |
| [ADR-017](ADR-017-dotnet-10.md) | Actualizar a .NET 10 LTS y EF Core 10 antes del 10 nov 2026 | F0.10 | Aceptada 2026-10-10; un punto modificado por ADR-018 |
| [ADR-018](ADR-018-somee-dependiente-del-framework.md) | En Somee, publicar .NET 10 dependiente del framework; el `web.config` del servidor no se toca | F0.10 | Aceptada 2026-10-10 |
| [ADR-019](ADR-019-arranque-fase-1.md) | Decisiones de arranque de la Fase 1 (D18 a D25): tenants iniciales, cuentas en `saas`, `domain_events` sin RLS, ensayos con copia real, MFA, operador, cuentas inactivas y orden con .NET 10 | F1 | Aceptada 2026-10-11 |
| [ADR-020](ADR-020-filtro-global-de-tenant-en-ef.md) | Filtro global de tenant en EF y ámbito de plataforma interino (D26 a D28): cerrado por defecto, lista revisada de rutas de plataforma, F1.3 en tres partes | F1 | Aceptada 2026-10-14
| [ADR-021](ADR-021-contraer-id-tenant-y-claves-compuestas.md) | Contraer id_tenant y claves foráneas compuestas (D29 a D32): 78 compuestas, modelo de EF sin cambios, índices por empresa intactos, aplicar tras una semana sin nulos | F1 | Aceptada 2026-10-14
| [ADR-022](ADR-022-filtro-de-borrado-logico-solo-en-hojas.md) | Filtro de borrado lógico solo en las 13 entidades que nadie referencia (D33 y D34); ignorarlo se pide por su nombre | F1 | Aceptada 2026-10-14
| [ADR-023](ADR-023-politica-rls-por-tenant.md) | Política RLS por tenant (D35 a D37): `empresas` con lectura abierta y escritura aislada, la plataforma no lee datos de tenant sin «tenant de soporte», planes de consulta tolerados hasta que la tabla crezca | F1 | Aceptada 2026-10-14
| [ADR-024](ADR-024-contexto-de-sesion-por-conexion.md) | Contexto de sesión por conexión (D38 a D40): un interceptor de EF fija tenant y ámbito al abrir cada conexión y vigila que no quede viejo; el inicio de sesión fija el tenant del usuario; todo proceso con ámbito propio declara su tenant | F1 | Aceptada 2026-10-14
| [ADR-025](ADR-025-tenant-de-soporte.md) | Tenant de soporte del administrador general (D41 a D43): elige con qué tenant trabaja, las pantallas de datos de un tenant lo exigen, y crear, editar y eliminar empresas fijan el tenant de la empresa antes de guardar | F1 | Aceptada 2026-10-14
| [ADR-026](ADR-026-derechos-de-uso-y-estado-del-tenant.md) | Derechos de uso y estado del tenant en cada petición (D53 a D55): suspendido = solo lectura (o bloqueo), límites de usuarios y empresas, memoria de 30 s, el módulo exige plan y activación de la empresa, el operador nunca se bloquea | F1.7 | Aceptada 2026-10-15 (detalles por confirmar al publicar)
| [ADR-027](ADR-027-identidad-global-y-cookie-con-claims.md) | Identidad global y cookie con claims (D44 a D50): la identidad sale de la cookie y se compara con la base cada 30 s, la sesión queda de espejo, bloqueo por intentos, MFA con TOTP (operador desde el primer día), entrada en tres pasos y cuentas que siguen a Users | F1.5 | Aceptada 2026-10-15 (detalles por confirmar al publicar)
| [ADR-028](ADR-028-invitaciones-por-correo.md) | Invitaciones por correo: el administrador invita a una persona ya registrada, que elige su propia clave con un enlace de un solo uso; el usuario nace sin activar y se activa al aceptar; sin scripts nuevos | F1.5 | Aceptada 2026-11-02 (probada en producción)
| [ADR-029](ADR-029-permisos-por-accion.md) | Permisos por acción (D57 a D65): catálogo `modulo.recurso.accion` de 72 permisos, roles plantilla, permisos por rol con RLS, evaluador por petición con memoria de 30 s y migración de las 4 casillas sin que nadie gane ni pierda permisos | F1.6 | Aceptada 2026-11-03 (F1.6a: script 041 aplicado 2026-11-09; F1.6b: filtro de permisos en modo Registrar, publicada 2026-11-10, [anexo](ADR-029-anexo-permisos-por-pagina.md); F1.6c: plataforma y administración en modo Aplicar) |
| [ADR-030](ADR-030-auditoria-de-seguridad.md) | Auditoría de seguridad y de plataforma (D70 a D76): dos tablas inmutables (una de tenant con RLS y una de plataforma), catálogo de eventos `grupo.accion`, escritura aparte y de mejor esfuerzo, agregación de los intentos con cuentas que no existen y nada de claves, códigos ni tokens | F1.8 | Aceptada 2026-11-18 (F1.8a: tablas, servicio y eventos de entrada, script 045 aplicado y código publicado el 2026-11-19; F1.8b: administración, soporte y plataforma, solo código, publicada y probada el 2026-11-23; F1.8c: pantallas «Auditoría» y «Auditoría de la plataforma» con Excel e impresión, script 046 aplicado y código publicado el 2026-11-23, exportaciones verificadas en producción el 2026-11-23 y el 2026-11-25)
| [ADR-031](ADR-031-reportes-versionados-en-bd.md) | Reportes versionados en la BD por tenant (RP1 a RP9): plantillas Scriban y configuración JSON en tablas `rep_` mixtas (global → tenant), versiones inmutables una vez publicadas con huella calculada por la BD, una versión activa por reporte, bitácora y ejecuciones inmutables; sin PDF nativo en la Fase 1 | Reportes (complementario) | Propuesta 2026-11-22 (Fase 1: script 047 aplicado y código publicado el 2026-11-25, verificada en producción con la constancia de licencia) |
| [ADR-032](ADR-032-consola-del-operador.md) | Consola del operador (D77 a D84): suscriptores en pantalla, estado y plan con motivo y confirmación, alta desde plantilla, soporte con motivo y vencimiento, accesos; el suscriptor interno no se toca y los planes siguen creándose por script | F1.9 | Aceptada 2026-11-25 (F1.9a publicada el 2026-11-27: pantallas de estado y plan, con el script 049 aplicado; F1.9b, alta de un suscriptor, publicada el 2026-11-28 y probada en producción el 2026-11-29; F1.9c, soporte con motivo, vencimiento y aviso, publicada y probada en producción el 2026-11-29; F1.9d pendiente) |

---

## Cómo registrar una decisión nueva

- Un archivo por decisión: `ADR-NNN-descripcion-corta.md`, con el siguiente número libre. Nunca se reutiliza un número.
- Estados: **Propuesta** → **Aceptada** (con fecha) → **Reemplazada por ADR-NNN** o **Retirada**.
- Un ADR aceptado no se reescribe: si la decisión cambia, se crea uno nuevo que lo reemplaza y el viejo solo cambia su
  estado. Corregir erratas o agregar enlaces sí está permitido.
- Agregar la fila al índice de este archivo.

Plantilla:

```markdown
# ADR-NNN · Título de la decisión

- **Estado:** Propuesta
- **Fecha:** AAAA-MM-DD
- **Decidió:** nombre
- **Fase:** F#

## Contexto
Qué problema hay y qué datos lo respaldan.

## Decisión
Qué se decide, en términos verificables.

## Alternativas consideradas
Cada opción y por qué no se eligió.

## Consecuencias
Qué cambia en el código, en la base y en la operación; costos y riesgos.

## Cómo se verifica
Pruebas o revisiones que demuestran que se cumple.
```
