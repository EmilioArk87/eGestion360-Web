using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using eGestion360Web.Tests.Infra;
using AplicarPagina = eGestion360Web.Pages.Facturacion.Pagos.AplicarModel;

namespace eGestion360Web.Tests.SqlServer.Facturacion
{
    /// <summary>
    /// La pantalla "Aplicar saldo a favor" tras un rechazo: la tabla vuelve con lo que se había capturado, cada monto en su
    /// factura, aunque entretanto una de ellas haya dejado de estar pendiente.
    /// </summary>
    public partial class NumeracionSqlServerTests
    {
        private sealed class SinTempData : ITempDataProvider
        {
            public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
            public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
        }

        /// <summary>La pantalla con lo que envía el formulario, en una petición con la sesión de la empresa A.</summary>
        private static AplicarPagina PantallaDeAplicar(Peticion p, params (int IdFactura, decimal Monto, bool Marcada)[] enviado)
        {
            var http = SesionFalsa.Contexto("empresa_user", EmpresaA.ToString(), idTenant: TenantA);
            return new AplicarPagina(p.Db, p.Pagos)
            {
                PageContext = new PageContext { HttpContext = http },
                TempData = new TempDataDictionary(http, new SinTempData()),
                Aplicaciones = enviado
                    .Select(e => new AplicarPagina.AplicacionItem { IdFactura = e.IdFactura, Monto = e.Monto, Marcada = e.Marcada })
                    .ToList()
            };
        }

        private static string Errores(AplicarPagina pagina)
            => string.Join(" ", pagina.ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage));

        private static (decimal, bool) Repuesto(AplicarPagina pagina, int idFactura)
            => (pagina.Capturado(idFactura).Monto, pagina.Capturado(idFactura).Marcada);

        [FactSqlServer]
        public async Task Aplicar_saldo_a_favor_conserva_lo_capturado_tras_cada_rechazo()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "301");

            async Task<int> AlCreditoAsync(decimal precio)
            {
                await using var p = banco.Abrir(TenantA, EmpresaA);
                var r = await p.Facturas.EmitirAsync(FacturaCredito(EmpresaA, punto, precio));
                Assert.True(r.Ok, string.Join("; ", r.Errores));
                return r.IdFactura!.Value;
            }

            var primera = await AlCreditoAsync(100m);
            var segunda = await AlCreditoAsync(200m);

            int idPago;
            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var r = await p.Pagos.RegistrarPagoAsync(Pago(EmpresaA, "RC-APLICAR", 50m));
                Assert.True(r.Ok, string.Join("; ", r.Errores));
                idPago = r.IdPago!.Value;
            }

            // Excede el saldo a favor
            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var pagina = PantallaDeAplicar(p, (primera, 40m, true), (segunda, 30m, false));

                Assert.IsType<PageResult>(await pagina.OnPostAsync(idPago));
                Assert.Contains("supera el saldo a favor", Errores(pagina));
                Assert.Equal((40m, true), Repuesto(pagina, primera));
                Assert.Equal((30m, false), Repuesto(pagina, segunda));
                Assert.False(pagina.FaltanFacturasConMonto);
            }

            // Sin ningún monto: se rechaza en la misma pantalla y no deja un mensaje para otra
            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var pagina = PantallaDeAplicar(p, (primera, 0m, false), (segunda, 0m, false));

                Assert.IsType<PageResult>(await pagina.OnPostAsync(idPago));
                Assert.Contains("al menos una aplicación", Errores(pagina));
                Assert.False(pagina.TempData.ContainsKey("PagosError"));
                Assert.Contains(pagina.FacturasPendientes, f => f.IdFactura == primera);
            }

            // La primera factura se paga por otro lado antes de reenviar
            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var r = await p.Pagos.RegistrarPagoAsync(Pago(EmpresaA, "RC-APLICAR", 100m, (primera, 100m)));
                Assert.True(r.Ok, string.Join("; ", r.Errores));
            }

            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var pagina = PantallaDeAplicar(p, (primera, 10m, false), (segunda, 20m, true));

                Assert.IsType<PageResult>(await pagina.OnPostAsync(idPago));
                Assert.Contains("no admite pago", Errores(pagina));
                Assert.DoesNotContain(pagina.FacturasPendientes, f => f.IdFactura == primera);
                Assert.Equal((20m, true), Repuesto(pagina, segunda));
                Assert.True(pagina.FaltanFacturasConMonto);
            }

            // Ningún rechazo aplicó nada
            Assert.Equal(50m, await Monto(TenantA, $"SELECT saldo_favor FROM dbo.pagos WHERE id_pago = {idPago}"));
            Assert.Equal(200m, await Monto(TenantA, $"SELECT saldo_pendiente FROM dbo.facturas WHERE id_factura = {segunda}"));
        }
    }
}
