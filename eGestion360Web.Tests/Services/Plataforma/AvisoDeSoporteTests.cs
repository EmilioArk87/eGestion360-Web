using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using eGestion360Web.Data;
using eGestion360Web.Models.Plataforma;
using eGestion360Web.Services.Plataforma;
using eGestion360Web.Services.Tenancy;
using eGestion360Web.Tests.Infra;

namespace eGestion360Web.Tests.Services.Plataforma
{
    /// <summary>
    /// F1.9c (ADR-032, D83): el aviso de una entrada de soporte escribe a quienes administran ese suscriptor y a nadie más, sin fallar
    /// nunca. Con la política de aislamiento encendida lo prueba <c>SoporteConRlsSqlServerTests</c>.
    /// </summary>
    public class AvisoDeSoporteTests : IDisposable
    {
        private readonly BaseDeDatosDePrueba _bd = new();
        private readonly CorreoEspia _correo = new();
        private readonly TenantContext _tenant = new(new HttpContextAccessor());
        private int _operador;

        public AvisoDeSoporteTests()
        {
            using var db = _bd.Crear();
            Cuenta(db, "admin.b@cliente.hn", DatosBase.TenantB, DatosBase.EmpresaB, "empresa_admin");
            Cuenta(db, "usuario.b@cliente.hn", DatosBase.TenantB, DatosBase.EmpresaB, "empresa_user");
            Cuenta(db, "baja.b@cliente.hn", DatosBase.TenantB, DatosBase.EmpresaB, "empresa_admin", accesoActivo: false);
            Cuenta(db, "suspendida.b@cliente.hn", DatosBase.TenantB, DatosBase.EmpresaB, "empresa_admin", membresia: EstadoMembresia.Suspendida);
            Cuenta(db, "inactiva.b@cliente.hn", DatosBase.TenantB, DatosBase.EmpresaB, "empresa_admin", cuenta: EstadoCuenta.Inactiva);
            Cuenta(db, "admin.a@interno.hn", DatosBase.TenantA, DatosBase.EmpresaA, "empresa_admin");
            _operador = Cuenta(db, "operador@sip.hn", DatosBase.TenantB, DatosBase.EmpresaB, "empresa_admin");
            _tenant.FijarPlataforma();   // como la pantalla de soporte
        }

        public void Dispose() => _bd.Dispose();

        private static int Cuenta(ApplicationDbContext db, string correo, int idTenant, int idEmpresa, string rol, bool accesoActivo = true,
            string membresia = EstadoMembresia.Activa, string cuenta = EstadoCuenta.Activa)
        {
            var ahora = new DateTime(2026, 9, 30, 12, 0, 0, DateTimeKind.Utc);
            var c = new Cuenta { UidPublico = Guid.NewGuid(), Correo = correo, NombreUsuario = correo, HashClave = "x", Estado = cuenta, CreadoPor = "pruebas", FechaCreacion = ahora };
            db.Cuentas.Add(c);
            db.SaveChanges();
            var m = new Membresia { IdCuenta = c.IdCuenta, IdTenant = idTenant, Estado = membresia, FechaEstado = ahora, CreadoPor = "pruebas", FechaCreacion = ahora };
            db.Membresias.Add(m);
            db.SaveChanges();
            db.AccesosEmpresa.Add(new AccesoEmpresa
            {
                IdTenant = idTenant, IdMembresia = m.IdMembresia, IdEmpresa = idEmpresa, RolLegado = rol, EsPrincipal = true, Activo = accesoActivo,
                CreadoPor = "pruebas", FechaCreacion = ahora,
            });
            db.SaveChanges();
            return c.IdCuenta;
        }

        private async Task<ResultadoDeAviso> Avisar(string motivo = "Revisar un reporte")
        {
            await using var db = _bd.Crear();
            return await new AvisoDeSoporte(db, _correo, NullLogger<AvisoDeSoporte>.Instance, _tenant).AvisarEntradaAsync(
                new EntradaDeSoporte(DatosBase.TenantB, "Cliente <b>B</b>", motivo, 240, new DateTime(2026, 10, 1, 18, 5, 0, DateTimeKind.Utc), _operador));
        }

        [Fact]
        public async Task Escribe_solo_a_los_administradores_activos_de_ese_suscriptor_menos_a_quien_entra()
        {
            var r = await Avisar();

            Assert.Equal(new ResultadoDeAviso(1, 1), r);
            Assert.Equal("admin.b@cliente.hn", Assert.Single(_correo.Enviados).Para);
        }

        [Fact]
        public async Task El_correo_dice_cuando_cuanto_y_por_que_con_el_texto_escapado()
        {
            await Avisar("Revisar <script>alert(1)</script> & más");

            var (_, asunto, html) = Assert.Single(_correo.Enviados);
            Assert.Contains("soporte", asunto, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("01/10/2026 12:05", html);   // hora de Honduras
            Assert.Contains("4 horas", html);
            Assert.Contains("Revisar &lt;script&gt;alert(1)&lt;/script&gt; &amp; m", html);
            Assert.Contains("Cliente &lt;b&gt;B&lt;/b&gt;", html);
            Assert.DoesNotContain("<script>", html);
        }

        [Fact]
        public async Task La_peticion_vuelve_a_su_ambito_despues_de_leer_los_accesos()
        {
            await Avisar();

            Assert.True(_tenant.EsPlataforma);
            Assert.Null(_tenant.IdTenant);
        }

        [Fact]
        public async Task Si_el_correo_no_sale_se_cuenta_sin_fallar()
        {
            _correo.Responde = false;

            Assert.Equal(new ResultadoDeAviso(1, 0), await Avisar());
        }

        [Fact]
        public async Task Si_no_se_pueden_leer_los_destinatarios_lo_dice_sin_fallar()
        {
            await using var db = _bd.Crear();
            await db.DisposeAsync();

            var r = await new AvisoDeSoporte(db, _correo, NullLogger<AvisoDeSoporte>.Instance, _tenant).AvisarEntradaAsync(
                new EntradaDeSoporte(DatosBase.TenantB, "B", "m", 60, DateTime.UtcNow, null));

            Assert.Equal(new ResultadoDeAviso(-1, 0), r);
            Assert.True(_tenant.EsPlataforma);
        }
    }
}
