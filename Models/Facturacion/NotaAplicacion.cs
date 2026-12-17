using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using eGestion360Web.Models.Plataforma;

namespace eGestion360Web.Models.Facturacion
{
    /// <summary>
    /// Una parte del saldo a favor de una nota de crédito, aplicada a otra factura del mismo cliente (script 057). Hace con la nota lo
    /// que <see cref="PagoAplicacion"/> hace con un pago: baja lo que esa factura debe.
    /// </summary>
    [Table("nota_aplicaciones")]
    public class NotaAplicacion : ITenantEntity
    {
        [Key]
        [Column("id_aplicacion")]
        public int IdAplicacion { get; set; }

        [Column("id_tenant")]
        public int IdTenant { get; set; }

        [Column("id_nota")]
        public int IdNota { get; set; }

        [Column("id_factura")]
        public int IdFactura { get; set; }

        [Column("monto", TypeName = "decimal(18,2)")]
        public decimal Monto { get; set; }

        [Column("fecha_aplicacion")]
        public DateTime FechaAplicacion { get; set; }

        [StringLength(100), Column("creado_por")]
        public string CreadoPor { get; set; } = string.Empty;

        public Nota Nota { get; set; } = null!;
        public Factura Factura { get; set; } = null!;
    }
}
