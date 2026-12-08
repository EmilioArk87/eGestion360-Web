using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using eGestion360Web.Services;
using eGestion360Web.Services.Catalogos;
using eGestion360Web.Services.Permisos;

namespace eGestion360Web.Pages.Catalogos.Productos
{
    [RequierePermiso("catalogos.productos.ver")]
    public class IndexModel : PageModel
    {
        private readonly IServicioDeProductos _productos;

        public IndexModel(IServicioDeProductos productos) => _productos = productos;

        [BindProperty(SupportsGet = true)]
        public string? Search { get; set; }

        public IReadOnlyList<ProductoDelCatalogo> Filas { get; private set; } = Array.Empty<ProductoDelCatalogo>();

        /// <summary>La sesión no tiene empresa (el administrador general sin entrar a una).</summary>
        public bool SinEmpresa { get; private set; }

        /// <summary>La empresa no tiene impuestos que se puedan facturar.</summary>
        public bool SinImpuestos { get; private set; }

        /// <summary>Productos activos cuyo impuesto ya no se puede facturar: en la factura quedarían sin impuesto.</summary>
        public int ActivosSinImpuesto { get; private set; }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            var idEmpresa = AuthHelper.GetEmpresaId(HttpContext) ?? 0;
            if (idEmpresa <= 0)
            {
                SinEmpresa = true;
                return Page();
            }

            var todos = await _productos.ListarAsync(idEmpresa);
            ActivosSinImpuesto = todos.Count(p => p.Activo && !p.ImpuestoDisponible);
            SinImpuestos = (await _productos.ImpuestosDisponiblesAsync(idEmpresa)).Count == 0;
            Filas = string.IsNullOrWhiteSpace(Search) ? todos : await _productos.ListarAsync(idEmpresa, Search);
            return Page();
        }
    }
}
