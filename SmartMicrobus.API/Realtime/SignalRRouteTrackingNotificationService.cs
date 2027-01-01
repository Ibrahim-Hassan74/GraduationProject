using Microsoft.AspNetCore.SignalR;
using SmartMicrobus.API.Hubs;
using SmartMicrobus.Core.DTO.Route;
using SmartMicrobus.Core.RepositoryContracts;
using SmartMicrobus.Core.ServiceContracts.Route;

namespace SmartMicrobus.API.Realtime
{
    public class SignalRRouteTrackingNotificationService
    : IRouteTrackingNotificationService
    {
        private readonly IHubContext<RouteTrackingHub> _hub;
        private readonly ITripRepository _tripRepository;
        private readonly IQueueItemRepository _queueRepository;

        // Route → trip → ETA. A late cleanup for one trip must never remove its successor.
        private static readonly Dictionary<Guid, Dictionary<Guid, int>> RouteEtas = new();

        public SignalRRouteTrackingNotificationService(
            IHubContext<RouteTrackingHub> hub,
            IUnitOfWork unitOfWork)
        {
            _hub = hub;
            _tripRepository = unitOfWork.TripRepository;
            _queueRepository = unitOfWork.QueueItemRepository;
        }

        /// <summary>
        /// Called on check-in/check-out events — re-queries counts and includes
        /// the best known ETA from the in-memory tracker.
        /// </summary>
        public async Task NotifyRouteUpdated(Guid routeId)
        {
            var onTheWay =
                await _tripRepository.GetMicrobusesOnTheWayCountAsync(routeId);

            var inQueue =
                await _queueRepository.GetMicrobusesAtStationCountAsync(routeId);

            int? nearestEta = null;
            lock (RouteEtas)
            {
                if (inQueue > 0) nearestEta = 0;
                else if (RouteEtas.TryGetValue(routeId, out var etas)) nearestEta = etas.Values.Min();
            }

            var dto = new RouteLiveUpdateDTO
            {
                NumberOfMicrobusesInQueue = inQueue,
                NumberOfMicrobusesOnTheWay = onTheWay,
                NearestArrivalMinutes = nearestEta
            };

            await _hub.Clients
                .Group($"route-{routeId}")
                .SendAsync("RouteUpdated", dto);
        }

        /// <inheritdoc/>
        public Task UpdateTripEtaAsync(Guid routeId, Guid tripId, int etaMinutes)
        {
            lock (RouteEtas)
            {
                if (!RouteEtas.TryGetValue(routeId, out var etas))
                    RouteEtas[routeId] = etas = new();
                etas[tripId] = etaMinutes;
            }
            return NotifyRouteUpdated(routeId);
        }

        /// <inheritdoc/>
        public void RemoveTripEta(Guid routeId, Guid tripId)
        {
            lock (RouteEtas)
            {
                if (!RouteEtas.TryGetValue(routeId, out var etas)) return;
                etas.Remove(tripId);
                if (etas.Count == 0) RouteEtas.Remove(routeId);
            }
        }
    }
}
