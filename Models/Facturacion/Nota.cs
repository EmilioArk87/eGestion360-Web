using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using eGestion360Web.Models.Catalogos;
using eGestion360Web.Models.Plataforma;

namespace eGestion360Web.Models.Facturacion
{
    /// <summary>
    /// Nota de crédito o de débito, con líneas y con número fiscal propio (script 057).
    /// - Nota de crédito (tipo='credito'): acredita una devolución, un descuento o una corrección de una factura. Primero baja lo que
    ///   la factura todavía debe; lo que sobra, si el cliente ya lo había pagado, queda como saldo a favor suyo.
    /// - Nota de débito  (tipo='debito'): cobra algo más sobre una factura (intereses, gastos, un ajuste de precio). Sube lo que el
    ///   cliente debe, sin tocar la factura.
    /// El número sale de la autorización (CAI) de la nota en el punto de emisión; las notas anteriores al 057, de serie libre, ya no
    /// existen (el script se detiene si las hay).
    /// </summary>
    [Table("notas")]
    public class Nota : ITenantEntity
    {
        [Key]
        [Column("id_nota")]
        public int IdNota { get; set; }

        [Column("id_empresa")]
        public int IdEmpresa { get; set; }

        [Column("id_tenant")]
        public int IdTenant { get; set; }

        /// <summary>credito | debito</summary>
        [Required, StringLength(20)]
        [Column("tipo")]
        public string Tipo { get; set; } = "credito";

        /// <summary>emitida | anulada</summary>
        [Required, StringLength(20)]
        [Column("estado")]
        public string Estado { get; set; } = "emitida";

        /// <summary>El prefijo del número fiscal: establecimiento-punto-documento (por ejemplo 001-001-06).</summary>
        [Required, StringLength(20)]
        [Column("serie")]
        public string Serie { get; set; } = "NC-01";

        [Column("numero")]
        public int? Numero { get; set; }

        [Column("id_cliente")]
        public int IdCliente { get; set; }

        [Column("id_factura_origen")]
        public int IdFacturaOrigen { get; set; }

        [Column("fecha_emision")]
        public DateTime FechaEmision { get; set; }

        /// <summary>Lo que vale la nota: base más ISV. Para una nota con líneas, es la suma de ellas.</summary>
        [Column("monto", TypeName = "decimal(18,2)")]
        public decimal Monto { get; set; }

        [Required, StringLength(3)]
        [Column("moneda")]
        public string Moneda { get; set; } = "HNL";

        [Required, StringLength(500)]
        [Column("motivo")]
        public string Motivo { get; set; } = string.Empty;

        [StringLength(500)]
        [Column("observaciones")]
        public string? Observaciones { get; set; }

        [Column("fecha_anulacion")]
        public DateTime? FechaAnulacion { get; set; }

        // ── Numeración fiscal (script 057) ───────────────────────────────────

        /// <summary>La autorización (CAI) de la que salió el número.</summary>
        [Column("id_autorizacion")]
        public int? IdAutorizacion { get; set; }

        /// <summary>Número de 16 dígitos: establecimiento-punto-documento (06 o 07)-correlativo.</summary>
        [StringLength(19)]
        [Column("numero_fiscal", TypeName = "varchar(19)")]
        public string? NumeroFiscal { get; set; }

        [StringLength(50)]
        [Column("cai_numero", TypeName = "varchar(50)")]
        public string? CaiNumero { get; set; }

        /// <summary>JSON con los datos que se imprimen, tal como estaban al emitir.</summary>
        [Column("datos_fiscales")]
        public string? DatosFiscales { get; set; }

        [Column("tipo_cambio", TypeName = "decimal(18,8)")]
        public decimal TipoCambio { get; set; } = 1m;

        // ── El comprobante que se corrige, tal como era (Art. 26) ────────────

        /// <summary>Número fiscal de la factura de origen (o su serie y número, si es anterior al 054).</summary>
        [StringLength(30)]
        [Column("origen_numero")]
        public string? OrigenNumero { get; set; }

        [StringLength(50)]
        [Column("origen_cai", TypeName = "varchar(50)")]
        public string? OrigenCai { get; set; }

        [Column("origen_fecha", TypeName = "date")]
        public DateTime? OrigenFecha { get; set; }

        // ── Adquirente de la factura de origen, copiado ──────────────────────

        [StringLength(20)]
        [Column("tipo_adquirente", TypeName = "varchar(20)")]
        public string? TipoAdquirente { get; set; }

        [StringLength(200)]
        [Column("adquirente_nombre")]
        public string? AdquirenteNombre { get; set; }

        [StringLength(20)]
        [Column("adquirente_tipo_documento", TypeName = "varchar(20)")]
        public string? AdquirenteTipoDocumento { get; set; }

        [StringLength(50)]
        [Column("adquirente_documento")]
        public string? AdquirenteDocumento { get; set; }

        // ── Quien recibe la nota de crédito ──────────────────────────────────

        [StringLength(200)]
        [Column("receptor_nombre")]
        public string? ReceptorNombre { get; set; }

        [StringLength(20)]
        [Column("receptor_tipo_documento", TypeName = "varchar(20)")]
        public string? ReceptorTipoDocumento { get; set; }

        [StringLength(50)]
        [Column("receptor_documento")]
        public string? ReceptorDocumento { get; set; }

        // ── Importes por tarifa (como en la factura; la base incluye lo exento, lo exonerado y la tasa cero) ──

        [Column("base_imponible", TypeName = "decimal(18,2)")]
        public decimal BaseImponible { get; set; }

        [Column("isv_15", TypeName = "decimal(18,2)")]
        public decimal Isv15 { get; set; }

        [Column("isv_18", TypeName = "decimal(18,2)")]
        public decimal Isv18 { get; set; }

        [Column("exento", TypeName = "decimal(18,2)")]
        public decimal Exento { get; set; }

        [Column("exonerado", TypeName = "decimal(18,2)")]
        public decimal Exonerado { get; set; }

        [Column("tasa_cero", TypeName = "decimal(18,2)")]
        public decimal TasaCero { get; set; }

        // ── A dónde fue el dinero de una nota de crédito ─────────────────────

        /// <summary>Lo que bajó lo que la factura de origen todavía debía.</summary>
        [Column("aplicado_a_factura", TypeName = "decimal(18,2)")]
        public decimal AplicadoAFactura { get; set; }

        /// <summary>Lo que quedó a favor del cliente por haber pagado ya esa parte.</summary>
        [Column("saldo_favor_inicial", TypeName = "decimal(18,2)")]
        public decimal SaldoFavorInicial { get; set; }

        /// <summary>Lo que todavía se puede aplicar a otras facturas del cliente.</summary>
        [Column("saldo_favor", TypeName = "decimal(18,2)")]
        public decimal SaldoFavor { get; set; }

        // Auditoría
        [Column("eliminado")]
        public bool Eliminado { get; set; }

        [Column("fecha_eliminado")]
        public DateTime? FechaEliminado { get; set; }

        [StringLength(100), Column("creado_por")]
        public string CreadoPor { get; set; } = string.Empty;

        [Column("fecha_creacion")]
        public DateTime FechaCreacion { get; set; }

        [StringLength(100), Column("modificado_por")]
        public string? ModificadoPor { get; set; }

        [Column("fecha_modificacion")]
        public DateTime? FechaModificacion { get; set; }

        [Timestamp, Column("token_concurrencia")]
        public byte[] TokenConcurrencia { get; set; } = Array.Empty<byte>();

        public Empresa Empresa { get; set; } = null!;
        public Cliente Cliente { get; set; } = null!;
        public Factura FacturaOrigen { get; set; } = null!;
        public ICollection<NotaDetalle> Detalle { get; set; } = new List<NotaDetalle>();
        public ICollection<NotaAplicacion> Aplicaciones { get; set; } = new List<NotaAplicacion>();
    }

    public static class NotaTipo
    {
        public const string Credito = "credito";
        public const string Debito  = "debito";
    }
}
