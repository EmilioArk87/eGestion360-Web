using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using eGestion360Web.Data;
using eGestion360Web.Models.Psicologia;
using eGestion360Web.Models.Reportes;
using eGestion360Web.Services.Permisos;
using eGestion360Web.Services.Psicologia;
using eGestion360Web.Services.Reportes;
using eGestion360Web.Services.Tenancy;
using eGestion360Web.Tests.Infra;
using eGestion360Web.Tests.Services.Reportes;
using DeReportes = eGestion360Web.Pages.Reportes;
using DeConstancias = eGestion360Web.Pages.Psicologia.Constancias;
using DePacientes = eGestion360Web.Pages.Psicologia.Pacientes;

namespace eGestion360Web.Tests.Paginas
{
    /// <summary>
    /// Imprimir con un reporte publicado (ADR-031, etapa R2e): la página genérica, la de la constancia y el menú del expediente. Las reglas son
    /// las de la fuente: empresa de la sesión, anuladas, formato de cada tipo y registro de la impresión (datos inventados).
    /// </summary>
    public class ImprimirReporteTests : IDisposable
    {
        private const string DelFormato = PlantillasConstancia.CodigoReporteLicenciaConducir;
        private const string General = "emp_constancia_general";
        private const string Scriban = "<p>{{ paciente.nombre_completo | html.escape }}{{ if modo_guia }} GUIA{{ end }}</p>";

        private readonly BaseDeDatosDePrueba _bd = new();
        private readonly RelojFijo _reloj = new(new DateTimeOffset(2026, 12, 18, 18, 0, 0, TimeSpan.Zero));
        private readonly List<ApplicationDbContext> _contextos = new();

        public void Dispose()
        {
            foreach (var db in _contextos) db.Dispose();
            _bd.Dispose();
        }

        // ── Piezas ───────────────────────────────────────────────────────────

        private Task<int> Constancia(string? plantilla = PlantillasConstancia.LicenciaConducir)
            => FuenteConstanciaPsicologiaTests.EmitirAsync(_bd, _reloj, plantilla: plantilla);

        private ApplicationDbContext Contexto()
        {
            var db = _bd.CrearComo(DatosBase.TenantA);
            _contextos.Add(db);
            return db;
        }

        private MotorReportesService Motor(ApplicationDbContext db)
            => new(db, new TenantContextFijo { IdTenant = DatosBase.TenantA, IdEmpresa = DatosBase.EmpresaA }, new MemoryCache(new MemoryCacheOptions()),
                _reloj, NullLogger<MotorReportesService>.Instance);

        /// <summary>Un reporte publicado de constancias: con el diseñador (pdfme) o de Scriban.</summary>
        private async Task<int> Publicar(string codigo, bool pdfme = true, int? idTenant = null, string? contenido = null, int numero = 5)
        {
            using var db = _bd.Crear();
            var reporte = new Reporte
            {
                IdTenant = idTenant, Codigo = codigo, Nombre = "Reporte " + codigo, Modulo = "psicologia", FuenteDatos = ConstanciaPsicologiaDataSource.Fuente,
                TipoSalida = TiposSalidaReporte.ImpresionHtml, CreadoPor = "prueba", FechaCreacion = _reloj.GetUtcNow().UtcDateTime
            };
            db.Reportes.Add(reporte);
            await db.SaveChangesAsync();
            var version = new ReporteVersion
            {
                IdReporte = reporte.IdReporte, IdTenant = idTenant, NumeroVersion = numero, Estado = EstadosVersionReporte.Publicada,
                ContenidoPlantilla = contenido ?? (pdfme ? PlantillaDePrueba.Version5() : Scriban),
                ConfiguracionJson = pdfme ? MotorDePlantilla.ConfiguracionPdfme : null,
                CreadoPor = "prueba", FechaCreacion = reporte.FechaCreacion, FechaPublicacion = reporte.FechaCreacion
            };
            db.ReporteVersiones.Add(version);
            await db.SaveChangesAsync();
            reporte.IdVersionActiva = version.IdVersion;
            await db.SaveChangesAsync();
            return version.IdVersion;
        }

        private static T Preparar<T>(T pagina, HttpContext? http = null) where T : PageModel
        {
            http ??= SesionFalsa.Contexto("empresa_user", DatosBase.EmpresaA.ToString(), idTenant: DatosBase.TenantA);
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

        private DeReportes.ImprimirModel PaginaDeReporte(string? reporte, long id, HttpContext? http = null)
        {
            var db = Contexto();
            var pagina = new DeReportes.ImprimirModel(Motor(db), new RegistroDeFuentes(new[] { new FuenteConstanciaPsicologia(db) }),
                NullLogger<DeReportes.ImprimirModel>.Instance) { Reporte = reporte, Id = id };
            return Preparar(pagina, http);
        }

        private DeConstancias.ImprimirModel PaginaDeConstancia()
        {
            var db = Contexto();
            var motor = Motor(db);
            return Preparar(new DeConstancias.ImprimirModel(new FuenteConstanciaPsicologia(db),
                new ConstanciaService(db, _reloj, NullLogger<ConstanciaService>.Instance, motor), motor, NullLogger<DeConstancias.ImprimirModel>.Instance));
        }

        private async Task<(List<Impresion> Impresiones, List<ReporteEjecucion> Ejecuciones)> Anotado()
        {
            using var db = _bd.Crear();
            return (await db.ImpresionesPsicologia.ToListAsync(), await db.ReporteEjecuciones.ToListAsync());
        }

        // ── /Reportes/Imprimir ───────────────────────────────────────────────

        [Fact]
        public async Task Con_una_version_del_disenador_entrega_la_plantilla_y_los_datos_al_navegador()
        {
            var id = await Constancia();
            await Publicar(DelFormato);

            var pagina = PaginaDeReporte(DelFormato, id);
            Assert.Equal("psicologia.documentos.imprimir", await pagina.PermisoDeLoPedidoAsync(default));
            Assert.IsType<PageResult>(await pagina.OnGetAsync());

            Assert.Null(pagina.Impedimento);
            Assert.Null(pagina.Hoja);
            Assert.True(pagina.TieneGuia);
            Assert.Equal(5, pagina.NumeroDeVersion);
            var visor = pagina.Visor!;
            Assert.Equal(("Carlos Mejía", "0501-1998-00412", false, false), (visor.Datos.Valores["nombre"], visor.Datos.Valores["dni"], visor.Guia, visor.Imprimir));
            Assert.Equal(PlantillaDePrueba.Version5(), visor.Datos.Plantilla);
            Assert.EndsWith("/lib/pdfme/fuentes/Arimo-Regular.ttf", visor.Datos.Letras["Arimo"]);
            using var json = new StringWriter();
            visor.Datos.Json().WriteTo(json, System.Text.Encodings.Web.HtmlEncoder.Default);
            Assert.DoesNotContain("<", json.ToString());   // va dentro de un <script>
        }

        [Fact]
        public async Task Con_una_version_de_Scriban_la_hoja_sale_del_servidor_y_la_guia_solo_en_la_de_prueba()
        {
            var id = await Constancia();
            await Publicar(General, pdfme: false, idTenant: DatosBase.TenantA);

            var pagina = PaginaDeReporte(General, id);
            await pagina.OnGetAsync();
            Assert.Equal("<p>Carlos Mej&#237;a</p>", pagina.Hoja);
            Assert.Null(pagina.Visor);
            Assert.True(pagina.EsPersonalizado && pagina.TieneGuia);

            var prueba = PaginaDeReporte(General, id);
            prueba.Guia = true;
            await prueba.OnGetAsync();
            Assert.Contains(" GUIA", prueba.Hoja);
        }

        [Fact]
        public async Task Sin_reporte_o_sin_el_registro_en_esta_empresa_no_hay_nada_que_mostrar_ni_que_anotar()
        {
            var id = await Constancia();
            var version = await Publicar(DelFormato);

            foreach (var codigo in new[] { null, "", "no_existe" })
            {
                var pagina = PaginaDeReporte(codigo, id);
                Assert.Null(await pagina.PermisoDeLoPedidoAsync(default));
                Assert.IsType<NotFoundResult>(await pagina.OnGetAsync());
            }
            Assert.IsType<NotFoundResult>(await PaginaDeReporte(DelFormato, id + 999).OnGetAsync());
            // La sesión de otra empresa del mismo tenant: la constancia no es suya.
            var otra = SesionFalsa.Contexto("empresa_user", DatosBase.EmpresaA2.ToString(), idTenant: DatosBase.TenantA);
            Assert.IsType<NotFoundResult>(await PaginaDeReporte(DelFormato, id, otra).OnGetAsync());
            Assert.IsType<NotFoundResult>(await PaginaDeReporte(DelFormato, id, otra).OnPostRegistrarAsync(version));

            var (impresiones, ejecuciones) = await Anotado();
            Assert.Empty(impresiones);
            Assert.Empty(ejecuciones);
        }

        [Fact]
        public async Task Una_constancia_anulada_no_se_imprime_con_ningun_reporte()
        {
            var id = await Constancia();
            var version = await Publicar(DelFormato);
            await Publicar(General);
            using (var db = Contexto())
                Assert.True((await new ConstanciaService(db, _reloj, NullLogger<ConstanciaService>.Instance).AnularAsync(DatosBase.EmpresaA, id, "Datos equivocados", "psi.ana")).Ok);

            var pagina = PaginaDeReporte(DelFormato, id);
            await pagina.OnGetAsync();
            Assert.Contains("está anulada", pagina.Impedimento);
            Assert.Null(pagina.Visor);
            Assert.Empty(pagina.Otros.Reportes);

            var post = PaginaDeReporte(DelFormato, id);
            var respuesta = Assert.IsType<RedirectToPageResult>(await post.OnPostRegistrarAsync(version));
            Assert.False(respuesta.RouteValues!.ContainsKey("imprimir"));
            Assert.Contains("está anulada", (string)post.TempData["ImprimirError"]!);
            var (impresiones, ejecuciones) = await Anotado();
            Assert.Empty(impresiones);
            Assert.Empty(ejecuciones);
        }

        [Fact]
        public async Task El_reporte_de_un_formato_no_imprime_una_constancia_de_otro_tipo_y_los_demas_si()
        {
            var id = await Constancia(plantilla: null);
            var delFormato = await Publicar(DelFormato);
            await Publicar(General);

            var pagina = PaginaDeReporte(DelFormato, id);
            await pagina.OnGetAsync();
            Assert.Contains("otro tipo", pagina.Impedimento);
            Assert.Null(pagina.Visor);
            Assert.Equal(General, Assert.Single(pagina.Otros.Reportes).Codigo);
            await PaginaDeReporte(DelFormato, id).OnPostRegistrarAsync(delFormato);
            Assert.Empty((await Anotado()).Ejecuciones);

            var general = PaginaDeReporte(General, id);
            await general.OnGetAsync();
            Assert.Null(general.Impedimento);
            Assert.Empty(general.Otros.Reportes);   // el del formato no se ofrece para esta constancia
        }

        [Fact]
        public async Task Imprimir_deja_la_ejecucion_y_la_impresion_con_la_version_que_se_veia()
        {
            var id = await Constancia();
            var version = await Publicar(General);

            var pagina = PaginaDeReporte(General, id);
            var respuesta = Assert.IsType<RedirectToPageResult>(await pagina.OnPostRegistrarAsync(version));
            Assert.Equal((General, (long)id, true), (respuesta.RouteValues!["reporte"], respuesta.RouteValues["id"], respuesta.RouteValues["imprimir"]));

            var (impresiones, ejecuciones) = await Anotado();
            var i = Assert.Single(impresiones);
            Assert.Equal((id, General, "5", TamanosPapel.Carta, DatosBase.EmpresaA), (i.IdConstancia, i.Plantilla, i.VersionPlantilla, i.TamanoPapel, i.IdEmpresa));
            var e = Assert.Single(ejecuciones);
            Assert.Equal((General, 5, version, ConstanciaPsicologiaDataSource.EntidadOrigen, (long)id, DatosBase.EmpresaA, DatosBase.TenantA),
                (e.CodigoReporte, e.NumeroVersion, e.IdVersion, e.EntidadOrigen, e.IdRegistroOrigen, e.IdEmpresa, e.IdTenant));
        }

        [Fact]
        public async Task Si_la_version_cambio_mientras_se_miraba_no_se_anota_nada()
        {
            var id = await Constancia();
            var version = await Publicar(General);

            var pagina = PaginaDeReporte(General, id);
            var respuesta = Assert.IsType<RedirectToPageResult>(await pagina.OnPostRegistrarAsync(version - 1));

            Assert.False(respuesta.RouteValues!.ContainsKey("imprimir"));
            Assert.Contains("cambió", (string)pagina.TempData["ImprimirError"]!);
            Assert.Empty((await Anotado()).Ejecuciones);
        }

        // ── La página de la constancia ───────────────────────────────────────

        [Fact]
        public async Task La_constancia_usa_la_version_del_disenador_y_ofrece_los_otros_formatos()
        {
            var id = await Constancia();
            var version = await Publicar(DelFormato);
            await Publicar(General);

            var pagina = PaginaDeConstancia();
            Assert.IsType<PageResult>(await pagina.OnGetAsync(id));
            Assert.NotNull(pagina.Visor);
            Assert.Null(pagina.HojaDelMotor);
            Assert.Equal((5, version, true), (pagina.VersionDelMotor, pagina.IdVersionDelMotor, pagina.TieneGuia));
            Assert.Equal(General, Assert.Single(pagina.Otros.Reportes).Codigo);

            await PaginaDeConstancia().OnPostRegistrarAsync(id, version);
            var (impresiones, ejecuciones) = await Anotado();
            Assert.Equal((PlantillasConstancia.LicenciaConducir, "5"), (impresiones.Single().Plantilla, impresiones.Single().VersionPlantilla));
            Assert.Equal(DelFormato, ejecuciones.Single().CodigoReporte);
        }

        [Fact]
        public async Task La_hoja_de_respaldo_es_la_de_la_aplicacion_y_queda_anotada_como_tal()
        {
            var id = await Constancia();
            await Publicar(DelFormato);

            var pagina = PaginaDeConstancia();
            pagina.Respaldo = true;
            await pagina.OnGetAsync(id);
            Assert.Null(pagina.Visor);
            Assert.Null(pagina.VersionDelMotor);
            Assert.NotNull(pagina.Texto);

            var post = PaginaDeConstancia();
            post.Respaldo = true;
            var respuesta = Assert.IsType<RedirectToPageResult>(await post.OnPostRegistrarAsync(id));
            Assert.Equal(true, respuesta.RouteValues!["respaldo"]);
            var (impresiones, ejecuciones) = await Anotado();
            Assert.Equal(PlantillasConstancia.Todas[0].Version, impresiones.Single().VersionPlantilla);
            Assert.Empty(ejecuciones);
        }

        // ── El menú del expediente ───────────────────────────────────────────

        [Theory]
        [InlineData(true, 1)]
        [InlineData(false, 0)]
        public async Task El_expediente_ofrece_Imprimir_con_solo_a_quien_puede_imprimir(bool puede, int opciones)
        {
            var id = await Constancia();
            await Publicar(DelFormato);
            await Publicar(General);
            int paciente;
            using (var db = _bd.Crear()) paciente = (await db.Constancias.SingleAsync(c => c.IdConstancia == id)).IdPaciente;

            var contexto = Contexto();
            var http = SesionFalsa.Contexto("empresa_user", DatosBase.EmpresaA.ToString(), idTenant: DatosBase.TenantA);
            var permisos = new List<string> { "psicologia.pacientes.ver", "psicologia.constancias.ver" };
            if (puede) permisos.Add("psicologia.documentos.imprimir");
            http.Items[PermisosPageFilter.ClavePermisosEfectivos] = new PermisosEfectivos(permisos.ToHashSet());
            var pagina = Preparar(new DePacientes.DetalleModel(contexto, new ConstanciaService(contexto, _reloj, NullLogger<ConstanciaService>.Instance),
                _reloj, Motor(contexto), new FuenteConstanciaPsicologia(contexto)), http);

            Assert.IsType<PageResult>(await pagina.OnGetAsync(paciente));

            var fila = Assert.Single(pagina.Constancias);
            Assert.Equal(DelFormato, fila.ReporteDelFormato);
            // El del formato ya es el botón de la impresora: en el menú van los demás.
            var otros = pagina.OtrosFormatos(fila);
            Assert.Equal(opciones, otros.Count);
            if (puede) Assert.Equal(General, otros[0].Codigo);
        }
    }
}
