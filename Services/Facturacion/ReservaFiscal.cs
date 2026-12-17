using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Models.Facturacion;

namespace eGestion360Web.Services.Facturacion
{
    /// <summary>El número reservado de un punto de emisión, con todo lo que se imprime con él, o el motivo del rechazo.</summary>
    public sealed record NumeroReservado(
        FiscalAutorizacion? Autorizacion, FiscalPuntoEmision? Punto, int Numero, string Prefijo, string? Error)
    {
        public string NumeroFiscal => NumeracionFiscal.Componer(Prefijo, Numero);

        internal static NumeroReservado Rechazo(string motivo) => new(null, null, 0, string.Empty, motivo);
    }

    /// <summary>
    /// Reserva el siguiente número autorizado (CAI) de un punto de emisión. Igual que <see cref="ReservaDeCorrelativo"/>, tiene que
    /// correr DENTRO de la transacción que guarda el documento: si algo falla, el número no se consume.
    ///
    /// Las autorizaciones del punto se leen con <c>UPDLOCK</c>, así que las emisiones de un mismo punto se hacen de una en una: la
    /// segunda espera y ve el número ya avanzado. En la modalidad imprenta el número lo trae el formulario: solo se acepta el que
    /// sigue, sin saltos ni repetidos.
    /// </summary>
    public static class ReservaFiscal
    {
        // La consulta de EF compone encima (filtro de tenant); los bloqueos se aplican a las filas que lee esta sentencia.
        private const string SqlBloqueo = @"
SELECT * FROM fiscal_autorizaciones WITH (UPDLOCK, ROWLOCK)
WHERE id_empresa = @IdEmpresa AND id_punto_emision = @IdPunto AND tipo_documento = @TipoDocumento AND activa = 1";

        /// <param name="numeroImpreso">El correlativo del formulario preimpreso; se ignora con autoimpresor.</param>
        public static async Task<NumeroReservado> ReservarAsync(
            ApplicationDbContext db, int idEmpresa, int idPuntoEmision, string tipoDocumento, DateTime fechaDocumento,
            int? numeroImpreso, TimeProvider reloj, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(db);
            if (db.Database.CurrentTransaction is null)
                throw new InvalidOperationException(
                    "El número se reserva dentro de la transacción que guarda el documento: abra una antes de reservarlo.");

            var punto = await db.FiscalPuntosEmision.AsNoTracking()
                .Include(p => p.Establecimiento)
                .FirstOrDefaultAsync(p => p.IdPuntoEmision == idPuntoEmision && p.IdEmpresa == idEmpresa, ct);
            if (punto is null) return NumeroReservado.Rechazo("Elija un punto de emisión de la empresa.");
            if (!punto.Activo || !punto.Establecimiento.Activo) return NumeroReservado.Rechazo("El punto de emisión está inactivo.");

            var autorizaciones = await db.FiscalAutorizaciones
                .FromSqlRaw(SqlBloqueo,
                    new SqlParameter("@IdEmpresa", idEmpresa),
                    new SqlParameter("@IdPunto", idPuntoEmision),
                    new SqlParameter("@TipoDocumento", tipoDocumento))
                .AsNoTracking()
                .ToListAsync(ct);

            var codigo = $"{punto.Establecimiento.Codigo}-{punto.Codigo}";
            // En los mensajes, una nota dice de cuál de sus CAI se trata: el de las facturas puede estar al día y el de ella no.
            var etiqueta = tipoDocumento == TipoDocumentoFiscal.Factura
                ? codigo
                : $"{codigo} ({NumeracionFiscal.NombreDelDocumento(tipoDocumento)})";
            var fecha = DateOnly.FromDateTime(fechaDocumento);
            var hoy = ZonaHorariaHonduras.Hoy(reloj);

            var elegida = ReglasDeAutorizacion.Elegir(autorizaciones, fecha, hoy);
            if (elegida is null)
                return NumeroReservado.Rechazo(ReglasDeAutorizacion.MotivoSinAutorizacion(autorizaciones, fecha, hoy, etiqueta));

            var numero = elegida.ProximoNumero;
            var prefijo = NumeracionFiscal.Prefijo(punto.Establecimiento.Codigo, punto.Codigo, tipoDocumento);

            if (elegida.Modalidad == ModalidadFiscal.Imprenta)
            {
                if (numeroImpreso is null)
                    return NumeroReservado.Rechazo($"Escriba el número impreso en el formulario. El que sigue es {numero:D8}.");
                if (numeroImpreso.Value != numero)
                    return NumeroReservado.Rechazo(
                        $"El número {numeroImpreso.Value:D8} no es el que sigue: el siguiente formulario es {numero:D8}. " +
                        "Si ese formulario se dañó, anúlelo primero en Configuración fiscal.");
            }

            var avanzadas = await db.FiscalAutorizaciones
                .Where(a => a.IdAutorizacion == elegida.IdAutorizacion && a.ProximoNumero == numero)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.ProximoNumero, a => a.ProximoNumero + 1), ct);
            if (avanzadas != 1)
                return NumeroReservado.Rechazo("Otra emisión tomó ese número. Vuelva a intentarlo.");

            return new NumeroReservado(elegida, punto, numero, prefijo, null);
        }
    }
}
