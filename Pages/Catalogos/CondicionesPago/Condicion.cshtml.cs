using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using eGestion360Web.Services;
using eGestion360Web.Services.Catalogos;
using eGestion360Web.Services.Permisos;

namespace eGestion360Web.Pages.Catalogos.CondicionesPago
{
    /// <summary>
    /// Alta (Id 0) y edición de una condición de pago: las dos piden el mismo permiso, <c>editar</c>. No se enlaza la entidad; las
    /// reglas están en <see cref="IServicioDeCondicionesDePago"/>.
    /// </summary>
    [RequierePermiso("catalogos.condiciones_pago.editar")]
    public class CondicionModel : PageModel
    {
        private readonly IServicioDeCondicionesDePago _condiciones;

        public CondicionModel(IServicioDeCondicionesDePago condiciones) => _condiciones = condiciones;

        [BindProperty(SupportsGet = true)]
        public int Id { get; set; }

        [BindProperty]
        public Formulario Input { get; set; } = new();

        /// <summary>Ya aparece en facturas: la pantalla no deja cambiar el tipo ni los días.</summary>
        public bool EnFacturas { get; private set; }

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

            [Display(Name = "Días de crédito")]
            public int? Dias { get; set; }

            [Display(Name = "Activa")]
            public bool Activo { get; set; } = true;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            var idEmpresa = AuthHelper.GetEmpresaId(HttpContext) ?? 0;
            if (idEmpresa <= 0) return RedirectToPage("Index");
            if (Id == 0) return Page();

            var actual = await _condiciones.ObtenerAsync(idEmpresa, Id);
            if (actual == null) return RedirectToPage("Index");

            Input = new Formulario
            {
                Codigo = actual.Codigo, Nombre = actual.Nombre, Tipo = actual.Tipo?.Clave, Dias = actual.Dias, Activo = actual.Activo
            };
            Mostrar(actual);
            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            var idEmpresa = AuthHelper.GetEmpresaId(HttpContext) ?? 0;
            CondicionDePagoDelCatalogo? actual = null;
            if (Id != 0)
            {
                actual = await _condiciones.ObtenerAsync(idEmpresa, Id);
                if (actual == null) return RedirectToPage("Index");
            }

            var resultado = await _condiciones.GuardarAsync(
                idEmpresa,
                new DatosDeCondicionDePago(Id, Input.Codigo, Input.Nombre, Input.Tipo, Input.Dias, Input.Activo),
                HttpContext.Session.GetString("Username") ?? "system");

            if (!resultado.Ok)
            {
                foreach (var error in resultado.Errores) ModelState.AddModelError(string.Empty, error);
                if (actual != null)
                {
                    // Bloqueados, el navegador no envía el tipo ni los días: se vuelven a mostrar los que tiene.
                    if (actual.EnFacturas) (Input.Tipo, Input.Dias) = (actual.Tipo?.Clave, actual.Dias);
                    Mostrar(actual);
                }
                return Page();
            }

            TempData["CondicionesPagoMessage"] = Id == 0 ? "Condición de pago creada." : "Condición de pago actualizada.";
            return RedirectToPage("Index");
        }

        private void Mostrar(CondicionDePagoDelCatalogo actual)
        {
            EnFacturas = actual.EnFacturas;
            TipoDesconocido = actual.Tipo == null;
        }
    }
}
