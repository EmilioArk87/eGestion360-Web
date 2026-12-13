using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using eGestion360Web.Data;
using eGestion360Web.Models.Facturacion;
using eGestion360Web.Models.Plataforma;

namespace eGestion360Web.Tests.Arquitectura
{
    /// <summary>El script 054 (numeración fiscal) contra el modelo de EF y las reglas de los scripts del repositorio.</summary>
    public class ScriptsFiscalTests
    {
        private static readonly string[] Tablas =
        {
            "fiscal_datos_emisor", "fiscal_establecimientos", "fiscal_puntos_emision", "fiscal_autorizaciones", "fiscal_numeros_anulados"
        };

        private static string Script()
        {
            var carpeta = new DirectoryInfo(AppContext.BaseDirectory);
            while (carpeta != null && !File.Exists(Path.Combine(carpeta.FullName, "eGestion360Web.csproj")))
                carpeta = carpeta.Parent;
            Assert.True(carpeta != null, "No se encontró eGestion360Web.csproj subiendo desde " + AppContext.BaseDirectory);
            return File.ReadAllText(Path.Combine(carpeta!.FullName, "2 - Script SQL", "054_facturacion_fiscal_cai.sql"), Encoding.UTF8);
        }

        private static ApplicationDbContext Modelo()
            => new(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer("Server=.;Database=modelo").Options);

        [Fact]
        public void Es_ASCII_puro_y_trae_PRECHECK_CAMBIO_POSTCHECK_y_ROLLBACK()
        {
            var s = Script();
            Assert.True(s.All(c => c < 128), "El script 054 debe ser ASCII puro (los textos con tilde van con NCHAR).");
            Assert.Contains("PRECHECK 054 correcto", s);
            Assert.Contains("CAMBIO 054 aplicado", s);
            Assert.Contains("Nada que hacer: el script 054 ya estaba aplicado", s);
            Assert.Contains("POSTCHECK", s);
            Assert.Contains("ROLLBACK (reversa; NO ejecutar sin aprobacion /alerta-bd)", s);
            Assert.Contains("SET XACT_ABORT ON", s);
            Assert.Contains("#precheck_054", s);
            Assert.Contains("Falta la marca del PRECHECK", s);
        }

        [Fact]
        public void Las_columnas_de_las_tablas_fiscales_son_las_del_modelo_de_EF()
        {
            var bloque = Regex.Match(Script(), @"INSERT INTO #columnas_054[\s\S]*?;\s*\r?\n").Value;
            var delScript = Regex.Matches(bloque, @"\(N'dbo\.(?<tabla>\w+)', N'(?<columna>\w+)'\)").Cast<Match>()
                .GroupBy(m => m.Groups["tabla"].Value)
                .ToDictionary(g => g.Key, g => g.Select(m => m.Groups["columna"].Value).Order(StringComparer.Ordinal).ToList());

            Assert.Equal(Tablas.Order(StringComparer.Ordinal), delScript.Keys.Order(StringComparer.Ordinal));

            using var db = Modelo();
            foreach (var tabla in Tablas)
            {
                var entidad = db.Model.GetEntityTypes().Single(e => e.GetTableName() == tabla);
                var id = StoreObjectIdentifier.Table(tabla, entidad.GetSchema());
                Assert.True(typeof(ITenantEntity).IsAssignableFrom(entidad.ClrType), entidad.ClrType.Name + " debe ser ITenantEntity.");
                // El script 055 agrega después una columna a los datos del emisor.
                var esperadas = tabla == "fiscal_datos_emisor"
                    ? delScript[tabla].Append("monto_identificacion_consumidor").Order(StringComparer.Ordinal).ToList()
                    : delScript[tabla];
                Assert.Equal(esperadas, entidad.GetProperties().Select(p => p.GetColumnName(id)!).Order(StringComparer.Ordinal).ToList());
            }
        }

        [Fact]
        public void Las_columnas_nuevas_de_facturas_estan_en_el_script_y_en_el_modelo()
        {
            Assert.Contains("ALTER TABLE dbo.facturas ADD id_autorizacion INT NULL, numero_fiscal VARCHAR(19) NULL, datos_fiscales NVARCHAR(MAX) NULL", Script());

            using var db = Modelo();
            var factura = db.Model.FindEntityType(typeof(Factura))!;
            var id = StoreObjectIdentifier.Table("facturas", factura.GetSchema());
            var columnas = factura.GetProperties().Select(p => p.GetColumnName(id)).ToList();
            Assert.Contains("id_autorizacion", columnas);
            Assert.Contains("numero_fiscal", columnas);
            Assert.Contains("datos_fiscales", columnas);
        }

        [Fact]
        public void Cada_tabla_nueva_entra_en_la_politica_con_un_filtro_y_cuatro_bloqueos()
        {
            var altas = Regex.Matches(Script(), @"N'(ALTER SECURITY POLICY seg\.pol_tenant\s+ADD [^']+)'").Select(m => m.Groups[1].Value).ToList();
            Assert.Equal(Tablas.Length, altas.Count);

            foreach (var tabla in Tablas)
            {
                var alta = Assert.Single(altas, a => Regex.IsMatch(a, $@"ON dbo\.{tabla}\b"));
                Assert.Single(Regex.Matches(alta, @"ADD FILTER PREDICATE seg\.fn_tenant_actual\(id_tenant\)"));
                Assert.Equal(4, Regex.Matches(alta, @"ADD BLOCK PREDICATE seg\.fn_tenant_actual\(id_tenant\)").Count);
            }
        }
    }
}
