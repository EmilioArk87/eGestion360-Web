using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Models.Facturacion;
using eGestion360Web.Services;
using eGestion360Web.Services.Facturacion;
using eGestion360Web.Services.Permisos;

namespace eGestion360Web.Pages.Facturacion.Fiscal
{
    [RequierePermiso("facturacion.fiscal.editar")]
    public class EmisorModel : PageModel
    {
        private readonly ApplicationDbContext _db;
        private readonly IConfiguracionFiscalService _fiscal;

        public EmisorModel(ApplicationDbContext db, IConfiguracionFiscalService fiscal)
        {
            _db = db;
            _fiscal = fiscal;
        }

        [BindProperty] public EmisorInput Input { get; set; } = new();

        public class EmisorInput
        {
            public string? Rtn { get; set; }
            public string? RazonSocial { get; set; }
            public string? NombreComercial { get; set; }
            public string? Direccion { get; set; }
            public string? Telefono { get; set; }
            public string? Correo { get; set; }
            public decimal? MontoIdentificacion { get; set; }
        }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");
            var idEmpresa = AuthHelper.GetEmpresaId(HttpContext) ?? 0;
            if (idEmpresa <= 0) return RedirectToPage("Index");

            var emisor = await _db.FiscalDatosEmisor.AsNoTracking().FirstOrDefaultAsync(e => e.IdEmpresa == idEmpresa);
            if (emisor is not null)
            {
                Input = new EmisorInput
                {
                    Rtn = emisor.Rtn, RazonSocial = emisor.RazonSocial, NombreComercial = emisor.NombreComercial,
                    Direccion = emisor.Direccion, Telefono = emisor.Telefono, Correo = emisor.Correo,
                    MontoIdentificacion = emisor.MontoIdentificacionConsumidor
                };
            }
            else
            {
                // La primera vez se proponen los datos que la empresa ya tiene.
                var empresa = await _db.Empresas.AsNoTracking().FirstOrDefaultAsync(e => e.IdEmpresa == idEmpresa);
                Input = new EmisorInput
                {
                    Rtn = empresa?.IdentificadorFiscal, RazonSocial = empresa?.RazonSocial, NombreComercial = empresa?.NombreComercial,
                    MontoIdentificacion = FiscalDatosEmisor.MontoIdentificacionPorDefecto
                };
            }

            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            var resultado = await _fiscal.GuardarEmisorAsync(
                AuthHelper.GetEmpresaId(HttpContext) ?? 0,
                new DatosDeEmisor(Input.Rtn, Input.RazonSocial, Input.NombreComercial, Input.Direccion, Input.Telefono, Input.Correo,
                    Input.MontoIdentificacion),
                HttpContext.Session.GetString("Username") ?? "system");

            if (!resultado.Ok)
            {
                foreach (var error in resultado.Errores) ModelState.AddModelError(string.Empty, error);
                return Page();
            }

            TempData["FiscalMessage"] = "Datos del emisor guardados.";
            return RedirectToPage("Index");
        }
    }
}
