using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Models.Auditoria;
using eGestion360Web.Models.Catalogos;
using eGestion360Web.Models.Facturacion;
using eGestion360Web.Services.Auditoria;
using eGestion360Web.Services.Catalogos;
using eGestion360Web.Services.Tenancy;
using eGestion360Web.Tests.Infra;

namespace eGestion360Web.Tests.Services.Catalogos
{
    /// <summary>Las reglas del catálogo de productos (entrega E3 del plan de catálogos de Facturación) y su separación entre empresas.</summary>
    public class ServicioDeProductosTests : IDisposable
    {
        private const int A = DatosBase.EmpresaA;

        private readonly BaseDeDatosDePrueba _bd = new();

        public void Dispose() => _bd.Dispose();

        /// <summary>Un impuesto de la empresa, como lo deja su pantalla.</summary>
        private async Task<int> ImpuestoAsync(int idEmpresa = A, string codigo = "ISV15", string tratamiento = "isv15", bool activo = true)
        {
            await using var db = _bd.Crear();
            var r = await new ServicioDeImpuestos(db).GuardarAsync(idEmpresa, new DatosDeImpuesto(0, codigo, codigo, tratamiento, activo), "ana");
            Assert.True(r.Ok, string.Join(" ", r.Errores));
            return r.Id;
        }

        private static DatosDeProducto Datos(int? idImpuesto, string codigo = "P1", string descripcion = "Producto uno", string? tipo = "producto",
            decimal? precio = 100m, int id = 0, bool activo = true) => new(id, codigo, descripcion, tipo, precio, idImpuesto, activo);

        private async Task<ResultadoDeCatalogo> GuardarAsync(DatosDeProducto datos, int idEmpresa = A)
        {
            await using var db = _bd.Crear();
            return await new ServicioDeProductos(db).GuardarAsync(idEmpresa, datos, "ana");
        }

        private async Task<(int Id, int Impuesto)> CrearAsync(string codigo = "P1")
        {
            var impuesto = await ImpuestoAsync();
            var r = await GuardarAsync(Datos(impuesto, codigo));
            Assert.True(r.Ok, string.Join(" ", r.Errores));
            return (r.Id, impuesto);
        }

        private async Task<ProductoServicio> LeerAsync(int id)
        {
            await using var db = _bd.Crear();
            return await db.ProductosServicios.AsNoTracking().SingleAsync(p => p.IdProducto == id);
        }

        private async Task CambiarImpuestoAsync(int idImpuesto, Action<Impuesto> cambio)
        {
            await using var db = _bd.Crear();
            cambio(await db.Impuestos.SingleAsync(i => i.IdImpuesto == idImpuesto));
            await db.SaveChangesAsync();
        }

        /// <summary>Pone el producto en una línea de factura, con lo mínimo que exige la base.</summary>
        private async Task FacturarConAsync(int idProducto)
        {
            await using var db = _bd.Crear();
            var ahora = DateTime.UtcNow;
            var cliente = new Cliente { IdEmpresa = A, Codigo = "C1", RazonSocial = "Cliente de prueba", CreadoPor = "pruebas", FechaCreacion = ahora };
            db.Clientes.Add(cliente);
            await db.SaveChangesAsync();
            var factura = new Factura { IdEmpresa = A, IdCliente = cliente.IdCliente, Estado = "emitida", FechaEmision = ahora, CreadoPor = "pruebas", FechaCreacion = ahora };
            factura.Detalle.Add(new FacturaDetalle { NumeroLinea = 1, Descripcion = "Algo", Cantidad = 1, PrecioUnitario = 100, IdProducto = idProducto });
            db.Facturas.Add(factura);
            await db.SaveChangesAsync();
        }

        [Fact]
        public async Task Un_producto_se_guarda_con_su_codigo_en_mayusculas_y_su_impuesto()
        {
            var impuesto = await ImpuestoAsync();

            var r = await GuardarAsync(Datos(impuesto, " serv-1 ", "  Consultoría  ", "servicio", 1250.5m));

            Assert.True(r.Ok, string.Join(" ", r.Errores));
            var guardado = await LeerAsync(r.Id);
            Assert.Equal(("SERV-1", "Consultoría", "servicio", 1250.5m, impuesto, true, "ana"),
                (guardado.Codigo, guardado.Descripcion, guardado.Tipo, guardado.PrecioDefault, guardado.IdImpuestoDefault!.Value, guardado.Activo, guardado.CreadoPor));
            Assert.Equal(DatosBase.TenantA, guardado.IdTenant);

            await using var db = _bd.Crear();
            var enLista = Assert.Single(await new ServicioDeProductos(db).ListarAsync(A, "consult"));
            Assert.Equal(("ISV15", true, false), (enLista.Impuesto, enLista.ImpuestoDisponible, enLista.EnFacturas));
            Assert.Empty(await new ServicioDeProductos(db).ListarAsync(A, "nada-parecido"));
        }

        [Theory]
        [InlineData("", "Uno", "producto", "10", "Escriba el código.")]
        [InlineData("UN-CODIGO-DE-MAS-DE-TREINTA-LETRAS", "Uno", "producto", "10", "El código admite 30 caracteres como máximo.")]
        [InlineData("P1", "  ", "producto", "10", "Escriba la descripción.")]
        [InlineData("P1", "Uno", null, "10", "Elija si es producto o servicio.")]
        [InlineData("P1", "Uno", "combo", "10", "Elija si es producto o servicio.")]
        [InlineData("P1", "Uno", "producto", null, "Escriba el precio.")]
        [InlineData("P1", "Uno", "producto", "-1", "El precio no puede ser negativo.")]
        [InlineData("P1", "Uno", "producto", "1000000000", "El precio es demasiado alto.")]
        [InlineData("P1", "Uno", "producto", "10.005", "El precio admite dos decimales como máximo.")]
        public async Task Los_datos_incompletos_no_se_guardan(string codigo, string descripcion, string? tipo, string? precio, string error)
        {
            var impuesto = await ImpuestoAsync();
            var valor = precio == null ? (decimal?)null : decimal.Parse(precio, System.Globalization.CultureInfo.InvariantCulture);

            var r = await GuardarAsync(Datos(impuesto, codigo, descripcion, tipo, valor));

            Assert.False(r.Ok);
            Assert.Contains(error, r.Errores);
            await using var db = _bd.Crear();
            Assert.Equal(0, await db.ProductosServicios.CountAsync());
        }

        [Fact]
        public async Task El_precio_puede_ser_cero()
        {
            var r = await GuardarAsync(Datos(await ImpuestoAsync(), precio: 0m));

            Assert.True(r.Ok, string.Join(" ", r.Errores));
        }

        [Fact]
        public async Task Un_producto_activo_exige_un_impuesto_que_se_pueda_facturar()
        {
            var inactivo = await ImpuestoAsync(codigo: "VIEJO", activo: false);
            var retencion = await ImpuestoAsync(codigo: "RET", tratamiento: "exento");
            await CambiarImpuestoAsync(retencion, i => i.EsRetencion = true);
            var deOtraEmpresa = await ImpuestoAsync(DatosBase.EmpresaA2, "AJENO");

            Assert.Contains("Elija el impuesto por defecto.", (await GuardarAsync(Datos(null))).Errores);
            foreach (var id in new[] { inactivo, retencion, deOtraEmpresa, 999_999 })
                Assert.Contains("Ese impuesto no se puede usar al facturar: elija otro.", (await GuardarAsync(Datos(id))).Errores);

            await using var db = _bd.Crear();
            Assert.Equal(0, await db.ProductosServicios.CountAsync());
            Assert.Empty(await new ServicioDeProductos(db).ImpuestosDisponiblesAsync(A));
        }

        [Fact]
        public async Task Si_su_impuesto_se_desactiva_el_producto_solo_puede_quedar_activo_con_otro()
        {
            var (id, impuesto) = await CrearAsync();
            await CambiarImpuestoAsync(impuesto, i => i.Activo = false);

            await using (var db = _bd.Crear())
                Assert.False((await new ServicioDeProductos(db).ObtenerAsync(A, id))!.ImpuestoDisponible);

            var sigueActivo = await GuardarAsync(Datos(impuesto, id: id));
            Assert.False(sigueActivo.Ok);
            Assert.Contains("Ese impuesto no se puede usar al facturar: elija otro.", sigueActivo.Errores);

            // Desactivarlo no obliga a cambiarle el impuesto.
            var desactivado = await GuardarAsync(Datos(impuesto, id: id, activo: false));
            Assert.True(desactivado.Ok, string.Join(" ", desactivado.Errores));
            Assert.Equal((impuesto, false), ((await LeerAsync(id)).IdImpuestoDefault!.Value, (await LeerAsync(id)).Activo));

            var corregido = await GuardarAsync(Datos(await ImpuestoAsync(codigo: "EXE", tratamiento: "exento"), id: id));
            Assert.True(corregido.Ok, string.Join(" ", corregido.Errores));
            Assert.True((await LeerAsync(id)).Activo);
        }

        [Fact]
        public async Task El_codigo_no_se_repite_ni_siquiera_el_de_un_eliminado()
        {
            var (id, impuesto) = await CrearAsync("AB");

            Assert.Contains("Ya hay un producto con el código AB.", (await GuardarAsync(Datos(impuesto, "ab", "Otro"))).Errores);

            await using (var db = _bd.Crear())
                Assert.True((await new ServicioDeProductos(db).EliminarAsync(A, id, "ana")).Ok);

            Assert.Contains("El código AB lo usó un producto eliminado: elija otro.", (await GuardarAsync(Datos(impuesto, "AB", "Otro"))).Errores);
        }

        [Fact]
        public async Task Lo_que_nunca_se_facturo_se_elimina_con_borrado_logico()
        {
            var (id, _) = await CrearAsync();

            await using (var db = _bd.Crear())
            {
                var servicio = new ServicioDeProductos(db);
                Assert.True((await servicio.EliminarAsync(A, id, "eva")).Ok);
                Assert.Empty(await servicio.ListarAsync(A));
                Assert.Null(await servicio.ObtenerAsync(A, id));
                Assert.False((await servicio.EliminarAsync(A, id, "eva")).Ok);
            }

            var guardado = await LeerAsync(id);
            Assert.Equal((true, false, "eva"), (guardado.Eliminado, guardado.Activo, guardado.ModificadoPor));
            Assert.NotNull(guardado.FechaEliminado);
        }

        [Fact]
        public async Task Un_producto_ya_facturado_no_se_elimina_ni_cambia_de_codigo_pero_si_de_lo_demas()
        {
            var (id, impuesto) = await CrearAsync();
            await FacturarConAsync(id);

            await using (var db = _bd.Crear())
            {
                var servicio = new ServicioDeProductos(db);
                Assert.Contains("Este producto ya aparece en facturas: no se elimina. Desactívelo.", (await servicio.EliminarAsync(A, id, "ana")).Errores);
                Assert.True((await servicio.ObtenerAsync(A, id))!.EnFacturas);
                Assert.True(Assert.Single(await servicio.ListarAsync(A)).EnFacturas);
            }

            Assert.Contains("Este producto ya aparece en facturas: su código no cambia.", (await GuardarAsync(Datos(impuesto, "OTRO", id: id))).Errores);

            var cambio = await GuardarAsync(Datos(impuesto, "p1", "Nombre nuevo", "servicio", 250m, id, activo: false));
            Assert.True(cambio.Ok, string.Join(" ", cambio.Errores));
            var guardado = await LeerAsync(id);
            Assert.Equal(("P1", "Nombre nuevo", "servicio", 250m, false, false),
                (guardado.Codigo, guardado.Descripcion, guardado.Tipo, guardado.PrecioDefault, guardado.Activo, guardado.Eliminado));
        }

        [Theory]
        [InlineData(DatosBase.EmpresaA2)]   // otra empresa del mismo suscriptor
        [InlineData(DatosBase.EmpresaB)]    // empresa de otro suscriptor
        public async Task Una_empresa_no_ve_ni_cambia_los_productos_de_otra(int otraEmpresa)
        {
            var (id, impuestoAjeno) = await CrearAsync();
            _bd.Tenant.IdTenant = DatosBase.TenantDe(otraEmpresa);
            _bd.Tenant.IdEmpresa = otraEmpresa;

            await using (var db = _bd.CrearConContexto(_bd.Tenant))
            {
                var servicio = new ServicioDeProductos(db);
                Assert.Empty(await servicio.ListarAsync(otraEmpresa));
                Assert.Null(await servicio.ObtenerAsync(otraEmpresa, id));
                Assert.Empty(await servicio.ImpuestosDisponiblesAsync(otraEmpresa));
                Assert.Contains("El producto no existe en esta empresa.", (await servicio.GuardarAsync(otraEmpresa, Datos(impuestoAjeno, "AJENO", id: id), "eva")).Errores);
                Assert.False((await servicio.EliminarAsync(otraEmpresa, id, "eva")).Ok);
                // Tampoco puede usar el impuesto de la otra en un producto suyo.
                Assert.Contains("Ese impuesto no se puede usar al facturar: elija otro.", (await servicio.GuardarAsync(otraEmpresa, Datos(impuestoAjeno), "eva")).Errores);
            }

            var intacto = await LeerAsync(id);
            Assert.Equal(("P1", A, false), (intacto.Codigo, intacto.IdEmpresa, intacto.Eliminado));
        }

        [Fact]
        public async Task Sin_empresa_en_la_sesion_no_se_crea_nada()
        {
            var r = await GuardarAsync(Datos(await ImpuestoAsync()), idEmpresa: 0);

            Assert.False(r.Ok);
            await using var db = _bd.Crear();
            Assert.Equal(0, await db.ProductosServicios.CountAsync());
        }

        [Fact]
        public async Task Crear_cambiar_y_eliminar_un_producto_queda_en_la_bitacora_sin_persona()
        {
            var impuesto = await ImpuestoAsync();
            var quien = new ContextoAuditoriaFijo { Usuario = "ana.admin", IdEmpresa = A };
            ApplicationDbContext Auditado() => _bd.Crear(new AuditoriaCambiosInterceptor(quien));

            int id;
            await using (var db = Auditado())
                id = (await new ServicioDeProductos(db).GuardarAsync(A, Datos(impuesto), "ana")).Id;
            await using (var db = Auditado())
                Assert.True((await new ServicioDeProductos(db).GuardarAsync(A, Datos(impuesto, precio: 120m, id: id), "ana")).Ok);
            await using (var db = Auditado())
                Assert.True((await new ServicioDeProductos(db).EliminarAsync(A, id, "ana")).Ok);

            await using var lectura = _bd.Crear();
            var filas = await lectura.BitacoraCambios.AsNoTracking().Where(b => b.Entidad == "productos_servicios").OrderBy(b => b.IdBitacora).ToListAsync();

            Assert.All(filas, f =>
            {
                Assert.Equal(id, f.IdRegistro);
                Assert.Equal(A, f.IdEmpresa);
                Assert.Null(f.IdPersona);
                Assert.Equal(DatosBase.TenantA, f.IdTenant);
                Assert.Equal("ana.admin", f.Usuario);
            });
            Assert.Equal(OperacionesBitacora.Insert, filas[0].Operacion);
            Assert.Contains(filas, f => f.Campo == "precio_default");
            Assert.Contains(filas.Skip(1), f => f.Campo == "eliminado" || f.Operacion == OperacionesBitacora.Delete);
        }
    }
}
