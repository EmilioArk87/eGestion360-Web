using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using eGestion360Web.Services;
using eGestion360Web.Services.Facturacion;
using eGestion360Web.Services.Permisos;

namespace eGestion360Web.Pages.Facturacion.Fiscal
{
    [RequierePermiso("facturacion.fiscal.ver")]
    public class IndexModel : PageModel
    {
        private readonly IConfiguracionFiscalService _fiscal;

        public IndexModel(IConfiguracionFiscalService fiscal) => _fiscal = fiscal;

        public ResumenFiscal? Resumen { get; private set; }
        public bool PuedeEditar => this.Puede("facturacion.fiscal.editar");
        public bool PuedeAnularFormulario => this.Puede("facturacion.factura.anular");

        public async Task<IActionResult> OnGetAsync()
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            var idEmpresa = AuthHelper.GetEmpresaId(HttpContext) ?? 0;
            if (idEmpresa > 0) Resumen = await _fiscal.ResumenAsync(idEmpresa);
            return Page();
        }

        [RequierePermiso("facturacion.fiscal.editar")]
        public async Task<IActionResult> OnPostCancelarAsync(int idAutorizacion, string? motivo)
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            var resultado = await _fiscal.CancelarCaiAsync(
                AuthHelper.GetEmpresaId(HttpContext) ?? 0, idAutorizacion, motivo, HttpContext.Session.GetString("Username") ?? "system");
            if (resultado.Ok) TempData["FiscalMessage"] = "CAI cancelado.";
            else TempData["FiscalError"] = string.Join(" ", resultado.Errores);
            return RedirectToPage();
        }
    }
}
