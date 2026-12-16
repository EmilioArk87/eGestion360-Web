# Catálogos - Impuestos

## Proposito
Los impuestos de la empresa de la sesión: son los que se pueden elegir en cada línea de una factura. Requiere el script 059 (permisos).

## Ruta
- Listado: `/Pages/Catalogos/Impuestos/Index`
- Nuevo y editar: `/Pages/Catalogos/Impuestos/Impuesto` (sin `id` es nuevo; con `?id=` edita)

## Funcionalidad
- **Listado:** busca por código o nombre; muestra cómo trata la factura cada impuesto, su tasa y su estado. Marca los que ya están «En facturas» y los que «No se admiten en la factura». Avisa si no hay ningún impuesto activo que la factura admita.
- **Cargar valores sugeridos:** agrega ISV 15, ISV 18, Exento y Alícuota cero. No repite un código que la empresa ya usó ni un tratamiento que ya tenga activo; pulsarlo de nuevo no cambia nada.
- **Nuevo / Editar:** código, nombre, tratamiento en la factura y activo. La persona elige el tratamiento; la tasa y la marca de alícuota cero salen de él.
- **No hay eliminar:** un impuesto que no se quiere usar se desactiva y deja de aparecer al facturar.

## Flujo tecnico
### GET
- El filtro de permisos exige sesión y `catalogos.impuestos.ver` (listado) o `catalogos.impuestos.editar` (nuevo y editar). La empresa sale siempre de la sesión.

### POST
- Guardar: `IServicioDeImpuestos.GuardarAsync`. La entidad no se enlaza: el formulario solo manda código, nombre, tratamiento y activo.
- Valores sugeridos: `OnPostSugeridosAsync`, con `catalogos.impuestos.editar`.

## Dependencias
- Servicios inyectados: `IServicioDeImpuestos` (`Services/Catalogos/ServicioDeImpuestos.cs`).
- DbContext: `ApplicationDbContext` con `AuditoriaCambiosInterceptor`: cada alta y cambio queda en `bitacora_cambios` (entidad `impuestos`, sin persona).
- Modelos/DTOs: `Impuesto`, `TratamientoDeImpuesto`, `ImpuestoDelCatalogo`, `DatosDeImpuesto`.
- Tablas BD: `impuestos`, `factura_detalle` (solo lectura), `bitacora_cambios`.

## Reglas de negocio
- Tratamientos: «Gravado con ISV 15 %», «Gravado con ISV 18 %», «Exento» y «Alícuota cero». No hay retenciones ni otros tipos.
- Código en mayúsculas, hasta 20 caracteres y único por empresa (cuenta también los eliminados). Nombre hasta 100.
- Un impuesto que ya está en facturas no cambia de tasa; sí de código, nombre y estado.
- Un impuesto guardado que la factura no admite (otra tasa, retención u otro tipo) no puede quedar activo: se le elige un tratamiento o se desactiva.
- `vigente_desde` se llena con la fecha del alta; hoy nadie la usa.

## Manejo de errores
- Validaciones de formulario: en el navegador solo lo obligatorio; el servidor es la autoridad y muestra los errores arriba del formulario.
- Excepciones controladas: cambio simultáneo del mismo impuesto y código repetido por el índice único.
- Sin empresa en la sesión: el listado lo avisa y no muestra datos. Sin permiso: respuesta 403. Impuesto de otra empresa: de vuelta al listado.

## Notas
- Cada línea de factura exige un impuesto: para lo que no paga ISV se elige el exento. La emisión rechaza en el servidor una línea sin impuesto o con uno desactivado, de otra empresa, de retención o de una tasa no admitida.
- Una empresa sin ningún impuesto activo que la factura admita no puede facturar: «Nueva factura» lo avisa y bloquea el botón de emitir.
- El detalle de una factura lee el nombre del impuesto del catálogo: cambiar el nombre cambia también la etiqueta que muestran las facturas anteriores. La tasa y los montos no cambian.
