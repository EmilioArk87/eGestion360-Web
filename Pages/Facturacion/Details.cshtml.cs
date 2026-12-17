using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Models.Facturacion;
using eGestion360Web.Services;
using eGestion360Web.Services.Permisos;

namespace eGestion360Web.Pages.Facturacion
{
    [RequierePermiso("facturacion.factura.ver")]
    public class DetailsModel : PageModel
    {
        private readonly ApplicationDbContext _db;
        public DetailsModel(ApplicationDbContext db) => _db = db;

        public Factura? Factura { get; set; }

        /// <summary>Las notas de crédito y de débito que corrigen esta factura (la factura no cambia: las notas la ajustan).</summary>
        public List<Nota> Notas { get; set; } = new();

        public async Task<IActionResult> OnGetAsync(int id)
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            int idEmpresa = AuthHelper.GetEmpresaId(HttpContext) ?? 0;

            Factura = await _db.Facturas
                .AsNoTracking()
                .Include(f => f.Cliente)
                .Include(f => f.FormaPago)
                .Include(f => f.CondicionPago)
                .Include(f => f.Detalle).ThenInclude(d => d.Producto)
                .Include(f => f.Detalle).ThenInclude(d => d.Impuesto)
                .FirstOrDefaultAsync(f => f.IdFactura == id && f.IdEmpresa == idEmpresa && !f.Eliminado);

            if (Factura == null) return RedirectToPage("Index");

            Notas = await _db.Notas.AsNoTracking()
                .Where(n => n.IdFacturaOrigen == id && n.IdEmpresa == idEmpresa && !n.Eliminado)
                .OrderBy(n => n.FechaEmision).ThenBy(n => n.IdNota)
                .ToListAsync();
            return Page();
        }
    }
}
