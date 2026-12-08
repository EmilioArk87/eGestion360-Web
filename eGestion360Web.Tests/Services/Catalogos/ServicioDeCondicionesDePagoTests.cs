using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Models.Auditoria;
using eGestion360Web.Models.Catalogos;
using eGestion360Web.Models.Facturacion;
using eGestion360Web.Services.Auditoria;
using eGestion360Web.Services.Catalogos;
using eGestion360Web.Services.Tenancy;
using eGestion360Web.Tests.Infra;

namespace eGestion360Web.Tests.Services.Catalogos
{
    /// <summary>Las reglas del catálogo de condiciones de pago (entrega E2 del plan de catálogos de Facturación) y su separación entre empresas.</summary>
    public class ServicioDeCondicionesDePagoTests : IDisposable
    {
        private const int A = DatosBase.EmpresaA;

        private readonly BaseDeDatosDePrueba _bd = new();

        public void Dispose() => _bd.Dispose();

        private static DatosDeCondicionDePago Datos(string codigo = "CRED30", string nombre = "Crédito 30 días", string? tipo = "credito_dias",
            int? dias = 30, int id = 0, bool activo = true) => new(id, codigo, nombre, tipo, dias, activo);

        private async Task<ResultadoDeCatalogo> GuardarAsync(DatosDeCondicionDePago datos, int idEmpresa = A)
        {
            await using var db = _bd.Crear();
            return await new ServicioDeCondicionesDePago(db).GuardarAsync(idEmpresa, datos, "ana");
        }

        private async Task<int> CrearAsync(string codigo = "CRED30", int dias = 30)
        {
            var r = await GuardarAsync(Datos(codigo, codigo, dias: dias));
            Assert.True(r.Ok, string.Join(" ", r.Errores));
            return r.Id;
        }

        private async Task<CondicionPago> LeerAsync(int id)
        {
            await using var db = _bd.Crear();
            return await db.CondicionesPago.AsNoTracking().SingleAsync(c => c.IdCondicionPago == id);
        }

        /// <summary>Una condición que la pantalla no crea: cargada a mano con un tipo que no ofrece.</summary>
        private async Task<int> SembrarOtroTipoAsync()
        {
            await using var db = _bd.Crear();
            var condicion = new CondicionPago
            {
                IdEmpresa = A, Codigo = "CUOTAS", Nombre = "Tres cuotas", Tipo = "cuotas", DiasCredito = 90,
                CreadoPor = "pruebas", FechaCreacion = DateTime.UtcNow
            };
            db.CondicionesPago.Add(condicion);
            await db.SaveChangesAsync();
            return condicion.IdCondicionPago;
        }

        /// <summary>Pone la condición en una factura, con lo mínimo que exige la base.</summary>
        private async Task FacturarConAsync(int idCondicion)
        {
            await using var db = _bd.Crear();
            var ahora = DateTime.UtcNow;
            var cliente = new Cliente { IdEmpresa = A, Codigo = "C1", RazonSocial = "Cliente de prueba", CreadoPor = "pruebas", FechaCreacion = ahora };
            db.Clientes.Add(cliente);
            await db.SaveChangesAsync();
            db.Facturas.Add(new Factura
            {
                IdEmpresa = A, IdCliente = cliente.IdCliente, Estado = "emitida", TipoVenta = "credito", IdCondicionPago = idCondicion,
                FechaEmision = ahora, CreadoPor = "pruebas", FechaCreacion = ahora
            });
            await db.SaveChangesAsync();
        }

        [Fact]
        public async Task En_una_empresa_vacia_los_sugeridos_son_contado_y_credito_a_15_y_30()
        {
            await using (var db = _bd.Crear())
                Assert.Equal(3, await new ServicioDeCondicionesDePago(db).CargarSugeridosAsync(A, "ana"));

            await using var otra = _bd.Crear();
            var guardadas = await otra.CondicionesPago.AsNoTracking().Where(c => c.IdEmpresa == A).ToListAsync();

            Assert.Equal(new[] { "CONTADO/contado/0", "CRED15/credito_dias/15", "CRED30/credito_dias/30" },
                guardadas.Select(c => $"{c.Codigo}/{c.Tipo}/{c.DiasCredito}").Order(StringComparer.Ordinal));
            Assert.All(guardadas, c =>
            {
                Assert.True(c.Activo);
                Assert.Equal(DatosBase.TenantA, c.IdTenant);
                Assert.Equal("ana", c.CreadoPor);
            });
        }

        [Fact]
        public async Task Los_sugeridos_no_repiten_codigos_ni_plazos_que_ya_estan_activos()
        {
            await CrearAsync("C30", 30);        // otro código para los 30 días
            await CrearAsync("CONTADO", 5);     // el código del contado, usado para otra cosa

            await using var db = _bd.Crear();
            var servicio = new ServicioDeCondicionesDePago(db);
            Assert.Equal(1, await servicio.CargarSugeridosAsync(A, "ana"));   // solo el crédito a 15
            Assert.Equal(0, await servicio.CargarSugeridosAsync(A, "ana"));

            Assert.Equal(new[] { "C30", "CONTADO", "CRED15" }, (await servicio.ListarAsync(A)).Select(c => c.Codigo).Order(StringComparer.Ordinal));
        }

        [Fact]
        public async Task De_contado_no_hay_dias_aunque_se_envien()
        {
            var r = await GuardarAsync(Datos("CONTADO", "Contado", "contado", dias: 45));

            Assert.True(r.Ok, string.Join(" ", r.Errores));
            var guardada = await LeerAsync(r.Id);
            Assert.Equal(("contado", 0), (guardada.Tipo, guardada.DiasCredito));
        }

        [Theory]
        [InlineData(null)]
        [InlineData(0)]
        [InlineData(-5)]
        [InlineData(3651)]
        public async Task Un_credito_exige_dias_dentro_del_rango(int? dias)
        {
            var r = await GuardarAsync(Datos(dias: dias));

            Assert.False(r.Ok);
            Assert.Contains("Escriba los días de crédito, de 1 a 3650.", r.Errores);
            await using var db = _bd.Crear();
            Assert.Equal(0, await db.CondicionesPago.CountAsync());
        }

        [Theory]
        [InlineData("", "Crédito", "credito_dias", "Escriba el código.")]
        [InlineData("C1", "  ", "credito_dias", "Escriba el nombre.")]
        [InlineData("C1", "Crédito", null, "Elija el tipo.")]
        [InlineData("C1", "Crédito", "cuotas", "Elija el tipo.")]
        [InlineData("UN-CODIGO-DE-MAS-DE-VEINTE", "Crédito", "credito_dias", "El código admite 20 caracteres como máximo.")]
        public async Task Los_datos_incompletos_no_se_guardan(string codigo, string nombre, string? tipo, string error)
        {
            var r = await GuardarAsync(Datos(codigo, nombre, tipo));

            Assert.False(r.Ok);
            Assert.Contains(error, r.Errores);
            await using var db = _bd.Crear();
            Assert.Equal(0, await db.CondicionesPago.CountAsync());
        }

        [Fact]
        public async Task El_codigo_se_guarda_en_mayusculas_y_no_se_repite_ni_siquiera_el_de_una_eliminada()
        {
            var id = await CrearAsync(" cred30 ");
            Assert.Equal("CRED30", (await LeerAsync(id)).Codigo);

            var repetida = await GuardarAsync(Datos("Cred30", "Otra"));
            Assert.False(repetida.Ok);
            Assert.Contains("Ya hay una condición de pago con el código CRED30.", repetida.Errores);

            await using (var db = _bd.Crear())
            {
                (await db.CondicionesPago.SingleAsync(c => c.IdCondicionPago == id)).Eliminado = true;
                await db.SaveChangesAsync();
            }

            var deEliminada = await GuardarAsync(Datos("CRED30", "Nueva"));
            Assert.False(deEliminada.Ok);
            Assert.Contains("El código CRED30 lo usó una condición eliminada: elija otro.", deEliminada.Errores);
        }

        [Fact]
        public async Task Una_condicion_sin_usar_se_puede_cambiar_de_plazo_y_desactivar()
        {
            var id = await CrearAsync();

            var r = await GuardarAsync(Datos("CRED45", "Crédito 45 días", dias: 45, id: id, activo: false));

            Assert.True(r.Ok, string.Join(" ", r.Errores));
            var guardada = await LeerAsync(id);
            Assert.Equal(("CRED45", "Crédito 45 días", 45, false, "ana"),
                (guardada.Codigo, guardada.Nombre, guardada.DiasCredito, guardada.Activo, guardada.ModificadoPor));
        }

        [Theory]
        [InlineData("credito_dias", 45)]
        [InlineData("contado", 0)]
        public async Task Una_condicion_que_ya_esta_en_facturas_no_cambia_de_tipo_ni_de_dias(string tipo, int dias)
        {
            var id = await CrearAsync();
            await FacturarConAsync(id);

            var r = await GuardarAsync(Datos("CRED30", "Otro nombre", tipo, dias, id));

            Assert.False(r.Ok);
            Assert.Contains("Esta condición ya aparece en facturas: su tipo y sus días no cambian. Cree otra y desactive esta.", r.Errores);
            var intacta = await LeerAsync(id);
            Assert.Equal(("CRED30", "credito_dias", 30), (intacta.Nombre, intacta.Tipo, intacta.DiasCredito));
        }

        [Fact]
        public async Task Una_condicion_que_ya_esta_en_facturas_si_cambia_de_nombre_y_de_estado()
        {
            var id = await CrearAsync();
            await FacturarConAsync(id);

            // La pantalla bloquea el tipo y los días, así que llegan vacíos.
            var r = await GuardarAsync(Datos("CRED30", "Crédito mensual", tipo: null, dias: null, id: id, activo: false));

            Assert.True(r.Ok, string.Join(" ", r.Errores));
            var guardada = await LeerAsync(id);
            Assert.Equal(("Crédito mensual", "credito_dias", 30, false), (guardada.Nombre, guardada.Tipo, guardada.DiasCredito, guardada.Activo));

            await using var db = _bd.Crear();
            var servicio = new ServicioDeCondicionesDePago(db);
            Assert.True((await servicio.ObtenerAsync(A, id))!.EnFacturas);
            Assert.True(Assert.Single(await servicio.ListarAsync(A)).EnFacturas);
        }

        [Fact]
        public async Task Una_con_un_tipo_que_la_pantalla_no_ofrece_puede_quedarse_asi_pero_no_cambia_de_dias_sin_elegirlo()
        {
            var id = await SembrarOtroTipoAsync();

            var sinTipo = await GuardarAsync(Datos("CUOTAS", "Cuotas", tipo: null, dias: 120, id: id));
            Assert.False(sinTipo.Ok);
            Assert.Contains("Para cambiar los días, elija el tipo.", sinTipo.Errores);

            var desactivada = await GuardarAsync(Datos("CUOTAS", "Cuotas viejas", tipo: null, dias: 90, id: id, activo: false));
            Assert.True(desactivada.Ok, string.Join(" ", desactivada.Errores));
            var guardada = await LeerAsync(id);
            Assert.Equal(("Cuotas viejas", "cuotas", 90, false), (guardada.Nombre, guardada.Tipo, guardada.DiasCredito, guardada.Activo));

            var corregida = await GuardarAsync(Datos("CUOTAS", "Crédito 120", dias: 120, id: id));
            Assert.True(corregida.Ok, string.Join(" ", corregida.Errores));
            Assert.Equal(("credito_dias", 120), ((await LeerAsync(id)).Tipo, (await LeerAsync(id)).DiasCredito));
        }

        [Theory]
        [InlineData(DatosBase.EmpresaA2)]   // otra empresa del mismo suscriptor
        [InlineData(DatosBase.EmpresaB)]    // empresa de otro suscriptor
        public async Task Una_empresa_no_ve_ni_cambia_las_condiciones_de_otra(int otraEmpresa)
        {
            var id = await CrearAsync();
            _bd.Tenant.IdTenant = DatosBase.TenantDe(otraEmpresa);
            _bd.Tenant.IdEmpresa = otraEmpresa;

            await using (var db = _bd.CrearConContexto(_bd.Tenant))
            {
                var servicio = new ServicioDeCondicionesDePago(db);
                Assert.Empty(await servicio.ListarAsync(otraEmpresa));
                Assert.Null(await servicio.ObtenerAsync(otraEmpresa, id));

                var r = await servicio.GuardarAsync(otraEmpresa, Datos("AJENA", "Ajena", dias: 10, id: id), "eva");
                Assert.False(r.Ok);
                Assert.Contains("La condición de pago no existe en esta empresa.", r.Errores);

                // Cada empresa tiene sus propios códigos: puede usar el mismo.
                Assert.Equal(3, await servicio.CargarSugeridosAsync(otraEmpresa, "eva"));
            }

            var intacta = await LeerAsync(id);
            Assert.Equal(("CRED30", A, 30), (intacta.Codigo, intacta.IdEmpresa, intacta.DiasCredito));
        }

        [Fact]
        public async Task Sin_empresa_en_la_sesion_no_se_crea_nada()
        {
            var r = await GuardarAsync(Datos(), idEmpresa: 0);
            Assert.False(r.Ok);

            await using var db = _bd.Crear();
            Assert.Equal(0, await new ServicioDeCondicionesDePago(db).CargarSugeridosAsync(0, "ana"));
            Assert.Equal(0, await db.CondicionesPago.CountAsync());
        }

        [Fact]
        public async Task Crear_y_cambiar_una_condicion_queda_en_la_bitacora_sin_persona()
        {
            var quien = new ContextoAuditoriaFijo { Usuario = "ana.admin", IdEmpresa = A };
            ApplicationDbContext Auditado() => _bd.Crear(new AuditoriaCambiosInterceptor(quien));

            int id;
            await using (var db = Auditado())
                id = (await new ServicioDeCondicionesDePago(db).GuardarAsync(A, Datos(), "ana")).Id;
            await using (var db = Auditado())
                Assert.True((await new ServicioDeCondicionesDePago(db).GuardarAsync(A, Datos(dias: 45, id: id), "ana")).Ok);

            await using var lectura = _bd.Crear();
            var filas = await lectura.BitacoraCambios.AsNoTracking().Where(b => b.Entidad == "condiciones_pago").OrderBy(b => b.IdBitacora).ToListAsync();

            Assert.All(filas, f =>
            {
                Assert.Equal(id, f.IdRegistro);
                Assert.Equal(A, f.IdEmpresa);
                Assert.Null(f.IdPersona);
                Assert.Equal(DatosBase.TenantA, f.IdTenant);
                Assert.Equal("ana.admin", f.Usuario);
            });
            Assert.Equal(OperacionesBitacora.Insert, filas[0].Operacion);
            Assert.Equal(new[] { "dias_credito" }, filas.Skip(1).Select(f => f.Campo!));
        }
    }
}
