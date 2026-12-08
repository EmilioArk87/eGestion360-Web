using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using eGestion360Web.Services;
using eGestion360Web.Services.Catalogos;
using eGestion360Web.Services.Permisos;

namespace eGestion360Web.Pages.Catalogos.FormasPago
{
    /// <summary>
    /// Alta (Id 0) y edición de una forma de pago: las dos piden el mismo permiso, <c>editar</c>. No se enlaza la entidad; las reglas
    /// están en <see cref="IServicioDeFormasDePago"/>.
    /// </summary>
    [RequierePermiso("catalogos.formas_pago.editar")]
    public class FormaPagoModel : PageModel
    {
        private readonly IServicioDeFormasDePago _formas;

        public FormaPagoModel(IServicioDeFormasDePago formas) => _formas = formas;

        [BindProperty(SupportsGet = true)]
        public int Id { get; set; }

        [BindProperty]
        public Formulario Input { get; set; } = new();

        /// <summary>Está guardada con un tipo que la pantalla no ofrece: puede quedarse así.</summary>
        public bool TipoDesconocido { get; private set; }

        public class Formulario
        {
            [Display(Name = "Código")]
            public string? Codigo { get; set; }

            [Display(Name = "Nombre")]
            public string? Nombre { get; set; }

            [Display(Name = "Tipo")]
            public string? Tipo { get; set; }

            [Display(Name = "Activa")]
            public bool Activo { get; set; } = true;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            var idEmpresa = AuthHelper.GetEmpresaId(HttpContext) ?? 0;
            if (idEmpresa <= 0) return RedirectToPage("Index");
            if (Id == 0) return Page();

            var actual = await _formas.ObtenerAsync(idEmpresa, Id);
            if (actual == null) return RedirectToPage("Index");

            Input = new Formulario { Codigo = actual.Codigo, Nombre = actual.Nombre, Tipo = actual.Tipo?.Clave, Activo = actual.Activo };
            TipoDesconocido = actual.Tipo == null;
            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            var idEmpresa = AuthHelper.GetEmpresaId(HttpContext) ?? 0;
            FormaDePagoDelCatalogo? actual = null;
            if (Id != 0)
            {
                actual = await _formas.ObtenerAsync(idEmpresa, Id);
                if (actual == null) return RedirectToPage("Index");
            }

            var resultado = await _formas.GuardarAsync(
                idEmpresa,
                new DatosDeFormaDePago(Id, Input.Codigo, Input.Nombre, Input.Tipo, Input.Activo),
                HttpContext.Session.GetString("Username") ?? "system");

            if (!resultado.Ok)
            {
                foreach (var error in resultado.Errores) ModelState.AddModelError(string.Empty, error);
                TipoDesconocido = actual != null && actual.Tipo == null;
                return Page();
            }

            TempData["FormasPagoMessage"] = Id == 0 ? "Forma de pago creada." : "Forma de pago actualizada.";
            return RedirectToPage("Index");
        }
    }
}
