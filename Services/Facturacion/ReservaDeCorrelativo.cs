using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Models.Facturacion;

namespace eGestion360Web.Services.Facturacion
{
    /// <summary>El número reservado de una serie (con su CAI vigente) o el motivo por el que no se pudo reservar.</summary>
    public readonly record struct CorrelativoReservado(int Numero, string? Cai, string? Error);

    /// <summary>
    /// Reserva el siguiente número de una serie de <c>factura_secuencias</c> (factura, recibo, nota de crédito o de débito). Lo comparten
    /// <see cref="FacturacionService"/>, <see cref="NotaService"/> y <see cref="PagoService"/>.
    ///
    /// La reserva es un solo <c>UPDATE … OUTPUT</c>: sube el contador y devuelve el número, el CAI y los topes de la serie en la misma
    /// sentencia, así que dos emisiones a la vez nunca reciben el mismo número. La fila queda bloqueada hasta que termina la
    /// transacción, de modo que las emisiones de una misma serie se hacen de una en una.
    ///
    /// Tiene que correr DENTRO de la transacción que guarda el documento: si el guardado falla, o la serie no se puede usar, la
    /// transacción se deshace y el número no se consume (una factura fiscal no puede dejar saltos). Por eso se niega a correr sin una.
    ///
    /// El filtro es por empresa y no por tenant: la política RLS (<c>seg.pol_tenant</c>) ya deja ver solo las secuencias del suscriptor,
    /// y el <c>id_empresa</c> separa las de cada empresa dentro de él. Este SQL no pasa por el filtro de EF.
    /// </summary>
    public static class ReservaDeCorrelativo
    {
        private const int ErrorLlaveDuplicada = 2601;        // índice único
        private const int ErrorRestriccionUnica = 2627;      // restricción única

        // Un UPDATE … OUTPUT no se puede componer con LINQ (FirstOrDefault, Single…): EF lo envolvería en un SELECT y fallaría.
        // Por eso la consulta se materializa entera (devuelve a lo sumo una fila: el índice único es empresa + tipo + serie).
        private const string Sql = @"
UPDATE factura_secuencias
SET proximo_numero = proximo_numero + 1
OUTPUT INSERTED.proximo_numero - 1   AS Numero,
       INSERTED.cai_numero           AS Cai,
       INSERTED.rango_final          AS RangoFinal,
       INSERTED.fecha_limite_emision AS FechaLimite
WHERE id_empresa     = @IdEmpresa
  AND tipo_documento = @TipoDocumento
  AND serie          = @Serie
  AND activo         = 1;";

        /// <param name="fechaDocumento">La fecha de emisión que lleva el documento.</param>
        /// <param name="reloj">Da la fecha de hoy en Honduras: con el CAI vencido no se emite ni con fecha atrasada.</param>
        public static async Task<CorrelativoReservado> ReservarAsync(
            ApplicationDbContext db, int idEmpresa, string tipoDocumento, string serie, string usuario,
            DateTime fechaDocumento, TimeProvider reloj, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(db);
            if (db.Database.CurrentTransaction is null)
                throw new InvalidOperationException(
                    "El número se reserva dentro de la transacción que guarda el documento: abra una antes de reservarlo.");

            await AsegurarSecuenciaAsync(db, idEmpresa, tipoDocumento, serie, usuario, ct);

            var filas = await db.Database
                .SqlQueryRaw<FilaReservada>(
                    Sql,
                    new SqlParameter("@IdEmpresa", idEmpresa),
                    new SqlParameter("@TipoDocumento", tipoDocumento),
                    new SqlParameter("@Serie", serie))
                .ToListAsync(ct);

            var reservada = filas.SingleOrDefault();
            if (reservada is null)
                return new CorrelativoReservado(0, null, $"No hay secuencia activa para {tipoDocumento}/{serie} en la empresa.");

            if (reservada.RangoFinal.HasValue && reservada.Numero > reservada.RangoFinal.Value)
                return new CorrelativoReservado(0, null, $"Rango CAI agotado para serie {serie} ({reservada.RangoFinal}). Configure una nueva secuencia.");

            if (reservada.FechaLimite.HasValue)
            {
                // La fecha límite es un día del calendario de Honduras y ese día todavía se emite
                var limite = DateOnly.FromDateTime(reservada.FechaLimite.Value);
                if (ZonaHorariaHonduras.Hoy(reloj) > limite)
                    return new CorrelativoReservado(0, null, $"CAI vencido para serie {serie} (fecha límite {limite:yyyy-MM-dd}).");
                if (DateOnly.FromDateTime(fechaDocumento) > limite)
                    return new CorrelativoReservado(0, null,
                        $"La fecha de emisión es posterior a la fecha límite del CAI de la serie {serie} ({limite:yyyy-MM-dd}).");
            }

            return new CorrelativoReservado(reservada.Numero, reservada.Cai, null);
        }

        /// <summary>
        /// Crea la serie si la empresa todavía no la tiene. Si otra emisión la crea a la vez, el índice único rechaza la segunda y esa
        /// se olvida de la suya (sin dejarla pendiente en el contexto); cualquier otro fallo sube tal cual.
        /// </summary>
        private static async Task AsegurarSecuenciaAsync(
            ApplicationDbContext db, int idEmpresa, string tipoDocumento, string serie, string usuario, CancellationToken ct)
        {
            var existe = await db.FacturaSecuencias
                .AnyAsync(s => s.IdEmpresa == idEmpresa && s.TipoDocumento == tipoDocumento && s.Serie == serie, ct);
            if (existe) return;

            var nueva = new FacturaSecuencia
            {
                IdEmpresa     = idEmpresa,
                TipoDocumento = tipoDocumento,
                Serie         = serie,
                ProximoNumero = 1,
                Activo        = true,
                CreadoPor     = usuario,
                FechaCreacion = DateTime.UtcNow
            };
            db.FacturaSecuencias.Add(nueva);

            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (ex.GetBaseException() is SqlException { Number: ErrorLlaveDuplicada or ErrorRestriccionUnica })
            {
                db.Entry(nueva).State = EntityState.Detached;
            }
        }

        private sealed class FilaReservada
        {
            public int Numero { get; set; }
            public string? Cai { get; set; }
            public int? RangoFinal { get; set; }
            public DateTime? FechaLimite { get; set; }
        }
    }
}
