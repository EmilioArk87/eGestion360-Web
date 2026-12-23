using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Logging.Abstractions;
using eGestion360Web.Models;
using eGestion360Web.Pages.Admin.Usuarios;
using eGestion360Web.Services.Permisos;
using eGestion360Web.Tests.Infra;

namespace eGestion360Web.Tests.Paginas
{
    /// <summary>
    /// La lista de usuarios de la empresa y a dónde se vuelve después de crear, editar o invitar (F1.10b). Antes todos volvían a la gestión de
    /// usuarios de la plataforma, que quien administra una empresa no puede abrir.
    /// </summary>
    public class ListaDeUsuariosTests : IDisposable
    {
        private sealed class TempDataEnMemoria : ITempDataProvider
        {
            public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
            public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
        }

        private readonly BaseDeDatosDePrueba _bd = new();
        private readonly RelojFijo _reloj = RelojFijo.PorDefecto();

        public void Dispose() => _bd.Dispose();

        private static T En<T>(T pagina, HttpContext http, params string[] permisos) where T : PageModel
        {
            http.Items[PermisosPageFilter.ClavePermisosEfectivos] = new PermisosEfectivos(permisos.ToHashSet());
            pagina.PageContext = new PageContext { HttpContext = http };
            pagina.TempData = new TempDataDictionary(http, new TempDataEnMemoria());
            return pagina;
        }

        private static HttpContext DeLaEmpresa(int empresa = DatosBase.EmpresaA, string rol = "empresa_user")
            => SesionFalsa.Contexto(rol, empresa.ToString(), idTenant: DatosBase.TenantDe(empresa));

        private int Usuario(string nombre, int? empresa, string tipo = "empresa_user", int? idRol = null, bool activo = true)
        {
            using var db = _bd.Crear();
            var usuario = new User
            {
                Username = nombre, Email = nombre + "@prueba.local", Password = "x", Role = tipo, EmpresaId = empresa, EmpresaRolId = idRol, IsActive = activo,
                PersonaId = empresa == null ? null : IdentidadDePrueba.NuevaPersona(db, empresa.Value),
            };
            db.Users.Add(usuario);
            db.SaveChanges();
            return usuario.Id;
        }

        private int Rol(string nombre, bool activo = true)
        {
            using var db = _bd.Crear();
            var rol = new EmpresaRol { IdEmpresa = DatosBase.EmpresaA, IdTenant = DatosBase.TenantA, Nombre = nombre, Activo = activo };
            db.EmpresaRoles.Add(rol);
            db.SaveChanges();
            return rol.IdRol;
        }

        // ── A dónde se vuelve ─────────────────────────────────────────────────

        [Theory]
        [InlineData("/UserManagement", "plataforma.usuarios.ver", "administracion.usuarios.ver")]
        [InlineData("/Admin/Usuarios/Index", "administracion.usuarios.ver", "administracion.usuarios.crear")]
        [InlineData("/MainMenu", "administracion.usuarios.crear")]
        [InlineData("/MainMenu")]
        public void Se_vuelve_a_una_lista_que_la_persona_puede_abrir(string destino, params string[] permisos)
            => Assert.Equal(destino, ListaDeUsuarios.Para(En(new IndexModel(_bd.Crear()), DeLaEmpresa(), permisos)));

        [Fact]
        public async Task Quien_administra_la_empresa_vuelve_a_su_lista_despues_de_guardar_un_usuario()
        {
            var id = Usuario("ana", DatosBase.EmpresaA);
            using var db = _bd.Crear();
            var pagina = En(new EditModel(db, InvitacionesDePrueba.Personas(db, _reloj), InvitacionesDePrueba.Sincronizador(db, _reloj), NullLogger<EditModel>.Instance),
                DeLaEmpresa(rol: "empresa_admin"), "administracion.usuarios.ver", "administracion.usuarios.editar");
            (pagina.Id, pagina.Username, pagina.Email, pagina.Role, pagina.IsActive, pagina.EmpresaId) = (id, "ana", "ana.nueva@prueba.local", "empresa_user", true, DatosBase.EmpresaA);

            Assert.Equal("/Admin/Usuarios/Index", Assert.IsType<RedirectToPageResult>(await pagina.OnPostAsync()).PageName);
        }

        [Fact]
        public async Task Editar_a_quien_tiene_un_rol_desactivado_conserva_su_rol_en_la_lista()
        {
            // Si el rol inactivo no apareciera, guardar otro dato de la persona le quitaría el rol sin que nadie lo pidiera.
            var inactivo = Rol("Consulta vieja", activo: false);
            Rol("Otro inactivo", activo: false);
            var vigente = Rol("Consulta");
            var id = Usuario("ana", DatosBase.EmpresaA, idRol: inactivo);
            using var db = _bd.Crear();
            var pagina = En(new EditModel(db, InvitacionesDePrueba.Personas(db, _reloj), InvitacionesDePrueba.Sincronizador(db, _reloj), NullLogger<EditModel>.Instance),
                DeLaEmpresa(rol: "empresa_admin"));

            Assert.IsType<PageResult>(await pagina.OnGetAsync(id));

            Assert.Equal(new[] { "", vigente.ToString(), inactivo.ToString() }, pagina.EmpresaRoles.Select(r => r.Value));
            Assert.Equal("Consulta vieja (inactivo)", pagina.EmpresaRoles.Single(r => r.Value == inactivo.ToString()).Text);
        }

        // ── Qué usuarios se ven ───────────────────────────────────────────────

        [Fact]
        public async Task La_lista_trae_solo_los_usuarios_de_la_empresa_de_la_sesion_con_su_rol()
        {
            Usuario("ana", DatosBase.EmpresaA, idRol: Rol("Consulta"));
            Usuario("beto", DatosBase.EmpresaA, tipo: "empresa_admin", activo: false);
            Usuario("caro", DatosBase.EmpresaA, idRol: Rol("Viejo", activo: false));
            Usuario("de_otra_empresa_del_tenant", DatosBase.EmpresaA2);
            Usuario("de_otro_tenant", DatosBase.EmpresaB);
            Usuario("de_la_plataforma", null, tipo: "admin");
            using var db = _bd.CrearComo(DatosBase.TenantA);
            var pagina = En(new IndexModel(db), DeLaEmpresa());

            Assert.IsType<PageResult>(await pagina.OnGetAsync());

            Assert.Equal(new[] { "ana", "beto", "caro" }, pagina.Usuarios.Select(u => u.Usuario));
            Assert.Equal(new[] { "Consulta", "Administrador de empresa", "Viejo" }, pagina.Usuarios.Select(u => u.Rol));
            Assert.Equal(new[] { false, false, true }, pagina.Usuarios.Select(u => u.RolInactivo));
            Assert.Equal(new[] { true, false, true }, pagina.Usuarios.Select(u => u.Activo));
            Assert.All(pagina.Usuarios, u => Assert.False(string.IsNullOrWhiteSpace(u.Persona)));
            Assert.False(pagina.MuestraEmpresa);
        }

        [Fact]
        public async Task Buscar_filtra_por_usuario_o_correo_sin_salirse_de_la_empresa()
        {
            Usuario("ana", DatosBase.EmpresaA);
            Usuario("beto", DatosBase.EmpresaA);
            Usuario("ana_de_otra", DatosBase.EmpresaA2);
            using var db = _bd.CrearComo(DatosBase.TenantA);
            var pagina = En(new IndexModel(db) { Buscar = " ana " }, DeLaEmpresa());

            await pagina.OnGetAsync();

            Assert.Equal(new[] { "ana" }, pagina.Usuarios.Select(u => u.Usuario));
        }

        [Fact]
        public async Task El_operador_en_soporte_ve_los_usuarios_de_las_empresas_de_ese_tenant_y_de_ningun_otro()
        {
            Usuario("ana", DatosBase.EmpresaA);
            Usuario("beto", DatosBase.EmpresaA2);
            Usuario("de_otro_tenant", DatosBase.EmpresaB);
            Usuario("de_la_plataforma", null, tipo: "admin");
            using var db = _bd.CrearComo(DatosBase.TenantA);
            var pagina = En(new IndexModel(db), SesionFalsa.Contexto("admin"));

            await pagina.OnGetAsync();

            Assert.Equal(new[] { "ana", "beto" }, pagina.Usuarios.Select(u => u.Usuario));
            Assert.True(pagina.MuestraEmpresa);
        }

        [Fact]
        public async Task Sin_empresa_y_sin_ser_de_la_plataforma_no_se_lista_a_nadie()
        {
            Usuario("ana", DatosBase.EmpresaA);
            using var db = _bd.CrearComo(DatosBase.TenantA);
            var pagina = En(new IndexModel(db), SesionFalsa.Contexto("empresa_user"));

            Assert.Equal("/MainMenu", Assert.IsType<RedirectToPageResult>(await pagina.OnGetAsync()).PageName);
            Assert.Empty(pagina.Usuarios);
        }
    }
}
