using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Models.Plataforma;
using eGestion360Web.Services;
using eGestion360Web.Services.Auditoria;
using eGestion360Web.Services.Permisos;
using eGestion360Web.Services.Plataforma;
using eGestion360Web.Services.Tenancy;

namespace eGestion360Web.Pages.Admin.Soporte
{
    /// <summary>
    /// Tenant de soporte del administrador general (F1.4c, ADR-025). Con la política RLS encendida la base solo entrega las filas
    /// del tenant del contexto, así que el administrador general (el operador de la plataforma) elige aquí con cuál tenant
    /// trabaja: desde ese momento las pantallas de datos de un tenant (módulos y roles de sus empresas, personas, usuarios) ven y
    /// guardan solo lo de ese tenant. La elección vive en su sesión; salir de soporte la borra.
    ///
    /// Desde F1.9c (ADR-032) se entra con un motivo y por un tiempo elegido (D82), la entrada deja su rastro en las dos tablas de
    /// auditoría ANTES de entrar —si no se puede, no se entra (D73)— y quienes administran el suscriptor reciben un correo de mejor
    /// esfuerzo, salvo en el interno y el de demostración (D83). La salida, a mano, por cambio o por vencimiento, también queda y nunca
    /// impide salir.
    /// </summary>
    [RequierePermiso("plataforma.soporte.ver")]
    public class IndexModel : PageModel
    {
        private readonly ApplicationDbContext _context;
        private readonly ILogger<IndexModel> _logger;
        private readonly IAuditoriaDeSeguridad _auditoria;
        private readonly IAvisoDeSoporte? _aviso;

        public IndexModel(ApplicationDbContext context, ILogger<IndexModel> logger, IAuditoriaDeSeguridad auditoria, IAvisoDeSoporte? aviso = null)
        {
            _context = context;
            _logger = logger;
            _auditoria = auditoria;
            _aviso = aviso;
        }

        /// <summary>Pantalla a la que volver después de elegir (la que mandó al administrador aquí); solo rutas locales.</summary>
        [BindProperty(SupportsGet = true)]
        public string? Volver { get; set; }

        /// <summary>El suscriptor al que se está por entrar (llega por la dirección al pulsar «Trabajar aquí»).</summary>
        [BindProperty(SupportsGet = true, Name = "elegir")]
        public int? Elegir { get; set; }

        /// <summary>La empresa y la pantalla pedidas desde la lista de empresas.</summary>
        [BindProperty(SupportsGet = true, Name = "empresa")]
        public int? EmpresaPedida { get; set; }

        [BindProperty(SupportsGet = true, Name = "destino")]
        public string? Destino { get; set; }

        public IReadOnlyList<FilaTenant> Tenants { get; private set; } = Array.Empty<FilaTenant>();

        /// <summary>La fila del suscriptor elegido para entrar; nulo si no se eligió o no se puede entrar.</summary>
        public FilaTenant? Elegido { get; private set; }

        public int? TenantDeSoporte { get; private set; }

        public string? CodigoDeSoporte { get; private set; }

        /// <summary>Cuándo vence el soporte actual, en hora de Honduras, y cuántos minutos le quedan.</summary>
        public string? VenceA { get; private set; }

        public int? MinutosRestantes { get; private set; }

        /// <summary>El código del suscriptor cuyo soporte acaba de vencer; se muestra una vez.</summary>
        public string? SoporteVencido { get; private set; }

        // Lo escrito en el formulario, para no perderlo si se rechaza.
        public string? Motivo { get; private set; }
        public int Minutos { get; private set; } = AuthHelper.MinutosDeSoportePorDefecto;
        public string? Error { get; private set; }

        /// <param name="Plan">Código del plan vigente (F1.7); nulo si el tenant no tiene plan.</param>
        /// <param name="ModoSuspension">Qué hace su suspensión (solo importa si está suspendido).</param>
        /// <param name="Derechos">Cuántos derechos concede su plan.</param>
        public sealed record FilaTenant(int IdTenant, string Codigo, string Nombre, string Tipo, string Estado, int Empresas,
            string? Plan = null, string ModoSuspension = ModoDeSuspension.Lectura, int Derechos = 0);

        public async Task<IActionResult> OnGetAsync(CancellationToken ct)
        {
            var bloqueo = Bloqueo();
            if (bloqueo != null) return bloqueo;

            SoporteVencido = HttpContext.Session.GetString(SoporteVencidoMiddleware.ClaveAvisoDeVencido);
            if (SoporteVencido != null)
            {
                HttpContext.Session.Remove(SoporteVencidoMiddleware.ClaveAvisoDeVencido);
                // «Trabajas en X hasta las …» puede seguir pendiente si al entrar se fue a otra pantalla: ya no es verdad.
                TempData.Remove("SoporteMensaje");
            }

            await CargarAsync(ct);
            return Page();
        }

        [RequierePermiso("plataforma.soporte.entrar")]
        public async Task<IActionResult> OnPostEntrarAsync(int idTenant, string? motivo, int minutos, int? idEmpresa, string? destino, CancellationToken ct)
        {
            var bloqueo = Bloqueo();
            if (bloqueo != null) return bloqueo;

            var tenant = await _context.Tenants.AsNoTracking()
                .Where(t => t.IdTenant == idTenant && t.Estado != EstadoTenant.Cancelado)
                .Select(t => new { t.IdTenant, t.Codigo, t.Nombre, t.Tipo, t.Estado })
                .FirstOrDefaultAsync(ct);
            if (tenant == null)
            {
                TempData["SoporteError"] = "El tenant elegido no existe o está cancelado.";
                return RedirectToPage(new { Volver });
            }

            // La empresa pedida tiene que ser de ese suscriptor: no se confía en lo que trae el formulario.
            if (idEmpresa != null && !await _context.Empresas.AsNoTracking()
                    .AnyAsync(e => e.IdEmpresa == idEmpresa && e.IdTenant == idTenant && !e.Eliminado, ct))
            {
                idEmpresa = null;
                destino = null;
            }

            var error = ReglasDeSoporte.Revisar(motivo, minutos, out var limpio);
            if (error != null)
            {
                (Error, Motivo, Elegir, EmpresaPedida, Destino) = (error, motivo, idTenant, idEmpresa, destino);
                if (ReglasDeSoporte.Duraciones.Contains(minutos)) Minutos = minutos;
                await CargarAsync(ct);
                return Page();
            }

            var ahora = AuthHelper.AhoraDeLaPeticion(HttpContext);
            var vence = ahora.AddMinutes(minutos);
            var previo = AuthHelper.GetTenantDeSoporte(HttpContext);
            var codigoPrevio = AuthHelper.GetCodigoTenantDeSoporte(HttpContext);

            // Primero el rastro, en las dos tablas y en un solo guardado: si no se puede dejar, no se entra (D73).
            try
            {
                await _auditoria.RegistrarEstrictoAsync(new EventoDeSeguridad(TiposDeEvento.SoporteEntrada)
                {
                    IdTenant = tenant.IdTenant, IdEmpresa = idEmpresa, ObjetoTipo = "tenant", ObjetoId = tenant.IdTenant.ToString(),
                    Detalle = new
                    {
                        tenant = tenant.Codigo, estado = tenant.Estado, motivo = ConsultaDeAuditoria.EnmascararCorreos(limpio),
                        duracionMinutos = minutos, vence = vence.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                    },
                }, ct);
            }
            catch (AuditoriaNoDisponibleException)
            {
                TempData["SoporteError"] = "No se pudo dejar el rastro de auditoría de la entrada, así que por seguridad no se entró al tenant. Intenta de nuevo.";
                return RedirectToPage(new { Volver });
            }

            if (previo is { } anterior && anterior != tenant.IdTenant) await RegistrarSalidaAsync(anterior, codigoPrevio, "cambio", ct);

            AuthHelper.EntrarEnSoporte(HttpContext, tenant.IdTenant, tenant.Codigo, vence);
            _logger.LogInformation("Soporte: el usuario {Usuario} entra al tenant {IdTenant} ({Codigo}, {Estado}) por {Minutos} minutos.",
                HttpContext.Session.GetString("Username"), tenant.IdTenant, tenant.Codigo, tenant.Estado, minutos);

            var aviso = "Este suscriptor no recibe aviso por correo.";
            if (ReglasDeSoporte.SeAvisa(tenant.Tipo) && _aviso != null)
            {
                var resultado = await _aviso.AvisarEntradaAsync(new EntradaDeSoporte(tenant.IdTenant, tenant.Nombre, limpio, minutos, ahora,
                    AuthHelper.GetCuentaId(HttpContext)), ct);
                aviso = resultado switch
                {
                    { Destinatarios: < 0 } => "No se pudo avisar a quienes lo administran; la entrada queda en su auditoría.",
                    { Destinatarios: 0 } => "No hay a quién avisar por correo; la entrada queda en su auditoría.",
                    var r when r.Enviados == r.Destinatarios => $"Se avisó por correo a quienes lo administran ({r.Enviados}).",
                    var r => $"Salieron {r.Enviados} de {r.Destinatarios} avisos por correo; la entrada queda en su auditoría.",
                };
            }

            TempData["SoporteMensaje"] = $"Trabajas en {tenant.Codigo} durante {ReglasDeSoporte.NombreDeDuracion(minutos)}, hasta las {HoraDeHonduras(vence)}. {aviso}";

            if (IrAlDestino(destino, idEmpresa) is { } pantalla) return pantalla;
            return !string.IsNullOrEmpty(Volver) && Url.IsLocalUrl(Volver) ? LocalRedirect(Volver) : RedirectToPage();
        }

        /// <summary>
        /// Desde la lista de empresas: si ya se está dando soporte a su suscriptor, abre la pantalla pedida; si no, lleva a escribir el
        /// motivo y elegir la duración, y desde ahí a esa pantalla.
        /// </summary>
        [RequierePermiso("plataforma.soporte.entrar")]
        public async Task<IActionResult> OnPostEntrarEnEmpresaAsync(int idEmpresa, string destino, CancellationToken ct)
        {
            var bloqueo = Bloqueo();
            if (bloqueo != null) return bloqueo;

            var empresa = await _context.Empresas.AsNoTracking()
                .Where(e => e.IdEmpresa == idEmpresa && !e.Eliminado)
                .Select(e => new { e.IdEmpresa, e.IdTenant })
                .FirstOrDefaultAsync(ct);
            var disponible = empresa != null && await _context.Tenants.AsNoTracking()
                .AnyAsync(t => t.IdTenant == empresa.IdTenant && t.Estado != EstadoTenant.Cancelado, ct);
            if (empresa == null || !disponible)
            {
                TempData["SoporteError"] = "La empresa no existe o su tenant está cancelado.";
                return RedirectToPage();
            }

            if (AuthHelper.GetTenantDeSoporte(HttpContext) == empresa.IdTenant)
                return IrAlDestino(destino, empresa.IdEmpresa) ?? RedirectToPage();

            return RedirectToPage(new { elegir = empresa.IdTenant, empresa = empresa.IdEmpresa, destino });
        }

        public async Task<IActionResult> OnPostSalirAsync(CancellationToken ct)
        {
            var bloqueo = Bloqueo();
            if (bloqueo != null) return bloqueo;

            if (AuthHelper.GetTenantDeSoporte(HttpContext) is { } actual)
            {
                var codigo = AuthHelper.GetCodigoTenantDeSoporte(HttpContext);
                _logger.LogInformation("Soporte: el usuario {Usuario} sale del tenant {IdTenant} ({Codigo}).",
                    HttpContext.Session.GetString("Username"), actual, codigo);

                await RegistrarSalidaAsync(actual, codigo, "manual", ct);
                AuthHelper.SalirDeSoporte(HttpContext);
            }

            TempData["SoporteMensaje"] = "Saliste del tenant de soporte.";
            return RedirectToPage();
        }

        /// <summary>De mejor esfuerzo: la salida nunca se impide por un problema de la auditoría.</summary>
        private Task RegistrarSalidaAsync(int idTenant, string? codigo, string como, CancellationToken ct)
            => _auditoria.RegistrarAsync(new EventoDeSeguridad(TiposDeEvento.SoporteSalida)
            {
                IdTenant = idTenant, ObjetoTipo = "tenant", ObjetoId = idTenant.ToString(), Detalle = new { tenant = codigo, como },
            }, ct);

        private IActionResult? IrAlDestino(string? destino, int? idEmpresa) => destino switch
        {
            "modulos" when idEmpresa != null => RedirectToPage("/Admin/EmpresaModulos/Index", new { empresaId = idEmpresa.Value }),
            "roles" when idEmpresa != null => RedirectToPage("/Admin/EmpresaRoles/Index", new { empresaId = idEmpresa.Value }),
            _ => null,
        };

        private static string HoraDeHonduras(DateTime utc)
            => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), ZonaHorariaHonduras.Obtener()).ToString("HH:mm");

        /// <summary>Solo el administrador general sin empresa en la sesión usa el soporte.</summary>
        private IActionResult? Bloqueo()
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");
            // El operador que entró a una empresa da soporte desde «Plataforma»: se le lleva a donde se cambia de sitio.
            if (AuthHelper.GetEmpresaId(HttpContext) is > 0) return RedirectToPage("/SeleccionarContexto");
            return null;
        }

        private async Task CargarAsync(CancellationToken ct)
        {
            TenantDeSoporte = AuthHelper.GetTenantDeSoporte(HttpContext);
            CodigoDeSoporte = AuthHelper.GetCodigoTenantDeSoporte(HttpContext);
            VenceA = AuthHelper.GetVenceDeSoporte(HttpContext) is { } vence ? HoraDeHonduras(vence) : null;
            MinutosRestantes = AuthHelper.GetMinutosDeSoporte(HttpContext);

            var empresasPorTenant = await _context.Empresas.AsNoTracking()
                .Where(e => !e.Eliminado)
                .GroupBy(e => e.IdTenant)
                .Select(g => new { IdTenant = g.Key, Cantidad = g.Count() })
                .ToDictionaryAsync(g => g.IdTenant, g => g.Cantidad, ct);

            var tenants = await _context.Tenants.AsNoTracking()
                .Where(t => t.Estado != EstadoTenant.Cancelado)
                .OrderBy(t => t.Codigo)
                .Select(t => new { t.IdTenant, t.Codigo, t.Nombre, t.Tipo, t.Estado, t.ModoSuspension })
                .ToListAsync(ct);

            // Plan vigente de cada tenant y cuántos derechos concede (F1.7; solo lectura: se cambia en Suscriptores).
            var planes = await (from tp in _context.TenantPlanes.AsNoTracking()
                                where tp.VigenteHasta == null
                                join pv in _context.PlanVersiones.AsNoTracking() on tp.IdPlanVersion equals pv.IdPlanVersion
                                join p in _context.Planes.AsNoTracking() on pv.IdPlan equals p.IdPlan
                                select new { tp.IdTenant, p.Codigo, tp.IdPlanVersion }).ToListAsync(ct);
            var derechosPorVersion = await _context.PlanVersionDerechos.AsNoTracking()
                .GroupBy(d => d.IdPlanVersion)
                .Select(g => new { IdPlanVersion = g.Key, Cantidad = g.Count() })
                .ToDictionaryAsync(g => g.IdPlanVersion, g => g.Cantidad, ct);

            Tenants = tenants
                .Select(t =>
                {
                    var plan = planes.FirstOrDefault(p => p.IdTenant == t.IdTenant);
                    return new FilaTenant(t.IdTenant, t.Codigo, t.Nombre, t.Tipo, t.Estado,
                        empresasPorTenant.TryGetValue(t.IdTenant, out var n) ? n : 0,
                        plan?.Codigo, t.ModoSuspension,
                        plan != null && derechosPorVersion.TryGetValue(plan.IdPlanVersion, out var d) ? d : 0);
                })
                .ToList();

            Elegido = Tenants.FirstOrDefault(t => t.IdTenant == Elegir && t.IdTenant != TenantDeSoporte);
        }
    }
}
