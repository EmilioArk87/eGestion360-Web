using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using eGestion360Web.Data;
using eGestion360Web.Models.Plataforma;
using eGestion360Web.Services.Auditoria;

namespace eGestion360Web.Services.Identidad
{
    /// <summary>
    /// Bloqueo temporal de una cuenta tras varios fallos seguidos, de clave o de segundo factor (D46). Cada intento se toma antes de
    /// comprobar nada (<see cref="TomarIntentoAsync"/>) y se resuelve después, así que varios enviados a la vez no comprueban más de los
    /// permitidos.
    /// </summary>
    public interface IBloqueoDeCuentas
    {
        /// <summary>Hasta cuándo (UTC) está bloqueada la cuenta; <c>null</c> si no lo está (o el bloqueo ya venció).</summary>
        Task<DateTime?> BloqueadaHastaAsync(int idCuenta, CancellationToken ct = default);

        /// <summary>
        /// Toma un intento antes de comprobar una clave o un código. Falso si no queda ninguno: la cuenta está bloqueada o los
        /// <see cref="OpcionesDeIdentidad.IntentosParaBloquear"/> permitidos ya están tomados. El intento queda contado hasta que se
        /// devuelve o se limpia.
        /// </summary>
        Task<bool> TomarIntentoAsync(int idCuenta, CancellationToken ct = default);

        /// <summary>
        /// El intento tomado falló. Si ya no quedan intentos, bloquea la cuenta <see cref="OpcionesDeIdentidad.MinutosDeBloqueo"/>
        /// minutos y empieza a contar de cero. Devuelve hasta cuándo queda bloqueada si esta llamada la bloqueó, o <c>null</c>.
        /// </summary>
        Task<DateTime?> RegistrarFalloAsync(int idCuenta, CancellationToken ct = default);

        /// <summary>El intento tomado fue correcto pero la entrada todavía no termina: deja de contar, y los fallos anteriores siguen.</summary>
        Task DevolverIntentoAsync(int idCuenta, CancellationToken ct = default);

        /// <summary>Una entrada acertada limpia el contador y cualquier bloqueo que hubiera.</summary>
        Task LimpiarAsync(int idCuenta, CancellationToken ct = default);
    }

    public sealed class BloqueoDeCuentas : IBloqueoDeCuentas
    {
        private readonly ApplicationDbContext _db;
        private readonly OpcionesDeIdentidad _opciones;
        private readonly TimeProvider _tiempo;
        private readonly IAuditoriaDeSeguridad? _auditoria;

        public BloqueoDeCuentas(ApplicationDbContext db, IOptions<OpcionesDeIdentidad> opciones, TimeProvider? tiempo = null,
            IAuditoriaDeSeguridad? auditoria = null)
        {
            _db = db;
            _opciones = opciones.Value;
            _tiempo = tiempo ?? TimeProvider.System;
            _auditoria = auditoria;
        }

        private DateTime Ahora => _tiempo.GetUtcNow().UtcDateTime;
        private int Maximo => Math.Max(1, _opciones.IntentosParaBloquear);
        private TimeSpan Duracion => TimeSpan.FromMinutes(Math.Max(1, _opciones.MinutosDeBloqueo));

        public async Task<DateTime?> BloqueadaHastaAsync(int idCuenta, CancellationToken ct = default)
        {
            var hasta = await _db.CuentaIntentos.AsNoTracking()
                .Where(i => i.IdCuenta == idCuenta)
                .Select(i => i.BloqueadaHasta)
                .FirstOrDefaultAsync(ct);
            return hasta is { } h && h > Ahora ? h : null;
        }

        public async Task<bool> TomarIntentoAsync(int idCuenta, CancellationToken ct = default)
        {
            if (await SumarIntentoAsync(idCuenta, ct)) return true;
            if (await TieneFilaAsync(idCuenta, ct)) return false;

            // El primer intento de la cuenta: todavía no tiene fila.
            var fila = new CuentaIntentos { IdCuenta = idCuenta, IntentosFallidos = 1, UltimoFallo = Ahora };
            _db.CuentaIntentos.Add(fila);
            try
            {
                await _db.SaveChangesAsync(ct);
                _db.Entry(fila).State = EntityState.Detached;   // lo demás se escribe sin seguimiento
                return true;
            }
            catch (DbUpdateException)
            {
                _db.Entry(fila).State = EntityState.Detached;
                // Si ahora hay fila, la creó otro intento simultáneo y este se suma a ella; si no, el fallo es otro.
                if (!await TieneFilaAsync(idCuenta, ct)) throw;
                return await SumarIntentoAsync(idCuenta, ct);
            }
        }

        public async Task<DateTime?> RegistrarFalloAsync(int idCuenta, CancellationToken ct = default)
        {
            var ahora = Ahora;
            var hasta = ahora + Duracion;
            var maximo = Maximo;

            // Una sola sentencia: de varias peticiones a la vez, solo una encuentra la cuenta sin bloquear y la bloquea.
            var bloqueadas = await _db.CuentaIntentos
                .Where(i => i.IdCuenta == idCuenta && i.IntentosFallidos >= maximo && (i.BloqueadaHasta == null || i.BloqueadaHasta <= ahora))
                .ExecuteUpdateAsync(s => s
                    .SetProperty(i => i.BloqueadaHasta, (DateTime?)hasta)
                    .SetProperty(i => i.IntentosFallidos, 0)
                    .SetProperty(i => i.UltimoFallo, (DateTime?)ahora), ct);
            if (bloqueadas == 0) return null;

            // Un bloqueo se registra donde ocurre, y este servicio lo usan la clave y el segundo factor (F1.8, D71).
            if (_auditoria != null)
                await _auditoria.RegistrarAsync(new EventoDeSeguridad(TiposDeEvento.SesionBloqueo)
                {
                    IdCuenta = idCuenta,
                    Detalle = new { hasta = hasta.ToString("u") },
                }, ct);
            return hasta;
        }

        public Task DevolverIntentoAsync(int idCuenta, CancellationToken ct = default)
            => _db.CuentaIntentos
                .Where(i => i.IdCuenta == idCuenta && i.IntentosFallidos > 0)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.IntentosFallidos, i => i.IntentosFallidos - 1), ct);

        public Task LimpiarAsync(int idCuenta, CancellationToken ct = default)
            => _db.CuentaIntentos
                .Where(i => i.IdCuenta == idCuenta && (i.IntentosFallidos != 0 || i.BloqueadaHasta != null))
                .ExecuteUpdateAsync(s => s
                    .SetProperty(i => i.IntentosFallidos, 0)
                    .SetProperty(i => i.BloqueadaHasta, (DateTime?)null), ct);

        private Task<bool> TieneFilaAsync(int idCuenta, CancellationToken ct)
            => _db.CuentaIntentos.AsNoTracking().AnyAsync(i => i.IdCuenta == idCuenta, ct);

        /// <summary>
        /// Suma un intento a la fila de la cuenta si le queda alguno. La condición y la suma van en una sola sentencia, así que dos
        /// peticiones no pueden tomar el mismo. Un bloqueo vencido, o intentos que nadie resolvió en todo lo que dura un bloqueo (una
        /// petición cortada a mitad), no cuentan: se empieza de nuevo.
        /// </summary>
        private async Task<bool> SumarIntentoAsync(int idCuenta, CancellationToken ct)
        {
            var ahora = Ahora;
            var abandonados = ahora - Duracion;
            var maximo = Maximo;

            var sumados = await _db.CuentaIntentos
                .Where(i => i.IdCuenta == idCuenta
                            && (i.BloqueadaHasta <= ahora
                                || (i.BloqueadaHasta == null && (i.IntentosFallidos < maximo || i.UltimoFallo <= abandonados))))
                .ExecuteUpdateAsync(s => s
                    .SetProperty(i => i.IntentosFallidos,
                        i => i.BloqueadaHasta != null || i.IntentosFallidos >= maximo ? 1 : i.IntentosFallidos + 1)
                    .SetProperty(i => i.BloqueadaHasta, (DateTime?)null)
                    .SetProperty(i => i.UltimoFallo, (DateTime?)ahora), ct);
            return sumados == 1;
        }
    }
}
