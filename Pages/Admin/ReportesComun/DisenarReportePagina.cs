using Microsoft.AspNetCore.Mvc;
using eGestion360Web.Models.Reportes;
using eGestion360Web.Services.Reportes;

namespace eGestion360Web.Pages.Admin.ReportesComun
{
    /// <summary>
    /// El diseñador del borrador (ADR-031, RP11 y RP13). La página entrega la plantilla y guarda por llamadas de datos, para no perder el diseño
    /// si algo falla; la vista previa y la hoja de prueba se generan en el navegador con datos inventados y no dejan registro (RP8).
    /// </summary>
    public abstract class DisenarReportePagina : PaginaDeReportes
    {
        protected DisenarReportePagina(AreaDeReportes area, IGestionDeReportes reportes, RegistroDeFuentes fuentes) : base(area, reportes, fuentes) { }

        [BindProperty(SupportsGet = true)] public int Id { get; set; }

        public DetalleDeReporte Detalle { get; private set; } = null!;

        public ContenidoDeVersion Borrador { get; private set; } = null!;

        public IFuenteDeReporte Fuente { get; private set; } = null!;

        public async Task<IActionResult> OnGetAsync(CancellationToken ct)
        {
            if (await BuscarAsync(Id, ct) is not { } detalle) return NotFound();

            var abierto = detalle.EsPropio ? detalle.Versiones.FirstOrDefault(v => v.Estado == EstadosVersionReporte.Borrador) : null;
            if (abierto == null) return AlDetalle("Este reporte no tiene un borrador abierto.");
            if (abierto.Motor != MotorDePlantilla.Pdfme) return AlDetalle("Este borrador no se hizo con el diseñador: descártalo y abre uno nuevo.");
            if (Fuentes.Buscar(detalle.Resumen.FuenteDatos) is not { } fuente)
                return AlDetalle($"La fuente de datos «{detalle.Resumen.FuenteDatos}» ya no está en la aplicación: este reporte no se puede cambiar.");
            if (await Reportes.ObtenerVersionAsync(Id, abierto.IdVersion, ct) is not { } borrador) return AlDetalle("Este reporte no tiene un borrador abierto.");

            (Detalle, Borrador, Fuente) = (detalle, borrador, fuente);
            return Page();
        }

        /// <summary>Mantiene la sesión mientras se diseña: mover elementos no hace peticiones y la sesión vence por inactividad.</summary>
        public IActionResult OnGetSigo() => new NoContentResult();

        protected async Task<IActionResult> GuardarAsync(string? contenido, string? huella, CancellationToken ct)
        {
            if (await BuscarAsync(Id, ct) == null) return Respuesta(ResultadoDeReporte.Fallo("El reporte no existe o ya no está disponible."));
            return Respuesta(await Reportes.GuardarBorradorAsync(Id, contenido, huella, ct));
        }

        /// <summary>Las mismas reglas que al guardar, sin guardar nada.</summary>
        protected async Task<IActionResult> ValidarAsync(string? contenido, CancellationToken ct)
        {
            if (await BuscarAsync(Id, ct) is not { } detalle || Fuentes.Buscar(detalle.Resumen.FuenteDatos) is not { } fuente)
                return Respuesta(ResultadoDeReporte.Fallo("El reporte no existe o ya no está disponible."));
            var errores = ValidadorDePlantillaPdfme.Validar(contenido, fuente.Campos.Select(c => c.Nombre));
            return Respuesta(errores.Count == 0 ? ResultadoDeReporte.Exito(Id) : ResultadoDeReporte.Fallo(errores.ToArray()));
        }

        private static JsonResult Respuesta(ResultadoDeReporte r) => new(new { ok = r.Ok, errores = r.Errores, huella = r.Huella, hora = Fecha(DateTime.UtcNow)[11..] });

        private RedirectToPageResult AlDetalle(string mensaje)
        {
            TempData[ClaveDelMensaje] = mensaje;
            return RedirectToPage("Detalle", new { id = Id });
        }
    }
}
