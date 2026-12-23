using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Models;
using eGestion360Web.Services;
using eGestion360Web.Services.Permisos;

namespace eGestion360Web.Pages.Admin.Usuarios
{
    /// <summary>
    /// Los usuarios de la empresa de la sesión, para quien la administra. El personal de la plataforma la ve dentro del tenant de soporte, con
    /// los usuarios de todas sus empresas; la lista de todo el sistema sigue en <c>/UserManagement</c>.
    /// </summary>
    [RequierePermiso("administracion.usuarios.ver")]
    public class IndexModel : PageModel
    {
        private readonly ApplicationDbContext _context;

        public IndexModel(ApplicationDbContext context) => _context = context;

        /// <param name="RolInactivo">Su rol está desactivado: entra, pero sin ninguno de sus permisos.</param>
        public sealed record FilaDeUsuario(int Id, string Usuario, string Correo, string? Persona, string? Empresa, string Rol, bool RolInactivo, bool Activo);

        [BindProperty(SupportsGet = true)]
        public string? Buscar { get; set; }

        public IReadOnlyList<FilaDeUsuario> Usuarios { get; private set; } = Array.Empty<FilaDeUsuario>();

        /// <summary>Dentro de un tenant de soporte puede haber usuarios de varias empresas: entonces se dice de cuál es cada uno.</summary>
        public bool MuestraEmpresa { get; private set; }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            var usuarios = _context.Users.AsNoTracking();
            if (AuthHelper.GetEmpresaId(HttpContext) is { } idEmpresa and > 0)
            {
                usuarios = usuarios.Where(u => u.EmpresaId == idEmpresa);
            }
            else
            {
                // Solo el operador llega sin empresa, y ya con un tenant de soporte: el contexto solo le deja ver las empresas de ese tenant.
                if (!AuthHelper.EnPlataforma(HttpContext)) return RedirectToPage("/MainMenu");
                MuestraEmpresa = true;
                usuarios = usuarios.Where(u => _context.Empresas.Any(e => e.IdEmpresa == u.EmpresaId));
            }

            var texto = Buscar?.Trim();
            if (!string.IsNullOrEmpty(texto))
                usuarios = usuarios.Where(u => u.Username.Contains(texto) || u.Email.Contains(texto)
                                               || (u.Persona != null && (u.Persona.Nombres.Contains(texto) || u.Persona.Apellidos.Contains(texto))));

            var filas = await usuarios.Include(u => u.Persona).Include(u => u.Empresa).Include(u => u.EmpresaRol)
                .OrderBy(u => u.Username)
                .ToListAsync(HttpContext.RequestAborted);

            Usuarios = filas.Select(Fila).ToList();
            return Page();
        }

        private static FilaDeUsuario Fila(User u)
        {
            var administra = string.Equals(u.Role, AuthHelper.EmpresaAdminRole, StringComparison.OrdinalIgnoreCase);
            return new FilaDeUsuario(u.Id, u.Username, u.Email, u.Persona?.NombreCompleto, u.Empresa?.RazonSocial,
                administra ? "Administrador de empresa" : u.EmpresaRol?.Nombre ?? "Sin rol", !administra && u.EmpresaRol is { Activo: false }, u.IsActive);
        }
    }
}
