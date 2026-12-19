using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Models.Psicologia;
using eGestion360Web.Services.Personas;
using eGestion360Web.Services.Psicologia;

namespace eGestion360Web.Services.Reportes
{
    /// <summary>Una constancia con lo que necesita su pantalla de impresión, además de lo que imprime cualquier reporte de la fuente.</summary>
    /// <param name="Plantilla">El formato que le toca por su tipo de constancia; nulo si el tipo no tiene.</param>
    /// <param name="Texto">Lo que se escribe en la hoja de la licencia de conducir; nulo si su formato es otro.</param>
    public sealed record ConstanciaParaImprimir(RegistroDeFuente Registro, int IdConstancia, int IdPaciente, string Numero, string Paciente,
        int Impresiones, PlantillaConstancia? Plantilla, TextoDeConstancia? Texto);

    /// <summary>
    /// Fuente <c>psi.constancia</c>: una constancia psicológica con su paciente y sus pruebas (ADR-031, RP1, RP19 y RP22). Es la única que lee
    /// la constancia para imprimirla: la página de siempre y los reportes nuevos salen de los mismos datos.
    /// </summary>
    public sealed class FuenteConstanciaPsicologia : IFuenteDeReporte
    {
        private readonly ApplicationDbContext _db;

        public FuenteConstanciaPsicologia(ApplicationDbContext db) => _db = db;

        public string Codigo => ConstanciaPsicologiaDataSource.Fuente;

        public string Nombre => "Constancia psicológica";

        public string Modulo => "psicologia";

        public string EntidadOrigen => ConstanciaPsicologiaDataSource.EntidadOrigen;

        public string PermisoDeImpresion => "psicologia.documentos.imprimir";

        public IReadOnlyList<CampoDeFuente> Campos => LosCampos;

        public IReadOnlySet<string> ReportesDeFormato => LosReportesDeFormato;

        public RegistroDeFuente Ejemplo => ElEjemplo;

        private static readonly IReadOnlySet<string> LosReportesDeFormato =
            PlantillasConstancia.Todas.Select(p => p.CodigoReporte).OfType<string>().ToHashSet(StringComparer.Ordinal);

        /// <summary>
        /// Hasta cuántas letras se mantiene el nombre en un solo renglón: lo que cabe seguro en el párrafo de la constancia. Uno más largo se
        /// puede partir entre palabras, que es mejor que partirlo por la mitad de una.
        /// </summary>
        private const int LargoMaximoSinPartir = 45;

        // El espacio de no separación: pdfme no corta el renglón ahí.
        private const char EspacioFijo = '\u00a0';

        // Una persona inventada (RP13): la vista previa y la hoja de prueba nunca usan pacientes reales.
        private static readonly RegistroDeFuente ElEjemplo = Armar(0, "Constancia de ejemplo", null, new DateOnly(2026, 12, 8), "Carlos Mejía Ávila", "M",
            "0801-1990-12345", ResultadosConstancia.Apto,
            new[] { ("Prueba Psicológica de Manejo", "PPM"), ("Inventario de Personalidad", "IP-2") });

        private static readonly IReadOnlyList<CampoDeFuente> LosCampos = new[]
        {
            Campo("fecha_dia", "Día", "Día del mes en que se emitió la constancia."),
            Campo("fecha_mes", "Mes", "Mes de emisión, en letras y en minúsculas."),
            Campo("fecha_anio", "Año", "Los dos últimos dígitos del año de emisión."),
            Campo("tratamiento", "Trato", "«el señor» o «la señora» según el sexo del paciente; «el (la) señor(a)» si no se sabe."),
            Campo("nombre", "Nombre del paciente", "Nombres y apellidos completos."),
            Campo("dni", "DNI", "El DNI con guiones; vacío si el paciente no tiene uno registrado."),
            Campo("resultado", "Resultado", "La conclusión: «apto» o «no_apto»; vacío si el tipo de constancia no la pide."),
            Campo("pruebas", "Pruebas aplicadas", "Las pruebas con su código entre paréntesis, separadas por comas."),
            Campo("nombre_junto", "Nombre sin partir", "El nombre completo, sin que se corte entre dos renglones."),
            Campo("dni_junto", "DNI con su palabra, sin partir", "«DNI» y el número, siempre en el mismo renglón; con una raya si el paciente no tiene DNI."),
        };

        private static CampoDeFuente Campo(string nombre, string titulo, string explicacion) => new(nombre, titulo, explicacion, ElEjemplo.Valores[nombre]);

        public async Task<RegistroDeFuente?> CargarAsync(int idEmpresa, long idRegistro, CancellationToken ct = default)
            => idRegistro is > 0 and <= int.MaxValue ? (await CargarConstanciaAsync(idEmpresa, (int)idRegistro, ct))?.Registro : null;

        /// <summary>La constancia, solo si es de esa empresa; nulo si no existe en ella.</summary>
        public async Task<ConstanciaParaImprimir?> CargarConstanciaAsync(int idEmpresa, int idConstancia, CancellationToken ct = default)
        {
            var c = await _db.Constancias.AsNoTracking()
                .Where(x => x.IdConstancia == idConstancia && x.IdEmpresa == idEmpresa)
                .Select(x => new
                {
                    x.IdConstancia, x.IdPaciente, x.NumeroConstancia, x.FechaEmision, x.Estado, x.Resultado, x.Tipo.Plantilla,
                    x.Paciente.Vinculo.Persona.Nombres, x.Paciente.Vinculo.Persona.Apellidos, x.Paciente.Vinculo.Persona.Sexo,
                    // La hoja dice "con DNI": solo un documento de tipo DNI (el principal primero), nunca un pasaporte u otro.
                    Dni = x.Paciente.Vinculo.Persona.Documentos
                        .Where(d => !d.Eliminado && d.TipoDocumento == DocumentosIdentidad.Dni)
                        .OrderByDescending(d => d.EsPrincipal).ThenBy(d => d.IdPersonaDocumento)
                        .Select(d => d.Numero).FirstOrDefault(),
                    Pruebas = x.Pruebas.OrderBy(p => p.Prueba.Nombre).Select(p => new { p.Prueba.Nombre, p.Prueba.Codigo }).ToList(),
                    Impresiones = _db.ImpresionesPsicologia.Count(i => i.IdConstancia == x.IdConstancia)
                })
                .FirstOrDefaultAsync(ct);
            if (c == null) return null;

            var paciente = $"{c.Nombres} {c.Apellidos}".Trim();
            var dni = c.Dni == null ? null : DocumentosIdentidad.FormatearDni(DocumentosIdentidad.NormalizarNumero(c.Dni));
            var pruebas = c.Pruebas.Select(p => (p.Nombre, p.Codigo)).ToList();
            var plantilla = PlantillasConstancia.Buscar(c.Plantilla);
            var impedimento = c.Estado == EstadosConstancia.Emitida ? null : $"La constancia {c.NumeroConstancia} está anulada: no se imprime.";

            return new ConstanciaParaImprimir(
                Armar(c.IdConstancia, $"Constancia {c.NumeroConstancia} de {paciente}", impedimento, c.FechaEmision, paciente, c.Sexo, dni, c.Resultado, pruebas)
                    with { ReporteDelFormato = plantilla?.CodigoReporte },
                c.IdConstancia, c.IdPaciente, c.NumeroConstancia, paciente, c.Impresiones, plantilla,
                plantilla?.Codigo == PlantillasConstancia.LicenciaConducir
                    ? RedaccionDeConstancias.LicenciaConducir(c.FechaEmision, paciente, c.Sexo, dni, c.Resultado, pruebas)
                    : null);
        }

        /// <summary>Los valores planos (pdfme) y las variables (Scriban) salen de los mismos datos y con la misma redacción.</summary>
        private static RegistroDeFuente Armar(long id, string descripcion, string? impedimento, DateOnly fecha, string nombre, string? sexo, string? dni,
            string? resultado, IReadOnlyList<(string Nombre, string Codigo)> pruebas)
        {
            var modelo = ConstanciaPsicologiaDataSource.Modelo(fecha, nombre, sexo, dni, resultado, pruebas, modoGuia: false);
            return new RegistroDeFuente(id, descripcion, impedimento, new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["fecha_dia"] = fecha.Day.ToString(),
                ["fecha_mes"] = RedaccionDeConstancias.MesEnLetras(fecha.Month),
                ["fecha_anio"] = (fecha.Year % 100).ToString("D2"),
                ["tratamiento"] = RedaccionDeConstancias.Tratamiento(sexo),
                ["nombre"] = nombre.Trim(),
                ["dni"] = dni ?? string.Empty,
                ["resultado"] = resultado ?? string.Empty,
                ["pruebas"] = (string)modelo["pruebas_texto"]!,
                ["nombre_junto"] = SinPartir(nombre.Trim()),
                ["dni_junto"] = "DNI" + EspacioFijo + (dni ?? "________________"),
            }, modelo);
        }

        private static string SinPartir(string texto) => texto.Length <= LargoMaximoSinPartir ? texto.Replace(' ', EspacioFijo) : texto;

        public object? NuevoRegistroDelModulo(ImpresionDeFuente impresion)
        {
            ArgumentNullException.ThrowIfNull(impresion);
            return new Impresion
            {
                IdEmpresa = impresion.IdEmpresa, IdConstancia = (int)impresion.IdRegistro, Plantilla = impresion.CodigoReporte,
                VersionPlantilla = impresion.NumeroVersion.ToString(), TamanoPapel = Papel(impresion.AnchoMm, impresion.AltoMm),
                CreadoPor = impresion.Usuario, FechaCreacion = impresion.Fecha
            };
        }

        /// <summary>Los tres tamaños que admite <c>psi.impresiones</c>, por las medidas de la hoja del reporte.</summary>
        private static string Papel(double anchoMm, double altoMm)
            => Math.Max(anchoMm, altoMm) > 300 ? TamanosPapel.Oficio : Math.Max(anchoMm, altoMm) < 230 ? TamanosPapel.MediaCarta : TamanosPapel.Carta;
    }
}
