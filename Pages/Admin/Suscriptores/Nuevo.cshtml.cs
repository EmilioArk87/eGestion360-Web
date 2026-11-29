using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Pages.Admin.Usuarios;
using eGestion360Web.Services;
using eGestion360Web.Services.Permisos;
using eGestion360Web.Services.Plataforma;

namespace eGestion360Web.Pages.Admin.Suscriptores
{
    /// <summary>
    /// Alta de un suscriptor (F1.9b, D78 y D79): la cuenta, su plan, la primera empresa y quien la administra, que entra por invitación. Los
    /// datos se revisan primero (qué se va a crear) y se confirma escribiendo el código, porque un suscriptor no se borra. Las reglas y el
    /// guardado en una sola transacción están en <see cref="ServicioDeAltaDeSuscriptores"/>.
    /// </summary>
    [RequierePermiso("plataforma.suscriptores.crear")]
    public class NuevoModel : PageModel
    {
        private readonly IServicioDeAltaDeSuscriptores _alta;
        private readonly IServicioDeSuscriptores _suscriptores;
        private readonly ApplicationDbContext _db;

        public NuevoModel(IServicioDeAltaDeSuscriptores alta, IServicioDeSuscriptores suscriptores, ApplicationDbContext db)
        {
            _alta = alta;
            _suscriptores = suscriptores;
            _db = db;
        }

        /// <summary>Lo escrito en el formulario. Todo es opcional aquí: qué falta lo dice el servicio, con sus palabras.</summary>
        public class Formulario
        {
            [Display(Name = "Código del suscriptor")] public string? Codigo { get; set; }
            [Display(Name = "Nombre del suscriptor")] public string? Nombre { get; set; }
            [Display(Name = "Plan")] public int? IdPlanVersion { get; set; }

            [Display(Name = "Código de la empresa")] public string? CodigoDeEmpresa { get; set; }
            [Display(Name = "Razón social")] public string? RazonSocial { get; set; }
            [Display(Name = "Nombre comercial")] public string? NombreComercial { get; set; }
            [Display(Name = "RTN o identificador fiscal")] public string? IdentificadorFiscal { get; set; }
            [Display(Name = "País")] public string? PaisIso { get; set; }
            [Display(Name = "Moneda")] public string? MonedaIso { get; set; }
            [Display(Name = "Zona horaria")] public string? ZonaHoraria { get; set; }

            [Display(Name = "Correo")] public string? Correo { get; set; }
            [Display(Name = "Primer nombre")] public string? PrimerNombre { get; set; }
            [Display(Name = "Segundo nombre")] public string? SegundoNombre { get; set; }
            [Display(Name = "Primer apellido")] public string? PrimerApellido { get; set; }
            [Display(Name = "Segundo apellido")] public string? SegundoApellido { get; set; }
            [Display(Name = "Documento")] public string? TipoDocumento { get; set; }
            [Display(Name = "Número")] public string? Documento { get; set; }
            [Display(Name = "País emisor")] public string? PaisEmisor { get; set; }
            [Display(Name = "Fecha de nacimiento")] public DateOnly? FechaNacimiento { get; set; }

            public AltaDeSuscriptor AAlta() => new(Codigo, Nombre, IdPlanVersion ?? 0, CodigoDeEmpresa, RazonSocial, NombreComercial,
                IdentificadorFiscal, PaisIso, MonedaIso, ZonaHoraria,
                new PrimerAdministrador(Correo, PrimerNombre, SegundoNombre, PrimerApellido, SegundoApellido, TipoDocumento, Documento,
                    PaisEmisor, FechaNacimiento));
        }

        [BindProperty]
        public Formulario Datos { get; set; } = new();

        /// <summary>El código escrito para confirmar el alta.</summary>
        [BindProperty]
        public string? Confirmacion { get; set; }

        /// <summary>Lo que se va a crear, cuando los datos ya pasaron la revisión.</summary>
        public AltaPrevista? Prevista { get; private set; }

        public IReadOnlyList<string> Errores { get; private set; } = Array.Empty<string>();

        public List<SelectListItem> Planes { get; private set; } = new();
        public List<SelectListItem> Paises { get; private set; } = new();
        public List<SelectListItem> Monedas { get; private set; } = new();
        public List<SelectListItem> TiposDocumento { get; private set; } = new();

        public async Task<IActionResult> OnGetAsync(CancellationToken ct)
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            Datos = new Formulario
            {
                PaisIso = "HN", MonedaIso = "HNL", ZonaHoraria = "America/Tegucigalpa", TipoDocumento = "DNI", PaisEmisor = "HN",
            };
            return await VolverAsync(ct);
        }

        [RequierePermiso("plataforma.suscriptores.crear")]
        public async Task<IActionResult> OnPostRevisarAsync(CancellationToken ct)
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");
            if (!ModelState.IsValid) return await VolverConErroresAsync(ErroresDelFormulario(), ct);

            var revision = await _alta.RevisarAsync(Datos.AAlta(), ct);
            Prevista = revision.Prevista;
            Errores = revision.Errores;
            return await VolverAsync(ct);
        }

        [RequierePermiso("plataforma.suscriptores.crear")]
        public async Task<IActionResult> OnPostCrearAsync(CancellationToken ct)
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");
            if (!ModelState.IsValid) return await VolverConErroresAsync(ErroresDelFormulario(), ct);

            var resultado = await _alta.CrearAsync(Datos.AAlta(), Confirmacion, PersonaDeUsuarioPagina.Quien(HttpContext), EnlaceDe, ct);
            if (resultado.Ok)
            {
                var correo = Datos.Correo?.Trim().ToLowerInvariant();
                if (resultado.CorreoEnviado)
                    TempData["SuscriptoresMensaje"] = $"Suscriptor {resultado.Codigo} creado. La invitación salió a {correo}.";
                else
                    TempData["SuscriptoresAviso"] = $"Suscriptor {resultado.Codigo} creado, pero el correo a {correo} no salió. " +
                        "Entra en soporte a ese suscriptor, abre Invitaciones y usa «Reenviar».";
                return RedirectToPage("/Admin/Suscriptores/Detalle", new { id = resultado.IdTenant });
            }

            // Se muestra lo que falló y, si los datos siguen siendo válidos, la revisión para volver a confirmar.
            var revision = await _alta.RevisarAsync(Datos.AAlta(), ct);
            Prevista = revision.Prevista;
            Errores = resultado.Errores;
            return await VolverAsync(ct);
        }

        private string EnlaceDe(string token) => Url.Page("/AceptarInvitacion", null, new { token }, Request.Scheme, Request.Host.Value)!;

        private IReadOnlyList<string> ErroresDelFormulario()
            => ModelState.Values.SelectMany(v => v.Errors).Select(_ => "Hay un campo con un valor que no se entiende: revisa el plan y la fecha de nacimiento.")
                .Distinct().ToList();

        private Task<IActionResult> VolverConErroresAsync(IReadOnlyList<string> errores, CancellationToken ct)
        {
            Errores = errores;
            return VolverAsync(ct);
        }

        private async Task<IActionResult> VolverAsync(CancellationToken ct)
        {
            Planes = (await _suscriptores.PlanesDisponiblesAsync(ct))
                .Select(p => new SelectListItem($"{p.Nombre} ({p.Etiqueta})", p.IdPlanVersion.ToString())).ToList();
            Paises = await _db.Paises.AsNoTracking().Where(p => p.Activo).OrderBy(p => p.Nombre)
                .Select(p => new SelectListItem(p.Nombre, p.CodigoIso)).ToListAsync(ct);
            Monedas = await _db.Monedas.AsNoTracking().Where(m => m.Activo).OrderBy(m => m.Nombre)
                .Select(m => new SelectListItem(m.CodigoIso + " - " + m.Nombre, m.CodigoIso)).ToListAsync(ct);
            TiposDocumento = await _db.CatalogoTiposDocumento.AsNoTracking().Where(t => t.Activo && t.EsIdentidad)
                .OrderBy(t => t.Codigo == "DNI" ? 0 : 1).ThenBy(t => t.Nombre)
                .Select(t => new SelectListItem(t.Nombre, t.Codigo)).ToListAsync(ct);
            return Page();
        }
    }
}
