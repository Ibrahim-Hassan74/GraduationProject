using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using SmartMicrobus.API.Realtime;
using SmartMicrobus.Core.Enums;
using System.Security.Claims;

namespace SmartMicrobus.API.Hubs
{
   
    [Authorize(Roles = $"{nameof(UserRole.Passenger)},{nameof(UserRole.Manager)},{nameof(UserRole.Admin)}")]
    public class LocationTrackingHub(ProtectedHubSessions sessions) : Hub
    {
        private const string DriverGroupPrefix = "driver-";

        
        public Task JoinDriver(Guid driverId)
        {
            if (driverId == Guid.Empty)
                throw new HubException("Invalid driver ID");

            var groupName = GetDriverGroup(driverId);
            sessions.Join(Context, groupName);
            return Task.CompletedTask;
        }

        
        public Task LeaveDriver(Guid driverId)
        {
            if (driverId == Guid.Empty)
                throw new HubException("Invalid driver ID");

            var groupName = GetDriverGroup(driverId);
            sessions.Leave(Context, groupName);
            return Task.CompletedTask;
        }

       
        public override async Task OnConnectedAsync()
        {
            var userId = Context.User?.FindFirst(ClaimTypes.NameIdentifier)?.Value;

            if (string.IsNullOrEmpty(userId))
                throw new HubException("Unauthorized: No user identity found");

            await base.OnConnectedAsync();
        }

        
        private static string GetDriverGroup(Guid driverId) => $"{DriverGroupPrefix}{driverId}";

       
      
    }
}
