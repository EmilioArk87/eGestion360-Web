using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using eGestion360Web.Services.Catalogos;

namespace eGestion360Web.Pages.Catalogos.Productos
{
    /// <summary>Lo que comparten el alta y la edición de un producto: el formulario y sus listas. No se enlaza la entidad.</summary>
    public abstract class ProductoPaginaBase : PageModel
    {
        protected readonly IServicioDeProductos Productos;

        protected ProductoPaginaBase(IServicioDeProductos productos) => Productos = productos;

        [BindProperty]
        public Formulario Input { get; set; } = new();

        public IReadOnlyList<SelectListItem> Impuestos { get; private set; } = Array.Empty<SelectListItem>();

        /// <summary>La empresa no tiene ningún impuesto que se pueda facturar: sin él no hay producto activo.</summary>
        public bool SinImpuestos { get; private set; }

        /// <summary>El impuesto guardado del producto ya no se puede facturar.</summary>
        public bool ImpuestoNoDisponible { get; private set; }

        /// <summary>Ya aparece en facturas: la pantalla no deja cambiar el código.</summary>
        public bool EnFacturas { get; private set; }

        /// <summary>Está guardado con un tipo que la pantalla no ofrece: puede quedarse así.</summary>
        public bool TipoDesconocido { get; private set; }

        public class Formulario
        {
            [Display(Name = "Código")]
            public string? Codigo { get; set; }

            [Display(Name = "Descripción")]
            public string? Descripcion { get; set; }

            [Display(Name = "Tipo")]
            public string? Tipo { get; set; }

            [Display(Name = "Precio (L)")]
            public decimal? Precio { get; set; }

            [Display(Name = "Impuesto por defecto")]
            public int? IdImpuesto { get; set; }

            [Display(Name = "Activo")]
            public bool Activo { get; set; } = true;
        }

        protected string Usuario => HttpContext.Session.GetString("Username") ?? "system";

        protected DatosDeProducto Datos(int id)
            => new(id, Input.Codigo, Input.Descripcion, Input.Tipo, Input.Precio, Input.IdImpuesto, Input.Activo);

        protected async Task PrepararAsync(int idEmpresa, ProductoDelCatalogo? actual)
        {
            var disponibles = await Productos.ImpuestosDisponiblesAsync(idEmpresa);
            SinImpuestos = disponibles.Count == 0;

            var opciones = disponibles
                .Select(i => new SelectListItem($"{i.Nombre} ({i.Tasa.ToString("0.##", CultureInfo.InvariantCulture)} %)", i.Id.ToString(CultureInfo.InvariantCulture)))
                .ToList();

            if (actual != null)
            {
                EnFacturas = actual.EnFacturas;
                TipoDesconocido = actual.Tipo == null;
                ImpuestoNoDisponible = actual.IdImpuesto != null && !actual.ImpuestoDisponible;
                // Se ofrece el que tiene para poder desactivar el producto sin cambiarle el impuesto.
                if (ImpuestoNoDisponible)
                    opciones.Add(new SelectListItem($"{actual.Impuesto ?? "Impuesto"} (no disponible)", actual.IdImpuesto!.Value.ToString(CultureInfo.InvariantCulture)));
            }

            Impuestos = opciones;
        }
    }
}
