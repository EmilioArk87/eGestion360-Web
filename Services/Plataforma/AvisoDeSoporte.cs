using System.Net;
using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Models.Plataforma;
using eGestion360Web.Services.Tenancy;

namespace eGestion360Web.Services.Plataforma
{
    /// <summary>Una entrada de soporte de la que hay que avisar al suscriptor.</summary>
    /// <param name="IdCuentaDelOperador">Quien entra: si además administra el suscriptor, no se le escribe a sí mismo.</param>
    public sealed record EntradaDeSoporte(int IdTenant, string Nombre, string Motivo, int Minutos, DateTime FechaUtc, int? IdCuentaDelOperador);

    /// <param name="Destinatarios">Cuántas personas administran el suscriptor; -1 si no se pudo averiguar.</param>
    public sealed record ResultadoDeAviso(int Destinatarios, int Enviados);

    public interface IAvisoDeSoporte
    {
        /// <summary>
        /// Manda un correo a quienes administran el suscriptor (D83). De mejor esfuerzo: un fallo del correo o de la consulta queda en el
        /// log y nunca impide el soporte.
        /// </summary>
        Task<ResultadoDeAviso> AvisarEntradaAsync(EntradaDeSoporte entrada, CancellationToken ct = default);
    }

    /// <summary>
    /// El aviso por correo de una entrada de soporte (F1.9c, ADR-032, D83). Escribe a las cuentas activas con acceso de administrador a
    /// alguna empresa del suscriptor, una por una (nadie ve las direcciones de los demás). Los accesos son una tabla de tenant, así que la
    /// petición pasa al tenant del suscriptor mientras los lee.
    /// </summary>
    public sealed class AvisoDeSoporte : IAvisoDeSoporte
    {
        private readonly ApplicationDbContext _db;
        private readonly IEmailService _correo;
        private readonly ILogger<AvisoDeSoporte> _log;
        private readonly TenantContext? _tenant;

        public AvisoDeSoporte(ApplicationDbContext db, IEmailService correo, ILogger<AvisoDeSoporte> log, TenantContext? tenant = null)
        {
            _db = db;
            _correo = correo;
            _log = log;
            _tenant = tenant;
        }

        public async Task<ResultadoDeAviso> AvisarEntradaAsync(EntradaDeSoporte entrada, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(entrada);

            List<string> correos;
            try
            {
                correos = await AdministradoresAsync(entrada.IdTenant, entrada.IdCuentaDelOperador ?? 0, ct);
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Soporte: no se pudo averiguar a quién avisar en el tenant {IdTenant}.", entrada.IdTenant);
                return new ResultadoDeAviso(-1, 0);
            }

            var enviados = 0;
            foreach (var correo in correos)
            {
                try
                {
                    if (await _correo.SendHtmlEmailAsync(correo, "El soporte de eGestion360 entró a los datos de tu empresa", Cuerpo(entrada))) enviados++;
                    else _log.LogWarning("Soporte: no salió un aviso del tenant {IdTenant}.", entrada.IdTenant);
                }
                catch (Exception ex)
                {
                    _log.LogError(ex, "Soporte: error enviando un aviso del tenant {IdTenant}.", entrada.IdTenant);
                }
            }

            return new ResultadoDeAviso(correos.Count, enviados);
        }

        private async Task<List<string>> AdministradoresAsync(int idTenant, int idCuentaDelOperador, CancellationToken ct)
        {
            var antes = _tenant == null ? default : (_tenant.IdTenant, _tenant.IdEmpresa, _tenant.EsPlataforma);
            _tenant?.Fijar(idTenant, null);
            try
            {
                return await (from a in _db.AccesosEmpresa.AsNoTracking()
                              join m in _db.Membresias.AsNoTracking() on a.IdMembresia equals m.IdMembresia
                              join c in _db.Cuentas.AsNoTracking() on m.IdCuenta equals c.IdCuenta
                              where a.IdTenant == idTenant && a.Activo && a.RolLegado == AuthHelper.EmpresaAdminRole
                                    && m.IdTenant == idTenant && m.Estado == EstadoMembresia.Activa
                                    && c.Estado == EstadoCuenta.Activa && c.IdCuenta != idCuentaDelOperador
                              select c.Correo).Distinct().ToListAsync(ct);
            }
            finally
            {
                _tenant?.Fijar(antes.IdTenant, antes.IdEmpresa, antes.EsPlataforma);
            }
        }

        private static string Cuerpo(EntradaDeSoporte entrada)
        {
            var cuando = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(entrada.FechaUtc, DateTimeKind.Utc), ZonaHorariaHonduras.Obtener())
                .ToString("dd/MM/yyyy HH:mm");
            return $@"
<h3>Hola,</h3>

<p>El equipo de soporte de <strong>eGestion360</strong> entró a los datos de <strong>{WebUtility.HtmlEncode(entrada.Nombre)}</strong>
el <strong>{cuando}</strong> (hora de Honduras), por un máximo de {ReglasDeSoporte.NombreDeDuracion(entrada.Minutos)}.</p>

<p><strong>Motivo:</strong> {WebUtility.HtmlEncode(entrada.Motivo)}</p>

<p>La entrada queda registrada en la auditoría de tu empresa. Si no esperabas este soporte, avísanos.</p>

<p>Saludos,<br>
<strong>Equipo eGestion360</strong><br>
SIP Tecnología</p>";
        }
    }
}
