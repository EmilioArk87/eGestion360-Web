using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Models.Reportes;
using eGestion360Web.Services.Auditoria;
using eGestion360Web.Services.Tenancy;

namespace eGestion360Web.Services.Reportes
{
    /// <summary>Una fila de la lista de reportes.</summary>
    /// <param name="NombreDeFuente">Nulo si la aplicación ya no trae esa fuente.</param>
    /// <param name="VersionActiva">El número de la versión con la que se imprime; nulo si todavía no se ha publicado ninguna.</param>
    /// <param name="IdPersonalizacion">En un reporte global, el reporte con el que la empresa lo personalizó; nulo si no lo hizo.</param>
    public sealed record ResumenDeReporte(int IdReporte, string Codigo, string Nombre, string? Descripcion, string Modulo, string FuenteDatos,
        string? NombreDeFuente, bool EsGlobal, bool Activo, int? IdVersionActiva, int? VersionActiva, string? MotorActivo, DateTime? PublicadaEl,
        bool TieneBorrador, int? IdPersonalizacion);

    public sealed record VersionEnLista(int IdVersion, int Numero, string Estado, string Motor, bool EsActiva, string? Motivo, string? CreadoPor,
        DateTime FechaCreacion, DateTime? FechaPublicacion);

    public sealed record MovimientoDeReporte(DateTime FechaHora, string Accion, string Usuario, string? Observaciones);

    /// <param name="EsPropio">Si quien mira puede cambiarlo: el global desde la plataforma, el de la empresa desde la empresa.</param>
    public sealed record DetalleDeReporte(ResumenDeReporte Resumen, bool EsPropio, IReadOnlyList<VersionEnLista> Versiones,
        IReadOnlyList<MovimientoDeReporte> Bitacora);

    /// <param name="Huella">El testigo que se devuelve al guardar, descartar o publicar.</param>
    public sealed record ContenidoDeVersion(int IdReporte, int IdVersion, int Numero, string Estado, string Motor, string Contenido,
        string? Configuracion, string Huella);

    public sealed record NuevoReporte(string? Fuente, string? Nombre, string? Descripcion);

    /// <param name="Huella">Al guardar un borrador, la nueva: con ella se guarda o se publica después.</param>
    public sealed record ResultadoDeReporte(bool Ok, IReadOnlyList<string> Errores, int? IdReporte = null, int? IdVersion = null, string? Huella = null)
    {
        public static ResultadoDeReporte Exito(int idReporte, int? idVersion = null, string? huella = null) => new(true, Array.Empty<string>(), idReporte, idVersion, huella);

        public static ResultadoDeReporte Fallo(params string[] errores) => new(false, errores);
    }

    /// <summary>
    /// Crear, editar, publicar y revertir reportes (ADR-031, Fase 2). Trabaja sobre lo que le toca a quien la usa: en ámbito de plataforma, los
    /// reportes globales; dentro de un tenant, los suyos (los propios y sus personalizaciones de un global), y de los globales solo lee lo ya
    /// publicado. El permiso lo exige la pantalla (<c>plataforma.reportes.*</c> o <c>administracion.reportes.*</c>, RP14).
    /// </summary>
    public interface IGestionDeReportes
    {
        Task<IReadOnlyList<ResumenDeReporte>> ListarAsync(CancellationToken ct = default);

        /// <summary>El reporte con sus versiones y su bitácora; nulo si no existe para quien mira.</summary>
        Task<DetalleDeReporte?> ObtenerAsync(int idReporte, CancellationToken ct = default);

        /// <summary>Una versión con su plantilla; nulo si no existe para quien mira.</summary>
        Task<ContenidoDeVersion?> ObtenerVersionAsync(int idReporte, int idVersion, CancellationToken ct = default);

        /// <summary>Alta de un reporte sobre una fuente registrada, con su borrador 1 en una hoja en blanco (RP21).</summary>
        Task<ResultadoDeReporte> CrearReporteAsync(NuevoReporte nuevo, CancellationToken ct = default);

        /// <summary>
        /// Abre el borrador de la siguiente versión, copiando la activa. Sobre un global desde un tenant, crea su personalización. Si lo que se
        /// copiaría es de Scriban, que el diseñador no abre, el borrador empieza en una hoja en blanco.
        /// </summary>
        Task<ResultadoDeReporte> CrearBorradorAsync(int idReporte, CancellationToken ct = default);

        /// <param name="huellaVista">La del borrador que se estaba editando: si ya es otra, alguien lo cambió y no se guarda.</param>
        Task<ResultadoDeReporte> GuardarBorradorAsync(int idReporte, string? contenido, string? huellaVista, CancellationToken ct = default);

        Task<ResultadoDeReporte> DescartarBorradorAsync(int idReporte, string? huellaVista, CancellationToken ct = default);

        /// <summary>Publica el borrador y lo deja como la versión con la que se imprime.</summary>
        Task<ResultadoDeReporte> PublicarAsync(int idReporte, string? huellaVista, string? motivo, CancellationToken ct = default);

        /// <summary>Vuelve a imprimir con una versión publicada antes (RP7). No copia nada: solo cambia cuál es la activa.</summary>
        /// <param name="idVersionActivaVista">La que estaba activa al decidirlo: si ya es otra, no se hace.</param>
        Task<ResultadoDeReporte> RevertirAsync(int idReporte, int idVersion, int? idVersionActivaVista, string? motivo, CancellationToken ct = default);

        /// <summary>Retira una versión publicada que ya no se va a usar. La activa no se archiva.</summary>
        Task<ResultadoDeReporte> ArchivarAsync(int idReporte, int idVersion, string? motivo, CancellationToken ct = default);

        /// <summary>Desactivar una personalización devuelve a la empresa al reporte global. Un reporte no se borra (RP21).</summary>
        Task<ResultadoDeReporte> CambiarEstadoAsync(int idReporte, bool activo, string? motivo, CancellationToken ct = default);
    }

    public sealed class GestionDeReportes : IGestionDeReportes
    {
        /// <summary>Los códigos de los reportes propios de un tenant empiezan así y los globales no pueden: uno nunca tapa al otro (RP21).</summary>
        public const string PrefijoPropio = "emp_";

        /// <summary>El código también se anota en el registro del módulo, y <c>psi.impresiones.plantilla</c> admite 40.</summary>
        private const int LargoMaximoDelCodigo = 40;

        private const int MovimientosEnElDetalle = 100;

        private const string SinAmbito = "Entra a una empresa para administrar sus reportes.";
        private const string NoExiste = "El reporte no existe.";
        private const string SinBorrador = "Este reporte no tiene un borrador abierto.";
        private const string CambiadoPorOtro = "Alguien cambió este reporte mientras lo veías. Vuelve a cargar la página y revisa antes de repetir.";

        private readonly ApplicationDbContext _db;
        private readonly ITenantContext _tenant;
        private readonly RegistroDeFuentes _fuentes;
        private readonly IContextoAuditoria _quien;
        private readonly ILogger<GestionDeReportes> _log;
        private readonly TimeProvider _tiempo;

        public GestionDeReportes(ApplicationDbContext db, ITenantContext tenant, RegistroDeFuentes fuentes, IContextoAuditoria quien,
            ILogger<GestionDeReportes> log, TimeProvider tiempo)
        {
            _db = db;
            _tenant = tenant;
            _fuentes = fuentes;
            _quien = quien;
            _log = log;
            _tiempo = tiempo;
        }

        // ── De quién son los reportes ───────────────────────────────────────

        private bool HayAmbito => _tenant.EsPlataforma || _tenant.IdTenant is > 0;

        /// <summary>El tenant dueño de lo que se puede cambiar; nulo en la plataforma, que es dueña de los globales.</summary>
        private int? Dueno => _tenant.EsPlataforma ? null : _tenant.IdTenant;

        private DateTime Ahora => _tiempo.GetUtcNow().UtcDateTime;

        private string Usuario => Cortar(_quien.Usuario, 100);

        /// <summary>
        /// Los globales y los propios. El filtro de EF y la política de la base ya dejan fuera los de otro tenant; se repite aquí porque en ámbito
        /// de plataforma el filtro no se aplica y porque es la regla de este servicio.
        /// </summary>
        private IQueryable<Reporte> Visibles()
        {
            var dueno = Dueno;
            return _db.Reportes.Where(r => r.IdTenant == null || r.IdTenant == dueno);
        }

        /// <summary>De un global, un tenant solo ve lo que ya se publicó: ni los borradores de la plataforma ni quién los hizo ni por qué.</summary>
        private bool EsAjeno(int? idTenantDelReporte) => idTenantDelReporte != Dueno;

        // ── Lecturas ────────────────────────────────────────────────────────

        public async Task<IReadOnlyList<ResumenDeReporte>> ListarAsync(CancellationToken ct = default)
            => HayAmbito ? await ResumirAsync(await Visibles().AsNoTracking().ToListAsync(ct), ct) : Array.Empty<ResumenDeReporte>();

        public async Task<DetalleDeReporte?> ObtenerAsync(int idReporte, CancellationToken ct = default)
        {
            if (!HayAmbito) return null;
            var reporte = await Visibles().AsNoTracking().FirstOrDefaultAsync(r => r.IdReporte == idReporte, ct);
            if (reporte == null) return null;

            var resumen = (await ResumirAsync(new[] { reporte }, ct)).FirstOrDefault();
            if (resumen == null) return null;

            var ajeno = EsAjeno(reporte.IdTenant);
            var versiones = (await _db.ReporteVersiones.AsNoTracking()
                    .Where(v => v.IdReporte == idReporte && (!ajeno || v.Estado != EstadosVersionReporte.Borrador))
                    .OrderByDescending(v => v.NumeroVersion)
                    .Select(v => new { v.IdVersion, v.NumeroVersion, v.Estado, v.ConfiguracionJson, v.MotivoCambio, v.CreadoPor, v.FechaCreacion, v.FechaPublicacion })
                    .ToListAsync(ct))
                .Select(v => new VersionEnLista(v.IdVersion, v.NumeroVersion, v.Estado, MotorDePlantilla.De(v.ConfiguracionJson),
                    v.IdVersion == reporte.IdVersionActiva, ajeno ? null : v.MotivoCambio, ajeno ? null : v.CreadoPor, v.FechaCreacion, v.FechaPublicacion))
                .ToList();

            var bitacora = ajeno
                ? new List<MovimientoDeReporte>()
                : await _db.ReporteBitacora.AsNoTracking()
                    .Where(b => b.IdReporte == idReporte)
                    .OrderByDescending(b => b.IdBitacora).Take(MovimientosEnElDetalle)
                    .Select(b => new MovimientoDeReporte(b.FechaHora, b.Accion, b.Usuario, b.Observaciones))
                    .ToListAsync(ct);

            return new DetalleDeReporte(resumen, !ajeno, versiones, bitacora);
        }

        public async Task<ContenidoDeVersion?> ObtenerVersionAsync(int idReporte, int idVersion, CancellationToken ct = default)
        {
            if (!HayAmbito) return null;
            var reporte = await Visibles().AsNoTracking().Where(r => r.IdReporte == idReporte).Select(r => new { r.IdTenant }).FirstOrDefaultAsync(ct);
            if (reporte == null) return null;

            var v = await _db.ReporteVersiones.AsNoTracking().FirstOrDefaultAsync(x => x.IdVersion == idVersion && x.IdReporte == idReporte, ct);
            if (v == null || (v.Estado == EstadosVersionReporte.Borrador && EsAjeno(reporte.IdTenant))) return null;

            return new ContenidoDeVersion(v.IdReporte, v.IdVersion, v.NumeroVersion, v.Estado, MotorDePlantilla.De(v.ConfiguracionJson), v.ContenidoPlantilla,
                v.ConfiguracionJson, HuellaDe(v));
        }

        private async Task<IReadOnlyList<ResumenDeReporte>> ResumirAsync(IReadOnlyCollection<Reporte> reportes, CancellationToken ct)
        {
            var ids = reportes.Select(r => r.IdReporte).ToList();
            var activas = reportes.Where(r => r.IdVersionActiva != null).Select(r => r.IdVersionActiva!.Value).ToList();
            var versiones = await _db.ReporteVersiones.AsNoTracking()
                .Where(v => activas.Contains(v.IdVersion))
                .Select(v => new { v.IdVersion, v.NumeroVersion, v.ConfiguracionJson, v.FechaPublicacion })
                .ToDictionaryAsync(v => v.IdVersion, ct);
            var conBorrador = (await _db.ReporteVersiones.AsNoTracking()
                .Where(v => ids.Contains(v.IdReporte) && v.Estado == EstadosVersionReporte.Borrador)
                .Select(v => v.IdReporte).ToListAsync(ct)).ToHashSet();

            var dueno = Dueno;
            var personalizados = dueno == null
                ? new Dictionary<string, int>()
                : await _db.Reportes.AsNoTracking().Where(r => r.IdTenant == dueno).ToDictionaryAsync(r => r.Codigo, r => r.IdReporte, ct);

            return reportes
                // Un global sin publicar o apagado no le sirve a una empresa: no aparece hasta que se publica (RP21).
                .Where(r => !EsAjeno(r.IdTenant) || (r.Activo && r.IdVersionActiva != null))
                .Select(r =>
                {
                    var activa = r.IdVersionActiva is { } id ? versiones.GetValueOrDefault(id) : null;
                    return new ResumenDeReporte(r.IdReporte, r.Codigo, r.Nombre, r.Descripcion, r.Modulo, r.FuenteDatos, _fuentes.Buscar(r.FuenteDatos)?.Nombre,
                        r.IdTenant == null, r.Activo, r.IdVersionActiva, activa?.NumeroVersion, activa == null ? null : MotorDePlantilla.De(activa.ConfiguracionJson),
                        activa?.FechaPublicacion, !EsAjeno(r.IdTenant) && conBorrador.Contains(r.IdReporte),
                        EsAjeno(r.IdTenant) && personalizados.TryGetValue(r.Codigo, out var propio) ? propio : null);
                })
                .OrderBy(r => r.Modulo, StringComparer.Ordinal).ThenBy(r => r.Nombre, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.IdReporte)
                .ToList();
        }

        // ── Alta (RP21) ─────────────────────────────────────────────────────

        public Task<ResultadoDeReporte> CrearReporteAsync(NuevoReporte nuevo, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(nuevo);
            return EnTransaccionAsync("crear el reporte", async () =>
            {
                var errores = new List<string>();
                var fuente = _fuentes.Buscar(nuevo.Fuente);
                if (fuente == null) errores.Add("Elige de dónde salen los datos del reporte.");
                var nombre = Limpio(nuevo.Nombre);
                var descripcion = Limpio(nuevo.Descripcion);
                var identificador = Identificador(nombre);
                if (nombre.Length > 150) errores.Add("El nombre admite hasta 150 caracteres.");
                else if (identificador.Length < 3) errores.Add("Escribe un nombre de al menos 3 letras.");
                if (descripcion.Length > 500) errores.Add("La descripción admite hasta 500 caracteres.");
                if (errores.Count > 0) return ResultadoDeReporte.Fallo(errores.ToArray());

                var reporte = new Reporte
                {
                    IdTenant = Dueno, Codigo = await CodigoLibreAsync(identificador, ct), Nombre = nombre, Descripcion = descripcion.Length == 0 ? null : descripcion,
                    Modulo = fuente!.Modulo, FuenteDatos = fuente.Codigo, TipoSalida = TiposSalidaReporte.Pdf, CreadoPor = Usuario, FechaCreacion = Ahora
                };
                _db.Reportes.Add(reporte);
                await _db.SaveChangesAsync(ct);

                var borrador = NuevoBorrador(reporte, 1, PlantillaPdfme.HojaCartaEnBlanco, null);
                await _db.SaveChangesAsync(ct);

                Anotar(reporte, AccionesBitacoraReporte.CrearReporte, null, null, $"Fuente: {fuente.Nombre}");
                Anotar(reporte, AccionesBitacoraReporte.CrearBorrador, null, borrador, "Versión 1, en una hoja en blanco");
                Auditar(TiposDeEvento.ReporteCreado, reporte, new Dictionary<string, object?> { ["nombre"] = reporte.Nombre, ["fuente"] = fuente.Codigo });
                await _db.SaveChangesAsync(ct);
                return ResultadoDeReporte.Exito(reporte.IdReporte, borrador.IdVersion, HuellaDe(borrador));
            }, ct);
        }

        /// <summary>El código a partir del nombre: <c>emp_</c> si es de un tenant, y con un número al final si ya está tomado.</summary>
        private async Task<string> CodigoLibreAsync(string identificador, CancellationToken ct)
        {
            var dueno = Dueno;
            var prefijo = dueno != null ? PrefijoPropio
                : identificador.StartsWith(PrefijoPropio, StringComparison.Ordinal) ? "rep_"
                : string.Empty;
            var sinNumero = prefijo + identificador;
            sinNumero = sinNumero[..Math.Min(sinNumero.Length, LargoMaximoDelCodigo - 4)].TrimEnd('_');   // deja sitio para «_999»

            var tomados = (await _db.Reportes.AsNoTracking().Where(r => r.IdTenant == dueno && r.Codigo.StartsWith(sinNumero)).Select(r => r.Codigo).ToListAsync(ct))
                .ToHashSet(StringComparer.Ordinal);
            var codigo = sinNumero;
            for (var n = 2; tomados.Contains(codigo); n++) codigo = $"{sinNumero}_{n}";
            return codigo;
        }

        /// <summary>«Constancia de Niñez (2026)» → «constancia_de_ninez_2026».</summary>
        private static string Identificador(string nombre)
        {
            var salida = new StringBuilder(nombre.Length);
            foreach (var c in nombre.Normalize(NormalizationForm.FormD))
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
                var minuscula = char.ToLowerInvariant(c);
                if (char.IsAsciiLetterLower(minuscula) || char.IsAsciiDigit(minuscula)) salida.Append(minuscula);
                else if (salida.Length > 0 && salida[^1] != '_') salida.Append('_');
            }
            return salida.ToString().TrimEnd('_');
        }

        // ── Borrador (RP12) ─────────────────────────────────────────────────

        public Task<ResultadoDeReporte> CrearBorradorAsync(int idReporte, CancellationToken ct = default)
            => EnTransaccionAsync("abrir el borrador", async () =>
            {
                var visto = await Visibles().FirstOrDefaultAsync(r => r.IdReporte == idReporte, ct);
                if (visto == null) return ResultadoDeReporte.Fallo(NoExiste);

                var dueno = Dueno;
                var reporte = visto;
                if (EsAjeno(visto.IdTenant))
                {
                    if (!visto.Activo || visto.IdVersionActiva == null) return ResultadoDeReporte.Fallo(NoExiste);
                    var propio = await _db.Reportes.AsNoTracking().Where(r => r.IdTenant == dueno && r.Codigo == visto.Codigo)
                        .Select(r => (int?)r.IdReporte).FirstOrDefaultAsync(ct);
                    if (propio != null)
                        return ResultadoDeReporte.Fallo("La empresa ya tiene su propia versión de este reporte: edítala ahí.") with { IdReporte = propio };

                    // La personalización: el mismo código, para que el motor la prefiera cuando tenga una versión publicada (RP4).
                    reporte = new Reporte
                    {
                        IdTenant = dueno, Codigo = visto.Codigo, Nombre = visto.Nombre, Descripcion = visto.Descripcion, Modulo = visto.Modulo,
                        FuenteDatos = visto.FuenteDatos, TipoSalida = visto.TipoSalida, CreadoPor = Usuario, FechaCreacion = Ahora
                    };
                    _db.Reportes.Add(reporte);
                    await _db.SaveChangesAsync(ct);
                }

                var versiones = await _db.ReporteVersiones.AsNoTracking().Where(v => v.IdReporte == reporte.IdReporte)
                    .OrderByDescending(v => v.NumeroVersion)
                    .Select(v => new { v.IdVersion, v.NumeroVersion, v.Estado }).ToListAsync(ct);
                if (versiones.FirstOrDefault(v => v.Estado == EstadosVersionReporte.Borrador) is { } abierto)
                    return ResultadoDeReporte.Fallo($"Ya hay un borrador abierto (versión {abierto.NumeroVersion}): sigue en él o descártalo.") with { IdReporte = reporte.IdReporte, IdVersion = abierto.IdVersion };

                // De dónde parte: la activa; si no hay, la última publicada; y si la empresa nunca publicó la suya, la global.
                var idOrigen = reporte.IdVersionActiva
                               ?? versiones.FirstOrDefault(v => v.Estado == EstadosVersionReporte.Publicada)?.IdVersion
                               ?? (dueno == null ? null : await _db.Reportes.AsNoTracking()
                                   .Where(r => r.IdTenant == null && r.Codigo == reporte.Codigo && r.Activo).Select(r => r.IdVersionActiva).FirstOrDefaultAsync(ct));
                var origen = idOrigen == null ? null : await _db.ReporteVersiones.AsNoTracking()
                    .Where(v => v.IdVersion == idOrigen).Select(v => new { v.IdVersion, v.NumeroVersion, v.ContenidoPlantilla, v.ConfiguracionJson }).FirstOrDefaultAsync(ct);

                var seCopia = origen != null && MotorDePlantilla.De(origen.ConfiguracionJson) == MotorDePlantilla.Pdfme;
                var numero = (versiones.FirstOrDefault()?.NumeroVersion ?? 0) + 1;
                var borrador = NuevoBorrador(reporte, numero, seCopia ? origen!.ContenidoPlantilla : PlantillaPdfme.HojaCartaEnBlanco, origen?.IdVersion);
                await _db.SaveChangesAsync(ct);

                var personaliza = reporte != visto;
                var deDonde = origen == null ? "en una hoja en blanco"
                    : seCopia ? $"copiada de la versión {origen.NumeroVersion}{(personaliza ? " de la plataforma" : string.Empty)}"
                    : $"en una hoja en blanco, porque la versión {origen.NumeroVersion} no se hizo con el diseñador";
                _db.ReporteBitacora.Add(Movimiento(reporte, personaliza ? AccionesBitacoraReporte.ClonarGlobal : AccionesBitacoraReporte.CrearBorrador,
                    origen?.IdVersion, borrador.IdVersion, $"Versión {numero}, {deDonde}", new { version = numero, version_origen = origen?.NumeroVersion }));
                await _db.SaveChangesAsync(ct);
                return ResultadoDeReporte.Exito(reporte.IdReporte, borrador.IdVersion, HuellaDe(borrador));
            }, ct);

        public Task<ResultadoDeReporte> GuardarBorradorAsync(int idReporte, string? contenido, string? huellaVista, CancellationToken ct = default)
            => EnTransaccionAsync("guardar el borrador", async () =>
            {
                var (reporte, borrador, fallo) = await BorradorAsync(idReporte, huellaVista, ct);
                if (fallo != null) return fallo;

                var errores = Validar(reporte!, contenido, paraPublicar: false);
                if (errores.Count > 0) return ResultadoDeReporte.Fallo(errores.ToArray());
                if (borrador!.ContenidoPlantilla == contenido && borrador.ConfiguracionJson == MotorDePlantilla.ConfiguracionPdfme)
                    return ResultadoDeReporte.Exito(reporte!.IdReporte, borrador.IdVersion, HuellaDe(borrador));

                var cambios = ComparadorDePlantillas.Comparar(borrador.ContenidoPlantilla, contenido!);
                var huellaAnterior = HuellaDe(borrador);
                borrador.ContenidoPlantilla = contenido!;
                borrador.ConfiguracionJson = MotorDePlantilla.ConfiguracionPdfme;
                Anotar(reporte!, AccionesBitacoraReporte.EditarBorrador, null, borrador,
                    cambios == null ? $"Versión {borrador.NumeroVersion}" : $"Versión {borrador.NumeroVersion}: {Contar(cambios)}",
                    new { version = borrador.NumeroVersion, huella_anterior = huellaAnterior, huella_nueva = HuellaDe(borrador) });
                await _db.SaveChangesAsync(ct);
                return ResultadoDeReporte.Exito(reporte!.IdReporte, borrador.IdVersion, HuellaDe(borrador));
            }, ct);

        private static string Contar(IReadOnlyList<CambioDeElemento> cambios)
        {
            var elementos = cambios.Where(c => c.Elemento != ComparadorDePlantillas.Hoja).ToList();
            var partes = new[]
            {
                (Cantidad: elementos.Count(c => c.Tipo == TipoDeCambio.Agregado), Que: "agregados"),
                (Cantidad: elementos.Count(c => c.Tipo == TipoDeCambio.Cambiado), Que: "cambiados"),
                (Cantidad: elementos.Count(c => c.Tipo == TipoDeCambio.Quitado), Que: "quitados"),
            }.Where(p => p.Cantidad > 0).Select(p => $"{p.Que}: {p.Cantidad}").ToList();
            var texto = partes.Count == 0 ? string.Empty : "elementos " + string.Join(", ", partes);
            return elementos.Count == cambios.Count ? (texto.Length == 0 ? "sin cambios en los elementos" : texto)
                : texto.Length == 0 ? "cambió la hoja" : texto + "; cambió la hoja";
        }

        public Task<ResultadoDeReporte> DescartarBorradorAsync(int idReporte, string? huellaVista, CancellationToken ct = default)
            => EnTransaccionAsync("descartar el borrador", async () =>
            {
                var (reporte, borrador, fallo) = await BorradorAsync(idReporte, huellaVista, ct);
                if (fallo != null) return fallo;

                _db.ReporteVersiones.Remove(borrador!);
                _db.ReporteBitacora.Add(Movimiento(reporte!, AccionesBitacoraReporte.DescartarBorrador, borrador!.IdVersion, null,
                    $"Versión {borrador.NumeroVersion}", new { version = borrador.NumeroVersion, huella = HuellaDe(borrador) }));
                await _db.SaveChangesAsync(ct);
                return ResultadoDeReporte.Exito(reporte!.IdReporte);
            }, ct);

        private ReporteVersion NuevoBorrador(Reporte reporte, int numero, string contenido, int? idVersionOrigen)
        {
            var borrador = new ReporteVersion
            {
                IdReporte = reporte.IdReporte, IdTenant = reporte.IdTenant, NumeroVersion = numero, Estado = EstadosVersionReporte.Borrador,
                ContenidoPlantilla = contenido, ConfiguracionJson = MotorDePlantilla.ConfiguracionPdfme, IdVersionOrigen = idVersionOrigen,
                IdCuenta = _quien.IdCuenta, CreadoPor = Usuario, FechaCreacion = Ahora
            };
            _db.ReporteVersiones.Add(borrador);
            return borrador;
        }

        /// <summary>El reporte propio con su borrador, si la huella es la que vio quien lo está cambiando.</summary>
        private async Task<(Reporte? Reporte, ReporteVersion? Borrador, ResultadoDeReporte? Fallo)> BorradorAsync(int idReporte, string? huellaVista, CancellationToken ct)
        {
            var (reporte, fallo) = await PropioAsync(idReporte, ct);
            if (reporte == null) return (null, null, fallo);

            var borrador = await _db.ReporteVersiones.FirstOrDefaultAsync(v => v.IdReporte == idReporte && v.Estado == EstadosVersionReporte.Borrador, ct);
            if (borrador == null) return (reporte, null, ResultadoDeReporte.Fallo(SinBorrador));
            return string.Equals(huellaVista, HuellaDe(borrador), StringComparison.OrdinalIgnoreCase)
                ? (reporte, borrador, null)
                : (reporte, null, ResultadoDeReporte.Fallo(CambiadoPorOtro));
        }

        private IReadOnlyList<string> Validar(Reporte reporte, string? contenido, bool paraPublicar)
            => _fuentes.Buscar(reporte.FuenteDatos) is { } fuente
                ? ValidadorDePlantillaPdfme.Validar(contenido, fuente.Campos.Select(c => c.Nombre), paraPublicar)
                : new[] { $"La fuente de datos «{reporte.FuenteDatos}» ya no está en la aplicación: este reporte no se puede cambiar." };

        // ── Versión activa (RP7) ────────────────────────────────────────────

        public Task<ResultadoDeReporte> PublicarAsync(int idReporte, string? huellaVista, string? motivo, CancellationToken ct = default)
            => EnTransaccionAsync("publicar el reporte", async () =>
            {
                if (ErrorDelMotivo(motivo, obligatorio: true) is { } sinMotivo) return ResultadoDeReporte.Fallo(sinMotivo);
                var (reporte, borrador, fallo) = await BorradorAsync(idReporte, huellaVista, ct);
                if (fallo != null) return fallo;

                var errores = MotorDePlantilla.De(borrador!.ConfiguracionJson) == MotorDePlantilla.Pdfme
                    ? Validar(reporte!, borrador.ContenidoPlantilla, paraPublicar: true)
                    : new[] { "Este borrador no se hizo con el diseñador: descártalo y abre uno nuevo." };
                if (errores.Count > 0) return ResultadoDeReporte.Fallo(errores.ToArray());

                // En dos guardados: la base solo acepta como activa una versión que ya esté publicada (disparador de rep_reportes).
                borrador.Estado = EstadosVersionReporte.Publicada;
                borrador.FechaPublicacion = Ahora;
                borrador.MotivoCambio = Limpio(motivo);
                await _db.SaveChangesAsync(ct);

                await ActivarVersionAsync(reporte!, borrador, AccionesBitacoraReporte.Publicar, TiposDeEvento.ReportePublicado, borrador.MotivoCambio, ct);
                return ResultadoDeReporte.Exito(reporte!.IdReporte, borrador.IdVersion);
            }, ct);

        public Task<ResultadoDeReporte> RevertirAsync(int idReporte, int idVersion, int? idVersionActivaVista, string? motivo, CancellationToken ct = default)
            => EnTransaccionAsync("revertir el reporte", async () =>
            {
                if (ErrorDelMotivo(motivo, obligatorio: true) is { } sinMotivo) return ResultadoDeReporte.Fallo(sinMotivo);
                var (reporte, fallo) = await PropioAsync(idReporte, ct);
                if (reporte == null) return fallo!;
                if (reporte.IdVersionActiva != idVersionActivaVista) return ResultadoDeReporte.Fallo(CambiadoPorOtro);

                var version = await _db.ReporteVersiones.AsNoTracking().FirstOrDefaultAsync(v => v.IdVersion == idVersion && v.IdReporte == idReporte, ct);
                if (version == null) return ResultadoDeReporte.Fallo("Esa versión no existe en este reporte.");
                if (version.IdVersion == reporte.IdVersionActiva) return ResultadoDeReporte.Fallo($"La versión {version.NumeroVersion} ya es la que se usa.");
                if (version.Estado != EstadosVersionReporte.Publicada) return ResultadoDeReporte.Fallo("Solo se puede volver a una versión publicada.");

                await ActivarVersionAsync(reporte, version, AccionesBitacoraReporte.Revertir, TiposDeEvento.ReporteRevertido, Limpio(motivo), ct);
                return ResultadoDeReporte.Exito(reporte.IdReporte, version.IdVersion);
            }, ct);

        /// <summary>Mueve la versión activa, con su bitácora y su auditoría en el mismo guardado.</summary>
        private async Task ActivarVersionAsync(Reporte reporte, ReporteVersion version, string accion, string evento, string motivo, CancellationToken ct)
        {
            var idAnterior = reporte.IdVersionActiva;
            var numeroAnterior = idAnterior == null ? null
                : await _db.ReporteVersiones.AsNoTracking().Where(v => v.IdVersion == idAnterior).Select(v => (int?)v.NumeroVersion).FirstOrDefaultAsync(ct);

            reporte.IdVersionActiva = version.IdVersion;
            // Lo que de verdad sale al imprimir con ella; queda en cada fila de rep_ejecuciones.
            reporte.TipoSalida = MotorDePlantilla.De(version.ConfiguracionJson) == MotorDePlantilla.Pdfme ? TiposSalidaReporte.Pdf : TiposSalidaReporte.ImpresionHtml;

            _db.ReporteBitacora.Add(Movimiento(reporte, accion, idAnterior, version.IdVersion,
                $"Versión {version.NumeroVersion}{(numeroAnterior == null ? string.Empty : $" en lugar de la {numeroAnterior}")}. Motivo: {motivo}",
                new { version = version.NumeroVersion, version_anterior = numeroAnterior, huella = HuellaDe(version) }));
            Auditar(evento, reporte, new Dictionary<string, object?>
            {
                ["version"] = version.NumeroVersion, ["versionAnterior"] = numeroAnterior, ["motivo"] = ConsultaDeAuditoria.EnmascararCorreos(motivo)
            });
            await _db.SaveChangesAsync(ct);
        }

        public Task<ResultadoDeReporte> ArchivarAsync(int idReporte, int idVersion, string? motivo, CancellationToken ct = default)
            => EnTransaccionAsync("archivar la versión", async () =>
            {
                if (ErrorDelMotivo(motivo, obligatorio: false) is { } malMotivo) return ResultadoDeReporte.Fallo(malMotivo);
                var (reporte, fallo) = await PropioAsync(idReporte, ct);
                if (reporte == null) return fallo!;

                var version = await _db.ReporteVersiones.FirstOrDefaultAsync(v => v.IdVersion == idVersion && v.IdReporte == idReporte, ct);
                if (version == null) return ResultadoDeReporte.Fallo("Esa versión no existe en este reporte.");
                if (version.Estado != EstadosVersionReporte.Publicada) return ResultadoDeReporte.Fallo("Solo se archiva una versión publicada.");
                if (version.IdVersion == reporte.IdVersionActiva) return ResultadoDeReporte.Fallo("Es la versión que se usa para imprimir: pon otra antes de archivarla.");

                version.Estado = EstadosVersionReporte.Archivada;
                Anotar(reporte, AccionesBitacoraReporte.Archivar, version, null, $"Versión {version.NumeroVersion}{ConMotivo(motivo)}");
                await _db.SaveChangesAsync(ct);
                return ResultadoDeReporte.Exito(reporte.IdReporte, version.IdVersion);
            }, ct);

        public Task<ResultadoDeReporte> CambiarEstadoAsync(int idReporte, bool activo, string? motivo, CancellationToken ct = default)
            => EnTransaccionAsync(activo ? "activar el reporte" : "desactivar el reporte", async () =>
            {
                if (ErrorDelMotivo(motivo, obligatorio: false) is { } malMotivo) return ResultadoDeReporte.Fallo(malMotivo);
                var (reporte, fallo) = await PropioAsync(idReporte, ct);
                if (reporte == null) return fallo!;
                if (reporte.Activo == activo) return ResultadoDeReporte.Fallo(activo ? "El reporte ya está activo." : "El reporte ya está desactivado.");

                reporte.Activo = activo;
                Anotar(reporte, activo ? AccionesBitacoraReporte.Activar : AccionesBitacoraReporte.Desactivar, null, null, ConMotivo(motivo).TrimStart('.', ' '));
                Auditar(TiposDeEvento.ReporteEstado, reporte, new Dictionary<string, object?>
                {
                    ["activo"] = activo, ["motivo"] = ConsultaDeAuditoria.EnmascararCorreos(Limpio(motivo) is { Length: > 0 } texto ? texto : null)
                });
                await _db.SaveChangesAsync(ct);
                return ResultadoDeReporte.Exito(reporte.IdReporte);
            }, ct);

        // ── Ayudas ──────────────────────────────────────────────────────────

        /// <summary>El reporte, para cambiarlo: solo si es de quien lo pide.</summary>
        private async Task<(Reporte? Reporte, ResultadoDeReporte? Fallo)> PropioAsync(int idReporte, CancellationToken ct)
        {
            var reporte = await Visibles().FirstOrDefaultAsync(r => r.IdReporte == idReporte, ct);
            if (reporte == null) return (null, ResultadoDeReporte.Fallo(NoExiste));
            return EsAjeno(reporte.IdTenant)
                ? (null, ResultadoDeReporte.Fallo("Este reporte es de la plataforma y se comparte entre empresas: personalízalo para cambiar solo el de la tuya."))
                : (reporte, null);
        }

        /// <summary>Todo o nada: el cambio, su bitácora y su auditoría quedan juntos, o no queda nada (D73).</summary>
        private async Task<ResultadoDeReporte> EnTransaccionAsync(string que, Func<Task<ResultadoDeReporte>> accion, CancellationToken ct)
        {
            if (!HayAmbito) return ResultadoDeReporte.Fallo(SinAmbito);

            await using var transaccion = await _db.Database.BeginTransactionAsync(ct);
            try
            {
                var resultado = await accion();
                if (resultado.Ok) await transaccion.CommitAsync(ct);
                else await DeshacerAsync();
                return resultado;
            }
            catch (DbUpdateConcurrencyException)
            {
                await DeshacerAsync();
                return ResultadoDeReporte.Fallo(CambiadoPorOtro);
            }
            catch (DbUpdateException ex)
            {
                // Un índice único (dos personas a la vez), un disparador de la base o la política por tenant: no queda nada a medias.
                _log.LogWarning(ex, "Reportes: no se pudo {Que}.", que);
                await DeshacerAsync();
                return ResultadoDeReporte.Fallo($"No se pudo {que} y no se guardó nada. Vuelve a cargar la página e intenta de nuevo.");
            }

            async Task DeshacerAsync()
            {
                await transaccion.RollbackAsync(CancellationToken.None);
                _db.ChangeTracker.Clear();
            }
        }

        private void Anotar(Reporte reporte, string accion, ReporteVersion? anterior, ReporteVersion? nueva, string? observaciones, object? detalle = null)
            => _db.ReporteBitacora.Add(Movimiento(reporte, accion, anterior?.IdVersion, nueva?.IdVersion, observaciones,
                detalle ?? ((nueva ?? anterior) is { } version ? new { version = version.NumeroVersion } : null)));

        private ReporteBitacora Movimiento(Reporte reporte, string accion, int? idVersionAnterior, int? idVersionNueva, string? observaciones, object? detalle) => new()
        {
            IdTenant = reporte.IdTenant, IdReporte = reporte.IdReporte, CodigoReporte = reporte.Codigo, Accion = accion, IdVersionAnterior = idVersionAnterior,
            IdVersionNueva = idVersionNueva, Observaciones = string.IsNullOrWhiteSpace(observaciones) ? null : Cortar(observaciones, 1000),
            DetalleJson = detalle == null ? null : JsonSerializer.Serialize(detalle), IdCuenta = _quien.IdCuenta, Usuario = Usuario,
            IdCorrelacion = _quien.IdCorrelacion is { Length: > 0 } correlacion ? Cortar(correlacion, 64) : null, FechaHora = Ahora
        };

        private void Auditar(string tipo, Reporte reporte, Dictionary<string, object?> detalle)
            => _db.AddRange(new ConstructorDeEventosDeAdministracion(_quien, null, _tiempo).Reporte(tipo, reporte, detalle));

        private static string? ErrorDelMotivo(string? motivo, bool obligatorio)
        {
            var limpio = Limpio(motivo);
            return limpio.Length == 0 && obligatorio ? "Escribe el motivo del cambio."
                : limpio.Length > 500 ? "El motivo admite hasta 500 caracteres."
                : null;
        }

        private static string ConMotivo(string? motivo) => Limpio(motivo) is { Length: > 0 } texto ? $". Motivo: {texto}" : string.Empty;

        private static string HuellaDe(ReporteVersion v) => MotorDePlantilla.Huella(v.ContenidoPlantilla, v.ConfiguracionJson);

        private static string Limpio(string? texto) => (texto ?? string.Empty).Trim();

        private static string Cortar(string texto, int largo) => texto.Length <= largo ? texto : texto[..largo];
    }
}
