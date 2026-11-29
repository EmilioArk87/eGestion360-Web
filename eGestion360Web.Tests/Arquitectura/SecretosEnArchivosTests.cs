using System.Text.RegularExpressions;

namespace eGestion360Web.Tests.Arquitectura
{
    /// <summary>
    /// Ningún archivo del repositorio lleva un secreto escrito. La conexión de la base, las claves iniciales de unos usuarios y una
    /// clave de cifrado estuvieron en scripts y documentos hasta el 2026-11-28 (antes, también en <c>appsettings.json</c> y como valor
    /// por omisión en el código). Estas pruebas buscan esas formas. El aviso dice archivo, línea y regla, nunca el valor.
    /// Reconocen formas conocidas: no reemplazan revisar lo que se va a commitear. Si fallan, se saca el valor del archivo; una
    /// excepción es solo para un dato de ejemplo que ya era público, y lleva su motivo.
    /// </summary>
    public class SecretosEnArchivosTests
    {
        private const string CadenaDeConexion = "contraseña en una cadena de conexión";
        private const string VariableDeConsola = "contraseña o clave en una variable de consola";
        private const string EnSqlcmd = "contraseña en sqlcmd -P";
        private const string AjustesDeAplicacion = "secreto en un archivo de ajustes";
        private const string ValorPorOmision = "secreto por omisión en el código";
        private const string ClaveDeCifrado = "clave de cifrado escrita";
        private const string ParEscrito = "par «usuario / contraseña» escrito";
        private const string EnInsert = "contraseña sin cifrar en un INSERT";
        private const string EnTabla = "contraseña en una tabla de documento";
        private const string HashEnScript = "hash de contraseña en un script o documento";

        /// <summary>Datos de ejemplo que ya estaban y se aceptan, uno por archivo y regla.</summary>
        private static readonly Dictionary<(string Ruta, string Regla), string> Excepciones = new();

        private sealed record Hallazgo(string Regla, int Linea);

        private sealed record Regla(string Nombre, Func<string, bool> AplicaA, Regex Patron, Regex? Contexto = null);

        private static Regex Patron(string expresion) => new(expresion, RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static bool Termina(string ruta, params string[] extensiones)
            => extensiones.Any(e => ruta.EndsWith(e, StringComparison.OrdinalIgnoreCase));

        private static bool EsDeAjustes(string ruta)
        {
            var nombre = ruta[(ruta.LastIndexOf('/') + 1)..];
            return Termina(nombre, ".json") && (nombre.StartsWith("appsettings", StringComparison.OrdinalIgnoreCase)
                                                || nombre.Equals("launchSettings.json", StringComparison.OrdinalIgnoreCase));
        }

        private static readonly Regla[] ReglasPorLinea =
        {
            new(CadenaDeConexion, _ => true,
                Patron(@"(?i)\b(?:password|pwd)\s*=\s*(?<valor>'[^'\r\n]*'|""[^""\r\n]*""|[^;""'\s]+)"),
                Patron(@"(?i)\b(?:server|data source|user id|uid|initial catalog|workstation id)\s*=")),

            new(VariableDeConsola, r => Termina(r, ".md", ".txt", ".sh", ".ps1", ".bat", ".cmd", ".yml", ".yaml"),
                Patron(@"(?:^|[\s;&|`])(?:export\s+|set\s+|\$env:)?(?:[A-Z0-9_]*(?:PWD|PASSWORD|PASSWD|SECRET|CLAVE|TOKEN|API_?KEY)[A-Z0-9_]*|[A-Za-z]+__(?:Password|Key|IV|Token|Secret|ApiKey))\s*=\s*(?<valor>'[^'\r\n]*'|""[^""\r\n]*""|[^;""'\s`]+)")),

            new(EnSqlcmd, _ => true,
                Patron(@"(?i:\bsqlcmd\b)[^\r\n]*\s-P\s*(?<valor>'[^'\r\n]*'|""[^""\r\n]*""|[^\s`]+)")),

            new(AjustesDeAplicacion, EsDeAjustes,
                Patron(@"(?i)""(?:[^""]*(?:password|secret|apikey|token)[^""]*|Key|IV|[^""]*__(?:Key|IV))""\s*:\s*""(?<valor>[^""]+)""")),

            new(AjustesDeAplicacion, r => Termina(r, ".config", ".xml"),
                Patron(@"(?i)name\s*=\s*""[^""]*(?:password|secret|token|__Key|__IV)[^""]*""\s+value\s*=\s*""(?<valor>[^""]+)""")),

            new(ValorPorOmision, r => Termina(r, ".cs"),
                Patron(@"\[\s*""[^""\]]*(?:Key|IV|Password|Secret|Token)[^""\]]*""\s*\]\s*\?\?\s*""(?<valor>[^""]+)""")),

            new(ClaveDeCifrado, r => Termina(r, ".sql", ".md", ".txt"),
                Patron(@"\b(?:Key|IV)\s*:\s+(?<valor>(?=[^\s'""`]*[-_+/=!@#$%])[^\s'""`;,]{8,})")),

            new(ParEscrito, r => Termina(r, ".sql", ".md", ".txt"),
                Patron(@"(?<![\w/])(?:[a-z]+\.[a-z]+|admin|usuario)\s+/\s+(?<valor>(?=[^\s'""`]*[A-Za-z])(?=[^\s'""`]*\d)(?=[^\s'""`]*[#!@$%&*+=?])[^\s'""`<>()|]{8,})")),

            new(HashEnScript, r => r.StartsWith("2 - Script SQL/", StringComparison.Ordinal) || r.StartsWith("1 - Documetacion/", StringComparison.Ordinal),
                Patron(@"(?<valor>\$2[aby]\$\d{2}\$[./A-Za-z0-9]{53})")),
        };

        // ── Qué valores son un marcador y no un secreto ───────────────────────

        private static readonly Regex Marcador =
            Patron(@"(?i)^(?:tu|su|your|mi)[-_ ]|aqu[ií]|ejemplo|example|placeholder|cambiar|reemplaz|configurar|redacted|oculto");

        private static bool EsMarcador(string valor)
        {
            var v = valor.Trim().Trim('\'', '"', '`').Trim();

            // Así quedaban las contraseñas por cifrar: lo que importa es lo que va después del prefijo.
            const string porCifrar = "PENDIENTE_ENCRIPTAR:";
            if (v.StartsWith(porCifrar, StringComparison.OrdinalIgnoreCase)) v = v[porCifrar.Length..];

            if (v.Length < 4) return true;
            if (v.StartsWith("$2", StringComparison.Ordinal) && v.Length >= 59) return false;  // un hash de BCrypt completo (60)
            if ("<{$%[(*@".Contains(v[0])) return true;                                        // <clave>, {0}, $VARIABLE, %VARIABLE%, ***, @parametro
            if (v.All(c => c is '*' or '.' or 'x' or 'X' or '_' or '-')) return true;
            return Marcador.IsMatch(v);
        }

        // ── Reglas que necesitan ver más de una línea ─────────────────────────

        private static readonly Regex InsertConColumnas =
            Patron(@"(?is)\bINSERT\s+(?:INTO\s+)?[\w\.\[\]]+\s*\((?<columnas>[^()]*)\)\s*VALUES\s*");

        private static IEnumerable<Hallazgo> ContrasenasEnInsert(string texto)
        {
            foreach (Match insert in InsertConColumnas.Matches(texto))
            {
                var columnas = insert.Groups["columnas"].Value.Split(',').Select(c => c.Trim().Trim('[', ']')).ToList();
                var posiciones = Enumerable.Range(0, columnas.Count)
                    .Where(i => Regex.IsMatch(columnas[i], @"(?i)^(?:smtp)?password(?:hash)?$")).ToList();
                if (posiciones.Count == 0) continue;

                foreach (var (valores, inicio) in Filas(texto, insert.Index + insert.Length))
                {
                    var escrita = posiciones.Where(p => p < valores.Count)
                        .Select(p => Regex.Match(valores[p], @"^N?'(?<valor>(?:[^']|'')*)'$"))
                        .Any(m => m.Success && !EsMarcador(m.Groups["valor"].Value));
                    if (escrita) yield return new Hallazgo(EnInsert, texto.Take(inicio).Count(c => c == '\n') + 1);
                }
            }
        }

        /// <summary>Las filas <c>(…), (…)</c> de un <c>VALUES</c>, partidas por las comas de primer nivel.</summary>
        private static IEnumerable<(List<string> Valores, int Inicio)> Filas(string texto, int desde)
        {
            var i = desde;
            while (i < texto.Length && texto[i] == '(')
            {
                var inicio = i;
                var valores = new List<string>();
                var actual = new System.Text.StringBuilder();
                var nivel = 0;
                var enCadena = false;

                for (; i < texto.Length; i++)
                {
                    var c = texto[i];
                    if (c == '\'') enCadena = !enCadena;
                    if (!enCadena)
                    {
                        if (c == '(' && nivel++ == 0) continue;
                        if (c == ')' && --nivel == 0) break;
                        if (c == ',' && nivel == 1) { valores.Add(actual.ToString().Trim()); actual.Clear(); continue; }
                    }
                    actual.Append(c);
                }

                valores.Add(actual.ToString().Trim());
                yield return (valores, inicio);

                i++;
                while (i < texto.Length && (char.IsWhiteSpace(texto[i]) || texto[i] == ',')) i++;
            }
        }

        private static IEnumerable<Hallazgo> ContrasenasEnTablas(string[] lineas)
        {
            static string[] Celdas(string linea) => linea.Trim().Trim('|').Split('|').Select(c => c.Trim()).ToArray();

            for (var i = 0; i + 1 < lineas.Length; i++)
            {
                if (!lineas[i].TrimStart().StartsWith('|') || !Regex.IsMatch(lineas[i + 1], @"^\s*\|[\s:|-]+\|\s*$")) continue;

                var encabezado = Celdas(lineas[i]);
                var columnas = Enumerable.Range(0, encabezado.Length)
                    .Where(c => Regex.IsMatch(encabezado[c], @"(?i)contrase[ñn]a|password")).ToList();

                var fila = i + 2;
                for (; fila < lineas.Length && lineas[fila].TrimStart().StartsWith('|'); fila++)
                {
                    var celdas = Celdas(lineas[fila]);
                    var escrita = columnas.Where(c => c < celdas.Length)
                        .Select(c => celdas[c].Trim('*', '`', ' '))
                        // Una contraseña no lleva espacios: una celda con una frase es una explicación.
                        .Any(v => v.Length >= 6 && !v.Any(char.IsWhiteSpace) && !EsMarcador(v));
                    if (escrita) yield return new Hallazgo(EnTabla, fila + 1);
                }

                i = fila - 1;
            }
        }

        private static List<Hallazgo> Revisar(string ruta, string texto)
        {
            var lineas = texto.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
            var hallazgos = new List<Hallazgo>();

            for (var i = 0; i < lineas.Length; i++)
                foreach (var regla in ReglasPorLinea)
                    if (regla.AplicaA(ruta)
                        && (regla.Contexto == null || regla.Contexto.IsMatch(lineas[i]))
                        && regla.Patron.Matches(lineas[i]).Any(m => !EsMarcador(m.Groups["valor"].Value)))
                        hallazgos.Add(new Hallazgo(regla.Nombre, i + 1));

            if (Termina(ruta, ".sql", ".md")) hallazgos.AddRange(ContrasenasEnInsert(texto));
            if (Termina(ruta, ".md")) hallazgos.AddRange(ContrasenasEnTablas(lineas));

            return hallazgos;
        }

        // ── El repositorio ────────────────────────────────────────────────────

        private static readonly string[] Extensiones =
            { ".cs", ".cshtml", ".json", ".sql", ".md", ".txt", ".ps1", ".psm1", ".bat", ".cmd", ".sh", ".yml", ".yaml", ".config", ".xml", ".csproj", ".props" };

        private static readonly string[] CarpetasQueNoSeRevisan =
            { ".git", ".vs", ".claude", ".auth", "bin", "obj", "publish", "node_modules", "TestResults" };

        /// <summary>Archivos locales donde sí van secretos: git los ignora (ver <c>.gitignore</c>).</summary>
        private static readonly Regex ArchivoLocalDeSecretos =
            Patron(@"(?i)^(?:appsettings\.(?:Local|Production)\.json|secrets\.json|\.env.*|.*\.env|.*\.pubxml|.*\.publishsettings)$");

        private static IEnumerable<string> ArchivosDelRepositorio(string carpeta)
        {
            foreach (var archivo in Directory.EnumerateFiles(carpeta))
                if (Termina(archivo, Extensiones) && !ArchivoLocalDeSecretos.IsMatch(Path.GetFileName(archivo)))
                    yield return archivo;

            foreach (var hija in Directory.EnumerateDirectories(carpeta))
            {
                var nombre = Path.GetFileName(hija);
                if (CarpetasQueNoSeRevisan.Contains(nombre, StringComparer.OrdinalIgnoreCase)) continue;
                if (nombre == "lib" && Path.GetFileName(carpeta) == "wwwroot") continue;   // bibliotecas de terceros
                foreach (var archivo in ArchivosDelRepositorio(hija)) yield return archivo;
            }
        }

        private static string RaizDelRepositorio()
        {
            var carpeta = new DirectoryInfo(AppContext.BaseDirectory);
            while (carpeta != null && !File.Exists(Path.Combine(carpeta.FullName, "eGestion360Web.csproj")))
                carpeta = carpeta.Parent;

            Assert.True(carpeta != null, "No se encontró eGestion360Web.csproj subiendo desde " + AppContext.BaseDirectory);
            return carpeta!.FullName;
        }

        private static List<(string Ruta, Hallazgo Hallazgo)> RevisarElRepositorio()
        {
            var raiz = RaizDelRepositorio();
            var revisados = ArchivosDelRepositorio(raiz)
                .Select(a => (Archivo: a, Ruta: Path.GetRelativePath(raiz, a).Replace('\\', '/'))).ToList();

            // Si el recorrido dejara de encontrar los archivos, la prueba pasaría sin revisar nada.
            foreach (var conocido in new[] { "appsettings.json", "Program.cs", "2 - Script SQL/Transgar/README.md", "sql_scripts/guia_encriptar_passwords.sql" })
                Assert.Contains(revisados, r => r.Ruta == conocido);

            return revisados.SelectMany(r => Revisar(r.Ruta, File.ReadAllText(r.Archivo)).Select(h => (r.Ruta, h))).ToList();
        }

        [Fact]
        public void Ningun_archivo_del_repositorio_lleva_un_secreto_escrito()
        {
            var nuevos = RevisarElRepositorio()
                .Where(h => !Excepciones.ContainsKey((h.Ruta, h.Hallazgo.Regla)))
                .Select(h => $"{h.Ruta}:{h.Hallazgo.Linea} — {h.Hallazgo.Regla}")
                .ToList();

            Assert.True(nuevos.Count == 0,
                "Hay secretos escritos en archivos del repositorio. Sácalos (variables de entorno o user-secrets; ver "
                + "1 - Documetacion/CONFIGURACION_SECRETOS.md):" + Environment.NewLine + string.Join(Environment.NewLine, nuevos));
        }

        [Fact]
        public void Cada_excepcion_sigue_haciendo_falta()
        {
            var encontrados = RevisarElRepositorio().Select(h => (h.Ruta, h.Hallazgo.Regla)).ToHashSet();
            var sobrantes = Excepciones.Keys.Where(e => !encontrados.Contains(e)).Select(e => $"{e.Ruta} — {e.Regla}").ToList();

            Assert.True(sobrantes.Count == 0, "Estas excepciones ya no aplican; quítalas: " + string.Join("; ", sobrantes));
        }

        // ── Las propias reglas ────────────────────────────────────────────────
        // Los ejemplos son inventados y se arman por partes para que este archivo no dispare las reglas que prueba.

        private static readonly string Falsa = "Zq9" + "#mintaka2031";
        private static readonly string HashFalso = "$2a$11$" + new string('a', 53);

        public static IEnumerable<object[]> FormasConSecreto()
        {
            yield return new object[] { "notas/a.md", "SRV=\"x\"; sqlcmd; Server=db.interno;User Id=app;Pass" + "word=" + Falsa + ";", CadenaDeConexion };
            yield return new object[] { "notas/a.md", "USR=\"app\"; PW" + "D='" + Falsa + "'; DB=\"x\"", VariableDeConsola };
            yield return new object[] { "notas/a.ps1", "$env:Encryption__" + "Key = '" + Falsa + "'", VariableDeConsola };
            yield return new object[] { "notas/a.md", "sqlcmd -S servidor -U app -" + "P " + Falsa + " -d base", EnSqlcmd };
            yield return new object[] { "appsettings.json", "\"Pass" + "word\": \"" + Falsa + "\",", AjustesDeAplicacion };
            yield return new object[] { "appsettings.Development.json", "\"I" + "V\": \"" + Falsa + "\"", AjustesDeAplicacion };
            yield return new object[] { "web.config", "<environmentVariable name=\"EmailSettings__Pass" + "word\" value=\"" + Falsa + "\" />", AjustesDeAplicacion };
            yield return new object[] { "Services/A.cs", "var k = _configuration[\"Encryption:Key\"] ?" + "? \"" + Falsa + "\";", ValorPorOmision };
            yield return new object[] { "sql_scripts/a.sql", "PRINT '   Ke" + "y: " + Falsa + "';", ClaveDeCifrado };
            yield return new object[] { "sql_scripts/a.sql", "--   alguien.admin " + "/ " + Falsa + "  -> administrador", ParEscrito };
            yield return new object[] { "sql_scripts/a.sql",
                "INSERT INTO dbo.Users (Username, Pass" + "word, IsActive)\r\nVALUES ('a', '" + Falsa + "', 1);", EnInsert };
            yield return new object[] { "sql_scripts/a.sql",
                "INSERT INTO EmailConfigurations (Id, Pass" + "wordHash) VALUES (1, N'PENDIENTE_ENCRIPTAR:" + Falsa + "');", EnInsert };
            yield return new object[] { "sql_scripts/a.sql",
                "INSERT INTO dbo.Users (Username, CreatedAt, Pass" + "word) VALUES ('a', SYSUTCDATETIME(), '@Ahora'), ('b', GETDATE(), '" + Falsa + "');", EnInsert };
            yield return new object[] { "notas/a.md", "| Usuario | Contra" + "seña inicial |\r\n|---|---|\r\n| `a` | `" + Falsa + "` |", EnTabla };
            yield return new object[] { "2 - Script SQL/099_a.sql", "DECLARE @h NVARCHAR(500) = N'" + HashFalso + "';", HashEnScript };
        }

        [Theory]
        [MemberData(nameof(FormasConSecreto))]
        public void Detecta_cada_forma_de_escribir_un_secreto(string ruta, string texto, string regla)
            => Assert.Contains(Revisar(ruta, texto), h => h.Regla == regla);

        [Theory]
        [InlineData("notas/a.md", "Server=<servidor>;User Id=<usuario>;Password=<clave>;")]
        [InlineData("notas/a.md", "Server=localhost,1433;Database=x;Trusted_Connection=True")]
        [InlineData("notas/a.md", "read -rs -p \"Clave: \" SQLCMDPASSWORD; export SQLCMDPASSWORD")]
        [InlineData("notas/a.md", "export SQLCMDPASSWORD=\"$CLAVE\"")]
        [InlineData("notas/a.md", "Encryption__Key=...")]
        [InlineData("notas/a.ps1", "$env:ConnectionStrings__Token = \"<token>\"")]
        [InlineData("notas/a.md", "sqlcmd -S $SRV -U $USR -P $CLAVE -d base -I")]
        [InlineData("sql_scripts/a.sql", "INSERT INTO Users (Username, PasswordHash) VALUES ('a', '$2a$11$hash-de-muestra');")]
        [InlineData("appsettings.json", "\"Password\": \"\",")]
        [InlineData("Services/A.cs", "var k = _configuration[\"Encryption:Key\"] ?? \"\";")]
        [InlineData("sql_scripts/a.sql", "INSERT INTO dbo.Users (Username, Password) VALUES ('a', @HashClaveInicial);")]
        [InlineData("sql_scripts/a.sql", "INSERT INTO EmailConfigurations (Id, PasswordHash) VALUES (1, 'CONFIGURAR_CONTRASEÑA_ENCRIPTADA');")]
        [InlineData("notas/a.md", "| Usuario | Contraseña |\r\n|---|---|\r\n| `a` | la define quien aplica el script |")]
        [InlineData("notas/a.md", "| Clave | Para qué sirve |\r\n|---|---|\r\n| `EmailSettings:Password` | Cuenta de correo |")]
        public void No_confunde_los_marcadores_con_secretos(string ruta, string texto)
            => Assert.Empty(Revisar(ruta, texto));
    }
}
