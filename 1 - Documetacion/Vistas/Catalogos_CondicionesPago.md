# Catálogos - Condiciones de pago

## Proposito
Las condiciones de pago de la empresa de la sesión: el plazo de una venta a crédito y la condición habitual de un cliente. Requiere el script 059 (permisos).

## Ruta
- Listado: `/Pages/Catalogos/CondicionesPago/Index`
- Nueva y editar: `/Pages/Catalogos/CondicionesPago/Condicion` (sin `id` es nueva; con `?id=` edita)

## Funcionalidad
- **Listado:** busca por código o nombre; muestra tipo, días y estado. Marca las que ya están «En facturas» y avisa si no hay ninguna activa.
- **Cargar valores sugeridos:** agrega Contado, Crédito 15 días y Crédito 30 días. No repite un código que la empresa ya usó ni un plazo que ya tenga activo; pulsarlo de nuevo no cambia nada.
- **Nueva / Editar:** código, nombre, tipo, días de crédito y activa. Al elegir Contado, los días quedan en cero y bloqueados.
- **No hay eliminar:** una condición que no se quiere usar se desactiva y deja de aparecer al facturar.

## Flujo tecnico
### GET
- El filtro de permisos exige sesión y `catalogos.condiciones_pago.ver` (listado) o `catalogos.condiciones_pago.editar` (nueva y editar). La empresa sale siempre de la sesión.

### POST
- Guardar: `IServicioDeCondicionesDePago.GuardarAsync`. La entidad no se enlaza: el formulario solo manda código, nombre, tipo, días y activa.
- Valores sugeridos: `OnPostSugeridosAsync`, con `catalogos.condiciones_pago.editar`.

## Dependencias
- Servicios inyectados: `IServicioDeCondicionesDePago` (`Services/Catalogos/ServicioDeCondicionesDePago.cs`); reglas comunes en `Services/Catalogos/ReglasDeCatalogo.cs`.
- DbContext: `ApplicationDbContext` con `AuditoriaCambiosInterceptor`: cada alta y cambio queda en `bitacora_cambios` (entidad `condiciones_pago`, sin persona).
- Modelos/DTOs: `CondicionPago`, `TipoDeCondicion`, `CondicionDePagoDelCatalogo`, `DatosDeCondicionDePago`.
- Tablas BD: `condiciones_pago`, `facturas` (solo lectura), `bitacora_cambios`.

## Reglas de negocio
- Tipos: Contado (cero días) y Crédito a días (de 1 a 3650). No hay cuotas.
- Código en mayúsculas, hasta 20 caracteres y único por empresa (cuenta también las eliminadas). Nombre hasta 80.
- Una condición que ya está en facturas no cambia de tipo ni de días; sí de código, nombre y estado.
- El vencimiento se guarda en la factura al emitirla (fecha de emisión más los días): cambiar el catálogo no mueve vencimientos anteriores.
- Una condición guardada con un tipo que la pantalla no ofrece puede conservarlo; para cambiarle los días hay que elegir el tipo.

## Manejo de errores
- Validaciones de formulario: en el navegador lo obligatorio y los días de un crédito; el servidor es la autoridad y muestra los errores arriba del formulario.
- Excepciones controladas: cambio simultáneo y código repetido por el índice único.
- Sin empresa en la sesión: el listado lo avisa y no muestra datos. Sin permiso: respuesta 403. Condición de otra empresa: de vuelta al listado.

## Notas
- La emisión todavía no comprueba que la condición esté activa ni que sea de crédito: una venta a crédito admite hoy una condición de contado y vence el mismo día (entrega E4 del plan de catálogos).
- El detalle de una factura lee el nombre de la condición del catálogo: cambiar el nombre cambia también la etiqueta de las facturas anteriores.
