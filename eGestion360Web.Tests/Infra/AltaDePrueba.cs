using eGestion360Web.Data;
using eGestion360Web.Models.Plataforma;
using eGestion360Web.Services.Plataforma;

namespace eGestion360Web.Tests.Infra
{
    /// <summary>
    /// Lo que el alta de un suscriptor (F1.9b) necesita en la base: los derechos, tres planes y las plantillas de rol de dos módulos con sus
    /// permisos. Los módulos ya vienen sembrados por el modelo. Sirve igual sobre SQLite y sobre SQL Server.
    /// </summary>
    public static class AltaDePrueba
    {
        /// <summary>Las versiones de plan sembradas (los números los pone la base).</summary>
        public sealed record Planes(int Flota, int Psicologia, int SinUsuarios);

        public const string CorreoDelAdministrador = "ana.martinez@cliente.hn";
        public const string DniDelAdministrador = "0801199012345";

        /// <summary>Guarda por pasos: en SQL Server los números los pone la base.</summary>
        public static Planes Sembrar(ApplicationDbContext db)
        {
            var antes = new DateTime(2026, 9, 1, 12, 0, 0, DateTimeKind.Utc);

            Derecho Derecho(string codigo, string tipo) => new()
            {
                Codigo = codigo, Tipo = tipo, Descripcion = codigo, CreadoPor = "pruebas", FechaCreacion = antes,
            };
            var derechos = new[]
            {
                Derecho("modulo.flota", TipoDerecho.Modulo), Derecho("modulo.psicologia", TipoDerecho.Modulo),
                Derecho("limite.usuarios", TipoDerecho.Limite), Derecho("limite.empresas", TipoDerecho.Limite),
            };
            db.Derechos.AddRange(derechos);
            db.SaveChanges();

            int NuevoPlan(string codigo)
            {
                var plan = new Plan { Codigo = codigo, Nombre = "Plan " + codigo, Activo = true, CreadoPor = "pruebas", FechaCreacion = antes };
                db.Planes.Add(plan);
                db.SaveChanges();
                var version = new PlanVersion
                {
                    IdPlan = plan.IdPlan, Numero = 1, VigenteDesde = new DateOnly(2026, 9, 1), CreadoPor = "pruebas", FechaCreacion = antes,
                };
                db.PlanVersiones.Add(version);
                db.SaveChanges();
                return version.IdPlanVersion;
            }
            var planes = new Planes(NuevoPlan("flota"), NuevoPlan("psicologia"), NuevoPlan("sin_usuarios"));

            void Concede(int version, string codigo, int? tope = null)
            {
                var d = derechos.Single(x => x.Codigo == codigo);
                db.PlanVersionDerechos.Add(new PlanVersionDerecho
                {
                    IdPlanVersion = version, IdDerecho = d.IdDerecho, TipoDelDerecho = d.Tipo, ValorLimite = tope, CreadoPor = "pruebas", FechaCreacion = antes,
                });
            }
            Concede(planes.Flota, "modulo.flota"); Concede(planes.Flota, "limite.usuarios", 5); Concede(planes.Flota, "limite.empresas", 1);
            Concede(planes.Psicologia, "modulo.psicologia"); Concede(planes.Psicologia, "limite.usuarios", 3);
            Concede(planes.SinUsuarios, "modulo.flota"); Concede(planes.SinUsuarios, "limite.usuarios", 0);
            db.SaveChanges();

            var orden = 900;
            foreach (var modulo in new[] { "flota", "psicologia" })
            {
                var permisos = new[] { "ver", "editar" }.Select(accion => new Permiso
                {
                    Codigo = $"{modulo}.prueba.{accion}", Modulo = modulo, Recurso = "prueba", Accion = accion, Ambito = "modulo",
                    Descripcion = accion + " " + modulo, Orden = ++orden, Activo = true, CreadoPor = "pruebas", FechaCreacion = antes,
                }).ToList();
                db.Permisos.AddRange(permisos);
                db.SaveChanges();

                foreach (var (clave, nombre, cuantos) in new[] { ("administrador", "Administrador", 2), ("consulta", "Consulta", 1) })
                {
                    var plantilla = new RolPlantilla
                    {
                        Codigo = $"{modulo}_{clave}", Modulo = modulo, Nombre = nombre, Descripcion = nombre + " del módulo",
                        Orden = ++orden, Activo = true, CreadoPor = "pruebas", FechaCreacion = antes,
                    };
                    db.RolesPlantilla.Add(plantilla);
                    db.SaveChanges();
                    foreach (var permiso in permisos.Take(cuantos))
                        db.RolesPlantillaPermisos.Add(new RolPlantillaPermiso
                        {
                            IdRolPlantilla = plantilla.IdRolPlantilla, IdPermiso = permiso.IdPermiso, Modulo = modulo, CreadoPor = "pruebas", FechaCreacion = antes,
                        });
                    db.SaveChanges();
                }
            }

            return planes;
        }

        public static AltaDeSuscriptor Datos(int plan, string codigo = "acme", string correo = CorreoDelAdministrador,
            string documento = DniDelAdministrador, string? codigoDeEmpresa = null)
            => new(codigo, "Transportes Acme", plan, codigoDeEmpresa, "Transportes Acme S. de R.L.", "Acme", "08019012345678", "HN", "HNL",
                "America/Tegucigalpa",
                new PrimerAdministrador(correo, "Ana", null, "Martínez", null, "DNI", documento, "HN", new DateOnly(1990, 5, 14)));
    }
}
