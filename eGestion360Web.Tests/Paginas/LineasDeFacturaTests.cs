using System.Globalization;
using eGestion360Web.Pages.Facturacion;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;

namespace eGestion360Web.Tests.Paginas
{
    /// <summary>
    /// Las líneas de la pantalla "Nueva Factura". Cada una viaja como Input.Lineas[n] y al borrar una queda un hueco en la
    /// numeración: sin Input.Lineas.index el enlace de datos se detiene en el hueco y la factura se emite, sin ningún aviso,
    /// sin las líneas que venían después.
    /// </summary>
    public class LineasDeFacturaTests
    {
        /// <summary>Enlaza el formulario con el mismo enlazador de ASP.NET que usa la página.</summary>
        private static async Task<CreateModel.FacturaInput> Enlazar(Dictionary<string, StringValues> formulario)
        {
            var servicios = new ServiceCollection();
            servicios.AddLogging();
            servicios.AddMvcCore();
            await using var proveedor = servicios.BuildServiceProvider();

            var metadata = proveedor.GetRequiredService<IModelMetadataProvider>().GetMetadataForType(typeof(CreateModel.FacturaInput));
            var enlazador = proveedor.GetRequiredService<IModelBinderFactory>()
                .CreateBinder(new ModelBinderFactoryContext { Metadata = metadata });
            var contexto = DefaultModelBindingContext.CreateBindingContext(
                new ActionContext(new DefaultHttpContext { RequestServices = proveedor }, new RouteData(), new ActionDescriptor()),
                new FormValueProvider(BindingSource.Form, new FormCollection(formulario), CultureInfo.InvariantCulture),
                metadata, bindingInfo: null, modelName: "Input");

            await enlazador.BindModelAsync(contexto);
            return Assert.IsType<CreateModel.FacturaInput>(contexto.Result.Model);
        }

        /// <summary>Lo que envía la pantalla cuando se capturan tres líneas y se borra la segunda.</summary>
        private static Dictionary<string, StringValues> ConLaSegundaBorrada()
        {
            var formulario = new Dictionary<string, StringValues>();
            foreach (var (n, descripcion, precio) in new[] { (0, "Primera", "100"), (2, "Tercera", "300") })
            {
                formulario[$"Input.Lineas[{n}].Descripcion"] = descripcion;
                formulario[$"Input.Lineas[{n}].Cantidad"] = "1";
                formulario[$"Input.Lineas[{n}].PrecioUnitario"] = precio;
            }
            return formulario;
        }

        [Fact]
        public async Task Con_el_indice_llegan_todas_las_lineas_que_quedan()
        {
            var formulario = ConLaSegundaBorrada();
            formulario["Input.Lineas.index"] = new StringValues(new[] { "0", "2" });

            var input = await Enlazar(formulario);

            Assert.Equal(new[] { "Primera", "Tercera" }, input.Lineas.Select(l => l.Descripcion));
            Assert.Equal(new decimal?[] { 100m, 300m }, input.Lineas.Select(l => l.PrecioUnitario));
        }

        [Fact]
        public async Task Un_precio_en_blanco_llega_vacio_y_no_como_cero()
        {
            var formulario = ConLaSegundaBorrada();
            formulario["Input.Lineas.index"] = new StringValues(new[] { "0", "2" });
            formulario["Input.Lineas[0].PrecioUnitario"] = "";
            formulario["Input.Lineas[2].PrecioUnitario"] = "0";

            var input = await Enlazar(formulario);

            Assert.Equal(new decimal?[] { null, 0m }, input.Lineas.Select(l => l.PrecioUnitario));
        }

        [Fact]
        public async Task Sin_el_indice_el_enlace_se_detiene_en_el_hueco()
        {
            var input = await Enlazar(ConLaSegundaBorrada());

            Assert.Equal(new[] { "Primera" }, input.Lineas.Select(l => l.Descripcion));
        }

        [Fact]
        public void La_fila_de_la_pantalla_envia_su_indice()
        {
            var pagina = File.ReadAllText(Path.Combine(Raiz(), "Pages", "Facturacion", "Create.cshtml"));

            Assert.Contains("<input type=\"hidden\" name=\"Input.Lineas.index\" value=\"${i}\" />", pagina);
        }

        private static string Raiz()
        {
            var carpeta = new DirectoryInfo(AppContext.BaseDirectory);
            while (carpeta != null && !File.Exists(Path.Combine(carpeta.FullName, "eGestion360Web.csproj"))) carpeta = carpeta.Parent;
            Assert.True(carpeta != null, "No se encontró eGestion360Web.csproj subiendo desde " + AppContext.BaseDirectory);
            return carpeta!.FullName;
        }
    }
}
