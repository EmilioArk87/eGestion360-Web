using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using eGestion360Web.Data;
using eGestion360Web.Models.Plataforma;
using eGestion360Web.Services.Auditoria;
using eGestion360Web.Services.Identidad;
using eGestion360Web.Services.Personas;
using eGestion360Web.Services.Plataforma;
using eGestion360Web.Services.Tenancy;
using eGestion360Web.Tests.Infra;

namespace eGestion360Web.Tests.Services.Plataforma
{
    /// <summary>
    /// F1.9b (ADR-032, D78 y D79): el alta de un suscriptor con los servicios reales de personas, cuentas e invitaciones y el interceptor
    /// de auditoría, sobre SQLite: qué se crea, que un fallo a mitad no deja nada y qué se rechaza antes de escribir. La política de
    /// aislamiento de la base la prueba <c>AltaDeSuscriptorConRlsSqlServerTests</c>.
    /// </summary>
    public class ServicioDeAltaDeSuscriptoresTests : IDisposable
    {
        private static readonly QuienOperaUsuarios Operador = new(true, null, "operador.pruebas");

        private readonly BaseDeDatosDePrueba _bd = new();
        private readonly RelojFijo _reloj = RelojFijo.PorDefecto();
        private readonly CorreoEspia _correo = new();
        private readonly ContextoAuditoriaFijo _quien = new()
        {
            Usuario = "operador.pruebas", IdCuenta = 1, IdCorrelacion = "corr-alta", EsOperador = true, Ip = "198.51.100.7",
        };
        private readonly TenantContext _tenant = new(new HttpContextAccessor());
        private readonly AltaDePrueba.Planes _planes;
        private string? _token;

        public ServicioDeAltaDeSuscriptoresTests()
        {
            using var db = _bd.Crear();
            _planes = AltaDePrueba.Sembrar(db);
            _tenant.FijarPlataforma();   // la consola trabaja en ámbito de plataforma
        }

        public void Dispose() => _bd.Dispose();

        private ApplicationDbContext Auditado()
            => _bd.Crear(new AuditoriaCambiosInterceptor(_quien, new ConstructorDeEventosDeAdministracion(_quien, _bd.Resolvedor, _reloj)));

        private ServicioDeAltaDeSuscriptores Servicio(ApplicationDbContext db, IServicioDeInvitaciones? invitaciones = null)
            => new(db, new ServicioDeSuscriptores(db, _tenant, null, _reloj),
                invitaciones ?? InvitacionesDePrueba.Servicio(db, _reloj, _correo, null, contextoFijable: _tenant),
                new PersonaValidacionService(db, Options.Create(new PersonaValidacionOptions()), _reloj),
                _quien, NullLogger<ServicioDeAltaDeSuscriptores>.Instance, _tenant, null, null, _reloj);

        private string Enlace(string token)
        {
            _token = token;
            return "https://sitio.prueba/AceptarInvitacion?token=" + token;
        }

        private async Task<ResultadoDeAlta> Crear(AltaDeSuscriptor? alta = null, string? confirmacion = "ACME", QuienOperaUsuarios? quien = null)
        {
            await using var db = Auditado();
            return await Servicio(db).CrearAsync(alta ?? Datos(), confirmacion, quien ?? Operador, Enlace);
        }

        private AltaDeSuscriptor Datos(int? plan = null, string codigo = "acme", string correo = AltaDePrueba.CorreoDelAdministrador,
            string documento = AltaDePrueba.DniDelAdministrador, string? codigoDeEmpresa = null)
            => AltaDePrueba.Datos(plan ?? _planes.Flota, codigo, correo, documento, codigoDeEmpresa);

        private async Task<RevisionDeAlta> Revisar(AltaDeSuscriptor alta)
        {
            await using var db = _bd.Crear();
            return await Servicio(db).RevisarAsync(alta);
        }

        /// <summary>Cuántas filas hay de cada cosa que un alta crea.</summary>
        private async Task<int[]> Conteos()
        {
            await using var db = _bd.Crear();
            return new[]
            {
                await db.Tenants.CountAsync(), await db.TenantPlanes.CountAsync(), await db.Empresas.CountAsync(), await db.EmpresaModulos.CountAsync(),
                await db.EmpresaRoles.CountAsync(), await db.RolPermisos.CountAsync(), await db.Cargos.CountAsync(), await db.CategoriasRepuesto.CountAsync(),
                await db.Users.CountAsync(), await db.Personas.CountAsync(), await db.Cuentas.CountAsync(), await db.Membresias.CountAsync(),
                await db.AccesosEmpresa.CountAsync(), await db.Invitaciones.CountAsync(), await db.AuditoriaSeguridad.CountAsync(),
                await db.AuditoriaPlataforma.CountAsync(), await db.BitacoraCambios.CountAsync(),
            };
        }

        private static string Errores(ResultadoDeAlta r) => string.Join(" | ", r.Errores);

        // ── El alta completa ─────────────────────────────────────────────────

        [Fact]
        public async Task El_alta_crea_el_suscriptor_con_su_plan_su_empresa_y_todo_con_su_tenant()
        {
            var r = await Crear();

            Assert.True(r.Ok, Errores(r));
            Assert.Equal("ACME", r.Codigo);
            await using var db = _bd.Crear();
            var tenant = db.Tenants.Single(t => t.Codigo == "ACME");
            Assert.Equal(r.IdTenant, tenant.IdTenant);
            Assert.Equal((TipoTenant.Cliente, EstadoTenant.Activo, "operador.pruebas"), (tenant.Tipo, tenant.Estado, tenant.CreadoPor));

            var plan = db.TenantPlanes.Single(p => p.IdTenant == tenant.IdTenant);
            Assert.Equal(_planes.Flota, plan.IdPlanVersion);
            Assert.Null(plan.VigenteHasta);

            var empresa = db.Empresas.Single(e => e.IdTenant == tenant.IdTenant);
            Assert.Equal(("ACME", "Transportes Acme S. de R.L.", "HN", "HNL", "America/Tegucigalpa"),
                (empresa.Codigo, empresa.RazonSocial, empresa.PaisIso, empresa.MonedaIso, empresa.ZonaHoraria));
            Assert.True(empresa.Activa);

            var modulo = db.EmpresaModulos.Include(m => m.Modulo).Single(m => m.IdEmpresa == empresa.IdEmpresa);
            Assert.Equal((tenant.IdTenant, "flota", true), (modulo.IdTenant, modulo.Modulo.Codigo, modulo.Activo));

            var roles = db.EmpresaRoles.Where(x => x.IdEmpresa == empresa.IdEmpresa).OrderBy(x => x.Nombre).ToList();
            Assert.Equal(new[] { "Control de Flota - Administrador", "Control de Flota - Consulta" }, roles.Select(x => x.Nombre));
            Assert.All(roles, x => Assert.Equal((tenant.IdTenant, true, false), (x.IdTenant, x.Activo, x.EsAdmin)));
            var permisos = db.RolPermisos.Where(x => x.IdTenant == tenant.IdTenant).ToList();
            Assert.Equal(2, permisos.Count(x => x.IdRol == roles[0].IdRol));
            Assert.Single(permisos, x => x.IdRol == roles[1].IdRol);
            Assert.All(permisos, x => Assert.Equal("modulo", x.AmbitoPermiso));

            var cargos = db.Cargos.Where(c => c.IdEmpresa == empresa.IdEmpresa).Select(c => c.Codigo).OrderBy(c => c).ToList();
            Assert.Equal(new[] { "COBRADOR", "CONDUCTOR", "MECANICO", "OTRO", "SUPERVISOR" }, cargos);
            var categorias = db.CategoriasRepuesto.Where(c => c.IdEmpresa == empresa.IdEmpresa).ToList();
            Assert.Equal(17, categorias.Count);
            Assert.Single(categorias, c => c.EsLlanta);
            Assert.All(categorias, c => Assert.Equal(tenant.IdTenant, c.IdTenant));
        }

        [Fact]
        public async Task El_primer_administrador_queda_sin_activar_con_su_persona_su_acceso_y_su_invitacion()
        {
            var r = await Crear();

            Assert.True(r.Ok, Errores(r));
            Assert.True(r.CorreoEnviado);
            await using var db = _bd.Crear();
            var empresa = db.Empresas.Single(e => e.IdTenant == r.IdTenant);
            var usuario = db.Users.Single(u => u.EmpresaId == empresa.IdEmpresa);
            Assert.Equal((AltaDePrueba.CorreoDelAdministrador, "ana.martinez", "empresa_admin", false),
                (usuario.Email, usuario.Username, usuario.Role, usuario.IsActive));
            Assert.Null(usuario.EmpresaRolId);

            var persona = db.Personas.Single(p => p.IdPersona == usuario.PersonaId);
            Assert.Equal(r.IdTenant, persona.IdTenant);
            Assert.Equal(("Ana", "Martínez"), (persona.PrimerNombre, persona.PrimerApellido));

            var cuenta = db.Cuentas.Single(c => c.IdUserLegado == usuario.Id);
            Assert.Equal(EstadoCuenta.Inactiva, cuenta.Estado);
            Assert.False(cuenta.EsOperador);
            var membresia = db.Membresias.Single(m => m.IdCuenta == cuenta.IdCuenta);
            Assert.Equal((r.IdTenant!.Value, EstadoMembresia.Suspendida), (membresia.IdTenant, membresia.Estado));
            var acceso = db.AccesosEmpresa.Single(a => a.IdMembresia == membresia.IdMembresia);
            Assert.Equal((empresa.IdEmpresa, "empresa_admin", false), (acceso.IdEmpresa, acceso.RolLegado, acceso.Activo));

            var invitacion = db.Invitaciones.Single();
            Assert.Equal((r.IdTenant!.Value, empresa.IdEmpresa, cuenta.IdCuenta), (invitacion.IdTenant, invitacion.IdEmpresa!.Value, invitacion.IdCuenta!.Value));
            Assert.Equal(ServicioDeInvitaciones.Huella(_token!), invitacion.TokenHash);
            var (para, _, html) = Assert.Single(_correo.Enviados);
            Assert.Equal(AltaDePrueba.CorreoDelAdministrador, para);
            Assert.Contains(_token!, html);
        }

        [Fact]
        public async Task La_invitacion_del_alta_se_acepta_y_el_administrador_queda_activo()
        {
            var r = await Crear();
            Assert.True(r.Ok, Errores(r));

            await using (var db = Auditado())
            {
                var aceptada = await InvitacionesDePrueba.Servicio(db, _reloj, _correo, null, contextoFijable: _tenant)
                    .AceptarAsync(_token, "Clave-Muy-Segura-2026!");
                Assert.True(aceptada.Ok, string.Join(" | ", aceptada.Errores));
            }

            await using var despues = _bd.Crear();
            var empresa = despues.Empresas.Single(e => e.IdTenant == r.IdTenant);
            Assert.True(despues.Users.Single(u => u.EmpresaId == empresa.IdEmpresa).IsActive);
            Assert.True(despues.AccesosEmpresa.Single(a => a.IdEmpresa == empresa.IdEmpresa).Activo);
            Assert.Equal(EstadoMembresia.Activa, despues.Membresias.Single(m => m.IdTenant == r.IdTenant).Estado);
        }

        [Fact]
        public async Task Sin_Flota_en_el_plan_no_hay_cargos_de_transporte_ni_categorias_de_repuesto()
        {
            var r = await Crear(Datos(_planes.Psicologia));

            Assert.True(r.Ok, Errores(r));
            await using var db = _bd.Crear();
            var empresa = db.Empresas.Single(e => e.IdTenant == r.IdTenant);
            Assert.Equal(new[] { "OTRO", "SUPERVISOR" }, db.Cargos.Where(c => c.IdEmpresa == empresa.IdEmpresa).Select(c => c.Codigo).OrderBy(c => c).ToArray());
            Assert.Empty(db.CategoriasRepuesto.Where(c => c.IdEmpresa == empresa.IdEmpresa));
            Assert.Equal("psicologia", db.EmpresaModulos.Include(m => m.Modulo).Single(m => m.IdEmpresa == empresa.IdEmpresa).Modulo.Codigo);
            Assert.All(db.EmpresaRoles.Where(x => x.IdEmpresa == empresa.IdEmpresa), x => Assert.StartsWith("Psicología - ", x.Nombre));
        }

        [Fact]
        public async Task El_alta_queda_en_las_dos_auditorias_sin_correos_ni_documentos()
        {
            var r = await Crear();

            Assert.True(r.Ok, Errores(r));
            await using var db = _bd.Crear();
            var delTenant = db.AuditoriaSeguridad.Where(a => a.IdTenant == r.IdTenant).ToList();
            var deLaPlataforma = db.AuditoriaPlataforma.Where(a => a.IdTenant == r.IdTenant).ToList();

            foreach (var tipo in new[] { TiposDeEvento.TenantCreado, TiposDeEvento.TenantPlanCambiado, TiposDeEvento.EmpresaCreada, TiposDeEvento.UsuarioCreado })
            {
                Assert.Contains(delTenant, a => a.Tipo == tipo);
                Assert.Contains(deLaPlataforma, a => a.Tipo == tipo);
            }
            Assert.Contains(delTenant, a => a.Tipo == TiposDeEvento.RolCreado);
            Assert.Contains(delTenant, a => a.Tipo == TiposDeEvento.RolPermisos);

            var alta = Assert.Single(deLaPlataforma, a => a.Tipo == TiposDeEvento.TenantCreado);
            Assert.True(alta.EsOperador);
            Assert.Contains("\"suscriptor\":\"ACME\"", alta.Detalle);
            Assert.Contains("\"plan\":\"flota v1\"", alta.Detalle);
            Assert.Contains("\"rolesCreados\":2", alta.Detalle);

            // Ningún evento de la auditoría (ni la invitación) lleva el correo completo ni el documento.
            var detalles = db.AuditoriaSeguridad.Select(a => a.Detalle).ToList().Concat(db.AuditoriaPlataforma.Select(a => a.Detalle).ToList());
            Assert.All(detalles, d =>
            {
                Assert.DoesNotContain(AltaDePrueba.CorreoDelAdministrador, d ?? string.Empty);
                Assert.DoesNotContain(AltaDePrueba.DniDelAdministrador, d ?? string.Empty);
            });
        }

        [Fact]
        public async Task El_alta_no_toca_los_suscriptores_que_ya_existen()
        {
            await using var antes = _bd.Crear();
            var empresas = antes.Empresas.AsNoTracking().OrderBy(e => e.IdEmpresa).Select(e => new { e.IdEmpresa, e.IdTenant }).ToList();
            var cargos = antes.Cargos.Count(c => c.IdTenant == DatosBase.TenantA || c.IdTenant == DatosBase.TenantB);

            var r = await Crear();

            Assert.True(r.Ok, Errores(r));
            await using var despues = _bd.Crear();
            Assert.Equal(empresas, despues.Empresas.AsNoTracking().Where(e => e.IdTenant != r.IdTenant).OrderBy(e => e.IdEmpresa)
                .Select(e => new { e.IdEmpresa, e.IdTenant }).ToList());
            Assert.Equal(cargos, despues.Cargos.Count(c => c.IdTenant == DatosBase.TenantA || c.IdTenant == DatosBase.TenantB));
        }

        [Fact]
        public async Task Si_el_correo_no_sale_el_suscriptor_queda_creado_y_la_invitacion_pendiente()
        {
            _correo.Responde = false;

            var r = await Crear();

            Assert.True(r.Ok, Errores(r));
            Assert.False(r.CorreoEnviado);
            await using var db = _bd.Crear();
            Assert.Null(db.Invitaciones.Single().UsadaEn);
        }

        // ── O todo o nada ────────────────────────────────────────────────────

        /// <summary>Da de alta con un último paso que falla después de haber escrito: todo lo anterior ya está en la transacción.</summary>
        private async Task<(ResultadoDeAlta? Resultado, Exception? Error, bool LlegoAEscribir)> CrearConFalloAlFinal(bool lanza)
        {
            await using var db = Auditado();
            var invitaciones = new InvitacionesQueFallan(InvitacionesDePrueba.Servicio(db, _reloj, _correo, null, contextoFijable: _tenant))
            {
                Lanza = lanza,
            };
            ResultadoDeAlta? resultado = null;
            var error = await Record.ExceptionAsync(async () =>
                resultado = await Servicio(db, invitaciones).CrearAsync(Datos(), "ACME", Operador, Enlace));
            return (resultado, error, invitaciones.LlegoAEscribir);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Un_fallo_en_el_ultimo_paso_del_alta_no_deja_nada(bool lanza)
        {
            var antes = await Conteos();

            var (resultado, error, llegoAEscribir) = await CrearConFalloAlFinal(lanza);

            Assert.True(llegoAEscribir);
            if (lanza) Assert.Equal(InvitacionesQueFallan.Mensaje, Assert.IsType<InvalidOperationException>(error).Message);
            else
            {
                Assert.False(resultado!.Ok);
                Assert.Equal(new[] { InvitacionesQueFallan.Mensaje }, resultado.Errores);
            }
            Assert.Equal(antes, await Conteos());
            Assert.Empty(_correo.Enviados);
            Assert.True(_tenant.EsPlataforma);   // la petición vuelve a su ámbito
            Assert.Null(_tenant.IdTenant);
            Assert.False(_tenant.AltaEnCurso);
        }

        [Fact]
        public async Task Al_terminar_bien_la_peticion_vuelve_a_su_ambito()
        {
            Assert.True((await Crear()).Ok);

            Assert.True(_tenant.EsPlataforma);
            Assert.Null(_tenant.IdTenant);
            Assert.False(_tenant.AltaEnCurso);
        }

        [Theory]
        [InlineData("123", "13 dígitos")]
        [InlineData("9901199012345", "DNI")]
        public async Task Un_documento_mal_escrito_se_detecta_al_revisar(string documento, string parte)
        {
            var r = await Revisar(Datos(documento: documento));

            Assert.False(r.Ok);
            Assert.Null(r.Prevista);
            Assert.Contains(r.Errores, e => e.Contains(parte));
        }

        // ── Lo que se rechaza antes de escribir ──────────────────────────────

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("OTRO")]
        public async Task Sin_escribir_el_codigo_para_confirmar_no_se_crea_nada(string? confirmacion)
        {
            var antes = await Conteos();

            var r = await Crear(confirmacion: confirmacion);

            Assert.False(r.Ok);
            Assert.Contains("ACME", Errores(r));
            Assert.Equal(antes, await Conteos());
        }

        [Fact]
        public async Task Solo_el_operador_da_de_alta()
        {
            var antes = await Conteos();

            var r = await Crear(quien: new QuienOperaUsuarios(false, DatosBase.EmpresaA, "jefe.a"));

            Assert.False(r.Ok);
            Assert.Equal(antes, await Conteos());
        }

        [Fact]
        public async Task Los_codigos_y_el_correo_ya_usados_se_rechazan()
        {
            Assert.True((await Crear()).Ok);
            var antes = await Conteos();

            var repetido = await Crear();
            var errores = Errores(repetido);

            Assert.False(repetido.Ok);
            Assert.Contains("Ya hay un suscriptor con el código ACME", errores);
            Assert.Contains("Ya hay una empresa con el código ACME", errores);
            Assert.Contains("correo", errores, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(antes, await Conteos());

            // Una empresa que ya existe en otro suscriptor también cuenta.
            var otraEmpresa = await Revisar(Datos(codigo: "nuevo", correo: "otra@cliente.hn", codigoDeEmpresa: "e4"));
            Assert.Contains(otraEmpresa.Errores, e => e.Contains("E4"));
        }

        [Theory]
        [InlineData("a")]
        [InlineData("con espacio")]
        [InlineData("-guion")]
        [InlineData("niño")]
        [InlineData("a234567890123456789012345678901")]
        public async Task El_codigo_del_suscriptor_solo_admite_letras_numeros_y_guiones(string codigo)
        {
            var r = await Revisar(Datos(codigo: codigo, codigoDeEmpresa: "BIEN"));

            Assert.False(r.Ok);
            Assert.Contains(r.Errores, e => e.Contains("código del suscriptor"));
        }

        [Fact]
        public async Task Un_formulario_vacio_dice_todo_lo_que_falta()
        {
            var vacio = new AltaDeSuscriptor(null, null, 0, null, null, null, null, null, null, null,
                new PrimerAdministrador(null, null, null, null, null, null, null, null, null));

            var r = await Revisar(vacio);

            Assert.False(r.Ok);
            Assert.Null(r.Prevista);
            foreach (var parte in new[] { "código del suscriptor", "nombre del suscriptor", "plan", "código de la empresa", "razón social", "país",
                         "moneda", "zona horaria", "correo", "primer nombre", "primer apellido", "documento", "fecha de nacimiento" })
                Assert.Contains(r.Errores, e => e.Contains(parte, StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public async Task Un_plan_sin_cupo_de_usuarios_no_sirve_para_un_alta()
        {
            var r = await Revisar(Datos(_planes.SinUsuarios));

            Assert.False(r.Ok);
            Assert.Contains(r.Errores, e => e.Contains("ningún usuario"));
        }

        [Fact]
        public async Task La_revision_dice_lo_que_se_crearia_y_no_escribe_nada()
        {
            var antes = await Conteos();

            var r = await Revisar(Datos(correo: "  ANA.Martinez@Cliente.HN "));

            Assert.True(r.Ok, string.Join(" | ", r.Errores));
            var p = r.Prevista!;
            Assert.Equal(("ACME", "ACME", "flota v1", AltaDePrueba.CorreoDelAdministrador), (p.Codigo, p.CodigoDeEmpresa, p.Plan, p.Correo));
            Assert.Equal(new[] { "Control de Flota" }, p.Modulos);
            Assert.Equal(2, p.Roles.Count);
            Assert.Equal(5, p.Cargos.Count);
            Assert.Equal(17, p.CategoriasDeRepuesto);
            Assert.Empty(p.Avisos);
            Assert.Equal(antes, await Conteos());
        }
    }
}
