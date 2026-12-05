using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using eGestion360Web.Data;
using eGestion360Web.Models;
using eGestion360Web.Models.Plataforma;
using eGestion360Web.Pages;
using eGestion360Web.Services;
using eGestion360Web.Services.Identidad;
using eGestion360Web.Tests.Infra;
using EditModel = eGestion360Web.Pages.Admin.Usuarios.EditModel;

namespace eGestion360Web.Tests.Paginas
{
    /// <summary>
    /// F1.10a: una cuenta que entra a más de un sitio no la maneja quien administra uno solo. No cambia su usuario, su correo ni el cambio
    /// de contraseña (con otro correo, recuperar la clave entregaría la cuenta) y apagar su usuario solo quita el acceso en su empresa.
    /// </summary>
    public class CuentaCompartidaTests : IDisposable
    {
        private sealed class TempDataEnMemoria : ITempDataProvider
        {
            public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
            public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
        }

        private const string Original = "compartida@prueba.local";
        private const string Ajeno = "intruso@prueba.local";
        private const string ClaveNueva = "Intruso-Clave-9x";

        private readonly BaseDeDatosDePrueba _bd = new();
        private readonly RelojFijo _reloj = RelojFijo.PorDefecto();

        public void Dispose() => _bd.Dispose();

        // ── Armado ──────────────────────────────────────────────────────────

        private SincronizadorDeCuentas Sincronizador(ApplicationDbContext db)
            => new(db, IdentidadDePrueba.Tenant(), new ValidadorDeIdentidadInerte(), _bd.Resolvedor,
                NullLogger<SincronizadorDeCuentas>.Instance, _reloj);

        /// <summary>Un usuario de la empresa A (tenant A) con su cuenta; si se pide, la cuenta además entra al tenant B.</summary>
        private async Task<(int IdUsuario, int IdCuenta)> UsuarioDeAAsync(bool tambienEntraAB)
        {
            using var db = _bd.Crear();
            var usuario = new User
            {
                Username = "compartida", Email = Original, Password = IdentidadDePrueba.Hash("Clave-Segura-1"), Role = "empresa_user",
                EmpresaId = DatosBase.EmpresaA, PersonaId = IdentidadDePrueba.NuevaPersona(db, DatosBase.EmpresaA), IsActive = true
            };
            db.Users.Add(usuario);
            db.SaveChanges();
            await Sincronizador(db).SincronizarAsync(usuario.Id);

            var cuenta = db.Cuentas.Single(c => c.IdUserLegado == usuario.Id);
            if (tambienEntraAB)
            {
                var personaB = IdentidadDePrueba.NuevaPersona(db, DatosBase.EmpresaB, "Persona", "Ajena");
                var membresia = IdentidadDePrueba.NuevaMembresia(db, cuenta, DatosBase.TenantB, personaB);
                IdentidadDePrueba.NuevoAcceso(db, membresia, DatosBase.EmpresaB, "empresa_admin");
            }
            return (usuario.Id, cuenta.IdCuenta);
        }

        /// <summary>El usuario alterno que el operador tiene en la empresa A.</summary>
        private (int IdUsuario, int IdCuenta) AlternoDelOperadorEnA()
        {
            using var db = _bd.Crear();
            var operador = IdentidadDePrueba.NuevaCuenta(db, "operador@prueba.local", usuario: "operador", operador: true);
            var alterno = new User
            {
                Username = "compartida", Email = Original, Password = IdentidadDePrueba.Hash("Clave-Segura-1"), Role = "empresa_admin",
                EmpresaId = DatosBase.EmpresaA, PersonaId = IdentidadDePrueba.NuevaPersona(db, DatosBase.EmpresaA), IsActive = true
            };
            db.Users.Add(alterno);
            db.SaveChanges();
            db.CuentaAlias.Add(new CuentaAlias
            {
                IdCuenta = operador.IdCuenta, Alias = "compartida", Tipo = TipoAlias.Usuario, PuedeIniciarSesion = true, IdUserLegado = alterno.Id
            });
            db.SaveChanges();
            return (alterno.Id, operador.IdCuenta);
        }

        private static HttpContext QuienAdministraA(int? comoCuenta = null)
        {
            var http = SesionFalsa.Contexto("empresa_admin", DatosBase.EmpresaA.ToString(), idTenant: DatosBase.TenantA);
            var identidad = (ClaimsIdentity)http.User.Identity!;
            identidad.RemoveClaim(identidad.FindFirst(ReclamosDeIdentidad.Cuenta)!);
            identidad.AddClaim(new Claim(ReclamosDeIdentidad.Cuenta, (comoCuenta ?? 999999).ToString()));
            return http;
        }

        private EditModel Pagina(ApplicationDbContext db, HttpContext http)
        {
            var pagina = new EditModel(db, InvitacionesDePrueba.Personas(db, _reloj), Sincronizador(db), NullLogger<EditModel>.Instance);
            pagina.PageContext = new PageContext { HttpContext = http };
            pagina.TempData = new TempDataDictionary(http, new TempDataEnMemoria());
            return pagina;
        }

        private async Task<(IActionResult Resultado, EditModel Pagina)> GuardarAsync(int idUsuario, HttpContext http, string correo = Original,
            string usuario = "compartida", bool activo = true, bool pedirCambio = false, string rol = "empresa_user")
        {
            using var db = _bd.Crear();
            var pagina = Pagina(db, http);
            (pagina.Id, pagina.Username, pagina.Email, pagina.Role, pagina.IsActive, pagina.RequirePasswordChange, pagina.EmpresaId)
                = (idUsuario, usuario, correo, rol, activo, pedirCambio, DatosBase.EmpresaA);
            return (await pagina.OnPostAsync(), pagina);
        }

        /// <summary>La recuperación de clave de siempre, pedida con ese correo. Falso si no se emitió código.</summary>
        private async Task<bool> RecuperarClaveAsync(string correo)
        {
            using var db = _bd.Crear();
            var recuperacion = new PasswordResetService(db, NullLogger<PasswordResetService>.Instance, new MemoryCache(new MemoryCacheOptions()), _reloj);
            var codigo = await recuperacion.GenerateResetCodeAsync(correo, "198.51.100.9");
            if (codigo.Length == 0) return false;
            var pagina = new ResetPasswordModel(recuperacion, new ClavesRapidas(), new CorreoEspia(), db,
                NullLogger<ResetPasswordModel>.Instance, Sincronizador(db))
            {
                PageContext = new PageContext { HttpContext = new DefaultHttpContext() },
                Email = correo, VerificationCode = codigo, NewPassword = ClaveNueva, ConfirmPassword = ClaveNueva,
            };
            await pagina.OnPostAsync();
            return true;
        }

        private Cuenta Cuenta(int id)
        {
            using var db = _bd.Crear();
            return db.Cuentas.AsNoTracking().Single(c => c.IdCuenta == id);
        }

        private User Usuario(int id)
        {
            using var db = _bd.Crear();
            return db.Users.AsNoTracking().Single(u => u.Id == id);
        }

        private string Membresia(int idCuenta, int idTenant)
        {
            using var db = _bd.Crear();
            return db.Membresias.AsNoTracking().Single(m => m.IdCuenta == idCuenta && m.IdTenant == idTenant).Estado;
        }

        // ── Lo que ya no se puede ───────────────────────────────────────────

        [Theory]
        [InlineData(Ajeno, "compartida", false)]
        [InlineData(Original, "otro.nombre", false)]
        [InlineData(Original, "compartida", true)]
        public async Task Quien_administra_A_no_cambia_los_datos_de_entrada_de_una_cuenta_que_entra_a_B(string correo, string usuario, bool pedirCambio)
        {
            var (idUsuario, idCuenta) = await UsuarioDeAAsync(tambienEntraAB: true);
            var antes = Cuenta(idCuenta);

            var (resultado, pagina) = await GuardarAsync(idUsuario, QuienAdministraA(), correo, usuario, pedirCambio: pedirCambio);

            Assert.IsType<PageResult>(resultado);
            Assert.Contains(pagina.ModelState[string.Empty]!.Errors, e => e.ErrorMessage == EditModel.MensajeCuentaCompartida);
            Assert.True(pagina.CuentaProtegida);
            Assert.Equal(Original, pagina.Email);                                    // la pantalla vuelve a mostrar lo guardado
            Assert.Equal((Original, "compartida", false), (Usuario(idUsuario).Email, Usuario(idUsuario).Username, Usuario(idUsuario).RequirePasswordChange));
            var cuenta = Cuenta(idCuenta);
            Assert.Equal((antes.Correo, antes.NombreUsuario, antes.HashClave, antes.DebeCambiarClave),
                (cuenta.Correo, cuenta.NombreUsuario, cuenta.HashClave, cuenta.DebeCambiarClave));
            Assert.False(await RecuperarClaveAsync(Ajeno));
        }

        [Fact]
        public async Task Quien_administra_una_empresa_no_toma_la_cuenta_del_operador_por_su_usuario_alterno()
        {
            var (idAlterno, idCuenta) = AlternoDelOperadorEnA();
            var antes = Cuenta(idCuenta).HashClave;

            var (resultado, _) = await GuardarAsync(idAlterno, QuienAdministraA(), Ajeno, rol: "empresa_admin");

            Assert.IsType<PageResult>(resultado);
            Assert.False(await RecuperarClaveAsync(Ajeno));
            Assert.Equal(antes, Cuenta(idCuenta).HashClave);
        }

        [Fact]
        public async Task Apagar_al_usuario_quita_el_acceso_solo_en_su_empresa_y_encenderlo_lo_devuelve()
        {
            var (idUsuario, idCuenta) = await UsuarioDeAAsync(tambienEntraAB: true);

            var (apagado, pagina) = await GuardarAsync(idUsuario, QuienAdministraA(), activo: false);

            Assert.IsType<RedirectToPageResult>(apagado);
            Assert.Contains("en esta empresa", (string)pagina.TempData["SuccessMessage"]!);
            Assert.False(Usuario(idUsuario).IsActive);
            Assert.Equal(EstadoCuenta.Activa, Cuenta(idCuenta).Estado);
            Assert.Equal(EstadoMembresia.Suspendida, Membresia(idCuenta, DatosBase.TenantA));
            Assert.Equal(EstadoMembresia.Activa, Membresia(idCuenta, DatosBase.TenantB));

            Assert.IsType<RedirectToPageResult>((await GuardarAsync(idUsuario, QuienAdministraA(), activo: true)).Resultado);
            Assert.Equal(EstadoMembresia.Activa, Membresia(idCuenta, DatosBase.TenantA));
        }

        [Fact]
        public async Task Quitar_la_persona_de_un_usuario_de_A_no_apaga_la_cuenta()
        {
            var (idUsuario, idCuenta) = await UsuarioDeAAsync(tambienEntraAB: true);
            using (var db = _bd.Crear())
                await Pagina(db, QuienAdministraA()).OnPostQuitarPersonaAsync(idUsuario);

            Assert.Null(Usuario(idUsuario).PersonaId);
            Assert.Equal(EstadoCuenta.Activa, Cuenta(idCuenta).Estado);
            Assert.Equal(EstadoMembresia.Suspendida, Membresia(idCuenta, DatosBase.TenantA));
            Assert.Equal(EstadoMembresia.Activa, Membresia(idCuenta, DatosBase.TenantB));
        }

        // ── Lo que sigue igual ──────────────────────────────────────────────

        [Fact]
        public async Task En_una_cuenta_compartida_si_se_cambia_el_tipo_de_usuario_de_su_empresa()
        {
            var (idUsuario, _) = await UsuarioDeAAsync(tambienEntraAB: true);

            Assert.IsType<RedirectToPageResult>((await GuardarAsync(idUsuario, QuienAdministraA(), rol: "empresa_admin")).Resultado);
            Assert.Equal("empresa_admin", Usuario(idUsuario).Role);
        }

        [Fact]
        public async Task Una_cuenta_de_un_solo_suscriptor_la_sigue_manejando_quien_lo_administra()
        {
            var (idUsuario, idCuenta) = await UsuarioDeAAsync(tambienEntraAB: false);

            Assert.IsType<RedirectToPageResult>((await GuardarAsync(idUsuario, QuienAdministraA(), Ajeno, activo: false)).Resultado);

            Assert.Equal((Ajeno, EstadoCuenta.Inactiva), (Cuenta(idCuenta).Correo, Cuenta(idCuenta).Estado));
        }

        [Fact]
        public async Task La_propia_persona_cambia_su_correo_aunque_su_cuenta_sea_compartida()
        {
            var (idUsuario, idCuenta) = await UsuarioDeAAsync(tambienEntraAB: true);

            Assert.IsType<RedirectToPageResult>((await GuardarAsync(idUsuario, QuienAdministraA(comoCuenta: idCuenta), "nuevo@prueba.local")).Resultado);

            Assert.Equal("nuevo@prueba.local", Cuenta(idCuenta).Correo);
        }

        [Fact]
        public async Task El_operador_cambia_el_correo_de_una_cuenta_compartida_pero_la_fila_de_un_suscriptor_no_la_apaga()
        {
            var (idUsuario, idCuenta) = await UsuarioDeAAsync(tambienEntraAB: true);

            Assert.IsType<RedirectToPageResult>((await GuardarAsync(idUsuario, SesionFalsa.Contexto("admin"), "nuevo@prueba.local", activo: false)).Resultado);

            Assert.Equal(("nuevo@prueba.local", EstadoCuenta.Activa), (Cuenta(idCuenta).Correo, Cuenta(idCuenta).Estado));
            Assert.Equal(EstadoMembresia.Suspendida, Membresia(idCuenta, DatosBase.TenantA));
        }

        [Theory]
        [InlineData(true, true)]
        [InlineData(false, false)]
        public async Task La_pantalla_bloquea_los_datos_de_entrada_solo_a_quien_no_puede_cambiarlos(bool compartida, bool protegida)
        {
            var (idUsuario, _) = await UsuarioDeAAsync(compartida);
            using var db = _bd.Crear();
            var pagina = Pagina(db, QuienAdministraA());
            Assert.IsType<PageResult>(await pagina.OnGetAsync(idUsuario));
            Assert.Equal(protegida, pagina.CuentaProtegida);

            using var otra = _bd.Crear();
            var delOperador = Pagina(otra, SesionFalsa.Contexto("admin"));
            Assert.IsType<PageResult>(await delOperador.OnGetAsync(idUsuario));
            Assert.False(delOperador.CuentaProtegida);
        }
    }
}
