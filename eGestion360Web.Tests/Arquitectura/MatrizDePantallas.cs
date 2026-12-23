namespace eGestion360Web.Tests.Arquitectura
{
    /// <summary>Lo que exige una pantalla, según la matriz revisada.</summary>
    /// <param name="Permiso">El permiso que pide abrirla; nulo si no pide ninguno.</param>
    /// <param name="Contexto">«empresa» si necesita una empresa en la sesión, «tenant» si el operador elige antes un tenant de soporte, «-» si ninguna.</param>
    /// <param name="Envios">Los envíos con un permiso propio, por el nombre del handler sin «Async»; los demás piden el de la pantalla.</param>
    public sealed record PantallaRevisada(string Ruta, string? Permiso, string Contexto, IReadOnlyDictionary<string, string> Envios);

    /// <summary>
    /// La matriz de pantallas del recorrido por rol (F1.10b), revisada una por una y fijada aquí: la prueba no la vuelve a deducir del código,
    /// así que un permiso que cambia, una pantalla nueva o una que desaparece rompen <see cref="MatrizPorRolTests"/> hasta que alguien lo revise.
    ///
    /// Cada línea: ruta | permiso para abrirla («-» si no pide) | contexto que necesita | envíos con permiso propio.
    /// </summary>
    public static class MatrizDePantallas
    {
        private const string Tabla = """
            # (raíz)
            /About | - | -
            /AceptarInvitacion | - | -

            # Admin
            /Admin/Auditoria/Imprimir | administracion.auditoria.ver | -
            /Admin/Auditoria/Index | administracion.auditoria.ver | -
            /Admin/AuditoriaPlataforma/Imprimir | plataforma.auditoria.ver | -
            /Admin/AuditoriaPlataforma/Index | plataforma.auditoria.ver | -
            /Admin/EmailConfig | plataforma.correo.ver | - | OnPost=plataforma.correo.editar OnPostTest=plataforma.correo.editar OnPostSetDefault=plataforma.correo.editar OnPostToggleActive=plataforma.correo.editar OnPostDelete=plataforma.correo.editar
            /Admin/EmpresaModulos/Index | plataforma.modulos.ver | tenant | OnPost=plataforma.modulos.editar
            /Admin/EmpresaRoles/Index | administracion.roles.ver | tenant | OnPostCrear=administracion.roles.crear OnPostToggle=administracion.roles.editar
            /Admin/EmpresaRoles/Permisos | administracion.roles.ver | tenant | OnPost=administracion.roles.editar
            /Admin/Invitaciones/Create | administracion.invitaciones.crear | tenant
            /Admin/Invitaciones/Index | administracion.invitaciones.ver | tenant | OnPostReenviar=administracion.invitaciones.crear OnPostAnular=administracion.invitaciones.anular
            /Admin/Modulos/Index | plataforma.modulos.ver | - | OnPost=plataforma.modulos.editar
            /Admin/Outbox/Details | plataforma.outbox.ver | - | OnPostRetry=plataforma.outbox.gestionar OnPostMarkProcessed=plataforma.outbox.gestionar
            /Admin/Outbox/Index | plataforma.outbox.ver | - | OnPostResetDead=plataforma.outbox.gestionar
            /Admin/Personas/Edit | plataforma.personas.editar | tenant
            /Admin/Personas/Historial | plataforma.personas.ver | tenant
            /Admin/Personas/Index | plataforma.personas.ver | tenant
            /Admin/Reportes/Comparar | administracion.reportes.ver | tenant
            /Admin/Reportes/Detalle | administracion.reportes.ver | tenant | OnPostBorrador=administracion.reportes.editar OnPostDescartar=administracion.reportes.editar OnPostPublicar=administracion.reportes.publicar OnPostRevertir=administracion.reportes.publicar OnPostArchivar=administracion.reportes.publicar OnPostEstado=administracion.reportes.publicar
            /Admin/Reportes/Disenar | administracion.reportes.editar | tenant | OnPostGuardar=administracion.reportes.editar OnPostValidar=administracion.reportes.editar
            /Admin/Reportes/Index | administracion.reportes.ver | tenant
            /Admin/Reportes/Nuevo | administracion.reportes.editar | tenant | OnPost=administracion.reportes.editar
            /Admin/Reportes/Version | administracion.reportes.ver | tenant
            /Admin/ReportesPlataforma/Comparar | plataforma.reportes.ver | -
            /Admin/ReportesPlataforma/Detalle | plataforma.reportes.ver | - | OnPostBorrador=plataforma.reportes.editar OnPostDescartar=plataforma.reportes.editar OnPostPublicar=plataforma.reportes.publicar OnPostRevertir=plataforma.reportes.publicar OnPostArchivar=plataforma.reportes.publicar OnPostEstado=plataforma.reportes.publicar
            /Admin/ReportesPlataforma/Disenar | plataforma.reportes.editar | - | OnPostGuardar=plataforma.reportes.editar OnPostValidar=plataforma.reportes.editar
            /Admin/ReportesPlataforma/Index | plataforma.reportes.ver | -
            /Admin/ReportesPlataforma/Nuevo | plataforma.reportes.editar | - | OnPost=plataforma.reportes.editar
            /Admin/ReportesPlataforma/Version | plataforma.reportes.ver | -
            /Admin/ResetPassword | plataforma.usuarios.restablecer_clave | -
            /Admin/RolesPermisos/Index | administracion.roles.ver | tenant | OnPostCrear=administracion.roles.crear OnPostEditar=administracion.roles.editar OnPostToggle=administracion.roles.editar
            /Admin/Soporte/Index | plataforma.soporte.ver | - | OnPostEntrar=plataforma.soporte.entrar OnPostEntrarEnEmpresa=plataforma.soporte.entrar
            /Admin/Suscriptores/Accesos | plataforma.accesos.ver | - | OnPostSuspender=plataforma.accesos.editar OnPostReactivar=plataforma.accesos.editar
            /Admin/Suscriptores/DarAcceso | plataforma.accesos.editar | - | OnPostBuscar=plataforma.accesos.editar OnPostDar=plataforma.accesos.editar
            /Admin/Suscriptores/Detalle | plataforma.suscriptores.ver | - | OnPostEstado=plataforma.suscriptores.estado OnPostPlan=plataforma.suscriptores.plan
            /Admin/Suscriptores/Index | plataforma.suscriptores.ver | -
            /Admin/Suscriptores/Nuevo | plataforma.suscriptores.crear | - | OnPostRevisar=plataforma.suscriptores.crear OnPostCrear=plataforma.suscriptores.crear
            /Admin/Usuarios/Create | administracion.usuarios.crear | tenant
            /Admin/Usuarios/Edit | administracion.usuarios.editar | tenant
            /Admin/Usuarios/Index | administracion.usuarios.ver | tenant

            # Catalogos
            /Catalogos/Clientes/Create | catalogos.clientes.crear | empresa
            /Catalogos/Clientes/Delete | catalogos.clientes.eliminar | empresa
            /Catalogos/Clientes/Edit | catalogos.clientes.editar | empresa
            /Catalogos/Clientes/Index | catalogos.clientes.ver | empresa
            /Catalogos/CondicionesPago/Condicion | catalogos.condiciones_pago.editar | empresa
            /Catalogos/CondicionesPago/Index | catalogos.condiciones_pago.ver | empresa | OnPostSugeridos=catalogos.condiciones_pago.editar
            /Catalogos/FormasPago/FormaPago | catalogos.formas_pago.editar | empresa
            /Catalogos/FormasPago/Index | catalogos.formas_pago.ver | empresa | OnPostSugeridos=catalogos.formas_pago.editar
            /Catalogos/Impuestos/Impuesto | catalogos.impuestos.editar | empresa
            /Catalogos/Impuestos/Index | catalogos.impuestos.ver | empresa | OnPostSugeridos=catalogos.impuestos.editar
            /Catalogos/Index | - | -
            /Catalogos/Productos/Create | catalogos.productos.crear | empresa
            /Catalogos/Productos/Delete | catalogos.productos.eliminar | empresa
            /Catalogos/Productos/Edit | catalogos.productos.editar | empresa
            /Catalogos/Productos/Index | catalogos.productos.ver | empresa
            /Catalogos/TiposCambio/Bitacora | catalogos.tasas_cambio.ver | -
            /Catalogos/TiposCambio/Configuracion | catalogos.tasas_cambio.configurar | -
            /Catalogos/TiposCambio/Historico | catalogos.tasas_cambio.ver | -
            /Catalogos/TiposCambio/Index | catalogos.tasas_cambio.ver | - | OnPostRegistrar=catalogos.tasas_cambio.crear OnPostAprobar=catalogos.tasas_cambio.aprobar OnPostRechazar=catalogos.tasas_cambio.aprobar OnPostEjecutar=catalogos.tasas_cambio.configurar
            /Catalogos/TiposCambio/Tendencias | catalogos.tasas_cambio.ver | -

            # (raíz)
            /ChangePassword | - | -
            /Contact | - | -

            # Empresas
            /Empresas/Create | plataforma.empresas.crear | -
            /Empresas/Delete | plataforma.empresas.eliminar | -
            /Empresas/Details | plataforma.empresas.ver | -
            /Empresas/Edit | plataforma.empresas.editar | -
            /Empresas/Index | plataforma.empresas.ver | -

            # (raíz)
            /Error | - | -

            # Facturacion
            /Facturacion/Anular | facturacion.factura.anular | empresa
            /Facturacion/Create | facturacion.factura.crear | empresa
            /Facturacion/CxC/Index | facturacion.cxc.ver | empresa
            /Facturacion/Details | facturacion.factura.ver | empresa
            /Facturacion/Fiscal/AnularFormulario | facturacion.factura.anular | empresa
            /Facturacion/Fiscal/Cai | facturacion.fiscal.editar | empresa
            /Facturacion/Fiscal/Emisor | facturacion.fiscal.editar | empresa
            /Facturacion/Fiscal/Establecimiento | facturacion.fiscal.editar | empresa
            /Facturacion/Fiscal/Index | facturacion.fiscal.ver | empresa | OnPostCancelar=facturacion.fiscal.editar
            /Facturacion/Fiscal/Punto | facturacion.fiscal.editar | empresa
            /Facturacion/Index | facturacion.factura.ver | empresa
            /Facturacion/Notas/Aplicar | facturacion.pago.aplicar | empresa
            /Facturacion/Notas/Create | facturacion.nota.crear | empresa
            /Facturacion/Notas/Details | facturacion.nota.ver | empresa
            /Facturacion/Notas/Index | facturacion.nota.ver | empresa
            /Facturacion/Pagos/Aplicar | facturacion.pago.aplicar | empresa
            /Facturacion/Pagos/Create | facturacion.pago.crear | empresa
            /Facturacion/Pagos/Details | facturacion.pago.ver | empresa | OnPostAnular=facturacion.pago.anular
            /Facturacion/Pagos/Index | facturacion.pago.ver | empresa

            # Flota
            /Flota/Catalogos/Cargos/Create | flota.catalogos.crear | empresa
            /Flota/Catalogos/Cargos/Edit | flota.catalogos.editar | empresa
            /Flota/Catalogos/Cargos/Index | flota.catalogos.ver | empresa
            /Flota/Catalogos/CategoriasRepuesto/Create | flota.catalogos.crear | empresa
            /Flota/Catalogos/CategoriasRepuesto/Edit | flota.catalogos.editar | empresa
            /Flota/Catalogos/CategoriasRepuesto/Index | flota.catalogos.ver | empresa
            /Flota/Catalogos/Index | - | empresa
            /Flota/Catalogos/Personas/Create | flota.personas.crear | -
            /Flota/Catalogos/Personas/Edit | flota.personas.editar | -
            /Flota/Catalogos/Personas/Historial | flota.personas.ver | -
            /Flota/Catalogos/Personas/Index | flota.personas.ver | - | OnPostToggle=flota.personas.editar
            /Flota/Catalogos/Rutas/Create | flota.catalogos.crear | empresa
            /Flota/Catalogos/Rutas/Edit | flota.catalogos.editar | empresa
            /Flota/Catalogos/Rutas/Index | flota.catalogos.ver | empresa
            /Flota/Catalogos/Talleres/Create | flota.catalogos.crear | empresa
            /Flota/Catalogos/Talleres/Edit | flota.catalogos.editar | empresa
            /Flota/Catalogos/Talleres/Index | flota.catalogos.ver | empresa
            /Flota/Catalogos/TiposVehiculo/Create | flota.catalogos.crear | empresa
            /Flota/Catalogos/TiposVehiculo/Edit | flota.catalogos.editar | empresa
            /Flota/Catalogos/TiposVehiculo/Index | flota.catalogos.ver | empresa
            /Flota/Catalogos/Vehiculos/Create | flota.vehiculos.crear | empresa
            /Flota/Catalogos/Vehiculos/Delete | flota.vehiculos.eliminar | empresa
            /Flota/Catalogos/Vehiculos/Edit | flota.vehiculos.editar | empresa
            /Flota/Catalogos/Vehiculos/Index | flota.vehiculos.ver | empresa
            /Flota/Gastos/Index | - | empresa
            /Flota/Gastos/Mantenimiento/Create | flota.mantenimiento.crear | empresa
            /Flota/Gastos/Mantenimiento/Index | flota.mantenimiento.ver | empresa
            /Flota/Gastos/Repuestos/Create | flota.repuestos.crear | empresa
            /Flota/Gastos/Repuestos/Index | flota.repuestos.ver | empresa
            /Flota/Gastos/Seguros/Create | flota.seguros.crear | empresa
            /Flota/Gastos/Seguros/Index | flota.seguros.ver | empresa
            /Flota/Index | - | empresa
            /Flota/KPI/Dashboard | flota.kpi.ver | empresa
            /Flota/KPI/Graficos | flota.kpi.ver | empresa
            /Flota/MantenimientoDatos/Index | - | empresa
            /Flota/Operacion/CargasCombustible/Create | flota.combustible.crear | empresa
            /Flota/Operacion/CargasCombustible/Index | flota.combustible.ver | empresa
            /Flota/Operacion/ControlSalidas/Historial | flota.salidas.ver | empresa | OnPostAnular=flota.salidas.anular
            /Flota/Operacion/ControlSalidas/Index | flota.salidas.ver | empresa | OnPostSalida=flota.salidas.crear OnPostEntrada=flota.salidas.editar
            /Flota/Operacion/Index | - | empresa
            /Flota/Operacion/Peajes/Create | flota.peajes.crear | empresa
            /Flota/Operacion/Peajes/Edit | flota.peajes.editar | empresa
            /Flota/Operacion/Peajes/Index | flota.peajes.ver | empresa
            /Flota/Operacion/SalariosDiarios/Create | flota.salarios.crear | empresa
            /Flota/Operacion/SalariosDiarios/Index | flota.salarios.ver | empresa

            # (raíz)
            /ForgotPassword | - | -
            /Index | - | -
            /Login | - | -
            /Logout | - | -
            /MainMenu | - | -
            /Mfa | - | -
            /MfaAlta | - | -

            # Preferencias
            /Preferencias/EstiloMenu | - | -

            # (raíz)
            /Products | - | -

            # Psicologia
            /Psicologia/Atenciones/Detalle | psicologia.atenciones.ver | empresa | OnPostGuardar=psicologia.atenciones.registrar OnPostCerrar=psicologia.atenciones.cerrar OnPostAnular=psicologia.atenciones.anular
            /Psicologia/Catalogos/Index | - | empresa
            /Psicologia/Catalogos/Pruebas | psicologia.catalogos.ver | empresa | OnPostGuardar=psicologia.catalogos.editar OnPostEstado=psicologia.catalogos.editar
            /Psicologia/Catalogos/TiposConstancia | psicologia.catalogos.ver | empresa | OnPostGuardar=psicologia.catalogos.editar OnPostEstado=psicologia.catalogos.editar
            /Psicologia/Constancias/Emitir | psicologia.constancias.emitir | empresa
            /Psicologia/Constancias/Imprimir | psicologia.documentos.imprimir | empresa | OnPostRegistrar=psicologia.documentos.imprimir
            /Psicologia/Constancias/Index | psicologia.constancias.ver | empresa
            /Psicologia/Importar/Revisar | psicologia.pacientes.importar | empresa
            /Psicologia/Importar/Subir | psicologia.pacientes.importar | empresa
            /Psicologia/Index | - | empresa
            /Psicologia/Jornadas/Index | psicologia.jornadas.ver | empresa | OnPostCrear=psicologia.jornadas.crear OnPostResponsable=psicologia.jornadas.editar
            /Psicologia/Pacientes/Create | psicologia.pacientes.crear | empresa
            /Psicologia/Pacientes/Detalle | psicologia.pacientes.ver | empresa | OnPostAnularConstancia=psicologia.constancias.anular OnPostCorregirFechaConstancia=psicologia.constancias.anular
            /Psicologia/Pacientes/Editar | psicologia.pacientes.editar | empresa
            /Psicologia/Pacientes/Index | psicologia.pacientes.ver | empresa
            /Psicologia/Profesionales/Index | psicologia.profesionales.ver | empresa | OnPostGuardar=psicologia.profesionales.editar OnPostEstado=psicologia.profesionales.editar

            # (raíz)
            /Register | - | -

            # Reportes
            /Reportes/Imprimir | - | empresa

            # (raíz)
            /ResetPassword | - | -
            /SeleccionarContexto | - | -
            /SinAcceso | - | -
            /SinEmpresa | - | -
            /UserManagement | plataforma.usuarios.ver | - | OnPost=plataforma.usuarios.restablecer_clave
            /ValidarEmails | plataforma.diagnostico.ver | -
            """;

        public static readonly IReadOnlyDictionary<string, PantallaRevisada> Todas = Leer();

        private static IReadOnlyDictionary<string, PantallaRevisada> Leer()
        {
            var pantallas = new Dictionary<string, PantallaRevisada>(StringComparer.Ordinal);
            foreach (var linea in Tabla.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (linea.StartsWith('#')) continue;
                var partes = linea.Split('|', StringSplitOptions.TrimEntries);
                var envios = partes.Length < 4
                    ? new Dictionary<string, string>()
                    : partes[3].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(e => e.Split('=')).ToDictionary(e => e[0], e => e[1]);
                pantallas.Add(partes[0], new PantallaRevisada(partes[0], partes[1] == "-" ? null : partes[1], partes[2], envios));
            }
            return pantallas;
        }
    }
}
