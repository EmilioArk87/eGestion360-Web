using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Models.Facturacion;
using eGestion360Web.Services;
using eGestion360Web.Services.Facturacion;
using eGestion360Web.Services.Permisos;

namespace eGestion360Web.Pages.Facturacion.Notas
{
    [RequierePermiso("facturacion.nota.ver")]
    public class DetailsModel : PageModel
    {
        private readonly ApplicationDbContext _db;
        public DetailsModel(ApplicationDbContext db) => _db = db;

        public Nota? Nota { get; set; }

        /// <summary>Las facturas a las que ya se aplicó parte del saldo a favor de la nota.</summary>
        public List<AplicacionVista> Aplicaciones { get; set; } = new();

        public sealed record AplicacionVista(int IdFactura, string Factura, decimal Monto, DateTime Fecha, string Usuario);

        public async Task<IActionResult> OnGetAsync(int id)
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            int idEmpresa = AuthHelper.GetEmpresaId(HttpContext) ?? 0;

            Nota = await _db.Notas.AsNoTracking()
                .Include(n => n.Cliente)
                .Include(n => n.FacturaOrigen)
                .Include(n => n.Detalle)
                .FirstOrDefaultAsync(n => n.IdNota == id && n.IdEmpresa == idEmpresa && !n.Eliminado);
            if (Nota is null) return RedirectToPage("Index");

            var aplicaciones = await _db.NotaAplicaciones.AsNoTracking()
                .Include(a => a.Factura)
                .Where(a => a.IdNota == id)
                .OrderBy(a => a.FechaAplicacion)
                .ToListAsync();
            Aplicaciones = aplicaciones
                .Select(a => new AplicacionVista(
                    a.IdFactura, NumeracionFiscal.Visible(a.Factura.Serie, a.Factura.Numero), a.Monto, a.FechaAplicacion, a.CreadoPor))
                .ToList();

            return Page();
        }
    }
}
