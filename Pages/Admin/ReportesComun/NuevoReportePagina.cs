using Microsoft.AspNetCore.Mvc;
using eGestion360Web.Services.Reportes;

namespace eGestion360Web.Pages.Admin.ReportesComun
{
    /// <summary>Alta de un reporte (ADR-031, RP21): de qué fuente salen los datos y cómo se llama. El diseño viene después, en una hoja en blanco.</summary>
    public abstract class NuevoReportePagina : PaginaDeReportes
    {
        protected NuevoReportePagina(AreaDeReportes area, IGestionDeReportes reportes, RegistroDeFuentes fuentes) : base(area, reportes, fuentes) { }

        [BindProperty] public string? Fuente { get; set; }
        [BindProperty] public string? Nombre { get; set; }
        [BindProperty] public string? Descripcion { get; set; }

        public IReadOnlyList<IFuenteDeReporte> FuentesDisponibles => Fuentes.Todas.Where(f => ModuloDisponible(f.Modulo)).ToList();

        public IReadOnlyList<string> Errores { get; private set; } = Array.Empty<string>();

        public IActionResult OnGet()
        {
            var disponibles = FuentesDisponibles;
            if (disponibles.Count == 1) Fuente = disponibles[0].Codigo;
            return Page();
        }

        protected async Task<IActionResult> CrearAsync(CancellationToken ct)
        {
            // Una fuente de un módulo que la empresa no tiene se trata como si no existiera, aunque llegue escrita a mano.
            var fuente = Fuentes.Buscar(Fuente) is { } elegida && ModuloDisponible(elegida.Modulo) ? elegida.Codigo : null;
            var resultado = await Reportes.CrearReporteAsync(new NuevoReporte(fuente, Nombre, Descripcion), ct);
            if (resultado.Ok) return RedirectToPage("Disenar", new { id = resultado.IdReporte });

            Errores = resultado.Errores;
            return Page();
        }
    }
}
