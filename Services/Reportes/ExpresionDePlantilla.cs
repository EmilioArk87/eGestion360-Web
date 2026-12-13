using System.Text.RegularExpressions;

namespace eGestion360Web.Services.Reportes
{
    /// <summary>
    /// Revisa lo que va entre llaves en un texto fijo de una plantilla de pdfme (ADR-031, RP12 y RP19): <c>{campo}</c>, <c>{campo || 'texto'}</c> o
    /// <c>{campo == 'valor' ? 'uno' : 'otro'}</c>. pdfme admite mucho más y, cuando no entiende algo, lo imprime tal cual con sus llaves; aquí
    /// solo pasa lo sencillo y con campos que existen, para que el error se vea al guardar y no en el papel.
    /// </summary>
    public static class ExpresionDePlantilla
    {
        /// <summary>Los que pone pdfme en cualquier plantilla: página, total de páginas, fecha y fecha con hora.</summary>
        private static readonly HashSet<string> DeLaHoja = new(StringComparer.Ordinal) { "currentPage", "totalPages", "date", "dateTime" };

        // JavaScript no admite 1.2.3 ni un número con ceros a la izquierda; pdfme imprimiría la expresión tal cual.
        private static readonly Regex NumeroValido = new(@"^(0|[1-9][0-9]*)(\.[0-9]+)?$", RegexOptions.CultureInvariant);

        private const int LargoMaximo = 1000;
        private const int ProfundidadMaxima = 40;

        /// <summary>Los problemas del texto, en español; vacío si todo se entiende y todo campo existe.</summary>
        public static IReadOnlyList<string> Errores(string texto, IReadOnlySet<string> campos)
        {
            ArgumentNullException.ThrowIfNull(texto);
            ArgumentNullException.ThrowIfNull(campos);
            var errores = new List<string>();
            foreach (var (codigo, cerrada) in Llaves(texto))
            {
                if (!cerrada) { errores.Add("hay una llave «{» sin cerrar"); break; }
                if (codigo.Length == 0) { errores.Add("hay unas llaves vacías"); continue; }
                if (codigo.Length > LargoMaximo) { errores.Add("hay una expresión demasiado larga"); continue; }

                var error = new Lector(codigo, campos).Revisar();
                if (error != null) errores.Add($"{{{Corto(codigo)}}}: {error}");
            }
            return errores;
        }

        /// <summary>Los trozos entre llaves, contándolas como pdfme: sin mirar si están dentro de comillas.</summary>
        private static IEnumerable<(string Codigo, bool Cerrada)> Llaves(string texto)
        {
            var i = 0;
            while ((i = texto.IndexOf('{', i)) >= 0)
            {
                var abiertas = 1;
                var fin = i + 1;
                for (; fin < texto.Length && abiertas > 0; fin++)
                {
                    if (texto[fin] == '{') abiertas++;
                    else if (texto[fin] == '}') abiertas--;
                }
                if (abiertas > 0) { yield return (string.Empty, false); yield break; }

                yield return (texto[(i + 1)..(fin - 1)].Trim(), true);
                i = fin;
            }
        }

        private static string Corto(string codigo) => codigo.Length <= 60 ? codigo : codigo[..57] + "…";

        private sealed class ExpresionInvalida : Exception
        {
            public ExpresionInvalida(string mensaje) : base(mensaje) { }
        }

        private enum Clase { Texto, Numero, Nombre, Signo, Fin }

        // Gramática:  expresión   = o [ ? expresión : expresión ]
        //             o           = y { || y }
        //             y           = comparación { && comparación }
        //             comparación = negado [ (== != === !== < > <= >=) negado ]
        //             negado      = { ! } valor
        //             valor       = 'texto' | número | campo | ( expresión )
        private sealed class Lector
        {
            private static readonly string[] Signos = { "===", "!==", "==", "!=", "<=", ">=", "||", "&&", "<", ">", "!", "?", ":", "(", ")" };
            private static readonly HashSet<string> Comparaciones = new(StringComparer.Ordinal) { "===", "!==", "==", "!=", "<=", ">=", "<", ">" };

            private readonly string _codigo;
            private readonly IReadOnlySet<string> _campos;
            private int _posicion;
            private int _profundidad;
            private Clase _clase;
            private string _valor = string.Empty;

            public Lector(string codigo, IReadOnlySet<string> campos)
            {
                _codigo = codigo;
                _campos = campos;
            }

            public string? Revisar()
            {
                try
                {
                    Avanzar();
                    Expresion();
                    if (_clase != Clase.Fin) throw NoSeEntiende();
                    return null;
                }
                catch (ExpresionInvalida ex)
                {
                    return ex.Message;
                }
            }

            private void Expresion()
            {
                if (++_profundidad > ProfundidadMaxima) throw new ExpresionInvalida("tiene demasiados paréntesis o condiciones anidadas");
                O();
                if (EsSigno("?"))
                {
                    Avanzar();
                    Expresion();
                    if (!EsSigno(":")) throw new ExpresionInvalida("a la condición le falta «:» y lo que va cuando no se cumple");
                    Avanzar();
                    Expresion();
                }
                _profundidad--;
            }

            private void O()
            {
                Y();
                while (EsSigno("||")) { Avanzar(); Y(); }
            }

            private void Y()
            {
                Comparacion();
                while (EsSigno("&&")) { Avanzar(); Comparacion(); }
            }

            private void Comparacion()
            {
                Negado();
                if (_clase != Clase.Signo || !Comparaciones.Contains(_valor)) return;
                Avanzar();
                Negado();
            }

            private void Negado()
            {
                while (EsSigno("!")) Avanzar();
                Valor();
            }

            private void Valor()
            {
                switch (_clase)
                {
                    case Clase.Texto or Clase.Numero:
                        Avanzar();
                        return;
                    case Clase.Nombre:
                        if (!_campos.Contains(_valor) && !DeLaHoja.Contains(_valor)) throw new ExpresionInvalida($"«{_valor}» no es un campo de esta fuente");
                        Avanzar();
                        return;
                    case Clase.Signo when _valor == "(":
                        Avanzar();
                        Expresion();
                        if (!EsSigno(")")) throw new ExpresionInvalida("falta cerrar un paréntesis");
                        Avanzar();
                        return;
                    default:
                        throw NoSeEntiende();
                }
            }

            private bool EsSigno(string signo) => _clase == Clase.Signo && _valor == signo;

            private ExpresionInvalida NoSeEntiende() => new(_clase == Clase.Fin
                ? "está incompleta"
                : $"no se entiende desde «{_valor}»; usa {{campo}}, {{campo || 'texto'}} o {{campo == 'valor' ? 'uno' : 'otro'}}");

            private void Avanzar()
            {
                while (_posicion < _codigo.Length && char.IsWhiteSpace(_codigo[_posicion])) _posicion++;
                if (_posicion >= _codigo.Length) { (_clase, _valor) = (Clase.Fin, string.Empty); return; }

                var inicio = _posicion;
                var c = _codigo[_posicion];
                if (c is '\'' or '"')
                {
                    for (_posicion++; _posicion < _codigo.Length && _codigo[_posicion] != c; _posicion++)
                    {
                        if (_codigo[_posicion] is '\\' or '\n' or '\r') throw new ExpresionInvalida("un texto entre comillas no puede llevar «\\» ni saltos de línea");
                    }
                    if (_posicion >= _codigo.Length) throw new ExpresionInvalida("hay un texto con las comillas sin cerrar");
                    _posicion++;
                    (_clase, _valor) = (Clase.Texto, _codigo[inicio.._posicion]);
                }
                else if (char.IsAsciiDigit(c))
                {
                    while (_posicion < _codigo.Length && (char.IsAsciiDigit(_codigo[_posicion]) || _codigo[_posicion] == '.')) _posicion++;
                    (_clase, _valor) = (Clase.Numero, _codigo[inicio.._posicion]);
                    if (!NumeroValido.IsMatch(_valor)) throw NoSeEntiende();
                }
                else if (char.IsLetter(c) || c == '_')
                {
                    while (_posicion < _codigo.Length && (char.IsLetterOrDigit(_codigo[_posicion]) || _codigo[_posicion] == '_')) _posicion++;
                    (_clase, _valor) = (Clase.Nombre, _codigo[inicio.._posicion]);
                }
                else
                {
                    var signo = Signos.FirstOrDefault(s => string.CompareOrdinal(_codigo, _posicion, s, 0, s.Length) == 0);
                    (_clase, _valor) = (Clase.Signo, signo ?? c.ToString());
                    _posicion += _valor.Length;
                }
            }
        }
    }
}
