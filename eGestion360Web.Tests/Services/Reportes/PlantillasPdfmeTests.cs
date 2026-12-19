using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using eGestion360Web.Services.Reportes;

namespace eGestion360Web.Tests.Services.Reportes
{
    /// <summary>Plantillas de pdfme para las pruebas: la constancia que salió del diseñador del prototipo, y otras que parten de ella.</summary>
    internal static class PlantillaDePrueba
    {
        public static readonly string[] Campos = { "fecha_dia", "fecha_mes", "fecha_anio", "tratamiento", "nombre", "dni", "resultado", "pruebas",
            "nombre_junto", "dni_junto" };

        public static string Constancia() => Leer("constancia_licencia_pdfme.json");

        /// <summary>La plantilla con la que se arma la versión 5 de la constancia: los datos como se imprimen hoy (etapa R2e).</summary>
        public static string Version5() => Leer("constancia_licencia_v5_pdfme.json");

        private static string Leer(string archivo)
        {
            var carpeta = new DirectoryInfo(AppContext.BaseDirectory);
            while (carpeta != null && !File.Exists(Path.Combine(carpeta.FullName, "eGestion360Web.csproj"))) carpeta = carpeta.Parent;
            Assert.NotNull(carpeta);
            return File.ReadAllText(Path.Combine(carpeta!.FullName, "eGestion360Web.Tests", "Services", "Reportes", archivo), Encoding.UTF8);
        }

        /// <summary>La constancia con un cambio en su JSON.</summary>
        public static string Con(Action<JsonObject> cambio)
        {
            var raiz = JsonNode.Parse(Constancia())!.AsObject();
            cambio(raiz);
            return raiz.ToJsonString();
        }

        /// <summary>La constancia con un cambio en uno de sus elementos.</summary>
        public static string Con(string elemento, Action<JsonObject> cambio) => Con(raiz => cambio(Elemento(raiz, elemento)));

        public static JsonObject Elemento(JsonObject raiz, string nombre)
            => raiz["schemas"]![0]!.AsArray().Select(e => e!.AsObject()).Single(e => (string?)e["name"] == nombre);

        /// <summary>Una hoja carta con un solo texto fijo.</summary>
        public static string ConTexto(string contenido, string nombre = "texto") => JsonSerializer.Serialize(new
        {
            basePdf = new { width = 215.9, height = 279.4, padding = new[] { 0, 0, 0, 0 } },
            schemas = new[] { new[] { new { name = nombre, type = "text", content = contenido, position = new { x = 20, y = 20 }, width = 100, height = 10, readOnly = true } } }
        });
    }

    /// <summary>Lo que se admite en una plantilla de pdfme (ADR-031, RP12) y en sus expresiones.</summary>
    public class ValidadorDePlantillaPdfmeTests
    {
        private static IReadOnlyList<string> Validar(string? plantilla, bool paraPublicar = false)
            => ValidadorDePlantillaPdfme.Validar(plantilla, PlantillaDePrueba.Campos, paraPublicar);

        private static void Rechaza(string plantilla, string mensaje)
            => Assert.Contains(Validar(plantilla), e => e.Contains(mensaje, StringComparison.OrdinalIgnoreCase));

        [Fact]
        public void La_constancia_del_prototipo_se_puede_guardar_y_publicar()
        {
            Assert.Empty(Validar(PlantillaDePrueba.Constancia()));
            Assert.Empty(Validar(PlantillaDePrueba.Constancia(), paraPublicar: true));
        }

        [Fact]
        public void La_version_5_de_la_constancia_se_puede_publicar_y_deja_el_nombre_y_el_DNI_enteros()
        {
            var v5 = PlantillaDePrueba.Version5();
            Assert.Empty(Validar(v5, paraPublicar: true));
            var raiz = JsonNode.Parse(v5)!.AsObject();
            var cuerpo = (string)PlantillaDePrueba.Elemento(raiz, "cuerpo")["content"]!;
            Assert.Contains("{tratamiento} {nombre_junto}, con {dni_junto}, ", cuerpo);
            // La lista de pruebas empieza después de la etiqueta impresa: la sangría son espacios que pdfme no recorta ni parte.
            var pruebas = PlantillaDePrueba.Elemento(raiz, "lista_pruebas");
            Assert.Equal(new string('\u00a0', 83) + "{pruebas}", (string)pruebas["content"]!);
            Assert.Equal((13.0, 209.5, 190.0), ((double)pruebas["position"]!["x"]!, (double)pruebas["position"]!["y"]!, (double)pruebas["width"]!));
        }

        [Fact]
        public void La_hoja_en_blanco_se_puede_guardar_pero_no_publicar()
        {
            Assert.Empty(Validar(PlantillaPdfme.HojaCartaEnBlanco));
            Assert.Contains("nada que imprimir", Assert.Single(Validar(PlantillaPdfme.HojaCartaEnBlanco, paraPublicar: true)));

            var soloGuia = PlantillaDePrueba.ConTexto("COLEGIO", nombre: "guia_colegio");
            Assert.Empty(Validar(soloGuia));
            Assert.Contains("nada que imprimir", Assert.Single(Validar(soloGuia, paraPublicar: true)));
        }

        [Theory]
        [InlineData(null, "vacía")]
        [InlineData("   ", "vacía")]
        [InlineData("{ no es json", "JSON válido")]
        [InlineData("[]", "no es una plantilla de pdfme")]
        [InlineData("{}", "no es una plantilla de pdfme")]
        [InlineData("<div>{{ paciente.nombre }}</div>", "JSON válido")]
        [InlineData("{\"basePdf\":{\"width\":210,\"height\":297,\"padding\":[0,0,0,0]},\"schemas\":[{}]}", "no es una plantilla de pdfme")]
        [InlineData("{\"basePdf\":{\"width\":210,\"height\":297,\"padding\":[0,0,0,0]},\"schemas\":[]}", "ninguna página")]
        [InlineData("{\"basePdf\":\"data:application/pdf;base64,JVBERi0=\",\"schemas\":[[]]}", "PDF de fondo")]
        [InlineData("{\"basePdf\":{\"width\":210,\"height\":297},\"schemas\":[[]]}", "cuatro márgenes")]
        [InlineData("{\"basePdf\":{\"width\":5,\"height\":297,\"padding\":[0,0,0,0]},\"schemas\":[[]]}", "cada lado va de")]
        [InlineData("{\"basePdf\":{\"width\":210,\"height\":297,\"padding\":[0,0,0,0],\"staticSchema\":[{\"name\":\"x\"}]},\"schemas\":[[]]}", "staticSchema")]
        [InlineData("{\"basePdf\":{\"width\":210,\"height\":297,\"padding\":[0,0,0,0]},\"schemas\":[[\"hola\"]]}", "no es válido")]
        public void Lo_que_no_es_una_plantilla_se_rechaza(string? plantilla, string mensaje) => Rechaza(plantilla!, mensaje);

        [Theory]
        [InlineData("svg")]
        [InlineData("signature")]
        [InlineData("")]
        public void Un_tipo_fuera_de_la_lista_se_rechaza(string tipo)
            => Rechaza(PlantillaDePrueba.Con("cuerpo", e => e["type"] = tipo), "tipo que no se admite");

        [Fact]
        public void Los_nombres_van_siempre_y_no_se_repiten()
        {
            Rechaza(PlantillaDePrueba.Con("cuerpo", e => e["name"] = " "), "no tiene nombre");
            Rechaza(PlantillaDePrueba.Con("guia_de", e => e["name"] = "cuerpo"), "repetido");
            // También entre páginas: pdfme llenaría los dos con el mismo dato.
            Rechaza(PlantillaDePrueba.Con(raiz => raiz["schemas"]!.AsArray().Add(new JsonArray(PlantillaDePrueba.Elemento(raiz, "pruebas").DeepClone()))), "repetido");
        }

        [Fact]
        public void Todo_va_dentro_de_la_hoja()
        {
            Rechaza(PlantillaDePrueba.Con("pruebas", e => e["position"]!["x"] = 200), "se sale de la hoja");
            Rechaza(PlantillaDePrueba.Con("pruebas", e => e["position"]!["y"] = -3), "se sale de la hoja");
            Rechaza(PlantillaDePrueba.Con("guia_raya_dia", e => e["width"] = 250), "se sale de la hoja");
            Rechaza(PlantillaDePrueba.Con("cuerpo", e => e.Remove("position")), "posición o su tamaño");
            Rechaza(PlantillaDePrueba.Con("cuerpo", e => e["width"] = "ancho"), "posición o su tamaño");
            Assert.Empty(Validar(PlantillaDePrueba.Con("cuerpo", e => { e["position"]!["x"] = 0; e["width"] = 215.92; })));   // redondeo del diseñador
        }

        [Fact]
        public void Un_elemento_editable_es_un_campo_de_la_fuente_y_uno_de_la_guia_es_fijo()
        {
            Rechaza(PlantillaDePrueba.Con("pruebas", e => e["name"] = "telefono"), "«telefono» no es un campo");
            Assert.Empty(Validar(PlantillaDePrueba.Con("pruebas", e => { e["name"] = "titulo"; e["readOnly"] = true; })));
            Rechaza(PlantillaDePrueba.Con("guia_de", e => e["readOnly"] = false), "es de la guía");
            Rechaza(PlantillaDePrueba.Con("pruebas", e => e["type"] = "table"), "tiene que ser fijo");
            Rechaza(PlantillaDePrueba.Con("pruebas", e => e["type"] = "image"), "tiene que ser fijo");
            Rechaza(PlantillaDePrueba.Con("pruebas", e => e["content"] = 5), "no es un texto");
        }

        [Fact]
        public void Un_texto_con_variables_usa_campos_de_la_fuente_y_no_puede_ser_fijo()
        {
            static string Variables(string texto, bool fijo) => PlantillaDePrueba.Con("cuerpo", e =>
            {
                e["type"] = "multiVariableText";
                e["text"] = texto;
                e["content"] = "{\"nombre\":\"Ejemplo\"}";
                e["readOnly"] = fijo;
            });

            Assert.Empty(Validar(Variables("Consta que {nombre}, con DNI {dni}", fijo: false)));
            Assert.Empty(Validar(Variables("Sin variables", fijo: true)));
            Rechaza(Variables("Consta que {nombre}", fijo: true), "datos de ejemplo");
            Rechaza(Variables("Consta que {apellido}", fijo: false), "«apellido» no es un campo");
        }

        [Fact]
        public void Solo_imagenes_PNG_o_JPG_incrustadas_y_livianas()
        {
            static string Imagen(string contenido) => PlantillaDePrueba.Con("cuerpo", e => { e["type"] = "image"; e["content"] = contenido; });
            var justa = new string('A', ValidadorDePlantillaPdfme.BytesMaximosPorImagen / 3 * 4);

            Assert.Empty(Validar(Imagen("data:image/png;base64,iVBORw0KGgo=")));
            Assert.Empty(Validar(Imagen("data:image/jpeg;base64," + justa)));
            Rechaza(Imagen("data:image/jpeg;base64," + justa + new string('A', 200)), "500 KB");
            Rechaza(Imagen("data:image/svg+xml;base64,PHN2Zz4="), "PNG o JPG");
            Rechaza(Imagen("https://ejemplo.com/logo.png"), "PNG o JPG");
            // Una imagen escondida en cualquier otra propiedad pasa por la misma revisión.
            Rechaza(PlantillaDePrueba.Con("cuerpo", e => e["fondo"] = "data:text/html,<script>1</script>"), "PNG o JPG");
            Rechaza(PlantillaDePrueba.Con("cuerpo", e => e["fondo"] = "data:image/png;base64," + justa + justa), "500 KB");
        }

        [Fact]
        public void Solo_las_letras_que_sirve_la_app()
        {
            Assert.Empty(Validar(PlantillaDePrueba.Con("cuerpo", e => e["fontName"] = "Arimo negrita")));
            Rechaza(PlantillaDePrueba.Con("cuerpo", e => e["fontName"] = "Comic Sans"), "«Comic Sans» no está en la app");
            Rechaza(PlantillaDePrueba.Con("cuerpo", e => e["fontVariants"] = new JsonObject { ["bold"] = "Otra" }), "«Otra» no está en la app");
            Rechaza(PlantillaDePrueba.Con("cuerpo", e => e["headStyles"] = new JsonObject { ["fontName"] = "Roboto" }), "«Roboto» no está en la app");
        }

        [Fact]
        public void Hay_un_tope_de_paginas_de_elementos_de_peso_y_de_errores()
        {
            Rechaza(PlantillaDePrueba.Con(raiz => { for (var i = 0; i < 20; i++) raiz["schemas"]!.AsArray().Add(new JsonArray()); }), "el máximo es 20");
            Rechaza(new string(' ', 10) + new string('x', 3_000_001), "pesa demasiado");

            var muchos = PlantillaDePrueba.Con(raiz =>
            {
                for (var i = 0; i < 501; i++) raiz["schemas"]![0]!.AsArray().Add(new JsonObject { ["name"] = "malo_" + i, ["type"] = "svg" });
            });
            Assert.Equal(20, Validar(muchos).Count);
        }

        // ── Expresiones ─────────────────────────────────────────────────────

        private static IReadOnlyList<string> Expresion(string texto) => ExpresionDePlantilla.Errores(texto, PlantillaDePrueba.Campos.ToHashSet());

        [Theory]
        [InlineData("Sin llaves")]
        [InlineData("{nombre}")]
        [InlineData("{ nombre } y {dni}")]
        [InlineData("{dni || '________'}")]
        [InlineData("{resultado == 'no_apto' ? 'no reúne las condiciones' : 'posee personalidad estable'}")]
        [InlineData("{resultado === \"apto\" && dni ? dni : (nombre || 'nadie')}")]
        [InlineData("{!dni ? 'sin DNI' : dni != '0' ? dni : ''}")]
        [InlineData("{fecha_anio >= 26 ? 'nuevo' : 'viejo'}")]
        [InlineData("Página {currentPage} de {totalPages}, {date}")]
        public void Lo_sencillo_se_acepta(string texto) => Assert.Empty(Expresion(texto));

        [Theory]
        [InlineData("{apellido}", "«apellido» no es un campo")]
        [InlineData("{}", "llaves vacías")]
        [InlineData("{  }", "llaves vacías")]
        [InlineData("Hola {nombre", "sin cerrar")]
        [InlineData("{nombre algo}", "no se entiende desde «algo»")]          // pdfme imprimiría solo el nombre, sin avisar
        [InlineData("{nombre.toUpperCase()}", "no se entiende desde «.»")]
        [InlineData("{nombre['length']}", "no se entiende desde «[»")]
        [InlineData("{fecha_dia + 1}", "no se entiende desde «+»")]
        [InlineData("{nombre ||}", "incompleta")]
        [InlineData("{resultado == 'apto' ? 'sí'}", "le falta «:»")]
        [InlineData("{(nombre}", "cerrar un paréntesis")]
        [InlineData("{dni || 'nada}", "comillas sin cerrar")]
        [InlineData("{dni || 'a\\'b'}", "no puede llevar")]
        [InlineData("{007}", "no se entiende")]
        [InlineData("{constructor}", "no es un campo")]
        [InlineData("{nombre = 'x'}", "no se entiende desde «=»")]
        [InlineData("{dni || '}'}", "comillas sin cerrar")]                     // pdfme cuenta las llaves sin mirar las comillas
        public void Lo_demas_se_rechaza_con_su_motivo(string texto, string mensaje) => Assert.Contains(mensaje, Expresion(texto)[0]);

        [Fact]
        public void Una_expresion_enorme_o_muy_anidada_se_corta_sin_agotar_la_pila()
        {
            Assert.Contains("demasiado larga", Assert.Single(Expresion("{" + new string('(', 5000) + "}")));
            Assert.Contains("anidadas", Assert.Single(Expresion("{" + new string('(', 400) + "nombre" + new string(')', 400) + "}")));
        }

        [Fact]
        public void El_error_de_una_expresion_dice_en_que_elemento_esta()
            => Assert.Equal("«cuerpo»: {apellido}: «apellido» no es un campo de esta fuente.", Assert.Single(Validar(PlantillaDePrueba.Con("cuerpo", e => e["content"] = "{apellido}"))));
    }

    /// <summary>Qué cambió entre dos versiones, en español (ADR-031).</summary>
    public class ComparadorDePlantillasTests
    {
        [Fact]
        public void Dos_iguales_no_tienen_cambios_aunque_se_hayan_escrito_distinto()
            => Assert.Empty(ComparadorDePlantillas.Comparar(PlantillaDePrueba.Constancia(), PlantillaDePrueba.Con(_ => { }))!);

        [Fact]
        public void Dice_que_elemento_cambio_y_que_propiedad()
        {
            var despues = PlantillaDePrueba.Con(raiz =>
            {
                PlantillaDePrueba.Elemento(raiz, "fecha_dia")["position"]!["y"] = 36.3;
                PlantillaDePrueba.Elemento(raiz, "cuerpo")["fontSize"] = 14;
                PlantillaDePrueba.Elemento(raiz, "guia_valor")["name"] = "precio";
                raiz["basePdf"]!["height"] = 280;
            });

            var cambios = ComparadorDePlantillas.Comparar(PlantillaDePrueba.Constancia(), despues)!;

            Assert.Equal(new[]
            {
                ("Hoja", TipoDeCambio.Cambiado), ("guia_valor", TipoDeCambio.Quitado), ("fecha_dia", TipoDeCambio.Cambiado), ("cuerpo", TipoDeCambio.Cambiado),
                ("precio", TipoDeCambio.Agregado)
            }, cambios.Select(c => (c.Elemento, c.Tipo)));
            Assert.Equal(new CambioDePropiedad("Alto (mm)", "279.4", "280"), Assert.Single(cambios[0].Detalle));
            Assert.Equal(new CambioDePropiedad("Posición vertical (mm)", "35.8", "36.3"), Assert.Single(cambios[2].Detalle));
            Assert.Equal(new CambioDePropiedad("Tamaño de letra", "15", "14"), Assert.Single(cambios[3].Detalle));
        }

        [Fact]
        public void El_orden_cuenta_porque_decide_que_queda_encima()
        {
            var despues = PlantillaDePrueba.Con(raiz =>
            {
                var pagina = raiz["schemas"]![0]!.AsArray();
                var ultimo = pagina[^1]!;
                pagina.RemoveAt(pagina.Count - 1);
                pagina.Insert(0, ultimo);
            });
            var cambio = Assert.Single(ComparadorDePlantillas.Comparar(PlantillaDePrueba.Constancia(), despues)!);
            Assert.Equal("Orden de los elementos", Assert.Single(cambio.Detalle).Propiedad);
        }

        [Fact]
        public void Una_imagen_se_resume_y_un_texto_largo_se_corta()
        {
            var antes = PlantillaDePrueba.ConTexto("data:image/png;base64," + new string('A', 8192));
            var despues = PlantillaDePrueba.ConTexto(new string('x', 500));
            var detalle = Assert.Single(Assert.Single(ComparadorDePlantillas.Comparar(antes, despues)!).Detalle);
            Assert.Equal("(imagen de 6 KB)", detalle.Antes);
            Assert.Equal(121, detalle.Despues.Length);
        }

        [Fact]
        public void Con_una_de_Scriban_no_se_puede_comparar()
        {
            Assert.Null(ComparadorDePlantillas.Comparar("<div>{{ paciente.nombre }}</div>", PlantillaDePrueba.Constancia()));
            Assert.Null(ComparadorDePlantillas.Comparar(PlantillaDePrueba.Constancia(), "{}"));
        }
    }

    public class MotorDePlantillaTests
    {
        [Theory]
        [InlineData(null, MotorDePlantilla.Scriban)]
        [InlineData("", MotorDePlantilla.Scriban)]
        [InlineData("{ \"fecha\": { \"base_mm\": 35 } }", MotorDePlantilla.Scriban)]
        [InlineData("{ no es json", MotorDePlantilla.Scriban)]
        [InlineData("[1]", MotorDePlantilla.Scriban)]
        [InlineData("{\"motor\":7}", MotorDePlantilla.Scriban)]
        [InlineData("{\"motor\":\"otro\"}", "otro")]
        [InlineData(MotorDePlantilla.ConfiguracionPdfme, MotorDePlantilla.Pdfme)]
        public void El_motor_lo_dice_la_configuracion(string? configuracion, string motor) => Assert.Equal(motor, MotorDePlantilla.De(configuracion));

        [Fact]
        public void La_huella_es_la_formula_del_script_047()
        {
            // HASHBYTES('SHA2_256', contenido + N'|' + ISNULL(configuracion, N'')) sobre NVARCHAR: UTF-16LE, hexadecimal en mayúsculas.
            Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes("año|"))), MotorDePlantilla.Huella("año", null));
            Assert.Equal(MotorDePlantilla.Huella("a", ""), MotorDePlantilla.Huella("a", null));
            Assert.NotEqual(MotorDePlantilla.Huella("a", "b"), MotorDePlantilla.Huella("b", "a"));
            Assert.Matches("^[0-9A-F]{64}$", MotorDePlantilla.Huella("a", "b"));
        }
    }
}
