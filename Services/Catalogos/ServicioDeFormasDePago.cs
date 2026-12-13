using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Models.Catalogos;

namespace eGestion360Web.Services.Catalogos
{
    /// <summary>
    /// Clase de una forma de pago. Hoy ningún documento la lee; de ella salen las marcas «afecta caja» y «afecta banco», que la
    /// pantalla no muestra (K4) pero que así no quedan guardadas con un valor equivocado.
    /// </summary>
    public sealed record TipoDeFormaDePago(string Clave, string Nombre, bool AfectaCaja, bool AfectaBanco)
    {
        public static readonly TipoDeFormaDePago Efectivo = new("efectivo", "Efectivo", true, false);
        public static readonly TipoDeFormaDePago Transferencia = new("transferencia", "Transferencia", false, true);
        public static readonly TipoDeFormaDePago Tarjeta = new("tarjeta", "Tarjeta", false, true);
        public static readonly TipoDeFormaDePago Cheque = new("cheque", "Cheque", true, false);
        public static readonly TipoDeFormaDePago Deposito = new("deposito", "Depósito", false, true);
        public static readonly TipoDeFormaDePago Otro = new("otro", "Otro", false, false);

        public static readonly IReadOnlyList<TipoDeFormaDePago> Todos = new[] { Efectivo, Transferencia, Tarjeta, Cheque, Deposito, Otro };

        public static TipoDeFormaDePago? PorClave(string? clave) => Todos.FirstOrDefault(t => t.Clave == clave);
    }

    /// <param name="Tipo">Nulo si el guardado no es de los que ofrece la pantalla.</param>
    public sealed record FormaDePagoDelCatalogo(int Id, string Codigo, string Nombre, TipoDeFormaDePago? Tipo, bool Activo);

    /// <param name="Id">0 para una nueva.</param>
    /// <param name="Tipo">Clave de <see cref="TipoDeFormaDePago"/>.</param>
    public sealed record DatosDeFormaDePago(int Id, string? Codigo, string? Nombre, string? Tipo, bool Activo);

    /// <summary>El catálogo de formas de pago de una empresa (entrega E2 del plan de catálogos de Facturación). Aquí viven sus reglas.</summary>
    public interface IServicioDeFormasDePago
    {
        Task<IReadOnlyList<FormaDePagoDelCatalogo>> ListarAsync(int idEmpresa, string? buscar = null, CancellationToken ct = default);

        /// <summary>Nulo si no existe en esa empresa.</summary>
        Task<FormaDePagoDelCatalogo?> ObtenerAsync(int idEmpresa, int idFormaPago, CancellationToken ct = default);

        Task<ResultadoDeCatalogo> GuardarAsync(int idEmpresa, DatosDeFormaDePago datos, string usuario, CancellationToken ct = default);

        /// <summary>Agrega las habituales, sin repetir un código ni una clase que la empresa ya tenga activa. Devuelve cuántas agregó.</summary>
        Task<int> CargarSugeridosAsync(int idEmpresa, string usuario, CancellationToken ct = default);
    }

    public sealed class ServicioDeFormasDePago : IServicioDeFormasDePago
    {
        private static readonly (string Codigo, TipoDeFormaDePago Tipo)[] Sugeridas =
        {
            ("EFECTIVO", TipoDeFormaDePago.Efectivo),
            ("TRANSF", TipoDeFormaDePago.Transferencia),
            ("TARJETA", TipoDeFormaDePago.Tarjeta),
            ("CHEQUE", TipoDeFormaDePago.Cheque),
            ("DEPOSITO", TipoDeFormaDePago.Deposito),
        };

        private readonly ApplicationDbContext _db;

        public ServicioDeFormasDePago(ApplicationDbContext db) => _db = db;

        public async Task<IReadOnlyList<FormaDePagoDelCatalogo>> ListarAsync(int idEmpresa, string? buscar = null, CancellationToken ct = default)
        {
            var consulta = _db.FormasPago.AsNoTracking().Where(f => f.IdEmpresa == idEmpresa && !f.Eliminado);
            if (!string.IsNullOrWhiteSpace(buscar))
            {
                var texto = buscar.Trim().ToLower();
                consulta = consulta.Where(f => f.Codigo.ToLower().Contains(texto) || f.Nombre.ToLower().Contains(texto));
            }

            return (await consulta.ToListAsync(ct))
                .OrderByDescending(f => f.Activo).ThenBy(f => f.Nombre, StringComparer.CurrentCultureIgnoreCase)
                .Select(AlCatalogo)
                .ToList();
        }

        public async Task<FormaDePagoDelCatalogo?> ObtenerAsync(int idEmpresa, int idFormaPago, CancellationToken ct = default)
        {
            var forma = await _db.FormasPago.AsNoTracking()
                .FirstOrDefaultAsync(f => f.IdFormaPago == idFormaPago && f.IdEmpresa == idEmpresa && !f.Eliminado, ct);
            return forma == null ? null : AlCatalogo(forma);
        }

        public async Task<ResultadoDeCatalogo> GuardarAsync(int idEmpresa, DatosDeFormaDePago datos, string usuario, CancellationToken ct = default)
        {
            if (idEmpresa <= 0) return ResultadoDeCatalogo.Mal("Entre a una empresa para administrar sus formas de pago.");

            FormaPago? forma = null;
            if (datos.Id != 0)
            {
                forma = await _db.FormasPago.FirstOrDefaultAsync(f => f.IdFormaPago == datos.Id && f.IdEmpresa == idEmpresa && !f.Eliminado, ct);
                if (forma == null) return ResultadoDeCatalogo.Mal("La forma de pago no existe en esta empresa.");
            }

            var errores = new List<string>();
            var codigo = ReglasDeCatalogo.Codigo(datos.Codigo, 20, errores);
            var nombre = ReglasDeCatalogo.Nombre(datos.Nombre, 80, errores);

            var elegido = TipoDeFormaDePago.PorClave(datos.Tipo);
            // Una guardada con otra clase la conserva si no se elige ninguna.
            var conservaLaSuya = forma != null && string.IsNullOrWhiteSpace(datos.Tipo) && TipoDeFormaDePago.PorClave(forma.Tipo) == null;
            if (elegido == null && !conservaLaSuya) errores.Add("Elija el tipo.");

            if (codigo != null)
            {
                // Cuenta también las eliminadas: el índice único de la base las incluye.
                var repetida = await _db.FormasPago.AsNoTracking()
                    .Where(f => f.IdEmpresa == idEmpresa && f.IdFormaPago != datos.Id && f.Codigo == codigo)
                    .Select(f => new { f.Eliminado })
                    .FirstOrDefaultAsync(ct);
                if (repetida != null)
                    errores.Add(repetida.Eliminado
                        ? $"El código {codigo} lo usó una forma de pago eliminada: elija otro."
                        : $"Ya hay una forma de pago con el código {codigo}.");
            }

            if (errores.Count > 0) return ResultadoDeCatalogo.Mal(errores.ToArray());

            if (forma == null)
            {
                forma = Nueva(idEmpresa, codigo!, nombre!, elegido!, usuario);
                forma.Activo = datos.Activo;
                _db.FormasPago.Add(forma);
            }
            else
            {
                forma.Codigo = codigo!;
                forma.Nombre = nombre!;
                forma.Activo = datos.Activo;
                forma.ModificadoPor = usuario;
                forma.FechaModificacion = DateTime.UtcNow;
                if (elegido != null && elegido.Clave != forma.Tipo) Aplicar(forma, elegido);
            }

            try
            {
                await _db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                return ResultadoDeCatalogo.Mal("Otra persona cambió esta forma de pago mientras la editaba. Vuelva a abrirla.");
            }
            catch (DbUpdateException ex) when (ex.GetBaseException() is SqlException { Number: 2601 or 2627 })
            {
                return ResultadoDeCatalogo.Mal($"Ya hay una forma de pago con el código {codigo}.");
            }

            return ResultadoDeCatalogo.Bien(forma.IdFormaPago);
        }

        public async Task<int> CargarSugeridosAsync(int idEmpresa, string usuario, CancellationToken ct = default)
        {
            if (idEmpresa <= 0) return 0;

            var existentes = await _db.FormasPago.AsNoTracking().Where(f => f.IdEmpresa == idEmpresa).ToListAsync(ct);
            var agregadas = 0;
            foreach (var (codigo, tipo) in Sugeridas)
            {
                if (existentes.Any(f => string.Equals(f.Codigo, codigo, StringComparison.OrdinalIgnoreCase))) continue;
                if (existentes.Any(f => f.Activo && !f.Eliminado && f.Tipo == tipo.Clave)) continue;
                _db.FormasPago.Add(Nueva(idEmpresa, codigo, tipo.Nombre, tipo, usuario));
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

        private static FormaDePagoDelCatalogo AlCatalogo(FormaPago f)
            => new(f.IdFormaPago, f.Codigo, f.Nombre, TipoDeFormaDePago.PorClave(f.Tipo), f.Activo);

        private static FormaPago Nueva(int idEmpresa, string codigo, string nombre, TipoDeFormaDePago tipo, string usuario)
        {
            var forma = new FormaPago
            {
                IdEmpresa = idEmpresa,
                Codigo = codigo,
                Nombre = nombre,
                CreadoPor = usuario,
                FechaCreacion = DateTime.UtcNow
            };
            Aplicar(forma, tipo);
            return forma;
        }

        private static void Aplicar(FormaPago forma, TipoDeFormaDePago tipo)
        {
            forma.Tipo = tipo.Clave;
            forma.AfectaCaja = tipo.AfectaCaja;
            forma.AfectaBanco = tipo.AfectaBanco;
        }
    }
}
