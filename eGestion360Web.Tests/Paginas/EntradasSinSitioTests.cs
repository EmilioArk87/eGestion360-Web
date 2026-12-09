using System.Net;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using eGestion360Web.Data;
using eGestion360Web.Models.Auditoria;
using eGestion360Web.Models.Plataforma;
using eGestion360Web.Pages;
using eGestion360Web.Services;
using eGestion360Web.Services.Auditoria;
using eGestion360Web.Services.Identidad;
using eGestion360Web.Services.Tenancy;
using eGestion360Web.Tests.Infra;
using eGestion360Web.Tests.Services.Identidad;

namespace eGestion360Web.Tests.Paginas
{
    /// <summary>
    /// La clave es correcta pero no hay dónde trabajar (ADR-030): la entrada deja <c>sesion.entrada</c> fallido con la cuenta y el motivo,
    /// y la persona ve lo mismo que antes. Se usa el servicio de auditoría real, para comprobar la fila que queda guardada.
    /// </summary>
    public class EntradasSinSitioTests : IDisposable
    {
        /// <summary>Una distinta en cada corrida: la prueba no necesita saber cuál es.</summary>
        private readonly string _correcta = "P-" + Guid.NewGuid().ToString("N");

        private sealed class TempDataEnMemoria : ITempDataProvider
        {
            public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
            public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
        }

        private readonly BaseDeDatosDePrueba _bd = new();
        private readonly RelojFijo _reloj = RelojFijo.PorDefecto();
        private readonly HttpContextAccessor _accesor = new();
        private readonly EphemeralDataProtectionProvider _proteccion = new();
        private readonly Microsoft.Extensions.Options.IOptions<OpcionesDeIdentidad> _opciones = IdentidadDePrueba.Opciones();
        private readonly ApplicationDbContext _db;
        private readonly ServiceProvider _ambitos;
        private readonly ServiceProvider _web;
        private IAuditoriaDeSeguridad _auditoria;

        public EntradasSinSitioTests()
        {
            _db = _bd.Crear();
            _ambitos = _bd.CrearProveedorDeAmbitos(_accesor);
            var servicios = new ServiceCollection();
            servicios.AddLogging();
            servicios.AddDataProtection();
            servicios.AddAuthentication(ReclamosDeIdentidad.Esquema).AddCookie(ReclamosDeIdentidad.Esquema, o => o.Cookie.Name = ".eg360.auth");
            _web = servicios.BuildServiceProvider();
            _auditoria = AuditoriaSobre(_ambitos);
        }

        public void Dispose()
        {
            _db.Dispose();
            _web.Dispose();
            _ambitos.Dispose();
            _bd.Dispose();
        }

        private DateTime Ahora => _reloj.GetUtcNow().UtcDateTime;

        private AuditoriaDeSeguridad AuditoriaSobre(ServiceProvider ambitos)
            => new(ambitos.GetRequiredService<IServiceScopeFactory>(), _accesor, NullLogger<AuditoriaDeSeguridad>.Instance, _reloj);

        /// <summary>Una petición anónima desde una dirección.</summary>
        private HttpContext Peticion(string direccion = "203.0.113.7")
        {
            var http = new DefaultHttpContext { Session = new SesionFalsa(), RequestServices = _web };
            http.Connection.RemoteIpAddress = IPAddress.Parse(direccion);
            _accesor.HttpContext = http;
            return http;
        }

        private List<AuditoriaPlataforma> Filas()
        {
            using var db = _bd.Crear();
            return db.AuditoriaPlataforma.AsNoTracking().OrderBy(a => a.IdEvento).ToList();
        }

        private DirectorioDeCuentas Directorio() => new(_db, IdentidadDePrueba.Tenant());

        private Autenticador ArmarAutenticador()
            => new(_db, Directorio(), new BloqueoDeCuentas(_db, _opciones, _reloj, _auditoria),
                new ServicioMfa(_db, _proteccion, _opciones, _reloj, _auditoria), new PasswordService(), _opciones,
                NullLogger<Autenticador>.Instance, _reloj, _auditoria);

        private T Preparar<T>(T pagina, HttpContext http) where T : PageModel
        {
            pagina.PageContext = new PageContext { HttpContext = http };
            pagina.TempData = new TempDataDictionary(http, new TempDataEnMemoria());
            return pagina;
        }

        private async Task<(IActionResult Resultado, LoginModel Pagina)> EntrarAsync(string usuario, string? otra = null, HttpContext? http = null)
        {
            var pagina = Preparar(new LoginModel(ArmarAutenticador(), Directorio(), NullLogger<LoginModel>.Instance, _reloj), http ?? Peticion());
            (pagina.Username, pagina.Password) = (usuario, otra ?? _correcta);
            return (await pagina.OnPostAsync(), pagina);
        }

        private SeleccionarContextoModel PaginaContexto(HttpContext http)
            => Preparar(new SeleccionarContextoModel(_db, Directorio(), ArmarAutenticador(), _reloj), http);

        private HttpContext EntradaLista(Cuenta cuenta)
        {
            var http = Peticion();
            new EntradaEnCurso(cuenta.IdCuenta, cuenta.NombreUsuario!, ExigenciaDeMfa.NoRequerida, false).Guardar(http.Session, Ahora);
            return http;
        }

        private static string Mensaje(PageModel pagina) => Assert.Single(Assert.Single(pagina.ModelState.Values).Errors).ErrorMessage;

        private static string Destino(IActionResult resultado) => Assert.IsType<RedirectToPageResult>(resultado).PageName!;

        private static AuditoriaPlataforma AssertFila(AuditoriaPlataforma fila, Cuenta cuenta, string motivo)
        {
            Assert.Equal(TiposDeEvento.SesionEntrada, fila.Tipo);
            Assert.Equal(ResultadosDeEvento.Fallo, fila.Resultado);
            Assert.Equal(cuenta.IdCuenta, fila.IdCuenta);
            Assert.StartsWith($"{{\"motivo\":\"{motivo}\"", fila.Detalle);
            Assert.Null(fila.IdTenant);
            Assert.Null(fila.IdEmpresa);
            return fila;
        }

        // ── Al probar la clave ────────────────────────────────────────────────

        [Theory]
        [InlineData("sin_membresia")]
        [InlineData("acceso_suspendido")]
        [InlineData("membresia_suspendida")]
        [InlineData("suscriptor_cancelado")]
        [InlineData("empresa_inactiva")]
        public async Task La_clave_correcta_sin_ningun_sitio_deja_el_fallo_sin_acceso_y_el_mismo_mensaje(string caso)
        {
            var cuenta = IdentidadDePrueba.NuevaCuenta(_db, "ana@prueba.local", _correcta, usuario: "ana");
            if (caso != "sin_membresia")
            {
                var persona = IdentidadDePrueba.NuevaPersona(_db, DatosBase.EmpresaA);
                var membresia = IdentidadDePrueba.NuevaMembresia(_db, cuenta, DatosBase.TenantA, persona,
                    caso == "membresia_suspendida" ? EstadoMembresia.Suspendida : EstadoMembresia.Activa);
                IdentidadDePrueba.NuevoAcceso(_db, membresia, DatosBase.EmpresaA, activo: caso != "acceso_suspendido");
                if (caso == "suscriptor_cancelado") _db.Tenants.Single(t => t.IdTenant == DatosBase.TenantA).Estado = EstadoTenant.Cancelado;
                if (caso == "empresa_inactiva") _db.Empresas.Single(e => e.IdEmpresa == DatosBase.EmpresaA).Activa = false;
                _db.SaveChanges();
            }

            var (resultado, pagina) = await EntrarAsync("ana");

            Assert.IsType<PageResult>(resultado);
            Assert.Equal(LoginModel.MensajeSinAcceso, Mensaje(pagina));
            Assert.Null(EntradaEnCurso.Leer(pagina.HttpContext.Session, Ahora));
            var fila = AssertFila(Assert.Single(Filas()), cuenta, "sin_acceso");
            Assert.Equal("ana", fila.Usuario);
            Assert.False(fila.EsOperador);
            Assert.Equal("203.0.113.7", fila.Ip);
            Assert.DoesNotContain(_correcta, fila.Detalle);
        }

        [Fact]
        public async Task El_acceso_sin_persona_vinculada_deja_el_fallo_sin_persona()
        {
            var cuenta = IdentidadDePrueba.NuevaCuenta(_db, "ana@prueba.local", _correcta, usuario: "ana");
            var membresia = IdentidadDePrueba.NuevaMembresia(_db, cuenta, DatosBase.TenantA, null);
            IdentidadDePrueba.NuevoAcceso(_db, membresia, DatosBase.EmpresaA);

            var (_, pagina) = await EntrarAsync("ana");

            Assert.Equal(LoginModel.MensajeSinPersona, Mensaje(pagina));
            AssertFila(Assert.Single(Filas()), cuenta, "sin_persona");
        }

        [Fact]
        public async Task Una_cuenta_sin_nombre_de_usuario_queda_con_el_correo_enmascarado()
        {
            var cuenta = IdentidadDePrueba.NuevaCuenta(_db, "maria.lopez@empresa.hn", _correcta);

            await EntrarAsync("maria.lopez@empresa.hn");

            Assert.Equal("ma***@e***.hn", AssertFila(Assert.Single(Filas()), cuenta, "sin_acceso").Usuario);
        }

        [Fact]
        public async Task Sin_la_clave_correcta_la_cuenta_sin_sitio_se_registra_como_cualquier_clave_equivocada()
        {
            var cuenta = IdentidadDePrueba.NuevaCuenta(_db, "ana@prueba.local", _correcta, usuario: "ana");

            var (_, pagina) = await EntrarAsync("ana", "no-es-esa");

            Assert.Equal(LoginModel.MensajeIncorrectas, Mensaje(pagina));
            AssertFila(Assert.Single(Filas()), cuenta, "clave_incorrecta");
        }

        [Fact]
        public async Task Quien_tiene_donde_trabajar_no_deja_ningun_fallo()
        {
            IdentidadDePrueba.CuentaDeEmpresa(_db, "ana@prueba.local", _correcta, usuario: "ana");
            IdentidadDePrueba.NuevaCuenta(_db, "op@prueba.local", _correcta, usuario: "op", operador: true);   // sin empresa: tiene la plataforma

            Assert.Equal("/SeleccionarContexto", Destino((await EntrarAsync("ana")).Resultado));
            Assert.Equal("/MfaAlta", Destino((await EntrarAsync("op")).Resultado));

            Assert.Empty(Filas());
        }

        [Fact]
        public async Task Insistir_deja_una_fila_por_cuenta_direccion_y_hora_con_los_omitidos()
        {
            var ana = IdentidadDePrueba.NuevaCuenta(_db, "ana@prueba.local", _correcta, usuario: "ana");
            var luis = IdentidadDePrueba.NuevaCuenta(_db, "luis@prueba.local", _correcta, usuario: "luis");

            for (var i = 0; i < 8; i++) await EntrarAsync("ana");
            Assert.Single(Filas());

            await EntrarAsync("luis");                                          // otra cuenta tras la misma dirección: no se tapa
            await EntrarAsync("ana", http: Peticion("203.0.113.99"));           // la misma cuenta desde otra dirección
            Assert.Equal(new int?[] { ana.IdCuenta, luis.IdCuenta, ana.IdCuenta }, Filas().Select(f => f.IdCuenta));

            _reloj.Avanzar(TimeSpan.FromHours(1));
            await EntrarAsync("ana");

            var ultima = AssertFila(Filas()[^1], ana, "sin_acceso");
            Assert.Equal(4, Filas().Count);
            Assert.Contains("\"omitidos_antes\":7", ultima.Detalle);
        }

        [Fact]
        public async Task Si_la_auditoria_falla_la_persona_ve_lo_mismo()
        {
            IdentidadDePrueba.NuevaCuenta(_db, "ana@prueba.local", _correcta, usuario: "ana");
            var roto = new ServiceCollection();
            roto.AddScoped<TenantContext>(_ => new TenantContext(_accesor));
            roto.AddScoped<ApplicationDbContext>(_ => throw new InvalidOperationException("base caída"));
            await using var proveedorRoto = roto.BuildServiceProvider();
            _auditoria = AuditoriaSobre(proveedorRoto);

            var (resultado, pagina) = await EntrarAsync("ana");

            Assert.IsType<PageResult>(resultado);
            Assert.Equal(LoginModel.MensajeSinAcceso, Mensaje(pagina));
            Assert.Empty(Filas());
        }

        // ── Al elegir el sitio ────────────────────────────────────────────────

        [Fact]
        public async Task Perder_el_acceso_antes_de_elegir_el_sitio_deja_el_fallo_y_vuelve_al_inicio_de_sesion()
        {
            var (cuenta, _, acceso) = IdentidadDePrueba.CuentaDeEmpresa(_db, "ana@prueba.local", _correcta, usuario: "ana");
            var http = EntradaLista(cuenta);
            acceso.Activo = false;
            _db.SaveChanges();

            Assert.Equal("/Login", Destino(await PaginaContexto(http).OnGetAsync()));

            Assert.False(AuthHelper.HayCuenta(http));
            AssertFila(Assert.Single(Filas()), cuenta, "sin_acceso");
        }

        [Fact]
        public async Task Enviar_la_eleccion_sin_ningun_sitio_deja_el_fallo_y_el_mismo_error_de_la_lista()
        {
            var (cuenta, membresia, _) = IdentidadDePrueba.CuentaDeEmpresa(_db, "ana@prueba.local", _correcta, usuario: "ana");
            var http = EntradaLista(cuenta);
            membresia.IdPersona = null;
            _db.SaveChanges();
            var pagina = PaginaContexto(http);
            pagina.Clave = ContextoDeAcceso.ClaveDe(membresia.IdMembresia, DatosBase.EmpresaA);

            Assert.IsType<PageResult>(await pagina.OnPostAsync());

            Assert.Equal("Elige uno de los sitios de la lista.", Mensaje(pagina));
            Assert.False(AuthHelper.HayCuenta(http));
            AssertFila(Assert.Single(Filas()), cuenta, "sin_persona");
        }

        [Fact]
        public async Task Una_cuenta_que_se_desactiva_antes_de_elegir_el_sitio_deja_el_fallo_con_su_estado()
        {
            var (cuenta, _, _) = IdentidadDePrueba.CuentaDeEmpresa(_db, "ana@prueba.local", _correcta, usuario: "ana");
            var http = EntradaLista(cuenta);
            cuenta.Estado = EstadoCuenta.Inactiva;
            _db.SaveChanges();

            Assert.Equal("/Login", Destino(await PaginaContexto(http).OnGetAsync()));

            Assert.Null(EntradaEnCurso.Leer(http.Session, Ahora));
            AssertFila(Assert.Single(Filas()), cuenta, "cuenta_inactiva");
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Con_la_sesion_ya_iniciada_quedarse_sin_sitios_no_es_una_entrada_y_no_se_registra(bool cuentaActiva)
        {
            var (cuenta, membresia, acceso) = IdentidadDePrueba.CuentaDeEmpresa(_db, "ana@prueba.local", _correcta, usuario: "ana");
            var http = SesionFalsa.ConIdentidad(DatosDeIdentidadDePrueba.Empresa() with
            {
                IdCuenta = cuenta.IdCuenta, IdMembresia = membresia.IdMembresia
            });
            http.RequestServices = _web;
            _accesor.HttpContext = http;
            if (cuentaActiva) acceso.Activo = false;
            else cuenta.Estado = EstadoCuenta.Inactiva;
            _db.SaveChanges();

            Assert.Equal("/Login", Destino(await PaginaContexto(http).OnGetAsync()));

            Assert.Empty(Filas());
        }
    }
}
