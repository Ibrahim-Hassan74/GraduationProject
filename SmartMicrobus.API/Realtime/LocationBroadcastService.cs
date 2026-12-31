using Microsoft.AspNetCore.SignalR;
using SmartMicrobus.API.Hubs;
using SmartMicrobus.Core.DTO.Route;
using SmartMicrobus.Core.ServiceContracts.Notification;

namespace SmartMicrobus.API.Realtime
{
    public class LocationBroadcastService(IHubContext<LocationTrackingHub> hub, ProtectedHubSessions sessions)
        : ILocationBroadcastService
    {
        public Task BroadcastDriverLocationAsync(Guid driverId, RouteResultDTO routeResult) =>
            sessions.SendAsync(hub, $"driver-{driverId}", "ReceiveLocation", routeResult);
    }
}
