using eGestion360Web.Pages.Admin.ReportesComun;
using eGestion360Web.Services.Permisos;
using eGestion360Web.Services.Reportes;

namespace eGestion360Web.Pages.Admin.Reportes
{
    /// <summary>Cómo sale una versión de un reporte de la empresa, con datos inventados (RP13).</summary>
    [RequierePermiso("administracion.reportes.ver")]
    public sealed class VersionModel : VersionDeReportePagina
    {
        public VersionModel(IGestionDeReportes reportes, RegistroDeFuentes fuentes, ILogger<VersionModel> log)
            : base(AreaDeReportes.Empresa, reportes, fuentes, log) { }
    }
}
