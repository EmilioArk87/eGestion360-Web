using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using eGestion360Web.Data;
using eGestion360Web.Models.Reportes;
using eGestion360Web.Services.Auditoria;
using eGestion360Web.Services.Reportes;
using eGestion360Web.Services.Tenancy;
using eGestion360Web.Tests.Infra;

namespace eGestion360Web.Tests.Services.Reportes
{
    /// <summary>
    /// Servicio de gestión de reportes (ADR-031, etapa R2c): alta, borrador, publicación, reversión, archivo y estado, con su bitácora y su
    /// auditoría, y el aislamiento entre tenants. Lo que solo comprueba SQL Server (disparadores, CHECK, RLS, huella calculada) está en
    /// <c>GestionDeReportesSqlServerTests</c>.
    /// </summary>
    public class GestionDeReportesTests : IDisposable
    {
        private const string Codigo = "psi_constancia_licencia";

        private static readonly TenantContextFijo Plataforma = new() { EsPlataforma = true };
        private static readonly TenantContextFijo TenantA = new() { IdTenant = DatosBase.TenantA, IdEmpresa = DatosBase.EmpresaA };
        private static readonly TenantContextFijo TenantB = new() { IdTenant = DatosBase.TenantB, IdEmpresa = DatosBase.EmpresaB };

        private readonly BaseDeDatosDePrueba _bd = new();
        private readonly RelojFijo _reloj = new(new DateTimeOffset(2026, 12, 12, 18, 0, 0, TimeSpan.Zero));
        private readonly ContextoAuditoriaFijo _quien = new() { Usuario = "admin.a", IdCuenta = 7, IdCorrelacion = "corr-9" };

        public void Dispose() => _bd.Dispose();

        /// <summary>Una petición nueva de ese tenant (o de la plataforma), con el filtro de EF y el guardado de la aplicación.</summary>
        private async Task<T> Como<T>(ITenantContext tenant, Func<IGestionDeReportes, Task<T>> accion, params IInterceptor[] interceptores)
        {
            using var db = _bd.CrearConContexto(tenant, interceptores);
            return await accion(new GestionDeReportes(db, tenant, new RegistroDeFuentes(new[] { new FuenteConstanciaPsicologia(db) }), _quien,
                NullLogger<GestionDeReportes>.Instance, _reloj));
        }

        private static ResultadoDeReporte Bien(ResultadoDeReporte r)
        {
            Assert.True(r.Ok, string.Join(" | ", r.Errores));
            return r;
        }

        private static void Mal(ResultadoDeReporte r, string mensaje)
        {
            Assert.False(r.Ok);
            Assert.Contains(r.Errores, e => e.Contains(mensaje, StringComparison.OrdinalIgnoreCase));
        }

        private static NuevoReporte Nuevo(string nombre = "Constancia de licencia") => new(ConstanciaPsicologiaDataSource.Fuente, nombre, "Para pruebas");

        private static string Plantilla(string texto) => PlantillaDePrueba.ConTexto(texto);

        /// <summary>Alta, guardado y publicación: un reporte con su versión 1 activa.</summary>
        private async Task<(int Reporte, int Version)> Publicado(ITenantContext tenant, string texto = "{nombre}", string nombre = "Constancia de licencia")
        {
            var alta = Bien(await Como(tenant, s => s.CrearReporteAsync(Nuevo(nombre))));
            return (alta.IdReporte!.Value, await PublicarOtra(tenant, alta.IdReporte.Value, alta.Huella!, texto));
        }

        private async Task<int> PublicarOtra(ITenantContext tenant, int idReporte, string huella, string texto)
        {
            var guardado = Bien(await Como(tenant, s => s.GuardarBorradorAsync(idReporte, Plantilla(texto), huella)));
            return Bien(await Como(tenant, s => s.PublicarAsync(idReporte, guardado.Huella, "Versión de prueba"))).IdVersion!.Value;
        }

        /// <summary>El reporte global de Scriban que sembró el script 047.</summary>
        private async Task<(int Reporte, int Version)> GlobalDeScriban()
        {
            using var db = _bd.Crear();
            var reporte = new Reporte
            {
                Codigo = Codigo, Nombre = "Constancia de licencia", Modulo = "psicologia", FuenteDatos = ConstanciaPsicologiaDataSource.Fuente,
                TipoSalida = TiposSalidaReporte.ImpresionHtml, CreadoPor = "script_047"
            };
            db.Reportes.Add(reporte);
            await db.SaveChangesAsync();
            var version = new ReporteVersion
            {
                IdReporte = reporte.IdReporte, NumeroVersion = 4, Estado = EstadosVersionReporte.Publicada, ContenidoPlantilla = "<p>{{ paciente.nombre }}</p>",
                MotivoCambio = "Semilla", CreadoPor = "script_047", FechaPublicacion = DateTime.UtcNow
            };
            db.ReporteVersiones.Add(version);
            await db.SaveChangesAsync();
            reporte.IdVersionActiva = version.IdVersion;
            await db.SaveChangesAsync();
            return (reporte.IdReporte, version.IdVersion);
        }

        private async Task<List<string>> Bitacora(int idReporte)
        {
            using var db = _bd.Crear();
            return await db.ReporteBitacora.Where(b => b.IdReporte == idReporte).OrderBy(b => b.IdBitacora).Select(b => b.Accion).ToListAsync();
        }

        // ── Alta (RP21) ─────────────────────────────────────────────────────

        [Fact]
        public async Task El_alta_crea_el_reporte_de_la_empresa_con_su_borrador_en_blanco()
        {
            var r = Bien(await Como(TenantA, s => s.CrearReporteAsync(Nuevo("  Constancia de Niñez (2026) "))));

            using var db = _bd.Crear();
            var reporte = await db.Reportes.SingleAsync();
            Assert.Equal((DatosBase.TenantA, "emp_constancia_de_ninez_2026", "Constancia de Niñez (2026)"), (reporte.IdTenant!.Value, reporte.Codigo, reporte.Nombre));
            Assert.Equal(("psicologia", "psi.constancia", "pdf", true, (int?)null), (reporte.Modulo, reporte.FuenteDatos, reporte.TipoSalida, reporte.Activo, reporte.IdVersionActiva));
            Assert.Equal(("admin.a", _reloj.GetUtcNow().UtcDateTime), (reporte.CreadoPor, reporte.FechaCreacion));

            var borrador = await db.ReporteVersiones.SingleAsync();
            Assert.Equal((r.IdVersion!.Value, 1, "borrador", (int?)DatosBase.TenantA), (borrador.IdVersion, borrador.NumeroVersion, borrador.Estado, borrador.IdTenant));
            Assert.Equal((PlantillaPdfme.HojaCartaEnBlanco, MotorDePlantilla.ConfiguracionPdfme), (borrador.ContenidoPlantilla, borrador.ConfiguracionJson));
            Assert.Equal(MotorDePlantilla.Huella(borrador.ContenidoPlantilla, borrador.ConfiguracionJson), r.Huella);

            Assert.Equal(new[] { "CREAR_REPORTE", "CREAR_BORRADOR" }, await Bitacora(reporte.IdReporte));
            var fila = await db.ReporteBitacora.FirstAsync();
            Assert.Equal((DatosBase.TenantA, reporte.Codigo, "admin.a", 7, "corr-9"), (fila.IdTenant!.Value, fila.CodigoReporte, fila.Usuario, fila.IdCuenta!.Value, fila.IdCorrelacion));

            var evento = await db.AuditoriaSeguridad.SingleAsync();
            Assert.Equal((TiposDeEvento.ReporteCreado, "reporte", reporte.IdReporte.ToString(), DatosBase.TenantA), (evento.Tipo, evento.ObjetoTipo, evento.ObjetoId, evento.IdTenant));
            Assert.Contains(reporte.Codigo, evento.Detalle);
            Assert.Empty(await db.AuditoriaPlataforma.ToListAsync());
        }

        [Fact]
        public async Task El_alta_en_la_plataforma_es_global_y_su_codigo_no_invade_los_de_las_empresas()
        {
            _quien.EsOperador = true;
            Bien(await Como(Plataforma, s => s.CrearReporteAsync(Nuevo("Recibo"))));
            Bien(await Como(Plataforma, s => s.CrearReporteAsync(Nuevo("recibo!"))));
            Bien(await Como(Plataforma, s => s.CrearReporteAsync(Nuevo("Emp recibo"))));
            Bien(await Como(TenantA, s => s.CrearReporteAsync(Nuevo("Recibo"))));
            Bien(await Como(TenantB, s => s.CrearReporteAsync(Nuevo("Recibo"))));
            // Un operador en soporte dentro de A, desde una ruta de la plataforma: sigue siendo un reporte global.
            Bien(await Como(new TenantContextFijo { EsPlataforma = true, IdTenant = DatosBase.TenantA }, s => s.CrearReporteAsync(Nuevo("Otro"))));

            using var db = _bd.Crear();
            Assert.Equal(new (int?, string)[]
            {
                (null, "recibo"), (null, "recibo_2"), (null, "rep_emp_recibo"), (DatosBase.TenantA, "emp_recibo"), (DatosBase.TenantB, "emp_recibo"), (null, "otro")
            }, (await db.Reportes.OrderBy(r => r.IdReporte).Select(r => new { r.IdTenant, r.Codigo }).ToListAsync()).Select(r => (r.IdTenant, r.Codigo)));
            Assert.Equal(6, await db.AuditoriaPlataforma.CountAsync());   // el operador queda siempre en la suya
            Assert.Equal(2, await db.AuditoriaSeguridad.CountAsync());    // y en la del tenant, si el reporte es de uno
        }

        [Fact]
        public async Task El_codigo_cabe_en_el_registro_del_modulo_aunque_el_nombre_sea_largo_y_se_repita()
        {
            var largo = new string('a', 150);
            for (var i = 0; i < 3; i++) Bien(await Como(TenantA, s => s.CrearReporteAsync(Nuevo(largo))));

            using var db = _bd.Crear();
            var codigos = await db.Reportes.Select(r => r.Codigo).ToListAsync();
            Assert.Equal(3, codigos.Distinct().Count());
            Assert.All(codigos, c => Assert.InRange(c.Length, 3, 40));   // psi.impresiones.plantilla
            Assert.All(codigos, c => Assert.Matches("^[a-z0-9_]+$", c));
        }

        [Fact]
        public async Task El_alta_rechaza_datos_incompletos_y_no_deja_nada()
        {
            Mal(await Como(TenantA, s => s.CrearReporteAsync(new NuevoReporte("fac.factura", "Factura", null))), "de dónde salen los datos");
            Mal(await Como(TenantA, s => s.CrearReporteAsync(Nuevo(" "))), "al menos 3 letras");
            Mal(await Como(TenantA, s => s.CrearReporteAsync(Nuevo("¿¡!?"))), "al menos 3 letras");
            Mal(await Como(TenantA, s => s.CrearReporteAsync(Nuevo(new string('a', 151)))), "150 caracteres");
            Mal(await Como(TenantA, s => s.CrearReporteAsync(Nuevo() with { Descripcion = new string('a', 501) })), "500 caracteres");

            using var db = _bd.Crear();
            Assert.Empty(await db.Reportes.ToListAsync());
            Assert.Empty(await db.ReporteBitacora.ToListAsync());
        }

        // ── Borrador (RP12) ─────────────────────────────────────────────────

        [Fact]
        public async Task Guardar_deja_la_plantilla_su_huella_nueva_y_lo_que_cambio_en_la_bitacora()
        {
            var alta = Bien(await Como(TenantA, s => s.CrearReporteAsync(Nuevo())));
            var id = alta.IdReporte!.Value;

            var r = Bien(await Como(TenantA, s => s.GuardarBorradorAsync(id, Plantilla("{nombre}"), alta.Huella)));
            Assert.NotEqual(alta.Huella, r.Huella);
            var v = (await Como(TenantA, s => s.ObtenerVersionAsync(id, r.IdVersion!.Value)))!;
            Assert.Equal((Plantilla("{nombre}"), r.Huella, "borrador", MotorDePlantilla.Pdfme), (v.Contenido, v.Huella, v.Estado, v.Motor));

            // Guardar lo mismo no es un cambio.
            Assert.Equal(r.Huella, Bien(await Como(TenantA, s => s.GuardarBorradorAsync(id, Plantilla("{nombre}"), r.Huella))).Huella);

            var detalle = (await Como(TenantA, s => s.ObtenerAsync(id)))!;
            Assert.Equal(new[] { "EDITAR_BORRADOR", "CREAR_BORRADOR", "CREAR_REPORTE" }, detalle.Bitacora.Select(b => b.Accion));
            Assert.Equal("Versión 1: elementos agregados: 1", detalle.Bitacora[0].Observaciones);
        }

        [Fact]
        public async Task Con_una_huella_vieja_no_se_pisa_el_cambio_de_otra_persona()
        {
            var alta = Bien(await Como(TenantA, s => s.CrearReporteAsync(Nuevo())));
            var id = alta.IdReporte!.Value;
            var deOtra = Bien(await Como(TenantA, s => s.GuardarBorradorAsync(id, Plantilla("de otra persona"), alta.Huella)));

            Mal(await Como(TenantA, s => s.GuardarBorradorAsync(id, Plantilla("el mío"), alta.Huella)), "Alguien cambió este reporte");
            Mal(await Como(TenantA, s => s.GuardarBorradorAsync(id, Plantilla("el mío"), null)), "Alguien cambió este reporte");
            Mal(await Como(TenantA, s => s.PublicarAsync(id, alta.Huella, "Listo")), "Alguien cambió este reporte");
            Mal(await Como(TenantA, s => s.DescartarBorradorAsync(id, alta.Huella)), "Alguien cambió este reporte");

            Assert.Contains("de otra persona", (await Como(TenantA, s => s.ObtenerVersionAsync(id, deOtra.IdVersion!.Value)))!.Contenido);
        }

        [Fact]
        public async Task Una_plantilla_invalida_no_se_guarda_y_dice_por_que()
        {
            var alta = Bien(await Como(TenantA, s => s.CrearReporteAsync(Nuevo())));
            Mal(await Como(TenantA, s => s.GuardarBorradorAsync(alta.IdReporte!.Value, Plantilla("{telefono}"), alta.Huella)), "«telefono» no es un campo");
            Mal(await Como(TenantA, s => s.GuardarBorradorAsync(alta.IdReporte!.Value, "<script>alert(1)</script>", alta.Huella)), "JSON válido");
            Mal(await Como(TenantA, s => s.PublicarAsync(alta.IdReporte!.Value, alta.Huella, "Vacía")), "nada que imprimir");
            Assert.Equal(new[] { "CREAR_REPORTE", "CREAR_BORRADOR" }, await Bitacora(alta.IdReporte!.Value));
        }

        [Fact]
        public async Task El_borrador_nuevo_copia_la_activa_y_solo_hay_uno_a_la_vez()
        {
            var (id, v1) = await Publicado(TenantA, "{nombre}");

            var r = Bien(await Como(TenantA, s => s.CrearBorradorAsync(id)));
            using (var db = _bd.Crear())
            {
                var borrador = await db.ReporteVersiones.SingleAsync(v => v.IdVersion == r.IdVersion);
                Assert.Equal((2, "borrador", (int?)v1, Plantilla("{nombre}")), (borrador.NumeroVersion, borrador.Estado, borrador.IdVersionOrigen, borrador.ContenidoPlantilla));
            }

            var otra = await Como(TenantA, s => s.CrearBorradorAsync(id));
            Mal(otra, "Ya hay un borrador abierto (versión 2)");
            Assert.Equal(r.IdVersion, otra.IdVersion);   // para llevar a quien lo pidió al que ya existe

            Bien(await Como(TenantA, s => s.DescartarBorradorAsync(id, r.Huella)));
            Mal(await Como(TenantA, s => s.DescartarBorradorAsync(id, r.Huella)), "no tiene un borrador abierto");
            Mal(await Como(TenantA, s => s.GuardarBorradorAsync(id, Plantilla("x"), r.Huella)), "no tiene un borrador abierto");
            Assert.Equal(new[] { "CREAR_BORRADOR", "DESCARTAR_BORRADOR" }, (await Bitacora(id))[^2..]);
            Assert.Equal(v1, (await Como(TenantA, s => s.ObtenerAsync(id)))!.Resumen.IdVersionActiva);
        }

        // ── Publicar, revertir, archivar, estado (RP5 y RP7) ────────────────

        [Fact]
        public async Task Publicar_deja_la_version_activa_con_su_motivo_su_bitacora_y_su_auditoria()
        {
            var (id, v1) = await Publicado(TenantA);
            var borrador = Bien(await Como(TenantA, s => s.CrearBorradorAsync(id)));
            Mal(await Como(TenantA, s => s.PublicarAsync(id, borrador.Huella, "  ")), "Escribe el motivo");
            Mal(await Como(TenantA, s => s.PublicarAsync(id, borrador.Huella, new string('x', 501))), "500 caracteres");
            var v2 = await PublicarOtra(TenantA, id, borrador.Huella!, "{nombre} {dni}");

            var detalle = (await Como(TenantA, s => s.ObtenerAsync(id)))!;
            Assert.True(detalle.EsPropio);
            Assert.Equal((v2, 2, MotorDePlantilla.Pdfme, false), (detalle.Resumen.IdVersionActiva, detalle.Resumen.VersionActiva, detalle.Resumen.MotorActivo, detalle.Resumen.TieneBorrador));
            Assert.Equal(new[] { (v2, 2, "publicada", true), (v1, 1, "publicada", false) }, detalle.Versiones.Select(v => (v.IdVersion, v.Numero, v.Estado, v.EsActiva)));
            Assert.Equal("Versión de prueba", detalle.Versiones[0].Motivo);
            Assert.Equal("PUBLICAR", detalle.Bitacora[0].Accion);
            Assert.Equal("Versión 2 en lugar de la 1. Motivo: Versión de prueba", detalle.Bitacora[0].Observaciones);

            using var db = _bd.Crear();
            var evento = (await db.AuditoriaSeguridad.Where(a => a.Tipo == TiposDeEvento.ReportePublicado).ToListAsync())[^1];
            using var json = JsonDocument.Parse(evento.Detalle!);
            Assert.Equal((2, 1, "Versión de prueba"), (json.RootElement.GetProperty("version").GetInt32(), json.RootElement.GetProperty("versionAnterior").GetInt32(),
                json.RootElement.GetProperty("motivo").GetString()));
        }

        [Fact]
        public async Task Revertir_solo_mueve_la_activa_a_otra_publicada()
        {
            var (id, v1) = await Publicado(TenantA);
            var borrador = Bien(await Como(TenantA, s => s.CrearBorradorAsync(id)));
            var v2 = await PublicarOtra(TenantA, id, borrador.Huella!, "{dni}");

            Mal(await Como(TenantA, s => s.RevertirAsync(id, v1, v2, null)), "Escribe el motivo");
            Mal(await Como(TenantA, s => s.RevertirAsync(id, v1, v1, "Salió mal")), "Alguien cambió este reporte");
            Mal(await Como(TenantA, s => s.RevertirAsync(id, v2, v2, "Salió mal")), "ya es la que se usa");
            Mal(await Como(TenantA, s => s.RevertirAsync(id, 999, v2, "Salió mal")), "no existe en este reporte");

            Bien(await Como(TenantA, s => s.RevertirAsync(id, v1, v2, "Salió mal; avisó ana@ejemplo.com")));
            var detalle = (await Como(TenantA, s => s.ObtenerAsync(id)))!;
            Assert.Equal((v1, 2), (detalle.Resumen.IdVersionActiva, detalle.Versiones.Count));   // no nace ninguna versión
            Assert.Equal("REVERTIR", detalle.Bitacora[0].Accion);

            using (var db = _bd.Crear())
            {
                var evento = await db.AuditoriaSeguridad.SingleAsync(a => a.Tipo == TiposDeEvento.ReporteRevertido);
                Assert.DoesNotContain("ana@ejemplo.com", evento.Detalle);   // los correos van enmascarados, como en toda la auditoría
            }

            var otro = Bien(await Como(TenantA, s => s.CrearBorradorAsync(id)));
            Mal(await Como(TenantA, s => s.RevertirAsync(id, otro.IdVersion!.Value, v1, "x")), "Solo se puede volver a una versión publicada");
        }

        [Fact]
        public async Task Archivar_retira_una_version_que_no_es_la_activa_y_ya_no_se_puede_volver_a_ella()
        {
            var (id, v1) = await Publicado(TenantA);
            var borrador = Bien(await Como(TenantA, s => s.CrearBorradorAsync(id)));
            Mal(await Como(TenantA, s => s.ArchivarAsync(id, borrador.IdVersion!.Value, null)), "Solo se archiva una versión publicada");
            var v2 = await PublicarOtra(TenantA, id, borrador.Huella!, "{dni}");

            Mal(await Como(TenantA, s => s.ArchivarAsync(id, v2, null)), "se usa para imprimir");
            Bien(await Como(TenantA, s => s.ArchivarAsync(id, v1, "Ya no se usa")));
            Mal(await Como(TenantA, s => s.ArchivarAsync(id, v1, null)), "Solo se archiva una versión publicada");
            Mal(await Como(TenantA, s => s.RevertirAsync(id, v1, v2, "x")), "Solo se puede volver a una versión publicada");

            var detalle = (await Como(TenantA, s => s.ObtenerAsync(id)))!;
            Assert.Equal("archivada", detalle.Versiones.Single(v => v.IdVersion == v1).Estado);
            Assert.Equal(("ARCHIVAR", "Versión 1. Motivo: Ya no se usa"), (detalle.Bitacora[0].Accion, detalle.Bitacora[0].Observaciones));
        }

        [Fact]
        public async Task Activar_y_desactivar_quedan_en_la_bitacora_y_en_la_auditoria()
        {
            var (id, _) = await Publicado(TenantA);
            Mal(await Como(TenantA, s => s.CambiarEstadoAsync(id, true, null)), "ya está activo");
            Bien(await Como(TenantA, s => s.CambiarEstadoAsync(id, false, "Volvemos al de la plataforma")));
            Assert.False((await Como(TenantA, s => s.ListarAsync())).Single().Activo);   // el propio se sigue viendo, para poder activarlo
            Bien(await Como(TenantA, s => s.CambiarEstadoAsync(id, true, null)));

            Assert.Equal(new[] { "DESACTIVAR", "ACTIVAR" }, (await Bitacora(id))[^2..]);
            using var db = _bd.Crear();
            Assert.Equal(2, await db.AuditoriaSeguridad.CountAsync(a => a.Tipo == TiposDeEvento.ReporteEstado));
            Assert.Equal("Motivo: Volvemos al de la plataforma", (await db.ReporteBitacora.SingleAsync(b => b.Accion == "DESACTIVAR")).Observaciones);
        }

        // ── Personalizar un global (RP4) ────────────────────────────────────

        [Fact]
        public async Task Personalizar_un_global_de_Scriban_crea_el_propio_en_blanco_y_el_global_se_sigue_usando_hasta_publicar()
        {
            var (global, v4) = await GlobalDeScriban();
            var antes = Assert.Single(await Como(TenantA, s => s.ListarAsync()));
            Assert.Equal((global, true, 4, MotorDePlantilla.Scriban, (int?)null), (antes.IdReporte, antes.EsGlobal, antes.VersionActiva, antes.MotorActivo, antes.IdPersonalizacion));

            var r = Bien(await Como(TenantA, s => s.CrearBorradorAsync(global)));
            Assert.NotEqual(global, r.IdReporte);
            using (var db = _bd.Crear())
            {
                var propio = await db.Reportes.SingleAsync(x => x.IdReporte == r.IdReporte);
                Assert.Equal((DatosBase.TenantA, Codigo, (int?)null), (propio.IdTenant, propio.Codigo, propio.IdVersionActiva));
                var borrador = await db.ReporteVersiones.SingleAsync(v => v.IdVersion == r.IdVersion);
                Assert.Equal((1, (int?)v4, PlantillaPdfme.HojaCartaEnBlanco), (borrador.NumeroVersion, borrador.IdVersionOrigen, borrador.ContenidoPlantilla));
                Assert.Equal("Versión 1, en una hoja en blanco, porque la versión 4 no se hizo con el diseñador", (await db.ReporteBitacora.SingleAsync()).Observaciones);
            }
            Assert.Equal(new[] { "CLONAR_GLOBAL" }, await Bitacora(r.IdReporte!.Value));

            var lista = await Como(TenantA, s => s.ListarAsync());
            Assert.Equal(r.IdReporte, lista.Single(x => x.EsGlobal).IdPersonalizacion);
            Assert.True(lista.Single(x => !x.EsGlobal).TieneBorrador);

            var otra = await Como(TenantA, s => s.CrearBorradorAsync(global));
            Mal(otra, "ya tiene su propia versión");
            Assert.Equal(r.IdReporte, otra.IdReporte);
            // La empresa B no se entera.
            Assert.Null(Assert.Single(await Como(TenantB, s => s.ListarAsync())).IdPersonalizacion);
            Assert.Equal(global, (await Motor(TenantA))!.IdReporte);

            // Publicada la propia, deja de usarse el global: la empresa imprime la suya, hecha con el diseñador.
            await PublicarOtra(TenantA, r.IdReporte.Value, r.Huella!, "{nombre}");
            var propia = (await Motor(TenantA))!;
            Assert.Equal((r.IdReporte.Value, MotorDePlantilla.Pdfme, true), (propia.IdReporte, propia.Motor, propia.EsPersonalizada));
            Assert.Equal(global, (await Motor(TenantB))!.IdReporte);

            // Desactivarla devuelve a la empresa al global.
            Bien(await Como(TenantA, s => s.CambiarEstadoAsync(r.IdReporte.Value, false, null)));
            Assert.Equal(global, (await Motor(TenantA))!.IdReporte);
        }

        private async Task<VersionDeReporte?> Motor(TenantContextFijo tenant)
        {
            using var db = _bd.CrearConContexto(tenant);
            return await new MotorReportesService(db, tenant, new MemoryCache(new MemoryCacheOptions()), _reloj, NullLogger<MotorReportesService>.Instance).ResolverAsync(Codigo);
        }

        [Fact]
        public async Task Personalizar_un_global_del_disenador_copia_su_plantilla_y_el_descarte_deja_volver_a_empezar()
        {
            var (global, v1) = await Publicado(Plataforma, "{nombre} global", "Recibo");
            var r = Bien(await Como(TenantA, s => s.CrearBorradorAsync(global)));
            Assert.Contains("{nombre} global", (await Como(TenantA, s => s.ObtenerVersionAsync(r.IdReporte!.Value, r.IdVersion!.Value)))!.Contenido);

            // Descartada sin haber publicado nunca, el siguiente borrador vuelve a partir del global.
            Bien(await Como(TenantA, s => s.DescartarBorradorAsync(r.IdReporte!.Value, r.Huella)));
            var otra = Bien(await Como(TenantA, s => s.CrearBorradorAsync(r.IdReporte!.Value)));
            using var db = _bd.Crear();
            var borrador = await db.ReporteVersiones.SingleAsync(v => v.IdVersion == otra.IdVersion);
            Assert.Equal((v1, Plantilla("{nombre} global")), (borrador.IdVersionOrigen, borrador.ContenidoPlantilla));
        }

        [Fact]
        public async Task El_borrador_de_un_global_de_Scriban_en_la_plataforma_empieza_en_blanco_con_el_numero_siguiente()
        {
            var (global, v4) = await GlobalDeScriban();
            var r = Bien(await Como(Plataforma, s => s.CrearBorradorAsync(global)));
            Assert.Equal(global, r.IdReporte);
            Bien(await Como(Plataforma, s => s.GuardarBorradorAsync(global, PlantillaDePrueba.Constancia(), r.Huella)));
            var v = (await Como(Plataforma, s => s.ObtenerVersionAsync(global, r.IdVersion!.Value)))!;
            Assert.Equal(5, v.Numero);
            Bien(await Como(Plataforma, s => s.PublicarAsync(global, v.Huella, "Diseñada en pantalla")));

            using (var db = _bd.Crear()) Assert.Equal(TiposSalidaReporte.Pdf, (await db.Reportes.SingleAsync()).TipoSalida);
            // Volver a la de Scriban también es volver a su salida.
            Bien(await Como(Plataforma, s => s.RevertirAsync(global, v4, v.IdVersion, "Falta la impresión genérica")));
            using (var db = _bd.Crear()) Assert.Equal(TiposSalidaReporte.ImpresionHtml, (await db.Reportes.SingleAsync()).TipoSalida);
            Assert.Equal(v4, (await Motor(TenantA))!.IdVersion);
        }

        // ── Aislamiento entre tenants (obligatorio) ─────────────────────────

        [Fact]
        public async Task Un_tenant_no_ve_ni_cambia_los_reportes_de_otro()
        {
            var (id, v1) = await Publicado(TenantA);
            var borrador = Bien(await Como(TenantA, s => s.CrearBorradorAsync(id)));
            var antes = await Bitacora(id);

            // Desde B, desde la plataforma (los reportes propios no son suyos) y desde una petición sin tenant.
            foreach (var ajeno in new[] { TenantB, Plataforma, new TenantContextFijo { EsPlataforma = true, IdTenant = DatosBase.TenantA }, new TenantContextFijo() })
            {
                Assert.Empty(await Como(ajeno, s => s.ListarAsync()));
                Assert.Null(await Como(ajeno, s => s.ObtenerAsync(id)));
                Assert.Null(await Como(ajeno, s => s.ObtenerVersionAsync(id, v1)));
                foreach (var accion in new Func<IGestionDeReportes, Task<ResultadoDeReporte>>[]
                {
                    s => s.CrearBorradorAsync(id), s => s.GuardarBorradorAsync(id, Plantilla("intruso"), borrador.Huella), s => s.DescartarBorradorAsync(id, borrador.Huella),
                    s => s.PublicarAsync(id, borrador.Huella, "intruso"), s => s.RevertirAsync(id, v1, v1, "intruso"), s => s.ArchivarAsync(id, v1, "intruso"),
                    s => s.CambiarEstadoAsync(id, false, "intruso")
                })
                    Mal(await Como(ajeno, accion), ajeno.EsPlataforma || ajeno.IdTenant != null ? "El reporte no existe" : "Entra a una empresa");
            }

            Assert.Equal(antes, await Bitacora(id));
            Assert.Equal(borrador.Huella, (await Como(TenantA, s => s.ObtenerVersionAsync(id, borrador.IdVersion!.Value)))!.Huella);
        }

        [Fact]
        public async Task Sin_el_filtro_de_EF_el_servicio_tampoco_entrega_lo_de_otro_tenant()
        {
            var (id, v1) = await Publicado(TenantA);
            using var db = _bd.Crear();   // sin filtro global: ve las filas de todos
            var servicio = new GestionDeReportes(db, TenantB, new RegistroDeFuentes(new[] { new FuenteConstanciaPsicologia(db) }), _quien, NullLogger<GestionDeReportes>.Instance, _reloj);

            Assert.Empty(await servicio.ListarAsync());
            Assert.Null(await servicio.ObtenerAsync(id));
            Assert.Null(await servicio.ObtenerVersionAsync(id, v1));
            Mal(await servicio.CambiarEstadoAsync(id, false, null), "El reporte no existe");
        }

        [Fact]
        public async Task Un_tenant_lee_del_global_solo_lo_publicado_y_no_lo_cambia()
        {
            var (id, v1) = await Publicado(Plataforma, "{nombre}", "Recibo");
            var borrador = Bien(await Como(Plataforma, s => s.CrearBorradorAsync(id)));

            var detalle = (await Como(TenantA, s => s.ObtenerAsync(id)))!;
            Assert.False(detalle.EsPropio);
            Assert.False(detalle.Resumen.TieneBorrador);
            var version = Assert.Single(detalle.Versiones);
            Assert.Equal((v1, (string?)null, (string?)null), (version.IdVersion, version.Motivo, version.CreadoPor));
            Assert.Empty(detalle.Bitacora);
            Assert.NotNull(await Como(TenantA, s => s.ObtenerVersionAsync(id, v1)));
            Assert.Null(await Como(TenantA, s => s.ObtenerVersionAsync(id, borrador.IdVersion!.Value)));

            Mal(await Como(TenantA, s => s.GuardarBorradorAsync(id, Plantilla("x"), borrador.Huella)), "es de la plataforma");
            Mal(await Como(TenantA, s => s.PublicarAsync(id, borrador.Huella, "x")), "es de la plataforma");
            Mal(await Como(TenantA, s => s.RevertirAsync(id, v1, v1, "x")), "es de la plataforma");
            Mal(await Como(TenantA, s => s.CambiarEstadoAsync(id, false, "x")), "es de la plataforma");
        }

        [Fact]
        public async Task Un_global_sin_publicar_o_apagado_no_le_aparece_a_las_empresas()
        {
            var sinPublicar = Bien(await Como(Plataforma, s => s.CrearReporteAsync(Nuevo("En preparación"))));
            var (apagado, _) = await Publicado(Plataforma, "{nombre}", "Recibo");
            Bien(await Como(Plataforma, s => s.CambiarEstadoAsync(apagado, false, null)));

            Assert.Equal(2, (await Como(Plataforma, s => s.ListarAsync())).Count);
            Assert.Empty(await Como(TenantA, s => s.ListarAsync()));
            Assert.Null(await Como(TenantA, s => s.ObtenerAsync(sinPublicar.IdReporte!.Value)));
            Assert.Null(await Como(TenantA, s => s.ObtenerAsync(apagado)));
            Mal(await Como(TenantA, s => s.CrearBorradorAsync(sinPublicar.IdReporte!.Value)), "El reporte no existe");
            Mal(await Como(TenantA, s => s.CrearBorradorAsync(apagado)), "El reporte no existe");
        }

        // ── Todo o nada ─────────────────────────────────────────────────────

        /// <summary>Corre algo justo antes de un guardado, como si otra petición se hubiera adelantado o la base lo rechazara.</summary>
        private sealed class AntesDeGuardar : SaveChangesInterceptor
        {
            private readonly Func<DbContext, Task> _accion;

            public AntesDeGuardar(Func<DbContext, Task> accion) => _accion = accion;

            public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
            {
                await _accion(eventData.Context!);
                return result;
            }
        }

        [Fact]
        public async Task Si_la_auditoria_no_se_puede_guardar_tampoco_se_publica()
        {
            var alta = Bien(await Como(TenantA, s => s.CrearReporteAsync(Nuevo())));
            var id = alta.IdReporte!.Value;
            var guardado = Bien(await Como(TenantA, s => s.GuardarBorradorAsync(id, Plantilla("{nombre}"), alta.Huella)));

            var r = await Como(TenantA, s => s.PublicarAsync(id, guardado.Huella, "Lista"), new AntesDeGuardar(db =>
                db.ChangeTracker.Entries<eGestion360Web.Models.Auditoria.AuditoriaSeguridad>().Any() ? throw new DbUpdateException("Falla simulada.") : Task.CompletedTask));

            Mal(r, "No se pudo publicar el reporte y no se guardó nada");
            var detalle = (await Como(TenantA, s => s.ObtenerAsync(id)))!;
            Assert.Null(detalle.Resumen.IdVersionActiva);
            Assert.Equal("borrador", Assert.Single(detalle.Versiones).Estado);
            Assert.DoesNotContain(detalle.Bitacora, b => b.Accion == "PUBLICAR");
        }

        [Theory]
        [InlineData("UPDATE rep_reporte_versiones SET estado = 'publicada'")]   // otra persona lo publicó
        [InlineData("DELETE FROM rep_reporte_versiones")]                       // otra persona lo descartó
        public async Task Si_el_borrador_cambia_entre_la_lectura_y_el_guardado_no_se_pisa(string loDeLaOtraPersona)
        {
            var alta = Bien(await Como(TenantA, s => s.CrearReporteAsync(Nuevo())));
            var r = await Como(TenantA, s => s.GuardarBorradorAsync(alta.IdReporte!.Value, Plantilla("{nombre}"), alta.Huella),
                new AntesDeGuardar(db => db.Database.ExecuteSqlRawAsync(loDeLaOtraPersona)));
            Mal(r, "Alguien cambió este reporte");
        }

        [Fact]
        public async Task Si_la_version_activa_cambia_entre_la_lectura_y_el_guardado_no_se_revierte()
        {
            var (id, v1) = await Publicado(TenantA);
            var borrador = Bien(await Como(TenantA, s => s.CrearBorradorAsync(id)));
            var v2 = await PublicarOtra(TenantA, id, borrador.Huella!, "{dni}");

            var r = await Como(TenantA, s => s.RevertirAsync(id, v1, v2, "Volver"),
                new AntesDeGuardar(db => db.Database.ExecuteSqlRawAsync("UPDATE rep_reportes SET id_version_activa = NULL")));
            Mal(r, "Alguien cambió este reporte");
            Assert.Equal(v2, (await Como(TenantA, s => s.ObtenerAsync(id)))!.Resumen.IdVersionActiva);
        }
    }
}
