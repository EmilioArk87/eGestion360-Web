# ADR-031 · Reportes versionados en la base de datos por tenant

- **Estado:** Propuesta (pendiente de aprobación de Emilio; RP3 sin PDF nativo ya decidido el 2026-11-22). Fase 1: script 047 aplicado en `eBD_SPD` y código publicado el 2026-11-25 (`dev` `f222fc1`); ese día se verificó en producción con impresiones reales de la constancia de licencia (versión 1, con su fila en `dbo.rep_ejecuciones`). Fase 2: R2a a R2c publicadas el 2026-12-15; R2d a R2f (pantallas, impresión y cierre) terminadas el 2026-12-18 y por publicar juntas.
- **Fecha:** 2026-11-22
- **Decide:** Emilio. Diseño de Claude, a partir de [PLAN_MOTOR_REPORTES_BD.md](../PLAN_MOTOR_REPORTES_BD.md)
- **Fase:** complementaria al roadmap F0–F9 (Fase 1 del plan de reportes: infraestructura y piloto de constancias)
- **Desarrolla:** [ADR-013](ADR-013-esquemas-sql.md) (esquema `dbo` con prefijo), [ADR-015](ADR-015-predicados-rls-solo-por-tenant.md) (tablas mixtas: global o de un tenant) y el patrón de inmutabilidad de `dbo.bitacora_cambios` (script 014) y de las tablas de auditoría (script 045, [ADR-030](ADR-030-auditoria-de-seguridad.md))

> Las decisiones de este ADR se numeran **RP1 a RP9** para no chocar con la numeración D del roadmap principal, que siguen usando otras etapas en paralelo.

## Contexto

Hoy cada salida impresa o exportable vive en el código:

- La **constancia psicológica** (licencia de conducir) tiene sus medidas en milímetros, el CSS, la redacción y la versión (`"1"`) en `Services/Psicologia/PlantillasConstancia.cs` y `Pages/Psicologia/Constancias/Imprimir.cshtml`. Cada ajuste de un milímetro (ya hubo varios el 2026-11-16 y el 2026-11-17) exige compilar y publicar. `psi.impresiones` guarda `plantilla` y `version_plantilla`, pero la versión es un texto escrito a mano y no permite reconstruir cómo se veía una constancia emitida.
- Los **KPI de Flota** se calculan en C# y se exportan con ClosedXML.
- Vienen **facturas con CAI**, notas de crédito y débito, recibos, estados de cuenta y reportes contables.

Se quiere que el diseño, las medidas y los textos de cada reporte se guarden en la base de datos, versionados, con herencia de una plantilla global hacia la personalización de cada tenant, con histórico inmutable y con registro de qué versión se usó en cada impresión.

## Decisión

| # | Decisión | Cómo queda |
|---|----------|------------|
| RP1 | **Datos en código, presentación en BD** | En BD: la plantilla (HTML y CSS con Scriban), la configuración en JSON (medidas en mm, papel, textos legales, columnas de Excel) y los metadatos. En código: las **fuentes de datos** (`IReporteDataSource`, una clase por fuente, p. ej. `psi.constancia`). **Nunca** se guarda ni se ejecuta SQL editable desde la BD |
| RP2 | **Motor de plantillas: Scriban** | Paquete NuGet liviano y con *sandbox*: la plantilla no puede ejecutar C# ni tocar archivos (a diferencia de compilar Razor en tiempo de ejecución). Toda salida de datos de personas pasa por `html.escape` |
| RP3 | **Excel: ClosedXML** (ya instalado); **sin PDF nativo en la Fase 1** (decidido por Emilio el 2026-11-22) | La impresión sigue siendo HTML/CSS con `window.print()`, como hoy. Excel con un esquema declarativo en `configuracion_json` (hojas, columnas, formatos, totales) llega en la Fase 3. El tipo `pdf` queda en el CHECK para un renderizador futuro (p. ej. QuestPDF) |
| RP4 | **Herencia Global → Tenant** con tablas mixtas | `id_tenant` nulo = plantilla global de la plataforma; con valor = personalización o reporte propio del tenant. Al generar se busca `(tenant actual, codigo)` y, si no hay, `(NULL, codigo)`. RLS con `seg.fn_mixta_lectura` / `seg.fn_mixta_escritura` (como `dbo.tasas_cambio`): un tenant ve las globales y las suyas y solo escribe las suyas; las globales solo se escriben con `ambito = 'plataforma'` en el contexto de sesión |
| RP5 | **Versiones inmutables una vez publicadas** | Una versión nace `borrador`, se publica una sola vez (`publicada`) y solo puede pasar a `archivada`. Publicada o archivada no cambia su contenido ni se borra; un borrador sí. Lo garantiza un disparador en la BD, no solo el código |
| RP6 | **Huella del contenido** | `hash_sha256` es una columna **calculada y persistida** en la BD: SHA-256 de `contenido_plantilla + N'|' + ISNULL(configuracion_json, N'')` en UTF-16LE (el `NVARCHAR` de SQL Server), en hexadecimal mayúscula. Nadie puede escribir una huella que no corresponda al contenido; el código puede recalcularla con `Encoding.Unicode` para verificar |
| RP7 | **Una sola versión activa por reporte** | `rep_reportes.id_version_activa` apunta a una versión `publicada` **del mismo reporte**. Revertir es mover ese puntero a una versión publicada anterior (y dejarlo en la bitácora como `REVERTIR`); no se copia contenido. No se puede archivar la versión activa |
| RP8 | **Bitácora y ejecuciones inmutables** | `dbo.rep_reporte_bitacora` (mixta) registra cada acción sobre definiciones y versiones. `dbo.rep_ejecuciones` (de tenant, `seg.fn_tenant_actual`) registra cada generación con la versión exacta (`id_version` y `numero_version`). Las dos rechazan `UPDATE` y `DELETE` con un disparador `INSTEAD OF`, como la auditoría (045). La vista previa de un borrador no deja ejecución |
| RP9 | **Convivencia con Psicología** | `psi.impresiones` no cambia en la Fase 1. Al conectar el motor, la impresión registra además una fila en `dbo.rep_ejecuciones`, y `version_plantilla` pasa a guardar el `numero_version` real de la BD |

### Fase 2: pantallas para ver, diseñar y publicar

El detalle de la Fase 2 (decisiones RP10 a RP23, etapas R2a a R2f) está en el plan «Gestión de reportes», https://claude.ai/artifact/2HiwiqUydicq16G3fXQ67L (privado; solo lo abre quien tenga acceso). Lo decidido e implementado hasta el 2026-12-18:

- **RP10 (permisos de edición), decidida C:** editan el operador (los reportes globales) y el administrador de cada empresa (sus reportes propios y sus personalizaciones).
- **RP16, decidida pdfme:** los reportes se diseñan con un diseñador visual en milímetros (pdfme, MIT) y se guarda un JSON, no HTML; el filtro de HTML que pedía RP10 se reemplaza por la validación del JSON.
- **RP14 (permisos), etapa R2a:** script `060_permisos_reportes.sql`, órdenes 100 a 105: `plataforma.reportes.ver`, `.editar` y `.publicar` (operador) y `administracion.reportes.ver`, `.editar` y `.publicar` (empresa). `administracion.reportes.editar` y `.publicar` los tiene solo el administrador de la empresa (`CatalogoDePermisos.SoloDelAdministrador`), porque cambian lo que imprimen los demás usuarios.
- **RP18 y RP20 (pdfme dentro de la app), etapa R2b:** el PDF se arma en el navegador y la app sirve su propia copia de pdfme 6.2.8 en `wwwroot/lib/pdfme`, con sus licencias y la fuente Arimo, que mide lo mismo que Arial. Nada se carga de un sitio externo. La arma `herramientas/pdfme/armar.mjs` (guía en `herramientas/pdfme/LEEME.md`); Node se necesita solo en el equipo de desarrollo. `PaquetePdfmeTests` comprueba por huella que lo servido es lo armado.
- **RP12, RP15, RP17, RP19 y RP21 (servicio de gestión), etapa R2c:** solo código en `Services/Reportes/`. No cambia lo que se imprime.
  - **Motor de cada versión (RP17):** `configuracion_json` dice `{"motor":"pdfme","version_pdfme":"6.2.8"}`; sin motor, es Scriban. `MotorReportesService` entrega las de pdfme sin compilar (desde R2e; antes se las saltaba).
  - **Fuentes (RP19 y RP22):** `IFuenteDeReporte` declara los campos, un ejemplo inventado, el permiso de impresión, la carga por empresa con sus impedimentos y la fila del registro propio del módulo. `FuenteConstanciaPsicologia` es la primera; la página `Imprimir` de las constancias ya lee sus datos de ella.
  - **Validación (RP12):** `ValidadorDePlantillaPdfme` revisa en el servidor el JSON al guardar y al publicar: tipos permitidos, nombres únicos, campos de la fuente, todo dentro de la hoja, solo letras de la app e imágenes PNG o JPG incrustadas de hasta 500 KB. En un texto fijo admite `{campo}`, `{campo || 'texto'}` y `{campo == 'valor' ? 'uno' : 'otro'}`; lo demás se rechaza, porque pdfme lo imprimiría mal sin avisar.
  - **Gestión:** `IGestionDeReportes` da de alta, abre, guarda y descarta el borrador, publica, revierte, archiva y activa o desactiva. La plataforma solo trabaja los globales y cada empresa solo los suyos; de un global, la empresa lee lo publicado y lo personaliza. Cada acción y su fila en la bitácora van en la misma transacción, y las que cambian lo que se imprime dejan también su evento de auditoría (RP15, ADR-030).
  - **Dos personas a la vez:** quien guarda, descarta o publica manda la huella del borrador que vio; quien revierte, la versión activa que vio. Si ya cambió, no se pisa.
  - **Códigos (RP21):** salen del nombre, con hasta 40 caracteres. Los propios de una empresa empiezan con `emp_` y los globales no pueden, así que uno nunca tapa al otro; una personalización conserva el código del global.
- **RP11, RP13 y RP14 (pantallas), etapa R2d:** lista, alta, detalle, diseñador, vista de una versión y comparación. Son las mismas en dos sitios: `/Admin/ReportesPlataforma` (operador, los globales, siempre en ámbito de plataforma) y `/Admin/Reportes` (la empresa, los suyos; el operador entra con un suscriptor de soporte elegido). Lo común está en `Pages/Admin/ReportesComun` y cada página declara sus permisos.
  - **Lo que ve una empresa:** los reportes de los módulos que tiene contratados y activos; lo demás da 404. El operador en soporte no está en ninguna empresa y ve los de los módulos del plan del suscriptor.
  - **Diseñador:** `wwwroot/js/reportes-disenador.js` sobre pdfme, con los campos de la fuente al lado. Antes de guardar, el servidor revisa el JSON y el navegador comprueba que el PDF se arma. Mientras la persona trabaja, la página avisa cada 5 minutos que sigue ahí, para que la sesión no venza; si venció, basta entrar en otra pestaña y volver a guardar.
  - **PDF:** lo arma `wwwroot/js/reportes-pdf.js`, que también usará la impresión (R2e). Los campos de un texto con variables se leen del texto, no de la lista que guarda pdfme, y las llaves que traiga un dato se cambian por paréntesis, porque entre llaves va una expresión.
  - **Vista previa y versiones:** siempre con los datos inventados de la fuente y sin dejar fila en `rep_ejecuciones`. Los elementos `guia_` solo salen al pedir la hoja de prueba. Una versión de Scriban se muestra como HTML en un marco aislado.
  - **Orden de publicación:** R2a a R2c se publicaron el 2026-12-15, con el 060 aplicado antes. R2d no sale sola: sin R2e la impresión no usa versiones de pdfme, y una versión de pdfme publicada de la constancia haría que Imprimir volviera a la hoja del código. R2d, R2e y R2f se publican juntas.
- **RP18, RP20 y RP22 (impresión), etapa R2e:** sin cambios en la base.
  - **`/Reportes/Imprimir?reporte=código&id=N`:** imprime un registro con cualquier reporte publicado de su fuente. Las reglas son de la fuente: el permiso (lo exige el filtro, ver [ADR-029, anexo](ADR-029-anexo-permisos-por-pagina.md)), que el registro sea de la empresa de la sesión (si no, 404), sus impedimentos (una constancia anulada no se imprime) y qué se anota. Con pdfme, la página entrega la plantilla y los datos y el navegador arma el PDF; con Scriban, la hoja sale del servidor.
  - **Registro:** el botón «Imprimir» anota en `rep_ejecuciones` y en el registro del módulo (`psi.impresiones`) en el mismo `SaveChanges`, y solo si la versión sigue siendo la que la persona miraba. La hoja de prueba (con las marcas de la guía) no se anota.
  - **Reportes de un formato:** `psi_constancia_licencia` (y sus personalizaciones, que conservan el código) solo imprime constancias de ese formato: su redacción da por hecho el resultado, y en otra constancia diría «APTO para conducir». Los demás reportes de la fuente sirven para cualquiera (`IFuenteDeReporte.ReportesDeFormato`).
  - **Constancias:** su página conserva la dirección y elige según el motor. Si el PDF no se puede armar, ofrece la hoja de respaldo (`?respaldo=true`, la de siempre en Razor), que se anota con la versión del formato en código. En el expediente, «Imprimir con…» lista los demás reportes que sirven para cada constancia.
  - **Nombre y DNI enteros:** pdfme corta renglones en los espacios normales, así que la fuente ofrece `nombre_junto` y `dni_junto` (espacios de no separación; un nombre de más de 45 letras se deja partir entre palabras). La plantilla de la versión 5 está en `eGestion360Web.Tests/Services/Reportes/constancia_licencia_v5_pdfme.json`; el 2026-12-18 sus dos hojas de prueba (con y sin guía) calzaron en papel. Se publica en producción desde la pantalla, después de desplegar R2d a R2f.
- **Cierre, etapa R2f:** fichas de las pantallas en `1 - Documetacion/Vistas/` (`Admin_Reportes.md` y `Reportes_Imprimir.md`), plan del motor al día, unión con `dev` compilada y probada en una copia temporal, y recorrido de los criterios de aceptación del plan en el navegador. La lista de reportes muestra ahora el motor de la versión en uso, que el plan pedía y faltaba. Las dos pantallas de impresión ya no ofrecen «Descargar» ni «Abrir en otra pestaña» (decidido el 2026-12-18): por ahí salía el documento sin quedar anotado. No lo cierra del todo, porque el visor de PDF del navegador trae sus propios botones. La vista previa del diseñador, con datos inventados, los conserva. Sin cambios en la base.
- **RP23 (peso de la primera descarga), decidida A como entrega aparte:** pdfme pesa 7,0 MB en la primera visita de cada equipo porque el sitio no comprime los archivos estáticos. Servir las copias comprimidas que .NET ya genera los deja en 1,5 MB, pero cambia cómo se sirven todos los estáticos: va sola, probada en local y en Somee. No frena R2d a R2f.


## El modelo de datos (script 047)

| Tabla | Tipo de tabla | RLS en `seg.pol_tenant` | Qué guarda |
|---|---|---|---|
| `dbo.rep_reportes` | mixta (`ITenantOpcionalEntity`) | `fn_mixta_lectura` / `fn_mixta_escritura`, 5 predicados | El reporte: código, nombre, módulo, fuente de datos, tipo de salida y la versión activa |
| `dbo.rep_reporte_versiones` | mixta | ídem | Cada versión con su número, estado, plantilla, configuración JSON, huella, motivo y versión de origen (si se clonó) |
| `dbo.rep_reporte_bitacora` | mixta | ídem | Quién hizo qué sobre un reporte o una versión, cuándo, con qué motivo y con qué petición. Inmutable |
| `dbo.rep_ejecuciones` | de tenant (`ITenantEntity`) | `fn_tenant_actual`, 5 predicados | Cada generación o impresión con la versión exacta usada, el registro de origen y los parámetros. Inmutable |

Reglas que valida la BD (disparadores `AFTER` en reportes y versiones):

- Una versión tiene el mismo `id_tenant` que su reporte (una versión global no puede colgar de un reporte de tenant ni al revés).
- Al insertar, una versión nace `borrador` o `publicada` (la semilla global nace publicada); `fecha_publicacion` va si y solo si no es borrador.
- No cambian nunca `id_reporte`, `id_tenant` ni `numero_version`. De una versión publicada o archivada solo cambia el estado de `publicada` a `archivada`. Solo un borrador se borra.
- `id_version_activa` apunta a una versión publicada del mismo reporte, y esa versión no se puede archivar mientras sea la activa.

### Semilla

El script siembra el reporte global `psi_constancia_licencia` con su versión 1 **publicada y activa**, con las mismas medidas, el mismo CSS y la misma redacción que hoy tiene `Imprimir.cshtml` (215 × 275 mm, fecha a 35 mm, cuerpo a 74 mm, pruebas a 204 mm). La semilla se escribe con `ambito = 'plataforma'` en el contexto de sesión solo durante el script, y lo restituye al terminar. Sembrarla no cambia lo que se imprime: la página sigue usando su plantilla en Razor hasta que se conecte el motor.

## Implementación de la Fase 1 (código)

- **Paquete:** `Scriban` 7.6.1.
- **Modelos:** `Models/Reportes/Reportes.cs` (`Reporte`, `ReporteVersion`, `ReporteBitacora`, `ReporteEjecucion` y las constantes de estado, salida y acción) y `Data/Configuracion/ReportesConfiguracion.cs` (índices únicos filtrados, la huella como columna calculada y los disparadores declarados).
- **Servicios:** `Services/Reportes/`. `ScribanReporteRenderer` compila y genera con tope de vueltas, de recursión y de salida, sin `include` y con cultura invariable. `MotorReportesService` (`IMotorReportes`) resuelve tenant → global, guarda la plantilla compilada por `id_version` y arma la fila de ejecución. `ConstanciaPsicologiaDataSource` es la fuente `psi.constancia`: da a los datos que ya lee la pantalla la forma que espera la plantilla. La interfaz común de fuentes (`IFuenteDeReporte`) llegó en la Fase 2, etapa R2c.
- **Constancias:** `Imprimir` usa la versión activa del motor si la hay y, si no (el 047 sin aplicar, el reporte inactivo o una plantilla que falla), la hoja de siempre en Razor. Al registrar, `psi.impresiones.version_plantilla` guarda el número de la versión publicada y `dbo.rep_ejecuciones` recibe su fila en el mismo `SaveChanges`. El orden de publicación es libre: el código funciona con o sin el 047.
- **Verificadores:** `verificar_despues_f15.sql` y `verificar_despues_f17.sql` suman las tablas, claves y predicados del 047 (`con047`) para que la comprobación diaria no dé FALLA cuando se aplique.

## Consecuencias

- **A favor:** un ajuste de medidas o de redacción deja de exigir una publicación; cada impresión queda atada a la versión exacta; un tenant puede tener su propia versión sin tocar la de los demás; el mismo motor sirve para facturas y contabilidad.
- **En contra:** una plantilla mal escrita rompe la impresión en tiempo de ejecución en vez de en compilación (se mitiga con la vista previa antes de publicar y validando que la plantilla compile al guardar el borrador); lo que las empresas editan desde la Fase 2 es el JSON del diseñador, que el servidor valida; el HTML de Scriban solo entra por script.
- **Límite conocido:** `TRUNCATE TABLE` no dispara los disparadores; solo quien puede modificar el esquema puede hacerlo (igual que en la auditoría, ADR-016).
