using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Models.Plataforma;

namespace eGestion360Web.Services.Derechos
{
    /// <summary>
    /// Los usuarios que no están en <c>dbo.Users</c>: el acceso que la consola del operador dio a una cuenta de otro lado (F1.9d, ADR-032).
    /// Cuentan para el tope de usuarios del plan igual que los demás; el operador de la plataforma, no.
    /// </summary>
    public static class UsuariosDeLaConsola
    {
        /// <summary>
        /// Membresías activas, de cuentas que no son del operador, cuya persona no tiene un usuario activo en una empresa de ese suscriptor
        /// (si lo tuviera, ya se cuenta como usuario). Quien llama la filtra por suscriptor.
        /// </summary>
        public static IQueryable<Membresia> Activas(ApplicationDbContext db) =>
            from m in db.Membresias.AsNoTracking()
            join c in db.Cuentas.AsNoTracking() on m.IdCuenta equals c.IdCuenta
            where m.Estado == EstadoMembresia.Activa && !c.EsOperador
                  && !(from u in db.Users
                       join e in db.Empresas on u.EmpresaId equals e.IdEmpresa
                       where u.IsActive && !e.Eliminado && e.IdTenant == m.IdTenant
                             && (u.Id == c.IdUserLegado
                                 || db.CuentaAlias.Any(a => a.IdCuenta == c.IdCuenta && a.Tipo == TipoAlias.Usuario && a.IdUserLegado == u.Id))
                       select u.Id).Any()
            select m;
    }
}
