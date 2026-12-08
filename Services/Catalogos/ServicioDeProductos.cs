using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Models.Catalogos;

namespace eGestion360Web.Services.Catalogos
{
    public sealed record TipoDeProducto(string Clave, string Nombre)
    {
        public static readonly TipoDeProducto Producto = new("producto", "Producto");
        public static readonly TipoDeProducto Servicio = new("servicio", "Servicio");

        public static readonly IReadOnlyList<TipoDeProducto> Todos = new[] { Producto, Servicio };

        public static TipoDeProducto? PorClave(string? clave) => Todos.FirstOrDefault(t => t.Clave == clave);
    }

    /// <summary>Un impuesto que se puede poner por defecto a un producto: activo, de la empresa y admitido por la factura.</summary>
    public sealed record ImpuestoParaElegir(int Id, string Nombre, decimal Tasa);

    /// <param name="Tipo">Nulo si el guardado no es de los que ofrece la pantalla.</param>
    /// <param name="Impuesto">Nombre del impuesto por defecto; nulo si no tiene.</param>
    /// <param name="ImpuestoDisponible">El impuesto por defecto se ofrece al facturar y la factura lo admite.</param>
    /// <param name="EnFacturas">Ya aparece en alguna línea de factura: no se elimina y su código no cambia.</param>
    public sealed record ProductoDelCatalogo(
        int Id, string Codigo, string Descripcion, TipoDeProducto? Tipo, decimal Precio,
        int? IdImpuesto, string? Impuesto, bool ImpuestoDisponible, bool Activo, bool EnFacturas);

    /// <param name="Id">0 para uno nuevo.</param>
    /// <param name="Tipo">Clave de <see cref="TipoDeProducto"/>.</param>
    /// <param name="Precio">En lempiras.</param>
    public sealed record DatosDeProducto(int Id, string? Codigo, string? Descripcion, string? Tipo, decimal? Precio, int? IdImpuesto, bool Activo);

    /// <summary>El catálogo de productos y servicios de una empresa (entrega E3 del plan de catálogos de Facturación). Aquí viven sus reglas.</summary>
    public interface IServicioDeProductos
    {
        Task<IReadOnlyList<ProductoDelCatalogo>> ListarAsync(int idEmpresa, string? buscar = null, CancellationToken ct = default);

        /// <summary>Nulo si no existe en esa empresa.</summary>
        Task<ProductoDelCatalogo?> ObtenerAsync(int idEmpresa, int idProducto, CancellationToken ct = default);

        Task<IReadOnlyList<ImpuestoParaElegir>> ImpuestosDisponiblesAsync(int idEmpresa, CancellationToken ct = default);

        Task<ResultadoDeCatalogo> GuardarAsync(int idEmpresa, DatosDeProducto datos, string usuario, CancellationToken ct = default);

        /// <summary>Borrado lógico, solo de lo que nunca se facturó.</summary>
        Task<ResultadoDeCatalogo> EliminarAsync(int idEmpresa, int idProducto, string usuario, CancellationToken ct = default);
    }

    public sealed class ServicioDeProductos : IServicioDeProductos
    {
        public const int LargoDelCodigo = 30;
        public const int LargoDeLaDescripcion = 200;
        public const decimal PrecioMaximo = 999_999_999.99m;

        private const string NoExiste = "El producto no existe en esta empresa.";

        private readonly ApplicationDbContext _db;

        public ServicioDeProductos(ApplicationDbContext db) => _db = db;

        public async Task<IReadOnlyList<ProductoDelCatalogo>> ListarAsync(int idEmpresa, string? buscar = null, CancellationToken ct = default)
        {
            var consulta = _db.ProductosServicios.AsNoTracking().Where(p => p.IdEmpresa == idEmpresa && !p.Eliminado);
            if (!string.IsNullOrWhiteSpace(buscar))
            {
                var texto = buscar.Trim().ToLower();
                consulta = consulta.Where(p => p.Codigo.ToLower().Contains(texto) || p.Descripcion.ToLower().Contains(texto));
            }

            var filas = await consulta.ToListAsync(ct);
            var impuestos = await ImpuestosDeAsync(idEmpresa, ct);
            var enFacturas = await EnFacturasAsync(filas.Select(p => p.IdProducto).ToList(), ct);

            return filas
                .OrderByDescending(p => p.Activo).ThenBy(p => p.Codigo, StringComparer.OrdinalIgnoreCase)
                .Select(p => AlCatalogo(p, impuestos, enFacturas.Contains(p.IdProducto)))
                .ToList();
        }

        public async Task<ProductoDelCatalogo?> ObtenerAsync(int idEmpresa, int idProducto, CancellationToken ct = default)
        {
            var producto = await _db.ProductosServicios.AsNoTracking()
                .FirstOrDefaultAsync(p => p.IdProducto == idProducto && p.IdEmpresa == idEmpresa && !p.Eliminado, ct);
            if (producto == null) return null;

            var impuestos = await ImpuestosDeAsync(idEmpresa, ct);
            var enFacturas = await EnFacturasAsync(new List<int> { idProducto }, ct);
            return AlCatalogo(producto, impuestos, enFacturas.Contains(idProducto));
        }

        public async Task<IReadOnlyList<ImpuestoParaElegir>> ImpuestosDisponiblesAsync(int idEmpresa, CancellationToken ct = default)
            => (await ImpuestosDeAsync(idEmpresa, ct)).Values
                .Where(Disponible)
                .OrderByDescending(i => i.Tasa).ThenBy(i => i.Nombre, StringComparer.CurrentCultureIgnoreCase)
                .Select(i => new ImpuestoParaElegir(i.IdImpuesto, i.Nombre, i.Tasa))
                .ToList();

        public async Task<ResultadoDeCatalogo> GuardarAsync(int idEmpresa, DatosDeProducto datos, string usuario, CancellationToken ct = default)
        {
            if (idEmpresa <= 0) return ResultadoDeCatalogo.Mal("Entre a una empresa para administrar sus productos.");

            ProductoServicio? producto = null;
            var enFacturas = false;
            if (datos.Id != 0)
            {
                producto = await _db.ProductosServicios
                    .FirstOrDefaultAsync(p => p.IdProducto == datos.Id && p.IdEmpresa == idEmpresa && !p.Eliminado, ct);
                if (producto == null) return ResultadoDeCatalogo.Mal(NoExiste);
                enFacturas = (await EnFacturasAsync(new List<int> { datos.Id }, ct)).Count > 0;
            }

            var errores = new List<string>();
            var codigo = ReglasDeCatalogo.Codigo(datos.Codigo, LargoDelCodigo, errores);
            if (enFacturas && codigo != null)
            {
                // El detalle de las facturas anteriores muestra el código que tiene hoy el producto.
                if (!string.Equals(codigo, producto!.Codigo.Trim(), StringComparison.OrdinalIgnoreCase))
                    errores.Add("Este producto ya aparece en facturas: su código no cambia.");
                codigo = producto.Codigo;
            }

            var descripcion = (datos.Descripcion ?? string.Empty).Trim();
            if (descripcion.Length == 0) errores.Add("Escriba la descripción.");
            else if (descripcion.Length > LargoDeLaDescripcion) errores.Add($"La descripción admite {LargoDeLaDescripcion} caracteres como máximo.");

            var elegido = TipoDeProducto.PorClave(datos.Tipo);
            var conservaSuTipo = producto != null && string.IsNullOrWhiteSpace(datos.Tipo) && TipoDeProducto.PorClave(producto.Tipo) == null;
            if (elegido == null && !conservaSuTipo) errores.Add("Elija si es producto o servicio.");

            if (datos.Precio is not { } precio) errores.Add("Escriba el precio.");
            else if (precio < 0) errores.Add("El precio no puede ser negativo.");
            else if (precio > PrecioMaximo) errores.Add("El precio es demasiado alto.");
            else if (decimal.Round(precio, 2) != precio) errores.Add("El precio admite dos decimales como máximo.");

            // Un producto activo necesita un impuesto que se pueda facturar; uno inactivo puede quedarse con el que tenía.
            var disponibles = (await ImpuestosDeAsync(idEmpresa, ct)).Values.Where(Disponible).Select(i => i.IdImpuesto).ToHashSet();
            if (datos.IdImpuesto is { } idImpuesto)
            {
                var conservaSuImpuesto = !datos.Activo && producto?.IdImpuestoDefault == idImpuesto;
                if (!disponibles.Contains(idImpuesto) && !conservaSuImpuesto)
                    errores.Add("Ese impuesto no se puede usar al facturar: elija otro.");
            }
            else if (datos.Activo)
            {
                errores.Add("Elija el impuesto por defecto.");
            }

            if (codigo != null)
            {
                // Cuenta también los eliminados: el índice único de la base los incluye.
                var repetido = await _db.ProductosServicios.AsNoTracking()
                    .Where(p => p.IdEmpresa == idEmpresa && p.IdProducto != datos.Id && p.Codigo == codigo)
                    .Select(p => new { p.Eliminado })
                    .FirstOrDefaultAsync(ct);
                if (repetido != null)
                    errores.Add(repetido.Eliminado
                        ? $"El código {codigo} lo usó un producto eliminado: elija otro."
                        : $"Ya hay un producto con el código {codigo}.");
            }

            if (errores.Count > 0) return ResultadoDeCatalogo.Mal(errores.ToArray());

            if (producto == null)
            {
                producto = new ProductoServicio { IdEmpresa = idEmpresa, CreadoPor = usuario, FechaCreacion = DateTime.UtcNow };
                _db.ProductosServicios.Add(producto);
            }
            else
            {
                producto.ModificadoPor = usuario;
                producto.FechaModificacion = DateTime.UtcNow;
            }

            producto.Codigo = codigo!;
            producto.Descripcion = descripcion;
            if (elegido != null) producto.Tipo = elegido.Clave;
            producto.PrecioDefault = datos.Precio!.Value;
            producto.IdImpuestoDefault = datos.IdImpuesto;
            producto.Activo = datos.Activo;

            try
            {
                await _db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                return ResultadoDeCatalogo.Mal("Otra persona cambió este producto mientras lo editaba. Vuelva a abrirlo.");
            }
            catch (DbUpdateException ex) when (ex.GetBaseException() is SqlException { Number: 2601 or 2627 })
            {
                return ResultadoDeCatalogo.Mal($"Ya hay un producto con el código {codigo}.");
            }

            return ResultadoDeCatalogo.Bien(producto.IdProducto);
        }

        public async Task<ResultadoDeCatalogo> EliminarAsync(int idEmpresa, int idProducto, string usuario, CancellationToken ct = default)
        {
            var producto = await _db.ProductosServicios
                .FirstOrDefaultAsync(p => p.IdProducto == idProducto && p.IdEmpresa == idEmpresa && !p.Eliminado, ct);
            if (producto == null) return ResultadoDeCatalogo.Mal(NoExiste);

            if ((await EnFacturasAsync(new List<int> { idProducto }, ct)).Count > 0)
                return ResultadoDeCatalogo.Mal("Este producto ya aparece en facturas: no se elimina. Desactívelo.");

            producto.Eliminado = true;
            producto.FechaEliminado = DateTime.UtcNow;
            producto.Activo = false;
            producto.ModificadoPor = usuario;
            producto.FechaModificacion = DateTime.UtcNow;

            try
            {
                await _db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                return ResultadoDeCatalogo.Mal("Otra persona cambió este producto. Vuelva a abrirlo.");
            }

            return ResultadoDeCatalogo.Bien(idProducto);
        }

        private static bool Disponible(Impuesto i) => i.Activo && !i.Eliminado && TratamientoDeImpuesto.De(i) != null;

        private async Task<Dictionary<int, Impuesto>> ImpuestosDeAsync(int idEmpresa, CancellationToken ct)
            => await _db.Impuestos.AsNoTracking().Where(i => i.IdEmpresa == idEmpresa).ToDictionaryAsync(i => i.IdImpuesto, ct);

        private static ProductoDelCatalogo AlCatalogo(ProductoServicio p, IReadOnlyDictionary<int, Impuesto> impuestos, bool enFacturas)
        {
            var impuesto = p.IdImpuestoDefault is { } id ? impuestos.GetValueOrDefault(id) : null;
            return new(p.IdProducto, p.Codigo, p.Descripcion, TipoDeProducto.PorClave(p.Tipo), p.PrecioDefault,
                p.IdImpuestoDefault, impuesto?.Nombre, impuesto != null && Disponible(impuesto), p.Activo, enFacturas);
        }

        private async Task<HashSet<int>> EnFacturasAsync(List<int> ids, CancellationToken ct)
            => (await _db.FacturaDetalles.AsNoTracking()
                    .Where(d => d.IdProducto != null && ids.Contains(d.IdProducto.Value))
                    .Select(d => d.IdProducto!.Value)
                    .Distinct()
                    .ToListAsync(ct))
                .ToHashSet();
    }
}
