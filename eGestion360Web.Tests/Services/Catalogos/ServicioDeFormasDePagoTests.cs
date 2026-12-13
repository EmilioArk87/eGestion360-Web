using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Models.Auditoria;
using eGestion360Web.Models.Catalogos;
using eGestion360Web.Services.Auditoria;
using eGestion360Web.Services.Catalogos;
using eGestion360Web.Services.Tenancy;
using eGestion360Web.Tests.Infra;

namespace eGestion360Web.Tests.Services.Catalogos
{
    /// <summary>Las reglas del catálogo de formas de pago (entrega E2 del plan de catálogos de Facturación) y su separación entre empresas.</summary>
    public class ServicioDeFormasDePagoTests : IDisposable
    {
        private const int A = DatosBase.EmpresaA;

        private readonly BaseDeDatosDePrueba _bd = new();

        public void Dispose() => _bd.Dispose();

        private static DatosDeFormaDePago Datos(string codigo = "EFECTIVO", string nombre = "Efectivo", string? tipo = "efectivo", int id = 0, bool activo = true)
            => new(id, codigo, nombre, tipo, activo);

        private async Task<ResultadoDeCatalogo> GuardarAsync(DatosDeFormaDePago datos, int idEmpresa = A)
        {
            await using var db = _bd.Crear();
            return await new ServicioDeFormasDePago(db).GuardarAsync(idEmpresa, datos, "ana");
        }

        private async Task<int> CrearAsync(string codigo = "EFECTIVO", string tipo = "efectivo")
        {
            var r = await GuardarAsync(Datos(codigo, codigo, tipo));
            Assert.True(r.Ok, string.Join(" ", r.Errores));
            return r.Id;
        }

        private async Task<FormaPago> LeerAsync(int id)
        {
            await using var db = _bd.Crear();
            return await db.FormasPago.AsNoTracking().SingleAsync(f => f.IdFormaPago == id);
        }

        [Fact]
        public async Task En_una_empresa_vacia_los_sugeridos_son_cinco_con_sus_marcas_de_caja_y_banco()
        {
            await using (var db = _bd.Crear())
                Assert.Equal(5, await new ServicioDeFormasDePago(db).CargarSugeridosAsync(A, "ana"));

            await using var otra = _bd.Crear();
            var guardadas = await otra.FormasPago.AsNoTracking().Where(f => f.IdEmpresa == A).ToListAsync();

            Assert.Equal(
                new[]
                {
                    "CHEQUE/cheque/True/False", "DEPOSITO/deposito/False/True", "EFECTIVO/efectivo/True/False",
                    "TARJETA/tarjeta/False/True", "TRANSF/transferencia/False/True"
                },
                guardadas.Select(f => $"{f.Codigo}/{f.Tipo}/{f.AfectaCaja}/{f.AfectaBanco}").Order(StringComparer.Ordinal));
            Assert.All(guardadas, f =>
            {
                Assert.True(f.Activo);
                Assert.Equal(DatosBase.TenantA, f.IdTenant);
                Assert.Equal("ana", f.CreadoPor);
            });
        }

        [Fact]
        public async Task Los_sugeridos_no_repiten_codigos_ni_tipos_que_ya_estan_activos()
        {
            await CrearAsync("CAJA", "efectivo");        // otro código para el efectivo
            await CrearAsync("CHEQUE", "otro");          // el código del cheque, usado para otra cosa

            await using var db = _bd.Crear();
            var servicio = new ServicioDeFormasDePago(db);
            Assert.Equal(3, await servicio.CargarSugeridosAsync(A, "ana"));   // transferencia, tarjeta y depósito
            Assert.Equal(0, await servicio.CargarSugeridosAsync(A, "ana"));

            Assert.Equal(new[] { "CAJA", "CHEQUE", "DEPOSITO", "TARJETA", "TRANSF" },
                (await servicio.ListarAsync(A)).Select(f => f.Codigo).Order(StringComparer.Ordinal));
        }

        [Theory]
        [InlineData("", "Efectivo", "efectivo", "Escriba el código.")]
        [InlineData("EF", "  ", "efectivo", "Escriba el nombre.")]
        [InlineData("EF", "Efectivo", null, "Elija el tipo.")]
        [InlineData("EF", "Efectivo", "credito", "Elija el tipo.")]
        [InlineData("UN-CODIGO-DE-MAS-DE-VEINTE", "Efectivo", "efectivo", "El código admite 20 caracteres como máximo.")]
        public async Task Los_datos_incompletos_no_se_guardan(string codigo, string nombre, string? tipo, string error)
        {
            var r = await GuardarAsync(Datos(codigo, nombre, tipo));

            Assert.False(r.Ok);
            Assert.Contains(error, r.Errores);
            await using var db = _bd.Crear();
            Assert.Equal(0, await db.FormasPago.CountAsync());
        }

        [Fact]
        public async Task El_codigo_se_guarda_en_mayusculas_y_no_se_repite_ni_siquiera_el_de_una_eliminada()
        {
            var id = await CrearAsync(" tarjeta ", "tarjeta");
            Assert.Equal("TARJETA", (await LeerAsync(id)).Codigo);

            var repetida = await GuardarAsync(Datos("Tarjeta", "Otra", "tarjeta"));
            Assert.False(repetida.Ok);
            Assert.Contains("Ya hay una forma de pago con el código TARJETA.", repetida.Errores);

            await using (var db = _bd.Crear())
            {
                (await db.FormasPago.SingleAsync(f => f.IdFormaPago == id)).Eliminado = true;
                await db.SaveChangesAsync();
            }

            var deEliminada = await GuardarAsync(Datos("TARJETA", "Nueva", "tarjeta"));
            Assert.False(deEliminada.Ok);
            Assert.Contains("El código TARJETA lo usó una forma de pago eliminada: elija otro.", deEliminada.Errores);
        }

        [Fact]
        public async Task Al_cambiar_el_tipo_cambian_las_marcas_y_se_puede_desactivar()
        {
            var id = await CrearAsync();

            var r = await GuardarAsync(Datos("BANCO", "Transferencia ACH", "transferencia", id, activo: false));

            Assert.True(r.Ok, string.Join(" ", r.Errores));
            var guardada = await LeerAsync(id);
            Assert.Equal(("BANCO", "Transferencia ACH", "transferencia", false, true, false, "ana"),
                (guardada.Codigo, guardada.Nombre, guardada.Tipo, guardada.AfectaCaja, guardada.AfectaBanco, guardada.Activo, guardada.ModificadoPor));
        }

        [Fact]
        public async Task Una_con_un_tipo_que_la_pantalla_no_ofrece_puede_quedarse_asi()
        {
            int id;
            await using (var db = _bd.Crear())
            {
                var forma = new FormaPago
                {
                    IdEmpresa = A, Codigo = "FIADO", Nombre = "Fiado", Tipo = "credito", AfectaCaja = true,
                    CreadoPor = "pruebas", FechaCreacion = DateTime.UtcNow
                };
                db.FormasPago.Add(forma);
                await db.SaveChangesAsync();
                id = forma.IdFormaPago;
            }

            var r = await GuardarAsync(Datos("FIADO", "Fiado viejo", null, id, activo: false));

            Assert.True(r.Ok, string.Join(" ", r.Errores));
            var guardada = await LeerAsync(id);
            Assert.Equal(("Fiado viejo", "credito", true, false), (guardada.Nombre, guardada.Tipo, guardada.AfectaCaja, guardada.Activo));
        }

        [Theory]
        [InlineData(DatosBase.EmpresaA2)]   // otra empresa del mismo suscriptor
        [InlineData(DatosBase.EmpresaB)]    // empresa de otro suscriptor
        public async Task Una_empresa_no_ve_ni_cambia_las_formas_de_pago_de_otra(int otraEmpresa)
        {
            var id = await CrearAsync();
            _bd.Tenant.IdTenant = DatosBase.TenantDe(otraEmpresa);
            _bd.Tenant.IdEmpresa = otraEmpresa;

            await using (var db = _bd.CrearConContexto(_bd.Tenant))
            {
                var servicio = new ServicioDeFormasDePago(db);
                Assert.Empty(await servicio.ListarAsync(otraEmpresa));
                Assert.Null(await servicio.ObtenerAsync(otraEmpresa, id));

                var r = await servicio.GuardarAsync(otraEmpresa, Datos("AJENA", "Ajena", "otro", id), "eva");
                Assert.False(r.Ok);
                Assert.Contains("La forma de pago no existe en esta empresa.", r.Errores);

                // Cada empresa tiene sus propios códigos: puede usar el mismo.
                Assert.Equal(5, await servicio.CargarSugeridosAsync(otraEmpresa, "eva"));
            }

            var intacta = await LeerAsync(id);
            Assert.Equal(("EFECTIVO", A, "efectivo"), (intacta.Codigo, intacta.IdEmpresa, intacta.Tipo));
        }

        [Fact]
        public async Task Sin_empresa_en_la_sesion_no_se_crea_nada()
        {
            var r = await GuardarAsync(Datos(), idEmpresa: 0);
            Assert.False(r.Ok);

            await using var db = _bd.Crear();
            Assert.Equal(0, await new ServicioDeFormasDePago(db).CargarSugeridosAsync(0, "ana"));
            Assert.Equal(0, await db.FormasPago.CountAsync());
        }

        [Fact]
        public async Task Crear_y_cambiar_una_forma_de_pago_queda_en_la_bitacora_sin_persona()
        {
            var quien = new ContextoAuditoriaFijo { Usuario = "ana.admin", IdEmpresa = A };
            ApplicationDbContext Auditado() => _bd.Crear(new AuditoriaCambiosInterceptor(quien));

            int id;
            await using (var db = Auditado())
                id = (await new ServicioDeFormasDePago(db).GuardarAsync(A, Datos(), "ana")).Id;
            await using (var db = Auditado())
                Assert.True((await new ServicioDeFormasDePago(db).GuardarAsync(A, Datos("EFECTIVO", "Efectivo en caja", "efectivo", id), "ana")).Ok);

            await using var lectura = _bd.Crear();
            var filas = await lectura.BitacoraCambios.AsNoTracking().Where(b => b.Entidad == "formas_pago").OrderBy(b => b.IdBitacora).ToListAsync();

            Assert.All(filas, f =>
            {
                Assert.Equal(id, f.IdRegistro);
                Assert.Equal(A, f.IdEmpresa);
                Assert.Null(f.IdPersona);
                Assert.Equal(DatosBase.TenantA, f.IdTenant);
                Assert.Equal("ana.admin", f.Usuario);
            });
            Assert.Equal(OperacionesBitacora.Insert, filas[0].Operacion);
            Assert.Equal(new[] { "nombre" }, filas.Skip(1).Select(f => f.Campo!));
        }
    }
}
