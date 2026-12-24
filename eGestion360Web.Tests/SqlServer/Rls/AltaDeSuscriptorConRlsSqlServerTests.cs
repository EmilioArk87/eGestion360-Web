using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using eGestion360Web.Data;
using eGestion360Web.Models;
using eGestion360Web.Models.Auditoria;
using eGestion360Web.Models.Catalogos;
using eGestion360Web.Models.Flota;
using eGestion360Web.Models.Personas;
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
    /// Una base propia con la política RLS ENCENDIDA y lo que el alta necesita: el tenant interno y un cliente (los ids 1 y 2 de las filas
    /// de las demás tablas), los catálogos de Honduras que valida la persona y los planes y plantillas de <see cref="AltaDePrueba"/>.
    /// </summary>
    public sealed class BaseDeAltaConRls : IAsyncLifetime
    {
        public Entorno? Entorno { get; private set; }
        public AltaDePrueba.Planes Planes { get; private set; } = null!;

        public async Task InitializeAsync()
        {
            if (ServidorSqlDePrueba.MotivoParaOmitir != null) return;
            Entorno = await PrepararAsync();

            var opciones = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(Entorno.Cadena).Options;
            await using var db = new ApplicationDbContext(opciones);
            var ahora = DateTime.UtcNow;
            foreach (var (codigo, tipo) in new[] { ("T_A", TipoTenant.Interno), ("T_B", TipoTenant.Cliente) })
            {
                db.Tenants.Add(new Tenant { UidPublico = Guid.NewGuid(), Codigo = codigo, Nombre = codigo, Tipo = tipo, Estado = EstadoTenant.Activo, FechaEstado = ahora, CreadoPor = "pruebas", FechaCreacion = ahora });
                await db.SaveChangesAsync();
            }

            db.Paises.Add(new Pais { CodigoIso = "HN", CodigoIso3 = "HND", CodigoNumerico = "340", Nombre = "Honduras", NombreIngles = "Honduras", FechaCreacion = ahora });
            db.CatalogoTiposDocumento.Add(new CatalogoTipoDocumento { Codigo = "DNI", Nombre = "DNI", PaisIso = "HN", Patron = "^[0-9]{13}$", LargoMin = 13, LargoMax = 13, EsIdentidad = true, FechaCreacion = ahora });
            var departamento = new CatalogoDepartamento { PaisIso = "HN", Codigo = "08", Nombre = "Francisco Morazán", FechaCreacion = ahora };
            departamento.Municipios.Add(new CatalogoMunicipio { Codigo = "0801", Nombre = "Distrito Central", FechaCreacion = ahora });
            db.CatalogoDepartamentos.Add(departamento);
            await db.SaveChangesAsync();
            Planes = AltaDePrueba.Sembrar(db);
        }

        public async Task DisposeAsync()
        {
            if (Entorno != null) await ServidorSqlDePrueba.BorrarBaseAsync(Entorno.Base);
        }

        /// <summary>Los servicios que intervienen, registrados como en Program.cs y con los interceptores en el mismo orden.</summary>
        public ServiceProvider Servicios(CorreoEspia? correo = null, bool fallaElUltimoPaso = false)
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
                new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(Entorno!.Cadena, o => o.CommandTimeout(15))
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
            servicios.AddScoped<IServicioDeInvitaciones>(sp =>
            {
                var real = ActivatorUtilities.CreateInstance<ServicioDeInvitaciones>(sp);
                return fallaElUltimoPaso ? new InvitacionesQueFallan(real) : real;
            });
            servicios.AddScoped<IServicioDeSuscriptores, ServicioDeSuscriptores>();
            servicios.AddScoped<IServicioDeAltaDeSuscriptores, ServicioDeAltaDeSuscriptores>();
            servicios.AddScoped<IServicioDeAccesos, ServicioDeAccesos>();
            servicios.AddSingleton<IPasswordService, ClavesRapidas>();
            servicios.AddSingleton<IEmailService>(correo ?? new CorreoEspia());
            return servicios.BuildServiceProvider();
        }
    }

    /// <summary>
    /// F1.9b contra SQL Server con la política encendida y los interceptores de la aplicación: el alta escribe en el suscriptor que ella
    /// misma acaba de crear, en una sola transacción y una sola conexión; otro suscriptor no ve nada de eso; un fallo a mitad no deja
    /// filas; y una conexión abierta para un alta no ve ni escribe ningún tenant hasta recibir el nuevo, una sola vez.
    /// </summary>
    [Trait("Categoria", "SqlServer")]
    public class AltaDeSuscriptorConRlsSqlServerTests : IClassFixture<BaseDeAltaConRls>
    {
        private readonly BaseDeAltaConRls _bd;

        public AltaDeSuscriptorConRlsSqlServerTests(BaseDeAltaConRls bd) => _bd = bd;

        private Entorno Entorno => _bd.Entorno ?? throw new InvalidOperationException("Sin servidor de pruebas.");

        private ServiceProvider Servicios(CorreoEspia correo, bool fallaElUltimoPaso = false) => _bd.Servicios(correo, fallaElUltimoPaso);

        private static readonly QuienOperaUsuarios Operador = new(true, null, "operador_pruebas");

        /// <summary>Las tablas con política que el alta llena, con su nombre en la base.</summary>
        private List<(string Tabla, int Minimo)> TablasDelAlta()
        {
            using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(Entorno.Cadena).Options);
            string Nombre<T>() => (db.Model.FindEntityType(typeof(T))!.GetSchema() ?? "dbo") + "." + db.Model.FindEntityType(typeof(T))!.GetTableName();
            return new()
            {
                (Nombre<EmpresaModulo>(), 1), (Nombre<EmpresaRol>(), 2), (Nombre<RolPermiso>(), 3), (Nombre<Cargo>(), 5),
                (Nombre<CategoriaRepuesto>(), 17), (Nombre<Persona>(), 1), (Nombre<PersonaDocumento>(), 1), (Nombre<PersonaEmpresa>(), 1),
                (Nombre<AccesoEmpresa>(), 1), (Nombre<BitacoraCambio>(), 1), (Nombre<AuditoriaSeguridad>(), 5),
            };
        }

        private async Task<int> Filas(string tabla, int? tenant, string ambito, int idTenant)
            => Convert.ToInt32(await ConContexto(Entorno.Cadena, tenant, ambito, $"SELECT COUNT(*) FROM {tabla} WHERE id_tenant = {idTenant}"));

        private async Task<ResultadoDeAlta> CrearAsync(ServiceProvider servicios, AltaDeSuscriptor alta, List<string>? tokens = null)
        {
            using var ambito = servicios.CreateScope();
            var tenant = ambito.ServiceProvider.GetRequiredService<TenantContext>();
            tenant.FijarPlataforma();   // como la consola
            var resultado = await ambito.ServiceProvider.GetRequiredService<IServicioDeAltaDeSuscriptores>().CrearAsync(
                alta, alta.Codigo, Operador, t => { tokens?.Add(t); return "https://sitio.prueba/AceptarInvitacion?token=" + t; });

            // La petición sigue en la plataforma y su contexto de EF sirve para lo que venga.
            Assert.True(tenant.EsPlataforma);
            Assert.NotEmpty(await ambito.ServiceProvider.GetRequiredService<IServicioDeSuscriptores>().ListarAsync());
            return resultado;
        }

        [FactSqlServer]
        public async Task El_alta_escribe_todo_en_el_suscriptor_nuevo_y_su_administrador_puede_aceptar_la_invitacion()
        {
            var correo = new CorreoEspia();
            using var servicios = Servicios(correo);
            var tokens = new List<string>();

            var r = await CrearAsync(servicios, AltaDePrueba.Datos(_bd.Planes.Flota, "RLSOK", "rls.ok@cliente.hn"), tokens);

            Assert.True(r.Ok, string.Join(" | ", r.Errores));
            Assert.True(r.CorreoEnviado);
            var nuevo = r.IdTenant!.Value;
            Assert.True(nuevo > 2);

            foreach (var (tabla, minimo) in TablasDelAlta())
            {
                Assert.True(await Filas(tabla, nuevo, "tenant", nuevo) >= minimo, $"Faltan filas en {tabla}.");
                Assert.Equal(0, await Filas(tabla, DatosBaseA, "tenant", nuevo));     // otro suscriptor no las ve
                Assert.Equal(0, await Filas(tabla, null, "plataforma", nuevo));       // tampoco la plataforma
            }

            Assert.Equal(1, Convert.ToInt32(await ConContexto(Entorno.Cadena, nuevo, "tenant",
                $"SELECT COUNT(*) FROM dbo.auditoria_seguridad WHERE id_tenant = {nuevo} AND tipo = 'tenant.creado'")));
            Assert.Equal(1, Convert.ToInt32(await ConContexto(Entorno.Cadena, null, "plataforma",
                $"SELECT COUNT(*) FROM saas.auditoria_plataforma WHERE id_tenant = {nuevo} AND tipo = 'tenant.creado'")));
            Assert.Equal(1, Convert.ToInt32(await ConContexto(Entorno.Cadena, nuevo, "tenant",
                $"SELECT COUNT(*) FROM dbo.auditoria_seguridad WHERE id_tenant = {nuevo} AND tipo = 'invitacion.enviada'")));

            // El administrador acepta sin sesión, como en la pantalla.
            using (var ambito = servicios.CreateScope())
            {
                ambito.ServiceProvider.GetRequiredService<TenantContext>().FijarPlataforma();
                var aceptada = await ambito.ServiceProvider.GetRequiredService<IServicioDeInvitaciones>()
                    .AceptarAsync(Assert.Single(tokens), "Clave-Muy-Segura-2026!");
                Assert.True(aceptada.Ok, string.Join(" | ", aceptada.Errores));
            }
            Assert.Equal(1, Convert.ToInt32(await ConContexto(Entorno.Cadena, nuevo, "tenant",
                $"SELECT COUNT(*) FROM dbo.accesos_empresa WHERE id_tenant = {nuevo} AND activo = 1")));
        }

        [FactSqlServer]
        public async Task Un_fallo_a_mitad_del_alta_no_deja_filas_en_ninguna_tabla()
        {
            var correo = new CorreoEspia();
            using var servicios = Servicios(correo, fallaElUltimoPaso: true);

            // El último paso falla cuando el suscriptor, la empresa, sus catálogos, la persona y la invitación ya se escribieron.
            var r = await CrearAsync(servicios, AltaDePrueba.Datos(_bd.Planes.Flota, "RLSMAL", "rls.mal@cliente.hn", documento: "0801199054321"));

            Assert.False(r.Ok);
            Assert.Equal(new[] { InvitacionesQueFallan.Mensaje }, r.Errores);
            var quemado = Convert.ToInt32(await ConContexto(Entorno.Cadena, null, "plataforma", "SELECT CAST(IDENT_CURRENT('saas.tenants') AS INT)"));
            await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(Entorno.Cadena).Options);
            Assert.False(await db.Tenants.AnyAsync(t => t.Codigo == "RLSMAL"));
            Assert.False(await db.TenantPlanes.AnyAsync(p => p.IdTenant == quemado));
            Assert.False(await db.Users.AnyAsync(u => u.Email == "rls.mal@cliente.hn"));
            Assert.False(await db.Cuentas.AnyAsync(c => c.Correo == "rls.mal@cliente.hn"));
            Assert.False(await db.Invitaciones.AnyAsync(i => i.Correo == "rls.mal@cliente.hn"));
            Assert.Equal(0, Convert.ToInt32(await ConContexto(Entorno.Cadena, quemado, "tenant", $"SELECT COUNT(*) FROM dbo.empresas WHERE id_tenant = {quemado}")));
            foreach (var (tabla, _) in TablasDelAlta())
                Assert.Equal(0, await Filas(tabla, quemado, "tenant", quemado));
            Assert.Empty(correo.Enviados);
        }

        private const int DatosBaseA = 1;

        [FactSqlServer]
        public async Task Una_conexion_abierta_para_un_alta_no_ve_ni_escribe_nada_hasta_recibir_el_tenant_y_solo_una_vez()
        {
            using var servicios = Servicios(new CorreoEspia());
            using var ambito = servicios.CreateScope();
            var tenant = ambito.ServiceProvider.GetRequiredService<TenantContext>();
            var db = ambito.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var sesion = ambito.ServiceProvider.GetRequiredService<ContextoDeSesionInterceptor>();

            tenant.PrepararAltaDeTenant();
            await using var transaccion = await db.Database.BeginTransactionAsync();

            // Sin tenant: la base no entrega filas, ni siquiera sin el filtro de EF, y rechaza escribir en uno.
            Assert.Empty(await db.Cargos.IgnoreQueryFilters().ToListAsync());
            const string insertar = "INSERT INTO dbo.ingresos_operativos (id_empresa, id_tenant) VALUES (1, 1)";
            await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlRawAsync(insertar));

            await sesion.FijarTenantNuevoAsync(db, 1);

            Assert.Equal(1, tenant.IdTenant);
            Assert.False(tenant.AltaEnCurso);
            var visibles = await db.Cargos.IgnoreQueryFilters().Select(c => c.IdTenant).Distinct().ToListAsync();
            Assert.Equal(new[] { 1 }, visibles);

            // Una sola vez: ni por el servicio ni a mano.
            await Assert.ThrowsAsync<InvalidOperationException>(() => sesion.FijarTenantNuevoAsync(db, 2));
            await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlRawAsync(
                "EXEC sys.sp_set_session_context @key = N'id_tenant', @value = 2"));
            await transaccion.RollbackAsync();
        }

        [FactSqlServer]
        public async Task Una_conexion_normal_no_admite_recibir_un_tenant()
        {
            using var servicios = Servicios(new CorreoEspia());
            using var ambito = servicios.CreateScope();
            var tenant = ambito.ServiceProvider.GetRequiredService<TenantContext>();
            var db = ambito.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var sesion = ambito.ServiceProvider.GetRequiredService<ContextoDeSesionInterceptor>();

            foreach (var preparar in new Action[] { tenant.FijarPlataforma, () => tenant.Fijar(1, null), () => tenant.Fijar(null, null) })
            {
                preparar();
                await using var transaccion = await db.Database.BeginTransactionAsync();
                await Assert.ThrowsAsync<InvalidOperationException>(() => sesion.FijarTenantNuevoAsync(db, 2));
                await transaccion.RollbackAsync();
            }

            // Y sin transacción tampoco.
            tenant.PrepararAltaDeTenant();
            await Assert.ThrowsAsync<InvalidOperationException>(() => sesion.FijarTenantNuevoAsync(db, 2));
        }
    }
}
