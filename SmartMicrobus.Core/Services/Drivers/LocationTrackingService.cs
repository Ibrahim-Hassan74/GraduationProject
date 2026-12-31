using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Localization;
using SmartMicrobus.Core.DTO.Common;
using SmartMicrobus.Core.DTO.Driver;
using SmartMicrobus.Core.DTO.Route;
using SmartMicrobus.Core.Helper;
using SmartMicrobus.Core.RepositoryContracts;
using SmartMicrobus.Core.ServiceContracts.Driver;
using SmartMicrobus.Core.ServiceContracts.Notification;
using SmartMicrobus.Core.ServiceContracts.Route;
using System.Security.Claims;

namespace SmartMicrobus.Core.Services.Drivers
{
    public class LocationTrackingService : ILocationTrackingService
    {
        private readonly IMemoryCache _cache;
        private readonly ITripRepository _tripRepository;
        private readonly IOsrmRouteService _osrmRouteService;
        private readonly ILocationBroadcastService _locationBroadcastService;
        private readonly IRouteTrackingNotificationService _routeTrackingNotificationService;
        private readonly IStringLocalizer<LocationTrackingService> _localizer;

        private const string CacheKeyPrefix = "driver_location_";
        private const string ReturnTripCachePrefix = "return_trip_duration_";
        private const int TurnaroundMinutes = 5;

        public LocationTrackingService(
            IMemoryCache cache,
            IUnitOfWork unitOfWork,
            IOsrmRouteService osrmRouteService,
            ILocationBroadcastService locationBroadcastService,
            IRouteTrackingNotificationService routeTrackingNotificationService,
            IStringLocalizer<LocationTrackingService> localizer)
        {
            _cache = cache;
            _tripRepository = unitOfWork.TripRepository;
            _osrmRouteService = osrmRouteService;
            _locationBroadcastService = locationBroadcastService;
            _routeTrackingNotificationService = routeTrackingNotificationService;
            _localizer = localizer;
        }

       
        public async Task<ApiResponse> UpdateDriverLocationAsync(Guid driverId, double latitude, double longitude)
        {
           
            if (latitude < -90 || latitude > 90)
                return ApiResponseFactory.BadRequest(_localizer["InvalidLatitude"]);

            if (longitude < -180 || longitude > 180)
                return ApiResponseFactory.BadRequest(_localizer["InvalidLongitude"]);

            var trip = await _tripRepository.GetTripByDriverIdAsync(driverId);
            if (trip == null)
                return ApiResponseFactory.NotFound(_localizer["TripNotFound"]);

            var location = new DriverLocationResponse
            {
                DriverId = driverId,
                Latitude = latitude,
                Longitude = longitude,
                LastUpdated = DateTimeOffset.UtcNow
            };

           
            if (_cache.TryGetValue(CacheKeyPrefix + trip.Id, out DriverLocationResponse? oldLocation))
            {
                var distance = CalculateDistanceInMeters(
                    oldLocation.Latitude, oldLocation.Longitude,
                    location.Latitude, location.Longitude);

                if (distance < 30)
                    return ApiResponseFactory.Success(_localizer["LocationIgnored"]);
            }

           
            var cacheOptions = new MemoryCacheEntryOptions
            {
                SlidingExpiration = TimeSpan.FromHours(1)
            };

           
            var route = await _osrmRouteService.GetRouteAsync(new RouteRequest
            {
                StartLat = latitude,
                StartLng = longitude,
                EndLat = trip.EndLat ?? 0.0,
                EndLng = trip.EndLng ?? 0.0,
            });

            var routeDTO = new RouteResultDTO
            {
                DriverId = driverId,
                Distance = route.Distance,
                Duration = route.Duration,
                Coordinates = route.Coordinates,
                LastUpdated = location.LastUpdated
            };

          
            var returnDuration = await GetOrComputeReturnTripDurationAsync(trip);
            var totalEta = (int)Math.Ceiling(route.Duration + returnDuration + TurnaroundMinutes);
            // Routing may finish after expiry or after this driver has already departed again.
            if (await _tripRepository.GetStartedTripForLifecycleAsync(trip.Id) == null)
                return ApiResponseFactory.NotFound(_localizer["TripNotFound"]);

            _cache.Set(CacheKeyPrefix + trip.Id, location, cacheOptions);
            await _routeTrackingNotificationService.UpdateTripEtaAsync(trip.RouteId, trip.Id, totalEta);
            await _locationBroadcastService.BroadcastDriverLocationAsync(driverId, routeDTO,
                trip.Route.FromStationId, trip.Route.ToStationId);

            return ApiResponseFactory.Success(_localizer["LocationUpdated"]);
        }

       
        public async Task<ApiResponse> GetDriverLocationAsync(Guid driverId, ClaimsPrincipal caller)
        {
            var trip = await _tripRepository.GetTripByDriverIdAsync(driverId);

            if (trip == null || !caller.CanTrackRoute(trip.Route.FromStationId, trip.Route.ToStationId))
                return ApiResponseFactory.NotFound(_localizer["TripNotFound"]);

            var latitude = trip.StartLat ?? 0.0;
            var longitude = trip.StartLng ?? 0.0;
            DateTimeOffset? lastUpdated = trip.StartedAt;

            
            if (_cache.TryGetValue(CacheKeyPrefix + trip.Id, out DriverLocationResponse? location))
            {
                latitude = location?.Latitude ?? latitude;
                longitude = location?.Longitude ?? longitude;
                lastUpdated = location?.LastUpdated;
            }

           
            var route = await _osrmRouteService.GetRouteAsync(new RouteRequest
            {
                StartLat = latitude,
                StartLng = longitude,
                EndLat = trip.EndLat ?? 0.0,
                EndLng = trip.EndLng ?? 0.0,
            });

            var routeDTO = new RouteResultDTO
            {
                DriverId = driverId,
                Distance = route.Distance,
                Duration = route.Duration,
                Coordinates = route.Coordinates,
                LastUpdated = lastUpdated
            };

            return ApiResponseFactory.Success(_localizer["LocationRetrieved"], routeDTO);
        }

        /// <summary>
        /// Gets the cached return trip duration (ToStation → FromStation) for a route,
        /// or computes it via OSRM on first access and caches for 4 hours.
        /// </summary>
        private async Task<double> GetOrComputeReturnTripDurationAsync(Domain.Entities.Trip trip)
        {
            var cacheKey = ReturnTripCachePrefix + trip.RouteId;

            if (_cache.TryGetValue(cacheKey, out double cachedDuration))
                return cachedDuration;

            // Compute return trip: destination (EndLat/EndLng) → departure station (FromStation)
            var fromStation = trip.Route?.FromStation;

            double fromLat, fromLng;
            if (fromStation != null)
            {
                fromLat = fromStation.Latitude;
                fromLng = fromStation.Longitude;
            }
            else
            {
                // Fallback: use trip start location as approximation
                fromLat = trip.StartLat ?? 0.0;
                fromLng = trip.StartLng ?? 0.0;
            }

            var returnRoute = await _osrmRouteService.GetRouteAsync(new RouteRequest
            {
                StartLat = trip.EndLat ?? 0.0,
                StartLng = trip.EndLng ?? 0.0,
                EndLat = fromLat,
                EndLng = fromLng
            });

            var returnDuration = returnRoute.Duration;

            _cache.Set(cacheKey, returnDuration, new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(4)
            });

            return returnDuration;
        }

     
        private static double CalculateDistanceInMeters(
            double lat1, double lon1,
            double lat2, double lon2)
        {
            const double R = 6371000;

            var dLat = ToRadians(lat2 - lat1);
            var dLon = ToRadians(lon2 - lon1);

            var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                    Math.Cos(ToRadians(lat1)) * Math.Cos(ToRadians(lat2)) *
                    Math.Sin(dLon / 2) * Math.Sin(dLon / 2);

            var c = 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));

            return R * c;
        }

        private static double ToRadians(double deg)
            => deg * (Math.PI / 180);
    }
}
