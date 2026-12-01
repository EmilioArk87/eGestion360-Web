using System.Globalization;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using eGestion360Web.Data;
using eGestion360Web.Models;

namespace eGestion360Web.Services
{
    public interface IPasswordResetService
    {
        Task<string> GenerateResetCodeAsync(string email, string ipAddress);
        Task<bool> ValidateResetCodeAsync(string email, string code);
        Task<User?> GetUserByResetCodeAsync(string email, string code);
        Task<bool> MarkCodeAsUsedAsync(string email, string code);
        Task CleanupExpiredCodesAsync();
        string GenerateNumericCode();
    }

    public class PasswordResetService : IPasswordResetService
    {
        private readonly ApplicationDbContext _context;
        private readonly ILogger<PasswordResetService> _logger;
        private readonly TimeProvider _tiempo;
        private readonly FrenoDeRestablecimiento _freno;

        public PasswordResetService(ApplicationDbContext context, ILogger<PasswordResetService> logger, IMemoryCache memoria,
            TimeProvider? tiempo = null)
        {
            _context = context;
            _logger = logger;
            _tiempo = tiempo ?? TimeProvider.System;
            _freno = new FrenoDeRestablecimiento(memoria, _tiempo);
        }

        private DateTime Ahora => _tiempo.GetUtcNow().UtcDateTime;

        public async Task<string> GenerateResetCodeAsync(string email, string ipAddress)
        {
            try
            {
                // Buscar usuario por email
                var user = await _context.Users
                    .FirstOrDefaultAsync(u => u.Email == email && u.IsActive);

                if (user == null)
                {
                    // No revelar si el email existe o no por seguridad
                    return string.Empty;
                }

                if (!_freno.TomarEmision(user.Id))
                {
                    // La misma respuesta que un correo desconocido: quien pide no distingue. El código que ya tenga sigue valiendo.
                    _logger.LogWarning("No se emitió otro código para el usuario {UserId} desde IP {IpAddress}: límite de solicitudes o de intentos.",
                        user.Id, ipAddress);
                    return string.Empty;
                }

                // Invalidar códigos anteriores no usados del mismo usuario
                var previousCodes = await _context.PasswordResetCodes
                    .Where(c => c.UserId == user.Id && !c.IsUsed)
                    .ToListAsync();

                foreach (var oldCode in previousCodes)
                {
                    oldCode.IsUsed = true;
                    oldCode.UsedAt = Ahora;
                }

                // Generar nuevo código
                var newCode = GenerateNumericCode();
                var resetCode = new PasswordResetCode
                {
                    UserId = user.Id,
                    Code = newCode,
                    Email = email.ToLower(),
                    CreatedAt = Ahora,
                    ExpiresAt = Ahora.AddMinutes(15),
                    IsUsed = false,
                    IpAddress = ipAddress
                };

                _context.PasswordResetCodes.Add(resetCode);
                await _context.SaveChangesAsync();

                _logger.LogInformation("Código de reset generado para usuario {UserId} desde IP {IpAddress}", 
                    user.Id, ipAddress);

                return newCode;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generando código de reset para {Email}", email);
                return string.Empty;
            }
        }

        public async Task<bool> ValidateResetCodeAsync(string email, string code)
        {
            try
            {
                var ahora = Ahora;
                var correo = email.ToLower();
                var vigentes = await _context.PasswordResetCodes.AsNoTracking()
                    .Where(rc => rc.Email.ToLower() == correo && !rc.IsUsed && rc.ExpiresAt > ahora)
                    .OrderByDescending(rc => rc.CreatedAt)
                    .Select(rc => new { rc.UserId, rc.Code })
                    .ToListAsync();
                if (vigentes.Count == 0) return false;   // no hay ningún código que adivinar

                // El intento se reserva antes de comparar: muchas peticiones a la vez no dan más intentos.
                var idUsuario = vigentes[0].UserId;
                if (!_freno.TomarIntento(idUsuario)) return false;

                if (vigentes.Any(v => v.UserId == idUsuario && v.Code == code))
                {
                    _freno.RegistrarAcierto(idUsuario);
                    return true;
                }

                if (_freno.RegistrarFallo(idUsuario))
                {
                    await AnularCodigosAsync(idUsuario);
                    _logger.LogWarning("Códigos de reset anulados para el usuario {UserId}: {Intentos} intentos fallidos.",
                        idUsuario, FrenoDeRestablecimiento.IntentosPermitidos);
                }

                return false;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error validando código de reset");
                return false;
            }
        }

        private async Task AnularCodigosAsync(int idUsuario)
        {
            var pendientes = await _context.PasswordResetCodes
                .Where(c => c.UserId == idUsuario && !c.IsUsed)
                .ToListAsync();

            foreach (var codigo in pendientes)
            {
                codigo.IsUsed = true;
                codigo.UsedAt = Ahora;
            }

            await _context.SaveChangesAsync();
        }

        public async Task<User?> GetUserByResetCodeAsync(string email, string code)
        {
            try
            {
                var ahora = Ahora;
                var resetCode = await _context.PasswordResetCodes
                    .Include(rc => rc.User)
                    .FirstOrDefaultAsync(rc =>
                        rc.Email.ToLower() == email.ToLower() &&
                        rc.Code == code &&
                        !rc.IsUsed &&
                        rc.ExpiresAt > ahora);

                return resetCode?.User;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error obteniendo usuario por código de reset");
                return null;
            }
        }

        public async Task<bool> MarkCodeAsUsedAsync(string email, string code)
        {
            try
            {
                var resetCode = await _context.PasswordResetCodes
                    .FirstOrDefaultAsync(rc => 
                        rc.Email.ToLower() == email.ToLower() &&
                        rc.Code == code &&
                        !rc.IsUsed);

                if (resetCode != null)
                {
                    resetCode.IsUsed = true;
                    resetCode.UsedAt = Ahora;
                    await _context.SaveChangesAsync();

                    _logger.LogInformation("Código de reset marcado como usado para {Email}", email);
                    return true;
                }

                return false;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error marcando código como usado");
                return false;
            }
        }

        public async Task CleanupExpiredCodesAsync()
        {
            try
            {
                var ahora = Ahora;
                var semanaAtras = ahora.AddDays(-7);
                var expiredCodes = await _context.PasswordResetCodes
                    .Where(rc => rc.ExpiresAt <= ahora || rc.CreatedAt <= semanaAtras)
                    .ToListAsync();

                if (expiredCodes.Any())
                {
                    _context.PasswordResetCodes.RemoveRange(expiredCodes);
                    await _context.SaveChangesAsync();

                    _logger.LogInformation("Eliminados {Count} códigos expirados", expiredCodes.Count);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error limpiando códigos expirados");
            }
        }

        public string GenerateNumericCode()
        {
            // Código de 6 dígitos con el generador criptográfico: no se puede predecir a partir de otros.
            return RandomNumberGenerator.GetInt32(100000, 1000000).ToString(CultureInfo.InvariantCulture);
        }
    }
}