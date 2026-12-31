using SmartMicrobus.Core.DTO.Common;
using SmartMicrobus.Core.DTO.Driver;

namespace SmartMicrobus.Core.ServiceContracts.Driver
{
    public interface ITripService
    {
        Task<ApiResponse> EndTripAsync(Guid driverId);

        Task<ApiResponse> EndCurrentTripForDriverAsync(Guid actorId);

        Task ScheduleOverdueCheckAsync(Guid tripId, DateTimeOffset expectedEndAt);

        Task MarkTripOverdueIfStartedAsync(Guid tripId);

        Task ReconcileTripSchedulesAsync();

        Task<ApiResponse> GetDriverHistoryAsync(Guid driverId, DriverHistoryRequest request);

        Task<ApiResponse> GetDriverHistoryForStationAsync(Guid driverId, Guid stationId, DriverHistoryRequest request);
    }
}
