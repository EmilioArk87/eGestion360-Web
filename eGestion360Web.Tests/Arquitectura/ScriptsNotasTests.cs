using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using eGestion360Web.Data;
using eGestion360Web.Models.Facturacion;
using eGestion360Web.Models.Plataforma;

namespace eGestion360Web.Tests.Arquitectura
{
    /// <summary>El script 057 (notas de crédito y de débito completas) contra el modelo de EF y las reglas de los scripts del repositorio.</summary>
    public class ScriptsNotasTests
    {
        private static readonly string[] Tablas = { "nota_detalles", "nota_aplicaciones" };

        private static string Raiz()
        {
            var carpeta = new DirectoryInfo(AppContext.BaseDirectory);
            while (carpeta != null && !File.Exists(Path.Combine(carpeta.FullName, "eGestion360Web.csproj")))
                carpeta = carpeta.Parent;
            Assert.True(carpeta != null, "No se encontró eGestion360Web.csproj subiendo desde " + AppContext.BaseDirectory);
            return carpeta!.FullName;
        }

        private static string Script()
            => File.ReadAllText(Path.Combine(Raiz(), "2 - Script SQL", "057_facturacion_notas_completas.sql"), Encoding.UTF8);

        private static ApplicationDbContext Modelo()
            => new(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer("Server=.;Database=modelo").Options);

        [Fact]
        public void Es_ASCII_puro_y_trae_PRECHECK_CAMBIO_POSTCHECK_y_ROLLBACK()
        {
            var s = Script();
            Assert.True(s.All(c => c < 128), "El script 057 debe ser ASCII puro (los textos con tilde van con NCHAR).");
            Assert.Contains("PRECHECK 057 correcto", s);
            Assert.Contains("PRECHECK 057 no paso, no se cambio nada", s);
            Assert.Contains("CAMBIO 057 aplicado", s);
            Assert.Contains("Nada que hacer: el script 057 ya estaba aplicado", s);
            Assert.Contains("POSTCHECK", s);
            Assert.Contains("ROLLBACK (reversa; NO ejecutar sin aprobacion /alerta-bd)", s);
            Assert.Contains("SET XACT_ABORT ON", s);
            Assert.Contains("#precheck_057", s);
            Assert.Contains("Falta la marca del PRECHECK", s);
        }

        [Fact]
        public void Las_columnas_de_las_tablas_nuevas_son_las_del_modelo_de_EF()
        {
            var bloque = Regex.Match(Script(), @"INSERT INTO #columnas_057[\s\S]*?;\s*\r?\n").Value;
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
                Assert.Equal(delScript[tabla], entidad.GetProperties().Select(p => p.GetColumnName(id)!).Order(StringComparer.Ordinal).ToList());
            }
        }

        [Fact]
        public void Las_columnas_nuevas_de_notas_estan_en_el_script_y_en_el_modelo()
        {
            var bloque = Regex.Match(Script(), @"INSERT INTO #nuevas_notas_057[\s\S]*?;\s*\r?\n").Value;
            var delScript = Regex.Matches(bloque, @"\(N'(?<columna>\w+)'\)").Cast<Match>()
                .Select(m => m.Groups["columna"].Value).Order(StringComparer.Ordinal).ToList();
            Assert.Equal(24, delScript.Count);

            using var db = Modelo();
            var nota = db.Model.FindEntityType(typeof(Nota))!;
            var id = StoreObjectIdentifier.Table("notas", nota.GetSchema());
            var delModelo = nota.GetProperties().Select(p => p.GetColumnName(id)!).ToList();
            foreach (var columna in delScript) Assert.Contains(columna, delModelo);

            // Las demás columnas de notas son las que ya tenía antes del script
            var anteriores = delModelo.Except(delScript).Order(StringComparer.Ordinal).ToList();
            Assert.Equal(
                new[]
                {
                    "creado_por", "eliminado", "estado", "fecha_anulacion", "fecha_creacion", "fecha_eliminado", "fecha_emision", "fecha_modificacion",
                    "id_cliente", "id_empresa", "id_factura_origen", "id_nota", "id_tenant", "modificado_por", "moneda", "monto", "motivo",
                    "numero", "observaciones", "serie", "tipo", "token_concurrencia"
                }.Order(StringComparer.Ordinal).ToList(),
                anteriores);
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

        [Fact]
        public void No_toca_los_datos_existentes_ni_agrega_permisos()
        {
            var s = Script();
            // Solo estructura: ningún INSERT, UPDATE ni DELETE sobre tablas reales (los INSERT de abajo son de las tablas temporales)
            Assert.DoesNotMatch(@"(?im)^\s*(UPDATE|DELETE)\s+(dbo|saas|seg)\.", s);
            Assert.DoesNotMatch(@"(?im)INSERT\s+INTO\s+(dbo|saas|seg)\.", s);
            Assert.DoesNotContain("saas.permisos", s);
            // El PRECHECK aborta si ya hubiera notas: no se migra nada
            Assert.Contains("dbo.notas tiene", s);
        }

        // Los verificadores de la comprobación diaria cuentan tablas, claves y predicados de toda la base: si no conocen el 057,
        // dan alertas falsas el día que se aplica.
        [Fact]
        public void Los_verificadores_de_la_comprobacion_diaria_suman_lo_que_agrega_el_057()
        {
            var script = Script();
            var tablas = Tablas.Length;
            var claves = Regex.Matches(script, @"CONSTRAINT FKT_\w+ FOREIGN KEY").Count;
            // 4 de nota_detalles (nota, línea de factura, producto, impuesto), 2 de nota_aplicaciones y la de dbo.notas hacia fiscal_autorizaciones
            Assert.Equal(7, claves);
            Assert.DoesNotContain("REFERENCES saas.tenants", script);   // por eso no cambian las claves hacia saas.tenants

            var esperadas = new Dictionary<string, Dictionary<int, int>>
            {
                ["verificar_despues_f15.sql"] = new()
                {
                    [140] = tablas, [200] = claves, [210] = claves, [230] = tablas,
                    [340] = 5 * tablas, [350] = tablas, [360] = 4 * tablas, [370] = tablas,
                },
                ["verificar_despues_f17.sql"] = new()
                {
                    [710] = tablas, [720] = tablas, [730] = claves, [750] = claves, [780] = 5 * tablas,
                },
            };

            foreach (var (archivo, filas) in esperadas)
            {
                var sql = File.ReadAllText(Path.Combine(Raiz(), "1 - Documetacion", "Operacion", "F1", archivo), Encoding.UTF8);
                Assert.Contains("OBJECT_ID(N'dbo.nota_detalles', N'U') IS NOT NULL THEN 1 ELSE 0 END) AS con057", sql);
                var encontradas = Regex.Matches(sql, @"^\s+\((\d+), (?:(?!^\s+\(\d+, )[\s\S])*?(\d+) \* c\.con057(?: [+-] (?:\d+ \* )?c\.con05[23])* AS NVARCHAR", RegexOptions.Multiline)
                    .ToDictionary(m => int.Parse(m.Groups[1].Value), m => int.Parse(m.Groups[2].Value));
                Assert.Equal(filas.OrderBy(f => f.Key), encontradas.OrderBy(f => f.Key));
            }
        }
    }
}
