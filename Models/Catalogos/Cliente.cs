using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using eGestion360Web.Models.Personas;
using eGestion360Web.Models.Plataforma;

namespace eGestion360Web.Models.Catalogos
{
    [Table("clientes")]
    public class Cliente : ITenantEntity
    {
        [Key]
        [Column("id_cliente")]
        public int IdCliente { get; set; }

        [Column("id_empresa")]
        public int IdEmpresa { get; set; }

        [Column("id_tenant")]
        public int IdTenant { get; set; }

        [Required(ErrorMessage = "El código es requerido")]
        [StringLength(30)]
        [Display(Name = "Código")]
        [Column("codigo")]
        public string Codigo { get; set; } = string.Empty;

        [Required(ErrorMessage = "El nombre/razón social es requerido")]
        [StringLength(200)]
        [Display(Name = "Razón social")]
        [Column("razon_social")]
        public string RazonSocial { get; set; } = string.Empty;

        [StringLength(150)]
        [Display(Name = "Nombre comercial")]
        [Column("nombre_comercial")]
        public string? NombreComercial { get; set; }

        [StringLength(20)]
        [Display(Name = "Tipo")]
        [Column("tipo")]
        public string Tipo { get; set; } = "natural";  // natural | juridica

        /// <summary>
        /// Vínculo de cliente de la persona natural con la empresa (script 014). Es nulo en los clientes
        /// jurídicos, que siguen con su razón social. Un vínculo corresponde a un solo cliente.
        /// </summary>
        [Column("id_persona_empresa")]
        public int? IdPersonaEmpresa { get; set; }

        /// <summary>Siempre 'cliente': parte de la clave foránea compuesta hacia persona_empresa.</summary>
        [StringLength(20)]
        [Column("tipo_vinculo", TypeName = "varchar(20)")]
        public string TipoVinculo { get; set; } = TiposVinculo.Cliente;

        [StringLength(50)]
        [Display(Name = "Identificador fiscal (RTN)")]
        [Column("identificador_fiscal")]
        public string? IdentificadorFiscal { get; set; }

        /// <summary>
        /// Cómo se le factura por defecto (script 055): consumidor_final, credito_fiscal o exonerado. Nulo = según tenga RTN o no.
        /// Solo a un cliente marcado como exonerado se le puede facturar sin ISV por exoneración.
        /// </summary>
        [StringLength(20)]
        [Display(Name = "Comprador al facturar")]
        [Column("tipo_adquirente", TypeName = "varchar(20)")]
        public string? TipoAdquirente { get; set; }

        [StringLength(40)]
        [Display(Name = "N.º de constancia del Registro de Exonerados")]
        [Column("constancia_exonerado")]
        public string? ConstanciaExonerado { get; set; }

        [StringLength(40)]
        [Display(Name = "N.º de registro agroindustrial (SAG)")]
        [Column("registro_agroindustrial")]
        public string? RegistroAgroindustrial { get; set; }

        [StringLength(100)]
        [Display(Name = "Correo electrónico")]
        [Column("email")]
        public string? Email { get; set; }

        [StringLength(30)]
        [Display(Name = "Teléfono")]
        [Column("telefono")]
        public string? Telefono { get; set; }

        [StringLength(300)]
        [Display(Name = "Dirección")]
        [Column("direccion")]
        public string? Direccion { get; set; }

        [StringLength(100)]
        [Display(Name = "Ciudad")]
        [Column("ciudad")]
        public string? Ciudad { get; set; }

        [StringLength(3)]
        [Display(Name = "Moneda por defecto")]
        [Column("moneda_iso_default")]
        public string MonedaIsoDefault { get; set; } = "HNL";

        [Display(Name = "Condición de pago por defecto")]
        [Column("id_condicion_pago_default")]
        public int? IdCondicionPagoDefault { get; set; }

        [Column("limite_credito", TypeName = "decimal(18,2)")]
        [Display(Name = "Límite de crédito")]
        public decimal LimiteCredito { get; set; }

        [Display(Name = "Activo")]
        [Column("activo")]
        public bool Activo { get; set; } = true;

        [Column("eliminado")]
        public bool Eliminado { get; set; }

        [Column("fecha_eliminado")]
        public DateTime? FechaEliminado { get; set; }

        [StringLength(100)]
        [Column("creado_por")]
        public string CreadoPor { get; set; } = string.Empty;

        [Column("fecha_creacion")]
        public DateTime FechaCreacion { get; set; }

        [StringLength(100)]
        [Column("modificado_por")]
        public string? ModificadoPor { get; set; }

        [Column("fecha_modificacion")]
        public DateTime? FechaModificacion { get; set; }

        [Timestamp]
        [Column("token_concurrencia")]
        public byte[] TokenConcurrencia { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Navegación, no un dato del formulario. Sin <c>[ValidateNever]</c>, MVC la trata como obligatoria por no ser
        /// nulable y el alta y la edición de clientes rechazaban siempre el formulario sin decir por qué.
        /// </summary>
        [Microsoft.AspNetCore.Mvc.ModelBinding.Validation.ValidateNever]
        public Empresa Empresa { get; set; } = null!;
        public CondicionPago? CondicionPagoDefault { get; set; }
        public PersonaEmpresa? Vinculo { get; set; }
    }
}
