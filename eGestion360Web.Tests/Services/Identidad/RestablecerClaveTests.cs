using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using eGestion360Web.Models;
using eGestion360Web.Services;
using eGestion360Web.Tests.Infra;

namespace eGestion360Web.Tests.Services.Identidad
{
    /// <summary>
    /// El código para restablecer la clave tiene 6 dígitos: sin un tope se adivina probando. Tras 5 fallos se anula y el usuario
    /// queda frenado 15 minutos, y no se le emiten más de 3 códigos cada 15 minutos. Cada llamada usa un contexto nuevo, como una
    /// petición; la memoria es una sola, como en el sitio.
    /// </summary>
    public class RestablecerClaveTests : IDisposable
    {
        private const string Correo = "ana.perez@prueba.local";
        private const string OtroCorreo = "luis.mora@prueba.local";
        private const string Ip = "198.51.100.1";

        private readonly BaseDeDatosDePrueba _bd = new();
        private readonly MemoryCache _memoria = new(new MemoryCacheOptions());
        private readonly RelojFijo _reloj = RelojFijo.PorDefecto();

        public RestablecerClaveTests()
        {
            NuevoUsuario("ana.perez", Correo);
            NuevoUsuario("luis.mora", OtroCorreo);
        }

        public void Dispose()
        {
            _memoria.Dispose();
            _bd.Dispose();
        }

        private void NuevoUsuario(string nombre, string correo)
        {
            using var db = _bd.Crear();
            db.Users.Add(new User { Username = nombre, Email = correo, Role = "empresa_user", IsActive = true, EmpresaId = DatosBase.EmpresaA });
            db.SaveChanges();
        }

        private async Task<T> EnUnaPeticion<T>(Func<PasswordResetService, Task<T>> accion, IMemoryCache? memoria = null)
        {
            using var db = _bd.Crear();
            return await accion(new PasswordResetService(db, NullLogger<PasswordResetService>.Instance, memoria ?? _memoria, _reloj));
        }

        private Task<string> Pedir(string correo = Correo) => EnUnaPeticion(s => s.GenerateResetCodeAsync(correo, Ip));

        private Task<bool> Probar(string codigo, string correo = Correo) => EnUnaPeticion(s => s.ValidateResetCodeAsync(correo, codigo));

        /// <summary>Un código de 6 dígitos que no es el bueno.</summary>
        private static string Distinto(string bueno) => bueno == "111111" ? "222222" : "111111";

        private async Task Fallar(string bueno, int veces, string correo = Correo)
        {
            for (var i = 0; i < veces; i++) Assert.False(await Probar(Distinto(bueno), correo));
        }

        [Fact]
        public async Task Con_cuatro_fallos_el_codigo_correcto_todavia_vale()
        {
            var codigo = await Pedir();

            await Fallar(codigo, 4);

            Assert.True(await Probar(codigo));
        }

        [Fact]
        public async Task Al_quinto_fallo_el_codigo_se_anula_y_el_correcto_ya_no_vale()
        {
            var codigo = await Pedir();

            await Fallar(codigo, 5);

            Assert.False(await Probar(codigo));
            using var db = _bd.Crear();
            var fila = Assert.Single(db.PasswordResetCodes.ToList());
            Assert.True(fila.IsUsed);
            Assert.Equal(_reloj.GetUtcNow().UtcDateTime, fila.UsedAt);
            Assert.Null(await EnUnaPeticion(s => s.GetUserByResetCodeAsync(Correo, codigo)));
        }

        [Fact]
        public async Task El_codigo_anulado_sigue_anulado_aunque_el_sitio_se_reinicie()
        {
            var codigo = await Pedir();
            await Fallar(codigo, 5);

            using var memoriaNueva = new MemoryCache(new MemoryCacheOptions());

            Assert.False(await EnUnaPeticion(s => s.ValidateResetCodeAsync(Correo, codigo), memoriaNueva));
        }

        [Fact]
        public async Task Frenado_no_recibe_codigos_nuevos_hasta_que_pasan_los_15_minutos()
        {
            await Fallar(await Pedir(), 5);

            Assert.Equal(string.Empty, await Pedir());
            _reloj.Avanzar(TimeSpan.FromMinutes(15) - TimeSpan.FromSeconds(1));
            Assert.Equal(string.Empty, await Pedir());
            _reloj.Avanzar(TimeSpan.FromSeconds(1));

            var nuevo = await Pedir();

            Assert.Matches("^[0-9]{6}$", nuevo);
            Assert.True(await Probar(nuevo));
        }

        [Fact]
        public async Task Se_emiten_tres_codigos_cada_15_minutos_y_el_pedido_rechazado_no_anula_el_ultimo()
        {
            await Pedir();
            await Pedir();
            var tercero = await Pedir();

            Assert.Equal(string.Empty, await Pedir());

            Assert.True(await Probar(tercero));
            _reloj.Avanzar(TimeSpan.FromMinutes(15));
            Assert.Matches("^[0-9]{6}$", await Pedir());
        }

        [Fact]
        public async Task Pedir_otro_codigo_no_devuelve_los_intentos_gastados()
        {
            var primero = await Pedir();
            await Fallar(primero, 3);
            var segundo = await Pedir();

            await Fallar(segundo, 2);

            Assert.False(await Probar(segundo));
        }

        [Fact]
        public async Task Los_intentos_fallidos_se_olvidan_al_pasar_los_15_minutos()
        {
            await Fallar(await Pedir(), 4);
            _reloj.Avanzar(TimeSpan.FromMinutes(15));
            var nuevo = await Pedir();

            await Fallar(nuevo, 4);

            Assert.True(await Probar(nuevo));
        }

        [Fact]
        public async Task Escribir_el_correo_en_mayusculas_gasta_los_mismos_intentos()
        {
            var codigo = await Pedir();

            await Fallar(codigo, 3);
            await Fallar(codigo, 2, Correo.ToUpperInvariant());

            Assert.False(await Probar(codigo));
        }

        [Fact]
        public async Task El_freno_de_un_usuario_no_afecta_a_otro()
        {
            var deAna = await Pedir();
            var deLuis = await Pedir(OtroCorreo);

            await Fallar(deAna, 5);

            Assert.True(await Probar(deLuis, OtroCorreo));
            Assert.Matches("^[0-9]{6}$", await Pedir(OtroCorreo));
        }

        [Fact]
        public async Task Un_correo_sin_codigo_vigente_no_valida_nada()
        {
            Assert.False(await Probar("123456", "nadie@prueba.local"));
            Assert.False(await Probar("123456"));
        }

        [Fact]
        public void Aunque_lleguen_muchas_comprobaciones_a_la_vez_solo_cinco_comparan_el_codigo()
        {
            var freno = new FrenoDeRestablecimiento(_memoria, _reloj);
            var concedidos = 0;

            Parallel.For(0, 500, new ParallelOptions { MaxDegreeOfParallelism = 16 }, _ =>
            {
                if (freno.TomarIntento(7)) Interlocked.Increment(ref concedidos);
            });

            Assert.Equal(FrenoDeRestablecimiento.IntentosPermitidos, concedidos);
        }

        [Fact]
        public async Task El_codigo_siempre_tiene_seis_digitos_y_no_empieza_en_cero()
        {
            var codigos = await EnUnaPeticion(s => Task.FromResult(Enumerable.Range(0, 2000).Select(_ => s.GenerateNumericCode()).ToList()));

            Assert.All(codigos, c => Assert.Matches("^[1-9][0-9]{5}$", c));
            Assert.True(codigos.Distinct().Count() > 1900, "Los códigos se repiten demasiado para ser al azar.");
        }
    }
}
