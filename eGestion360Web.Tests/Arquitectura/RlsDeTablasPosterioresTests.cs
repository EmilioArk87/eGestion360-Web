using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Tests.SqlServer.Rls;

namespace eGestion360Web.Tests.Arquitectura
{
    /// <summary>
    /// Toda tabla con <c>id_tenant</c> que crea un script posterior a la salida de F1 entra a <c>seg.pol_tenant</c> en su script, con un
    /// filtro y cuatro bloqueos y las funciones de su categoría. No necesita SQL Server: lee las mismas sentencias que
    /// <see cref="EntornoRlsReal"/> aplica a la base de pruebas. Las del plano de control que se escriben trabajando para un suscriptor
    /// llevan los cuatro bloqueos y ningún filtro (script 052).
    /// </summary>
    public class RlsDeTablasPosterioresTests
    {
        /// <summary>Los predicados de las altas posteriores a F1: tabla, función y operación («FILTER» para el filtro).</summary>
        private static List<(string Tabla, string Funcion, string Operacion)> Predicados()
            => EntornoRlsReal.AltasEnLaPoliticaPosterioresAF1()
                .SelectMany(alta => Regex.Matches(alta,
                    @"(FILTER|BLOCK) PREDICATE seg\.(\w+)\(id_tenant\) ON \w+\.(\w+)(?:\s+(AFTER INSERT|AFTER UPDATE|BEFORE UPDATE|BEFORE DELETE))?"))
                .Select(m => (m.Groups[3].Value, m.Groups[2].Value, m.Groups[1].Value == "FILTER" ? "FILTER" : m.Groups[4].Value))
                .ToList();

        private static List<TablaClasificada> TablasQueDebenEntrar()
            => ClasificacionDeTablas.PosterioresASalidaDeF1.Where(t => ClasificacionDeTablas.LlevaIdTenant(t.Categoria)).ToList();

        [Fact]
        public void Cada_tabla_de_tenant_posterior_a_F1_entra_a_la_politica_con_un_filtro_y_cuatro_bloqueos()
        {
            var tablas = TablasQueDebenEntrar();
            Assert.True(tablas.Count >= 18, $"Solo hay {tablas.Count} tablas de tenant posteriores a F1.");
            var predicados = Predicados();
            var problemas = new List<string>();

            foreach (var tabla in tablas)
            {
                var mixta = tabla.Categoria == CategoriaTabla.Mixta;
                var esperados = new[] { "AFTER INSERT", "AFTER UPDATE", "BEFORE DELETE", "BEFORE UPDATE", "FILTER" }
                    .Select(operacion => operacion + " " + (!mixta ? "fn_tenant_actual" : operacion == "FILTER" ? "fn_mixta_lectura" : "fn_mixta_escritura"))
                    .ToList();
                var reales = predicados.Where(p => p.Tabla == tabla.Tabla).Select(p => p.Operacion + " " + p.Funcion).Order(StringComparer.Ordinal).ToList();

                if (!esperados.SequenceEqual(reales))
                    problemas.Add($"{tabla.Tabla} (script {tabla.CreadaPorScript}): [{string.Join(", ", reales)}]");
            }

            Assert.True(problemas.Count == 0, "Tablas sin la política que les toca: " + string.Join(" | ", problemas));
        }

        [Fact]
        public void La_politica_no_recibe_despues_de_F1_tablas_sin_clasificar_como_de_tenant_o_mixtas()
        {
            var clasificadas = TablasQueDebenEntrar().Select(t => t.Tabla).ToHashSet();

            Assert.Empty(Predicados().Select(p => p.Tabla).Distinct()
                .Where(t => !clasificadas.Contains(t) && !ClasificacionDeTablas.ConBloqueosSinFiltro.Contains(t)));
        }

        [Fact]
        public void El_plano_de_control_que_se_escribe_por_suscriptor_lleva_cuatro_bloqueos_y_ningun_filtro()
        {
            var predicados = Predicados();

            foreach (var tabla in ClasificacionDeTablas.ConBloqueosSinFiltro)
            {
                // La fila de un suscriptor nuevo nace antes de que exista su id: su AFTER INSERT acepta una conexión aún sin suscriptor.
                var esperados = new[] { "AFTER INSERT", "AFTER UPDATE", "BEFORE DELETE", "BEFORE UPDATE" }
                    .Select(o => o + " " + (tabla == "tenants" && o == "AFTER INSERT" ? "fn_tenant_nuevo" : "fn_tenant_actual"));
                Assert.Equal(esperados, predicados.Where(p => p.Tabla == tabla).Select(p => p.Operacion + " " + p.Funcion).Order(StringComparer.Ordinal));
                Assert.Equal(CategoriaTabla.Plataforma, ClasificacionDeTablas.Todas.Single(t => t.Tabla == tabla).Categoria);
            }
        }

        [Fact]
        public void Una_tabla_nueva_de_saas_con_id_tenant_obligatorio_tiene_que_llevar_los_bloqueos()
        {
            using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer("Server=.;Database=modelo").Options);
            var conTenant = db.Model.GetEntityTypes()
                .Where(e => e.GetSchema() == "saas" && e.GetProperties().Any(p => p.GetColumnName() == "id_tenant" && !p.IsNullable))
                .Select(e => e.GetTableName()!).Distinct().Order(StringComparer.Ordinal);

            // auditoria_plataforma tiene id_tenant opcional: guarda también los hechos de la plataforma y solo admite agregar filas (045).
            Assert.Equal(ClasificacionDeTablas.ConBloqueosSinFiltro, conTenant);
        }
    }
}
