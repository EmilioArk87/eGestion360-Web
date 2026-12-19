using Microsoft.AspNetCore.Mvc;
using eGestion360Web.Pages.Admin.ReportesComun;
using eGestion360Web.Services.Permisos;
using eGestion360Web.Services.Reportes;

namespace eGestion360Web.Pages.Admin.Reportes
{
    /// <summary>Alta de un reporte de la empresa (RP21).</summary>
    [RequierePermiso("administracion.reportes.editar")]
    public sealed class NuevoModel : NuevoReportePagina
    {
        public NuevoModel(IGestionDeReportes reportes, RegistroDeFuentes fuentes) : base(AreaDeReportes.Empresa, reportes, fuentes) { }

        [RequierePermiso("administracion.reportes.editar")]
        public Task<IActionResult> OnPostAsync(CancellationToken ct) => CrearAsync(ct);
    }
}
