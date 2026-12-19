using eGestion360Web.Pages.Admin.ReportesComun;
using eGestion360Web.Services.Permisos;
using eGestion360Web.Services.Reportes;

namespace eGestion360Web.Pages.Admin.ReportesPlataforma
{
    /// <summary>Lista: los reportes globales, que usan las empresas que no tienen el suyo (ADR-031, etapa R2d).</summary>
    [RequierePermiso("plataforma.reportes.ver")]
    public sealed class IndexModel : ListaDeReportesPagina
    {
        public IndexModel(IGestionDeReportes reportes, RegistroDeFuentes fuentes) : base(AreaDeReportes.Plataforma, reportes, fuentes) { }
    }
}
