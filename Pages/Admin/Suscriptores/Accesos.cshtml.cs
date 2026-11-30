using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using eGestion360Web.Services;
using eGestion360Web.Services.Permisos;
using eGestion360Web.Services.Personas;
using eGestion360Web.Services.Plataforma;

namespace eGestion360Web.Pages.Admin.Suscriptores
{
    /// <summary>
    /// Quién tiene acceso a un suscriptor y, si no puede entrar, por qué (D87), con las acciones de la consola: suspender un acceso y quitar
    /// la suspensión, siempre con motivo y escribiendo el código del suscriptor. Las reglas están en <see cref="ServicioDeAccesos"/>.
    /// </summary>
    [RequierePermiso("plataforma.accesos.ver")]
    public class AccesosModel : PageModel
    {
        private readonly IServicioDeAccesos _accesos;

        public AccesosModel(IServicioDeAccesos accesos) => _accesos = accesos;

        [BindProperty(SupportsGet = true)]
        public int Id { get; set; }

        public AccesosDeSuscriptor Lista { get; private set; } = null!;

        /// <summary>El suscriptor en el que ya se está dando soporte: si es este, «Editar usuario» va directo.</summary>
        public int? TenantDeSoporte { get; private set; }

        // Lo escrito, para no perderlo si el cambio se rechaza.
        public int? MembresiaConError { get; private set; }
        public string? MotivoEscrito { get; private set; }
        public string? Error { get; private set; }

        public async Task<IActionResult> OnGetAsync(CancellationToken ct)
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");
            return await CargarAsync(ct);
        }

        [RequierePermiso("plataforma.accesos.editar")]
        public async Task<IActionResult> OnPostSuspenderAsync(int idMembresia, string? motivo, string? confirmacion, CancellationToken ct)
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            var resultado = await _accesos.SuspenderAsync(new CambioDeAcceso(Id, idMembresia, motivo, confirmacion), Quien(), ct);
            return await TerminarAsync(resultado, "Acceso suspendido. La persona deja de entrar en menos de un minuto.", idMembresia, motivo, ct);
        }

        [RequierePermiso("plataforma.accesos.editar")]
        public async Task<IActionResult> OnPostReactivarAsync(int idMembresia, string? motivo, string? confirmacion, CancellationToken ct)
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            var resultado = await _accesos.ReactivarAsync(new CambioDeAcceso(Id, idMembresia, motivo, confirmacion), Quien(), ct);
            return await TerminarAsync(resultado, "Se quitó la suspensión de la consola.", idMembresia, motivo, ct);
        }

        private async Task<IActionResult> TerminarAsync(ResultadoDeAcceso resultado, string mensaje, int idMembresia, string? motivo, CancellationToken ct)
        {
            if (resultado.Ok)
            {
                if (resultado.Aviso == null) TempData["AccesosMensaje"] = mensaje;
                else TempData["AccesosAviso"] = resultado.Aviso;
                return RedirectToPage(new { id = Id });
            }

            (MembresiaConError, MotivoEscrito, Error) = (idMembresia, motivo, string.Join(" ", resultado.Errores));
            return await CargarAsync(ct);
        }

        private QuienOperaUsuarios Quien()
            => new(AuthHelper.EnPlataforma(HttpContext), null, AuthHelper.GetNombreUsuario(HttpContext) ?? "operador");

        private async Task<IActionResult> CargarAsync(CancellationToken ct)
        {
            var lista = await _accesos.ListarAsync(Id, ct);
            if (lista == null) return NotFound();

            Lista = lista;
            TenantDeSoporte = AuthHelper.GetTenantDeSoporte(HttpContext);
            return Page();
        }
    }
}
