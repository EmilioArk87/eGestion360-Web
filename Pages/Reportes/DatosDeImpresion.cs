using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Mvc;
using eGestion360Web.Services.Reportes;

namespace eGestion360Web.Pages.Reportes
{
    /// <summary>
    /// Lo que necesita el JavaScript para armar el PDF de un registro con una versión de pdfme (ADR-031, RP18): la plantilla publicada, los
    /// datos del registro y las letras de la app.
    /// </summary>
    public sealed record DatosDeImpresion(string Plantilla, string PrefijoGuia, IReadOnlyDictionary<string, string> Valores,
        IReadOnlyDictionary<string, string> Letras)
    {
        // El codificador por omisión escapa <, > y &: ni la plantilla ni un dato pueden cerrar el <script type="application/json">.
        private static readonly JsonSerializerOptions Opciones = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        public static DatosDeImpresion De(VersionDeReporte version, RegistroDeFuente registro, IUrlHelper url)
            => new(version.Contenido, PlantillaPdfme.PrefijoGuia, registro.Valores,
                PlantillaPdfme.Letras.ToDictionary(l => l.Key, l => url.Content("~/lib/pdfme/fuentes/" + l.Value)));

        public IHtmlContent Json() => new HtmlString(JsonSerializer.Serialize(this, Opciones));
    }

    /// <summary>El visor del PDF de un registro (<c>Shared/_VisorDePdfme</c>).</summary>
    /// <param name="Guia">Hoja de prueba: el PDF lleva además las marcas de la hoja impresa.</param>
    /// <param name="Imprimir">Abrir el cuadro de impresión en cuanto el PDF esté listo (recién registrada).</param>
    public sealed record VisorDePdfme(DatosDeImpresion Datos, bool Guia, bool Imprimir);

    /// <summary>El menú «Imprimir con…» de una página de impresión (<c>Shared/_OtrosFormatos</c>).</summary>
    public sealed record OtrosFormatos(IReadOnlyList<ReporteImprimible> Reportes, long IdRegistro);
}
