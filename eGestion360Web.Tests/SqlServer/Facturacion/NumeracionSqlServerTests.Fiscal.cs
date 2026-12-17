using eGestion360Web.Models.Facturacion;
using eGestion360Web.Services.Facturacion;
using eGestion360Web.Tests.Infra;

namespace eGestion360Web.Tests.SqlServer.Facturacion
{
    /// <summary>
    /// La configuración fiscal y las dos modalidades: con autoimpresor numera el sistema; con imprenta el número lo trae el
    /// formulario preimpreso y solo se acepta el que sigue. Usa el mismo armado que el resto de la numeración.
    /// </summary>
    public partial class NumeracionSqlServerTests
    {
        private EmitirFacturaInput Formulario(PuntoDePrueba punto, int? numeroImpreso, DateTime? fecha = null)
        {
            var input = FacturaContado(EmpresaA, punto);
            input.NumeroImpreso = numeroImpreso;
            if (fecha is not null) input.FechaEmision = fecha.Value;
            return input;
        }

        [FactSqlServer]
        public async Task Con_imprenta_solo_se_acepta_el_numero_que_sigue()
        {
            await using var banco = new Banco(Entorno.Cadena);
            // El talonario ya iba en uso: el 00000001 se emitió antes de pasar al sistema
            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "201", modalidad: ModalidadFiscal.Imprenta, proximo: 2);

            Task<string> Rechazo(int? numero) => RechazoAsync(banco, TenantA, EmpresaA, Formulario(punto, numero));

            Assert.Contains("El que sigue es 00000002", await Rechazo(null));
            Assert.Contains("el siguiente formulario es 00000002", await Rechazo(3));
            Assert.Contains("El número 00000001 no es el que sigue", await Rechazo(1));
            Assert.Equal(2, await ProximoDelCai(TenantA, punto.IdAutorizacion));
            Assert.Equal(0, await FacturasDe(TenantA, punto));

            Assert.Equal(2, await EmitirAsync(banco, TenantA, EmpresaA, Formulario(punto, 2)));
            Assert.Contains("el siguiente formulario es 00000003", await Rechazo(2));
            Assert.Equal(3, await EmitirAsync(banco, TenantA, EmpresaA, Formulario(punto, 3)));

            Assert.Equal(4, await ProximoDelCai(TenantA, punto.IdAutorizacion));
            Assert.Equal(2, await FacturasDe(TenantA, punto));
            Assert.Equal(1, await Contar(TenantA, "SELECT COUNT(*) FROM dbo.facturas WHERE numero_fiscal = '201-001-01-00000003'"));
        }

        [FactSqlServer]
        public async Task Varias_personas_que_cargan_el_mismo_formulario_a_la_vez_solo_dejan_una_factura()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "202", modalidad: ModalidadFiscal.Imprenta);

            var resultados = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(async () =>
            {
                await using var p = banco.Abrir(TenantA, EmpresaA);
                return await p.Facturas.EmitirAsync(Formulario(punto, 1));
            })));

            Assert.Single(resultados, r => r.Ok);
            Assert.Equal(1, await FacturasDe(TenantA, punto));
            Assert.Equal(2, await ProximoDelCai(TenantA, punto.IdAutorizacion));
        }

        [FactSqlServer]
        public async Task Un_formulario_preimpreso_danado_se_anula_y_su_numero_no_vuelve_a_salir()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "203", modalidad: ModalidadFiscal.Imprenta);
            await EmitirAsync(banco, TenantA, EmpresaA, Formulario(punto, 1));

            async Task<ResultadoFiscal> Anular(PuntoDePrueba donde, int numero, string? motivo)
            {
                await using var p = banco.Abrir(TenantA, EmpresaA);
                return await p.Fiscal.AnularFormularioAsync(EmpresaA, donde.IdPunto, numero, Hoy.ToDateTime(TimeOnly.MinValue), motivo, "pruebas");
            }

            var saltado = await Anular(punto, 3, "se manchó");
            Assert.False(saltado.Ok);
            Assert.Contains("no es el que sigue", Assert.Single(saltado.Errores));
            var sinMotivo = await Anular(punto, 2, "  ");
            Assert.False(sinMotivo.Ok);
            Assert.Contains("El motivo es obligatorio", Assert.Single(sinMotivo.Errores));
            Assert.Equal(2, await ProximoDelCai(TenantA, punto.IdAutorizacion));

            var anulado = await Anular(punto, 2, "se manchó");
            Assert.True(anulado.Ok, string.Join("; ", anulado.Errores));
            Assert.Equal(1, await Contar(TenantA,
                $"SELECT COUNT(*) FROM dbo.fiscal_numeros_anulados WHERE id_autorizacion = {punto.IdAutorizacion} " +
                "AND numero = 2 AND numero_fiscal = '203-001-01-00000002' AND motivo = N'se manchó'"));

            Assert.Contains("el siguiente formulario es 00000003", await RechazoAsync(banco, TenantA, EmpresaA, Formulario(punto, 2)));
            Assert.Equal(3, await EmitirAsync(banco, TenantA, EmpresaA, Formulario(punto, 3)));

            // Con autoimpresor no hay formularios sueltos que anular, y el intento no consume número
            var propio = await CrearPuntoAsync(banco, TenantA, EmpresaA, "204");
            var rechazo = await Anular(propio, 1, "prueba");
            Assert.False(rechazo.Ok);
            Assert.Contains("modalidad imprenta", Assert.Single(rechazo.Errores));
            Assert.Equal(1, await ProximoDelCai(TenantA, propio.IdAutorizacion));
            Assert.Equal(0, await Contar(TenantA, $"SELECT COUNT(*) FROM dbo.fiscal_numeros_anulados WHERE id_autorizacion = {propio.IdAutorizacion}"));
        }

        [FactSqlServer]
        public async Task Con_imprenta_se_carga_tarde_un_formulario_fechado_dentro_del_plazo()
        {
            // 20 de diciembre, 09:00 en Honduras
            var reloj = new RelojFijo(new DateTimeOffset(2026, 12, 20, 15, 0, 0, TimeSpan.Zero));
            await using var banco = new Banco(Entorno.Cadena, reloj);
            var limite = new DateOnly(2026, 12, 10);
            var imprenta = await CrearPuntoAsync(banco, TenantA, EmpresaA, "205", modalidad: ModalidadFiscal.Imprenta, limite: limite);
            var propio = await CrearPuntoAsync(banco, TenantA, EmpresaA, "206", limite: limite);
            var vigente = await CrearPuntoAsync(banco, TenantA, EmpresaA, "207", modalidad: ModalidadFiscal.Imprenta, limite: new DateOnly(2027, 1, 31));

            // Antes de cargar nada, la pantalla ofrece el talonario vencido (marcado) y no el CAI vencido de autoimpresor
            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                var puntos = await p.Fiscal.PuntosParaEmitirAsync(EmpresaA, TipoDocumentoFiscal.Factura);
                Assert.True(Assert.Single(puntos, x => x.IdPuntoEmision == imprenta.IdPunto).Vencida);
                Assert.DoesNotContain(puntos, x => x.IdPuntoEmision == propio.IdPunto);
                Assert.False(Assert.Single(puntos, x => x.IdPuntoEmision == vigente.IdPunto).Vencida);
            }

            Assert.Equal(1, await EmitirAsync(banco, TenantA, EmpresaA, Formulario(imprenta, 1, new DateTime(2026, 12, 9))));
            Assert.Contains("fecha límite 10/12/2026", await RechazoAsync(banco, TenantA, EmpresaA, Formulario(imprenta, 2, new DateTime(2026, 12, 11))));
            Assert.Contains("no puede ser futura", await RechazoAsync(banco, TenantA, EmpresaA, Formulario(vigente, 1, new DateTime(2026, 12, 21))));
            Assert.Contains("está vencido", await RechazoAsync(banco, TenantA, EmpresaA, Formulario(propio, null, new DateTime(2026, 12, 9))));

            Assert.Equal(2, await ProximoDelCai(TenantA, imprenta.IdAutorizacion));
            Assert.Equal(1, await ProximoDelCai(TenantA, vigente.IdAutorizacion));
            Assert.Equal(1, await ProximoDelCai(TenantA, propio.IdAutorizacion));
        }

        [FactSqlServer]
        public async Task Con_autoimpresor_el_numero_escrito_se_ignora()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "208");

            Assert.Equal(1, await EmitirAsync(banco, TenantA, EmpresaA, Formulario(punto, 500)));
            Assert.Equal(2, await ProximoDelCai(TenantA, punto.IdAutorizacion));
        }

        [FactSqlServer]
        public async Task Al_agotarse_un_rango_la_emision_pasa_al_cai_siguiente()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var punto = await CrearPuntoAsync(banco, TenantA, EmpresaA, "209", rangoFinal: 1, cai: "CAI-PRIMERO");
            var relevo = await AgregarCaiAsync(banco, TenantA, EmpresaA, punto.IdPunto, ModalidadFiscal.Autoimpresor,
                rangoInicial: 2, rangoFinal: 10, proximo: null, limite: null, cai: "CAI-RELEVO");

            Assert.Equal(1, await EmitirAsync(banco, TenantA, EmpresaA, FacturaContado(EmpresaA, punto)));
            Assert.Equal(2, await EmitirAsync(banco, TenantA, EmpresaA, FacturaContado(EmpresaA, punto)));

            Assert.Equal(2, await ProximoDelCai(TenantA, punto.IdAutorizacion));
            Assert.Equal(3, await ProximoDelCai(TenantA, relevo));
            Assert.Equal(1, await Contar(TenantA, $"SELECT COUNT(*) FROM dbo.facturas WHERE serie = '{punto.Prefijo}' AND numero = 2 AND cai_numero = 'CAI-RELEVO'"));
        }

        [FactSqlServer]
        public async Task Sin_datos_del_emisor_no_se_emite()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var empresa = await _bd.CrearEmpresaSinEmisorAsync(TenantA, "N_SE");
            var punto = await CrearPuntoAsync(banco, TenantA, empresa, "001");

            Assert.Contains("Faltan los datos del emisor", await RechazoAsync(banco, TenantA, empresa, FacturaContado(empresa, punto)));
            Assert.Equal(1, await ProximoDelCai(TenantA, punto.IdAutorizacion));
        }

        [FactSqlServer]
        public async Task La_configuracion_se_valida_y_no_deja_rangos_que_se_pisen_ni_numeros_repetidos()
        {
            await using var banco = new Banco(Entorno.Cadena);
            var empresa = await _bd.CrearEmpresaSinEmisorAsync(TenantA, "N_CFG");
            await _bd.SembrarExentoAsync(TenantA, empresa);

            async Task<ResultadoFiscal> Hacer(Func<IConfiguracionFiscalService, Task<ResultadoFiscal>> accion)
            {
                await using var p = banco.Abrir(TenantA, empresa);
                return await accion(p.Fiscal);
            }

            async Task<int> Bien(Func<IConfiguracionFiscalService, Task<ResultadoFiscal>> accion)
            {
                var r = await Hacer(accion);
                Assert.True(r.Ok, string.Join("; ", r.Errores));
                return r.Id;
            }

            async Task Mal(string motivo, Func<IConfiguracionFiscalService, Task<ResultadoFiscal>> accion)
            {
                var r = await Hacer(accion);
                Assert.False(r.Ok);
                Assert.Contains(motivo, string.Join("; ", r.Errores));
            }

            // Emisor
            await Mal("El RTN tiene 14 dígitos", s => s.GuardarEmisorAsync(empresa, new("0801-1999", "Mi empresa", null, "Centro", null, null), "pruebas"));
            await Mal("El correo no tiene un formato válido", s => s.GuardarEmisorAsync(empresa, new("08011999123456", "Mi empresa", null, "Centro", null, "sin-arroba"), "pruebas"));
            var emisor = await Bien(s => s.GuardarEmisorAsync(empresa, new("0801-1999-123456", "Mi empresa", null, "Centro", null, null), "pruebas"));
            Assert.Equal(emisor, await Bien(s => s.GuardarEmisorAsync(empresa, new("08011999123456", "Mi empresa S.A.", "La tienda", "Centro", "2222-0000", "a@b.hn"), "pruebas")));
            Assert.Equal(1, await Contar(TenantA, $"SELECT COUNT(*) FROM dbo.fiscal_datos_emisor WHERE id_empresa = {empresa} AND rtn = '08011999123456' AND razon_social = 'Mi empresa S.A.'"));

            // Establecimiento y punto
            await Mal("3 dígitos", s => s.GuardarEstablecimientoAsync(empresa, new(0, "1", "Casa matriz", "Centro", null, true), "pruebas"));
            var establecimiento = await Bien(s => s.GuardarEstablecimientoAsync(empresa, new(0, "000", "Casa matriz", "Centro", null, true), "pruebas"));
            await Mal("Ya existe el establecimiento 000", s => s.GuardarEstablecimientoAsync(empresa, new(0, "000", "Otra", "Centro", null, true), "pruebas"));
            await Mal("fijo o móvil", s => s.GuardarPuntoAsync(empresa, new(0, establecimiento, "001", "Caja", "otro", true), "pruebas"));
            var punto = await Bien(s => s.GuardarPuntoAsync(empresa, new(0, establecimiento, "001", "Caja", TipoPuntoEmision.Fijo, true), "pruebas"));
            await Mal("ya tiene el punto 001", s => s.GuardarPuntoAsync(empresa, new(0, establecimiento, "001", "Otra caja", TipoPuntoEmision.Fijo, true), "pruebas"));

            // CAI
            var limite = Hoy.AddYears(1);
            DatosDeAutorizacion Cai(int desde, int hasta, int? proximo = null, string cai = "ABC123-DEF456", DateOnly? hastaCuando = null, string modalidad = ModalidadFiscal.Autoimpresor)
                => new(punto, TipoDocumentoFiscal.Factura, modalidad, cai, desde, hasta, proximo, hastaCuando ?? limite);

            await Mal("El CAI son letras", s => s.RegistrarCaiAsync(empresa, Cai(1, 100, cai: "ab"), "pruebas"));
            await Mal("El rango va de menor a mayor", s => s.RegistrarCaiAsync(empresa, Cai(100, 1), "pruebas"));
            await Mal("dentro del rango", s => s.RegistrarCaiAsync(empresa, Cai(1, 100, proximo: 101), "pruebas"));
            await Mal("ya está vencido", s => s.RegistrarCaiAsync(empresa, Cai(1, 100, hastaCuando: Hoy.AddDays(-1)), "pruebas"));
            var primero = await Bien(s => s.RegistrarCaiAsync(empresa, Cai(1, 100, proximo: 5, cai: "abc123-def456"), "pruebas"));
            await Mal("se cruza", s => s.RegistrarCaiAsync(empresa, Cai(50, 150, cai: "OTRO-CAI-1"), "pruebas"));

            // Con un CAI registrado, los códigos ya forman parte de los números
            await Mal("El código no se puede cambiar", s => s.GuardarEstablecimientoAsync(empresa, new(establecimiento, "009", "Casa matriz", "Centro", null, true), "pruebas"));
            await Mal("no se pueden cambiar", s => s.GuardarPuntoAsync(empresa, new(punto, establecimiento, "009", "Caja", TipoPuntoEmision.Fijo, true), "pruebas"));
            await Bien(s => s.GuardarPuntoAsync(empresa, new(punto, establecimiento, "001", "Caja principal", TipoPuntoEmision.Fijo, true), "pruebas"));

            await using (var p = banco.Abrir(TenantA, empresa))
            {
                var ofrecido = Assert.Single(await p.Fiscal.PuntosParaEmitirAsync(empresa, TipoDocumentoFiscal.Factura));
                Assert.Equal((punto, "000-001-01", 5, "ABC123-DEF456", 96), (ofrecido.IdPuntoEmision, ofrecido.Prefijo, ofrecido.Proximo, ofrecido.Cai, ofrecido.Restantes));
            }

            var elPunto = new PuntoDePrueba(punto, "000-001-01", primero, "000");
            Assert.Equal(5, await EmitirAsync(banco, TenantA, empresa, FacturaContado(empresa, elPunto)));

            // Cancelar y corregir: el CAI nuevo no puede volver a dar un número ya usado
            await Mal("El motivo es obligatorio", s => s.CancelarCaiAsync(empresa, primero, "", "pruebas"));
            await Bien(s => s.CancelarCaiAsync(empresa, primero, "mal registrado", "pruebas"));
            await Mal("ya estaba cancelada", s => s.CancelarCaiAsync(empresa, primero, "otra vez", "pruebas"));
            Assert.Contains("No hay un CAI registrado", await RechazoAsync(banco, TenantA, empresa, FacturaContado(empresa, elPunto)));
            await Mal("El número 00000005 ya se usó", s => s.RegistrarCaiAsync(empresa, Cai(1, 100, proximo: 5), "pruebas"));
            await Bien(s => s.RegistrarCaiAsync(empresa, Cai(1, 100, proximo: 6), "pruebas"));
            Assert.Equal(6, await EmitirAsync(banco, TenantA, empresa, FacturaContado(empresa, elPunto)));

            // Otra empresa del mismo suscriptor no puede tocar lo de esta
            await using (var p = banco.Abrir(TenantA, EmpresaA))
            {
                Assert.False((await p.Fiscal.CancelarCaiAsync(EmpresaA, primero, "ajeno", "pruebas")).Ok);
                Assert.False((await p.Fiscal.GuardarPuntoAsync(EmpresaA, new(punto, establecimiento, "001", "Mía", TipoPuntoEmision.Fijo, true), "pruebas")).Ok);
                Assert.False((await p.Fiscal.RegistrarCaiAsync(EmpresaA, Cai(200, 300), "pruebas")).Ok);
            }

            await using (var p = banco.Abrir(TenantA, empresa))
            {
                var resumen = await p.Fiscal.ResumenAsync(empresa);
                Assert.Equal("08011999123456", resumen.Emisor!.Rtn);
                Assert.Equal(2, Assert.Single(Assert.Single(resumen.Establecimientos).Puntos).Autorizaciones.Count);
                Assert.Empty(resumen.Avisos);
            }
        }
    }
}
