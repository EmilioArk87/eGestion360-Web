using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using eGestion360Web.Services.Permisos;

namespace eGestion360Web.Pages
{
    /// <summary>
    /// Solo informa: no hay registro público. Las cuentas se crean por invitación o desde la administración. La ruta se conserva
    /// porque la pantalla de inicio de sesión la enlaza. No tiene formulario, no usa la base y no escribe nada.
    /// </summary>
    [PaginaSinPermiso("Aviso de que no hay registro público, antes de tener sesión")]
    public class RegisterModel : PageModel
    {
        public IActionResult OnGet()
        {
            // Si el usuario ya ha iniciado sesión, redirigir al menú principal
            if (eGestion360Web.Services.AuthHelper.HayCuenta(HttpContext))
            {
                return RedirectToPage("/MainMenu");
            }

            return Page();
        }
    }
}
