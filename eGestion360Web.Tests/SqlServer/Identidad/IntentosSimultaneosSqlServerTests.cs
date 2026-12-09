using System.Collections.Concurrent;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using eGestion360Web.Data;
using eGestion360Web.Pages;
using eGestion360Web.Services;
using eGestion360Web.Services.Auditoria;
using eGestion360Web.Services.Identidad;
using eGestion360Web.Tests.Infra;
using eGestion360Web.Tests.Services.Identidad;

namespace eGestion360Web.Tests.SqlServer.Identidad
{
    /// <summary>
    /// Muchos intentos a la vez sobre la misma cuenta, cada uno con su propia conexión como en la aplicación (D46): solo se comprueban
    /// los permitidos y el bloqueo se registra una vez. Va contra SQL Server porque SQLite en memoria no tiene concurrencia.
    /// </summary>
    [Trait("Categoria", "SqlServer")]
    public class IntentosSimultaneosSqlServerTests
    {
        private const int Simultaneos = 40;
        private const int Permitidos = 5;

        private readonly RelojFijo _reloj = RelojFijo.PorDefecto();
        private readonly AuditoriaConcurrente _auditoria = new();

        [FactSqlServer]
        public Task De_muchos_intentos_a_la_vez_solo_se_toman_los_permitidos() => ConUnaCuentaAsync(async (cadena, idCuenta) =>
        {
            var tomados = await ALaVezAsync(async () =>
            {
                await using var db = Contexto(cadena);
                return await Bloqueo(db).TomarIntentoAsync(idCuenta);
            });

            Assert.Equal(Permitidos, tomados.Count(t => t));
            await using var lectura = Contexto(cadena);
            Assert.Equal(Permitidos, lectura.CuentaIntentos.Single().IntentosFallidos);
        });

        [FactSqlServer]
        public Task De_muchas_claves_enviadas_a_la_vez_solo_se_comprueban_las_permitidas() => ConUnaCuentaAsync(async (cadena, idCuenta) =>
        {
            var claves = new ClavesContadas();

            var resultados = await ALaVezAsync(async () =>
            {
                await using var db = Contexto(cadena);
                var opciones = IdentidadDePrueba.Opciones();
                var autenticador = new Autenticador(db, new DirectorioDeCuentas(db, IdentidadDePrueba.Tenant()), Bloqueo(db),
                    new ServicioMfa(db, new EphemeralDataProtectionProvider(), opciones, _reloj), claves, opciones,
                    NullLogger<Autenticador>.Instance, _reloj);
                return (await autenticador.VerificarCredencialesAsync("ana", "no-es-esa")).Fallo;
            });

            Assert.Equal(Permitidos, claves.Comprobadas);
            Assert.Equal(Permitidos, resultados.Count(f => f == FalloDeCredenciales.Incorrectas));
            Assert.Equal(Simultaneos - Permitidos, resultados.Count(f => f == FalloDeCredenciales.Bloqueada));
            await AssertBloqueadaUnaVezAsync(cadena, idCuenta);
        });

        [FactSqlServer]
        public Task De_muchos_codigos_enviados_a_la_vez_solo_se_comprueban_los_permitidos() => ConUnaCuentaAsync(async (cadena, idCuenta) =>
        {
            var codigos = new CodigosContados();

            await ALaVezAsync(async () =>
            {
                await using var db = Contexto(cadena);
                var http = new DefaultHttpContext { Session = new SesionFalsa() };
                new EntradaEnCurso(idCuenta, "ana", ExigenciaDeMfa.Verificar, false).Guardar(http.Session, _reloj.GetUtcNow().UtcDateTime);
                var pagina = new MfaModel(codigos, Bloqueo(db), _reloj)
                {
                    PageContext = new PageContext { HttpContext = http },
                    TempData = new TempDataDictionary(http, new TempDataEnMemoria()),
                    Codigo = "000000"
                };
                return await pagina.OnPostAsync();
            });

            Assert.Equal(Permitidos, codigos.Comprobados);
            await AssertBloqueadaUnaVezAsync(cadena, idCuenta);
        });

        // ── Ayudas ────────────────────────────────────────────────────────────

        private static ApplicationDbContext Contexto(string cadena)
            => new(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(cadena).Options);

        private BloqueoDeCuentas Bloqueo(ApplicationDbContext db) => new(db, IdentidadDePrueba.Opciones(), _reloj, _auditoria);

        /// <summary>Una base desechable con la cuenta «ana», sin ningún intento todavía.</summary>
        private static async Task ConUnaCuentaAsync(Func<string, int, Task> prueba)
        {
            var nombre = await ServidorSqlDePrueba.CrearBaseAsync("intentos");
            try
            {
                var cadena = ServidorSqlDePrueba.Cadena(nombre);
                int idCuenta;
                await using (var db = Contexto(cadena))
                {
                    await db.Database.EnsureCreatedAsync();
                    idCuenta = IdentidadDePrueba.NuevaCuenta(db, "ana@prueba.local", usuario: "ana").IdCuenta;
                }
                await prueba(cadena, idCuenta);
            }
            finally
            {
                await ServidorSqlDePrueba.BorrarBaseAsync(nombre);
            }
        }

        private static async Task<T[]> ALaVezAsync<T>(Func<Task<T>> intento)
        {
            var salida = new TaskCompletionSource();
            var tareas = Enumerable.Range(0, Simultaneos).Select(_ => Task.Run(async () =>
            {
                await salida.Task;
                return await intento();
            })).ToArray();
            salida.SetResult();
            return await Task.WhenAll(tareas);
        }

        private async Task AssertBloqueadaUnaVezAsync(string cadena, int idCuenta)
        {
            await using var db = Contexto(cadena);
            Assert.NotNull(await Bloqueo(db).BloqueadaHastaAsync(idCuenta));
            Assert.Single(_auditoria.Eventos, e => e.Tipo == TiposDeEvento.SesionBloqueo);
        }

        private sealed class AuditoriaConcurrente : IAuditoriaDeSeguridad
        {
            public ConcurrentBag<EventoDeSeguridad> Eventos { get; } = new();
            public Task RegistrarAsync(EventoDeSeguridad evento, CancellationToken ct = default) { Eventos.Add(evento); return Task.CompletedTask; }
            public Task RegistrarEstrictoAsync(EventoDeSeguridad evento, CancellationToken ct = default) => RegistrarAsync(evento, ct);
        }

        /// <summary>Cuenta las claves que se llegan a comprobar; tarda un poco, como BCrypt, para que los intentos se solapen.</summary>
        private sealed class ClavesContadas : IPasswordService
        {
            private int _comprobadas;
            public int Comprobadas => _comprobadas;
            public string HashPassword(string password) => throw new NotSupportedException();
            public bool VerifyPassword(string password, string hashedPassword)
            {
                Interlocked.Increment(ref _comprobadas);
                Thread.Sleep(200);
                return false;
            }
        }

        /// <summary>Cuenta los códigos que se llegan a comprobar; ninguno vale.</summary>
        private sealed class CodigosContados : IServicioMfa
        {
            private int _comprobados;
            public int Comprobados => _comprobados;
            public async Task<bool> VerificarAsync(int idCuenta, string codigo, CancellationToken ct = default)
            {
                Interlocked.Increment(ref _comprobados);
                await Task.Delay(200, ct);
                return false;
            }
            public Task<bool> EstaActivaAsync(int idCuenta, CancellationToken ct = default) => Task.FromResult(true);
            public Task<EnrolamientoMfa> IniciarEnrolamientoAsync(int idCuenta, string correo, CancellationToken ct = default) => throw new NotSupportedException();
            public Task<IReadOnlyList<string>?> ConfirmarEnrolamientoAsync(int idCuenta, string codigo, CancellationToken ct = default) => throw new NotSupportedException();
            public Task DesactivarAsync(int idCuenta, string quien, CancellationToken ct = default) => throw new NotSupportedException();
        }

        private sealed class TempDataEnMemoria : ITempDataProvider
        {
            public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
            public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
        }
    }
}
