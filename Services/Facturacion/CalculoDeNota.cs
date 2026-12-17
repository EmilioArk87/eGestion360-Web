using eGestion360Web.Models.Facturacion;

namespace eGestion360Web.Services.Facturacion
{
    /// <summary>
    /// Una línea de la factura de origen, con lo que ya se acreditó de ella en notas de crédito anteriores. <c>Tasa</c> es la que se
    /// cobró (0 si estaba exenta, exonerada o a tasa cero) y <c>Clase</c> dice cómo contó frente al ISV (<see cref="ClasesDeIsv"/>).
    /// </summary>
    public sealed record LineaDeOrigen(
        int IdFacturaDetalle, int NumeroLinea, int? IdProducto, string Descripcion, decimal Cantidad, decimal PrecioUnitario,
        int? IdImpuesto, decimal Tasa, string Clase, decimal BaseImponible, decimal MontoImpuesto,
        decimal CantidadAcreditada = 0m, decimal BaseAcreditada = 0m, decimal IsvAcreditado = 0m)
    {
        public decimal CantidadRestante => Cantidad - CantidadAcreditada;
        public decimal BaseRestante => BaseImponible - BaseAcreditada;
        public decimal IsvRestante => MontoImpuesto - IsvAcreditado;
    }

    /// <summary>
    /// Lo que se pide acreditar de una línea de la factura. <c>Importe</c> es la base sin ISV; sin él (nulo) se toma la parte que le
    /// toca a la cantidad devuelta, y si es todo lo que quedaba de la línea, todo lo que quedaba de su base.
    /// </summary>
    public sealed record DevolucionDeLinea(int IdFacturaDetalle, decimal Cantidad, decimal? Importe = null);

    /// <summary>Una línea de una nota de débito, antes de calcularla. <c>Tasa</c> y <c>AlicuotaCero</c> salen del impuesto elegido.</summary>
    public sealed record LineaDeDebito(
        int? IdProducto, string Descripcion, decimal Cantidad, decimal PrecioUnitario, int? IdImpuesto, decimal Tasa, bool AlicuotaCero = false);

    public sealed record LineaDeNotaCalculada(
        int NumeroLinea, int? IdFacturaDetalle, int? IdProducto, string Descripcion, decimal Cantidad, decimal PrecioUnitario,
        int? IdImpuesto, decimal Tasa, string Clase, decimal BaseImponible, decimal MontoImpuesto)
    {
        public decimal TotalLinea => BaseImponible + MontoImpuesto;
    }

    /// <summary>
    /// Los importes de una nota. Igual que en la factura, <see cref="BaseImponible"/> incluye lo exento, lo exonerado y lo de tasa
    /// cero, que además van cada uno en su propio importe; <see cref="Monto"/> es la base más el ISV.
    /// </summary>
    public sealed record TotalesDeNota(
        IReadOnlyList<LineaDeNotaCalculada> Lineas, decimal BaseImponible, decimal Isv15, decimal Isv18, decimal Exento,
        decimal Exonerado, decimal TasaCero)
    {
        public decimal Monto => BaseImponible + Isv15 + Isv18;
    }

    public sealed record ResultadoDeNota(TotalesDeNota? Totales, IReadOnlyList<string> Errores)
    {
        public bool Ok => Totales is not null && Errores.Count == 0;
    }

    /// <summary>A dónde va el dinero de una nota de crédito: lo que baja la deuda de la factura y lo que queda a favor del cliente.</summary>
    public readonly record struct RepartoDelDinero(decimal AplicadoAFactura, decimal SaldoAFavor)
    {
        /// <summary>Lo que no fue ni a la deuda ni al cliente (la retención que nunca se cobró, por ejemplo).</summary>
        public decimal SinDestino(decimal monto) => monto - AplicadoAFactura - SaldoAFavor;
    }

    /// <summary>
    /// El cálculo de las notas de crédito y de débito, sin base de datos.
    ///
    /// Crédito: cada línea toma una parte de una línea de la factura. Con la cantidad y la base que ya se acreditaron de ella no se
    /// puede pasar de lo facturado, y el ISV es el de esa línea: si la nota agota su base, el ISV es todo lo que le quedaba (así una
    /// nota que devuelve todo suma exactamente el total de la factura, sin centavos de diferencia).
    ///
    /// Débito: líneas libres, con las mismas reglas que las de una factura (<see cref="CalculoDeFactura"/>), sin descuentos.
    /// </summary>
    public static class CalculoDeNota
    {
        public static ResultadoDeNota Credito(IReadOnlyList<LineaDeOrigen> origen, IReadOnlyList<DevolucionDeLinea> pedidas)
        {
            ArgumentNullException.ThrowIfNull(origen);
            ArgumentNullException.ThrowIfNull(pedidas);

            var porId = origen.ToDictionary(o => o.IdFacturaDetalle);
            var errores = new List<string>();
            var lineas = new List<LineaDeNotaCalculada>();
            var vistas = new HashSet<int>();

            foreach (var p in pedidas)
            {
                if (!porId.TryGetValue(p.IdFacturaDetalle, out var o))
                {
                    errores.Add("Una de las líneas no pertenece a la factura.");
                    continue;
                }
                var nombre = $"Línea {o.NumeroLinea} de la factura";

                // Una fila que quedó en blanco (nada de cantidad ni de importe) simplemente no se toma.
                if (p.Cantidad == 0m && (p.Importe is null || p.Importe == 0m)) continue;

                if (!vistas.Add(p.IdFacturaDetalle)) { errores.Add($"{nombre}: está repetida."); continue; }

                if (p.Cantidad < 0m || p.Cantidad != Redondear(p.Cantidad, 4))
                { errores.Add($"{nombre}: la cantidad va de 0 a 4 decimales."); continue; }
                if (p.Cantidad > o.CantidadRestante)
                {
                    errores.Add($"{nombre}: la cantidad ({p.Cantidad:0.####}) supera lo que queda por acreditar ({o.CantidadRestante:0.####}).");
                    continue;
                }

                decimal importe;
                if (p.Importe is { } escrito)
                {
                    if (escrito < 0m || escrito != Redondear(escrito, 2))
                    { errores.Add($"{nombre}: el importe va a 2 decimales y no puede ser negativo."); continue; }
                    importe = escrito;
                }
                else
                {
                    importe = p.Cantidad == o.CantidadRestante
                        ? o.BaseRestante
                        : Math.Min(Redondear(o.BaseImponible * p.Cantidad / o.Cantidad, 2), o.BaseRestante);
                }

                if (importe <= 0m) { errores.Add($"{nombre}: indique el importe que se acredita."); continue; }
                if (importe > o.BaseRestante)
                {
                    errores.Add($"{nombre}: el importe ({importe:N2}) supera lo que queda por acreditar de esa línea ({o.BaseRestante:N2}).");
                    continue;
                }
                if (o.Clase == ClasesDeIsv.Gravado && o.Tasa is not (15m or 18m))
                { errores.Add($"{nombre}: su tasa de ISV ({o.Tasa:0.##} %) no se puede acreditar."); continue; }

                var agota = importe == o.BaseRestante;
                var isv = agota ? o.IsvRestante : Redondear(importe * o.Tasa / 100m, 2);
                isv = Math.Max(0m, Math.Min(isv, o.IsvRestante));

                lineas.Add(new LineaDeNotaCalculada(
                    lineas.Count + 1, o.IdFacturaDetalle, o.IdProducto, o.Descripcion, p.Cantidad, o.PrecioUnitario, o.IdImpuesto,
                    o.Tasa, o.Clase, importe, isv));
            }

            if (errores.Count == 0 && lineas.Count == 0)
                errores.Add("Elija al menos una línea de la factura, con su cantidad o su importe.");

            return errores.Count > 0 ? new ResultadoDeNota(null, errores) : new ResultadoDeNota(Sumar(lineas), errores);
        }

        public static ResultadoDeNota Debito(IReadOnlyList<LineaDeDebito> pedidas, bool adquirenteExonerado)
        {
            ArgumentNullException.ThrowIfNull(pedidas);

            var errores = new List<string>();
            if (pedidas.Count == 0) errores.Add("La nota de débito debe tener al menos una línea.");

            var n = 0;
            foreach (var l in pedidas)
            {
                n++;
                if (string.IsNullOrWhiteSpace(l.Descripcion)) errores.Add($"Línea {n}: descripción requerida.");
                if (l.Cantidad <= 0m) errores.Add($"Línea {n}: la cantidad debe ser mayor que 0.");
                if (l.PrecioUnitario <= 0m) errores.Add($"Línea {n}: el precio debe ser mayor que 0.");
                if (!CalculoDeFactura.TasaAdmitida(l.Tasa)) errores.Add($"Línea {n}: la tasa de {l.Tasa:0.##} % no está admitida; use exento, 15 % o 18 %.");
            }
            if (errores.Count > 0) return new ResultadoDeNota(null, errores);

            var calculo = CalculoDeFactura.Calcular(
                pedidas.Select(l => new LineaACalcular(l.Cantidad, l.PrecioUnitario, 0m, l.Tasa, l.AlicuotaCero)).ToList(),
                descuentoGlobal: 0m, retencion: 0m, adquirenteExonerado);

            var lineas = new List<LineaDeNotaCalculada>(pedidas.Count);
            for (var i = 0; i < pedidas.Count; i++)
            {
                var c = calculo.Lineas[i];
                if (c.BaseImponible <= 0m) errores.Add($"Línea {i + 1}: el importe de la línea no puede ser cero.");
                lineas.Add(new LineaDeNotaCalculada(
                    i + 1, null, pedidas[i].IdProducto, pedidas[i].Descripcion.Trim(), pedidas[i].Cantidad, pedidas[i].PrecioUnitario,
                    pedidas[i].IdImpuesto, c.TasaCobrada, c.Clase, c.BaseImponible, c.MontoImpuesto));
            }

            return errores.Count > 0 ? new ResultadoDeNota(null, errores) : new ResultadoDeNota(Sumar(lineas), errores);
        }

        /// <summary>
        /// Primero baja lo que la factura todavía debe; lo que sobra queda a favor del cliente hasta lo que ya había pagado de ella
        /// (sin contar lo que otras notas ya le dejaron a favor).
        /// </summary>
        public static RepartoDelDinero Repartir(decimal montoDeLaNota, decimal saldoDeLaFactura, decimal cobradoNeto)
        {
            var aplicado = Math.Min(montoDeLaNota, Math.Max(0m, saldoDeLaFactura));
            var sobrante = montoDeLaNota - aplicado;
            var aFavor = Math.Min(sobrante, Math.Max(0m, cobradoNeto));
            return new RepartoDelDinero(aplicado, aFavor);
        }

        private static TotalesDeNota Sumar(IReadOnlyList<LineaDeNotaCalculada> lineas)
        {
            decimal baseImponible = 0m, isv15 = 0m, isv18 = 0m, exento = 0m, exonerado = 0m, tasaCero = 0m;
            foreach (var l in lineas)
            {
                baseImponible += l.BaseImponible;
                switch (l.Clase)
                {
                    case ClasesDeIsv.Exento:    exento += l.BaseImponible;    break;
                    case ClasesDeIsv.Exonerado: exonerado += l.BaseImponible; break;
                    case ClasesDeIsv.TasaCero:  tasaCero += l.BaseImponible;  break;
                    default:
                        if (l.Tasa == 15m) isv15 += l.MontoImpuesto;
                        else isv18 += l.MontoImpuesto;
                        break;
                }
            }
            return new TotalesDeNota(lineas, baseImponible, isv15, isv18, exento, exonerado, tasaCero);
        }

        private static decimal Redondear(decimal valor, int decimales) => Math.Round(valor, decimales, MidpointRounding.AwayFromZero);
    }
}
