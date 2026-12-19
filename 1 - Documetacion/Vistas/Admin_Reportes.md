# Administración - Reportes y formatos

## Proposito
Ver, diseñar, publicar y revertir los formatos con los que se imprime, sin compilar ni publicar la aplicación ([ADR-031](../Arquitectura/ADR-031-reportes-versionados-en-bd.md), Fase 2). Son las mismas pantallas en dos sitios:

- **Reportes globales** (operador): los formatos que usan las empresas que no tienen uno propio.
- **Reportes y formatos** (cada empresa): sus reportes propios y sus personalizaciones de los globales.

## Ruta
| Pantalla | Plataforma | Empresa |
|----------|------------|---------|
| Lista | `/Pages/Admin/ReportesPlataforma/Index` | `/Pages/Admin/Reportes/Index` |
| Reporte nuevo | `.../Nuevo` | `.../Nuevo` |
| Detalle (versiones y bitácora) | `.../Detalle?id=` | `.../Detalle?id=` |
| Diseñador | `.../Disenar?id=` | `.../Disenar?id=` |
| Ver una versión | `.../Version?id=&v=` | `.../Version?id=&v=` |
| Comparar | `.../Comparar?id=&antes=&despues=` | `.../Comparar?id=&antes=&despues=` |

Lo común está en `Pages/Admin/ReportesComun`: una clase base por pantalla y sus vistas parciales.

## Permisos
| Acción | Plataforma | Empresa |
|--------|------------|---------|
| Ver lista, detalle, versiones y comparación | `plataforma.reportes.ver` | `administracion.reportes.ver` |
| Alta, borrador, diseñar, descartar | `plataforma.reportes.editar` | `administracion.reportes.editar` |
| Publicar, revertir, archivar, activar o desactivar | `plataforma.reportes.publicar` | `administracion.reportes.publicar` |

En la empresa, `editar` y `publicar` los tiene **solo su administrador** (`CatalogoDePermisos.SoloDelAdministrador`): un rol no los concede aunque estén marcados.

## Funcionalidad
- **Lista:** los reportes propios, con la versión en uso, su motor, cuándo se publicó y si hay un borrador; aparte, los de la otra parte (la empresa ve los globales y si usa su personalización).
- **Reporte nuevo:** se elige la fuente de datos, un nombre y una descripción. El código sale del nombre; los de una empresa empiezan con `emp_`. Lleva al diseñador.
- **Detalle:** versión en uso, borrador, historial y bitácora. Desde aquí se abre el borrador (en un global visto por una empresa, crea su personalización), se publica con la nota «Qué cambió», se vuelve a otra versión, se archiva o se activa y desactiva el reporte.
- **Diseñador:** pdfme en milímetros, con los campos de la fuente al lado. Guardar, validar, vista previa en PDF, hoja de prueba y descargar o cargar la plantilla como archivo.
- **Ver una versión:** con los datos inventados de la fuente; con o sin guía.
- **Comparar:** qué elementos se agregaron, quitaron o movieron. Una personalización también se compara con el global en uso.

## Flujo tecnico
### GET
- Lista: `IGestionDeReportes.ListarAsync`, filtrando por los módulos disponibles.
- Detalle, diseñador, versión y comparación: `ObtenerAsync` y `ObtenerVersionAsync`; si el reporte no existe para quien mira o su módulo no está disponible, `404`.
- Diseñador `?handler=Sigo`: la página lo llama cada 5 minutos para que la sesión no venza.

### POST
- Todo pasa por `IGestionDeReportes`. Cada acción y su fila en `dbo.rep_reporte_bitacora` van en la misma transacción.
- Guardar y validar responden JSON (`ok`, `errores`, `huella`, `hora`).

## Dependencias
- Servicios: `IGestionDeReportes`, `RegistroDeFuentes`, `ValidadorDePlantillaPdfme`, `ComparadorDePlantillas`, `ScribanReporteRenderer` (solo para mostrar versiones antiguas).
- Modelos: `Reporte`, `ReporteVersion`, `ReporteBitacora`.
- JavaScript: `wwwroot/js/reportes-disenador.js`, `wwwroot/js/reportes-pdf.js` y la copia de pdfme en `wwwroot/lib/pdfme`.

## Reglas de negocio
- Una versión publicada no se cambia ni se borra; volver atrás es mover cuál está en uso.
- Las versiones de la empresa tapan a la global del mismo código; las demás empresas no las ven.
- Al guardar y al publicar, el servidor rechaza campos que la fuente no entrega, tipos no permitidos, elementos fuera de la hoja e imágenes que no sean PNG o JPG incrustadas de hasta 500 KB.
- Quien guarda, descarta, publica o revierte manda lo que vio: si cambió entretanto, no se pisa.
- Publicar, revertir, activar, desactivar y el alta dejan además evento de auditoría (`reporte.publicado`, `reporte.revertido`, `reporte.estado`, `reporte.creado`).
- Los borradores del diseñador son JSON: las empresas no escriben HTML. Una versión antigua de Scriban se puede ver, pero el diseñador no la abre.

## Manejo de errores
- Validaciones: la lista de motivos, en la misma pantalla.
- Reporte o versión que no existe para quien mira: `404`.
- El operador en la zona de empresa sin suscriptor de soporte elegido: va a `/Admin/Soporte`.
- Sesión vencida en el diseñador: se entra en otra pestaña y se vuelve a guardar.

## Notas
- El JavaScript del diseñador no tiene pruebas automáticas.
