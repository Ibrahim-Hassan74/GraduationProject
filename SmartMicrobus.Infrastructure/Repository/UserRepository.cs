using SmartMicrobus.Core.Domain.Entities;
using SmartMicrobus.Core.Domain.IdentityEntities;
using Microsoft.EntityFrameworkCore;
using SmartMicrobus.Core.DTO.Account;
using SmartMicrobus.Core.DTO.Admin;
using SmartMicrobus.Core.Enums;
using SmartMicrobus.Core.RepositoryContracts;
using SmartMicrobus.Infrastructure.Data;

namespace SmartMicrobus.Infrastructure.Repository
{
    public class UserRepository : IUserRepository
    {
        private readonly ApplicationDbContext _context;

        public UserRepository(ApplicationDbContext context)
        {
            _context = context;
        }

        public async Task<(List<UserListItem> Items, int TotalCount)> GetPagedUsersWithRolesAsync(GetUsersQuery query)
        {
            var search = query.Search?.Trim().ToLower();
            var roleFilter = query.Role?.ToString();


            IQueryable<UserListItem> baseQuery =
                from u in _context.Users.AsNoTracking()

                join ur in _context.UserRoles
                    on u.Id equals ur.UserId into userRoles
                from ur in userRoles.DefaultIfEmpty()

                join r in _context.Roles
                    on ur.RoleId equals r.Id into roles
                from r in roles.DefaultIfEmpty()

                select new UserListItem
                {
                    Id = u.Id,
                    DisplayName = u.DisplayName,
                    PhoneNumber = u.PhoneNumber,
                    PhotoName = u.Photo != null ? u.Photo.ImageName : null,
                    IsDeleted = u.IsDeleted,
                    IsConfirmed = u.PhoneNumberConfirmed,
                    LockoutEnd = u.LockoutEnd,
                    Role = r != null ? r.Name : null
                };

            // Search
            if (!string.IsNullOrWhiteSpace(search))
            {
                baseQuery = baseQuery.Where(x =>
                    (x.DisplayName ?? string.Empty).ToLower().Contains(search) ||
                    (x.PhoneNumber ?? string.Empty).ToLower().Contains(search));
            }

            // Filter By Role
            if (!string.IsNullOrWhiteSpace(roleFilter))
            {
                baseQuery = baseQuery.Where(x => x.Role == roleFilter);
            }

            // Count
            var totalCount = await baseQuery.CountAsync();

            // Sorting
            var sortDesc = query.SortOrder == SortOrderOptions.DESC;

            baseQuery = query.SortBy switch
            {
                UsersSortBy.Role =>
                    sortDesc
                        ? baseQuery.OrderByDescending(x => x.Role)
                        : baseQuery.OrderBy(x => x.Role),

                UsersSortBy.Name =>
                    sortDesc
                        ? baseQuery.OrderByDescending(x => x.DisplayName)
                        : baseQuery.OrderBy(x => x.DisplayName),

                _ =>
                    sortDesc
                        ? baseQuery.OrderByDescending(x => x.DisplayName)
                        : baseQuery.OrderBy(x => x.DisplayName)
            };

            var page = Math.Max(1, query.PageNumber);
            var size = Math.Max(5, query.PageSize);

            var items = await baseQuery
                .Skip((page - 1) * size)
                .Take(size)
                .ToListAsync();

            return (items, totalCount);


        }

        public async Task<UserListItem?> GetUserByIdAsync(Guid id)
        {
            var user = await _context.Users
                .AsNoTracking()
                .Where(u => u.Id == id)
                .Select(u => new UserListItem
                {
                    Id = u.Id,
                    DisplayName = u.DisplayName,
                    PhoneNumber = u.PhoneNumber,
                    PhotoName = u.Photo != null ? u.Photo.ImageName : null,
                    IsDeleted = u.IsDeleted,
                    LockoutEnd = u.LockoutEnd,
                    Role = _context.UserRoles
                                .Where(ur => ur.UserId == u.Id)
                                .Join(_context.Roles, ur => ur.RoleId, r => r.Id, (ur, r) => r.Name)
                                .FirstOrDefault(),
                    IsConfirmed = u.PhoneNumberConfirmed,
                })
                .FirstOrDefaultAsync();

            return user;
        }
        public async Task<Manager?> GetByIdWithUserAsync(Guid managerId)
        {
            return await _context.Managers
                .Include(m => m.ApplicationUser)
                .FirstOrDefaultAsync(m => m.Id == managerId);
        }

        public Task<AuthSessionSnapshot?> GetAuthSessionSnapshotAsync(Guid userId)
        {
            // One query per session check. Refresh credentials are only read during rotation.
            return _context.Users.AsNoTracking()
                .Where(user => user.Id == userId)
                .Select(user => new AuthSessionSnapshot
                {
                    AuthVersion = user.AuthVersion,
                    IsDeleted = user.IsDeleted,
                    PhoneNumberConfirmed = user.PhoneNumberConfirmed,
                    LockoutEnd = user.LockoutEnd,
                    Roles = (from membership in _context.UserRoles
                             join role in _context.Roles on membership.RoleId equals role.Id
                             where membership.UserId == user.Id && role.Name != null
                             select role.Name!).ToList(),
                    ManagerStationId = _context.Managers
                        .Where(m => m.Id == user.Id && m.Station.IsActive)
                        .Select(m => (Guid?)m.StationId).FirstOrDefault(),
                    StaffStationId = _context.Staff
                        .Where(s => s.UserId == user.Id && s.IsActive && s.Station.IsActive)
                        .Select(s => (Guid?)s.StationId).FirstOrDefault()
                }).SingleOrDefaultAsync();
        }

        public async Task<ApplicationUser?> GetUserForRefreshAsync(Guid userId)
        {
            if (userId == Guid.Empty)
                return null;

            return await _context.Users
                .AsNoTracking()
                .FirstOrDefaultAsync(u => u.Id == userId);
        }

        public async Task<bool> TryRotateRefreshTokenAsync(
            Guid userId,
            Guid expectedAuthVersion,
            string expectedRefreshTokenHash,
            string? expectedConcurrencyStamp,
            string newRefreshTokenHash,
            DateTimeOffset newRefreshTokenExpiration,
            DateTimeOffset utcNow)
        {
            if (userId == Guid.Empty ||
                expectedAuthVersion == Guid.Empty ||
                string.IsNullOrEmpty(expectedRefreshTokenHash) ||
                string.IsNullOrEmpty(newRefreshTokenHash))
            {
                return false;
            }

            var newConcurrencyStamp = Guid.NewGuid().ToString();

            var rowsAffected = await _context.Users
                .Where(u =>
                    u.Id == userId &&
                    u.AuthVersion == expectedAuthVersion &&
                    u.RefreshTokenHash == expectedRefreshTokenHash &&
                    u.RefreshTokenExpirationDateTime > utcNow &&
                    !u.IsDeleted &&
                    u.PhoneNumberConfirmed &&
                    (u.LockoutEnd == null || u.LockoutEnd <= utcNow) &&
                    u.ConcurrencyStamp == expectedConcurrencyStamp)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(u => u.RefreshTokenHash, newRefreshTokenHash)
                    .SetProperty(u => u.RefreshTokenExpirationDateTime, newRefreshTokenExpiration)
                    .SetProperty(u => u.ConcurrencyStamp, newConcurrencyStamp));

            return rowsAffected == 1;
        }

        public async Task<bool> RevokeUserSessionsAsync(Guid userId)
        {
            if (userId == Guid.Empty)
                return false;

            var newAuthVersion = Guid.NewGuid();
            var newConcurrencyStamp = Guid.NewGuid().ToString();

            var rowsAffected = await _context.Users
                .Where(u => u.Id == userId)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(u => u.AuthVersion, newAuthVersion)
                    .SetProperty(u => u.RefreshTokenHash, (string?)null)
                    .SetProperty(u => u.RefreshTokenExpirationDateTime, DateTimeOffset.MinValue)
                    .SetProperty(u => u.ConcurrencyStamp, newConcurrencyStamp));

            return rowsAffected > 0;
        }
    }
}
