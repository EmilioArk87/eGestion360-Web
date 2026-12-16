using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Models.Catalogos;
using eGestion360Web.Models.Facturacion;
using eGestion360Web.Services.Catalogos;
using eGestion360Web.Services.Eventos;

namespace eGestion360Web.Services.Facturacion
{
    public sealed class FacturacionService : IFacturacionService
    {
        private const string Lempira = "HNL";

        private readonly ApplicationDbContext _db;
        private readonly IDomainEventPublisher _events;
        private readonly ILogger<FacturacionService> _log;
        private readonly TimeProvider _reloj;

        public FacturacionService(
            ApplicationDbContext db,
            IDomainEventPublisher events,
            ILogger<FacturacionService> log,
            TimeProvider reloj)
        {
            _db = db;
            _events = events;
            _log = log;
            _reloj = reloj;
        }

        // ──────────────────────────────────────────────────────────────────
        //  EMITIR
        // ──────────────────────────────────────────────────────────────────

        public async Task<EmitirFacturaResult> EmitirAsync(EmitirFacturaInput input, CancellationToken ct = default)
        {
            var errores = new List<string>();

            // ── Validaciones de entrada ──
            if (input.IdEmpresa <= 0) errores.Add("Empresa requerida.");
            if (input.IdCliente <= 0) errores.Add("Cliente requerido.");
            if (input.Lineas == null || input.Lineas.Count == 0) errores.Add("La factura debe tener al menos una línea.");
            if (input.IdPuntoEmision <= 0) errores.Add("Elija el punto de emisión.");

            var tipoVenta = (input.TipoVenta ?? "").Trim().ToLowerInvariant();
            if (tipoVenta != FacturaTipoVenta.Contado && tipoVenta != FacturaTipoVenta.Credito)
                errores.Add($"Tipo de venta inválido: {input.TipoVenta}");

            if (tipoVenta == FacturaTipoVenta.Contado && !input.IdFormaPago.HasValue)
                errores.Add("Venta al contado requiere forma de pago.");
            if (tipoVenta == FacturaTipoVenta.Credito && !input.IdCondicionPago.HasValue)
                errores.Add("Venta a crédito requiere condición de pago.");

            if (errores.Count > 0) return new EmitirFacturaResult(false, null, null, null, errores);

            // ── Verificar referencias multitenant ──
            var cliente = await _db.Clientes.AsNoTracking()
                .FirstOrDefaultAsync(c => c.IdCliente == input.IdCliente && c.IdEmpresa == input.IdEmpresa && !c.Eliminado, ct);
            if (cliente is null) errores.Add("Cliente no existe en la empresa.");

            CondicionPago? condicion = null;
            if (input.IdCondicionPago.HasValue)
            {
                condicion = await _db.CondicionesPago.AsNoTracking()
                    .FirstOrDefaultAsync(c => c.IdCondicionPago == input.IdCondicionPago.Value && c.IdEmpresa == input.IdEmpresa && !c.Eliminado, ct);
                if (condicion is null) errores.Add("Condición de pago no existe en la empresa.");
                else if (!condicion.Activo) errores.Add($"La condición de pago «{condicion.Nombre}» está desactivada.");
                // Sin plazo, la factura a crédito vencería el mismo día en que se emite.
                else if (tipoVenta == FacturaTipoVenta.Credito && (condicion.Tipo == TipoDeCondicion.Contado.Clave || condicion.DiasCredito <= 0))
                    errores.Add($"La condición de pago «{condicion.Nombre}» no tiene días de plazo: no sirve para una venta a crédito.");
            }

            if (input.IdFormaPago.HasValue)
            {
                var forma = await _db.FormasPago.AsNoTracking()
                    .FirstOrDefaultAsync(f => f.IdFormaPago == input.IdFormaPago.Value && f.IdEmpresa == input.IdEmpresa && !f.Eliminado, ct);
                if (forma is null) errores.Add("Forma de pago no existe en la empresa.");
                else if (!forma.Activo) errores.Add($"La forma de pago «{forma.Nombre}» está desactivada.");
            }

            var emisor = await _db.FiscalDatosEmisor.AsNoTracking().FirstOrDefaultAsync(e => e.IdEmpresa == input.IdEmpresa, ct);
            if (emisor is null) errores.Add("Faltan los datos del emisor: complételos en Configuración fiscal.");

            // En otra moneda hace falta la tasa: va en la factura (Art. 11) y con ella se mide el monto del consumidor final.
            var moneda = string.IsNullOrWhiteSpace(input.Moneda) ? Lempira : input.Moneda.Trim().ToUpperInvariant();
            var tipoCambio = input.TipoCambio > 0 ? input.TipoCambio : 1m;
            if (moneda == Lempira) tipoCambio = 1m;
            else if (tipoCambio == 1m) errores.Add($"Escriba el tipo de cambio: cuántos lempiras vale 1 {moneda}.");

            if (errores.Count > 0) return new EmitirFacturaResult(false, null, null, null, errores);

            var tipoAdquirente = string.IsNullOrWhiteSpace(input.TipoAdquirente)
                ? ReglasDelAdquirente.TipoPorDefecto(cliente!.TipoAdquirente, cliente.IdentificadorFiscal)
                : input.TipoAdquirente.Trim().ToLowerInvariant();
            var exonerado = tipoAdquirente == TiposDeAdquirente.Exonerado;

            // ── Cargar impuestos referenciados (snapshot de tasas) ──
            input.Lineas ??= new List<EmitirFacturaLinea>();
            var idsImpuesto = input.Lineas.Where(l => l.IdImpuesto.HasValue).Select(l => l.IdImpuesto!.Value).Distinct().ToList();
            var impuestos = await _db.Impuestos.AsNoTracking()
                .Where(i => i.IdEmpresa == input.IdEmpresa && idsImpuesto.Contains(i.IdImpuesto) && !i.Eliminado)
                .ToDictionaryAsync(i => i.IdImpuesto, ct);

            // La base solo impide ligar una línea a un producto de otro suscriptor: la empresa se comprueba aquí.
            var idsProducto = input.Lineas.Where(l => l.IdProducto.HasValue).Select(l => l.IdProducto!.Value).Distinct().ToList();
            var productos = await _db.ProductosServicios.AsNoTracking()
                .Where(p => p.IdEmpresa == input.IdEmpresa && idsProducto.Contains(p.IdProducto) && !p.Eliminado)
                .ToDictionaryAsync(p => p.IdProducto, ct);

            // ── Construir detalle + totales server-side ──
            var detalle = new List<FacturaDetalle>();
            var alicuotaCero = new List<bool>();
            int linea = 0;

            foreach (var l in input.Lineas)
            {
                linea++;

                if (l.Cantidad <= 0)   errores.Add($"Línea {linea}: cantidad debe ser > 0.");
                if (l.PrecioUnitario < 0) errores.Add($"Línea {linea}: precio no puede ser negativo.");
                if (string.IsNullOrWhiteSpace(l.Descripcion)) errores.Add($"Línea {linea}: descripción requerida.");
                if (l.DescuentoPorc < 0 || l.DescuentoPorc > 100) errores.Add($"Línea {linea}: descuento fuera de rango (0..100).");

                if (l.IdProducto.HasValue)
                {
                    if (!productos.TryGetValue(l.IdProducto.Value, out var producto))
                        errores.Add($"Línea {linea}: el producto no existe en la empresa.");
                    else if (!producto.Activo)
                        errores.Add($"Línea {linea}: el producto {producto.Codigo} está desactivado.");
                }

                // Toda línea dice cómo tributa: una sin impuesto saldría como exenta sin que nadie lo haya decidido.
                decimal tasa = 0m;
                var esTasaCero = false;
                if (!l.IdImpuesto.HasValue)
                    errores.Add($"Línea {linea}: elija el impuesto (si no paga ISV, elija el exento).");
                else if (!impuestos.TryGetValue(l.IdImpuesto.Value, out var imp))
                    errores.Add($"Línea {linea}: impuesto no existe.");
                else if (!imp.Activo)
                    errores.Add($"Línea {linea}: el impuesto «{imp.Nombre}» está desactivado.");
                else if (imp.EsRetencion)
                    errores.Add($"Línea {linea}: «{imp.Nombre}» es una retención y no se usa como impuesto de una línea.");
                else if (!CalculoDeFactura.TasaAdmitida(imp.Tasa))
                    errores.Add($"Línea {linea}: la tasa de {imp.Tasa:0.##} % no está admitida; use exento, 15 % o 18 %.");
                else if (!TratamientoDeImpuesto.SirveEnUnaLinea(imp))
                    errores.Add($"Línea {linea}: «{imp.Nombre}» no se puede usar como impuesto de una línea.");
                else
                {
                    tasa = imp.Tasa;
                    esTasaCero = imp.EsTasaCero;
                }
                alicuotaCero.Add(esTasaCero);

                // Los importes se ponen después, cuando se conocen todas las líneas (el descuento global se reparte entre ellas)
                detalle.Add(new FacturaDetalle
                {
                    NumeroLinea     = linea,
                    IdProducto      = l.IdProducto,
                    Descripcion     = l.Descripcion.Trim(),
                    Cantidad        = l.Cantidad,
                    PrecioUnitario  = l.PrecioUnitario,
                    DescuentoPorc   = l.DescuentoPorc,
                    IdImpuesto      = l.IdImpuesto,
                    ImpuestoTasa    = tasa
                });
            }

            if (errores.Count > 0) return new EmitirFacturaResult(false, null, null, null, errores);

            // ── Totales de líneas y cabecera (ver CalculoDeFactura) ──
            var descuentoGlobal = Math.Round(Math.Max(0m, input.DescuentoGlobal), 2, MidpointRounding.AwayFromZero);
            var retencion       = Math.Max(0m, input.Retencion);

            var subtotal = detalle.Sum(d => CalculoDeFactura.BaseDeLinea(d.Cantidad, d.PrecioUnitario, d.DescuentoPorc));
            if (descuentoGlobal > subtotal)
                return new EmitirFacturaResult(false, null, null, null,
                    new[] { $"El descuento global ({descuentoGlobal:N2}) no puede superar el subtotal ({subtotal:N2})." });

            var totales = CalculoDeFactura.Calcular(
                detalle.Select((d, i) => new LineaACalcular(d.Cantidad, d.PrecioUnitario, d.DescuentoPorc, d.ImpuestoTasa, alicuotaCero[i])).ToList(),
                descuentoGlobal, retencion, exonerado);

            for (var i = 0; i < detalle.Count; i++)
            {
                detalle[i].BaseImponible = totales.Lineas[i].BaseImponible;
                detalle[i].MontoImpuesto = totales.Lineas[i].MontoImpuesto;
                detalle[i].TotalLinea    = totales.Lineas[i].TotalLinea;
                detalle[i].ImpuestoTasa  = totales.Lineas[i].TasaCobrada;
                detalle[i].ClaseIsv      = totales.Lineas[i].Clase;
            }

            // ── Datos del comprador (se validan antes de reservar el número) ──
            var (adquirente, erroresAdquirente) = ReglasDelAdquirente.Resolver(
                tipoAdquirente,
                input.Adquirente ?? new DatosDelAdquirente(),
                new FichaDelAdquirente(cliente!.RazonSocial, cliente.IdentificadorFiscal, cliente.TipoAdquirente),
                Math.Round(totales.ImporteDeLaOperacion * tipoCambio, 2, MidpointRounding.AwayFromZero),
                emisor!.MontoIdentificacionConsumidor);
            if (adquirente is null) return new EmitirFacturaResult(false, null, null, null, erroresAdquirente);

            // ── Una sola transacción: número, factura y evento se guardan juntos o no se guarda nada ──
            await using var transaccion = await _db.Database.BeginTransactionAsync(ct);

            // ── Reservar número atómicamente (si algo falla más abajo, se deshace con la transacción y no se consume) ──
            var reserva = await ReservaFiscal.ReservarAsync(
                _db, input.IdEmpresa, input.IdPuntoEmision, TipoDocumentoFiscal.Factura, input.FechaEmision, input.NumeroImpreso, _reloj, ct);
            if (reserva.Error is not null) return new EmitirFacturaResult(false, null, null, null, new[] { reserva.Error });

            // ── Calcular fecha de vencimiento ──
            DateTime? fechaVenc = null;
            if (tipoVenta == FacturaTipoVenta.Credito && condicion is not null)
                fechaVenc = input.FechaEmision.AddDays(condicion.DiasCredito);

            // ── Crear factura ──
            var now = DateTime.UtcNow;
            var factura = new Factura
            {
                IdEmpresa        = input.IdEmpresa,
                Estado           = FacturaEstado.Emitida,
                TipoVenta        = tipoVenta,
                Serie            = reserva.Prefijo,
                Numero           = reserva.Numero,
                CaiNumero        = reserva.Autorizacion!.Cai,
                IdAutorizacion   = reserva.Autorizacion.IdAutorizacion,
                NumeroFiscal     = reserva.NumeroFiscal,
                DatosFiscales    = CopiaDeDatosFiscales(emisor!, reserva),
                IdCliente        = input.IdCliente,
                TipoAdquirente          = adquirente.Tipo,
                AdquirenteNombre        = adquirente.Nombre,
                AdquirenteTipoDocumento = adquirente.TipoDocumento,
                AdquirenteDocumento     = adquirente.Documento,
                OrdenCompraExenta       = adquirente.OrdenCompraExenta,
                ConstanciaExonerado     = adquirente.ConstanciaExonerado,
                RegistroAgroindustrial  = adquirente.RegistroAgroindustrial,
                FechaEmision     = input.FechaEmision,
                FechaVencimiento = fechaVenc,
                IdFormaPago      = input.IdFormaPago,
                IdCondicionPago  = input.IdCondicionPago,
                Moneda           = moneda,
                TipoCambio       = tipoCambio,
                Subtotal         = totales.Subtotal,
                DescuentoGlobal  = totales.DescuentoGlobal,
                BaseImponible    = totales.BaseImponible,
                Isv15            = totales.Isv15,
                Isv18            = totales.Isv18,
                Exento           = totales.Exento,
                Exonerado        = totales.Exonerado,
                TasaCero         = totales.TasaCero,
                Retencion        = totales.Retencion,
                Total            = totales.Total,
                SaldoPendiente   = tipoVenta == FacturaTipoVenta.Credito ? totales.Total : 0m,
                Observaciones    = input.Observaciones,
                CreadoPor        = input.Usuario,
                FechaCreacion    = now,
                Detalle          = detalle
            };

            _db.Set<Factura>().Add(factura);

            // ── Persistir primero para obtener IdFactura ──
            await _db.SaveChangesAsync(ct);

            // ── Publicar evento al outbox y commitear ──
            var eventType = tipoVenta == FacturaTipoVenta.Contado
                ? "factura.emitida.contado"
                : "factura.emitida.credito";

            _events.Publish(
                idEmpresa: input.IdEmpresa,
                eventType: eventType,
                aggregateType: "factura",
                aggregateId: factura.IdFactura.ToString(),
                payload: new
                {
                    factura_id        = factura.IdFactura,
                    cliente_id        = factura.IdCliente,
                    serie             = factura.Serie,
                    numero            = factura.Numero,
                    numero_fiscal     = factura.NumeroFiscal,
                    cai_numero        = factura.CaiNumero,
                    fecha_emision     = factura.FechaEmision,
                    fecha_vencimiento = factura.FechaVencimiento,
                    tipo_venta        = factura.TipoVenta,
                    forma_pago_id     = factura.IdFormaPago,
                    condicion_pago_id = factura.IdCondicionPago,
                    moneda            = factura.Moneda,
                    tipo_cambio       = factura.TipoCambio,
                    subtotal          = factura.Subtotal,
                    descuento_global  = factura.DescuentoGlobal,
                    base_imponible    = factura.BaseImponible,
                    isv_15            = factura.Isv15,
                    isv_18            = factura.Isv18,
                    exento            = factura.Exento,
                    exonerado         = factura.Exonerado,
                    tasa_cero         = factura.TasaCero,
                    tipo_adquirente   = factura.TipoAdquirente,
                    retencion         = factura.Retencion,
                    total             = factura.Total,
                    lineas = detalle.Select(d => new
                    {
                        numero_linea    = d.NumeroLinea,
                        producto_id     = d.IdProducto,
                        descripcion     = d.Descripcion,
                        cantidad        = d.Cantidad,
                        precio_unitario = d.PrecioUnitario,
                        descuento_porc  = d.DescuentoPorc,
                        impuesto_id     = d.IdImpuesto,
                        impuesto_tasa   = d.ImpuestoTasa,
                        clase_isv       = d.ClaseIsv,
                        base_imponible  = d.BaseImponible,
                        monto_impuesto  = d.MontoImpuesto,
                        total_linea     = d.TotalLinea
                    }).ToList()
                },
                occurredAt: factura.FechaEmision
            );

            await _db.SaveChangesAsync(ct);
            await transaccion.CommitAsync(ct);

            _log.LogInformation("Factura emitida {Numero} (id {Id}) empresa {Emp} total {Total}",
                factura.NumeroFiscal, factura.IdFactura, factura.IdEmpresa, factura.Total);

            return new EmitirFacturaResult(true, factura.IdFactura, factura.Serie, factura.Numero, Array.Empty<string>());
        }

        /// <summary>
        /// Lo que se imprime junto al número, tal como está hoy: la factura lo conserva aunque después cambien los datos del
        /// emisor, el establecimiento o la autorización.
        /// </summary>
        private static string CopiaDeDatosFiscales(FiscalDatosEmisor emisor, NumeroReservado reserva)
        {
            var autorizacion = reserva.Autorizacion!;
            var punto = reserva.Punto!;
            var establecimiento = punto.Establecimiento;

            return JsonSerializer.Serialize(new
            {
                version = 1,
                emisor = new
                {
                    rtn = emisor.Rtn,
                    razonSocial = emisor.RazonSocial,
                    nombreComercial = emisor.NombreComercial,
                    direccion = emisor.Direccion,
                    telefono = emisor.Telefono,
                    correo = emisor.Correo
                },
                establecimiento = new
                {
                    codigo = establecimiento.Codigo,
                    nombre = establecimiento.Nombre,
                    direccion = establecimiento.Direccion,
                    telefono = establecimiento.Telefono
                },
                puntoEmision = new { codigo = punto.Codigo, nombre = punto.Nombre, tipo = punto.Tipo },
                autorizacion = new
                {
                    cai = autorizacion.Cai,
                    modalidad = autorizacion.Modalidad,
                    rangoInicial = NumeracionFiscal.Componer(reserva.Prefijo, autorizacion.RangoInicial),
                    rangoFinal = NumeracionFiscal.Componer(reserva.Prefijo, autorizacion.RangoFinal),
                    fechaLimiteEmision = autorizacion.FechaLimiteEmision.ToString("yyyy-MM-dd")
                }
            });
        }

        // ──────────────────────────────────────────────────────────────────
        //  ANULAR
        // ──────────────────────────────────────────────────────────────────

        public async Task<AnularFacturaResult> AnularAsync(AnularFacturaInput input, CancellationToken ct = default)
        {
            var errores = new List<string>();

            if (input.IdEmpresa <= 0) errores.Add("Empresa requerida.");
            if (input.IdFactura <= 0) errores.Add("Factura requerida.");
            if (string.IsNullOrWhiteSpace(input.Motivo)) errores.Add("Motivo de anulación requerido.");
            if (errores.Count > 0) return new AnularFacturaResult(false, errores);

            var factura = await _db.Set<Factura>()
                .FirstOrDefaultAsync(f => f.IdFactura == input.IdFactura && f.IdEmpresa == input.IdEmpresa && !f.Eliminado, ct);

            if (factura is null) return new AnularFacturaResult(false, new[] { "Factura no encontrada." });

            if (factura.Estado == FacturaEstado.Anulada)
                return new AnularFacturaResult(false, new[] { "La factura ya está anulada." });

            if (factura.Estado == FacturaEstado.ParcialmentePagada || factura.Estado == FacturaEstado.Pagada)
                return new AnularFacturaResult(false, new[] { "No se puede anular: la factura ya tiene pagos aplicados. Emita una nota de crédito en su lugar." });

            var now = DateTime.UtcNow;
            factura.Estado            = FacturaEstado.Anulada;
            factura.MotivoAnulacion   = input.Motivo.Trim();
            factura.FechaAnulacion    = now;
            factura.ModificadoPor     = input.Usuario;
            factura.FechaModificacion = now;
            factura.SaldoPendiente    = 0m;

            _events.Publish(
                idEmpresa: input.IdEmpresa,
                eventType: "factura.anulada",
                aggregateType: "factura",
                aggregateId: factura.IdFactura.ToString(),
                payload: new
                {
                    factura_id = factura.IdFactura,
                    serie      = factura.Serie,
                    numero     = factura.Numero,
                    motivo     = factura.MotivoAnulacion,
                    total      = factura.Total
                },
                occurredAt: now
            );

            await _db.SaveChangesAsync(ct);

            _log.LogInformation("Factura {Serie}-{Numero} (id {Id}) anulada", factura.Serie, factura.Numero, factura.IdFactura);
            return new AnularFacturaResult(true, Array.Empty<string>());
        }
    }
}
