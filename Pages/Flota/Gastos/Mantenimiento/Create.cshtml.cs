using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Models.Flota;
using eGestion360Web.Services;
using eGestion360Web.Services.Formularios;
using eGestion360Web.Services.Permisos;

namespace eGestion360Web.Pages.Flota.Gastos.Mantenimiento
{
    [RequierePermiso("flota.mantenimiento.crear")]
    public class CreateModel : PageModel
    {
        private readonly ApplicationDbContext _db;
        public CreateModel(ApplicationDbContext db) => _db = db;

        [BindProperty] public OrdenMantenimiento Item { get; set; } = new();

        public async Task<IActionResult> OnGetAsync()
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");
            Item.Fecha = DateOnly.FromDateTime(DateTime.Today);
            Item.Moneda = "HNL";
            await CargarSelectsAsync();
            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");
            ModelState.Remove("Item.TokenConcurrencia");
            await ModelState.ExigirVehiculoAsync("Item.IdVehiculo", _db, GetIdEmpresa(), Item.IdVehiculo);
            await ModelState.ExigirTallerAsync("Item.IdTaller", _db, GetIdEmpresa(), Item.IdTaller);
            if (!ModelState.IsValid) { await CargarSelectsAsync(); return Page(); }
            Item.IdEmpresa = GetIdEmpresa();
            Item.CreadoPor = HttpContext.Session.GetString("Username") ?? "sistema";
            Item.FechaCreacion = DateTime.UtcNow;
            _db.OrdenesMantenimiento.Add(Item);
            await _db.SaveChangesAsync();
            TempData["Mensaje"] = $"Orden {Item.NoFactura} registrada.";
            return RedirectToPage("Index");
        }

        private async Task CargarSelectsAsync()
        {
            int id = GetIdEmpresa();
            ViewData["Vehiculos"] = new SelectList(await _db.Vehiculos.Where(v => v.IdEmpresa == id && v.Activo).OrderBy(v => v.Placa).ToListAsync(), "IdVehiculo", "Placa");
            ViewData["Talleres"] = new SelectList(await _db.Talleres.Where(t => t.IdEmpresa == id && t.Activo).OrderBy(t => t.Nombre).ToListAsync(), "IdTaller", "Nombre");
        }

        private int GetIdEmpresa() => AuthHelper.GetEmpresaIdRequerida(HttpContext);
    }
}
