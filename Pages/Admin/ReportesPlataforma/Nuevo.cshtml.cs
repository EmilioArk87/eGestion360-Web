using Microsoft.AspNetCore.Mvc;
using eGestion360Web.Pages.Admin.ReportesComun;
using eGestion360Web.Services.Permisos;
using eGestion360Web.Services.Reportes;

namespace eGestion360Web.Pages.Admin.ReportesPlataforma
{
    /// <summary>Alta de un reporte de la plataforma (RP21).</summary>
    [RequierePermiso("plataforma.reportes.editar")]
    public sealed class NuevoModel : NuevoReportePagina
    {
        public NuevoModel(IGestionDeReportes reportes, RegistroDeFuentes fuentes) : base(AreaDeReportes.Plataforma, reportes, fuentes) { }

        [RequierePermiso("plataforma.reportes.editar")]
        public Task<IActionResult> OnPostAsync(CancellationToken ct) => CrearAsync(ct);
    }
}
