using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Models.Facturacion;
using eGestion360Web.Services.Catalogos;
using eGestion360Web.Services.Eventos;

namespace eGestion360Web.Services.Facturacion
{
    public sealed class NotaService : INotaService
    {
        private readonly ApplicationDbContext _db;
        private readonly IDomainEventPublisher _events;
        private readonly ILogger<NotaService> _log;
        private readonly TimeProvider _reloj;

        public NotaService(ApplicationDbContext db, IDomainEventPublisher events, ILogger<NotaService> log, TimeProvider reloj)
        {
            _db = db;
            _events = events;
            _log = log;
            _reloj = reloj;
        }

        // ──────────────────────────────────────────────────────────────────
        //  EMITIR
        // ──────────────────────────────────────────────────────────────────

        public async Task<EmitirNotaResult> EmitirAsync(EmitirNotaInput input, CancellationToken ct = default)
        {
            var errores = new List<string>();
            var tipo = (input.Tipo ?? "").Trim().ToLowerInvariant();
            var esCredito = tipo == NotaTipo.Credito;

            if (input.IdEmpresa <= 0) errores.Add("Empresa requerida.");
            if (input.IdFacturaOrigen <= 0) errores.Add("Factura de origen requerida.");
            if (input.IdPuntoEmision <= 0) errores.Add("Elija el punto de emisión.");
            if (!esCredito && tipo != NotaTipo.Debito) errores.Add("El tipo debe ser crédito o débito.");

            var motivo = (input.Motivo ?? "").Trim();
            if (motivo.Length == 0) errores.Add("Escriba el motivo de la nota.");
            else if (motivo.Length > 500) errores.Add("El motivo admite hasta 500 caracteres.");
            if (input.Observaciones is { Length: > 500 }) errores.Add("Las observaciones admiten hasta 500 caracteres.");

            if (esCredito)
            {
                if (string.IsNullOrWhiteSpace(input.Receptor?.Nombre)) errores.Add("Escriba el nombre de quien recibe la nota de crédito.");
                else if (input.Receptor!.Nombre!.Trim().Length > 200) errores.Add("El nombre de quien recibe la nota admite hasta 200 caracteres.");
                if (input.Receptor?.Documento is { Length: > 50 }) errores.Add("El documento de quien recibe la nota admite hasta 50 caracteres.");
                if (input.Receptor?.TipoDocumento is { Length: > 20 }) errores.Add("El tipo de documento de quien recibe la nota no es válido.");
            }
            if (errores.Count > 0) return Rechazo(errores);

            var factura = await _db.Facturas.Include(f => f.Detalle)
                .FirstOrDefaultAsync(f => f.IdFactura == input.IdFacturaOrigen && f.IdEmpresa == input.IdEmpresa && !f.Eliminado, ct);
            if (factura is null) return Rechazo("La factura de origen no existe.");
            if (factura.Estado == FacturaEstado.Anulada) return Rechazo("La factura de origen está anulada.");
            if (factura.Estado == FacturaEstado.Borrador) return Rechazo("La factura de origen todavía no está emitida.");

            var cliente = await _db.Clientes.AsNoTracking()
                .FirstOrDefaultAsync(c => c.IdCliente == factura.IdCliente && c.IdEmpresa == input.IdEmpresa, ct);
            if (cliente is null) return Rechazo("El cliente de la factura no existe en la empresa.");

            var emisor = await _db.FiscalDatosEmisor.AsNoTracking().FirstOrDefaultAsync(e => e.IdEmpresa == input.IdEmpresa, ct);
            if (emisor is null) return Rechazo("Faltan los datos del emisor: complételos en Configuración fiscal.");

            var fecha = input.FechaEmision == default
                ? ZonaHorariaHonduras.Hoy(_reloj).ToDateTime(TimeOnly.MinValue)
                : input.FechaEmision;
            if (fecha.Date < factura.FechaEmision.Date)
                return Rechazo($"La nota no puede tener fecha anterior a la de la factura ({factura.FechaEmision:dd/MM/yyyy}).");

            // Las líneas de una nota de débito no dependen de lo que ya hay en la factura: se calculan antes de abrir la transacción.
            ResultadoDeNota? debito = null;
            if (!esCredito)
            {
                var (lineas, erroresDeLinea) = await LineasDeDebitoAsync(input, ct);
                if (erroresDeLinea.Count > 0) return Rechazo(erroresDeLinea);
                debito = CalculoDeNota.Debito(lineas, factura.TipoAdquirente == TiposDeAdquirente.Exonerado);
                if (!debito.Ok) return Rechazo(debito.Errores);
            }

            // Una sola transacción: número, nota, líneas, saldo de la factura y evento se guardan juntos o no se guarda nada.
            await using var transaccion = await _db.Database.BeginTransactionAsync(ct);

            // Una factura recibe un movimiento a la vez: el segundo espera y ve lo que dejó el primero.
            await _db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT id_factura FROM facturas WITH (UPDLOCK, ROWLOCK) WHERE id_factura = {factura.IdFactura}", ct);
            await _db.Entry(factura).ReloadAsync(ct);
            if (factura.Estado == FacturaEstado.Anulada) return Rechazo("La factura de origen está anulada.");

            var antes = await SaldoDeFactura.LeerAsync(_db, factura, null, ct);

            ResultadoDeNota calculo;
            RepartoDelDinero reparto = default;
            if (esCredito)
            {
                calculo = await CalcularCreditoAsync(factura, input, ct);
                if (!calculo.Ok) return Rechazo(calculo.Errores);

                var anterior = await OrigenDeNota.ImporteAcreditadoAsync(_db, factura, ct);
                var tope = factura.Total + factura.Retencion;
                if (anterior + calculo.Totales!.Monto > tope)
                    return Rechazo($"Las notas de crédito ({anterior + calculo.Totales.Monto:N2}) no pueden superar el importe de la factura ({tope:N2}).");

                reparto = CalculoDeNota.Repartir(calculo.Totales.Monto, antes.Saldo, antes.CobradoNeto);
            }
            else
            {
                calculo = debito!;
            }
            var totales = calculo.Totales!;

            var tipoDocumento = esCredito ? TipoDocumentoFiscal.NotaCredito : TipoDocumentoFiscal.NotaDebito;
            var reserva = await ReservaFiscal.ReservarAsync(
                _db, input.IdEmpresa, input.IdPuntoEmision, tipoDocumento, fecha, input.NumeroImpreso, _reloj, ct);
            if (reserva.Error is not null) return Rechazo(reserva.Error);

            var now = DateTime.UtcNow;
            var receptor = input.Receptor;
            var nota = new Nota
            {
                IdEmpresa       = input.IdEmpresa,
                Tipo            = tipo,
                Estado          = "emitida",
                Serie           = reserva.Prefijo,
                Numero          = reserva.Numero,
                IdAutorizacion  = reserva.Autorizacion!.IdAutorizacion,
                NumeroFiscal    = reserva.NumeroFiscal,
                CaiNumero       = reserva.Autorizacion.Cai,
                DatosFiscales   = CopiaDeDatosFiscales.Crear(emisor, reserva),
                IdCliente       = factura.IdCliente,
                IdFacturaOrigen = factura.IdFactura,
                FechaEmision    = fecha,
                Moneda          = factura.Moneda,
                TipoCambio      = factura.TipoCambio,
                Motivo          = motivo,
                Observaciones   = string.IsNullOrWhiteSpace(input.Observaciones) ? null : input.Observaciones.Trim(),

                OrigenNumero    = factura.NumeroFiscal ?? NumeracionFiscal.Visible(factura.Serie, factura.Numero),
                OrigenCai       = factura.CaiNumero,
                OrigenFecha     = factura.FechaEmision.Date,

                TipoAdquirente          = factura.TipoAdquirente,
                AdquirenteNombre        = factura.AdquirenteNombre ?? cliente.RazonSocial,
                AdquirenteTipoDocumento = factura.AdquirenteTipoDocumento,
                AdquirenteDocumento     = factura.AdquirenteDocumento ?? cliente.IdentificadorFiscal,

                ReceptorNombre        = esCredito ? receptor!.Nombre!.Trim() : null,
                ReceptorTipoDocumento = esCredito ? Limpiar(receptor!.TipoDocumento) : null,
                ReceptorDocumento     = esCredito ? Limpiar(receptor!.Documento) : null,

                Monto          = totales.Monto,
                BaseImponible  = totales.BaseImponible,
                Isv15          = totales.Isv15,
                Isv18          = totales.Isv18,
                Exento         = totales.Exento,
                Exonerado      = totales.Exonerado,
                TasaCero       = totales.TasaCero,

                AplicadoAFactura  = reparto.AplicadoAFactura,
                SaldoFavorInicial = reparto.SaldoAFavor,
                SaldoFavor        = reparto.SaldoAFavor,

                CreadoPor     = input.Usuario,
                FechaCreacion = now
            };
            foreach (var l in totales.Lineas)
            {
                nota.Detalle.Add(new NotaDetalle
                {
                    NumeroLinea      = l.NumeroLinea,
                    IdFacturaDetalle = l.IdFacturaDetalle,
                    IdProducto       = l.IdProducto,
                    Descripcion      = l.Descripcion,
                    Cantidad         = l.Cantidad,
                    PrecioUnitario   = l.PrecioUnitario,
                    IdImpuesto       = l.IdImpuesto,
                    ImpuestoTasa     = l.Tasa,
                    ClaseIsv         = l.Clase,
                    BaseImponible    = l.BaseImponible,
                    MontoImpuesto    = l.MontoImpuesto,
                    TotalLinea       = l.TotalLinea
                });
            }
            _db.Notas.Add(nota);

            // Persistir primero para obtener IdNota y para que el saldo de la factura ya cuente esta nota
            await _db.SaveChangesAsync(ct);

            await SaldoDeFactura.RecalcularAsync(_db, factura, null, ct);
            factura.ModificadoPor     = input.Usuario;
            factura.FechaModificacion = now;

            _events.Publish(
                idEmpresa: input.IdEmpresa,
                eventType: esCredito ? "nota_credito.emitida" : "nota_debito.emitida",
                aggregateType: "nota",
                aggregateId: nota.IdNota.ToString(),
                payload: new
                {
                    nota_id         = nota.IdNota,
                    tipo            = tipo,
                    factura_id      = factura.IdFactura,
                    factura_numero  = factura.NumeroFiscal ?? factura.Serie + "-" + factura.Numero,
                    cliente_id      = factura.IdCliente,
                    monto           = nota.Monto,
                    moneda          = nota.Moneda,
                    motivo          = nota.Motivo,
                    fecha_emision   = nota.FechaEmision,
                    saldo_factura_resultante  = factura.SaldoPendiente,
                    estado_factura_resultante = factura.Estado,
                    // Lo que el cumplimiento fiscal agrega (script 057): el mismo evento, con más datos
                    serie               = nota.Serie,
                    numero              = nota.Numero,
                    numero_fiscal       = nota.NumeroFiscal,
                    cai_numero          = nota.CaiNumero,
                    tipo_cambio         = nota.TipoCambio,
                    base_imponible      = nota.BaseImponible,
                    isv_15              = nota.Isv15,
                    isv_18              = nota.Isv18,
                    exento              = nota.Exento,
                    exonerado           = nota.Exonerado,
                    tasa_cero           = nota.TasaCero,
                    aplicado_a_factura  = nota.AplicadoAFactura,
                    saldo_favor         = nota.SaldoFavorInicial,
                    lineas = nota.Detalle.Select(d => new
                    {
                        numero_linea       = d.NumeroLinea,
                        factura_linea_id   = d.IdFacturaDetalle,
                        producto_id        = d.IdProducto,
                        descripcion        = d.Descripcion,
                        cantidad           = d.Cantidad,
                        precio_unitario    = d.PrecioUnitario,
                        impuesto_id        = d.IdImpuesto,
                        impuesto_tasa      = d.ImpuestoTasa,
                        clase_isv          = d.ClaseIsv,
                        base_imponible     = d.BaseImponible,
                        monto_impuesto     = d.MontoImpuesto,
                        total_linea        = d.TotalLinea
                    }).ToList()
                },
                occurredAt: nota.FechaEmision
            );

            await _db.SaveChangesAsync(ct);
            await transaccion.CommitAsync(ct);

            _log.LogInformation("Nota {Tipo} {Numero} (id {Id}) emitida sobre la factura {Fac}, monto {M}",
                tipo, nota.NumeroFiscal, nota.IdNota, factura.IdFactura, nota.Monto);

            return new EmitirNotaResult(true, nota.IdNota, nota.Serie, nota.Numero, Array.Empty<string>(), nota.NumeroFiscal, nota.SaldoFavor);
        }

        /// <summary>Las líneas de una nota de crédito contra lo que la factura tiene y lo que ya se acreditó de cada línea.</summary>
        private async Task<ResultadoDeNota> CalcularCreditoAsync(Factura factura, EmitirNotaInput input, CancellationToken ct)
        {
            var origen = await OrigenDeNota.LineasAsync(_db, factura, ct);
            var pedidas = (input.LineasCredito ?? new List<LineaDeCreditoInput>())
                .Select(l => new DevolucionDeLinea(l.IdFacturaDetalle, l.Cantidad, l.Importe)).ToList();

            return CalculoDeNota.Credito(origen, pedidas);
        }
        /// <summary>Las líneas de una nota de débito con sus impuestos y productos comprobados en la empresa.</summary>
        private async Task<(List<LineaDeDebito> Lineas, List<string> Errores)> LineasDeDebitoAsync(EmitirNotaInput input, CancellationToken ct)
        {
            var errores = new List<string>();
            var lineas = new List<LineaDeDebito>();
            var pedidas = input.LineasDebito ?? new List<LineaDeDebitoInput>();
            if (pedidas.Count == 0) errores.Add("La nota de débito debe tener al menos una línea.");

            var idsImpuesto = pedidas.Where(l => l.IdImpuesto.HasValue).Select(l => l.IdImpuesto!.Value).Distinct().ToList();
            var impuestos = await _db.Impuestos.AsNoTracking()
                .Where(i => i.IdEmpresa == input.IdEmpresa && idsImpuesto.Contains(i.IdImpuesto) && !i.Eliminado)
                .ToDictionaryAsync(i => i.IdImpuesto, ct);

            var idsProducto = pedidas.Where(l => l.IdProducto.HasValue).Select(l => l.IdProducto!.Value).Distinct().ToList();
            var productos = await _db.ProductosServicios.AsNoTracking()
                .Where(p => p.IdEmpresa == input.IdEmpresa && idsProducto.Contains(p.IdProducto) && !p.Eliminado)
                .ToDictionaryAsync(p => p.IdProducto, ct);

            var n = 0;
            foreach (var l in pedidas)
            {
                n++;
                if (l.Descripcion is { Length: > 300 }) errores.Add($"Línea {n}: la descripción admite hasta 300 caracteres.");

                if (l.IdProducto.HasValue)
                {
                    if (!productos.TryGetValue(l.IdProducto.Value, out var producto))
                        errores.Add($"Línea {n}: el producto no existe en la empresa.");
                    else if (!producto.Activo)
                        errores.Add($"Línea {n}: el producto {producto.Codigo} está desactivado.");
                }

                // Toda línea dice cómo tributa: una sin impuesto saldría como exenta sin que nadie lo haya decidido.
                decimal tasa = 0m;
                var esTasaCero = false;
                if (!l.IdImpuesto.HasValue)
                    errores.Add($"Línea {n}: elija el impuesto (si no paga ISV, elija el exento).");
                else if (!impuestos.TryGetValue(l.IdImpuesto.Value, out var imp))
                    errores.Add($"Línea {n}: impuesto no existe.");
                else if (!imp.Activo)
                    errores.Add($"Línea {n}: el impuesto «{imp.Nombre}» está desactivado.");
                else if (imp.EsRetencion)
                    errores.Add($"Línea {n}: «{imp.Nombre}» es una retención y no se usa como impuesto de una línea.");
                else if (!CalculoDeFactura.TasaAdmitida(imp.Tasa))
                    errores.Add($"Línea {n}: la tasa de {imp.Tasa:0.##} % no está admitida; use exento, 15 % o 18 %.");
                else if (!TratamientoDeImpuesto.SirveEnUnaLinea(imp))
                    errores.Add($"Línea {n}: «{imp.Nombre}» no se puede usar como impuesto de una línea.");
                else
                {
                    tasa = imp.Tasa;
                    esTasaCero = imp.EsTasaCero;
                }

                lineas.Add(new LineaDeDebito(l.IdProducto, l.Descripcion ?? string.Empty, l.Cantidad, l.PrecioUnitario, l.IdImpuesto, tasa, esTasaCero));
            }

            return (lineas, errores);
        }

        // ──────────────────────────────────────────────────────────────────
        //  APLICAR SALDO A FAVOR
        // ──────────────────────────────────────────────────────────────────

        public async Task<AplicarNotaResult> AplicarSaldoAFavorAsync(AplicarNotaInput input, CancellationToken ct = default)
        {
            var errores = new List<string>();
            if (input.IdEmpresa <= 0) errores.Add("Empresa requerida.");
            if (input.IdNota <= 0) errores.Add("Nota requerida.");

            var aplicaciones = (input.Aplicaciones ?? new List<AplicacionInput>())
                .Where(a => a.Monto > 0m)
                .GroupBy(a => a.IdFactura)
                .Select(g => new AplicacionInput { IdFactura = g.Key, Monto = g.Sum(a => a.Monto) })
                .ToList();
            if (aplicaciones.Count == 0) errores.Add("Debe indicar al menos una aplicación.");
            if (aplicaciones.Any(a => a.Monto != Math.Round(a.Monto, 2, MidpointRounding.AwayFromZero)))
                errores.Add("Los montos van a 2 decimales.");
            if (errores.Count > 0) return new AplicarNotaResult(false, 0m, errores);

            var nota = await _db.Notas
                .FirstOrDefaultAsync(n => n.IdNota == input.IdNota && n.IdEmpresa == input.IdEmpresa && !n.Eliminado, ct);
            if (nota is null) return Falla(0m, "Nota no encontrada.");
            if (nota.Tipo != NotaTipo.Credito) return Falla(nota.SaldoFavor, "Solo una nota de crédito tiene saldo a favor.");
            if (nota.Estado != "emitida") return Falla(nota.SaldoFavor, "La nota está anulada.");
            if (nota.SaldoFavor <= 0m) return Falla(0m, "La nota no tiene saldo a favor.");

            var total = aplicaciones.Sum(a => a.Monto);
            if (total > nota.SaldoFavor)
                return Falla(nota.SaldoFavor, $"La suma a aplicar ({total:N2}) supera el saldo a favor ({nota.SaldoFavor:N2}).");

            var ids = aplicaciones.Select(a => a.IdFactura).ToList();
            var facturas = await _db.Facturas
                .Where(f => f.IdEmpresa == input.IdEmpresa && ids.Contains(f.IdFactura) && !f.Eliminado)
                .ToDictionaryAsync(f => f.IdFactura, ct);

            foreach (var ap in aplicaciones)
            {
                if (!facturas.TryGetValue(ap.IdFactura, out var fac)) { errores.Add($"Factura {ap.IdFactura} no existe."); continue; }
                var nombre = NumeracionFiscal.Visible(fac.Serie, fac.Numero);
                if (fac.IdCliente != nota.IdCliente) { errores.Add($"La factura {nombre} pertenece a otro cliente."); continue; }
                if (fac.Estado == FacturaEstado.Anulada || fac.Estado == FacturaEstado.Pagada || fac.Estado == FacturaEstado.Borrador)
                { errores.Add($"La factura {nombre} está {fac.Estado}, no admite pago."); continue; }
                if (fac.Moneda != nota.Moneda)
                { errores.Add($"La factura {nombre} está en {fac.Moneda} y la nota en {nota.Moneda}."); continue; }
                if (ap.Monto > fac.SaldoPendiente)
                    errores.Add($"La aplicación a {nombre} ({ap.Monto:N2}) supera su saldo pendiente ({fac.SaldoPendiente:N2}).");
            }
            if (errores.Count > 0) return new AplicarNotaResult(false, nota.SaldoFavor, errores);

            await using var transaccion = await _db.Database.BeginTransactionAsync(ct);

            var now = DateTime.UtcNow;
            foreach (var ap in aplicaciones)
            {
                _db.NotaAplicaciones.Add(new NotaAplicacion
                {
                    IdNota = nota.IdNota,
                    IdFactura = ap.IdFactura,
                    Monto = ap.Monto,
                    FechaAplicacion = now,
                    CreadoPor = input.Usuario
                });
            }
            nota.SaldoFavor        -= total;
            nota.ModificadoPor      = input.Usuario;
            nota.FechaModificacion  = now;
            await _db.SaveChangesAsync(ct);

            var aplicadas = new List<(Factura Factura, decimal Monto)>();
            foreach (var ap in aplicaciones)
            {
                var fac = facturas[ap.IdFactura];
                await SaldoDeFactura.RecalcularAsync(_db, fac, null, ct);
                fac.ModificadoPor = input.Usuario;
                fac.FechaModificacion = now;
                aplicadas.Add((fac, ap.Monto));
            }

            _events.Publish(
                idEmpresa: input.IdEmpresa,
                eventType: "nota.saldo_favor_aplicado",
                aggregateType: "nota",
                aggregateId: nota.IdNota.ToString(),
                payload: new
                {
                    nota_id             = nota.IdNota,
                    numero_fiscal       = nota.NumeroFiscal,
                    cliente_id          = nota.IdCliente,
                    moneda              = nota.Moneda,
                    monto_aplicado      = total,
                    saldo_favor_restante = nota.SaldoFavor,
                    aplicaciones = aplicadas.Select(x => new
                    {
                        factura_id     = x.Factura.IdFactura,
                        serie          = x.Factura.Serie,
                        numero         = x.Factura.Numero,
                        monto_aplicado = x.Monto,
                        saldo_restante = x.Factura.SaldoPendiente,
                        estado_factura = x.Factura.Estado
                    }).ToList()
                },
                occurredAt: now
            );

            await _db.SaveChangesAsync(ct);
            await transaccion.CommitAsync(ct);

            _log.LogInformation("Saldo a favor de la nota {Id} aplicado: {Total} a {N} facturas; queda {SF}",
                nota.IdNota, total, aplicaciones.Count, nota.SaldoFavor);

            return new AplicarNotaResult(true, nota.SaldoFavor, Array.Empty<string>());
        }

        private static EmitirNotaResult Rechazo(string motivo) => Rechazo(new[] { motivo });

        private static EmitirNotaResult Rechazo(IReadOnlyList<string> motivos) => new(false, null, null, null, motivos);

        private static AplicarNotaResult Falla(decimal saldoFavor, string motivo) => new(false, saldoFavor, new[] { motivo });

        private static string? Limpiar(string? texto) => string.IsNullOrWhiteSpace(texto) ? null : texto.Trim();
    }
}
