using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using eGestion360Web.Data;
using eGestion360Web.Models.Plataforma;
using eGestion360Web.Services;
using eGestion360Web.Services.Auditoria;
using eGestion360Web.Services.Derechos;
using eGestion360Web.Services.Identidad;
using eGestion360Web.Services.Personas;
using eGestion360Web.Services.Plataforma;
using eGestion360Web.Services.Tenancy;
using eGestion360Web.Tests.Infra;
using static eGestion360Web.Tests.SqlServer.Rls.EntornoRlsReal;

namespace eGestion360Web.Tests.SqlServer.Rls
{
    /// <summary>
    /// F1.9d contra SQL Server con la política encendida y los interceptores de la aplicación: la consola trabaja desde la plataforma, entra
    /// en el suscriptor para listar, dar acceso, suspender y quitar la suspensión, y vuelve a su ámbito; las filas quedan solo en ese
    /// suscriptor.
    /// </summary>
    [Trait("Categoria", "SqlServer")]
    public class AccesosConRlsSqlServerTests : IClassFixture<BaseDeAltaConRls>
    {
        private readonly BaseDeAltaConRls _bd;

        public AccesosConRlsSqlServerTests(BaseDeAltaConRls bd) => _bd = bd;

        private Entorno Entorno => _bd.Entorno ?? throw new InvalidOperationException("Sin servidor de pruebas.");

        private static readonly QuienOperaUsuarios Operador = new(true, null, "operador_pruebas");

        /// <summary>Los servicios que intervienen, registrados como en Program.cs y con los interceptores en el mismo orden.</summary>
        private ServiceProvider Servicios()
        {
            var servicios = new ServiceCollection();
            servicios.AddLogging();
            servicios.AddMemoryCache();
            servicios.AddSingleton<IHttpContextAccessor>(new HttpContextAccessor());
            servicios.AddSingleton<IContextoAuditoria>(new ContextoAuditoriaFijo { Usuario = "operador_pruebas", EsOperador = true });
            servicios.AddScoped<TenantContext>();
            servicios.AddScoped<ITenantContext>(sp => sp.GetRequiredService<TenantContext>());
            servicios.AddScoped<IResolvedorDeTenant, ResolvedorDeTenantEf>();
            servicios.AddScoped<ConstructorDeEventosDeAdministracion>();
            servicios.AddScoped<AuditoriaCambiosInterceptor>();
            servicios.AddScoped<TenantAlGuardarInterceptor>();
            servicios.AddScoped<ContextoDeSesionInterceptor>();
            servicios.AddScoped(sp => new ApplicationDbContext(
                new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(Entorno.Cadena, o => o.CommandTimeout(15))
                    .AddInterceptors(sp.GetRequiredService<AuditoriaCambiosInterceptor>(), sp.GetRequiredService<TenantAlGuardarInterceptor>(),
                        sp.GetRequiredService<ContextoDeSesionInterceptor>()).Options,
                sp.GetRequiredService<ITenantContext>()));
            servicios.AddScoped<IAuditoriaDeSeguridad, AuditoriaDeSeguridad>();
            servicios.AddScoped<IValidadorDeIdentidad, ValidadorDeIdentidadInerte>();
            servicios.AddScoped<ISincronizadorDeCuentas, SincronizadorDeCuentas>();
            servicios.AddScoped<IDirectorioDeCuentas, DirectorioDeCuentas>();
            servicios.AddSingleton(Options.Create(new PersonaValidacionOptions()));
            servicios.AddSingleton(Options.Create(new PlataformaOptions { IdEmpresaPropia = 1 }));
            servicios.AddSingleton(IdentidadDePrueba.Opciones());
            servicios.AddSingleton(TimeProvider.System);
            servicios.AddScoped<IPersonaValidacionService, PersonaValidacionService>();
            servicios.AddScoped<IUsuarioPersonaService, UsuarioPersonaService>();
            servicios.AddScoped<IDerechosDeUso, DerechosDeUso>();
            servicios.AddScoped<IServicioDeInvitaciones, ServicioDeInvitaciones>();
            servicios.AddScoped<IServicioDeSuscriptores, ServicioDeSuscriptores>();
            servicios.AddScoped<IServicioDeAltaDeSuscriptores, ServicioDeAltaDeSuscriptores>();
            servicios.AddScoped<IServicioDeAccesos, ServicioDeAccesos>();
            servicios.AddSingleton<IPasswordService, ClavesRapidas>();
            servicios.AddSingleton<IEmailService>(new CorreoEspia());
            return servicios.BuildServiceProvider();
        }

        /// <summary>Una petición de la consola: en ámbito de plataforma, y al terminar sigue ahí.</summary>
        private static async Task<T> EnLaConsola<T>(ServiceProvider servicios, Func<IServiceProvider, Task<T>> accion)
        {
            using var ambito = servicios.CreateScope();
            var tenant = ambito.ServiceProvider.GetRequiredService<TenantContext>();
            tenant.FijarPlataforma();
            var resultado = await accion(ambito.ServiceProvider);
            Assert.True(tenant.EsPlataforma);
            Assert.Null(tenant.IdTenant);
            return resultado;
        }

        private static IServicioDeAccesos Accesos(IServiceProvider sp) => sp.GetRequiredService<IServicioDeAccesos>();

        private async Task<int> Contar(int? tenant, string ambito, string consulta)
            => Convert.ToInt32(await ConContexto(Entorno.Cadena, tenant, ambito, consulta));

        [FactSqlServer]
        public async Task La_consola_da_suspende_y_recupera_un_acceso_dentro_del_suscriptor()
        {
            using var servicios = Servicios();
            var tokens = new List<string>();
            var alta = await EnLaConsola(servicios, sp => sp.GetRequiredService<IServicioDeAltaDeSuscriptores>().CrearAsync(
                AltaDePrueba.Datos(_bd.Planes.Flota, "RLSACC", "rls.acc@cliente.hn", documento: "0801199011111"), "RLSACC", Operador,
                t => { tokens.Add(t); return "https://sitio.prueba/AceptarInvitacion?token=" + t; }));
            Assert.True(alta.Ok, string.Join(" | ", alta.Errores));
            var nuevo = alta.IdTenant!.Value;
            using (var ambito = servicios.CreateScope())
            {
                ambito.ServiceProvider.GetRequiredService<TenantContext>().FijarPlataforma();
                var aceptada = await ambito.ServiceProvider.GetRequiredService<IServicioDeInvitaciones>()
                    .AceptarAsync(Assert.Single(tokens), "Clave-Muy-Segura-2026!");
                Assert.True(aceptada.Ok, string.Join(" | ", aceptada.Errores));
            }
            int idCuenta;
            await using (var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(Entorno.Cadena).Options))
            {
                var cuenta = new Cuenta
                {
                    UidPublico = Guid.NewGuid(), Correo = "contadora@fuera.hn", NombreUsuario = "contadora.rls",
                    HashClave = IdentidadDePrueba.Hash("Clave-Segura-1"), Estado = EstadoCuenta.Activa, CreadoPor = "pruebas", FechaCreacion = DateTime.UtcNow,
                };
                db.Cuentas.Add(cuenta);
                await db.SaveChangesAsync();
                idCuenta = cuenta.IdCuenta;
            }

            // ── Dar acceso ──
            var opciones = (await EnLaConsola(servicios, sp => Accesos(sp).OpcionesAsync(nuevo)))!;
            var empresa = Assert.Single(opciones.Empresas);
            var datos = new PersonaDatosInput
            {
                PrimerNombre = "Rosa", PrimerApellido = "Mejía", TipoDocumento = "DNI", Documento = "0801198522222", PaisEmisor = "HN",
                FechaNacimiento = new DateOnly(1985, 3, 2),
            };
            var concedido = await EnLaConsola(servicios, sp => Accesos(sp).ConcederAsync(new ConcesionDeAcceso(nuevo, "contadora.rls",
                empresa.IdEmpresa, false, opciones.Roles[0].IdRol, null, datos, false, "Apoyo contable", "RLSACC"), Operador));
            Assert.True(concedido.Ok, string.Join(" | ", concedido.Errores));

            Assert.Equal(2, await Contar(nuevo, "tenant", $"SELECT COUNT(*) FROM dbo.accesos_empresa WHERE id_tenant = {nuevo} AND activo = 1"));
            Assert.Equal(0, await Contar(1, "tenant", $"SELECT COUNT(*) FROM dbo.accesos_empresa WHERE id_tenant = {nuevo}"));
            Assert.Equal(0, await Contar(null, "plataforma", $"SELECT COUNT(*) FROM dbo.accesos_empresa WHERE id_tenant = {nuevo}"));
            Assert.Equal(1, await Contar(nuevo, "tenant", $"SELECT COUNT(*) FROM dbo.auditoria_seguridad WHERE id_tenant = {nuevo} AND tipo = 'acceso.concedido'"));
            Assert.Equal(1, await Contar(null, "plataforma", $"SELECT COUNT(*) FROM saas.auditoria_plataforma WHERE id_tenant = {nuevo} AND tipo = 'acceso.concedido'"));

            // ── Listar ──
            var lista = (await EnLaConsola(servicios, sp => Accesos(sp).ListarAsync(nuevo)))!;
            Assert.Equal(2, lista.Accesos.Count);
            Assert.Equal(2, lista.Usuarios);
            Assert.All(lista.Accesos, a => Assert.True(a.PuedeEntrar, a.Cuenta + ": " + string.Join(" ", a.Impedimentos)));
            var dada = lista.Accesos.Single(a => a.IdCuenta == idCuenta);
            var jefa = lista.Accesos.Single(a => a.IdCuenta != idCuenta);
            Assert.True(jefa.UltimoAdministrador);
            Assert.NotNull(dada.Persona);
            Assert.NotNull(jefa.IdUsuario);
            Assert.Null(dada.IdUsuario);

            // ── Suspender y quitar la suspensión ──
            CambioDeAcceso Cambio(int idMembresia) => new(nuevo, idMembresia, "Fin del apoyo", "RLSACC");
            var deLaJefa = await EnLaConsola(servicios, sp => Accesos(sp).SuspenderAsync(Cambio(jefa.IdMembresia), Operador));
            Assert.False(deLaJefa.Ok);

            var suspendido = await EnLaConsola(servicios, sp => Accesos(sp).SuspenderAsync(Cambio(dada.IdMembresia), Operador));
            Assert.True(suspendido.Ok, string.Join(" | ", suspendido.Errores));
            Assert.Equal(1, await Contar(null, "plataforma",
                $"SELECT COUNT(*) FROM saas.membresias WHERE id_membresia = {dada.IdMembresia} AND estado = 'suspendida' AND suspendida_plataforma_en IS NOT NULL"));
            // La restricción que sostiene la suspensión en la base la prueba el ensayo del script 050 (este entorno apaga los CHECK).
            var sitios = await EnLaConsola(servicios, async sp =>
            {
                var cuenta = await sp.GetRequiredService<ApplicationDbContext>().Cuentas.AsNoTracking().SingleAsync(c => c.IdCuenta == idCuenta);
                using var otro = servicios.CreateScope();
                return await otro.ServiceProvider.GetRequiredService<IDirectorioDeCuentas>().ContextosAsync(cuenta);
            });
            Assert.Empty(sitios.Contextos);

            var vuelta = await EnLaConsola(servicios, sp => Accesos(sp).ReactivarAsync(Cambio(dada.IdMembresia), Operador));
            Assert.True(vuelta.Ok, string.Join(" | ", vuelta.Errores));
            Assert.Null(vuelta.Aviso);
            Assert.Equal(1, await Contar(null, "plataforma",
                $"SELECT COUNT(*) FROM saas.membresias WHERE id_membresia = {dada.IdMembresia} AND estado = 'activa' AND suspendida_plataforma_en IS NULL"));
            Assert.Equal(1, await Contar(nuevo, "tenant", $"SELECT COUNT(*) FROM dbo.auditoria_seguridad WHERE id_tenant = {nuevo} AND tipo = 'acceso.suspendido'"));
            Assert.Equal(1, await Contar(nuevo, "tenant", $"SELECT COUNT(*) FROM dbo.auditoria_seguridad WHERE id_tenant = {nuevo} AND tipo = 'acceso.reactivado'"));
        }
    }
}
