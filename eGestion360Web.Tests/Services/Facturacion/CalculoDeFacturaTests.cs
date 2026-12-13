using eGestion360Web.Services;
using eGestion360Web.Services.Facturacion;
using eGestion360Web.Tests.Infra;

namespace eGestion360Web.Tests.Services.Facturacion
{
    /// <summary>El cálculo de la factura (<see cref="CalculoDeFactura"/>) y la fecha de Honduras con la que se vence un CAI.</summary>
    public class CalculoDeFacturaTests
    {
        private static LineaACalcular Linea(decimal precio, decimal tasa, decimal cantidad = 1m, decimal descuento = 0m)
            => new(cantidad, precio, descuento, tasa);

        /// <summary>Lo que tiene que cumplir cualquier factura: la cabecera es la suma de las líneas.</summary>
        private static void CabeceraCuadraConLasLineas(TotalesDeFactura t)
        {
            Assert.Equal(t.Lineas.Sum(l => l.BaseImponible), t.BaseImponible);
            Assert.Equal(t.Subtotal - t.DescuentoGlobal, t.BaseImponible);
            Assert.Equal(t.Lineas.Sum(l => l.MontoImpuesto), t.Isv15 + t.Isv18);
            Assert.Equal(t.Lineas.Sum(l => l.TotalLinea) - t.Retencion, t.Total);
        }

        [Fact]
        public void Sin_descuento_cada_tarifa_va_a_su_total()
        {
            var t = CalculoDeFactura.Calcular(new[] { Linea(300m, 15m, cantidad: 2), Linea(400m, 18m), Linea(100m, 0m) }, 0m, 0m);

            Assert.Equal(1100m, t.Subtotal);
            Assert.Equal(1100m, t.BaseImponible);
            Assert.Equal(90m, t.Isv15);
            Assert.Equal(72m, t.Isv18);
            Assert.Equal(100m, t.Exento);
            Assert.Equal(1262m, t.Total);
            CabeceraCuadraConLasLineas(t);
        }

        [Fact]
        public void El_descuento_global_baja_la_base_y_tambien_el_isv()
        {
            var t = CalculoDeFactura.Calcular(new[] { Linea(1000m, 15m) }, 100m, 0m);

            Assert.Equal(1000m, t.Subtotal);
            Assert.Equal(900m, t.BaseImponible);
            Assert.Equal(135m, t.Isv15);
            Assert.Equal(1035m, t.Total);   // antes salía 1,050: el ISV se calculaba sobre la base sin descontar
            CabeceraCuadraConLasLineas(t);
        }

        [Fact]
        public void El_descuento_global_se_reparte_en_proporcion_entre_las_tarifas()
        {
            var t = CalculoDeFactura.Calcular(new[] { Linea(300m, 15m, cantidad: 2), Linea(400m, 18m), Linea(100m, 0m) }, 100m, 0m);

            Assert.Equal(new[] { 545.45m, 363.64m, 90.91m }, t.Lineas.Select(l => l.BaseImponible));
            Assert.Equal(1000m, t.BaseImponible);
            Assert.Equal(81.82m, t.Isv15);
            Assert.Equal(65.46m, t.Isv18);
            Assert.Equal(90.91m, t.Exento);
            Assert.Equal(1147.28m, t.Total);
            CabeceraCuadraConLasLineas(t);
        }

        [Fact]
        public void El_descuento_de_linea_se_aplica_antes_que_el_global()
        {
            var t = CalculoDeFactura.Calcular(new[] { Linea(200m, 15m, descuento: 50m), Linea(100m, 15m) }, 20m, 0m);

            Assert.Equal(200m, t.Subtotal);
            Assert.Equal(new[] { 90m, 90m }, t.Lineas.Select(l => l.BaseImponible));
            Assert.Equal(27m, t.Isv15);
            Assert.Equal(207m, t.Total);
        }

        [Fact]
        public void Los_centavos_que_sobran_del_reparto_no_se_pierden()
        {
            Assert.Equal(new[] { 0.01m, 0m, 0m }, CalculoDeFactura.Prorratear(new[] { 10m, 10m, 10m }, 0.01m));
            Assert.Equal(new[] { 0.34m, 0.33m, 0.33m }, CalculoDeFactura.Prorratear(new[] { 10m, 10m, 10m }, 1m));
            Assert.Equal(new[] { 0m, 5m }, CalculoDeFactura.Prorratear(new[] { 0m, 10m }, 5m));
        }

        [Fact]
        public void Con_el_descuento_igual_al_subtotal_no_queda_base_ni_isv()
        {
            var t = CalculoDeFactura.Calcular(new[] { Linea(33.33m, 15m), Linea(66.67m, 18m) }, 100m, 0m);

            Assert.Equal(0m, t.BaseImponible);
            Assert.Equal(0m, t.Isv15 + t.Isv18);
            Assert.Equal(0m, t.Total);
        }

        [Fact]
        public void La_retencion_se_sigue_restando_del_total()
        {
            // Sin cambios en esta entrega: cómo tratar la retención espera la confirmación del contador (B10)
            var t = CalculoDeFactura.Calcular(new[] { Linea(1000m, 15m) }, 0m, 10m);

            Assert.Equal(10m, t.Retencion);
            Assert.Equal(1140m, t.Total);
        }

        [Fact]
        public void En_muchas_combinaciones_la_cabecera_cuadra_y_el_reparto_es_exacto()
        {
            var azar = new Random(20261207);
            var tasas = new[] { 0m, 15m, 18m };

            for (var caso = 0; caso < 2000; caso++)
            {
                var lineas = Enumerable.Range(0, azar.Next(1, 9))
                    .Select(_ => Linea(azar.Next(0, 5_000_000) / 10000m, tasas[azar.Next(3)], azar.Next(1, 200000) / 10000m,
                        azar.Next(4) == 0 ? azar.Next(0, 10001) / 100m : 0m))
                    .ToList();
                var bases = lineas.Select(l => CalculoDeFactura.BaseDeLinea(l.Cantidad, l.PrecioUnitario, l.DescuentoPorc)).ToList();
                var descuento = azar.Next(0, (int)(bases.Sum() * 100m) + 1) / 100m;

                var cuotas = CalculoDeFactura.Prorratear(bases, descuento);
                Assert.Equal(descuento, cuotas.Sum());
                for (var i = 0; i < bases.Count; i++) Assert.InRange(cuotas[i], 0m, bases[i]);

                CabeceraCuadraConLasLineas(CalculoDeFactura.Calcular(lineas, descuento, 0m));
            }
        }

        [Theory]
        [InlineData(-0.01)]
        [InlineData(100.01)]
        [InlineData(0.005)]
        public void Un_descuento_fuera_de_rango_o_con_mas_de_dos_decimales_se_rechaza(double descuento)
            => Assert.Throws<ArgumentOutOfRangeException>(() => CalculoDeFactura.Calcular(new[] { Linea(100m, 15m) }, (decimal)descuento, 0m));

        [Theory]
        [InlineData(0, true)]
        [InlineData(15, true)]
        [InlineData(18, true)]
        [InlineData(4, false)]
        [InlineData(12.5, false)]
        public void Solo_se_admiten_las_tasas_que_la_factura_sabe_guardar(double tasa, bool admitida)
        {
            Assert.Equal(admitida, CalculoDeFactura.TasaAdmitida((decimal)tasa));
            if (!admitida) Assert.Throws<ArgumentException>(() => CalculoDeFactura.Calcular(new[] { Linea(100m, (decimal)tasa) }, 0m, 0m));
        }

        [Theory]
        [InlineData("2026-12-10T23:59:00Z", "2026-12-10")]   // 17:59 en Honduras
        [InlineData("2026-12-11T00:01:00Z", "2026-12-10")]   // 18:01: en UTC ya es el día siguiente
        [InlineData("2026-12-11T05:59:00Z", "2026-12-10")]
        [InlineData("2026-12-11T06:00:00Z", "2026-12-11")]
        public void La_fecha_de_hoy_es_la_de_Honduras(string ahoraUtc, string esperada)
        {
            var reloj = new RelojFijo(DateTimeOffset.Parse(ahoraUtc, System.Globalization.CultureInfo.InvariantCulture));

            Assert.Equal(DateOnly.Parse(esperada, System.Globalization.CultureInfo.InvariantCulture), ZonaHorariaHonduras.Hoy(reloj));
        }
    }
}
