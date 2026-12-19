namespace eGestion360Web.Services.Reportes
{
    /// <summary>Un dato que la fuente entrega y que se puede poner en la hoja (RP19).</summary>
    /// <param name="Nombre">El nombre del elemento o de la <c>{variable}</c>: a-z, 0-9 y _.</param>
    /// <param name="Titulo">Cómo se muestra en la lista de campos.</param>
    /// <param name="Explicacion">Qué es y de dónde sale.</param>
    /// <param name="Ejemplo">Un valor inventado, para la vista previa y la hoja de prueba (RP13). Nunca de una persona real.</param>
    public sealed record CampoDeFuente(string Nombre, string Titulo, string Explicacion, string Ejemplo);

    /// <summary>Un registro listo para imprimirse con cualquier reporte de su fuente.</summary>
    /// <param name="Descripcion">Para decir en pantalla de qué registro se trata.</param>
    /// <param name="Impedimento">Por qué no se puede imprimir (por ejemplo, está anulado); nulo si se puede.</param>
    /// <param name="Valores">Un texto por campo, con los nombres de <see cref="IFuenteDeReporte.Campos"/>: lo que recibe una plantilla de pdfme.</param>
    /// <param name="Modelo">Las variables de una plantilla de Scriban de esta fuente.</param>
    public sealed record RegistroDeFuente(long IdRegistro, string Descripcion, string? Impedimento, IReadOnlyDictionary<string, string> Valores,
        IReadOnlyDictionary<string, object?> Modelo)
    {
        /// <summary>
        /// El reporte que imprime el formato propio de este registro (ver <see cref="IFuenteDeReporte.ReportesDeFormato"/>); nulo si su tipo no
        /// tiene formato.
        /// </summary>
        public string? ReporteDelFormato { get; init; }
    }

    /// <summary>Los datos de una impresión, para el registro propio del módulo.</summary>
    public sealed record ImpresionDeFuente(int IdEmpresa, long IdRegistro, string CodigoReporte, int NumeroVersion, double AnchoMm, double AltoMm,
        string Usuario, DateTime Fecha);

    /// <summary>
    /// Una fuente de datos de reportes (ADR-031: RP1, RP19 y RP22). Los datos y las reglas del módulo viven aquí, en código; el diseño vive en la
    /// base. Cualquier reporte de la fuente se imprime con el mismo permiso, el mismo filtro por empresa y los mismos impedimentos.
    /// </summary>
    public interface IFuenteDeReporte
    {
        /// <summary>El valor de <c>rep_reportes.fuente_datos</c>, por ejemplo <c>psi.constancia</c>.</summary>
        string Codigo { get; }

        string Nombre { get; }

        /// <summary>El módulo de sus reportes (<c>rep_reportes.modulo</c>).</summary>
        string Modulo { get; }

        /// <summary>La tabla de sus registros, para <c>rep_ejecuciones.entidad_origen</c>.</summary>
        string EntidadOrigen { get; }

        /// <summary>El permiso de impresión de su módulo: lo exige cualquier reporte de la fuente.</summary>
        string PermisoDeImpresion { get; }

        IReadOnlyList<CampoDeFuente> Campos { get; }

        /// <summary>
        /// Los códigos de reporte que son de un formato del módulo: solo imprimen los registros de ese formato, porque su redacción da por hechos
        /// datos que los demás no tienen. Una personalización conserva el código, así que la regla también la alcanza.
        /// </summary>
        IReadOnlySet<string> ReportesDeFormato { get; }

        /// <summary>Un registro inventado completo, para la vista previa y la hoja de prueba (RP13).</summary>
        RegistroDeFuente Ejemplo { get; }

        /// <summary>El registro, solo si es de esa empresa; nulo si no existe en ella.</summary>
        Task<RegistroDeFuente?> CargarAsync(int idEmpresa, long idRegistro, CancellationToken ct = default);

        /// <summary>
        /// La fila del registro de impresiones del propio módulo, sin guardar: quien imprime la agrega junto con la de <c>rep_ejecuciones</c>
        /// para que queden en la misma transacción. Nulo si el módulo no lleva un registro propio.
        /// </summary>
        object? NuevoRegistroDelModulo(ImpresionDeFuente impresion);
    }

    public static class ReglasDeFuente
    {
        /// <summary>Si ese reporte puede imprimir ese registro: uno de un formato, solo los registros de su formato.</summary>
        public static bool Admite(this IFuenteDeReporte fuente, string codigoReporte, RegistroDeFuente registro)
            => fuente.Admite(codigoReporte, registro.ReporteDelFormato);

        /// <summary>Lo mismo cuando solo se sabe de qué formato es el registro, como en una lista.</summary>
        public static bool Admite(this IFuenteDeReporte fuente, string codigoReporte, string? reporteDelFormato)
            => !fuente.ReportesDeFormato.Contains(codigoReporte) || reporteDelFormato == codigoReporte;
    }

    /// <summary>Las fuentes registradas en la aplicación. Un reporte solo se puede crear sobre una de ellas (RP21).</summary>
    public sealed class RegistroDeFuentes
    {
        private readonly IReadOnlyDictionary<string, IFuenteDeReporte> _fuentes;

        public RegistroDeFuentes(IEnumerable<IFuenteDeReporte> fuentes) => _fuentes = fuentes.ToDictionary(f => f.Codigo, StringComparer.Ordinal);

        public IReadOnlyList<IFuenteDeReporte> Todas => _fuentes.Values.OrderBy(f => f.Nombre, StringComparer.CurrentCulture).ToList();

        public IFuenteDeReporte? Buscar(string? codigo) => codigo != null && _fuentes.TryGetValue(codigo, out var fuente) ? fuente : null;
    }
}
