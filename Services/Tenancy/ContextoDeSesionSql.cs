using System.Data;
using System.Data.Common;

namespace eGestion360Web.Services.Tenancy
{
    /// <summary>
    /// Para quién trabaja una conexión de SQL Server: un tenant (las peticiones de los usuarios y los procesos que atienden a un
    /// tenant) o la plataforma (procesos que escriben filas globales, como la tasa oficial). Se fija en el contexto de sesión
    /// (<c>SESSION_CONTEXT</c>) al abrir la conexión, con <c>@read_only = 1</c>: dentro de esa conexión nadie puede cambiarlo,
    /// ni siquiera un SQL inyectado. La política <c>seg.pol_tenant</c> (scripts 036 y 037, ADR-023) lo lee para filtrar y
    /// bloquear por tenant. El ámbito de plataforma no ve filas de tenants: solo permite escribir las filas globales de las
    /// tablas mixtas.
    /// </summary>
    /// <param name="TenantPendiente">Solo en el alta de un suscriptor (F1.9b): la conexión se abre sin fijar <c>id_tenant</c> (no ve
    /// ni escribe filas de ningún tenant) y se fija una sola vez, cuando el suscriptor nuevo ya tiene su fila.</param>
    public sealed record ContextoDeSesionSql(int? IdTenant, string Ambito, bool TenantPendiente = false)
    {
        public const string AmbitoTenant = "tenant";
        public const string AmbitoPlataforma = "plataforma";

        private const string SqlTenant = "EXEC sys.sp_set_session_context @key = N'id_tenant', @value = @id_tenant, @read_only = 1;";
        private const string SqlAmbito = "EXEC sys.sp_set_session_context @key = N'ambito', @value = @ambito, @read_only = 1;";

        /// <summary>El contexto que corresponde a lo que <see cref="ITenantContext"/> dice en este momento.</summary>
        public static ContextoDeSesionSql Desde(ITenantContext tenant)
            => tenant is TenantContext { AltaEnCurso: true }
                ? new(null, AmbitoTenant, TenantPendiente: true)
                : new(tenant.IdTenant is > 0 ? tenant.IdTenant : null, tenant.EsPlataforma ? AmbitoPlataforma : AmbitoTenant);

        /// <summary>Comando que fija este contexto en la conexión (hay que ejecutarlo en una conexión abierta).</summary>
        public DbCommand CrearComando(DbConnection conexion)
        {
            var comando = conexion.CreateCommand();
            comando.CommandText = TenantPendiente ? SqlAmbito : SqlTenant + " " + SqlAmbito;

            if (!TenantPendiente) AgregarTenant(comando, IdTenant);

            var ambito = comando.CreateParameter();
            ambito.ParameterName = "@ambito";
            ambito.DbType = DbType.String;
            ambito.Size = 20;
            ambito.Value = Ambito;
            comando.Parameters.Add(ambito);

            return comando;
        }

        /// <summary>Comando que completa una conexión abierta con el tenant pendiente: fija el del suscriptor recién creado.</summary>
        public static DbCommand CrearComandoDelTenantNuevo(DbConnection conexion, int idTenant)
        {
            var comando = conexion.CreateCommand();
            comando.CommandText = SqlTenant;
            AgregarTenant(comando, idTenant);
            return comando;
        }

        private static void AgregarTenant(DbCommand comando, int? idTenant)
        {
            var parametro = comando.CreateParameter();
            parametro.ParameterName = "@id_tenant";
            parametro.DbType = DbType.Int32;
            parametro.Value = idTenant.HasValue ? idTenant.Value : DBNull.Value;
            comando.Parameters.Add(parametro);
        }

        public override string ToString()
            => $"tenant {(TenantPendiente ? "por fijar" : IdTenant?.ToString() ?? "-")}, ámbito {Ambito}";
    }
}
