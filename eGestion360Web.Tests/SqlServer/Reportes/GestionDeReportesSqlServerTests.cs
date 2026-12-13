using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using eGestion360Web.Data;
using eGestion360Web.Services.Auditoria;
using eGestion360Web.Services.Reportes;
using eGestion360Web.Services.Tenancy;
using eGestion360Web.Tests.Infra;
using eGestion360Web.Tests.Services.Reportes;
using eGestion360Web.Tests.SqlServer.Rls;
using static eGestion360Web.Tests.SqlServer.Rls.EntornoRlsReal;

namespace eGestion360Web.Tests.SqlServer.Reportes
{
    /// <summary>
    /// Una base con la política RLS encendida y las tablas rep_ que crea de verdad el script 047 (no las de EF): sus CHECK, sus disparadores, su
    /// huella calculada y su semilla. De paso ensaya la reversa del script, con el tope de filas subido para quitar las que arma el entorno.
    /// </summary>
    public sealed class BaseDeReportes : IAsyncLifetime
    {
        private readonly BaseRlsReal _base = new();

        public Entorno Entorno => _base.Entorno ?? throw new InvalidOperationException("Sin servidor de pruebas.");

        public async Task InitializeAsync()
        {
            await _base.InitializeAsync();
            if (_base.Entorno == null) return;
            try
            {
                var script = LeerScript("047_motor_reportes_versionados.sql");
                var reversa = Regex.Match(script, @"/\*\s*(?<r>BEGIN TRY.*?END CATCH;)\s*\*/\s*$", RegexOptions.Singleline).Groups["r"].Value;
                Assert.Contains("> v.maximo)", reversa);
                await EjecutarAsync(Entorno.Cadena, reversa.Replace("> v.maximo)", "> v.maximo + 10)"));
                await ServidorSqlDePrueba.EjecutarScriptAsync(Entorno.Cadena, script);
            }
            catch
            {
                await _base.DisposeAsync();
                throw;
            }
        }

        public Task DisposeAsync() => _base.DisposeAsync();
    }

    /// <summary>El servicio de gestión de reportes contra SQL Server (ADR-031, etapa R2c): lo que SQLite no comprueba.</summary>
    [Trait("Categoria", "SqlServer")]
    public class GestionDeReportesSqlServerTests : IClassFixture<BaseDeReportes>
    {
        private const string Semilla = "psi_constancia_licencia";

        private static readonly TenantContextFijo A = new() { IdTenant = DatosBase.TenantA, IdEmpresa = DatosBase.EmpresaA };
        private static readonly TenantContextFijo B = new() { IdTenant = DatosBase.TenantB, IdEmpresa = DatosBase.EmpresaB };
        private static readonly TenantContextFijo Plataforma = new() { EsPlataforma = true };

        private readonly BaseDeReportes _bd;
        private readonly ContextoAuditoriaFijo _quien = new() { Usuario = "admin.a", IdCuenta = 7, IdCorrelacion = "corr-9" };

        public GestionDeReportesSqlServerTests(BaseDeReportes bd) => _bd = bd;

        private async Task<T> Como<T>(ITenantContext tenant, Func<GestionDeReportes, ApplicationDbContext, Task<T>> accion, IInterceptor? otro = null)
        {
            var servicios = new ServiceCollection();
            servicios.AddMemoryCache();
            servicios.AddSingleton<IHttpContextAccessor>(new HttpContextAccessor());
            servicios.AddScoped(_ => tenant);
            servicios.AddScoped<IResolvedorDeTenant, ResolvedorDeTenantEf>();
            servicios.AddScoped<TenantAlGuardarInterceptor>();
            servicios.AddScoped<ContextoDeSesionInterceptor>();
            servicios.AddScoped(sp =>
            {
                var opciones = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(_bd.Entorno.Cadena)
                    .AddInterceptors(sp.GetRequiredService<TenantAlGuardarInterceptor>(), sp.GetRequiredService<ContextoDeSesionInterceptor>());
                if (otro != null) opciones.AddInterceptors(otro);
                return new ApplicationDbContext(opciones.Options, tenant);
            });
            await using var proveedor = servicios.BuildServiceProvider();
            await using var ambito = proveedor.CreateAsyncScope();
            var db = ambito.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            return await accion(new GestionDeReportes(db, tenant, new RegistroDeFuentes(new[] { new FuenteConstanciaPsicologia(db) }), _quien,
                NullLogger<GestionDeReportes>.Instance, TimeProvider.System), db);
        }

        private Task<ResultadoDeReporte> Hacer(ITenantContext tenant, Func<GestionDeReportes, Task<ResultadoDeReporte>> accion, IInterceptor? otro = null)
            => Como(tenant, (s, _) => accion(s), otro);

        private static ResultadoDeReporte Bien(ResultadoDeReporte r)
        {
            Assert.True(r.Ok, string.Join(" | ", r.Errores));
            return r;
        }

        private static void Mal(ResultadoDeReporte r, string mensaje)
        {
            Assert.False(r.Ok);
            Assert.Contains(r.Errores, e => e.Contains(mensaje, StringComparison.OrdinalIgnoreCase));
        }

        private Task<object?> Sql(int? tenant, string ambito, string sql) => ConContexto(_bd.Entorno.Cadena, tenant, ambito, sql);

        private static string Plantilla(string texto) => PlantillaDePrueba.ConTexto(texto);

        private static NuevoReporte Nuevo(string nombre) => new(ConstanciaPsicologiaDataSource.Fuente, nombre, null);

        /// <summary>Un reporte con las versiones 1 y 2 publicadas, la 2 activa.</summary>
        private async Task<(int Reporte, int V1, int V2)> ConDosVersiones(ITenantContext tenant, string nombre)
        {
            var alta = Bien(await Hacer(tenant, s => s.CrearReporteAsync(Nuevo(nombre))));
            var id = alta.IdReporte!.Value;
            var v1 = await Publicar(tenant, id, alta.Huella, "{nombre}");
            var borrador = Bien(await Hacer(tenant, s => s.CrearBorradorAsync(id)));
            return (id, v1, await Publicar(tenant, id, borrador.Huella, "{nombre} {dni}"));
        }

        private async Task<int> Publicar(ITenantContext tenant, int id, string? huella, string texto)
        {
            var guardado = Bien(await Hacer(tenant, s => s.GuardarBorradorAsync(id, Plantilla(texto), huella)));
            return Bien(await Hacer(tenant, s => s.PublicarAsync(id, guardado.Huella, "Versión de prueba"))).IdVersion!.Value;
        }

        [FactSqlServer]
        public async Task El_ciclo_completo_de_una_empresa_cumple_las_reglas_de_la_base()
        {
            // Personaliza la semilla del 047.
            var semilla = (await Como(A, (s, _) => s.ListarAsync())).Single(r => r.EsGlobal && r.Codigo == Semilla);
            Assert.Equal(MotorDePlantilla.Scriban, semilla.MotorActivo);
            var propio = Bien(await Hacer(A, s => s.CrearBorradorAsync(semilla.IdReporte)));
            var id = propio.IdReporte!.Value;

            // La huella que calcula la aplicación es la de la base: en la semilla, en el borrador y con acentos.
            var vSemilla = (await Como(A, (s, _) => s.ObtenerVersionAsync(semilla.IdReporte, semilla.IdVersionActiva!.Value)))!;
            Assert.Equal(await Sql(DatosBase.TenantA, "tenant", $"SELECT hash_sha256 FROM dbo.rep_reporte_versiones WHERE id_version = {vSemilla.IdVersion}"), vSemilla.Huella);
            var guardado = Bien(await Hacer(A, s => s.GuardarBorradorAsync(id, PlantillaDePrueba.Constancia(), propio.Huella)));
            Assert.Equal(await Sql(DatosBase.TenantA, "tenant", $"SELECT hash_sha256 FROM dbo.rep_reporte_versiones WHERE id_version = {guardado.IdVersion}"), guardado.Huella);

            Bien(await Hacer(A, s => s.PublicarAsync(id, guardado.Huella, "Diseño de la empresa")));
            Assert.Equal("pdf", await Sql(DatosBase.TenantA, "tenant", $"SELECT tipo_salida FROM dbo.rep_reportes WHERE id_reporte = {id}"));

            var borrador = Bien(await Hacer(A, s => s.CrearBorradorAsync(id)));
            var v2 = await Publicar(A, id, borrador.Huella, "{nombre}");
            Bien(await Hacer(A, s => s.RevertirAsync(id, guardado.IdVersion!.Value, v2, "Volver")));
            Bien(await Hacer(A, s => s.ArchivarAsync(id, v2, null)));
            var otro = Bien(await Hacer(A, s => s.CrearBorradorAsync(id)));
            Bien(await Hacer(A, s => s.DescartarBorradorAsync(id, otro.Huella)));
            Bien(await Hacer(A, s => s.CambiarEstadoAsync(id, false, "Pausa")));
            Bien(await Hacer(A, s => s.CambiarEstadoAsync(id, true, null)));

            var detalle = (await Como(A, (s, _) => s.ObtenerAsync(id)))!;
            Assert.Equal(new[] { "ACTIVAR", "DESACTIVAR", "DESCARTAR_BORRADOR", "CREAR_BORRADOR", "ARCHIVAR", "REVERTIR", "PUBLICAR", "EDITAR_BORRADOR", "CREAR_BORRADOR",
                "PUBLICAR", "EDITAR_BORRADOR", "CLONAR_GLOBAL" }, detalle.Bitacora.Select(b => b.Accion));
            Assert.Equal(5, Convert.ToInt32(await Sql(DatosBase.TenantA, "tenant",
                $"SELECT COUNT(*) FROM dbo.auditoria_seguridad WHERE tipo LIKE 'reporte.%' AND objeto_id = '{id}'")));   // 2 publicaciones, 1 reversión y 2 de estado
        }

        [FactSqlServer]
        public async Task El_operador_trabaja_los_globales_aunque_tenga_un_tenant_de_soporte_elegido()
        {
            _quien.EsOperador = true;
            var conSoporte = new TenantContextFijo { EsPlataforma = true, IdTenant = DatosBase.TenantA };
            var (id, _, v2) = await ConDosVersiones(conSoporte, "Recibo global");

            Assert.Equal(1, Convert.ToInt32(await Sql(null, "plataforma", $"SELECT COUNT(*) FROM dbo.rep_reportes WHERE id_reporte = {id} AND id_tenant IS NULL AND id_version_activa = {v2}")));
            Assert.Equal(v2, (await Como(B, (s, _) => s.ObtenerAsync(id)))!.Resumen.IdVersionActiva);
            Mal(await Hacer(B, s => s.CambiarEstadoAsync(id, false, null)), "es de la plataforma");

            // El operador en soporte dentro de la empresa deja su rastro en las dos auditorías.
            var deLaEmpresa = Bien(await Hacer(A, s => s.CrearReporteAsync(Nuevo("Hecho en soporte"))));
            Assert.Equal(1, Convert.ToInt32(await Sql(DatosBase.TenantA, "tenant", $"SELECT COUNT(*) FROM dbo.auditoria_seguridad WHERE tipo = 'reporte.creado' AND objeto_id = '{deLaEmpresa.IdReporte}' AND es_operador = 1")));
            Assert.Equal(1, Convert.ToInt32(await Sql(null, "plataforma", $"SELECT COUNT(*) FROM saas.auditoria_plataforma WHERE tipo = 'reporte.creado' AND objeto_id = '{deLaEmpresa.IdReporte}' AND id_tenant = {DatosBase.TenantA}")));
        }

        [FactSqlServer]
        public async Task Con_la_politica_encendida_un_tenant_no_ve_ni_cambia_los_reportes_de_otro()
        {
            var (id, v1, v2) = await ConDosVersiones(A, "Solo de A");
            Assert.DoesNotContain(await Como(B, (s, _) => s.ListarAsync()), r => r.IdReporte == id);
            Assert.Null(await Como(B, (s, _) => s.ObtenerAsync(id)));
            Assert.Null(await Como(B, (s, _) => s.ObtenerVersionAsync(id, v1)));
            Mal(await Hacer(B, s => s.RevertirAsync(id, v1, v2, "intruso")), "no existe");
            Mal(await Hacer(Plataforma, s => s.RevertirAsync(id, v1, v2, "intruso")), "no existe");
            Assert.Equal(0, Convert.ToInt32(await Sql(DatosBase.TenantB, "tenant",
                $"SELECT (SELECT COUNT(*) FROM dbo.rep_reportes WHERE id_reporte = {id}) + (SELECT COUNT(*) FROM dbo.rep_reporte_versiones WHERE id_reporte = {id}) + (SELECT COUNT(*) FROM dbo.rep_reporte_bitacora WHERE id_reporte = {id})")));
            Assert.Equal(v2, (await Como(A, (s, _) => s.ObtenerAsync(id)))!.Resumen.IdVersionActiva);
        }

        /// <summary>Otra petición que termina su trabajo justo antes del primer guardado de esta.</summary>
        private sealed class OtraPeticionAntes : SaveChangesInterceptor
        {
            private Func<Task>? _otra;

            public OtraPeticionAntes(Func<Task> otra) => _otra = otra;

            public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
            {
                if (Interlocked.Exchange(ref _otra, null) is { } otra) await otra();
                return result;
            }
        }

        [FactSqlServer]
        public async Task Dos_personas_que_guardan_a_la_vez_no_se_pisan()
        {
            var alta = Bien(await Hacer(A, s => s.CrearReporteAsync(Nuevo("Dos a la vez"))));
            var id = alta.IdReporte!.Value;

            var mio = await Hacer(A, s => s.GuardarBorradorAsync(id, Plantilla("el mío"), alta.Huella),
                new OtraPeticionAntes(async () => Bien(await Hacer(A, s => s.GuardarBorradorAsync(id, Plantilla("el de la otra persona"), alta.Huella)))));

            Mal(mio, "Alguien cambió este reporte");
            Assert.Contains("el de la otra persona", (await Como(A, (s, _) => s.ObtenerVersionAsync(id, alta.IdVersion!.Value)))!.Contenido);
            Assert.Single((await Como(A, (s, _) => s.ObtenerAsync(id)))!.Bitacora, b => b.Accion == "EDITAR_BORRADOR");
        }

        [FactSqlServer]
        public async Task Dos_personas_que_abren_el_borrador_a_la_vez_dejan_uno_solo()
        {
            var (id, _, _) = await ConDosVersiones(A, "Un borrador");
            var mio = await Hacer(A, s => s.CrearBorradorAsync(id), new OtraPeticionAntes(async () => Bien(await Hacer(A, s => s.CrearBorradorAsync(id)))));
            Mal(mio, "No se pudo abrir el borrador y no se guardó nada");
            Assert.Single((await Como(A, (s, _) => s.ObtenerAsync(id)))!.Versiones, v => v.Estado == "borrador");
        }

        [FactSqlServer]
        public async Task Dos_empresas_personalizan_el_mismo_global_y_una_empresa_no_lo_personaliza_dos_veces()
        {
            var (global, _, _) = await ConDosVersiones(Plataforma, "Para todos");
            var deB = Bien(await Hacer(B, s => s.CrearBorradorAsync(global)));
            var mio = await Hacer(A, s => s.CrearBorradorAsync(global), new OtraPeticionAntes(async () => Bien(await Hacer(A, s => s.CrearBorradorAsync(global)))));
            Mal(mio, "no se guardó nada");

            var deA = (await Como(A, (s, _) => s.ListarAsync())).Single(r => r.IdReporte == global).IdPersonalizacion;
            Assert.NotNull(deA);
            Assert.NotEqual(deB.IdReporte, deA);
        }

        [FactSqlServer]
        public async Task Si_un_disparador_de_la_base_lo_rechaza_se_avisa_y_no_queda_nada_a_medias()
        {
            var (id, v1, v2) = await ConDosVersiones(A, "Rechazado");

            // Mientras se archiva la 1, otra persona la pone como activa: el disparador del 047 no deja archivar la activa.
            var r = await Hacer(A, s => s.ArchivarAsync(id, v1, "Ya no se usa"),
                new OtraPeticionAntes(async () => Bien(await Hacer(A, s => s.RevertirAsync(id, v1, v2, "La necesito")))));

            Mal(r, "No se pudo archivar la versión y no se guardó nada");
            var detalle = (await Como(A, (s, _) => s.ObtenerAsync(id)))!;
            Assert.Equal((v1, "publicada"), (detalle.Resumen.IdVersionActiva, detalle.Versiones.Single(v => v.IdVersion == v1).Estado));
            Assert.DoesNotContain(detalle.Bitacora, b => b.Accion == "ARCHIVAR");
        }
    }
}
