using System.Reflection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using eGestion360Web.Models;
using eGestion360Web.Pages;
using eGestion360Web.Services;
using eGestion360Web.Tests.Infra;

namespace eGestion360Web.Tests.Paginas
{
    /// <summary>
    /// Sin sesión no se crea nada: <c>/Register</c> solo informa. Y «Olvidé mi clave» responde lo mismo exista o no el correo y
    /// salga o no el envío, para no revelar qué cuentas existen.
    /// </summary>
    public class AltaPublicaYOlvidoDeClaveTests : IDisposable
    {
        private const string Correo = "ana.perez@prueba.local";

        private readonly BaseDeDatosDePrueba _bd = new();
        private readonly MemoryCache _memoria = new(new MemoryCacheOptions());
        private readonly CorreoEspia _correo = new();

        public AltaPublicaYOlvidoDeClaveTests()
        {
            using var db = _bd.Crear();
            db.Users.Add(new User { Username = "ana.perez", Email = Correo, Role = "empresa_user", IsActive = true, EmpresaId = DatosBase.EmpresaA });
            db.SaveChanges();
        }

        public void Dispose()
        {
            _memoria.Dispose();
            _bd.Dispose();
        }

        [Fact]
        public void El_registro_no_recibe_datos_ni_usa_la_base()
        {
            var tipo = typeof(RegisterModel);

            Assert.Empty(tipo.GetConstructors().SelectMany(c => c.GetParameters()));
            Assert.DoesNotContain(tipo.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly),
                m => !m.Name.StartsWith("OnGet", StringComparison.Ordinal));
            Assert.Empty(tipo.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly));
        }

        [Fact]
        public void La_vista_del_registro_no_tiene_formulario()
        {
            var raiz = new DirectoryInfo(AppContext.BaseDirectory);
            while (raiz != null && !File.Exists(Path.Combine(raiz.FullName, "eGestion360Web.csproj"))) raiz = raiz.Parent;
            var vista = File.ReadAllText(Path.Combine(raiz!.FullName, "Pages", "Register.cshtml"));

            Assert.DoesNotContain("<form", vista, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("<input", vista, StringComparison.OrdinalIgnoreCase);
        }

        private async Task<(ForgotPasswordModel Pagina, IActionResult Respuesta)> Olvide(string correo)
        {
            using var db = _bd.Crear();
            var pagina = new ForgotPasswordModel(new PasswordResetService(db, NullLogger<PasswordResetService>.Instance, _memoria),
                _correo, db, NullLogger<ForgotPasswordModel>.Instance)
            {
                PageContext = new PageContext { HttpContext = new DefaultHttpContext() },
                Email = correo,
            };
            return (pagina, await pagina.OnPostAsync());
        }

        [Theory]
        [InlineData(Correo, true)]
        [InlineData(Correo, false)]
        [InlineData("nadie@prueba.local", true)]
        public async Task La_respuesta_es_la_misma_exista_o_no_el_correo_y_salga_o_no_el_envio(string correo, bool elCorreoSale)
        {
            _correo.Responde = elCorreoSale;

            var (pagina, respuesta) = await Olvide(correo);

            Assert.IsType<PageResult>(respuesta);
            Assert.True(pagina.EmailSent);
            Assert.True(pagina.ModelState.IsValid);
            Assert.Equal(correo == Correo ? 1 : 0, _correo.CodigosEnviados.Count);
        }

        [Fact]
        public async Task Al_pasar_del_tope_de_codigos_responde_igual_y_no_envia_mas()
        {
            for (var i = 0; i < 5; i++)
            {
                var (pagina, _) = await Olvide(Correo);
                Assert.True(pagina.EmailSent);
                Assert.True(pagina.ModelState.IsValid);
            }

            Assert.Equal(FrenoDeRestablecimiento.CodigosPorVentana, _correo.CodigosEnviados.Count);
        }

        [Fact]
        public async Task Pedir_un_codigo_limpia_los_vencidos_antes_de_responder()
        {
            using (var db = _bd.Crear())
            {
                var id = db.Users.Single(u => u.Email == Correo).Id;
                db.PasswordResetCodes.Add(new PasswordResetCode
                {
                    UserId = id, Email = Correo, Code = "123456",
                    CreatedAt = DateTime.UtcNow.AddHours(-2), ExpiresAt = DateTime.UtcNow.AddHours(-1),
                });
                db.SaveChanges();
            }

            await Olvide("nadie@prueba.local");

            using var lectura = _bd.Crear();
            Assert.Empty(lectura.PasswordResetCodes.ToList());
        }
    }
}
