using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using eGestion360Web.Services;
using eGestion360Web.Tests.Infra;

namespace eGestion360Web.Tests.Services
{
    /// <summary>Estas pruebas leen la salida de la consola, que es de todo el proceso: no corren a la vez que otras.</summary>
    [CollectionDefinition(Nombre, DisableParallelization = true)]
    public sealed class ColeccionDeConsola
    {
        public const string Nombre = "Consola";
    }

    /// <summary>El nombre de usuario entra en el HTML de los correos de clave: debe llegar como texto y no como etiquetas.</summary>
    [Collection(ColeccionDeConsola.Nombre)]
    public class CorreoDeClaveTests : IDisposable
    {
        private const string NombreConEtiquetas = "José <a href=//x.test>Verifica</a>";

        private readonly BaseDeDatosDePrueba _bd = new();

        public void Dispose() => _bd.Dispose();

        /// <summary>Envía por el modo «Simulation», que escribe el cuerpo en la consola, y devuelve lo escrito.</summary>
        private async Task<string> CuerpoDe(Func<EmailService, Task<bool>> enviar)
        {
            var configuracion = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["EmailSettings:Provider"] = "Simulation",
                ["Encryption:Key"] = "clave-de-cifrado-solo-para-pruebas",
                ["Encryption:IV"] = "iv-solo-pruebas",
            }).Build();
            using var db = _bd.Crear();
            var servicio = new EmailService(NullLogger<EmailService>.Instance, configuracion,
                new EmailConfigurationService(db, new EncryptionService(configuracion, NullLogger<EncryptionService>.Instance),
                    NullLogger<EmailConfigurationService>.Instance));

            var original = Console.Out;
            var capturado = new StringWriter();
            try
            {
                Console.SetOut(capturado);
                Assert.True(await enviar(servicio));
            }
            finally
            {
                Console.SetOut(original);
            }

            var texto = capturado.ToString();
            return texto[texto.IndexOf("Contenido:", StringComparison.Ordinal)..];
        }

        [Fact]
        public async Task El_correo_del_codigo_muestra_el_nombre_como_texto()
        {
            var cuerpo = await CuerpoDe(s => s.SendPasswordResetCodeAsync("ana@prueba.local", NombreConEtiquetas, "483920"));

            Assert.DoesNotContain("<a href=//x.test>", cuerpo);
            Assert.Contains("Hola José &lt;a href", cuerpo);
            Assert.Contains("<div class='code'>483920</div>", cuerpo);
        }

        [Fact]
        public async Task El_correo_de_confirmacion_muestra_el_nombre_como_texto()
        {
            var cuerpo = await CuerpoDe(s => s.SendPasswordResetConfirmationAsync("ana@prueba.local", NombreConEtiquetas));

            Assert.DoesNotContain("<a href=//x.test>", cuerpo);
            Assert.Contains("Hola José &lt;a href", cuerpo);
        }
    }
}
