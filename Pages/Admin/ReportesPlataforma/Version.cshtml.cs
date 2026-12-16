using eGestion360Web.Pages.Admin.ReportesComun;
using eGestion360Web.Services.Permisos;
using eGestion360Web.Services.Reportes;

namespace eGestion360Web.Pages.Admin.ReportesPlataforma
{
    /// <summary>Cómo sale una versión de un reporte de la plataforma, con datos inventados (RP13).</summary>
    [RequierePermiso("plataforma.reportes.ver")]
    public sealed class VersionModel : VersionDeReportePagina
    {
        public VersionModel(IGestionDeReportes reportes, RegistroDeFuentes fuentes, ILogger<VersionModel> log)
            : base(AreaDeReportes.Plataforma, reportes, fuentes, log) { }
    }
}
