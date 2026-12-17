namespace eGestion360Web.Services.Facturacion
{
    /// <summary>
    /// Emisión de notas de crédito y de débito, con líneas y con número fiscal propio (CAI de la nota en el punto de emisión).
    /// - La factura de origen no cambia: ni su total, ni sus líneas, ni sus datos fiscales. Lo que debe sale de la factura, sus
    ///   pagos y sus notas (<see cref="SaldoDeFactura"/>).
    /// - NC primero baja lo que la factura todavía debe; lo que sobra, si el cliente ya lo había pagado, queda como saldo a favor
    ///   suyo, aplicable después a otras facturas (<see cref="AplicarSaldoAFavorAsync"/>).
    /// - ND sube lo que el cliente debe de esa factura.
    /// Eventos: nota_credito.emitida / nota_debito.emitida (al emitir) y nota.saldo_favor_aplicado (al aplicar el saldo a favor).
    /// </summary>
    public interface INotaService
    {
        Task<EmitirNotaResult> EmitirAsync(EmitirNotaInput input, CancellationToken ct = default);

        /// <summary>Aplica parte del saldo a favor de una nota de crédito a otras facturas pendientes del mismo cliente.</summary>
        Task<AplicarNotaResult> AplicarSaldoAFavorAsync(AplicarNotaInput input, CancellationToken ct = default);
    }

    public sealed class EmitirNotaInput
    {
        public int IdEmpresa { get; set; }
        /// <summary>credito | debito</summary>
        public string Tipo { get; set; } = "credito";
        public int IdFacturaOrigen { get; set; }
        public int IdPuntoEmision { get; set; }
        /// <summary>El correlativo del formulario preimpreso; se ignora con autoimpresor.</summary>
        public int? NumeroImpreso { get; set; }
        public DateTime FechaEmision { get; set; }
        public string Motivo { get; set; } = string.Empty;
        public string? Observaciones { get; set; }
        public string Usuario { get; set; } = "system";

        /// <summary>Quien recibe la nota de crédito (el nombre es obligatorio; el documento, no).</summary>
        public DatosDelAdquirente? Receptor { get; set; }

        /// <summary>Nota de crédito: lo que se acredita de cada línea de la factura.</summary>
        public List<LineaDeCreditoInput> LineasCredito { get; set; } = new();

        /// <summary>Nota de débito: lo que se cobra, línea por línea.</summary>
        public List<LineaDeDebitoInput> LineasDebito { get; set; } = new();
    }

    /// <param name="Importe">La base sin ISV que se acredita; sin él, la parte que le toca a la cantidad devuelta.</param>
    public sealed record LineaDeCreditoInput(int IdFacturaDetalle, decimal Cantidad, decimal? Importe = null);

    public sealed record LineaDeDebitoInput(int? IdProducto, string Descripcion, decimal Cantidad, decimal PrecioUnitario, int? IdImpuesto);

    /// <param name="SaldoFavor">Lo que esta nota de crédito dejó a favor del cliente (0 en una nota de débito).</param>
    public sealed record EmitirNotaResult(
        bool Ok, int? IdNota, string? Serie, int? Numero, IReadOnlyList<string> Errores,
        string? NumeroFiscal = null, decimal SaldoFavor = 0m);

    public sealed class AplicarNotaInput
    {
        public int IdEmpresa { get; set; }
        public int IdNota { get; set; }
        public List<AplicacionInput> Aplicaciones { get; set; } = new();
        public string Usuario { get; set; } = "system";
    }

    public sealed record AplicarNotaResult(bool Ok, decimal SaldoFavorRestante, IReadOnlyList<string> Errores);
}
