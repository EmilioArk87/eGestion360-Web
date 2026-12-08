using eGestion360Web.Services.Catalogos;
using eGestion360Web.Tests.Infra;
using static eGestion360Web.Tests.SqlServer.Rls.EntornoRlsReal;

namespace eGestion360Web.Tests.SqlServer.Facturacion
{
    /// <summary>
    /// El catálogo de impuestos contra SQL Server con la política RLS encendida: aislamiento entre suscriptores y entre empresas del
    /// mismo suscriptor, el índice único de verdad y el candado de la tasa de un impuesto que ya salió en una factura.
    /// </summary>
    public partial class NumeracionSqlServerTests
    {
        private async Task<IReadOnlyList<ImpuestoDelCatalogo>> ImpuestosDe(Banco banco, int tenant, int empresaDeLaSesion, int empresaPedida)
        {
            await using var p = banco.Abrir(tenant, empresaDeLaSesion);
            return await new ServicioDeImpuestos(p.Db).ListarAsync(empresaPedida);
        }

        private async Task<ResultadoDeImpuesto> GuardarImpuestoAsync(Banco banco, int tenant, int empresa, DatosDeImpuesto datos)
        {
            await using var p = banco.Abrir(tenant, empresa);
            return await new ServicioDeImpuestos(p.Db).GuardarAsync(empresa, datos, "pruebas");
        }

        private async Task<int> CargarSugeridosAsync(Banco banco, int tenant, int empresa)
        {
            await using var p = banco.Abrir(tenant, empresa);
            return await new ServicioDeImpuestos(p.Db).CargarSugeridosAsync(empresa, "pruebas");
        }

        [FactSqlServer]
        public async Task El_catalogo_de_impuestos_de_una_empresa_no_lo_ve_ni_lo_cambia_otra()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var primera = await _bd.CrearEmpresaSinEmisorAsync(TenantA, "N_IMP1");
            var vecina = await _bd.CrearEmpresaSinEmisorAsync(TenantA, "N_IMP2");

            Assert.Equal(4, await CargarSugeridosAsync(banco, TenantA, primera));
            var propios = await ImpuestosDe(banco, TenantA, primera, primera);
            Assert.Equal(4, propios.Count);
            Assert.Equal(4, await Contar(TenantA, $"SELECT COUNT(*) FROM dbo.impuestos WHERE id_empresa = {primera} AND id_tenant = {TenantA}"));
            var ajeno = propios.Single(i => i.Codigo == "ISV15");
            var cambio = new DatosDeImpuesto(ajeno.Id, "ROBADO", "Cambiado por otro", "exento", false);

            // Otra empresa del mismo suscriptor: no los ve ni los cambia, y puede usar los mismos códigos
            Assert.Empty(await ImpuestosDe(banco, TenantA, vecina, vecina));
            Assert.False((await GuardarImpuestoAsync(banco, TenantA, vecina, cambio)).Ok);
            await using (var p = banco.Abrir(TenantA, vecina))
                Assert.Null(await new ServicioDeImpuestos(p.Db).ObtenerAsync(vecina, ajeno.Id));
            Assert.Equal(4, await CargarSugeridosAsync(banco, TenantA, vecina));

            // Otro suscriptor: la base no le muestra las filas aunque pida la empresa ajena por su número
            Assert.Empty(await ImpuestosDe(banco, TenantB, EmpresaB, primera));
            await using (var p = banco.Abrir(TenantB, EmpresaB))
            {
                var servicio = new ServicioDeImpuestos(p.Db);
                Assert.Null(await servicio.ObtenerAsync(primera, ajeno.Id));
                Assert.False((await servicio.GuardarAsync(primera, cambio, "intruso")).Ok);
                Assert.False((await servicio.GuardarAsync(EmpresaB, cambio, "intruso")).Ok);
            }
            Assert.Equal(0, await Contar(TenantB, $"SELECT COUNT(*) FROM dbo.impuestos WHERE id_impuesto = {ajeno.Id}"));

            Assert.Equal(1, await Contar(TenantA,
                $"SELECT COUNT(*) FROM dbo.impuestos WHERE id_impuesto = {ajeno.Id} AND codigo = 'ISV15' AND tasa = 15 AND activo = 1 AND modificado_por IS NULL"));
        }

        [FactSqlServer]
        public async Task Cargar_los_valores_sugeridos_varias_veces_a_la_vez_no_los_duplica()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var empresa = await _bd.CrearEmpresaSinEmisorAsync(TenantA, "N_IMP3");

            var agregados = await Task.WhenAll(Enumerable.Range(0, 4)
                .Select(_ => Task.Run(() => CargarSugeridosAsync(banco, TenantA, empresa))));

            Assert.Equal(4, agregados.Sum());
            Assert.Equal(4, await Contar(TenantA, $"SELECT COUNT(*) FROM dbo.impuestos WHERE id_empresa = {empresa}"));
        }

        [FactSqlServer]
        public async Task Un_impuesto_que_ya_salio_en_una_factura_no_cambia_de_tasa()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var alta = await GuardarImpuestoAsync(banco, TenantA, EmpresaA, new DatosDeImpuesto(0, "E1-USO", "Impuesto usado", "isv15", true));
            Assert.True(alta.Ok, string.Join("; ", alta.Errores));

            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "501");
            var input = FacturaContado(EmpresaA, punto);
            input.Lineas[0].IdImpuesto = alta.Id;
            await EmitirAsync(banco, TenantA, EmpresaA, input);

            await using (var p = banco.Abrir(TenantA, EmpresaA))
                Assert.True((await new ServicioDeImpuestos(p.Db).ObtenerAsync(EmpresaA, alta.Id))!.EnFacturas);

            var otraTasa = await GuardarImpuestoAsync(banco, TenantA, EmpresaA, new DatosDeImpuesto(alta.Id, "E1-USO", "Impuesto usado", "isv18", true));
            Assert.False(otraTasa.Ok);
            Assert.Contains("su tasa no cambia", Assert.Single(otraTasa.Errores));

            // El nombre y el estado sí cambian, y la factura conserva la tasa con la que salió
            var renombrado = await GuardarImpuestoAsync(banco, TenantA, EmpresaA, new DatosDeImpuesto(alta.Id, "E1-USO", "Nombre nuevo", null, false));
            Assert.True(renombrado.Ok, string.Join("; ", renombrado.Errores));
            Assert.Equal(1, await Contar(TenantA,
                $"SELECT COUNT(*) FROM dbo.impuestos WHERE id_impuesto = {alta.Id} AND nombre = 'Nombre nuevo' AND activo = 0 AND tasa = 15"));
            Assert.Equal(15m, await Monto(TenantA,
                $"SELECT d.impuesto_tasa FROM dbo.factura_detalle d JOIN dbo.facturas f ON f.id_factura = d.id_factura WHERE f.serie = '{punto.Prefijo}'"));
        }
    }
}
