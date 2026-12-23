using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.RazorPages.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using eGestion360Web.Models;
using eGestion360Web.Models.Plataforma;
using eGestion360Web.Services;
using eGestion360Web.Services.Derechos;
using eGestion360Web.Services.Permisos;
using eGestion360Web.Services.Tenancy;
using eGestion360Web.Tests.Infra;
using DatosDeIdentidad = eGestion360Web.Services.Identidad.DatosDeIdentidad;

namespace eGestion360Web.Tests.Arquitectura
{
    /// <summary>
    /// El recorrido por rol (F1.10b) sin navegador: cada pantalla y cada envío de <see cref="MatrizDePantallas"/> contra cada clase de persona,
    /// por la regla del estado del tenant y los filtros globales de verdad, en el orden de Program.cs. Lo esperado sale de la matriz y de lo
    /// que es cada rol, nunca de lo que responde el código que se prueba.
    /// </summary>
    public class MatrizPorRolTests : IDisposable
    {
        private const string EspacioDePaginas = "eGestion360Web.Pages";

        private readonly BaseDeDatosDePrueba _base = new();
        private readonly MemoryCache _memoria = new(new MemoryCacheOptions());

        public void Dispose()
        {
            _base.Dispose();
            _memoria.Dispose();
        }

        // ── La matriz es la aplicación, ni más ni menos ───────────────────────

        private static IReadOnlyList<(string Ruta, Type Tipo)> Paginas()
            => typeof(PermisosPageFilter).Assembly.GetTypes()
                .Where(t => !t.IsAbstract && typeof(PageModel).IsAssignableFrom(t)
                            && t.Namespace != null && (t.Namespace == EspacioDePaginas || t.Namespace.StartsWith(EspacioDePaginas + ".", StringComparison.Ordinal)))
                .Select(t => (Ruta: t.Namespace![EspacioDePaginas.Length..].Replace('.', '/') + "/" + t.Name[..^"Model".Length], Tipo: t))
                .OrderBy(p => p.Ruta, StringComparer.Ordinal)
                .ToList();

        private static string SinAsync(string handler) => handler.EndsWith("Async", StringComparison.Ordinal) ? handler[..^"Async".Length] : handler;

        private static IReadOnlyList<MethodInfo> Handlers(Type tipo)
            => tipo.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Where(m => Regex.IsMatch(m.Name, "^On(Get|Post|Put|Delete|Patch)") && !m.IsSpecialName)
                .ToList();

        [Fact]
        public void Toda_pantalla_esta_en_la_matriz_con_el_permiso_que_declara_y_no_sobra_ninguna()
        {
            var paginas = Paginas();
            var problemas = new List<string>();

            foreach (var (ruta, tipo) in paginas)
            {
                if (!MatrizDePantallas.Todas.TryGetValue(ruta, out var revisada))
                {
                    problemas.Add($"{ruta}: no está en la matriz; decide quién la abre y agrégala a MatrizDePantallas");
                    continue;
                }

                var declara = tipo.GetCustomAttribute<RequierePermisoAttribute>(inherit: false)?.Codigo;
                if (declara != revisada.Permiso) problemas.Add($"{ruta}: declara «{declara ?? "-"}» y la matriz dice «{revisada.Permiso ?? "-"}»");

                var envios = Handlers(tipo)
                    .Select(m => (Nombre: SinAsync(m.Name), m.GetCustomAttribute<RequierePermisoAttribute>(inherit: false)?.Codigo))
                    .Where(h => h.Codigo != null).Select(h => $"{h.Nombre}={h.Codigo}").OrderBy(h => h, StringComparer.Ordinal);
                var revisados = revisada.Envios.Select(e => $"{e.Key}={e.Value}").OrderBy(h => h, StringComparer.Ordinal);
                if (!envios.SequenceEqual(revisados))
                    problemas.Add($"{ruta}: sus envíos piden [{string.Join(", ", envios)}] y la matriz dice [{string.Join(", ", revisados)}]");
            }

            problemas.AddRange(MatrizDePantallas.Todas.Keys.Except(paginas.Select(p => p.Ruta)).Select(r => $"{r}: está en la matriz y ya no existe"));

            Assert.True(paginas.Count >= 166, $"Se esperaban al menos 166 pantallas y se encontraron {paginas.Count}.");
            Assert.True(problemas.Count == 0, string.Join(Environment.NewLine, problemas));
        }

        [Fact]
        public void Los_envios_que_no_piden_permiso_son_exactamente_los_revisados()
        {
            // De quien todavía no entró o de la propia cuenta. La impresión pide el permiso del reporte pedido, que no se sabe hasta leerlo.
            var revisados = new[]
            {
                "/AceptarInvitacion:OnPost", "/ChangePassword:OnPost", "/ForgotPassword:OnPost", "/Login:OnPost", "/Mfa:OnPost", "/MfaAlta:OnPost",
                "/MfaAlta:OnPostContinuar", "/Preferencias/EstiloMenu:OnPost", "/Reportes/Imprimir:OnPostRegistrar", "/ResetPassword:OnPost",
                "/SeleccionarContexto:OnPost",
            };

            var libres = Paginas()
                .SelectMany(p => Handlers(p.Tipo).Where(m => !m.Name.StartsWith("OnGet", StringComparison.Ordinal))
                    .Where(m => RequisitoDePagina.De(p.Tipo, m).Tipo != TipoDeRequisito.Permiso)
                    .Select(m => $"{p.Ruta}:{SinAsync(m.Name)}"))
                .OrderBy(r => r, StringComparer.Ordinal);

            Assert.Equal(revisados.OrderBy(r => r, StringComparer.Ordinal), libres);
        }

        // ── Las personas del recorrido ────────────────────────────────────────

        private enum Resultado { Abre, SinPermiso, SinModulo, FaltaEmpresa, FaltaTenant, SinAcceso }

        /// <param name="Permisos">Los permisos con los que tiene que quedar (nulo: todos, el operador).</param>
        /// <param name="Modulos">Los módulos que el plan concede y la empresa tiene activos.</param>
        private sealed record Persona(string Nombre, IReadOnlySet<string>? Permisos, string[] Modulos, bool Administra = false, bool ConEmpresa = true,
            bool ConTenant = true, bool RolActivo = true, string Estado = EstadoTenant.Activo, string Modo = ModoDeSuspension.Lectura)
        {
            public bool EsOperador => Permisos == null;
            public override string ToString() => Nombre;
        }

        private static readonly string[] TodosLosModulos = { "flota", "facturacion", "catalogos", "psicologia" };

        private static IReadOnlySet<string> De(Func<DefinicionDePermiso, bool> cuales) => CatalogoDePermisos.Todos.Where(cuales).Select(p => p.Codigo).ToHashSet(StringComparer.Ordinal);

        private static IReadOnlySet<string> Solo(params string[] codigos) => codigos.ToHashSet(StringComparer.Ordinal);

        private static bool EsConsulta(DefinicionDePermiso p, string modulo) => p.Modulo == modulo && p.Accion == "ver" && p.Recurso != "fiscal";

        private static IReadOnlySet<string> DelAdministrador(params string[] modulos)
            => De(p => p.Ambito == AmbitoDePermiso.Empresa || (p.Ambito == AmbitoDePermiso.Modulo && modulos.Contains(p.Modulo)));

        private static IEnumerable<Persona> Personas()
        {
            yield return new("operador en la plataforma", null, Array.Empty<string>(), ConEmpresa: false, ConTenant: false);
            yield return new("operador en soporte, sin empresa", null, TodosLosModulos, ConEmpresa: false);
            yield return new("operador dentro de una empresa", null, TodosLosModulos);
            // Dentro de una empresa trabaja con los datos de ella: un módulo que la empresa no tiene tampoco se le abre (ni se le ofrece en el menú).
            yield return new("operador dentro de una empresa sin Flota", null, new[] { "facturacion", "catalogos", "psicologia" });
            yield return new("administrador de empresa", DelAdministrador(TodosLosModulos), TodosLosModulos, Administra: true);
            yield return new("administrador con el plan de Psicología", DelAdministrador("psicologia"), new[] { "psicologia" }, Administra: true);
            yield return new("administrador de un suscriptor suspendido", DelAdministrador(TodosLosModulos), TodosLosModulos, Administra: true, Estado: EstadoTenant.Suspendido);
            yield return new("administrador de un suscriptor bloqueado", DelAdministrador(TodosLosModulos), TodosLosModulos, Administra: true,
                Estado: EstadoTenant.Suspendido, Modo: ModoDeSuspension.Bloqueo);
            yield return new("administrador de un suscriptor cancelado", DelAdministrador(TodosLosModulos), TodosLosModulos, Administra: true, Estado: EstadoTenant.Cancelado);

            foreach (var modulo in TodosLosModulos)
            {
                yield return new($"{modulo}: administrador", De(p => p.Modulo == modulo), TodosLosModulos);
                yield return new($"{modulo}: operador", De(p => p.Modulo == modulo && (EsConsulta(p, modulo) || p.Accion is "crear" or "editar" or "registrar")), TodosLosModulos);
                yield return new($"{modulo}: consulta", De(p => EsConsulta(p, modulo)), TodosLosModulos);
            }

            yield return new("psicólogo", Solo("psicologia.pacientes.ver", "psicologia.pacientes.crear", "psicologia.pacientes.editar", "psicologia.jornadas.ver",
                "psicologia.atenciones.ver", "psicologia.atenciones.registrar", "psicologia.atenciones.cerrar", "psicologia.documentos.imprimir",
                "psicologia.catalogos.ver", "psicologia.constancias.ver", "psicologia.constancias.emitir"), TodosLosModulos);
            yield return new("solo ve peajes", Solo("flota.peajes.ver"), TodosLosModulos);
            yield return new("encargado de usuarios", Solo("administracion.usuarios.ver", "administracion.usuarios.crear", "administracion.usuarios.editar",
                "administracion.invitaciones.ver", "administracion.invitaciones.crear"), TodosLosModulos);
            yield return new("mira reportes", Solo("administracion.reportes.ver"), TodosLosModulos);
            yield return new("rol sin permisos", Solo(), TodosLosModulos);
            yield return new("rol de Flota en una empresa sin Flota", De(p => p.Modulo == "flota"), new[] { "psicologia" });
            yield return new("rol de Flota desactivado", De(p => p.Modulo == "flota"), TodosLosModulos, RolActivo: false);
        }

        public static IEnumerable<object[]> Nombres() => Personas().Select(p => new object[] { p.Nombre });

        // ── Lo que tiene que pasar ────────────────────────────────────────────

        private static readonly string[] SiempreDisponibles = { "/Login", "/Logout", "/SinAcceso", "/Error", "/SeleccionarContexto" };

        private static Resultado Esperado(Persona persona, PantallaRevisada pantalla, string handler)
        {
            var guarda = !handler.StartsWith("OnGet", StringComparison.Ordinal);
            if (persona.Estado != EstadoTenant.Activo && !SiempreDisponibles.Contains(pantalla.Ruta)
                && (guarda || persona.Estado == EstadoTenant.Cancelado || persona.Modo == ModoDeSuspension.Bloqueo))
                return Resultado.SinAcceso;

            if (pantalla.Contexto == "empresa" && !persona.ConEmpresa) return Resultado.FaltaEmpresa;
            if (pantalla.Contexto == "tenant" && !persona.ConEmpresa && !persona.ConTenant) return Resultado.FaltaTenant;
            if (persona.EsOperador && !persona.ConEmpresa) return Resultado.Abre;

            var modulo = pantalla.Ruta.Split('/')[1].ToLowerInvariant();
            if (pantalla.Ruta.Count(c => c == '/') > 1 && TodosLosModulos.Contains(modulo) && !persona.Modulos.Contains(modulo)) return Resultado.SinModulo;

            if (persona.EsOperador) return Resultado.Abre;
            var permiso = pantalla.Envios.TryGetValue(handler, out var propio) ? propio : pantalla.Permiso;
            return permiso == null || (persona.RolActivo && persona.Permisos!.Contains(permiso)) ? Resultado.Abre : Resultado.SinPermiso;
        }

        [Theory]
        [MemberData(nameof(Nombres))]
        public async Task Cada_persona_abre_lo_suyo_y_nada_mas(string nombre)
        {
            var persona = Personas().Single(p => p.Nombre == nombre);
            var idRol = Sembrar(persona);
            await using var db = _base.CrearComo(DatosBase.TenantA);
            var evaluador = new EvaluadorDePermisos(db, _memoria);

            var diferencias = new List<string>();
            foreach (var (ruta, tipo) in Paginas())
            {
                if (!MatrizDePantallas.Todas.TryGetValue(ruta, out var pantalla)) continue;   // lo dice la primera prueba
                var handlers = Handlers(tipo);
                // Una pantalla sin OnGet también se abre: el filtro la revisa igual, sin handler.
                var pedidos = handlers.Select(h => (Nombre: SinAsync(h.Name), Metodo: (MethodInfo?)h)).ToList();
                if (!pedidos.Any(p => p.Nombre.StartsWith("OnGet", StringComparison.Ordinal))) pedidos.Add(("OnGet", null));

                foreach (var (handler, metodo) in pedidos)
                {
                    var esperado = Esperado(persona, pantalla, handler);
                    var real = await PedirAsync(persona, idRol, evaluador, ruta, tipo, handler, metodo);
                    if (real != esperado) diferencias.Add($"{ruta} {handler}: respondió {real} y se esperaba {esperado}");
                }
            }

            Assert.True(diferencias.Count == 0, $"{nombre}, {diferencias.Count} diferencias:{Environment.NewLine}{string.Join(Environment.NewLine, diferencias)}");
        }

        // ── La petición, por las piezas de verdad ─────────────────────────────

        private sealed class SiempreAplicar : IOptionsMonitor<OpcionesDePermisos>
        {
            public OpcionesDePermisos CurrentValue { get; } = new() { Modo = "Aplicar" };
            public OpcionesDePermisos Get(string? name) => CurrentValue;
            public IDisposable? OnChange(Action<OpcionesDePermisos, string?> listener) => null;
        }

        private int? Sembrar(Persona persona)
        {
            using var db = _base.Crear();
            var ahora = new DateTime(2026, 12, 23, 12, 0, 0, DateTimeKind.Utc);
            var orden = 0;
            foreach (var d in CatalogoDePermisos.Todos)
                db.Permisos.Add(new Permiso
                {
                    Codigo = d.Codigo, Modulo = d.Modulo, Recurso = d.Recurso, Accion = d.Accion, Ambito = d.Ambito, AccionLegada = d.CasillaLegada,
                    Descripcion = d.Descripcion, Orden = ++orden, CreadoPor = "pruebas", FechaCreacion = ahora,
                });
            db.SaveChanges();
            if (persona.EsOperador || persona.Administra) return null;

            var rol = new EmpresaRol { IdEmpresa = DatosBase.EmpresaA, IdTenant = DatosBase.TenantA, Nombre = persona.Nombre, Activo = persona.RolActivo };
            db.EmpresaRoles.Add(rol);
            db.SaveChanges();
            foreach (var p in db.Permisos.ToList().Where(p => persona.Permisos!.Contains(p.Codigo)))
                db.RolPermisos.Add(new RolPermiso { IdTenant = DatosBase.TenantA, IdRol = rol.IdRol, IdPermiso = p.IdPermiso, AmbitoPermiso = p.Ambito, CreadoPor = "pruebas", FechaCreacion = ahora });
            db.SaveChanges();
            return rol.IdRol;
        }

        private static HttpContext Peticion(Persona persona, int? idRol, DerechosDelTenant tenant)
        {
            int? empresa = persona.ConEmpresa ? DatosBase.EmpresaA : null;
            int? idTenant = persona.ConTenant ? DatosBase.TenantA : null;
            var http = SesionFalsa.ConIdentidad(new DatosDeIdentidad(
                IdCuenta: 7, IdUserLegado: 7, NombreUsuario: "ana.prueba", Correo: "ana@example.test", NombrePersona: "Ana",
                Rol: !persona.ConEmpresa ? AuthHelper.AdminRole : persona.Administra ? AuthHelper.EmpresaAdminRole : AuthHelper.EmpresaUserRole,
                EsOperador: persona.EsOperador, DebeCambiarClave: false, IdMembresia: empresa, IdTenant: persona.ConEmpresa ? idTenant : null, CodigoTenant: "T",
                IdEmpresa: empresa, IdRolEmpresa: idRol, MfaVerificada: true, Sello: "s"));
            if (idTenant != null)
            {
                http.Items[TenantMiddleware.ClaveIdTenant] = idTenant;
                http.Items[EstadoDelTenantMiddleware.ClaveDerechos] = new DerechosDeLaPeticion(tenant, persona.Modulos.ToHashSet());
                if (!persona.ConEmpresa) AuthHelper.EntrarEnSoporte(http, idTenant.Value, "T");
            }
            if (empresa != null) http.Items[TenantMiddleware.ClaveIdEmpresa] = empresa;
            return http;
        }

        private static async Task<Resultado> PedirAsync(Persona persona, int? idRol, EvaluadorDePermisos evaluador, string ruta, Type tipo, string handler, MethodInfo? metodo)
        {
            var tenant = new DerechosDelTenant(DatosBase.TenantA, "T", TipoTenant.Cliente, persona.Estado, persona.Modo, null, "plan",
                persona.Modulos.Select(CodigosDeDerecho.DeModulo).ToHashSet(), new Dictionary<string, int?>());
            var http = Peticion(persona, idRol, tenant);
            http.Request.Method = Regex.Match(handler, "^On(Get|Post|Put|Delete|Patch)").Groups[1].Value.ToUpperInvariant();
            http.Request.Path = ruta;

            if (persona.ConTenant && EstadoDelTenantMiddleware.Bloquea(tenant, http.Request.Method, http.Request.Path, AuthHelper.EnPlataforma(http))) return Resultado.SinAcceso;

            var descriptor = new CompiledPageActionDescriptor { ViewEnginePath = ruta, RelativePath = ruta + ".cshtml" };
            var pagina = new PageContext(new ActionContext(http, new RouteData(), descriptor));
            var contexto = new PageHandlerExecutingContext(pagina, Array.Empty<IFilterMetadata>(),
                metodo == null ? new HandlerMethodDescriptor() : new HandlerMethodDescriptor { MethodInfo = metodo }, new Dictionary<string, object?>(),
                RuntimeHelpers.GetUninitializedObject(tipo));

            // El orden de Program.cs; el primero que responde detiene a los demás.
            foreach (var filtro in new IPageFilter[] { new EmpresaRequeridaPageFilter(), new AmbitoDePlataformaPageFilter(), new TenantDeSoporteRequeridoPageFilter() })
            {
                filtro.OnPageHandlerExecuting(contexto);
                if (contexto.Result is RedirectToPageResult { PageName: "/SinEmpresa" }) return Resultado.FaltaEmpresa;
                if (contexto.Result is RedirectToPageResult { PageName: "/Admin/Soporte/Index" }) return Resultado.FaltaTenant;
                Assert.Null(contexto.Result);
            }
            new DerechoDeModuloPageFilter().OnPageHandlerExecuting(contexto);
            if (contexto.Result != null) return Negado(contexto.Result, Resultado.SinModulo);

            var siguio = false;
            await new PermisosPageFilter(evaluador, new SiempreAplicar(), NullLogger<PermisosPageFilter>.Instance).OnPageHandlerExecutionAsync(contexto, () =>
            {
                siguio = true;
                return Task.FromResult(new PageHandlerExecutedContext(pagina, Array.Empty<IFilterMetadata>(), contexto.HandlerMethod!, contexto.HandlerInstance));
            });
            return siguio ? Resultado.Abre : Negado(contexto.Result!, Resultado.SinPermiso);
        }

        private static Resultado Negado(IActionResult respuesta, Resultado motivo)
        {
            Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsAssignableFrom<IStatusCodeActionResult>(respuesta).StatusCode);
            return motivo;
        }

        [Fact]
        public void La_matriz_recorre_los_filtros_en_el_mismo_orden_que_la_aplicacion()
        {
            var carpeta = new DirectoryInfo(AppContext.BaseDirectory);
            while (carpeta != null && !File.Exists(Path.Combine(carpeta.FullName, "eGestion360Web.csproj"))) carpeta = carpeta.Parent;
            var program = File.ReadAllText(Path.Combine(carpeta!.FullName, "Program.cs"));

            var registrados = Regex.Matches(program, @"options\.Filters\.Add<(?:[\w.]+\.)?(\w+)>\(\)").Select(m => m.Groups[1].Value);

            Assert.Equal(new[]
            {
                nameof(EmpresaRequeridaPageFilter), nameof(AmbitoDePlataformaPageFilter), nameof(TenantDeSoporteRequeridoPageFilter),
                nameof(DerechoDeModuloPageFilter), nameof(PermisosPageFilter),
            }, registrados);
        }
    }
}
