using Microsoft.AspNetCore.SignalR;
using SmartMicrobus.API.Hubs;
using SmartMicrobus.Core.DTO.Route;
using SmartMicrobus.Core.Helper;
using SmartMicrobus.Core.ServiceContracts.Notification;

namespace SmartMicrobus.API.Realtime
{
    public class LocationBroadcastService(IHubContext<LocationTrackingHub> hub, ProtectedHubSessions sessions)
        : ILocationBroadcastService
    {
        // A subscription can outlive the trip. Recheck the endpoints of every new update.
        public Task BroadcastDriverLocationAsync(Guid driverId, RouteResultDTO routeResult, Guid origin, Guid destination) =>
            sessions.SendAsync(hub, $"driver-{driverId}", "ReceiveLocation", routeResult,
                caller => caller.CanTrackRoute(origin, destination));
    }
}
