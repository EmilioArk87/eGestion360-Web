using eGestion360Web.Services.Identidad;
using eGestion360Web.Services.Personas;

namespace eGestion360Web.Tests.Infra
{
    /// <summary>
    /// El servicio real de invitaciones, pero el primer administrador «falla» DESPUÉS de haber escrito todo lo suyo. Sirve para probar que
    /// un fallo en el último paso del alta de un suscriptor no deja nada.
    /// </summary>
    public sealed class InvitacionesQueFallan : IServicioDeInvitaciones
    {
        public const string Mensaje = "Fallo provocado en el último paso.";

        private readonly IServicioDeInvitaciones _real;

        public InvitacionesQueFallan(IServicioDeInvitaciones real) => _real = real;

        /// <summary>Lanza una excepción en lugar de devolver un error.</summary>
        public bool Lanza { get; set; }

        /// <summary>Verdadero si el paso real llegó a escribir antes de fallar.</summary>
        public bool LlegoAEscribir { get; private set; }

        public async Task<ResultadoDePreparar> PrepararPrimerAdministradorAsync(QuienOperaUsuarios quien, string correo, int idEmpresa,
            PersonaDatosInput persona, CancellationToken ct = default)
        {
            var hecho = await _real.PrepararPrimerAdministradorAsync(quien, correo, idEmpresa, persona, ct);
            LlegoAEscribir = hecho.Preparada != null;
            return Lanza ? throw new InvalidOperationException(Mensaje) : ResultadoDePreparar.Fallo(Mensaje);
        }

        public Task<string?> RevisarCorreoAsync(string? correo, CancellationToken ct = default) => _real.RevisarCorreoAsync(correo, ct);

        public Task<bool> EnviarPreparadaAsync(InvitacionPreparada preparada, string invitadoPor, Func<string, string> enlaceDe, CancellationToken ct = default)
            => _real.EnviarPreparadaAsync(preparada, invitadoPor, enlaceDe, ct);

        public Task<ResultadoDeInvitar> InvitarAsync(QuienOperaUsuarios quien, SolicitudDeInvitacion solicitud, Func<string, string> enlaceDe, CancellationToken ct = default)
            => _real.InvitarAsync(quien, solicitud, enlaceDe, ct);

        public Task<ResultadoDeInvitar> ReenviarAsync(QuienOperaUsuarios quien, int idInvitacion, Func<string, string> enlaceDe, CancellationToken ct = default)
            => _real.ReenviarAsync(quien, idInvitacion, enlaceDe, ct);

        public Task<bool> AnularAsync(QuienOperaUsuarios quien, int idInvitacion, CancellationToken ct = default) => _real.AnularAsync(quien, idInvitacion, ct);

        public Task<IReadOnlyList<InvitacionListada>> ListarAsync(QuienOperaUsuarios quien, CancellationToken ct = default) => _real.ListarAsync(quien, ct);

        public Task<ConsultaDeInvitacion> ConsultarAsync(string? token, CancellationToken ct = default) => _real.ConsultarAsync(token, ct);

        public Task<ResultadoDeAceptar> AceptarAsync(string? token, string? clave, CancellationToken ct = default) => _real.AceptarAsync(token, clave, ct);
    }
}
