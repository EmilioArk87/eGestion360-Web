using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Models.Catalogos;
using eGestion360Web.Services.Facturacion;

namespace eGestion360Web.Services.Catalogos
{
    /// <summary>
    /// Cómo trata la factura el impuesto de una línea. Es lo único que la persona elige: la tasa y la marca de alícuota cero salen de aquí,
    /// así que no se puede guardar una combinación que la emisión no admita (<see cref="CalculoDeFactura.TasaAdmitida"/>).
    /// </summary>
    public sealed record TratamientoDeImpuesto(string Clave, string Nombre, decimal Tasa, bool AlicuotaCero)
    {
        public static readonly TratamientoDeImpuesto Isv15 = new("isv15", "Gravado con ISV 15 %", 15m, false);
        public static readonly TratamientoDeImpuesto Isv18 = new("isv18", "Gravado con ISV 18 %", 18m, false);
        public static readonly TratamientoDeImpuesto Exento = new("exento", "Exento", 0m, false);
        public static readonly TratamientoDeImpuesto TasaCero = new("tasa_cero", "Alícuota cero (por ejemplo, exportaciones)", 0m, true);

        public static readonly IReadOnlyList<TratamientoDeImpuesto> Todos = new[] { Isv15, Isv18, Exento, TasaCero };

        public static TratamientoDeImpuesto? PorClave(string? clave) => Todos.FirstOrDefault(t => t.Clave == clave);

        /// <summary>El tratamiento de un impuesto guardado, o nulo si no es de los que maneja esta pantalla (retención, otro tipo u otra tasa).</summary>
        public static TratamientoDeImpuesto? De(Impuesto i)
            => i.Tipo != ServicioDeImpuestos.TipoIsv || i.EsRetencion
                ? null
                : Todos.FirstOrDefault(t => t.Tasa == i.Tasa && t.AlicuotaCero == i.EsTasaCero);

        /// <summary>Se ofrece en una línea de factura y el servidor lo acepta: activo y de un tratamiento que la factura maneja.</summary>
        public static bool SirveEnUnaLinea(Impuesto i) => i.Activo && !i.Eliminado && De(i) != null;
    }

    /// <param name="Tratamiento">Nulo si la factura no admite el impuesto tal como está guardado.</param>
    /// <param name="EnFacturas">Ya aparece en alguna línea de factura: su tasa no se puede cambiar.</param>
    public sealed record ImpuestoDelCatalogo(int Id, string Codigo, string Nombre, decimal Tasa, TratamientoDeImpuesto? Tratamiento, bool Activo, bool EnFacturas);

    /// <param name="Id">0 para uno nuevo.</param>
    /// <param name="Tratamiento">Clave de <see cref="TratamientoDeImpuesto"/>; vacío para dejar el que tiene un impuesto que ya está en facturas.</param>
    public sealed record DatosDeImpuesto(int Id, string? Codigo, string? Nombre, string? Tratamiento, bool Activo);

    public sealed record ResultadoDeImpuesto(bool Ok, int Id, IReadOnlyList<string> Errores)
    {
        public static ResultadoDeImpuesto Bien(int id) => new(true, id, Array.Empty<string>());
        public static ResultadoDeImpuesto Mal(params string[] errores) => new(false, 0, errores);
    }

    /// <summary>El catálogo de impuestos de una empresa (entrega E1 del plan de catálogos de Facturación). Aquí viven sus reglas.</summary>
    public interface IServicioDeImpuestos
    {
        Task<IReadOnlyList<ImpuestoDelCatalogo>> ListarAsync(int idEmpresa, string? buscar = null, CancellationToken ct = default);

        /// <summary>Nulo si no existe en esa empresa.</summary>
        Task<ImpuestoDelCatalogo?> ObtenerAsync(int idEmpresa, int idImpuesto, CancellationToken ct = default);

        Task<ResultadoDeImpuesto> GuardarAsync(int idEmpresa, DatosDeImpuesto datos, string usuario, CancellationToken ct = default);

        /// <summary>Agrega ISV 15, ISV 18, Exento y Alícuota cero, sin repetir un código ni un tratamiento que la empresa ya tenga. Devuelve cuántos agregó.</summary>
        Task<int> CargarSugeridosAsync(int idEmpresa, string usuario, CancellationToken ct = default);
    }

    public sealed class ServicioDeImpuestos : IServicioDeImpuestos
    {
        public const string TipoIsv = "isv";

        private static readonly (string Codigo, string Nombre, TratamientoDeImpuesto Tratamiento)[] Sugeridos =
        {
            ("ISV15", "ISV 15", TratamientoDeImpuesto.Isv15),
            ("ISV18", "ISV 18", TratamientoDeImpuesto.Isv18),
            ("EXENTO", "Exento", TratamientoDeImpuesto.Exento),
            ("ISV0", "Alícuota cero", TratamientoDeImpuesto.TasaCero),
        };

        private readonly ApplicationDbContext _db;

        public ServicioDeImpuestos(ApplicationDbContext db) => _db = db;

        public async Task<IReadOnlyList<ImpuestoDelCatalogo>> ListarAsync(int idEmpresa, string? buscar = null, CancellationToken ct = default)
        {
            var consulta = _db.Impuestos.AsNoTracking().Where(i => i.IdEmpresa == idEmpresa && !i.Eliminado);
            if (!string.IsNullOrWhiteSpace(buscar))
            {
                var texto = buscar.Trim().ToLower();
                consulta = consulta.Where(i => i.Codigo.ToLower().Contains(texto) || i.Nombre.ToLower().Contains(texto));
            }

            var filas = await consulta.ToListAsync(ct);
            var enFacturas = await EnFacturasAsync(filas.Select(i => i.IdImpuesto).ToList(), ct);

            // Primero lo que se usa al facturar. Son pocas filas: se ordenan aquí.
            return filas
                .OrderByDescending(i => i.Activo).ThenByDescending(i => i.Tasa).ThenBy(i => i.Codigo, StringComparer.OrdinalIgnoreCase)
                .Select(i => AlCatalogo(i, enFacturas.Contains(i.IdImpuesto)))
                .ToList();
        }

        public async Task<ImpuestoDelCatalogo?> ObtenerAsync(int idEmpresa, int idImpuesto, CancellationToken ct = default)
        {
            var impuesto = await _db.Impuestos.AsNoTracking()
                .FirstOrDefaultAsync(i => i.IdImpuesto == idImpuesto && i.IdEmpresa == idEmpresa && !i.Eliminado, ct);
            if (impuesto == null) return null;

            var enFacturas = await EnFacturasAsync(new List<int> { idImpuesto }, ct);
            return AlCatalogo(impuesto, enFacturas.Contains(idImpuesto));
        }

        public async Task<ResultadoDeImpuesto> GuardarAsync(int idEmpresa, DatosDeImpuesto datos, string usuario, CancellationToken ct = default)
        {
            if (idEmpresa <= 0) return ResultadoDeImpuesto.Mal("Entre a una empresa para administrar sus impuestos.");

            Impuesto? impuesto = null;
            var enFacturas = false;
            if (datos.Id != 0)
            {
                impuesto = await _db.Impuestos.FirstOrDefaultAsync(i => i.IdImpuesto == datos.Id && i.IdEmpresa == idEmpresa && !i.Eliminado, ct);
                if (impuesto == null) return ResultadoDeImpuesto.Mal("El impuesto no existe en esta empresa.");
                enFacturas = (await EnFacturasAsync(new List<int> { datos.Id }, ct)).Count > 0;
            }

            var errores = new List<string>();
            var codigo = (datos.Codigo ?? string.Empty).Trim().ToUpperInvariant();
            var nombre = (datos.Nombre ?? string.Empty).Trim();
            if (codigo.Length == 0) errores.Add("Escriba el código.");
            else if (codigo.Length > 20) errores.Add("El código admite 20 caracteres como máximo.");
            if (nombre.Length == 0) errores.Add("Escriba el nombre.");
            else if (nombre.Length > 100) errores.Add("El nombre admite 100 caracteres como máximo.");

            var elegido = TratamientoDeImpuesto.PorClave(datos.Tratamiento);
            var actual = impuesto == null ? null : TratamientoDeImpuesto.De(impuesto);
            var cambiaTratamiento = elegido != null && elegido != actual;

            if (elegido == null && !string.IsNullOrWhiteSpace(datos.Tratamiento))
                errores.Add("El tratamiento elegido no existe.");
            else if (cambiaTratamiento && enFacturas)
                errores.Add("Este impuesto ya aparece en facturas: su tasa no cambia. Cree otro y desactive este.");
            else if (elegido == null && (impuesto == null || (actual != null && !enFacturas)))
                errores.Add("Elija cómo se trata en la factura.");

            if (impuesto != null && datos.Activo && actual == null && !cambiaTratamiento)
                errores.Add("La factura no admite este impuesto (retención, otro tipo u otra tasa). Elija un tratamiento o desactívelo.");

            if (codigo.Length is > 0 and <= 20)
            {
                // Cuenta también los eliminados: el índice único de la base los incluye.
                var repetido = await _db.Impuestos.AsNoTracking()
                    .Where(i => i.IdEmpresa == idEmpresa && i.IdImpuesto != datos.Id && i.Codigo == codigo)
                    .Select(i => new { i.Eliminado })
                    .FirstOrDefaultAsync(ct);
                if (repetido != null)
                    errores.Add(repetido.Eliminado
                        ? $"El código {codigo} lo usó un impuesto eliminado: elija otro."
                        : $"Ya hay un impuesto con el código {codigo}.");
            }

            if (errores.Count > 0) return ResultadoDeImpuesto.Mal(errores.ToArray());

            if (impuesto == null)
            {
                impuesto = Nuevo(idEmpresa, codigo, nombre, elegido!, usuario);
                impuesto.Activo = datos.Activo;
                _db.Impuestos.Add(impuesto);
            }
            else
            {
                impuesto.Codigo = codigo;
                impuesto.Nombre = nombre;
                impuesto.Activo = datos.Activo;
                impuesto.ModificadoPor = usuario;
                impuesto.FechaModificacion = DateTime.UtcNow;
                if (cambiaTratamiento) Aplicar(impuesto, elegido!);
            }

            try
            {
                await _db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                return ResultadoDeImpuesto.Mal("Otra persona cambió este impuesto mientras lo editaba. Vuelva a abrirlo.");
            }
            catch (DbUpdateException ex) when (ex.GetBaseException() is SqlException { Number: 2601 or 2627 })
            {
                return ResultadoDeImpuesto.Mal($"Ya hay un impuesto con el código {codigo}.");
            }

            return ResultadoDeImpuesto.Bien(impuesto.IdImpuesto);
        }

        public async Task<int> CargarSugeridosAsync(int idEmpresa, string usuario, CancellationToken ct = default)
        {
            if (idEmpresa <= 0) return 0;

            var existentes = await _db.Impuestos.AsNoTracking().Where(i => i.IdEmpresa == idEmpresa).ToListAsync(ct);
            var agregados = 0;
            foreach (var (codigo, nombre, tratamiento) in Sugeridos)
            {
                if (existentes.Any(i => string.Equals(i.Codigo, codigo, StringComparison.OrdinalIgnoreCase))) continue;
                if (existentes.Any(i => i.Activo && !i.Eliminado && TratamientoDeImpuesto.De(i) == tratamiento)) continue;
                _db.Impuestos.Add(Nuevo(idEmpresa, codigo, nombre, tratamiento, usuario));
                agregados++;
            }

            if (agregados == 0) return 0;
            try
            {
                await _db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (ex.GetBaseException() is SqlException { Number: 2601 or 2627 })
            {
                return 0;   // otra petición los acaba de agregar (doble clic): no queda nada a medias
            }
            return agregados;
        }

        private static ImpuestoDelCatalogo AlCatalogo(Impuesto i, bool enFacturas)
            => new(i.IdImpuesto, i.Codigo, i.Nombre, i.Tasa, TratamientoDeImpuesto.De(i), i.Activo, enFacturas);

        private static Impuesto Nuevo(int idEmpresa, string codigo, string nombre, TratamientoDeImpuesto tratamiento, string usuario)
        {
            var impuesto = new Impuesto
            {
                IdEmpresa = idEmpresa,
                Codigo = codigo,
                Nombre = nombre,
                VigenteDesde = ZonaHorariaHonduras.Hoy().ToDateTime(TimeOnly.MinValue),   // la columna es obligatoria; todavía nadie la usa
                CreadoPor = usuario,
                FechaCreacion = DateTime.UtcNow
            };
            Aplicar(impuesto, tratamiento);
            return impuesto;
        }

        private static void Aplicar(Impuesto impuesto, TratamientoDeImpuesto tratamiento)
        {
            impuesto.Tipo = TipoIsv;
            impuesto.Tasa = tratamiento.Tasa;
            impuesto.EsTasaCero = tratamiento.AlicuotaCero;
            impuesto.EsRetencion = false;
        }

        private async Task<HashSet<int>> EnFacturasAsync(List<int> ids, CancellationToken ct)
            => (await _db.FacturaDetalles.AsNoTracking()
                    .Where(d => d.IdImpuesto != null && ids.Contains(d.IdImpuesto.Value))
                    .Select(d => d.IdImpuesto!.Value)
                    .Distinct()
                    .ToListAsync(ct))
                .ToHashSet();
    }
}
