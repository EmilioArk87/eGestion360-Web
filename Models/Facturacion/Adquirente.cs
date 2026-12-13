namespace eGestion360Web.Models.Facturacion
{
    /// <summary>Quién compra, según el Art. 11 del Reglamento de Facturación: de esto depende qué datos lleva la factura.</summary>
    public static class TiposDeAdquirente
    {
        public const string ConsumidorFinal = "consumidor_final";
        public const string CreditoFiscal = "credito_fiscal";
        public const string Exonerado = "exonerado";

        public static bool EsValido(string? tipo) => tipo is ConsumidorFinal or CreditoFiscal or Exonerado;

        public static string Nombre(string? tipo) => tipo switch
        {
            ConsumidorFinal => "Consumidor final",
            CreditoFiscal => "Con crédito fiscal",
            Exonerado => "Exonerado",
            _ => "—"
        };
    }

    /// <summary>Cómo cuenta una línea frente al ISV: la factura separa lo exento, lo exonerado y lo de alícuota cero.</summary>
    public static class ClasesDeIsv
    {
        public const string Gravado = "gravado";
        public const string Exento = "exento";
        public const string Exonerado = "exonerado";
        public const string TasaCero = "tasa_cero";
    }
}
