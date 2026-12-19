using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using eGestion360Web.Services;
using eGestion360Web.Services.Permisos;
using eGestion360Web.Services.Reportes;

namespace eGestion360Web.Pages.Reportes
{
    /// <summary>
    /// Imprime un registro con cualquier reporte publicado (ADR-031, RP18 y RP22): <c>/Reportes/Imprimir?reporte=…&amp;id=…</c>. Las reglas son
    /// de la fuente de datos del reporte: qué permiso se pide (lo exige <see cref="PermisosPageFilter"/>), de qué empresa es el registro, si se
    /// puede imprimir y dónde queda anotado. Una versión de pdfme se arma en el navegador; una de Scriban, en el servidor.
    /// </summary>
    [PaginaSinPermiso("El permiso depende del reporte: cada fuente de datos tiene el suyo y el filtro se lo pregunta a la página.")]
    public class ImprimirModel : PageModel, IPaginaConPermisoSegunLoPedido
    {
        private readonly IMotorReportes _motor;
        private readonly RegistroDeFuentes _fuentes;
        private readonly ILogger<ImprimirModel> _log;

        private bool _buscado;
        private VersionDeReporte? _version;
        private IFuenteDeReporte? _fuente;

        public ImprimirModel(IMotorReportes motor, RegistroDeFuentes fuentes, ILogger<ImprimirModel> log)
        {
            _motor = motor;
            _fuentes = fuentes;
            _log = log;
        }

        /// <summary>El código del reporte.</summary>
        [BindProperty(SupportsGet = true)] public string? Reporte { get; set; }

        /// <summary>El registro de la fuente que se imprime.</summary>
        [BindProperty(SupportsGet = true)] public long Id { get; set; }

        /// <summary>Hoja de prueba: también las marcas de la hoja impresa, para calibrar sobre papel blanco.</summary>
        [BindProperty(SupportsGet = true)] public bool Guia { get; set; }

        /// <summary>Llega en verdadero tras registrar la impresión: la página abre el cuadro de impresión sola.</summary>
        [BindProperty(SupportsGet = true)] public bool Imprimir { get; set; }

        public RegistroDeFuente Registro { get; private set; } = null!;
        public string NombreDelReporte => _version!.Nombre;
        public int IdVersion => _version!.IdVersion;
        public int NumeroDeVersion => _version!.NumeroVersion;
        public bool EsPersonalizado => _version!.EsPersonalizada;

        /// <summary>Por qué no se puede imprimir; nulo si se puede.</summary>
        public string? Impedimento { get; private set; }

        /// <summary>La hoja de una versión de Scriban.</summary>
        public string? Hoja { get; private set; }

        /// <summary>El PDF de una versión de pdfme, que arma el navegador.</summary>
        public VisorDePdfme? Visor { get; private set; }

        public bool TieneGuia { get; private set; }

        public OtrosFormatos Otros { get; private set; } = new(Array.Empty<ReporteImprimible>(), 0);

        public async Task<string?> PermisoDeLoPedidoAsync(CancellationToken ct)
        {
            await BuscarReporteAsync(ct);
            return _fuente?.PermisoDeImpresion;
        }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");
            return await CargarAsync() ? Page() : NotFound();
        }

        /// <param name="idVersion">La versión que se estaba mirando: si ya no es la activa, se muestra la nueva antes de imprimir.</param>
        public async Task<IActionResult> OnPostRegistrarAsync(int idVersion)
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");
            if (!await CargarAsync()) return NotFound();

            var error = Impedimento ?? (_version!.IdVersion == idVersion ? null : "El formato cambió mientras mirabas la hoja: revísala y vuelve a imprimir.");
            if (error != null)
            {
                TempData["ImprimirError"] = error;
                return RedirectToPage(new { reporte = Reporte, id = Id });
            }

            await _motor.RegistrarImpresionAsync(_version!, _fuente!, AuthHelper.GetEmpresaId(HttpContext) ?? 0, Id, AuthHelper.GetCuentaId(HttpContext),
                AuthHelper.GetNombreUsuario(HttpContext) ?? "system", HttpContext.RequestAborted);
            return RedirectToPage(new { reporte = Reporte, id = Id, imprimir = true });
        }

        private async Task BuscarReporteAsync(CancellationToken ct)
        {
            if (_buscado) return;
            _buscado = true;
            if (string.IsNullOrWhiteSpace(Reporte)) return;
            _version = await _motor.ResolverAsync(Reporte, ct);
            _fuente = _fuentes.Buscar(_version?.FuenteDatos);
        }

        private async Task<bool> CargarAsync()
        {
            var ct = HttpContext.RequestAborted;
            await BuscarReporteAsync(ct);
            if (_version == null || _fuente == null) return false;

            // Solo un registro de la empresa de la sesión: el de otra responde igual que uno que no existe.
            var registro = await _fuente.CargarAsync(AuthHelper.GetEmpresaId(HttpContext) ?? 0, Id, ct);
            if (registro == null) return false;
            Registro = registro;

            Impedimento = registro.Impedimento
                          ?? (_fuente.Admite(_version.Codigo, registro) ? null : "Este formato es de otro tipo de registro: no sirve para este.");
            if (Impedimento == null) Generar(registro);

            if (registro.Impedimento == null)
                Otros = new OtrosFormatos((await _motor.ListarImprimiblesAsync(_fuente.Codigo, ct))
                    .Where(r => r.Codigo != _version.Codigo && _fuente.Admite(r.Codigo, registro)).ToList(), Id);
            return true;
        }

        private void Generar(RegistroDeFuente registro)
        {
            if (_version!.Motor == MotorDePlantilla.Pdfme)
            {
                TieneGuia = PlantillaPdfme.TieneGuia(_version.Contenido);
                Visor = new VisorDePdfme(DatosDeImpresion.De(_version, registro, Url), Guia, Imprimir);
                return;
            }

            try
            {
                Hoja = _motor.Renderizar(_version, new Dictionary<string, object?>(registro.Modelo) { ["modo_guia"] = Guia });
                TieneGuia = _version.Contenido.Contains("modo_guia", StringComparison.Ordinal);
            }
            catch (PlantillaDeReporteInvalidaException ex)
            {
                _log.LogError(ex, "La versión {NumeroVersion} del reporte {Codigo} falló al generarse.", _version.NumeroVersion, _version.Codigo);
                Impedimento = "El formato publicado tiene un error y no se pudo generar. Avisa a quien administra los reportes.";
            }
        }
    }
}
