using Microsoft.EntityFrameworkCore;
using SmartMicrobus.Core.Domain.Entities;
using SmartMicrobus.Core.DTO.Trip;
using SmartMicrobus.Core.Enums;
using SmartMicrobus.Core.RepositoryContracts;
using SmartMicrobus.Infrastructure.Data;

namespace SmartMicrobus.Infrastructure.Repository;

public sealed class TripReviewRepository(ApplicationDbContext db) : ITripReviewRepository
{
    private IQueryable<Manager> Authorized(ReviewingManager actor, DateTimeOffset now) =>
        db.Managers.Where(m => m.Id == actor.UserId && m.StationId == actor.StationId &&
            m.Station.IsActive && !m.ApplicationUser.IsDeleted && m.ApplicationUser.PhoneNumberConfirmed &&
            (m.ApplicationUser.LockoutEnd == null || m.ApplicationUser.LockoutEnd <= now) &&
            db.UserRoles.Any(ur => ur.UserId == m.Id &&
                db.Roles.Any(role => role.Id == ur.RoleId && role.Name == nameof(UserRole.Manager))));

    public Task<bool> IsAuthorizedAsync(ReviewingManager manager, DateTimeOffset now) =>
        Authorized(manager, now).AnyAsync();

    private IQueryable<Trip> Pending(ReviewingManager manager, DateTimeOffset now)
    {
        // Include the live authorization predicate in the write as well as the read.
        var authorized = Authorized(manager, now);
        return db.Trips.Where(t => authorized.Any(m => m.StationId == t.StationId) &&
            (t.Status == TripStatus.Expired || (t.Status == TripStatus.Started &&
                (t.ExpectedEndAt == null || t.ExpectedEndAt <= now))));
    }

    public Task<List<TripReviewItem>> ListAsync(ReviewingManager manager, DateTimeOffset now, int page) =>
        Pending(manager, now)
            .OrderBy(t => t.Status).ThenBy(t => t.ExpiresAt).ThenBy(t => t.Id)
            .Skip((page - 1) * 50).Take(50)
            .Select(t => new TripReviewItem(t.Id, t.DriverId, t.Driver.ApplicationUser.DisplayName,
                t.Microbus.PlateNumber, t.RouteId, t.Status, t.StartedAt, t.ExpectedEndAt, t.OverdueAt,
                t.ExpiresAt, t.EndedAt, t.ExtendedAt, t.ExtensionMinutes, t.ExtensionReason))
            .ToListAsync();

    public Task<Trip?> FindAsync(ReviewingManager manager, Guid tripId, DateTimeOffset now) =>
        Pending(manager, now).AsNoTracking().Include(t => t.Route).SingleOrDefaultAsync(t => t.Id == tripId);

    public async Task<bool> TryReviewAsync(ReviewingManager manager, Trip trip,
        TripReviewAction action, TripReviewRequest request, DateTimeOffset now)
    {
        var target = Pending(manager, now).Where(t => t.Id == trip.Id && t.Status == trip.Status &&
            t.ExpiresAt == trip.ExpiresAt);
        var reason = request.Reason.Trim();
        if (action == TripReviewAction.Extend)
        {
            var minutes = request.ExtensionMinutes!.Value;
            return await target.Where(t => t.Status == TripStatus.Started &&
                    t.ExtendedAt == null && t.ExpiresAt > now)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(t => t.ExpiresAt, t => t.ExpiresAt!.Value.AddMinutes(minutes))
                    .SetProperty(t => t.ExtendedAt, now)
                    .SetProperty(t => t.ExtendedBy, manager.UserId)
                    .SetProperty(t => t.ExtensionMinutes, minutes)
                    .SetProperty(t => t.ExtensionReason, reason)) == 1;
        }

        var confirm = action == TripReviewAction.Confirm;
        var timedOut = trip.Status == TripStatus.Expired;
        var resolution = confirm
            ? (timedOut ? TripCompletionReasons.ConfirmedAfterTimeout : TripCompletionReasons.ManagerConfirmed)
            : (timedOut ? TripCompletionReasons.CancelledAfterTimeout : TripCompletionReasons.ManagerCancelled);
        return await target.ExecuteUpdateAsync(set => set
            .SetProperty(t => t.Status, confirm ? TripStatus.Completed : TripStatus.Cancelled)
            .SetProperty(t => t.EndedAt, t => t.EndedAt ?? now)
            .SetProperty(t => t.CompletionReason, resolution)
            .SetProperty(t => t.ReviewedAt, now)
            .SetProperty(t => t.ReviewedBy, manager.UserId)
            .SetProperty(t => t.ReviewReason, reason)) == 1;
    }
}
