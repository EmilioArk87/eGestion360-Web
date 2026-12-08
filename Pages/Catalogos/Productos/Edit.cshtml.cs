using Microsoft.AspNetCore.Mvc;
using eGestion360Web.Services;
using eGestion360Web.Services.Catalogos;
using eGestion360Web.Services.Permisos;

namespace eGestion360Web.Pages.Catalogos.Productos
{
    [RequierePermiso("catalogos.productos.editar")]
    public class EditModel : ProductoPaginaBase
    {
        public EditModel(IServicioDeProductos productos) : base(productos) { }

        public async Task<IActionResult> OnGetAsync(int id)
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            var idEmpresa = AuthHelper.GetEmpresaId(HttpContext) ?? 0;
            var actual = await Productos.ObtenerAsync(idEmpresa, id);
            if (actual == null) return RedirectToPage("Index");

            Input = new Formulario
            {
                Codigo = actual.Codigo, Descripcion = actual.Descripcion, Tipo = actual.Tipo?.Clave,
                Precio = actual.Precio, IdImpuesto = actual.IdImpuesto, Activo = actual.Activo
            };
            await PrepararAsync(idEmpresa, actual);
            return Page();
        }

        public async Task<IActionResult> OnPostAsync(int id)
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            var idEmpresa = AuthHelper.GetEmpresaId(HttpContext) ?? 0;
            var actual = await Productos.ObtenerAsync(idEmpresa, id);
            if (actual == null) return RedirectToPage("Index");

            // Un texto que no es número queda como error del campo y no llega al servicio como «vacío».
            if (ModelState.IsValid)
            {
                var resultado = await Productos.GuardarAsync(idEmpresa, Datos(id), Usuario);
                if (resultado.Ok)
                {
                    TempData["ProductosMessage"] = "Producto actualizado.";
                    return RedirectToPage("Index");
                }
                foreach (var error in resultado.Errores) ModelState.AddModelError(string.Empty, error);
            }

            await PrepararAsync(idEmpresa, actual);
            return Page();
        }
    }
}
