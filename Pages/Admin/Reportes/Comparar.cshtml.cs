using eGestion360Web.Pages.Admin.ReportesComun;
using eGestion360Web.Services.Permisos;
using eGestion360Web.Services.Reportes;

namespace eGestion360Web.Pages.Admin.Reportes
{
    /// <summary>Qué cambió entre dos versiones de un reporte de la empresa.</summary>
    [RequierePermiso("administracion.reportes.ver")]
    public sealed class CompararModel : CompararReportePagina
    {
        public CompararModel(IGestionDeReportes reportes, RegistroDeFuentes fuentes) : base(AreaDeReportes.Empresa, reportes, fuentes) { }
    }
}
