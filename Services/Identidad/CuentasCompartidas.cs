using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Models;
using eGestion360Web.Models.Plataforma;

namespace eGestion360Web.Services.Identidad
{
    /// <summary>La cuenta con la que entra un usuario y si esa cuenta sirve para entrar a algo más que a su empresa.</summary>
    public sealed record CuentaDeUnUsuario(int IdCuenta, bool Compartida);

    /// <summary>
    /// Una cuenta compartida es la del operador, la que tiene usuarios alternos (o es el alterno quien se mira) y la que tiene membresía en
    /// otro tenant. Quien administra una sola de esas empresas no manda sobre los datos de entrada de la cuenta ni la apaga: solo decide el
    /// acceso en la suya (F1.10a, ADR-027).
    /// </summary>
    public static class CuentasCompartidas
    {
        /// <summary>La cuenta del usuario; nulo si todavía no tiene.</summary>
        public static async Task<CuentaDeUnUsuario?> DeUsuarioAsync(ApplicationDbContext db, User usuario, CancellationToken ct = default)
        {
            var propia = await db.Cuentas.AsNoTracking()
                .Where(c => c.IdUserLegado == usuario.Id)
                .Select(c => new { c.IdCuenta, c.EsOperador })
                .FirstOrDefaultAsync(ct);

            if (propia == null)
            {
                // Un usuario alterno entra con la cuenta de otro usuario: siempre es compartida.
                var ajena = await db.CuentaAlias.AsNoTracking()
                    .Where(a => a.IdUserLegado == usuario.Id && a.Tipo == TipoAlias.Usuario)
                    .Select(a => (int?)a.IdCuenta)
                    .FirstOrDefaultAsync(ct);
                return ajena is { } id ? new CuentaDeUnUsuario(id, true) : null;
            }

            var compartida = propia.EsOperador
                || await db.CuentaAlias.AsNoTracking()
                    .AnyAsync(a => a.IdCuenta == propia.IdCuenta && a.IdUserLegado != null && a.IdUserLegado != usuario.Id, ct)
                || await EntraAOtroTenantAsync(db, propia.IdCuenta, usuario.EmpresaId, ct);

            return new CuentaDeUnUsuario(propia.IdCuenta, compartida);
        }

        /// <summary>
        /// Si la cuenta tiene membresía (en cualquier estado) en un tenant distinto del de esa empresa. Sin empresa, o si la empresa no se ve
        /// desde aquí, basta con que tenga más de una membresía.
        /// </summary>
        public static async Task<bool> EntraAOtroTenantAsync(ApplicationDbContext db, int idCuenta, int? idEmpresa, CancellationToken ct = default)
        {
            var idTenant = idEmpresa == null
                ? null
                : await db.Empresas.AsNoTracking().Where(e => e.IdEmpresa == idEmpresa).Select(e => (int?)e.IdTenant).FirstOrDefaultAsync(ct);

            var membresias = db.Membresias.AsNoTracking().Where(m => m.IdCuenta == idCuenta);
            return idTenant is { } propio
                ? await membresias.AnyAsync(m => m.IdTenant != propio, ct)
                : await membresias.CountAsync(ct) > 1;
        }
    }
}
