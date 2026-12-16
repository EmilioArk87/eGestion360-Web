using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Models.Facturacion;
using eGestion360Web.Services;
using eGestion360Web.Services.Catalogos;
using eGestion360Web.Services.Facturacion;
using eGestion360Web.Services.Permisos;

namespace eGestion360Web.Pages.Facturacion
{
    [RequierePermiso("facturacion.factura.crear")]
    public class CreateModel : PageModel
    {
        private readonly ApplicationDbContext _db;
        private readonly IFacturacionService _facturas;
        private readonly IConfiguracionFiscalService _fiscal;
        public CreateModel(ApplicationDbContext db, IFacturacionService facturas, IConfiguracionFiscalService fiscal)
        {
            _db = db;
            _facturas = facturas;
            _fiscal = fiscal;
        }

        [BindProperty] public FacturaInput Input { get; set; } = new();

        public class FacturaInput
        {
            public int IdCliente { get; set; }
            public string TipoVenta { get; set; } = "contado";
            public DateTime FechaEmision { get; set; } = ZonaHorariaHonduras.Hoy().ToDateTime(TimeOnly.MinValue);
            public int? IdFormaPago { get; set; }
            public int? IdCondicionPago { get; set; }
            public string Moneda { get; set; } = "HNL";
            public decimal TipoCambio { get; set; } = 1m;
            public int IdPuntoEmision { get; set; }
            public int? NumeroImpreso { get; set; }

            // Comprador: solo cuenta lo que pide su tipo. El nombre y documento son del consumidor final; el RTN, de los demás.
            public string? TipoAdquirente { get; set; }
            public string? AdquirenteNombre { get; set; }
            public string? AdquirenteTipoDocumento { get; set; }
            public string? AdquirenteDocumento { get; set; }
            public string? AdquirenteRtn { get; set; }
            public string? OrdenCompraExenta { get; set; }
            public string? ConstanciaExonerado { get; set; }
            public string? RegistroAgroindustrial { get; set; }

            public string? Observaciones { get; set; }
            public decimal DescuentoGlobal { get; set; }
            public decimal Retencion { get; set; }
            public List<LineaInput> Lineas { get; set; } = new();
        }

        public class LineaInput
        {
            public int? IdProducto { get; set; }
            public string Descripcion { get; set; } = string.Empty;
            public decimal Cantidad { get; set; }
            /// <summary>Nulo si la casilla llegó vacía: no es lo mismo que un precio de cero.</summary>
            public decimal? PrecioUnitario { get; set; }
            public decimal DescuentoPorc { get; set; }
            public int? IdImpuesto { get; set; }
        }

        public async Task<IActionResult> OnGetAsync()
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            await CargarListasAsync(AuthHelper.GetEmpresaId(HttpContext) ?? 0);
            if (Puntos.Count == 1) Input.IdPuntoEmision = Puntos[0].IdPuntoEmision;
            return Page();
        }

        /// <summary>Lo que la pantalla necesita saber del cliente elegido para pedir los datos del comprador.</summary>
        public async Task<IActionResult> OnGetCompradorAsync(int idCliente)
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            var comprador = await CompradorAsync(AuthHelper.GetEmpresaId(HttpContext) ?? 0, idCliente);
            return comprador is null ? NotFound() : new JsonResult(comprador);
        }

        public async Task<IActionResult> OnPostAsync()
        {
            if (!AuthHelper.IsAuthenticated(HttpContext)) return RedirectToPage("/Login");

            int idEmpresa = AuthHelper.GetEmpresaId(HttpContext) ?? 0;
            var usuario = HttpContext.Session.GetString("Username") ?? "system";

            // Limpiar líneas vacías (las que el usuario añadió y dejó sin tocar)
            Input.Lineas = (Input.Lineas ?? new List<LineaInput>())
                .Where(l => !string.IsNullOrWhiteSpace(l.Descripcion) || l.Cantidad > 0 || l.PrecioUnitario > 0)
                .ToList();

            // Sin esto un precio en blanco se emitiría como cero.
            var sinPrecio = Input.Lineas.Select((l, i) => (l.PrecioUnitario, Numero: i + 1)).Where(x => x.PrecioUnitario is null).ToList();
            if (sinPrecio.Count > 0)
            {
                foreach (var l in sinPrecio) ModelState.AddModelError(string.Empty, $"Línea {l.Numero}: escriba el precio.");
                await CargarListasAsync(idEmpresa);
                return Page();
            }

            var serviceInput = new EmitirFacturaInput
            {
                IdEmpresa       = idEmpresa,
                IdCliente       = Input.IdCliente,
                TipoVenta       = Input.TipoVenta,
                FechaEmision    = Input.FechaEmision,
                IdFormaPago     = Input.IdFormaPago,
                IdCondicionPago = Input.IdCondicionPago,
                Moneda          = Input.Moneda,
                TipoCambio      = Input.TipoCambio,
                IdPuntoEmision  = Input.IdPuntoEmision,
                NumeroImpreso   = Input.NumeroImpreso,
                TipoAdquirente  = Input.TipoAdquirente,
                Adquirente      = new DatosDelAdquirente(
                    Input.AdquirenteNombre,
                    Input.AdquirenteTipoDocumento,
                    Input.TipoAdquirente == TiposDeAdquirente.ConsumidorFinal ? Input.AdquirenteDocumento : Input.AdquirenteRtn,
                    Input.OrdenCompraExenta,
                    Input.ConstanciaExonerado,
                    Input.RegistroAgroindustrial),
                Observaciones   = Input.Observaciones,
                DescuentoGlobal = Input.DescuentoGlobal,
                Retencion       = Input.Retencion,
                Usuario         = usuario,
                Lineas          = Input.Lineas.Select(l => new EmitirFacturaLinea
                {
                    IdProducto     = l.IdProducto,
                    Descripcion    = l.Descripcion,
                    Cantidad       = l.Cantidad,
                    PrecioUnitario = l.PrecioUnitario!.Value,
                    DescuentoPorc  = l.DescuentoPorc,
                    IdImpuesto     = l.IdImpuesto
                }).ToList()
            };

            var result = await _facturas.EmitirAsync(serviceInput);

            if (!result.Ok)
            {
                foreach (var err in result.Errores) ModelState.AddModelError(string.Empty, err);
                await CargarListasAsync(idEmpresa);
                return Page();
            }

            TempData["FacturasMessage"] = $"Factura {NumeracionFiscal.Visible(result.Serie, result.Numero)} emitida correctamente.";
            return RedirectToPage("Details", new { id = result.IdFactura });
        }

        // ── Helpers de UI ────────────────────────────────────────────────

        public class ProductoOption
        {
            public int Id { get; set; }
            public string Codigo { get; set; } = "";
            public string Descripcion { get; set; } = "";
            public decimal Precio { get; set; }
            public int? IdImpuestoDefault { get; set; }
        }

        public List<ProductoOption> Productos { get; private set; } = new();

        /// <summary>Puntos de emisión desde los que se puede facturar hoy.</summary>
        public IReadOnlyList<PuntoParaEmitir> Puntos { get; private set; } = Array.Empty<PuntoParaEmitir>();

        /// <summary>Qué falta para poder emitir; nulo si ya se puede.</summary>
        public string? FaltaParaEmitir { get; private set; }

        /// <summary>La empresa no tiene ningún impuesto que sirva en una línea, y cada línea exige uno.</summary>
        public bool SinImpuestos { get; private set; }

        /// <summary>Una venta a consumidor final que lo supere (en lempiras) exige nombre y documento.</summary>
        public decimal MontoIdentificacion { get; private set; } = FiscalDatosEmisor.MontoIdentificacionPorDefecto;

        /// <summary>Impuestos de tasa 0 que son de alícuota cero y no exentos.</summary>
        public List<int> ImpuestosDeTasaCero { get; private set; } = new();

        /// <summary>El comprador del cliente ya elegido (al volver de un rechazo); nulo si no hay cliente.</summary>
        public CompradorDelCliente? Comprador { get; private set; }

        public sealed record CompradorDelCliente(
            string Tipo, bool PuedeSerExonerado, string Nombre, string? Rtn, string? Constancia, string? Registro);

        private async Task<CompradorDelCliente?> CompradorAsync(int idEmpresa, int idCliente)
        {
            var c = await _db.Clientes.AsNoTracking()
                .Where(x => x.IdCliente == idCliente && x.IdEmpresa == idEmpresa && !x.Eliminado)
                .Select(x => new { x.RazonSocial, x.IdentificadorFiscal, x.TipoAdquirente, x.ConstanciaExonerado, x.RegistroAgroindustrial })
                .FirstOrDefaultAsync();
            if (c is null) return null;

            var exonerado = c.TipoAdquirente == TiposDeAdquirente.Exonerado;
            return new CompradorDelCliente(
                ReglasDelAdquirente.TipoPorDefecto(c.TipoAdquirente, c.IdentificadorFiscal),
                exonerado,
                c.RazonSocial,
                ReglasDelAdquirente.RtnValido(c.IdentificadorFiscal) ? c.IdentificadorFiscal : null,
                exonerado ? c.ConstanciaExonerado : null,
                exonerado ? c.RegistroAgroindustrial : null);
        }

        private async Task CargarListasAsync(int idEmpresa)
        {
            Puntos = await _fiscal.PuntosParaEmitirAsync(idEmpresa, TipoDocumentoFiscal.Factura);
            var monto = await _db.FiscalDatosEmisor.Where(e => e.IdEmpresa == idEmpresa)
                .Select(e => (decimal?)e.MontoIdentificacionConsumidor)
                .FirstOrDefaultAsync();
            if (monto is not null) MontoIdentificacion = monto.Value;
            if (Input.IdCliente > 0) Comprador = await CompradorAsync(idEmpresa, Input.IdCliente);
            ImpuestosDeTasaCero = await _db.Impuestos
                .Where(i => i.IdEmpresa == idEmpresa && i.EsTasaCero && !i.Eliminado)
                .Select(i => i.IdImpuesto)
                .ToListAsync();

            if (monto is null)
                FaltaParaEmitir = "Faltan los datos del emisor.";
            else if (Puntos.Count == 0)
                FaltaParaEmitir = "Ningún punto de emisión tiene un CAI vigente con números disponibles.";

            ViewData["Clientes"] = new SelectList(
                await _db.Clientes
                    .Where(c => c.IdEmpresa == idEmpresa && c.Activo && !c.Eliminado)
                    .OrderBy(c => c.RazonSocial)
                    .Select(c => new { c.IdCliente, Display = c.RazonSocial + " (" + c.Codigo + ")" })
                    .ToListAsync(),
                "IdCliente", "Display");

            ViewData["FormasPago"] = new SelectList(
                await _db.FormasPago
                    .Where(f => f.IdEmpresa == idEmpresa && f.Activo && !f.Eliminado)
                    .OrderBy(f => f.Nombre)
                    .Select(f => new { f.IdFormaPago, f.Nombre })
                    .ToListAsync(),
                "IdFormaPago", "Nombre");

            // Se ofrece lo mismo que la emisión acepta. La condición solo se usa en ventas a crédito: las de contado no van.
            ViewData["CondicionesPago"] = new SelectList(
                await _db.CondicionesPago
                    .Where(c => c.IdEmpresa == idEmpresa && c.Activo && !c.Eliminado
                        && c.Tipo != TipoDeCondicion.Contado.Clave && c.DiasCredito > 0)
                    .OrderBy(c => c.Nombre)
                    .Select(c => new { c.IdCondicionPago, c.Nombre })
                    .ToListAsync(),
                "IdCondicionPago", "Nombre");

            var impuestos = (await _db.Impuestos.AsNoTracking()
                    .Where(i => i.IdEmpresa == idEmpresa && i.Activo && !i.Eliminado)
                    .OrderBy(i => i.Tasa)
                    .ToListAsync())
                .Where(TratamientoDeImpuesto.SirveEnUnaLinea)
                .ToList();
            SinImpuestos = impuestos.Count == 0;
            ViewData["Impuestos"] = new SelectList(
                impuestos.Select(i => new { i.IdImpuesto, Display = i.Nombre + " (" + i.Tasa.ToString("0.##", CultureInfo.InvariantCulture) + "%)" }),
                "IdImpuesto", "Display");

            Productos = await _db.ProductosServicios
                .Where(p => p.IdEmpresa == idEmpresa && p.Activo && !p.Eliminado)
                .OrderBy(p => p.Codigo)
                .Select(p => new ProductoOption
                {
                    Id = p.IdProducto,
                    Codigo = p.Codigo,
                    Descripcion = p.Descripcion,
                    Precio = p.PrecioDefault,
                    IdImpuestoDefault = p.IdImpuestoDefault
                })
                .ToListAsync();
        }
    }
}
