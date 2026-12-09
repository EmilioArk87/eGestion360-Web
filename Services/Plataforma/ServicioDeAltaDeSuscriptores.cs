using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Models;
using eGestion360Web.Models.Flota;
using eGestion360Web.Models.Plataforma;
using eGestion360Web.Services.Auditoria;
using eGestion360Web.Services.Derechos;
using eGestion360Web.Services.Identidad;
using eGestion360Web.Services.Personas;
using eGestion360Web.Services.Tenancy;

namespace eGestion360Web.Services.Plataforma
{
    /// <summary>La persona que administrará el suscriptor nuevo. Entra por invitación: nadie escribe su contraseña (D79).</summary>
    public sealed record PrimerAdministrador(string? Correo, string? PrimerNombre, string? SegundoNombre, string? PrimerApellido,
        string? SegundoApellido, string? TipoDocumento, string? Documento, string? PaisEmisor, DateOnly? FechaNacimiento);

    /// <summary>Lo que el operador escribe para dar de alta un suscriptor: la cuenta, su plan, su primera empresa y quién la administra.</summary>
    public sealed record AltaDeSuscriptor(string? Codigo, string? Nombre, int IdPlanVersion, string? CodigoDeEmpresa, string? RazonSocial,
        string? NombreComercial, string? IdentificadorFiscal, string? PaisIso, string? MonedaIso, string? ZonaHoraria, PrimerAdministrador Administrador);

    /// <summary>Lo que se va a crear, para revisarlo antes de confirmar.</summary>
    public sealed record AltaPrevista(string Codigo, string Nombre, string Plan, string CodigoDeEmpresa, string RazonSocial, string Correo,
        IReadOnlyList<string> Modulos, IReadOnlyList<string> Roles, IReadOnlyList<string> Cargos, int CategoriasDeRepuesto, IReadOnlyList<string> Avisos);

    public sealed record RevisionDeAlta(IReadOnlyList<string> Errores, AltaPrevista? Prevista)
    {
        public bool Ok => Errores.Count == 0 && Prevista != null;
    }

    public sealed record ResultadoDeAlta(bool Ok, IReadOnlyList<string> Errores, int? IdTenant = null, string? Codigo = null, bool CorreoEnviado = false)
    {
        public static ResultadoDeAlta Fallo(params string[] errores) => new(false, errores);
    }

    public interface IServicioDeAltaDeSuscriptores
    {
        /// <summary>Comprueba los datos y dice qué se crearía. No escribe nada.</summary>
        Task<RevisionDeAlta> RevisarAsync(AltaDeSuscriptor alta, CancellationToken ct = default);

        /// <summary>
        /// Crea el suscriptor completo o nada. Pide escribir su código para confirmar, porque un suscriptor no se borra. Al terminar envía la
        /// invitación al primer administrador; si el correo no sale, el alta queda hecha y la invitación se reenvía.
        /// </summary>
        /// <param name="enlaceDe">Arma el enlace absoluto de aceptación a partir del token.</param>
        Task<ResultadoDeAlta> CrearAsync(AltaDeSuscriptor alta, string? codigoDeConfirmacion, QuienOperaUsuarios quien,
            Func<string, string> enlaceDe, CancellationToken ct = default);
    }

    /// <summary>
    /// El alta de un suscriptor (F1.9b, ADR-032, D78 y D79). Guarda en una sola transacción la cuenta, su plan, la primera empresa con los
    /// módulos del plan, los roles copiados de las plantillas de esos módulos, los catálogos de partida y el primer administrador (usuario sin
    /// activar, persona e invitación). Las tablas de la plataforma no tienen política de aislamiento, pero las del suscriptor sí: la
    /// conexión se abre sin tenant y recibe el nuevo, una sola vez, en cuanto existe la fila del suscriptor.
    /// </summary>
    public sealed partial class ServicioDeAltaDeSuscriptores : IServicioDeAltaDeSuscriptores
    {
        private const string MotivoDelAlta = "Alta del suscriptor";
        private const string NoSeGuardo = "No se pudo dar de alta el suscriptor y no se guardó nada. Revisa los datos e intenta de nuevo.";

        private readonly ApplicationDbContext _db;
        private readonly IServicioDeSuscriptores _suscriptores;
        private readonly IServicioDeInvitaciones _invitaciones;
        private readonly IPersonaValidacionService _personas;
        private readonly IContextoAuditoria _quienAudita;
        private readonly ILogger<ServicioDeAltaDeSuscriptores> _log;
        private readonly TenantContext? _tenant;
        private readonly ContextoDeSesionInterceptor? _sesion;
        private readonly IDerechosDeUso? _derechos;
        private readonly TimeProvider _tiempo;

        public ServicioDeAltaDeSuscriptores(ApplicationDbContext db, IServicioDeSuscriptores suscriptores, IServicioDeInvitaciones invitaciones,
            IPersonaValidacionService personas, IContextoAuditoria quienAudita, ILogger<ServicioDeAltaDeSuscriptores> log,
            TenantContext? tenant = null, ContextoDeSesionInterceptor? sesion = null, IDerechosDeUso? derechos = null, TimeProvider? tiempo = null)
        {
            _db = db;
            _suscriptores = suscriptores;
            _invitaciones = invitaciones;
            _personas = personas;
            _quienAudita = quienAudita;
            _log = log;
            _tenant = tenant;
            _sesion = sesion;
            _derechos = derechos;
            _tiempo = tiempo ?? TimeProvider.System;
        }

        private DateTime Ahora => _tiempo.GetUtcNow().UtcDateTime;

        [GeneratedRegex("^[A-Z0-9][A-Z0-9_-]{1,29}$")]
        private static partial Regex CodigoDeSuscriptor();

        [GeneratedRegex("^[A-Z0-9][A-Z0-9_-]{0,19}$")]
        private static partial Regex CodigoDeLaEmpresa();

        /// <summary>Lo que se necesita para crear, ya comprobado: el formulario limpio, la versión del plan y lo que sale de ella.</summary>
        private sealed record Preparacion(AltaDeSuscriptor Alta, VersionDePlan Plan, IReadOnlyList<Modulo> Modulos,
            IReadOnlyList<(RolPlantilla Plantilla, string Nombre, IReadOnlyList<(int IdPermiso, string Ambito)> Permisos)> Roles);

        // ── Revisar ─────────────────────────────────────────────────────────

        public async Task<RevisionDeAlta> RevisarAsync(AltaDeSuscriptor alta, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(alta);
            var (errores, preparacion) = await PrepararAsync(alta, ct);
            if (preparacion == null) return new RevisionDeAlta(errores, null);

            var limpia = preparacion.Alta;
            var conFlota = TieneFlota(preparacion.Modulos);
            var avisos = new List<string>();
            if (preparacion.Modulos.Count == 0) avisos.Add("El plan no trae módulos: la empresa nace sin módulos ni roles.");
            var sinCatalogo = preparacion.Plan.Derechos.Count(d => d.Tipo == TipoDerecho.Modulo) - preparacion.Modulos.Count;
            if (sinCatalogo > 0) avisos.Add($"El plan trae {sinCatalogo} módulo(s) que no está(n) activo(s) en el catálogo y no se activará(n).");

            return new RevisionDeAlta(errores, new AltaPrevista(limpia.Codigo!, limpia.Nombre!, preparacion.Plan.Etiqueta, limpia.CodigoDeEmpresa!,
                limpia.RazonSocial!, limpia.Administrador.Correo!, preparacion.Modulos.Select(m => m.Nombre).ToList(),
                preparacion.Roles.Select(r => r.Nombre).ToList(), CatalogosDePartida.Cargos(conFlota).Select(c => c.Nombre).ToList(),
                conFlota ? CatalogosDePartida.CategoriasDeRepuesto.Count : 0, avisos));
        }

        private static bool TieneFlota(IEnumerable<Modulo> modulos)
            => modulos.Any(m => string.Equals(m.Codigo, CatalogosDePartida.ModuloDeFlota, StringComparison.OrdinalIgnoreCase));

        private async Task<(List<string> Errores, Preparacion? Preparacion)> PrepararAsync(AltaDeSuscriptor alta, CancellationToken ct)
        {
            var errores = new List<string>();
            var a = Limpiar(alta);
            var persona = a.Administrador;

            if (a.Codigo == null) errores.Add("Escribe el código del suscriptor.");
            else if (!CodigoDeSuscriptor().IsMatch(a.Codigo))
                errores.Add("El código del suscriptor lleva de 2 a 30 letras sin tildes, números, guion o guion bajo, sin espacios.");
            else if (await _db.Tenants.AsNoTracking().AnyAsync(t => t.Codigo == a.Codigo, ct))
                errores.Add($"Ya hay un suscriptor con el código {a.Codigo}.");

            if (a.Nombre == null) errores.Add("Escribe el nombre del suscriptor.");
            else if (a.Nombre.Length > 200) errores.Add("El nombre del suscriptor admite hasta 200 caracteres.");

            var planes = await _suscriptores.PlanesDisponiblesAsync(ct);
            var plan = planes.FirstOrDefault(p => p.IdPlanVersion == a.IdPlanVersion);
            if (plan == null) errores.Add("Elige el plan.");
            else
            {
                if (plan.Derechos.Any(d => d.Codigo == CodigosDeDerecho.LimiteEmpresas && d.Tope is < 1))
                    errores.Add("Ese plan no permite ninguna empresa.");
                if (plan.Derechos.Any(d => d.Codigo == CodigosDeDerecho.LimiteUsuarios && d.Tope is < 1))
                    errores.Add("Ese plan no permite ningún usuario activo.");
            }

            if (a.CodigoDeEmpresa == null) errores.Add("Escribe el código de la empresa.");
            else if (!CodigoDeLaEmpresa().IsMatch(a.CodigoDeEmpresa))
                errores.Add("El código de la empresa lleva de 1 a 20 letras sin tildes, números, guion o guion bajo, sin espacios.");
            // El código de empresa es único en toda la plataforma, incluidas las eliminadas.
            else if (await _db.Empresas.AsNoTracking().IgnoreQueryFilters([ApplicationDbContext.FiltroBorrado])
                         .AnyAsync(e => e.Codigo == a.CodigoDeEmpresa, ct))
                errores.Add($"Ya hay una empresa con el código {a.CodigoDeEmpresa}.");

            if (a.RazonSocial == null) errores.Add("Escribe la razón social de la empresa.");
            else if (a.RazonSocial.Length > 200) errores.Add("La razón social admite hasta 200 caracteres.");
            if (a.NombreComercial?.Length > 150) errores.Add("El nombre comercial admite hasta 150 caracteres.");
            if (a.IdentificadorFiscal?.Length > 50) errores.Add("El identificador fiscal admite hasta 50 caracteres.");

            if (!await _db.Paises.AsNoTracking().AnyAsync(p => p.CodigoIso == a.PaisIso && p.Activo, ct)) errores.Add("Elige el país de la empresa.");
            if (!await _db.Monedas.AsNoTracking().AnyAsync(m => m.CodigoIso == a.MonedaIso && m.Activo, ct)) errores.Add("Elige la moneda de la empresa.");
            if (a.ZonaHoraria == null || a.ZonaHoraria.Length > 100 || !TimeZoneInfo.TryFindSystemTimeZoneById(a.ZonaHoraria, out _))
                errores.Add("La zona horaria no es válida (por ejemplo, America/Tegucigalpa).");

            var errorDeCorreo = await _invitaciones.RevisarCorreoAsync(persona.Correo, ct);
            if (errorDeCorreo != null) errores.Add(errorDeCorreo);
            if (persona.PrimerNombre == null) errores.Add("Escribe el primer nombre del administrador.");
            if (persona.PrimerApellido == null) errores.Add("Escribe el primer apellido del administrador.");
            if (persona.TipoDocumento == null) errores.Add("Elige el tipo de documento del administrador.");
            if (persona.Documento == null) errores.Add("Escribe el documento del administrador.");
            if (persona.FechaNacimiento == null) errores.Add("Escribe la fecha de nacimiento del administrador.");
            else if (persona is { PrimerNombre: not null, PrimerApellido: not null, TipoDocumento: not null, Documento: not null })
            {
                // Las mismas reglas con las que se registrará a la persona, para que un documento mal escrito salga al revisar. La empresa
                // todavía no existe: con un número que no es de ninguna, no hay con qué repetirse.
                var datos = DatosDeLaPersona(persona, int.MaxValue);
                errores.AddRange((await _personas.ValidarAsync(datos, ct)).Errores.Select(e => e.Mensaje));
            }

            if (errores.Count > 0 || plan == null) return (errores, null);

            // Módulos del plan que existen y están activos en el catálogo, y los roles de sus plantillas.
            var concedidos = plan.Derechos.Where(d => d.Tipo == TipoDerecho.Modulo).Select(d => d.Codigo).ToHashSet(StringComparer.Ordinal);
            var modulos = (await _db.Modulos.AsNoTracking().Where(m => m.Activo).OrderBy(m => m.Orden).ThenBy(m => m.Nombre).ToListAsync(ct))
                .Where(m => concedidos.Contains(CodigosDeDerecho.DeModulo(m.Codigo))).ToList();

            var codigos = modulos.Select(m => m.Codigo).ToList();
            var plantillas = await _db.RolesPlantilla.AsNoTracking().Where(r => r.Activo && codigos.Contains(r.Modulo))
                .OrderBy(r => r.Orden).ThenBy(r => r.IdRolPlantilla).ToListAsync(ct);
            var idsPlantilla = plantillas.Select(p => p.IdRolPlantilla).ToList();
            var permisos = await (from l in _db.RolesPlantillaPermisos.AsNoTracking()
                                  join p in _db.Permisos.AsNoTracking() on l.IdPermiso equals p.IdPermiso
                                  where idsPlantilla.Contains(l.IdRolPlantilla)
                                  select new { l.IdRolPlantilla, p.IdPermiso, p.Ambito }).ToListAsync(ct);

            var roles = modulos
                .SelectMany(m => plantillas.Where(p => string.Equals(p.Modulo, m.Codigo, StringComparison.OrdinalIgnoreCase))
                    .Select(p => (Plantilla: p, Nombre: NombreDeRol(m.Nombre, p.Nombre),
                        Permisos: (IReadOnlyList<(int, string)>)permisos.Where(x => x.IdRolPlantilla == p.IdRolPlantilla)
                            .OrderBy(x => x.IdPermiso).Select(x => (x.IdPermiso, x.Ambito)).ToList())))
                .ToList();

            return (errores, new Preparacion(a, plan, modulos, roles));
        }

        /// <summary>«Flota - Operador»: cada módulo trae sus tres plantillas con el mismo nombre. La base admite 50 caracteres.</summary>
        private static string NombreDeRol(string modulo, string plantilla)
        {
            var nombre = $"{modulo} - {plantilla}";
            return nombre.Length <= 50 ? nombre : nombre[..50].TrimEnd();
        }

        private static PersonaDatosInput DatosDeLaPersona(PrimerAdministrador p, int idEmpresa) => new()
        {
            IdEmpresa = idEmpresa, PrimerNombre = p.PrimerNombre, SegundoNombre = p.SegundoNombre, PrimerApellido = p.PrimerApellido,
            SegundoApellido = p.SegundoApellido, TipoDocumento = p.TipoDocumento, Documento = p.Documento, PaisEmisor = p.PaisEmisor,
            FechaNacimiento = p.FechaNacimiento, Email = p.Correo,
        };

        private static AltaDeSuscriptor Limpiar(AltaDeSuscriptor a)
        {
            static string? T(string? texto) => string.IsNullOrWhiteSpace(texto) ? null : texto.Trim();

            var codigo = T(a.Codigo)?.ToUpperInvariant();
            var nombre = T(a.Nombre);
            var p = a.Administrador;
            return new AltaDeSuscriptor(codigo, nombre, a.IdPlanVersion,
                T(a.CodigoDeEmpresa)?.ToUpperInvariant() ?? (codigo?.Length <= 20 ? codigo : null),
                T(a.RazonSocial) ?? nombre, T(a.NombreComercial), T(a.IdentificadorFiscal),
                T(a.PaisIso)?.ToUpperInvariant(), T(a.MonedaIso)?.ToUpperInvariant(), T(a.ZonaHoraria),
                new PrimerAdministrador(T(p.Correo)?.ToLowerInvariant(), T(p.PrimerNombre), T(p.SegundoNombre), T(p.PrimerApellido),
                    T(p.SegundoApellido), T(p.TipoDocumento), T(p.Documento), T(p.PaisEmisor)?.ToUpperInvariant(), p.FechaNacimiento));
        }

        // ── Crear ───────────────────────────────────────────────────────────

        public async Task<ResultadoDeAlta> CrearAsync(AltaDeSuscriptor alta, string? codigoDeConfirmacion, QuienOperaUsuarios quien,
            Func<string, string> enlaceDe, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(alta);
            ArgumentNullException.ThrowIfNull(quien);
            ArgumentNullException.ThrowIfNull(enlaceDe);
            if (!quien.EsAdministradorGeneral) return ResultadoDeAlta.Fallo("Solo el operador de la plataforma da de alta suscriptores.");

            var (errores, preparacion) = await PrepararAsync(alta, ct);
            if (preparacion == null) return new ResultadoDeAlta(false, errores);

            var codigo = preparacion.Alta.Codigo!;
            if (!string.Equals((codigoDeConfirmacion ?? string.Empty).Trim(), codigo, StringComparison.OrdinalIgnoreCase))
                return ResultadoDeAlta.Fallo($"Para confirmar, escribe el código del suscriptor: {codigo}.");

            // La petición vuelve a su ámbito al terminar, salga como salga.
            var antes = _tenant == null ? default : (_tenant.IdTenant, _tenant.IdEmpresa, _tenant.EsPlataforma);
            Guardado guardado;
            try
            {
                guardado = await GuardarAsync(preparacion, quien, ct);
            }
            finally
            {
                _tenant?.Fijar(antes.IdTenant, antes.IdEmpresa, antes.EsPlataforma);
            }

            if (guardado.Invitacion == null) return new ResultadoDeAlta(false, guardado.Errores);

            _derechos?.Invalidar(guardado.IdTenant);
            var enviado = await _invitaciones.EnviarPreparadaAsync(guardado.Invitacion, quien.Usuario, enlaceDe, ct);
            return new ResultadoDeAlta(true, Array.Empty<string>(), guardado.IdTenant, codigo, enviado);
        }

        private sealed record Guardado(int IdTenant, InvitacionPreparada? Invitacion, IReadOnlyList<string> Errores);

        private async Task<Guardado> GuardarAsync(Preparacion preparacion, QuienOperaUsuarios quien, CancellationToken ct)
        {
            var a = preparacion.Alta;
            var ahora = Ahora;
            var usuario = quien.Usuario.Length <= 100 ? quien.Usuario : quien.Usuario[..100];

            _db.ChangeTracker.Clear();
            _tenant?.PrepararAltaDeTenant();
            await using var transaccion = await _db.Database.BeginTransactionAsync(ct);
            try
            {
                var tenant = new Tenant
                {
                    UidPublico = Guid.NewGuid(), Codigo = a.Codigo!, Nombre = a.Nombre!, Tipo = TipoTenant.Cliente, Estado = EstadoTenant.Activo,
                    ModoSuspension = ModoDeSuspension.Lectura, FechaEstado = ahora, MotivoEstado = MotivoDelAlta, CreadoPor = usuario,
                    FechaCreacion = ahora,
                };
                _db.Tenants.Add(tenant);
                await _db.SaveChangesAsync(ct);

                // A partir de aquí la conexión trabaja para el suscriptor nuevo.
                var idTenant = tenant.IdTenant;
                if (_sesion != null) await _sesion.FijarTenantNuevoAsync(_db, idTenant, ct);
                else _tenant?.Fijar(idTenant, null);

                _db.TenantPlanes.Add(new TenantPlan
                {
                    IdTenant = idTenant, IdPlanVersion = preparacion.Plan.IdPlanVersion, VigenteDesde = ahora, Motivo = MotivoDelAlta,
                    CreadoPor = usuario, FechaCreacion = ahora,
                });
                await _db.SaveChangesAsync(ct);

                var empresa = new Empresa
                {
                    IdTenant = idTenant, Codigo = a.CodigoDeEmpresa!, RazonSocial = a.RazonSocial!, NombreComercial = a.NombreComercial,
                    IdentificadorFiscal = a.IdentificadorFiscal, PaisIso = a.PaisIso!, MonedaIso = a.MonedaIso!, ZonaHoraria = a.ZonaHoraria!,
                    Activa = true, FechaActivacion = ahora, CreadoPor = usuario, FechaCreacion = ahora,
                };
                _db.Empresas.Add(empresa);
                await _db.SaveChangesAsync(ct);
                _tenant?.Fijar(idTenant, empresa.IdEmpresa);

                await SembrarAsync(preparacion, idTenant, empresa.IdEmpresa, usuario, ahora, ct);

                var persona = a.Administrador;
                var invitacion = await _invitaciones.PrepararPrimerAdministradorAsync(quien, persona.Correo!, empresa.IdEmpresa,
                    DatosDeLaPersona(persona, empresa.IdEmpresa), ct);
                if (invitacion.Preparada == null)
                {
                    await RevertirAsync(transaccion);
                    return new Guardado(0, null, invitacion.Errores);
                }

                // El rastro del alta va en la misma transacción: si no se puede dejar, no hay suscriptor (D73).
                _db.AddRange(new ConstructorDeEventosDeAdministracion(_quienAudita, null, _tiempo).SuscriptorCreado(tenant, empresa,
                    preparacion.Plan.Etiqueta, preparacion.Modulos.Select(m => m.Codigo).ToList(), preparacion.Roles.Count));
                await _db.SaveChangesAsync(ct);

                await transaccion.CommitAsync(ct);
                return new Guardado(idTenant, invitacion.Preparada, Array.Empty<string>());
            }
            catch (DbUpdateException ex)
            {
                // Otro alta entró a la vez con el mismo código, o la base rechazó una fila: no queda nada.
                _log.LogError(ex, "No se pudo dar de alta el suscriptor {Codigo}", a.Codigo);
                await RevertirAsync(transaccion);
                return new Guardado(0, null, new[] { NoSeGuardo });
            }
            catch
            {
                await RevertirAsync(transaccion);
                throw;
            }
        }

        private async Task SembrarAsync(Preparacion preparacion, int idTenant, int idEmpresa, string usuario, DateTime ahora, CancellationToken ct)
        {
            foreach (var modulo in preparacion.Modulos)
                _db.EmpresaModulos.Add(new EmpresaModulo
                {
                    IdTenant = idTenant, IdEmpresa = idEmpresa, IdModulo = modulo.IdModulo, Activo = true, FechaActivacion = ahora,
                });

            var roles = preparacion.Roles.Select(r => (r.Permisos, Rol: new EmpresaRol
            {
                IdTenant = idTenant, IdEmpresa = idEmpresa, Nombre = r.Nombre, Descripcion = r.Plantilla.Descripcion, Activo = true,
            })).ToList();
            _db.EmpresaRoles.AddRange(roles.Select(r => r.Rol));
            await _db.SaveChangesAsync(ct);

            // Los permisos van después: el rol ya tiene su número y la auditoría lo nombra.
            foreach (var (permisos, rol) in roles)
                foreach (var (idPermiso, ambito) in permisos)
                    _db.RolPermisos.Add(new RolPermiso
                    {
                        IdTenant = idTenant, IdRol = rol.IdRol, IdPermiso = idPermiso, AmbitoPermiso = ambito, CreadoPor = usuario, FechaCreacion = ahora,
                    });

            var conFlota = TieneFlota(preparacion.Modulos);
            _db.Cargos.AddRange(CatalogosDePartida.Cargos(conFlota).Select(c => new Cargo
            {
                IdTenant = idTenant, IdEmpresa = idEmpresa, Codigo = c.Codigo, Nombre = c.Nombre, Activo = true, CreadoPor = usuario,
                FechaCreacion = ahora,
            }));
            if (conFlota)
                _db.CategoriasRepuesto.AddRange(CatalogosDePartida.CategoriasDeRepuesto.Select(c => new CategoriaRepuesto
                {
                    IdTenant = idTenant, IdEmpresa = idEmpresa, Nombre = c.Nombre, Descripcion = c.Descripcion, EsLlanta = c.EsLlanta,
                    Activo = true, CreadoPor = usuario, FechaCreacion = ahora,
                }));
            await _db.SaveChangesAsync(ct);
        }

        private async Task RevertirAsync(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaccion)
        {
            try { await transaccion.RollbackAsync(CancellationToken.None); }
            catch (InvalidOperationException ex) { _log.LogWarning(ex, "La transacción del alta ya estaba cerrada"); }
            _db.ChangeTracker.Clear();
        }
    }
}
