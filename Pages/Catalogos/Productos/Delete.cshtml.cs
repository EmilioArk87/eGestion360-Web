using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using eGestion360Web.Services;
using eGestion360Web.Services.Catalogos;
using eGestion360Web.Services.Permisos;

namespace eGestion360Web.Pages.Catalogos.Productos
{
    [RequierePermiso("catalogos.productos.eliminar")]
    public class DeleteModel : PageModel
    {
        private readonly IServicioDeProductos _productos;

        public DeleteModel(IServicioDeProductos productos) => _productos = productos;

        public ProductoDelCatalogo? Producto { get; private set; }

        public async Task<IActionResult> OnGetAsync(int id)
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            Producto = await _productos.ObtenerAsync(AuthHelper.GetEmpresaId(HttpContext) ?? 0, id);
            return Producto == null ? RedirectToPage("Index") : Page();
        }

        public async Task<IActionResult> OnPostAsync(int id)
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            var resultado = await _productos.EliminarAsync(
                AuthHelper.GetEmpresaId(HttpContext) ?? 0, id, HttpContext.Session.GetString("Username") ?? "system");

            if (resultado.Ok) TempData["ProductosMessage"] = "Producto eliminado.";
            else TempData["ProductosError"] = string.Join(" ", resultado.Errores);
            return RedirectToPage("Index");
        }
    }
}
