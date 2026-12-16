using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using eGestion360Web.Services.Reportes;

namespace eGestion360Web.Tests.Arquitectura
{
    /// <summary>
    /// pdfme dentro de la app (ADR-031, RP20): lo que se sirve en wwwroot/lib/pdfme es lo que armó herramientas/pdfme con versiones
    /// fijas, trae sus licencias y no pide nada a un sitio externo.
    /// </summary>
    public class PaquetePdfmeTests
    {
        private static string Raiz()
        {
            var carpeta = new DirectoryInfo(AppContext.BaseDirectory);
            while (carpeta != null && !File.Exists(Path.Combine(carpeta.FullName, "eGestion360Web.csproj")))
                carpeta = carpeta.Parent;
            Assert.True(carpeta != null, "No se encontró eGestion360Web.csproj subiendo desde " + AppContext.BaseDirectory);
            return carpeta!.FullName;
        }

        private static string Herramienta(string archivo) => Path.Combine(Raiz(), "herramientas", "pdfme", archivo);

        private static string Servido(string archivo) => Path.Combine(Raiz(), "wwwroot", "lib", "pdfme", archivo.Replace('/', Path.DirectorySeparatorChar));

        private static JsonElement Json(string ruta)
        {
            using var documento = JsonDocument.Parse(File.ReadAllText(ruta, Encoding.UTF8));
            return documento.RootElement.Clone();
        }

        private static Dictionary<string, string> VersionesPedidas()
        {
            var paquete = Json(Herramienta("package.json"));
            return paquete.GetProperty("dependencies").EnumerateObject().Concat(paquete.GetProperty("devDependencies").EnumerateObject())
                .ToDictionary(p => p.Name, p => p.Value.GetString()!);
        }

        [Fact]
        public void Las_versiones_son_exactas_y_las_mismas_en_package_lock_y_armado()
        {
            var pedidas = VersionesPedidas();
            var fijadas = Json(Herramienta("package-lock.json")).GetProperty("packages");
            var armadas = Json(Herramienta("armado.json")).GetProperty("versiones").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);

            Assert.All(pedidas, p => Assert.Matches(@"^\d+\.\d+\.\d+$", p.Value));
            Assert.All(pedidas, p => Assert.Equal(p.Value, fijadas.GetProperty("node_modules/" + p.Key).GetProperty("version").GetString()));
            Assert.Equal(pedidas.OrderBy(p => p.Key, StringComparer.Ordinal), armadas.OrderBy(p => p.Key, StringComparer.Ordinal));

            // pdfme publica sus paquetes juntos: mezclar versiones rompe las plantillas.
            var pdfme = fijadas.EnumerateObject().Where(p => p.Name.StartsWith("node_modules/@pdfme/", StringComparison.Ordinal)).ToList();
            Assert.True(pdfme.Count >= 4);
            Assert.Single(pdfme.Select(p => p.Value.GetProperty("version").GetString()).Distinct());
        }

        [Fact]
        public void Lo_que_admite_el_servidor_es_lo_que_trae_el_paquete()
        {
            var armado = Json(Herramienta("armado.json"));
            Assert.Equal(MotorDePlantilla.VersionPdfme, armado.GetProperty("versiones").GetProperty("@pdfme/common").GetString());

            var fuentes = armado.GetProperty("archivos").EnumerateObject().Where(a => a.Name.EndsWith(".ttf", StringComparison.Ordinal)).Select(a => a.Name["fuentes/".Length..]);
            Assert.Equal(fuentes.Order(StringComparer.Ordinal), PlantillaPdfme.Letras.Values.Order(StringComparer.Ordinal));

            // Los tipos de la entrada del paquete: { 'Texto': text, … 'QR': barcodes.qrcode }
            var plugins = Regex.Match(File.ReadAllText(Herramienta("entrada.js")), @"const plugins = \{(?<c>.*?)\};", RegexOptions.Singleline).Groups["c"].Value;
            var tipos = Regex.Matches(plugins, @"':\s*(?:barcodes\.)?(?<t>\w+)").Select(m => m.Groups["t"].Value);
            Assert.Equal(tipos.Order(StringComparer.Ordinal), PlantillaPdfme.TiposPermitidos.Order(StringComparer.Ordinal));
        }

        [Fact]
        public void Todo_lo_que_se_instala_viene_del_registro_de_npm_y_con_su_huella()
        {
            var paquetes = Json(Herramienta("package-lock.json")).GetProperty("packages").EnumerateObject().Where(p => p.Name.Length > 0).ToList();
            Assert.NotEmpty(paquetes);
            Assert.All(paquetes, p =>
            {
                Assert.StartsWith("https://registry.npmjs.org/", p.Value.GetProperty("resolved").GetString());
                Assert.StartsWith("sha512-", p.Value.GetProperty("integrity").GetString());
            });
        }

        [Fact]
        public void Lo_que_se_sirve_es_exactamente_lo_armado()
        {
            var armado = Json(Herramienta("armado.json")).GetProperty("archivos").EnumerateObject().ToList();
            var servidos = Directory.GetFiles(Servido(""), "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(Servido(""), f).Replace(Path.DirectorySeparatorChar, '/'));
            Assert.Equal(armado.Select(a => a.Name).OrderBy(n => n, StringComparer.Ordinal), servidos.OrderBy(n => n, StringComparer.Ordinal));

            Assert.All(armado, a =>
            {
                var datos = File.ReadAllBytes(Servido(a.Name));
                Assert.True(a.Value.GetProperty("sha256").GetString() == Convert.ToHexStringLower(SHA256.HashData(datos)),
                    $"{a.Name} no es el que armó herramientas/pdfme/armar.mjs. No se edita a mano; si Git le cambió el fin de línea, revisar .gitattributes.");
                Assert.Equal(a.Value.GetProperty("bytes").GetInt64(), datos.LongLength);
            });
        }

        [Fact]
        public void El_paquete_no_nombra_ningun_CDN_y_sus_direcciones_externas_son_las_revisadas()
        {
            // Son enlaces de ayuda, espacios de nombres y avisos de licencia: ninguna se descarga. Una nueva se revisa antes de agregarla.
            var revisadas = new[]
            {
                "emscripten.org", "www.w3.org", "json-schema.org", "github.com", "pdfme.com", "react.dev", "fb.me", "goo.gl", "id.gs1.org",
                "www.abc.net", "feross.org", "jaywcjlove.github.io", "jedwatson.github.io", "www.apache.org",
            };
            var paquete = File.ReadAllText(Servido("pdfme.bundle.js"), Encoding.UTF8);
            var sitios = Regex.Matches(paquete, @"https?://([a-zA-Z0-9.\-]+)").Select(m => m.Groups[1].Value.TrimEnd('.')).Distinct().OrderBy(s => s);

            Assert.Empty(sitios.Except(revisadas));
            Assert.DoesNotMatch(@"alicdn|jsdelivr|unpkg\.com|cdnjs|googleapis|gstatic", paquete);
        }

        [Fact]
        public void Las_licencias_acompanan_al_paquete_y_a_la_fuente()
        {
            var licencias = File.ReadAllText(Servido("LICENCIAS.txt"), Encoding.UTF8);
            foreach (var nombre in new[] { "@pdfme/ui", "@pdfme/pdf-lib", "react", "antd", "dompurify", "clawpdf", "Roboto" })
                Assert.Contains(nombre, licencias);
            Assert.Contains("Permission is hereby granted, free of charge", licencias);
            Assert.Contains("Apache License", licencias);
            Assert.Contains("SIL Open Font License, Version 1.1", File.ReadAllText(Servido("fuentes/LICENCIA-Arimo-OFL.txt"), Encoding.UTF8));
        }

        [Fact]
        public void La_herramienta_no_se_publica_con_el_sitio_y_Git_no_toca_lo_armado()
        {
            var proyecto = File.ReadAllText(Path.Combine(Raiz(), "eGestion360Web.csproj"), Encoding.UTF8);
            Assert.Contains(@"<Content Remove=""herramientas\**"" />", proyecto);
            Assert.Contains(@"<None Remove=""herramientas\**"" />", proyecto);
            Assert.Contains("wwwroot/lib/pdfme/** -text", File.ReadAllText(Path.Combine(Raiz(), ".gitattributes"), Encoding.UTF8));
            Assert.False(Directory.Exists(Herramienta("node_modules")), "armar.mjs instala en una carpeta temporal: no debe quedar node_modules en el repositorio.");
        }
    }
}
