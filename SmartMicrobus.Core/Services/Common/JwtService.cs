using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Localization;
using Microsoft.IdentityModel.Tokens;
using SmartMicrobus.Core.Domain.IdentityEntities;
using SmartMicrobus.Core.DTO.Common;
using SmartMicrobus.Core.Enums;
using SmartMicrobus.Core.Helper;
using SmartMicrobus.Core.RepositoryContracts;
using SmartMicrobus.Core.ServiceContracts.Common;
using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;

namespace SmartMicrobus.Core.Services.Common
{
    /// <inheritdoc/>
    public class JwtService : IJwtService
    {
        private readonly IConfiguration _configuration;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly IStringLocalizer<JwtService> _localizer;
        private readonly IUnitOfWork _unitOfWork;
        private readonly TimeProvider _timeProvider;

        public JwtService(
            IConfiguration configuration,
            UserManager<ApplicationUser> userManager,
            IStringLocalizer<JwtService> localizer,
            IUnitOfWork unitOfWork,
            TimeProvider? timeProvider = null)
        {
            _configuration = configuration;
            _userManager = userManager;
            _localizer = localizer;
            _unitOfWork = unitOfWork;
            _timeProvider = timeProvider ?? TimeProvider.System;
        }

        /// <inheritdoc/>
        public async Task<ApiResponse> CreateJwtToken(ApplicationUser user, bool rememberMe)
        {
            ArgumentNullException.ThrowIfNull(user);

            if (user.AuthVersion == Guid.Empty)
            {
                throw new InvalidOperationException("User authentication version must be initialized before creating a token.");
            }

            var now = _timeProvider.GetUtcNow();
            var jwtExpirationMinutes = Convert.ToDouble(_configuration["Jwt:EXPIRATION_MINUTES"], CultureInfo.InvariantCulture);
            var expiration = now.AddMinutes(jwtExpirationMinutes);
            var refreshTokenExpiryMinutes = rememberMe
                ? Convert.ToDouble(_configuration["RefreshToken:LONG_EXPIRATION_MINUTES"], CultureInfo.InvariantCulture)
                : Convert.ToDouble(_configuration["RefreshToken:EXPIRATION_MINUTES"], CultureInfo.InvariantCulture);

            List<Claim> claims =
            [
                new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
                new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
                new Claim(JwtRegisteredClaimNames.Iat,
                    now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer64),
                new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                new Claim(CustomClaims.AuthVersion, user.AuthVersion.ToString()),
                new Claim(CustomClaims.RememberMe, rememberMe.ToString().ToLowerInvariant())
            ];

            if (!string.IsNullOrWhiteSpace(user.PhoneNumber))
            {
                claims.Add(new Claim(ClaimTypes.MobilePhone, user.PhoneNumber));
            }

            var audienceClaims = _configuration.GetSection("Jwt:Audiences").Get<string[]>();
            if (audienceClaims is not null)
            {
                foreach (var aud in audienceClaims.Where(a => !string.IsNullOrWhiteSpace(a)))
                {
                    claims.Add(new Claim(JwtRegisteredClaimNames.Aud, aud));
                }
            }

            var roles = await _userManager.GetRolesAsync(user);
            foreach (var role in roles)
            {
                claims.Add(new Claim(ClaimTypes.Role, role));
            }

            if (roles.Any(r => string.Equals(r, UserRole.Staff.ToString(), StringComparison.OrdinalIgnoreCase)))
            {
                var staff = await _unitOfWork.StaffRepository.GetStaffByUserId(user.Id);

                if (staff != null)
                {
                    claims.Add(new Claim(CustomClaims.StationId, staff.StationId.ToString()));
                }
            }

            if (roles.Any(r => string.Equals(r, UserRole.Manager.ToString(), StringComparison.OrdinalIgnoreCase)))
            {
                var manager = await _unitOfWork.ManagerRepository.GetByIdAsync(user.Id);

                if (manager != null)
                {
                    claims.Add(new Claim(CustomClaims.ManagerStationId, manager.StationId.ToString()));
                }
            }

            var key = _configuration["Jwt:Key"];
            if (string.IsNullOrWhiteSpace(key))
            {
                throw new InvalidOperationException("JWT signing key is not configured.");
            }

            var securityKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key));
            var signingCredentials = new SigningCredentials(securityKey, SecurityAlgorithms.HmacSha256);

            var tokenGenerator = new JwtSecurityToken(
                issuer: _configuration["Jwt:Issuer"],
                claims: claims,
                notBefore: now.UtcDateTime,
                expires: expiration.UtcDateTime,
                signingCredentials: signingCredentials
            );

            var tokenHandler = new JwtSecurityTokenHandler();
            string token = tokenHandler.WriteToken(tokenGenerator);

            var refreshTokenExpiry = now.AddMinutes(refreshTokenExpiryMinutes);

            return new ApiSuccessResponse()
            {
                Token = token,
                Phone = user.PhoneNumber,
                UserName = user.DisplayName,
                Expiration = expiration,
                RefreshToken = GenerateRefreshToken(),
                RefreshTokenExpirationDateTime = refreshTokenExpiry,
                StatusCode = 200,
                Success = true,
                Message = _localizer["Token_Generated_Success"]
            };
        }

        /// <summary>
        /// Create Refresh Token (base 64 string of random high-entropy bytes)
        /// </summary>
        /// <returns>Refresh Token</returns>
        private static string GenerateRefreshToken()
        {
            byte[] bytes = RandomNumberGenerator.GetBytes(64);
            return Convert.ToBase64String(bytes);
        }

        /// <inheritdoc/>
        public ClaimsPrincipal? GetPrincipalFromJwtToken(string? token)
        {
            if (string.IsNullOrWhiteSpace(token) || token.Length > AuthTokenHelper.MaxAccessTokenLength)
            {
                return null;
            }

            var tokenValidationParameters = AuthTokenHelper.CreateTokenValidationParameters(
                _configuration,
                validateLifetime: false,
                timeProvider: _timeProvider);

            var jwtSecurityTokenHandler = new JwtSecurityTokenHandler();
            if (!jwtSecurityTokenHandler.CanReadToken(token))
            {
                throw new SecurityTokenException(_localizer["Token_Invalid"]);
            }

            ClaimsPrincipal claimsPrincipal;
            SecurityToken securityToken;
            try
            {
                claimsPrincipal = jwtSecurityTokenHandler.ValidateToken(
                    token,
                    tokenValidationParameters,
                    out securityToken);
            }
            catch (SecurityTokenException)
            {
                throw;
            }
            catch (Exception ex) when (ex is ArgumentException or FormatException)
            {
                throw new SecurityTokenException(_localizer["Token_Invalid"], ex);
            }

            if (securityToken is not JwtSecurityToken jwtSecurityToken ||
                !string.Equals(jwtSecurityToken.Header.Alg, SecurityAlgorithms.HmacSha256, StringComparison.Ordinal) ||
                !string.IsNullOrEmpty(jwtSecurityToken.Header.Enc) ||
                jwtSecurityToken.Payload.Expiration is null ||
                jwtSecurityToken.ValidFrom > _timeProvider.GetUtcNow().UtcDateTime)
            {
                throw new SecurityTokenException(_localizer["Token_Invalid"]);
            }

            return claimsPrincipal;
        }
    }
}
