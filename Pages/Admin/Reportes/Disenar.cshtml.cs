using Microsoft.AspNetCore.Mvc;
using eGestion360Web.Pages.Admin.ReportesComun;
using eGestion360Web.Services.Permisos;
using eGestion360Web.Services.Reportes;

namespace eGestion360Web.Pages.Admin.Reportes
{
    /// <summary>El diseñador del borrador de un reporte de la empresa (RP11, RP13).</summary>
    [RequierePermiso("administracion.reportes.editar")]
    public sealed class DisenarModel : DisenarReportePagina
    {
        public DisenarModel(IGestionDeReportes reportes, RegistroDeFuentes fuentes) : base(AreaDeReportes.Empresa, reportes, fuentes) { }

        [RequierePermiso("administracion.reportes.editar")]
        public Task<IActionResult> OnPostGuardarAsync(string? contenido, string? huella, CancellationToken ct) => GuardarAsync(contenido, huella, ct);

        [RequierePermiso("administracion.reportes.editar")]
        public Task<IActionResult> OnPostValidarAsync(string? contenido, CancellationToken ct) => ValidarAsync(contenido, ct);
    }
}
