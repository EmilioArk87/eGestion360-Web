using Microsoft.AspNetCore.Mvc;
using eGestion360Web.Pages.Admin.ReportesComun;
using eGestion360Web.Services.Permisos;
using eGestion360Web.Services.Reportes;

namespace eGestion360Web.Pages.Admin.Reportes
{
    /// <summary>Un reporte: verlo basta con «ver»; abrir y descartar borradores pide «editar»; lo que cambia qué se imprime, «publicar» (RP14).</summary>
    [RequierePermiso("administracion.reportes.ver")]
    public sealed class DetalleModel : DetalleDeReportePagina
    {
        public DetalleModel(IGestionDeReportes reportes, RegistroDeFuentes fuentes) : base(AreaDeReportes.Empresa, reportes, fuentes) { }

        [RequierePermiso("administracion.reportes.editar")]
        public Task<IActionResult> OnPostBorradorAsync(CancellationToken ct) => AbrirBorradorAsync(ct);

        [RequierePermiso("administracion.reportes.editar")]
        public Task<IActionResult> OnPostDescartarAsync(string? huella, CancellationToken ct) => DescartarAsync(huella, ct);

        [RequierePermiso("administracion.reportes.publicar")]
        public Task<IActionResult> OnPostPublicarAsync(string? huella, string? motivo, CancellationToken ct) => PublicarAsync(huella, motivo, ct);

        [RequierePermiso("administracion.reportes.publicar")]
        public Task<IActionResult> OnPostRevertirAsync(int idVersion, int? idVersionActiva, string? motivo, CancellationToken ct)
            => RevertirAsync(idVersion, idVersionActiva, motivo, ct);

        [RequierePermiso("administracion.reportes.publicar")]
        public Task<IActionResult> OnPostArchivarAsync(int idVersion, string? motivo, CancellationToken ct) => ArchivarAsync(idVersion, motivo, ct);

        [RequierePermiso("administracion.reportes.publicar")]
        public Task<IActionResult> OnPostEstadoAsync(bool activo, string? motivo, CancellationToken ct) => CambiarEstadoAsync(activo, motivo, ct);
    }
}
