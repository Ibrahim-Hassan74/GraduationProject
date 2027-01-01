using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using SmartMicrobus.API.Realtime;
using SmartMicrobus.Core.Enums;
using System.Security.Claims;

namespace SmartMicrobus.API.Hubs
{
    [Authorize(Roles = $"{nameof(UserRole.Driver)}")]
    public class DriverQueueHub(ProtectedHubSessions sessions) : Hub
    {
        public Task JoinQueueGroup(string queueId)
        {
            if (string.IsNullOrWhiteSpace(queueId))
                throw new HubException("QueueId is required.");

            sessions.Join(Context, queueId);
            return Task.CompletedTask;
        }
        public override async Task OnConnectedAsync()
        {
            var driverId = Context.User?
                .FindFirst(ClaimTypes.NameIdentifier)?.Value;

            if (driverId == null)
                throw new HubException("Unauthorized");

            await base.OnConnectedAsync();
        }
    }
}
