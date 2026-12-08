using Microsoft.AspNetCore.Mvc;
using eGestion360Web.Services;
using eGestion360Web.Services.Catalogos;
using eGestion360Web.Services.Permisos;

namespace eGestion360Web.Pages.Catalogos.Productos
{
    [RequierePermiso("catalogos.productos.crear")]
    public class CreateModel : ProductoPaginaBase
    {
        public CreateModel(IServicioDeProductos productos) : base(productos) { }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            var idEmpresa = AuthHelper.GetEmpresaId(HttpContext) ?? 0;
            if (idEmpresa <= 0) return RedirectToPage("Index");

            await PrepararAsync(idEmpresa, null);
            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            var idEmpresa = AuthHelper.GetEmpresaId(HttpContext) ?? 0;
            if (idEmpresa <= 0) return RedirectToPage("Index");

            // Un texto que no es número queda como error del campo y no llega al servicio como «vacío».
            if (ModelState.IsValid)
            {
                var resultado = await Productos.GuardarAsync(idEmpresa, Datos(0), Usuario);
                if (resultado.Ok)
                {
                    TempData["ProductosMessage"] = "Producto creado.";
                    return RedirectToPage("Index");
                }
                foreach (var error in resultado.Errores) ModelState.AddModelError(string.Empty, error);
            }

            await PrepararAsync(idEmpresa, null);
            return Page();
        }
    }
}
