using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;
using PagoPagina = eGestion360Web.Pages.Facturacion.Pagos.CreateModel;

namespace eGestion360Web.Tests.Paginas
{
    /// <summary>
    /// La pantalla "Nuevo Pago" tras un rechazo del servidor. La tabla de facturas se arma en el navegador: si no se vuelve
    /// a cargar con lo capturado, queda vacía y el siguiente envío registra el cobro sin aplicarlo a ninguna factura.
    /// </summary>
    public class AplicacionesDePagoTests
    {
        /// <summary>Enlaza el formulario con el mismo enlazador de ASP.NET que usa la página.</summary>
        private static async Task<PagoPagina.PagoInput> Enlazar(Dictionary<string, StringValues> formulario)
        {
            var servicios = new ServiceCollection();
            servicios.AddLogging();
            servicios.AddMvcCore();
            await using var proveedor = servicios.BuildServiceProvider();

            var metadata = proveedor.GetRequiredService<IModelMetadataProvider>().GetMetadataForType(typeof(PagoPagina.PagoInput));
            var enlazador = proveedor.GetRequiredService<IModelBinderFactory>()
                .CreateBinder(new ModelBinderFactoryContext { Metadata = metadata });
            var contexto = DefaultModelBindingContext.CreateBindingContext(
                new ActionContext(new DefaultHttpContext { RequestServices = proveedor }, new RouteData(), new ActionDescriptor()),
                new FormValueProvider(BindingSource.Form, new FormCollection(formulario), CultureInfo.InvariantCulture),
                metadata, bindingInfo: null, modelName: "Input");

            await enlazador.BindModelAsync(contexto);
            return Assert.IsType<PagoPagina.PagoInput>(contexto.Result.Model);
        }

        [Fact]
        public async Task Llegan_el_monto_y_la_casilla_de_cada_factura()
        {
            // Una casilla sin marcar no viaja en el formulario.
            var input = await Enlazar(new Dictionary<string, StringValues>
            {
                ["Input.Aplicaciones[0].IdFactura"] = "2",
                ["Input.Aplicaciones[0].Monto"] = "90.00",
                ["Input.Aplicaciones[0].Marcada"] = "true",
                ["Input.Aplicaciones[1].IdFactura"] = "10",
                ["Input.Aplicaciones[1].Monto"] = "60"
            });

            Assert.Equal(new[] { (2, 90m, true), (10, 60m, false) },
                input.Aplicaciones.Select(a => (a.IdFactura, a.Monto, a.Marcada)));
        }

        [Fact]
        public async Task Sin_facturas_en_la_tabla_lo_capturado_queda_vacio_y_no_nulo()
        {
            var input = await Enlazar(new Dictionary<string, StringValues> { ["Input.IdCliente"] = "22" });

            Assert.NotNull(input.Aplicaciones);
            Assert.Empty(input.Aplicaciones);
        }

        [Fact]
        public void Lo_capturado_viaja_a_la_pantalla_con_los_nombres_que_lee_el_guion()
        {
            var json = JsonSerializer.Serialize(new[] { new PagoPagina.AplicacionItem { IdFactura = 2, Monto = 90m, Marcada = true } });

            Assert.Equal("[{\"IdFactura\":2,\"Monto\":90,\"Marcada\":true}]", json);
        }

        [Fact]
        public void La_pantalla_repone_las_facturas_con_lo_capturado()
        {
            var pagina = File.ReadAllText(Path.Combine(Raiz(), "Pages", "Facturacion", "Pagos", "Create.cshtml"));

            Assert.Contains("name=\"Input.Aplicaciones[${i}].Marcada\" value=\"true\"", pagina);
            Assert.Contains("System.Text.Json.JsonSerializer.Serialize(Model.Input.Aplicaciones)", pagina);
            Assert.Contains("if (document.getElementById('cliente').value) cargarFacturas(CAPTURADO);", pagina);
        }

        /// <summary>La pantalla hermana, "Aplicar saldo a favor", arma su tabla en el servidor.</summary>
        [Fact]
        public void Aplicar_saldo_a_favor_pinta_lo_capturado_en_cada_fila()
        {
            var pagina = File.ReadAllText(Path.Combine(Raiz(), "Pages", "Facturacion", "Pagos", "Aplicar.cshtml"));

            Assert.Contains("name=\"Aplicaciones[@i].Marcada\" value=\"true\" checked=\"@capturado.Marcada\"", pagina);
            Assert.Contains("value=\"@capturado.Monto.ToString(System.Globalization.CultureInfo.InvariantCulture)\"", pagina);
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
