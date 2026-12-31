using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using SmartMicrobus.API.Realtime;
using SmartMicrobus.Core.Enums;
using SmartMicrobus.Core.Helper;
using SmartMicrobus.Core.RepositoryContracts;
using System.Security.Claims;

namespace SmartMicrobus.API.Hubs
{
   
    [Authorize(Roles = $"{nameof(UserRole.Passenger)},{nameof(UserRole.Manager)},{nameof(UserRole.Admin)}")]
    public class LocationTrackingHub(ProtectedHubSessions sessions, IUnitOfWork work) : Hub
    {
        private const string DriverGroupPrefix = "driver-";

        
        public async Task JoinDriver(Guid driverId)
        {
            if (driverId == Guid.Empty)
                throw new HubException("Invalid driver ID");

            if (Context.User!.IsInRole(nameof(UserRole.Manager)))
            {
                var trip = await work.TripRepository.GetTripByDriverIdAsync(driverId);
                if (trip is null || !Context.User.CanTrackRoute(trip.Route.FromStationId, trip.Route.ToStationId))
                    throw new HubException("Trip unavailable.");
            }

            var groupName = GetDriverGroup(driverId);
            sessions.Join(Context, groupName);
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
