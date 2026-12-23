# ADR-029 · Anexo: permiso que pide cada pantalla (F1.6b)

Complementa el [ADR-029](ADR-029-permisos-por-accion.md). Lista, pantalla por pantalla, el permiso del catálogo (`saas.permisos`) que declara
`[RequierePermiso("…")]` en su clase y los handlers que piden otro. La prueba `eGestion360Web.Tests/Arquitectura/PermisosDePaginasTests.cs`
vigila el código: si una pantalla nueva no declara su permiso, o declara uno que no está en el catálogo, falla. Esa prueba no revisa esta tabla,
así que se rehace desde el código cuando se agregan o cambian pantallas. Para cambiar un permiso se cambia el atributo de la clase o del handler.

**Actualizado el 2026-12-23** con el recorrido por rol (F1.10b): la lista de usuarios de la empresa, el aviso general de «hace falta una empresa» y las
pantallas de Catálogos y Facturación que faltaban. Antes, el 2026-12-18 con la impresión de reportes (ADR-031, etapa R2e) y el 2026-12-13 con sus pantallas (R2d); lo anterior, el 2026-11-29 desde el código de la etapa F1.9d. El 2026-11-28 se retiró `/DebugUsers` (mostraba los hashes de las
contraseñas) y el 2026-11-29 `/ResetCodesHistory` (mostraba completos los códigos para restablecer la clave).

**138 pantallas piden un permiso y 28 no declaran uno fijo** (públicas, de la propia cuenta, centros de navegación, el aviso de que hace falta una empresa
y la impresión de reportes, cuyo permiso depende del reporte pedido). En total, 166 pantallas.

La lista que sí se comprueba es `eGestion360Web.Tests/Arquitectura/MatrizDePantallas.cs`: cada pantalla con su permiso, sus envíos y el contexto que
necesita. `MatrizPorRolTests` la compara con el código y la recorre con cada clase de persona por los filtros de verdad; una pantalla nueva, o una que
cambia de permiso, falla hasta que se revisa allí.

`administracion.auditoria.ver` no se puede dar a un rol: la tiene el administrador de la empresa ([ADR-030](ADR-030-auditoria-de-seguridad.md)).
Lo mismo `administracion.reportes.editar` y `administracion.reportes.publicar` ([ADR-031](ADR-031-reportes-versionados-en-bd.md), RP14).

## Raíz

| Pantalla | Permiso de la pantalla | Handlers que piden otro permiso |
|---|---|---|
| `/UserManagement` | `plataforma.usuarios.ver` | `OnPostAsync` → `plataforma.usuarios.restablecer_clave` |
| `/ValidarEmails` | `plataforma.diagnostico.ver` |  |

## Admin

| Pantalla | Permiso de la pantalla | Handlers que piden otro permiso |
|---|---|---|
| `/Admin/Auditoria/Imprimir` | `administracion.auditoria.ver` |  |
| `/Admin/Auditoria/Index` | `administracion.auditoria.ver` |  |
| `/Admin/AuditoriaPlataforma/Imprimir` | `plataforma.auditoria.ver` |  |
| `/Admin/AuditoriaPlataforma/Index` | `plataforma.auditoria.ver` |  |
| `/Admin/EmailConfig` | `plataforma.correo.ver` | `OnPostAsync` → `plataforma.correo.editar`<br>`OnPostTestAsync` → `plataforma.correo.editar`<br>`OnPostSetDefaultAsync` → `plataforma.correo.editar`<br>`OnPostToggleActiveAsync` → `plataforma.correo.editar`<br>`OnPostDeleteAsync` → `plataforma.correo.editar` |
| `/Admin/EmpresaModulos/Index` | `plataforma.modulos.ver` | `OnPostAsync` → `plataforma.modulos.editar` |
| `/Admin/EmpresaRoles/Index` | `administracion.roles.ver` | `OnPostCrearAsync` → `administracion.roles.crear`<br>`OnPostToggleAsync` → `administracion.roles.editar` |
| `/Admin/EmpresaRoles/Permisos` | `administracion.roles.ver` | `OnPostAsync` → `administracion.roles.editar` |
| `/Admin/Invitaciones/Create` | `administracion.invitaciones.crear` |  |
| `/Admin/Invitaciones/Index` | `administracion.invitaciones.ver` | `OnPostReenviarAsync` → `administracion.invitaciones.crear`<br>`OnPostAnularAsync` → `administracion.invitaciones.anular` |
| `/Admin/Modulos/Index` | `plataforma.modulos.ver` | `OnPostAsync` → `plataforma.modulos.editar` |
| `/Admin/Outbox/Details` | `plataforma.outbox.ver` | `OnPostRetryAsync` → `plataforma.outbox.gestionar`<br>`OnPostMarkProcessedAsync` → `plataforma.outbox.gestionar` |
| `/Admin/Outbox/Index` | `plataforma.outbox.ver` | `OnPostResetDeadAsync` → `plataforma.outbox.gestionar` |
| `/Admin/Personas/Edit` | `plataforma.personas.editar` |  |
| `/Admin/Personas/Historial` | `plataforma.personas.ver` |  |
| `/Admin/Personas/Index` | `plataforma.personas.ver` |  |
| `/Admin/Reportes/Comparar` | `administracion.reportes.ver` |  |
| `/Admin/Reportes/Detalle` | `administracion.reportes.ver` | `OnPostBorradorAsync` y `OnPostDescartarAsync` → `administracion.reportes.editar`<br>`OnPostPublicarAsync`, `OnPostRevertirAsync`, `OnPostArchivarAsync` y `OnPostEstadoAsync` → `administracion.reportes.publicar` |
| `/Admin/Reportes/Disenar` | `administracion.reportes.editar` |  |
| `/Admin/Reportes/Index` | `administracion.reportes.ver` |  |
| `/Admin/Reportes/Nuevo` | `administracion.reportes.editar` |  |
| `/Admin/Reportes/Version` | `administracion.reportes.ver` |  |
| `/Admin/ReportesPlataforma/Comparar` | `plataforma.reportes.ver` |  |
| `/Admin/ReportesPlataforma/Detalle` | `plataforma.reportes.ver` | `OnPostBorradorAsync` y `OnPostDescartarAsync` → `plataforma.reportes.editar`<br>`OnPostPublicarAsync`, `OnPostRevertirAsync`, `OnPostArchivarAsync` y `OnPostEstadoAsync` → `plataforma.reportes.publicar` |
| `/Admin/ReportesPlataforma/Disenar` | `plataforma.reportes.editar` |  |
| `/Admin/ReportesPlataforma/Index` | `plataforma.reportes.ver` |  |
| `/Admin/ReportesPlataforma/Nuevo` | `plataforma.reportes.editar` |  |
| `/Admin/ReportesPlataforma/Version` | `plataforma.reportes.ver` |  |
| `/Admin/ResetPassword` | `plataforma.usuarios.restablecer_clave` |  |
| `/Admin/RolesPermisos/Index` | `administracion.roles.ver` | `OnPostCrearAsync` → `administracion.roles.crear`<br>`OnPostEditarAsync` → `administracion.roles.editar`<br>`OnPostToggleAsync` → `administracion.roles.editar` |
| `/Admin/Soporte/Index` | `plataforma.soporte.ver` | `OnPostEntrarAsync` → `plataforma.soporte.entrar`<br>`OnPostEntrarEnEmpresaAsync` → `plataforma.soporte.entrar` |
| `/Admin/Suscriptores/Accesos` | `plataforma.accesos.ver` | `OnPostSuspenderAsync` → `plataforma.accesos.editar`<br>`OnPostReactivarAsync` → `plataforma.accesos.editar` |
| `/Admin/Suscriptores/DarAcceso` | `plataforma.accesos.editar` | `OnPostBuscarAsync` → `plataforma.accesos.editar`<br>`OnPostDarAsync` → `plataforma.accesos.editar` |
| `/Admin/Suscriptores/Detalle` | `plataforma.suscriptores.ver` | `OnPostEstadoAsync` → `plataforma.suscriptores.estado`<br>`OnPostPlanAsync` → `plataforma.suscriptores.plan` |
| `/Admin/Suscriptores/Index` | `plataforma.suscriptores.ver` |  |
| `/Admin/Suscriptores/Nuevo` | `plataforma.suscriptores.crear` | `OnPostRevisarAsync` → `plataforma.suscriptores.crear`<br>`OnPostCrearAsync` → `plataforma.suscriptores.crear` |
| `/Admin/Usuarios/Create` | `administracion.usuarios.crear` |  |
| `/Admin/Usuarios/Edit` | `administracion.usuarios.editar` |  |
| `/Admin/Usuarios/Index` | `administracion.usuarios.ver` |  |

## Catálogos

| Pantalla | Permiso de la pantalla | Handlers que piden otro permiso |
|---|---|---|
| `/Catalogos/Clientes/Create` | `catalogos.clientes.crear` |  |
| `/Catalogos/Clientes/Delete` | `catalogos.clientes.eliminar` |  |
| `/Catalogos/Clientes/Edit` | `catalogos.clientes.editar` |  |
| `/Catalogos/Clientes/Index` | `catalogos.clientes.ver` |  |
| `/Catalogos/CondicionesPago/Condicion` | `catalogos.condiciones_pago.editar` |  |
| `/Catalogos/CondicionesPago/Index` | `catalogos.condiciones_pago.ver` | `OnPostSugeridosAsync` → `catalogos.condiciones_pago.editar` |
| `/Catalogos/FormasPago/FormaPago` | `catalogos.formas_pago.editar` |  |
| `/Catalogos/FormasPago/Index` | `catalogos.formas_pago.ver` | `OnPostSugeridosAsync` → `catalogos.formas_pago.editar` |
| `/Catalogos/Impuestos/Impuesto` | `catalogos.impuestos.editar` |  |
| `/Catalogos/Impuestos/Index` | `catalogos.impuestos.ver` | `OnPostSugeridosAsync` → `catalogos.impuestos.editar` |
| `/Catalogos/Productos/Create` | `catalogos.productos.crear` |  |
| `/Catalogos/Productos/Delete` | `catalogos.productos.eliminar` |  |
| `/Catalogos/Productos/Edit` | `catalogos.productos.editar` |  |
| `/Catalogos/Productos/Index` | `catalogos.productos.ver` |  |
| `/Catalogos/TiposCambio/Bitacora` | `catalogos.tasas_cambio.ver` |  |
| `/Catalogos/TiposCambio/Configuracion` | `catalogos.tasas_cambio.configurar` |  |
| `/Catalogos/TiposCambio/Historico` | `catalogos.tasas_cambio.ver` |  |
| `/Catalogos/TiposCambio/Index` | `catalogos.tasas_cambio.ver` | `OnPostRegistrarAsync` → `catalogos.tasas_cambio.crear`<br>`OnPostAprobarAsync` → `catalogos.tasas_cambio.aprobar`<br>`OnPostRechazarAsync` → `catalogos.tasas_cambio.aprobar`<br>`OnPostEjecutar` → `catalogos.tasas_cambio.configurar` |
| `/Catalogos/TiposCambio/Tendencias` | `catalogos.tasas_cambio.ver` |  |

## Empresas

| Pantalla | Permiso de la pantalla | Handlers que piden otro permiso |
|---|---|---|
| `/Empresas/Create` | `plataforma.empresas.crear` |  |
| `/Empresas/Delete` | `plataforma.empresas.eliminar` |  |
| `/Empresas/Details` | `plataforma.empresas.ver` |  |
| `/Empresas/Edit` | `plataforma.empresas.editar` |  |
| `/Empresas/Index` | `plataforma.empresas.ver` |  |

## Facturación

| Pantalla | Permiso de la pantalla | Handlers que piden otro permiso |
|---|---|---|
| `/Facturacion/Anular` | `facturacion.factura.anular` |  |
| `/Facturacion/Create` | `facturacion.factura.crear` |  |
| `/Facturacion/CxC/Index` | `facturacion.cxc.ver` |  |
| `/Facturacion/Details` | `facturacion.factura.ver` |  |
| `/Facturacion/Fiscal/AnularFormulario` | `facturacion.factura.anular` |  |
| `/Facturacion/Fiscal/Cai` | `facturacion.fiscal.editar` |  |
| `/Facturacion/Fiscal/Emisor` | `facturacion.fiscal.editar` |  |
| `/Facturacion/Fiscal/Establecimiento` | `facturacion.fiscal.editar` |  |
| `/Facturacion/Fiscal/Index` | `facturacion.fiscal.ver` | `OnPostCancelarAsync` → `facturacion.fiscal.editar` |
| `/Facturacion/Fiscal/Punto` | `facturacion.fiscal.editar` |  |
| `/Facturacion/Index` | `facturacion.factura.ver` |  |
| `/Facturacion/Notas/Aplicar` | `facturacion.pago.aplicar` |  |
| `/Facturacion/Notas/Create` | `facturacion.nota.crear` |  |
| `/Facturacion/Notas/Details` | `facturacion.nota.ver` |  |
| `/Facturacion/Notas/Index` | `facturacion.nota.ver` |  |
| `/Facturacion/Pagos/Aplicar` | `facturacion.pago.aplicar` |  |
| `/Facturacion/Pagos/Create` | `facturacion.pago.crear` |  |
| `/Facturacion/Pagos/Details` | `facturacion.pago.ver` | `OnPostAnularAsync` → `facturacion.pago.anular` |
| `/Facturacion/Pagos/Index` | `facturacion.pago.ver` |  |

## Flota

| Pantalla | Permiso de la pantalla | Handlers que piden otro permiso |
|---|---|---|
| `/Flota/Catalogos/Cargos/Create` | `flota.catalogos.crear` |  |
| `/Flota/Catalogos/Cargos/Edit` | `flota.catalogos.editar` |  |
| `/Flota/Catalogos/Cargos/Index` | `flota.catalogos.ver` |  |
| `/Flota/Catalogos/CategoriasRepuesto/Create` | `flota.catalogos.crear` |  |
| `/Flota/Catalogos/CategoriasRepuesto/Edit` | `flota.catalogos.editar` |  |
| `/Flota/Catalogos/CategoriasRepuesto/Index` | `flota.catalogos.ver` |  |
| `/Flota/Catalogos/Personas/Create` | `flota.personas.crear` |  |
| `/Flota/Catalogos/Personas/Edit` | `flota.personas.editar` |  |
| `/Flota/Catalogos/Personas/Historial` | `flota.personas.ver` |  |
| `/Flota/Catalogos/Personas/Index` | `flota.personas.ver` | `OnPostToggleAsync` → `flota.personas.editar` |
| `/Flota/Catalogos/Rutas/Create` | `flota.catalogos.crear` |  |
| `/Flota/Catalogos/Rutas/Edit` | `flota.catalogos.editar` |  |
| `/Flota/Catalogos/Rutas/Index` | `flota.catalogos.ver` |  |
| `/Flota/Catalogos/Talleres/Create` | `flota.catalogos.crear` |  |
| `/Flota/Catalogos/Talleres/Edit` | `flota.catalogos.editar` |  |
| `/Flota/Catalogos/Talleres/Index` | `flota.catalogos.ver` |  |
| `/Flota/Catalogos/TiposVehiculo/Create` | `flota.catalogos.crear` |  |
| `/Flota/Catalogos/TiposVehiculo/Edit` | `flota.catalogos.editar` |  |
| `/Flota/Catalogos/TiposVehiculo/Index` | `flota.catalogos.ver` |  |
| `/Flota/Catalogos/Vehiculos/Create` | `flota.vehiculos.crear` |  |
| `/Flota/Catalogos/Vehiculos/Delete` | `flota.vehiculos.eliminar` |  |
| `/Flota/Catalogos/Vehiculos/Edit` | `flota.vehiculos.editar` |  |
| `/Flota/Catalogos/Vehiculos/Index` | `flota.vehiculos.ver` |  |
| `/Flota/Gastos/Mantenimiento/Create` | `flota.mantenimiento.crear` |  |
| `/Flota/Gastos/Mantenimiento/Index` | `flota.mantenimiento.ver` |  |
| `/Flota/Gastos/Repuestos/Create` | `flota.repuestos.crear` |  |
| `/Flota/Gastos/Repuestos/Index` | `flota.repuestos.ver` |  |
| `/Flota/Gastos/Seguros/Create` | `flota.seguros.crear` |  |
| `/Flota/Gastos/Seguros/Index` | `flota.seguros.ver` |  |
| `/Flota/KPI/Dashboard` | `flota.kpi.ver` |  |
| `/Flota/KPI/Graficos` | `flota.kpi.ver` |  |
| `/Flota/Operacion/CargasCombustible/Create` | `flota.combustible.crear` |  |
| `/Flota/Operacion/CargasCombustible/Index` | `flota.combustible.ver` |  |
| `/Flota/Operacion/ControlSalidas/Historial` | `flota.salidas.ver` | `OnPostAnularAsync` → `flota.salidas.anular` |
| `/Flota/Operacion/ControlSalidas/Index` | `flota.salidas.ver` | `OnPostSalidaAsync` → `flota.salidas.crear`<br>`OnPostEntradaAsync` → `flota.salidas.editar` |
| `/Flota/Operacion/Peajes/Create` | `flota.peajes.crear` |  |
| `/Flota/Operacion/Peajes/Edit` | `flota.peajes.editar` |  |
| `/Flota/Operacion/Peajes/Index` | `flota.peajes.ver` |  |
| `/Flota/Operacion/SalariosDiarios/Create` | `flota.salarios.crear` |  |
| `/Flota/Operacion/SalariosDiarios/Index` | `flota.salarios.ver` |  |

## Psicología

| Pantalla | Permiso de la pantalla | Handlers que piden otro permiso |
|---|---|---|
| `/Psicologia/Atenciones/Detalle` | `psicologia.atenciones.ver` | `OnPostGuardarAsync` → `psicologia.atenciones.registrar`<br>`OnPostCerrarAsync` → `psicologia.atenciones.cerrar`<br>`OnPostAnularAsync` → `psicologia.atenciones.anular` |
| `/Psicologia/Catalogos/Pruebas` | `psicologia.catalogos.ver` | `OnPostGuardarAsync` → `psicologia.catalogos.editar`<br>`OnPostEstadoAsync` → `psicologia.catalogos.editar` |
| `/Psicologia/Catalogos/TiposConstancia` | `psicologia.catalogos.ver` | `OnPostGuardarAsync` → `psicologia.catalogos.editar`<br>`OnPostEstadoAsync` → `psicologia.catalogos.editar` |
| `/Psicologia/Constancias/Emitir` | `psicologia.constancias.emitir` |  |
| `/Psicologia/Constancias/Imprimir` | `psicologia.documentos.imprimir` |  |
| `/Psicologia/Constancias/Index` | `psicologia.constancias.ver` |  |
| `/Psicologia/Importar/Revisar` | `psicologia.pacientes.importar` |  |
| `/Psicologia/Importar/Subir` | `psicologia.pacientes.importar` |  |
| `/Psicologia/Jornadas/Index` | `psicologia.jornadas.ver` | `OnPostCrearAsync` → `psicologia.jornadas.crear`<br>`OnPostResponsableAsync` → `psicologia.jornadas.editar` |
| `/Psicologia/Pacientes/Create` | `psicologia.pacientes.crear` |  |
| `/Psicologia/Pacientes/Detalle` | `psicologia.pacientes.ver` | `OnPostAnularConstanciaAsync` → `psicologia.constancias.anular`<br>`OnPostCorregirFechaConstanciaAsync` → `psicologia.constancias.anular` |
| `/Psicologia/Pacientes/Editar` | `psicologia.pacientes.editar` |  |
| `/Psicologia/Pacientes/Index` | `psicologia.pacientes.ver` |  |
| `/Psicologia/Profesionales/Index` | `psicologia.profesionales.ver` | `OnPostGuardarAsync` → `psicologia.profesionales.editar`<br>`OnPostEstadoAsync` → `psicologia.profesionales.editar` |

## Pantallas que no piden permiso

| Pantalla | Motivo |
|---|---|
| `/About` | Información pública del producto |
| `/AceptarInvitacion` | Se entra con el enlace de la invitación, antes de tener sesión |
| `/ChangePassword` | Cada persona cambia su propia clave |
| `/Contact` | Información pública de contacto |
| `/Error` | Página de error |
| `/ForgotPassword` | Recuperar la clave, antes de tener sesión |
| `/Index` | Portada pública |
| `/Login` | Inicio de sesión |
| `/Logout` | Cerrar la propia sesión |
| `/MainMenu` | Centro de navegación: cada opción pide su propio permiso |
| `/Mfa` | Segundo factor del inicio de sesión |
| `/MfaAlta` | Alta del segundo factor de la propia cuenta |
| `/Products` | Información pública (hoy oculta: sin ruta) |
| `/Register` | Aviso de que no hay registro público, antes de tener sesión |
| `/ResetPassword` | Restablecer la clave con un código, antes de tener sesión |
| `/SeleccionarContexto` | Elegir con qué empresa se trabaja |
| `/SinAcceso` | Explica por qué no se puede entrar |
| `/SinEmpresa` | Explica por qué los módulos no abren sin empresa |
| `/Catalogos/Index` | Centro de navegación del módulo: cada opción pide su propio permiso |
| `/Flota/Catalogos/Index` | Centro de navegación del módulo: cada opción pide su propio permiso |
| `/Flota/Gastos/Index` | Centro de navegación del módulo: cada opción pide su propio permiso |
| `/Flota/Index` | Centro de navegación del módulo: cada opción pide su propio permiso |
| `/Flota/MantenimientoDatos/Index` | Centro de navegación del módulo: cada opción pide su propio permiso |
| `/Flota/Operacion/Index` | Centro de navegación del módulo: cada opción pide su propio permiso |
| `/Preferencias/EstiloMenu` | Preferencias de la propia cuenta |
| `/Psicologia/Catalogos/Index` | Centro de navegación del módulo: cada opción pide su propio permiso |
| `/Psicologia/Index` | Centro de navegación del módulo: cada opción pide su propio permiso |
| `/Reportes/Imprimir` | El permiso no es fijo: es el de la fuente del reporte pedido (`IFuenteDeReporte.PermisoDeImpresion`; para las constancias, `psicologia.documentos.imprimir`) |

`/Reportes/Imprimir` sí se protege: implementa `IPaginaConPermisoSegunLoPedido` y `PermisosPageFilter` le pregunta, antes del handler, qué permiso
pide lo pedido. Lo exige igual que uno declarado (mismo 403, mismo rastro de auditoría, mismos modos), y sin sesión ni siquiera pregunta. Es la única
pantalla así, y una prueba de arquitectura lo vigila.

Un centro de navegación no pide permiso porque solo ofrece enlaces: cada pantalla a la que lleva pide el suyo. `/Products` está hoy oculta (no tiene ruta) y queda marcada para que, si se vuelve a mostrar, ya tenga decidido su permiso.

## Huecos del catálogo que esta lista deja a la vista

- **Eliminar un peaje** (`OnPostDeleteAsync` de `/Flota/Operacion/Peajes/Edit`) no tiene permiso propio en el catálogo: cuelga de `flota.peajes.editar`. Si se quiere separar, hace falta un permiso nuevo y un script.
- **Configurar las tasas de cambio** (`catalogos.tasas_cambio.configurar`) se puede marcar en un rol de empresa, pero la pantalla solo deja guardar al personal de la plataforma: para una empresa ese permiso solo abre la consulta. Cambiar su ámbito pide un script.
- Desde F1.10b no queda ningún permiso del catálogo sin pantalla: `administracion.usuarios.ver` lo pide `/Admin/Usuarios/Index`. El directorio con todas las cuentas sigue siendo `/UserManagement`, de la plataforma.
- **Reportes y formatos (script 060, ADR-031 Fase 2):** desde la etapa R2d sus 6 permisos los pide alguna pantalla. El 060 está aplicado en producción desde el 2026-12-15; en otra base hay que aplicarlo antes del código, porque sin él ninguna de esas pantallas abre.
