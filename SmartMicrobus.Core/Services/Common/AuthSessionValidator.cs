using SmartMicrobus.Core.Enums;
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
                !AuthTokenHelper.TryGetOptionalSingleGuidClaim(principal, CustomClaims.ManagerStationId, out var managerStation) ||
                !AuthTokenHelper.TryGetOptionalSingleGuidClaim(principal, CustomClaims.StationId, out var staffStation))
                return false;

            var current = await unitOfWork.UserRepository.GetAuthSessionSnapshotAsync(userId);
            return current != null &&
                current.AuthVersion == version &&
                current.IsAccountEligible(clock.GetUtcNow()) &&
                roles.SetEquals(current.Roles) &&
                managerStation == (current.HasRole(nameof(UserRole.Manager)) ? current.ManagerStationId : null) &&
                staffStation == (current.HasRole(nameof(UserRole.Staff)) ? current.StaffStationId : null);
        }
    }
}
