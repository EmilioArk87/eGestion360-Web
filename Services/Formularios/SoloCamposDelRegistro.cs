using System.Collections;
using Microsoft.AspNetCore.Mvc.ModelBinding.Metadata;
using eGestion360Web.Models;
using eGestion360Web.Models.Plataforma;

namespace eGestion360Web.Services.Formularios
{
    /// <summary>
    /// Un formulario llena los campos propios del registro que edita y nada más (F1.10a). Varias pantallas reciben la entidad entera, y sin
    /// esta regla MVC también llenaba sus registros relacionados (las navegaciones) y el suscriptor de la fila. Vale para todas las
    /// pantallas, también las que vengan después. Los formularios con su propia clase de entrada no cambian. La única excepción es el
    /// suscriptor de <see cref="Empresa"/>: su alta, que es solo de la plataforma, lo elige en el formulario y lo valida.
    /// </summary>
    public sealed class SoloCamposDelRegistro : IBindingMetadataProvider
    {
        private const string Modelos = "eGestion360Web.Models";

        public void CreateBindingMetadata(BindingMetadataProviderContext context)
        {
            var clave = context.Key;
            if (clave.MetadataKind != ModelMetadataKind.Property || clave.ContainerType is not { } contenedor || !EsModelo(contenedor)) return;

            var suscriptorDeLaFila = clave.Name == nameof(ITenantEntity.IdTenant) && contenedor != typeof(Empresa);
            if (suscriptorDeLaFila || EsRelacion(clave.ModelType))
                context.BindingMetadata.IsBindingAllowed = false;
        }

        private static bool EsModelo(Type tipo)
            => tipo.Namespace is { } nombre && (nombre == Modelos || nombre.StartsWith(Modelos + ".", StringComparison.Ordinal));

        /// <summary>Otro registro, o una colección de registros.</summary>
        private static bool EsRelacion(Type tipo)
        {
            if (tipo.IsClass && EsModelo(tipo)) return true;
            return tipo.IsGenericType && typeof(IEnumerable).IsAssignableFrom(tipo) && tipo.GetGenericArguments().Any(EsModelo);
        }
    }
}
