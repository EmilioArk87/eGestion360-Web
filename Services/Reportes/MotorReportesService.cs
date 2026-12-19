using System.Data.Common;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using eGestion360Web.Data;
using eGestion360Web.Models.Reportes;
using eGestion360Web.Services.Tenancy;

namespace eGestion360Web.Services.Reportes
{
    /// <summary>La versión activa que corresponde al tenant de la petición.</summary>
    /// <param name="EsPersonalizada">true si es la del tenant; false si es la global de la plataforma.</param>
    /// <param name="Motor">Con qué se genera: <see cref="MotorDePlantilla.Scriban"/> (en el servidor) o
    /// <see cref="MotorDePlantilla.Pdfme"/> (el PDF lo arma el navegador, RP18).</param>
    /// <param name="Contenido">La plantilla tal como está en la base: HTML de Scriban o el JSON de pdfme.</param>
    /// <param name="Compilada">La plantilla de Scriban ya compilada; nula si es de pdfme.</param>
    public sealed record VersionDeReporte(int IdReporte, string Codigo, string Nombre, string FuenteDatos, string TipoSalida, bool EsPersonalizada,
        int IdVersion, int NumeroVersion, string HashSha256, string Motor, string Contenido, string? Configuracion, PlantillaCompilada? Compilada);

    /// <summary>Un reporte publicado con el que se pueden imprimir los registros de una fuente.</summary>
    public sealed record ReporteImprimible(string Codigo, string Nombre, bool EsPersonalizado);

    /// <summary>
    /// Motor de reportes versionados en BD (ADR-031). Resuelve la versión activa (tenant → global, RP4), genera las de Scriban y arma la fila
    /// de ejecución que queda junto con el registro propio del módulo (RP8, RP9).
    /// </summary>
    public interface IMotorReportes
    {
        /// <summary>
        /// La versión activa del reporte para el tenant de la petición: la propia si existe y está activa, si no la global. Nulo si no hay
        /// ninguna, si las tablas del 047 todavía no existen o si no se puede usar: el llamador sigue con su formato de siempre.
        /// </summary>
        Task<VersionDeReporte?> ResolverAsync(string codigo, CancellationToken ct = default);

        /// <summary>
        /// Los reportes publicados y activos de una fuente que ve el tenant de la petición: los globales y los propios, uno por código, por
        /// nombre. Vacío si las tablas todavía no existen.
        /// </summary>
        Task<IReadOnlyList<ReporteImprimible>> ListarImprimiblesAsync(string fuenteDatos, CancellationToken ct = default);

        /// <summary>Genera el HTML de una versión de Scriban con las variables de la fuente de datos.</summary>
        string Renderizar(VersionDeReporte version, IReadOnlyDictionary<string, object?> modelo);

        /// <summary>
        /// La fila de <c>dbo.rep_ejecuciones</c> de una generación, sin guardar: el llamador la agrega a su contexto para que quede en la misma
        /// transacción que su propio registro (por ejemplo, <c>psi.impresiones</c>).
        /// </summary>
        ReporteEjecucion NuevaEjecucion(VersionDeReporte version, int idEmpresa, string? entidadOrigen, long? idRegistroOrigen,
            int? idCuenta, string usuario, string? parametrosJson = null);

        /// <summary>
        /// Anota una impresión: la fila de <c>dbo.rep_ejecuciones</c> y, si el módulo lleva registro propio, la suya, en la misma transacción.
        /// Las reglas (permiso, empresa, impedimentos) las comprueba antes quien llama, con la fuente.
        /// </summary>
        Task RegistrarImpresionAsync(VersionDeReporte version, IFuenteDeReporte fuente, int idEmpresa, long idRegistro, int? idCuenta,
            string usuario, CancellationToken ct = default);
    }

    public sealed class MotorReportesService : IMotorReportes
    {
        /// <summary>Una versión publicada no cambia nunca (RP5): su plantilla compilada se guarda por id_version.</summary>
        private static readonly TimeSpan VidaDeLaCompilada = TimeSpan.FromHours(6);

        // Carta: la hoja de un reporte que no dice sus medidas.
        private const double AnchoCartaMm = 215.9;
        private const double AltoCartaMm = 279.4;

        private readonly ApplicationDbContext _db;
        private readonly ITenantContext _tenant;
        private readonly IMemoryCache _cache;
        private readonly TimeProvider _tiempo;
        private readonly ILogger<MotorReportesService> _log;

        public MotorReportesService(ApplicationDbContext db, ITenantContext tenant, IMemoryCache cache, TimeProvider tiempo,
            ILogger<MotorReportesService> log)
        {
            _db = db;
            _tenant = tenant;
            _cache = cache;
            _tiempo = tiempo;
            _log = log;
        }

        public async Task<VersionDeReporte?> ResolverAsync(string codigo, CancellationToken ct = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(codigo);

            List<Candidato> candidatos;
            try
            {
                candidatos = await Vigentes().Where(r => r.Codigo == codigo)
                    .Select(r => new Candidato(r.IdReporte, r.IdTenant, r.Codigo, r.Nombre, r.FuenteDatos, r.TipoSalida, r.IdVersionActiva!.Value))
                    .ToListAsync(ct);
            }
            catch (DbException ex)
            {
                // Sin el script 047 la tabla no existe: el llamador sigue con su formato de siempre.
                _log.LogWarning(ex, "No se pudo leer el reporte {Codigo} del motor de reportes; se usa el formato en código.", codigo);
                return null;
            }

            var elegido = ElDelTenant(candidatos);
            if (elegido == null) return null;

            var version = await _db.ReporteVersiones.AsNoTracking()
                .Where(v => v.IdVersion == elegido.IdVersionActiva && v.IdReporte == elegido.IdReporte && v.Estado == EstadosVersionReporte.Publicada)
                .Select(v => new { v.IdVersion, v.NumeroVersion, v.HashSha256, v.ContenidoPlantilla, v.ConfiguracionJson })
                .FirstOrDefaultAsync(ct);
            if (version == null)
            {
                _log.LogWarning("El reporte {Codigo} ({IdReporte}) apunta a una versión activa {IdVersion} que no está publicada.",
                    codigo, elegido.IdReporte, elegido.IdVersionActiva);
                return null;
            }

            var motor = MotorDePlantilla.De(version.ConfiguracionJson);
            PlantillaCompilada? compilada = null;
            if (motor == MotorDePlantilla.Scriban)
            {
                try
                {
                    compilada = (await _cache.GetOrCreateAsync(("rep_version", version.IdVersion), e =>
                    {
                        e.SlidingExpiration = VidaDeLaCompilada;
                        return Task.FromResult(ScribanReporteRenderer.Compilar(version.ContenidoPlantilla, version.ConfiguracionJson));
                    }))!;
                }
                catch (PlantillaDeReporteInvalidaException ex)
                {
                    _log.LogError(ex, "La versión {NumeroVersion} del reporte {Codigo} no compila; se usa el formato en código.", version.NumeroVersion, codigo);
                    return null;
                }
            }
            else if (motor != MotorDePlantilla.Pdfme || !EsJson(version.ContenidoPlantilla))
            {
                _log.LogError("La versión {NumeroVersion} del reporte {Codigo} dice ser de {Motor} y no se puede generar; se usa el formato en código.",
                    version.NumeroVersion, codigo, motor);
                return null;
            }

            return new VersionDeReporte(elegido.IdReporte, elegido.Codigo, elegido.Nombre, elegido.FuenteDatos, elegido.TipoSalida, elegido.IdTenant != null,
                version.IdVersion, version.NumeroVersion, version.HashSha256, motor, version.ContenidoPlantilla, version.ConfiguracionJson, compilada);
        }

        public async Task<IReadOnlyList<ReporteImprimible>> ListarImprimiblesAsync(string fuenteDatos, CancellationToken ct = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(fuenteDatos);

            List<Candidato> candidatos;
            try
            {
                candidatos = await Vigentes().Where(r => r.FuenteDatos == fuenteDatos)
                    .Select(r => new Candidato(r.IdReporte, r.IdTenant, r.Codigo, r.Nombre, r.FuenteDatos, r.TipoSalida, r.IdVersionActiva!.Value))
                    .ToListAsync(ct);
            }
            catch (DbException ex)
            {
                _log.LogWarning(ex, "No se pudieron leer los reportes de {Fuente} del motor de reportes.", fuenteDatos);
                return Array.Empty<ReporteImprimible>();
            }

            return candidatos.GroupBy(c => c.Codigo, StringComparer.Ordinal)
                .Select(g => ElDelTenant(g)!)
                .Select(c => new ReporteImprimible(c.Codigo, c.Nombre, c.IdTenant != null))
                .OrderBy(r => r.Nombre, StringComparer.CurrentCulture)
                .ToList();
        }

        /// <summary>Los reportes activos y con versión en uso que el tenant de la petición puede usar.</summary>
        private IQueryable<Reporte> Vigentes()
        {
            var idTenant = _tenant.IdTenant;
            // El filtro de tenant ya limita a las globales y las propias; se repite aquí para que en ámbito de plataforma (sin filtro)
            // nunca se use la versión de otro tenant.
            return _db.Reportes.AsNoTracking().Where(r => r.Activo && r.IdVersionActiva != null && (r.IdTenant == null || r.IdTenant == idTenant));
        }

        /// <summary>El propio del tenant antes que el global (RP4).</summary>
        private static Candidato? ElDelTenant(IEnumerable<Candidato> candidatos) => candidatos.OrderBy(c => c.IdTenant == null ? 1 : 0).FirstOrDefault();

        public string Renderizar(VersionDeReporte version, IReadOnlyDictionary<string, object?> modelo)
        {
            ArgumentNullException.ThrowIfNull(version);
            if (version.Compilada == null) throw new InvalidOperationException($"La versión de {version.Motor} no se genera en el servidor.");
            return ScribanReporteRenderer.Renderizar(version.Compilada, modelo);
        }

        public ReporteEjecucion NuevaEjecucion(VersionDeReporte version, int idEmpresa, string? entidadOrigen, long? idRegistroOrigen,
            int? idCuenta, string usuario, string? parametrosJson = null)
        {
            ArgumentNullException.ThrowIfNull(version);
            return new ReporteEjecucion
            {
                IdEmpresa = idEmpresa,
                IdReporte = version.IdReporte,
                IdVersion = version.IdVersion,
                CodigoReporte = version.Codigo,
                NumeroVersion = version.NumeroVersion,
                EntidadOrigen = entidadOrigen,
                IdRegistroOrigen = idRegistroOrigen,
                ParametrosJson = parametrosJson,
                TipoSalida = version.TipoSalida,
                IdCuenta = idCuenta,
                Usuario = Cortar(usuario, 100) ?? "system",
                IdCorrelacion = Cortar(_tenant.IdCorrelacion, 64),
                FechaHora = _tiempo.GetUtcNow().UtcDateTime
            };
        }

        public async Task RegistrarImpresionAsync(VersionDeReporte version, IFuenteDeReporte fuente, int idEmpresa, long idRegistro, int? idCuenta,
            string usuario, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(version);
            ArgumentNullException.ThrowIfNull(fuente);

            var (ancho, alto) = Hoja(version);
            var delModulo = fuente.NuevoRegistroDelModulo(new ImpresionDeFuente(idEmpresa, idRegistro, version.Codigo, version.NumeroVersion, ancho, alto,
                usuario, _tiempo.GetUtcNow().UtcDateTime));
            if (delModulo != null) _db.Add(delModulo);
            _db.ReporteEjecuciones.Add(NuevaEjecucion(version, idEmpresa, fuente.EntidadOrigen, idRegistro, idCuenta, usuario));
            await _db.SaveChangesAsync(ct);
        }

        /// <summary>
        /// Las medidas de la hoja, en mm: las de <c>basePdf</c> en pdfme y las de <c>hoja</c> en la configuración de Scriban. Sin ellas, carta.
        /// </summary>
        private static (double Ancho, double Alto) Hoja(VersionDeReporte version)
        {
            var esPdfme = version.Motor == MotorDePlantilla.Pdfme;
            var json = esPdfme ? version.Contenido : version.Configuracion;
            if (string.IsNullOrWhiteSpace(json)) return (AnchoCartaMm, AltoCartaMm);

            using var documento = JsonDocument.Parse(json);
            if (documento.RootElement.ValueKind == JsonValueKind.Object
                && documento.RootElement.TryGetProperty(esPdfme ? "basePdf" : "hoja", out var hoja) && hoja.ValueKind == JsonValueKind.Object
                && Medida(hoja, esPdfme ? "width" : "ancho_mm") is { } ancho && Medida(hoja, esPdfme ? "height" : "alto_mm") is { } alto)
                return (ancho, alto);
            return (AnchoCartaMm, AltoCartaMm);
        }

        private static double? Medida(JsonElement hoja, string nombre)
            => hoja.TryGetProperty(nombre, out var v) && v.ValueKind == JsonValueKind.Number && v.GetDouble() > 0 ? v.GetDouble() : null;

        private static bool EsJson(string texto)
        {
            try
            {
                using var documento = JsonDocument.Parse(texto);
                return documento.RootElement.ValueKind == JsonValueKind.Object;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private static string? Cortar(string? texto, int largo) => texto == null || texto.Length <= largo ? texto : texto[..largo];

        private sealed record Candidato(int IdReporte, int? IdTenant, string Codigo, string Nombre, string FuenteDatos, string TipoSalida,
            int IdVersionActiva);
    }
}
