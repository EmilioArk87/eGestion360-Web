namespace eGestion360Web.Services.Facturacion
{
    /// <summary>Lo que hace falta de una línea para calcularla.</summary>
    public readonly record struct LineaACalcular(decimal Cantidad, decimal PrecioUnitario, decimal DescuentoPorc, decimal Tasa);

    /// <summary>Los importes de una línea, ya con su parte del descuento global.</summary>
    public readonly record struct LineaCalculada(decimal BaseImponible, decimal MontoImpuesto, decimal TotalLinea);

    /// <summary>
    /// Los importes de la factura. <see cref="Subtotal"/> es la suma de las líneas antes del descuento global; todo lo demás es la
    /// suma de <see cref="Lineas"/>, que ya lo llevan repartido.
    /// </summary>
    public sealed record TotalesDeFactura(
        decimal Subtotal, decimal DescuentoGlobal, decimal BaseImponible, decimal Isv15, decimal Isv18, decimal Exento,
        decimal Retencion, decimal Total, IReadOnlyList<LineaCalculada> Lineas);

    /// <summary>
    /// El cálculo de una factura, sin base de datos. La vista previa de <c>Pages/Facturacion/Create.cshtml</c> repite estas mismas
    /// reglas en JavaScript: si cambian aquí, cambian allá.
    ///
    /// 1. La base de cada línea es cantidad × precio menos su descuento, a 2 decimales.
    /// 2. El descuento global se reparte entre las líneas en proporción a esa base, en centavos exactos, y baja la base gravada.
    /// 3. El ISV de cada línea se calcula sobre la base ya descontada; la cabecera es la suma de las líneas.
    /// </summary>
    public static class CalculoDeFactura
    {
        /// <summary>
        /// Las tasas que la factura sabe guardar por separado (exento, 15 % y 18 %). Con otra, la cabecera no tendría dónde
        /// sumar el impuesto y el total quedaría corto.
        /// </summary>
        public static bool TasaAdmitida(decimal tasa) => tasa is 0m or 15m or 18m;

        public static decimal BaseDeLinea(decimal cantidad, decimal precioUnitario, decimal descuentoPorc)
        {
            var bruto = Redondear(cantidad * precioUnitario, 4);
            return Redondear(bruto * (1m - descuentoPorc / 100m), 2);
        }

        /// <param name="descuentoGlobal">A 2 decimales, entre 0 y el subtotal de las líneas.</param>
        public static TotalesDeFactura Calcular(IReadOnlyList<LineaACalcular> lineas, decimal descuentoGlobal, decimal retencion)
        {
            ArgumentNullException.ThrowIfNull(lineas);

            var bases = lineas.Select(l => BaseDeLinea(l.Cantidad, l.PrecioUnitario, l.DescuentoPorc)).ToList();
            var subtotal = bases.Sum();
            var cuotas = Prorratear(bases, descuentoGlobal);

            var calculadas = new List<LineaCalculada>(lineas.Count);
            decimal baseImponible = 0m, isv15 = 0m, isv18 = 0m, exento = 0m;

            for (var i = 0; i < lineas.Count; i++)
            {
                var tasa = lineas[i].Tasa;
                if (!TasaAdmitida(tasa))
                    throw new ArgumentException($"Tasa no admitida: {tasa}.", nameof(lineas));

                var neta = bases[i] - cuotas[i];
                var impuesto = Redondear(neta * tasa / 100m, 2);
                calculadas.Add(new LineaCalculada(neta, impuesto, neta + impuesto));

                baseImponible += neta;
                if      (tasa == 15m) isv15 += impuesto;
                else if (tasa == 18m) isv18 += impuesto;
                else                  exento += neta;
            }

            var total = baseImponible + isv15 + isv18 - retencion;
            return new TotalesDeFactura(subtotal, descuentoGlobal, baseImponible, isv15, isv18, exento, retencion, total, calculadas);
        }

        /// <summary>
        /// Reparte <paramref name="descuento"/> en proporción a cada base. Cada línea recibe la parte entera en centavos y los
        /// centavos que sobran van a las de mayor resto (a igualdad, a la primera), así que las partes suman exactamente el
        /// descuento y ninguna supera su base.
        /// </summary>
        public static IReadOnlyList<decimal> Prorratear(IReadOnlyList<decimal> bases, decimal descuento)
        {
            ArgumentNullException.ThrowIfNull(bases);

            var subtotal = bases.Sum();
            if (descuento < 0m || descuento > subtotal || descuento != Redondear(descuento, 2))
                throw new ArgumentOutOfRangeException(nameof(descuento), descuento,
                    "El descuento global va a 2 decimales, entre 0 y el subtotal.");

            var cuotas = new decimal[bases.Count];
            if (descuento == 0m) return cuotas;

            var descuentoEnCentavos = descuento * 100m;
            var subtotalEnCentavos = subtotal * 100m;
            var restos = new decimal[bases.Count];
            var repartido = 0m;

            for (var i = 0; i < bases.Count; i++)
            {
                var producto = descuentoEnCentavos * (bases[i] * 100m);
                restos[i] = producto % subtotalEnCentavos;
                var centavos = (producto - restos[i]) / subtotalEnCentavos;
                cuotas[i] = centavos / 100m;
                repartido += centavos;
            }

            var sobrantes = (int)(descuentoEnCentavos - repartido);
            foreach (var i in Enumerable.Range(0, bases.Count).OrderByDescending(i => restos[i]).ThenBy(i => i).Take(sobrantes))
                cuotas[i] += 0.01m;

            return cuotas;
        }

        private static decimal Redondear(decimal valor, int decimales) => Math.Round(valor, decimales, MidpointRounding.AwayFromZero);
    }
}
