using System.Text.Json;

namespace eGestion360Web.Services.Reportes
{
    public enum TipoDeCambio { Agregado, Quitado, Cambiado }

    /// <param name="Propiedad">En español si la tiene: «Posición horizontal (mm)», «Tamaño de letra».</param>
    public sealed record CambioDePropiedad(string Propiedad, string Antes, string Despues);

    /// <param name="Elemento">El nombre del elemento, o <see cref="ComparadorDePlantillas.Hoja"/>.</param>
    public sealed record CambioDeElemento(string Elemento, TipoDeCambio Tipo, IReadOnlyList<CambioDePropiedad> Detalle);

    /// <summary>Qué cambió entre dos versiones de pdfme, elemento por elemento (ADR-031): lo que se revisa antes de publicar.</summary>
    public static class ComparadorDePlantillas
    {
        public const string Hoja = "Hoja";

        private const int LargoMaximoDelValor = 120;

        private static readonly Dictionary<string, string> Etiquetas = new(StringComparer.Ordinal)
        {
            ["position.x"] = "Posición horizontal (mm)", ["position.y"] = "Posición vertical (mm)", ["width"] = "Ancho (mm)", ["height"] = "Alto (mm)",
            ["pagina"] = "Página", ["type"] = "Tipo", ["content"] = "Contenido", ["text"] = "Texto", ["readOnly"] = "Fijo", ["rotate"] = "Giro",
            ["opacity"] = "Opacidad", ["fontName"] = "Letra", ["fontSize"] = "Tamaño de letra", ["fontColor"] = "Color de letra",
            ["alignment"] = "Alineación", ["verticalAlignment"] = "Alineación vertical", ["lineHeight"] = "Interlineado",
            ["characterSpacing"] = "Espacio entre letras", ["backgroundColor"] = "Color de fondo", ["color"] = "Color",
            ["borderColor"] = "Color del borde", ["borderWidth"] = "Grosor del borde", ["padding"] = "Márgenes (mm)", ["paginas"] = "Páginas",
            ["required"] = "Obligatorio",
        };

        /// <summary>Los cambios, primero los de la hoja; vacío si no hay. Nulo si alguna de las dos no es una plantilla de pdfme: no se pueden comparar.</summary>
        public static IReadOnlyList<CambioDeElemento>? Comparar(string antes, string despues)
        {
            var a = Leer(antes);
            var d = Leer(despues);
            if (a == null || d == null) return null;

            var cambios = new List<CambioDeElemento>();
            var deLaHoja = Diferencias(a.Hoja, d.Hoja);
            var comunes = a.Elementos.Where(e => d.PorNombre.ContainsKey(e.Nombre)).Select(e => e.Nombre);
            if (!comunes.SequenceEqual(d.Elementos.Where(e => a.PorNombre.ContainsKey(e.Nombre)).Select(e => e.Nombre)))
                deLaHoja.Add(new CambioDePropiedad("Orden de los elementos", string.Empty, "cambió cuál queda encima de cuál"));
            if (deLaHoja.Count > 0) cambios.Add(new CambioDeElemento(Hoja, TipoDeCambio.Cambiado, deLaHoja));

            foreach (var (nombre, propiedades) in a.Elementos)
            {
                if (!d.PorNombre.TryGetValue(nombre, out var nuevas))
                    cambios.Add(new CambioDeElemento(nombre, TipoDeCambio.Quitado, Array.Empty<CambioDePropiedad>()));
                else if (Diferencias(propiedades, nuevas) is { Count: > 0 } detalle)
                    cambios.Add(new CambioDeElemento(nombre, TipoDeCambio.Cambiado, detalle));
            }
            cambios.AddRange(d.Elementos.Where(e => !a.PorNombre.ContainsKey(e.Nombre))
                .Select(e => new CambioDeElemento(e.Nombre, TipoDeCambio.Agregado, Array.Empty<CambioDePropiedad>())));
            return cambios;
        }

        /// <param name="Elementos">En el orden de la plantilla, que es el orden en que se dibujan.</param>
        private sealed record Leida(Dictionary<string, string> Hoja, List<(string Nombre, Dictionary<string, string> Propiedades)> Elementos)
        {
            public Dictionary<string, Dictionary<string, string>> PorNombre { get; } =
                Elementos.ToDictionary(e => e.Nombre, e => e.Propiedades, StringComparer.Ordinal);
        }

        private static Leida? Leer(string plantilla)
        {
            try
            {
                using var json = JsonDocument.Parse(plantilla);
                var raiz = json.RootElement;
                if (raiz.ValueKind != JsonValueKind.Object || !raiz.TryGetProperty("basePdf", out var hoja) || hoja.ValueKind != JsonValueKind.Object
                    || !raiz.TryGetProperty("schemas", out var paginas) || paginas.ValueKind != JsonValueKind.Array) return null;

                var deLaHoja = new Dictionary<string, string>(StringComparer.Ordinal) { ["paginas"] = paginas.GetArrayLength().ToString() };
                Aplanar(hoja, string.Empty, deLaHoja);

                var elementos = new List<(string Nombre, Dictionary<string, string> Propiedades)>();
                var usados = new HashSet<string>(StringComparer.Ordinal);
                var numeroDePagina = 0;
                foreach (var pagina in paginas.EnumerateArray())
                {
                    numeroDePagina++;
                    if (pagina.ValueKind != JsonValueKind.Array) return null;
                    foreach (var e in pagina.EnumerateArray())
                    {
                        if (e.ValueKind != JsonValueKind.Object) return null;
                        var propiedades = new Dictionary<string, string>(StringComparer.Ordinal) { ["pagina"] = numeroDePagina.ToString() };
                        Aplanar(e, string.Empty, propiedades);
                        var nombre = propiedades.GetValueOrDefault("name") is { Length: > 0 } n ? n : "(sin nombre)";
                        propiedades.Remove("name");
                        propiedades.Remove("id");   // lo pone el diseñador para sí mismo

                        var unico = nombre;
                        for (var copia = 2; !usados.Add(unico); copia++) unico = $"{nombre} ({copia})";
                        elementos.Add((unico, propiedades));
                    }
                }
                return new Leida(deLaHoja, elementos);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static void Aplanar(JsonElement e, string prefijo, Dictionary<string, string> salida)
        {
            foreach (var p in e.EnumerateObject())
            {
                var ruta = prefijo.Length == 0 ? p.Name : prefijo + "." + p.Name;
                if (p.Value.ValueKind == JsonValueKind.Object) Aplanar(p.Value, ruta, salida);
                else salida[ruta] = p.Value.ValueKind switch
                {
                    JsonValueKind.String => p.Value.GetString()!,
                    JsonValueKind.True => "sí",
                    JsonValueKind.False => "no",
                    JsonValueKind.Null => string.Empty,
                    _ => p.Value.GetRawText(),
                };
            }
        }

        private static List<CambioDePropiedad> Diferencias(Dictionary<string, string> antes, Dictionary<string, string> despues)
            => antes.Keys.Union(despues.Keys)
                .Select(p => (Propiedad: p, Antes: antes.GetValueOrDefault(p, string.Empty), Despues: despues.GetValueOrDefault(p, string.Empty)))
                .Where(c => c.Antes != c.Despues)
                .Select(c => new CambioDePropiedad(Etiquetas.GetValueOrDefault(c.Propiedad, c.Propiedad), Mostrar(c.Antes), Mostrar(c.Despues)))
                .ToList();

        private static string Mostrar(string valor)
            => valor.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ? $"(imagen de {Math.Max(1, valor.Length * 3L / 4 / 1024)} KB)"
                : valor.Length <= LargoMaximoDelValor ? valor
                : valor[..LargoMaximoDelValor] + "…";
    }
}
