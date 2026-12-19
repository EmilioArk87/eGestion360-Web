# Imprimir con un reporte publicado

## Proposito
Imprimir un registro con cualquier reporte publicado de su fuente de datos, sin una pantalla por reporte ([ADR-031](../Arquitectura/ADR-031-reportes-versionados-en-bd.md), RP18 y RP22).

## Ruta
`/Pages/Reportes/Imprimir?reporte=<código>&id=<registro>` (`&guia=true` para la hoja de prueba).

Se llega desde el menú **«Imprimir con…»** del expediente y de la hoja de la constancia. La página propia de la constancia (`/Psicologia/Constancias/Imprimir/{id}`) conserva su dirección.

## Funcionalidad
- Muestra el registro con la versión en uso del reporte.
- «Imprimir» anota la impresión y abre el cuadro del navegador.
- Hoja de prueba con las marcas de la guía, para calibrar sobre papel blanco.

## Flujo tecnico
### GET
- `IMotorReportes.ResolverAsync` (primero la de la empresa, después la global) y la fuente del reporte en `RegistroDeFuentes`.
- El permiso lo pide `PermisosPageFilter` a la página (`IPaginaConPermisoSegunLoPedido`): es el de imprimir del módulo de la fuente.
- La fuente carga el registro **de la empresa de la sesión** y dice si tiene algún impedimento.
- Con pdfme, la página entrega plantilla y datos y el navegador arma el PDF (`wwwroot/js/reportes-imprimir.js` sobre `reportes-pdf.js`). Con Scriban, la hoja sale del servidor.

### POST (Registrar)
- Comprueba otra vez el registro y que la versión siga siendo la que se miraba.
- Escribe en `dbo.rep_ejecuciones` y en el registro del módulo (`psi.impresiones`) en el mismo `SaveChanges`.

## Dependencias
- Servicios: `IMotorReportes`, `RegistroDeFuentes`, `IFuenteDeReporte`.
- Modelos: `ReporteEjecucion`, `ImpresionConstancia`.

## Reglas de negocio
- Las reglas son de la fuente de datos: permiso, empresa, impedimentos y qué se anota.
- Una constancia anulada no se imprime y sus datos no llegan al navegador.
- El reporte de un formato (`psi_constancia_licencia` y sus personalizaciones) solo imprime constancias de ese formato.
- La hoja de prueba no queda registrada.
- El visor no ofrece descargar ni abrir el PDF, para que la impresión pase por «Imprimir» y quede anotada.
- Las llaves que traiga un dato se cambian por paréntesis: entre llaves pdfme lee una expresión.
- Si el PDF de la constancia no se puede armar, su página ofrece la hoja de respaldo (`?respaldo=true`).

## Manejo de errores
- Sin sesión: `/Login`. Sin permiso: `403`.
- Reporte sin publicar, inactivo o inexistente, o registro de otra empresa: `404`.
- Si la versión cambió mientras se miraba la hoja, se muestra la nueva antes de imprimir.

## Notas
- Una fuente de datos nueva sí necesita código (`IFuenteDeReporte`); un reporte nuevo sobre una fuente existente, no.
- La fuente de Facturación no está registrada: espera a que cierre su etapa fiscal.
- El visor de PDF del navegador tiene sus propios botones de descargar e imprimir, que no pasan por el registro.
- En un celular que no muestre el PDF dentro de la página no hay otro enlace para abrirlo (sin probar).
