using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using eGestion360Web.Services;
using eGestion360Web.Services.Catalogos;
using eGestion360Web.Services.Permisos;

namespace eGestion360Web.Pages.Catalogos.FormasPago
{
    [RequierePermiso("catalogos.formas_pago.ver")]
    public class IndexModel : PageModel
    {
        private readonly IServicioDeFormasDePago _formas;

        public IndexModel(IServicioDeFormasDePago formas) => _formas = formas;

        [BindProperty(SupportsGet = true)]
        public string? Search { get; set; }

        public IReadOnlyList<FormaDePagoDelCatalogo> Formas { get; private set; } = Array.Empty<FormaDePagoDelCatalogo>();

        /// <summary>La sesión no tiene empresa (el administrador general sin entrar a una).</summary>
        public bool SinEmpresa { get; private set; }

        /// <summary>Sin ninguna activa no se puede facturar al contado ni registrar cobros.</summary>
        public bool NingunaActiva { get; private set; }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            var idEmpresa = AuthHelper.GetEmpresaId(HttpContext) ?? 0;
            if (idEmpresa <= 0)
            {
                SinEmpresa = true;
                return Page();
            }

            var todas = await _formas.ListarAsync(idEmpresa);
            NingunaActiva = !todas.Any(f => f.Activo);
            Formas = string.IsNullOrWhiteSpace(Search) ? todas : await _formas.ListarAsync(idEmpresa, Search);
            return Page();
        }

        [RequierePermiso("catalogos.formas_pago.editar")]
        public async Task<IActionResult> OnPostSugeridosAsync()
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            var idEmpresa = AuthHelper.GetEmpresaId(HttpContext) ?? 0;
            if (idEmpresa <= 0) return RedirectToPage();

            var agregadas = await _formas.CargarSugeridosAsync(idEmpresa, HttpContext.Session.GetString("Username") ?? "system");
            TempData["FormasPagoMessage"] = agregadas switch
            {
                0 => "No se agregó nada: la empresa ya tiene esas formas de pago o sus códigos.",
                1 => "Se agregó 1 forma de pago sugerida.",
                _ => $"Se agregaron {agregadas} formas de pago sugeridas."
            };
            return RedirectToPage();
        }
    }
}
