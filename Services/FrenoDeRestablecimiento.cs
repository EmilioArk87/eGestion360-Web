using Microsoft.Extensions.Caching.Memory;

namespace eGestion360Web.Services
{
    /// <summary>
    /// Frena a quien intenta adivinar un código para restablecer la clave: tras <see cref="IntentosPermitidos"/> fallos dentro de la
    /// <see cref="Ventana"/>, ese usuario queda frenado y sus códigos se anulan; y no se le emiten más de
    /// <see cref="CodigosPorVentana"/> códigos por ventana. Se cuenta por usuario y no por el correo escrito: así las formas de
    /// escribirlo que la base considera iguales comparten el contador. Vive en memoria (el sitio es una sola instancia): al
    /// reiniciar se olvida la cuenta, pero un código anulado sigue anulado en la base.
    /// </summary>
    public sealed class FrenoDeRestablecimiento
    {
        public const int IntentosPermitidos = 5;
        public const int CodigosPorVentana = 3;

        /// <summary>Lo que dura la cuenta de intentos y de códigos, y también el freno.</summary>
        public static readonly TimeSpan Ventana = TimeSpan.FromMinutes(15);

        // Un solo candado: son pocas peticiones, y así mirar y contar es una sola operación aunque lleguen muchas a la vez.
        private static readonly object Candado = new();

        private readonly IMemoryCache _memoria;
        private readonly TimeProvider _tiempo;

        public FrenoDeRestablecimiento(IMemoryCache memoria, TimeProvider tiempo)
        {
            _memoria = memoria;
            _tiempo = tiempo;
        }

        private sealed class Estado
        {
            public List<DateTimeOffset> Intentos { get; } = new();
            public List<DateTimeOffset> Emisiones { get; } = new();
            public DateTimeOffset FrenadoHasta { get; set; }
        }

        /// <summary>
        /// Reserva un intento ANTES de comparar el código. Falso: no se compara nada (el usuario está frenado o ya gastó sus
        /// intentos, aunque los anteriores todavía se estén comprobando).
        /// </summary>
        public bool TomarIntento(int idUsuario)
        {
            lock (Candado)
            {
                var ahora = _tiempo.GetUtcNow();
                var estado = De(idUsuario, ahora);
                if (estado.FrenadoHasta > ahora || estado.Intentos.Count >= IntentosPermitidos) return false;

                estado.Intentos.Add(ahora);
                return true;
            }
        }

        /// <summary>El intento reservado falló. Verdadero si con este se agotaron: el usuario queda frenado durante una ventana.</summary>
        public bool RegistrarFallo(int idUsuario)
        {
            lock (Candado)
            {
                var ahora = _tiempo.GetUtcNow();
                var estado = De(idUsuario, ahora);
                if (estado.Intentos.Count < IntentosPermitidos) return false;

                estado.FrenadoHasta = ahora + Ventana;
                estado.Intentos.Clear();
                return true;
            }
        }

        /// <summary>El código era el correcto: la cuenta de intentos vuelve a cero.</summary>
        public void RegistrarAcierto(int idUsuario)
        {
            lock (Candado)
            {
                De(idUsuario, _tiempo.GetUtcNow()).Intentos.Clear();
            }
        }

        /// <summary>Reserva la emisión de un código. Falso: el usuario está frenado o ya pidió los de esta ventana.</summary>
        public bool TomarEmision(int idUsuario)
        {
            lock (Candado)
            {
                var ahora = _tiempo.GetUtcNow();
                var estado = De(idUsuario, ahora);
                if (estado.FrenadoHasta > ahora || estado.Emisiones.Count >= CodigosPorVentana) return false;

                estado.Emisiones.Add(ahora);
                return true;
            }
        }

        // Se llama siempre con el candado tomado.
        private Estado De(int idUsuario, DateTimeOffset ahora)
        {
            var estado = _memoria.GetOrCreate($"restablecer:freno:{idUsuario}", entrada =>
            {
                // Muy por encima de la ventana y del freno: pasado este tiempo sin tocarse, ya no dice nada.
                entrada.SlidingExpiration = TimeSpan.FromHours(1);
                entrada.Priority = CacheItemPriority.NeverRemove;
                return new Estado();
            })!;

            estado.Intentos.RemoveAll(momento => ahora - momento >= Ventana);
            estado.Emisiones.RemoveAll(momento => ahora - momento >= Ventana);
            return estado;
        }
    }
}
