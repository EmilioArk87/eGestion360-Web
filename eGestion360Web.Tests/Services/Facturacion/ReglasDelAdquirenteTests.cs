using eGestion360Web.Models.Facturacion;
using eGestion360Web.Services.Facturacion;

namespace eGestion360Web.Tests.Services.Facturacion
{
    /// <summary>Los datos del comprador que pide el Art. 11, y la separación de lo exento, exonerado y de alícuota cero.</summary>
    public class ReglasDelAdquirenteTests
    {
        private const string Rtn = "08011999123456";
        private const decimal Monto = 10000m;

        private static readonly FichaDelAdquirente Empresa = new("Comercial de Ensayo S.A.", Rtn, null);
        private static readonly FichaDelAdquirente SinRtn = new("Cliente sin RTN", null, null);
        private static readonly FichaDelAdquirente Exonerada = new("Fundación de Ensayo", Rtn, TiposDeAdquirente.Exonerado);

        private static (AdquirenteDeFactura? Adquirente, IReadOnlyList<string> Errores) Resolver(
            string tipo, FichaDelAdquirente ficha, DatosDelAdquirente? datos = null, decimal total = 100m)
            => ReglasDelAdquirente.Resolver(tipo, datos ?? new DatosDelAdquirente(), ficha, total, Monto);

        // ── Tipo por defecto y ficha del cliente ──

        [Theory]
        [InlineData(null, Rtn, TiposDeAdquirente.CreditoFiscal)]
        [InlineData(null, "0801-1999-123456", TiposDeAdquirente.CreditoFiscal)]
        [InlineData(null, "ABC-123", TiposDeAdquirente.ConsumidorFinal)]
        [InlineData(null, null, TiposDeAdquirente.ConsumidorFinal)]
        [InlineData(TiposDeAdquirente.ConsumidorFinal, Rtn, TiposDeAdquirente.ConsumidorFinal)]
        [InlineData(TiposDeAdquirente.Exonerado, Rtn, TiposDeAdquirente.Exonerado)]
        public void El_tipo_por_defecto_sale_de_la_ficha_y_si_no_del_rtn(string? tipo, string? identificador, string esperado)
            => Assert.Equal(esperado, ReglasDelAdquirente.TipoPorDefecto(tipo, identificador));

        [Theory]
        [InlineData(Rtn, true)]
        [InlineData("0801-1999-123456", true)]
        [InlineData("0801199912345", false)]    // 13 dígitos
        [InlineData("080119991234567", false)]  // 15
        [InlineData("0801199912345A", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void El_rtn_son_14_digitos(string? rtn, bool valido) => Assert.Equal(valido, ReglasDelAdquirente.RtnValido(rtn));

        [Fact]
        public void Una_ficha_con_credito_fiscal_o_exonerada_exige_rtn_y_las_demas_no()
        {
            foreach (var tipo in new[] { TiposDeAdquirente.CreditoFiscal, TiposDeAdquirente.Exonerado })
            {
                var error = Assert.Single(ReglasDelAdquirente.ValidarFicha(tipo, "123", null, null));
                Assert.Equal("IdentificadorFiscal", error.Campo);
                Assert.Empty(ReglasDelAdquirente.ValidarFicha(tipo, Rtn, null, null));
            }
            Assert.Empty(ReglasDelAdquirente.ValidarFicha(null, "cualquier cosa", null, null));
            Assert.Empty(ReglasDelAdquirente.ValidarFicha("", null, null, null));
            Assert.Empty(ReglasDelAdquirente.ValidarFicha(TiposDeAdquirente.ConsumidorFinal, null, null, null));
            Assert.Equal("TipoAdquirente", Assert.Single(ReglasDelAdquirente.ValidarFicha("otro", Rtn, null, null)).Campo);
            Assert.Equal("ConstanciaExonerado",
                Assert.Single(ReglasDelAdquirente.ValidarFicha(TiposDeAdquirente.Exonerado, Rtn, new string('1', 41), null)).Campo);
        }

        // ── Con crédito fiscal ──

        [Fact]
        public void Con_credito_fiscal_la_factura_lleva_nombre_y_rtn_de_la_ficha()
        {
            var (a, errores) = Resolver(TiposDeAdquirente.CreditoFiscal, Empresa);
            Assert.Empty(errores);
            Assert.Equal("Comercial de Ensayo S.A.", a!.Nombre);
            Assert.Equal("RTN", a.TipoDocumento);
            Assert.Equal(Rtn, a.Documento);
        }

        [Fact]
        public void Con_credito_fiscal_el_rtn_escrito_en_la_factura_manda_y_se_guarda_sin_guiones()
        {
            var (a, _) = Resolver(TiposDeAdquirente.CreditoFiscal, SinRtn, new DatosDelAdquirente(Documento: "0501-1990-000011"));
            Assert.Equal("05011990000011", a!.Documento);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("1234")]
        public void Con_credito_fiscal_no_se_factura_sin_rtn_valido(string? rtn)
        {
            var (a, errores) = Resolver(TiposDeAdquirente.CreditoFiscal, SinRtn, new DatosDelAdquirente(Documento: rtn));
            Assert.Null(a);
            Assert.Contains("RTN de 14 dígitos", Assert.Single(errores));
        }

        [Fact]
        public void El_cliente_generico_consumidor_final_no_sirve_para_credito_fiscal()
        {
            var (a, errores) = Resolver(TiposDeAdquirente.CreditoFiscal, new FichaDelAdquirente("Consumidor Final", Rtn, null));
            Assert.Null(a);
            Assert.Contains("nombre o razón social", Assert.Single(errores));
        }

        // ── Consumidor final ──

        [Theory]
        [InlineData(9999.99)]
        [InlineData(10000)]      // "excediera": el monto justo todavía no obliga
        public void Hasta_el_monto_sin_datos_dice_consumidor_final(double total)
        {
            var (a, errores) = Resolver(TiposDeAdquirente.ConsumidorFinal, SinRtn, total: (decimal)total);
            Assert.Empty(errores);
            Assert.Equal("CONSUMIDOR FINAL", a!.Nombre);
            Assert.Null(a.TipoDocumento);
            Assert.Null(a.Documento);
        }

        [Fact]
        public void Un_centavo_por_encima_del_monto_exige_nombre_y_documento()
        {
            foreach (var datos in new[]
                     {
                         new DatosDelAdquirente(),
                         new DatosDelAdquirente(Nombre: "Ana Pérez"),
                         new DatosDelAdquirente(Documento: "0801199000011", TipoDocumento: "DNI"),
                         new DatosDelAdquirente(Nombre: "consumidor final", TipoDocumento: "DNI", Documento: "0801199000011")
                     })
            {
                var (a, errores) = Resolver(TiposDeAdquirente.ConsumidorFinal, SinRtn, datos, 10000.01m);
                Assert.Null(a);
                Assert.Contains("supera L 10,000.00", Assert.Single(errores));
            }

            var (completo, sinErrores) = Resolver(TiposDeAdquirente.ConsumidorFinal, SinRtn,
                new DatosDelAdquirente("Ana Pérez", "DNI", "0801-1990-00011"), 10000.01m);
            Assert.Empty(sinErrores);
            Assert.Equal(("Ana Pérez", "DNI", "0801199000011"), (completo!.Nombre, completo.TipoDocumento, completo.Documento));
        }

        [Theory]
        [InlineData("Ana Pérez", null, null, "número de documento")]
        [InlineData(null, "DNI", "0801199000011", "nombre y apellido")]
        [InlineData("Ana Pérez", "DNI", "123", "13 dígitos")]
        [InlineData("Ana Pérez", "RTN", "0801199000011", "14 dígitos")]
        [InlineData("Ana Pérez", "PASAPORTE", "AB", "5 a 20")]
        [InlineData("Ana Pérez", "", "0801199000011", "tipo de documento")]
        public void Por_debajo_del_monto_lo_que_se_escriba_debe_estar_completo_y_bien(string? nombre, string? tipo, string? numero, string motivo)
        {
            var (a, errores) = Resolver(TiposDeAdquirente.ConsumidorFinal, SinRtn, new DatosDelAdquirente(nombre, tipo, numero));
            Assert.Null(a);
            Assert.Contains(motivo, Assert.Single(errores));
        }

        // ── Exonerado ──

        [Fact]
        public void A_un_exonerado_se_le_pide_al_menos_uno_de_los_tres_numeros()
        {
            var (sin, errores) = Resolver(TiposDeAdquirente.Exonerado, Exonerada);
            Assert.Null(sin);
            Assert.Contains("Orden de Compra Exenta", Assert.Single(errores));

            foreach (var datos in new[]
                     {
                         new DatosDelAdquirente(OrdenCompraExenta: "OCE-1"),
                         new DatosDelAdquirente(ConstanciaExonerado: "CRE-2"),
                         new DatosDelAdquirente(RegistroAgroindustrial: "SAG-3")
                     })
            {
                var (a, sinErrores) = Resolver(TiposDeAdquirente.Exonerado, Exonerada, datos);
                Assert.Empty(sinErrores);
                Assert.Equal(Rtn, a!.Documento);
                Assert.Equal((datos.OrdenCompraExenta, datos.ConstanciaExonerado, datos.RegistroAgroindustrial),
                    (a.OrdenCompraExenta, a.ConstanciaExonerado, a.RegistroAgroindustrial));
            }
        }

        [Fact]
        public void Solo_se_exonera_al_cliente_que_su_ficha_marca_como_exonerado()
        {
            var (a, errores) = Resolver(TiposDeAdquirente.Exonerado, Empresa, new DatosDelAdquirente(OrdenCompraExenta: "OCE-1"));
            Assert.Null(a);
            Assert.Contains("no está registrado como exonerado", Assert.Single(errores));
        }

        [Fact]
        public void Un_tipo_desconocido_se_rechaza() => Assert.Null(Resolver("mayorista", Empresa).Adquirente);

        // ── Cálculo ──

        private static LineaACalcular Linea(decimal precio, decimal tasa, bool cero = false) => new(1m, precio, 0m, tasa, cero);

        [Fact]
        public void Se_separan_lo_exento_lo_de_alicuota_cero_y_lo_gravado()
        {
            var t = CalculoDeFactura.Calcular(
                new[] { Linea(1000m, 15m), Linea(500m, 18m), Linea(200m, 0m), Linea(300m, 0m, cero: true) }, 0m, 0m);

            Assert.Equal((150m, 90m, 200m, 0m, 300m), (t.Isv15, t.Isv18, t.Exento, t.Exonerado, t.TasaCero));
            Assert.Equal(2000m, t.BaseImponible);
            Assert.Equal(2240m, t.Total);
            Assert.Equal(new[] { "gravado", "gravado", "exento", "tasa_cero" }, t.Lineas.Select(l => l.Clase));
        }

        [Fact]
        public void A_un_exonerado_no_se_le_cobra_isv_y_lo_gravado_sale_como_exonerado()
        {
            var t = CalculoDeFactura.Calcular(
                new[] { Linea(1000m, 15m), Linea(500m, 18m), Linea(200m, 0m), Linea(300m, 0m, cero: true) }, 100m, 0m,
                adquirenteExonerado: true);

            Assert.Equal((0m, 0m), (t.Isv15, t.Isv18));
            Assert.Equal(t.BaseImponible, t.Exento + t.Exonerado + t.TasaCero);
            Assert.Equal(t.Lineas[0].BaseImponible + t.Lineas[1].BaseImponible, t.Exonerado);
            Assert.Equal(1900m, t.Total);                       // 2000 menos el descuento global, sin impuesto
            Assert.Equal(new[] { 0m, 0m, 0m, 0m }, t.Lineas.Select(l => l.TasaCobrada));
            Assert.Equal(new[] { "exonerado", "exonerado", "exento", "tasa_cero" }, t.Lineas.Select(l => l.Clase));
        }

        [Fact]
        public void El_importe_de_la_operacion_no_resta_la_retencion()
        {
            var t = CalculoDeFactura.Calcular(new[] { Linea(1000m, 15m) }, 0m, 200m);
            Assert.Equal(1150m, t.ImporteDeLaOperacion);
            Assert.Equal(950m, t.Total);
        }
    }
}
