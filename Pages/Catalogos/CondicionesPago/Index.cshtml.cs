using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using eGestion360Web.Services;
using eGestion360Web.Services.Catalogos;
using eGestion360Web.Services.Permisos;

namespace eGestion360Web.Pages.Catalogos.CondicionesPago
{
    [RequierePermiso("catalogos.condiciones_pago.ver")]
    public class IndexModel : PageModel
    {
        private readonly IServicioDeCondicionesDePago _condiciones;

        public IndexModel(IServicioDeCondicionesDePago condiciones) => _condiciones = condiciones;

        [BindProperty(SupportsGet = true)]
        public string? Search { get; set; }

        public IReadOnlyList<CondicionDePagoDelCatalogo> Condiciones { get; private set; } = Array.Empty<CondicionDePagoDelCatalogo>();

        /// <summary>La sesión no tiene empresa (el administrador general sin entrar a una).</summary>
        public bool SinEmpresa { get; private set; }

        /// <summary>Sin ninguna activa no se puede facturar a crédito.</summary>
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

            var todas = await _condiciones.ListarAsync(idEmpresa);
            NingunaActiva = !todas.Any(c => c.Activo);
            Condiciones = string.IsNullOrWhiteSpace(Search) ? todas : await _condiciones.ListarAsync(idEmpresa, Search);
            return Page();
        }

        [RequierePermiso("catalogos.condiciones_pago.editar")]
        public async Task<IActionResult> OnPostSugeridosAsync()
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            var idEmpresa = AuthHelper.GetEmpresaId(HttpContext) ?? 0;
            if (idEmpresa <= 0) return RedirectToPage();

            var agregadas = await _condiciones.CargarSugeridosAsync(idEmpresa, HttpContext.Session.GetString("Username") ?? "system");
            TempData["CondicionesPagoMessage"] = agregadas switch
            {
                0 => "No se agregó nada: la empresa ya tiene esas condiciones o sus códigos.",
                1 => "Se agregó 1 condición sugerida.",
                _ => $"Se agregaron {agregadas} condiciones sugeridas."
            };
            return RedirectToPage();
        }
    }
}
