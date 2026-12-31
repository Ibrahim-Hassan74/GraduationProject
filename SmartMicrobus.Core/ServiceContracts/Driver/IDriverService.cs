using SmartMicrobus.Core.DTO.Common;
using SmartMicrobus.Core.DTO.Driver;
using SmartMicrobus.Core.DTO.Queue;
using Hangfire.Server;

namespace SmartMicrobus.Core.ServiceContracts.Drivers
{
    public interface IDriverService
    {
        Task<ApiResponseWithData<DriverResponse>> GetDriverByIdAsync(Guid driverId, Guid stationId);
        Task<ApiResponseWithData<DriverResponse>> GetDriverByLicenseAsync(string licenseNumber, Guid stationId);
        Task<ApiResponseWithData<DriverDashboardDTO>> GetDashboardAsync(Guid driverId);

        Task<ApiResponseWithData<int>> GetDriversBeforeMeAsync(Guid driverId);

        Task<ApiResponseWithData<IEnumerable<QueueItemResponse>>> GetMyQueueAsync(Guid driverId);

        Task<ApiResponse> SkipAsync(Guid driverId);

        Task ResetDailyQueueAsync(PerformContext? context = null);
        Task<ApiResponse> GetDriverByPlateNumber(string plateNumber, Guid stationId);
    }

}
