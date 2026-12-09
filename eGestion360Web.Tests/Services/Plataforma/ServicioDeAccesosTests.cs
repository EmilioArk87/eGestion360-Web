using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using eGestion360Web.Data;
using eGestion360Web.Models;
using eGestion360Web.Models.Plataforma;
using eGestion360Web.Services.Auditoria;
using eGestion360Web.Services.Derechos;
using eGestion360Web.Services.Identidad;
using eGestion360Web.Services.Personas;
using eGestion360Web.Services.Plataforma;
using eGestion360Web.Services.Tenancy;
using eGestion360Web.Tests.Infra;

namespace eGestion360Web.Tests.Services.Plataforma
{
    /// <summary>
    /// F1.9d (ADR-032, D85 a D88): los accesos de las personas desde la consola, con los servicios reales de personas, cuentas y derechos y el
    /// interceptor de auditoría, sobre SQLite: qué se lista y por qué alguien no entra, suspender y quitar la suspensión, dar acceso y el tope
    /// de usuarios. La política de aislamiento de la base la prueba <c>AccesosConRlsSqlServerTests</c>.
    /// </summary>
    public class ServicioDeAccesosTests : IDisposable
    {
        private const int B = DatosBase.TenantB;
        private const string Codigo = "TENANT_B";
        private static readonly QuienOperaUsuarios Operador = new(true, null, "operador.pruebas");

        private sealed class ValidadorEspia : IValidadorDeIdentidad
        {
            public List<int> Invalidadas { get; } = new();
            public Task<ResultadoDeValidacion> ValidarAsync(ClaimsPrincipal principal, CancellationToken ct = default) => Task.FromResult(ResultadoDeValidacion.SinCambios);
            public void Invalidar(int idCuenta) => Invalidadas.Add(idCuenta);
        }

        private readonly BaseDeDatosDePrueba _bd = new();
        private readonly RelojFijo _reloj = RelojFijo.PorDefecto();
        private readonly ValidadorEspia _validador = new();
        private readonly ContextoAuditoriaFijo _quien = new()
        {
            Usuario = "operador.pruebas", IdCuenta = 1, IdCorrelacion = "corr-accesos", EsOperador = true, Ip = "198.51.100.7",
        };
        private readonly AltaDePrueba.Planes _planes;

        public ServicioDeAccesosTests()
        {
            using var db = _bd.Crear();
            _planes = AltaDePrueba.Sembrar(db);
        }

        public void Dispose() => _bd.Dispose();

        // ── Armado ──────────────────────────────────────────────────────────

        /// <summary>El servicio como lo arma la aplicación: en la consola, en ámbito de plataforma, con un contexto que sigue al tenant.</summary>
        private async Task<T> Con<T>(Func<ServicioDeAccesos, TenantContext, Task<T>> accion)
        {
            var tenant = IdentidadDePrueba.Tenant();
            tenant.FijarPlataforma();
            await using var db = _bd.CrearConContexto(tenant,
                new AuditoriaCambiosInterceptor(_quien, new ConstructorDeEventosDeAdministracion(_quien, _bd.Resolvedor, _reloj)));
            var servicio = new ServicioDeAccesos(db, new DerechosDeUso(db, new MemoryCache(new MemoryCacheOptions()), _reloj),
                new DirectorioDeCuentas(db, tenant),
                new UsuarioPersonaService(db, new PersonaValidacionService(db, Options.Create(new PersonaValidacionOptions()), _reloj),
                    Options.Create(new PlataformaOptions { IdEmpresaPropia = DatosBase.EmpresaA }), _reloj, NullLogger<UsuarioPersonaService>.Instance),
                _validador, _quien, NullLogger<ServicioDeAccesos>.Instance, tenant, _reloj);

            var resultado = await accion(servicio, tenant);

            // La petición vuelve a su ámbito: la consola sigue en la plataforma.
            Assert.True(tenant.EsPlataforma);
            Assert.Null(tenant.IdTenant);
            return resultado;
        }

        private Task<AccesosDeSuscriptor?> Listar(int idTenant = B) => Con((s, _) => s.ListarAsync(idTenant));

        private Task<ResultadoDeAcceso> Suspender(int idMembresia, string? motivo = "Salió de la empresa", string? codigo = Codigo,
            QuienOperaUsuarios? quien = null, int idTenant = B)
            => Con((s, _) => s.SuspenderAsync(new CambioDeAcceso(idTenant, idMembresia, motivo, codigo), quien ?? Operador));

        private Task<ResultadoDeAcceso> Reactivar(int idMembresia, string? motivo = "Volvió", string? codigo = Codigo)
            => Con((s, _) => s.ReactivarAsync(new CambioDeAcceso(B, idMembresia, motivo, codigo), Operador));

        private static ConcesionDeAcceso Pedido(string cuenta, int? idPersona = null, PersonaDatosInput? datos = null, bool admin = true,
            int? idRol = null, int idEmpresa = DatosBase.EmpresaB, bool otra = false, string? codigo = Codigo, int idTenant = B)
            => new(idTenant, cuenta, idEmpresa, admin, idRol, idPersona, datos, otra, "Apoyo contable", codigo);

        private Task<ResultadoDeAcceso> Conceder(ConcesionDeAcceso pedido, QuienOperaUsuarios? quien = null)
            => Con((s, _) => s.ConcederAsync(pedido, quien ?? Operador));

        private static PersonaDatosInput Datos(string documento = "0801199012345", string nombre = "Ana", string apellido = "Martínez") => new()
        {
            PrimerNombre = nombre, PrimerApellido = apellido, TipoDocumento = "DNI", Documento = documento, PaisEmisor = "HN",
            FechaNacimiento = new DateOnly(1990, 5, 14),
        };

        private (Cuenta Cuenta, Membresia Membresia) CuentaDeB(string correo, string rol = "empresa_user", bool operador = false)
        {
            using var db = _bd.Crear();
            var (cuenta, membresia, _) = IdentidadDePrueba.CuentaDeEmpresa(db, correo, idEmpresa: DatosBase.EmpresaB, rolLegado: rol, usuario: correo.Split('@')[0]);
            if (operador)
            {
                cuenta.EsOperador = true;
                db.SaveChanges();
            }
            return (cuenta, membresia);
        }

        /// <summary>Una cuenta que trabaja en el otro suscriptor y no tiene nada en el B.</summary>
        private Cuenta CuentaDeFuera(string correo = "contadora@fuera.hn", bool operador = false, string estado = EstadoCuenta.Activa)
        {
            using var db = _bd.Crear();
            return IdentidadDePrueba.NuevaCuenta(db, correo, usuario: correo.Split('@')[0], operador: operador, estado: estado);
        }

        private int PersonaDeB(string nombre = "Rosa", string apellido = "Mejía")
        {
            using var db = _bd.Crear();
            return IdentidadDePrueba.NuevaPersona(db, DatosBase.EmpresaB, nombre, apellido);
        }

        private void PonerPlan(int idPlanVersion)
        {
            using var db = _bd.Crear();
            db.TenantPlanes.Add(new TenantPlan
            {
                IdTenant = B, IdPlanVersion = idPlanVersion, VigenteDesde = _reloj.GetUtcNow().UtcDateTime.AddDays(-1), CreadoPor = "pruebas",
                FechaCreacion = _reloj.GetUtcNow().UtcDateTime,
            });
            db.SaveChanges();
        }

        private void EstadoDelSuscriptor(string estado)
        {
            using var db = _bd.Crear();
            db.Tenants.Single(t => t.IdTenant == B).Estado = estado;
            db.SaveChanges();
        }

        private Membresia Leer(int idMembresia)
        {
            using var db = _bd.Crear();
            return db.Membresias.AsNoTracking().Single(m => m.IdMembresia == idMembresia);
        }

        private int[] Conteos()
        {
            using var db = _bd.Crear();
            return new[]
            {
                db.Membresias.Count(), db.AccesosEmpresa.Count(), db.Personas.Count(), db.PersonaEmpresas.Count(), db.AuditoriaSeguridad.Count(),
                db.AuditoriaPlataforma.Count(), db.BitacoraCambios.Count(),
            };
        }

        private static string Errores(ResultadoDeAcceso r) => string.Join(" | ", r.Errores);

        private async Task<IReadOnlyList<ContextoDeAcceso>> SitiosDe(Cuenta cuenta)
        {
            var tenant = IdentidadDePrueba.Tenant();
            await using var db = _bd.CrearConContexto(tenant);
            return (await new DirectorioDeCuentas(db, tenant).ContextosAsync(cuenta)).Contextos;
        }

        // ── Listar ──────────────────────────────────────────────────────────

        [Fact]
        public async Task La_lista_dice_quien_entra_y_por_que_no_entra_cada_uno()
        {
            var (admin, _) = CuentaDeB("jefa@b.hn", "empresa_admin");
            var (inactiva, _) = CuentaDeB("inactiva@b.hn");
            var (sinPersona, membresiaSinPersona) = CuentaDeB("sinpersona@b.hn");
            var (sinAcceso, membresiaSinAcceso) = CuentaDeB("sinacceso@b.hn");
            using (var db = _bd.Crear())
            {
                db.Cuentas.Single(c => c.IdCuenta == inactiva.IdCuenta).Estado = EstadoCuenta.Inactiva;
                db.Membresias.Single(m => m.IdMembresia == membresiaSinPersona.IdMembresia).IdPersona = null;
                db.AccesosEmpresa.Single(a => a.IdMembresia == membresiaSinAcceso.IdMembresia).Activo = false;
                db.SaveChanges();
            }
            IdentidadDePrueba.CuentaDeEmpresa(_bd.Crear(), "de.a@a.hn", idEmpresa: DatosBase.EmpresaA, usuario: "de.a");

            var lista = (await Listar())!;

            Assert.Equal(Codigo, lista.Codigo);
            Assert.Equal(new[] { "inactiva", "jefa", "sinacceso", "sinpersona" }, lista.Accesos.Select(a => a.Cuenta).Order());   // nadie del otro
            AccesoDeSuscriptor De(Cuenta c) => lista.Accesos.Single(a => a.IdCuenta == c.IdCuenta);

            Assert.True(De(admin).PuedeEntrar);
            Assert.True(De(admin).UltimoAdministrador);
            Assert.Equal("Administra la empresa", Assert.Single(De(admin).Empresas).Rol);
            Assert.NotNull(De(admin).Persona);
            Assert.Equal(new[] { "La cuenta está inactiva." }, De(inactiva).Impedimentos);
            Assert.Equal(new[] { "No tiene una persona registrada." }, De(sinPersona).Impedimentos);
            Assert.Null(De(sinPersona).Persona);
            Assert.Equal(new[] { "No tiene acceso encendido a una empresa activa." }, De(sinAcceso).Impedimentos);
            Assert.Null(await Listar(999));
        }

        [Fact]
        public async Task La_lista_enlaza_el_usuario_de_la_cuenta_en_el_suscriptor_y_dice_si_esta_inactivo()
        {
            int idUsuario;
            using (var db = _bd.Crear())
            {
                var persona = IdentidadDePrueba.NuevaPersona(db, DatosBase.EmpresaB, "Luis", "Paz");
                var usuario = new User
                {
                    Username = "luis.paz", Email = "luis@b.hn", Password = IdentidadDePrueba.Hash("Clave-Segura-1"), Role = "empresa_user",
                    EmpresaId = DatosBase.EmpresaB, PersonaId = persona, IsActive = false,
                };
                db.Users.Add(usuario);
                db.SaveChanges();
                idUsuario = usuario.Id;
                var cuenta = IdentidadDePrueba.NuevaCuenta(db, "luis@b.hn", usuario: "luis.paz", idUserLegado: idUsuario, estado: EstadoCuenta.Inactiva);
                var membresia = IdentidadDePrueba.NuevaMembresia(db, cuenta, B, persona, EstadoMembresia.Suspendida);
                IdentidadDePrueba.NuevoAcceso(db, membresia, DatosBase.EmpresaB, activo: false);
            }

            var acceso = Assert.Single((await Listar())!.Accesos);

            Assert.Equal(idUsuario, acceso.IdUsuario);
            Assert.Contains("Su usuario está inactivo.", acceso.Impedimentos);
            Assert.Contains("La cuenta está inactiva.", acceso.Impedimentos);
        }

        // ── Suspender ───────────────────────────────────────────────────────

        [Fact]
        public async Task Suspender_deja_la_marca_la_auditoria_en_las_dos_tablas_y_saca_a_la_persona()
        {
            CuentaDeB("jefa@b.hn", "empresa_admin");
            var (cuenta, membresia) = CuentaDeB("pedro@b.hn");
            Assert.Single(await SitiosDe(cuenta));

            var r = await Suspender(membresia.IdMembresia, "Salió; escribía a pedro@b.hn");

            Assert.True(r.Ok, Errores(r));
            var guardada = Leer(membresia.IdMembresia);
            Assert.Equal(EstadoMembresia.Suspendida, guardada.Estado);
            Assert.Equal(_reloj.GetUtcNow().UtcDateTime, guardada.SuspendidaPlataformaEn);
            Assert.StartsWith("Salió", guardada.MotivoSuspensionPlataforma);
            Assert.Empty(await SitiosDe(cuenta));
            Assert.Contains(cuenta.IdCuenta, _validador.Invalidadas);

            using var db = _bd.Crear();
            var delSuscriptor = Assert.Single(db.AuditoriaSeguridad.Where(a => a.Tipo == TiposDeEvento.AccesoSuspendido));
            Assert.Equal(B, delSuscriptor.IdTenant);
            var dePlataforma = Assert.Single(db.AuditoriaPlataforma.Where(a => a.Tipo == TiposDeEvento.AccesoSuspendido));
            Assert.Equal(B, dePlataforma.IdTenant);
            Assert.DoesNotContain("pedro@b.hn", delSuscriptor.Detalle);   // los correos van enmascarados
            Assert.DoesNotContain("pedro@b.hn", dePlataforma.Detalle);

            var lista = (await Listar())!;
            var fila = lista.Accesos.Single(a => a.IdMembresia == membresia.IdMembresia);
            Assert.Contains("Está suspendida desde la consola.", fila.Impedimentos);
            Assert.NotNull(fila.SuspendidaPorLaConsola);
        }

        [Fact]
        public async Task Guardar_el_usuario_no_reactiva_lo_que_suspendio_la_consola()
        {
            CuentaDeB("jefa@b.hn", "empresa_admin");
            int idUsuario;
            using (var db = _bd.Crear())
            {
                var usuario = new User
                {
                    Username = "marta", Email = "marta@b.hn", Password = IdentidadDePrueba.Hash("Clave-Segura-1"), Role = "empresa_user",
                    EmpresaId = DatosBase.EmpresaB, PersonaId = IdentidadDePrueba.NuevaPersona(db, DatosBase.EmpresaB, "Marta", "Rivas"), IsActive = true,
                };
                db.Users.Add(usuario);
                db.SaveChanges();
                idUsuario = usuario.Id;
            }
            async Task Sincronizar()
            {
                var tenant = IdentidadDePrueba.Tenant();
                tenant.Fijar(B, DatosBase.EmpresaB);
                await using var db = _bd.CrearConContexto(tenant);
                await new SincronizadorDeCuentas(db, tenant, _validador, _bd.Resolvedor, NullLogger<SincronizadorDeCuentas>.Instance, _reloj)
                    .SincronizarAsync(idUsuario);
            }
            await Sincronizar();
            int idMembresia;
            using (var db = _bd.Crear()) idMembresia = db.Membresias.Single(m => m.IdCuenta == db.Cuentas.Single(c => c.IdUserLegado == idUsuario).IdCuenta).IdMembresia;

            Assert.True((await Suspender(idMembresia)).Ok);
            await Sincronizar();

            Assert.Equal(EstadoMembresia.Suspendida, Leer(idMembresia).Estado);
            Assert.NotNull(Leer(idMembresia).SuspendidaPlataformaEn);

            Assert.True((await Reactivar(idMembresia)).Ok);
            await Sincronizar();
            Assert.Equal(EstadoMembresia.Activa, Leer(idMembresia).Estado);
        }

        [Fact]
        public async Task Suspender_se_rechaza_sin_cambiar_nada()
        {
            CuentaDeB("jefa@b.hn", "empresa_admin");
            var (_, membresia) = CuentaDeB("pedro@b.hn");
            var (_, deA, _) = IdentidadDePrueba.CuentaDeEmpresa(_bd.Crear(), "de.a@a.hn", idEmpresa: DatosBase.EmpresaA, usuario: "de.a");
            var antes = Conteos();

            Assert.False((await Suspender(membresia.IdMembresia, motivo: " ")).Ok);
            Assert.False((await Suspender(membresia.IdMembresia, codigo: "OTRO")).Ok);
            Assert.False((await Suspender(membresia.IdMembresia, motivo: new string('x', 301))).Ok);
            Assert.False((await Suspender(membresia.IdMembresia, quien: new QuienOperaUsuarios(false, DatosBase.EmpresaB, "jefa"))).Ok);
            Assert.False((await Suspender(deA.IdMembresia)).Ok);                       // de otro suscriptor
            Assert.False((await Suspender(membresia.IdMembresia, idTenant: 999)).Ok);

            Assert.Equal(antes, Conteos());
            Assert.Equal(EstadoMembresia.Activa, Leer(membresia.IdMembresia).Estado);
            Assert.Equal(EstadoMembresia.Activa, Leer(deA.IdMembresia).Estado);

            Assert.True((await Suspender(membresia.IdMembresia)).Ok);
            Assert.Contains("ya la tiene suspendida", Errores(await Suspender(membresia.IdMembresia)));

            EstadoDelSuscriptor(EstadoTenant.Cancelado);
            Assert.Contains("cancelado", Errores(await Reactivar(membresia.IdMembresia)));
        }

        [Fact]
        public async Task No_se_suspende_a_la_unica_persona_que_administra_y_el_operador_no_cuenta()
        {
            var (_, jefa) = CuentaDeB("jefa@b.hn", "empresa_admin");
            var (_, operador) = CuentaDeB("soporte@plataforma.hn", "empresa_admin", operador: true);

            var r = await Suspender(jefa.IdMembresia);

            Assert.False(r.Ok);
            Assert.Contains("administra", Errores(r));
            Assert.Equal(EstadoMembresia.Activa, Leer(jefa.IdMembresia).Estado);

            // El operador sí se puede suspender: no es quien administra al cliente.
            Assert.True((await Suspender(operador.IdMembresia)).Ok);

            // Con otra administradora, la primera ya se puede suspender; la que queda, no.
            var (_, otra) = CuentaDeB("otra@b.hn", "empresa_admin");
            Assert.True((await Suspender(jefa.IdMembresia)).Ok);
            Assert.False((await Suspender(otra.IdMembresia)).Ok);
        }

        // ── Quitar la suspensión ────────────────────────────────────────────

        [Fact]
        public async Task Quitar_la_suspension_vuelve_a_dejar_entrar_y_queda_en_la_auditoria()
        {
            CuentaDeB("jefa@b.hn", "empresa_admin");
            var (cuenta, membresia) = CuentaDeB("pedro@b.hn");
            Assert.True((await Suspender(membresia.IdMembresia)).Ok);

            var r = await Reactivar(membresia.IdMembresia);

            Assert.True(r.Ok, Errores(r));
            Assert.Null(r.Aviso);
            var guardada = Leer(membresia.IdMembresia);
            Assert.Equal(EstadoMembresia.Activa, guardada.Estado);
            Assert.Null(guardada.SuspendidaPlataformaEn);
            Assert.Null(guardada.MotivoSuspensionPlataforma);
            Assert.Single(await SitiosDe(cuenta));
            using var db = _bd.Crear();
            Assert.Single(db.AuditoriaSeguridad.Where(a => a.Tipo == TiposDeEvento.AccesoReactivado));
            Assert.Single(db.AuditoriaPlataforma.Where(a => a.Tipo == TiposDeEvento.AccesoReactivado));
            Assert.Contains("no la tiene suspendida", Errores(await Reactivar(membresia.IdMembresia)));
        }

        [Fact]
        public async Task Si_ademas_le_falta_la_persona_queda_suspendida_y_se_avisa()
        {
            CuentaDeB("jefa@b.hn", "empresa_admin");
            var (_, membresia) = CuentaDeB("pedro@b.hn");
            Assert.True((await Suspender(membresia.IdMembresia)).Ok);
            using (var db = _bd.Crear())
            {
                db.Membresias.Single(m => m.IdMembresia == membresia.IdMembresia).IdPersona = null;
                db.SaveChanges();
            }

            var r = await Reactivar(membresia.IdMembresia);

            Assert.True(r.Ok, Errores(r));
            Assert.Contains("todavía no puede entrar", r.Aviso);
            Assert.Equal(EstadoMembresia.Suspendida, Leer(membresia.IdMembresia).Estado);
            Assert.Null(Leer(membresia.IdMembresia).SuspendidaPlataformaEn);
        }

        [Fact]
        public async Task Un_usuario_activo_sin_persona_se_explica_como_tal_y_no_como_inactivo()
        {
            CuentaDeB("jefa@b.hn", "empresa_admin");
            int idMembresia;
            using (var db = _bd.Crear())
            {
                var usuario = new User
                {
                    Username = "sin.vinculo", Email = "sinvinculo@b.hn", Password = IdentidadDePrueba.Hash("Clave-Segura-1"), Role = "empresa_user",
                    EmpresaId = DatosBase.EmpresaB, PersonaId = null, IsActive = true,
                };
                db.Users.Add(usuario);
                db.SaveChanges();
                var cuenta = IdentidadDePrueba.NuevaCuenta(db, "sinvinculo@b.hn", usuario: "sin.vinculo", idUserLegado: usuario.Id);
                var membresia = IdentidadDePrueba.NuevaMembresia(db, cuenta, B, IdentidadDePrueba.NuevaPersona(db, DatosBase.EmpresaB, "Julio", "Soto"));
                IdentidadDePrueba.NuevoAcceso(db, membresia, DatosBase.EmpresaB);
                idMembresia = membresia.IdMembresia;
            }
            Assert.True((await Suspender(idMembresia)).Ok);

            var r = await Reactivar(idMembresia);

            Assert.True(r.Ok, Errores(r));
            Assert.Contains("no tiene una persona vinculada", r.Aviso);
            var fila = (await Listar())!.Accesos.Single(a => a.IdMembresia == idMembresia);
            Assert.Equal(new[] { "Su usuario no tiene una persona vinculada." }, fila.Impedimentos);
        }

        // ── Dar acceso ──────────────────────────────────────────────────────

        [Fact]
        public async Task Dar_acceso_con_una_persona_registrada_deja_entrar_a_la_cuenta()
        {
            var cuenta = CuentaDeFuera();
            var persona = PersonaDeB();

            var r = await Conceder(Pedido("contadora@fuera.hn", persona));

            Assert.True(r.Ok, Errores(r));
            var sitio = Assert.Single(await SitiosDe(cuenta));
            Assert.Equal((B, DatosBase.EmpresaB, "empresa_admin", persona), (sitio.IdTenant, sitio.IdEmpresa, sitio.RolLegado, sitio.IdPersona));
            using var db = _bd.Crear();
            var membresia = db.Membresias.Single(m => m.IdCuenta == cuenta.IdCuenta);
            var acceso = db.AccesosEmpresa.Single(a => a.IdMembresia == membresia.IdMembresia);
            Assert.True(acceso.EsPrincipal && acceso.Activo);
            Assert.Null(acceso.IdRol);
            Assert.Single(db.AuditoriaSeguridad.Where(a => a.Tipo == TiposDeEvento.AccesoConcedido && a.IdTenant == B));
            Assert.Single(db.AuditoriaPlataforma.Where(a => a.Tipo == TiposDeEvento.AccesoConcedido));
            Assert.Contains(db.AuditoriaSeguridad, a => a.Tipo == TiposDeEvento.AccesoCambiado && a.IdTenant == B);
            Assert.Contains(cuenta.IdCuenta, _validador.Invalidadas);
        }

        [Fact]
        public async Task Dar_acceso_escribiendo_los_datos_registra_a_la_persona_en_ese_suscriptor()
        {
            var cuenta = CuentaDeFuera();
            int idRol;
            using (var db = _bd.Crear())
            {
                var rol = new EmpresaRol { IdTenant = B, IdEmpresa = DatosBase.EmpresaB, Nombre = "Contabilidad", Activo = true };
                db.EmpresaRoles.Add(rol);
                db.SaveChanges();
                idRol = rol.IdRol;
            }

            var r = await Conceder(Pedido("contadora", datos: Datos(), admin: false, idRol: idRol));

            Assert.True(r.Ok, Errores(r));
            using var despues = _bd.Crear();
            var membresia = despues.Membresias.Single(m => m.IdCuenta == cuenta.IdCuenta);
            var persona = despues.Personas.Single(p => p.IdPersona == membresia.IdPersona);
            Assert.Equal(B, persona.IdTenant);
            Assert.Equal("Martínez", persona.PrimerApellido);
            Assert.Contains(despues.PersonaEmpresas, v => v.IdPersona == persona.IdPersona && v.IdEmpresa == DatosBase.EmpresaB);
            var acceso = despues.AccesosEmpresa.Single(a => a.IdMembresia == membresia.IdMembresia);
            Assert.Equal(("empresa_user", (int?)idRol), (acceso.RolLegado, acceso.IdRol));
            Assert.Contains(despues.BitacoraCambios, b => b.IdTenant == B);
        }

        [Fact]
        public async Task Una_persona_parecida_pide_confirmar_que_es_otra()
        {
            CuentaDeFuera();
            PersonaDeB("Ana", "Martínez");
            var antes = Conteos();

            var r = await Conceder(Pedido("contadora", datos: Datos()));

            Assert.False(r.Ok);
            Assert.NotEmpty(r.Parecidas!);
            Assert.Equal(antes, Conteos());
            Assert.True((await Conceder(Pedido("contadora", datos: Datos(), otra: true))).Ok);
        }

        [Fact]
        public async Task Dar_acceso_se_rechaza_sin_dejar_nada_guardado()
        {
            CuentaDeFuera();
            CuentaDeFuera("apagada@fuera.hn", estado: EstadoCuenta.Inactiva);
            var (_, jefa) = CuentaDeB("jefa@b.hn", "empresa_admin");
            var persona = PersonaDeB();
            int deA;
            using (var db = _bd.Crear()) deA = IdentidadDePrueba.NuevaPersona(db, DatosBase.EmpresaA, "Otra", "Gente");
            var antes = Conteos();

            Assert.Contains("No hay una cuenta", Errores(await Conceder(Pedido("nadie@fuera.hn", persona))));
            Assert.Contains("inactiva", Errores(await Conceder(Pedido("apagada@fuera.hn", persona))));
            Assert.Contains("ya tiene un acceso", Errores(await Conceder(Pedido("jefa@b.hn", persona))));
            Assert.Contains("empresa activa", Errores(await Conceder(Pedido("contadora", persona, idEmpresa: DatosBase.EmpresaA))));
            Assert.Contains("rol activo", Errores(await Conceder(Pedido("contadora", persona, admin: false, idRol: 999))));
            Assert.False((await Conceder(Pedido("contadora", deA))).Ok);                                             // persona de otro suscriptor
            Assert.Contains("otra cuenta", Errores(await Conceder(Pedido("contadora", jefa.IdPersona))));             // esa persona ya entra
            Assert.False((await Conceder(Pedido("contadora", datos: Datos(documento: "123")))).Ok);                   // documento mal escrito
            Assert.False((await Conceder(Pedido("contadora"))).Ok);                                                   // ni persona ni datos
            Assert.False((await Conceder(Pedido("contadora", persona, codigo: "OTRO"))).Ok);
            Assert.False((await Conceder(Pedido("contadora", persona), new QuienOperaUsuarios(false, DatosBase.EmpresaB, "jefa"))).Ok);

            EstadoDelSuscriptor(EstadoTenant.Suspendido);
            Assert.Contains("suscriptor activo", Errores(await Conceder(Pedido("contadora", persona))));

            Assert.Equal(antes, Conteos());
        }

        // ── El tope de usuarios ─────────────────────────────────────────────

        [Fact]
        public async Task El_acceso_que_da_la_consola_cuenta_para_el_tope_y_el_del_operador_no()
        {
            PonerPlan(_planes.Psicologia);   // tope de 3 usuarios
            CuentaDeFuera();
            CuentaDeFuera("segunda@fuera.hn");
            CuentaDeFuera("tercera@fuera.hn");
            CuentaDeFuera("cuarta@fuera.hn");
            CuentaDeFuera("soporte@plataforma.hn", operador: true);

            async Task<ResultadoDeAcceso> Dar(string cuenta, string nombre) => await Conceder(Pedido(cuenta, PersonaDeB(nombre, "Prueba")));

            Assert.True((await Dar("contadora", "Uno")).Ok);
            Assert.True((await Dar("segunda@fuera.hn", "Dos")).Ok);
            Assert.True((await Dar("tercera@fuera.hn", "Tres")).Ok);
            var r = await Dar("cuarta@fuera.hn", "Cuatro");
            Assert.False(r.Ok);
            Assert.Contains("hasta 3", Errores(r));
            Assert.True((await Dar("soporte@plataforma.hn", "Cinco")).Ok);   // el operador no ocupa cupo

            var lista = (await Listar())!;
            Assert.Equal((3, (int?)3), (lista.Usuarios, lista.TopeDeUsuarios));
            await using (var db = _bd.Crear())
                Assert.Equal(3, (await new ServicioDeSuscriptores(db, null, null, _reloj).ObtenerAsync(B))!.Resumen.Usuarios);

            // Suspender libera el cupo; si mientras tanto se ocupa, no se puede quitar la suspensión.
            var primera = lista.Accesos.Single(a => a.Cuenta == "contadora").IdMembresia;
            Assert.True((await Suspender(primera)).Ok);
            Assert.True((await Dar("cuarta@fuera.hn", "Seis")).Ok);
            Assert.Contains("hasta 3", Errores(await Reactivar(primera)));
            Assert.NotNull(Leer(primera).SuspendidaPlataformaEn);
        }
    }
}
