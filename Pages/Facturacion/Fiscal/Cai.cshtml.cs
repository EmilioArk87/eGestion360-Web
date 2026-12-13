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
    public class CaiModel : PageModel
    {
        private readonly ApplicationDbContext _db;
        private readonly IConfiguracionFiscalService _fiscal;

        public CaiModel(ApplicationDbContext db, IConfiguracionFiscalService fiscal)
        {
            _db = db;
            _fiscal = fiscal;
        }

        [BindProperty] public CaiInput Input { get; set; } = new();
        public List<SelectListItem> Puntos { get; private set; } = new();

        public class CaiInput
        {
            public int IdPuntoEmision { get; set; }
            public string TipoDocumento { get; set; } = TipoDocumentoFiscal.Factura;
            public string? Modalidad { get; set; }
            public string? Cai { get; set; }
            public int? RangoInicial { get; set; }
            public int? RangoFinal { get; set; }
            public int? ProximoNumero { get; set; }
            public DateOnly? FechaLimiteEmision { get; set; }
        }

        public async Task<IActionResult> OnGetAsync(int idPunto)
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");
            var idEmpresa = AuthHelper.GetEmpresaId(HttpContext) ?? 0;
            if (idEmpresa <= 0) return RedirectToPage("Index");

            Input.IdPuntoEmision = idPunto;
            await CargarAsync(idEmpresa);
            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");
            var idEmpresa = AuthHelper.GetEmpresaId(HttpContext) ?? 0;

            var resultado = await _fiscal.RegistrarCaiAsync(
                idEmpresa,
                new DatosDeAutorizacion(
                    Input.IdPuntoEmision, Input.TipoDocumento, Input.Modalidad, Input.Cai,
                    Input.RangoInicial ?? 0, Input.RangoFinal ?? 0, Input.ProximoNumero, Input.FechaLimiteEmision),
                HttpContext.Session.GetString("Username") ?? "system");

            if (!resultado.Ok)
            {
                foreach (var error in resultado.Errores) ModelState.AddModelError(string.Empty, error);
                await CargarAsync(idEmpresa);
                return Page();
            }

            TempData["FiscalMessage"] = "CAI registrado.";
            return RedirectToPage("Index");
        }

        private async Task CargarAsync(int idEmpresa)
            => Puntos = await _db.FiscalPuntosEmision.AsNoTracking()
                .Where(p => p.IdEmpresa == idEmpresa && p.Activo && p.Establecimiento.Activo)
                .OrderBy(p => p.Establecimiento.Codigo).ThenBy(p => p.Codigo)
                .Select(p => new SelectListItem(p.Establecimiento.Codigo + "-" + p.Codigo + " · " + p.Nombre, p.IdPuntoEmision.ToString()))
                .ToListAsync();
    }
}
