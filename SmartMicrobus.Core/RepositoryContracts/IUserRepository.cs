using SmartMicrobus.Core.Domain.Entities;
using SmartMicrobus.Core.Domain.IdentityEntities;
using SmartMicrobus.Core.DTO.Account;
using SmartMicrobus.Core.DTO.Admin;

namespace SmartMicrobus.Core.RepositoryContracts
{
    public interface IUserRepository
    {
        Task<(List<UserListItem> Items, int TotalCount)> GetPagedUsersWithRolesAsync(GetUsersQuery query);

        Task<UserListItem?> GetUserByIdAsync(Guid id);

        Task<Manager?> GetByIdWithUserAsync(Guid managerId);

        Task<AuthSessionSnapshot?> GetAuthSessionSnapshotAsync(Guid userId);

        Task<ApplicationUser?> GetUserForRefreshAsync(Guid userId);

        Task<bool> TryRotateRefreshTokenAsync(
            Guid userId,
            Guid expectedAuthVersion,
            string expectedRefreshTokenHash,
            string? expectedConcurrencyStamp,
            string newRefreshTokenHash,
            DateTimeOffset newRefreshTokenExpiration,
            DateTimeOffset utcNow);

        Task<bool> RevokeUserSessionsAsync(Guid userId);
    }
}
