namespace eGestion360Web.Services.Plataforma
{
    /// <summary>Un cargo con el que nace una empresa.</summary>
    public sealed record CargoDePartida(string Codigo, string Nombre);

    /// <summary>Una categoría de repuesto con la que nace una empresa.</summary>
    public sealed record CategoriaDePartida(string Nombre, string Descripcion, bool EsLlanta);

    /// <summary>
    /// Los catálogos con los que nace una empresa (D78, ADR-032). Los usan el alta de un suscriptor y la pantalla de empresa nueva, para que
    /// la lista exista en un solo lugar. Los cargos de transporte son los mismos cinco del script 015; sin el módulo de Flota solo se siembran
    /// los que sirven a cualquier empresa.
    /// </summary>
    public static class CatalogosDePartida
    {
        public const string ModuloDeFlota = "flota";

        private static readonly CargoDePartida[] CargosConFlota =
        [
            new("CONDUCTOR", "Conductor"),
            new("COBRADOR", "Cobrador"),
            new("MECANICO", "Mecánico"),
            new("SUPERVISOR", "Supervisor"),
            new("OTRO", "Otro"),
        ];

        private static readonly CargoDePartida[] CargosGenerales =
        [
            new("SUPERVISOR", "Supervisor"),
            new("OTRO", "Otro"),
        ];

        public static IReadOnlyList<CargoDePartida> Cargos(bool conFlota) => conFlota ? CargosConFlota : CargosGenerales;

        public static IReadOnlyList<CategoriaDePartida> CategoriasDeRepuesto { get; } =
        [
            new("Aceites y Fluidos", "Aceite de motor, aceite de caja, líquido de frenos y dirección hidráulica", false),
            new("Accesorios", "Repuestos varios y accesorios no clasificados en otras categorías", false),
            new("Carrocería", "Paneles, puertas, parabrisas, parachoques y espejos", false),
            new("Climatización", "Compresor de A/C, condensador, evaporador y filtro de habitáculo", false),
            new("Combustible", "Bomba de combustible, inyectores, filtro de combustible y depósito", false),
            new("Correas y Cadenas", "Correa de distribución, correa serpentina, tensores y cadena de distribución", false),
            new("Dirección", "Caja de dirección, terminales, barra estabilizadora y columna de dirección", false),
            new("Escape", "Catalizador, silenciador, tubos de escape y juntas", false),
            new("Filtros", "Filtro de aire, aceite, combustible y habitáculo", false),
            new("Frenos", "Pastillas, discos, tambores, cilindros de freno y líquido de frenos", false),
            new("Iluminación", "Faros, luces traseras, bombillas, LEDs y faros antiniebla", false),
            new("Motor", "Piezas y componentes del motor: pistones, cigüeñal, válvulas, juntas y filtros de aceite", false),
            new("Neumáticos", "Neumáticos, llantas, válvulas y accesorios de rueda", true),
            new("Refrigeración", "Radiador, termostato, bomba de agua, mangueras y líquido refrigerante", false),
            new("Sistema Eléctrico", "Batería, alternador, arranque, fusibles, sensores y cableado", false),
            new("Suspensión", "Amortiguadores, resortes, rótulas, bujes y brazos de suspensión", false),
            new("Transmisión", "Caja de cambios, embrague, diferencial y componentes de la transmisión", false),
        ];
    }
}
