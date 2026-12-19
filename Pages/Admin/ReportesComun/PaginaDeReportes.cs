using Microsoft.AspNetCore.Mvc.RazorPages;
using eGestion360Web.Models.Plataforma;
using eGestion360Web.Models.Reportes;
using eGestion360Web.Services;
using eGestion360Web.Services.Derechos;
using eGestion360Web.Services.Navegacion;
using eGestion360Web.Services.Permisos;
using eGestion360Web.Services.Reportes;

namespace eGestion360Web.Pages.Admin.ReportesComun
{
    /// <summary>
    /// Desde dónde se administran los reportes (ADR-031, RP10 y RP14): el sitio de la plataforma trabaja los globales y el de la empresa los
    /// suyos. Las pantallas son las mismas; cambian los permisos y los textos.
    /// </summary>
    public sealed record AreaDeReportes(bool EsPlataforma, string Titulo, string PermisoDeEditar, string PermisoDePublicar)
    {
        public static readonly AreaDeReportes Plataforma = new(true, "Reportes globales", "plataforma.reportes.editar", "plataforma.reportes.publicar");

        public static readonly AreaDeReportes Empresa = new(false, "Reportes y formatos", "administracion.reportes.editar", "administracion.reportes.publicar");
    }

    /// <summary>
    /// Lo común a las pantallas de reportes. Las reglas están en <see cref="IGestionDeReportes"/>; aquí se decide qué se muestra. Quién entra lo
    /// dice el <c>[RequierePermiso]</c> de cada página, y cada acción que escribe se declara en la página con el suyo: así lo ven las pruebas
    /// de permisos y de auditoría.
    /// </summary>
    public abstract class PaginaDeReportes : PageModel
    {
        /// <summary>Clave de <c>TempData</c> con el aviso que sigue a una acción hecha.</summary>
        public const string ClaveDelMensaje = "ReportesMensaje";

        private static readonly TimeZoneInfo Zona = ZonaHorariaHonduras.Obtener();

        protected PaginaDeReportes(AreaDeReportes area, IGestionDeReportes reportes, RegistroDeFuentes fuentes)
        {
            Area = area;
            Reportes = reportes;
            Fuentes = fuentes;
        }

        public AreaDeReportes Area { get; }

        protected IGestionDeReportes Reportes { get; }

        protected RegistroDeFuentes Fuentes { get; }

        public bool PuedeEditar => this.Puede(Area.PermisoDeEditar);

        public bool PuedePublicar => this.Puede(Area.PermisoDePublicar);

        /// <summary>
        /// Una empresa solo ve los reportes de los módulos que tiene contratados y activos. El operador en soporte no está en ninguna empresa: se
        /// le muestran los de los módulos que incluye el plan del suscriptor.
        /// </summary>
        protected bool ModuloDisponible(string modulo)
        {
            if (Area.EsPlataforma) return true;
            if (!AuthHelper.EnPlataforma(HttpContext)) return AuthHelper.HasModulo(HttpContext, modulo);
            return HttpContext.Items.TryGetValue(EstadoDelTenantMiddleware.ClaveDerechos, out var evaluados)
                   && evaluados is DerechosDeLaPeticion derechos && derechos.Tenant.Concede(CodigosDeDerecho.DeModulo(modulo));
        }

        /// <summary>El reporte, si existe para quien mira y su módulo está disponible; nulo si no.</summary>
        protected async Task<DetalleDeReporte?> BuscarAsync(int idReporte, CancellationToken ct)
            => await Reportes.ObtenerAsync(idReporte, ct) is { } detalle && ModuloDisponible(detalle.Resumen.Modulo) ? detalle : null;

        // ── Textos ──────────────────────────────────────────────────────────

        public static string Fecha(DateTime utc)
            => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zona).ToString("dd/MM/yyyy HH:mm");

        public static string NombreDelModulo(string modulo) => ModeloNavegacion.Modulo(modulo)?.Titulo ?? modulo;

        public static string NombreDelMotor(string motor) => motor == MotorDePlantilla.Pdfme ? "Diseñador" : "Formato anterior (HTML)";

        public static string NombreDelEstado(string estado) => estado switch
        {
            EstadosVersionReporte.Borrador => "Borrador",
            EstadosVersionReporte.Publicada => "Publicada",
            EstadosVersionReporte.Archivada => "Archivada",
            _ => estado,
        };

        public static string NombreDeLaAccion(string accion) => accion switch
        {
            AccionesBitacoraReporte.CrearReporte => "Alta del reporte",
            AccionesBitacoraReporte.CrearBorrador => "Borrador abierto",
            AccionesBitacoraReporte.EditarBorrador => "Borrador guardado",
            AccionesBitacoraReporte.DescartarBorrador => "Borrador descartado",
            AccionesBitacoraReporte.Publicar => "Publicación",
            AccionesBitacoraReporte.Archivar => "Versión archivada",
            AccionesBitacoraReporte.ClonarGlobal => "Personalización del global",
            AccionesBitacoraReporte.Revertir => "Vuelta a otra versión",
            AccionesBitacoraReporte.Activar => "Reporte activado",
            AccionesBitacoraReporte.Desactivar => "Reporte desactivado",
            _ => accion,
        };
    }
}
