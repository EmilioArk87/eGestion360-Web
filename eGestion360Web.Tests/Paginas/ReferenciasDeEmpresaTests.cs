using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using eGestion360Web.Data;
using eGestion360Web.Models.Catalogos;
using eGestion360Web.Models.Facturacion;
using eGestion360Web.Models.Flota;
using eGestion360Web.Services.Facturacion;
using eGestion360Web.Services.Personas;
using eGestion360Web.Tests.Infra;
using Flota = eGestion360Web.Pages.Flota;
using Clientes = eGestion360Web.Pages.Catalogos.Clientes;

namespace eGestion360Web.Tests.Paginas
{
    /// <summary>
    /// F1.10a: un formulario solo puede referirse a registros de la empresa en sesión. La base impide cruzar de suscriptor, pero no de una
    /// empresa a otra del mismo suscriptor: eso lo comprueba cada pantalla.
    /// </summary>
    public class ReferenciasDeEmpresaTests : IDisposable
    {
        private sealed class TempDataEnMemoria : ITempDataProvider
        {
            public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
            public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
        }

        private sealed record Registros(int Tipo, int Ruta, int Taller, int Categoria, int Vehiculo, int Conductor, int Condicion, int Producto, int Cliente);

        private static readonly DateTime Ahora = new(2026, 9, 30, 12, 0, 0, DateTimeKind.Utc);
        private static readonly DateOnly Dia = new(2026, 9, 30);

        private readonly BaseDeDatosDePrueba _bd = new();
        private readonly Registros _propios;
        private readonly Registros _ajenos;   // de otra empresa del MISMO suscriptor

        public ReferenciasDeEmpresaTests()
        {
            _propios = Sembrar(DatosBase.EmpresaA, "P");
            _ajenos = Sembrar(DatosBase.EmpresaA2, "A");
        }

        public void Dispose() => _bd.Dispose();

        // ── Armado ──────────────────────────────────────────────────────────

        private Registros Sembrar(int empresa, string marca)
        {
            using var db = _bd.Crear();
            var tipo = new TipoVehiculo { IdEmpresa = empresa, Codigo = "T" + marca, Nombre = "Tipo " + marca, CreadoPor = "pruebas", FechaCreacion = Ahora };
            var ruta = new Ruta { IdEmpresa = empresa, Codigo = "R" + marca, Nombre = "Ruta " + marca, CreadoPor = "pruebas", FechaCreacion = Ahora };
            var taller = new Taller { IdEmpresa = empresa, Codigo = "L" + marca, Nombre = "Taller " + marca, CreadoPor = "pruebas", FechaCreacion = Ahora };
            var categoria = new CategoriaRepuesto { IdEmpresa = empresa, Nombre = "Categoría " + marca, CreadoPor = "pruebas", FechaCreacion = Ahora };
            db.AddRange(tipo, ruta, taller, categoria);
            db.SaveChanges();
            var vehiculo = new Vehiculo { IdEmpresa = empresa, IdTipoVehiculo = tipo.IdTipoVehiculo, Placa = "PL-" + marca, CreadoPor = "pruebas", FechaCreacion = Ahora };
            var condicion = new CondicionPago { IdEmpresa = empresa, Codigo = "C" + marca, Nombre = "Condición " + marca, Tipo = "credito", CreadoPor = "pruebas", FechaCreacion = Ahora };
            var producto = new ProductoServicio { IdEmpresa = empresa, Codigo = "S" + marca, Descripcion = "Producto " + marca, Tipo = "servicio", CreadoPor = "pruebas", FechaCreacion = Ahora };
            var cliente = new Cliente { IdEmpresa = empresa, Codigo = "CL" + marca, RazonSocial = "Cliente " + marca, Tipo = "juridica", CreadoPor = "pruebas", FechaCreacion = Ahora };
            db.AddRange(vehiculo, condicion, producto, cliente);
            db.SaveChanges();
            var conductor = PersonasDePrueba.Insertar(db, empresa, "Conductor", marca, codigoInterno: "E" + marca, cargo: "CONDUCTOR").IdPersona;
            return new Registros(tipo.IdTipoVehiculo, ruta.IdRuta, taller.IdTaller, categoria.IdCategoriaRepuesto, vehiculo.IdVehiculo, conductor,
                condicion.IdCondicionPago, producto.IdProducto, cliente.IdCliente);
        }

        private static IPersonaConsultaService Consulta(ApplicationDbContext db) => new PersonaConsultaService(db, Options.Create(new PersonaValidacionOptions()), TimeProvider.System);

        private ApplicationDbContext Db() => _bd.CrearComo(DatosBase.TenantA);

        private static T En<T>(T pagina) where T : PageModel
        {
            var http = SesionFalsa.Contexto("empresa_user", DatosBase.EmpresaA.ToString(), idTenant: DatosBase.TenantA);
            pagina.PageContext = new PageContext { HttpContext = http };
            pagina.PageContext.ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), pagina.PageContext.ModelState);
            pagina.TempData = new TempDataDictionary(http, new TempDataEnMemoria());
            return pagina;
        }

        private int Contar<T>() where T : class
        {
            using var db = _bd.Crear();
            return db.Set<T>().IgnoreQueryFilters().Count();
        }

        private static void Rechazado(IActionResult resultado, PageModel pagina, string campo)
        {
            Assert.IsType<PageResult>(resultado);
            Assert.True(pagina.ModelState.TryGetValue(campo, out var estado) && estado.Errors.Count > 0,
                $"Se esperaba un error en {campo}; errores: {string.Join(", ", pagina.ModelState.Where(e => e.Value!.Errors.Count > 0).Select(e => e.Key))}");
        }

        private static void Aceptado(IActionResult resultado, PageModel pagina)
            => Assert.True(resultado is RedirectToPageResult,
                "Se esperaba que guardara; errores: " + string.Join(" | ", pagina.ModelState.SelectMany(e => e.Value!.Errors).Select(e => e.ErrorMessage)));

        private int Elegir(bool ajeno, Func<Registros, int> cual) => cual(ajeno ? _ajenos : _propios);

        // ── Vehículos ───────────────────────────────────────────────────────

        [Theory]
        [InlineData(null)]
        [InlineData("Vehiculo.IdTipoVehiculo")]
        [InlineData("Vehiculo.IdRuta")]
        public async Task Alta_de_vehiculo(string? campoAjeno)
        {
            var antes = Contar<Vehiculo>();
            using var db = Db();
            var pagina = En(new Flota.Catalogos.Vehiculos.CreateModel(db));
            pagina.Vehiculo = new Vehiculo
            {
                Placa = "NUEVA-1",
                IdTipoVehiculo = Elegir(campoAjeno == "Vehiculo.IdTipoVehiculo", r => r.Tipo),
                IdRuta = Elegir(campoAjeno == "Vehiculo.IdRuta", r => r.Ruta),
            };

            var resultado = await pagina.OnPostAsync();

            if (campoAjeno == null) Aceptado(resultado, pagina); else Rechazado(resultado, pagina, campoAjeno);
            Assert.Equal(antes + (campoAjeno == null ? 1 : 0), Contar<Vehiculo>());
        }

        [Theory]
        [InlineData(null)]
        [InlineData("Vehiculo.IdTipoVehiculo")]
        [InlineData("Vehiculo.IdRuta")]
        public async Task Edicion_de_vehiculo(string? campoAjeno)
        {
            using var db = Db();
            var pagina = En(new Flota.Catalogos.Vehiculos.EditModel(db));
            pagina.Vehiculo = new Vehiculo
            {
                IdVehiculo = _propios.Vehiculo, Placa = "CAMBIADA",
                IdTipoVehiculo = Elegir(campoAjeno == "Vehiculo.IdTipoVehiculo", r => r.Tipo),
                IdRuta = Elegir(campoAjeno == "Vehiculo.IdRuta", r => r.Ruta),
            };

            var resultado = await pagina.OnPostAsync();

            if (campoAjeno == null) Aceptado(resultado, pagina); else Rechazado(resultado, pagina, campoAjeno);
            using var despues = _bd.Crear();
            var guardado = despues.Vehiculos.AsNoTracking().Single(v => v.IdVehiculo == _propios.Vehiculo);
            Assert.Equal(campoAjeno == null ? "CAMBIADA" : "PL-P", guardado.Placa);
            Assert.Equal(_propios.Tipo, guardado.IdTipoVehiculo);
        }

        // ── Gastos ──────────────────────────────────────────────────────────

        [Theory]
        [InlineData(null)]
        [InlineData("Item.IdVehiculo")]
        [InlineData("Item.IdTaller")]
        public async Task Orden_de_mantenimiento(string? campoAjeno)
        {
            var antes = Contar<OrdenMantenimiento>();
            using var db = Db();
            var pagina = En(new Flota.Gastos.Mantenimiento.CreateModel(db));
            pagina.Item = new OrdenMantenimiento
            {
                NoFactura = "F-1", TipoMantenimiento = "PREVENTIVO", Descripcion = "Cambio", Moneda = "HNL", Fecha = Dia,
                IdVehiculo = Elegir(campoAjeno == "Item.IdVehiculo", r => r.Vehiculo),
                IdTaller = Elegir(campoAjeno == "Item.IdTaller", r => r.Taller),
            };

            var resultado = await pagina.OnPostAsync();

            if (campoAjeno == null) Aceptado(resultado, pagina); else Rechazado(resultado, pagina, campoAjeno);
            Assert.Equal(antes + (campoAjeno == null ? 1 : 0), Contar<OrdenMantenimiento>());
        }

        [Theory]
        [InlineData(null)]
        [InlineData("Item.IdVehiculo")]
        [InlineData("Item.IdCategoriaRepuesto")]
        public async Task Gasto_de_repuesto(string? campoAjeno)
        {
            var antes = Contar<GastoRepuesto>();
            using var db = Db();
            var pagina = En(new Flota.Gastos.Repuestos.CreateModel(db));
            pagina.Item = new GastoRepuesto
            {
                Descripcion = "Filtro", Moneda = "HNL", Fecha = Dia, Cantidad = 1,
                IdVehiculo = Elegir(campoAjeno == "Item.IdVehiculo", r => r.Vehiculo),
                IdCategoriaRepuesto = Elegir(campoAjeno == "Item.IdCategoriaRepuesto", r => r.Categoria),
            };

            var resultado = await pagina.OnPostAsync();

            if (campoAjeno == null) Aceptado(resultado, pagina); else Rechazado(resultado, pagina, campoAjeno);
            Assert.Equal(antes + (campoAjeno == null ? 1 : 0), Contar<GastoRepuesto>());
        }

        [Theory]
        [InlineData(null)]
        [InlineData("Item.IdVehiculo")]
        public async Task Poliza_de_seguro(string? campoAjeno)
        {
            var antes = Contar<PolizaSeguro>();
            using var db = Db();
            var pagina = En(new Flota.Gastos.Seguros.CreateModel(db));
            pagina.Item = new PolizaSeguro
            {
                NoPoliza = "P-1", Aseguradora = "Aseguradora", TipoCobertura = "TOTAL", Moneda = "HNL", FechaInicio = Dia, FechaFin = Dia.AddYears(1),
                IdVehiculo = Elegir(campoAjeno != null, r => r.Vehiculo),
            };

            var resultado = await pagina.OnPostAsync();

            if (campoAjeno == null) Aceptado(resultado, pagina); else Rechazado(resultado, pagina, campoAjeno);
            Assert.Equal(antes + (campoAjeno == null ? 1 : 0), Contar<PolizaSeguro>());
        }

        // ── Operación ───────────────────────────────────────────────────────

        [Theory]
        [InlineData(null)]
        [InlineData("Item.IdVehiculo")]
        [InlineData("Item.IdConductor")]
        public async Task Carga_de_combustible(string? campoAjeno)
        {
            var antes = Contar<CargaCombustible>();
            using var db = Db();
            var pagina = En(new Flota.Operacion.CargasCombustible.CreateModel(db, Consulta(db)));
            pagina.Item = new CargaCombustible
            {
                NoFactura = "C-1", TipoCombustible = "DIESEL", UnidadMedida = "GAL", Moneda = "HNL", Fecha = Dia,
                IdVehiculo = Elegir(campoAjeno == "Item.IdVehiculo", r => r.Vehiculo),
                IdConductor = Elegir(campoAjeno == "Item.IdConductor", r => r.Conductor),
            };

            var resultado = await pagina.OnPostAsync();

            if (campoAjeno == null) Aceptado(resultado, pagina); else Rechazado(resultado, pagina, campoAjeno);
            Assert.Equal(antes + (campoAjeno == null ? 1 : 0), Contar<CargaCombustible>());
        }

        [Theory]
        [InlineData(null)]
        [InlineData("Item.IdVehiculo")]
        [InlineData("Item.IdRuta")]
        [InlineData("Item.IdConductor")]
        public async Task Alta_de_peaje(string? campoAjeno)
        {
            var antes = Contar<Peaje>();
            using var db = Db();
            var pagina = En(new Flota.Operacion.Peajes.CreateModel(db, Consulta(db)));
            pagina.Item = NuevoPeaje(campoAjeno);

            var resultado = await pagina.OnPostAsync();

            if (campoAjeno == null) Aceptado(resultado, pagina); else Rechazado(resultado, pagina, campoAjeno);
            Assert.Equal(antes + (campoAjeno == null ? 1 : 0), Contar<Peaje>());
        }

        [Theory]
        [InlineData(null)]
        [InlineData("Item.IdVehiculo")]
        [InlineData("Item.IdRuta")]
        [InlineData("Item.IdConductor")]
        public async Task Edicion_de_peaje(string? campoAjeno)
        {
            var id = PeajeGuardado();
            using var db = Db();
            var pagina = En(new Flota.Operacion.Peajes.EditModel(db, Consulta(db)));
            pagina.Item = NuevoPeaje(campoAjeno);
            pagina.Item.IdPeaje = id;
            pagina.Item.Monto = 99;

            var resultado = await pagina.OnPostAsync();

            if (campoAjeno == null) Aceptado(resultado, pagina); else Rechazado(resultado, pagina, campoAjeno);
            using var despues = _bd.Crear();
            var guardado = despues.Peajes.AsNoTracking().Single(p => p.IdPeaje == id);
            Assert.Equal(campoAjeno == null ? 99m : 10m, guardado.Monto);
            Assert.Equal(_propios.Vehiculo, guardado.IdVehiculo);
        }

        /// <summary>El historial se sigue pudiendo corregir: quien ya no trabaja en la empresa sigue siendo suyo.</summary>
        [Fact]
        public async Task Un_peaje_de_un_conductor_que_ya_se_dio_de_baja_se_puede_corregir()
        {
            int retirado;
            using (var siembra = _bd.Crear())
                retirado = PersonasDePrueba.Insertar(siembra, DatosBase.EmpresaA, "Quien", "Salio", codigoInterno: "E-9", cargo: "CONDUCTOR", vigente: false).IdPersona;
            var id = PeajeGuardado();
            using var db = Db();
            var pagina = En(new Flota.Operacion.Peajes.EditModel(db, Consulta(db)));
            pagina.Item = NuevoPeaje(null);
            (pagina.Item.IdPeaje, pagina.Item.IdConductor) = (id, retirado);

            Aceptado(await pagina.OnPostAsync(), pagina);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("Item.IdVehiculo")]
        [InlineData("Item.IdPersona")]
        public async Task Salario_diario(string? campoAjeno)
        {
            var antes = Contar<SalarioDiario>();
            using var db = Db();
            var pagina = En(new Flota.Operacion.SalariosDiarios.CreateModel(db, Consulta(db)));
            pagina.Item = new SalarioDiario
            {
                Cargo = "CONDUCTOR", Moneda = "HNL", Fecha = Dia,
                IdVehiculo = Elegir(campoAjeno == "Item.IdVehiculo", r => r.Vehiculo),
                IdPersona = Elegir(campoAjeno == "Item.IdPersona", r => r.Conductor),
            };

            var resultado = await pagina.OnPostAsync();

            if (campoAjeno == null) Aceptado(resultado, pagina); else Rechazado(resultado, pagina, campoAjeno);
            Assert.Equal(antes + (campoAjeno == null ? 1 : 0), Contar<SalarioDiario>());
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Salida_de_un_vehiculo(bool conductorAjeno)
        {
            using var db = Db();
            var pagina = En(new Flota.Operacion.ControlSalidas.IndexModel(db, Consulta(db)));
            (pagina.IdVehiculoSalida, pagina.OdometroSalida, pagina.IdConductorSalida) = (_propios.Vehiculo, 100, Elegir(conductorAjeno, r => r.Conductor));

            await pagina.OnPostSalidaAsync();

            Assert.Equal(conductorAjeno ? 0 : 1, Contar<ControlSalida>());
            Assert.Equal(conductorAjeno, pagina.TempData.ContainsKey("Error"));
        }

        // ── Clientes y facturación ──────────────────────────────────────────

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Alta_de_cliente_con_condicion_de_pago(bool ajena)
        {
            var antes = Contar<Cliente>();
            using var db = Db();
            var pagina = En(new Clientes.CreateModel(db, null!, Consulta(db)));
            pagina.Cliente = new Cliente { Codigo = "NUEVO", RazonSocial = "Nuevo", Tipo = "juridica", IdCondicionPagoDefault = Elegir(ajena, r => r.Condicion) };

            var resultado = await pagina.OnPostAsync();

            if (ajena) Rechazado(resultado, pagina, "Cliente.IdCondicionPagoDefault"); else Aceptado(resultado, pagina);
            Assert.Equal(antes + (ajena ? 0 : 1), Contar<Cliente>());
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Edicion_de_cliente_con_condicion_de_pago(bool ajena)
        {
            using var db = Db();
            var pagina = En(new Clientes.EditModel(db, null!));
            pagina.Cliente = new Cliente { Codigo = "CLP", RazonSocial = "Cliente P", Tipo = "juridica", Activo = true, IdCondicionPagoDefault = Elegir(ajena, r => r.Condicion) };

            var resultado = await pagina.OnPostAsync(_propios.Cliente);

            if (ajena) Rechazado(resultado, pagina, "Cliente.IdCondicionPagoDefault"); else Aceptado(resultado, pagina);
            using var despues = _bd.Crear();
            Assert.Equal(ajena ? (int?)null : _propios.Condicion, despues.Clientes.AsNoTracking().Single(c => c.IdCliente == _propios.Cliente).IdCondicionPagoDefault);
        }

        [Fact]
        public async Task Una_factura_no_admite_el_producto_de_otra_empresa()
        {
            int formaPago, exento;
            using (var siembra = _bd.Crear())
            {
                var forma = new FormaPago { IdEmpresa = DatosBase.EmpresaA, Codigo = "EF", Nombre = "Efectivo", Tipo = "efectivo", CreadoPor = "pruebas", FechaCreacion = Ahora };
                // Sin los datos del emisor la emisión se detiene antes de mirar las líneas, y cada línea dice su impuesto.
                var emisor = new FiscalDatosEmisor { IdEmpresa = DatosBase.EmpresaA, Rtn = "08011999123456", RazonSocial = "Emisor de ensayo", Direccion = "Centro", CreadoPor = "pruebas", FechaCreacion = Ahora };
                var impuesto = new Impuesto { IdEmpresa = DatosBase.EmpresaA, Codigo = "EXE", Nombre = "Exento", Tipo = "isv", Tasa = 0, Activo = true, VigenteDesde = Ahora, CreadoPor = "pruebas", FechaCreacion = Ahora };
                siembra.AddRange(forma, emisor, impuesto);
                siembra.SaveChanges();
                formaPago = forma.IdFormaPago;
                exento = impuesto.IdImpuesto;
            }
            using var db = Db();
            var servicio = new FacturacionService(db, null!, NullLogger<FacturacionService>.Instance, TimeProvider.System);

            // El punto de emisión solo tiene que venir elegido: las líneas se revisan antes de reservar el número.
            var r = await servicio.EmitirAsync(new EmitirFacturaInput
            {
                IdEmpresa = DatosBase.EmpresaA, IdCliente = _propios.Cliente, IdPuntoEmision = 1, TipoVenta = "contado", IdFormaPago = formaPago, FechaEmision = Ahora,
                Lineas = { new EmitirFacturaLinea { IdProducto = _ajenos.Producto, IdImpuesto = exento, Descripcion = "Colado", Cantidad = 1, PrecioUnitario = 5 } },
            });

            Assert.False(r.Ok);
            Assert.Contains("producto", Assert.Single(r.Errores));
        }

        private Peaje NuevoPeaje(string? campoAjeno) => new()
        {
            Monto = 10, Moneda = "HNL", Fecha = Dia,
            IdVehiculo = Elegir(campoAjeno == "Item.IdVehiculo", r => r.Vehiculo),
            IdRuta = Elegir(campoAjeno == "Item.IdRuta", r => r.Ruta),
            IdConductor = Elegir(campoAjeno == "Item.IdConductor", r => r.Conductor),
        };

        private int PeajeGuardado()
        {
            using var db = _bd.Crear();
            var peaje = NuevoPeaje(null);
            (peaje.IdEmpresa, peaje.CreadoPor, peaje.FechaCreacion) = (DatosBase.EmpresaA, "pruebas", Ahora);
            db.Peajes.Add(peaje);
            db.SaveChanges();
            return peaje.IdPeaje;
        }
    }
}
