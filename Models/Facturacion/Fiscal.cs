using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using eGestion360Web.Models.Plataforma;

namespace eGestion360Web.Models.Facturacion
{
    // Configuración fiscal por empresa (script 054): datos del emisor, establecimientos, puntos de emisión, autorizaciones
    // (CAI) y formularios preimpresos anulados.

    /// <summary>Tipos de documento fiscal que llevan CAI. Las notas empiezan a usarlo en la fase D del plan fiscal.</summary>
    public static class TipoDocumentoFiscal
    {
        public const string Factura     = "factura";
        public const string NotaCredito = "nota_credito";
        public const string NotaDebito  = "nota_debito";
    }

    /// <summary>Quién imprime el número: el sistema (autoimpresor) o una imprenta autorizada (formulario preimpreso).</summary>
    public static class ModalidadFiscal
    {
        public const string Autoimpresor = "autoimpresor";
        public const string Imprenta     = "imprenta";
    }

    public static class TipoPuntoEmision
    {
        public const string Fijo  = "fijo";
        public const string Movil = "movil";
    }

    [Table("fiscal_datos_emisor")]
    public class FiscalDatosEmisor : ITenantEntity
    {
        [Key]
        [Column("id_datos_emisor")]
        public int IdDatosEmisor { get; set; }

        [Column("id_tenant")]
        public int IdTenant { get; set; }

        [Column("id_empresa")]
        public int IdEmpresa { get; set; }

        [Required, StringLength(14)]
        [Column("rtn", TypeName = "varchar(14)")]
        public string Rtn { get; set; } = string.Empty;

        [Required, StringLength(200)]
        [Column("razon_social")]
        public string RazonSocial { get; set; } = string.Empty;

        [StringLength(200)]
        [Column("nombre_comercial")]
        public string? NombreComercial { get; set; }

        [Required, StringLength(300)]
        [Column("direccion")]
        public string Direccion { get; set; } = string.Empty;

        [StringLength(30)]
        [Column("telefono")]
        public string? Telefono { get; set; }

        [StringLength(150)]
        [Column("correo")]
        public string? Correo { get; set; }

        /// <summary>
        /// Una venta a consumidor final que supere este monto en lempiras exige nombre y documento (Art. 11). Hoy L 10,000;
        /// Finanzas puede cambiarlo por acuerdo (script 055).
        /// </summary>
        [Column("monto_identificacion_consumidor", TypeName = "decimal(18,2)")]
        public decimal MontoIdentificacionConsumidor { get; set; } = MontoIdentificacionPorDefecto;

        public const decimal MontoIdentificacionPorDefecto = 10000m;

        [Required, StringLength(100)]
        [Column("creado_por")]
        public string CreadoPor { get; set; } = string.Empty;

        [Column("fecha_creacion")]
        public DateTime FechaCreacion { get; set; }

        [StringLength(100)]
        [Column("modificado_por")]
        public string? ModificadoPor { get; set; }

        [Column("fecha_modificacion")]
        public DateTime? FechaModificacion { get; set; }
    }

    [Table("fiscal_establecimientos")]
    public class FiscalEstablecimiento : ITenantEntity
    {
        [Key]
        [Column("id_establecimiento")]
        public int IdEstablecimiento { get; set; }

        [Column("id_tenant")]
        public int IdTenant { get; set; }

        [Column("id_empresa")]
        public int IdEmpresa { get; set; }

        /// <summary>Tres dígitos; 000 es la casa matriz.</summary>
        [Required, StringLength(3)]
        [Column("codigo", TypeName = "char(3)")]
        public string Codigo { get; set; } = string.Empty;

        [Required, StringLength(100)]
        [Column("nombre")]
        public string Nombre { get; set; } = string.Empty;

        [Required, StringLength(300)]
        [Column("direccion")]
        public string Direccion { get; set; } = string.Empty;

        [StringLength(30)]
        [Column("telefono")]
        public string? Telefono { get; set; }

        [Column("activo")]
        public bool Activo { get; set; } = true;

        [Required, StringLength(100)]
        [Column("creado_por")]
        public string CreadoPor { get; set; } = string.Empty;

        [Column("fecha_creacion")]
        public DateTime FechaCreacion { get; set; }

        [StringLength(100)]
        [Column("modificado_por")]
        public string? ModificadoPor { get; set; }

        [Column("fecha_modificacion")]
        public DateTime? FechaModificacion { get; set; }

        public ICollection<FiscalPuntoEmision> Puntos { get; set; } = new List<FiscalPuntoEmision>();
    }

    [Table("fiscal_puntos_emision")]
    public class FiscalPuntoEmision : ITenantEntity
    {
        [Key]
        [Column("id_punto_emision")]
        public int IdPuntoEmision { get; set; }

        [Column("id_tenant")]
        public int IdTenant { get; set; }

        [Column("id_empresa")]
        public int IdEmpresa { get; set; }

        [Column("id_establecimiento")]
        public int IdEstablecimiento { get; set; }

        /// <summary>Tres dígitos, único dentro de su establecimiento.</summary>
        [Required, StringLength(3)]
        [Column("codigo", TypeName = "char(3)")]
        public string Codigo { get; set; } = string.Empty;

        [Required, StringLength(100)]
        [Column("nombre")]
        public string Nombre { get; set; } = string.Empty;

        /// <summary>fijo | movil</summary>
        [Required, StringLength(5)]
        [Column("tipo", TypeName = "varchar(5)")]
        public string Tipo { get; set; } = TipoPuntoEmision.Fijo;

        [Column("activo")]
        public bool Activo { get; set; } = true;

        [Required, StringLength(100)]
        [Column("creado_por")]
        public string CreadoPor { get; set; } = string.Empty;

        [Column("fecha_creacion")]
        public DateTime FechaCreacion { get; set; }

        [StringLength(100)]
        [Column("modificado_por")]
        public string? ModificadoPor { get; set; }

        [Column("fecha_modificacion")]
        public DateTime? FechaModificacion { get; set; }

        public FiscalEstablecimiento Establecimiento { get; set; } = null!;
        public ICollection<FiscalAutorizacion> Autorizaciones { get; set; } = new List<FiscalAutorizacion>();
    }

    /// <summary>
    /// Autorización del SAR (CAI) para un punto de emisión y un tipo de documento: su rango, su fecha límite y la modalidad.
    /// Después de registrada no se edita (solo se cancela); <see cref="ProximoNumero"/> avanza con cada documento.
    /// </summary>
    [Table("fiscal_autorizaciones")]
    public class FiscalAutorizacion : ITenantEntity
    {
        [Key]
        [Column("id_autorizacion")]
        public int IdAutorizacion { get; set; }

        [Column("id_tenant")]
        public int IdTenant { get; set; }

        [Column("id_empresa")]
        public int IdEmpresa { get; set; }

        [Column("id_punto_emision")]
        public int IdPuntoEmision { get; set; }

        [Required, StringLength(20)]
        [Column("tipo_documento", TypeName = "varchar(20)")]
        public string TipoDocumento { get; set; } = TipoDocumentoFiscal.Factura;

        /// <summary>autoimpresor | imprenta</summary>
        [Required, StringLength(12)]
        [Column("modalidad", TypeName = "varchar(12)")]
        public string Modalidad { get; set; } = ModalidadFiscal.Autoimpresor;

        [Required, StringLength(50)]
        [Column("cai", TypeName = "varchar(50)")]
        public string Cai { get; set; } = string.Empty;

        [Column("rango_inicial")]
        public int RangoInicial { get; set; }

        [Column("rango_final")]
        public int RangoFinal { get; set; }

        /// <summary>El correlativo que sigue. Vale <see cref="RangoFinal"/> + 1 cuando el rango se agotó.</summary>
        [Column("proximo_numero")]
        public int ProximoNumero { get; set; }

        [Column("fecha_limite_emision")]
        public DateOnly FechaLimiteEmision { get; set; }

        [Column("activa")]
        public bool Activa { get; set; } = true;

        [StringLength(300)]
        [Column("motivo_cancelacion")]
        public string? MotivoCancelacion { get; set; }

        [StringLength(100)]
        [Column("cancelada_por")]
        public string? CanceladaPor { get; set; }

        [Column("fecha_cancelacion")]
        public DateTime? FechaCancelacion { get; set; }

        [Required, StringLength(100)]
        [Column("creado_por")]
        public string CreadoPor { get; set; } = string.Empty;

        [Column("fecha_creacion")]
        public DateTime FechaCreacion { get; set; }

        public FiscalPuntoEmision PuntoEmision { get; set; } = null!;
    }

    /// <summary>Formulario preimpreso dañado o mal llenado: se registra como anulado y su número queda usado.</summary>
    [Table("fiscal_numeros_anulados")]
    public class FiscalNumeroAnulado : ITenantEntity
    {
        [Key]
        [Column("id_anulado")]
        public int IdAnulado { get; set; }

        [Column("id_tenant")]
        public int IdTenant { get; set; }

        [Column("id_empresa")]
        public int IdEmpresa { get; set; }

        [Column("id_autorizacion")]
        public int IdAutorizacion { get; set; }

        [Column("numero")]
        public int Numero { get; set; }

        [Required, StringLength(19)]
        [Column("numero_fiscal", TypeName = "varchar(19)")]
        public string NumeroFiscal { get; set; } = string.Empty;

        [Column("fecha_documento")]
        public DateOnly FechaDocumento { get; set; }

        [Required, StringLength(300)]
        [Column("motivo")]
        public string Motivo { get; set; } = string.Empty;

        [Required, StringLength(100)]
        [Column("creado_por")]
        public string CreadoPor { get; set; } = string.Empty;

        [Column("fecha_creacion")]
        public DateTime FechaCreacion { get; set; }

        public FiscalAutorizacion Autorizacion { get; set; } = null!;
    }
}
