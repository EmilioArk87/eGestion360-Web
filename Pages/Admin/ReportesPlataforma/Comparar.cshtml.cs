using eGestion360Web.Pages.Admin.ReportesComun;
using eGestion360Web.Services.Permisos;
using eGestion360Web.Services.Reportes;

namespace eGestion360Web.Pages.Admin.ReportesPlataforma
{
    /// <summary>Qué cambió entre dos versiones de un reporte de la plataforma.</summary>
    [RequierePermiso("plataforma.reportes.ver")]
    public sealed class CompararModel : CompararReportePagina
    {
        public CompararModel(IGestionDeReportes reportes, RegistroDeFuentes fuentes) : base(AreaDeReportes.Plataforma, reportes, fuentes) { }
    }
}
