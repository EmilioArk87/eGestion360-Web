using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using eGestion360Web.Services;
using eGestion360Web.Services.Permisos;

namespace eGestion360Web.Pages
{
    /// <summary>
    /// Aviso al que <see cref="EmpresaRequeridaPageFilter"/> desvía las sesiones sin empresa que intentan entrar a un módulo.
    /// Si la sesión sí tiene empresa no hay nada que explicar y vuelve al menú.
    /// </summary>
    [PaginaSinPermiso("Explica por qué los módulos no abren sin empresa")]
    public class SinEmpresaModel : PageModel
    {
        private readonly IPermisosDeLaPeticion _permisos;

        public SinEmpresaModel(IPermisosDeLaPeticion permisos) => _permisos = permisos;

        /// <summary>Quien puede dar acceso a una empresa: a esa persona se le indica dónde se hace.</summary>
        public bool PuedeDarAcceso { get; private set; }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!AuthHelper.IsAuthenticated(HttpContext))
                return RedirectToPage("/Login");

            if (AuthHelper.GetEmpresaId(HttpContext) is > 0)
                return RedirectToPage("/MainMenu");

            PuedeDarAcceso = (await _permisos.ObtenerAsync()).Puede("plataforma.accesos.editar");
            return Page();
        }
    }
}
