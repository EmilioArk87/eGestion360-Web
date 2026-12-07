using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using eGestion360Web.Data;
using eGestion360Web.Models;
using eGestion360Web.Models.Catalogos;
using eGestion360Web.Models.Eventos;
using eGestion360Web.Models.Facturacion;
using eGestion360Web.Models.Plataforma;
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

        public async Task InitializeAsync()
        {
            if (ServidorSqlDePrueba.MotivoParaOmitir != null) return;
            Entorno = await PrepararAsync();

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

        private async Task SembrarAsync(int tenant, int empresa)
        {
            var ahora = DateTime.UtcNow;
            await using var db = ContextoDe(tenant);
            var cliente = new Cliente { IdEmpresa = empresa, IdTenant = tenant, Codigo = "C-NUM", RazonSocial = "Cliente de numeración", CreadoPor = "pruebas", FechaCreacion = ahora };
            var forma = new FormaPago { IdEmpresa = empresa, IdTenant = tenant, Codigo = "EFE", Nombre = "Efectivo", CreadoPor = "pruebas", FechaCreacion = ahora };
            var condicion = new CondicionPago { IdEmpresa = empresa, IdTenant = tenant, Codigo = "C30", Nombre = "Crédito a 30 días", Tipo = "credito", DiasCredito = 30, CreadoPor = "pruebas", FechaCreacion = ahora };
            db.AddRange(cliente, forma, condicion);
            await db.SaveChangesAsync();
            Datos[empresa] = (cliente.IdCliente, forma.IdFormaPago, condicion.IdCondicionPago);
        }
    }

    /// <summary>
    /// La numeración correlativa de facturas, notas y recibos (<see cref="ReservaDeCorrelativo"/>) contra SQL Server con la política RLS
    /// ENCENDIDA y los servicios armados como en Program.cs. SQLite no sirve aquí: el <c>UPDATE … OUTPUT</c> con el que se reserva el
    /// número, la fila bloqueada hasta el final de la transacción y el aislamiento entre tenants solo existen en SQL Server.
    /// </summary>
    [Trait("Categoria", "SqlServer")]
    public class NumeracionSqlServerTests : IClassFixture<BaseNumeracion>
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

        private EmitirFacturaInput FacturaContado(int empresa, string serie, decimal precio = 100m)
        {
            var (cliente, forma, _) = _bd.Datos[empresa];
            return new EmitirFacturaInput
            {
                IdEmpresa = empresa, IdCliente = cliente, TipoVenta = FacturaTipoVenta.Contado, IdFormaPago = forma, Serie = serie,
                FechaEmision = DateTime.UtcNow.Date, Usuario = "pruebas",
                Lineas = { new EmitirFacturaLinea { Descripcion = "Servicio de ensayo", Cantidad = 1, PrecioUnitario = precio } }
            };
        }

        private EmitirFacturaInput FacturaCredito(int empresa, string serie, decimal precio = 100m)
        {
            var input = FacturaContado(empresa, serie, precio);
            input.TipoVenta = FacturaTipoVenta.Credito;
            input.IdFormaPago = null;
            input.IdCondicionPago = _bd.Datos[empresa].Condicion;
            return input;
        }

        private EmitirNotaInput Nota(int empresa, int idFactura, string tipo, string serie, decimal monto)
            => new() { IdEmpresa = empresa, Tipo = tipo, Serie = serie, IdFacturaOrigen = idFactura, FechaEmision = DateTime.UtcNow.Date, Monto = monto, Motivo = "Ajuste de ensayo", Usuario = "pruebas" };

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
        public async Task Las_facturas_de_una_serie_nueva_numeran_1_2_3_sin_saltos_y_cada_una_deja_su_evento()
        {
            await using var banco = new Banco(Entorno.Cadena);

            var numeros = new List<int>();
            for (var i = 0; i < 3; i++) numeros.Add(await EmitirAsync(banco, TenantA, EmpresaA, FacturaContado(EmpresaA, "F-NUM01")));

            Assert.Equal(new[] { 1, 2, 3 }, numeros);
            Assert.Equal(4, await Proximo(TenantA, EmpresaA, "factura", "F-NUM01"));
            Assert.Equal(1, await Series(TenantA, EmpresaA, "factura", "F-NUM01"));
            Assert.Equal(3, await Contar(TenantA, "SELECT COUNT(*) FROM dbo.facturas WHERE serie = 'F-NUM01'"));
            Assert.Equal(3, await Eventos(TenantA, "facturas", "F-NUM01", "factura.emitida.contado"));
        }

        [FactSqlServer]
        public async Task Notas_de_credito_y_de_debito_y_recibos_numeran_cada_uno_en_su_serie_y_mueven_los_saldos()
        {
            await using var banco = new Banco(Entorno.Cadena);

            int idFactura;
            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var f = await p.Facturas.EmitirAsync(FacturaCredito(EmpresaA, "F-NUM02"));
                Assert.True(f.Ok, string.Join("; ", f.Errores));
                idFactura = f.IdFactura!.Value;
            }

            var numeros = new List<(string Que, int? Numero)>();
            async Task<EmitirNotaResult> EmitirNota(string tipo, string serie, decimal monto)
            {
                await using var p = banco.Abrir(TenantA, EmpresaA);
                var r = await p.Notas.EmitirAsync(Nota(EmpresaA, idFactura, tipo, serie, monto));
                Assert.True(r.Ok, string.Join("; ", r.Errores));
                return r;
            }

            numeros.Add(("NC1", (await EmitirNota("credito", "NC-NUM02", 10m)).Numero));
            numeros.Add(("NC2", (await EmitirNota("credito", "NC-NUM02", 10m)).Numero));
            numeros.Add(("ND1", (await EmitirNota("debito", "ND-NUM02", 5m)).Numero));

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
            Assert.Equal(3, await Proximo(TenantA, EmpresaA, "nota_credito", "NC-NUM02"));
            Assert.Equal(2, await Proximo(TenantA, EmpresaA, "nota_debito", "ND-NUM02"));
            Assert.Equal(3, await Proximo(TenantA, EmpresaA, "recibo", "RC-NUM02"));

            // 100 − 10 − 10 + 5 (débito) − 20 (pago) = 65, con la factura subida a 105 por la nota de débito
            Assert.Equal(65m, await Monto(TenantA, $"SELECT saldo_pendiente FROM dbo.facturas WHERE id_factura = {idFactura}"));
            Assert.Equal(105m, await Monto(TenantA, $"SELECT total FROM dbo.facturas WHERE id_factura = {idFactura}"));
            Assert.Equal(2, await Eventos(TenantA, "notas", "NC-NUM02", "nota_credito.emitida"));
            Assert.Equal(2, await Eventos(TenantA, "pagos", "RC-NUM02", "pago.recibido"));
        }

        [FactSqlServer]
        public async Task Si_el_guardado_falla_no_se_consume_el_numero_ni_queda_nada_a_medias()
        {
            await using var banco = new Banco(Entorno.Cadena);

            // Una serie que todavía no existe: si la emisión falla, tampoco debe quedar la serie recién creada
            banco.Falla.Activo = true;
            await using (var p = banco.Abrir(TenantA, EmpresaA))
                await Assert.ThrowsAsync<InvalidOperationException>(() => p.Facturas.EmitirAsync(FacturaContado(EmpresaA, "F-FALLO0")));
            banco.Falla.Activo = false;

            Assert.Null(await Proximo(TenantA, EmpresaA, "factura", "F-FALLO0"));
            Assert.Equal(0, await Contar(TenantA, "SELECT COUNT(*) FROM dbo.facturas WHERE serie = 'F-FALLO0'"));
            Assert.Equal(1, await EmitirAsync(banco, TenantA, EmpresaA, FacturaContado(EmpresaA, "F-FALLO0")));

            // Una serie que ya tiene una emisión: el contador se queda donde estaba
            banco.Falla.Activo = true;
            await using (var p = banco.Abrir(TenantA, EmpresaA))
                await Assert.ThrowsAsync<InvalidOperationException>(() => p.Facturas.EmitirAsync(FacturaContado(EmpresaA, "F-FALLO0")));
            banco.Falla.Activo = false;

            Assert.Equal(2, await Proximo(TenantA, EmpresaA, "factura", "F-FALLO0"));
            Assert.Equal(1, await Contar(TenantA, "SELECT COUNT(*) FROM dbo.facturas WHERE serie = 'F-FALLO0'"));
            Assert.Equal(1, await Eventos(TenantA, "facturas", "F-FALLO0", "factura.emitida.contado"));
            Assert.Equal(2, await EmitirAsync(banco, TenantA, EmpresaA, FacturaContado(EmpresaA, "F-FALLO0")));

            // Nota: el saldo de la factura tampoco cambia
            int idFactura;
            await using (var p = banco.Abrir(TenantA, EmpresaA))
                idFactura = (await p.Facturas.EmitirAsync(FacturaCredito(EmpresaA, "F-FALLO1"))).IdFactura!.Value;
            await using (var p = banco.Abrir(TenantA, EmpresaA))
                Assert.True((await p.Notas.EmitirAsync(Nota(EmpresaA, idFactura, "credito", "NC-FALLO", 10m))).Ok);

            banco.Falla.Activo = true;
            await using (var p = banco.Abrir(TenantA, EmpresaA))
                await Assert.ThrowsAsync<InvalidOperationException>(() => p.Notas.EmitirAsync(Nota(EmpresaA, idFactura, "credito", "NC-FALLO", 10m)));
            banco.Falla.Activo = false;

            Assert.Equal(2, await Proximo(TenantA, EmpresaA, "nota_credito", "NC-FALLO"));
            Assert.Equal(1, await Contar(TenantA, "SELECT COUNT(*) FROM dbo.notas WHERE serie = 'NC-FALLO'"));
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
        public async Task Emisiones_a_la_vez_en_la_misma_serie_reciben_numeros_distintos_y_sin_saltos()
        {
            await using var banco = new Banco(Entorno.Cadena);
            const int Simultaneas = 8;

            // Primera tanda: la serie no existe y las ocho compiten por crearla
            var primera = await Task.WhenAll(Enumerable.Range(0, Simultaneas)
                .Select(_ => Task.Run(() => EmitirAsync(banco, TenantA, EmpresaA, FacturaContado(EmpresaA, "F-CONC")))));
            Assert.Equal(Enumerable.Range(1, Simultaneas), primera.OrderBy(n => n));
            Assert.Equal(1, await Series(TenantA, EmpresaA, "factura", "F-CONC"));
            Assert.Equal(Simultaneas + 1, await Proximo(TenantA, EmpresaA, "factura", "F-CONC"));

            // Segunda tanda: la serie ya existe
            var segunda = await Task.WhenAll(Enumerable.Range(0, Simultaneas)
                .Select(_ => Task.Run(() => EmitirAsync(banco, TenantA, EmpresaA, FacturaContado(EmpresaA, "F-CONC")))));
            Assert.Equal(Enumerable.Range(Simultaneas + 1, Simultaneas), segunda.OrderBy(n => n));
            Assert.Equal(2 * Simultaneas + 1, await Proximo(TenantA, EmpresaA, "factura", "F-CONC"));
            Assert.Equal(2 * Simultaneas, await Contar(TenantA, "SELECT COUNT(DISTINCT numero) FROM dbo.facturas WHERE serie = 'F-CONC'"));
        }

        [FactSqlServer]
        public async Task Cada_empresa_y_cada_tenant_numera_su_propia_serie_aunque_se_llame_igual()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var a2 = _bd.EmpresaA2;

            var deA = new[] { await EmitirAsync(banco, TenantA, EmpresaA, FacturaContado(EmpresaA, "F-MISMA")), await EmitirAsync(banco, TenantA, EmpresaA, FacturaContado(EmpresaA, "F-MISMA")) };
            var deA2 = new[] { await EmitirAsync(banco, TenantA, a2, FacturaContado(a2, "F-MISMA")) };
            var deB = new[] { await EmitirAsync(banco, TenantB, EmpresaB, FacturaContado(EmpresaB, "F-MISMA")), await EmitirAsync(banco, TenantB, EmpresaB, FacturaContado(EmpresaB, "F-MISMA")) };

            Assert.Equal(new[] { 1, 2 }, deA);
            Assert.Equal(new[] { 1 }, deA2);
            Assert.Equal(new[] { 1, 2 }, deB);

            Assert.Equal(3, await Proximo(TenantA, EmpresaA, "factura", "F-MISMA"));
            Assert.Equal(2, await Proximo(TenantA, a2, "factura", "F-MISMA"));
            Assert.Equal(3, await Proximo(TenantB, EmpresaB, "factura", "F-MISMA"));

            // Cada tenant ve solo sus series: dos del A (empresas A y A2) y una del B
            Assert.Equal(2, await Contar(TenantA, "SELECT COUNT(*) FROM dbo.factura_secuencias WHERE serie = 'F-MISMA'"));
            Assert.Equal(1, await Contar(TenantB, "SELECT COUNT(*) FROM dbo.factura_secuencias WHERE serie = 'F-MISMA'"));
        }

        [FactSqlServer]
        public async Task Un_tenant_no_puede_reservar_ni_mover_la_serie_de_otro()
        {
            await using var banco = new Banco(Entorno.Cadena);
            await EmitirAsync(banco, TenantA, EmpresaA, FacturaContado(EmpresaA, "F-AJENA"));
            Assert.Equal(2, await Proximo(TenantA, EmpresaA, "factura", "F-AJENA"));

            // El tenant B pide el número de una serie de la empresa del tenant A
            await using (var p = banco.Abrir(TenantB, EmpresaB))
            {
                await using var transaccion = await p.Db.Database.BeginTransactionAsync();

                // La base no le muestra la serie ajena: intenta crearla, el índice único lo rechaza, y el UPDATE no encuentra fila
                var r = await ReservaDeCorrelativo.ReservarAsync(p.Db, EmpresaA, "factura", "F-AJENA", "intruso", DateTime.UtcNow.Date, TimeProvider.System);

                Assert.Equal(0, r.Numero);
                Assert.Null(r.Cai);
                Assert.Contains("No hay secuencia activa", r.Error);
            }

            // Y la serie del tenant A sigue donde estaba
            Assert.Equal(2, await Proximo(TenantA, EmpresaA, "factura", "F-AJENA"));
            Assert.Equal(1, await Series(TenantA, EmpresaA, "factura", "F-AJENA"));
            Assert.Equal(0, await Contar(TenantB, "SELECT COUNT(*) FROM dbo.factura_secuencias WHERE serie = 'F-AJENA'"));
        }

        [FactSqlServer]
        public async Task El_cai_se_usa_todo_su_ultimo_dia_en_hora_de_Honduras()
        {
            // 10 de diciembre a las 17:59 en Honduras
            var reloj = new RelojFijo(new DateTimeOffset(2026, 12, 10, 23, 59, 0, TimeSpan.Zero));
            await using var banco = new Banco(Entorno.Cadena, reloj);
            var ultimoDia = new DateTime(2026, 12, 10);
            await CrearSecuenciaAsync(banco, TenantA, EmpresaA, "factura", "F-LIMITE", cai: "CAI-LIMITE", limite: ultimoDia);

            EmitirFacturaInput Factura(DateTime fecha)
            {
                var input = FacturaContado(EmpresaA, "F-LIMITE");
                input.FechaEmision = fecha;
                return input;
            }

            async Task<string> Rechazo(DateTime fecha)
            {
                await using var p = banco.Abrir(TenantA, EmpresaA);
                var r = await p.Facturas.EmitirAsync(Factura(fecha));
                Assert.False(r.Ok);
                return Assert.Single(r.Errores);
            }

            Assert.Equal(1, await EmitirAsync(banco, TenantA, EmpresaA, Factura(ultimoDia)));
            reloj.Avanzar(TimeSpan.FromMinutes(2));          // 18:01: en UTC ya es día 11
            Assert.Equal(2, await EmitirAsync(banco, TenantA, EmpresaA, Factura(ultimoDia)));

            // Un documento fechado después del límite no sale, aunque hoy el CAI siga vigente
            Assert.Contains("posterior a la fecha límite", await Rechazo(ultimoDia.AddDays(1)));

            reloj.Avanzar(new TimeSpan(5, 58, 0));           // 23:59 del último día
            Assert.Equal(3, await EmitirAsync(banco, TenantA, EmpresaA, Factura(ultimoDia)));

            reloj.Avanzar(TimeSpan.FromMinutes(1));          // medianoche en Honduras: vencido, ni con fecha atrasada
            Assert.Contains("CAI vencido", await Rechazo(ultimoDia));

            Assert.Equal(4, await Proximo(TenantA, EmpresaA, "factura", "F-LIMITE"));
            Assert.Equal(3, await Contar(TenantA, "SELECT COUNT(*) FROM dbo.facturas WHERE serie = 'F-LIMITE'"));
        }

        private async Task<int> CrearImpuestoAsync(Banco banco, string codigo, decimal tasa)
        {
            await using var p = banco.Abrir(TenantA, EmpresaA);
            var impuesto = new Impuesto
            {
                IdEmpresa = EmpresaA, Codigo = codigo, Nombre = codigo, Tipo = "isv", Tasa = tasa,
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

            var input = FacturaCredito(EmpresaA, "F-CALC");
            input.DescuentoGlobal = 100m;
            input.Lineas.Clear();
            input.Lineas.Add(new EmitirFacturaLinea { Descripcion = "Al 15", Cantidad = 2, PrecioUnitario = 300m, IdImpuesto = isv15 });
            input.Lineas.Add(new EmitirFacturaLinea { Descripcion = "Al 18", Cantidad = 1, PrecioUnitario = 400m, IdImpuesto = isv18 });
            input.Lineas.Add(new EmitirFacturaLinea { Descripcion = "Exenta", Cantidad = 1, PrecioUnitario = 100m });
            await EmitirAsync(banco, TenantA, EmpresaA, input);

            Task<decimal> Cabecera(string columna) => Monto(TenantA, $"SELECT {columna} FROM dbo.facturas WHERE serie = 'F-CALC'");
            Task<decimal> Lineas(string columna) => Monto(TenantA,
                $"SELECT SUM(d.{columna}) FROM dbo.factura_detalle d JOIN dbo.facturas f ON f.id_factura = d.id_factura WHERE f.serie = 'F-CALC'");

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

            var conDescuento = FacturaContado(EmpresaA, "F-RECHAZO");
            conDescuento.DescuentoGlobal = 100.01m;
            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var r = await p.Facturas.EmitirAsync(conDescuento);
                Assert.False(r.Ok);
                Assert.Contains("no puede superar el subtotal", Assert.Single(r.Errores));
            }

            var conTasa = FacturaContado(EmpresaA, "F-RECHAZO");
            conTasa.Lineas[0].IdImpuesto = cuatro;
            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var r = await p.Facturas.EmitirAsync(conTasa);
                Assert.False(r.Ok);
                Assert.Contains("no está admitida", Assert.Single(r.Errores));
            }

            Assert.Equal(0, await Series(TenantA, EmpresaA, "factura", "F-RECHAZO"));
            Assert.Equal(0, await Contar(TenantA, "SELECT COUNT(*) FROM dbo.facturas WHERE serie = 'F-RECHAZO'"));
        }

        [FactSqlServer]
        public async Task El_rango_agotado_el_cai_vencido_y_la_serie_inactiva_no_consumen_numeros()
        {
            await using var banco = new Banco(Entorno.Cadena);

            // Rango de 2 números con CAI: la tercera emisión se rechaza y el contador queda en 3
            await CrearSecuenciaAsync(banco, TenantA, EmpresaA, "factura", "F-RANGO", rangoFinal: 2, cai: "CAI-PRUEBA-001", limite: DateTime.UtcNow.AddDays(30));
            Assert.Equal(1, await EmitirAsync(banco, TenantA, EmpresaA, FacturaContado(EmpresaA, "F-RANGO")));
            Assert.Equal(2, await EmitirAsync(banco, TenantA, EmpresaA, FacturaContado(EmpresaA, "F-RANGO")));
            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var r = await p.Facturas.EmitirAsync(FacturaContado(EmpresaA, "F-RANGO"));
                Assert.False(r.Ok);
                Assert.Contains("Rango CAI agotado", Assert.Single(r.Errores));
            }
            Assert.Equal(3, await Proximo(TenantA, EmpresaA, "factura", "F-RANGO"));
            Assert.Equal(2, await Contar(TenantA, "SELECT COUNT(*) FROM dbo.facturas WHERE serie = 'F-RANGO' AND cai_numero = 'CAI-PRUEBA-001'"));

            // CAI vencido (dos días atrás: con uno solo, de noche en Honduras todavía sería el último día)
            await CrearSecuenciaAsync(banco, TenantA, EmpresaA, "factura", "F-VENCIDA", cai: "CAI-VIEJO", limite: DateTime.UtcNow.AddDays(-2));
            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var r = await p.Facturas.EmitirAsync(FacturaContado(EmpresaA, "F-VENCIDA"));
                Assert.False(r.Ok);
                Assert.Contains("CAI vencido", Assert.Single(r.Errores));
            }
            Assert.Equal(1, await Proximo(TenantA, EmpresaA, "factura", "F-VENCIDA"));
            Assert.Equal(0, await Contar(TenantA, "SELECT COUNT(*) FROM dbo.facturas WHERE serie = 'F-VENCIDA'"));

            // Serie inactiva: no se usa ni se crea otra encima
            await CrearSecuenciaAsync(banco, TenantA, EmpresaA, "factura", "F-INACTIVA", activa: false);
            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var r = await p.Facturas.EmitirAsync(FacturaContado(EmpresaA, "F-INACTIVA"));
                Assert.False(r.Ok);
                Assert.Contains("No hay secuencia activa", Assert.Single(r.Errores));
            }
            Assert.Equal(1, await Proximo(TenantA, EmpresaA, "factura", "F-INACTIVA"));
            Assert.Equal(1, await Series(TenantA, EmpresaA, "factura", "F-INACTIVA"));

            // Notas y recibos pasan por la misma reserva: un rango de un solo número
            int idFactura;
            await using (var p = banco.Abrir(TenantA, EmpresaA))
                idFactura = (await p.Facturas.EmitirAsync(FacturaCredito(EmpresaA, "F-RANGO2"))).IdFactura!.Value;

            await CrearSecuenciaAsync(banco, TenantA, EmpresaA, "nota_credito", "NC-RANGO", rangoFinal: 1);
            await using (var p = banco.Abrir(TenantA, EmpresaA))
                Assert.True((await p.Notas.EmitirAsync(Nota(EmpresaA, idFactura, "credito", "NC-RANGO", 10m))).Ok);
            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var r = await p.Notas.EmitirAsync(Nota(EmpresaA, idFactura, "credito", "NC-RANGO", 10m));
                Assert.False(r.Ok);
                Assert.Contains("Rango CAI agotado", Assert.Single(r.Errores));
            }
            Assert.Equal(2, await Proximo(TenantA, EmpresaA, "nota_credito", "NC-RANGO"));
            Assert.Equal(1, await Contar(TenantA, "SELECT COUNT(*) FROM dbo.notas WHERE serie = 'NC-RANGO'"));
            Assert.Equal(90m, await Monto(TenantA, $"SELECT saldo_pendiente FROM dbo.facturas WHERE id_factura = {idFactura}"));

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
