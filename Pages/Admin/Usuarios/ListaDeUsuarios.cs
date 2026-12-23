using Microsoft.AspNetCore.Mvc.RazorPages;
using eGestion360Web.Services.Permisos;

namespace eGestion360Web.Pages.Admin.Usuarios
{
    /// <summary>
    /// A qué lista vuelve quien crea, edita o invita a un usuario: el personal de la plataforma, a la de todo el sistema; quien administra una
    /// empresa, a la de la suya. Con un permiso que solo deja crear o editar no se ofrece ninguna y se vuelve al menú, que muestra el aviso.
    /// </summary>
    public static class ListaDeUsuarios
    {
        public const string DeLaPlataforma = "/UserManagement";
        public const string DeLaEmpresa = "/Admin/Usuarios/Index";
        public const string Ninguna = "/MainMenu";

        public static string Para(PageModel pagina)
            => pagina.Puede("plataforma.usuarios.ver") ? DeLaPlataforma
             : pagina.Puede("administracion.usuarios.ver") ? DeLaEmpresa
             : Ninguna;
    }
}
