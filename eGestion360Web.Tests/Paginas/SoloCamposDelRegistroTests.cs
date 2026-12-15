using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using eGestion360Web.Models;
using eGestion360Web.Models.Catalogos;
using eGestion360Web.Models.Flota;
using eGestion360Web.Services.Formularios;
using eGestion360Web.Services.Personas;
using eGestion360Web.Tests.Infra;
using CrearClienteModel = eGestion360Web.Pages.Catalogos.Clientes.CreateModel;

namespace eGestion360Web.Tests.Paginas
{
    /// <summary>
    /// F1.10a: un formulario llena los campos del registro que edita y nada más. Con campos añadidos a mano no se crean filas en otras
    /// tablas ni se elige el suscriptor.
    /// </summary>
    public class SoloCamposDelRegistroTests : IDisposable
    {
        private sealed class TempDataEnMemoria : ITempDataProvider
        {
            public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
            public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
        }

        private readonly BaseDeDatosDePrueba _bd = new();
        private readonly ServiceProvider _mvc;

        public SoloCamposDelRegistroTests()
        {
            var servicios = new ServiceCollection();
            servicios.AddLogging();
            servicios.AddMvcCore(o => o.ModelMetadataDetailsProviders.Add(new SoloCamposDelRegistro()));
            _mvc = servicios.BuildServiceProvider();
        }

        public void Dispose()
        {
            _mvc.Dispose();
            _bd.Dispose();
        }

        /// <summary>Llena un registro desde los campos de un formulario con el mismo enlace de MVC que usa el sitio.</summary>
        private async Task<T> LlenarAsync<T>(string prefijo, params (string Campo, string Valor)[] campos) where T : class
        {
            var metadatos = _mvc.GetRequiredService<IModelMetadataProvider>().GetMetadataForType(typeof(T));
            var accion = new ActionContext(new DefaultHttpContext { RequestServices = _mvc }, new RouteData(), new ActionDescriptor(), new ModelStateDictionary());
            var formulario = new FormCollection(campos.ToDictionary(c => $"{prefijo}.{c.Campo}", c => new StringValues(c.Valor)));
            var valores = new FormValueProvider(BindingSource.Form, formulario, CultureInfo.InvariantCulture);
            var enlazador = _mvc.GetRequiredService<IModelBinderFactory>()
                .CreateBinder(new ModelBinderFactoryContext { Metadata = metadatos, BindingInfo = new BindingInfo(), CacheToken = metadatos });
            var contexto = DefaultModelBindingContext.CreateBindingContext(accion, valores, metadatos, new BindingInfo(), prefijo);
            await enlazador.BindModelAsync(contexto);
            return Assert.IsType<T>(contexto.Result.Model);
        }

        [Fact]
        public async Task Un_cliente_no_trae_una_empresa_ni_una_condicion_de_pago_ni_un_vinculo_escritos_a_mano()
        {
            var cliente = await LlenarAsync<Cliente>("Cliente",
                ("RazonSocial", "Cliente propio"), ("Codigo", "C-1"),
                ("Empresa.Codigo", "NUEVA"), ("Empresa.RazonSocial", "Empresa colada"),
                ("CondicionPagoDefault.Codigo", "X"), ("CondicionPagoDefault.Nombre", "Colada"),
                ("Vinculo.IdPersona", "1"), ("IdTenant", "2"));

            Assert.Equal("Cliente propio", cliente.RazonSocial);
            Assert.Null(cliente.Empresa);
            Assert.Null(cliente.CondicionPagoDefault);
            Assert.Null(cliente.Vinculo);
            Assert.Equal(0, cliente.IdTenant);
        }

        [Fact]
        public async Task Un_peaje_no_trae_un_vehiculo_ni_una_persona_ni_un_pais_escritos_a_mano()
        {
            var peaje = await LlenarAsync<Peaje>("Item",
                ("IdVehiculo", "7"), ("Monto", "10"),
                ("Vehiculo.Placa", "COLADA"), ("Vehiculo.IdEmpresa", "3"), ("Ruta.Nombre", "Colada"),
                ("Conductor.Nombres", "Colado"), ("Conductor.Nacionalidad.CodigoIso", "ZZ"), ("IdTenant", "2"));

            Assert.Equal(7, peaje.IdVehiculo);
            Assert.Null(peaje.Vehiculo);
            Assert.Null(peaje.Ruta);
            Assert.Null(peaje.Conductor);
            Assert.Equal(0, peaje.IdTenant);
        }

        /// <summary>Recorre el modelo entero: ninguna relación ni el suscriptor de ninguna entidad se puede llenar desde un formulario.</summary>
        [Fact]
        public void Ninguna_relacion_ni_el_suscriptor_de_ninguna_entidad_se_llena_desde_un_formulario()
        {
            using var db = _bd.Crear();
            var metadatos = _mvc.GetRequiredService<IModelMetadataProvider>();
            var abiertas = new List<string>();
            var revisadas = 0;

            foreach (var tipo in db.Model.GetEntityTypes())
            {
                var nombres = tipo.GetNavigations().Select(n => n.Name)
                    .Concat(tipo.GetSkipNavigations().Select(n => n.Name))
                    .Concat(tipo.GetProperties().Where(p => p.Name == "IdTenant" && p.PropertyInfo != null && tipo.ClrType != typeof(Empresa)).Select(p => p.Name));
                foreach (var nombre in nombres)
                {
                    revisadas++;
                    var propiedad = metadatos.GetMetadataForType(tipo.ClrType).Properties[nombre];
                    Assert.NotNull(propiedad);
                    if (propiedad!.IsBindingAllowed) abiertas.Add($"{tipo.ClrType.Name}.{nombre}");
                }
            }

            Assert.True(revisadas > 50, "Se esperaban muchas relaciones; revisadas: " + revisadas);
            Assert.True(abiertas.Count == 0, "Se pueden llenar desde un formulario:\n  " + string.Join("\n  ", abiertas));
        }

        [Fact]
        public async Task Los_campos_propios_siguen_llegando()
        {
            var vehiculo = await LlenarAsync<Vehiculo>("Vehiculo",
                ("Placa", "ABC-1"), ("IdTipoVehiculo", "4"), ("IdRuta", "5"), ("TipoCombustible", "DIESEL"), ("KmInicial", "120"));

            Assert.Equal(("ABC-1", 4, 5, "DIESEL", 120m), (vehiculo.Placa, vehiculo.IdTipoVehiculo, vehiculo.IdRuta, vehiculo.TipoCombustible, vehiculo.KmInicial));
        }

        [Fact]
        public async Task Crear_un_cliente_con_campos_de_empresa_anadidos_no_crea_una_empresa()
        {
            var cliente = await LlenarAsync<Cliente>("Cliente",
                ("Codigo", "C-9"), ("RazonSocial", "Cliente propio"), ("Tipo", "juridica"),
                ("Empresa.Codigo", "COLADA"), ("Empresa.RazonSocial", "Empresa colada"), ("Empresa.PaisIso", "HN"), ("Empresa.MonedaIso", "HNL"),
                ("Empresa.ZonaHoraria", "America/Tegucigalpa"), ("Empresa.CreadoPor", "intruso"));
            int empresasAntes;
            using (var antes = _bd.Crear()) empresasAntes = antes.Empresas.Count();

            using (var db = _bd.CrearComo(DatosBase.TenantA))
            {
                var http = SesionFalsa.Contexto("empresa_user", DatosBase.EmpresaA.ToString(), idTenant: DatosBase.TenantA);
                var pagina = new CrearClienteModel(db, null!, new PersonaConsultaService(db, Options.Create(new PersonaValidacionOptions()), TimeProvider.System))
                {
                    PageContext = new PageContext { HttpContext = http },
                    TempData = new TempDataDictionary(http, new TempDataEnMemoria()),
                    Cliente = cliente,
                };
                Assert.IsType<RedirectToPageResult>(await pagina.OnPostAsync());
            }

            using var despues = _bd.Crear();
            Assert.Equal(empresasAntes, despues.Empresas.Count());
            Assert.Equal(DatosBase.EmpresaA, despues.Clientes.AsNoTracking().Single(c => c.Codigo == "C-9").IdEmpresa);
        }

        /// <summary>La excepción: el alta de empresas de la plataforma elige el suscriptor en el formulario y lo valida.</summary>
        [Fact]
        public async Task El_alta_de_una_empresa_si_recibe_el_suscriptor_elegido()
        {
            var empresa = await LlenarAsync<Empresa>("Empresa", ("Codigo", "E-9"), ("RazonSocial", "Empresa nueva"), ("IdTenant", "2"));

            Assert.Equal(2, empresa.IdTenant);
            Assert.Equal("Empresa nueva", empresa.RazonSocial);
        }

        /// <summary>Como la empresa sí recibe el suscriptor, solo las pantallas de la plataforma pueden recibir una empresa.</summary>
        [Fact]
        public void Solo_las_pantallas_de_la_plataforma_reciben_una_empresa_desde_un_formulario()
        {
            var paginas = Directory.GetFiles(Path.Combine(Raiz(), "Pages"), "*.cshtml.cs", SearchOption.AllDirectories)
                .Select(f => (Archivo: f, Texto: File.ReadAllText(f)))
                .Where(f => Regex.IsMatch(f.Texto, @"\[BindProperty[^\]]*\]\s*public\s+(?:Models\.)?Empresa\??\s+\w+"))
                .ToList();

            Assert.NotEmpty(paginas);
            Assert.All(paginas, p => Assert.Matches(@"\[RequierePermiso\(""plataforma\.empresas\.", p.Texto));
        }

        private static string Raiz()
        {
            var carpeta = new DirectoryInfo(AppContext.BaseDirectory);
            while (carpeta != null && !File.Exists(Path.Combine(carpeta.FullName, "eGestion360Web.csproj"))) carpeta = carpeta.Parent;
            return carpeta!.FullName;
        }

        [Fact]
        public void La_aplicacion_registra_la_regla()
        {
            var programa = File.ReadAllText(Path.Combine(Raiz(), "Program.cs"));

            Assert.Matches(new Regex(@"^\s*options\.ModelMetadataDetailsProviders\.Add\(new [\w.]*SoloCamposDelRegistro\(\)\);", RegexOptions.Multiline), programa);
        }
    }
}
