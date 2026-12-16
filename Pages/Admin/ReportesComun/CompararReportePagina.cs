using Microsoft.AspNetCore.Mvc;
using eGestion360Web.Models.Reportes;
using eGestion360Web.Services.Reportes;

namespace eGestion360Web.Pages.Admin.ReportesComun
{
    /// <param name="IdReporte">El reporte de la versión: el que se mira o, en una personalización, el global del que salió.</param>
    public sealed record VersionParaComparar(int IdReporte, int IdVersion, string Etiqueta);

    /// <summary>Qué cambió entre dos versiones, elemento por elemento: lo que se revisa antes de publicar (ADR-031).</summary>
    public abstract class CompararReportePagina : PaginaDeReportes
    {
        protected CompararReportePagina(AreaDeReportes area, IGestionDeReportes reportes, RegistroDeFuentes fuentes) : base(area, reportes, fuentes) { }

        [BindProperty(SupportsGet = true)] public int Id { get; set; }

        /// <summary>La versión de antes; sin indicarla, la que está en uso.</summary>
        [BindProperty(SupportsGet = true)] public int? Antes { get; set; }

        /// <summary>La versión de después; sin indicarla, el borrador o la más nueva.</summary>
        [BindProperty(SupportsGet = true)] public int? Despues { get; set; }

        public DetalleDeReporte Detalle { get; private set; } = null!;

        public IReadOnlyList<VersionParaComparar> Opciones { get; private set; } = Array.Empty<VersionParaComparar>();

        public VersionParaComparar? VersionAntes { get; private set; }

        public VersionParaComparar? VersionDespues { get; private set; }

        /// <summary>Los cambios; nulo si no hay dos versiones o si alguna no es del diseñador.</summary>
        public IReadOnlyList<CambioDeElemento>? Cambios { get; private set; }

        public async Task<IActionResult> OnGetAsync(CancellationToken ct)
        {
            if (await BuscarAsync(Id, ct) is not { } detalle) return NotFound();
            Detalle = detalle;

            var opciones = detalle.Versiones
                .Select(v => new VersionParaComparar(Id, v.IdVersion, $"Versión {v.Numero} ({(v.EsActiva ? "en uso" : NombreDelEstado(v.Estado).ToLowerInvariant())})"))
                .ToList();
            // Una personalización también se compara con el global del que salió.
            var global = detalle.EsPropio && !detalle.Resumen.EsGlobal
                ? (await Reportes.ListarAsync(ct)).FirstOrDefault(r => r.EsGlobal && r.IdPersonalizacion == Id)
                : null;
            if (global?.IdVersionActiva is { } idDelGlobal)
                opciones.Add(new VersionParaComparar(global.IdReporte, idDelGlobal, $"Versión {global.VersionActiva} de la plataforma (en uso)"));
            Opciones = opciones;
            if (opciones.Count < 2) return Page();

            var borrador = detalle.Versiones.FirstOrDefault(v => v.Estado == EstadosVersionReporte.Borrador);
            VersionDespues = Opcion(Despues) ?? Opcion(borrador?.IdVersion) ?? opciones[0];
            VersionAntes = Opcion(Antes) ?? Opcion(detalle.Resumen.IdVersionActiva);
            if (VersionAntes == null || (Antes == null && VersionAntes == VersionDespues)) VersionAntes = opciones.First(o => o != VersionDespues);

            if (await Reportes.ObtenerVersionAsync(VersionAntes.IdReporte, VersionAntes.IdVersion, ct) is { Motor: MotorDePlantilla.Pdfme } antes
                && await Reportes.ObtenerVersionAsync(VersionDespues.IdReporte, VersionDespues.IdVersion, ct) is { Motor: MotorDePlantilla.Pdfme } despues)
                Cambios = ComparadorDePlantillas.Comparar(antes.Contenido, despues.Contenido);
            return Page();

            VersionParaComparar? Opcion(int? idVersion) => opciones.FirstOrDefault(o => o.IdVersion == idVersion);
        }
    }
}
