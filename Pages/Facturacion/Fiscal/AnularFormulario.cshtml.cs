using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using eGestion360Web.Models.Facturacion;
using eGestion360Web.Services;
using eGestion360Web.Services.Facturacion;
using eGestion360Web.Services.Permisos;

namespace eGestion360Web.Pages.Facturacion.Fiscal
{
    [RequierePermiso("facturacion.factura.anular")]
    public class AnularFormularioModel : PageModel
    {
        private readonly IConfiguracionFiscalService _fiscal;
        private readonly TimeProvider _reloj;

        public AnularFormularioModel(IConfiguracionFiscalService fiscal, TimeProvider reloj)
        {
            _fiscal = fiscal;
            _reloj = reloj;
        }

        [BindProperty] public AnularInput Input { get; set; } = new();

        /// <summary>Solo los puntos que emiten en formularios de imprenta.</summary>
        public IReadOnlyList<PuntoParaEmitir> Puntos { get; private set; } = Array.Empty<PuntoParaEmitir>();

        public class AnularInput
        {
            public int IdPuntoEmision { get; set; }
            public int? Numero { get; set; }
            public DateTime FechaDocumento { get; set; }
            public string? Motivo { get; set; }
        }

        public async Task<IActionResult> OnGetAsync(int idPunto)
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            await CargarAsync(AuthHelper.GetEmpresaId(HttpContext) ?? 0);
            Input.IdPuntoEmision = idPunto != 0 ? idPunto : Puntos.Count == 1 ? Puntos[0].IdPuntoEmision : 0;
            Input.FechaDocumento = ZonaHorariaHonduras.Hoy(_reloj).ToDateTime(TimeOnly.MinValue);
            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");
            var idEmpresa = AuthHelper.GetEmpresaId(HttpContext) ?? 0;

            var resultado = await _fiscal.AnularFormularioAsync(
                idEmpresa, Input.IdPuntoEmision, Input.Numero ?? 0, Input.FechaDocumento, Input.Motivo,
                HttpContext.Session.GetString("Username") ?? "system");

            if (!resultado.Ok)
            {
                foreach (var error in resultado.Errores) ModelState.AddModelError(string.Empty, error);
                await CargarAsync(idEmpresa);
                return Page();
            }

            TempData["FiscalMessage"] = $"Formulario {Input.Numero:D8} registrado como anulado.";
            return RedirectToPage(new { idPunto = Input.IdPuntoEmision });
        }

        private async Task CargarAsync(int idEmpresa)
            => Puntos = idEmpresa > 0
                ? (await _fiscal.PuntosParaEmitirAsync(idEmpresa, TipoDocumentoFiscal.Factura))
                    .Where(p => p.Modalidad == ModalidadFiscal.Imprenta).ToList()
                : Array.Empty<PuntoParaEmitir>();
    }
}
