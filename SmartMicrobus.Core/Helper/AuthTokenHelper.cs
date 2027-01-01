using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;

namespace SmartMicrobus.Core.Helper
{
    internal static class AuthTokenHelper
    {
        public const int RefreshTokenHashLength = 64;
        public const int MaxAccessTokenLength = 16_384;
        public const int MaxRefreshTokenLength = 512;

        public static string HashRefreshToken(string refreshToken)
        {
            ArgumentNullException.ThrowIfNull(refreshToken);

            var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(refreshToken));
            return Convert.ToHexStringLower(hashBytes);
        }

        public static bool FixedTimeHexEquals(string? storedHex, string? computedLowerHex) =>
            storedHex is { Length: RefreshTokenHashLength } &&
            computedLowerHex is { Length: RefreshTokenHashLength } &&
            CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(storedHex), Encoding.UTF8.GetBytes(computedLowerHex));

        public static bool TryGetValidatedUserId(ClaimsPrincipal? principal, out Guid userId)
        {
            // The JWT handler can map both sub and NameIdentifier to the same claim type.
            userId = Guid.Empty;
            if (principal == null) return false;
            foreach (var claim in principal.Claims.Where(c => IsUserIdClaimType(c.Type)))
            {
                if (!Guid.TryParse(claim.Value, out var id) || id == Guid.Empty ||
                    (userId != Guid.Empty && userId != id))
                    return false;
                userId = id;
            }

            return userId != Guid.Empty;
        }

        public static bool TryGetValidatedAuthVersion(ClaimsPrincipal principal, out Guid authVersion)
        {
            var valid = TryGetOptionalSingleGuidClaim(principal, CustomClaims.AuthVersion, out var version);
            authVersion = version.GetValueOrDefault();
            return valid && version.HasValue;
        }

        public static bool TryGetRoleSet(ClaimsPrincipal principal, out HashSet<string> roles)
        {
            roles = new HashSet<string>(StringComparer.Ordinal);

            foreach (var claim in principal.Claims)
            {
                if (!string.Equals(claim.Type, ClaimTypes.Role, StringComparison.Ordinal) &&
                    !string.Equals(claim.Type, "role", StringComparison.Ordinal))
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(claim.Value))
                    return false;

                roles.Add(claim.Value);
            }

            return true;
        }

        public static bool TryGetOptionalSingleGuidClaim(
            ClaimsPrincipal principal,
            string claimType,
            out Guid? value)
        {
            value = null;
            var found = false;

            foreach (var claim in principal.Claims)
            {
                if (!string.Equals(claim.Type, claimType, StringComparison.Ordinal))
                    continue;

                if (found)
                    return false;

                if (!Guid.TryParse(claim.Value, out var parsed) || parsed == Guid.Empty)
                    return false;

                value = parsed;
                found = true;
            }

            return true;
        }

        public static TokenValidationParameters CreateTokenValidationParameters(
            IConfiguration configuration,
            bool validateLifetime,
            TimeProvider? timeProvider = null)
        {
            var issuer = configuration["Jwt:Issuer"];
            if (string.IsNullOrWhiteSpace(issuer))
                throw new InvalidOperationException("JWT issuer is not configured.");

            var audiences = configuration.GetSection("Jwt:Audiences")
                .Get<List<string>>()?
                .Where(a => !string.IsNullOrWhiteSpace(a))
                .Distinct(StringComparer.Ordinal)
                .ToList();

            if (audiences is null || audiences.Count == 0)
                throw new InvalidOperationException("JWT audiences are not configured.");

            var key = configuration["Jwt:Key"];
            if (string.IsNullOrWhiteSpace(key))
                throw new InvalidOperationException("JWT signing key is not configured.");

            var clock = timeProvider ?? TimeProvider.System;

            var parameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = validateLifetime,
                RequireExpirationTime = true,
                RequireSignedTokens = true,
                ValidateIssuerSigningKey = true,
                ValidIssuer = issuer,
                ValidAudiences = audiences,
                ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                ClockSkew = TimeSpan.Zero,
                RoleClaimType = ClaimTypes.Role,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key))
            };

            if (validateLifetime)
            {
                parameters.LifetimeValidator = (notBefore, expires, _, _) =>
                {
                    if (!expires.HasValue)
                        return false;

                    var utcNow = clock.GetUtcNow().UtcDateTime;
                    var expiresUtc = EnsureUtc(expires.Value);
                    if (expiresUtc <= utcNow)
                        return false;

                    if (notBefore.HasValue)
                    {
                        var notBeforeUtc = EnsureUtc(notBefore.Value);
                        if (notBeforeUtc > utcNow || notBeforeUtc > expiresUtc)
                            return false;
                    }

                    return true;
                };
            }

            return parameters;
        }

        private static bool IsUserIdClaimType(string claimType)
        {
            return string.Equals(claimType, ClaimTypes.NameIdentifier, StringComparison.Ordinal) ||
                   string.Equals(claimType, JwtRegisteredClaimNames.Sub, StringComparison.Ordinal) ||
                   string.Equals(claimType, JwtRegisteredClaimNames.NameId, StringComparison.Ordinal);
        }

        private static DateTime EnsureUtc(DateTime value)
        {
            return value.Kind == DateTimeKind.Utc
                ? value
                : DateTime.SpecifyKind(value.ToUniversalTime(), DateTimeKind.Utc);
        }
    }
}
