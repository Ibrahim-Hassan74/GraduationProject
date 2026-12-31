using System.Security.Claims;


namespace SmartMicrobus.Core.Helper
{
    public static class ClaimsPrincipalExtensions
    {
        public static bool CanTrackRoute(this ClaimsPrincipal principal, Guid origin, Guid destination)
        {
            if (principal.IsInRole(nameof(Enums.UserRole.Manager)))
                return principal.TryGetStationId(out var station) && (station == origin || station == destination);

            return principal.IsInRole(nameof(Enums.UserRole.Passenger)) || principal.IsInRole(nameof(Enums.UserRole.Admin));
        }

        public static bool TryGetStationId(this ClaimsPrincipal principal, out Guid stationId)
        {
            var valid = principal.TryReadStationClaim(out var station);
            stationId = station.GetValueOrDefault();
            return valid && station.HasValue;
        }

        // Non-station accounts may omit both claims. Each spelling may occur once and both must agree.
        internal static bool TryReadStationClaim(this ClaimsPrincipal principal, out Guid? stationId)
        {
            stationId = null;
            if (!AuthTokenHelper.TryGetOptionalSingleGuidClaim(principal, CustomClaims.StationId, out var canonical) ||
                !AuthTokenHelper.TryGetOptionalSingleGuidClaim(principal, CustomClaims.ManagerStationId, out var legacy) ||
                (canonical.HasValue && legacy.HasValue && canonical != legacy))
                return false;

            stationId = canonical ?? legacy;
            return true;
        }
    }
    public static class CustomClaims
    {
        public const string StationId = "station_id";
        public const string ManagerStationId = "StationId";
        public const string AuthVersion = "auth_version";
        public const string RememberMe = "remember_me";
    }
}
