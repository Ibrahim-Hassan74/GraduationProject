using SmartMicrobus.Core.Domain.Entities;
using SmartMicrobus.Core.DTO.Driver;
using SmartMicrobus.Core.DTO.Trip;

namespace SmartMicrobus.Core.RepositoryContracts
{
    public interface ITripRepository : IGenericRepository<Trip>
    {
        Task<bool> ExistsByRouteIdAsync(Guid routeId);
        Task<Trip?> GetActiveTripAsync(Guid driverId);
        Task<List<Trip>> GetStartedTripsForDriverOrMicrobusAsync(Guid driverId, Guid microbusId);
        Task<bool> ExistsStartedForDriverOrMicrobusAsync(Guid driverId, Guid microbusId);
        Task<bool> TryCompleteStartedTripAsync(
            Guid tripId,
            Guid driverId,
            DateTimeOffset endedAt,
            string completionReason,
            Guid? microbusId = null);
        Task<bool> TrySetScheduledJobIdAsync(Guid tripId, string jobId);
        Task<bool> TryMarkOverdueIfStartedAsync(Guid tripId, DateTimeOffset now);
        Task<int> MarkDueStartedTripsOverdueAsync(DateTimeOffset now);
        Task<List<(Guid TripId, DateTimeOffset ExpectedEndAt)>> GetStartedTripsMissingScheduleAsync(DateTimeOffset now);
        Task<TripHistoryResponse> GetDriverTripsAsync(Guid driverId, DriverHistoryRequest request);
        Task<List<Trip>> GetMicrobusesOnTheWayAsync(Guid routeId);
        Task<int> GetMicrobusesOnTheWayCountAsync(Guid routeId);
        Task<List<Trip>> GetStationTripsAsync(Guid routeId, Guid stationId);
        Task<Trip?> GetTripByDriverIdAsync(Guid driverId);
        Task<List<Trip>> GetTripsByStationAndDateAsync(Guid stationId, DateTimeOffset startDate, DateTimeOffset endDate);
    }
}
