using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Mvc;
using eGestion360Web.Services.Reportes;

namespace eGestion360Web.Pages.Admin.ReportesComun
{
    /// <summary>
    /// Lo que necesita el JavaScript para mostrar una plantilla de pdfme: la plantilla, los campos de su fuente con su ejemplo y las letras de la
    /// app. Todo sale del servidor, así la pantalla ofrece exactamente lo que <see cref="ValidadorDePlantillaPdfme"/> admite.
    /// </summary>
    public sealed record DatosDelDisenador(string Plantilla, string? Huella, string PrefijoGuia, IReadOnlyList<CampoDeFuente> Campos,
        IReadOnlyDictionary<string, string> Letras)
    {
        // El codificador por omisión escapa <, > y &: el resultado se puede poner dentro de un <script type="application/json">.
        private static readonly JsonSerializerOptions Opciones = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        public static DatosDelDisenador De(ContenidoDeVersion version, IFuenteDeReporte fuente, IUrlHelper url, bool conHuella)
            => new(version.Contenido, conHuella ? version.Huella : null, PlantillaPdfme.PrefijoGuia, fuente.Campos,
                PlantillaPdfme.Letras.ToDictionary(l => l.Key, l => url.Content("~/lib/pdfme/fuentes/" + l.Value)));

        public IHtmlContent Json() => new HtmlString(JsonSerializer.Serialize(this, Opciones));
    }
}
