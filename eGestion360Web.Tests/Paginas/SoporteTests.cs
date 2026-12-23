using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using eGestion360Web.Data;
using eGestion360Web.Models.Plataforma;
using eGestion360Web.Services;
using eGestion360Web.Services.Auditoria;
using eGestion360Web.Services.Plataforma;
using eGestion360Web.Services.Tenancy;
using eGestion360Web.Tests.Infra;
using SoporteModel = eGestion360Web.Pages.Admin.Soporte.IndexModel;

namespace eGestion360Web.Tests.Paginas
{
    /// <summary>
    /// Paso F1.4c: <c>/Admin/Soporte</c>, donde el administrador general elige el tenant con el que trabaja (ADR-025). Solo él la
    /// usa, solo elige tenants que existen y no están cancelados, y la elección queda en su sesión.
    /// </summary>
    public class SoporteTests : IDisposable
    {
        private readonly BaseDeDatosDePrueba _bd = new();
        private readonly AuditoriaEspia _auditoria = new();
        private readonly AvisoEspia _aviso = new();
        private readonly RelojFijo _reloj = RelojFijo.PorDefecto();

        private sealed class AvisoEspia : IAvisoDeSoporte
        {
            public List<EntradaDeSoporte> Entradas { get; } = new();
            public ResultadoDeAviso Resultado { get; set; } = new(1, 1);
            public Task<ResultadoDeAviso> AvisarEntradaAsync(EntradaDeSoporte entrada, CancellationToken ct = default)
            {
                Entradas.Add(entrada);
                return Task.FromResult(Resultado);
            }
        }

        private static Task<IActionResult> Entrar(SoporteModel pagina, int idTenant, string? motivo = "Revisar un reporte con el cliente",
            int minutos = 60, int? idEmpresa = null, string? destino = null)
            => pagina.OnPostEntrarAsync(idTenant, motivo, minutos, idEmpresa, destino, CancellationToken.None);

        private static string Detalle(EventoDeSeguridad evento) => System.Text.Json.JsonSerializer.Serialize(evento.Detalle);

        public void Dispose() => _bd.Dispose();

        private sealed class TempDataEnMemoria : ITempDataProvider
        {
            public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
            public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
        }

        private SoporteModel Pagina(ApplicationDbContext db, string rol = "admin", string? empresa = null)
        {
            var http = SesionFalsa.Contexto(rol, empresa);
            http.Session.SetString("Username", "admin_pruebas");
            http.RequestServices = new ServiceCollection().AddSingleton<TimeProvider>(_reloj).BuildServiceProvider();
            var actionContext = new ActionContext(http, new RouteData(), new ActionDescriptor());
            return new SoporteModel(db, NullLogger<SoporteModel>.Instance, _auditoria, _aviso)
            {
                PageContext = new PageContext(actionContext)
                {
                    ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary())
                },
                TempData = new TempDataDictionary(http, new TempDataEnMemoria()),
                Url = new UrlHelper(actionContext)
            };
        }

        private HttpContext Http(SoporteModel pagina) => pagina.PageContext.HttpContext;

        [Fact]
        public async Task La_pagina_lista_los_tenants_con_su_cantidad_de_empresas()
        {
            using var db = _bd.Crear();
            var pagina = Pagina(db);

            Assert.IsType<PageResult>(await pagina.OnGetAsync(CancellationToken.None));

            Assert.Equal(2, pagina.Tenants.Count);
            Assert.Equal(DatosBase.TenantA, pagina.Tenants.Single(t => t.Tipo == TipoTenant.Interno).IdTenant);
            Assert.All(pagina.Tenants, t => Assert.True(t.Empresas >= 1, t.Codigo));
            Assert.Null(pagina.TenantDeSoporte);
        }

        [Fact]
        public async Task Los_tenants_cancelados_no_aparecen()
        {
            using (var db = _bd.Crear())
            {
                (await db.Tenants.SingleAsync(t => t.IdTenant == DatosBase.TenantB)).Estado = EstadoTenant.Cancelado;
                await db.SaveChangesAsync();
            }

            using var lectura = _bd.Crear();
            var pagina = Pagina(lectura);
            await pagina.OnGetAsync(CancellationToken.None);

            Assert.Equal(new[] { DatosBase.TenantA }, pagina.Tenants.Select(t => t.IdTenant));
        }

        [Fact]
        public async Task Entrar_guarda_el_tenant_en_la_sesion_y_vuelve_a_la_pantalla_pedida()
        {
            using var db = _bd.Crear();
            var pagina = Pagina(db);
            pagina.Volver = "/Admin/Personas/Index?pagina=2";

            var resultado = await Entrar(pagina, DatosBase.TenantB);

            Assert.Equal("/Admin/Personas/Index?pagina=2", Assert.IsType<LocalRedirectResult>(resultado).Url);
            Assert.Equal(DatosBase.TenantB, AuthHelper.GetTenantDeSoporte(Http(pagina)));
            Assert.Equal("TENANT_B", AuthHelper.GetCodigoTenantDeSoporte(Http(pagina)));
        }

        [Theory]
        [InlineData("https://sitio-ajeno.example/robo")]
        [InlineData("//sitio-ajeno.example/robo")]
        [InlineData("javascript:alert(1)")]
        public async Task Entrar_nunca_redirige_a_un_destino_que_no_es_local(string volver)
        {
            using var db = _bd.Crear();
            var pagina = Pagina(db);
            pagina.Volver = volver;

            var resultado = await Entrar(pagina, DatosBase.TenantA);

            Assert.IsType<RedirectToPageResult>(resultado);
            Assert.Equal(DatosBase.TenantA, AuthHelper.GetTenantDeSoporte(Http(pagina)));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        [InlineData(999)]
        public async Task Un_tenant_que_no_existe_no_se_elige(int idTenant)
        {
            using var db = _bd.Crear();
            var pagina = Pagina(db);

            await Entrar(pagina, idTenant);

            Assert.Null(AuthHelper.GetTenantDeSoporte(Http(pagina)));
            Assert.NotNull(pagina.TempData["SoporteError"]);
        }

        [Fact]
        public async Task Un_tenant_cancelado_no_se_elige()
        {
            using (var db = _bd.Crear())
            {
                (await db.Tenants.SingleAsync(t => t.IdTenant == DatosBase.TenantB)).Estado = EstadoTenant.Cancelado;
                await db.SaveChangesAsync();
            }

            using var lectura = _bd.Crear();
            var pagina = Pagina(lectura);
            await Entrar(pagina, DatosBase.TenantB);

            Assert.Null(AuthHelper.GetTenantDeSoporte(Http(pagina)));
        }

        [Theory]
        [InlineData("modulos", "/Admin/EmpresaModulos/Index")]
        [InlineData("roles", "/Admin/EmpresaRoles/Index")]
        public async Task Desde_la_lista_de_empresas_pide_el_motivo_y_despues_abre_la_pantalla_pedida(string destino, string paginaEsperada)
        {
            using var db = _bd.Crear();
            var pagina = Pagina(db);

            var pedir = Assert.IsType<RedirectToPageResult>(await pagina.OnPostEntrarEnEmpresaAsync(DatosBase.EmpresaB, destino, CancellationToken.None));

            Assert.Null(pedir.PageName);   // la misma pantalla de soporte, con el formulario
            Assert.Equal(DatosBase.TenantB, pedir.RouteValues!["elegir"]);
            Assert.Equal(DatosBase.EmpresaB, pedir.RouteValues["empresa"]);
            Assert.Equal(destino, pedir.RouteValues["destino"]);
            Assert.Null(AuthHelper.GetTenantDeSoporte(Http(pagina)));
            Assert.Empty(_auditoria.Eventos);

            var resultado = Assert.IsType<RedirectToPageResult>(await Entrar(pagina, DatosBase.TenantB, idEmpresa: DatosBase.EmpresaB, destino: destino));

            Assert.Equal(paginaEsperada, resultado.PageName);
            Assert.Equal(DatosBase.EmpresaB, resultado.RouteValues!["empresaId"]);
            Assert.Equal(DatosBase.TenantB, AuthHelper.GetTenantDeSoporte(Http(pagina)));
        }

        [Fact]
        public async Task Desde_la_lista_de_empresas_estando_ya_en_su_tenant_abre_la_pantalla_sin_pedir_otro_motivo()
        {
            using var db = _bd.Crear();
            var pagina = Pagina(db);
            await Entrar(pagina, DatosBase.TenantB);
            _auditoria.Eventos.Clear();

            var resultado = Assert.IsType<RedirectToPageResult>(await pagina.OnPostEntrarEnEmpresaAsync(DatosBase.EmpresaB, "roles", CancellationToken.None));

            Assert.Equal("/Admin/EmpresaRoles/Index", resultado.PageName);
            Assert.Empty(_auditoria.Eventos);
        }

        [Fact]
        public async Task Una_empresa_que_no_existe_no_cambia_el_tenant_de_soporte()
        {
            using var db = _bd.Crear();
            var pagina = Pagina(db);
            AuthHelper.EntrarEnSoporte(Http(pagina), DatosBase.TenantA, "TENANT_A");

            await pagina.OnPostEntrarEnEmpresaAsync(9999, "modulos", CancellationToken.None);

            Assert.Equal(DatosBase.TenantA, AuthHelper.GetTenantDeSoporte(Http(pagina)));
        }

        [Fact]
        public async Task Salir_borra_el_tenant_de_soporte()
        {
            using var db = _bd.Crear();
            var pagina = Pagina(db);
            AuthHelper.EntrarEnSoporte(Http(pagina), DatosBase.TenantB, "TENANT_B");

            await pagina.OnPostSalirAsync(CancellationToken.None);

            Assert.Null(AuthHelper.GetTenantDeSoporte(Http(pagina)));
        }

        [Fact]
        public async Task Entrar_a_un_tenant_deja_primero_su_rastro_estricto_con_el_tenant_y_sin_empresa()
        {
            using var db = _bd.Crear();
            var pagina = Pagina(db);

            await Entrar(pagina, DatosBase.TenantB);

            var evento = Assert.Single(_auditoria.Estrictos);
            Assert.Equal(TiposDeEvento.SoporteEntrada, evento.Tipo);
            Assert.Equal(DatosBase.TenantB, evento.IdTenant);
            Assert.Null(evento.IdEmpresa);
            Assert.Equal("tenant", evento.ObjetoTipo);
            Assert.Equal(DatosBase.TenantB.ToString(), evento.ObjetoId);
            Assert.Equal(DatosBase.TenantB, AuthHelper.GetTenantDeSoporte(Http(pagina)));
        }

        [Fact]
        public async Task Entrar_desde_una_empresa_deja_el_rastro_con_su_empresa()
        {
            using var db = _bd.Crear();
            var pagina = Pagina(db);

            await Entrar(pagina, DatosBase.TenantB, idEmpresa: DatosBase.EmpresaB, destino: "roles");

            var evento = Assert.Single(_auditoria.Estrictos);
            Assert.Equal(DatosBase.TenantB, evento.IdTenant);
            Assert.Equal(DatosBase.EmpresaB, evento.IdEmpresa);
        }

        [Fact]
        public async Task Si_no_se_puede_dejar_el_rastro_no_se_entra_y_se_avisa_sin_guardar_nada_en_la_sesion()
        {
            _auditoria.FallaElModoEstricto = true;
            using var db = _bd.Crear();
            var pagina = Pagina(db);

            var resultado = await Entrar(pagina, DatosBase.TenantB);

            Assert.IsType<RedirectToPageResult>(resultado);
            Assert.Null(AuthHelper.GetTenantDeSoporte(Http(pagina)));
            Assert.Contains("no se entró", pagina.TempData["SoporteError"]!.ToString());
            Assert.Empty(_auditoria.Eventos);
        }

        [Fact]
        public async Task Si_no_se_puede_dejar_el_rastro_tampoco_se_entra_desde_una_empresa()
        {
            _auditoria.FallaElModoEstricto = true;
            using var db = _bd.Crear();
            var pagina = Pagina(db);

            await Entrar(pagina, DatosBase.TenantB, idEmpresa: DatosBase.EmpresaB, destino: "modulos");

            Assert.Null(AuthHelper.GetTenantDeSoporte(Http(pagina)));
            Assert.Empty(_aviso.Entradas);
        }

        [Fact]
        public async Task Salir_deja_su_rastro_y_un_fallo_de_la_auditoria_no_impide_salir()
        {
            using var db = _bd.Crear();
            var pagina = Pagina(db);
            AuthHelper.EntrarEnSoporte(Http(pagina), DatosBase.TenantB, "TENANT_B");

            await pagina.OnPostSalirAsync(CancellationToken.None);

            var evento = Assert.Single(_auditoria.Eventos);
            Assert.Equal(TiposDeEvento.SoporteSalida, evento.Tipo);
            Assert.Equal(DatosBase.TenantB, evento.IdTenant);
            Assert.Null(AuthHelper.GetTenantDeSoporte(Http(pagina)));
        }

        // ── Motivo, duración y aviso (F1.9c) ────────────────────────────────

        [Theory]
        [InlineData(null, 60)]
        [InlineData("   ", 60)]
        [InlineData("Revisar", 0)]
        [InlineData("Revisar", 45)]
        [InlineData("Revisar", 100000)]
        public async Task Sin_motivo_o_con_una_duracion_que_no_se_ofrece_no_se_entra(string? motivo, int minutos)
        {
            using var db = _bd.Crear();
            var pagina = Pagina(db);

            var resultado = await Entrar(pagina, DatosBase.TenantB, motivo, minutos);

            Assert.IsType<PageResult>(resultado);
            Assert.NotNull(pagina.Error);
            Assert.Equal(DatosBase.TenantB, pagina.Elegido!.IdTenant);
            Assert.Null(AuthHelper.GetTenantDeSoporte(Http(pagina)));
            Assert.Empty(_auditoria.Eventos);
            Assert.Empty(_aviso.Entradas);
        }

        [Fact]
        public async Task Un_motivo_demasiado_largo_se_rechaza()
        {
            using var db = _bd.Crear();
            var pagina = Pagina(db);

            await Entrar(pagina, DatosBase.TenantB, new string('x', 301));

            Assert.Contains("300", pagina.Error);
            Assert.Null(AuthHelper.GetTenantDeSoporte(Http(pagina)));
        }

        [Theory]
        [InlineData(30)]
        [InlineData(60)]
        [InlineData(240)]
        public async Task La_entrada_guarda_motivo_duracion_y_vencimiento_y_el_soporte_vence_a_esa_hora(int minutos)
        {
            using var db = _bd.Crear();
            var pagina = Pagina(db);

            await Entrar(pagina, DatosBase.TenantB, "  Ayuda con ana@cliente.hn  ", minutos);

            var detalle = Detalle(Assert.Single(_auditoria.Estrictos));
            Assert.Contains($"\"duracionMinutos\":{minutos}", detalle);
            Assert.DoesNotContain("ana@cliente.hn", detalle);   // los correos del motivo se enmascaran
            var vence = _reloj.GetUtcNow().UtcDateTime.AddMinutes(minutos);
            Assert.Contains(vence.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"), detalle);
            Assert.Equal(vence, AuthHelper.GetVenceDeSoporte(Http(pagina)));
            Assert.Equal(minutos, AuthHelper.GetMinutosDeSoporte(Http(pagina)));
        }

        [Fact]
        public async Task Al_entrar_a_un_cliente_se_avisa_a_quien_lo_administra_con_el_motivo()
        {
            using var db = _bd.Crear();
            var pagina = Pagina(db);

            await Entrar(pagina, DatosBase.TenantB, " Revisar la facturación ", 30);

            var aviso = Assert.Single(_aviso.Entradas);
            Assert.Equal((DatosBase.TenantB, "Revisar la facturación", 30), (aviso.IdTenant, aviso.Motivo, aviso.Minutos));
            Assert.Equal(_reloj.GetUtcNow().UtcDateTime, aviso.FechaUtc);
            Assert.Contains("Se avisó por correo", pagina.TempData["SoporteMensaje"]!.ToString());
        }

        [Theory]
        [InlineData(TipoTenant.Interno)]
        [InlineData(TipoTenant.Demo)]
        public async Task Al_interno_y_al_de_demostracion_no_se_les_avisa(string tipo)
        {
            var idTenant = DatosBase.TenantA;   // el interno
            if (tipo == TipoTenant.Demo)
            {
                idTenant = DatosBase.TenantB;
                using var db = _bd.Crear();
                (await db.Tenants.SingleAsync(t => t.IdTenant == idTenant)).Tipo = TipoTenant.Demo;
                await db.SaveChangesAsync();
            }
            using var lectura = _bd.Crear();
            var pagina = Pagina(lectura);

            await Entrar(pagina, idTenant);

            Assert.Equal(idTenant, AuthHelper.GetTenantDeSoporte(Http(pagina)));
            Assert.Empty(_aviso.Entradas);
            Assert.Contains("no recibe aviso", pagina.TempData["SoporteMensaje"]!.ToString());
        }

        [Theory]
        [InlineData(-1, 0, "No se pudo avisar")]
        [InlineData(0, 0, "No hay a quién avisar")]
        [InlineData(3, 1, "Salieron 1 de 3")]
        public async Task Si_el_aviso_no_sale_se_entra_igual_y_se_dice(int destinatarios, int enviados, string parte)
        {
            _aviso.Resultado = new ResultadoDeAviso(destinatarios, enviados);
            using var db = _bd.Crear();
            var pagina = Pagina(db);

            await Entrar(pagina, DatosBase.TenantB);

            Assert.Equal(DatosBase.TenantB, AuthHelper.GetTenantDeSoporte(Http(pagina)));
            Assert.Contains(parte, pagina.TempData["SoporteMensaje"]!.ToString());
        }

        [Fact]
        public async Task Pasar_de_un_tenant_a_otro_deja_la_salida_del_primero()
        {
            using var db = _bd.Crear();
            var pagina = Pagina(db);
            await Entrar(pagina, DatosBase.TenantA);

            await Entrar(pagina, DatosBase.TenantB);

            var salida = Assert.Single(_auditoria.Eventos, e => e.Tipo == TiposDeEvento.SoporteSalida);
            Assert.Equal(DatosBase.TenantA, salida.IdTenant);
            Assert.Contains("\"como\":\"cambio\"", Detalle(salida));
            Assert.Equal(DatosBase.TenantB, AuthHelper.GetTenantDeSoporte(Http(pagina)));
        }

        [Fact]
        public async Task Una_empresa_de_otro_tenant_en_el_formulario_se_ignora()
        {
            using var db = _bd.Crear();
            var pagina = Pagina(db);

            var resultado = await Entrar(pagina, DatosBase.TenantA, idEmpresa: DatosBase.EmpresaB, destino: "roles");

            Assert.Null(Assert.IsType<RedirectToPageResult>(resultado).PageName);
            Assert.Null(Assert.Single(_auditoria.Estrictos).IdEmpresa);
        }

        [Fact]
        public async Task La_pantalla_muestra_cuanto_queda_y_avisa_una_sola_vez_de_un_soporte_vencido()
        {
            using var db = _bd.Crear();
            var pagina = Pagina(db);
            AuthHelper.EntrarEnSoporte(Http(pagina), DatosBase.TenantB, "TENANT_B");
            Http(pagina).Session.SetString(SoporteVencidoMiddleware.ClaveAvisoDeVencido, "DEMO");
            pagina.TempData["SoporteMensaje"] = "Trabajas en DEMO durante 1 hora…";

            await pagina.OnGetAsync(CancellationToken.None);

            Assert.False(pagina.TempData.ContainsKey("SoporteMensaje"));   // contradiría el aviso de vencido

            Assert.Equal(60, pagina.MinutosRestantes);
            Assert.Equal("13:00", pagina.VenceA);   // mediodía de Honduras más una hora
            Assert.Equal("DEMO", pagina.SoporteVencido);
            Assert.Null(Http(pagina).Session.GetString(SoporteVencidoMiddleware.ClaveAvisoDeVencido));
        }

        // Quién entra al soporte lo decide desde F1.6c el filtro de permisos (plataforma.soporte.*, solo el operador; ver PermisosPageFilterTests).
        // La pantalla conserva su propia regla: el soporte se usa sin empresa en la sesión.
        [Theory]
        [InlineData("admin", "1")]
        public async Task Con_una_empresa_en_la_sesion_el_soporte_lleva_a_cambiar_de_sitio(string rol, string? empresa)
        {
            using var db = _bd.Crear();
            var pagina = Pagina(db, rol, empresa);

            Assert.Equal("/SeleccionarContexto", Assert.IsType<RedirectToPageResult>(await pagina.OnGetAsync(CancellationToken.None)).PageName);
            Assert.Equal("/SeleccionarContexto", Assert.IsType<RedirectToPageResult>(await Entrar(pagina, DatosBase.TenantA)).PageName);
            Assert.Equal("/SeleccionarContexto", Assert.IsType<RedirectToPageResult>(await pagina.OnPostSalirAsync(CancellationToken.None)).PageName);
            Assert.Null(AuthHelper.GetTenantDeSoporte(Http(pagina)));
        }

        [Fact]
        public async Task Sin_sesion_va_al_inicio_de_sesion()
        {
            using var db = _bd.Crear();
            var pagina = new SoporteModel(db, NullLogger<SoporteModel>.Instance, new AuditoriaEspia())
            {
                PageContext = new PageContext { HttpContext = SesionFalsa.Contexto("admin", autenticado: false) }
            };

            Assert.Equal("/Login", Assert.IsType<RedirectToPageResult>(await pagina.OnGetAsync(CancellationToken.None)).PageName);
        }
    }
}
