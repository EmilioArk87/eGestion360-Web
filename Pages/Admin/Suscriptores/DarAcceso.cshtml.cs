using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Services;
using eGestion360Web.Services.Permisos;
using eGestion360Web.Services.Personas;
using eGestion360Web.Services.Plataforma;

namespace eGestion360Web.Pages.Admin.Suscriptores
{
    /// <summary>
    /// Dar acceso a un suscriptor a una cuenta que ya existe (F1.9d, D86): se busca la cuenta, se elige la empresa y qué podrá hacer, y quién
    /// es esa cuenta aquí: una persona ya registrada en el suscriptor o una nueva con los datos escritos (no se copia nada de otro). Todo viaja
    /// por POST: ningún dato personal va en la dirección. Las reglas están en <see cref="ServicioDeAccesos"/>.
    /// </summary>
    [RequierePermiso("plataforma.accesos.editar")]
    public class DarAccesoModel : PageModel
    {
        private readonly IServicioDeAccesos _accesos;
        private readonly ApplicationDbContext _db;

        public DarAccesoModel(IServicioDeAccesos accesos, ApplicationDbContext db)
        {
            _accesos = accesos;
            _db = db;
        }

        /// <summary>Lo escrito en el formulario. Todo es opcional aquí: qué falta lo dice el servicio, con sus palabras.</summary>
        public class Formulario
        {
            [Display(Name = "Correo o usuario de la cuenta")] public string? Cuenta { get; set; }
            [Display(Name = "Empresa")] public int? IdEmpresa { get; set; }

            /// <summary>«admin» o el número del rol.</summary>
            [Display(Name = "Qué podrá hacer")] public string? Acceso { get; set; }

            [Display(Name = "Nombre o documento")] public string? Buscar { get; set; }

            /// <summary>La persona ya registrada que se eligió; vacío si se escriben sus datos.</summary>
            public int? IdPersona { get; set; }

            [Display(Name = "Primer nombre")] public string? PrimerNombre { get; set; }
            [Display(Name = "Segundo nombre")] public string? SegundoNombre { get; set; }
            [Display(Name = "Primer apellido")] public string? PrimerApellido { get; set; }
            [Display(Name = "Segundo apellido")] public string? SegundoApellido { get; set; }
            [Display(Name = "Documento")] public string? TipoDocumento { get; set; }
            [Display(Name = "Número")] public string? Documento { get; set; }
            [Display(Name = "País emisor")] public string? PaisEmisor { get; set; }
            [Display(Name = "Fecha de nacimiento")] public DateOnly? FechaNacimiento { get; set; }
            [Display(Name = "Es otra persona, distinta de las parecidas")] public bool EsOtraPersona { get; set; }

            [Display(Name = "Motivo")] public string? Motivo { get; set; }
            public string? Confirmacion { get; set; }
        }

        [BindProperty(SupportsGet = true)]
        public int Id { get; set; }

        [BindProperty]
        public Formulario Datos { get; set; } = new();

        public OpcionesDeAcceso Opciones { get; private set; } = null!;

        public CuentaParaAcceso? Cuenta { get; private set; }

        public IReadOnlyList<PersonaParaUsuario> Encontradas { get; private set; } = Array.Empty<PersonaParaUsuario>();

        /// <summary>Verdadero después de pulsar «Buscar»: permite decir que no hubo resultados.</summary>
        public bool SeBusco { get; private set; }

        public IReadOnlyList<PersonaParecida> Parecidas { get; private set; } = Array.Empty<PersonaParecida>();

        public IReadOnlyList<string> Errores { get; private set; } = Array.Empty<string>();

        public List<SelectListItem> Paises { get; private set; } = new();
        public List<SelectListItem> TiposDocumento { get; private set; } = new();

        public async Task<IActionResult> OnGetAsync(CancellationToken ct)
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            Datos = new Formulario { TipoDocumento = "DNI", PaisEmisor = "HN" };
            return await CargarAsync(ct);
        }

        /// <summary>Muestra de quién es la cuenta escrita y busca personas, sin cambiar nada.</summary>
        [RequierePermiso("plataforma.accesos.editar")]
        public async Task<IActionResult> OnPostBuscarAsync(CancellationToken ct)
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            if (!string.IsNullOrWhiteSpace(Datos.Buscar))
            {
                SeBusco = true;
                Encontradas = await _accesos.BuscarPersonasAsync(Id, Datos.Buscar, Quien(), ct);
            }
            return await CargarAsync(ct);
        }

        [RequierePermiso("plataforma.accesos.editar")]
        public async Task<IActionResult> OnPostDarAsync(CancellationToken ct)
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");
            if (!ModelState.IsValid)
            {
                Errores = new[] { "Hay un campo con un valor que no se entiende: revisa la empresa y la fecha de nacimiento." };
                return await CargarAsync(ct);
            }

            var esAdministrador = Datos.Acceso == "admin";
            var idRol = int.TryParse(Datos.Acceso, out var numero) ? numero : (int?)null;
            var datosDePersona = Datos.IdPersona != null ? null : new PersonaDatosInput
            {
                PrimerNombre = Datos.PrimerNombre, SegundoNombre = Datos.SegundoNombre, PrimerApellido = Datos.PrimerApellido,
                SegundoApellido = Datos.SegundoApellido, TipoDocumento = Datos.TipoDocumento, Documento = Datos.Documento,
                PaisEmisor = Datos.PaisEmisor, FechaNacimiento = Datos.FechaNacimiento,
            };

            var resultado = await _accesos.ConcederAsync(new ConcesionDeAcceso(Id, Datos.Cuenta, Datos.IdEmpresa ?? 0, esAdministrador, idRol,
                Datos.IdPersona, datosDePersona, Datos.EsOtraPersona, Datos.Motivo, Datos.Confirmacion), Quien(), ct);
            if (resultado.Ok)
            {
                TempData["AccesosMensaje"] = "Acceso concedido. La persona lo verá la próxima vez que entre.";
                return RedirectToPage("/Admin/Suscriptores/Accesos", new { id = Id });
            }

            Errores = resultado.Errores;
            Parecidas = resultado.Parecidas ?? Array.Empty<PersonaParecida>();
            return await CargarAsync(ct);
        }

        private QuienOperaUsuarios Quien()
            => new(AuthHelper.EnPlataforma(HttpContext), null, AuthHelper.GetNombreUsuario(HttpContext) ?? "operador");

        private async Task<IActionResult> CargarAsync(CancellationToken ct)
        {
            var opciones = await _accesos.OpcionesAsync(Id, ct);
            if (opciones == null) return NotFound();
            Opciones = opciones;

            if (!string.IsNullOrWhiteSpace(Datos.Cuenta)) Cuenta = await _accesos.BuscarCuentaAsync(Id, Datos.Cuenta, ct);

            // La persona ya elegida sigue a la vista aunque no se vuelva a buscar.
            if (Datos.IdPersona is { } elegida && Encontradas.All(p => p.IdPersona != elegida) && !string.IsNullOrWhiteSpace(Datos.Buscar))
                Encontradas = await _accesos.BuscarPersonasAsync(Id, Datos.Buscar, Quien(), ct);

            Paises = await _db.Paises.AsNoTracking().Where(p => p.Activo).OrderBy(p => p.Nombre)
                .Select(p => new SelectListItem(p.Nombre, p.CodigoIso)).ToListAsync(ct);
            TiposDocumento = await _db.CatalogoTiposDocumento.AsNoTracking().Where(t => t.Activo && t.EsIdentidad)
                .OrderBy(t => t.Codigo == "DNI" ? 0 : 1).ThenBy(t => t.Nombre)
                .Select(t => new SelectListItem(t.Nombre, t.Codigo)).ToListAsync(ct);
            return Page();
        }
    }
}
