using eGestion360Web.Services.Auditoria;

namespace eGestion360Web.Services.Tenancy
{
    /// <summary>
    /// Retira un soporte vencido (F1.9c, ADR-032, D82) antes de que la petición tome su tenant: borra la elección de la sesión, deja la
    /// salida en la auditoría y anota que hay que avisarlo en pantalla. La seguridad no depende de este paso —
    /// <see cref="AuthHelper.GetTenantDeSoporte"/> ya no entrega un soporte vencido—; aquí queda el rastro. Va después de la autenticación y
    /// antes de <see cref="TenantMiddleware"/>.
    /// </summary>
    public sealed class SoporteVencidoMiddleware
    {
        /// <summary>Clave de sesión con el código del suscriptor cuyo soporte venció, hasta que la pantalla de soporte lo diga.</summary>
        public const string ClaveAvisoDeVencido = "SoporteVencidoCodigo";

        private readonly RequestDelegate _siguiente;

        public SoporteVencidoMiddleware(RequestDelegate siguiente) => _siguiente = siguiente;

        public async Task InvokeAsync(HttpContext context, IAuditoriaDeSeguridad auditoria, ILogger<SoporteVencidoMiddleware> log)
        {
            var vencido = false;
            try
            {
                await context.Session.LoadAsync(context.RequestAborted);
                vencido = AuthHelper.SoporteVencido(context);
            }
            catch (InvalidOperationException)
            {
                // La petición no tiene sesión configurada: no hay soporte que retirar.
            }

            if (vencido && AuthHelper.TenantDeSoporteElegido(context) is { } idTenant)
            {
                var codigo = context.Session.GetString(AuthHelper.ClaveCodigoTenantDeSoporte) ?? idTenant.ToString();
                AuthHelper.SalirDeSoporte(context);
                context.Session.SetString(ClaveAvisoDeVencido, codigo);
                log.LogInformation("Soporte: venció el soporte en el tenant {IdTenant} ({Codigo}).", idTenant, codigo);

                // De mejor esfuerzo, como la salida a mano: un problema de la auditoría no deja vivo el soporte.
                await auditoria.RegistrarAsync(new EventoDeSeguridad(TiposDeEvento.SoporteSalida)
                {
                    IdTenant = idTenant, ObjetoTipo = "tenant", ObjetoId = idTenant.ToString(), Detalle = new { tenant = codigo, como = "vencido" },
                }, context.RequestAborted);
            }

            await _siguiente(context);
        }
    }
}
