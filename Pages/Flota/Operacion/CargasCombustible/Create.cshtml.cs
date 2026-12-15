using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Models.Flota;
using eGestion360Web.Services;
using eGestion360Web.Services.Formularios;
using eGestion360Web.Services.Personas;
using eGestion360Web.Services.Permisos;

namespace eGestion360Web.Pages.Flota.Operacion.CargasCombustible
{
    [RequierePermiso("flota.combustible.crear")]
    public class CreateModel : PageModel
    {
        private readonly ApplicationDbContext _db;
        private readonly IPersonaConsultaService _personal;

        public CreateModel(ApplicationDbContext db, IPersonaConsultaService personal)
        {
            _db = db;
            _personal = personal;
        }

        [BindProperty] public CargaCombustible Item { get; set; } = new();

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
            await ModelState.ExigirEmpleadoAsync("Item.IdConductor", _db, GetIdEmpresa(), Item.IdConductor);
            if (!ModelState.IsValid) { await CargarSelectsAsync(); return Page(); }

            Item.IdEmpresa = GetIdEmpresa();
            Item.CreadoPor = HttpContext.Session.GetString("Username") ?? "sistema";
            Item.FechaCreacion = DateTime.UtcNow;

            _db.CargasCombustible.Add(Item);
            await _db.SaveChangesAsync();
            TempData["Mensaje"] = $"Carga combustible {Item.NoFactura} registrada.";
            return RedirectToPage("Index");
        }

        private async Task CargarSelectsAsync()
        {
            int id = GetIdEmpresa();
            ViewData["Vehiculos"] = new SelectList(
                await _db.Vehiculos.Where(v => v.IdEmpresa == id && v.Activo).OrderBy(v => v.Placa).ToListAsync(),
                "IdVehiculo", "Placa");
            ViewData["Conductores"] = new SelectList(
                await _personal.PersonalParaSeleccionAsync(id, "CONDUCTOR"),
                "IdPersona", "NombreCompleto");
        }

        private int GetIdEmpresa() => AuthHelper.GetEmpresaIdRequerida(HttpContext);
    }
}
