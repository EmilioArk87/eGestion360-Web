using System.Text.Json;
using eGestion360Web.Models.Facturacion;

namespace eGestion360Web.Services.Facturacion
{
    /// <summary>
    /// Lo que se imprime junto al número de un documento fiscal (factura, nota de crédito o de débito), tal como está hoy: el
    /// documento lo conserva aunque después cambien los datos del emisor, el establecimiento o la autorización.
    /// </summary>
    public static class CopiaDeDatosFiscales
    {
        public static string Crear(FiscalDatosEmisor emisor, NumeroReservado reserva)
        {
            var autorizacion = reserva.Autorizacion!;
            var punto = reserva.Punto!;
            var establecimiento = punto.Establecimiento;

            return JsonSerializer.Serialize(new
            {
                version = 1,
                emisor = new
                {
                    rtn = emisor.Rtn,
                    razonSocial = emisor.RazonSocial,
                    nombreComercial = emisor.NombreComercial,
                    direccion = emisor.Direccion,
                    telefono = emisor.Telefono,
                    correo = emisor.Correo
                },
                establecimiento = new
                {
                    codigo = establecimiento.Codigo,
                    nombre = establecimiento.Nombre,
                    direccion = establecimiento.Direccion,
                    telefono = establecimiento.Telefono
                },
                puntoEmision = new { codigo = punto.Codigo, nombre = punto.Nombre, tipo = punto.Tipo },
                autorizacion = new
                {
                    cai = autorizacion.Cai,
                    modalidad = autorizacion.Modalidad,
                    rangoInicial = NumeracionFiscal.Componer(reserva.Prefijo, autorizacion.RangoInicial),
                    rangoFinal = NumeracionFiscal.Componer(reserva.Prefijo, autorizacion.RangoFinal),
                    fechaLimiteEmision = autorizacion.FechaLimiteEmision.ToString("yyyy-MM-dd")
                }
            });
        }
    }
}
