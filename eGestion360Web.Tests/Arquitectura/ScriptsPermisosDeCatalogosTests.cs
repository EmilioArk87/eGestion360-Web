using System.Text;
using System.Text.RegularExpressions;

namespace eGestion360Web.Tests.Arquitectura
{
    /// <summary>
    /// El script 059 (permisos de los catálogos que usa la factura) contra las reglas de los scripts del repositorio. Que su catálogo
    /// coincida con <c>CatalogoDePermisos</c> y que las cifras del verificador cuadren lo comprueba <see cref="ScriptsPermisosTests"/>.
    /// </summary>
    public class ScriptsPermisosDeCatalogosTests
    {
        private static string Leer(params string[] partes)
        {
            var carpeta = new DirectoryInfo(AppContext.BaseDirectory);
            while (carpeta != null && !File.Exists(Path.Combine(carpeta.FullName, "eGestion360Web.csproj")))
                carpeta = carpeta.Parent;
            Assert.True(carpeta != null, "No se encontró eGestion360Web.csproj subiendo desde " + AppContext.BaseDirectory);
            return File.ReadAllText(Path.Combine(new[] { carpeta!.FullName }.Concat(partes).ToArray()), Encoding.UTF8);
        }

        private static string Script() => Leer("2 - Script SQL", "059_permisos_catalogos_facturacion.sql");

        /// <summary>Lo que se ejecuta: sin la reversa comentada del final y sin las líneas de comentario.</summary>
        private static string Cambio()
        {
            var s = Script();
            return Regex.Replace(s[..s.LastIndexOf("/*", StringComparison.Ordinal)], @"--[^\r\n]*", string.Empty);
        }

        [Fact]
        public void Es_ASCII_puro_y_trae_PRECHECK_CAMBIO_POSTCHECK_y_ROLLBACK()
        {
            var s = Script();
            Assert.True(s.All(c => c < 128), "El script 059 debe ser ASCII puro.");
            Assert.Contains("PRECHECK 059 correcto", s);
            Assert.Contains("CAMBIO 059 aplicado", s);
            Assert.Contains("Nada que hacer: el script 059 ya estaba aplicado", s);
            Assert.Contains("POSTCHECK", s);
            Assert.Contains("ROLLBACK (reversa; NO ejecutar sin aprobacion /alerta-bd)", s);
            Assert.Contains("SET XACT_ABORT ON", s);
            Assert.Contains("Falta la marca del PRECHECK", s);
        }

        [Fact]
        public void Solo_agrega_filas_en_el_plano_de_control_y_no_toca_ningun_rol_de_empresa()
        {
            var cambio = Cambio();

            var escritas = Regex.Matches(cambio, @"INSERT INTO (?<tabla>[#\w.]+)").Cast<Match>()
                .Select(m => m.Groups["tabla"].Value).Distinct().Order(StringComparer.Ordinal).ToArray();
            Assert.Equal(new[] { "#catalogo_059", "#plantillas_059", "#precheck_059", "saas.permisos", "saas.roles_plantilla_permisos" }, escritas);
            Assert.DoesNotMatch(@"\b(UPDATE|DELETE|MERGE|TRUNCATE|ALTER TABLE|CREATE TABLE dbo|DROP TABLE dbo)\b", cambio);
            Assert.DoesNotContain("dbo.rol_permisos", cambio);
        }

        [Fact]
        public void Cada_plantilla_recibe_lo_que_dice_el_plan()
        {
            var s = Script();

            Assert.Contains("SELECT 'catalogos_administrador', modulo + '.' + recurso + '.' + accion FROM #catalogo_059", s);
            Assert.Contains("WHERE accion = 'ver' OR (recurso = 'productos' AND accion IN ('crear', 'editar'))", s);   // operador
            Assert.Matches(@"SELECT 'catalogos_consulta',[^\r\n]*\r?\nWHERE accion = 'ver';", s);
        }

        [Fact]
        public void El_indice_de_scripts_lo_nombra()
            => Assert.Contains("| 059 | 059_permisos_catalogos_facturacion.sql |", Leer("1 - Documetacion", "INDICE_SCRIPTS_SQL.md"));
    }
}
