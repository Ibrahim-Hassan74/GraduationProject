using SmartMicrobus.Core.Helper;
using SmartMicrobus.Core.RepositoryContracts;
using SmartMicrobus.Core.ServiceContracts.Common;
using System.Security.Claims;

namespace SmartMicrobus.Core.Services.Common
{
    public sealed class AuthSessionValidator(IUnitOfWork unitOfWork, TimeProvider clock) : IAuthSessionValidator
    {
        public async Task<bool> IsValidAsync(ClaimsPrincipal principal)
        {
            if (principal?.Identity?.IsAuthenticated != true ||
                !AuthTokenHelper.TryGetValidatedUserId(principal, out var userId) ||
                !AuthTokenHelper.TryGetValidatedAuthVersion(principal, out var version) ||
                !AuthTokenHelper.TryGetRoleSet(principal, out var roles) ||
                !principal.TryReadStationClaim(out var stationId))
                return false;

            var current = await unitOfWork.UserRepository.GetAuthSessionSnapshotAsync(userId);
            return current != null &&
                current.AuthVersion == version &&
                current.IsAccountEligible(clock.GetUtcNow()) &&
                roles.SetEquals(current.Roles) &&
                stationId == current.StationId;
        }
    }
}
