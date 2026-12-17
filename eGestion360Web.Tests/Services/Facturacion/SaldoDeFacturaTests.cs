using eGestion360Web.Models.Facturacion;
using eGestion360Web.Services.Facturacion;

namespace eGestion360Web.Tests.Services.Facturacion
{
    /// <summary>
    /// El saldo de una factura (<see cref="ComponentesDeSaldo"/>): la factura no cambia, lo que el cliente debe sale de ella, sus
    /// pagos y sus notas.
    /// </summary>
    public class SaldoDeFacturaTests
    {
        private static ComponentesDeSaldo Credito(decimal total, decimal debitos = 0m, decimal creditoAplicado = 0m, decimal pagos = 0m,
            decimal notasAplicadas = 0m, decimal favor = 0m)
            => new(total, AlContado: false, debitos, creditoAplicado, pagos, notasAplicadas, favor);

        private static ComponentesDeSaldo Contado(decimal total, decimal debitos = 0m, decimal creditoAplicado = 0m, decimal pagos = 0m,
            decimal notasAplicadas = 0m, decimal favor = 0m)
            => new(total, AlContado: true, debitos, creditoAplicado, pagos, notasAplicadas, favor);

        [Fact]
        public void Una_factura_a_credito_recien_emitida_debe_su_total_y_sigue_emitida()
        {
            var c = Credito(100m);

            Assert.Equal(100m, c.Saldo);
            Assert.Equal(0m, c.CobradoNeto);
            Assert.False(c.HayMovimientos);
            Assert.Equal(FacturaEstado.Emitida, c.Estado);
        }

        [Fact]
        public void Una_venta_al_contado_nace_cobrada_y_no_debe_nada_pero_sigue_emitida()
        {
            var c = Contado(100m);

            Assert.Equal(0m, c.Saldo);
            Assert.Equal(100m, c.CobradoNeto);
            Assert.Equal(FacturaEstado.Emitida, c.Estado);
        }

        [Fact]
        public void La_nota_de_debito_sube_lo_que_se_debe_sin_cambiar_el_total_de_la_factura()
        {
            // 100 a crédito + 5 de débito − 20 de pago − 10 y 10 de crédito = 65
            var c = Credito(100m, debitos: 5m, creditoAplicado: 20m, pagos: 20m);

            Assert.Equal(65m, c.Saldo);
            Assert.Equal(100m, c.Total);
            Assert.Equal(FacturaEstado.ParcialmentePagada, c.Estado);
        }

        [Fact]
        public void Una_nota_de_debito_sobre_una_venta_al_contado_la_deja_debiendo_esa_diferencia()
        {
            var c = Contado(100m, debitos: 15m);

            Assert.Equal(15m, c.Saldo);
            Assert.Equal(FacturaEstado.ParcialmentePagada, c.Estado);
            Assert.True(c.HayMovimientos);
        }

        [Fact]
        public void Cuando_el_saldo_llega_a_cero_con_movimientos_la_factura_queda_pagada()
        {
            Assert.Equal(FacturaEstado.Pagada, Credito(100m, pagos: 100m).Estado);
            Assert.Equal(FacturaEstado.Pagada, Credito(100m, creditoAplicado: 100m).Estado);
            Assert.Equal(FacturaEstado.Pagada, Credito(100m, pagos: 60m, notasAplicadas: 40m).Estado);
            Assert.Equal(FacturaEstado.Pagada, Contado(100m, debitos: 10m, pagos: 10m).Estado);
        }

        [Fact]
        public void El_saldo_nunca_es_negativo()
        {
            Assert.Equal(0m, Credito(100m, pagos: 120m).Saldo);
        }

        [Fact]
        public void Lo_que_una_nota_de_credito_dejo_a_favor_ya_no_cuenta_como_cobrado()
        {
            // Una venta al contado de 100 devuelta por completo: el cliente ya pagó 100 y 100 quedaron a su favor
            var c = Contado(100m, favor: 100m);

            Assert.Equal(0m, c.Saldo);
            Assert.Equal(0m, c.CobradoNeto);
        }

        [Fact]
        public void Lo_que_se_aplica_de_un_saldo_a_favor_baja_la_deuda_de_la_factura_destino()
        {
            var c = Credito(100m, notasAplicadas: 30m);

            Assert.Equal(70m, c.Saldo);
            Assert.Equal(30m, c.CobradoNeto);
            Assert.Equal(FacturaEstado.ParcialmentePagada, c.Estado);
        }

        [Fact]
        public void Aplicar_deja_el_saldo_y_el_estado_pero_no_toca_una_factura_anulada_ni_un_borrador()
        {
            var componentes = Credito(100m, pagos: 40m);

            var viva = new Factura { Estado = FacturaEstado.Emitida, SaldoPendiente = 100m };
            SaldoDeFactura.Aplicar(viva, componentes);
            Assert.Equal(60m, viva.SaldoPendiente);
            Assert.Equal(FacturaEstado.ParcialmentePagada, viva.Estado);

            var anulada = new Factura { Estado = FacturaEstado.Anulada, SaldoPendiente = 7m };
            SaldoDeFactura.Aplicar(anulada, componentes);
            Assert.Equal(7m, anulada.SaldoPendiente);
            Assert.Equal(FacturaEstado.Anulada, anulada.Estado);

            var borrador = new Factura { Estado = FacturaEstado.Borrador, SaldoPendiente = 0m };
            SaldoDeFactura.Aplicar(borrador, componentes);
            Assert.Equal(0m, borrador.SaldoPendiente);
            Assert.Equal(FacturaEstado.Borrador, borrador.Estado);
        }
    }
}
