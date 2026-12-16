# Catálogos - Formas de pago

## Proposito
Las formas de pago de la empresa de la sesión: se eligen al facturar al contado y al registrar un cobro. Requiere el script 059 (permisos).

## Ruta
- Listado: `/Pages/Catalogos/FormasPago/Index`
- Nueva y editar: `/Pages/Catalogos/FormasPago/FormaPago` (sin `id` es nueva; con `?id=` edita)

## Funcionalidad
- **Listado:** busca por código o nombre; muestra tipo y estado. Avisa si no hay ninguna forma activa.
- **Cargar valores sugeridos:** agrega Efectivo, Transferencia, Tarjeta, Cheque y Depósito. No repite un código que la empresa ya usó ni un tipo que ya tenga activo; pulsarlo de nuevo no cambia nada.
- **Nueva / Editar:** código, nombre, tipo y activa.
- **No hay eliminar:** una forma que no se quiere usar se desactiva y deja de aparecer al facturar y al cobrar.

## Flujo tecnico
### GET
- El filtro de permisos exige sesión y `catalogos.formas_pago.ver` (listado) o `catalogos.formas_pago.editar` (nueva y editar). La empresa sale siempre de la sesión.

### POST
- Guardar: `IServicioDeFormasDePago.GuardarAsync`. La entidad no se enlaza: el formulario solo manda código, nombre, tipo y activa.
- Valores sugeridos: `OnPostSugeridosAsync`, con `catalogos.formas_pago.editar`.

## Dependencias
- Servicios inyectados: `IServicioDeFormasDePago` (`Services/Catalogos/ServicioDeFormasDePago.cs`); reglas comunes en `Services/Catalogos/ReglasDeCatalogo.cs`.
- DbContext: `ApplicationDbContext` con `AuditoriaCambiosInterceptor`: cada alta y cambio queda en `bitacora_cambios` (entidad `formas_pago`, sin persona).
- Modelos/DTOs: `FormaPago`, `TipoDeFormaDePago`, `FormaDePagoDelCatalogo`, `DatosDeFormaDePago`.
- Tablas BD: `formas_pago`, `bitacora_cambios`.

## Reglas de negocio
- Tipos: Efectivo, Transferencia, Tarjeta, Cheque, Depósito y Otro.
- Las marcas `afecta_caja` (efectivo y cheque) y `afecta_banco` (transferencia, tarjeta y depósito) salen del tipo; la pantalla no las muestra.
- Código en mayúsculas, hasta 20 caracteres y único por empresa (cuenta también las eliminadas). Nombre hasta 80.
- Una forma guardada con un tipo que la pantalla no ofrece puede conservarlo si no se elige otro.

## Manejo de errores
- Validaciones de formulario: en el navegador solo lo obligatorio; el servidor es la autoridad y muestra los errores arriba del formulario.
- Excepciones controladas: cambio simultáneo y código repetido por el índice único.
- Sin empresa en la sesión: el listado lo avisa y no muestra datos. Sin permiso: respuesta 403. Forma de otra empresa: de vuelta al listado.

## Notas
- La emisión y el registro de cobros rechazan en el servidor una forma desactivada o de otra empresa, sin gastar número de factura ni de recibo.
- El detalle de una factura o de un cobro lee el nombre del catálogo: cambiar el nombre cambia también la etiqueta de los documentos anteriores.
- Hoy ningún proceso usa las marcas de caja y banco.
