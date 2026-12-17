using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Models.Facturacion;

namespace eGestion360Web.Services.Facturacion
{
    /// <summary>
    /// Todo lo que mueve lo que una factura debe, aparte de la factura misma. La factura no cambia después de emitida (ni su total ni
    /// sus líneas): lo que debe sale de sumar y restar estos movimientos.
    /// </summary>
    /// <param name="Total">El total de la factura, tal como se emitió.</param>
    /// <param name="AlContado">Una venta al contado se cobra al emitirla.</param>
    /// <param name="NotasDeDebito">Lo que se le cobró de más con notas de débito.</param>
    /// <param name="CreditoAplicado">Lo que las notas de crédito de esta factura bajaron de su deuda.</param>
    /// <param name="PagosAplicados">Lo que los recibos aplicaron a esta factura.</param>
    /// <param name="NotasAplicadas">Lo que se aplicó a esta factura del saldo a favor de notas de crédito.</param>
    /// <param name="FavorGenerado">Lo que las notas de crédito de esta factura dejaron a favor del cliente (ya cobrado, ahora suyo).</param>
    public sealed record ComponentesDeSaldo(
        decimal Total, bool AlContado, decimal NotasDeDebito, decimal CreditoAplicado, decimal PagosAplicados,
        decimal NotasAplicadas, decimal FavorGenerado)
    {
        /// <summary>Lo que el cliente todavía debe de esta factura.</summary>
        public decimal Saldo => Math.Max(0m,
            Total - (AlContado ? Total : 0m) + NotasDeDebito - CreditoAplicado - PagosAplicados - NotasAplicadas);

        /// <summary>
        /// Lo que el cliente ya pagó de esta factura y todavía no le fue devuelto ni dejado a su favor: es lo máximo que una nota
        /// de crédito puede dejarle a favor.
        /// </summary>
        public decimal CobradoNeto => Math.Max(0m, (AlContado ? Total : 0m) + PagosAplicados + NotasAplicadas - FavorGenerado);

        public bool HayMovimientos =>
            PagosAplicados > 0m || CreditoAplicado > 0m || NotasAplicadas > 0m || (AlContado && NotasDeDebito > 0m);

        public string Estado => Saldo <= 0m
            ? (HayMovimientos ? FacturaEstado.Pagada : FacturaEstado.Emitida)
            : (HayMovimientos ? FacturaEstado.ParcialmentePagada : FacturaEstado.Emitida);
    }

    public static class SaldoDeFactura
    {
        /// <summary>
        /// Lee los movimientos de la factura. Si se va a anular un pago (<paramref name="excluirPago"/>), sus aplicaciones no
        /// cuentan aunque todavía no se hayan borrado de la base.
        /// </summary>
        public static async Task<ComponentesDeSaldo> LeerAsync(
            ApplicationDbContext db, Factura factura, int? excluirPago = null, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(db);
            ArgumentNullException.ThrowIfNull(factura);

            // Se suma en memoria: son pocas filas por factura y así no depende de lo que el proveedor sepa sumar.
            var notas = await db.Notas.AsNoTracking()
                .Where(n => n.IdFacturaOrigen == factura.IdFactura && n.IdEmpresa == factura.IdEmpresa
                            && !n.Eliminado && n.Estado == "emitida")
                .Select(n => new { n.Tipo, n.Monto, n.AplicadoAFactura, n.SaldoFavorInicial })
                .ToListAsync(ct);

            var pagos = await db.PagoAplicaciones.AsNoTracking()
                .Where(a => a.IdFactura == factura.IdFactura && (excluirPago == null || a.IdPago != excluirPago))
                .Select(a => a.Monto)
                .ToListAsync(ct);

            var deNotas = await db.NotaAplicaciones.AsNoTracking()
                .Where(a => a.IdFactura == factura.IdFactura)
                .Select(a => a.Monto)
                .ToListAsync(ct);

            var debitos = notas.Where(n => n.Tipo == NotaTipo.Debito).ToList();
            var creditos = notas.Where(n => n.Tipo == NotaTipo.Credito).ToList();

            return new ComponentesDeSaldo(
                factura.Total,
                factura.TipoVenta == FacturaTipoVenta.Contado,
                debitos.Sum(n => n.Monto),
                creditos.Sum(n => n.AplicadoAFactura),
                pagos.Sum(),
                deNotas.Sum(),
                creditos.Sum(n => n.SaldoFavorInicial));
        }

        /// <summary>Lee los movimientos y deja en la factura su saldo y su estado de cobro (una anulada no se toca).</summary>
        public static async Task<ComponentesDeSaldo> RecalcularAsync(
            ApplicationDbContext db, Factura factura, int? excluirPago = null, CancellationToken ct = default)
        {
            var componentes = await LeerAsync(db, factura, excluirPago, ct);
            Aplicar(factura, componentes);
            return componentes;
        }

        public static void Aplicar(Factura factura, ComponentesDeSaldo componentes)
        {
            if (factura.Estado == FacturaEstado.Anulada || factura.Estado == FacturaEstado.Borrador) return;
            factura.SaldoPendiente = componentes.Saldo;
            factura.Estado = componentes.Estado;
        }
    }
}
