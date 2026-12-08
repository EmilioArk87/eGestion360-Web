using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Models.Catalogos;

namespace eGestion360Web.Services.Catalogos
{
    /// <summary>Las dos clases de condición que maneja la pantalla (K4): contado, o crédito a un número de días.</summary>
    public sealed record TipoDeCondicion(string Clave, string Nombre)
    {
        public static readonly TipoDeCondicion Contado = new("contado", "Contado");
        public static readonly TipoDeCondicion Credito = new("credito_dias", "Crédito a días");

        public static readonly IReadOnlyList<TipoDeCondicion> Todos = new[] { Contado, Credito };

        public static TipoDeCondicion? PorClave(string? clave) => Todos.FirstOrDefault(t => t.Clave == clave);
    }

    /// <param name="Tipo">Nulo si el guardado no es de los que ofrece la pantalla.</param>
    /// <param name="EnFacturas">Ya aparece en alguna factura: su tipo y sus días no se pueden cambiar.</param>
    public sealed record CondicionDePagoDelCatalogo(int Id, string Codigo, string Nombre, TipoDeCondicion? Tipo, int Dias, bool Activo, bool EnFacturas);

    /// <param name="Id">0 para una nueva.</param>
    /// <param name="Tipo">Clave de <see cref="TipoDeCondicion"/>; vacío para dejar el que tiene.</param>
    /// <param name="Dias">Días de crédito; en una de contado no se usan.</param>
    public sealed record DatosDeCondicionDePago(int Id, string? Codigo, string? Nombre, string? Tipo, int? Dias, bool Activo);

    /// <summary>El catálogo de condiciones de pago de una empresa (entrega E2 del plan de catálogos de Facturación). Aquí viven sus reglas.</summary>
    public interface IServicioDeCondicionesDePago
    {
        Task<IReadOnlyList<CondicionDePagoDelCatalogo>> ListarAsync(int idEmpresa, string? buscar = null, CancellationToken ct = default);

        /// <summary>Nulo si no existe en esa empresa.</summary>
        Task<CondicionDePagoDelCatalogo?> ObtenerAsync(int idEmpresa, int idCondicion, CancellationToken ct = default);

        Task<ResultadoDeCatalogo> GuardarAsync(int idEmpresa, DatosDeCondicionDePago datos, string usuario, CancellationToken ct = default);

        /// <summary>Agrega Contado, Crédito 15 y Crédito 30, sin repetir un código ni un plazo que la empresa ya tenga activo. Devuelve cuántas agregó.</summary>
        Task<int> CargarSugeridosAsync(int idEmpresa, string usuario, CancellationToken ct = default);
    }

    public sealed class ServicioDeCondicionesDePago : IServicioDeCondicionesDePago
    {
        public const int DiasMaximos = 3650;

        private static readonly (string Codigo, string Nombre, TipoDeCondicion Tipo, int Dias)[] Sugeridas =
        {
            ("CONTADO", "Contado", TipoDeCondicion.Contado, 0),
            ("CRED15", "Crédito 15 días", TipoDeCondicion.Credito, 15),
            ("CRED30", "Crédito 30 días", TipoDeCondicion.Credito, 30),
        };

        private readonly ApplicationDbContext _db;

        public ServicioDeCondicionesDePago(ApplicationDbContext db) => _db = db;

        public async Task<IReadOnlyList<CondicionDePagoDelCatalogo>> ListarAsync(int idEmpresa, string? buscar = null, CancellationToken ct = default)
        {
            var consulta = _db.CondicionesPago.AsNoTracking().Where(c => c.IdEmpresa == idEmpresa && !c.Eliminado);
            if (!string.IsNullOrWhiteSpace(buscar))
            {
                var texto = buscar.Trim().ToLower();
                consulta = consulta.Where(c => c.Codigo.ToLower().Contains(texto) || c.Nombre.ToLower().Contains(texto));
            }

            var filas = await consulta.ToListAsync(ct);
            var enFacturas = await EnFacturasAsync(filas.Select(c => c.IdCondicionPago).ToList(), ct);

            return filas
                .OrderByDescending(c => c.Activo).ThenBy(c => c.DiasCredito).ThenBy(c => c.Codigo, StringComparer.OrdinalIgnoreCase)
                .Select(c => AlCatalogo(c, enFacturas.Contains(c.IdCondicionPago)))
                .ToList();
        }

        public async Task<CondicionDePagoDelCatalogo?> ObtenerAsync(int idEmpresa, int idCondicion, CancellationToken ct = default)
        {
            var condicion = await _db.CondicionesPago.AsNoTracking()
                .FirstOrDefaultAsync(c => c.IdCondicionPago == idCondicion && c.IdEmpresa == idEmpresa && !c.Eliminado, ct);
            if (condicion == null) return null;

            var enFacturas = await EnFacturasAsync(new List<int> { idCondicion }, ct);
            return AlCatalogo(condicion, enFacturas.Contains(idCondicion));
        }

        public async Task<ResultadoDeCatalogo> GuardarAsync(int idEmpresa, DatosDeCondicionDePago datos, string usuario, CancellationToken ct = default)
        {
            if (idEmpresa <= 0) return ResultadoDeCatalogo.Mal("Entre a una empresa para administrar sus condiciones de pago.");

            CondicionPago? condicion = null;
            var enFacturas = false;
            if (datos.Id != 0)
            {
                condicion = await _db.CondicionesPago.FirstOrDefaultAsync(c => c.IdCondicionPago == datos.Id && c.IdEmpresa == idEmpresa && !c.Eliminado, ct);
                if (condicion == null) return ResultadoDeCatalogo.Mal("La condición de pago no existe en esta empresa.");
                enFacturas = (await EnFacturasAsync(new List<int> { datos.Id }, ct)).Count > 0;
            }

            var errores = new List<string>();
            var codigo = ReglasDeCatalogo.Codigo(datos.Codigo, 20, errores);
            var nombre = ReglasDeCatalogo.Nombre(datos.Nombre, 80, errores);

            var elegido = TipoDeCondicion.PorClave(datos.Tipo);
            var sinElegir = string.IsNullOrWhiteSpace(datos.Tipo);
            // Se queda como está si no se elige tipo y está en facturas (el navegador no lo envía) o es de otra clase.
            var conservaLaSuya = condicion != null && sinElegir && (enFacturas || TipoDeCondicion.PorClave(condicion.Tipo) == null);

            var tipo = condicion?.Tipo ?? string.Empty;
            var dias = condicion?.DiasCredito ?? 0;
            if (!conservaLaSuya)
            {
                if (elegido == null) errores.Add("Elija el tipo.");
                else if (elegido == TipoDeCondicion.Contado) (tipo, dias) = (elegido.Clave, 0);
                else if (datos.Dias is not (>= 1 and <= DiasMaximos)) errores.Add($"Escriba los días de crédito, de 1 a {DiasMaximos}.");
                else (tipo, dias) = (elegido.Clave, datos.Dias.Value);
            }

            else if (!enFacturas && datos.Dias.HasValue && datos.Dias.Value != dias)
                errores.Add("Para cambiar los días, elija el tipo.");   // sin esto el cambio se perdería sin aviso

            if (enFacturas && (tipo != condicion!.Tipo || dias != condicion.DiasCredito))
                errores.Add("Esta condición ya aparece en facturas: su tipo y sus días no cambian. Cree otra y desactive esta.");

            if (codigo != null)
            {
                // Cuenta también las eliminadas: el índice único de la base las incluye.
                var repetida = await _db.CondicionesPago.AsNoTracking()
                    .Where(c => c.IdEmpresa == idEmpresa && c.IdCondicionPago != datos.Id && c.Codigo == codigo)
                    .Select(c => new { c.Eliminado })
                    .FirstOrDefaultAsync(ct);
                if (repetida != null)
                    errores.Add(repetida.Eliminado
                        ? $"El código {codigo} lo usó una condición eliminada: elija otro."
                        : $"Ya hay una condición de pago con el código {codigo}.");
            }

            if (errores.Count > 0) return ResultadoDeCatalogo.Mal(errores.ToArray());

            if (condicion == null)
            {
                condicion = Nueva(idEmpresa, codigo!, nombre!, tipo, dias, usuario);
                condicion.Activo = datos.Activo;
                _db.CondicionesPago.Add(condicion);
            }
            else
            {
                condicion.Codigo = codigo!;
                condicion.Nombre = nombre!;
                condicion.Tipo = tipo;
                condicion.DiasCredito = dias;
                condicion.Activo = datos.Activo;
                condicion.ModificadoPor = usuario;
                condicion.FechaModificacion = DateTime.UtcNow;
            }

            try
            {
                await _db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                return ResultadoDeCatalogo.Mal("Otra persona cambió esta condición mientras la editaba. Vuelva a abrirla.");
            }
            catch (DbUpdateException ex) when (ex.GetBaseException() is SqlException { Number: 2601 or 2627 })
            {
                return ResultadoDeCatalogo.Mal($"Ya hay una condición de pago con el código {codigo}.");
            }

            return ResultadoDeCatalogo.Bien(condicion.IdCondicionPago);
        }

        public async Task<int> CargarSugeridosAsync(int idEmpresa, string usuario, CancellationToken ct = default)
        {
            if (idEmpresa <= 0) return 0;

            var existentes = await _db.CondicionesPago.AsNoTracking().Where(c => c.IdEmpresa == idEmpresa).ToListAsync(ct);
            var agregadas = 0;
            foreach (var (codigo, nombre, tipo, dias) in Sugeridas)
            {
                if (existentes.Any(c => string.Equals(c.Codigo, codigo, StringComparison.OrdinalIgnoreCase))) continue;
                var esContado = tipo == TipoDeCondicion.Contado;
                if (existentes.Any(c => c.Activo && !c.Eliminado && c.DiasCredito == dias && (c.Tipo == TipoDeCondicion.Contado.Clave) == esContado)) continue;
                _db.CondicionesPago.Add(Nueva(idEmpresa, codigo, nombre, tipo.Clave, dias, usuario));
                agregadas++;
            }

            if (agregadas == 0) return 0;
            try
            {
                await _db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (ex.GetBaseException() is SqlException { Number: 2601 or 2627 })
            {
                return 0;   // otra petición las acaba de agregar (doble clic): no queda nada a medias
            }
            return agregadas;
        }

        private static CondicionDePagoDelCatalogo AlCatalogo(CondicionPago c, bool enFacturas)
            => new(c.IdCondicionPago, c.Codigo, c.Nombre, TipoDeCondicion.PorClave(c.Tipo), c.DiasCredito, c.Activo, enFacturas);

        private static CondicionPago Nueva(int idEmpresa, string codigo, string nombre, string tipo, int dias, string usuario) => new()
        {
            IdEmpresa = idEmpresa,
            Codigo = codigo,
            Nombre = nombre,
            Tipo = tipo,
            DiasCredito = dias,
            CreadoPor = usuario,
            FechaCreacion = DateTime.UtcNow
        };

        private async Task<HashSet<int>> EnFacturasAsync(List<int> ids, CancellationToken ct)
            => (await _db.Facturas.AsNoTracking()
                    .Where(f => f.IdCondicionPago != null && ids.Contains(f.IdCondicionPago.Value))
                    .Select(f => f.IdCondicionPago!.Value)
                    .Distinct()
                    .ToListAsync(ct))
                .ToHashSet();
    }
}
