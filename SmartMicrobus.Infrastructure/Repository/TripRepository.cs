using Microsoft.EntityFrameworkCore;
using SmartMicrobus.Core.Domain.Entities;
using SmartMicrobus.Core.DTO.Driver;
using SmartMicrobus.Core.DTO.Trip;
using SmartMicrobus.Core.Enums;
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

        private IQueryable<Trip> DueTrips(DateTimeOffset now) => _context.Trips.Where(t =>
            t.Status == TripStatus.Started && t.ExpectedEndAt <= now && t.OverdueAt == null);

        public async Task<bool> TryMarkOverdueIfStartedAsync(Guid tripId, DateTimeOffset now)
        {
            var affected = await DueTrips(now).Where(t => t.Id == tripId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(t => t.OverdueAt, now));
            return affected == 1;
        }

        public Task<int> MarkDueStartedTripsOverdueAsync(DateTimeOffset now) =>
            DueTrips(now).ExecuteUpdateAsync(setters => setters.SetProperty(t => t.OverdueAt, now));

        public async Task<List<(Guid TripId, DateTimeOffset ExpectedEndAt)>> GetStartedTripsMissingScheduleAsync(DateTimeOffset now)
        {
            var trips = await _context.Trips
                .AsNoTracking()
                .Where(t =>
                    t.Status == TripStatus.Started &&
                    t.OverdueAt == null &&
                    t.ScheduledJobId == null &&
                    t.ExpectedEndAt != null &&
                    t.ExpectedEndAt > now)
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

        public async Task<List<Trip>> GetTripsByStationAndDateAsync(Guid stationId, DateTimeOffset startDate, DateTimeOffset endDate)
        {
            return await _context.Trips
                .Include(t => t.Driver)
                    .ThenInclude(d => d.ApplicationUser)
                .Include(t => t.Microbus)
                .Include(t => t.Route)
                .Where(t => t.StationId == stationId && t.StartedAt >= startDate && t.StartedAt <= endDate)
                .ToListAsync();
        }
    }
}
