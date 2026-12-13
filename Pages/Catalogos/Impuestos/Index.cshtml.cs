using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using eGestion360Web.Services;
using eGestion360Web.Services.Catalogos;
using eGestion360Web.Services.Permisos;

namespace eGestion360Web.Pages.Catalogos.Impuestos
{
    [RequierePermiso("catalogos.impuestos.ver")]
    public class IndexModel : PageModel
    {
        private readonly IServicioDeImpuestos _impuestos;

        public IndexModel(IServicioDeImpuestos impuestos) => _impuestos = impuestos;

        [BindProperty(SupportsGet = true)]
        public string? Search { get; set; }

        public IReadOnlyList<ImpuestoDelCatalogo> Impuestos { get; private set; } = Array.Empty<ImpuestoDelCatalogo>();

        /// <summary>La sesión no tiene empresa (el administrador general sin entrar a una).</summary>
        public bool SinEmpresa { get; private set; }

        /// <summary>Ningún impuesto activo que la factura admita: las líneas saldrían como exentas.</summary>
        public bool NadaParaFacturar { get; private set; }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            var idEmpresa = AuthHelper.GetEmpresaId(HttpContext) ?? 0;
            if (idEmpresa <= 0)
            {
                SinEmpresa = true;
                return Page();
            }

            var todos = await _impuestos.ListarAsync(idEmpresa);
            NadaParaFacturar = !todos.Any(i => i.Activo && i.Tratamiento != null);
            Impuestos = string.IsNullOrWhiteSpace(Search) ? todos : await _impuestos.ListarAsync(idEmpresa, Search);
            return Page();
        }

        [RequierePermiso("catalogos.impuestos.editar")]
        public async Task<IActionResult> OnPostSugeridosAsync()
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            var idEmpresa = AuthHelper.GetEmpresaId(HttpContext) ?? 0;
            if (idEmpresa <= 0) return RedirectToPage();

            var agregados = await _impuestos.CargarSugeridosAsync(idEmpresa, HttpContext.Session.GetString("Username") ?? "system");
            TempData["ImpuestosMessage"] = agregados switch
            {
                0 => "No se agregó nada: la empresa ya tiene esos impuestos o sus códigos.",
                1 => "Se agregó 1 impuesto sugerido.",
                _ => $"Se agregaron {agregados} impuestos sugeridos."
            };
            return RedirectToPage();
        }
    }
}
