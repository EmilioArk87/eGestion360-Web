using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using eGestion360Web.Services;
using eGestion360Web.Services.Catalogos;
using eGestion360Web.Services.Permisos;

namespace eGestion360Web.Pages.Catalogos.Impuestos
{
    /// <summary>
    /// Alta (Id 0) y edición de un impuesto: las dos piden el mismo permiso, <c>editar</c>. No se enlaza la entidad, así nadie puede
    /// mandar la tasa, la empresa u otra columna por su cuenta; las reglas están en <see cref="IServicioDeImpuestos"/>.
    /// </summary>
    [RequierePermiso("catalogos.impuestos.editar")]
    public class ImpuestoModel : PageModel
    {
        private readonly IServicioDeImpuestos _impuestos;

        public ImpuestoModel(IServicioDeImpuestos impuestos) => _impuestos = impuestos;

        [BindProperty(SupportsGet = true)]
        public int Id { get; set; }

        [BindProperty]
        public Formulario Input { get; set; } = new();

        /// <summary>Ya aparece en facturas: la pantalla no deja cambiar la tasa.</summary>
        public bool EnFacturas { get; private set; }

        /// <summary>Tal como está guardado, la factura no lo admite.</summary>
        public bool NoAdmitido { get; private set; }

        public class Formulario
        {
            [Display(Name = "Código")]
            public string? Codigo { get; set; }

            [Display(Name = "Nombre")]
            public string? Nombre { get; set; }

            [Display(Name = "En la factura se trata como")]
            public string? Tratamiento { get; set; }

            [Display(Name = "Activo")]
            public bool Activo { get; set; } = true;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            var idEmpresa = AuthHelper.GetEmpresaId(HttpContext) ?? 0;
            if (idEmpresa <= 0) return RedirectToPage("Index");
            if (Id == 0) return Page();

            var actual = await _impuestos.ObtenerAsync(idEmpresa, Id);
            if (actual == null) return RedirectToPage("Index");

            Input = new Formulario
            {
                Codigo = actual.Codigo, Nombre = actual.Nombre, Tratamiento = actual.Tratamiento?.Clave, Activo = actual.Activo
            };
            Mostrar(actual);
            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            var idEmpresa = AuthHelper.GetEmpresaId(HttpContext) ?? 0;
            ImpuestoDelCatalogo? actual = null;
            if (Id != 0)
            {
                actual = await _impuestos.ObtenerAsync(idEmpresa, Id);
                if (actual == null) return RedirectToPage("Index");
            }

            var resultado = await _impuestos.GuardarAsync(
                idEmpresa,
                new DatosDeImpuesto(Id, Input.Codigo, Input.Nombre, Input.Tratamiento, Input.Activo),
                HttpContext.Session.GetString("Username") ?? "system");

            if (!resultado.Ok)
            {
                foreach (var error in resultado.Errores) ModelState.AddModelError(string.Empty, error);
                if (actual != null)
                {
                    // Con la tasa bloqueada el navegador no la envía: se vuelve a mostrar la que tiene.
                    if (actual.EnFacturas) Input.Tratamiento = actual.Tratamiento?.Clave;
                    Mostrar(actual);
                }
                return Page();
            }

            TempData["ImpuestosMessage"] = Id == 0 ? "Impuesto creado." : "Impuesto actualizado.";
            return RedirectToPage("Index");
        }

        private void Mostrar(ImpuestoDelCatalogo actual)
        {
            EnFacturas = actual.EnFacturas;
            NoAdmitido = actual.Tratamiento == null;
        }
    }
}
