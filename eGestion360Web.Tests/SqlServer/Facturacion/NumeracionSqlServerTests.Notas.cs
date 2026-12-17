using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using eGestion360Web.Models.Facturacion;
using eGestion360Web.Services.Facturacion;
using eGestion360Web.Tests.Infra;
using static eGestion360Web.Tests.SqlServer.Rls.EntornoRlsReal;
using AplicarNotaPagina = eGestion360Web.Pages.Facturacion.Notas.AplicarModel;
using CrearNotaPagina = eGestion360Web.Pages.Facturacion.Notas.CreateModel;
using DetalleDeNotaPagina = eGestion360Web.Pages.Facturacion.Notas.DetailsModel;

namespace eGestion360Web.Tests.SqlServer.Facturacion
{
    /// <summary>
    /// Notas de crédito y de débito completas (fase D, script 057) contra SQL Server con la política RLS encendida: la devolución de una
    /// venta al contado, el tope por línea, la factura que no cambia, el saldo a favor y su aplicación, el aislamiento entre
    /// suscriptores y las pantallas.
    /// </summary>
    public partial class NumeracionSqlServerTests
    {
        private async Task<int> VentaAsync(Banco banco, PuntoDePrueba punto, bool alContado, decimal precio, int tenant = TenantA, int empresa = EmpresaA)
        {
            await using var p = banco.Abrir(tenant, empresa);
            var r = await p.Facturas.EmitirAsync(alContado ? FacturaContado(empresa, punto, precio) : FacturaCredito(empresa, punto, precio));
            Assert.True(r.Ok, string.Join("; ", r.Errores));
            return r.IdFactura!.Value;
        }

        private async Task<EmitirNotaResult> NotaOkAsync(Banco banco, PuntoDePrueba punto, int idFactura, string tipo, decimal importe)
        {
            var input = await NotaAsync(banco, TenantA, EmpresaA, punto, idFactura, tipo, importe);
            await using var p = banco.Abrir(TenantA, EmpresaA);
            var r = await p.Notas.EmitirAsync(input);
            Assert.True(r.Ok, string.Join("; ", r.Errores));
            return r;
        }

        private static async Task<IReadOnlyList<string>> NotaRechazadaAsync(Banco banco, int tenant, int empresa, EmitirNotaInput input)
        {
            await using var p = banco.Abrir(tenant, empresa);
            var r = await p.Notas.EmitirAsync(input);
            Assert.False(r.Ok);
            return r.Errores;
        }

        private async Task<string> EstadoDeFacturaAsync(int idFactura, int tenant = TenantA)
            => Convert.ToString(await ConContexto(Entorno.Cadena, tenant, "tenant", $"SELECT estado FROM dbo.facturas WHERE id_factura = {idFactura}"))!;

        private Task<decimal> SaldoDeFacturaAsync(int idFactura, int tenant = TenantA)
            => Monto(tenant, $"SELECT saldo_pendiente FROM dbo.facturas WHERE id_factura = {idFactura}");

        /// <summary>Todo lo que la factura dice de sí misma y de sus líneas, menos lo que mueve el cobro (saldo y estado).</summary>
        private static async Task<string> RetratoDeFacturaAsync(Banco banco, int idFactura)
        {
            await using var p = banco.Abrir(TenantA, EmpresaA);
            var f = await p.Db.Facturas.AsNoTracking().Include(x => x.Detalle).SingleAsync(x => x.IdFactura == idFactura);
            return JsonSerializer.Serialize(new
            {
                f.Serie, f.Numero, f.NumeroFiscal, f.CaiNumero, f.IdAutorizacion, f.DatosFiscales, f.TipoVenta, f.Moneda,
                f.Subtotal, f.DescuentoGlobal, f.BaseImponible, f.Isv15, f.Isv18, f.Exento, f.Exonerado, f.TasaCero, f.Retencion, f.Total,
                Lineas = f.Detalle.OrderBy(d => d.NumeroLinea).Select(d => new
                {
                    d.Descripcion, d.Cantidad, d.PrecioUnitario, d.IdImpuesto, d.ImpuestoTasa, d.ClaseIsv, d.BaseImponible, d.MontoImpuesto, d.TotalLinea
                })
            });
        }

        private async Task<JsonElement> EventoDeNotaAsync(int tenant, string tipoEvento, int idNota)
        {
            var json = Convert.ToString(await ConContexto(Entorno.Cadena, tenant, "tenant",
                $"SELECT payload FROM dbo.domain_events WHERE event_type = '{tipoEvento}' AND aggregate_id = '{idNota}'"));
            Assert.False(string.IsNullOrEmpty(json), $"No hay evento {tipoEvento} de la nota {idNota}.");
            return JsonDocument.Parse(json!).RootElement.Clone();
        }

        // ── La devolución de una venta al contado ───────────────────────────

        [FactSqlServer]
        public async Task Una_devolucion_de_una_venta_al_contado_se_acredita_y_queda_a_favor_sin_tocar_la_factura()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "701");
            var cai = await RegistrarCaiDeNotasAsync(banco, TenantA, EmpresaA, punto);
            var idFactura = await VentaAsync(banco, punto, alContado: true, precio: 100m);
            var antes = await RetratoDeFacturaAsync(banco, idFactura);

            var nc = await NotaOkAsync(banco, punto, idFactura, NotaTipo.Credito, 100m);

            // La nota sale con su número fiscal y deja el dinero a favor del cliente: la venta ya estaba cobrada
            Assert.Equal("701-001-06-00000001", nc.NumeroFiscal);
            Assert.Equal(100m, nc.SaldoFavor);
            Assert.Equal(1, await Contar(TenantA,
                $"SELECT COUNT(*) FROM dbo.notas WHERE id_nota = {nc.IdNota} AND monto = 100 AND aplicado_a_factura = 0 AND saldo_favor_inicial = 100 " +
                "AND saldo_favor = 100 AND base_imponible = 100 AND exento = 100 AND isv_15 = 0 AND isv_18 = 0"));

            // La factura queda idéntica: lo único que se mueve es lo que debe, y una venta al contado devuelta no debe nada
            Assert.Equal(antes, await RetratoDeFacturaAsync(banco, idFactura));
            Assert.Equal(0m, await SaldoDeFacturaAsync(idFactura));

            // Lo que ya se acreditó no se puede acreditar otra vez
            var sobrante = await NotaAsync(banco, TenantA, EmpresaA, punto, idFactura, NotaTipo.Credito, 1m);
            var errores = await NotaRechazadaAsync(banco, TenantA, EmpresaA, sobrante);
            Assert.Contains("supera lo que queda por acreditar", Assert.Single(errores));
            Assert.Equal(2, await ProximoDelCai(TenantA, cai.IdCredito));
            Assert.Equal(1, await Contar(TenantA, $"SELECT COUNT(*) FROM dbo.notas WHERE id_factura_origen = {idFactura}"));
        }

        [FactSqlServer]
        public async Task El_evento_de_la_nota_conserva_los_campos_de_siempre_y_agrega_los_de_la_nota_completa()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "702");
            await RegistrarCaiDeNotasAsync(banco, TenantA, EmpresaA, punto);
            var idFactura = await VentaAsync(banco, punto, alContado: false, precio: 100m);

            var nc = await NotaOkAsync(banco, punto, idFactura, NotaTipo.Credito, 30m);
            var nd = await NotaOkAsync(banco, punto, idFactura, NotaTipo.Debito, 5m);

            var credito = await EventoDeNotaAsync(TenantA, "nota_credito.emitida", nc.IdNota!.Value);
            // Los que ya recibían contabilidad e inventario
            foreach (var campo in new[] { "nota_id", "tipo", "factura_id", "factura_numero", "cliente_id", "monto", "moneda", "motivo",
                                          "fecha_emision", "saldo_factura_resultante", "estado_factura_resultante" })
                Assert.True(credito.TryGetProperty(campo, out _), $"Al evento le falta {campo}.");
            Assert.Equal("credito", credito.GetProperty("tipo").GetString());
            Assert.Equal(30m, credito.GetProperty("monto").GetDecimal());
            Assert.Equal(70m, credito.GetProperty("saldo_factura_resultante").GetDecimal());
            Assert.Equal("parcialmente_pagada", credito.GetProperty("estado_factura_resultante").GetString());

            // Los que agrega la nota completa
            Assert.Equal(nc.NumeroFiscal, credito.GetProperty("numero_fiscal").GetString());
            Assert.Equal("CAI-NC-702", credito.GetProperty("cai_numero").GetString());
            Assert.Equal(30m, credito.GetProperty("aplicado_a_factura").GetDecimal());
            Assert.Equal(0m, credito.GetProperty("saldo_favor").GetDecimal());
            Assert.Equal(1, credito.GetProperty("lineas").GetArrayLength());

            var debito = await EventoDeNotaAsync(TenantA, "nota_debito.emitida", nd.IdNota!.Value);
            Assert.Equal("debito", debito.GetProperty("tipo").GetString());
            Assert.Equal(75m, debito.GetProperty("saldo_factura_resultante").GetDecimal());
        }

        // ── Sobre una venta a crédito ───────────────────────────────────────

        [FactSqlServer]
        public async Task Una_nota_de_credito_baja_primero_la_deuda_y_solo_lo_ya_cobrado_queda_a_favor()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "703");
            await RegistrarCaiDeNotasAsync(banco, TenantA, EmpresaA, punto);
            var idFactura = await VentaAsync(banco, punto, alContado: false, precio: 100m);

            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var pago = await p.Pagos.RegistrarPagoAsync(Pago(EmpresaA, "RC-D703", 40m, (idFactura, 40m)));
                Assert.True(pago.Ok, string.Join("; ", pago.Errores));
            }
            Assert.Equal(60m, await SaldoDeFacturaAsync(idFactura));

            // Devuelve todo: 60 baja lo que debía y los 40 que había pagado quedan a su favor
            var nc = await NotaOkAsync(banco, punto, idFactura, NotaTipo.Credito, 100m);

            Assert.Equal(40m, nc.SaldoFavor);
            Assert.Equal(1, await Contar(TenantA,
                $"SELECT COUNT(*) FROM dbo.notas WHERE id_nota = {nc.IdNota} AND monto = 100 AND aplicado_a_factura = 60 AND saldo_favor_inicial = 40"));
            Assert.Equal(0m, await SaldoDeFacturaAsync(idFactura));
            Assert.Equal("pagada", await EstadoDeFacturaAsync(idFactura));
            Assert.Equal(100m, await Monto(TenantA, $"SELECT total FROM dbo.facturas WHERE id_factura = {idFactura}"));
        }

        [FactSqlServer]
        public async Task Las_devoluciones_parciales_se_acumulan_y_no_pasan_de_lo_facturado()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "704");
            var cai = await RegistrarCaiDeNotasAsync(banco, TenantA, EmpresaA, punto);
            var idFactura = await VentaAsync(banco, punto, alContado: false, precio: 100m);

            await NotaOkAsync(banco, punto, idFactura, NotaTipo.Credito, 30m);
            Assert.Equal(70m, await SaldoDeFacturaAsync(idFactura));

            // Pide 80 de una línea de la que solo quedan 70
            var demasiado = await NotaAsync(banco, TenantA, EmpresaA, punto, idFactura, NotaTipo.Credito, 80m);
            var errores = await NotaRechazadaAsync(banco, TenantA, EmpresaA, demasiado);
            Assert.Contains("supera lo que queda por acreditar", Assert.Single(errores));
            Assert.Equal(2, await ProximoDelCai(TenantA, cai.IdCredito));

            // Lo que queda sí se acredita, y con eso se agota
            await NotaOkAsync(banco, punto, idFactura, NotaTipo.Credito, 70m);
            Assert.Equal(0m, await SaldoDeFacturaAsync(idFactura));
            Assert.Equal(100m, await Monto(TenantA, $"SELECT SUM(monto) FROM dbo.notas WHERE id_factura_origen = {idFactura}"));
            Assert.Equal(3, await ProximoDelCai(TenantA, cai.IdCredito));
        }

        [FactSqlServer]
        public async Task Una_nota_de_debito_sube_lo_que_se_debe_sin_cambiar_la_factura()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "705");
            await RegistrarCaiDeNotasAsync(banco, TenantA, EmpresaA, punto);
            var idFactura = await VentaAsync(banco, punto, alContado: true, precio: 100m);
            var antes = await RetratoDeFacturaAsync(banco, idFactura);

            var nd = await NotaOkAsync(banco, punto, idFactura, NotaTipo.Debito, 15m);

            Assert.Equal("705-001-07-00000001", nd.NumeroFiscal);
            Assert.Equal(0m, nd.SaldoFavor);
            Assert.Equal(antes, await RetratoDeFacturaAsync(banco, idFactura));
            Assert.Equal(15m, await SaldoDeFacturaAsync(idFactura));
            Assert.Equal("parcialmente_pagada", await EstadoDeFacturaAsync(idFactura));

            // Lo cobrado de más se paga con un recibo y la factura queda pagada
            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var pago = await p.Pagos.RegistrarPagoAsync(Pago(EmpresaA, "RC-D705", 15m, (idFactura, 15m)));
                Assert.True(pago.Ok, string.Join("; ", pago.Errores));
            }
            Assert.Equal(0m, await SaldoDeFacturaAsync(idFactura));
            Assert.Equal("pagada", await EstadoDeFacturaAsync(idFactura));
            Assert.Equal(antes, await RetratoDeFacturaAsync(banco, idFactura));
        }

        // ── El saldo a favor ────────────────────────────────────────────────

        [FactSqlServer]
        public async Task El_saldo_a_favor_de_una_nota_se_aplica_a_otras_facturas_del_cliente_y_queda_registrado()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "706");
            await RegistrarCaiDeNotasAsync(banco, TenantA, EmpresaA, punto);
            var contado = await VentaAsync(banco, punto, alContado: true, precio: 100m);
            var credito = await VentaAsync(banco, punto, alContado: false, precio: 80m);
            var nc = await NotaOkAsync(banco, punto, contado, NotaTipo.Credito, 100m);
            var idNota = nc.IdNota!.Value;

            async Task<AplicarNotaResult> Aplicar(params (int IdFactura, decimal Monto)[] aplicaciones)
            {
                await using var p = banco.Abrir(TenantA, EmpresaA);
                var input = new AplicarNotaInput { IdEmpresa = EmpresaA, IdNota = idNota, Usuario = "pruebas" };
                foreach (var a in aplicaciones) input.Aplicaciones.Add(new AplicacionInput { IdFactura = a.IdFactura, Monto = a.Monto });
                return await p.Notas.AplicarSaldoAFavorAsync(input);
            }

            // Más que el saldo, más que lo que la factura debe, o una factura que no debe nada: se rechaza y no cambia nada
            Assert.Contains("supera el saldo a favor", Assert.Single((await Aplicar((credito, 150m))).Errores));
            Assert.Contains("supera su saldo pendiente", Assert.Single((await Aplicar((credito, 90m))).Errores));
            Assert.Contains("supera su saldo pendiente", Assert.Single((await Aplicar((contado, 10m))).Errores));
            Assert.Equal(80m, await SaldoDeFacturaAsync(credito));
            Assert.Equal(100m, await Monto(TenantA, $"SELECT saldo_favor FROM dbo.notas WHERE id_nota = {idNota}"));

            // 50 a la factura a crédito
            var r = await Aplicar((credito, 50m));
            Assert.True(r.Ok, string.Join("; ", r.Errores));
            Assert.Equal(50m, r.SaldoFavorRestante);
            Assert.Equal(30m, await SaldoDeFacturaAsync(credito));
            Assert.Equal("parcialmente_pagada", await EstadoDeFacturaAsync(credito));
            Assert.Equal(50m, await Monto(TenantA, $"SELECT saldo_favor FROM dbo.notas WHERE id_nota = {idNota}"));
            Assert.Equal(100m, await Monto(TenantA, $"SELECT saldo_favor_inicial FROM dbo.notas WHERE id_nota = {idNota}"));

            // Lo que falta de esa factura, y con eso queda pagada
            r = await Aplicar((credito, 30m));
            Assert.True(r.Ok, string.Join("; ", r.Errores));
            Assert.Equal(20m, r.SaldoFavorRestante);
            Assert.Equal(0m, await SaldoDeFacturaAsync(credito));
            Assert.Equal("pagada", await EstadoDeFacturaAsync(credito));

            Assert.Equal(2, await Contar(TenantA, $"SELECT COUNT(*) FROM dbo.nota_aplicaciones WHERE id_nota = {idNota} AND id_factura = {credito}"));
            Assert.Equal(80m, await Monto(TenantA, $"SELECT SUM(monto) FROM dbo.nota_aplicaciones WHERE id_nota = {idNota}"));
            Assert.Equal(2, await Contar(TenantA, $"SELECT COUNT(*) FROM dbo.domain_events WHERE event_type = 'nota.saldo_favor_aplicado' AND aggregate_id = '{idNota}'"));
        }

        // ── Anulaciones ─────────────────────────────────────────────────────

        [FactSqlServer]
        public async Task Una_factura_con_notas_no_se_anula_y_un_pago_se_anula_sin_perder_lo_que_las_notas_subieron()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "707");
            await RegistrarCaiDeNotasAsync(banco, TenantA, EmpresaA, punto);

            // Con una nota emitida la factura no se anula; sin notas sí. Una venta al contado devuelta en parte sigue "emitida", así que
            // la rechaza la regla de las notas; una a crédito ya la rechaza la de los pagos ("ya tiene pagos aplicados").
            var conNota = await VentaAsync(banco, punto, alContado: true, precio: 100m);
            await NotaOkAsync(banco, punto, conNota, NotaTipo.Credito, 10m);
            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var r = await p.Facturas.AnularAsync(new AnularFacturaInput { IdEmpresa = EmpresaA, IdFactura = conNota, Motivo = "Error", Usuario = "pruebas" });
                Assert.False(r.Ok);
                Assert.Contains("notas de crédito o de débito", Assert.Single(r.Errores));
            }
            Assert.Equal("emitida", await EstadoDeFacturaAsync(conNota));

            var sinNota = await VentaAsync(banco, punto, alContado: false, precio: 100m);
            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var r = await p.Facturas.AnularAsync(new AnularFacturaInput { IdEmpresa = EmpresaA, IdFactura = sinNota, Motivo = "Error", Usuario = "pruebas" });
                Assert.True(r.Ok, string.Join("; ", r.Errores));
            }

            // Anular un pago devuelve a la factura lo que debe de verdad: 100 + 10 de débito, no solo su total
            var conDebito = await VentaAsync(banco, punto, alContado: false, precio: 100m);
            await NotaOkAsync(banco, punto, conDebito, NotaTipo.Debito, 10m);
            int idPago;
            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var pago = await p.Pagos.RegistrarPagoAsync(Pago(EmpresaA, "RC-D707", 110m, (conDebito, 110m)));
                Assert.True(pago.Ok, string.Join("; ", pago.Errores));
                idPago = pago.IdPago!.Value;
            }
            Assert.Equal("pagada", await EstadoDeFacturaAsync(conDebito));
            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var r = await p.Pagos.AnularPagoAsync(new AnularPagoInput { IdEmpresa = EmpresaA, IdPago = idPago, Motivo = "Cheque rebotado", Usuario = "pruebas" });
                Assert.True(r.Ok, string.Join("; ", r.Errores));
            }
            Assert.Equal(110m, await SaldoDeFacturaAsync(conDebito));
            Assert.Equal("emitida", await EstadoDeFacturaAsync(conDebito));   // sin pagos ni créditos, vuelve a estar como al emitirse
        }

        [FactSqlServer]
        public async Task Un_pago_no_se_anula_si_una_nota_de_credito_de_su_factura_ya_dejo_ese_dinero_a_favor()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "708");
            await RegistrarCaiDeNotasAsync(banco, TenantA, EmpresaA, punto);
            var idFactura = await VentaAsync(banco, punto, alContado: false, precio: 100m);

            int idPago;
            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var pago = await p.Pagos.RegistrarPagoAsync(Pago(EmpresaA, "RC-D708", 100m, (idFactura, 100m)));
                Assert.True(pago.Ok, string.Join("; ", pago.Errores));
                idPago = pago.IdPago!.Value;
            }
            var nc = await NotaOkAsync(banco, punto, idFactura, NotaTipo.Credito, 100m);
            Assert.Equal(100m, nc.SaldoFavor);

            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var r = await p.Pagos.AnularPagoAsync(new AnularPagoInput { IdEmpresa = EmpresaA, IdPago = idPago, Motivo = "Error", Usuario = "pruebas" });
                Assert.False(r.Ok);
                Assert.Contains("dejó saldo a favor", Assert.Single(r.Errores));
            }
            Assert.NotEqual("anulado", Convert.ToString(await ConContexto(Entorno.Cadena, TenantA, "tenant", $"SELECT estado FROM dbo.pagos WHERE id_pago = {idPago}")));
            Assert.Equal("pagada", await EstadoDeFacturaAsync(idFactura));
        }

        // ── Lo que se valida antes de emitir ────────────────────────────────

        [FactSqlServer]
        public async Task Una_nota_incompleta_o_sin_sentido_se_rechaza_sin_gastar_un_numero()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "709");
            var cai = await RegistrarCaiDeNotasAsync(banco, TenantA, EmpresaA, punto);
            var idFactura = await VentaAsync(banco, punto, alContado: false, precio: 100m);

            var credito = await NotaAsync(banco, TenantA, EmpresaA, punto, idFactura, NotaTipo.Credito, 10m);
            var debito = await NotaAsync(banco, TenantA, EmpresaA, punto, idFactura, NotaTipo.Debito, 10m);

            // El motivo es obligatorio
            credito.Motivo = "  ";
            Assert.Contains("motivo", Assert.Single(await NotaRechazadaAsync(banco, TenantA, EmpresaA, credito)));
            credito.Motivo = "Devolución";

            // La nota de crédito dice quién la recibe
            credito.Receptor = new DatosDelAdquirente(Nombre: " ");
            Assert.Contains("quien recibe la nota de crédito", Assert.Single(await NotaRechazadaAsync(banco, TenantA, EmpresaA, credito)));
            credito.Receptor = new DatosDelAdquirente(Nombre: "Receptor de ensayo");

            // El punto de emisión es obligatorio
            credito.IdPuntoEmision = 0;
            Assert.Contains("punto de emisión", Assert.Single(await NotaRechazadaAsync(banco, TenantA, EmpresaA, credito)));
            credito.IdPuntoEmision = punto.IdPunto;

            // No puede ser anterior a la factura
            credito.FechaEmision = Hoy.AddDays(-1).ToDateTime(TimeOnly.MinValue);
            Assert.Contains("fecha anterior a la de la factura", Assert.Single(await NotaRechazadaAsync(banco, TenantA, EmpresaA, credito)));
            credito.FechaEmision = Hoy.ToDateTime(TimeOnly.MinValue);

            // Una nota de crédito sin líneas, y una de débito sin líneas o con una línea sin impuesto
            var sinLineas = await NotaAsync(banco, TenantA, EmpresaA, punto, idFactura, NotaTipo.Credito, 10m);
            sinLineas.LineasCredito.Clear();
            Assert.Contains("Elija al menos una línea", Assert.Single(await NotaRechazadaAsync(banco, TenantA, EmpresaA, sinLineas)));
            debito.LineasDebito.Clear();
            Assert.Contains("al menos una línea", (await NotaRechazadaAsync(banco, TenantA, EmpresaA, debito)).First());
            debito.LineasDebito.Add(new LineaDeDebitoInput(null, "Cargo", 1m, 10m, null));
            Assert.Contains("elija el impuesto", Assert.Single(await NotaRechazadaAsync(banco, TenantA, EmpresaA, debito)));

            // Una factura que no existe
            var ajena = await NotaAsync(banco, TenantA, EmpresaA, punto, idFactura, NotaTipo.Credito, 10m);
            ajena.IdFacturaOrigen = 999_999;
            Assert.Contains("no existe", Assert.Single(await NotaRechazadaAsync(banco, TenantA, EmpresaA, ajena)));

            Assert.Equal(1, await ProximoDelCai(TenantA, cai.IdCredito));
            Assert.Equal(1, await ProximoDelCai(TenantA, cai.IdDebito));
            Assert.Equal(0, await Contar(TenantA, $"SELECT COUNT(*) FROM dbo.notas WHERE id_factura_origen = {idFactura}"));
            Assert.Equal(100m, await SaldoDeFacturaAsync(idFactura));
        }

        // ── Aislamiento entre suscriptores y concurrencia ───────────────────

        [FactSqlServer]
        public async Task Un_suscriptor_no_ve_ni_corrige_las_facturas_ni_las_notas_de_otro_y_numera_las_suyas()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var puntoA = await CrearPuntoAsync(banco, TenantA, EmpresaA, "711");
            var caiA = await RegistrarCaiDeNotasAsync(banco, TenantA, EmpresaA, puntoA);
            var puntoB = await CrearPuntoAsync(banco, TenantB, EmpresaB, "712");
            var caiB = await RegistrarCaiDeNotasAsync(banco, TenantB, EmpresaB, puntoB);

            var facturaA = await VentaAsync(banco, puntoA, alContado: true, precio: 100m);
            var ncA = await NotaOkAsync(banco, puntoA, facturaA, NotaTipo.Credito, 100m);

            // El otro suscriptor no puede corregir una factura ajena, ni diciendo que es de su empresa ni de la del primero
            foreach (var empresaQueDice in new[] { EmpresaB, EmpresaA })
            {
                var intento = new EmitirNotaInput
                {
                    IdEmpresa = empresaQueDice, Tipo = NotaTipo.Credito, IdFacturaOrigen = facturaA, IdPuntoEmision = puntoB.IdPunto,
                    FechaEmision = Hoy.ToDateTime(TimeOnly.MinValue), Motivo = "Intento ajeno", Usuario = "pruebas",
                    Receptor = new DatosDelAdquirente(Nombre: "Intruso"),
                    LineasCredito = { new LineaDeCreditoInput(1, 1m, 10m) }
                };
                Assert.Contains("no existe", Assert.Single(await NotaRechazadaAsync(banco, TenantB, EmpresaB, intento)));
            }

            // Ni aplicar el saldo a favor de una nota ajena
            foreach (var empresaQueDice in new[] { EmpresaB, EmpresaA })
            {
                await using var p = banco.Abrir(TenantB, EmpresaB);
                var input = new AplicarNotaInput { IdEmpresa = empresaQueDice, IdNota = ncA.IdNota!.Value, Usuario = "pruebas" };
                input.Aplicaciones.Add(new AplicacionInput { IdFactura = facturaA, Monto = 10m });
                var r = await p.Notas.AplicarSaldoAFavorAsync(input);
                Assert.False(r.Ok);
                Assert.Contains("Nota no encontrada", Assert.Single(r.Errores));
            }

            // Lo suyo se numera desde 1 en su propio CAI, aunque el otro ya haya emitido
            var facturaB = await VentaAsync(banco, puntoB, alContado: true, precio: 50m, tenant: TenantB, empresa: EmpresaB);
            var inputB = await NotaAsync(banco, TenantB, EmpresaB, puntoB, facturaB, NotaTipo.Credito, 50m);
            await using (var p = banco.Abrir(TenantB, EmpresaB))
            {
                var r = await p.Notas.EmitirAsync(inputB);
                Assert.True(r.Ok, string.Join("; ", r.Errores));
                Assert.Equal("712-001-06-00000001", r.NumeroFiscal);
            }

            Assert.Equal(2, await ProximoDelCai(TenantA, caiA.IdCredito));
            Assert.Equal(2, await ProximoDelCai(TenantB, caiB.IdCredito));
            Assert.Equal(1, await Contar(TenantA, "SELECT COUNT(*) FROM dbo.notas WHERE serie = '711-001-06'"));
            Assert.Equal(0, await Contar(TenantB, "SELECT COUNT(*) FROM dbo.notas WHERE serie = '711-001-06'"));
            Assert.Equal(0, await Contar(TenantB, $"SELECT COUNT(*) FROM dbo.nota_detalles WHERE id_nota = {ncA.IdNota}"));
            Assert.Equal(1, await Contar(TenantA, $"SELECT COUNT(*) FROM dbo.nota_detalles WHERE id_nota = {ncA.IdNota}"));
            Assert.Equal(100m, await Monto(TenantA, $"SELECT saldo_favor FROM dbo.notas WHERE id_nota = {ncA.IdNota}"));
        }

        [FactSqlServer]
        public async Task Dos_notas_a_la_vez_sobre_la_misma_factura_no_acreditan_mas_de_lo_facturado()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "713");
            var cai = await RegistrarCaiDeNotasAsync(banco, TenantA, EmpresaA, punto);
            var idFactura = await VentaAsync(banco, punto, alContado: false, precio: 100m);

            var primera = await NotaAsync(banco, TenantA, EmpresaA, punto, idFactura, NotaTipo.Credito, 60m);
            var segunda = await NotaAsync(banco, TenantA, EmpresaA, punto, idFactura, NotaTipo.Credito, 60m);

            async Task<EmitirNotaResult> Emitir(EmitirNotaInput input)
            {
                await using var p = banco.Abrir(TenantA, EmpresaA);
                return await p.Notas.EmitirAsync(input);
            }

            var resultados = await Task.WhenAll(Emitir(primera), Emitir(segunda));

            Assert.Single(resultados, r => r.Ok);
            var rechazada = Assert.Single(resultados, r => !r.Ok);
            Assert.Contains("supera lo que queda por acreditar", Assert.Single(rechazada.Errores));
            Assert.Equal(60m, await Monto(TenantA, $"SELECT SUM(monto) FROM dbo.notas WHERE id_factura_origen = {idFactura}"));
            Assert.Equal(40m, await SaldoDeFacturaAsync(idFactura));
            Assert.Equal(2, await ProximoDelCai(TenantA, cai.IdCredito));
        }

        // ── Las pantallas ───────────────────────────────────────────────────

        private static T ConSesion<T>(T pagina, Peticion p) where T : PageModel
        {
            var http = SesionFalsa.Contexto("empresa_user", EmpresaA.ToString(), idTenant: TenantA);
            pagina.PageContext = new PageContext { HttpContext = http };
            pagina.TempData = new TempDataDictionary(http, new SinTempData());
            return pagina;
        }

        private static string ErroresDe(PageModel pagina)
            => string.Join(" ", pagina.ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage));

        [FactSqlServer]
        public async Task Las_pantallas_de_notas_eligen_la_factura_emiten_muestran_y_aplican_el_saldo_a_favor()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "714");
            await RegistrarCaiDeNotasAsync(banco, TenantA, EmpresaA, punto);
            var contado = await VentaAsync(banco, punto, alContado: true, precio: 100m);
            var primera = await VentaAsync(banco, punto, alContado: false, precio: 80m);
            var segunda = await VentaAsync(banco, punto, alContado: false, precio: 200m);

            int idLinea;
            await using (var p = banco.Abrir(TenantA, EmpresaA))
                idLinea = await p.Db.FacturaDetalles.Where(d => d.IdFactura == contado).Select(d => d.IdFacturaDetalle).FirstAsync();

            // Nueva nota de crédito: con la factura elegida, la pantalla trae sus líneas, el punto de emisión y a quien se la recibe
            int idNota;
            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var pagina = ConSesion(new CrearNotaPagina(p.Db, p.Notas, p.Fiscal) { Tipo = NotaTipo.Credito, IdFactura = contado }, p);
                Assert.IsType<PageResult>(await pagina.OnGetAsync());
                Assert.Equal(contado, pagina.Factura!.Id);
                Assert.Single(pagina.Factura.Lineas);
                Assert.Equal(punto.IdPunto, Assert.Single(pagina.Puntos).IdPuntoEmision);
                Assert.Equal(punto.IdPunto, pagina.Input.IdPuntoEmision);
                Assert.Equal("CONSUMIDOR FINAL", pagina.Input.ReceptorNombre);   // lo que la factura dice de quien compró
                Assert.Null(pagina.FaltaParaEmitir);

                // Sin motivo no se emite y la pantalla vuelve con lo escrito
                pagina.Input.Credito.Add(new CrearNotaPagina.CreditoLineaInput { IdFacturaDetalle = idLinea, Cantidad = 1m });
                var rechazo = await pagina.OnPostAsync();
                Assert.IsType<PageResult>(rechazo);
                Assert.Contains("motivo", ErroresDe(pagina));
                Assert.Single(pagina.Input.Credito);
            }
            Assert.Equal(0, await Contar(TenantA, $"SELECT COUNT(*) FROM dbo.notas WHERE id_factura_origen = {contado}"));

            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var pagina = ConSesion(new CrearNotaPagina(p.Db, p.Notas, p.Fiscal) { Tipo = NotaTipo.Credito, IdFactura = contado }, p);
                pagina.Input.IdPuntoEmision = punto.IdPunto;
                pagina.Input.Motivo = "Devolución de la mercadería";
                pagina.Input.ReceptorNombre = "CONSUMIDOR FINAL";
                pagina.Input.Credito.Add(new CrearNotaPagina.CreditoLineaInput { IdFacturaDetalle = idLinea, Cantidad = 1m });

                var redirige = Assert.IsType<RedirectToPageResult>(await pagina.OnPostAsync());
                Assert.Equal("Details", redirige.PageName);
                idNota = (int)redirige.RouteValues!["id"]!;
                Assert.Contains("a favor", Convert.ToString(pagina.TempData["NotasMessage"]));
            }

            // El detalle de la nota
            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var detalle = ConSesion(new DetalleDeNotaPagina(p.Db), p);
                Assert.IsType<PageResult>(await detalle.OnGetAsync(idNota));
                Assert.Equal(100m, detalle.Nota!.SaldoFavor);
                Assert.Equal("714-001-06-00000001", detalle.Nota.NumeroFiscal);
                Assert.Single(detalle.Nota.Detalle);
                Assert.Empty(detalle.Aplicaciones);
            }

            // Aplicar el saldo a favor: la tabla trae las facturas pendientes del cliente (no la venta al contado ya cobrada)
            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var pagina = ConSesion(new AplicarNotaPagina(p.Db, p.Notas), p);
                Assert.IsType<PageResult>(await pagina.OnGetAsync(idNota));
                Assert.Equal(new[] { primera, segunda }.Order(), pagina.FacturasPendientes.Select(f => f.IdFactura).Order());
            }

            // Más que el saldo: se rechaza y la tabla vuelve con lo que se había capturado
            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var pagina = ConSesion(new AplicarNotaPagina(p.Db, p.Notas), p);
                pagina.Aplicaciones = new()
                {
                    new AplicarNotaPagina.AplicacionItem { IdFactura = primera, Monto = 60m, Marcada = true },
                    new AplicarNotaPagina.AplicacionItem { IdFactura = segunda, Monto = 50m, Marcada = true }
                };

                Assert.IsType<PageResult>(await pagina.OnPostAsync(idNota));
                Assert.Contains("supera el saldo a favor", ErroresDe(pagina));
                Assert.Equal(60m, pagina.Capturado(primera).Monto);
                Assert.Equal(50m, pagina.Capturado(segunda).Monto);
                Assert.True(pagina.Capturado(primera).Marcada);
            }

            // Sin ningún monto
            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var pagina = ConSesion(new AplicarNotaPagina(p.Db, p.Notas), p);
                pagina.Aplicaciones = new() { new AplicarNotaPagina.AplicacionItem { IdFactura = primera, Monto = 0m } };

                Assert.IsType<PageResult>(await pagina.OnPostAsync(idNota));
                Assert.Contains("al menos una aplicación", ErroresDe(pagina));
            }

            // Lo correcto: 60 y 40 agotan el saldo
            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var pagina = ConSesion(new AplicarNotaPagina(p.Db, p.Notas), p);
                pagina.Aplicaciones = new()
                {
                    new AplicarNotaPagina.AplicacionItem { IdFactura = primera, Monto = 60m, Marcada = true },
                    new AplicarNotaPagina.AplicacionItem { IdFactura = segunda, Monto = 40m, Marcada = true }
                };

                var redirige = Assert.IsType<RedirectToPageResult>(await pagina.OnPostAsync(idNota));
                Assert.Equal("Details", redirige.PageName);
            }
            Assert.Equal(20m, await SaldoDeFacturaAsync(primera));
            Assert.Equal(160m, await SaldoDeFacturaAsync(segunda));
            Assert.Equal(0m, await Monto(TenantA, $"SELECT saldo_favor FROM dbo.notas WHERE id_nota = {idNota}"));

            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var detalle = ConSesion(new DetalleDeNotaPagina(p.Db), p);
                Assert.IsType<PageResult>(await detalle.OnGetAsync(idNota));
                Assert.Equal(2, detalle.Aplicaciones.Count);
                Assert.Equal(100m, detalle.Aplicaciones.Sum(a => a.Monto));
            }

            // Sin saldo a favor ya no hay nada que aplicar
            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var pagina = ConSesion(new AplicarNotaPagina(p.Db, p.Notas), p);
                Assert.IsType<RedirectToPageResult>(await pagina.OnGetAsync(idNota));
            }
        }
    }
}
