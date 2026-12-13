using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Models.Facturacion;
using eGestion360Web.Services;
using eGestion360Web.Services.Facturacion;
using eGestion360Web.Services.Permisos;

namespace eGestion360Web.Pages.Facturacion.Fiscal
{
    [RequierePermiso("facturacion.fiscal.editar")]
    public class PuntoModel : PageModel
    {
        private readonly ApplicationDbContext _db;
        private readonly IConfiguracionFiscalService _fiscal;

        public PuntoModel(ApplicationDbContext db, IConfiguracionFiscalService fiscal)
        {
            _db = db;
            _fiscal = fiscal;
        }

        [BindProperty(SupportsGet = true)] public int Id { get; set; }
        [BindProperty] public PuntoInput Input { get; set; } = new();
        public List<SelectListItem> Establecimientos { get; private set; } = new();

        public class PuntoInput
        {
            public int IdEstablecimiento { get; set; }
            public string? Codigo { get; set; }
            public string? Nombre { get; set; }
            public string Tipo { get; set; } = TipoPuntoEmision.Fijo;
            public bool Activo { get; set; } = true;
        }

        public async Task<IActionResult> OnGetAsync(int idEstablecimiento)
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");
            var idEmpresa = AuthHelper.GetEmpresaId(HttpContext) ?? 0;
            if (idEmpresa <= 0) return RedirectToPage("Index");

            if (Id == 0)
            {
                Input.IdEstablecimiento = idEstablecimiento;
                var codigos = await _db.FiscalPuntosEmision
                    .Where(p => p.IdEmpresa == idEmpresa && p.IdEstablecimiento == idEstablecimiento)
                    .Select(p => p.Codigo).ToListAsync();
                Input.Codigo = Enumerable.Range(1, 999).Select(n => n.ToString("D3")).FirstOrDefault(c => !codigos.Contains(c));
            }
            else
            {
                var actual = await _db.FiscalPuntosEmision.AsNoTracking()
                    .FirstOrDefaultAsync(p => p.IdPuntoEmision == Id && p.IdEmpresa == idEmpresa);
                if (actual is null) return RedirectToPage("Index");

                Input = new PuntoInput
                {
                    IdEstablecimiento = actual.IdEstablecimiento, Codigo = actual.Codigo, Nombre = actual.Nombre, Tipo = actual.Tipo, Activo = actual.Activo
                };
            }

            await CargarAsync(idEmpresa);
            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");
            var idEmpresa = AuthHelper.GetEmpresaId(HttpContext) ?? 0;

            var resultado = await _fiscal.GuardarPuntoAsync(
                idEmpresa,
                new DatosDePunto(Id, Input.IdEstablecimiento, Input.Codigo, Input.Nombre, Input.Tipo, Input.Activo),
                HttpContext.Session.GetString("Username") ?? "system");

            if (!resultado.Ok)
            {
                foreach (var error in resultado.Errores) ModelState.AddModelError(string.Empty, error);
                await CargarAsync(idEmpresa);
                return Page();
            }

            TempData["FiscalMessage"] = "Punto de emisión guardado.";
            return RedirectToPage("Index");
        }

        private async Task CargarAsync(int idEmpresa)
            => Establecimientos = await _db.FiscalEstablecimientos.AsNoTracking()
                .Where(e => e.IdEmpresa == idEmpresa)
                .OrderBy(e => e.Codigo)
                .Select(e => new SelectListItem(e.Codigo + " · " + e.Nombre, e.IdEstablecimiento.ToString()))
                .ToListAsync();
    }
}
