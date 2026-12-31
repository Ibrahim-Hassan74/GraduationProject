using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using SmartMicrobus.Core.Domain.Entities;
using SmartMicrobus.Core.DTO.Driver;
using SmartMicrobus.Core.DTO.Trip;
using SmartMicrobus.Core.Enums;
using SmartMicrobus.Core.Helper;
using SmartMicrobus.Core.RepositoryContracts;
using SmartMicrobus.Infrastructure.Data;

namespace SmartMicrobus.Infrastructure.Repository
{
    public class TripRepository : GenericRepository<Trip>, ITripRepository
    {
        private readonly ApplicationDbContext _context;
        public TripRepository(ApplicationDbContext context) : base(context)
        {
            _context = context;
        }

        public async Task<bool> ExistsByRouteIdAsync(Guid routeId)
        {
            return await _context.Trips.AnyAsync(t => t.RouteId == routeId);
        }
        public Task<Trip?> GetActiveTripAsync(Guid driverId)
        {
            return _context.Trips
                .AsNoTracking()
                .Include(t => t.Route)
                .SingleOrDefaultAsync(t => t.DriverId == driverId && t.Status == TripStatus.Started);
        }

        public async Task<List<Trip>> GetStartedTripsForDriverOrMicrobusAsync(Guid driverId, Guid microbusId)
        {
            return await _context.Trips
                .AsNoTracking()
                .Include(t => t.Route)
                .Where(t =>
                    t.Status == TripStatus.Started &&
                    (t.DriverId == driverId || t.MicrobusId == microbusId))
                .ToListAsync();
        }

        public async Task<bool> ExistsStartedForDriverOrMicrobusAsync(Guid driverId, Guid microbusId)
        {
            return await _context.Trips
                .AsNoTracking()
                .AnyAsync(t =>
                    t.Status == TripStatus.Started &&
                    (t.DriverId == driverId || t.MicrobusId == microbusId));
        }

        public async Task<bool> TryCompleteStartedTripAsync(
            Guid tripId,
            Guid driverId,
            DateTimeOffset endedAt,
            string completionReason,
            Guid? microbusId = null)
        {
            var query = _context.Trips.Where(t =>
                t.Id == tripId &&
                t.DriverId == driverId &&
                t.Status == TripStatus.Started);

            if (microbusId.HasValue)
            {
                query = query.Where(t => t.MicrobusId == microbusId.Value);
            }

            var affected = await query.ExecuteUpdateAsync(setters => setters
                .SetProperty(t => t.Status, TripStatus.Completed)
                .SetProperty(t => t.EndedAt, endedAt)
                .SetProperty(t => t.CompletionReason, completionReason));

            return affected == 1;
        }

        public async Task<bool> TrySetScheduledJobIdAsync(Guid tripId, string jobId)
        {
            var affected = await _context.Trips
                .Where(t =>
                    t.Id == tripId &&
                    t.Status == TripStatus.Started &&
                    t.OverdueAt == null &&
                    t.ScheduledJobId == null)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(t => t.ScheduledJobId, jobId));

            return affected == 1;
        }

        private static readonly Expression<Func<Trip, DueTripSnapshot>> ToLifecycleSnapshot = t =>
            new DueTripSnapshot(
                t.Id,
                t.DriverId,
                t.RouteId,
                t.Route.FromStationId,
                t.Route.ToStationId,
                t.ExpectedEndAt,
                t.OverdueAt,
                t.ReminderSentAt,
                t.ExpiresAt);

        public Task<DueTripSnapshot?> GetStartedTripForLifecycleAsync(Guid tripId) =>
            _context.Trips
                .AsNoTracking()
                .Where(t => t.Id == tripId && t.Status == TripStatus.Started)
                .Select(ToLifecycleSnapshot)
                .SingleOrDefaultAsync();

        public Task<List<DueTripSnapshot>> GetDueStartedTripsAsync(DateTimeOffset now)
        {
            var reminderCutoff = now - TripDeadlines.ReminderDelay;
            return _context.Trips
                .AsNoTracking()
                .Where(t =>
                    t.Status == TripStatus.Started &&
                    ((t.ExpiresAt != null && t.ExpiresAt <= now) ||
                     (t.ExpectedEndAt != null && t.OverdueAt == null && t.ExpectedEndAt <= now) ||
                     (t.ExpectedEndAt != null && t.ExpiresAt != null && t.ReminderSentAt == null && t.ExpectedEndAt <= reminderCutoff)))
                .OrderBy(t => t.ExpiresAt ?? t.ExpectedEndAt)
                .ThenBy(t => t.Id)
                .Select(ToLifecycleSnapshot)
                .ToListAsync();
        }

        public async Task<bool> TryMarkOverdueIfStartedAsync(
            Guid tripId, DateTimeOffset now, DateTimeOffset? expectedExpiresAt)
        {
            var reminderCutoff = now - TripDeadlines.ReminderDelay;
            var affected = await _context.Trips
                .Where(t => t.Id == tripId && t.Status == TripStatus.Started &&
                    t.OverdueAt == null && t.ReminderSentAt == null && t.ExpectedEndAt <= now &&
                    t.ExpiresAt == expectedExpiresAt &&
                    (t.ExpiresAt == null || (t.ExpiresAt > now && t.ExpectedEndAt > reminderCutoff)))
                .ExecuteUpdateAsync(setters => setters.SetProperty(t => t.OverdueAt, now));
            return affected == 1;
        }

        public async Task<bool> TryMarkReminderSentAsync(
            Guid tripId,
            DateTimeOffset now,
            DateTimeOffset expectedExpiresAt)
        {
            var reminderCutoff = now - TripDeadlines.ReminderDelay;
            var affected = await _context.Trips
                .Where(t =>
                    t.Id == tripId &&
                    t.Status == TripStatus.Started &&
                    t.ReminderSentAt == null &&
                    t.ExpectedEndAt != null &&
                    t.ExpectedEndAt <= reminderCutoff &&
                    t.ExpiresAt != null &&
                    t.ExpiresAt == expectedExpiresAt &&
                    t.ExpiresAt > now)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(t => t.OverdueAt, t => t.OverdueAt ?? now)
                    .SetProperty(t => t.ReminderSentAt, now));

            return affected == 1;
        }

        public async Task<bool> TryExpireStartedTripAsync(
            Guid tripId,
            DateTimeOffset now,
            DateTimeOffset expectedExpiresAt)
        {
            var affected = await _context.Trips
                .Where(t =>
                    t.Id == tripId &&
                    t.Status == TripStatus.Started &&
                    t.ExpiresAt != null &&
                    t.ExpiresAt == expectedExpiresAt &&
                    t.ExpiresAt <= now)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(t => t.Status, TripStatus.Expired)
                    .SetProperty(t => t.EndedAt, now)
                    .SetProperty(t => t.CompletionReason, TripCompletionReasons.Timeout)
                    .SetProperty(t => t.OverdueAt, t => t.OverdueAt ?? now));

            return affected == 1;
        }

        public async Task<List<(Guid TripId, DateTimeOffset ExpectedEndAt)>> GetStartedTripsMissingScheduleAsync(DateTimeOffset now)
        {
            var trips = await _context.Trips
                .AsNoTracking()
                .Where(t =>
                    t.Status == TripStatus.Started &&
                    t.OverdueAt == null &&
                    t.ScheduledJobId == null &&
                    t.ExpectedEndAt != null &&
                    t.ExpectedEndAt > now &&
                    (t.ExpiresAt == null || t.ExpiresAt > now))
                .OrderBy(t => t.ExpectedEndAt)
                .Select(t => new { t.Id, ExpectedEndAt = t.ExpectedEndAt!.Value })
                .ToListAsync();

            return trips.Select(t => (t.Id, t.ExpectedEndAt)).ToList();
        }

        public async Task<Trip?> GetTripByDriverIdAsync(Guid driverId)
        {
            return await _context.Trips
                .Include(x => x.Route)
                    .ThenInclude(r => r.FromStation)
                .FirstOrDefaultAsync(x =>
                    x.DriverId == driverId &&
                    x.Status == TripStatus.Started);
        }
        public async Task<TripHistoryResponse> GetDriverTripsAsync(Guid driverId, DriverHistoryRequest request)
        {
            var trips = _context.Trips
                .Include(x => x.Route)
                .Include(x => x.Microbus)
                .Where(x => x.DriverId == driverId &&
                            x.StartedAt >= request.FromDate &&
                            x.StartedAt < request.ToDate &&
                            x.Status == TripStatus.Completed);
            var totalAmount = await trips.SumAsync(x => x.TotalAmount);
            var totalCount = await trips.CountAsync();
            trips = ApplyPagination(trips, request);
            trips = trips.OrderByDescending(x => x.StartedAt);

            var result = await trips.ToListAsync();

            return new TripHistoryResponse(totalAmount, result, totalCount);
        }

        public async Task<TripHistoryResponse> GetDriverTripsForStationAsync(
            Guid driverId,
            Guid stationId,
            DriverHistoryRequest request)
        {
            if (driverId == Guid.Empty || stationId == Guid.Empty)
                return new TripHistoryResponse(0m, new List<Trip>(), 0);

            var trips = _context.Trips
                .AsNoTracking()
                .Include(x => x.Route)
                .Where(x => x.DriverId == driverId &&
                            x.Driver.StationId == stationId &&
                            x.StationId == stationId &&
                            x.StartedAt >= request.FromDate &&
                            x.StartedAt < request.ToDate &&
                            x.Status == TripStatus.Completed);

            var totalAmount = await trips.SumAsync(x => (decimal?)x.TotalAmount) ?? 0m;
            var totalCount = await trips.CountAsync();
            var result = await ApplyPagination(trips.OrderByDescending(x => x.StartedAt), request)
                .ToListAsync();

            return new TripHistoryResponse(totalAmount, result, totalCount);
        }

        private IQueryable<Trip> ApplyPagination(IQueryable<Trip> trips, DriverHistoryRequest query)
        {
            int pageNumber = query.PageNumber < 1 ? 1 : query.PageNumber;
            int pageSize = query.PageSize < 1 ? 10 : query.PageSize;

            int skipAmount = (pageNumber - 1) * pageSize;

            return trips.Skip(skipAmount).Take(pageSize);
        }

        //public async Task<List<Trip>> GetMicrobusesOnTheWayAsync(Guid routeId)
        //{
        //    return await _context.Trips
        //        .Include(t => t.Microbus)
        //        .Include(t => t.Driver)
        //            .ThenInclude(x => x.ApplicationUser)
        //        .Where(t => t.RouteId == routeId && t.Status == TripStatus.Started)
        //        .ToListAsync();
        //}
        public async Task<List<Trip>> GetMicrobusesOnTheWayAsync(Guid routeId)
        {
            var route = await _context.Routes
                .AsNoTracking()
                .FirstOrDefaultAsync(r => r.Id == routeId);

            if (route == null)
                return new List<Trip>();

            var reverseRoute = await _context.Routes
                .AsNoTracking()
                .FirstOrDefaultAsync(r =>
                    r.FromStationId == route.ToStationId &&
                    r.ToStationId == route.FromStationId);

            if (reverseRoute == null)
                return new List<Trip>();

            return await _context.Trips
                .Include(t => t.Microbus)
                .Include(t => t.Driver)
                    .ThenInclude(d => d.ApplicationUser)
                .Where(t =>
                    t.RouteId == reverseRoute.Id &&
                    t.Status == TripStatus.Started)
                .ToListAsync();
        }
        //public async Task<int> GetMicrobusesOnTheWayCountAsync(Guid routeId)
        //{
        //    return await _context.Trips
        //        .CountAsync(t =>
        //            t.RouteId == routeId &&
        //            t.Status == TripStatus.Started);
        //}

        public async Task<int> GetMicrobusesOnTheWayCountAsync(Guid routeId)
        {
            var route = await _context.Routes
                .AsNoTracking()
                .FirstOrDefaultAsync(r => r.Id == routeId);

            if (route == null)
                return 0;

            var reverseRoute = await _context.Routes
                .AsNoTracking()
                .FirstOrDefaultAsync(r =>
                    r.FromStationId == route.ToStationId &&
                    r.ToStationId == route.FromStationId);

            if (reverseRoute == null)
                return 0;

            return await _context.Trips
                .CountAsync(t =>
                    t.RouteId == reverseRoute.Id &&
                    t.Status == TripStatus.Started);
        }

        public async Task<List<Trip>> GetStationTripsAsync(Guid routeId, Guid stationId)
        {
            return await _context.Trips
                .Include(x => x.Route)
                .Include(x => x.Microbus)
                    .ThenInclude(x => x.Driver)
                .Where(x => x.RouteId == routeId
                         && x.StationId == stationId
                         && x.StartedAt.Date < DateTime.Today
                         && x.Status == TripStatus.Completed)
                .ToListAsync();
        }

        public async Task<List<StationTripExport>> GetTripsByStationAndDateAsync(
            Guid stationId, DateTimeOffset startDate, DateTimeOffset endDate)
        {
            if (stationId == Guid.Empty)
                return [];

            // Departure accounting survives transfers. Only project details still owned by this station.
            return await _context.Trips
                .Where(t => t.StationId == stationId && t.StartedAt >= startDate && t.StartedAt <= endDate)
                .Select(t => new StationTripExport(
                    t.Id,
                    t.Driver.StationId == stationId ? t.Driver.ApplicationUser.DisplayName : null,
                    t.Microbus.StationId == stationId ? t.Microbus.PlateNumber : null,
                    t.Route.FromEn, t.Route.ToEn, t.StartedAt, t.EndedAt, t.DistanceKm, t.TotalAmount, t.Status))
                .ToListAsync();
        }
    }
}
