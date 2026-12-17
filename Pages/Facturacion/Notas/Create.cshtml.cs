using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Models.Facturacion;
using eGestion360Web.Services;
using eGestion360Web.Services.Catalogos;
using eGestion360Web.Services.Facturacion;
using eGestion360Web.Services.Permisos;

namespace eGestion360Web.Pages.Facturacion.Notas
{
    /// <summary>
    /// Nueva nota de crédito o de débito. Primero se elige la factura; con ella se muestran sus líneas (en crédito, para acreditar
    /// una parte de cada una; en débito, para escribir lo que se cobra), el punto de emisión y el motivo, que es obligatorio.
    /// </summary>
    [RequierePermiso("facturacion.nota.crear")]
    public class CreateModel : PageModel
    {
        private readonly ApplicationDbContext _db;
        private readonly INotaService _notas;
        private readonly IConfiguracionFiscalService _fiscal;

        public CreateModel(ApplicationDbContext db, INotaService notas, IConfiguracionFiscalService fiscal)
        {
            _db = db;
            _notas = notas;
            _fiscal = fiscal;
        }

        // Anulable a propósito: con «string» MVC lo exige y abrir la pantalla sin ?tipo= mostraba "The Tipo field is required."
        // NormalizarTipo() ya lo deja siempre en crédito o débito.
        [BindProperty(SupportsGet = true)] public string? Tipo { get; set; } = NotaTipo.Credito;
        /// <summary>La factura elegida; con ella la pantalla pasa de elegir factura a llenar la nota.</summary>
        [BindProperty(SupportsGet = true)] public int IdFactura { get; set; }
        [BindProperty] public NotaInput Input { get; set; } = new();

        public class NotaInput
        {
            public DateTime FechaEmision { get; set; } = ZonaHorariaHonduras.Hoy().ToDateTime(TimeOnly.MinValue);
            public int IdPuntoEmision { get; set; }
            public int? NumeroImpreso { get; set; }
            public string Motivo { get; set; } = string.Empty;
            public string? Observaciones { get; set; }

            // Quien recibe la nota de crédito
            public string? ReceptorNombre { get; set; }
            public string? ReceptorTipoDocumento { get; set; }
            public string? ReceptorDocumento { get; set; }

            public List<CreditoLineaInput> Credito { get; set; } = new();
            public List<DebitoLineaInput> Debito { get; set; } = new();
        }

        public class CreditoLineaInput
        {
            public int IdFacturaDetalle { get; set; }
            /// <summary>Nulo si la casilla llegó vacía.</summary>
            public decimal? Cantidad { get; set; }
            /// <summary>La base sin ISV; nulo si la casilla llegó vacía (el servidor toma la parte que le toca a la cantidad).</summary>
            public decimal? Importe { get; set; }
        }

        public class DebitoLineaInput
        {
            public string? Descripcion { get; set; }
            public decimal? Cantidad { get; set; }
            /// <summary>Nulo si la casilla llegó vacía: no es lo mismo que un precio de cero.</summary>
            public decimal? PrecioUnitario { get; set; }
            public int? IdImpuesto { get; set; }
        }

        // ── Lo que la pantalla muestra ───────────────────────────────────

        public bool EsCredito => Tipo == NotaTipo.Credito;
        public List<FacturaOption> FacturasDisponibles { get; private set; } = new();
        public FacturaDeOrigen? Factura { get; private set; }
        public IReadOnlyList<PuntoParaEmitir> Puntos { get; private set; } = Array.Empty<PuntoParaEmitir>();
        public string? FaltaParaEmitir { get; private set; }
        public List<ImpuestoOption> Impuestos { get; private set; } = new();

        public sealed class FacturaOption
        {
            public int Id { get; set; }
            public string Display { get; set; } = "";
        }

        public sealed record ImpuestoOption(int Id, string Nombre, decimal Tasa);

        public sealed class FacturaDeOrigen
        {
            public int Id { get; set; }
            public string Numero { get; set; } = "";
            public string Cliente { get; set; } = "";
            public DateTime Fecha { get; set; }
            public string TipoVenta { get; set; } = "";
            public string Moneda { get; set; } = "HNL";
            public decimal Total { get; set; }
            public decimal Saldo { get; set; }
            public decimal CobradoNeto { get; set; }
            public decimal AcreditadoPrevio { get; set; }
            public bool Exonerado { get; set; }
            public IReadOnlyList<LineaDeOrigen> Lineas { get; set; } = Array.Empty<LineaDeOrigen>();
        }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            NormalizarTipo();
            await CargarAsync(AuthHelper.GetEmpresaId(HttpContext) ?? 0, precargar: true);
            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            NormalizarTipo();
            int idEmpresa = AuthHelper.GetEmpresaId(HttpContext) ?? 0;
            var usuario = HttpContext.Session.GetString("Username") ?? "system";

            var servicio = new EmitirNotaInput
            {
                IdEmpresa       = idEmpresa,
                Tipo            = Tipo ?? NotaTipo.Credito,
                IdFacturaOrigen = IdFactura,
                IdPuntoEmision  = Input.IdPuntoEmision,
                NumeroImpreso   = Input.NumeroImpreso,
                FechaEmision    = Input.FechaEmision,
                Motivo          = Input.Motivo,
                Observaciones   = Input.Observaciones,
                Usuario         = usuario
            };

            if (EsCredito)
            {
                servicio.Receptor = new DatosDelAdquirente(Input.ReceptorNombre, Input.ReceptorTipoDocumento, Input.ReceptorDocumento);
                // Las filas que quedaron sin tocar (nada de cantidad ni de importe) no cuentan.
                servicio.LineasCredito = (Input.Credito ?? new())
                    .Where(l => (l.Cantidad ?? 0m) > 0m || (l.Importe ?? 0m) > 0m)
                    .Select(l => new LineaDeCreditoInput(l.IdFacturaDetalle, l.Cantidad ?? 0m, l.Importe))
                    .ToList();
            }
            else
            {
                var lineas = (Input.Debito ?? new())
                    .Where(l => !string.IsNullOrWhiteSpace(l.Descripcion) || (l.Cantidad ?? 0m) > 0m || (l.PrecioUnitario ?? 0m) > 0m)
                    .ToList();

                // Sin esto un precio en blanco se emitiría como cero.
                var sinPrecio = lineas.Select((l, i) => (l.PrecioUnitario, Numero: i + 1)).Where(x => x.PrecioUnitario is null).ToList();
                if (sinPrecio.Count > 0)
                {
                    foreach (var l in sinPrecio) ModelState.AddModelError(string.Empty, $"Línea {l.Numero}: escriba el precio.");
                    await CargarAsync(idEmpresa, precargar: false);
                    return Page();
                }

                servicio.LineasDebito = lineas
                    .Select(l => new LineaDeDebitoInput(null, l.Descripcion ?? string.Empty, l.Cantidad ?? 0m, l.PrecioUnitario!.Value, l.IdImpuesto))
                    .ToList();
            }

            var r = await _notas.EmitirAsync(servicio);
            if (!r.Ok)
            {
                foreach (var e in r.Errores) ModelState.AddModelError(string.Empty, e);
                await CargarAsync(idEmpresa, precargar: false);
                return Page();
            }

            TempData["NotasMessage"] = $"Nota de {Tipo} {NumeracionFiscal.Visible(r.Serie, r.Numero)} emitida."
                + (r.SaldoFavor > 0m ? $" Quedó {r.SaldoFavor:N2} a favor del cliente." : "");
            return RedirectToPage("Details", new { id = r.IdNota });
        }

        private void NormalizarTipo()
        {
            Tipo = (Tipo ?? NotaTipo.Credito).ToLowerInvariant();
            if (Tipo != NotaTipo.Credito && Tipo != NotaTipo.Debito) Tipo = NotaTipo.Credito;
        }

        private async Task CargarAsync(int idEmpresa, bool precargar)
        {
            FacturasDisponibles = await _db.Facturas.AsNoTracking()
                .Include(f => f.Cliente)
                .Where(f => f.IdEmpresa == idEmpresa && !f.Eliminado
                         && f.Estado != FacturaEstado.Anulada && f.Estado != FacturaEstado.Borrador)
                .OrderByDescending(f => f.FechaEmision).ThenByDescending(f => f.IdFactura)
                .Take(500)
                .Select(f => new FacturaOption
                {
                    Id = f.IdFactura,
                    Display = (f.NumeroFiscal ?? f.Serie + "-" + f.Numero) + " · " + f.Cliente.RazonSocial + " · " + f.Total.ToString("N2") + " " + f.Moneda
                })
                .ToListAsync();

            if (IdFactura <= 0) return;

            var factura = await _db.Facturas.AsNoTracking()
                .Include(f => f.Cliente)
                .Include(f => f.Detalle)
                .FirstOrDefaultAsync(f => f.IdFactura == IdFactura && f.IdEmpresa == idEmpresa && !f.Eliminado);
            if (factura is null || factura.Estado == FacturaEstado.Anulada || factura.Estado == FacturaEstado.Borrador)
            {
                ModelState.AddModelError(string.Empty, "La factura elegida no existe o no admite notas (está anulada o sin emitir).");
                IdFactura = 0;
                return;
            }

            var componentes = await SaldoDeFactura.LeerAsync(_db, factura);
            Factura = new FacturaDeOrigen
            {
                Id               = factura.IdFactura,
                Numero           = NumeracionFiscal.Visible(factura.Serie, factura.Numero),
                Cliente          = factura.Cliente.RazonSocial,
                Fecha            = factura.FechaEmision,
                TipoVenta        = factura.TipoVenta,
                Moneda           = factura.Moneda,
                Total            = factura.Total,
                Saldo            = componentes.Saldo,
                CobradoNeto      = componentes.CobradoNeto,
                AcreditadoPrevio = await OrigenDeNota.ImporteAcreditadoAsync(_db, factura),
                Exonerado        = factura.TipoAdquirente == TiposDeAdquirente.Exonerado,
                Lineas           = await OrigenDeNota.LineasAsync(_db, factura)
            };

            if (precargar)
            {
                // Quien recibe la nota casi siempre es quien recibió la factura.
                Input.ReceptorNombre        = factura.AdquirenteNombre ?? factura.Cliente.RazonSocial;
                Input.ReceptorTipoDocumento = factura.AdquirenteTipoDocumento;
                Input.ReceptorDocumento     = factura.AdquirenteDocumento ?? factura.Cliente.IdentificadorFiscal;
            }

            var tipoDocumento = EsCredito ? TipoDocumentoFiscal.NotaCredito : TipoDocumentoFiscal.NotaDebito;
            Puntos = await _fiscal.PuntosParaEmitirAsync(idEmpresa, tipoDocumento);
            if (precargar && Puntos.Count == 1) Input.IdPuntoEmision = Puntos[0].IdPuntoEmision;
            if (Puntos.Count == 0)
                FaltaParaEmitir = $"Ningún punto de emisión tiene un CAI de {NumeracionFiscal.NombreDelDocumento(tipoDocumento)} vigente con números disponibles. "
                    + "Regístrelo en Configuración fiscal.";

            if (!EsCredito)
            {
                Impuestos = (await _db.Impuestos.AsNoTracking()
                        .Where(i => i.IdEmpresa == idEmpresa && i.Activo && !i.Eliminado)
                        .OrderBy(i => i.Tasa)
                        .ToListAsync())
                    .Where(TratamientoDeImpuesto.SirveEnUnaLinea)
                    .Select(i => new ImpuestoOption(i.IdImpuesto, i.Nombre, i.Tasa))
                    .ToList();
                if (Input.Debito.Count == 0) Input.Debito.Add(new DebitoLineaInput { Cantidad = 1m });
            }
        }

        public static string Tasa(decimal tasa) => tasa.ToString("0.##", CultureInfo.InvariantCulture);
    }
}
