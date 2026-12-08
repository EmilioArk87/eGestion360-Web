using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using eGestion360Web.Data;

namespace eGestion360Web.Tests.Arquitectura
{
    /// <summary>El script 055 (datos del adquirente) contra el modelo de EF y las reglas de los scripts del repositorio.</summary>
    public class ScriptsAdquirenteTests
    {
        private static string Script(string archivo = "055_facturacion_adquirente.sql")
        {
            var carpeta = new DirectoryInfo(AppContext.BaseDirectory);
            while (carpeta != null && !File.Exists(Path.Combine(carpeta.FullName, "eGestion360Web.csproj")))
                carpeta = carpeta.Parent;
            Assert.True(carpeta != null, "No se encontró eGestion360Web.csproj subiendo desde " + AppContext.BaseDirectory);
            return File.ReadAllText(Path.Combine(carpeta!.FullName, "2 - Script SQL", archivo), Encoding.UTF8);
        }

        [Fact]
        public void Es_ASCII_puro_y_trae_PRECHECK_CAMBIO_POSTCHECK_y_ROLLBACK()
        {
            var s = Script();
            Assert.True(s.All(c => c < 128), "El script 055 debe ser ASCII puro.");
            Assert.Contains("PRECHECK 055 correcto", s);
            Assert.Contains("CAMBIO 055 aplicado", s);
            Assert.Contains("Nada que hacer: el script 055 ya estaba aplicado", s);
            Assert.Contains("POSTCHECK", s);
            Assert.Contains("ROLLBACK (reversa; NO ejecutar sin aprobacion /alerta-bd)", s);
            Assert.Contains("SET XACT_ABORT ON", s);
            Assert.Contains("Falta la marca del PRECHECK", s);
        }

        [Fact]
        public void Cada_columna_que_agrega_el_script_esta_en_el_modelo_de_EF()
        {
            var bloque = Regex.Match(Script(), @"INSERT INTO #columnas_055[\s\S]*?;\s*\r?\n").Value;
            var delScript = Regex.Matches(bloque, @"\(N'dbo\.(?<tabla>\w+)', N'(?<columna>\w+)'\)").Cast<Match>()
                .Select(m => (Tabla: m.Groups["tabla"].Value, Columna: m.Groups["columna"].Value))
                .ToList();
            Assert.Equal(15, delScript.Count);

            using var db = new ApplicationDbContext(
                new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer("Server=.;Database=modelo").Options);
            foreach (var (tabla, columna) in delScript)
            {
                var entidad = db.Model.GetEntityTypes().Single(e => e.GetTableName() == tabla);
                var id = StoreObjectIdentifier.Table(tabla, entidad.GetSchema());
                Assert.True(entidad.GetProperties().Any(p => p.GetColumnName(id) == columna), $"{tabla}.{columna} no está en el modelo.");
            }
        }

        [Fact]
        public void El_054_tolera_la_columna_que_el_055_agrega_a_una_de_sus_tablas()
            => Assert.Contains("c.name = N'monto_identificacion_consumidor'", Script("054_facturacion_fiscal_cai.sql"));
    }
}
