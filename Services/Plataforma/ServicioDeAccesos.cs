using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Models;
using eGestion360Web.Models.Plataforma;
using eGestion360Web.Services.Auditoria;
using eGestion360Web.Services.Derechos;
using eGestion360Web.Services.Identidad;
using eGestion360Web.Services.Personas;
using eGestion360Web.Services.Tenancy;

namespace eGestion360Web.Services.Plataforma
{
    /// <summary>Una empresa a la que llega un acceso, con qué rol y si ese acceso está encendido.</summary>
    public sealed record EmpresaDeUnAcceso(int IdEmpresa, string Empresa, string Rol, bool Principal, bool Activo, bool EmpresaActiva);

    /// <summary>El acceso de una cuenta a un suscriptor (su membresía), como lo ve la consola.</summary>
    /// <param name="Impedimentos">Por qué hoy no puede entrar a este suscriptor; vacío si puede (D87).</param>
    /// <param name="IdUsuario">El usuario de esta cuenta en una empresa del suscriptor, para corregirlo en «Usuarios»; nulo si no tiene.</param>
    /// <param name="UltimoAdministrador">Verdadero si es la única persona que hoy administra el suscriptor: no se puede suspender (D88).</param>
    public sealed record AccesoDeSuscriptor(int IdMembresia, int IdCuenta, string Cuenta, string Correo, string? Persona, bool EsOperador,
        string Estado, DateTime? SuspendidaPorLaConsola, string? MotivoDeLaSuspension, IReadOnlyList<EmpresaDeUnAcceso> Empresas,
        IReadOnlyList<string> Impedimentos, int? IdUsuario, bool UltimoAdministrador, DateTime? UltimoIngreso)
    {
        public bool PuedeEntrar => Impedimentos.Count == 0;
    }

    public sealed record AccesosDeSuscriptor(int IdTenant, string Codigo, string Nombre, string Tipo, string Estado,
        IReadOnlyList<AccesoDeSuscriptor> Accesos, int Usuarios, int? TopeDeUsuarios);

    /// <summary>Suspender un acceso o quitarle la suspensión: siempre con motivo y escribiendo el código del suscriptor.</summary>
    public sealed record CambioDeAcceso(int IdTenant, int IdMembresia, string? Motivo, string? CodigoDeConfirmacion);

    /// <summary>La cuenta a la que se le va a dar acceso, para revisarla antes de confirmar.</summary>
    /// <param name="Impedimento">Por qué no se le puede dar acceso a este suscriptor; nulo si se puede.</param>
    public sealed record CuentaParaAcceso(string Cuenta, string Correo, bool EsOperador, string? Impedimento);

    public sealed record RolParaAcceso(int IdRol, int IdEmpresa, string Nombre);

    public sealed record EmpresaParaAcceso(int IdEmpresa, string Nombre);

    public sealed record OpcionesDeAcceso(int IdTenant, string Codigo, string Nombre, string Estado,
        IReadOnlyList<EmpresaParaAcceso> Empresas, IReadOnlyList<RolParaAcceso> Roles);

    /// <summary>Lo que se pide para dar acceso a una cuenta que ya existe.</summary>
    /// <param name="Cuenta">Correo, usuario o alias con el que esa cuenta entra.</param>
    /// <param name="IdPersona">Una persona ya registrada en este suscriptor; nulo si se escriben sus datos (D86).</param>
    public sealed record ConcesionDeAcceso(int IdTenant, string? Cuenta, int IdEmpresa, bool EsAdministrador, int? IdRol, int? IdPersona,
        PersonaDatosInput? Datos, bool ConfirmarQueEsOtraPersona, string? Motivo, string? CodigoDeConfirmacion);

    /// <param name="Aviso">Algo que conviene decirle al operador aunque el cambio se haya hecho.</param>
    /// <param name="Parecidas">Personas parecidas a la escrita: hay que confirmar que es otra.</param>
    public sealed record ResultadoDeAcceso(bool Ok, IReadOnlyList<string> Errores, string? Aviso = null,
        IReadOnlyList<PersonaParecida>? Parecidas = null)
    {
        public static ResultadoDeAcceso Exito(string? aviso = null) => new(true, Array.Empty<string>(), aviso);
        public static ResultadoDeAcceso Fallo(params string[] errores) => new(false, errores);
    }

    public interface IServicioDeAccesos
    {
        /// <summary>Quién tiene acceso al suscriptor y, si no puede entrar, por qué; nulo si el suscriptor no existe.</summary>
        Task<AccesosDeSuscriptor?> ListarAsync(int idTenant, CancellationToken ct = default);

        /// <summary>Suspende el acceso desde la consola: ningún cambio en «Usuarios» lo vuelve a encender (D85).</summary>
        Task<ResultadoDeAcceso> SuspenderAsync(CambioDeAcceso cambio, QuienOperaUsuarios quien, CancellationToken ct = default);

        /// <summary>Quita la suspensión que puso la consola. Si además le falta otra cosa para entrar, queda suspendida y se avisa.</summary>
        Task<ResultadoDeAcceso> ReactivarAsync(CambioDeAcceso cambio, QuienOperaUsuarios quien, CancellationToken ct = default);

        /// <summary>Las empresas y los roles que se pueden elegir; nulo si el suscriptor no existe.</summary>
        Task<OpcionesDeAcceso?> OpcionesAsync(int idTenant, CancellationToken ct = default);

        /// <summary>La cuenta que corresponde a ese correo o usuario y si puede recibir acceso; nulo si no hay ninguna.</summary>
        Task<CuentaParaAcceso?> BuscarCuentaAsync(int idTenant, string? identificador, CancellationToken ct = default);

        /// <summary>Personas ya registradas en el suscriptor, por nombre o documento.</summary>
        Task<IReadOnlyList<PersonaParaUsuario>> BuscarPersonasAsync(int idTenant, string? texto, QuienOperaUsuarios quien, CancellationToken ct = default);

        Task<ResultadoDeAcceso> ConcederAsync(ConcesionDeAcceso concesion, QuienOperaUsuarios quien, CancellationToken ct = default);
    }

    /// <summary>
    /// Los accesos de las personas, desde la consola del operador (F1.9d, ADR-032, D85 a D88). Las cuentas y las membresías son del plano de
    /// control; las personas, los accesos a empresas y los roles son del suscriptor, así que cada operación trabaja dentro de su tenant y
    /// devuelve la petición a su ámbito al terminar. Cada cambio deja su auditoría en la misma transacción.
    /// </summary>
    public sealed class ServicioDeAccesos : IServicioDeAccesos
    {
        private const string SoloOperador = "Solo el operador de la plataforma cambia los accesos desde la consola.";
        private const string Inexistente = "El suscriptor no existe.";
        private const string NoSeGuardo = "No se pudo guardar y no se cambió nada. Vuelve a cargar la página e intenta de nuevo.";

        private readonly ApplicationDbContext _db;
        private readonly IDerechosDeUso _derechos;
        private readonly IDirectorioDeCuentas _directorio;
        private readonly IUsuarioPersonaService _personas;
        private readonly IValidadorDeIdentidad _validador;
        private readonly IContextoAuditoria _quienAudita;
        private readonly ILogger<ServicioDeAccesos> _log;
        private readonly TenantContext? _tenant;
        private readonly TimeProvider _tiempo;

        public ServicioDeAccesos(ApplicationDbContext db, IDerechosDeUso derechos, IDirectorioDeCuentas directorio, IUsuarioPersonaService personas,
            IValidadorDeIdentidad validador, IContextoAuditoria quienAudita, ILogger<ServicioDeAccesos> log, TenantContext? tenant = null,
            TimeProvider? tiempo = null)
        {
            _db = db;
            _derechos = derechos;
            _directorio = directorio;
            _personas = personas;
            _validador = validador;
            _quienAudita = quienAudita;
            _log = log;
            _tenant = tenant;
            _tiempo = tiempo ?? TimeProvider.System;
        }

        private DateTime Ahora => _tiempo.GetUtcNow().UtcDateTime;

        private ConstructorDeEventosDeAdministracion Eventos => new(_quienAudita, null, _tiempo);

        // ── Lecturas ────────────────────────────────────────────────────────

        public async Task<AccesosDeSuscriptor?> ListarAsync(int idTenant, CancellationToken ct = default)
        {
            var tenant = await SuscriptorAsync(idTenant, ct);
            if (tenant == null) return null;

            return await EnElSuscriptorAsync(idTenant, async () =>
            {
                var membresias = await (from m in _db.Membresias.AsNoTracking()
                                        join c in _db.Cuentas.AsNoTracking() on m.IdCuenta equals c.IdCuenta
                                        where m.IdTenant == idTenant
                                        select new { Membresia = m, Cuenta = c }).ToListAsync(ct);
                var idsCuenta = membresias.Select(x => x.Cuenta.IdCuenta).ToList();
                var idsMembresia = membresias.Select(x => x.Membresia.IdMembresia).ToList();

                var usuarios = await UsuariosDelSuscriptorAsync(idTenant, idsCuenta, ct);
                var personas = await PersonasVigentesAsync(membresias.Select(x => x.Membresia.IdPersona), ct);
                var accesos = await _db.AccesosEmpresa.AsNoTracking().Where(a => idsMembresia.Contains(a.IdMembresia)).ToListAsync(ct);
                var empresas = await _db.Empresas.AsNoTracking().Where(e => e.IdTenant == idTenant)
                    .Select(e => new { e.IdEmpresa, Nombre = e.NombreComercial ?? e.RazonSocial, Activa = e.Activa && !e.Eliminado })
                    .ToListAsync(ct);
                var idsRol = accesos.Where(a => a.IdRol != null).Select(a => a.IdRol!.Value).Distinct().ToList();
                var roles = await _db.EmpresaRoles.AsNoTracking().Where(r => idsRol.Contains(r.IdRol))
                    .ToDictionaryAsync(r => r.IdRol, r => r.Nombre, ct);
                var administradores = await AdministradoresAsync(idTenant, ct);

                var filas = membresias.Select(x =>
                {
                    var (m, c) = (x.Membresia, x.Cuenta);
                    var suyas = accesos.Where(a => a.IdMembresia == m.IdMembresia)
                        .Select(a =>
                        {
                            var e = empresas.FirstOrDefault(e => e.IdEmpresa == a.IdEmpresa);
                            var rol = a.RolLegado == AuthHelper.EmpresaAdminRole ? "Administra la empresa"
                                : a.IdRol is { } idRol && roles.TryGetValue(idRol, out var nombre) ? nombre : "Sin rol";
                            return new EmpresaDeUnAcceso(a.IdEmpresa, e?.Nombre ?? "empresa " + a.IdEmpresa, rol, a.EsPrincipal, a.Activo, e?.Activa == true);
                        })
                        .OrderByDescending(e => e.Activo).ThenByDescending(e => e.Principal).ThenBy(e => e.Empresa).ToList();
                    var propios = usuarios.GetValueOrDefault(c.IdCuenta) ?? new List<UsuarioDelSuscriptor>();
                    var persona = m.IdPersona is { } idPersona ? personas.GetValueOrDefault(idPersona) : null;

                    return new AccesoDeSuscriptor(m.IdMembresia, c.IdCuenta, c.NombreUsuario ?? c.Correo, c.Correo, persona, c.EsOperador,
                        m.Estado, m.SuspendidaPlataformaEn, m.MotivoSuspensionPlataforma, suyas,
                        Impedimentos(tenant.Estado, c, m, persona != null, propios, suyas),
                        propios.OrderByDescending(u => u.Activo).ThenByDescending(u => u.Id == c.IdUserLegado).Select(u => (int?)u.Id).FirstOrDefault(),
                        administradores.Count == 1 && administradores.Contains(m.IdMembresia), c.FechaUltimoAcceso);
                })
                .OrderByDescending(a => a.PuedeEntrar).ThenBy(a => a.Persona ?? a.Cuenta, StringComparer.OrdinalIgnoreCase)
                .ToList();

                var uso = await _derechos.PuedeAgregarAsync(idTenant, CodigosDeDerecho.LimiteUsuarios, ct);
                return new AccesosDeSuscriptor(tenant.IdTenant, tenant.Codigo, tenant.Nombre, tenant.Tipo, tenant.Estado, filas, uso.EnUso, uso.Tope);
            });
        }

        private static IReadOnlyList<string> Impedimentos(string estadoDelSuscriptor, Cuenta c, Membresia m, bool conPersona,
            IReadOnlyList<UsuarioDelSuscriptor> usuarios, IReadOnlyList<EmpresaDeUnAcceso> empresas)
        {
            var motivos = new List<string>();
            if (estadoDelSuscriptor == EstadoTenant.Cancelado) motivos.Add("El suscriptor está cancelado.");
            if (c.Estado != EstadoCuenta.Activa) motivos.Add("La cuenta está inactiva.");
            if (m.SuspendidaPlataformaEn != null) motivos.Add("Está suspendida desde la consola.");
            if (usuarios.Count > 0 && usuarios.All(u => !u.Activo)) motivos.Add("Su usuario está inactivo.");
            else if (m.Estado != EstadoMembresia.Activa && usuarios.Count > 0 && !usuarios.Any(u => u.Activo && u.ConPersona))
                motivos.Add("Su usuario no tiene una persona vinculada.");
            if (!conPersona) motivos.Add("No tiene una persona registrada.");
            if (!empresas.Any(e => e.Activo && e.EmpresaActiva)) motivos.Add("No tiene acceso encendido a una empresa activa.");
            // Ninguna de las causas de arriba lo explica, pero la membresía no está activa.
            if (motivos.Count == 0 && m.Estado != EstadoMembresia.Activa)
                motivos.Add(m.Estado == EstadoMembresia.Invitada ? "Tiene una invitación sin aceptar." : "Su acceso está suspendido.");
            return motivos;
        }

        public async Task<OpcionesDeAcceso?> OpcionesAsync(int idTenant, CancellationToken ct = default)
        {
            var tenant = await SuscriptorAsync(idTenant, ct);
            if (tenant == null) return null;

            return await EnElSuscriptorAsync(idTenant, async () =>
            {
                var empresas = await _db.Empresas.AsNoTracking()
                    .Where(e => e.IdTenant == idTenant && !e.Eliminado && e.Activa)
                    .OrderBy(e => e.RazonSocial)
                    .Select(e => new EmpresaParaAcceso(e.IdEmpresa, e.NombreComercial ?? e.RazonSocial))
                    .ToListAsync(ct);
                var ids = empresas.Select(e => e.IdEmpresa).ToList();
                var roles = await _db.EmpresaRoles.AsNoTracking()
                    .Where(r => r.Activo && ids.Contains(r.IdEmpresa))
                    .OrderBy(r => r.Nombre)
                    .Select(r => new RolParaAcceso(r.IdRol, r.IdEmpresa, r.Nombre))
                    .ToListAsync(ct);
                return new OpcionesDeAcceso(tenant.IdTenant, tenant.Codigo, tenant.Nombre, tenant.Estado, empresas, roles);
            });
        }

        public async Task<CuentaParaAcceso?> BuscarCuentaAsync(int idTenant, string? identificador, CancellationToken ct = default)
        {
            var cuenta = await _directorio.BuscarParaEntrarAsync(identificador ?? string.Empty, ct);
            if (cuenta == null) return null;

            var impedimento = cuenta.Estado != EstadoCuenta.Activa ? "La cuenta está inactiva."
                : await _db.Membresias.AsNoTracking().AnyAsync(m => m.IdCuenta == cuenta.IdCuenta && m.IdTenant == idTenant, ct)
                    ? "Esa cuenta ya tiene un acceso en este suscriptor."
                    : null;
            return new CuentaParaAcceso(cuenta.NombreUsuario ?? cuenta.Correo, cuenta.Correo, cuenta.EsOperador, impedimento);
        }

        public async Task<IReadOnlyList<PersonaParaUsuario>> BuscarPersonasAsync(int idTenant, string? texto, QuienOperaUsuarios quien,
            CancellationToken ct = default)
        {
            if (!quien.EsAdministradorGeneral || await SuscriptorAsync(idTenant, ct) == null) return Array.Empty<PersonaParaUsuario>();
            return await EnElSuscriptorAsync(idTenant, () => _personas.BuscarPersonasAsync(quien, texto, ct));
        }

        // ── Suspender y quitar la suspensión ────────────────────────────────

        public async Task<ResultadoDeAcceso> SuspenderAsync(CambioDeAcceso cambio, QuienOperaUsuarios quien, CancellationToken ct = default)
            => await CambiarAsync(cambio, quien, async (tenant, membresia, cuenta, motivo) =>
            {
                if (membresia.SuspendidaPlataformaEn != null) return (null, "La consola ya la tiene suspendida.");
                if (membresia.Estado != EstadoMembresia.Activa) return (null, "Ese acceso no está activo: no hay nada que suspender.");

                var administradores = await AdministradoresAsync(tenant.IdTenant, ct);
                if (administradores.Count == 1 && administradores.Contains(membresia.IdMembresia))
                    return (null, "Es la única persona que administra este suscriptor. Da primero a otra un acceso que administre una empresa.");

                var ahora = Ahora;
                membresia.SuspendidaPlataformaEn = ahora;
                membresia.MotivoSuspensionPlataforma = motivo;
                CambiarEstado(membresia, EstadoMembresia.Suspendida, quien, ahora);
                _db.AddRange(Eventos.AccesoDesdeLaConsola(TiposDeEvento.AccesoSuspendido, membresia, tenant.Codigo, cuenta.NombreUsuario ?? cuenta.Correo, motivo));
                return (null, null);
            }, ct);

        public async Task<ResultadoDeAcceso> ReactivarAsync(CambioDeAcceso cambio, QuienOperaUsuarios quien, CancellationToken ct = default)
            => await CambiarAsync(cambio, quien, async (tenant, membresia, cuenta, motivo) =>
            {
                if (membresia.SuspendidaPlataformaEn == null) return (null, "La consola no la tiene suspendida.");

                var usuarios = (await UsuariosDelSuscriptorAsync(tenant.IdTenant, new[] { cuenta.IdCuenta }, ct))
                    .GetValueOrDefault(cuenta.IdCuenta) ?? new List<UsuarioDelSuscriptor>();
                var conPersona = (await PersonasVigentesAsync(new[] { membresia.IdPersona }, ct)).Count > 0;
                var conUsuario = usuarios.Any(u => u.Activo && u.ConPersona);

                // Con usuario en el suscriptor manda lo mismo que al sincronizarlo; sin usuario (lo dio la consola), basta la persona.
                var queda = conPersona && (usuarios.Count == 0 || conUsuario) ? EstadoMembresia.Activa : EstadoMembresia.Suspendida;

                // Solo ocupa un cupo nuevo la que no tiene un usuario activo detrás: esos ya se estaban contando.
                if (queda == EstadoMembresia.Activa && !cuenta.EsOperador && !usuarios.Any(u => u.Activo))
                {
                    var cupo = await _derechos.PuedeAgregarAsync(tenant.IdTenant, CodigosDeDerecho.LimiteUsuarios, ct);
                    if (!cupo.Permitido) return (null, SinCupo(cupo));
                }

                membresia.SuspendidaPlataformaEn = null;
                membresia.MotivoSuspensionPlataforma = null;
                CambiarEstado(membresia, queda, quien, Ahora);
                _db.AddRange(Eventos.AccesoDesdeLaConsola(TiposDeEvento.AccesoReactivado, membresia, tenant.Codigo, cuenta.NombreUsuario ?? cuenta.Correo, motivo));

                if (queda == EstadoMembresia.Activa) return (null, null);

                var falta = !conPersona ? "no tiene una persona registrada."
                    : !usuarios.Any(u => u.Activo) ? "su usuario está inactivo."
                    : "su usuario no tiene una persona vinculada.";
                return ("Se quitó la suspensión de la consola, pero todavía no puede entrar: " + falta, null);
            }, ct);

        /// <summary>Lo común de suspender y reactivar: confirmación, suscriptor, transacción, auditoría y aviso a la sesión de la persona.</summary>
        private async Task<ResultadoDeAcceso> CambiarAsync(CambioDeAcceso cambio, QuienOperaUsuarios quien,
            Func<Tenant, Membresia, Cuenta, string, Task<(string? Aviso, string? Error)>> aplicar, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(cambio);
            ArgumentNullException.ThrowIfNull(quien);
            if (!quien.EsAdministradorGeneral) return ResultadoDeAcceso.Fallo(SoloOperador);

            var tenant = await SuscriptorAsync(cambio.IdTenant, ct);
            if (tenant == null) return ResultadoDeAcceso.Fallo(Inexistente);
            if (tenant.Estado == EstadoTenant.Cancelado)
                return ResultadoDeAcceso.Fallo("El suscriptor está cancelado: sus accesos no se pueden usar ni cambiar.");

            var error = ReglasDeSuscriptor.RevisarConfirmacion(cambio.Motivo, cambio.CodigoDeConfirmacion, tenant.Codigo, out var motivo);
            if (error != null) return ResultadoDeAcceso.Fallo(error);

            return await EnElSuscriptorAsync(tenant.IdTenant, async () =>
            {
                _db.ChangeTracker.Clear();
                try
                {
                    // En serie: dos suspensiones a la vez no pueden dejar al suscriptor sin quien lo administre (D88).
                    await using var transaccion = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);

                    var membresia = await _db.Membresias.FirstOrDefaultAsync(m => m.IdMembresia == cambio.IdMembresia && m.IdTenant == tenant.IdTenant, ct);
                    var cuenta = membresia == null ? null
                        : await _db.Cuentas.AsNoTracking().FirstOrDefaultAsync(c => c.IdCuenta == membresia.IdCuenta, ct);
                    if (membresia == null || cuenta == null) return ResultadoDeAcceso.Fallo("Ese acceso no existe en este suscriptor.");

                    var (aviso, rechazo) = await aplicar(tenant, membresia, cuenta, motivo);
                    if (rechazo != null) return ResultadoDeAcceso.Fallo(rechazo);

                    await _db.SaveChangesAsync(ct);
                    await transaccion.CommitAsync(ct);
                    _validador.Invalidar(cuenta.IdCuenta);
                    return ResultadoDeAcceso.Exito(aviso);
                }
                catch (Exception ex) when (ex is DbUpdateException or DbException)
                {
                    _log.LogError(ex, "No se pudo cambiar la membresía {IdMembresia} del suscriptor {IdTenant}", cambio.IdMembresia, tenant.IdTenant);
                    _db.ChangeTracker.Clear();
                    return ResultadoDeAcceso.Fallo(NoSeGuardo);
                }
            });
        }

        // ── Dar acceso ──────────────────────────────────────────────────────

        public async Task<ResultadoDeAcceso> ConcederAsync(ConcesionDeAcceso concesion, QuienOperaUsuarios quien, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(concesion);
            ArgumentNullException.ThrowIfNull(quien);
            if (!quien.EsAdministradorGeneral) return ResultadoDeAcceso.Fallo(SoloOperador);

            var tenant = await SuscriptorAsync(concesion.IdTenant, ct);
            if (tenant == null) return ResultadoDeAcceso.Fallo(Inexistente);
            if (tenant.Estado != EstadoTenant.Activo) return ResultadoDeAcceso.Fallo("Solo se da acceso a un suscriptor activo.");

            var error = ReglasDeSuscriptor.RevisarConfirmacion(concesion.Motivo, concesion.CodigoDeConfirmacion, tenant.Codigo, out var motivo);
            if (error != null) return ResultadoDeAcceso.Fallo(error);

            var cuenta = await _directorio.BuscarParaEntrarAsync(concesion.Cuenta ?? string.Empty, ct);
            if (cuenta == null) return ResultadoDeAcceso.Fallo("No hay una cuenta con ese correo o usuario. Para una persona nueva usa una invitación.");
            if (cuenta.Estado != EstadoCuenta.Activa) return ResultadoDeAcceso.Fallo("La cuenta está inactiva.");
            var (idCuenta, esOperador, nombreDeCuenta) = (cuenta.IdCuenta, cuenta.EsOperador, cuenta.NombreUsuario ?? cuenta.Correo);

            return await EnElSuscriptorAsync(tenant.IdTenant, async () =>
            {
                _db.ChangeTracker.Clear();
                try
                {
                    await using var transaccion = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);

                    if (await _db.Membresias.AnyAsync(m => m.IdCuenta == idCuenta && m.IdTenant == tenant.IdTenant, ct))
                        return ResultadoDeAcceso.Fallo("Esa cuenta ya tiene un acceso en este suscriptor.");

                    var empresa = await _db.Empresas.AsNoTracking().FirstOrDefaultAsync(
                        e => e.IdEmpresa == concesion.IdEmpresa && e.IdTenant == tenant.IdTenant && !e.Eliminado && e.Activa, ct);
                    if (empresa == null) return ResultadoDeAcceso.Fallo("Elige una empresa activa de este suscriptor.");

                    int? idRol = null;
                    if (!concesion.EsAdministrador)
                    {
                        if (!await _db.EmpresaRoles.AsNoTracking().AnyAsync(
                                r => r.IdRol == concesion.IdRol && r.IdEmpresa == empresa.IdEmpresa && r.Activo, ct))
                            return ResultadoDeAcceso.Fallo("Elige un rol activo de esa empresa.");
                        idRol = concesion.IdRol;
                    }

                    if (!esOperador)
                    {
                        var cupo = await _derechos.PuedeAgregarAsync(tenant.IdTenant, CodigosDeDerecho.LimiteUsuarios, ct);
                        if (!cupo.Permitido) return ResultadoDeAcceso.Fallo(SinCupo(cupo));
                    }

                    var persona = await _personas.RegistrarPersonaParaAccesoAsync(quien, empresa.IdEmpresa, concesion.IdPersona, concesion.Datos,
                        concesion.ConfirmarQueEsOtraPersona, ct);
                    if (persona.Estado == EstadoUsuarioPersona.RequiereConfirmacion)
                        return new ResultadoDeAcceso(false, new[] { "Hay personas parecidas. Elige una de ellas o confirma que es otra." }, null, persona.Parecidas);
                    if (!persona.Ok || persona.IdPersona is not { } idPersona)
                        return new ResultadoDeAcceso(false, persona.Errores.Select(e => e.Mensaje).ToList());

                    if (await _db.Membresias.AnyAsync(m => m.IdTenant == tenant.IdTenant && m.IdPersona == idPersona, ct))
                        return ResultadoDeAcceso.Fallo("Esa persona ya tiene un acceso en este suscriptor con otra cuenta.");

                    var ahora = Ahora;
                    var autor = Cortar(quien.Usuario);
                    var membresia = new Membresia
                    {
                        IdCuenta = idCuenta, IdTenant = tenant.IdTenant, IdPersona = idPersona, Estado = EstadoMembresia.Activa,
                        FechaEstado = ahora, CreadoPor = autor, FechaCreacion = ahora,
                    };
                    _db.Membresias.Add(membresia);
                    await _db.SaveChangesAsync(ct);

                    var rolLegado = concesion.EsAdministrador ? AuthHelper.EmpresaAdminRole : AuthHelper.EmpresaUserRole;
                    _db.AccesosEmpresa.Add(new AccesoEmpresa
                    {
                        IdTenant = tenant.IdTenant, IdMembresia = membresia.IdMembresia, IdEmpresa = empresa.IdEmpresa, IdRol = idRol,
                        RolLegado = rolLegado, EsPrincipal = true, Activo = true, CreadoPor = autor, FechaCreacion = ahora,
                    });
                    _db.AddRange(Eventos.AccesoDesdeLaConsola(TiposDeEvento.AccesoConcedido, membresia, tenant.Codigo, nombreDeCuenta, motivo,
                        empresa.IdEmpresa, new Dictionary<string, object?> { ["rol"] = rolLegado, ["rolDeEmpresa"] = idRol, ["persona"] = idPersona }));
                    await _db.SaveChangesAsync(ct);

                    await transaccion.CommitAsync(ct);
                    _validador.Invalidar(idCuenta);
                    return ResultadoDeAcceso.Exito();
                }
                catch (Exception ex) when (ex is DbUpdateException or DbException)
                {
                    _log.LogError(ex, "No se pudo dar acceso a la cuenta {IdCuenta} en el suscriptor {IdTenant}", idCuenta, tenant.IdTenant);
                    _db.ChangeTracker.Clear();
                    return ResultadoDeAcceso.Fallo(NoSeGuardo);
                }
                finally
                {
                    // Si algo se rechazó, la transacción se deshace sola y no debe quedar nada pendiente de guardar.
                    _db.ChangeTracker.Clear();
                }
            });
        }

        // ── Piezas comunes ──────────────────────────────────────────────────

        private Task<Tenant?> SuscriptorAsync(int idTenant, CancellationToken ct)
            => _db.Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.IdTenant == idTenant, ct);

        /// <summary>
        /// Trabaja dentro del suscriptor (la política de la base solo entrega sus filas con él en el contexto) y devuelve la petición a su
        /// ámbito al terminar. La transacción que se abra dentro tiene que cerrarse dentro.
        /// </summary>
        private async Task<T> EnElSuscriptorAsync<T>(int idTenant, Func<Task<T>> accion)
        {
            var antes = _tenant == null ? default : (_tenant.IdTenant, _tenant.IdEmpresa, _tenant.EsPlataforma);
            _tenant?.Fijar(idTenant, null);
            try { return await accion(); }
            finally { _tenant?.Fijar(antes.IdTenant, antes.IdEmpresa, antes.EsPlataforma); }
        }

        private sealed record UsuarioDelSuscriptor(int Id, bool Activo, bool ConPersona);

        /// <summary>Por cuenta, sus usuarios (el principal y sus alias de usuario) que están en una empresa de este suscriptor.</summary>
        private async Task<Dictionary<int, List<UsuarioDelSuscriptor>>> UsuariosDelSuscriptorAsync(int idTenant, IReadOnlyCollection<int> idsCuenta,
            CancellationToken ct)
        {
            var principales = await _db.Cuentas.AsNoTracking()
                .Where(c => idsCuenta.Contains(c.IdCuenta) && c.IdUserLegado != null)
                .Select(c => new { c.IdCuenta, IdUser = c.IdUserLegado!.Value }).ToListAsync(ct);
            var alias = await _db.CuentaAlias.AsNoTracking()
                .Where(a => idsCuenta.Contains(a.IdCuenta) && a.Tipo == TipoAlias.Usuario && a.IdUserLegado != null)
                .Select(a => new { a.IdCuenta, IdUser = a.IdUserLegado!.Value }).ToListAsync(ct);
            var pares = principales.Concat(alias).Distinct().ToList();
            var idsUsuario = pares.Select(p => p.IdUser).Distinct().ToList();

            var usuarios = await (from u in _db.Users.AsNoTracking()
                                  join e in _db.Empresas.AsNoTracking() on u.EmpresaId equals e.IdEmpresa
                                  where idsUsuario.Contains(u.Id) && e.IdTenant == idTenant && !e.Eliminado
                                  select new UsuarioDelSuscriptor(u.Id, u.IsActive, u.PersonaId != null)).ToListAsync(ct);

            return pares
                .Select(p => (p.IdCuenta, Usuario: usuarios.FirstOrDefault(u => u.Id == p.IdUser)))
                .Where(p => p.Usuario != null)
                .GroupBy(p => p.IdCuenta)
                .ToDictionary(g => g.Key, g => g.Select(p => p.Usuario!).ToList());
        }

        /// <summary>Nombre corto de las personas vigentes (ni eliminadas ni fusionadas) de este suscriptor.</summary>
        private async Task<Dictionary<int, string>> PersonasVigentesAsync(IEnumerable<int?> ids, CancellationToken ct)
        {
            var pedidas = ids.Where(i => i != null).Select(i => i!.Value).Distinct().ToList();
            var filas = await _db.Personas.AsNoTracking()
                .Where(p => pedidas.Contains(p.IdPersona) && !p.Eliminado && p.IdPersonaPrincipal == null)
                .Select(p => new { p.IdPersona, p.PrimerNombre, p.PrimerApellido, p.Nombres, p.Apellidos })
                .ToListAsync(ct);
            return filas.ToDictionary(p => p.IdPersona, p => NombresPersona.Corto(p.PrimerNombre, p.PrimerApellido, p.Nombres, p.Apellidos));
        }

        /// <summary>
        /// Las membresías que hoy administran el suscriptor (D88): activas, de una cuenta activa que no es del operador, con una persona
        /// vigente y con acceso encendido de administrador a una empresa activa.
        /// </summary>
        private async Task<HashSet<int>> AdministradoresAsync(int idTenant, CancellationToken ct)
        {
            var candidatas = await (from a in _db.AccesosEmpresa.AsNoTracking()
                                    join e in _db.Empresas.AsNoTracking() on a.IdEmpresa equals e.IdEmpresa
                                    join m in _db.Membresias.AsNoTracking() on a.IdMembresia equals m.IdMembresia
                                    join c in _db.Cuentas.AsNoTracking() on m.IdCuenta equals c.IdCuenta
                                    where a.Activo && a.RolLegado == AuthHelper.EmpresaAdminRole && e.Activa && !e.Eliminado
                                          && m.IdTenant == idTenant && m.Estado == EstadoMembresia.Activa
                                          && c.Estado == EstadoCuenta.Activa && !c.EsOperador
                                    select new { m.IdMembresia, m.IdPersona }).ToListAsync(ct);
            var personas = await PersonasVigentesAsync(candidatas.Select(c => c.IdPersona), ct);
            return candidatas.Where(c => c.IdPersona is { } p && personas.ContainsKey(p)).Select(c => c.IdMembresia).ToHashSet();
        }

        private static void CambiarEstado(Membresia membresia, string estado, QuienOperaUsuarios quien, DateTime ahora)
        {
            if (membresia.Estado != estado) { membresia.Estado = estado; membresia.FechaEstado = ahora; }
            membresia.ModificadoPor = Cortar(quien.Usuario);
            membresia.FechaModificacion = ahora;
        }

        private static string SinCupo(ResultadoDeLimite cupo)
            => $"El plan permite hasta {cupo.Tope} usuarios activos y ya hay {cupo.EnUso}.";

        private static string Cortar(string texto) => texto.Length <= 100 ? texto : texto[..100];
    }
}
