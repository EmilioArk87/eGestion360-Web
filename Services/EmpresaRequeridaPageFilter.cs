using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace eGestion360Web.Services
{
    /// <summary>
    /// Las pantallas de los módulos operan sobre los datos de UNA empresa, la de la sesión. El personal de la plataforma puede no tener
    /// ninguna (también cuando da soporte a un tenant): antes cada pantalla lo resolvía por su cuenta, y la que lo olvidaba caía en la
    /// empresa 1 (Flota) o terminaba en un error al guardar con la empresa 0 (el alta de clientes). Ahora esas sesiones se desvían a una
    /// página con el motivo antes de que corra cualquier handler.
    ///
    /// Es un filtro global por prefijo de ruta (y no una guarda por página): cubre de una vez todos los handlers actuales y los que se
    /// agreguen después dentro de esas carpetas. Lo vigila <c>EmpresaRequeridaTests</c>: una pantalla que use la empresa de la sesión con
    /// un respaldo tiene que estar cubierta por este filtro.
    /// </summary>
    public class EmpresaRequeridaPageFilter : IPageFilter
    {
        /// <summary>Prefijos de ruta (ViewEnginePath) que exigen una empresa en la sesión.</summary>
        public static readonly string[] PrefijosConEmpresa =
        {
            "/Flota/", "/Facturacion/", "/Catalogos/", "/Psicologia/", "/Reportes/",
        };

        /// <summary>
        /// Rutas dentro de esos prefijos que no se desvían: Personal ya se bloquea solo con su propio mensaje; las tasas de cambio oficiales
        /// son de la plataforma y su personal las administra sin empresa (<c>AmbitoDePlataformaPageFilter</c>), y al centro de Catálogos se
        /// entra para llegar a ellas.
        /// </summary>
        public static readonly string[] Excepciones =
        {
            "/Flota/Catalogos/Personas/",
            "/Catalogos/Index",
            "/Catalogos/TiposCambio/",
        };

        /// <summary>Página que explica por qué la sesión no puede entrar a los módulos.</summary>
        public const string PaginaSinEmpresa = "/SinEmpresa";

        /// <summary>True si la página (su ViewEnginePath) necesita empresa en la sesión.</summary>
        public static bool Aplica(string? ruta)
        {
            if (string.IsNullOrEmpty(ruta)) return false;
            if (!PrefijosConEmpresa.Any(p => ruta.StartsWith(p, StringComparison.OrdinalIgnoreCase))) return false;
            return !Excepciones.Any(e => ruta.StartsWith(e, StringComparison.OrdinalIgnoreCase));
        }

        public void OnPageHandlerSelected(PageHandlerSelectedContext context) { }

        public void OnPageHandlerExecuting(PageHandlerExecutingContext context)
        {
            if (!Aplica(context.ActionDescriptor.ViewEnginePath)) return;

            var http = context.HttpContext;

            if (!AuthHelper.IsAuthenticated(http))
                context.Result = new RedirectToPageResult("/Login");
            else if (AuthHelper.GetEmpresaId(http) is not > 0)
                context.Result = new RedirectToPageResult(PaginaSinEmpresa);
        }

        public void OnPageHandlerExecuted(PageHandlerExecutedContext context) { }
    }
}
