using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Models.Auditoria;
using eGestion360Web.Models.Catalogos;
using eGestion360Web.Models.Facturacion;
using eGestion360Web.Services.Auditoria;
using eGestion360Web.Services.Catalogos;
using eGestion360Web.Services.Facturacion;
using eGestion360Web.Services.Tenancy;
using eGestion360Web.Tests.Infra;

namespace eGestion360Web.Tests.Services.Catalogos
{
    /// <summary>Las reglas del catálogo de impuestos (entrega E1 del plan de catálogos de Facturación) y su separación entre empresas.</summary>
    public class ServicioDeImpuestosTests : IDisposable
    {
        private const int A = DatosBase.EmpresaA;

        private readonly BaseDeDatosDePrueba _bd = new();

        public void Dispose() => _bd.Dispose();

        private static DatosDeImpuesto Datos(string codigo = "ISV15", string nombre = "ISV 15", string? tratamiento = "isv15", int id = 0, bool activo = true)
            => new(id, codigo, nombre, tratamiento, activo);

        private async Task<ResultadoDeImpuesto> GuardarAsync(DatosDeImpuesto datos, int idEmpresa = A)
        {
            await using var db = _bd.Crear();
            return await new ServicioDeImpuestos(db).GuardarAsync(idEmpresa, datos, "ana");
        }

        private async Task<int> CrearAsync(string codigo = "ISV15", string tratamiento = "isv15")
        {
            var r = await GuardarAsync(Datos(codigo, codigo, tratamiento));
            Assert.True(r.Ok, string.Join(" ", r.Errores));
            return r.Id;
        }

        private async Task<Impuesto> LeerAsync(int id)
        {
            await using var db = _bd.Crear();
            return await db.Impuestos.AsNoTracking().SingleAsync(i => i.IdImpuesto == id);
        }

        /// <summary>Un impuesto que la pantalla no crea: cargado a mano con una tasa que la factura no admite.</summary>
        private async Task<int> SembrarNoAdmitidoAsync()
        {
            await using var db = _bd.Crear();
            var impuesto = new Impuesto
            {
                IdEmpresa = A, Codigo = "ISV4", Nombre = "Turismo 4", Tipo = "isv", Tasa = 4m,
                VigenteDesde = new DateTime(2026, 1, 1), CreadoPor = "pruebas", FechaCreacion = DateTime.UtcNow
            };
            db.Impuestos.Add(impuesto);
            await db.SaveChangesAsync();
            return impuesto.IdImpuesto;
        }

        /// <summary>Pone el impuesto en una línea de factura, con lo mínimo que exige la base.</summary>
        private async Task FacturarConAsync(int idImpuesto)
        {
            await using var db = _bd.Crear();
            var ahora = DateTime.UtcNow;
            var cliente = new Cliente { IdEmpresa = A, Codigo = "C1", RazonSocial = "Cliente de prueba", CreadoPor = "pruebas", FechaCreacion = ahora };
            db.Clientes.Add(cliente);
            await db.SaveChangesAsync();
            var factura = new Factura { IdEmpresa = A, IdCliente = cliente.IdCliente, Estado = "emitida", FechaEmision = ahora, CreadoPor = "pruebas", FechaCreacion = ahora };
            factura.Detalle.Add(new FacturaDetalle { NumeroLinea = 1, Descripcion = "Algo", Cantidad = 1, PrecioUnitario = 100, IdImpuesto = idImpuesto, ImpuestoTasa = 15 });
            db.Facturas.Add(factura);
            await db.SaveChangesAsync();
        }

        // ── Valores sugeridos ──────────────────────────────────────────────

        [Fact]
        public async Task En_una_empresa_vacia_los_sugeridos_son_cuatro_y_la_factura_los_admite()
        {
            await using (var db = _bd.Crear())
                Assert.Equal(4, await new ServicioDeImpuestos(db).CargarSugeridosAsync(A, "ana"));

            await using var otra = _bd.Crear();
            var guardados = await otra.Impuestos.AsNoTracking().Where(i => i.IdEmpresa == A).ToListAsync();

            Assert.Equal(new[] { "EXENTO/0/False", "ISV0/0/True", "ISV15/15/False", "ISV18/18/False" },
                guardados.Select(i => $"{i.Codigo}/{i.Tasa:0}/{i.EsTasaCero}").Order(StringComparer.Ordinal));
            Assert.All(guardados, i =>
            {
                Assert.True(CalculoDeFactura.TasaAdmitida(i.Tasa));
                Assert.True(i.Activo);
                Assert.False(i.EsRetencion);
                Assert.Equal("isv", i.Tipo);
                Assert.Equal(DatosBase.TenantA, i.IdTenant);
                Assert.Equal("ana", i.CreadoPor);
            });
        }

        [Fact]
        public async Task Los_sugeridos_no_repiten_codigos_ni_tratamientos_que_ya_existen()
        {
            await CrearAsync("IVA", "isv15");          // otro código para el 15 %
            await CrearAsync("EXENTO", "isv18");       // el código del exento, usado para otra cosa

            await using var db = _bd.Crear();
            var servicio = new ServicioDeImpuestos(db);
            Assert.Equal(1, await servicio.CargarSugeridosAsync(A, "ana"));   // solo la alícuota cero
            Assert.Equal(0, await servicio.CargarSugeridosAsync(A, "ana"));

            Assert.Equal(new[] { "EXENTO", "ISV0", "IVA" }, (await servicio.ListarAsync(A)).Select(i => i.Codigo).Order(StringComparer.Ordinal));
        }

        // ── Alta ───────────────────────────────────────────────────────────

        [Theory]
        [InlineData("isv15", 15, false)]
        [InlineData("isv18", 18, false)]
        [InlineData("exento", 0, false)]
        [InlineData("tasa_cero", 0, true)]
        public async Task El_tratamiento_elegido_decide_la_tasa_y_la_alicuota_cero(string tratamiento, int tasa, bool alicuotaCero)
        {
            var id = await CrearAsync("X1", tratamiento);

            var guardado = await LeerAsync(id);
            Assert.Equal(tasa, guardado.Tasa);
            Assert.Equal(alicuotaCero, guardado.EsTasaCero);
            Assert.Equal(DatosBase.TenantA, guardado.IdTenant);
        }

        [Theory]
        [InlineData("", "ISV 15", "isv15", "Escriba el código.")]
        [InlineData("ISV15", "  ", "isv15", "Escriba el nombre.")]
        [InlineData("ISV15", "ISV 15", null, "Elija cómo se trata en la factura.")]
        [InlineData("ISV15", "ISV 15", "isv7", "El tratamiento elegido no existe.")]
        [InlineData("UN-CODIGO-DE-MAS-DE-VEINTE", "ISV 15", "isv15", "El código admite 20 caracteres como máximo.")]
        public async Task Los_datos_incompletos_no_se_guardan(string codigo, string nombre, string? tratamiento, string error)
        {
            var r = await GuardarAsync(Datos(codigo, nombre, tratamiento));

            Assert.False(r.Ok);
            Assert.Contains(error, r.Errores);
            await using var db = _bd.Crear();
            Assert.Equal(0, await db.Impuestos.CountAsync());
        }

        [Fact]
        public async Task El_codigo_se_guarda_en_mayusculas_y_no_se_repite_en_la_empresa()
        {
            var id = await CrearAsync(" isv15 ");
            Assert.Equal("ISV15", (await LeerAsync(id)).Codigo);

            var repetido = await GuardarAsync(Datos("Isv15", "Otro"));

            Assert.False(repetido.Ok);
            Assert.Contains("Ya hay un impuesto con el código ISV15.", repetido.Errores);
        }

        [Fact]
        public async Task El_codigo_de_un_impuesto_eliminado_tampoco_se_puede_volver_a_usar()
        {
            var id = await CrearAsync("VIEJO");
            await using (var db = _bd.Crear())
            {
                (await db.Impuestos.SingleAsync(i => i.IdImpuesto == id)).Eliminado = true;
                await db.SaveChangesAsync();
            }

            var r = await GuardarAsync(Datos("VIEJO", "Nuevo"));

            Assert.False(r.Ok);
            Assert.Contains("El código VIEJO lo usó un impuesto eliminado: elija otro.", r.Errores);
        }

        // ── Edición ────────────────────────────────────────────────────────

        [Fact]
        public async Task Un_impuesto_sin_usar_se_puede_cambiar_de_tasa_y_desactivar()
        {
            var id = await CrearAsync();

            var r = await GuardarAsync(Datos("ISV18", "ISV 18", "isv18", id, activo: false));

            Assert.True(r.Ok, string.Join(" ", r.Errores));
            var guardado = await LeerAsync(id);
            Assert.Equal(("ISV18", "ISV 18", 18m, false, "ana"),
                (guardado.Codigo, guardado.Nombre, guardado.Tasa, guardado.Activo, guardado.ModificadoPor));
        }

        [Fact]
        public async Task Un_impuesto_que_ya_esta_en_facturas_no_cambia_de_tasa_pero_si_de_nombre_y_de_estado()
        {
            var id = await CrearAsync();
            await FacturarConAsync(id);

            var cambio = await GuardarAsync(Datos("ISV15", "ISV 18", "isv18", id));
            Assert.False(cambio.Ok);
            Assert.Contains("Este impuesto ya aparece en facturas: su tasa no cambia. Cree otro y desactive este.", cambio.Errores);
            Assert.Equal(("ISV15", 15m), ((await LeerAsync(id)).Nombre, (await LeerAsync(id)).Tasa));

            // La pantalla bloquea la lista, así que el tratamiento llega vacío.
            var renombrar = await GuardarAsync(Datos("ISV15", "ISV general", null, id, activo: false));
            Assert.True(renombrar.Ok, string.Join(" ", renombrar.Errores));
            var guardado = await LeerAsync(id);
            Assert.Equal(("ISV general", 15m, false), (guardado.Nombre, guardado.Tasa, guardado.Activo));

            await using var db = _bd.Crear();
            Assert.True((await new ServicioDeImpuestos(db).ObtenerAsync(A, id))!.EnFacturas);
        }

        [Fact]
        public async Task Un_impuesto_que_la_factura_no_admite_solo_se_puede_desactivar_o_corregir()
        {
            var id = await SembrarNoAdmitidoAsync();

            var activo = await GuardarAsync(Datos("ISV4", "Turismo", null, id));
            Assert.False(activo.Ok);
            Assert.Contains(activo.Errores, e => e.StartsWith("La factura no admite este impuesto", StringComparison.Ordinal));

            var desactivado = await GuardarAsync(Datos("ISV4", "Turismo", null, id, activo: false));
            Assert.True(desactivado.Ok, string.Join(" ", desactivado.Errores));
            Assert.Equal(4m, (await LeerAsync(id)).Tasa);   // desactivar no le cambia la tasa

            var corregido = await GuardarAsync(Datos("ISV4", "Turismo", "isv15", id));
            Assert.True(corregido.Ok, string.Join(" ", corregido.Errores));
            Assert.Equal(15m, (await LeerAsync(id)).Tasa);
        }

        // ── Separación entre empresas ──────────────────────────────────────

        [Theory]
        [InlineData(DatosBase.EmpresaA2)]   // otra empresa del mismo suscriptor
        [InlineData(DatosBase.EmpresaB)]    // empresa de otro suscriptor
        public async Task Una_empresa_no_ve_ni_cambia_los_impuestos_de_otra(int otraEmpresa)
        {
            var id = await CrearAsync();
            _bd.Tenant.IdTenant = DatosBase.TenantDe(otraEmpresa);
            _bd.Tenant.IdEmpresa = otraEmpresa;

            await using (var db = _bd.CrearConContexto(_bd.Tenant))
            {
                var servicio = new ServicioDeImpuestos(db);
                Assert.Empty(await servicio.ListarAsync(otraEmpresa));
                Assert.Null(await servicio.ObtenerAsync(otraEmpresa, id));

                var r = await servicio.GuardarAsync(otraEmpresa, Datos("AJENO", "Ajeno", "exento", id), "eva");
                Assert.False(r.Ok);
                Assert.Contains("El impuesto no existe en esta empresa.", r.Errores);

                // Cada empresa tiene sus propios códigos: puede usar el mismo.
                Assert.Equal(4, await servicio.CargarSugeridosAsync(otraEmpresa, "eva"));
            }

            var intacto = await LeerAsync(id);
            Assert.Equal(("ISV15", A, 15m), (intacto.Codigo, intacto.IdEmpresa, intacto.Tasa));
        }

        [Fact]
        public async Task Sin_empresa_en_la_sesion_no_se_crea_nada()
        {
            var r = await GuardarAsync(Datos(), idEmpresa: 0);
            Assert.False(r.Ok);

            await using var db = _bd.Crear();
            Assert.Equal(0, await new ServicioDeImpuestos(db).CargarSugeridosAsync(0, "ana"));
            Assert.Equal(0, await db.Impuestos.CountAsync());
        }

        // ── Rastro de cambios ──────────────────────────────────────────────

        [Fact]
        public async Task Crear_y_cambiar_un_impuesto_queda_en_la_bitacora_sin_persona()
        {
            var quien = new ContextoAuditoriaFijo { Usuario = "ana.admin", IdEmpresa = A };
            ApplicationDbContext Auditado() => _bd.Crear(new AuditoriaCambiosInterceptor(quien));

            int id;
            await using (var db = Auditado())
                id = (await new ServicioDeImpuestos(db).GuardarAsync(A, Datos(), "ana")).Id;
            await using (var db = Auditado())
                Assert.True((await new ServicioDeImpuestos(db).GuardarAsync(A, Datos("ISV15", "ISV general", "isv18", id), "ana")).Ok);

            await using var lectura = _bd.Crear();
            var filas = await lectura.BitacoraCambios.AsNoTracking().Where(b => b.Entidad == "impuestos").OrderBy(b => b.IdBitacora).ToListAsync();

            Assert.All(filas, f =>
            {
                Assert.Equal(id, f.IdRegistro);
                Assert.Equal(A, f.IdEmpresa);
                Assert.Null(f.IdPersona);
                Assert.Equal(DatosBase.TenantA, f.IdTenant);
                Assert.Equal("ana.admin", f.Usuario);
            });
            Assert.Equal(OperacionesBitacora.Insert, filas[0].Operacion);
            Assert.Equal(new[] { "nombre", "tasa" }, filas.Skip(1).Select(f => f.Campo!).Order(StringComparer.Ordinal));
        }
    }
}
