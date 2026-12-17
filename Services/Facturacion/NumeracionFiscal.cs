using System.Text.RegularExpressions;
using eGestion360Web.Models.Facturacion;

namespace eGestion360Web.Services.Facturacion
{
    /// <summary>
    /// El número fiscal de 16 dígitos: establecimiento (3) - punto de emisión (3) - documento (2) - correlativo (8).
    /// En la base, la factura guarda los tres primeros bloques en <c>serie</c> y el correlativo en <c>numero</c>.
    /// </summary>
    public static partial class NumeracionFiscal
    {
        public const int MaximoCorrelativo = 99_999_999;

        /// <summary>Código del documento según el reglamento (reforma del Acuerdo 609-2017).</summary>
        public static string CodigoDeDocumento(string tipoDocumento) => tipoDocumento switch
        {
            TipoDocumentoFiscal.Factura     => "01",
            TipoDocumentoFiscal.NotaCredito => "06",
            TipoDocumentoFiscal.NotaDebito  => "07",
            _ => throw new ArgumentOutOfRangeException(nameof(tipoDocumento), tipoDocumento, "Tipo de documento fiscal desconocido.")
        };

        /// <summary>Cómo se llama el documento en los avisos y mensajes.</summary>
        public static string NombreDelDocumento(string tipoDocumento) => tipoDocumento switch
        {
            TipoDocumentoFiscal.Factura     => "factura",
            TipoDocumentoFiscal.NotaCredito => "nota de crédito",
            TipoDocumentoFiscal.NotaDebito  => "nota de débito",
            _ => tipoDocumento
        };

        public static string Prefijo(string establecimiento, string punto, string tipoDocumento)
            => $"{establecimiento}-{punto}-{CodigoDeDocumento(tipoDocumento)}";

        public static string Componer(string prefijo, int correlativo) => $"{prefijo}-{correlativo:D8}";

        public static bool EsPrefijoFiscal(string? serie) => serie != null && FormaDePrefijo().IsMatch(serie);

        /// <summary>
        /// Cómo se muestra el número de un documento: con 8 dígitos si salió de un punto de emisión y con 6 los de series libres
        /// (recibos y las facturas y notas anteriores a la numeración fiscal).
        /// </summary>
        public static string Visible(string? serie, int? numero)
            => numero is null
                ? serie ?? string.Empty
                : EsPrefijoFiscal(serie) ? Componer(serie!, numero.Value) : $"{serie}-{numero.Value:D6}";

        [GeneratedRegex(@"^[0-9]{3}-[0-9]{3}-[0-9]{2}$")]
        private static partial Regex FormaDePrefijo();
    }

    public static class EstadoDeAutorizacion
    {
        public const string Vigente   = "vigente";
        public const string Agotada   = "agotada";
        public const string Vencida   = "vencida";
        public const string Cancelada = "cancelada";
    }

    /// <summary>Qué autorización se puede usar y cuándo hay que avisar. Sin base de datos: la usan la emisión y las pantallas.</summary>
    public static class ReglasDeAutorizacion
    {
        public const int DiasDeAvisoDeVencimiento = 60;
        public const int PorcentajeDeAvisoDeRango = 10;

        public static string Estado(FiscalAutorizacion a, DateOnly hoy)
            => !a.Activa ? EstadoDeAutorizacion.Cancelada
             : a.ProximoNumero > a.RangoFinal ? EstadoDeAutorizacion.Agotada
             : hoy > a.FechaLimiteEmision ? EstadoDeAutorizacion.Vencida
             : EstadoDeAutorizacion.Vigente;

        public static int Restantes(FiscalAutorizacion a) => Math.Max(0, a.RangoFinal - a.ProximoNumero + 1);

        /// <summary>
        /// ¿Sirve para un documento con esta fecha? La fecha límite es un día del calendario de Honduras y ese día todavía se emite.
        /// Con autoimpresor se exige además que hoy no esté vencido. Con imprenta se puede cargar tarde un formulario ya lleno:
        /// vale la fecha del formulario, que no puede ser futura.
        /// </summary>
        public static bool SirvePara(FiscalAutorizacion a, DateOnly fechaDocumento, DateOnly hoy)
        {
            if (!a.Activa || a.ProximoNumero > a.RangoFinal || fechaDocumento > a.FechaLimiteEmision) return false;
            return a.Modalidad == ModalidadFiscal.Imprenta ? fechaDocumento <= hoy : hoy <= a.FechaLimiteEmision;
        }

        /// <summary>La que toca usar: la primera que sirva, en orden de rango.</summary>
        public static FiscalAutorizacion? Elegir(IEnumerable<FiscalAutorizacion> autorizaciones, DateOnly fechaDocumento, DateOnly hoy)
            => autorizaciones.OrderBy(a => a.RangoInicial).ThenBy(a => a.IdAutorizacion)
                             .FirstOrDefault(a => SirvePara(a, fechaDocumento, hoy));

        /// <summary>Por qué ninguna sirve, para decirlo en palabras.</summary>
        public static string MotivoSinAutorizacion(
            IReadOnlyCollection<FiscalAutorizacion> autorizaciones, DateOnly fechaDocumento, DateOnly hoy, string punto)
        {
            var activas = autorizaciones.Where(a => a.Activa).OrderBy(a => a.RangoInicial).ToList();
            if (activas.Count == 0)
                return $"No hay un CAI registrado para el punto de emisión {punto}. Regístrelo en Configuración fiscal.";

            var conNumeros = activas.Where(a => a.ProximoNumero <= a.RangoFinal).ToList();
            if (conNumeros.Count == 0)
                return $"El rango autorizado del punto de emisión {punto} está agotado. Registre el CAI nuevo en Configuración fiscal.";

            var ultima = conNumeros.Max(a => a.FechaLimiteEmision);
            if (conNumeros.Any(a => a.Modalidad == ModalidadFiscal.Imprenta && fechaDocumento > hoy && fechaDocumento <= a.FechaLimiteEmision))
                return "La fecha de emisión no puede ser futura: es la fecha escrita en el formulario.";
            if (hoy > ultima)
                return $"El CAI del punto de emisión {punto} está vencido (fecha límite {ultima:dd/MM/yyyy}). Registre el CAI nuevo en Configuración fiscal.";

            return $"La fecha de emisión es posterior a la fecha límite del CAI del punto de emisión {punto} ({ultima:dd/MM/yyyy}).";
        }

        /// <summary>
        /// Avisos de las autorizaciones de UN punto y documento: sin CAI utilizable, por vencer o con el rango por terminarse y
        /// sin otra que la releve.
        /// </summary>
        public static IEnumerable<string> Avisos(IReadOnlyCollection<FiscalAutorizacion> autorizaciones, DateOnly hoy, string punto)
        {
            var actual = Elegir(autorizaciones, hoy, hoy);
            if (actual is null)
            {
                yield return MotivoSinAutorizacion(autorizaciones, hoy, hoy, punto);
                yield break;
            }

            var relevos = autorizaciones.Where(a => a.IdAutorizacion != actual.IdAutorizacion && SirvePara(a, hoy, hoy)).ToList();

            var dias = actual.FechaLimiteEmision.DayNumber - hoy.DayNumber;
            if (dias <= DiasDeAvisoDeVencimiento && !relevos.Any(r => r.FechaLimiteEmision > actual.FechaLimiteEmision))
                yield return dias == 0
                    ? $"Punto {punto}: el CAI vence hoy ({actual.FechaLimiteEmision:dd/MM/yyyy})."
                    : $"Punto {punto}: el CAI vence el {actual.FechaLimiteEmision:dd/MM/yyyy} (faltan {dias} días).";

            var total = actual.RangoFinal - actual.RangoInicial + 1;
            var umbral = Math.Max(1, (int)((long)total * PorcentajeDeAvisoDeRango / 100));
            if (Restantes(actual) <= umbral && relevos.Count == 0)
                yield return $"Punto {punto}: quedan {Restantes(actual)} números del rango autorizado.";
        }
    }
}
