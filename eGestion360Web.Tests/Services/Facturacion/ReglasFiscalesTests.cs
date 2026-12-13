using eGestion360Web.Models.Facturacion;
using eGestion360Web.Services.Facturacion;

namespace eGestion360Web.Tests.Services.Facturacion
{
    /// <summary>El número de 16 dígitos y las reglas del CAI, sin base de datos.</summary>
    public class ReglasFiscalesTests
    {
        private static readonly DateOnly Hoy = new(2026, 12, 7);

        private static FiscalAutorizacion Cai(int desde = 1, int hasta = 100, int? proximo = null, DateOnly? limite = null,
            string modalidad = ModalidadFiscal.Autoimpresor, bool activa = true, int id = 1)
            => new()
            {
                IdAutorizacion = id, TipoDocumento = TipoDocumentoFiscal.Factura, Modalidad = modalidad, Cai = "CAI-" + id,
                RangoInicial = desde, RangoFinal = hasta, ProximoNumero = proximo ?? desde,
                FechaLimiteEmision = limite ?? Hoy.AddDays(200), Activa = activa
            };

        private static List<string> Avisos(params FiscalAutorizacion[] autorizaciones)
            => ReglasDeAutorizacion.Avisos(autorizaciones, Hoy, "000-001").ToList();

        [Fact]
        public void El_numero_fiscal_tiene_establecimiento_punto_documento_y_correlativo()
        {
            var prefijo = NumeracionFiscal.Prefijo("000", "001", TipoDocumentoFiscal.Factura);

            Assert.Equal("000-001-01", prefijo);
            Assert.Equal("000-001-01-00000002", NumeracionFiscal.Componer(prefijo, 2));
            Assert.Equal("000-001-06", NumeracionFiscal.Prefijo("000", "001", TipoDocumentoFiscal.NotaCredito));
            Assert.Equal("000-001-07", NumeracionFiscal.Prefijo("000", "001", TipoDocumentoFiscal.NotaDebito));
            Assert.Throws<ArgumentOutOfRangeException>(() => NumeracionFiscal.CodigoDeDocumento("recibo"));
        }

        [Theory]
        [InlineData("000-001-01", 25, "000-001-01-00000025")]
        [InlineData("A", 25, "A-000025")]
        [InlineData("NC", 3, "NC-000003")]
        public void Cada_documento_se_muestra_con_el_largo_de_su_numeracion(string serie, int numero, string visible)
            => Assert.Equal(visible, NumeracionFiscal.Visible(serie, numero));

        [Fact]
        public void El_estado_dice_si_el_cai_esta_vigente_agotado_vencido_o_cancelado()
        {
            Assert.Equal(EstadoDeAutorizacion.Vigente, ReglasDeAutorizacion.Estado(Cai(limite: Hoy), Hoy));
            Assert.Equal(EstadoDeAutorizacion.Vencida, ReglasDeAutorizacion.Estado(Cai(limite: Hoy.AddDays(-1)), Hoy));
            Assert.Equal(EstadoDeAutorizacion.Agotada, ReglasDeAutorizacion.Estado(Cai(proximo: 101), Hoy));
            Assert.Equal(EstadoDeAutorizacion.Cancelada, ReglasDeAutorizacion.Estado(Cai(activa: false), Hoy));
        }

        [Fact]
        public void Se_usa_el_rango_menor_que_todavia_sirve()
        {
            var agotado = Cai(1, 10, proximo: 11, id: 1);
            var vencido = Cai(11, 20, limite: Hoy.AddDays(-1), id: 2);
            var bueno = Cai(21, 30, id: 3);
            var despues = Cai(31, 40, id: 4);

            Assert.Same(bueno, ReglasDeAutorizacion.Elegir(new[] { despues, bueno, vencido, agotado }, Hoy, Hoy));
        }

        [Fact]
        public void Sin_relevo_se_avisa_el_vencimiento_dentro_de_60_dias_y_el_final_del_rango()
        {
            Assert.Empty(Avisos(Cai(limite: Hoy.AddDays(61))));
            Assert.Contains("faltan 60 días", Assert.Single(Avisos(Cai(limite: Hoy.AddDays(60)))));
            Assert.Contains("vence hoy", Assert.Single(Avisos(Cai(limite: Hoy))));
            Assert.Empty(Avisos(Cai(proximo: 90)));                                         // quedan 11 de 100
            Assert.Contains("quedan 10 números", Assert.Single(Avisos(Cai(proximo: 91))));
        }

        [Fact]
        public void Con_otro_cai_registrado_para_relevarlo_ya_no_se_avisa()
        {
            var porTerminarse = Cai(1, 100, proximo: 95, limite: Hoy.AddDays(10), id: 1);
            var relevo = Cai(101, 200, limite: Hoy.AddDays(300), id: 2);

            Assert.Empty(Avisos(porTerminarse, relevo));
        }

        [Fact]
        public void Sin_ninguno_utilizable_el_aviso_dice_por_que()
        {
            Assert.Contains("No hay un CAI registrado", Assert.Single(Avisos()));
            Assert.Contains("No hay un CAI registrado", Assert.Single(Avisos(Cai(activa: false))));
            Assert.Contains("está agotado", Assert.Single(Avisos(Cai(proximo: 101))));
            Assert.Contains("está vencido", Assert.Single(Avisos(Cai(limite: Hoy.AddDays(-1)))));
        }
    }
}
