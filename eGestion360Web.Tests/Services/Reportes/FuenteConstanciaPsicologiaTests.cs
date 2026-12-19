using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using eGestion360Web.Data;
using eGestion360Web.Models.Psicologia;
using eGestion360Web.Services.Auditoria;
using eGestion360Web.Services.Permisos;
using eGestion360Web.Services.Personas;
using eGestion360Web.Services.Psicologia;
using eGestion360Web.Services.Reportes;
using eGestion360Web.Tests.Infra;
using eGestion360Web.Tests.Services.Psicologia;

namespace eGestion360Web.Tests.Services.Reportes
{
    /// <summary>La fuente psi.constancia (ADR-031, RP19 y RP22): sus campos, su ejemplo, la carga con sus reglas y el aislamiento (datos inventados).</summary>
    public class FuenteConstanciaPsicologiaTests : IDisposable
    {
        private readonly BaseDeDatosDePrueba _bd = new();
        private readonly RelojFijo _reloj = new(new DateTimeOffset(2026, 12, 8, 18, 0, 0, TimeSpan.Zero));

        public void Dispose() => _bd.Dispose();

        private ApplicationDbContext Contexto() => _bd.Crear(new AuditoriaCambiosInterceptor(new ContextoAuditoriaFijo { Usuario = "psi.ana", IdEmpresa = DatosBase.EmpresaA }));

        private Task<int> Constancia(string? sexo = "M", string resultado = ResultadosConstancia.Apto) => EmitirAsync(_bd, _reloj, sexo, resultado);

        /// <summary>Una constancia emitida en la empresa A a un paciente inventado; sin <paramref name="plantilla"/>, de un tipo sin formato.</summary>
        internal static async Task<int> EmitirAsync(BaseDeDatosDePrueba bd, RelojFijo reloj, string? sexo = "M", string resultado = ResultadosConstancia.Apto,
            string? plantilla = PlantillasConstancia.LicenciaConducir, string primerNombre = "Carlos", string primerApellido = "Mejía")
        {
            ApplicationDbContext Contexto() => bd.Crear(new AuditoriaCambiosInterceptor(new ContextoAuditoriaFijo { Usuario = "psi.ana", IdEmpresa = DatosBase.EmpresaA }));

            int paciente, tipo;
            var pruebas = new List<int>();
            using (var db = Contexto())
            {
                var catalogo = new CatalogoPsicologiaService(db, reloj, NullLogger<CatalogoPsicologiaService>.Instance);
                tipo = (await catalogo.GuardarTipoConstanciaAsync(new ElementoCatalogoInput
                {
                    IdEmpresa = DatosBase.EmpresaA, Codigo = "LICENCIA", Nombre = "Licencia", Plantilla = plantilla,
                    FolioDesde = 100, FolioHasta = 120, Usuario = "psi.ana"
                })).Valor;
                foreach (var (codigo, nombre) in new[] { ("PPM", "Prueba Psicológica de Manejo"), ("IP2", "Inventario de Personalidad") })
                    pruebas.Add((await catalogo.GuardarPruebaAsync(new ElementoCatalogoInput { IdEmpresa = DatosBase.EmpresaA, Codigo = codigo, Nombre = nombre, Usuario = "psi.ana" })).Valor);
                var rp = await PacienteServiceTests.Servicio(db, reloj).RegistrarAsync(new RegistrarPacienteInput
                {
                    IdEmpresa = DatosBase.EmpresaA, Usuario = "psi.ana",
                    Persona = new PersonaDatosInput { PrimerNombre = primerNombre, PrimerApellido = primerApellido, Documento = "0501-1998-00412", Sexo = sexo }
                });
                Assert.True(rp.Ok, string.Join(" | ", rp.Errores.Select(e => e.Mensaje)));
                paciente = rp.Paciente!.IdPaciente;
            }
            using (var db = Contexto())
            {
                var r = await new ConstanciaService(db, reloj, NullLogger<ConstanciaService>.Instance).EmitirAsync(new EmitirConstanciaInput
                {
                    IdEmpresa = DatosBase.EmpresaA, IdPaciente = paciente, IdTipoConstancia = tipo, IdsPruebas = pruebas,
                    Resultado = plantilla == null ? null : resultado, Usuario = "psi.ana"
                });
                Assert.True(r.Ok, string.Join(" | ", r.Errores.Select(e => e.Mensaje)));
                return r.Valor!.IdConstancia;
            }
        }

        [Fact]
        public async Task Carga_la_constancia_con_un_valor_por_campo_y_la_misma_redaccion_de_la_hoja()
        {
            var id = await Constancia();
            using var db = _bd.Crear();
            var r = (await new FuenteConstanciaPsicologia(db).CargarAsync(DatosBase.EmpresaA, id))!;

            Assert.Equal(new Dictionary<string, string>
            {
                ["fecha_dia"] = "8", ["fecha_mes"] = "diciembre", ["fecha_anio"] = "26", ["tratamiento"] = "el señor", ["nombre"] = "Carlos Mejía",
                ["dni"] = "0501-1998-00412", ["resultado"] = "apto", ["pruebas"] = "Inventario de Personalidad (IP2), Prueba Psicológica de Manejo (PPM)",
                ["nombre_junto"] = "Carlos\u00a0Mejía", ["dni_junto"] = "DNI\u00a00501-1998-00412"
            }, r.Valores);
            Assert.Equal(PlantillasConstancia.CodigoReporteLicenciaConducir, r.ReporteDelFormato);
            Assert.Null(r.Impedimento);
            Assert.StartsWith("Constancia ", r.Descripcion);

            var para = (await new FuenteConstanciaPsicologia(db).CargarConstanciaAsync(DatosBase.EmpresaA, id))!;
            Assert.Equal((r.Valores["fecha_dia"], r.Valores["fecha_mes"], r.Valores["fecha_anio"], r.Valores["pruebas"]),
                (para.Texto!.Dia, para.Texto.Mes, para.Texto.Anio, para.Texto.Pruebas));
            Assert.Contains($"{r.Valores["tratamiento"]} {r.Valores["nombre"]}, con DNI {r.Valores["dni"]}, ", para.Texto.Cuerpo);
        }

        [Fact]
        public async Task Sin_DNI_ni_sexo_los_campos_van_vacios_y_no_nulos()
        {
            var id = await Constancia(sexo: null, resultado: ResultadosConstancia.NoApto);
            using (var editar = Contexto())
            {
                // Le dieron de baja el DNI y le queda un pasaporte: la hoja dice «con DNI», así que el pasaporte no se usa.
                var dni = await editar.PersonaDocumentos.SingleAsync();
                dni.TipoDocumento = "PASAPORTE";
                await editar.SaveChangesAsync();
            }
            using var db = _bd.Crear();
            var r = (await new FuenteConstanciaPsicologia(db).CargarAsync(DatosBase.EmpresaA, id))!;
            Assert.Equal(("", "el (la) señor(a)", "no_apto"), (r.Valores["dni"], r.Valores["tratamiento"], r.Valores["resultado"]));
            Assert.Equal("DNI\u00a0________________", r.Valores["dni_junto"]);
        }

        [Fact]
        public async Task Un_nombre_que_no_cabe_en_un_renglon_se_puede_partir_entre_palabras()
        {
            var id = await EmitirAsync(_bd, _reloj, primerNombre: "Maximiliano Alejandro", primerApellido: "Fernández de Villavicencio y Santamaría");
            using var db = _bd.Crear();
            var r = (await new FuenteConstanciaPsicologia(db).CargarAsync(DatosBase.EmpresaA, id))!;
            Assert.True(r.Valores["nombre"].Length > 45);
            Assert.Equal(r.Valores["nombre"], r.Valores["nombre_junto"]);
            Assert.DoesNotContain('\u00a0', r.Valores["nombre_junto"]);
        }

        [Fact]
        public async Task El_reporte_de_un_formato_solo_sirve_para_las_constancias_de_ese_formato()
        {
            var id = await EmitirAsync(_bd, _reloj, plantilla: null);
            using var db = _bd.Crear();
            var fuente = new FuenteConstanciaPsicologia(db);
            var r = (await fuente.CargarAsync(DatosBase.EmpresaA, id))!;

            Assert.Null(r.ReporteDelFormato);
            Assert.False(fuente.Admite(PlantillasConstancia.CodigoReporteLicenciaConducir, r));   // diría «APTO para conducir» sin resultado
            Assert.True(fuente.Admite("emp_constancia_general", r));
            Assert.True(fuente.Admite(PlantillasConstancia.CodigoReporteLicenciaConducir, PlantillasConstancia.CodigoReporteLicenciaConducir));
        }

        [Fact]
        public async Task Una_constancia_anulada_se_encuentra_pero_dice_por_que_no_se_imprime()
        {
            var id = await Constancia();
            using (var db = Contexto())
                Assert.True((await new ConstanciaService(db, _reloj, NullLogger<ConstanciaService>.Instance).AnularAsync(DatosBase.EmpresaA, id, "Datos equivocados", "psi.ana")).Ok);
            using var leer = _bd.Crear();
            Assert.Contains("está anulada: no se imprime", (await new FuenteConstanciaPsicologia(leer).CargarAsync(DatosBase.EmpresaA, id))!.Impedimento);
        }

        [Fact]
        public async Task La_constancia_de_otra_empresa_no_existe()
        {
            var id = await Constancia();
            using (var db = _bd.Crear())   // sin filtro de EF: responde la fuente
            {
                var fuente = new FuenteConstanciaPsicologia(db);
                Assert.Null(await fuente.CargarAsync(DatosBase.EmpresaB, id));
                Assert.Null(await fuente.CargarAsync(DatosBase.EmpresaA2, id));   // otra empresa del mismo tenant tampoco
                Assert.Null(await fuente.CargarAsync(0, id));
                Assert.Null(await fuente.CargarAsync(DatosBase.EmpresaA, 0));
                Assert.Null(await fuente.CargarAsync(DatosBase.EmpresaA, long.MaxValue));
            }
            using (var db = _bd.CrearComo(DatosBase.TenantB))
                Assert.Null(await new FuenteConstanciaPsicologia(db).CargarAsync(DatosBase.EmpresaA, id));
        }

        [Fact]
        public async Task El_registro_de_impresion_del_modulo_se_puede_guardar()
        {
            var id = await Constancia();
            using (var db = Contexto())
            {
                db.Add(new FuenteConstanciaPsicologia(db).NuevoRegistroDelModulo(new ImpresionDeFuente(DatosBase.EmpresaA, id, "emp_constancia_de_ninez", 12,
                    215.9, 279.4, "psi.ana", _reloj.GetUtcNow().UtcDateTime))!);
                await db.SaveChangesAsync();
            }
            using var leer = _bd.Crear();
            var i = await leer.ImpresionesPsicologia.SingleAsync();
            Assert.Equal((id, "emp_constancia_de_ninez", "12", TamanosPapel.Carta, "psi.ana"), (i.IdConstancia, i.Plantilla, i.VersionPlantilla, i.TamanoPapel, i.CreadoPor));
            Assert.Equal((DatosBase.TenantA, DatosBase.EmpresaA), (i.IdTenant, i.IdEmpresa));
        }

        [Theory]
        [InlineData(215.9, 279.4, TamanosPapel.Carta)]
        [InlineData(215.9, 355.6, TamanosPapel.Oficio)]
        [InlineData(215.9, 330.2, TamanosPapel.Oficio)]
        [InlineData(215.9, 139.7, TamanosPapel.MediaCarta)]
        public void El_papel_sale_de_las_medidas_de_la_hoja(double ancho, double alto, string papel)
        {
            using var db = _bd.Crear();
            var i = (Impresion)new FuenteConstanciaPsicologia(db).NuevoRegistroDelModulo(new ImpresionDeFuente(1, 1, "x", 1, ancho, alto, "u", default))!;
            Assert.Equal(papel, i.TamanoPapel);
        }

        // ── El contrato de toda fuente ──────────────────────────────────────

        [Fact]
        public void Los_campos_tienen_nombres_que_pdfme_entiende_y_un_ejemplo_cada_uno()
        {
            using var db = _bd.Crear();
            IFuenteDeReporte fuente = new FuenteConstanciaPsicologia(db);

            Assert.Equal(PlantillaDePrueba.Campos, fuente.Campos.Select(c => c.Nombre));
            Assert.All(fuente.Campos, c =>
            {
                Assert.Matches("^[a-z][a-z0-9_]*$", c.Nombre);
                Assert.False(c.Nombre.StartsWith(PlantillaPdfme.PrefijoGuia, StringComparison.Ordinal));
                Assert.DoesNotContain(c.Nombre, new[] { "date", "true", "false", "null" });   // los pone pdfme o son de JavaScript
                Assert.False(string.IsNullOrWhiteSpace(c.Titulo) || string.IsNullOrWhiteSpace(c.Explicacion));
                Assert.Equal(fuente.Ejemplo.Valores[c.Nombre], c.Ejemplo);
            });
            Assert.Equal(fuente.Campos.Select(c => c.Nombre), fuente.Ejemplo.Valores.Keys);
            Assert.Contains(CatalogoDePermisos.Todos, p => p.Codigo == fuente.PermisoDeImpresion);
            Assert.Matches(new Regex("^[a-z0-9_.]{3,}$"), fuente.Codigo);   // CK_rep_reportes_fuente_datos
        }

        [Fact]
        public void El_registro_de_fuentes_encuentra_por_codigo()
        {
            using var db = _bd.Crear();
            var fuentes = new RegistroDeFuentes(new[] { new FuenteConstanciaPsicologia(db) });
            Assert.Equal("Constancia psicológica", fuentes.Buscar("psi.constancia")!.Nombre);
            Assert.Null(fuentes.Buscar("fac.factura"));
            Assert.Null(fuentes.Buscar(null));
            Assert.Single(fuentes.Todas);
        }
    }
}
