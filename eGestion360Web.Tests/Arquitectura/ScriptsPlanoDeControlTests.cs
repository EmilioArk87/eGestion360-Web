using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;

namespace eGestion360Web.Tests.Arquitectura
{
    /// <summary>
    /// F1.10c: el texto de los scripts 052 (bloqueos en el plano de control, D90) y 053 (retiro de lo que ya no se usa, D91), de la
    /// emergencia que escribe en esas tablas y de los verificadores que cuentan la política. Que los scripts funcionan lo prueban
    /// <c>PlanoDeControlConRlsSqlServerTests</c> y <c>ScriptsDeF110SqlServerTests</c> y los ensayos sobre la base local.
    /// </summary>
    public class ScriptsPlanoDeControlTests
    {
        private static string Raiz()
        {
            var carpeta = new DirectoryInfo(AppContext.BaseDirectory);
            while (carpeta != null && !File.Exists(Path.Combine(carpeta.FullName, "eGestion360Web.csproj")))
                carpeta = carpeta.Parent;
            Assert.True(carpeta != null, "No se encontró eGestion360Web.csproj subiendo desde " + AppContext.BaseDirectory);
            return carpeta!.FullName;
        }

        private static string Script(string archivo) => File.ReadAllText(Path.Combine(Raiz(), "2 - Script SQL", archivo), Encoding.UTF8);

        private static string Codigo(string sql)
            => Regex.Replace(Regex.Replace(sql, @"/\*[\s\S]*?\*/", " "), @"--[^\r\n]*", " ");

        [Theory]
        [InlineData("052_bloqueos_plano_de_control.sql", "052")]
        [InlineData("053_retirar_legado.sql", "053")]
        public void Son_ASCII_y_llevan_PRECHECK_POSTCHECK_y_una_transaccion(string archivo, string numero)
        {
            var s = Script(archivo);
            Assert.True(s.All(c => c < 128), archivo + " debe ser ASCII puro.");
            Assert.Contains($"PRECHECK {numero} correcto", s);
            Assert.Contains($"PRECHECK {numero} no paso, no se cambio nada", s);
            Assert.Contains($"POSTCHECK {numero}", s);
            Assert.Contains($"{numero}: nada que hacer, ya estaba aplicado", s);
            Assert.Contains($"#precheck_{numero}", s);
            Assert.Contains("SET XACT_ABORT ON", s);
            Assert.Contains("SET LOCK_TIMEOUT 30000", s);
            Assert.Single(Regex.Matches(Codigo(s), @"\bBEGIN TRANSACTION\b"));
            Assert.Contains("/alerta-bd", s);
        }

        [Fact]
        public void El_052_solo_agrega_y_trae_su_reversa()
        {
            var s = Script("052_bloqueos_plano_de_control.sql");
            var codigo = Codigo(s);

            Assert.DoesNotMatch(@"\b(DROP (TABLE|FUNCTION|SCHEMA|PROCEDURE)|DROP COLUMN|DROP CONSTRAINT|TRUNCATE|DELETE\s+FROM|UPDATE\s+\w+\.)\b", codigo.Replace("DROP TABLE #", "quitar #"));
            Assert.DoesNotContain("FILTER PREDICATE", codigo);   // leer sigue abierto
            var reversa = s[s.LastIndexOf("/*", StringComparison.Ordinal)..];
            Assert.Contains("DROP FUNCTION seg.fn_tenant_nuevo", reversa);
            Assert.Contains("DROP BLOCK PREDICATE", reversa);
        }

        [Fact]
        public void El_053_borra_solo_lo_declarado_y_dice_que_no_tiene_reversa()
        {
            var s = Script("053_retirar_legado.sql");
            var codigo = Codigo(s);

            var tablas = Regex.Matches(codigo, @"DROP TABLE ([a-z]+\.\w+);").Select(m => m.Groups[1].Value).Order(StringComparer.Ordinal);
            Assert.Equal(new[] { "dbo.empresa_rol_permisos", "dbo.respaldo_personas_019", "retirado.EmailConfiguration", "retirado.paises", "retirado.usuarios",
                "retirado.usuarios_empresas" }, tablas);
            Assert.Equal(new[] { "es_admin" }, Regex.Matches(codigo, @"DROP COLUMN (\w+)").Select(m => m.Groups[1].Value));
            Assert.Equal(new[] { "retirado" }, Regex.Matches(codigo, @"DROP SCHEMA (\w+)").Select(m => m.Groups[1].Value));
            Assert.DoesNotMatch(@"dbo\.Users\b", codigo);   // D89: se queda hasta la Fase 2
            Assert.Contains("SIN REVERSA", s);
            Assert.Contains("REVERTIR.bat", s);
            Assert.Contains("copia previa", s);
        }

        [Fact]
        public void El_modelo_ya_no_conoce_lo_que_retira_el_053()
        {
            using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer("Server=.;Database=modelo").Options);

            Assert.DoesNotContain(db.Model.GetEntityTypes(), e => e.GetTableName() is "empresa_rol_permisos" or "respaldo_personas_019" || e.GetSchema() == "retirado");
            Assert.DoesNotContain(db.Model.GetEntityTypes().SelectMany(e => e.GetProperties()), p => p.GetColumnName() == "es_admin");
        }

        [Fact]
        public void La_emergencia_de_derechos_fija_cada_suscriptor_antes_de_escribir_y_deja_la_sesion_como_estaba()
        {
            var codigo = Codigo(Script("emergencia_derechos_abrir.sql"));

            var escrituras = Regex.Matches(codigo, @"\b(UPDATE|INSERT INTO|DELETE FROM) saas\.(tenants|tenant_planes|membresias|invitaciones)\b").ToList();
            Assert.Equal(3, escrituras.Count);
            foreach (var e in escrituras)
                Assert.True(codigo.LastIndexOf("@key = N'id_tenant', @value = @t;", e.Index, StringComparison.Ordinal) > 0, "Escribe sin fijar antes el suscriptor: " + e.Value);
            Assert.EndsWith("@value = @contexto_previo", Regex.Matches(codigo, @"sp_set_session_context @key = N'id_tenant', (@value = @\w+)").Last().Groups[1].Value);
        }

        [Fact]
        public void Los_verificadores_de_la_comprobacion_diaria_suman_lo_que_agrega_el_052_y_restan_lo_que_retira_el_053()
        {
            var script = Script("052_bloqueos_plano_de_control.sql");
            var bloqueos = Regex.Matches(Codigo(script), @"ADD BLOCK PREDICATE").Count;
            Assert.Equal(4 * ClasificacionDeTablas.ConBloqueosSinFiltro.Count, bloqueos);

            // Lo que cambia en cada comprobación: (por el 052, por el 053). El 053 retira 2 tablas de dbo; una, con 5 claves (una compuesta
            // y una hacia saas.tenants), id_tenant y 5 predicados.
            var esperadas = new Dictionary<string, Dictionary<int, (int, int)>>
            {
                ["verificar_despues_f15.sql"] = new()
                {
                    [140] = (0, -2), [200] = (0, -5), [210] = (0, -1), [220] = (0, -1), [230] = (0, -1), [340] = (bloqueos, -5), [350] = (0, -1),
                    [360] = (bloqueos, -4), [370] = (4, -1), [390] = (bloqueos, 0), [420] = (1, 0),
                },
                ["verificar_despues_f17.sql"] = new()
                {
                    [710] = (0, -2), [720] = (0, -1), [730] = (0, -5), [750] = (0, -5), [760] = (0, -1), [780] = (bloqueos, -5), [790] = (bloqueos, 0), [795] = (1, 0),
                },
            };

            foreach (var (archivo, filas) in esperadas)
            {
                var sql = File.ReadAllText(Path.Combine(Raiz(), "1 - Documetacion", "Operacion", "F1", archivo), Encoding.UTF8);
                Assert.Contains("OBJECT_ID(N'seg.fn_tenant_nuevo', N'IF') IS NOT NULL THEN 1 ELSE 0 END) AS con052", sql);
                Assert.Contains("OBJECT_ID(N'dbo.empresa_rol_permisos', N'U') IS NULL THEN 1 ELSE 0 END) AS con053", sql);

                int Suma(string fila, string bandera)
                {
                    var m = Regex.Match(fila, @"([+-])? ?(?:(\d+) \* )?c\." + bandera + @"\b");
                    return !m.Success ? 0 : (m.Groups[1].Value == "-" ? -1 : 1) * (m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 1);
                }
                var encontradas = Regex.Matches(sql, @"^\s+\((\d+), (?:(?!^\s+\(\d+, )[\s\S])*", RegexOptions.Multiline)
                    .Select(m => (Orden: int.Parse(m.Groups[1].Value), Suma: (Suma(m.Value, "con052"), Suma(m.Value, "con053"))))
                    .Where(f => f.Suma != (0, 0)).ToDictionary(f => f.Orden, f => f.Suma);
                Assert.Equal(filas.OrderBy(f => f.Key), encontradas.OrderBy(f => f.Key));
            }
        }
    }
}
