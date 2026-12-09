using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using eGestion360Web.Services;
using eGestion360Web.Services.Auditoria;
using eGestion360Web.Services.Tenancy;
using eGestion360Web.Tests.Infra;

namespace eGestion360Web.Tests.Services.Tenancy
{
    /// <summary>
    /// F1.9c (ADR-032, D82): el soporte vence. Vencido deja de ser un tenant de soporte aunque el paso que lo retira no corriera; ese paso
    /// borra la elección, deja la salida en la auditoría y lo anota para avisarlo en pantalla. «Ahora» no cambia dentro de una petición.
    /// </summary>
    public class SoporteVencidoTests
    {
        private readonly RelojFijo _reloj = RelojFijo.PorDefecto();
        private readonly AuditoriaEspia _auditoria = new();

        /// <summary>Una petición nueva sobre la misma sesión: lo que se calcula por petición se calcula otra vez.</summary>
        private HttpContext Peticion(ISession? sesion = null, string rol = "admin", string? empresa = null)
        {
            var http = SesionFalsa.Contexto(rol, empresa);
            if (sesion != null) http.Session = sesion;
            http.RequestServices = new ServiceCollection().AddSingleton<TimeProvider>(_reloj).BuildServiceProvider();
            return http;
        }

        private ISession SesionEnSoporte(int minutos = 30)
        {
            var http = Peticion();
            AuthHelper.EntrarEnSoporte(http, DatosBase.TenantB, "TENANT_B", _reloj.GetUtcNow().UtcDateTime.AddMinutes(minutos));
            return http.Session;
        }

        private async Task<(int? TenantAlSeguir, bool Siguio)> Correr(HttpContext http)
        {
            int? visto = null;
            var siguio = false;
            var paso = new SoporteVencidoMiddleware(contexto =>
            {
                siguio = true;
                visto = AuthHelper.GetTenantDeSoporte(contexto);
                return Task.CompletedTask;
            });
            await paso.InvokeAsync(http, _auditoria, NullLogger<SoporteVencidoMiddleware>.Instance);
            return (visto, siguio);
        }

        [Fact]
        public void Vale_hasta_justo_antes_de_vencer_y_ni_un_momento_mas()
        {
            var sesion = SesionEnSoporte(30);

            _reloj.Avanzar(TimeSpan.FromMinutes(29));
            var antes = Peticion(sesion);
            Assert.Equal(DatosBase.TenantB, AuthHelper.GetTenantDeSoporte(antes));
            Assert.Equal(1, AuthHelper.GetMinutosDeSoporte(antes));

            _reloj.Avanzar(TimeSpan.FromMinutes(1));
            var despues = Peticion(sesion);
            Assert.Null(AuthHelper.GetTenantDeSoporte(despues));
            Assert.Null(AuthHelper.GetCodigoTenantDeSoporte(despues));
            Assert.Null(AuthHelper.GetMinutosDeSoporte(despues));
            Assert.True(AuthHelper.SoporteVencido(despues));
        }

        [Fact]
        public void Una_peticion_que_empezo_a_tiempo_no_pierde_el_soporte_a_mitad()
        {
            var peticion = Peticion(SesionEnSoporte(30));
            Assert.Equal(DatosBase.TenantB, AuthHelper.GetTenantDeSoporte(peticion));

            _reloj.Avanzar(TimeSpan.FromHours(5));

            Assert.Equal(DatosBase.TenantB, AuthHelper.GetTenantDeSoporte(peticion));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("mañana")]
        public void Un_soporte_que_no_dice_cuando_vence_no_vale(string? vence)
        {
            var sesion = SesionEnSoporte();
            if (vence == null) sesion.Remove(AuthHelper.ClaveVenceDeSoporte);
            else sesion.SetString(AuthHelper.ClaveVenceDeSoporte, vence);

            var peticion = Peticion(sesion);

            Assert.Null(AuthHelper.GetTenantDeSoporte(peticion));
            Assert.True(AuthHelper.SoporteVencido(peticion));
        }

        [Fact]
        public async Task Al_vencer_se_retira_se_deja_la_salida_y_se_anota_el_aviso_una_sola_vez()
        {
            var sesion = SesionEnSoporte(30);
            _reloj.Avanzar(TimeSpan.FromMinutes(31));

            var (tenant, siguio) = await Correr(Peticion(sesion));
            await Correr(Peticion(sesion));

            Assert.True(siguio);
            Assert.Null(tenant);
            Assert.Null(sesion.GetString(AuthHelper.ClaveTenantDeSoporte));
            Assert.Equal("TENANT_B", sesion.GetString(SoporteVencidoMiddleware.ClaveAvisoDeVencido));
            var salida = Assert.Single(_auditoria.Eventos);
            Assert.Equal((TiposDeEvento.SoporteSalida, DatosBase.TenantB), (salida.Tipo, salida.IdTenant!.Value));
            Assert.Contains("\"como\":\"vencido\"", System.Text.Json.JsonSerializer.Serialize(salida.Detalle));
        }

        [Fact]
        public async Task Un_soporte_vigente_no_se_toca()
        {
            var sesion = SesionEnSoporte(30);

            var (tenant, _) = await Correr(Peticion(sesion));

            Assert.Equal(DatosBase.TenantB, tenant);
            Assert.Empty(_auditoria.Eventos);
            Assert.Null(sesion.GetString(SoporteVencidoMiddleware.ClaveAvisoDeVencido));
        }

        [Theory]
        [InlineData("empresa_admin", null)]
        [InlineData("admin", "1")]
        public async Task A_quien_no_usa_el_soporte_no_se_le_deja_ninguna_salida(string rol, string? empresa)
        {
            var sesion = SesionEnSoporte(30);
            _reloj.Avanzar(TimeSpan.FromHours(1));

            var (tenant, siguio) = await Correr(Peticion(sesion, rol, empresa));

            Assert.True(siguio);
            Assert.Null(tenant);
            Assert.Empty(_auditoria.Eventos);
        }
    }
}
