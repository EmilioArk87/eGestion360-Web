using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Models.Facturacion;

namespace eGestion360Web.Services.Facturacion
{
    /// <summary>
    /// Lo que una factura ofrece a una nota de crédito: sus líneas, con lo que ya se acreditó de cada una. La usan el servicio al
    /// emitir y la pantalla al mostrar cuánto queda disponible.
    /// </summary>
    public static class OrigenDeNota
    {
        /// <param name="factura">La factura, con sus líneas cargadas (<c>Include(f =&gt; f.Detalle)</c>).</param>
        public static async Task<IReadOnlyList<LineaDeOrigen>> LineasAsync(ApplicationDbContext db, Factura factura, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(db);
            ArgumentNullException.ThrowIfNull(factura);

            var previas = await (
                    from d in db.NotaDetalles.AsNoTracking()
                    join n in db.Notas.AsNoTracking() on d.IdNota equals n.IdNota
                    where n.IdFacturaOrigen == factura.IdFactura && n.IdEmpresa == factura.IdEmpresa && n.Tipo == NotaTipo.Credito
                          && n.Estado == "emitida" && !n.Eliminado && d.IdFacturaDetalle != null
                    select new { d.IdFacturaDetalle, d.Cantidad, d.BaseImponible, d.MontoImpuesto })
                .ToListAsync(ct);

            return factura.Detalle.OrderBy(d => d.NumeroLinea).Select(d =>
            {
                var delaLinea = previas.Where(p => p.IdFacturaDetalle == d.IdFacturaDetalle).ToList();
                return new LineaDeOrigen(
                    d.IdFacturaDetalle, d.NumeroLinea, d.IdProducto, d.Descripcion, d.Cantidad, d.PrecioUnitario, d.IdImpuesto,
                    d.ImpuestoTasa,
                    // Una línea anterior al script 055 no dice su clase: con tasa es gravada y sin ella, exenta.
                    d.ClaseIsv ?? (d.ImpuestoTasa > 0m ? ClasesDeIsv.Gravado : ClasesDeIsv.Exento),
                    d.BaseImponible, d.MontoImpuesto,
                    delaLinea.Sum(p => p.Cantidad), delaLinea.Sum(p => p.BaseImponible), delaLinea.Sum(p => p.MontoImpuesto));
            }).ToList();
        }

        /// <summary>Lo que las notas de crédito emitidas ya acreditaron de la factura (base más ISV).</summary>
        public static async Task<decimal> ImporteAcreditadoAsync(ApplicationDbContext db, Factura factura, CancellationToken ct = default)
        {
            var montos = await db.Notas.AsNoTracking()
                .Where(n => n.IdFacturaOrigen == factura.IdFactura && n.IdEmpresa == factura.IdEmpresa && n.Tipo == NotaTipo.Credito
                            && n.Estado == "emitida" && !n.Eliminado)
                .Select(n => n.Monto)
                .ToListAsync(ct);
            return montos.Sum();
        }
    }
}
