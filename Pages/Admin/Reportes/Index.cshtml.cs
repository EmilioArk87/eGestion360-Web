using eGestion360Web.Pages.Admin.ReportesComun;
using eGestion360Web.Services.Permisos;
using eGestion360Web.Services.Reportes;

namespace eGestion360Web.Pages.Admin.Reportes
{
    /// <summary>Lista: los reportes de la empresa y los globales que puede personalizar (ADR-031, etapa R2d).</summary>
    [RequierePermiso("administracion.reportes.ver")]
    public sealed class IndexModel : ListaDeReportesPagina
    {
        public IndexModel(IGestionDeReportes reportes, RegistroDeFuentes fuentes) : base(AreaDeReportes.Empresa, reportes, fuentes) { }
    }
}
