using eGestion360Web.Models.Plataforma;

namespace eGestion360Web.Services.Plataforma
{
    /// <summary>
    /// Las reglas de entrar a dar soporte a un suscriptor (F1.9c, ADR-032, D82 y D83), sin base de datos: cuánto puede durar, qué se pide y a
    /// quién se avisa.
    /// </summary>
    public static class ReglasDeSoporte
    {
        /// <summary>Las duraciones que se pueden elegir, en minutos; la hora es la de partida (D82).</summary>
        public static readonly IReadOnlyList<int> Duraciones = new[] { 30, 60, 240 };

        public const int LargoMaximoDelMotivo = ReglasDeSuscriptor.LargoMaximoDelMotivo;

        public static string NombreDeDuracion(int minutos) => minutos switch
        {
            30 => "30 minutos",
            60 => "1 hora",
            240 => "4 horas",
            _ => minutos + " minutos",
        };

        /// <summary>Al interno (la propia plataforma) y al de demostración no se les manda correo (D83).</summary>
        public static bool SeAvisa(string tipoDeSuscriptor) => tipoDeSuscriptor == TipoTenant.Cliente;

        /// <summary>El motivo sin espacios sobrantes, o el error que hay que mostrar.</summary>
        public static string? Revisar(string? motivo, int minutos, out string limpio)
        {
            limpio = (motivo ?? string.Empty).Trim();
            if (limpio.Length == 0) return "Escribe el motivo del soporte: lo verá el suscriptor.";
            if (limpio.Length > LargoMaximoDelMotivo) return $"El motivo admite hasta {LargoMaximoDelMotivo} caracteres.";
            return Duraciones.Contains(minutos) ? null : "Elige cuánto va a durar el soporte.";
        }
    }
}
