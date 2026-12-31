using SmartMicrobus.Core.Domain.Entities;
using SmartMicrobus.Core.DTO.Driver;
using SmartMicrobus.Core.DTO.Trip;
using SmartMicrobus.Core.Enums;

namespace SmartMicrobus.Core.RepositoryContracts
{
    public sealed record StationTripExport(
        Guid Id, string? DriverName, string? PlateNumber, string? Origin, string? Destination,
        DateTimeOffset StartedAt, DateTimeOffset? EndedAt, double DistanceKm, decimal TotalAmount, TripStatus Status);

    public sealed record DueTripSnapshot(
        Guid TripId,
        Guid DriverId,
        Guid RouteId,
        Guid FromStationId,
        Guid ToStationId,
        DateTimeOffset? ExpectedEndAt,
        DateTimeOffset? OverdueAt,
        DateTimeOffset? ReminderSentAt,
        DateTimeOffset? ExpiresAt);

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
        Task<DueTripSnapshot?> GetStartedTripForLifecycleAsync(Guid tripId);
        Task<List<DueTripSnapshot>> GetDueStartedTripsAsync(DateTimeOffset now);
        Task<bool> TryMarkOverdueIfStartedAsync(
            Guid tripId,
            DateTimeOffset now,
            DateTimeOffset? expectedExpiresAt);
        Task<bool> TryMarkReminderSentAsync(
            Guid tripId,
            DateTimeOffset now,
            DateTimeOffset expectedExpiresAt);
        Task<bool> TryExpireStartedTripAsync(
            Guid tripId,
            DateTimeOffset now,
            DateTimeOffset expectedExpiresAt);
        Task<List<(Guid TripId, DateTimeOffset ExpectedEndAt)>> GetStartedTripsMissingScheduleAsync(DateTimeOffset now);
        Task<TripHistoryResponse> GetDriverTripsAsync(Guid driverId, DriverHistoryRequest request);
        Task<TripHistoryResponse> GetDriverTripsForStationAsync(Guid driverId, Guid stationId, DriverHistoryRequest request);
        Task<List<Trip>> GetMicrobusesOnTheWayAsync(Guid routeId);
        Task<int> GetMicrobusesOnTheWayCountAsync(Guid routeId);
        Task<List<Trip>> GetStationTripsAsync(Guid routeId, Guid stationId);
        Task<Trip?> GetTripByDriverIdAsync(Guid driverId);
        Task<List<StationTripExport>> GetTripsByStationAndDateAsync(Guid stationId, DateTimeOffset startDate, DateTimeOffset endDate);
    }
}
