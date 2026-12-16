# Catálogos - Productos y servicios

## Proposito
Lo que la empresa de la sesión vende: al elegirlo en una línea de factura se copian la descripción, el precio y el impuesto. Requiere el script 059 (permisos).

## Ruta
- Listado: `/Pages/Catalogos/Productos/Index`
- Nuevo: `/Pages/Catalogos/Productos/Create`
- Editar: `/Pages/Catalogos/Productos/Edit/{id}`
- Eliminar: `/Pages/Catalogos/Productos/Delete/{id}`

## Funcionalidad
- **Listado:** busca por código o descripción; muestra tipo, precio, impuesto y estado, con los activos primero. Marca los que ya están «En facturas» y los de impuesto «No disponible», y avisa si hay productos activos con un impuesto que ya no se puede facturar o si la empresa no tiene impuestos.
- **Nuevo / Editar:** código, descripción, tipo (producto o servicio), precio en lempiras sin impuesto, impuesto por defecto y activo.
- **Eliminar:** solo lo que nunca se facturó (borrado lógico; el código no se vuelve a usar). Lo facturado se desactiva y deja de ofrecerse al facturar.

## Flujo tecnico
### GET
- El filtro de permisos exige sesión y `catalogos.productos.ver` (listado), `.crear`, `.editar` o `.eliminar` según la página. La empresa sale siempre de la sesión.

### POST
- Guardar: `IServicioDeProductos.GuardarAsync`. La entidad no se enlaza: el formulario solo manda código, descripción, tipo, precio, impuesto y activo.
- Eliminar: `IServicioDeProductos.EliminarAsync`.

## Dependencias
- Servicios inyectados: `IServicioDeProductos` (`Services/Catalogos/ServicioDeProductos.cs`); reglas comunes en `Services/Catalogos/ReglasDeCatalogo.cs`. Las páginas de alta y edición comparten `ProductoPaginaBase.cs` y `_ProductoForm.cshtml`.
- DbContext: `ApplicationDbContext` con `AuditoriaCambiosInterceptor`: cada alta, cambio y eliminación queda en `bitacora_cambios` (entidad `productos_servicios`, sin persona).
- Modelos/DTOs: `ProductoServicio`, `TipoDeProducto`, `ProductoDelCatalogo`, `DatosDeProducto`, `ImpuestoParaElegir`.
- Tablas BD: `productos_servicios`, `impuestos` (solo lectura), `factura_detalle` (solo lectura), `bitacora_cambios`.

## Reglas de negocio
- Código en mayúsculas, hasta 30 caracteres y único por empresa (cuenta también los eliminados). Descripción hasta 200.
- Precio de cero a 999,999,999.99, con dos decimales como máximo.
- Un producto activo exige un impuesto por defecto que la factura admita (activo y no retención). Uno inactivo puede conservar el que tenía.
- Un producto que ya está en facturas no se elimina ni cambia de código: el detalle de la factura lee el código del catálogo. Sí cambia de descripción, tipo, precio, impuesto y estado.
- La factura copia descripción, precio y tasa al emitirse: cambiar el catálogo no altera facturas anteriores.
- La pantalla no muestra costo, inventario ni unidad de medida.

## Manejo de errores
- Validaciones de formulario: en el navegador lo obligatorio y el precio; el servidor es la autoridad y muestra los errores arriba del formulario.
- Excepciones controladas: cambio simultáneo y código repetido por el índice único.
- Sin empresa en la sesión: el listado lo avisa y no muestra datos. Sin permiso: respuesta 403. Producto de otra empresa o eliminado: de vuelta al listado.

## Notas
- La emisión rechaza en el servidor un producto desactivado, eliminado o de otra empresa. Si el impuesto de un producto deja de estar disponible, la línea queda en «— Elegir —» y no se emite hasta elegir otro.
- El precio está en lempiras. Al facturar en otra moneda, «Nueva factura» lo divide entre el tipo de cambio (cuatro decimales), lo avisa y se puede corregir; un precio escrito a mano no se toca. Sin tipo de cambio el precio queda en cero y la factura no se emite. La conversión la hace la pantalla: el servidor guarda el precio que recibe.
- En «Nueva factura», los códigos, descripciones y nombres de impuesto del catálogo se insertan como texto, no como HTML.
