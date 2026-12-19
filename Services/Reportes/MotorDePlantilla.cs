using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace eGestion360Web.Services.Reportes
{
    /// <summary>
    /// Con qué motor se hizo una versión de un reporte (ADR-031, RP17). Lo dice su <c>configuracion_json</c>: las de pdfme llevan
    /// <c>{"motor":"pdfme","version_pdfme":"…"}</c>; las que no dicen motor son de Scriban, como las versiones sembradas por script.
    /// </summary>
    public static class MotorDePlantilla
    {
        public const string Scriban = "scriban";
        public const string Pdfme = "pdfme";

        /// <summary>La versión de pdfme que sirve la app (<c>herramientas/pdfme/package.json</c>); la vigila <c>PaquetePdfmeTests</c>.</summary>
        public const string VersionPdfme = "6.2.8";

        /// <summary>La configuración que lleva toda versión diseñada en la pantalla.</summary>
        public const string ConfiguracionPdfme = "{\"motor\":\"pdfme\",\"version_pdfme\":\"" + VersionPdfme + "\"}";

        public static string De(string? configuracionJson)
        {
            if (string.IsNullOrWhiteSpace(configuracionJson)) return Scriban;
            try
            {
                using var json = JsonDocument.Parse(configuracionJson);
                return json.RootElement.ValueKind == JsonValueKind.Object
                       && json.RootElement.TryGetProperty("motor", out var motor) && motor.ValueKind == JsonValueKind.String
                    ? motor.GetString()!
                    : Scriban;
            }
            catch (JsonException)
            {
                return Scriban;   // el motor de Scriban ya rechaza una configuración que no es JSON
            }
        }

        /// <summary>
        /// La misma huella que calcula la base (RP6): SHA-256 de <c>contenido + "|" + configuración</c> en UTF-16LE, hexadecimal en mayúsculas.
        /// Sirve de testigo: quien guarda o publica un borrador dice cuál vio, y si ya es otra no se pisa el cambio de otra persona.
        /// </summary>
        public static string Huella(string contenido, string? configuracionJson)
            => Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(contenido + "|" + configuracionJson)));
    }

    /// <summary>Lo que se admite en una plantilla de pdfme (ADR-031, RP11 y RP12).</summary>
    public static class PlantillaPdfme
    {
        /// <summary>Los elementos que empiezan así son la guía de la hoja de prueba: no salen al imprimir (RP13, RP19).</summary>
        public const string PrefijoGuia = "guia_";

        public const string Texto = "text";
        public const string TextoConVariables = "multiVariableText";
        public const string Tabla = "table";
        public const string Imagen = "image";

        /// <summary>Figuras: no llevan contenido, así que no se llenan con ningún campo.</summary>
        public static readonly IReadOnlySet<string> Figuras = new HashSet<string>(StringComparer.Ordinal) { "line", "rectangle", "ellipse" };

        /// <summary>Los 9 tipos que trae el paquete de la app (<c>herramientas/pdfme/entrada.js</c>). Sin SVG: es marcado que puede traer código.</summary>
        public static readonly IReadOnlySet<string> TiposPermitidos = new HashSet<string>(StringComparer.Ordinal)
        {
            Texto, TextoConVariables, Tabla, Imagen, "qrcode", "code128", "line", "rectangle", "ellipse"
        };

        /// <summary>Las letras que sirve la app: el nombre que se elige en el diseñador y su archivo en <c>wwwroot/lib/pdfme/fuentes</c>.</summary>
        public static readonly IReadOnlyDictionary<string, string> Letras = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Arimo"] = "Arimo-Regular.ttf",
            ["Arimo negrita"] = "Arimo-Bold.ttf",
            ["Arimo cursiva"] = "Arimo-Italic.ttf",
            ["Arimo negrita cursiva"] = "Arimo-BoldItalic.ttf",
        };

        /// <summary>Hoja carta en blanco (8.5 × 11 pulgadas), sin márgenes: con lo que empieza un reporte nuevo (RP21).</summary>
        public const string HojaCartaEnBlanco = "{\"basePdf\":{\"width\":215.9,\"height\":279.4,\"padding\":[0,0,0,0]},\"schemas\":[[]]}";

        /// <summary>Si la plantilla tiene algún elemento de la guía: solo entonces hay una hoja de prueba distinta de la que se imprime.</summary>
        public static bool TieneGuia(string plantilla)
        {
            using var json = JsonDocument.Parse(plantilla);
            return json.RootElement.TryGetProperty("schemas", out var paginas) && paginas.ValueKind == JsonValueKind.Array
                && paginas.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.Array).SelectMany(p => p.EnumerateArray())
                    .Any(e => e.ValueKind == JsonValueKind.Object && e.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String
                        && n.GetString()!.StartsWith(PrefijoGuia, StringComparison.Ordinal));
        }
    }
}
