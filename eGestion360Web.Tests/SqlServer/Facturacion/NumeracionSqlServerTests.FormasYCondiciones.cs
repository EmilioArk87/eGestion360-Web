using eGestion360Web.Models.Facturacion;
using eGestion360Web.Services.Catalogos;
using eGestion360Web.Tests.Infra;
using static eGestion360Web.Tests.SqlServer.Rls.EntornoRlsReal;

namespace eGestion360Web.Tests.SqlServer.Facturacion
{
    /// <summary>
    /// Los catálogos de formas y condiciones de pago contra SQL Server con la política RLS encendida: aislamiento entre suscriptores
    /// y entre empresas, el índice único de verdad, y la factura y el cobro hechos con lo que crean las pantallas.
    /// </summary>
    public partial class NumeracionSqlServerTests
    {
        private async Task<(int Formas, int Condiciones)> CargarPagosSugeridosAsync(Banco banco, int tenant, int empresa)
        {
            await using var p = banco.Abrir(tenant, empresa);
            var formas = await new ServicioDeFormasDePago(p.Db).CargarSugeridosAsync(empresa, "pruebas");
            var condiciones = await new ServicioDeCondicionesDePago(p.Db).CargarSugeridosAsync(empresa, "pruebas");
            return (formas, condiciones);
        }

        [FactSqlServer]
        public async Task Las_formas_y_condiciones_de_una_empresa_no_las_ve_ni_las_cambia_otra()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var primera = await _bd.CrearEmpresaSinEmisorAsync(TenantA, "N_PAG1");   // nace con la forma EFE y la condición C30
            var vecina = await _bd.CrearEmpresaSinEmisorAsync(TenantA, "N_PAG2");

            // Ya hay efectivo y crédito a 30 días: se agrega solo lo que falta
            Assert.Equal((4, 2), await CargarPagosSugeridosAsync(banco, TenantA, primera));
            Assert.Equal(5, await Contar(TenantA, $"SELECT COUNT(*) FROM dbo.formas_pago WHERE id_empresa = {primera} AND id_tenant = {TenantA}"));
            Assert.Equal(3, await Contar(TenantA, $"SELECT COUNT(*) FROM dbo.condiciones_pago WHERE id_empresa = {primera} AND id_tenant = {TenantA}"));

            FormaDePagoDelCatalogo forma;
            CondicionDePagoDelCatalogo condicion;
            await using (var p = banco.Abrir(TenantA, primera))
            {
                forma = (await new ServicioDeFormasDePago(p.Db).ListarAsync(primera)).Single(f => f.Codigo == "TARJETA");
                condicion = (await new ServicioDeCondicionesDePago(p.Db).ListarAsync(primera)).Single(c => c.Codigo == "CRED15");
            }
            var otraForma = new DatosDeFormaDePago(forma.Id, "ROBADA", "Cambiada por otro", "otro", false);
            var otraCondicion = new DatosDeCondicionDePago(condicion.Id, "ROBADA", "Cambiada por otro", "contado", 0, false);

            // Otra empresa del mismo suscriptor y otro suscriptor: ni las ven ni las cambian, aunque pidan la empresa ajena
            foreach (var (tenant, sesion, pedida) in new[] { (TenantA, vecina, vecina), (TenantB, EmpresaB, primera), (TenantB, EmpresaB, EmpresaB) })
            {
                await using var p = banco.Abrir(tenant, sesion);
                var formas = new ServicioDeFormasDePago(p.Db);
                var condiciones = new ServicioDeCondicionesDePago(p.Db);

                Assert.DoesNotContain(await formas.ListarAsync(pedida), f => f.Id == forma.Id);
                Assert.DoesNotContain(await condiciones.ListarAsync(pedida), c => c.Id == condicion.Id);
                Assert.Null(await formas.ObtenerAsync(pedida, forma.Id));
                Assert.Null(await condiciones.ObtenerAsync(pedida, condicion.Id));
                Assert.False((await formas.GuardarAsync(pedida, otraForma, "intruso")).Ok);
                Assert.False((await condiciones.GuardarAsync(pedida, otraCondicion, "intruso")).Ok);
            }
            Assert.Equal(0, await Contar(TenantB, $"SELECT COUNT(*) FROM dbo.formas_pago WHERE id_forma_pago = {forma.Id}"));
            Assert.Equal(0, await Contar(TenantB, $"SELECT COUNT(*) FROM dbo.condiciones_pago WHERE id_condicion_pago = {condicion.Id}"));

            Assert.Equal(1, await Contar(TenantA,
                $"SELECT COUNT(*) FROM dbo.formas_pago WHERE id_forma_pago = {forma.Id} AND codigo = 'TARJETA' AND tipo = 'tarjeta' AND activo = 1 AND modificado_por IS NULL"));
            Assert.Equal(1, await Contar(TenantA,
                $"SELECT COUNT(*) FROM dbo.condiciones_pago WHERE id_condicion_pago = {condicion.Id} AND codigo = 'CRED15' AND dias_credito = 15 AND activo = 1 AND modificado_por IS NULL"));
        }

        [FactSqlServer]
        public async Task Cargar_las_formas_y_condiciones_sugeridas_varias_veces_a_la_vez_no_las_duplica()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var empresa = await _bd.CrearEmpresaSinEmisorAsync(TenantA, "N_PAG3");

            var agregados = await Task.WhenAll(Enumerable.Range(0, 4)
                .Select(_ => Task.Run(() => CargarPagosSugeridosAsync(banco, TenantA, empresa))));

            Assert.Equal((4, 2), (agregados.Sum(a => a.Formas), agregados.Sum(a => a.Condiciones)));
            Assert.Equal(5, await Contar(TenantA, $"SELECT COUNT(*) FROM dbo.formas_pago WHERE id_empresa = {empresa}"));
            Assert.Equal(3, await Contar(TenantA, $"SELECT COUNT(*) FROM dbo.condiciones_pago WHERE id_empresa = {empresa}"));
        }

        [FactSqlServer]
        public async Task Con_lo_que_crean_las_pantallas_se_factura_al_contado_y_a_credito_y_se_cobra()
        {
            await using var banco = new Banco(Entorno.Cadena);
            int idForma, idCondicion;
            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var forma = await new ServicioDeFormasDePago(p.Db)
                    .GuardarAsync(EmpresaA, new DatosDeFormaDePago(0, "E2-TRANSF", "Transferencia", "transferencia", true), "pruebas");
                Assert.True(forma.Ok, string.Join("; ", forma.Errores));
                var condicion = await new ServicioDeCondicionesDePago(p.Db)
                    .GuardarAsync(EmpresaA, new DatosDeCondicionDePago(0, "E2-CRED15", "Crédito 15 días", "credito_dias", 15, true), "pruebas");
                Assert.True(condicion.Ok, string.Join("; ", condicion.Errores));
                (idForma, idCondicion) = (forma.Id, condicion.Id);
            }
            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "502");

            var contado = FacturaContado(EmpresaA, punto);
            contado.IdFormaPago = idForma;
            await EmitirAsync(banco, TenantA, EmpresaA, contado);

            var credito = FacturaCredito(EmpresaA, punto, precio: 200m);
            credito.IdCondicionPago = idCondicion;
            int idCredito;
            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var r = await p.Facturas.EmitirAsync(credito);
                Assert.True(r.Ok, string.Join("; ", r.Errores));
                idCredito = r.IdFactura!.Value;
            }

            Task<int> Dias() => Contar(TenantA, $"SELECT DATEDIFF(day, fecha_emision, fecha_vencimiento) FROM dbo.facturas WHERE id_factura = {idCredito}");
            Task<decimal> Saldo() => Monto(TenantA, $"SELECT saldo_pendiente FROM dbo.facturas WHERE id_factura = {idCredito}");
            Assert.Equal(15, await Dias());
            Assert.Equal(1, await Contar(TenantA,
                $"SELECT COUNT(*) FROM dbo.facturas WHERE serie = '{punto.Prefijo}' AND tipo_venta = '{FacturaTipoVenta.Contado}' AND id_forma_pago = {idForma} AND saldo_pendiente = 0"));
            var saldoInicial = await Saldo();
            Assert.True(saldoInicial > 100m);

            var pago = Pago(EmpresaA, "RC-E2", 100m, (idCredito, 100m));
            pago.IdFormaPago = idForma;
            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var r = await p.Pagos.RegistrarPagoAsync(pago);
                Assert.True(r.Ok, string.Join("; ", r.Errores));
            }
            Assert.Equal(saldoInicial - 100m, await Saldo());

            // La condición ya salió en una factura: no cambia de días, y el vencimiento que se imprimió no se mueve
            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var servicio = new ServicioDeCondicionesDePago(p.Db);
                Assert.True((await servicio.ObtenerAsync(EmpresaA, idCondicion))!.EnFacturas);

                var otroPlazo = await servicio.GuardarAsync(EmpresaA, new DatosDeCondicionDePago(idCondicion, "E2-CRED15", "Crédito", "credito_dias", 60, true), "pruebas");
                Assert.False(otroPlazo.Ok);
                Assert.Contains("sus días no cambian", Assert.Single(otroPlazo.Errores));

                var renombrada = await servicio.GuardarAsync(EmpresaA, new DatosDeCondicionDePago(idCondicion, "E2-CRED15", "Nombre nuevo", null, null, false), "pruebas");
                Assert.True(renombrada.Ok, string.Join("; ", renombrada.Errores));
            }
            Assert.Equal(15, await Dias());
            Assert.Equal(1, await Contar(TenantA,
                $"SELECT COUNT(*) FROM dbo.condiciones_pago WHERE id_condicion_pago = {idCondicion} AND nombre = 'Nombre nuevo' AND activo = 0 AND dias_credito = 15"));
        }
    }
}
