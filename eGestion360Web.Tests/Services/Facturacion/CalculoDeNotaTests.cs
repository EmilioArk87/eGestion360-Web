using eGestion360Web.Models.Facturacion;
using eGestion360Web.Services.Facturacion;

namespace eGestion360Web.Tests.Services.Facturacion
{
    /// <summary>
    /// El cálculo de las notas de crédito y de débito (<see cref="CalculoDeNota"/>) y el reparto del dinero de una nota de crédito.
    /// Sin base de datos: lo que la nota acredita sale de lo facturado y de lo que ya se acreditó de cada línea.
    /// </summary>
    public class CalculoDeNotaTests
    {
        private static LineaDeOrigen Gravada(int id, decimal cantidad, decimal baseImponible, decimal isv, decimal tasa = 15m,
            decimal cantAcreditada = 0m, decimal baseAcreditada = 0m, decimal isvAcreditado = 0m)
            => new(id, id, null, "Producto " + id, cantidad, baseImponible / cantidad, 1, tasa, ClasesDeIsv.Gravado, baseImponible, isv,
                cantAcreditada, baseAcreditada, isvAcreditado);

        private static LineaDeOrigen Exenta(int id, decimal cantidad, decimal baseImponible)
            => new(id, id, null, "Exento " + id, cantidad, baseImponible / cantidad, 2, 0m, ClasesDeIsv.Exento, baseImponible, 0m);

        private static ResultadoDeNota Acreditar(IReadOnlyList<LineaDeOrigen> origen, params DevolucionDeLinea[] pedidas)
            => CalculoDeNota.Credito(origen, pedidas);

        // ── Crédito ─────────────────────────────────────────────────────────

        [Fact]
        public void Devolver_toda_la_linea_acredita_su_base_y_su_isv_completos()
        {
            var r = Acreditar(new[] { Gravada(1, 2m, 1000m, 150m) }, new DevolucionDeLinea(1, 2m));

            Assert.True(r.Ok, string.Join("; ", r.Errores));
            Assert.Equal(1000m, r.Totales!.BaseImponible);
            Assert.Equal(150m, r.Totales.Isv15);
            Assert.Equal(0m, r.Totales.Isv18);
            Assert.Equal(1150m, r.Totales.Monto);
        }

        [Fact]
        public void Devolver_parte_de_la_linea_acredita_esa_parte_con_su_isv()
        {
            var r = Acreditar(new[] { Gravada(1, 2m, 1000m, 150m) }, new DevolucionDeLinea(1, 1m));

            Assert.True(r.Ok, string.Join("; ", r.Errores));
            Assert.Equal(500m, r.Totales!.BaseImponible);
            Assert.Equal(75m, r.Totales.Isv15);
            Assert.Equal(575m, r.Totales.Monto);
        }

        [Fact]
        public void Un_importe_escrito_reemplaza_al_que_sale_de_la_cantidad()
        {
            var r = Acreditar(new[] { Gravada(1, 2m, 1000m, 150m) }, new DevolucionDeLinea(1, 1m, 200m));

            Assert.True(r.Ok, string.Join("; ", r.Errores));
            Assert.Equal(200m, r.Totales!.BaseImponible);
            Assert.Equal(30m, r.Totales.Isv15);
        }

        [Fact]
        public void Una_linea_exenta_no_lleva_isv_y_va_a_su_total_de_exento()
        {
            var r = Acreditar(new[] { Exenta(1, 1m, 100m) }, new DevolucionDeLinea(1, 1m));

            Assert.True(r.Ok, string.Join("; ", r.Errores));
            Assert.Equal(100m, r.Totales!.Exento);
            Assert.Equal(100m, r.Totales.BaseImponible);
            Assert.Equal(0m, r.Totales.Isv15 + r.Totales.Isv18);
            Assert.Equal(100m, r.Totales.Monto);
        }

        [Fact]
        public void Las_devoluciones_sucesivas_de_una_linea_suman_exactamente_lo_que_se_facturo()
        {
            // Tres unidades con centavos que no dividen exacto: la última devolución toma lo que quedaba, sin diferencia
            decimal cantidad = 3m, baseOrigen = 100.01m, isvOrigen = 15.00m;
            decimal cantAcreditada = 0m, baseAcreditada = 0m, isvAcreditado = 0m;
            decimal base2 = 0m, isv2 = 0m;

            for (var i = 0; i < 3; i++)
            {
                var origen = Gravada(1, cantidad, baseOrigen, isvOrigen, 15m, cantAcreditada, baseAcreditada, isvAcreditado);
                var r = Acreditar(new[] { origen }, new DevolucionDeLinea(1, 1m));
                Assert.True(r.Ok, string.Join("; ", r.Errores));

                cantAcreditada += 1m;
                baseAcreditada += r.Totales!.BaseImponible;
                isvAcreditado += r.Totales.Isv15;
                base2 += r.Totales.BaseImponible;
                isv2 += r.Totales.Isv15;
            }

            Assert.Equal(baseOrigen, base2);
            Assert.Equal(isvOrigen, isv2);
        }

        [Fact]
        public void No_se_puede_devolver_mas_de_lo_que_queda_por_acreditar()
        {
            var origen = Gravada(1, 2m, 1000m, 150m, 15m, cantAcreditada: 1m, baseAcreditada: 500m, isvAcreditado: 75m);

            var cantidad = Acreditar(new[] { origen }, new DevolucionDeLinea(1, 2m));
            Assert.False(cantidad.Ok);
            Assert.Contains("supera lo que queda por acreditar", Assert.Single(cantidad.Errores));

            var importe = Acreditar(new[] { origen }, new DevolucionDeLinea(1, 1m, 500.01m));
            Assert.False(importe.Ok);
            Assert.Contains("supera lo que queda por acreditar de esa línea", Assert.Single(importe.Errores));
        }

        [Fact]
        public void Una_linea_ajena_una_repetida_o_una_cantidad_con_cinco_decimales_se_rechazan()
        {
            var origen = new[] { Gravada(1, 2m, 1000m, 150m) };

            Assert.Contains("no pertenece a la factura", Assert.Single(Acreditar(origen, new DevolucionDeLinea(99, 1m)).Errores));
            Assert.Contains("está repetida", Assert.Single(Acreditar(origen, new DevolucionDeLinea(1, 1m), new DevolucionDeLinea(1, 1m)).Errores));
            Assert.Contains("0 a 4 decimales", Assert.Single(Acreditar(origen, new DevolucionDeLinea(1, 0.00001m)).Errores));
            Assert.Contains("2 decimales", Assert.Single(Acreditar(origen, new DevolucionDeLinea(1, 1m, 10.005m)).Errores));
        }

        [Fact]
        public void Sin_ninguna_linea_con_cantidad_o_importe_no_hay_nota_y_las_filas_en_blanco_no_cuentan()
        {
            var origen = new[] { Gravada(1, 2m, 1000m, 150m), Exenta(2, 1m, 100m) };

            var vacia = Acreditar(origen, new DevolucionDeLinea(1, 0m), new DevolucionDeLinea(2, 0m, 0m));
            Assert.False(vacia.Ok);
            Assert.Contains("Elija al menos una línea", Assert.Single(vacia.Errores));

            // Una fila en blanco junto a una buena: solo cuenta la buena
            var conUna = Acreditar(origen, new DevolucionDeLinea(1, 0m), new DevolucionDeLinea(2, 1m));
            Assert.True(conUna.Ok, string.Join("; ", conUna.Errores));
            Assert.Single(conUna.Totales!.Lineas);
            Assert.Equal(100m, conUna.Totales.Monto);
        }

        [Fact]
        public void Una_tasa_de_isv_que_no_es_15_ni_18_no_se_puede_acreditar()
        {
            var r = Acreditar(new[] { Gravada(1, 1m, 100m, 10m, tasa: 10m) }, new DevolucionDeLinea(1, 1m));

            Assert.False(r.Ok);
            Assert.Contains("no se puede acreditar", Assert.Single(r.Errores));
        }

        // ── Débito ──────────────────────────────────────────────────────────

        [Fact]
        public void La_nota_de_debito_calcula_sus_lineas_con_las_reglas_de_la_factura()
        {
            var r = CalculoDeNota.Debito(new[]
            {
                new LineaDeDebito(null, "Intereses", 2m, 50m, 1, 18m),
                new LineaDeDebito(null, "Gastos de cobro", 1m, 100m, 2, 0m),
            }, adquirenteExonerado: false);

            Assert.True(r.Ok, string.Join("; ", r.Errores));
            Assert.Equal(200m, r.Totales!.BaseImponible);
            Assert.Equal(18m, r.Totales.Isv18);
            Assert.Equal(100m, r.Totales.Exento);
            Assert.Equal(218m, r.Totales.Monto);
            Assert.Equal(new[] { 1, 2 }, r.Totales.Lineas.Select(l => l.NumeroLinea).ToArray());
            Assert.All(r.Totales.Lineas, l => Assert.Null(l.IdFacturaDetalle));
        }

        [Fact]
        public void Con_un_adquirente_exonerado_la_linea_gravada_sale_exonerada_y_sin_isv()
        {
            var r = CalculoDeNota.Debito(new[] { new LineaDeDebito(null, "Intereses", 1m, 100m, 1, 15m) }, adquirenteExonerado: true);

            Assert.True(r.Ok, string.Join("; ", r.Errores));
            Assert.Equal(100m, r.Totales!.Exonerado);
            Assert.Equal(0m, r.Totales.Isv15);
            Assert.Equal(100m, r.Totales.Monto);
        }

        [Fact]
        public void La_nota_de_debito_exige_descripcion_cantidad_y_precio_mayores_que_cero()
        {
            var r = CalculoDeNota.Debito(new[]
            {
                new LineaDeDebito(null, " ", 1m, 10m, 1, 0m),
                new LineaDeDebito(null, "Cargo", 0m, 10m, 1, 0m),
                new LineaDeDebito(null, "Cargo", 1m, 0m, 1, 0m),
            }, false);

            Assert.False(r.Ok);
            Assert.Equal(3, r.Errores.Count);
            Assert.Contains(r.Errores, e => e.Contains("descripción requerida"));
            Assert.Contains(r.Errores, e => e.Contains("la cantidad debe ser mayor que 0"));
            Assert.Contains(r.Errores, e => e.Contains("el precio debe ser mayor que 0"));
            Assert.False(CalculoDeNota.Debito(Array.Empty<LineaDeDebito>(), false).Ok);
        }

        // ── Reparto del dinero de una nota de crédito ───────────────────────

        [Theory]
        // monto, saldo de la factura, cobrado neto → aplicado a la factura, queda a favor
        [InlineData(100, 100, 0, 100, 0)]      // factura a crédito sin pagar: todo baja la deuda
        [InlineData(100, 0, 100, 0, 100)]      // venta al contado ya cobrada: todo queda a favor del cliente (la devolución)
        [InlineData(100, 30, 70, 30, 70)]      // debía 30 y había pagado 70
        [InlineData(100, 30, 40, 30, 40)]      // parte no tiene destino (la retención que nunca se cobró, por ejemplo)
        [InlineData(100, 0, 0, 0, 0)]          // sin deuda y sin nada cobrado: no hay a dónde ir
        [InlineData(50, 100, 100, 50, 0)]      // la nota es menor que la deuda: primero baja la deuda
        public void El_dinero_de_la_nota_baja_primero_la_deuda_y_el_resto_queda_a_favor_hasta_lo_cobrado(
            int monto, int saldo, int cobrado, int aplicado, int aFavor)
        {
            var r = CalculoDeNota.Repartir(monto, saldo, cobrado);

            Assert.Equal(aplicado, r.AplicadoAFactura);
            Assert.Equal(aFavor, r.SaldoAFavor);
            Assert.Equal(monto - aplicado - aFavor, r.SinDestino(monto));
        }
    }
}
