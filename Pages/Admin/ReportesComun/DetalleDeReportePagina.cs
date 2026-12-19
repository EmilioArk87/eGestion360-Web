using Microsoft.AspNetCore.Mvc;
using eGestion360Web.Models.Reportes;
using eGestion360Web.Services.Reportes;

namespace eGestion360Web.Pages.Admin.ReportesComun
{
    /// <summary>Un reporte con su versión en uso, su borrador, sus versiones y su bitácora, y las acciones que cambian cuál se imprime (RP7).</summary>
    public abstract class DetalleDeReportePagina : PaginaDeReportes
    {
        protected DetalleDeReportePagina(AreaDeReportes area, IGestionDeReportes reportes, RegistroDeFuentes fuentes) : base(area, reportes, fuentes) { }

        [BindProperty(SupportsGet = true)] public int Id { get; set; }

        public DetalleDeReporte Detalle { get; private set; } = null!;

        /// <summary>El borrador con su huella, que las acciones devuelven como testigo; nulo si no hay o si el reporte es de otro.</summary>
        public ContenidoDeVersion? Borrador { get; private set; }

        public VersionEnLista? EnUso => Detalle.Versiones.FirstOrDefault(v => v.EsActiva);

        public IReadOnlyList<string> Errores { get; private set; } = Array.Empty<string>();

        /// <summary>Lo escrito al publicar, para no perderlo si la publicación se rechaza.</summary>
        public string? MotivoDePublicar { get; private set; }

        public Task<IActionResult> OnGetAsync(CancellationToken ct) => MostrarAsync(ct);

        protected async Task<IActionResult> AbrirBorradorAsync(CancellationToken ct)
        {
            if (await BuscarAsync(Id, ct) == null) return NotFound();
            var resultado = await Reportes.CrearBorradorAsync(Id, ct);
            if (resultado.Ok) return RedirectToPage("Disenar", new { id = resultado.IdReporte });

            // Ya había un borrador o una personalización (quizá de otra persona, hace un momento): se lleva allí con el aviso.
            if (resultado.IdReporte is { } id && id != Id) return Hecho(resultado.Errores[0], id);
            return await FalloAsync(resultado, ct);
        }

        protected Task<IActionResult> DescartarAsync(string? huella, CancellationToken ct)
            => HacerAsync(() => Reportes.DescartarBorradorAsync(Id, huella, ct), "Borrador descartado.", ct);

        protected Task<IActionResult> PublicarAsync(string? huella, string? motivo, CancellationToken ct)
        {
            MotivoDePublicar = motivo;
            return HacerAsync(() => Reportes.PublicarAsync(Id, huella, motivo, ct), "Versión publicada: desde ahora se imprime con ella.", ct);
        }

        protected Task<IActionResult> RevertirAsync(int idVersion, int? idVersionActiva, string? motivo, CancellationToken ct)
            => HacerAsync(() => Reportes.RevertirAsync(Id, idVersion, idVersionActiva, motivo, ct), "Listo: se imprime otra vez con esa versión.", ct);

        protected Task<IActionResult> ArchivarAsync(int idVersion, string? motivo, CancellationToken ct)
            => HacerAsync(() => Reportes.ArchivarAsync(Id, idVersion, motivo, ct), "Versión archivada.", ct);

        protected Task<IActionResult> CambiarEstadoAsync(bool activo, string? motivo, CancellationToken ct)
            => HacerAsync(() => Reportes.CambiarEstadoAsync(Id, activo, motivo, ct), activo ? "Reporte activado." : "Reporte desactivado.", ct);

        private async Task<IActionResult> HacerAsync(Func<Task<ResultadoDeReporte>> accion, string mensaje, CancellationToken ct)
        {
            if (await BuscarAsync(Id, ct) == null) return NotFound();
            var resultado = await accion();
            return resultado.Ok ? Hecho(mensaje, Id) : await FalloAsync(resultado, ct);
        }

        private RedirectToPageResult Hecho(string mensaje, int id)
        {
            TempData[ClaveDelMensaje] = mensaje;
            return RedirectToPage("Detalle", new { id });
        }

        private Task<IActionResult> FalloAsync(ResultadoDeReporte resultado, CancellationToken ct)
        {
            Errores = resultado.Errores;
            return MostrarAsync(ct);
        }

        private async Task<IActionResult> MostrarAsync(CancellationToken ct)
        {
            if (await BuscarAsync(Id, ct) is not { } detalle) return NotFound();
            Detalle = detalle;
            if (detalle.EsPropio && detalle.Versiones.FirstOrDefault(v => v.Estado == EstadosVersionReporte.Borrador) is { } borrador)
                Borrador = await Reportes.ObtenerVersionAsync(Id, borrador.IdVersion, ct);
            return Page();
        }
    }
}
