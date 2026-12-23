using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Models;
using eGestion360Web.Services;
using eGestion360Web.Services.Permisos;

namespace eGestion360Web.Pages.Admin.EmpresaRoles
{
    [RequierePermiso("administracion.roles.ver")]
    public class IndexModel : PageModel
    {
        private readonly ApplicationDbContext _context;
        private readonly IEvaluadorDePermisos? _evaluador;

        public IndexModel(ApplicationDbContext context, IEvaluadorDePermisos? evaluador = null)
        {
            _context = context;
            _evaluador = evaluador;
        }

        [BindProperty(SupportsGet = true)]
        public int EmpresaId { get; set; }

        public Empresa? Empresa { get; set; }
        public List<EmpresaRol> Roles { get; set; } = new();

        public async Task<IActionResult> OnGetAsync()
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            // Quien no es del personal de la plataforma solo ve los roles de su propia empresa.
            if (!AuthHelper.PuedeActuarSobreEmpresa(HttpContext, EmpresaId))
                return RedirectToPage("/MainMenu");

            return await CargarAsync();
        }

        [RequierePermiso("administracion.roles.crear")]
        public async Task<IActionResult> OnPostCrearAsync(int empresaId, string nombre, string? descripcion)
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");
            if (!AuthHelper.PuedeActuarSobreEmpresa(HttpContext, empresaId)) return RedirectToPage("/MainMenu");

            EmpresaId = empresaId;

            _context.EmpresaRoles.Add(new EmpresaRol
            {
                IdEmpresa   = empresaId,
                Nombre      = nombre.Trim(),
                Descripcion = descripcion?.Trim(),
                Activo      = true
            });
            await _context.SaveChangesAsync();
            TempData["SuccessMessage"] = $"Rol '{nombre}' creado correctamente.";
            return RedirectToPage(new { empresaId });
        }

        [RequierePermiso("administracion.roles.editar")]
        public async Task<IActionResult> OnPostToggleAsync(int rolId, bool activo, int empresaId)
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            EmpresaId = empresaId;
            var rol = await _context.EmpresaRoles.FindAsync(rolId);
            if (rol != null && !AuthHelper.PuedeActuarSobreEmpresa(HttpContext, rol.IdEmpresa)) return RedirectToPage("/MainMenu");
            if (rol != null)
            {
                rol.Activo = activo;
                await _context.SaveChangesAsync();
                _evaluador?.Invalidar(rol.IdTenant);   // quien tiene el rol pierde o recupera sus permisos ya, no en 30 segundos
                TempData["SuccessMessage"] = $"Rol '{rol.Nombre}' actualizado.";
            }
            return RedirectToPage(new { empresaId });
        }

        private async Task<IActionResult> CargarAsync()
        {
            Empresa = await _context.Empresas.FindAsync(EmpresaId);
            if (Empresa == null) return NotFound();
            Roles = await _context.EmpresaRoles
                .Where(r => r.IdEmpresa == EmpresaId)
                .OrderBy(r => r.Nombre)
                .ToListAsync();
            return Page();
        }
    }
}
