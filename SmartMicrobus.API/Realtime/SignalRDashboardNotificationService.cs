using Microsoft.AspNetCore.SignalR;
using SmartMicrobus.API.Hubs;
using SmartMicrobus.Core.DTO.Driver;
using SmartMicrobus.Core.ServiceContracts.Notification;

namespace SmartMicrobus.API.Realtime
{
    public class SignalRDashboardNotificationService(IHubContext<DriverDashboardHub> hub, ProtectedHubSessions sessions)
        : IDashboardNotificationService
    {
        /// <inheritdoc/>
        public Task SendDashboard(Guid driverId, DriverDashboardDTO dashboard) =>
            sessions.SendAsync(hub, driverId.ToString(), "DashboardUpdated", dashboard);

        /// <inheritdoc/>
        public Task SendTripAlert(Guid driverId, Guid tripId, string stage, DateTimeOffset expiresAt) =>
            sessions.SendAsync(hub, driverId.ToString(), "TripAlert", new { tripId, stage, expiresAt });
    }
}
