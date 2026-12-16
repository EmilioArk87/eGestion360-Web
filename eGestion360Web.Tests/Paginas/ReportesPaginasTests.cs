using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using eGestion360Web.Data;
using eGestion360Web.Models.Plataforma;
using eGestion360Web.Models.Reportes;
using eGestion360Web.Pages.Admin.ReportesComun;
using eGestion360Web.Services.Auditoria;
using eGestion360Web.Services.Derechos;
using eGestion360Web.Services.Permisos;
using eGestion360Web.Services.Reportes;
using eGestion360Web.Services.Tenancy;
using eGestion360Web.Tests.Infra;
using eGestion360Web.Tests.Services.Reportes;
using DeEmpresa = eGestion360Web.Pages.Admin.Reportes;
using DePlataforma = eGestion360Web.Pages.Admin.ReportesPlataforma;

namespace eGestion360Web.Tests.Paginas
{
    /// <summary>
    /// Pantallas de reportes (ADR-031, etapa R2d): qué permiso pide cada acción, qué ve cada quien (por tenant y por módulo contratado), y lo que
    /// la pantalla agrega sobre el servicio, que tiene sus propias pruebas (<c>GestionDeReportesTests</c>).
    /// </summary>
    public class ReportesPaginasTests : IDisposable
    {
        private const string Codigo = "psi_constancia_licencia";

        private static readonly TenantContextFijo Plataforma = new() { EsPlataforma = true };
        private static readonly TenantContextFijo TenantA = new() { IdTenant = DatosBase.TenantA, IdEmpresa = DatosBase.EmpresaA };
        private static readonly TenantContextFijo TenantB = new() { IdTenant = DatosBase.TenantB, IdEmpresa = DatosBase.EmpresaB };

        private readonly BaseDeDatosDePrueba _bd = new();
        private readonly RelojFijo _reloj = new(new DateTimeOffset(2026, 12, 13, 18, 0, 0, TimeSpan.Zero));
        private readonly List<ApplicationDbContext> _contextos = new();

        public void Dispose()
        {
            foreach (var db in _contextos) db.Dispose();
            _bd.Dispose();
        }

        private (IGestionDeReportes Reportes, RegistroDeFuentes Fuentes) Servicio(ITenantContext tenant)
        {
            var db = _bd.CrearConContexto(tenant);
            _contextos.Add(db);
            var fuentes = new RegistroDeFuentes(new[] { new FuenteConstanciaPsicologia(db) });
            return (new GestionDeReportes(db, tenant, fuentes, new ContextoAuditoriaFijo { Usuario = "admin.a", IdCuenta = 7, IdCorrelacion = "corr-1" },
                NullLogger<GestionDeReportes>.Instance, _reloj), fuentes);
        }

        /// <summary>Una petición de ese tenant: en la empresa, el módulo tiene que estar en el plan y activo; el operador en soporte no tiene empresa.</summary>
        private T Pagina<T>(ITenantContext tenant, Func<IGestionDeReportes, RegistroDeFuentes, T> crear, bool conModulo = true, bool operador = false) where T : PageModel
        {
            var (reportes, fuentes) = Servicio(tenant);
            var pagina = crear(reportes, fuentes);
            var http = operador
                ? SesionFalsa.Contexto("admin", esOperador: true)
                : SesionFalsa.Contexto("empresa_admin", tenant.IdEmpresa.ToString(), idTenant: tenant.IdTenant);
            if (tenant.IdTenant is { } idTenant)
            {
                var delPlan = new HashSet<string>(conModulo ? new[] { CodigosDeDerecho.DeModulo("psicologia") } : Array.Empty<string>());
                http.Items[EstadoDelTenantMiddleware.ClaveDerechos] = new DerechosDeLaPeticion(
                    new DerechosDelTenant(idTenant, "T", TipoTenant.Cliente, EstadoTenant.Activo, ModoDeSuspension.Lectura, null, "PLAN", delPlan, new Dictionary<string, int?>()),
                    new HashSet<string>(operador ? Array.Empty<string>() : new[] { "psicologia" }));
            }
            var accion = new ActionContext(http, new RouteData(), new ActionDescriptor());
            pagina.PageContext = new PageContext(accion) { ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary()) };
            pagina.TempData = new TempDataDictionary(http, new SinTempData());
            pagina.Url = new UrlHelper(accion);
            return pagina;
        }

        private sealed class SinTempData : ITempDataProvider
        {
            public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
            public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
        }

        private static ResultadoDeReporte Bien(ResultadoDeReporte r)
        {
            Assert.True(r.Ok, string.Join(" | ", r.Errores));
            return r;
        }

        /// <summary>El reporte global de Scriban, como lo dejaron los scripts: con su versión 4 en uso.</summary>
        private async Task<(int Reporte, int Version)> GlobalDeScriban(string plantilla = "<p>{{ paciente.nombre_completo | html.escape }}{{ if modo_guia }} GUIA{{ end }}</p>")
        {
            using var db = _bd.Crear();
            var reporte = new Reporte
            {
                Codigo = Codigo, Nombre = "Constancia de licencia", Modulo = "psicologia", FuenteDatos = ConstanciaPsicologiaDataSource.Fuente,
                TipoSalida = TiposSalidaReporte.ImpresionHtml, CreadoPor = "script_047"
            };
            db.Reportes.Add(reporte);
            await db.SaveChangesAsync();
            var version = new ReporteVersion
            {
                IdReporte = reporte.IdReporte, NumeroVersion = 4, Estado = EstadosVersionReporte.Publicada, ContenidoPlantilla = plantilla,
                MotivoCambio = "Semilla", CreadoPor = "script_047", FechaPublicacion = DateTime.UtcNow
            };
            db.ReporteVersiones.Add(version);
            await db.SaveChangesAsync();
            reporte.IdVersionActiva = version.IdVersion;
            await db.SaveChangesAsync();
            return (reporte.IdReporte, version.IdVersion);
        }

        /// <summary>Un reporte de ese tenant con su versión 1 publicada y en uso.</summary>
        private async Task<(int Reporte, int Version)> Publicado(ITenantContext tenant, string texto = "{nombre}")
        {
            var reportes = Servicio(tenant).Reportes;
            var alta = Bien(await reportes.CrearReporteAsync(new NuevoReporte(ConstanciaPsicologiaDataSource.Fuente, "Constancia propia", null)));
            var guardado = Bien(await reportes.GuardarBorradorAsync(alta.IdReporte!.Value, PlantillaDePrueba.ConTexto(texto), alta.Huella));
            var publicada = Bien(await reportes.PublicarAsync(alta.IdReporte.Value, guardado.Huella, "Primera"));
            return (alta.IdReporte.Value, publicada.IdVersion!.Value);
        }

        // ── Permisos (RP14) ─────────────────────────────────────────────────

        public static TheoryData<string, string, string> PermisosPorAccion => new()
        {
            { "IndexModel", "OnGetAsync", "ver" },
            { "VersionModel", "OnGetAsync", "ver" },
            { "CompararModel", "OnGetAsync", "ver" },
            { "DetalleModel", "OnGetAsync", "ver" },
            { "DetalleModel", "OnPostBorradorAsync", "editar" },
            { "DetalleModel", "OnPostDescartarAsync", "editar" },
            { "DetalleModel", "OnPostPublicarAsync", "publicar" },
            { "DetalleModel", "OnPostRevertirAsync", "publicar" },
            { "DetalleModel", "OnPostArchivarAsync", "publicar" },
            { "DetalleModel", "OnPostEstadoAsync", "publicar" },
            { "NuevoModel", "OnGet", "editar" },
            { "NuevoModel", "OnPostAsync", "editar" },
            { "DisenarModel", "OnGetAsync", "editar" },
            { "DisenarModel", "OnGetSigo", "editar" },
            { "DisenarModel", "OnPostGuardarAsync", "editar" },
            { "DisenarModel", "OnPostValidarAsync", "editar" },
        };

        private static readonly (string Espacio, string Prefijo)[] Areas =
        {
            (typeof(DeEmpresa.IndexModel).Namespace!, "administracion"), (typeof(DePlataforma.IndexModel).Namespace!, "plataforma"),
        };

        [Theory]
        [MemberData(nameof(PermisosPorAccion))]
        public void Cada_accion_pide_su_permiso_en_las_dos_areas(string pagina, string handler, string permiso)
        {
            foreach (var (espacio, prefijo) in Areas)
            {
                var tipo = typeof(DeEmpresa.IndexModel).Assembly.GetType($"{espacio}.{pagina}", throwOnError: true)!;
                Assert.Equal($"{prefijo}.reportes.{permiso}", RequisitoDePagina.De(tipo, tipo.GetMethod(handler)!).Codigo);
            }
        }

        [Fact]
        public void La_lista_de_acciones_revisadas_esta_completa_en_las_dos_areas()
        {
            // Una acción nueva obliga a decidir su permiso en la tabla de arriba.
            var revisadas = PermisosPorAccion.Select(f => $"{f[0]}.{f[1]}").Order(StringComparer.Ordinal).ToList();
            foreach (var (espacio, _) in Areas)
                Assert.Equal(revisadas, typeof(DeEmpresa.IndexModel).Assembly.GetTypes().Where(t => t.Namespace == espacio && typeof(PageModel).IsAssignableFrom(t))
                    .SelectMany(t => t.GetMethods().Where(m => m.Name.StartsWith("OnGet") || m.Name.StartsWith("OnPost")).Select(m => $"{t.Name}.{m.Name}"))
                    .Order(StringComparer.Ordinal));
        }

        // ── Lista ───────────────────────────────────────────────────────────

        [Fact]
        public async Task La_empresa_ve_los_suyos_y_los_globales_y_nunca_los_de_otra()
        {
            var global = await GlobalDeScriban();
            var propio = await Publicado(TenantA);
            await Publicado(TenantB);

            var empresa = Pagina(TenantA, (r, f) => new DeEmpresa.IndexModel(r, f));
            await empresa.OnGetAsync(default);
            Assert.Equal(new[] { propio.Reporte }, empresa.Propios.Select(r => r.IdReporte));
            Assert.Equal(new[] { global.Reporte }, empresa.DeLaPlataforma.Select(r => r.IdReporte));

            var plataforma = Pagina(Plataforma, (r, f) => new DePlataforma.IndexModel(r, f), operador: true);
            await plataforma.OnGetAsync(default);
            Assert.Equal(new[] { global.Reporte }, plataforma.Propios.Select(r => r.IdReporte));
            Assert.Empty(plataforma.DeLaPlataforma);
        }

        [Fact]
        public async Task La_lista_dice_con_cual_se_imprime_y_una_personalizacion_sin_publicar_o_desactivada_no_cuenta()
        {
            var global = await GlobalDeScriban();
            var reportes = Servicio(TenantA).Reportes;

            async Task<bool> UsaLaSuya()
            {
                var pagina = Pagina(TenantA, (r, f) => new DeEmpresa.IndexModel(r, f));
                await pagina.OnGetAsync(default);
                return pagina.UsaSuPersonalizacion(Assert.Single(pagina.DeLaPlataforma));
            }

            Assert.False(await UsaLaSuya());
            var borrador = Bien(await reportes.CrearBorradorAsync(global.Reporte));
            Assert.False(await UsaLaSuya());
            var guardado = Bien(await reportes.GuardarBorradorAsync(borrador.IdReporte!.Value, PlantillaDePrueba.ConTexto("{nombre}"), borrador.Huella));
            Bien(await reportes.PublicarAsync(borrador.IdReporte.Value, guardado.Huella, "La nuestra"));
            Assert.True(await UsaLaSuya());
            Bien(await reportes.CambiarEstadoAsync(borrador.IdReporte.Value, activo: false, null));
            Assert.False(await UsaLaSuya());
        }

        // ── Módulos contratados ─────────────────────────────────────────────

        [Fact]
        public async Task Sin_el_modulo_no_se_ve_ni_se_abre_ni_se_crea_nada_suyo()
        {
            var propio = await Publicado(TenantA);

            var lista = Pagina(TenantA, (r, f) => new DeEmpresa.IndexModel(r, f), conModulo: false);
            await lista.OnGetAsync(default);
            Assert.Empty(lista.Propios);

            var detalle = Pagina(TenantA, (r, f) => new DeEmpresa.DetalleModel(r, f) { Id = propio.Reporte }, conModulo: false);
            Assert.IsType<NotFoundResult>(await detalle.OnGetAsync(default));
            Assert.IsType<NotFoundResult>(await detalle.OnPostBorradorAsync(default));
            Assert.IsType<NotFoundResult>(await detalle.OnPostEstadoAsync(false, null, default));
            Assert.IsType<NotFoundResult>(await Pagina(TenantA, (r, f) => new DeEmpresa.DisenarModel(r, f) { Id = propio.Reporte }, conModulo: false).OnGetAsync(default));
            Assert.IsType<NotFoundResult>(await Pagina(TenantA, (r, f) => new DeEmpresa.CompararModel(r, f) { Id = propio.Reporte }, conModulo: false).OnGetAsync(default));
            Assert.IsType<NotFoundResult>(await Version(TenantA, propio, conModulo: false).OnGetAsync(default));

            var alta = Pagina(TenantA, (r, f) => new DeEmpresa.NuevoModel(r, f) { Fuente = ConstanciaPsicologiaDataSource.Fuente, Nombre = "A mano" }, conModulo: false);
            Assert.Empty(alta.FuentesDisponibles);
            Assert.IsType<PageResult>(await alta.OnPostAsync(default));
            Assert.NotEmpty(alta.Errores);

            using var db = _bd.Crear();
            Assert.True((await db.Reportes.SingleAsync()).Activo);
            Assert.Equal(1, await db.ReporteVersiones.CountAsync());
        }

        [Theory]
        [InlineData(true, 1)]
        [InlineData(false, 0)]
        public async Task El_operador_en_soporte_ve_los_de_los_modulos_del_plan_del_suscriptor(bool conModulo, int cuantos)
        {
            await Publicado(TenantA);
            var lista = Pagina(new TenantContextFijo { IdTenant = DatosBase.TenantA }, (r, f) => new DeEmpresa.IndexModel(r, f), conModulo, operador: true);
            await lista.OnGetAsync(default);
            Assert.Equal(cuantos, lista.Propios.Count);
        }

        // ── Alta y detalle ──────────────────────────────────────────────────

        [Fact]
        public async Task El_alta_lleva_al_disenador_y_un_error_conserva_lo_escrito()
        {
            var alta = Pagina(TenantA, (r, f) => new DeEmpresa.NuevoModel(r, f) { Fuente = ConstanciaPsicologiaDataSource.Fuente, Nombre = "Recibo" });
            var ir = Assert.IsType<RedirectToPageResult>(await alta.OnPostAsync(default));
            Assert.Equal("Disenar", ir.PageName);
            Assert.IsType<PageResult>(await Pagina(TenantA, (r, f) => new DeEmpresa.DisenarModel(r, f) { Id = (int)ir.RouteValues!["id"]! }).OnGetAsync(default));

            var mala = Pagina(TenantA, (r, f) => new DeEmpresa.NuevoModel(r, f) { Fuente = "no.existe", Nombre = "Otro" });
            Assert.IsType<PageResult>(await mala.OnPostAsync(default));
            Assert.NotEmpty(mala.Errores);
            Assert.Equal("Otro", mala.Nombre);
        }

        [Fact]
        public async Task Personalizar_un_global_abre_el_disenador_y_la_segunda_vez_lleva_al_que_ya_existe()
        {
            var global = await GlobalDeScriban();

            var primera = Assert.IsType<RedirectToPageResult>(await Pagina(TenantA, (r, f) => new DeEmpresa.DetalleModel(r, f) { Id = global.Reporte }).OnPostBorradorAsync(default));
            Assert.Equal("Disenar", primera.PageName);
            var propio = (int)primera.RouteValues!["id"]!;
            Assert.NotEqual(global.Reporte, propio);

            var otra = Pagina(TenantA, (r, f) => new DeEmpresa.DetalleModel(r, f) { Id = global.Reporte });
            var segunda = Assert.IsType<RedirectToPageResult>(await otra.OnPostBorradorAsync(default));
            Assert.Equal(("Detalle", propio), (segunda.PageName, (int)segunda.RouteValues!["id"]!));
            Assert.Contains("ya tiene su propia versión", (string)otra.TempData[PaginaDeReportes.ClaveDelMensaje]!);

            // Desde la empresa, el global se ve pero sus acciones no lo tocan.
            var detalle = Pagina(TenantA, (r, f) => new DeEmpresa.DetalleModel(r, f) { Id = global.Reporte });
            Assert.IsType<PageResult>(await detalle.OnPostEstadoAsync(false, null, default));
            Assert.Contains(detalle.Errores, e => e.Contains("es de la plataforma"));
            Assert.Null(detalle.Borrador);
            using var db = _bd.Crear();
            Assert.True((await db.Reportes.SingleAsync(r => r.IdReporte == global.Reporte)).Activo);
        }

        [Fact]
        public async Task Publicar_con_una_huella_vieja_no_publica_y_conserva_el_motivo()
        {
            var reportes = Servicio(TenantA).Reportes;
            var alta = Bien(await reportes.CrearReporteAsync(new NuevoReporte(ConstanciaPsicologiaDataSource.Fuente, "Recibo", null)));
            var guardado = Bien(await reportes.GuardarBorradorAsync(alta.IdReporte!.Value, PlantillaDePrueba.ConTexto("{nombre}"), alta.Huella));

            var vieja = Pagina(TenantA, (r, f) => new DeEmpresa.DetalleModel(r, f) { Id = alta.IdReporte.Value });
            Assert.IsType<PageResult>(await vieja.OnPostPublicarAsync(alta.Huella, "Porque sí", default));
            Assert.NotEmpty(vieja.Errores);
            Assert.Equal(("Porque sí", guardado.Huella), (vieja.MotivoDePublicar, vieja.Borrador!.Huella));
            Assert.Null(vieja.EnUso);

            var buena = Pagina(TenantA, (r, f) => new DeEmpresa.DetalleModel(r, f) { Id = alta.IdReporte.Value });
            Assert.IsType<RedirectToPageResult>(await buena.OnPostPublicarAsync(guardado.Huella, "Porque sí", default));
            Assert.NotNull(buena.TempData[PaginaDeReportes.ClaveDelMensaje]);
        }

        // ── Diseñador ───────────────────────────────────────────────────────

        private static (bool Ok, string[] Errores, string? Huella) Leer(IActionResult resultado)
        {
            using var json = JsonDocument.Parse(JsonSerializer.Serialize(Assert.IsType<JsonResult>(resultado).Value));
            return (json.RootElement.GetProperty("ok").GetBoolean(), json.RootElement.GetProperty("errores").EnumerateArray().Select(e => e.GetString()!).ToArray(),
                json.RootElement.GetProperty("huella").GetString());
        }

        [Fact]
        public async Task El_disenador_guarda_por_datos_y_validar_no_guarda()
        {
            var alta = Bien(await Servicio(TenantA).Reportes.CrearReporteAsync(new NuevoReporte(ConstanciaPsicologiaDataSource.Fuente, "Recibo", null)));
            DeEmpresa.DisenarModel Disenar(ITenantContext quien) => Pagina(quien, (r, f) => new DeEmpresa.DisenarModel(r, f) { Id = alta.IdReporte!.Value });

            Assert.True(Leer(await Disenar(TenantA).OnPostValidarAsync(PlantillaDePrueba.ConTexto("{nombre}"), default)).Ok);
            Assert.Contains(Leer(await Disenar(TenantA).OnPostValidarAsync(PlantillaDePrueba.ConTexto("{apellido}"), default)).Errores, e => e.Contains("apellido"));
            using (var db = _bd.Crear()) Assert.Equal(PlantillaPdfme.HojaCartaEnBlanco, (await db.ReporteVersiones.SingleAsync()).ContenidoPlantilla);

            var bien = Leer(await Disenar(TenantA).OnPostGuardarAsync(PlantillaDePrueba.ConTexto("{nombre}"), alta.Huella, default));
            Assert.True(bien.Ok);
            Assert.NotEqual(alta.Huella, bien.Huella);

            // Otra pestaña con la huella de antes no pisa lo guardado, y la otra empresa ni lo encuentra.
            Assert.False(Leer(await Disenar(TenantA).OnPostGuardarAsync(PlantillaDePrueba.ConTexto("{dni}"), alta.Huella, default)).Ok);
            Assert.False(Leer(await Disenar(TenantB).OnPostGuardarAsync(PlantillaDePrueba.ConTexto("{dni}"), bien.Huella, default)).Ok);
            Assert.False(Leer(await Disenar(TenantB).OnPostValidarAsync(PlantillaDePrueba.ConTexto("{dni}"), default)).Ok);
            using (var db = _bd.Crear()) Assert.Contains("{nombre}", (await db.ReporteVersiones.SingleAsync()).ContenidoPlantilla);
        }

        [Fact]
        public async Task Sin_borrador_o_sobre_un_global_el_disenador_devuelve_al_detalle()
        {
            var global = await GlobalDeScriban();
            var propio = await Publicado(TenantA);
            foreach (var id in new[] { global.Reporte, propio.Reporte })
            {
                var pagina = Pagina(TenantA, (r, f) => new DeEmpresa.DisenarModel(r, f) { Id = id });
                Assert.Equal("Detalle", Assert.IsType<RedirectToPageResult>(await pagina.OnGetAsync(default)).PageName);
                Assert.NotNull(pagina.TempData[PaginaDeReportes.ClaveDelMensaje]);
            }
        }

        [Fact]
        public async Task Los_datos_del_disenador_caben_en_un_script_sin_cerrarlo_y_traen_los_campos_y_las_letras()
        {
            var alta = Bien(await Servicio(TenantA).Reportes.CrearReporteAsync(new NuevoReporte(ConstanciaPsicologiaDataSource.Fuente, "Recibo", null)));
            var (reportes, fuentes) = Servicio(TenantA);
            Bien(await reportes.GuardarBorradorAsync(alta.IdReporte!.Value, PlantillaDePrueba.ConTexto("</script><script>alert(1)</script>"), alta.Huella));

            var pagina = Pagina(TenantA, (r, f) => new DeEmpresa.DisenarModel(r, f) { Id = alta.IdReporte.Value });
            Assert.IsType<PageResult>(await pagina.OnGetAsync(default));
            var texto = DatosDelDisenador.De(pagina.Borrador, pagina.Fuente, pagina.Url, conHuella: true).Json().ToString()!;

            Assert.DoesNotContain("<", texto);
            using var json = JsonDocument.Parse(texto);
            Assert.Equal(pagina.Borrador.Contenido, json.RootElement.GetProperty("plantilla").GetString());
            Assert.Equal(pagina.Borrador.Huella, json.RootElement.GetProperty("huella").GetString());
            Assert.Equal(PlantillaPdfme.PrefijoGuia, json.RootElement.GetProperty("prefijoGuia").GetString());
            Assert.Equal(fuentes.Todas[0].Campos.Select(c => c.Nombre), json.RootElement.GetProperty("campos").EnumerateArray().Select(c => c.GetProperty("nombre").GetString()));
            Assert.Equal("/lib/pdfme/fuentes/Arimo-Regular.ttf", json.RootElement.GetProperty("letras").GetProperty("Arimo").GetString());
        }

        // ── Ver una versión y comparar ──────────────────────────────────────

        private DeEmpresa.VersionModel Version(ITenantContext quien, (int Reporte, int Version) cual, bool guia = false, bool conModulo = true)
            => Pagina(quien, (r, f) => new DeEmpresa.VersionModel(r, f, NullLogger<DeEmpresa.VersionModel>.Instance) { Id = cual.Reporte, IdVersion = cual.Version, Guia = guia }, conModulo);

        [Fact]
        public async Task Una_version_del_formato_anterior_sale_con_datos_inventados_con_o_sin_guia()
        {
            var global = await GlobalDeScriban();

            var sin = Version(TenantA, global);
            Assert.IsType<PageResult>(await sin.OnGetAsync(default));
            Assert.Null(sin.Datos);
            Assert.Contains("<p>Carlos Mejía Ávila</p>", System.Net.WebUtility.HtmlDecode(sin.Hoja));

            var con = Version(TenantA, global, guia: true);
            await con.OnGetAsync(default);
            Assert.Contains("GUIA", con.Hoja);
        }

        [Fact]
        public async Task Una_version_que_no_se_puede_armar_se_explica_sin_fallar()
        {
            var pagina = Version(TenantA, await GlobalDeScriban("{{ if }}"));
            Assert.IsType<PageResult>(await pagina.OnGetAsync(default));
            Assert.Null(pagina.Hoja);
            Assert.Null(pagina.Datos);
        }

        [Fact]
        public async Task Una_version_del_disenador_va_al_navegador_sin_huella_y_la_de_otro_reporte_o_empresa_no_existe()
        {
            var global = await GlobalDeScriban();
            var propio = await Publicado(TenantA);

            var pagina = Version(TenantA, propio);
            Assert.IsType<PageResult>(await pagina.OnGetAsync(default));
            Assert.Null(pagina.Datos!.Huella);
            Assert.Contains("{nombre}", pagina.Datos.Plantilla);

            Assert.IsType<NotFoundResult>(await Version(TenantB, propio).OnGetAsync(default));
            Assert.IsType<NotFoundResult>(await Version(TenantA, (propio.Reporte, global.Version)).OnGetAsync(default));
        }

        [Fact]
        public async Task Comparar_empieza_con_la_version_en_uso_y_el_borrador()
        {
            var propio = await Publicado(TenantA);
            var reportes = Servicio(TenantA).Reportes;
            var borrador = Bien(await reportes.CrearBorradorAsync(propio.Reporte));
            Bien(await reportes.GuardarBorradorAsync(propio.Reporte, PlantillaDePrueba.ConTexto("{dni}"), borrador.Huella));

            var pagina = Pagina(TenantA, (r, f) => new DeEmpresa.CompararModel(r, f) { Id = propio.Reporte });
            Assert.IsType<PageResult>(await pagina.OnGetAsync(default));

            Assert.Equal((propio.Version, borrador.IdVersion), (pagina.VersionAntes!.IdVersion, (int?)pagina.VersionDespues!.IdVersion));
            var cambio = Assert.Single(pagina.Cambios!);
            Assert.Equal(new CambioDePropiedad("Contenido", "{nombre}", "{dni}"), Assert.Single(cambio.Detalle));
        }

        [Fact]
        public async Task Una_personalizacion_se_compara_tambien_con_el_global_y_el_formato_anterior_no_se_compara_por_elementos()
        {
            var global = await GlobalDeScriban();
            var personal = Bien(await Servicio(TenantA).Reportes.CrearBorradorAsync(global.Reporte));

            var pagina = Pagina(TenantA, (r, f) => new DeEmpresa.CompararModel(r, f) { Id = personal.IdReporte!.Value });
            Assert.IsType<PageResult>(await pagina.OnGetAsync(default));

            Assert.Equal((global.Reporte, global.Version), (pagina.VersionAntes!.IdReporte, pagina.VersionAntes.IdVersion));
            Assert.Contains("plataforma", pagina.VersionAntes.Etiqueta);
            Assert.Null(pagina.Cambios);

            // Con una sola versión no hay nada que comparar.
            var propio = await Publicado(TenantA);
            var sola = Pagina(TenantA, (r, f) => new DeEmpresa.CompararModel(r, f) { Id = propio.Reporte });
            await sola.OnGetAsync(default);
            Assert.Null(sola.VersionAntes);
        }

        // ── Textos ──────────────────────────────────────────────────────────

        [Fact]
        public void Ningun_codigo_interno_se_muestra_sin_traducir()
        {
            static IEnumerable<string> Constantes(Type tipo) => tipo.GetFields(BindingFlags.Public | BindingFlags.Static).Where(c => c.IsLiteral).Select(c => (string)c.GetRawConstantValue()!);

            Assert.All(Constantes(typeof(AccionesBitacoraReporte)), a => Assert.NotEqual(a, PaginaDeReportes.NombreDeLaAccion(a)));
            Assert.All(Constantes(typeof(EstadosVersionReporte)), e => Assert.NotEqual(e, PaginaDeReportes.NombreDelEstado(e)));
            Assert.Equal("13/12/2026 12:00", PaginaDeReportes.Fecha(new DateTime(2026, 12, 13, 18, 0, 0, DateTimeKind.Utc)));
            Assert.NotEqual("psicologia", PaginaDeReportes.NombreDelModulo("psicologia"));
        }
    }
}
