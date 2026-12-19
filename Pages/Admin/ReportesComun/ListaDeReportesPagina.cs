using Microsoft.AspNetCore.Mvc;
using eGestion360Web.Services.Reportes;

namespace eGestion360Web.Pages.Admin.ReportesComun
{
    /// <summary>La lista de reportes (ADR-031, etapa R2d): los globales en la plataforma; en la empresa, los suyos y los globales que puede usar.</summary>
    public abstract class ListaDeReportesPagina : PaginaDeReportes
    {
        protected ListaDeReportesPagina(AreaDeReportes area, IGestionDeReportes reportes, RegistroDeFuentes fuentes) : base(area, reportes, fuentes) { }

        /// <summary>Los que puede cambiar quien mira.</summary>
        public IReadOnlyList<ResumenDeReporte> Propios { get; private set; } = Array.Empty<ResumenDeReporte>();

        /// <summary>En la empresa, los de la plataforma; vacío en la plataforma.</summary>
        public IReadOnlyList<ResumenDeReporte> DeLaPlataforma { get; private set; } = Array.Empty<ResumenDeReporte>();

        public async Task<IActionResult> OnGetAsync(CancellationToken ct)
        {
            var reportes = (await Reportes.ListarAsync(ct)).Where(r => ModuloDisponible(r.Modulo)).ToList();
            Propios = reportes.Where(r => r.EsGlobal == Area.EsPlataforma).ToList();
            DeLaPlataforma = reportes.Where(r => r.EsGlobal != Area.EsPlataforma).ToList();
            return Page();
        }

        /// <summary>
        /// Si la empresa imprime con su personalización de ese global y no con el global: solo cuenta la que está activa y publicada (RP4).
        /// </summary>
        public bool UsaSuPersonalizacion(ResumenDeReporte global)
            => global.IdPersonalizacion is { } id && Propios.FirstOrDefault(p => p.IdReporte == id) is { Activo: true, IdVersionActiva: not null };
    }
}
