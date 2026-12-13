using eGestion360Web.Models.Facturacion;
using eGestion360Web.Services.Personas;

namespace eGestion360Web.Services.Facturacion
{
    /// <summary>Lo que se escribe sobre el comprador al emitir una factura.</summary>
    public sealed record DatosDelAdquirente(
        string? Nombre = null, string? TipoDocumento = null, string? Documento = null,
        string? OrdenCompraExenta = null, string? ConstanciaExonerado = null, string? RegistroAgroindustrial = null);

    /// <summary>Lo que se sabe del cliente elegido.</summary>
    public sealed record FichaDelAdquirente(string RazonSocial, string? IdentificadorFiscal, string? TipoAdquirente);

    /// <summary>Lo que queda escrito en la factura.</summary>
    public sealed record AdquirenteDeFactura(
        string Tipo, string Nombre, string? TipoDocumento, string? Documento,
        string? OrdenCompraExenta, string? ConstanciaExonerado, string? RegistroAgroindustrial);

    /// <summary>
    /// Los datos del adquirente que pide el Art. 11 del Reglamento de Facturación, sin base de datos:
    /// con crédito fiscal, nombre y RTN; a consumidor final, nombre y documento o la leyenda «CONSUMIDOR FINAL», y obligatoriamente
    /// nombre y documento cuando la venta supera el monto fijado; a un exonerado, además de nombre y RTN, el número que sustenta la
    /// exoneración.
    /// </summary>
    public static class ReglasDelAdquirente
    {
        public const string LeyendaConsumidorFinal = "CONSUMIDOR FINAL";

        private const int LargoMaximoNombre = 200;
        private const int LargoMaximoExoneracion = 40;

        public static bool RtnValido(string? rtn)
        {
            var n = DocumentosIdentidad.NormalizarNumero(rtn);
            return n.Length == 14 && n.All(char.IsAsciiDigit);
        }

        /// <summary>Lo que diga la ficha del cliente; si no dice nada, con crédito fiscal cuando tiene RTN y consumidor final cuando no.</summary>
        public static string TipoPorDefecto(string? tipoDelCliente, string? identificadorFiscal)
        {
            if (TiposDeAdquirente.EsValido(tipoDelCliente)) return tipoDelCliente!;
            return RtnValido(identificadorFiscal) ? TiposDeAdquirente.CreditoFiscal : TiposDeAdquirente.ConsumidorFinal;
        }

        /// <summary>Los errores de la ficha de un cliente, con el nombre del campo que los causa.</summary>
        public static IReadOnlyList<(string Campo, string Mensaje)> ValidarFicha(
            string? tipo, string? identificadorFiscal, string? constanciaExonerado, string? registroAgroindustrial)
        {
            var errores = new List<(string, string)>();
            tipo = Limpio(tipo);

            if (tipo != null && !TiposDeAdquirente.EsValido(tipo))
                errores.Add(("TipoAdquirente", "Elija el tipo de comprador de la lista."));
            else if (tipo is TiposDeAdquirente.CreditoFiscal or TiposDeAdquirente.Exonerado && !RtnValido(identificadorFiscal))
                errores.Add(("IdentificadorFiscal", "Para facturar con crédito fiscal o como exonerado, el cliente necesita su RTN de 14 dígitos."));

            if (Limpio(constanciaExonerado)?.Length > LargoMaximoExoneracion)
                errores.Add(("ConstanciaExonerado", $"El número no puede pasar de {LargoMaximoExoneracion} caracteres."));
            if (Limpio(registroAgroindustrial)?.Length > LargoMaximoExoneracion)
                errores.Add(("RegistroAgroindustrial", $"El número no puede pasar de {LargoMaximoExoneracion} caracteres."));

            return errores;
        }

        /// <summary>Decide qué queda escrito en la factura, o por qué no se puede emitir.</summary>
        /// <param name="totalEnLempiras">Lo que vale la venta (base más impuestos) en lempiras.</param>
        /// <param name="montoIdentificacion">Una venta a consumidor final que lo SUPERE exige nombre y documento.</param>
        public static (AdquirenteDeFactura? Adquirente, IReadOnlyList<string> Errores) Resolver(
            string tipo, DatosDelAdquirente datos, FichaDelAdquirente ficha, decimal totalEnLempiras, decimal montoIdentificacion)
        {
            var errores = new List<string>();

            if (!TiposDeAdquirente.EsValido(tipo))
                return (null, new[] { "Elija el tipo de comprador." });

            var adquirente = tipo == TiposDeAdquirente.ConsumidorFinal
                ? ConsumidorFinal(datos, totalEnLempiras, montoIdentificacion, errores)
                : ConRtn(tipo, datos, ficha, errores);

            return errores.Count > 0 ? (null, errores) : (adquirente, errores);
        }

        private static AdquirenteDeFactura? ConsumidorFinal(
            DatosDelAdquirente datos, decimal totalEnLempiras, decimal montoIdentificacion, List<string> errores)
        {
            var nombre = Limpio(datos.Nombre);
            if (string.Equals(nombre, LeyendaConsumidorFinal, StringComparison.OrdinalIgnoreCase)) nombre = null;
            var documento = Limpio(datos.Documento);
            var obligatorio = totalEnLempiras > montoIdentificacion;

            if (nombre is null && documento is null && !obligatorio)
                return new AdquirenteDeFactura(TiposDeAdquirente.ConsumidorFinal, LeyendaConsumidorFinal, null, null, null, null, null);

            if (obligatorio && (nombre is null || documento is null))
            {
                errores.Add($"La venta a consumidor final supera L {montoIdentificacion:N2}: escriba nombres y apellidos, y el tipo y número de documento.");
                return null;
            }
            if (nombre is null)
            {
                errores.Add("Escriba el nombre y apellido del comprador, o borre el documento para facturar a CONSUMIDOR FINAL.");
                return null;
            }
            if (documento is null)
            {
                errores.Add("Escriba el número de documento del comprador, o borre el nombre para facturar a CONSUMIDOR FINAL.");
                return null;
            }
            if (nombre.Length > LargoMaximoNombre) errores.Add($"El nombre del comprador no puede pasar de {LargoMaximoNombre} caracteres.");

            var tipoDocumento = Limpio(datos.TipoDocumento)?.ToUpperInvariant();
            var numero = DocumentosIdentidad.NormalizarNumero(documento);
            var digitos = numero.All(char.IsAsciiDigit);
            var letrasYNumeros = numero.All(char.IsAsciiLetterOrDigit);

            var error = tipoDocumento switch
            {
                DocumentosIdentidad.Dni => digitos && numero.Length == 13 ? null : "El DNI del comprador tiene 13 dígitos.",
                DocumentosIdentidad.Rtn => digitos && numero.Length == 14 ? null : "El RTN del comprador tiene 14 dígitos.",
                "PASAPORTE" => letrasYNumeros && numero.Length is >= 5 and <= 20 ? null : "El pasaporte tiene de 5 a 20 letras y números.",
                "CARNE_RESIDENTE" => letrasYNumeros && numero.Length is >= 3 and <= 50 ? null : "El carné de residente solo admite letras y números.",
                _ => "Elija el tipo de documento del comprador."
            };
            if (error != null) errores.Add(error);

            return new AdquirenteDeFactura(TiposDeAdquirente.ConsumidorFinal, nombre, tipoDocumento, numero, null, null, null);
        }

        private static AdquirenteDeFactura? ConRtn(string tipo, DatosDelAdquirente datos, FichaDelAdquirente ficha, List<string> errores)
        {
            var exonerado = tipo == TiposDeAdquirente.Exonerado;

            // Quitar el ISV es una decisión de la ficha del cliente, no de quien está cobrando.
            if (exonerado && ficha.TipoAdquirente != TiposDeAdquirente.Exonerado)
            {
                errores.Add("El cliente no está registrado como exonerado: márquelo en su ficha o facture con ISV.");
                return null;
            }

            var nombre = Limpio(ficha.RazonSocial);
            if (nombre is null || string.Equals(nombre, LeyendaConsumidorFinal, StringComparison.OrdinalIgnoreCase))
                errores.Add("Elija como cliente al comprador, con su nombre o razón social.");

            var rtn = Limpio(datos.Documento) ?? ficha.IdentificadorFiscal;
            if (!RtnValido(rtn))
                errores.Add(exonerado
                    ? "Para facturar a un exonerado se necesita su RTN de 14 dígitos."
                    : "Para facturar con crédito fiscal se necesita el RTN de 14 dígitos del cliente.");

            string? orden = null, constancia = null, registro = null;
            if (exonerado)
            {
                orden = Exoneracion(datos.OrdenCompraExenta, "de la Orden de Compra Exenta", errores);
                constancia = Exoneracion(datos.ConstanciaExonerado, "de la Constancia del Registro de Exonerados", errores);
                registro = Exoneracion(datos.RegistroAgroindustrial, "del registro agroindustrial", errores);
                if (orden is null && constancia is null && registro is null)
                    errores.Add("Escriba el número de la Orden de Compra Exenta, de la Constancia del Registro de Exonerados o del registro agroindustrial.");
            }

            if (errores.Count > 0) return null;
            return new AdquirenteDeFactura(
                tipo, nombre!, DocumentosIdentidad.Rtn, DocumentosIdentidad.NormalizarNumero(rtn), orden, constancia, registro);
        }

        private static string? Exoneracion(string? valor, string cual, List<string> errores)
        {
            var limpio = Limpio(valor);
            if (limpio?.Length > LargoMaximoExoneracion)
                errores.Add($"El número {cual} no puede pasar de {LargoMaximoExoneracion} caracteres.");
            return limpio;
        }

        private static string? Limpio(string? valor) => string.IsNullOrWhiteSpace(valor) ? null : valor.Trim();
    }
}
