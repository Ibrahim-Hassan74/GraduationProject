using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using SmartMicrobus.API.Realtime;
using SmartMicrobus.Core.Enums;
using System.Security.Claims;

namespace SmartMicrobus.API.Hubs
{
    [Authorize(Roles = $"{nameof(UserRole.Driver)}")]
    public class DriverDashboardHub(ProtectedHubSessions sessions) : Hub
    {
        public Task JoinDashboard()
        {
            var driverId = Context.User?
                .FindFirst(ClaimTypes.NameIdentifier)?.Value;

            if (driverId == null)
                throw new HubException("Unauthorized");

            sessions.Join(Context, driverId);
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
