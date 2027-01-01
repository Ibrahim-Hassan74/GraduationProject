using Microsoft.AspNetCore.SignalR;
using SmartMicrobus.API.Hubs;
using SmartMicrobus.Core.DTO.Queue;
using SmartMicrobus.Core.ServiceContracts.Notification;

namespace SmartMicrobus.API.Realtime
{
    public class SignalRQueueNotificationService(IHubContext<DriverQueueHub> hub, ProtectedHubSessions sessions)
        : IQueueNotificationService
    {
        public Task NotifyDriverAdded(Guid queueId, QueueItemResponse driver) =>
            sessions.SendAsync(hub, queueId.ToString(), "DriverAdded", driver);

        public Task NotifyDriverRemoved(Guid queueId, Guid driverId) =>
            sessions.SendAsync(hub, queueId.ToString(), "DriverRemoved", driverId);
    }
}
