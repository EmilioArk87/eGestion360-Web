using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using eGestion360Web.Models.Catalogos;
using eGestion360Web.Services.Facturacion;
using eGestion360Web.Tests.Infra;
using FacturaPagina = eGestion360Web.Pages.Facturacion.CreateModel;

namespace eGestion360Web.Tests.SqlServer.Facturacion
{
    /// <summary>
    /// Lo que la emisión y los cobros rechazan en el servidor aunque la pantalla no lo ofrezca (entrega E4 del plan de catálogos).
    /// Ningún rechazo consume número ni deja documentos.
    /// </summary>
    public partial class NumeracionSqlServerTests
    {
        private async Task<int> NuevoImpuestoAsync(Banco banco, int tenant, int empresa, string codigo, decimal tasa = 15m,
            bool activo = true, bool retencion = false, string tipo = "isv")
        {
            await using var p = banco.Abrir(tenant, empresa);
            var impuesto = new Impuesto
            {
                IdEmpresa = empresa, Codigo = codigo, Nombre = codigo, Tipo = tipo, Tasa = tasa, Activo = activo, EsRetencion = retencion,
                VigenteDesde = new DateTime(2026, 1, 1), CreadoPor = "pruebas", FechaCreacion = DateTime.UtcNow
            };
            p.Db.Impuestos.Add(impuesto);
            await p.Db.SaveChangesAsync();
            return impuesto.IdImpuesto;
        }

        private async Task<int> NuevoProductoAsync(Banco banco, int tenant, int empresa, string codigo, bool activo = true, bool eliminado = false)
        {
            await using var p = banco.Abrir(tenant, empresa);
            var producto = new ProductoServicio
            {
                IdEmpresa = empresa, Codigo = codigo, Descripcion = codigo, Tipo = "producto", PrecioDefault = 10m, Activo = activo,
                Eliminado = eliminado, CreadoPor = "pruebas", FechaCreacion = DateTime.UtcNow
            };
            p.Db.ProductosServicios.Add(producto);
            await p.Db.SaveChangesAsync();
            return producto.IdProducto;
        }

        private async Task<int> NuevaFormaAsync(Banco banco, int tenant, int empresa, string codigo, bool activo = true)
        {
            await using var p = banco.Abrir(tenant, empresa);
            var forma = new FormaPago { IdEmpresa = empresa, Codigo = codigo, Nombre = codigo, Activo = activo, CreadoPor = "pruebas", FechaCreacion = DateTime.UtcNow };
            p.Db.FormasPago.Add(forma);
            await p.Db.SaveChangesAsync();
            return forma.IdFormaPago;
        }

        private async Task<int> NuevaCondicionAsync(Banco banco, int tenant, int empresa, string codigo, string tipo, int dias, bool activo = true)
        {
            await using var p = banco.Abrir(tenant, empresa);
            var condicion = new CondicionPago { IdEmpresa = empresa, Codigo = codigo, Nombre = codigo, Tipo = tipo, DiasCredito = dias, Activo = activo, CreadoPor = "pruebas", FechaCreacion = DateTime.UtcNow };
            p.Db.CondicionesPago.Add(condicion);
            await p.Db.SaveChangesAsync();
            return condicion.IdCondicionPago;
        }

        /// <summary>Cambia una cosa de una factura válida y exige que ese sea el único motivo del rechazo.</summary>
        private async Task RechazaAsync(Banco banco, EmitirFacturaInput input, string motivo)
            => Assert.Contains(motivo, await RechazoAsync(banco, TenantA, EmpresaA, input));

        [FactSqlServer]
        public async Task Una_linea_sin_impuesto_o_con_uno_que_no_sirve_no_se_emite()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "504");
            var casos = new (int? Impuesto, string Motivo)[]
            {
                (null, "elija el impuesto"),
                (await NuevoImpuestoAsync(banco, TenantA, EmpresaA, "E4-OFF", activo: false), "está desactivado"),
                (await NuevoImpuestoAsync(banco, TenantA, EmpresaA, "E4-RET", retencion: true), "es una retención"),
                (await NuevoImpuestoAsync(banco, TenantA, EmpresaA, "E4-OTRO", tipo: "otro"), "no se puede usar como impuesto"),
                (_bd.Exento[_bd.EmpresaA2], "impuesto no existe"),   // de otra empresa del mismo suscriptor
                (_bd.Exento[EmpresaB], "impuesto no existe"),        // de otro suscriptor
            };

            foreach (var (impuesto, motivo) in casos)
            {
                var input = FacturaContado(EmpresaA, punto);
                input.Lineas[0].IdImpuesto = impuesto;
                await RechazaAsync(banco, input, motivo);
            }

            Assert.Equal(1, await ProximoDelCai(TenantA, punto.IdAutorizacion));
            Assert.Equal(0, await FacturasDe(TenantA, punto));
            Assert.Equal(1, await EmitirAsync(banco, TenantA, EmpresaA, FacturaContado(EmpresaA, punto)));
        }

        [FactSqlServer]
        public async Task Un_producto_ajeno_desactivado_o_eliminado_no_se_factura()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "505");
            var deLaVecina = await NuevoProductoAsync(banco, TenantA, _bd.EmpresaA2, "E4-VECINA");
            var deOtroSuscriptor = await NuevoProductoAsync(banco, TenantB, EmpresaB, "E4-OTRO-T");
            var casos = new (int Producto, string Motivo)[]
            {
                (deLaVecina, "el producto no existe en la empresa"),
                (deOtroSuscriptor, "el producto no existe en la empresa"),
                (await NuevoProductoAsync(banco, TenantA, EmpresaA, "E4-ELIM", eliminado: true), "el producto no existe en la empresa"),
                (await NuevoProductoAsync(banco, TenantA, EmpresaA, "E4-BAJA", activo: false), "el producto E4-BAJA está desactivado"),
                (999_999, "el producto no existe en la empresa"),
            };

            foreach (var (producto, motivo) in casos)
            {
                var input = FacturaContado(EmpresaA, punto);
                input.Lineas[0].IdProducto = producto;
                await RechazaAsync(banco, input, motivo);
            }

            Assert.Equal(1, await ProximoDelCai(TenantA, punto.IdAutorizacion));
            Assert.Equal(0, await Contar(TenantA, $"SELECT COUNT(*) FROM dbo.factura_detalle WHERE id_producto = {deLaVecina}"));

            var bueno = FacturaContado(EmpresaA, punto);
            bueno.Lineas[0].IdProducto = await NuevoProductoAsync(banco, TenantA, EmpresaA, "E4-BUENO");
            Assert.Equal(1, await EmitirAsync(banco, TenantA, EmpresaA, bueno));
        }

        [FactSqlServer]
        public async Task Los_errores_de_varias_lineas_se_dicen_juntos()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "506");
            var input = FacturaContado(EmpresaA, punto);
            input.Lineas[0].IdImpuesto = null;
            input.Lineas.Add(new EmitirFacturaLinea { Descripcion = "Otra", Cantidad = 1, PrecioUnitario = 5m, IdProducto = 999_999, IdImpuesto = _bd.Exento[EmpresaA] });

            await using var p = banco.Abrir(TenantA, EmpresaA);
            var r = await p.Facturas.EmitirAsync(input);

            Assert.False(r.Ok);
            Assert.Equal(2, r.Errores.Count);
            Assert.StartsWith("Línea 1: elija el impuesto", r.Errores[0]);
            Assert.StartsWith("Línea 2: el producto no existe", r.Errores[1]);
            Assert.Equal(1, await ProximoDelCai(TenantA, punto.IdAutorizacion));
        }

        [FactSqlServer]
        public async Task No_se_factura_con_formas_ni_condiciones_desactivadas_ni_a_credito_sin_plazo()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "507");

            var contado = FacturaContado(EmpresaA, punto);
            contado.IdFormaPago = await NuevaFormaAsync(banco, TenantA, EmpresaA, "E4-F-OFF", activo: false);
            await RechazaAsync(banco, contado, "La forma de pago «E4-F-OFF» está desactivada.");
            contado.IdFormaPago = _bd.Datos[_bd.EmpresaA2].FormaPago;
            await RechazaAsync(banco, contado, "Forma de pago no existe en la empresa.");

            var casos = new (int Condicion, string Motivo)[]
            {
                (await NuevaCondicionAsync(banco, TenantA, EmpresaA, "E4-C-OFF", "credito_dias", 15, activo: false), "está desactivada"),
                (await NuevaCondicionAsync(banco, TenantA, EmpresaA, "E4-C-CONT", "contado", 0), "no tiene días de plazo"),
                (await NuevaCondicionAsync(banco, TenantA, EmpresaA, "E4-C-CERO", "credito_dias", 0), "no tiene días de plazo"),
                (_bd.Datos[_bd.EmpresaA2].Condicion, "no existe en la empresa"),
            };
            foreach (var (condicion, motivo) in casos)
            {
                var credito = FacturaCredito(EmpresaA, punto);
                credito.IdCondicionPago = condicion;
                await RechazaAsync(banco, credito, motivo);
            }

            Assert.Equal(1, await ProximoDelCai(TenantA, punto.IdAutorizacion));
            Assert.Equal(0, await FacturasDe(TenantA, punto));
        }

        [FactSqlServer]
        public async Task Un_cobro_con_una_forma_de_pago_desactivada_no_se_registra()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "508");
            int idFactura;
            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var r = await p.Facturas.EmitirAsync(FacturaCredito(EmpresaA, punto, precio: 70m));
                Assert.True(r.Ok, string.Join("; ", r.Errores));
                idFactura = r.IdFactura!.Value;
            }

            var pago = Pago(EmpresaA, "RC-E4", 70m, (idFactura, 70m));
            pago.IdFormaPago = await NuevaFormaAsync(banco, TenantA, EmpresaA, "E4-COBRO-OFF", activo: false);
            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var r = await p.Pagos.RegistrarPagoAsync(pago);
                Assert.False(r.Ok);
                Assert.Equal("La forma de pago «E4-COBRO-OFF» está desactivada.", Assert.Single(r.Errores));
            }

            Assert.Equal(0, await Series(TenantA, EmpresaA, "recibo", "RC-E4"));
            Assert.Equal(70m, await Monto(TenantA, $"SELECT saldo_pendiente FROM dbo.facturas WHERE id_factura = {idFactura}"));
        }

        [FactSqlServer]
        public async Task Nueva_factura_rechaza_un_precio_en_blanco_sin_emitir_y_conserva_lo_escrito()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "509");
            // Lo que no se acepta tampoco se ofrece al volver a la pantalla.
            var impuestoApagado = await NuevoImpuestoAsync(banco, TenantA, EmpresaA, "E4-LISTA-OFF", activo: false);
            var retencion = await NuevoImpuestoAsync(banco, TenantA, EmpresaA, "E4-LISTA-RET", retencion: true);
            var deContado = await NuevaCondicionAsync(banco, TenantA, EmpresaA, "E4-LISTA-CONT", "contado", 0);
            var aPlazo = await NuevaCondicionAsync(banco, TenantA, EmpresaA, "E4-LISTA-30", "credito_dias", 30);
            await using var p = banco.Abrir(TenantA, EmpresaA);
            var http = SesionFalsa.Contexto("empresa_user", EmpresaA.ToString(), idTenant: TenantA);
            var pagina = new FacturaPagina(p.Db, p.Facturas, p.Fiscal)
            {
                PageContext = new PageContext
                {
                    HttpContext = http,
                    ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary())
                },
                TempData = new TempDataDictionary(http, new SinTempData()),
                Input = new FacturaPagina.FacturaInput
                {
                    IdCliente = _bd.Datos[EmpresaA].Cliente, IdFormaPago = _bd.Datos[EmpresaA].FormaPago, IdPuntoEmision = punto.IdPunto,
                    Lineas = { new FacturaPagina.LineaInput { Descripcion = "Sin precio", Cantidad = 2, PrecioUnitario = null, IdImpuesto = _bd.Exento[EmpresaA] } }
                }
            };

            Assert.IsType<PageResult>(await pagina.OnPostAsync());

            Assert.Equal("Línea 1: escriba el precio.", Assert.Single(pagina.ModelState.Values.SelectMany(v => v.Errors)).ErrorMessage);
            Assert.Equal(("Sin precio", 2m), (pagina.Input.Lineas[0].Descripcion, pagina.Input.Lineas[0].Cantidad));
            Assert.Equal(1, await ProximoDelCai(TenantA, punto.IdAutorizacion));
            Assert.Equal(0, await FacturasDe(TenantA, punto));

            List<string> Ofrecidos(string lista) => ((SelectList)pagina.ViewData[lista]!).Select(o => o.Value).ToList();
            Assert.Contains(_bd.Exento[EmpresaA].ToString(), Ofrecidos("Impuestos"));
            Assert.DoesNotContain(impuestoApagado.ToString(), Ofrecidos("Impuestos"));
            Assert.DoesNotContain(retencion.ToString(), Ofrecidos("Impuestos"));
            Assert.Contains(aPlazo.ToString(), Ofrecidos("CondicionesPago"));
            Assert.DoesNotContain(deContado.ToString(), Ofrecidos("CondicionesPago"));
        }
    }
}
