using eGestion360Web.Models.Catalogos;
using eGestion360Web.Models.Facturacion;
using eGestion360Web.Services.Facturacion;
using eGestion360Web.Tests.Infra;
using static eGestion360Web.Tests.SqlServer.Rls.EntornoRlsReal;

namespace eGestion360Web.Tests.SqlServer.Facturacion
{
    // Los datos del adquirente al emitir (fase C): qué se guarda, qué se rechaza y que un rechazo no consume número.
    public partial class NumeracionSqlServerTests
    {
        private async Task<int> CrearClienteAsync(Banco banco, string codigo, string? rtn = null, string? tipo = null)
        {
            await using var p = banco.Abrir(TenantA, EmpresaA);
            var cliente = new Cliente
            {
                IdEmpresa = EmpresaA, Codigo = codigo, RazonSocial = "Comprador " + codigo, IdentificadorFiscal = rtn, TipoAdquirente = tipo,
                CreadoPor = "pruebas", FechaCreacion = DateTime.UtcNow
            };
            p.Db.Clientes.Add(cliente);
            await p.Db.SaveChangesAsync();
            return cliente.IdCliente;
        }

        private async Task<string> Texto(PuntoDePrueba punto, string columna, int numero = 1)
            => Convert.ToString(await ConContexto(Entorno.Cadena, TenantA, "tenant",
                   $"SELECT COALESCE(CAST({columna} AS NVARCHAR(200)), N'(nulo)') FROM dbo.facturas WHERE serie = '{punto.Prefijo}' AND numero = {numero}"))!;

        [FactSqlServer]
        public async Task El_comprador_queda_copiado_en_la_factura_y_no_cambia_con_la_ficha()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "401");
            var idCliente = await CrearClienteAsync(banco, "ADQ-1", rtn: "08011999123456");

            var input = FacturaContado(EmpresaA, punto);
            input.IdCliente = idCliente;
            await EmitirAsync(banco, TenantA, EmpresaA, input);      // sin tipo: con RTN es crédito fiscal

            await ConContexto(Entorno.Cadena, TenantA, "tenant",
                $"UPDATE dbo.clientes SET razon_social = N'Otro nombre', identificador_fiscal = N'05019999000011' WHERE id_cliente = {idCliente}");

            Assert.Equal("credito_fiscal", await Texto(punto, "tipo_adquirente"));
            Assert.Equal("Comprador ADQ-1", await Texto(punto, "adquirente_nombre"));
            Assert.Equal("RTN", await Texto(punto, "adquirente_tipo_documento"));
            Assert.Equal("08011999123456", await Texto(punto, "adquirente_documento"));

            // Sin RTN y sin tipo: consumidor final, con la leyenda
            await EmitirAsync(banco, TenantA, EmpresaA, FacturaContado(EmpresaA, punto));
            Assert.Equal("consumidor_final", await Texto(punto, "tipo_adquirente", 2));
            Assert.Equal("CONSUMIDOR FINAL", await Texto(punto, "adquirente_nombre", 2));
            Assert.Equal("(nulo)", await Texto(punto, "adquirente_documento", 2));
        }

        [FactSqlServer]
        public async Task Credito_fiscal_sin_rtn_y_consumidor_final_sobre_el_monto_no_emiten_ni_consumen_numero()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "402");

            var sinRtn = FacturaContado(EmpresaA, punto);
            sinRtn.TipoAdquirente = TiposDeAdquirente.CreditoFiscal;
            Assert.Contains("RTN de 14 dígitos", await RechazoAsync(banco, TenantA, EmpresaA, sinRtn));

            // En lempiras: el monto se mide con el ISV incluido y sin restar la retención
            var isv = await CrearImpuestoAsync(banco, "ADQ15", 15m);
            var grande = FacturaContado(EmpresaA, punto, precio: 9000m);       // 9,000 + 15 % = 10,350
            grande.Lineas[0].IdImpuesto = isv;
            grande.Retencion = 1000m;
            Assert.Contains("supera L 10,000.00", await RechazoAsync(banco, TenantA, EmpresaA, grande));

            Assert.Equal(1, await ProximoDelCai(TenantA, punto.IdAutorizacion));
            Assert.Equal(0, await FacturasDe(TenantA, punto));

            grande.Adquirente = new DatosDelAdquirente("Ana Pérez", "DNI", "0801199000011");
            Assert.Equal(1, await EmitirAsync(banco, TenantA, EmpresaA, grande));
            Assert.Equal("Ana Pérez", await Texto(punto, "adquirente_nombre"));
            Assert.Equal("0801199000011", await Texto(punto, "adquirente_documento"));

            // Justo el monto no obliga
            Assert.Equal(2, await EmitirAsync(banco, TenantA, EmpresaA, FacturaContado(EmpresaA, punto, precio: 10000m)));
            Assert.Equal("CONSUMIDOR FINAL", await Texto(punto, "adquirente_nombre", 2));
        }

        [FactSqlServer]
        public async Task En_dolares_el_monto_se_mide_en_lempiras_con_el_tipo_de_cambio_de_la_factura()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "403");

            EmitirFacturaInput EnDolares(decimal precio, decimal cambio)
            {
                var input = FacturaContado(EmpresaA, punto, precio);
                input.Moneda = "usd";
                input.TipoCambio = cambio;
                return input;
            }

            Assert.Contains("tipo de cambio", await RechazoAsync(banco, TenantA, EmpresaA, EnDolares(10m, 1m)));
            Assert.Contains("supera L 10,000.00", await RechazoAsync(banco, TenantA, EmpresaA, EnDolares(400.01m, 25m)));   // L 10,000.25
            Assert.Equal(1, await EmitirAsync(banco, TenantA, EmpresaA, EnDolares(400m, 25m)));                             // L 10,000.00
            Assert.Equal("USD", await Texto(punto, "moneda"));
        }

        [FactSqlServer]
        public async Task El_monto_para_identificar_al_consumidor_final_se_configura_por_empresa()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var empresa = await _bd.CrearEmpresaSinEmisorAsync(TenantA, "N_MONTO");
            await _bd.SembrarExentoAsync(TenantA, empresa);
            await using (var p = banco.Abrir(TenantA, empresa))
            {
                var emisor = new DatosDeEmisor("08011999123456", "Emisor con otro monto", null, "Barrio Abajo", null, null, 500m);
                Assert.True((await p.Fiscal.GuardarEmisorAsync(empresa, emisor, "pruebas")).Ok);
                Assert.False((await p.Fiscal.GuardarEmisorAsync(empresa, emisor with { MontoIdentificacion = 0m }, "pruebas")).Ok);
                // Sin indicarlo se conserva el que estaba
                Assert.True((await p.Fiscal.GuardarEmisorAsync(empresa, emisor with { MontoIdentificacion = null }, "pruebas")).Ok);
            }

            var punto = await CrearPuntoAsync(banco, TenantA, empresa, "404");
            Assert.Contains("supera L 500.00", await RechazoAsync(banco, TenantA, empresa, FacturaContado(empresa, punto, precio: 500.01m)));
            Assert.Equal(1, await EmitirAsync(banco, TenantA, empresa, FacturaContado(empresa, punto, precio: 500m)));
        }

        [FactSqlServer]
        public async Task A_un_exonerado_no_se_le_cobra_isv_y_quedan_sus_numeros_y_las_clases_de_cada_linea()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "405");
            var isv = await CrearImpuestoAsync(banco, "ADQ-EX15", 15m);
            var cero = await CrearImpuestoAsync(banco, "ADQ-CERO", 0m, alicuotaCero: true);
            var idCliente = await CrearClienteAsync(banco, "ADQ-EX", rtn: "08011999123456", tipo: TiposDeAdquirente.Exonerado);

            var input = FacturaCredito(EmpresaA, punto, precio: 1000m);
            input.IdCliente = idCliente;
            input.Lineas[0].IdImpuesto = isv;
            input.Lineas.Add(new EmitirFacturaLinea { Descripcion = "Exenta", Cantidad = 1, PrecioUnitario = 200m, IdImpuesto = _bd.Exento[EmpresaA] });
            input.Lineas.Add(new EmitirFacturaLinea { Descripcion = "Alícuota cero", Cantidad = 1, PrecioUnitario = 300m, IdImpuesto = cero });

            Assert.Contains("Orden de Compra Exenta", await RechazoAsync(banco, TenantA, EmpresaA, input));
            Assert.Equal(1, await ProximoDelCai(TenantA, punto.IdAutorizacion));

            input.Adquirente = new DatosDelAdquirente(OrdenCompraExenta: "OCE-77");
            await EmitirAsync(banco, TenantA, EmpresaA, input);

            Task<decimal> Cabecera(string columna) => Monto(TenantA, $"SELECT {columna} FROM dbo.facturas WHERE serie = '{punto.Prefijo}'");
            Assert.Equal(0m, await Cabecera("isv_15"));
            Assert.Equal(1000m, await Cabecera("exonerado"));
            Assert.Equal(200m, await Cabecera("exento"));
            Assert.Equal(300m, await Cabecera("tasa_cero"));
            Assert.Equal(1500m, await Cabecera("total"));
            Assert.Equal(1500m, await Cabecera("saldo_pendiente"));
            Assert.Equal("OCE-77", await Texto(punto, "orden_compra_exenta"));

            Task<int> Lineas(string clase) => Contar(TenantA,
                $"SELECT COUNT(*) FROM dbo.factura_detalle d JOIN dbo.facturas f ON f.id_factura = d.id_factura WHERE f.serie = '{punto.Prefijo}' AND d.clase_isv = '{clase}' AND d.monto_impuesto = 0 AND d.impuesto_tasa = 0");
            Assert.Equal(1, await Lineas("exonerado"));
            Assert.Equal(1, await Lineas("exento"));
            Assert.Equal(1, await Lineas("tasa_cero"));

            // El mismo exonerado puede comprar pagando el ISV
            input.TipoAdquirente = TiposDeAdquirente.CreditoFiscal;
            await EmitirAsync(banco, TenantA, EmpresaA, input);
            Assert.Equal(150m, await Monto(TenantA, $"SELECT isv_15 FROM dbo.facturas WHERE serie = '{punto.Prefijo}' AND numero = 2"));
            Assert.Equal("(nulo)", await Texto(punto, "orden_compra_exenta", 2));
        }
    }
}
