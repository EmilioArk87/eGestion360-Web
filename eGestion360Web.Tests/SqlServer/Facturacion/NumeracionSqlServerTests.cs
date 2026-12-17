using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using eGestion360Web.Data;
using eGestion360Web.Models;
using eGestion360Web.Models.Catalogos;
using eGestion360Web.Models.Eventos;
using eGestion360Web.Models.Facturacion;
using eGestion360Web.Models.Plataforma;
using eGestion360Web.Services;
using eGestion360Web.Services.Eventos;
using eGestion360Web.Services.Facturacion;
using eGestion360Web.Services.Tenancy;
using eGestion360Web.Tests.Infra;
using eGestion360Web.Tests.SqlServer.Rls;
using static eGestion360Web.Tests.SqlServer.Rls.EntornoRlsReal;

namespace eGestion360Web.Tests.SqlServer.Facturacion
{
    /// <summary>
    /// Base propia de las pruebas de numeración: el esquema de EF con la política RLS encendida (scripts 036 y 037), dos tenants y,
    /// por cada empresa, un cliente, una forma de pago y una condición de crédito. Es aparte de <see cref="BaseRlsReal"/> para que los
    /// eventos pendientes y las secuencias de estas pruebas no se mezclen con las de las demás.
    /// </summary>
    public sealed class BaseNumeracion : IAsyncLifetime
    {
        public const int TenantA = DatosBase.TenantA;
        public const int TenantB = DatosBase.TenantB;
        public const int EmpresaA = 1;    // la primera empresa que arma EntornoRlsReal: del tenant A
        public const int EmpresaB = 2;    // la segunda: del tenant B

        public Entorno? Entorno { get; private set; }

        /// <summary>Otra empresa del MISMO tenant que <see cref="EmpresaA"/>; se crea al armar la base.</summary>
        public int EmpresaA2 { get; private set; }

        public Dictionary<int, (int Cliente, int FormaPago, int Condicion)> Datos { get; } = new();

        /// <summary>El impuesto exento de cada empresa que lo tiene sembrado: toda línea de factura exige uno.</summary>
        public Dictionary<int, int> Exento { get; } = new();

        /// <summary>
        /// Se siembra en las empresas que facturan. Las demás nacen sin impuestos para poder probar «Cargar valores sugeridos»,
        /// que no repite un tratamiento que la empresa ya tenga.
        /// </summary>
        public async Task SembrarExentoAsync(int tenant, int empresa)
        {
            await using var db = ContextoDe(tenant);
            var impuesto = new Impuesto
            {
                IdEmpresa = empresa, IdTenant = tenant, Codigo = "SEM-EXE", Nombre = "Exento de ensayo", Tipo = "isv", Tasa = 0m,
                VigenteDesde = new DateTime(2026, 1, 1), CreadoPor = "pruebas", FechaCreacion = DateTime.UtcNow
            };
            db.Impuestos.Add(impuesto);
            await db.SaveChangesAsync();
            Exento[empresa] = impuesto.IdImpuesto;
        }

        public async Task InitializeAsync()
        {
            if (ServidorSqlDePrueba.MotivoParaOmitir != null) return;
            Entorno = await PrepararAsync();

            // Las filas que EntornoRlsReal fabrica para probar la política apuntan a empresas, puntos y facturas cualesquiera: en las
            // tablas fiscales chocarían con las que crean estas pruebas, y una línea o una nota sembradas con el número de una factura
            // que emite una prueba se sumarían a las de esa factura (depende de cuántas facturas se hayan emitido antes).
            foreach (var tenant in new[] { TenantA, TenantB })
                foreach (var tabla in new[]
                {
                    "nota_aplicaciones", "nota_detalles", "notas", "factura_detalle",
                    "fiscal_numeros_anulados", "fiscal_autorizaciones", "fiscal_puntos_emision", "fiscal_establecimientos", "fiscal_datos_emisor"
                })
                    await ConContexto(Entorno.Cadena, tenant, "tenant", $"DELETE FROM dbo.{tabla}");

            var ahora = DateTime.UtcNow;
            await using (var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(Entorno.Cadena).Options))
            {
                db.Tenants.Add(new Tenant { UidPublico = Guid.NewGuid(), Codigo = "N_A", Nombre = "Tenant A", Tipo = TipoTenant.Interno, Estado = EstadoTenant.Activo, FechaEstado = ahora, CreadoPor = "pruebas", FechaCreacion = ahora });
                await db.SaveChangesAsync();
                db.Tenants.Add(new Tenant { UidPublico = Guid.NewGuid(), Codigo = "N_B", Nombre = "Tenant B", Tipo = TipoTenant.Cliente, Estado = EstadoTenant.Activo, FechaEstado = ahora, CreadoPor = "pruebas", FechaCreacion = ahora });
                await db.SaveChangesAsync();
            }

            await using (var db = ContextoDe(TenantA))
            {
                var empresa = new Empresa
                {
                    IdTenant = TenantA, Codigo = "N_A2", RazonSocial = "Empresa A2 de numeración", PaisIso = "HN", MonedaIso = "HNL",
                    ZonaHoraria = "America/Tegucigalpa", FechaActivacion = ahora, CreadoPor = "pruebas", FechaCreacion = ahora
                };
                db.Empresas.Add(empresa);
                await db.SaveChangesAsync();
                EmpresaA2 = empresa.IdEmpresa;
            }

            await SembrarAsync(TenantA, EmpresaA);
            await SembrarAsync(TenantA, EmpresaA2);
            await SembrarAsync(TenantB, EmpresaB);
        }

        public async Task DisposeAsync()
        {
            if (Entorno != null) await ServidorSqlDePrueba.BorrarBaseAsync(Entorno.Base);
        }

        private ApplicationDbContext ContextoDe(int tenant)
        {
            var contexto = new TenantContextFijo { IdTenant = tenant };
            return new ApplicationDbContext(
                new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(Entorno!.Cadena)
                    .AddInterceptors(new ContextoDeSesionInterceptor(contexto)).Options,
                contexto);
        }

        /// <summary>Una empresa nueva del tenant, con sus catálogos pero sin datos del emisor.</summary>
        public async Task<int> CrearEmpresaSinEmisorAsync(int tenant, string codigo)
        {
            int id;
            await using (var db = ContextoDe(tenant))
            {
                var empresa = new Empresa
                {
                    IdTenant = tenant, Codigo = codigo, RazonSocial = "Empresa " + codigo, PaisIso = "HN", MonedaIso = "HNL",
                    ZonaHoraria = "America/Tegucigalpa", FechaActivacion = DateTime.UtcNow, CreadoPor = "pruebas", FechaCreacion = DateTime.UtcNow
                };
                db.Empresas.Add(empresa);
                await db.SaveChangesAsync();
                id = empresa.IdEmpresa;
            }
            await SembrarAsync(tenant, id, conEmisor: false);
            return id;
        }

        private async Task SembrarAsync(int tenant, int empresa, bool conEmisor = true)
        {
            var ahora = DateTime.UtcNow;
            await using var db = ContextoDe(tenant);
            var cliente = new Cliente { IdEmpresa = empresa, IdTenant = tenant, Codigo = "C-NUM", RazonSocial = "Cliente de numeración", CreadoPor = "pruebas", FechaCreacion = ahora };
            var forma = new FormaPago { IdEmpresa = empresa, IdTenant = tenant, Codigo = "EFE", Nombre = "Efectivo", CreadoPor = "pruebas", FechaCreacion = ahora };
            var condicion = new CondicionPago { IdEmpresa = empresa, IdTenant = tenant, Codigo = "C30", Nombre = "Crédito a 30 días", Tipo = "credito", DiasCredito = 30, CreadoPor = "pruebas", FechaCreacion = ahora };
            db.AddRange(cliente, forma, condicion);

            if (conEmisor)
                db.FiscalDatosEmisor.Add(new FiscalDatosEmisor
                {
                    IdEmpresa = empresa, IdTenant = tenant, Rtn = "08011999123456", RazonSocial = "Emisor de ensayo",
                    Direccion = "Barrio El Centro", CreadoPor = "pruebas", FechaCreacion = ahora
                });

            await db.SaveChangesAsync();
            Datos[empresa] = (cliente.IdCliente, forma.IdFormaPago, condicion.IdCondicionPago);
            if (conEmisor) await SembrarExentoAsync(tenant, empresa);
        }
    }

    /// <summary>
    /// La numeración de los documentos contra SQL Server con la política RLS ENCENDIDA y los servicios armados como en Program.cs:
    /// las facturas salen del CAI del punto de emisión (<see cref="ReservaFiscal"/>); las notas y los recibos, de las series libres
    /// (<see cref="ReservaDeCorrelativo"/>). SQLite no sirve aquí: los bloqueos con los que se reserva el número, la fila retenida
    /// hasta el final de la transacción y el aislamiento entre tenants solo existen en SQL Server.
    /// </summary>
    [Trait("Categoria", "SqlServer")]
    public partial class NumeracionSqlServerTests : IClassFixture<BaseNumeracion>
    {
        private const int TenantA = BaseNumeracion.TenantA;
        private const int TenantB = BaseNumeracion.TenantB;
        private const int EmpresaA = BaseNumeracion.EmpresaA;
        private const int EmpresaB = BaseNumeracion.EmpresaB;

        private readonly BaseNumeracion _bd;

        public NumeracionSqlServerTests(BaseNumeracion bd) => _bd = bd;

        private Entorno Entorno => _bd.Entorno ?? throw new InvalidOperationException("Sin servidor de pruebas.");

        // ── Armado ──────────────────────────────────────────────────────────

        /// <summary>Hace fallar el guardado de los eventos del outbox, que es lo último que guardan los servicios antes de confirmar.</summary>
        private sealed class FalloAlGuardarEventos : SaveChangesInterceptor
        {
            public volatile bool Activo;

            public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
                DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
            {
                if (Activo && eventData.Context!.ChangeTracker.Entries<DomainEvent>().Any(e => e.State == EntityState.Added))
                    throw new InvalidOperationException("Fallo simulado al guardar los eventos.");
                return base.SavingChangesAsync(eventData, result, cancellationToken);
            }
        }

        /// <summary>Una petición web: su propio ámbito de servicios, con el tenant y la empresa de la sesión.</summary>
        private sealed class Peticion : IAsyncDisposable
        {
            private readonly AsyncServiceScope _ambito;

            public Peticion(AsyncServiceScope ambito) => _ambito = ambito;

            public ApplicationDbContext Db => _ambito.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            public IFacturacionService Facturas => _ambito.ServiceProvider.GetRequiredService<IFacturacionService>();
            public INotaService Notas => _ambito.ServiceProvider.GetRequiredService<INotaService>();
            public IPagoService Pagos => _ambito.ServiceProvider.GetRequiredService<IPagoService>();
            public IConfiguracionFiscalService Fiscal => _ambito.ServiceProvider.GetRequiredService<IConfiguracionFiscalService>();

            public ValueTask DisposeAsync() => _ambito.DisposeAsync();
        }

        /// <summary>Los servicios de la aplicación registrados como en Program.cs; cada <see cref="Abrir"/> es una petición nueva.</summary>
        private sealed class Banco : IAsyncDisposable
        {
            private readonly ServiceProvider _servicios;

            public FalloAlGuardarEventos Falla { get; } = new();

            public Banco(string cadena, TimeProvider? reloj = null)
            {
                var s = new ServiceCollection();
                s.AddSingleton(reloj ?? TimeProvider.System);
                s.AddLogging();
                s.AddHttpContextAccessor();
                s.AddMemoryCache();
                s.AddScoped<TenantContext>();
                s.AddScoped<ITenantContext>(sp => sp.GetRequiredService<TenantContext>());
                s.AddScoped<IResolvedorDeTenant, ResolvedorDeTenantEf>();
                s.AddScoped<TenantAlGuardarInterceptor>();
                s.AddScoped<ContextoDeSesionInterceptor>();
                s.AddScoped<ApplicationDbContext>(sp => new ApplicationDbContext(
                    new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(cadena)
                        .AddInterceptors(sp.GetRequiredService<TenantAlGuardarInterceptor>(), sp.GetRequiredService<ContextoDeSesionInterceptor>(), Falla).Options,
                    sp.GetRequiredService<ITenantContext>()));
                s.AddScoped<IDomainEventPublisher, DomainEventPublisher>();
                s.AddScoped<IFacturacionService, FacturacionService>();
                s.AddScoped<INotaService, NotaService>();
                s.AddScoped<IPagoService, PagoService>();
                s.AddScoped<IConfiguracionFiscalService, ConfiguracionFiscalService>();
                _servicios = s.BuildServiceProvider();
            }

            public Peticion Abrir(int tenant, int empresa)
            {
                var ambito = _servicios.CreateAsyncScope();
                ambito.ServiceProvider.GetRequiredService<TenantContext>().Fijar(tenant, empresa);
                return new Peticion(ambito);
            }

            public ValueTask DisposeAsync() => _servicios.DisposeAsync();
        }

        /// <summary>Un punto de emisión propio de la prueba: su prefijo es distinto del de las demás y sirve de filtro.</summary>
        private sealed record PuntoDePrueba(int IdPunto, string Prefijo, int IdAutorizacion, string Establecimiento);

        private static DateOnly Hoy => ZonaHorariaHonduras.Hoy(TimeProvider.System);

        /// <summary>
        /// Crea el establecimiento, su punto 001 y un CAI de facturas directamente en la base, para poder armar también los casos
        /// que la pantalla no deja registrar (CAI vencido, por ejemplo).
        /// </summary>
        private async Task<PuntoDePrueba> CrearPuntoAsync(Banco banco, int tenant, int empresa, string establecimiento,
            string modalidad = ModalidadFiscal.Autoimpresor, int rangoInicial = 1, int rangoFinal = 1000, int? proximo = null,
            DateOnly? limite = null, string? cai = null, bool puntoActivo = true, bool conCai = true)
        {
            await using var p = banco.Abrir(tenant, empresa);
            var ahora = DateTime.UtcNow;
            var punto = new FiscalPuntoEmision
            {
                IdEmpresa = empresa, Codigo = "001", Nombre = "Caja 1", Tipo = TipoPuntoEmision.Fijo, Activo = puntoActivo,
                CreadoPor = "pruebas", FechaCreacion = ahora,
                Establecimiento = new FiscalEstablecimiento
                {
                    IdEmpresa = empresa, Codigo = establecimiento, Nombre = "Sucursal " + establecimiento, Direccion = "Centro",
                    Activo = true, CreadoPor = "pruebas", FechaCreacion = ahora
                }
            };
            p.Db.FiscalPuntosEmision.Add(punto);
            await p.Db.SaveChangesAsync();

            var prefijo = NumeracionFiscal.Prefijo(establecimiento, "001", TipoDocumentoFiscal.Factura);
            var id = conCai
                ? await AgregarCaiAsync(banco, tenant, empresa, punto.IdPuntoEmision, modalidad, rangoInicial, rangoFinal, proximo, limite, cai ?? "CAI-" + establecimiento)
                : 0;
            return new PuntoDePrueba(punto.IdPuntoEmision, prefijo, id, establecimiento);
        }

        private async Task<int> AgregarCaiAsync(Banco banco, int tenant, int empresa, int idPunto, string modalidad,
            int rangoInicial, int rangoFinal, int? proximo, DateOnly? limite, string cai, string tipoDocumento = TipoDocumentoFiscal.Factura)
        {
            await using var p = banco.Abrir(tenant, empresa);
            var autorizacion = new FiscalAutorizacion
            {
                IdEmpresa = empresa, IdPuntoEmision = idPunto, TipoDocumento = tipoDocumento, Modalidad = modalidad,
                Cai = cai, RangoInicial = rangoInicial, RangoFinal = rangoFinal, ProximoNumero = proximo ?? rangoInicial,
                FechaLimiteEmision = limite ?? Hoy.AddYears(1), Activa = true, CreadoPor = "pruebas", FechaCreacion = DateTime.UtcNow
            };
            p.Db.FiscalAutorizaciones.Add(autorizacion);
            await p.Db.SaveChangesAsync();
            return autorizacion.IdAutorizacion;
        }

        private EmitirFacturaInput FacturaContado(int empresa, PuntoDePrueba punto, decimal precio = 100m)
        {
            var (cliente, forma, _) = _bd.Datos[empresa];
            return new EmitirFacturaInput
            {
                IdEmpresa = empresa, IdCliente = cliente, TipoVenta = FacturaTipoVenta.Contado, IdFormaPago = forma,
                IdPuntoEmision = punto.IdPunto, FechaEmision = Hoy.ToDateTime(TimeOnly.MinValue), Usuario = "pruebas",
                Lineas = { new EmitirFacturaLinea { Descripcion = "Servicio de ensayo", Cantidad = 1, PrecioUnitario = precio,
                    IdImpuesto = _bd.Exento.TryGetValue(empresa, out var exento) ? exento : null } }
            };
        }

        private EmitirFacturaInput FacturaCredito(int empresa, PuntoDePrueba punto, decimal precio = 100m)
        {
            var input = FacturaContado(empresa, punto, precio);
            input.TipoVenta = FacturaTipoVenta.Credito;
            input.IdFormaPago = null;
            input.IdCondicionPago = _bd.Datos[empresa].Condicion;
            return input;
        }

        /// <summary>Los CAI de las notas de un punto: las notas ya no usan series libres, llevan su propio CAI por punto de emisión.</summary>
        private sealed record CaiDeNotas(int IdCredito, int IdDebito, string PrefijoCredito, string PrefijoDebito);

        private async Task<CaiDeNotas> RegistrarCaiDeNotasAsync(Banco banco, int tenant, int empresa, PuntoDePrueba punto, int rangoFinal = 1000)
        {
            var credito = await AgregarCaiAsync(banco, tenant, empresa, punto.IdPunto, ModalidadFiscal.Autoimpresor, 1, rangoFinal, null, null,
                "CAI-NC-" + punto.Establecimiento, TipoDocumentoFiscal.NotaCredito);
            var debito = await AgregarCaiAsync(banco, tenant, empresa, punto.IdPunto, ModalidadFiscal.Autoimpresor, 1, rangoFinal, null, null,
                "CAI-ND-" + punto.Establecimiento, TipoDocumentoFiscal.NotaDebito);
            return new CaiDeNotas(credito, debito,
                NumeracionFiscal.Prefijo(punto.Establecimiento, "001", TipoDocumentoFiscal.NotaCredito),
                NumeracionFiscal.Prefijo(punto.Establecimiento, "001", TipoDocumentoFiscal.NotaDebito));
        }

        /// <summary>
        /// Una nota por <paramref name="importe"/> sin ISV sobre la factura (de 100, con una sola línea exenta): el crédito toma esa parte
        /// de la línea de la factura y el débito agrega una línea libre.
        /// </summary>
        private async Task<EmitirNotaInput> NotaAsync(Banco banco, int tenant, int empresa, PuntoDePrueba punto, int idFactura, string tipo, decimal importe)
        {
            var input = new EmitirNotaInput
            {
                IdEmpresa = empresa, Tipo = tipo, IdFacturaOrigen = idFactura, IdPuntoEmision = punto.IdPunto,
                FechaEmision = Hoy.ToDateTime(TimeOnly.MinValue), Motivo = "Ajuste de ensayo", Usuario = "pruebas"
            };
            if (tipo == NotaTipo.Credito)
            {
                await using var p = banco.Abrir(tenant, empresa);
                var idLinea = await p.Db.FacturaDetalles.Where(d => d.IdFactura == idFactura).Select(d => d.IdFacturaDetalle).FirstAsync();
                input.Receptor = new DatosDelAdquirente(Nombre: "Receptor de ensayo");
                input.LineasCredito.Add(new LineaDeCreditoInput(idLinea, importe / 100m, importe));
            }
            else
            {
                input.LineasDebito.Add(new LineaDeDebitoInput(null, "Cargo de ensayo", 1m, importe, _bd.Exento[empresa]));
            }
            return input;
        }

        private RegistrarPagoInput Pago(int empresa, string serie, decimal monto, params (int IdFactura, decimal Monto)[] aplicaciones)
        {
            var (cliente, forma, _) = _bd.Datos[empresa];
            var input = new RegistrarPagoInput
            {
                IdEmpresa = empresa, IdCliente = cliente, IdFormaPago = forma, Fecha = DateTime.UtcNow.Date, Monto = monto, Serie = serie, Usuario = "pruebas"
            };
            foreach (var a in aplicaciones) input.Aplicaciones.Add(new AplicacionInput { IdFactura = a.IdFactura, Monto = a.Monto });
            return input;
        }

        /// <summary>Emite una factura como lo haría una petición nueva y devuelve su número; falla la prueba si no se emitió.</summary>
        private async Task<int> EmitirAsync(Banco banco, int tenant, int empresa, EmitirFacturaInput input)
        {
            await using var p = banco.Abrir(tenant, empresa);
            var r = await p.Facturas.EmitirAsync(input);
            Assert.True(r.Ok, string.Join("; ", r.Errores));
            return r.Numero!.Value;
        }

        // ── Lecturas directas con el contexto de sesión del tenant ──────────

        private async Task<int> Contar(int tenant, string sql) => Convert.ToInt32(await ConContexto(Entorno.Cadena, tenant, "tenant", sql));

        private async Task<decimal> Monto(int tenant, string sql) => Convert.ToDecimal(await ConContexto(Entorno.Cadena, tenant, "tenant", sql));

        /// <summary>El próximo número de la serie, o null si la serie no existe.</summary>
        private async Task<int?> Proximo(int tenant, int empresa, string tipo, string serie)
        {
            var valor = await ConContexto(Entorno.Cadena, tenant, "tenant",
                $"SELECT proximo_numero FROM dbo.factura_secuencias WHERE id_empresa = {empresa} AND tipo_documento = '{tipo}' AND serie = '{serie}'");
            return valor is null ? null : Convert.ToInt32(valor);
        }

        /// <summary>El número que sigue de un CAI.</summary>
        private Task<int> ProximoDelCai(int tenant, int idAutorizacion)
            => Contar(tenant, $"SELECT proximo_numero FROM dbo.fiscal_autorizaciones WHERE id_autorizacion = {idAutorizacion}");

        private Task<int> FacturasDe(int tenant, PuntoDePrueba punto)
            => Contar(tenant, $"SELECT COUNT(*) FROM dbo.facturas WHERE serie = '{punto.Prefijo}'");

        /// <summary>Intenta emitir y devuelve el único motivo del rechazo.</summary>
        private static async Task<string> RechazoAsync(Banco banco, int tenant, int empresa, EmitirFacturaInput input)
        {
            await using var p = banco.Abrir(tenant, empresa);
            var r = await p.Facturas.EmitirAsync(input);
            Assert.False(r.Ok);
            return Assert.Single(r.Errores);
        }

        private Task<int> Series(int tenant, int empresa, string tipo, string serie)
            => Contar(tenant, $"SELECT COUNT(*) FROM dbo.factura_secuencias WHERE id_empresa = {empresa} AND tipo_documento = '{tipo}' AND serie = '{serie}'");

        private Task<int> Eventos(int tenant, string tabla, string serie, string tipoEvento)
            => Contar(tenant, $"SELECT COUNT(*) FROM dbo.domain_events e WHERE e.event_type = '{tipoEvento}' AND e.aggregate_id IN (SELECT CAST({(tabla == "pagos" ? "id_pago" : tabla == "notas" ? "id_nota" : "id_factura")} AS NVARCHAR(50)) FROM dbo.{tabla} WHERE serie = '{serie}')");

        private async Task CrearSecuenciaAsync(Banco banco, int tenant, int empresa, string tipo, string serie,
            int proximo = 1, int? rangoFinal = null, string? cai = null, DateTime? limite = null, bool activa = true)
        {
            await using var p = banco.Abrir(tenant, empresa);
            p.Db.FacturaSecuencias.Add(new FacturaSecuencia
            {
                IdEmpresa = empresa, TipoDocumento = tipo, Serie = serie, ProximoNumero = proximo, RangoInicial = 1, RangoFinal = rangoFinal,
                CaiNumero = cai, FechaLimiteEmision = limite, Activo = activa, CreadoPor = "pruebas", FechaCreacion = DateTime.UtcNow
            });
            await p.Db.SaveChangesAsync();
        }

        // ── Pruebas ─────────────────────────────────────────────────────────

        [FactSqlServer]
        public async Task Reservar_sin_transaccion_se_niega_y_no_deja_nada()
        {
            await using var banco = new Banco(Entorno.Cadena);
            await using var p = banco.Abrir(TenantA, EmpresaA);

            var error = await Assert.ThrowsAsync<InvalidOperationException>(
                () => ReservaDeCorrelativo.ReservarAsync(p.Db, EmpresaA, "factura", "F-SINTX", "pruebas", DateTime.UtcNow.Date, TimeProvider.System));

            Assert.Contains("transacción", error.Message);
            Assert.Equal(0, await Series(TenantA, EmpresaA, "factura", "F-SINTX"));
        }

        [FactSqlServer]
        public async Task Las_facturas_de_un_punto_numeran_1_2_3_con_su_cai_y_el_numero_de_16_digitos()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "101", cai: "35BD6A-0001");

            var numeros = new List<int>();
            for (var i = 0; i < 3; i++) numeros.Add(await EmitirAsync(banco, TenantA, EmpresaA, FacturaContado(EmpresaA, punto)));

            Assert.Equal(new[] { 1, 2, 3 }, numeros);
            Assert.Equal(4, await ProximoDelCai(TenantA, punto.IdAutorizacion));
            Assert.Equal(3, await FacturasDe(TenantA, punto));
            Assert.Equal(3, await Contar(TenantA,
                "SELECT COUNT(*) FROM dbo.facturas WHERE numero_fiscal IN ('101-001-01-00000001','101-001-01-00000002','101-001-01-00000003') " +
                $"AND cai_numero = '35BD6A-0001' AND id_autorizacion = {punto.IdAutorizacion}"));
            // La factura guarda cómo estaban el emisor, el establecimiento y el CAI al emitirse
            Assert.Equal(3, await Contar(TenantA,
                $"SELECT COUNT(*) FROM dbo.facturas WHERE serie = '{punto.Prefijo}' AND datos_fiscales LIKE '%08011999123456%' AND datos_fiscales LIKE '%35BD6A-0001%'"));
            Assert.Equal(3, await Eventos(TenantA, "facturas", punto.Prefijo, "factura.emitida.contado"));
            // Las facturas ya no usan las series libres
            Assert.Equal(0, await Series(TenantA, EmpresaA, "factura", punto.Prefijo));
        }

        [FactSqlServer]
        public async Task Notas_de_credito_y_de_debito_numeran_en_su_cai_y_los_recibos_en_su_serie_y_mueven_los_saldos_sin_tocar_la_factura()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "102");
            var cai = await RegistrarCaiDeNotasAsync(banco, TenantA, EmpresaA, punto);

            int idFactura;
            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var f = await p.Facturas.EmitirAsync(FacturaCredito(EmpresaA, punto));
                Assert.True(f.Ok, string.Join("; ", f.Errores));
                idFactura = f.IdFactura!.Value;
            }

            var numeros = new List<(string Que, int? Numero)>();
            async Task<EmitirNotaResult> EmitirNota(string tipo, decimal importe)
            {
                var input = await NotaAsync(banco, TenantA, EmpresaA, punto, idFactura, tipo, importe);
                await using var p = banco.Abrir(TenantA, EmpresaA);
                var r = await p.Notas.EmitirAsync(input);
                Assert.True(r.Ok, string.Join("; ", r.Errores));
                return r;
            }

            var nc1 = await EmitirNota("credito", 10m);
            var nc2 = await EmitirNota("credito", 10m);
            var nd1 = await EmitirNota("debito", 5m);
            numeros.Add(("NC1", nc1.Numero));
            numeros.Add(("NC2", nc2.Numero));
            numeros.Add(("ND1", nd1.Numero));

            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var r1 = await p.Pagos.RegistrarPagoAsync(Pago(EmpresaA, "RC-NUM02", 20m, (idFactura, 20m)));
                Assert.True(r1.Ok, string.Join("; ", r1.Errores));
                numeros.Add(("RC1", r1.Numero));
            }
            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var r2 = await p.Pagos.RegistrarPagoAsync(Pago(EmpresaA, "RC-NUM02", 5m));
                Assert.True(r2.Ok, string.Join("; ", r2.Errores));
                numeros.Add(("RC2", r2.Numero));
                Assert.Equal(5m, r2.SaldoFavor);
            }

            Assert.Equal(new (string, int?)[] { ("NC1", 1), ("NC2", 2), ("ND1", 1), ("RC1", 1), ("RC2", 2) }, numeros);
            // Cada nota sale del CAI de su tipo en el punto: serie = establecimiento-punto-06/07 y número de 16 dígitos
            Assert.Equal(cai.PrefijoCredito, nc1.Serie);
            Assert.Equal("102-001-06-00000001", nc1.NumeroFiscal);
            Assert.Equal("102-001-06-00000002", nc2.NumeroFiscal);
            Assert.Equal("102-001-07-00000001", nd1.NumeroFiscal);
            Assert.Equal(3, await ProximoDelCai(TenantA, cai.IdCredito));
            Assert.Equal(2, await ProximoDelCai(TenantA, cai.IdDebito));
            Assert.Equal(3, await Proximo(TenantA, EmpresaA, "recibo", "RC-NUM02"));
            // Las notas ya no usan las series libres
            Assert.Equal(0, await Series(TenantA, EmpresaA, "nota_credito", cai.PrefijoCredito));
            Assert.Equal(0, await Series(TenantA, EmpresaA, "nota_debito", cai.PrefijoDebito));

            // La nota guarda el CAI y la autorización con que salió, el comprobante que corrige y sus líneas
            Assert.Equal(2, await Contar(TenantA,
                $"SELECT COUNT(*) FROM dbo.notas WHERE serie = '{cai.PrefijoCredito}' AND cai_numero = 'CAI-NC-102' AND id_autorizacion = {cai.IdCredito} " +
                $"AND id_factura_origen = {idFactura} AND origen_numero IS NOT NULL AND receptor_nombre = 'Receptor de ensayo'"));
            Assert.Equal(1, await Contar(TenantA,
                $"SELECT COUNT(*) FROM dbo.notas WHERE serie = '{cai.PrefijoDebito}' AND cai_numero = 'CAI-ND-102' AND receptor_nombre IS NULL"));
            Assert.Equal(3, await Contar(TenantA,
                $"SELECT COUNT(*) FROM dbo.nota_detalles d JOIN dbo.notas n ON n.id_nota = d.id_nota WHERE n.id_factura_origen = {idFactura}"));

            // La factura queda idéntica (la nota de débito ya no sube su total): lo que debe sale de la factura, sus pagos y sus notas
            // 100 − 10 − 10 (créditos) + 5 (débito) − 20 (pago) = 65
            Assert.Equal(65m, await Monto(TenantA, $"SELECT saldo_pendiente FROM dbo.facturas WHERE id_factura = {idFactura}"));
            Assert.Equal(100m, await Monto(TenantA, $"SELECT total FROM dbo.facturas WHERE id_factura = {idFactura}"));
            Assert.Equal(2, await Eventos(TenantA, "notas", cai.PrefijoCredito, "nota_credito.emitida"));
            Assert.Equal(1, await Eventos(TenantA, "notas", cai.PrefijoDebito, "nota_debito.emitida"));
            Assert.Equal(2, await Eventos(TenantA, "pagos", "RC-NUM02", "pago.recibido"));
        }

        [FactSqlServer]
        public async Task Si_el_guardado_falla_no_se_consume_el_numero_ni_queda_nada_a_medias()
        {
            await using var banco = new Banco(Entorno.Cadena);

            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "103");

            // Si la primera emisión del CAI falla, el número no se consume
            banco.Falla.Activo = true;
            await using (var p = banco.Abrir(TenantA, EmpresaA))
                await Assert.ThrowsAsync<InvalidOperationException>(() => p.Facturas.EmitirAsync(FacturaContado(EmpresaA, punto)));
            banco.Falla.Activo = false;

            Assert.Equal(1, await ProximoDelCai(TenantA, punto.IdAutorizacion));
            Assert.Equal(0, await FacturasDe(TenantA, punto));
            Assert.Equal(1, await EmitirAsync(banco, TenantA, EmpresaA, FacturaContado(EmpresaA, punto)));

            // Con una emisión ya hecha: el contador se queda donde estaba
            banco.Falla.Activo = true;
            await using (var p = banco.Abrir(TenantA, EmpresaA))
                await Assert.ThrowsAsync<InvalidOperationException>(() => p.Facturas.EmitirAsync(FacturaContado(EmpresaA, punto)));
            banco.Falla.Activo = false;

            Assert.Equal(2, await ProximoDelCai(TenantA, punto.IdAutorizacion));
            Assert.Equal(1, await FacturasDe(TenantA, punto));
            Assert.Equal(1, await Eventos(TenantA, "facturas", punto.Prefijo, "factura.emitida.contado"));
            Assert.Equal(2, await EmitirAsync(banco, TenantA, EmpresaA, FacturaContado(EmpresaA, punto)));

            // Nota: ni el número del CAI de la nota, ni sus líneas, ni el saldo de la factura cambian
            int idFactura;
            await using (var p = banco.Abrir(TenantA, EmpresaA))
                idFactura = (await p.Facturas.EmitirAsync(FacturaCredito(EmpresaA, punto))).IdFactura!.Value;
            var cai = await RegistrarCaiDeNotasAsync(banco, TenantA, EmpresaA, punto);
            var nota = await NotaAsync(banco, TenantA, EmpresaA, punto, idFactura, NotaTipo.Credito, 10m);
            await using (var p = banco.Abrir(TenantA, EmpresaA))
                Assert.True((await p.Notas.EmitirAsync(nota)).Ok);

            banco.Falla.Activo = true;
            await using (var p = banco.Abrir(TenantA, EmpresaA))
                await Assert.ThrowsAsync<InvalidOperationException>(() => p.Notas.EmitirAsync(nota));
            banco.Falla.Activo = false;

            Assert.Equal(2, await ProximoDelCai(TenantA, cai.IdCredito));
            Assert.Equal(1, await Contar(TenantA, $"SELECT COUNT(*) FROM dbo.notas WHERE serie = '{cai.PrefijoCredito}'"));
            Assert.Equal(1, await Contar(TenantA,
                $"SELECT COUNT(*) FROM dbo.nota_detalles d JOIN dbo.notas n ON n.id_nota = d.id_nota WHERE n.id_factura_origen = {idFactura}"));
            Assert.Equal(90m, await Monto(TenantA, $"SELECT saldo_pendiente FROM dbo.facturas WHERE id_factura = {idFactura}"));

            // Recibo: ni el pago, ni su aplicación, ni el saldo de la factura
            await using (var p = banco.Abrir(TenantA, EmpresaA))
                Assert.True((await p.Pagos.RegistrarPagoAsync(Pago(EmpresaA, "RC-FALLO", 30m, (idFactura, 30m)))).Ok);

            banco.Falla.Activo = true;
            await using (var p = banco.Abrir(TenantA, EmpresaA))
                await Assert.ThrowsAsync<InvalidOperationException>(() => p.Pagos.RegistrarPagoAsync(Pago(EmpresaA, "RC-FALLO", 30m, (idFactura, 30m))));
            banco.Falla.Activo = false;

            Assert.Equal(2, await Proximo(TenantA, EmpresaA, "recibo", "RC-FALLO"));
            Assert.Equal(1, await Contar(TenantA, "SELECT COUNT(*) FROM dbo.pagos WHERE serie = 'RC-FALLO'"));
            Assert.Equal(1, await Contar(TenantA, $"SELECT COUNT(*) FROM dbo.pago_aplicaciones WHERE id_factura = {idFactura}"));
            Assert.Equal(60m, await Monto(TenantA, $"SELECT saldo_pendiente FROM dbo.facturas WHERE id_factura = {idFactura}"));

            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var r = await p.Pagos.RegistrarPagoAsync(Pago(EmpresaA, "RC-FALLO", 30m, (idFactura, 30m)));
                Assert.True(r.Ok, string.Join("; ", r.Errores));
                Assert.Equal(2, r.Numero);
            }
        }

        [FactSqlServer]
        public async Task Emisiones_a_la_vez_en_el_mismo_punto_reciben_numeros_distintos_y_sin_saltos()
        {
            await using var banco = new Banco(Entorno.Cadena);
            const int Simultaneas = 8;
            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "104");

            var primera = await Task.WhenAll(Enumerable.Range(0, Simultaneas)
                .Select(_ => Task.Run(() => EmitirAsync(banco, TenantA, EmpresaA, FacturaContado(EmpresaA, punto)))));
            Assert.Equal(Enumerable.Range(1, Simultaneas), primera.OrderBy(n => n));
            Assert.Equal(Simultaneas + 1, await ProximoDelCai(TenantA, punto.IdAutorizacion));

            var segunda = await Task.WhenAll(Enumerable.Range(0, Simultaneas)
                .Select(_ => Task.Run(() => EmitirAsync(banco, TenantA, EmpresaA, FacturaContado(EmpresaA, punto)))));
            Assert.Equal(Enumerable.Range(Simultaneas + 1, Simultaneas), segunda.OrderBy(n => n));
            Assert.Equal(2 * Simultaneas + 1, await ProximoDelCai(TenantA, punto.IdAutorizacion));
            Assert.Equal(2 * Simultaneas, await Contar(TenantA, $"SELECT COUNT(DISTINCT numero_fiscal) FROM dbo.facturas WHERE serie = '{punto.Prefijo}'"));
        }

        [FactSqlServer]
        public async Task Cada_empresa_y_cada_tenant_numera_su_propio_punto_aunque_tenga_los_mismos_codigos()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var a2 = _bd.EmpresaA2;
            var puntoA = await CrearPuntoAsync(banco, TenantA, EmpresaA, "105");
            var puntoA2 = await CrearPuntoAsync(banco, TenantA, a2, "105");
            var puntoB = await CrearPuntoAsync(banco, TenantB, EmpresaB, "105");
            Assert.Equal(puntoA.Prefijo, puntoB.Prefijo);

            var deA = new[] { await EmitirAsync(banco, TenantA, EmpresaA, FacturaContado(EmpresaA, puntoA)), await EmitirAsync(banco, TenantA, EmpresaA, FacturaContado(EmpresaA, puntoA)) };
            var deA2 = new[] { await EmitirAsync(banco, TenantA, a2, FacturaContado(a2, puntoA2)) };
            var deB = new[] { await EmitirAsync(banco, TenantB, EmpresaB, FacturaContado(EmpresaB, puntoB)), await EmitirAsync(banco, TenantB, EmpresaB, FacturaContado(EmpresaB, puntoB)) };

            Assert.Equal(new[] { 1, 2 }, deA);
            Assert.Equal(new[] { 1 }, deA2);
            Assert.Equal(new[] { 1, 2 }, deB);

            // Cada tenant ve solo lo suyo: tres facturas del A (empresas A y A2) y dos del B
            Assert.Equal(3, await FacturasDe(TenantA, puntoA));
            Assert.Equal(2, await FacturasDe(TenantB, puntoB));
            Assert.Equal(0, await Contar(TenantB, $"SELECT COUNT(*) FROM dbo.fiscal_autorizaciones WHERE id_autorizacion = {puntoA.IdAutorizacion}"));
        }

        [FactSqlServer]
        public async Task Un_tenant_no_puede_usar_ni_mover_el_punto_de_otro()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "106");
            await EmitirAsync(banco, TenantA, EmpresaA, FacturaContado(EmpresaA, punto));

            // El tenant B manda el id del punto ajeno, con su empresa y con la ajena
            Assert.Contains("punto de emisión de la empresa", await RechazoAsync(banco, TenantB, EmpresaB, FacturaContado(EmpresaB, punto)));
            await using (var p = banco.Abrir(TenantB, EmpresaB))
            {
                await using var transaccion = await p.Db.Database.BeginTransactionAsync();
                var r = await ReservaFiscal.ReservarAsync(
                    p.Db, EmpresaA, punto.IdPunto, TipoDocumentoFiscal.Factura, DateTime.UtcNow.Date, null, TimeProvider.System);
                Assert.Contains("punto de emisión de la empresa", r.Error);
            }

            Assert.Equal(2, await ProximoDelCai(TenantA, punto.IdAutorizacion));
            Assert.Equal(1, await FacturasDe(TenantA, punto));
        }

        [FactSqlServer]
        public async Task Reservar_un_numero_fiscal_sin_transaccion_se_niega()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "107");
            await using var p = banco.Abrir(TenantA, EmpresaA);

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => ReservaFiscal.ReservarAsync(
                p.Db, EmpresaA, punto.IdPunto, TipoDocumentoFiscal.Factura, DateTime.UtcNow.Date, null, TimeProvider.System));

            Assert.Contains("transacción", error.Message);
            Assert.Equal(1, await ProximoDelCai(TenantA, punto.IdAutorizacion));
        }

        [FactSqlServer]
        public async Task Un_tenant_no_puede_reservar_ni_mover_la_serie_de_otro()
        {
            await using var banco = new Banco(Entorno.Cadena);
            await CrearSecuenciaAsync(banco, TenantA, EmpresaA, "recibo", "R-AJENA", proximo: 2);

            // El tenant B pide el número de una serie de la empresa del tenant A
            await using (var p = banco.Abrir(TenantB, EmpresaB))
            {
                await using var transaccion = await p.Db.Database.BeginTransactionAsync();

                // La base no le muestra la serie ajena: intenta crearla, el índice único lo rechaza, y el UPDATE no encuentra fila
                var r = await ReservaDeCorrelativo.ReservarAsync(p.Db, EmpresaA, "recibo", "R-AJENA", "intruso", DateTime.UtcNow.Date, TimeProvider.System);

                Assert.Equal(0, r.Numero);
                Assert.Null(r.Cai);
                Assert.Contains("No hay secuencia activa", r.Error);
            }

            // Y la serie del tenant A sigue donde estaba
            Assert.Equal(2, await Proximo(TenantA, EmpresaA, "recibo", "R-AJENA"));
            Assert.Equal(1, await Series(TenantA, EmpresaA, "recibo", "R-AJENA"));
            Assert.Equal(0, await Contar(TenantB, "SELECT COUNT(*) FROM dbo.factura_secuencias WHERE serie = 'R-AJENA'"));
        }

        [FactSqlServer]
        public async Task El_cai_se_usa_todo_su_ultimo_dia_en_hora_de_Honduras()
        {
            // 10 de diciembre a las 17:59 en Honduras
            var reloj = new RelojFijo(new DateTimeOffset(2026, 12, 10, 23, 59, 0, TimeSpan.Zero));
            await using var banco = new Banco(Entorno.Cadena, reloj);
            var ultimoDia = new DateTime(2026, 12, 10);
            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "108", limite: DateOnly.FromDateTime(ultimoDia));

            EmitirFacturaInput Factura(DateTime fecha)
            {
                var input = FacturaContado(EmpresaA, punto);
                input.FechaEmision = fecha;
                return input;
            }

            Task<string> Rechazo(DateTime fecha) => RechazoAsync(banco, TenantA, EmpresaA, Factura(fecha));

            Assert.Equal(1, await EmitirAsync(banco, TenantA, EmpresaA, Factura(ultimoDia)));
            reloj.Avanzar(TimeSpan.FromMinutes(2));          // 18:01: en UTC ya es día 11
            Assert.Equal(2, await EmitirAsync(banco, TenantA, EmpresaA, Factura(ultimoDia)));

            // Un documento fechado después del límite no sale, aunque hoy el CAI siga vigente
            Assert.Contains("posterior a la fecha límite", await Rechazo(ultimoDia.AddDays(1)));

            reloj.Avanzar(new TimeSpan(5, 58, 0));           // 23:59 del último día
            Assert.Equal(3, await EmitirAsync(banco, TenantA, EmpresaA, Factura(ultimoDia)));

            reloj.Avanzar(TimeSpan.FromMinutes(1));          // medianoche en Honduras: vencido, ni con fecha atrasada
            Assert.Contains("está vencido", await Rechazo(ultimoDia));

            Assert.Equal(4, await ProximoDelCai(TenantA, punto.IdAutorizacion));
            Assert.Equal(3, await FacturasDe(TenantA, punto));
        }

        private async Task<int> CrearImpuestoAsync(Banco banco, string codigo, decimal tasa, bool alicuotaCero = false)
        {
            await using var p = banco.Abrir(TenantA, EmpresaA);
            var impuesto = new Impuesto
            {
                IdEmpresa = EmpresaA, Codigo = codigo, Nombre = codigo, Tipo = "isv", Tasa = tasa, EsTasaCero = alicuotaCero,
                VigenteDesde = new DateTime(2026, 1, 1), CreadoPor = "pruebas", FechaCreacion = DateTime.UtcNow
            };
            p.Db.Impuestos.Add(impuesto);
            await p.Db.SaveChangesAsync();
            return impuesto.IdImpuesto;
        }

        [FactSqlServer]
        public async Task Con_descuento_global_se_guardan_lineas_y_cabecera_que_cuadran()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var isv15 = await CrearImpuestoAsync(banco, "CALC15", 15m);
            var isv18 = await CrearImpuestoAsync(banco, "CALC18", 18m);

            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "109");
            var input = FacturaCredito(EmpresaA, punto);
            input.DescuentoGlobal = 100m;
            input.Lineas.Clear();
            input.Lineas.Add(new EmitirFacturaLinea { Descripcion = "Al 15", Cantidad = 2, PrecioUnitario = 300m, IdImpuesto = isv15 });
            input.Lineas.Add(new EmitirFacturaLinea { Descripcion = "Al 18", Cantidad = 1, PrecioUnitario = 400m, IdImpuesto = isv18 });
            input.Lineas.Add(new EmitirFacturaLinea { Descripcion = "Exenta", Cantidad = 1, PrecioUnitario = 100m, IdImpuesto = _bd.Exento[EmpresaA] });
            await EmitirAsync(banco, TenantA, EmpresaA, input);

            Task<decimal> Cabecera(string columna) => Monto(TenantA, $"SELECT {columna} FROM dbo.facturas WHERE serie = '{punto.Prefijo}'");
            Task<decimal> Lineas(string columna) => Monto(TenantA,
                $"SELECT SUM(d.{columna}) FROM dbo.factura_detalle d JOIN dbo.facturas f ON f.id_factura = d.id_factura WHERE f.serie = '{punto.Prefijo}'");

            Assert.Equal(1100m, await Cabecera("subtotal"));
            Assert.Equal(100m, await Cabecera("descuento_global"));
            Assert.Equal(1000m, await Cabecera("base_imponible"));
            Assert.Equal(81.82m, await Cabecera("isv_15"));
            Assert.Equal(65.46m, await Cabecera("isv_18"));
            Assert.Equal(90.91m, await Cabecera("exento"));
            Assert.Equal(1147.28m, await Cabecera("total"));
            Assert.Equal(1147.28m, await Cabecera("saldo_pendiente"));

            Assert.Equal(1000m, await Lineas("base_imponible"));
            Assert.Equal(147.28m, await Lineas("monto_impuesto"));
            Assert.Equal(1147.28m, await Lineas("total_linea"));
        }

        [FactSqlServer]
        public async Task Un_descuento_mayor_que_el_subtotal_o_una_tasa_no_admitida_no_emiten_ni_consumen_numero()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var cuatro = await CrearImpuestoAsync(banco, "CALC04", 4m);

            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "110");

            var conDescuento = FacturaContado(EmpresaA, punto);
            conDescuento.DescuentoGlobal = 100.01m;
            Assert.Contains("no puede superar el subtotal", await RechazoAsync(banco, TenantA, EmpresaA, conDescuento));

            var conTasa = FacturaContado(EmpresaA, punto);
            conTasa.Lineas[0].IdImpuesto = cuatro;
            Assert.Contains("no está admitida", await RechazoAsync(banco, TenantA, EmpresaA, conTasa));

            Assert.Equal(1, await ProximoDelCai(TenantA, punto.IdAutorizacion));
            Assert.Equal(0, await FacturasDe(TenantA, punto));
        }

        [FactSqlServer]
        public async Task El_rango_agotado_el_cai_vencido_y_el_punto_inactivo_no_consumen_numeros()
        {
            await using var banco = new Banco(Entorno.Cadena);

            // Rango de 2 números: la tercera emisión se rechaza y el contador queda en 3
            var corto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "111", rangoFinal: 2, cai: "CAI-PRUEBA-001");
            Assert.Equal(1, await EmitirAsync(banco, TenantA, EmpresaA, FacturaContado(EmpresaA, corto)));
            Assert.Equal(2, await EmitirAsync(banco, TenantA, EmpresaA, FacturaContado(EmpresaA, corto)));
            Assert.Contains("está agotado", await RechazoAsync(banco, TenantA, EmpresaA, FacturaContado(EmpresaA, corto)));
            Assert.Equal(3, await ProximoDelCai(TenantA, corto.IdAutorizacion));
            Assert.Equal(2, await Contar(TenantA, $"SELECT COUNT(*) FROM dbo.facturas WHERE serie = '{corto.Prefijo}' AND cai_numero = 'CAI-PRUEBA-001'"));

            // CAI vencido ayer
            var vencido = await CrearPuntoAsync(banco, TenantA, EmpresaA, "112", limite: Hoy.AddDays(-1));
            Assert.Contains("está vencido", await RechazoAsync(banco, TenantA, EmpresaA, FacturaContado(EmpresaA, vencido)));
            Assert.Equal(1, await ProximoDelCai(TenantA, vencido.IdAutorizacion));
            Assert.Equal(0, await FacturasDe(TenantA, vencido));

            // Punto inactivo
            var inactivo = await CrearPuntoAsync(banco, TenantA, EmpresaA, "113", puntoActivo: false);
            Assert.Contains("está inactivo", await RechazoAsync(banco, TenantA, EmpresaA, FacturaContado(EmpresaA, inactivo)));
            Assert.Equal(1, await ProximoDelCai(TenantA, inactivo.IdAutorizacion));

            // Punto sin CAI
            var sinCai = await CrearPuntoAsync(banco, TenantA, EmpresaA, "114", conCai: false);
            Assert.Contains("No hay un CAI registrado", await RechazoAsync(banco, TenantA, EmpresaA, FacturaContado(EmpresaA, sinCai)));

            // Las notas llevan su propio CAI: sin uno registrado para el punto no se emite, aunque las facturas sí tengan el suyo
            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "115");
            int idFactura;
            await using (var p = banco.Abrir(TenantA, EmpresaA))
                idFactura = (await p.Facturas.EmitirAsync(FacturaCredito(EmpresaA, punto))).IdFactura!.Value;

            var sinCaiDeNota = await NotaAsync(banco, TenantA, EmpresaA, punto, idFactura, NotaTipo.Credito, 10m);
            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var r = await p.Notas.EmitirAsync(sinCaiDeNota);
                Assert.False(r.Ok);
                Assert.Contains("No hay un CAI registrado", Assert.Single(r.Errores));
            }
            Assert.Equal(0, await Contar(TenantA, $"SELECT COUNT(*) FROM dbo.notas WHERE id_factura_origen = {idFactura}"));

            // Un rango de un solo número: la segunda nota se rechaza y el contador queda en 2
            var cai = await RegistrarCaiDeNotasAsync(banco, TenantA, EmpresaA, punto, rangoFinal: 1);
            await using (var p = banco.Abrir(TenantA, EmpresaA))
                Assert.True((await p.Notas.EmitirAsync(await NotaAsync(banco, TenantA, EmpresaA, punto, idFactura, NotaTipo.Credito, 10m))).Ok);
            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var r = await p.Notas.EmitirAsync(await NotaAsync(banco, TenantA, EmpresaA, punto, idFactura, NotaTipo.Credito, 10m));
                Assert.False(r.Ok);
                Assert.Contains("está agotado", Assert.Single(r.Errores));
            }
            Assert.Equal(2, await ProximoDelCai(TenantA, cai.IdCredito));
            Assert.Equal(1, await Contar(TenantA, $"SELECT COUNT(*) FROM dbo.notas WHERE serie = '{cai.PrefijoCredito}'"));
            Assert.Equal(90m, await Monto(TenantA, $"SELECT saldo_pendiente FROM dbo.facturas WHERE id_factura = {idFactura}"));

            // Los recibos siguen con las series libres: un rango de un solo número

            await CrearSecuenciaAsync(banco, TenantA, EmpresaA, "recibo", "RC-RANGO", rangoFinal: 1);
            await using (var p = banco.Abrir(TenantA, EmpresaA))
                Assert.True((await p.Pagos.RegistrarPagoAsync(Pago(EmpresaA, "RC-RANGO", 10m, (idFactura, 10m)))).Ok);
            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var r = await p.Pagos.RegistrarPagoAsync(Pago(EmpresaA, "RC-RANGO", 10m, (idFactura, 10m)));
                Assert.False(r.Ok);
                Assert.Contains("Rango CAI agotado", Assert.Single(r.Errores));
            }
            Assert.Equal(2, await Proximo(TenantA, EmpresaA, "recibo", "RC-RANGO"));
            Assert.Equal(1, await Contar(TenantA, "SELECT COUNT(*) FROM dbo.pagos WHERE serie = 'RC-RANGO'"));
            Assert.Equal(80m, await Monto(TenantA, $"SELECT saldo_pendiente FROM dbo.facturas WHERE id_factura = {idFactura}"));
        }
    }
}
