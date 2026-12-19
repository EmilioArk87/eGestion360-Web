using Microsoft.AspNetCore.Mvc;
using eGestion360Web.Services.Reportes;

namespace eGestion360Web.Pages.Admin.ReportesComun
{
    /// <summary>
    /// Cómo sale una versión, con los datos inventados de su fuente (RP13). Las del diseñador se generan en el navegador; las del formato anterior,
    /// en el servidor, y se muestran en un marco aislado.
    /// </summary>
    public abstract class VersionDeReportePagina : PaginaDeReportes
    {
        private readonly ILogger _log;

        protected VersionDeReportePagina(AreaDeReportes area, IGestionDeReportes reportes, RegistroDeFuentes fuentes, ILogger log) : base(area, reportes, fuentes)
            => _log = log;

        [BindProperty(SupportsGet = true)] public int Id { get; set; }

        [BindProperty(SupportsGet = true, Name = "v")] public int IdVersion { get; set; }

        /// <summary>Con las marcas de la hoja impresa, para calibrar.</summary>
        [BindProperty(SupportsGet = true)] public bool Guia { get; set; }

        public DetalleDeReporte Detalle { get; private set; } = null!;

        public VersionEnLista Version { get; private set; } = null!;

        /// <summary>La plantilla para el navegador; nulo si la versión es del formato anterior.</summary>
        public DatosDelDisenador? Datos { get; private set; }

        /// <summary>El HTML completo de una versión del formato anterior; nulo si no se pudo generar.</summary>
        public string? Hoja { get; private set; }

        public async Task<IActionResult> OnGetAsync(CancellationToken ct)
        {
            if (await BuscarAsync(Id, ct) is not { } detalle || detalle.Versiones.FirstOrDefault(x => x.IdVersion == IdVersion) is not { } version
                || await Reportes.ObtenerVersionAsync(Id, IdVersion, ct) is not { } contenido) return NotFound();

            (Detalle, Version) = (detalle, version);
            if (Fuentes.Buscar(detalle.Resumen.FuenteDatos) is { } fuente)
            {
                if (version.Motor == MotorDePlantilla.Pdfme) Datos = DatosDelDisenador.De(contenido, fuente, Url, conHuella: false);
                else Hoja = HojaDelFormatoAnterior(contenido, fuente);
            }
            return Page();
        }

        private string? HojaDelFormatoAnterior(ContenidoDeVersion version, IFuenteDeReporte fuente)
        {
            try
            {
                var modelo = new Dictionary<string, object?>(fuente.Ejemplo.Modelo) { ["modo_guia"] = Guia };
                var hoja = ScribanReporteRenderer.Renderizar(ScribanReporteRenderer.Compilar(version.Contenido, version.Configuracion), modelo);
                return "<!DOCTYPE html><html lang=\"es\"><head><meta charset=\"utf-8\"><style>body{margin:0;background:#e9ecef}</style></head><body>" + hoja + "</body></html>";
            }
            catch (PlantillaDeReporteInvalidaException ex)
            {
                _log.LogWarning(ex, "La versión {IdVersion} del reporte {IdReporte} no se pudo generar con los datos de ejemplo.", version.IdVersion, version.IdReporte);
                return null;
            }
        }
    }
}
