using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Models.Psicologia;
using eGestion360Web.Services;
using eGestion360Web.Services.Permisos;
using eGestion360Web.Services.Personas;
using eGestion360Web.Services.Psicologia;
using eGestion360Web.Services.Reportes;

namespace eGestion360Web.Pages.Psicologia.Pacientes
{
    /// <summary>
    /// Expediente del paciente: sus datos, sus atenciones con las pruebas psicológicas aplicadas y las constancias que se le han extendido.
    /// La evaluación se completa en su propia página (Atenciones/Detalle). Cada acción pide su propio permiso; la conclusión de cada
    /// atención solo la ve quien tiene <c>psicologia.atenciones.ver</c> y las constancias, quien tiene <c>psicologia.constancias.ver</c>.
    /// </summary>
    [RequierePermiso("psicologia.pacientes.ver")]
    public class DetalleModel : PageModel
    {
        private readonly ApplicationDbContext _db;
        private readonly IConstanciaService _constancias;
        private readonly TimeProvider _tiempo;
        private readonly IMotorReportes _motor;
        private readonly FuenteConstanciaPsicologia _fuente;

        public DetalleModel(ApplicationDbContext db, IConstanciaService constancias, TimeProvider tiempo, IMotorReportes motor,
            FuenteConstanciaPsicologia fuente)
        {
            _db = db;
            _constancias = constancias;
            _tiempo = tiempo;
            _motor = motor;
            _fuente = fuente;
        }

        /// <summary>Hoy en Honduras (UTC-6), igual que el servicio de constancias.</summary>
        private DateOnly Hoy() => DateOnly.FromDateTime(_tiempo.GetUtcNow().UtcDateTime.AddHours(-6));

        public Paciente Paciente { get; private set; } = null!;
        public string Nombre { get; private set; } = string.Empty;
        public string? Dni { get; private set; }
        public string? Sexo { get; private set; }
        public List<Atencion> Atenciones { get; private set; } = new();

        public sealed record PruebaCatalogo(int Id, string Codigo, string Nombre);

        /// <summary>Pruebas aplicadas por atención (incluye las que se desactivaron después en el catálogo).</summary>
        public Dictionary<int, List<PruebaCatalogo>> PruebasPorAtencion { get; private set; } = new();

        /// <param name="Imprimible">Su tipo tiene formato de impresión.</param>
        /// <param name="ReporteDelFormato">El reporte del motor que es ese formato; nulo si no tiene.</param>
        /// <param name="Rango">Entre qué fechas se puede corregir su fecha de emisión (la misma regla que al emitir).</param>
        /// <param name="Impresiones">Cuántas veces se imprimió: la hoja impresa conserva la fecha que tenía entonces.</param>
        public sealed record FilaConstancia(int Id, string Numero, DateOnly Fecha, string Tipo, string? Profesional, string Estado,
            string? Motivo, IReadOnlyList<string> Pruebas, DateOnly? FechaAtencion, string? Resultado, bool Imprimible,
            RangoFechaEmision Rango, int Impresiones, string? ReporteDelFormato);

        public List<FilaConstancia> Constancias { get; private set; } = new();

        /// <summary>Los reportes publicados de constancias psicológicas, para «Imprimir con…»; vacío si la persona no puede imprimir.</summary>
        private IReadOnlyList<ReporteImprimible> _reportes = Array.Empty<ReporteImprimible>();

        /// <summary>Con qué otros reportes se puede imprimir esa constancia, además de su formato.</summary>
        public IReadOnlyList<ReporteImprimible> OtrosFormatos(FilaConstancia c)
            => _reportes.Where(r => r.Codigo != c.ReporteDelFormato && _fuente.Admite(r.Codigo, c.ReporteDelFormato)).ToList();

        public bool PuedeEditar => this.Puede("psicologia.pacientes.editar");
        public bool PuedeVerAtenciones => this.Puede("psicologia.atenciones.ver");
        public bool PuedeRegistrarAtenciones => this.Puede("psicologia.atenciones.registrar");
        public bool PuedeVerConstancias => this.Puede("psicologia.constancias.ver");
        public bool PuedeEmitir => this.Puede("psicologia.constancias.emitir");
        public bool PuedeAnular => this.Puede("psicologia.constancias.anular");
        /// <summary>Corregir la fecha de emisión de una constancia ya emitida pide el mismo permiso que anularla.</summary>
        public bool PuedeCorregirFecha => this.Puede("psicologia.constancias.anular");
        public bool PuedeVerCatalogos => this.Puede("psicologia.catalogos.ver");
        public bool PuedeImprimir => this.Puede("psicologia.documentos.imprimir");

        public async Task<IActionResult> OnGetAsync(int id)
        {
            if (!AuthHelper.IsAuthenticated(HttpContext))
                return RedirectToPage("/Login");

            return await CargarAsync(id) ? Page() : NotFound();
        }

        [RequierePermiso("psicologia.constancias.anular")]
        public async Task<IActionResult> OnPostAnularConstanciaAsync(int id, int idConstancia, string? motivo)
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            var idEmpresa = AuthHelper.GetEmpresaId(HttpContext) ?? 0;
            if (!await _db.Constancias.AnyAsync(c => c.IdConstancia == idConstancia && c.IdPaciente == id && c.IdEmpresa == idEmpresa))
                return NotFound();

            var r = await _constancias.AnularAsync(idEmpresa, idConstancia, motivo, Usuario());
            if (r.Ok) TempData["PacienteMensaje"] = $"Constancia {r.Valor!.NumeroConstancia} anulada. Su número no se vuelve a usar.";
            else TempData["PacienteError"] = r.Errores[0].Mensaje;
            return RedirectToPage(new { id });
        }

        [RequierePermiso("psicologia.constancias.anular")]
        public async Task<IActionResult> OnPostCorregirFechaConstanciaAsync(int id, int idConstancia, DateOnly? fecha)
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            var idEmpresa = AuthHelper.GetEmpresaId(HttpContext) ?? 0;
            var anterior = await _db.Constancias.AsNoTracking()
                .Where(c => c.IdConstancia == idConstancia && c.IdPaciente == id && c.IdEmpresa == idEmpresa)
                .Select(c => (DateOnly?)c.FechaEmision)
                .FirstOrDefaultAsync();
            if (anterior == null) return NotFound();

            var r = await _constancias.CorregirFechaEmisionAsync(idEmpresa, idConstancia, fecha, Usuario());
            if (r.Ok)
                TempData["PacienteMensaje"] = $"Fecha de emisión de la constancia {r.Valor!.NumeroConstancia} corregida: del {anterior:dd/MM/yyyy} al {r.Valor.FechaEmision:dd/MM/yyyy}. Queda en la bitácora.";
            else TempData["PacienteError"] = r.Errores[0].Mensaje;
            return RedirectToPage(new { id });
        }

        private string Usuario() => AuthHelper.GetNombreUsuario(HttpContext) ?? "system";

        private async Task<bool> CargarAsync(int id)
        {
            var idEmpresa = AuthHelper.GetEmpresaId(HttpContext) ?? 0;
            var paciente = await _db.Pacientes.AsNoTracking()
                .Include(p => p.Vinculo).ThenInclude(v => v.Persona).ThenInclude(p => p.Documentos)
                .FirstOrDefaultAsync(p => p.IdPaciente == id && p.IdEmpresa == idEmpresa);
            if (paciente == null) return false;

            Paciente = paciente;
            var persona = paciente.Vinculo.Persona;
            Nombre = $"{persona.Nombres} {persona.Apellidos}".Trim();
            // Solo un documento de tipo DNI (el principal primero), nunca un pasaporte u otro.
            var documento = persona.Documentos.Where(d => !d.Eliminado && d.TipoDocumento == DocumentosIdentidad.Dni)
                .OrderByDescending(d => d.EsPrincipal).ThenBy(d => d.IdPersonaDocumento).FirstOrDefault();
            Dni = documento == null ? null : DocumentosIdentidad.FormatearDni(DocumentosIdentidad.NormalizarNumero(documento.Numero));
            Sexo = persona.Sexo switch { "M" => "Masculino", "F" => "Femenino", _ => null };

            Atenciones = await _db.AtencionesPsicologia.AsNoTracking()
                .Include(a => a.Jornada)
                .Where(a => a.IdPaciente == id && a.IdEmpresa == idEmpresa)
                .OrderByDescending(a => a.FechaAtencion).ThenByDescending(a => a.IdAtencion)
                .ToListAsync();

            var idsAtenciones = Atenciones.Select(a => a.IdAtencion).ToList();
            PruebasPorAtencion = (await _db.AtencionPruebas.AsNoTracking()
                    .Where(ap => idsAtenciones.Contains(ap.IdAtencion))
                    .Select(ap => new { ap.IdAtencion, ap.Prueba.IdPrueba, ap.Prueba.Codigo, ap.Prueba.Nombre })
                    .ToListAsync())
                .GroupBy(x => x.IdAtencion)
                .ToDictionary(g => g.Key, g => g.OrderBy(x => x.Codigo).Select(x => new PruebaCatalogo(x.IdPrueba, x.Codigo, x.Nombre)).ToList());

            if (PuedeVerConstancias)
            {
                var filas = await _db.Constancias.AsNoTracking()
                    .Where(c => c.IdPaciente == id && c.IdEmpresa == idEmpresa)
                    .OrderByDescending(c => c.FechaEmision).ThenByDescending(c => c.IdConstancia)
                    .Select(c => new
                    {
                        c.IdConstancia, c.NumeroConstancia, c.FechaEmision, Tipo = c.Tipo.Nombre, c.NombreProfesional, c.Estado, c.MotivoAnulacion,
                        FechaAtencion = c.Atencion != null ? c.Atencion.FechaAtencion : (DateOnly?)null,
                        InicioBrigada = c.Atencion != null && c.Atencion.Jornada != null ? c.Atencion.Jornada.FechaInicio : (DateOnly?)null,
                        FinBrigada = c.Atencion != null && c.Atencion.Jornada != null ? c.Atencion.Jornada.FechaFin : (DateOnly?)null,
                        Pruebas = c.Pruebas.OrderBy(p => p.Prueba.Codigo).Select(p => p.Prueba.Codigo).ToList(),
                        c.Resultado, c.Tipo.Plantilla,
                        Impresiones = _db.ImpresionesPsicologia.Count(i => i.IdConstancia == c.IdConstancia)
                    })
                    .ToListAsync();
                var hoy = Hoy();
                Constancias = filas.Select(c => new FilaConstancia(c.IdConstancia, c.NumeroConstancia, c.FechaEmision, c.Tipo, c.NombreProfesional,
                    c.Estado, c.MotivoAnulacion, c.Pruebas, c.FechaAtencion, c.Resultado, PlantillasConstancia.Buscar(c.Plantilla) != null,
                    RangoFechaEmision.Calcular(hoy, paciente.FechaApertura, c.FechaAtencion, c.InicioBrigada, c.FinBrigada), c.Impresiones,
                    PlantillasConstancia.Buscar(c.Plantilla)?.CodigoReporte)).ToList();
                if (Constancias.Count > 0 && PuedeImprimir)
                    _reportes = await _motor.ListarImprimiblesAsync(_fuente.Codigo, HttpContext.RequestAborted);
            }
            return true;
        }
    }
}
