namespace eGestion360Web.Services.Identidad
{
    /// <summary>
    /// Quién puede dar administración (F1.10a). El permiso de crear o editar usuarios, o de invitar, no alcanza para crear a quien
    /// administra, subir a alguien (o a uno mismo) ni cambiar la cuenta de quien administra: eso es de quien ya administra la empresa o de
    /// la plataforma. El tipo «Superadmin» solo lo asigna la plataforma.
    /// </summary>
    public static class ReglaDeAdministradores
    {
        public const string SoloAdministradores = "Solo quien administra la empresa puede crear o cambiar cuentas de administrador.";
        public const string SoloPlataforma = "El tipo «Superadmin del sistema» solo lo asigna la plataforma.";

        public static bool PuedeDarAdministracion(HttpContext http)
            => AuthHelper.EsOperador(http) || AuthHelper.RolLegadoDeAcceso(http) == AuthHelper.EmpresaAdminRole;

        public static bool EsDeAdministrador(string? tipo) => Es(tipo, AuthHelper.EmpresaAdminRole) || Es(tipo, AuthHelper.AdminRole);

        /// <param name="tipoActual">El tipo que ya tiene el usuario; nulo si se está creando o invitando.</param>
        /// <param name="tipoPedido">El tipo que pide el formulario.</param>
        /// <returns>Por qué no se puede, o nulo si se puede.</returns>
        public static string? Motivo(HttpContext http, string? tipoActual, string? tipoPedido)
        {
            if (!PuedeDarAdministracion(http) && (EsDeAdministrador(tipoActual) || EsDeAdministrador(tipoPedido))) return SoloAdministradores;
            if (!AuthHelper.EsOperador(http) && Es(tipoPedido, AuthHelper.AdminRole) && !Es(tipoActual, AuthHelper.AdminRole)) return SoloPlataforma;
            return null;
        }

        private static bool Es(string? tipo, string cual) => string.Equals(tipo, cual, StringComparison.OrdinalIgnoreCase);
    }
}
