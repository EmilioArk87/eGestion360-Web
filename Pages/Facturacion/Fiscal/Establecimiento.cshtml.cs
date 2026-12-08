using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Services;
using eGestion360Web.Services.Facturacion;
using eGestion360Web.Services.Permisos;

namespace eGestion360Web.Pages.Facturacion.Fiscal
{
    [RequierePermiso("facturacion.fiscal.editar")]
    public class EstablecimientoModel : PageModel
    {
        private readonly ApplicationDbContext _db;
        private readonly IConfiguracionFiscalService _fiscal;

        public EstablecimientoModel(ApplicationDbContext db, IConfiguracionFiscalService fiscal)
        {
            _db = db;
            _fiscal = fiscal;
        }

        [BindProperty(SupportsGet = true)] public int Id { get; set; }
        [BindProperty] public EstablecimientoInput Input { get; set; } = new();

        public class EstablecimientoInput
        {
            public string? Codigo { get; set; }
            public string? Nombre { get; set; }
            public string? Direccion { get; set; }
            public string? Telefono { get; set; }
            public bool Activo { get; set; } = true;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");
            var idEmpresa = AuthHelper.GetEmpresaId(HttpContext) ?? 0;
            if (idEmpresa <= 0) return RedirectToPage("Index");

            if (Id == 0)
            {
                // El primero que se propone es la casa matriz (000).
                var codigos = await _db.FiscalEstablecimientos.Where(e => e.IdEmpresa == idEmpresa).Select(e => e.Codigo).ToListAsync();
                Input.Codigo = Enumerable.Range(0, 1000).Select(n => n.ToString("D3")).FirstOrDefault(c => !codigos.Contains(c));
                if (codigos.Count == 0) Input.Nombre = "Casa matriz";
                return Page();
            }

            var actual = await _db.FiscalEstablecimientos.AsNoTracking()
                .FirstOrDefaultAsync(e => e.IdEstablecimiento == Id && e.IdEmpresa == idEmpresa);
            if (actual is null) return RedirectToPage("Index");

            Input = new EstablecimientoInput
            {
                Codigo = actual.Codigo, Nombre = actual.Nombre, Direccion = actual.Direccion, Telefono = actual.Telefono, Activo = actual.Activo
            };
            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            var resultado = await _fiscal.GuardarEstablecimientoAsync(
                AuthHelper.GetEmpresaId(HttpContext) ?? 0,
                new DatosDeEstablecimiento(Id, Input.Codigo, Input.Nombre, Input.Direccion, Input.Telefono, Input.Activo),
                HttpContext.Session.GetString("Username") ?? "system");

            if (!resultado.Ok)
            {
                foreach (var error in resultado.Errores) ModelState.AddModelError(string.Empty, error);
                return Page();
            }

            TempData["FiscalMessage"] = "Establecimiento guardado.";
            return RedirectToPage("Index");
        }
    }
}
