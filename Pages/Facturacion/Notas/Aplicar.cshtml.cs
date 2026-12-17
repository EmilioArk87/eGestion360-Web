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
    /// <summary>
    /// Aplica el saldo a favor que dejó una nota de crédito a otras facturas pendientes del mismo cliente. Es lo mismo que aplicar
    /// el saldo a favor de un pago, y por eso pide el mismo permiso.
    /// </summary>
    [RequierePermiso("facturacion.pago.aplicar")]
    public class AplicarModel : PageModel
    {
        private readonly ApplicationDbContext _db;
        private readonly INotaService _notas;
        public AplicarModel(ApplicationDbContext db, INotaService notas)
        {
            _db = db;
            _notas = notas;
        }

        public Nota? Nota { get; set; }
        public List<FacturaPendiente> FacturasPendientes { get; set; } = new();

        public class FacturaPendiente
        {
            public int IdFactura { get; set; }
            public string Doc { get; set; } = "";
            public DateTime FechaEmision { get; set; }
            public DateTime? FechaVencimiento { get; set; }
            public decimal Total { get; set; }
            public decimal Saldo { get; set; }
        }

        [BindProperty] public List<AplicacionItem> Aplicaciones { get; set; } = new();
        public class AplicacionItem
        {
            public int IdFactura { get; set; }
            public decimal Monto { get; set; }

            /// <summary>La casilla de la fila. La aplicación no la usa: sirve para repintar la tabla igual tras un rechazo.</summary>
            public bool Marcada { get; set; }
        }

        /// <summary>Lo capturado para una factura antes de un rechazo; se busca por identificador, no por posición.</summary>
        public AplicacionItem Capturado(int idFactura)
            => Aplicaciones.FirstOrDefault(a => a.IdFactura == idFactura) ?? new AplicacionItem { IdFactura = idFactura };

        public async Task<IActionResult> OnGetAsync(int id)
        {
            if (!await CargarAsync(id)) return RedirectToPage("Index");
            return Page();
        }

        public async Task<IActionResult> OnPostAsync(int id)
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            int idEmpresa = AuthHelper.GetEmpresaId(HttpContext) ?? 0;
            var usuario = HttpContext.Session.GetString("Username") ?? "system";

            var apl = (Aplicaciones ?? new())
                .Where(a => a.IdFactura > 0 && a.Monto > 0)
                .Select(a => new AplicacionInput { IdFactura = a.IdFactura, Monto = a.Monto })
                .ToList();

            if (apl.Count == 0)
            {
                ModelState.AddModelError(string.Empty, "Indique al menos una aplicación con monto > 0.");
                if (!await CargarAsync(id)) return RedirectToPage("Index");
                return Page();
            }

            var r = await _notas.AplicarSaldoAFavorAsync(new AplicarNotaInput
            {
                IdEmpresa = idEmpresa, IdNota = id, Aplicaciones = apl, Usuario = usuario
            });

            if (!r.Ok)
            {
                foreach (var e in r.Errores) ModelState.AddModelError(string.Empty, e);
                if (!await CargarAsync(id)) return RedirectToPage("Index");
                return Page();
            }

            TempData["NotasMessage"] = $"Saldo aplicado. Restante: {r.SaldoFavorRestante:N2}.";
            return RedirectToPage("Details", new { id });
        }

        private async Task<bool> CargarAsync(int id)
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return false;
            int idEmpresa = AuthHelper.GetEmpresaId(HttpContext) ?? 0;

            Nota = await _db.Notas.AsNoTracking()
                .Include(n => n.Cliente)
                .FirstOrDefaultAsync(n => n.IdNota == id && n.IdEmpresa == idEmpresa && !n.Eliminado);

            if (Nota == null || Nota.Tipo != NotaTipo.Credito || Nota.Estado != "emitida" || Nota.SaldoFavor <= 0m) return false;

            FacturasPendientes = await _db.Facturas.AsNoTracking()
                .Where(f => f.IdEmpresa == idEmpresa
                         && f.IdCliente == Nota.IdCliente
                         && !f.Eliminado
                         && (f.Estado == FacturaEstado.Emitida || f.Estado == FacturaEstado.ParcialmentePagada)
                         && f.SaldoPendiente > 0
                         && f.Moneda == Nota.Moneda)
                .OrderBy(f => f.FechaEmision)
                .Select(f => new FacturaPendiente
                {
                    IdFactura = f.IdFactura,
                    Doc = NumeracionFiscal.Visible(f.Serie, f.Numero),
                    FechaEmision = f.FechaEmision,
                    FechaVencimiento = f.FechaVencimiento,
                    Total = f.Total,
                    Saldo = f.SaldoPendiente
                })
                .ToListAsync();
            return true;
        }
    }
}
