using Microsoft.AspNetCore.Mvc;
using eGestion360Web.Pages.Admin.ReportesComun;
using eGestion360Web.Services.Permisos;
using eGestion360Web.Services.Reportes;

namespace eGestion360Web.Pages.Admin.ReportesPlataforma
{
    /// <summary>El diseñador del borrador de un reporte de la plataforma (RP11, RP13).</summary>
    [RequierePermiso("plataforma.reportes.editar")]
    public sealed class DisenarModel : DisenarReportePagina
    {
        public DisenarModel(IGestionDeReportes reportes, RegistroDeFuentes fuentes) : base(AreaDeReportes.Plataforma, reportes, fuentes) { }

        [RequierePermiso("plataforma.reportes.editar")]
        public Task<IActionResult> OnPostGuardarAsync(string? contenido, string? huella, CancellationToken ct) => GuardarAsync(contenido, huella, ct);

        [RequierePermiso("plataforma.reportes.editar")]
        public Task<IActionResult> OnPostValidarAsync(string? contenido, CancellationToken ct) => ValidarAsync(contenido, ct);
    }
}
