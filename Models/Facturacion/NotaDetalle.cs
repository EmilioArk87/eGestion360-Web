using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using eGestion360Web.Models.Catalogos;
using eGestion360Web.Models.Plataforma;

namespace eGestion360Web.Models.Facturacion
{
    /// <summary>
    /// Una línea de una nota de crédito o de débito (script 057). En una nota de crédito sale de una línea de la factura de origen
    /// (<see cref="IdFacturaDetalle"/>): lleva la cantidad devuelta y la base acreditada, con la tasa y la clase de ISV que esa línea
    /// tenía. En una nota de débito la línea es libre.
    /// </summary>
    [Table("nota_detalles")]
    public class NotaDetalle : ITenantEntity
    {
        [Key]
        [Column("id_nota_detalle")]
        public int IdNotaDetalle { get; set; }

        [Column("id_tenant")]
        public int IdTenant { get; set; }

        [Column("id_nota")]
        public int IdNota { get; set; }

        [Column("numero_linea")]
        public int NumeroLinea { get; set; }

        /// <summary>La línea de la factura que se corrige (solo en notas de crédito).</summary>
        [Column("id_factura_detalle")]
        public int? IdFacturaDetalle { get; set; }

        [Column("id_producto")]
        public int? IdProducto { get; set; }

        [Required, StringLength(300)]
        [Column("descripcion")]
        public string Descripcion { get; set; } = string.Empty;

        /// <summary>Cuántas unidades se devuelven o se cobran; 0 en una rebaja de precio sin devolución.</summary>
        [Column("cantidad", TypeName = "decimal(18,4)")]
        public decimal Cantidad { get; set; }

        [Column("precio_unitario", TypeName = "decimal(18,4)")]
        public decimal PrecioUnitario { get; set; }

        [Column("id_impuesto")]
        public int? IdImpuesto { get; set; }

        /// <summary>La tasa cobrada (0, 15 o 18). En una línea exonerada es 0.</summary>
        [Column("impuesto_tasa", TypeName = "decimal(9,4)")]
        public decimal ImpuestoTasa { get; set; }

        /// <summary>gravado | exento | exonerado | tasa_cero</summary>
        [Required, StringLength(10)]
        [Column("clase_isv", TypeName = "varchar(10)")]
        public string ClaseIsv { get; set; } = string.Empty;

        [Column("base_imponible", TypeName = "decimal(18,2)")]
        public decimal BaseImponible { get; set; }

        [Column("monto_impuesto", TypeName = "decimal(18,2)")]
        public decimal MontoImpuesto { get; set; }

        [Column("total_linea", TypeName = "decimal(18,2)")]
        public decimal TotalLinea { get; set; }

        public Nota Nota { get; set; } = null!;
        public FacturaDetalle? FacturaDetalle { get; set; }
        public ProductoServicio? Producto { get; set; }
        public Impuesto? Impuesto { get; set; }
    }
}
