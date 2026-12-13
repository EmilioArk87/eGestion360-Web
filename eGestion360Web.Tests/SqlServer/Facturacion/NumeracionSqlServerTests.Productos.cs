using eGestion360Web.Services.Catalogos;
using eGestion360Web.Tests.Infra;
using static eGestion360Web.Tests.SqlServer.Rls.EntornoRlsReal;

namespace eGestion360Web.Tests.SqlServer.Facturacion
{
    /// <summary>
    /// El catálogo de productos contra SQL Server con la política RLS encendida: aislamiento entre suscriptores y entre empresas, y la
    /// factura hecha con un producto creado por su pantalla.
    /// </summary>
    public partial class NumeracionSqlServerTests
    {
        private static async Task<int> ImpuestoSugeridoAsync(Banco banco, int tenant, int empresa, string codigo)
        {
            await using var p = banco.Abrir(tenant, empresa);
            var servicio = new ServicioDeImpuestos(p.Db);
            await servicio.CargarSugeridosAsync(empresa, "pruebas");
            return (await servicio.ListarAsync(empresa)).Single(i => i.Codigo == codigo).Id;
        }

        private static async Task<ResultadoDeCatalogo> GuardarProductoAsync(Banco banco, int tenant, int empresa, DatosDeProducto datos)
        {
            await using var p = banco.Abrir(tenant, empresa);
            return await new ServicioDeProductos(p.Db).GuardarAsync(empresa, datos, "pruebas");
        }

        [FactSqlServer]
        public async Task Los_productos_de_una_empresa_no_los_ve_ni_los_cambia_otra()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var primera = await _bd.CrearEmpresaSinEmisorAsync(TenantA, "N_PRO1");
            var vecina = await _bd.CrearEmpresaSinEmisorAsync(TenantA, "N_PRO2");
            var impuesto = await ImpuestoSugeridoAsync(banco, TenantA, primera, "ISV15");
            var alta = await GuardarProductoAsync(banco, TenantA, primera, new DatosDeProducto(0, "P1", "Producto uno", "producto", 50m, impuesto, true));
            Assert.True(alta.Ok, string.Join("; ", alta.Errores));
            var cambio = new DatosDeProducto(alta.Id, "ROBADO", "Cambiado por otro", "servicio", 1m, impuesto, false);

            // Otra empresa del mismo suscriptor y otro suscriptor: ni lo ven ni lo cambian, aunque pidan la empresa ajena
            foreach (var (tenant, sesion, pedida) in new[] { (TenantA, vecina, vecina), (TenantB, EmpresaB, primera), (TenantB, EmpresaB, EmpresaB) })
            {
                await using var p = banco.Abrir(tenant, sesion);
                var servicio = new ServicioDeProductos(p.Db);

                Assert.DoesNotContain(await servicio.ListarAsync(pedida), x => x.Id == alta.Id);
                Assert.Null(await servicio.ObtenerAsync(pedida, alta.Id));
                Assert.False((await servicio.GuardarAsync(pedida, cambio, "intruso")).Ok);
                Assert.False((await servicio.EliminarAsync(pedida, alta.Id, "intruso")).Ok);
            }

            // La vecina no puede usar el impuesto de la primera; con el suyo sí puede repetir el código
            var conAjeno = await GuardarProductoAsync(banco, TenantA, vecina, new DatosDeProducto(0, "P1", "Producto uno", "producto", 50m, impuesto, true));
            Assert.False(conAjeno.Ok);
            var propio = await ImpuestoSugeridoAsync(banco, TenantA, vecina, "ISV15");
            Assert.True((await GuardarProductoAsync(banco, TenantA, vecina, new DatosDeProducto(0, "P1", "Producto uno", "producto", 50m, propio, true))).Ok);

            Assert.Equal(0, await Contar(TenantB, $"SELECT COUNT(*) FROM dbo.productos_servicios WHERE id_producto = {alta.Id}"));
            Assert.Equal(1, await Contar(TenantA,
                $"SELECT COUNT(*) FROM dbo.productos_servicios WHERE id_producto = {alta.Id} AND codigo = 'P1' AND precio_default = 50 AND activo = 1 AND eliminado = 0 AND modificado_por IS NULL"));
        }

        [FactSqlServer]
        public async Task Un_producto_creado_por_su_pantalla_se_factura_y_despues_no_se_elimina()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var impuesto = await GuardarImpuestoAsync(banco, TenantA, EmpresaA, new DatosDeImpuesto(0, "E3-ISV", "ISV de E3", "isv15", true));
            Assert.True(impuesto.Ok, string.Join("; ", impuesto.Errores));
            var alta = await GuardarProductoAsync(banco, TenantA, EmpresaA, new DatosDeProducto(0, "E3-P1", "Producto facturado", "producto", 80m, impuesto.Id, true));
            Assert.True(alta.Ok, string.Join("; ", alta.Errores));

            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "503");
            var input = FacturaContado(EmpresaA, punto, precio: 80m);
            input.Lineas[0].IdProducto = alta.Id;
            input.Lineas[0].IdImpuesto = impuesto.Id;
            await EmitirAsync(banco, TenantA, EmpresaA, input);

            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var servicio = new ServicioDeProductos(p.Db);
                Assert.True((await servicio.ObtenerAsync(EmpresaA, alta.Id))!.EnFacturas);
                Assert.Contains("no se elimina", Assert.Single((await servicio.EliminarAsync(EmpresaA, alta.Id, "pruebas")).Errores));

                var desactivar = await servicio.GuardarAsync(EmpresaA, new DatosDeProducto(alta.Id, "E3-P1", "Producto retirado", "producto", 95m, impuesto.Id, false), "pruebas");
                Assert.True(desactivar.Ok, string.Join("; ", desactivar.Errores));
            }

            // La línea ya emitida conserva su precio y su tasa
            Assert.Equal(80m, await Monto(TenantA,
                $"SELECT d.precio_unitario FROM dbo.factura_detalle d JOIN dbo.facturas f ON f.id_factura = d.id_factura WHERE f.serie = '{punto.Prefijo}' AND d.id_producto = {alta.Id}"));
            Assert.Equal(1, await Contar(TenantA,
                $"SELECT COUNT(*) FROM dbo.productos_servicios WHERE id_producto = {alta.Id} AND activo = 0 AND eliminado = 0 AND precio_default = 95"));
        }
    }
}
