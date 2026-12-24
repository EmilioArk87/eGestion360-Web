using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using eGestion360Web.Data;
using eGestion360Web.Models;
using eGestion360Web.Models.Plataforma;
using eGestion360Web.Services.Identidad;
using eGestion360Web.Services.Personas;
using eGestion360Web.Services.Plataforma;
using eGestion360Web.Services.Tenancy;
using eGestion360Web.Tests.Arquitectura;
using eGestion360Web.Tests.Infra;
using static eGestion360Web.Tests.SqlServer.Rls.EntornoRlsReal;

namespace eGestion360Web.Tests.SqlServer.Rls
{
    /// <summary>
    /// F1.10c (D90, script 052) contra SQL Server con la política encendida: en <c>saas.tenants</c>, <c>saas.tenant_planes</c>,
    /// <c>saas.membresias</c> y <c>saas.invitaciones</c> la base solo acepta escribir en las filas del suscriptor de la sesión, se leen desde
    /// cualquier conexión, y cada flujo de la aplicación que las escribe funciona con los interceptores reales. El alta, aceptar una
    /// invitación y dar y suspender accesos los prueban <see cref="AltaDeSuscriptorConRlsSqlServerTests"/> y
    /// <see cref="AccesosConRlsSqlServerTests"/>, que corren sobre la misma política.
    /// </summary>
    [Trait("Categoria", "SqlServer")]
    public class PlanoDeControlConRlsSqlServerTests : IClassFixture<BaseDeAltaConRls>
    {
        private const int BloqueoDeLaPolitica = 33504;   // «... has a block predicate that conflicts with this operation»

        private readonly BaseDeAltaConRls _bd;

        public PlanoDeControlConRlsSqlServerTests(BaseDeAltaConRls bd) => _bd = bd;

        private Entorno Entorno => _bd.Entorno ?? throw new InvalidOperationException("Sin servidor de pruebas.");

        private static readonly QuienOperaUsuarios Operador = new(true, null, "operador_pruebas");

        private async Task<int> Contar(int? tenant, string consulta)
            => Convert.ToInt32(await ConContexto(Entorno.Cadena, tenant, tenant == null ? "plataforma" : "tenant", consulta));

        private async Task Rechaza(int? tenant, string ambito, string sql)
        {
            var error = await Assert.ThrowsAsync<SqlException>(() => ConContexto(Entorno.Cadena, tenant, ambito, sql));
            Assert.True(error.Number == BloqueoDeLaPolitica, $"Se esperaba el bloqueo de la política en: {sql}. Fue: {error.Message}");
        }

        /// <summary>Un alta para una fila mínima de cada tabla, a nombre del tenant dado. Las claves foráneas están apagadas en esta base.</summary>
        private static string Insertar(string tabla, int idTenant, string marca) => tabla switch
        {
            "tenants" => "INSERT INTO saas.tenants (codigo, nombre, tipo, estado, creado_por, uid_publico, fecha_estado, fecha_creacion, modo_suspension) " +
                         $"VALUES ('{marca}', N'{marca}', 'cliente', 'activo', N'pruebas', NEWID(), SYSUTCDATETIME(), SYSUTCDATETIME(), 'lectura')",
            "tenant_planes" => "INSERT INTO saas.tenant_planes (id_tenant, id_plan_version, vigente_desde, vigente_hasta, motivo, creado_por, fecha_creacion) " +
                               $"VALUES ({idTenant}, 1, SYSUTCDATETIME(), SYSUTCDATETIME(), N'{marca}', N'pruebas', SYSUTCDATETIME())",
            "membresias" => "INSERT INTO saas.membresias (id_cuenta, id_tenant, estado, fecha_estado, creado_por, fecha_creacion) " +
                            $"VALUES (ABS(CHECKSUM(NEWID())), {idTenant}, 'activa', SYSUTCDATETIME(), N'{marca}', SYSUTCDATETIME())",
            "invitaciones" => "INSERT INTO saas.invitaciones (id_tenant, correo, token_hash, vence_en, creada_por, fecha_creacion) " +
                              $"VALUES ({idTenant}, N'{marca}@prueba.hn', LOWER(CONVERT(CHAR(64), HASHBYTES('SHA2_256', CONVERT(CHAR(36), NEWID())), 2)), SYSUTCDATETIME(), N'pruebas', SYSUTCDATETIME())",
            _ => throw new ArgumentOutOfRangeException(nameof(tabla)),
        };

        // ── La base ──────────────────────────────────────────────────────────────────────────────────────────────────

        [FactSqlServer]
        public async Task La_base_rechaza_escribir_en_las_filas_de_otro_suscriptor_y_acepta_las_propias()
        {
            foreach (var tabla in ClasificacionDeTablas.ConBloqueosSinFiltro)
            {
                if (tabla != "tenants")   // de la fila del suscriptor hay una por cada uno desde que se arma la base
                {
                    await ConContexto(Entorno.Cadena, TenantA, "tenant", Insertar(tabla, TenantA, "propia_a"));
                    await ConContexto(Entorno.Cadena, TenantB, "tenant", Insertar(tabla, TenantB, "propia_b"));

                    // Insertar a nombre de otro, o pasar una fila propia a otro.
                    await Rechaza(TenantA, "tenant", Insertar(tabla, TenantB, "ajena"));
                    await Rechaza(null, "plataforma", Insertar(tabla, TenantB, "ajena"));
                    await Rechaza(null, "tenant", Insertar(tabla, TenantB, "ajena"));
                    await Rechaza(TenantA, "tenant", $"UPDATE saas.{tabla} SET id_tenant = {TenantB} WHERE id_tenant = {TenantA}");
                }

                var columna = tabla is "invitaciones" ? "creada_por" : "creado_por";
                foreach (var (tenant, ambito) in new (int?, string)[] { (TenantA, "tenant"), (null, "tenant"), (null, "plataforma") })
                {
                    await Rechaza(tenant, ambito, $"UPDATE saas.{tabla} SET {columna} = {columna} WHERE id_tenant = {TenantB}");
                    await Rechaza(tenant, ambito, $"DELETE FROM saas.{tabla} WHERE id_tenant = {TenantB}");
                }

                Assert.True(await Contar(TenantB, $"UPDATE saas.{tabla} SET {columna} = {columna} WHERE id_tenant = {TenantB}; SELECT @@ROWCOUNT") >= 1);

                // Leer sigue abierto: el inicio de sesión las consulta antes de saber de qué suscriptor se trata.
                foreach (var tenant in new int?[] { TenantA, null })
                    Assert.True(await Contar(tenant, $"SELECT COUNT(DISTINCT id_tenant) FROM saas.{tabla} WHERE id_tenant IN ({TenantA}, {TenantB})") == 2, tabla);
            }
        }

        [FactSqlServer]
        public async Task Un_suscriptor_nuevo_solo_nace_desde_una_conexion_que_no_trabaja_para_ninguno()
        {
            await Rechaza(TenantA, "tenant", Insertar("tenants", 0, "DESDE_A"));
            Assert.Equal(0, await Contar(null, "SELECT COUNT(*) FROM saas.tenants WHERE codigo = 'DESDE_A'"));

            await ConContexto(Entorno.Cadena, null, "tenant", Insertar("tenants", 0, "SIN_NADIE"));
            Assert.Equal(1, await Contar(null, "SELECT COUNT(*) FROM saas.tenants WHERE codigo = 'SIN_NADIE'"));
            // Nacido, ya es de sí mismo: sin fijarlo no se toca.
            await Rechaza(null, "tenant", "UPDATE saas.tenants SET nombre = N'otro' WHERE codigo = 'SIN_NADIE'");
        }

        // ── La aplicación ────────────────────────────────────────────────────────────────────────────────────────────

        private async Task<T> EnLaConsola<T>(ServiceProvider servicios, Func<IServiceProvider, Task<T>> accion)
        {
            using var ambito = servicios.CreateScope();
            ambito.ServiceProvider.GetRequiredService<TenantContext>().FijarPlataforma();
            return await accion(ambito.ServiceProvider);
        }

        private static async Task<T> EnElTenant<T>(ServiceProvider servicios, int idTenant, int idEmpresa, Func<IServiceProvider, Task<T>> accion)
        {
            using var ambito = servicios.CreateScope();
            ambito.ServiceProvider.GetRequiredService<TenantContext>().Fijar(idTenant, idEmpresa);
            return await accion(ambito.ServiceProvider);
        }

        /// <summary>Un suscriptor dado de alta por la consola, con su administrador ya activo.</summary>
        private async Task<(int IdTenant, int IdEmpresa, int IdUsuario)> SuscriptorAsync(ServiceProvider servicios, string codigo, string documento)
        {
            string? token = null;
            var alta = await EnLaConsola(servicios, sp => sp.GetRequiredService<IServicioDeAltaDeSuscriptores>().CrearAsync(
                AltaDePrueba.Datos(_bd.Planes.Flota, codigo, codigo.ToLowerInvariant() + "@cliente.hn", documento), codigo, Operador,
                t => { token = t; return "https://sitio.prueba/AceptarInvitacion?token=" + t; }));
            Assert.True(alta.Ok, string.Join(" | ", alta.Errores));
            // Sin sesión, como quien abre el enlace del correo.
            using (var ambito = servicios.CreateScope())
            {
                var aceptada = await ambito.ServiceProvider.GetRequiredService<IServicioDeInvitaciones>().AceptarAsync(token, "Clave-Muy-Segura-2026!");
                Assert.True(aceptada.Ok, string.Join(" | ", aceptada.Errores));
            }

            var idTenant = alta.IdTenant!.Value;
            var idEmpresa = await Contar(null, $"SELECT id_empresa FROM dbo.empresas WHERE id_tenant = {idTenant}");
            var idUsuario = await Contar(null, $"SELECT Id FROM dbo.Users WHERE EmpresaId = {idEmpresa}");
            return (idTenant, idEmpresa, idUsuario);
        }

        [FactSqlServer]
        public async Task La_consola_suspende_reactiva_y_cambia_de_plan_a_un_suscriptor()
        {
            using var servicios = _bd.Servicios();
            var (tenant, _, _) = await SuscriptorAsync(servicios, "PCESTADO", "0801199000001");

            async Task Cambiar(AccionDeEstado accion, string? modo, string estado)
            {
                var r = await EnLaConsola(servicios, async sp =>
                {
                    var consola = sp.GetRequiredService<IServicioDeSuscriptores>();
                    var detalle = (await consola.ObtenerAsync(tenant))!;
                    return await consola.CambiarEstadoAsync(new CambioDeEstado(tenant, accion, modo, "Prueba de la política", "PCESTADO", detalle.Token), "operador_pruebas");
                });
                Assert.True(r.Ok, r.Error);
                Assert.Equal(1, await Contar(null, $"SELECT COUNT(*) FROM saas.tenants WHERE id_tenant = {tenant} AND estado = '{estado}'"));
            }
            await Cambiar(AccionDeEstado.Suspender, ModoDeSuspension.Lectura, EstadoTenant.Suspendido);
            await Cambiar(AccionDeEstado.Reactivar, null, EstadoTenant.Activo);

            var plan = await EnLaConsola(servicios, sp => sp.GetRequiredService<IServicioDeSuscriptores>().CambiarPlanAsync(
                new CambioDePlan(tenant, _bd.Planes.Psicologia, _bd.Planes.Flota, "Prueba de la política", "PCESTADO"), "operador_pruebas"));
            Assert.True(plan.Ok, plan.Error);
            Assert.Equal(1, await Contar(null, $"SELECT COUNT(*) FROM saas.tenant_planes WHERE id_tenant = {tenant} AND vigente_hasta IS NOT NULL"));
            Assert.Equal(_bd.Planes.Psicologia, await Contar(null, $"SELECT id_plan_version FROM saas.tenant_planes WHERE id_tenant = {tenant} AND vigente_hasta IS NULL"));
            // Los demás suscriptores siguen como estaban.
            Assert.Equal(2, await Contar(null, $"SELECT COUNT(*) FROM saas.tenants WHERE id_tenant IN ({TenantA}, {TenantB}) AND estado = 'activo'"));
        }

        [FactSqlServer]
        public async Task Quien_administra_un_suscriptor_invita_reenvia_y_anula()
        {
            using var servicios = _bd.Servicios();
            var (tenant, empresa, _) = await SuscriptorAsync(servicios, "PCINVITA", "0801199000002");
            var jefe = new QuienOperaUsuarios(false, empresa, "jefe.pc");
            var persona = await EnElTenant(servicios, tenant, empresa, async sp =>
            {
                var db = sp.GetRequiredService<ApplicationDbContext>();
                return PersonasDePrueba.Insertar(db, empresa, "Luis", "Paz", codigoInterno: "PC-1").IdPersona;
            });

            var invitada = await EnElTenant(servicios, tenant, empresa, sp => sp.GetRequiredService<IServicioDeInvitaciones>().InvitarAsync(
                jefe, new SolicitudDeInvitacion("luis.paz@cliente.hn", empresa, "empresa_admin", null, persona), t => "https://sitio.prueba/?token=" + t));
            Assert.True(invitada.Ok, string.Join(" | ", invitada.Errores));
            var id = invitada.IdInvitacion!.Value;
            Assert.Equal(1, await Contar(null, $"SELECT COUNT(*) FROM saas.invitaciones WHERE id_invitacion = {id} AND id_tenant = {tenant}"));
            Assert.Equal(1, await Contar(null, $"SELECT COUNT(*) FROM saas.membresias WHERE id_tenant = {tenant} AND estado = 'suspendida'"));

            var reenviada = await EnElTenant(servicios, tenant, empresa, sp => sp.GetRequiredService<IServicioDeInvitaciones>()
                .ReenviarAsync(jefe, id, t => "https://sitio.prueba/?token=" + t));
            Assert.True(reenviada.Ok, string.Join(" | ", reenviada.Errores));

            // El operador, en soporte de ese suscriptor, también la anula.
            Assert.True(await EnElTenant(servicios, tenant, empresa, sp => sp.GetRequiredService<IServicioDeInvitaciones>().AnularAsync(Operador, id)));
            Assert.Equal(1, await Contar(null, $"SELECT COUNT(*) FROM saas.invitaciones WHERE id_invitacion = {id} AND vence_en <= SYSUTCDATETIME()"));
        }

        [FactSqlServer]
        public async Task Sincronizar_a_quien_entra_a_dos_suscriptores_cambia_solo_su_membresia_en_el_de_su_empresa()
        {
            using var servicios = _bd.Servicios();
            var uno = await SuscriptorAsync(servicios, "PCUNO", "0801199000003");
            var dos = await SuscriptorAsync(servicios, "PCDOS", "0801199000004");
            var cuenta = await Contar(null, $"SELECT id_cuenta FROM saas.cuentas WHERE id_user_legado = {uno.IdUsuario}");

            // La misma persona, con acceso también al segundo suscriptor.
            var opciones = (await EnLaConsola(servicios, sp => sp.GetRequiredService<IServicioDeAccesos>().OpcionesAsync(dos.IdTenant)))!;
            var concedido = await EnLaConsola(servicios, sp => sp.GetRequiredService<IServicioDeAccesos>().ConcederAsync(new ConcesionDeAcceso(
                dos.IdTenant, "pcuno@cliente.hn", dos.IdEmpresa, false, opciones.Roles[0].IdRol, null,
                new PersonaDatosInput { PrimerNombre = "Ana", PrimerApellido = "Paz", TipoDocumento = "DNI", Documento = "0801199000005", PaisEmisor = "HN", FechaNacimiento = new DateOnly(1990, 1, 2) },
                false, "Apoyo", "PCDOS"), Operador));
            Assert.True(concedido.Ok, string.Join(" | ", concedido.Errores));

            async Task<string?> Estado(int tenant)
                => (string?)await ConContexto(Entorno.Cadena, null, "plataforma", $"SELECT estado FROM saas.membresias WHERE id_cuenta = {cuenta} AND id_tenant = {tenant}");
            Assert.Equal(("activa", "activa"), (await Estado(uno.IdTenant), await Estado(dos.IdTenant)));

            // Se desactiva su usuario del primero. La petición llega sin suscriptor fijado: el sincronizador lo fija antes de guardar.
            await EjecutarAsync(Entorno.Cadena, $"UPDATE dbo.Users SET IsActive = 0 WHERE Id = {uno.IdUsuario}");
            await EnLaConsola(servicios, async sp => { await sp.GetRequiredService<ISincronizadorDeCuentas>().SincronizarAsync(uno.IdUsuario); return 0; });
            Assert.Equal(("suspendida", "activa"), (await Estado(uno.IdTenant), await Estado(dos.IdTenant)));

            await EjecutarAsync(Entorno.Cadena, $"UPDATE dbo.Users SET IsActive = 1 WHERE Id = {uno.IdUsuario}");
            await EnElTenant(servicios, uno.IdTenant, uno.IdEmpresa, async sp => { await sp.GetRequiredService<ISincronizadorDeCuentas>().SincronizarAsync(uno.IdUsuario); return 0; });
            Assert.Equal(("activa", "activa"), (await Estado(uno.IdTenant), await Estado(dos.IdTenant)));
        }
    }

    /// <summary>
    /// Los archivos de los scripts 052 y 053 tal como se aplican: el 052 se puede repetir, su reversa quita solo lo suyo y volver a aplicarlo
    /// lo repone; el 053 se niega a correr, sin cambiar nada, en una base que no está como la espera.
    /// </summary>
    [Trait("Categoria", "SqlServer")]
    public class ScriptsDeF110SqlServerTests
    {
        private const string PredicadosEnSaas =
            "SELECT COUNT(*) FROM sys.security_predicates WHERE object_id = OBJECT_ID(N'seg.pol_tenant') AND OBJECT_SCHEMA_NAME(target_object_id) = N'saas'";
        private const string Predicados = "SELECT COUNT(*) FROM sys.security_predicates WHERE object_id = OBJECT_ID(N'seg.pol_tenant')";

        [FactSqlServer]
        public async Task El_052_se_repite_se_revierte_y_se_vuelve_a_aplicar_y_el_053_se_niega_en_una_base_que_no_espera()
        {
            var entorno = await PrepararAsync();
            try
            {
                async Task<int> Contar(string sql) => Convert.ToInt32(await ConContexto(entorno.Cadena, null, "plataforma", sql));
                var script052 = LeerScript("052_bloqueos_plano_de_control.sql");
                var reversa = script052[(script052.LastIndexOf("/*", StringComparison.Ordinal) + 2)..script052.LastIndexOf("*/", StringComparison.Ordinal)];
                var total = await Contar(Predicados);
                Assert.Equal(16, await Contar(PredicadosEnSaas));

                await ServidorSqlDePrueba.EjecutarScriptAsync(entorno.Cadena, script052);
                Assert.Equal((total, 16), (await Contar(Predicados), await Contar(PredicadosEnSaas)));

                await ServidorSqlDePrueba.EjecutarScriptAsync(entorno.Cadena, reversa);
                Assert.Equal((total - 16, 0), (await Contar(Predicados), await Contar(PredicadosEnSaas)));
                Assert.Equal(0, await Contar("SELECT COUNT(*) FROM sys.objects WHERE object_id = OBJECT_ID(N'seg.fn_tenant_nuevo')"));

                // Sin el 052, y con lo que retira a medias, el 053 lo dice y no toca nada.
                var script053 = LeerScript("053_retirar_legado.sql");
                var sin052 = await Assert.ThrowsAsync<SqlException>(() => ServidorSqlDePrueba.EjecutarScriptAsync(entorno.Cadena, script053));
                Assert.Equal(50053, sin052.Number);
                Assert.Contains("El script 052 no esta aplicado", sin052.Message);
                Assert.Contains("a medias", sin052.Message);
                Assert.Equal(total - 16, await Contar(Predicados));
                Assert.Equal(1, await Contar("SELECT COUNT(*) FROM sys.tables WHERE object_id = OBJECT_ID(N'dbo.empresa_rol_permisos')"));

                // Con la columna que retira el 053 todavía en la base, el 052 le pone su valor por defecto.
                await EjecutarAsync(entorno.Cadena, "ALTER TABLE dbo.empresa_roles ADD es_admin BIT NULL;");
                await ServidorSqlDePrueba.EjecutarScriptAsync(entorno.Cadena, script052);
                Assert.Equal((total, 16), (await Contar(Predicados), await Contar(PredicadosEnSaas)));
                Assert.Equal(1, await Contar("SELECT COUNT(*) FROM sys.default_constraints WHERE name = N'DF_empresa_roles_es_admin' AND definition = N'((0))'"));
            }
            finally { await ServidorSqlDePrueba.BorrarBaseAsync(entorno.Base); }
        }
    }
}
