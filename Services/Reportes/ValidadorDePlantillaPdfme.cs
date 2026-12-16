using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace eGestion360Web.Services.Reportes
{
    /// <summary>
    /// Valida en el servidor el JSON que manda el diseñador (ADR-031, RP12), al guardar un borrador y al publicarlo: que sea una plantilla de pdfme,
    /// con los tipos permitidos, nombres únicos, campos y variables de su fuente, todo dentro de la hoja e imágenes livianas e incrustadas. Es lo
    /// que reemplaza al filtro de HTML de RP10: por la pantalla no entra a la base nada que no sea esto.
    /// </summary>
    public static class ValidadorDePlantillaPdfme
    {
        public const int BytesMaximosPorImagen = 500 * 1024;

        private const int LargoMaximo = 3_000_000;
        private const int PaginasMaximas = 20;
        private const int ElementosMaximos = 500;
        private const int ErroresMaximos = 20;

        // Cada lado de la hoja, en mm: de un recibo a un pliego.
        private const double LadoMinimo = 20;
        private const double LadoMaximo = 1200;

        /// <summary>El diseñador guarda las medidas con decimales: unas centésimas de milímetro fuera de la hoja no son un error.</summary>
        private const double Tolerancia = 0.05;

        private static readonly Regex DatosIncrustados = new(@"data:\s*(?<tipo>[a-z0-9.+-]+/[a-z0-9.+-]+)\s*[;,]",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex VariableSimple = new(@"\{(?<nombre>[^{}]*)\}", RegexOptions.CultureInvariant);

        /// <summary>Los problemas de la plantilla, en español y sin repetir; vacío si se puede guardar (o publicar).</summary>
        /// <param name="campos">Los nombres de los campos de la fuente del reporte.</param>
        /// <param name="paraPublicar">Al publicar, además, la hoja no puede estar vacía.</param>
        public static IReadOnlyList<string> Validar(string? contenido, IEnumerable<string> campos, bool paraPublicar = false)
        {
            ArgumentNullException.ThrowIfNull(campos);
            if (string.IsNullOrWhiteSpace(contenido)) return new[] { "La plantilla está vacía." };
            if (contenido.Length > LargoMaximo) return new[] { "La plantilla pesa demasiado: usa menos imágenes o más livianas." };

            try
            {
                using var json = JsonDocument.Parse(contenido, new JsonDocumentOptions { MaxDepth = 32 });
                var revision = new Revision(campos.ToHashSet(StringComparer.Ordinal), paraPublicar);
                revision.Plantilla(json.RootElement);
                return revision.Errores.Distinct(StringComparer.Ordinal).Take(ErroresMaximos).ToList();
            }
            catch (JsonException)
            {
                return new[] { "La plantilla no es un JSON válido." };
            }
        }

        private sealed class Revision
        {
            private readonly HashSet<string> _campos;
            private readonly bool _paraPublicar;
            private readonly HashSet<string> _nombres = new(StringComparer.Ordinal);
            private double _ancho;
            private double _alto;
            private int _elementos;
            private int _queSeImprimen;

            public Revision(HashSet<string> campos, bool paraPublicar)
            {
                _campos = campos;
                _paraPublicar = paraPublicar;
            }

            public List<string> Errores { get; } = new();

            public void Plantilla(JsonElement raiz)
            {
                if (raiz.ValueKind != JsonValueKind.Object || !raiz.TryGetProperty("basePdf", out var hoja) || !raiz.TryGetProperty("schemas", out var paginas)
                    || paginas.ValueKind != JsonValueKind.Array || paginas.EnumerateArray().Any(p => p.ValueKind != JsonValueKind.Array))
                {
                    Errores.Add("El JSON no es una plantilla de pdfme: le falta la hoja (basePdf) o las páginas (schemas).");
                    return;
                }

                if (!Hoja(hoja)) return;
                Textos(raiz, esLetra: false);

                var total = paginas.GetArrayLength();
                if (total == 0) Errores.Add("La plantilla no tiene ninguna página.");
                if (total > PaginasMaximas) { Errores.Add($"La plantilla tiene {total} páginas y el máximo es {PaginasMaximas}."); return; }

                var numeroDePagina = 0;
                foreach (var pagina in paginas.EnumerateArray())
                {
                    numeroDePagina++;
                    foreach (var elemento in pagina.EnumerateArray())
                    {
                        if (++_elementos > ElementosMaximos) { Errores.Add($"La plantilla tiene más de {ElementosMaximos} elementos."); return; }
                        Elemento(elemento, numeroDePagina);
                    }
                }

                if (_paraPublicar && Errores.Count == 0 && _queSeImprimen == 0)
                    Errores.Add("La hoja no tiene nada que imprimir: pon al menos un elemento que no sea de la guía.");
            }

            /// <summary>Solo una hoja en blanco con medidas: un PDF de fondo o elementos fijos de la hoja quedarían fuera de estas reglas.</summary>
            private bool Hoja(JsonElement hoja)
            {
                if (hoja.ValueKind != JsonValueKind.Object || !Numero(hoja, "width", out _ancho) || !Numero(hoja, "height", out _alto)
                    || !hoja.TryGetProperty("padding", out var margen) || margen.ValueKind != JsonValueKind.Array || margen.GetArrayLength() != 4
                    || margen.EnumerateArray().Any(m => m.ValueKind != JsonValueKind.Number || m.GetDouble() < 0))
                {
                    Errores.Add("La hoja tiene que ser una hoja en blanco con su ancho, su alto y sus cuatro márgenes en milímetros; no se admite un PDF de fondo.");
                    return false;
                }
                if (_ancho is < LadoMinimo or > LadoMaximo || _alto is < LadoMinimo or > LadoMaximo)
                {
                    Errores.Add($"La hoja mide {Mm(_ancho)} × {Mm(_alto)} mm: cada lado va de {Mm(LadoMinimo)} a {Mm(LadoMaximo)} mm.");
                    return false;
                }
                if (hoja.TryGetProperty("staticSchema", out var fijos) && fijos.ValueKind != JsonValueKind.Null
                    && (fijos.ValueKind != JsonValueKind.Array || fijos.GetArrayLength() > 0))
                    Errores.Add("La hoja no puede llevar elementos fijos (staticSchema): ponlos como elementos de la página.");
                return true;
            }

            private void Elemento(JsonElement e, int pagina)
            {
                if (e.ValueKind != JsonValueKind.Object) { Errores.Add($"En la página {pagina} hay un elemento que no es válido."); return; }

                var nombre = Cadena(e, "name") ?? string.Empty;
                var cual = string.IsNullOrWhiteSpace(nombre) ? $"Un elemento de la página {pagina}" : $"«{Corto(nombre)}»";
                if (string.IsNullOrWhiteSpace(nombre)) Errores.Add($"{cual} no tiene nombre.");
                else if (nombre.Length > 100) Errores.Add($"El nombre {cual} es demasiado largo.");
                else if (!_nombres.Add(nombre)) Errores.Add($"El nombre {cual} está repetido. Para repetir un dato, usa un texto fijo con {{{nombre}}}.");

                var tipo = Cadena(e, "type") ?? string.Empty;
                if (!PlantillaPdfme.TiposPermitidos.Contains(tipo))
                {
                    Errores.Add($"{cual} es de un tipo que no se admite ({Corto(tipo)}).");
                    return;
                }

                Lugar(e, cual);

                var esGuia = nombre.StartsWith(PlantillaPdfme.PrefijoGuia, StringComparison.Ordinal);
                if (!esGuia) _queSeImprimen++;
                if (!PlantillaPdfme.Figuras.Contains(tipo)) Contenido(e, tipo, nombre, cual, esGuia);
            }

            private void Lugar(JsonElement e, string cual)
            {
                if (!e.TryGetProperty("position", out var posicion) || posicion.ValueKind != JsonValueKind.Object
                    || !Numero(posicion, "x", out var x) || !Numero(posicion, "y", out var y)
                    || !Numero(e, "width", out var ancho) || !Numero(e, "height", out var alto) || ancho < 0 || alto < 0)
                {
                    Errores.Add($"{cual} no tiene bien su posición o su tamaño.");
                    return;
                }
                if (x < -Tolerancia || y < -Tolerancia || x + ancho > _ancho + Tolerancia || y + alto > _alto + Tolerancia)
                    Errores.Add($"{cual} se sale de la hoja: ocupa de {Mm(x)} a {Mm(x + ancho)} mm a lo ancho y de {Mm(y)} a {Mm(y + alto)} mm a lo alto.");
            }

            private void Contenido(JsonElement e, string tipo, string nombre, string cual, bool esGuia)
            {
                var fijo = e.TryGetProperty("readOnly", out var soloLectura) && soloLectura.ValueKind == JsonValueKind.True;
                var contenido = Cadena(e, "content") ?? string.Empty;
                if (e.TryGetProperty("content", out var valor) && valor.ValueKind != JsonValueKind.String) Errores.Add($"El contenido de {cual} no es un texto.");

                if (tipo == PlantillaPdfme.TextoConVariables)
                {
                    Variables(e, cual, fijo);
                    return;
                }

                if (tipo == PlantillaPdfme.Imagen && contenido.Length > 0
                    && !contenido.StartsWith("data:image/png;base64,", StringComparison.OrdinalIgnoreCase)
                    && !contenido.StartsWith("data:image/jpeg;base64,", StringComparison.OrdinalIgnoreCase))
                    Errores.Add($"{cual} no es una imagen PNG o JPG incrustada: elige el archivo desde el diseñador.");

                if (fijo)
                {
                    if (tipo != PlantillaPdfme.Imagen)
                        Errores.AddRange(ExpresionDePlantilla.Errores(contenido, _campos).Select(error => $"{cual}: {error}."));
                }
                else if (esGuia)
                    Errores.Add($"{cual} es de la guía: tiene que ser fijo, no editable.");
                else if (tipo is PlantillaPdfme.Tabla or PlantillaPdfme.Imagen)
                    Errores.Add($"{cual} tiene que ser fijo: los campos de la fuente son textos y no llenan una tabla ni una imagen.");
                else if (nombre.Length > 0 && !_campos.Contains(nombre))
                    Errores.Add($"{cual} no es un campo de esta fuente. Ponle el nombre de un campo o hazlo fijo.");
            }

            /// <summary>
            /// Un texto con variables se llena por sus variables y no por su nombre. Si fuera fijo, pdfme imprimiría los datos de ejemplo del
            /// diseñador en lugar de los del registro.
            /// </summary>
            private void Variables(JsonElement e, string cual, bool fijo)
            {
                var variables = VariableSimple.Matches(Cadena(e, "text") ?? string.Empty).Select(m => m.Groups["nombre"].Value).ToList();
                if (fijo && variables.Count > 0)
                    Errores.Add($"{cual} tiene variables y está como fijo: imprimiría los datos de ejemplo. Hazlo editable o usa un texto normal con {{campo}}.");
                foreach (var variable in variables.Where(v => !_campos.Contains(v)))
                    Errores.Add($"{cual}: «{Corto(variable)}» no es un campo de esta fuente.");
            }

            /// <summary>Todos los textos del JSON, estén donde estén: las imágenes incrustadas (tipo y peso) y los nombres de letra.</summary>
            private void Textos(JsonElement e, bool esLetra)
            {
                switch (e.ValueKind)
                {
                    case JsonValueKind.Object:
                        foreach (var p in e.EnumerateObject()) Textos(p.Value, esLetra || p.Name is "fontName" or "fontVariants");
                        break;
                    case JsonValueKind.Array:
                        foreach (var hijo in e.EnumerateArray()) Textos(hijo, esLetra);
                        break;
                    case JsonValueKind.String:
                        var texto = e.GetString()!;
                        if (esLetra && texto.Length > 0 && !PlantillaPdfme.Letras.ContainsKey(texto))
                            Errores.Add($"La letra «{Corto(texto)}» no está en la app: usa {string.Join(", ", PlantillaPdfme.Letras.Keys)}.");
                        Incrustados(texto);
                        break;
                }
            }

            private void Incrustados(string texto)
            {
                foreach (Match m in DatosIncrustados.Matches(texto))
                {
                    var tipo = m.Groups["tipo"].Value;
                    if (!tipo.Equals("image/png", StringComparison.OrdinalIgnoreCase) && !tipo.Equals("image/jpeg", StringComparison.OrdinalIgnoreCase))
                    {
                        Errores.Add("Solo se admiten imágenes PNG o JPG.");
                        continue;
                    }
                    var inicio = m.Index + m.Length;
                    var fin = inicio;
                    while (fin < texto.Length && texto[fin] is not ('"' or '\'' or ' ' or ')')) fin++;
                    if ((fin - inicio) * 3L / 4 > BytesMaximosPorImagen + 16)   // el prefijo «base64,» va en la cuenta
                        Errores.Add($"Hay una imagen de más de {BytesMaximosPorImagen / 1024} KB: usa una más liviana.");
                }
            }

            private static string? Cadena(JsonElement e, string propiedad)
                => e.TryGetProperty(propiedad, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

            private static bool Numero(JsonElement e, string propiedad, out double numero)
            {
                numero = 0;
                return e.TryGetProperty(propiedad, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out numero) && double.IsFinite(numero);
            }

            private static string Corto(string texto) => texto.Length <= 40 ? texto : texto[..40] + "…";
        }

        private static string Mm(double medida) => Math.Round(medida, 2).ToString(CultureInfo.InvariantCulture);
    }
}
