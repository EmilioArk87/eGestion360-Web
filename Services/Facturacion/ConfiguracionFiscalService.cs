using System.Data;
using System.Net.Mail;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Models.Facturacion;
using eGestion360Web.Services.Auditoria;

namespace eGestion360Web.Services.Facturacion
{
    /// <param name="MontoIdentificacion">Nulo = no se cambia (una empresa nueva queda con el del reglamento).</param>
    public sealed record DatosDeEmisor(
        string? Rtn, string? RazonSocial, string? NombreComercial, string? Direccion, string? Telefono, string? Correo,
        decimal? MontoIdentificacion = null);

    public sealed record DatosDeEstablecimiento(int IdEstablecimiento, string? Codigo, string? Nombre, string? Direccion, string? Telefono, bool Activo);

    public sealed record DatosDePunto(int IdPuntoEmision, int IdEstablecimiento, string? Codigo, string? Nombre, string? Tipo, bool Activo);

    /// <param name="ProximoNumero">El correlativo que sigue; si no se indica, el inicial del rango.</param>
    public sealed record DatosDeAutorizacion(
        int IdPuntoEmision, string? TipoDocumento, string? Modalidad, string? Cai, int RangoInicial, int RangoFinal,
        int? ProximoNumero, DateOnly? FechaLimiteEmision);

    public sealed record ResultadoFiscal(bool Ok, int Id, IReadOnlyList<string> Errores)
    {
        public static ResultadoFiscal Bien(int id) => new(true, id, Array.Empty<string>());
        public static ResultadoFiscal Mal(params string[] errores) => new(false, 0, errores);
        public static ResultadoFiscal Mal(IReadOnlyList<string> errores) => new(false, 0, errores);
    }

    /// <summary>Un punto de emisión con la autorización que le toca usar, para la pantalla de emisión.</summary>
    /// <param name="Vencida">Solo imprenta: ya venció y sirve únicamente para cargar formularios fechados dentro del plazo.</param>
    public sealed record PuntoParaEmitir(
        int IdPuntoEmision, string Nombre, string Prefijo, string Modalidad, string Cai, int Proximo, int RangoFinal,
        DateOnly FechaLimite, int Restantes, bool Vencida, IReadOnlyList<string> Avisos);

    public sealed record ResumenFiscal(
        FiscalDatosEmisor? Emisor,
        IReadOnlyList<FiscalEstablecimiento> Establecimientos,
        IReadOnlyList<FiscalNumeroAnulado> Anulados,
        IReadOnlyList<string> Avisos,
        DateOnly Hoy);

    public interface IConfiguracionFiscalService
    {
        /// <summary>Todo lo de la empresa: emisor, establecimientos con sus puntos y CAI, formularios anulados y avisos.</summary>
        Task<ResumenFiscal> ResumenAsync(int idEmpresa, CancellationToken ct = default);

        /// <summary>Los puntos desde los que se puede emitir ese documento, con la autorización que toca y sus avisos.</summary>
        Task<IReadOnlyList<PuntoParaEmitir>> PuntosParaEmitirAsync(int idEmpresa, string tipoDocumento, CancellationToken ct = default);

        Task<ResultadoFiscal> GuardarEmisorAsync(int idEmpresa, DatosDeEmisor datos, string usuario, CancellationToken ct = default);
        Task<ResultadoFiscal> GuardarEstablecimientoAsync(int idEmpresa, DatosDeEstablecimiento datos, string usuario, CancellationToken ct = default);
        Task<ResultadoFiscal> GuardarPuntoAsync(int idEmpresa, DatosDePunto datos, string usuario, CancellationToken ct = default);
        Task<ResultadoFiscal> RegistrarCaiAsync(int idEmpresa, DatosDeAutorizacion datos, string usuario, CancellationToken ct = default);
        Task<ResultadoFiscal> CancelarCaiAsync(int idEmpresa, int idAutorizacion, string? motivo, string usuario, CancellationToken ct = default);

        /// <summary>Registra como anulado el formulario preimpreso que sigue (dañado o mal llenado): su número queda usado.</summary>
        Task<ResultadoFiscal> AnularFormularioAsync(
            int idEmpresa, int idPuntoEmision, int numero, DateTime fechaDocumento, string? motivo, string usuario, CancellationToken ct = default);
    }

    /// <summary>
    /// La configuración con la que cada empresa factura. Todo se guarda por empresa (y la RLS la separa por suscriptor). Una
    /// autorización no se edita: si quedó mal se cancela y se registra otra.
    /// </summary>
    public sealed partial class ConfiguracionFiscalService : IConfiguracionFiscalService
    {
        /// <summary>Documentos que salen con CAI: la factura y, desde el script 057, las notas de crédito y de débito.</summary>
        public static readonly IReadOnlyList<string> DocumentosHabilitados =
            new[] { TipoDocumentoFiscal.Factura, TipoDocumentoFiscal.NotaCredito, TipoDocumentoFiscal.NotaDebito };

        private readonly ApplicationDbContext _db;
        private readonly TimeProvider _reloj;
        private readonly ILogger<ConfiguracionFiscalService> _log;
        private readonly IAuditoriaDeSeguridad? _auditoria;

        public ConfiguracionFiscalService(
            ApplicationDbContext db, TimeProvider reloj, ILogger<ConfiguracionFiscalService> log, IAuditoriaDeSeguridad? auditoria = null)
        {
            _db = db;
            _reloj = reloj;
            _log = log;
            _auditoria = auditoria;
        }

        // ── Consultas ────────────────────────────────────────────────────

        public async Task<ResumenFiscal> ResumenAsync(int idEmpresa, CancellationToken ct = default)
        {
            var hoy = ZonaHorariaHonduras.Hoy(_reloj);
            var emisor = await _db.FiscalDatosEmisor.AsNoTracking().FirstOrDefaultAsync(e => e.IdEmpresa == idEmpresa, ct);
            var establecimientos = await EstablecimientosAsync(idEmpresa, ct);
            var anulados = await _db.FiscalNumerosAnulados.AsNoTracking()
                .Where(n => n.IdEmpresa == idEmpresa)
                .OrderByDescending(n => n.IdAnulado)
                .Take(50)
                .ToListAsync(ct);

            var avisos = new List<string>();
            if (emisor is null) avisos.Add("Faltan los datos del emisor: sin ellos no se pueden emitir facturas.");
            var puntosActivos = establecimientos.Where(e => e.Activo).SelectMany(e => e.Puntos.Where(p => p.Activo), (e, p) => (e, p)).ToList();
            if (puntosActivos.Count == 0) avisos.Add("No hay ningún punto de emisión activo: sin él no se pueden emitir facturas.");
            foreach (var (e, p) in puntosActivos)
            {
                foreach (var documento in DocumentosHabilitados)
                {
                    var deDocumento = p.Autorizaciones.Where(a => a.TipoDocumento == documento).ToList();
                    // Una empresa que todavía no emite notas no tiene por qué ver un aviso por no tener su CAI: se avisa de las que ya
                    // registró (por vencer, por agotarse). Las facturas sí lo exigen siempre.
                    if (documento != TipoDocumentoFiscal.Factura && deDocumento.Count == 0) continue;
                    var punto = documento == TipoDocumentoFiscal.Factura
                        ? $"{e.Codigo}-{p.Codigo}"
                        : $"{e.Codigo}-{p.Codigo} ({NumeracionFiscal.NombreDelDocumento(documento)})";
                    avisos.AddRange(ReglasDeAutorizacion.Avisos(deDocumento, hoy, punto));
                }
            }

            return new ResumenFiscal(emisor, establecimientos, anulados, avisos, hoy);
        }

        public async Task<IReadOnlyList<PuntoParaEmitir>> PuntosParaEmitirAsync(int idEmpresa, string tipoDocumento, CancellationToken ct = default)
        {
            var hoy = ZonaHorariaHonduras.Hoy(_reloj);
            var puntos = new List<PuntoParaEmitir>();

            foreach (var e in (await EstablecimientosAsync(idEmpresa, ct)).Where(e => e.Activo))
            foreach (var p in e.Puntos.Where(p => p.Activo))
            {
                var propias = p.Autorizaciones.Where(a => a.TipoDocumento == tipoDocumento).ToList();
                var actual = ReglasDeAutorizacion.Elegir(propias, hoy, hoy);
                var vencida = false;
                if (actual is null)
                {
                    // Imprenta vencida con formularios sin cargar: se puede registrar uno fechado dentro del plazo.
                    actual = propias
                        .Where(a => a.Activa && a.Modalidad == ModalidadFiscal.Imprenta && a.ProximoNumero <= a.RangoFinal)
                        .OrderBy(a => a.RangoInicial)
                        .FirstOrDefault();
                    if (actual is null) continue;
                    vencida = true;
                }

                var codigo = $"{e.Codigo}-{p.Codigo}";
                puntos.Add(new PuntoParaEmitir(
                    p.IdPuntoEmision,
                    $"{codigo} · {e.Nombre} / {p.Nombre}",
                    NumeracionFiscal.Prefijo(e.Codigo, p.Codigo, tipoDocumento),
                    actual.Modalidad, actual.Cai, actual.ProximoNumero, actual.RangoFinal, actual.FechaLimiteEmision,
                    ReglasDeAutorizacion.Restantes(actual), vencida,
                    ReglasDeAutorizacion.Avisos(propias, hoy, codigo).ToList()));
            }

            return puntos;
        }

        private async Task<List<FiscalEstablecimiento>> EstablecimientosAsync(int idEmpresa, CancellationToken ct)
        {
            var lista = await _db.FiscalEstablecimientos.AsNoTracking()
                .Include(e => e.Puntos).ThenInclude(p => p.Autorizaciones)
                .Where(e => e.IdEmpresa == idEmpresa)
                .AsSplitQuery()
                .ToListAsync(ct);

            foreach (var e in lista)
            {
                e.Puntos = e.Puntos.OrderBy(p => p.Codigo, StringComparer.Ordinal).ToList();
                foreach (var p in e.Puntos)
                    p.Autorizaciones = p.Autorizaciones.OrderByDescending(a => a.Activa).ThenBy(a => a.RangoInicial).ToList();
            }

            return lista.OrderBy(e => e.Codigo, StringComparer.Ordinal).ToList();
        }

        // ── Emisor ───────────────────────────────────────────────────────

        public async Task<ResultadoFiscal> GuardarEmisorAsync(int idEmpresa, DatosDeEmisor datos, string usuario, CancellationToken ct = default)
        {
            if (!await ExisteEmpresaAsync(idEmpresa, ct)) return SinEmpresa();

            var errores = new List<string>();
            var rtn = SinSeparadores(datos.Rtn);
            if (rtn.Length != 14 || !rtn.All(char.IsAsciiDigit)) errores.Add("El RTN tiene 14 dígitos.");
            var razon = Requerido(datos.RazonSocial, 200, "La razón social", errores);
            var direccion = Requerido(datos.Direccion, 300, "La dirección", errores);
            var comercial = Opcional(datos.NombreComercial, 200, "El nombre comercial", errores);
            var telefono = Opcional(datos.Telefono, 30, "El teléfono", errores);
            var correo = Opcional(datos.Correo, 150, "El correo", errores);
            if (correo is not null && !MailAddress.TryCreate(correo, out _)) errores.Add("El correo no tiene un formato válido.");
            var monto = datos.MontoIdentificacion;
            if (monto is { } m && (m <= 0m || m > 1_000_000_000m || decimal.Round(m, 2) != m))
                errores.Add("El monto para identificar al consumidor final es mayor que 0, con 2 decimales como máximo.");
            if (errores.Count > 0) return ResultadoFiscal.Mal(errores);

            var emisor = await _db.FiscalDatosEmisor.FirstOrDefaultAsync(e => e.IdEmpresa == idEmpresa, ct);
            var ahora = DateTime.UtcNow;
            if (emisor is null)
            {
                emisor = new FiscalDatosEmisor { IdEmpresa = idEmpresa, CreadoPor = Quien(usuario), FechaCreacion = ahora };
                _db.FiscalDatosEmisor.Add(emisor);
            }
            else
            {
                emisor.ModificadoPor = Quien(usuario);
                emisor.FechaModificacion = ahora;
            }

            emisor.Rtn = rtn;
            emisor.RazonSocial = razon;
            emisor.NombreComercial = comercial;
            emisor.Direccion = direccion;
            emisor.Telefono = telefono;
            emisor.Correo = correo;
            if (monto is not null) emisor.MontoIdentificacionConsumidor = monto.Value;

            if (!await GuardarSinRepetirAsync(ct)) return ResultadoFiscal.Mal("Otra persona guardó los datos del emisor a la vez. Vuelva a abrir la pantalla.");

            await AuditarAsync(TiposDeEvento.FiscalEmisor, idEmpresa, "emisor_fiscal", emisor.IdDatosEmisor, new { rtn, razonSocial = razon, montoIdentificacion = emisor.MontoIdentificacionConsumidor }, ct);
            return ResultadoFiscal.Bien(emisor.IdDatosEmisor);
        }

        // ── Establecimientos y puntos ────────────────────────────────────

        public async Task<ResultadoFiscal> GuardarEstablecimientoAsync(
            int idEmpresa, DatosDeEstablecimiento datos, string usuario, CancellationToken ct = default)
        {
            if (!await ExisteEmpresaAsync(idEmpresa, ct)) return SinEmpresa();

            var errores = new List<string>();
            var codigo = CodigoDeTres(datos.Codigo, "El código del establecimiento", errores);
            var nombre = Requerido(datos.Nombre, 100, "El nombre", errores);
            var direccion = Requerido(datos.Direccion, 300, "La dirección", errores);
            var telefono = Opcional(datos.Telefono, 30, "El teléfono", errores);
            if (errores.Count > 0) return ResultadoFiscal.Mal(errores);

            FiscalEstablecimiento? establecimiento;
            var ahora = DateTime.UtcNow;
            if (datos.IdEstablecimiento == 0)
            {
                establecimiento = new FiscalEstablecimiento { IdEmpresa = idEmpresa, CreadoPor = Quien(usuario), FechaCreacion = ahora };
                _db.FiscalEstablecimientos.Add(establecimiento);
            }
            else
            {
                establecimiento = await _db.FiscalEstablecimientos
                    .FirstOrDefaultAsync(e => e.IdEstablecimiento == datos.IdEstablecimiento && e.IdEmpresa == idEmpresa, ct);
                if (establecimiento is null) return ResultadoFiscal.Mal("El establecimiento no existe en la empresa.");

                if (establecimiento.Codigo != codigo && await _db.FiscalAutorizaciones
                        .AnyAsync(a => a.PuntoEmision.IdEstablecimiento == establecimiento.IdEstablecimiento, ct))
                    return ResultadoFiscal.Mal("El código no se puede cambiar: el establecimiento ya tiene CAI registrados con él.");

                establecimiento.ModificadoPor = Quien(usuario);
                establecimiento.FechaModificacion = ahora;
            }

            if (await _db.FiscalEstablecimientos.AnyAsync(
                    e => e.IdEmpresa == idEmpresa && e.Codigo == codigo && e.IdEstablecimiento != datos.IdEstablecimiento, ct))
                return ResultadoFiscal.Mal($"Ya existe el establecimiento {codigo}.");

            establecimiento.Codigo = codigo;
            establecimiento.Nombre = nombre;
            establecimiento.Direccion = direccion;
            establecimiento.Telefono = telefono;
            establecimiento.Activo = datos.Activo;

            if (!await GuardarSinRepetirAsync(ct)) return ResultadoFiscal.Mal($"Ya existe el establecimiento {codigo}.");

            await AuditarAsync(TiposDeEvento.FiscalEstablecimiento, idEmpresa, "establecimiento_fiscal", establecimiento.IdEstablecimiento,
                new { establecimiento = codigo, nombre, activo = datos.Activo }, ct);
            return ResultadoFiscal.Bien(establecimiento.IdEstablecimiento);
        }

        public async Task<ResultadoFiscal> GuardarPuntoAsync(int idEmpresa, DatosDePunto datos, string usuario, CancellationToken ct = default)
        {
            if (!await ExisteEmpresaAsync(idEmpresa, ct)) return SinEmpresa();

            var errores = new List<string>();
            var codigo = CodigoDeTres(datos.Codigo, "El código del punto de emisión", errores);
            var nombre = Requerido(datos.Nombre, 100, "El nombre", errores);
            var tipo = (datos.Tipo ?? string.Empty).Trim().ToLowerInvariant();
            if (tipo != TipoPuntoEmision.Fijo && tipo != TipoPuntoEmision.Movil) errores.Add("El tipo de punto es fijo o móvil.");
            if (errores.Count > 0) return ResultadoFiscal.Mal(errores);

            var establecimiento = await _db.FiscalEstablecimientos.AsNoTracking()
                .FirstOrDefaultAsync(e => e.IdEstablecimiento == datos.IdEstablecimiento && e.IdEmpresa == idEmpresa, ct);
            if (establecimiento is null) return ResultadoFiscal.Mal("Elija un establecimiento de la empresa.");

            FiscalPuntoEmision? punto;
            var ahora = DateTime.UtcNow;
            if (datos.IdPuntoEmision == 0)
            {
                punto = new FiscalPuntoEmision { IdEmpresa = idEmpresa, CreadoPor = Quien(usuario), FechaCreacion = ahora };
                _db.FiscalPuntosEmision.Add(punto);
            }
            else
            {
                punto = await _db.FiscalPuntosEmision
                    .FirstOrDefaultAsync(p => p.IdPuntoEmision == datos.IdPuntoEmision && p.IdEmpresa == idEmpresa, ct);
                if (punto is null) return ResultadoFiscal.Mal("El punto de emisión no existe en la empresa.");

                if ((punto.Codigo != codigo || punto.IdEstablecimiento != datos.IdEstablecimiento)
                    && await _db.FiscalAutorizaciones.AnyAsync(a => a.IdPuntoEmision == punto.IdPuntoEmision, ct))
                    return ResultadoFiscal.Mal("El código y el establecimiento no se pueden cambiar: el punto ya tiene CAI registrados.");

                punto.ModificadoPor = Quien(usuario);
                punto.FechaModificacion = ahora;
            }

            if (await _db.FiscalPuntosEmision.AnyAsync(
                    p => p.IdEstablecimiento == datos.IdEstablecimiento && p.Codigo == codigo && p.IdPuntoEmision != datos.IdPuntoEmision, ct))
                return ResultadoFiscal.Mal($"El establecimiento {establecimiento.Codigo} ya tiene el punto {codigo}.");

            punto.IdEstablecimiento = datos.IdEstablecimiento;
            punto.Codigo = codigo;
            punto.Nombre = nombre;
            punto.Tipo = tipo;
            punto.Activo = datos.Activo;

            if (!await GuardarSinRepetirAsync(ct))
                return ResultadoFiscal.Mal($"El establecimiento {establecimiento.Codigo} ya tiene el punto {codigo}.");

            await AuditarAsync(TiposDeEvento.FiscalPuntoEmision, idEmpresa, "punto_emision", punto.IdPuntoEmision,
                new { establecimiento = establecimiento.Codigo, puntoEmision = codigo, nombre, tipo, activo = datos.Activo }, ct);
            return ResultadoFiscal.Bien(punto.IdPuntoEmision);
        }

        // ── CAI ──────────────────────────────────────────────────────────

        public async Task<ResultadoFiscal> RegistrarCaiAsync(
            int idEmpresa, DatosDeAutorizacion datos, string usuario, CancellationToken ct = default)
        {
            if (!await ExisteEmpresaAsync(idEmpresa, ct)) return SinEmpresa();

            var errores = new List<string>();
            var tipo = (datos.TipoDocumento ?? string.Empty).Trim().ToLowerInvariant();
            if (!DocumentosHabilitados.Contains(tipo)) errores.Add("Elija el tipo de documento.");
            var modalidad = (datos.Modalidad ?? string.Empty).Trim().ToLowerInvariant();
            if (modalidad != ModalidadFiscal.Autoimpresor && modalidad != ModalidadFiscal.Imprenta)
                errores.Add("Elija la modalidad: autoimpresor o imprenta.");

            var cai = (datos.Cai ?? string.Empty).Replace(" ", string.Empty).ToUpperInvariant();
            if (!FormaDeCai().IsMatch(cai)) errores.Add("El CAI son letras, números y guiones, como aparece en la resolución del SAR.");

            if (datos.RangoInicial < 1 || datos.RangoFinal < datos.RangoInicial || datos.RangoFinal > NumeracionFiscal.MaximoCorrelativo)
                errores.Add($"El rango va de menor a mayor, entre 1 y {NumeracionFiscal.MaximoCorrelativo}.");
            var proximo = datos.ProximoNumero ?? datos.RangoInicial;
            if (proximo < datos.RangoInicial || proximo > datos.RangoFinal)
                errores.Add("El número que sigue tiene que estar dentro del rango autorizado.");

            var hoy = ZonaHorariaHonduras.Hoy(_reloj);
            if (datos.FechaLimiteEmision is null)
                errores.Add("Falta la fecha límite de emisión.");
            else if (modalidad == ModalidadFiscal.Autoimpresor && datos.FechaLimiteEmision.Value < hoy)
                errores.Add("Ese CAI ya está vencido: con autoimpresor no se podría emitir.");

            if (errores.Count > 0) return ResultadoFiscal.Mal(errores);

            var punto = await _db.FiscalPuntosEmision.AsNoTracking()
                .Include(p => p.Establecimiento)
                .FirstOrDefaultAsync(p => p.IdPuntoEmision == datos.IdPuntoEmision && p.IdEmpresa == idEmpresa, ct);
            if (punto is null) return ResultadoFiscal.Mal("Elija un punto de emisión de la empresa.");
            if (!punto.Activo || !punto.Establecimiento.Activo) return ResultadoFiscal.Mal("El punto de emisión está inactivo.");

            // Serializable: dos registros a la vez no pueden dejar rangos que se pisan.
            await using var transaccion = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);

            // Dos autorizaciones activas del mismo punto no pueden compartir números. Una cancelada no estorba por sí sola (así se
            // corrige un registro equivocado); lo que cuenta es lo que ya se usó.
            var choca = await _db.FiscalAutorizaciones.AsNoTracking()
                .Where(a => a.IdPuntoEmision == punto.IdPuntoEmision && a.TipoDocumento == tipo && a.Activa
                            && a.RangoInicial <= datos.RangoFinal && a.RangoFinal >= datos.RangoInicial)
                .FirstOrDefaultAsync(ct);
            if (choca is not null)
                return ResultadoFiscal.Mal(
                    $"El rango se cruza con el del CAI {choca.Cai} ({choca.RangoInicial:D8} a {choca.RangoFinal:D8}) del mismo punto.");

            var prefijo = NumeracionFiscal.Prefijo(punto.Establecimiento.Codigo, punto.Codigo, tipo);
            var emitido = await _db.Facturas.AsNoTracking()
                .Where(f => f.IdEmpresa == idEmpresa && f.Serie == prefijo && f.Numero >= proximo && f.Numero <= datos.RangoFinal)
                .MaxAsync(f => f.Numero, ct);
            var anulado = await _db.FiscalNumerosAnulados.AsNoTracking()
                .Where(n => n.Autorizacion.IdPuntoEmision == punto.IdPuntoEmision && n.Autorizacion.TipoDocumento == tipo
                            && n.Numero >= proximo && n.Numero <= datos.RangoFinal)
                .MaxAsync(n => (int?)n.Numero, ct);
            var usado = Math.Max(emitido ?? 0, anulado ?? 0);
            if (usado > 0)
                return ResultadoFiscal.Mal(
                    $"El número {usado:D8} ya se usó en este punto: el número que sigue del CAI nuevo tiene que ser mayor.");

            var nueva = new FiscalAutorizacion
            {
                IdEmpresa = idEmpresa,
                IdPuntoEmision = punto.IdPuntoEmision,
                TipoDocumento = tipo,
                Modalidad = modalidad,
                Cai = cai,
                RangoInicial = datos.RangoInicial,
                RangoFinal = datos.RangoFinal,
                ProximoNumero = proximo,
                FechaLimiteEmision = datos.FechaLimiteEmision!.Value,
                Activa = true,
                CreadoPor = Quien(usuario),
                FechaCreacion = DateTime.UtcNow
            };
            _db.FiscalAutorizaciones.Add(nueva);
            await _db.SaveChangesAsync(ct);
            await transaccion.CommitAsync(ct);

            await AuditarAsync(TiposDeEvento.FiscalCaiRegistrado, idEmpresa, "autorizacion_fiscal", nueva.IdAutorizacion,
                new
                {
                    cai,
                    tipoDocumento = tipo,
                    modalidad,
                    punto = $"{punto.Establecimiento.Codigo}-{punto.Codigo}",
                    rangoInicial = nueva.RangoInicial,
                    rangoFinal = nueva.RangoFinal,
                    correlativo = proximo,
                    fechaLimite = nueva.FechaLimiteEmision.ToString("yyyy-MM-dd")
                }, ct);
            return ResultadoFiscal.Bien(nueva.IdAutorizacion);
        }

        public async Task<ResultadoFiscal> CancelarCaiAsync(
            int idEmpresa, int idAutorizacion, string? motivo, string usuario, CancellationToken ct = default)
        {
            var errores = new List<string>();
            var texto = Requerido(motivo, 300, "El motivo", errores);
            if (errores.Count > 0) return ResultadoFiscal.Mal(errores);

            var autorizacion = await _db.FiscalAutorizaciones.AsNoTracking()
                .FirstOrDefaultAsync(a => a.IdAutorizacion == idAutorizacion && a.IdEmpresa == idEmpresa, ct);
            if (autorizacion is null) return ResultadoFiscal.Mal("La autorización no existe en la empresa.");

            // En una sola sentencia: no pisa el número que una emisión simultánea acabe de avanzar.
            var quien = Quien(usuario);
            var ahora = DateTime.UtcNow;
            var canceladas = await _db.FiscalAutorizaciones
                .Where(a => a.IdAutorizacion == idAutorizacion && a.IdEmpresa == idEmpresa && a.Activa)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(a => a.Activa, false)
                    .SetProperty(a => a.MotivoCancelacion, texto)
                    .SetProperty(a => a.CanceladaPor, quien)
                    .SetProperty(a => a.FechaCancelacion, ahora), ct);
            if (canceladas != 1) return ResultadoFiscal.Mal("La autorización ya estaba cancelada.");

            var quedo = await _db.FiscalAutorizaciones.AsNoTracking()
                .Where(a => a.IdAutorizacion == idAutorizacion).Select(a => a.ProximoNumero).FirstAsync(ct);
            await AuditarAsync(TiposDeEvento.FiscalCaiCancelado, idEmpresa, "autorizacion_fiscal", idAutorizacion,
                new { cai = autorizacion.Cai, correlativo = quedo, motivo = texto }, ct);
            return ResultadoFiscal.Bien(idAutorizacion);
        }

        // ── Formularios preimpresos anulados ─────────────────────────────

        public async Task<ResultadoFiscal> AnularFormularioAsync(
            int idEmpresa, int idPuntoEmision, int numero, DateTime fechaDocumento, string? motivo, string usuario, CancellationToken ct = default)
        {
            var errores = new List<string>();
            var texto = Requerido(motivo, 300, "El motivo", errores);
            if (numero < 1) errores.Add("Escriba el número impreso en el formulario.");
            if (errores.Count > 0) return ResultadoFiscal.Mal(errores);

            await using var transaccion = await _db.Database.BeginTransactionAsync(ct);

            var reserva = await ReservaFiscal.ReservarAsync(
                _db, idEmpresa, idPuntoEmision, TipoDocumentoFiscal.Factura, fechaDocumento, numero, _reloj, ct);
            if (reserva.Error is not null) return ResultadoFiscal.Mal(reserva.Error);
            if (reserva.Autorizacion!.Modalidad != ModalidadFiscal.Imprenta)
                return ResultadoFiscal.Mal("Solo se anulan formularios sueltos en la modalidad imprenta.");

            var anulado = new FiscalNumeroAnulado
            {
                IdEmpresa = idEmpresa,
                IdAutorizacion = reserva.Autorizacion.IdAutorizacion,
                Numero = reserva.Numero,
                NumeroFiscal = reserva.NumeroFiscal,
                FechaDocumento = DateOnly.FromDateTime(fechaDocumento),
                Motivo = texto,
                CreadoPor = Quien(usuario),
                FechaCreacion = DateTime.UtcNow
            };
            _db.FiscalNumerosAnulados.Add(anulado);
            await _db.SaveChangesAsync(ct);
            await transaccion.CommitAsync(ct);

            await AuditarAsync(TiposDeEvento.FiscalFormularioAnulado, idEmpresa, "formulario_anulado", anulado.IdAnulado,
                new { numeroFiscal = anulado.NumeroFiscal, cai = reserva.Autorizacion.Cai, motivo = texto }, ct);
            return ResultadoFiscal.Bien(anulado.IdAnulado);
        }

        // ── Ayudas ───────────────────────────────────────────────────────

        private Task<bool> ExisteEmpresaAsync(int idEmpresa, CancellationToken ct)
            => idEmpresa > 0 ? _db.Empresas.AnyAsync(e => e.IdEmpresa == idEmpresa && !e.Eliminado, ct) : Task.FromResult(false);

        private static ResultadoFiscal SinEmpresa() => ResultadoFiscal.Mal("Elija una empresa para configurar su facturación.");

        private static string SinSeparadores(string? texto) => (texto ?? string.Empty).Replace(" ", string.Empty).Replace("-", string.Empty);

        private static string Requerido(string? texto, int largo, string nombre, List<string> errores)
        {
            var valor = (texto ?? string.Empty).Trim();
            if (valor.Length == 0) errores.Add($"{nombre} es obligatorio.");
            else if (valor.Length > largo) errores.Add($"{nombre} admite hasta {largo} caracteres.");
            return valor;
        }

        private static string? Opcional(string? texto, int largo, string nombre, List<string> errores)
        {
            var valor = (texto ?? string.Empty).Trim();
            if (valor.Length > largo) errores.Add($"{nombre} admite hasta {largo} caracteres.");
            return valor.Length == 0 ? null : valor;
        }

        private static string CodigoDeTres(string? texto, string nombre, List<string> errores)
        {
            var valor = (texto ?? string.Empty).Trim();
            if (valor.Length != 3 || !valor.All(char.IsAsciiDigit)) errores.Add($"{nombre} son 3 dígitos (por ejemplo, 001).");
            return valor;
        }

        private static string Quien(string usuario) => usuario.Length <= 100 ? usuario : usuario[..100];

        /// <summary>Guarda; false si el índice único rechazó la fila porque otra petición creó la misma.</summary>
        private async Task<bool> GuardarSinRepetirAsync(CancellationToken ct)
        {
            try
            {
                await _db.SaveChangesAsync(ct);
                return true;
            }
            catch (DbUpdateException ex) when (ex.GetBaseException() is SqlException { Number: 2601 or 2627 })
            {
                _db.ChangeTracker.Clear();
                return false;
            }
        }

        private async Task AuditarAsync(string tipo, int idEmpresa, string objetoTipo, int objetoId, object detalle, CancellationToken ct)
        {
            _log.LogInformation("Configuración fiscal: {Tipo} empresa {Empresa} objeto {Id}", tipo, idEmpresa, objetoId);
            if (_auditoria is null) return;
            await _auditoria.RegistrarAsync(new EventoDeSeguridad(tipo)
            {
                IdEmpresa = idEmpresa,
                ObjetoTipo = objetoTipo,
                ObjetoId = objetoId.ToString(),
                Detalle = detalle
            }, ct);
        }

        [GeneratedRegex(@"^[A-Z0-9-]{6,50}$")]
        private static partial Regex FormaDeCai();
    }
}
