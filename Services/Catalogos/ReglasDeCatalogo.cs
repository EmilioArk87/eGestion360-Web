namespace eGestion360Web.Services.Catalogos
{
    /// <summary>Resultado de guardar una fila de un catálogo.</summary>
    public sealed record ResultadoDeCatalogo(bool Ok, int Id, IReadOnlyList<string> Errores)
    {
        public static ResultadoDeCatalogo Bien(int id) => new(true, id, Array.Empty<string>());
        public static ResultadoDeCatalogo Mal(params string[] errores) => new(false, 0, errores);
    }

    /// <summary>Lo que comparten el código y el nombre de las formas y condiciones de pago.</summary>
    public static class ReglasDeCatalogo
    {
        /// <summary>El código sin espacios y en mayúsculas, o nulo (con su mensaje) si no sirve.</summary>
        public static string? Codigo(string? escrito, int maximo, ICollection<string> errores)
        {
            var codigo = (escrito ?? string.Empty).Trim().ToUpperInvariant();
            if (codigo.Length == 0) errores.Add("Escriba el código.");
            else if (codigo.Length > maximo) errores.Add($"El código admite {maximo} caracteres como máximo.");
            else return codigo;
            return null;
        }

        /// <summary>El nombre sin espacios en los extremos, o nulo (con su mensaje) si no sirve.</summary>
        public static string? Nombre(string? escrito, int maximo, ICollection<string> errores)
        {
            var nombre = (escrito ?? string.Empty).Trim();
            if (nombre.Length == 0) errores.Add("Escriba el nombre.");
            else if (nombre.Length > maximo) errores.Add($"El nombre admite {maximo} caracteres como máximo.");
            else return nombre;
            return null;
        }
    }
}
