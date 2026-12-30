using SmartMicrobus.Core.DTO.Driver;

namespace SmartMicrobus.Core.ServiceContracts.Notification
{
    public interface IDashboardNotificationService
    {
        Task SendDashboard(Guid driverId, DriverDashboardDTO dashboard);
        Task SendTripAlert(Guid driverId, Guid tripId, string stage, DateTimeOffset expiresAt);
    }
}
