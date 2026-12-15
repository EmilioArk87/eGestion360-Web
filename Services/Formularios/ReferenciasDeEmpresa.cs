using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.EntityFrameworkCore;
using eGestion360Web.Data;
using eGestion360Web.Models.Personas;

namespace eGestion360Web.Services.Formularios
{
    /// <summary>
    /// Un formulario solo puede referirse a registros de la empresa en sesión (F1.10a). Las listas de las pantallas ya ofrecen solo los
    /// propios; esto ataja un formulario alterado. La base impide cruzar de suscriptor (claves compuestas y RLS), pero no de una empresa a
    /// otra del mismo suscriptor. Solo se pregunta de quién es: un registro propio que ya se desactivó sigue sirviendo para corregir el
    /// historial. Un campo vacío no se comprueba (si es obligatorio, lo dice su validación).
    /// </summary>
    public static class ReferenciasDeEmpresa
    {
        public static Task ExigirVehiculoAsync(this ModelStateDictionary estado, string campo, ApplicationDbContext db, int idEmpresa, int? id)
            => ExigirAsync(estado, campo, id, v => db.Vehiculos.AnyAsync(x => x.IdVehiculo == v && x.IdEmpresa == idEmpresa), "Elige un vehículo de esta empresa.");

        public static Task ExigirTipoDeVehiculoAsync(this ModelStateDictionary estado, string campo, ApplicationDbContext db, int idEmpresa, int? id)
            => ExigirAsync(estado, campo, id, v => db.TiposVehiculo.AnyAsync(x => x.IdTipoVehiculo == v && x.IdEmpresa == idEmpresa), "Elige un tipo de vehículo de esta empresa.");

        public static Task ExigirRutaAsync(this ModelStateDictionary estado, string campo, ApplicationDbContext db, int idEmpresa, int? id)
            => ExigirAsync(estado, campo, id, v => db.Rutas.AnyAsync(x => x.IdRuta == v && x.IdEmpresa == idEmpresa), "Elige una ruta de esta empresa.");

        public static Task ExigirTallerAsync(this ModelStateDictionary estado, string campo, ApplicationDbContext db, int idEmpresa, int? id)
            => ExigirAsync(estado, campo, id, v => db.Talleres.AnyAsync(x => x.IdTaller == v && x.IdEmpresa == idEmpresa), "Elige un taller de esta empresa.");

        public static Task ExigirCategoriaDeRepuestoAsync(this ModelStateDictionary estado, string campo, ApplicationDbContext db, int idEmpresa, int? id)
            => ExigirAsync(estado, campo, id, v => db.CategoriasRepuesto.AnyAsync(x => x.IdCategoriaRepuesto == v && x.IdEmpresa == idEmpresa), "Elige una categoría de esta empresa.");

        /// <summary>La persona tiene que ser o haber sido empleada de la empresa.</summary>
        public static Task ExigirEmpleadoAsync(this ModelStateDictionary estado, string campo, ApplicationDbContext db, int idEmpresa, int? id)
            => ExigirAsync(estado, campo, id,
                v => db.PersonaEmpresas.AnyAsync(x => x.IdPersona == v && x.IdEmpresa == idEmpresa && x.TipoVinculo == TiposVinculo.Empleado && !x.Eliminado),
                "Elige a una persona del personal de esta empresa.");

        public static Task ExigirCondicionDePagoAsync(this ModelStateDictionary estado, string campo, ApplicationDbContext db, int idEmpresa, int? id)
            => ExigirAsync(estado, campo, id, v => db.CondicionesPago.AnyAsync(x => x.IdCondicionPago == v && x.IdEmpresa == idEmpresa && !x.Eliminado),
                "La condición de pago no es válida.");

        private static async Task ExigirAsync(ModelStateDictionary estado, string campo, int? id, Func<int, Task<bool>> esDeLaEmpresa, string mensaje)
        {
            // Un cero es «no se eligió nada» en un campo obligatorio: tampoco es de la empresa y se avisa aquí en lugar de fallar al guardar.
            if (id is { } valor && !await esDeLaEmpresa(valor)) estado.AddModelError(campo, mensaje);
        }
    }
}
