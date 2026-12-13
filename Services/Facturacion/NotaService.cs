using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Models.Facturacion;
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

        public async Task<EmitirNotaResult> EmitirAsync(EmitirNotaInput input, CancellationToken ct = default)
        {
            var errs = new List<string>();
            if (input.IdEmpresa <= 0) errs.Add("Empresa requerida.");
            if (input.IdFacturaOrigen <= 0) errs.Add("Factura origen requerida.");
            if (input.Monto <= 0) errs.Add("Monto debe ser > 0.");
            if (string.IsNullOrWhiteSpace(input.Motivo)) errs.Add("Motivo requerido.");
            var tipo = (input.Tipo ?? "").Trim().ToLowerInvariant();
            if (tipo != NotaTipo.Credito && tipo != NotaTipo.Debito) errs.Add("Tipo debe ser credito o debito.");
            if (string.IsNullOrWhiteSpace(input.Serie)) input.Serie = tipo == NotaTipo.Credito ? "NC-01" : "ND-01";
            if (errs.Count > 0) return new EmitirNotaResult(false, null, null, null, errs);

            var factura = await _db.Facturas
                .FirstOrDefaultAsync(f => f.IdFactura == input.IdFacturaOrigen && f.IdEmpresa == input.IdEmpresa && !f.Eliminado, ct);

            if (factura is null) return new EmitirNotaResult(false, null, null, null, new[] { "Factura origen no existe." });
            if (factura.Estado == FacturaEstado.Anulada) return new EmitirNotaResult(false, null, null, null, new[] { "Factura origen está anulada." });

            if (tipo == NotaTipo.Credito && input.Monto > factura.SaldoPendiente)
                return new EmitirNotaResult(false, null, null, null,
                    new[] { $"Monto de NC ({input.Monto:N2}) supera saldo de factura ({factura.SaldoPendiente:N2})." });

            // Una sola transacción: número, nota, saldo de la factura y evento se guardan juntos o no se guarda nada
            await using var transaccion = await _db.Database.BeginTransactionAsync(ct);

            // Reservar correlativo (si algo falla más abajo, se deshace con la transacción y no se consume)
            var tipoDoc = tipo == NotaTipo.Credito ? "nota_credito" : "nota_debito";
            var reserva = await ReservaDeCorrelativo.ReservarAsync(
                _db, input.IdEmpresa, tipoDoc, input.Serie, input.Usuario, input.FechaEmision, _reloj, ct);
            if (reserva.Error is not null) return new EmitirNotaResult(false, null, null, null, new[] { reserva.Error });

            var now = DateTime.UtcNow;
            var nota = new Nota
            {
                IdEmpresa       = input.IdEmpresa,
                Tipo            = tipo,
                Estado          = "emitida",
                Serie           = input.Serie,
                Numero          = reserva.Numero,
                IdCliente       = factura.IdCliente,
                IdFacturaOrigen = factura.IdFactura,
                FechaEmision    = input.FechaEmision == default ? now : input.FechaEmision,
                Monto           = input.Monto,
                Moneda          = factura.Moneda,
                Motivo          = input.Motivo.Trim(),
                Observaciones   = input.Observaciones,
                CreadoPor       = input.Usuario,
                FechaCreacion   = now
            };
            _db.Notas.Add(nota);

            // Persistir primero para obtener IdNota
            await _db.SaveChangesAsync(ct);

            // Afectar saldo de la factura origen
            if (tipo == NotaTipo.Credito)
            {
                factura.SaldoPendiente -= input.Monto;
                if (factura.SaldoPendiente <= 0m) { factura.SaldoPendiente = 0m; factura.Estado = FacturaEstado.Pagada; }
                else factura.Estado = FacturaEstado.ParcialmentePagada;
            }
            else // débito
            {
                factura.SaldoPendiente += input.Monto;
                factura.Total          += input.Monto;
                factura.Estado          = FacturaEstado.ParcialmentePagada;
            }
            factura.ModificadoPor     = input.Usuario;
            factura.FechaModificacion = now;

            _events.Publish(
                idEmpresa: input.IdEmpresa,
                eventType: tipo == NotaTipo.Credito ? "nota_credito.emitida" : "nota_debito.emitida",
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
                    saldo_factura_resultante = factura.SaldoPendiente,
                    estado_factura_resultante = factura.Estado
                },
                occurredAt: nota.FechaEmision
            );

            await _db.SaveChangesAsync(ct);
            await transaccion.CommitAsync(ct);

            _log.LogInformation("Nota {Tipo} {Serie}-{Numero} emitida sobre factura {Fac}, monto {M}",
                tipo, nota.Serie, nota.Numero, factura.IdFactura, nota.Monto);

            return new EmitirNotaResult(true, nota.IdNota, nota.Serie, nota.Numero, Array.Empty<string>());
        }
    }
}
