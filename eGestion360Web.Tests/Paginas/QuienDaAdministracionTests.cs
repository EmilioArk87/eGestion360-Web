using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using eGestion360Web.Data;
using eGestion360Web.Models;
using eGestion360Web.Models.Plataforma;
using eGestion360Web.Services.Identidad;
using eGestion360Web.Tests.Infra;
using Invitaciones = eGestion360Web.Pages.Admin.Invitaciones;
using Usuarios = eGestion360Web.Pages.Admin.Usuarios;

namespace eGestion360Web.Tests.Paginas
{
    /// <summary>
    /// F1.10a: tener permiso para crear o editar usuarios, o para invitar, no alcanza para dar administración: eso solo lo hace quien ya
    /// administra la empresa (o la plataforma). El tipo «Superadmin» solo lo asigna la plataforma.
    /// </summary>
    public class QuienDaAdministracionTests : IDisposable
    {
        private sealed class TempDataEnMemoria : ITempDataProvider
        {
            public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
            public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
        }

        private const string SinAdministrar = "empresa_user";
        private const string Administra = "empresa_admin";

        private readonly BaseDeDatosDePrueba _bd = new();
        private readonly RelojFijo _reloj = RelojFijo.PorDefecto();
        private readonly CorreoEspia _correo = new();

        public void Dispose() => _bd.Dispose();

        private SincronizadorDeCuentas Sincronizador(ApplicationDbContext db)
            => new(db, IdentidadDePrueba.Tenant(), new ValidadorDeIdentidadInerte(), _bd.Resolvedor, NullLogger<SincronizadorDeCuentas>.Instance, _reloj);

        private static HttpContext Quien(string rol) => SesionFalsa.Contexto(rol, DatosBase.EmpresaA.ToString(), idTenant: DatosBase.TenantA);

        private static T En<T>(T pagina, HttpContext http) where T : PageModel
        {
            pagina.PageContext = new PageContext { HttpContext = http };
            pagina.PageContext.ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), pagina.PageContext.ModelState);
            pagina.TempData = new TempDataDictionary(http, new TempDataEnMemoria());
            return pagina;
        }

        private int Persona()
        {
            using var db = _bd.Crear();
            return PersonasDePrueba.Insertar(db, DatosBase.EmpresaA, "Persona", "Nueva", codigoInterno: "E-" + Guid.NewGuid().ToString("N")[..6]).IdPersona;
        }

        private User UsuarioDeA(string tipo, string nombre = "existente", int empresa = DatosBase.EmpresaA)
        {
            using var db = _bd.Crear();
            var usuario = new User
            {
                Username = nombre, Email = nombre + "@prueba.local", Password = IdentidadDePrueba.Hash("Clave-Segura-1"), Role = tipo,
                EmpresaId = empresa, PersonaId = IdentidadDePrueba.NuevaPersona(db, empresa), IsActive = true
            };
            db.Users.Add(usuario);
            db.SaveChanges();
            return usuario;
        }

        private User? Buscar(string nombre)
        {
            using var db = _bd.Crear();
            return db.Users.AsNoTracking().SingleOrDefault(u => u.Username == nombre);
        }

        private async Task<(IActionResult, Usuarios.CreateModel)> CrearAsync(string quien, string tipo, int? idRol = null)
        {
            var persona = Persona();
            var db = _bd.Crear();
            var pagina = En(new Usuarios.CreateModel(db, new ClavesRapidas(), InvitacionesDePrueba.Personas(db, _reloj)), Quien(quien));
            (pagina.Username, pagina.Email, pagina.Password, pagina.ConfirmPassword) = ("nuevo", "nuevo@prueba.local", "Clave-Segura-1x", "Clave-Segura-1x");
            (pagina.Role, pagina.IdPersonaElegida, pagina.IsActive, pagina.EmpresaRolId) = (tipo, persona, true, idRol);
            return (await pagina.OnPostAsync(), pagina);
        }

        /// <summary>Un rol de una empresa del tenant A (la propia o la otra del mismo suscriptor).</summary>
        private int RolDe(int empresa)
        {
            using var db = _bd.Crear();
            var rol = new EmpresaRol { IdEmpresa = empresa, IdTenant = DatosBase.TenantDe(empresa), Nombre = "Rol de la empresa " + empresa, Activo = true };
            db.EmpresaRoles.Add(rol);
            db.SaveChanges();
            return rol.IdRol;
        }

        private async Task<(IActionResult, Usuarios.EditModel)> EditarAsync(string quien, User usuario, string? tipo = null, string? correo = null, bool activo = true)
        {
            var db = _bd.Crear();
            var pagina = En(new Usuarios.EditModel(db, InvitacionesDePrueba.Personas(db, _reloj), Sincronizador(db), NullLogger<Usuarios.EditModel>.Instance), Quien(quien));
            (pagina.Id, pagina.Username, pagina.Email, pagina.Role, pagina.IsActive, pagina.EmpresaId)
                = (usuario.Id, usuario.Username, correo ?? usuario.Email, tipo ?? usuario.Role, activo, DatosBase.EmpresaA);
            return (await pagina.OnPostAsync(), pagina);
        }

        private static void Rechazado(IActionResult resultado, PageModel pagina)
        {
            Assert.IsType<PageResult>(resultado);
            Assert.Contains(pagina.ModelState.SelectMany(e => e.Value!.Errors), e => e.ErrorMessage.Contains("administra") || e.ErrorMessage.Contains("plataforma"));
        }

        // ── Alta ────────────────────────────────────────────────────────────

        [Theory]
        [InlineData(SinAdministrar, "empresa_admin")]
        [InlineData(SinAdministrar, "admin")]
        [InlineData(SinAdministrar, "Empresa_Admin")]
        [InlineData(Administra, "admin")]
        public async Task No_se_crea_un_usuario_con_un_tipo_que_no_se_puede_dar(string quien, string tipo)
        {
            var (resultado, pagina) = await CrearAsync(quien, tipo);

            Rechazado(resultado, pagina);
            Assert.Null(Buscar("nuevo"));
        }

        [Theory]
        [InlineData(SinAdministrar, "empresa_user")]
        [InlineData(Administra, "empresa_user")]
        [InlineData(Administra, "empresa_admin")]
        public async Task Se_crea_un_usuario_con_un_tipo_permitido(string quien, string tipo)
        {
            var (resultado, pagina) = await CrearAsync(quien, tipo);

            Assert.True(resultado is RedirectToPageResult, string.Join(" | ", pagina.ModelState.SelectMany(e => e.Value!.Errors).Select(e => e.ErrorMessage)));
            Assert.Equal(tipo, Buscar("nuevo")!.Role);
        }

        /// <summary>Al editar ya se comprobaba; al crear, el rol elegido también tiene que ser de la empresa del usuario.</summary>
        [Fact]
        public async Task No_se_crea_un_usuario_con_el_rol_de_otra_empresa()
        {
            var (resultado, pagina) = await CrearAsync(Administra, "empresa_user", RolDe(DatosBase.EmpresaA2));

            Assert.IsType<PageResult>(resultado);
            Assert.NotEmpty(pagina.ModelState[nameof(pagina.EmpresaRolId)]!.Errors);
            Assert.Null(Buscar("nuevo"));
        }

        [Fact]
        public async Task Se_crea_un_usuario_con_un_rol_de_su_empresa()
        {
            var rol = RolDe(DatosBase.EmpresaA);

            var (resultado, pagina) = await CrearAsync(Administra, "empresa_user", rol);

            Assert.True(resultado is RedirectToPageResult, string.Join(" | ", pagina.ModelState.SelectMany(e => e.Value!.Errors).Select(e => e.ErrorMessage)));
            Assert.Equal(rol, Buscar("nuevo")!.EmpresaRolId);
        }

        // ── Edición ─────────────────────────────────────────────────────────

        [Theory]
        [InlineData(SinAdministrar, "empresa_admin")]
        [InlineData(SinAdministrar, "admin")]
        [InlineData(Administra, "admin")]
        public async Task No_se_sube_a_un_usuario_a_un_tipo_que_no_se_puede_dar(string quien, string tipo)
        {
            var usuario = UsuarioDeA("empresa_user");

            var (resultado, pagina) = await EditarAsync(quien, usuario, tipo: tipo);

            Rechazado(resultado, pagina);
            Assert.Equal("empresa_user", Buscar("existente")!.Role);
        }

        [Theory]
        [InlineData("empresa_admin")]
        [InlineData("admin")]
        public async Task Quien_no_administra_no_cambia_la_cuenta_de_quien_administra(string tipo)
        {
            var usuario = UsuarioDeA(tipo);

            var (conCorreo, p1) = await EditarAsync(SinAdministrar, usuario, correo: "otro@prueba.local");
            var (apagando, p2) = await EditarAsync(SinAdministrar, usuario, activo: false);
            var (bajando, p3) = await EditarAsync(SinAdministrar, usuario, tipo: "empresa_user");

            Rechazado(conCorreo, p1);
            Rechazado(apagando, p2);
            Rechazado(bajando, p3);
            var igual = Buscar("existente")!;
            Assert.Equal((usuario.Email, true, tipo), (igual.Email, igual.IsActive, igual.Role));
        }

        [Fact]
        public async Task Quien_no_administra_no_le_quita_la_persona_a_quien_administra()
        {
            var usuario = UsuarioDeA("empresa_admin");
            var db = _bd.Crear();
            var pagina = En(new Usuarios.EditModel(db, InvitacionesDePrueba.Personas(db, _reloj), Sincronizador(db), NullLogger<Usuarios.EditModel>.Instance), Quien(SinAdministrar));

            var quitar = await pagina.OnPostQuitarPersonaAsync(usuario.Id);
            var vincular = await pagina.OnPostVincularAsync(usuario.Id, Persona());

            Assert.IsType<RedirectToPageResult>(quitar);
            Assert.IsType<RedirectToPageResult>(vincular);
            Assert.Equal(usuario.PersonaId, Buscar("existente")!.PersonaId);
            Assert.Contains("administra", (string)pagina.TempData["ErrorMessage"]!);
        }

        /// <summary>De un usuario fuera de su alcance no se dice ni si administra: la respuesta es la misma que si no existiera.</summary>
        [Fact]
        public async Task De_un_usuario_de_otra_empresa_no_se_averigua_si_administra()
        {
            var ajeno = UsuarioDeA("empresa_admin", "ajeno", DatosBase.EmpresaB);
            var db = _bd.Crear();
            var pagina = En(new Usuarios.EditModel(db, InvitacionesDePrueba.Personas(db, _reloj), Sincronizador(db), NullLogger<Usuarios.EditModel>.Instance), Quien(SinAdministrar));

            Assert.IsType<NotFoundResult>(await pagina.OnPostQuitarPersonaAsync(ajeno.Id));
            Assert.Equal(ajeno.PersonaId, Buscar("ajeno")!.PersonaId);
        }

        [Theory]
        [InlineData(SinAdministrar, "empresa_user")]
        [InlineData(Administra, "empresa_admin")]
        [InlineData(Administra, "admin")]   // un usuario que ya lo tenía lo conserva
        public async Task Lo_permitido_se_sigue_pudiendo_editar(string quien, string tipo)
        {
            var usuario = UsuarioDeA(tipo);

            var (resultado, pagina) = await EditarAsync(quien, usuario, correo: "cambiado@prueba.local");

            Assert.True(resultado is RedirectToPageResult, string.Join(" | ", pagina.ModelState.SelectMany(e => e.Value!.Errors).Select(e => e.ErrorMessage)));
            Assert.Equal("cambiado@prueba.local", Buscar("existente")!.Email);
        }

        // ── Invitaciones ────────────────────────────────────────────────────

        private async Task<(IActionResult, Invitaciones.CreateModel, int)> InvitarAsync(string quien, string tipo)
        {
            var persona = Persona();
            int rol;
            using (var siembra = _bd.Crear())
            {
                var nuevo = new EmpresaRol { IdEmpresa = DatosBase.EmpresaA, IdTenant = DatosBase.TenantA, Nombre = "Flota " + persona };
                siembra.EmpresaRoles.Add(nuevo);
                siembra.SaveChanges();
                rol = nuevo.IdRol;
            }
            var db = _bd.Crear();
            var pagina = En(new Invitaciones.CreateModel(db, InvitacionesDePrueba.Servicio(db, _reloj, _correo, null), InvitacionesDePrueba.Personas(db, _reloj)), Quien(quien));
            pagina.Url = new UrlDePrueba();
            (pagina.Correo, pagina.IdPersonaElegida, pagina.RolLegado, pagina.IdRol) = ("invitada@prueba.local", persona, tipo, rol);
            var resultado = await pagina.OnPostAsync();
            using var despues = _bd.Crear();
            return (resultado, pagina, despues.Invitaciones.Count());
        }

        [Fact]
        public async Task Quien_no_administra_no_invita_a_un_administrador()
        {
            var (resultado, pagina, invitaciones) = await InvitarAsync(SinAdministrar, "empresa_admin");

            Rechazado(resultado, pagina);
            Assert.Equal(0, invitaciones);
            Assert.Empty(_correo.Enviados);
        }

        [Theory]
        [InlineData(SinAdministrar, "empresa_user")]
        [InlineData(Administra, "empresa_admin")]
        public async Task Las_invitaciones_permitidas_salen(string quien, string tipo)
        {
            var (resultado, pagina, invitaciones) = await InvitarAsync(quien, tipo);

            Assert.True(resultado is RedirectToPageResult, string.Join(" | ", pagina.ModelState.SelectMany(e => e.Value!.Errors).Select(e => e.ErrorMessage)));
            Assert.Equal(1, invitaciones);
        }

        private sealed class UrlDePrueba : Microsoft.AspNetCore.Mvc.IUrlHelper
        {
            public ActionContext ActionContext { get; } = new(new DefaultHttpContext(), new Microsoft.AspNetCore.Routing.RouteData(),
                new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor());
            public string? Action(Microsoft.AspNetCore.Mvc.Routing.UrlActionContext actionContext) => null;
            public string? Content(string? contentPath) => contentPath;
            public bool IsLocalUrl(string? url) => true;
            public string? Link(string? routeName, object? values) => null;
            public string? RouteUrl(Microsoft.AspNetCore.Mvc.Routing.UrlRouteContext routeContext) => "https://sitio.prueba/AceptarInvitacion?token=x";
        }
    }
}
