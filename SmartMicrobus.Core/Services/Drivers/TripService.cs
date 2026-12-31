using AutoMapper;
using Hangfire;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using SmartMicrobus.Core.DTO.Common;
using SmartMicrobus.Core.DTO.Driver;
using SmartMicrobus.Core.DTO.Queue;
using SmartMicrobus.Core.Enums;
using SmartMicrobus.Core.Helper;
using SmartMicrobus.Core.RepositoryContracts;
using SmartMicrobus.Core.ServiceContracts.Driver;
using SmartMicrobus.Core.ServiceContracts.Route;
using SmartMicrobus.Core.Services.Common;

namespace SmartMicrobus.Core.Services.Drivers
{
    public class TripService : ITripService
    {
        private readonly IMapper _mapper;
        private readonly ITripRepository _tripRepository;
        private readonly IRouteRepository _routeRepository;
        private readonly IStringLocalizer<TripService> _localizer;
        private readonly DriverDashboardRealtimeService _driverDashboardRealtime;
        private readonly IRouteTrackingNotificationService _routeTrackingNotificationService;
        private readonly IBackgroundJobClient _backgroundJobClient;
        private readonly TimeProvider _timeProvider;
        private readonly ILogger<TripService> _logger;

        public TripService(
            IUnitOfWork unitOfWork,
            IMapper mapper,
            DriverDashboardRealtimeService driverDashboardRealtime,
            IStringLocalizer<TripService> localizer,
            IRouteTrackingNotificationService routeTrackingNotificationService,
            IBackgroundJobClient backgroundJobClient,
            TimeProvider timeProvider,
            ILogger<TripService> logger)
        {
            _mapper = mapper;
            _tripRepository = unitOfWork.TripRepository;
            _routeRepository = unitOfWork.RouteRepository;
            _localizer = localizer;
            _driverDashboardRealtime = driverDashboardRealtime;
            _routeTrackingNotificationService = routeTrackingNotificationService;
            _backgroundJobClient = backgroundJobClient;
            _timeProvider = timeProvider;
            _logger = logger;
        }

        public Task<ApiResponse> EndTripAsync(Guid driverId)
        {
            _logger.LogWarning("Ignored a legacy driver-based trip timer.");
            return Task.FromResult(ApiResponseFactory.Success("Legacy trip timer ignored."));
        }

        public async Task<ApiResponse> EndCurrentTripForDriverAsync(Guid actorId)
        {
            var trip = await _tripRepository.GetActiveTripAsync(actorId);
            if (trip == null || !await _tripRepository.TryCompleteStartedTripAsync(
                trip.Id, actorId, _timeProvider.GetUtcNow(), TripCompletionReasons.Manual))
            {
                return ApiResponseFactory.Failure(_localizer["NoActiveTripFound"], 404);
            }

            _routeTrackingNotificationService.RemoveTripEta(trip.RouteId, trip.Id);
            await _driverDashboardRealtime.PushDashboard(actorId);
            await _routeTrackingNotificationService.NotifyRouteUpdated(trip.RouteId);
            var reverse = await _routeRepository.GetByStationsAsync(trip.Route.ToStationId, trip.Route.FromStationId);
            if (reverse != null)
                await _routeTrackingNotificationService.NotifyRouteUpdated(reverse.Id);

            return ApiResponseFactory.Success(_localizer["TripEndedSuccessfully"]);
        }

        public async Task ScheduleOverdueCheckAsync(Guid tripId, DateTimeOffset expectedEndAt)
        {
            // Checkout has committed. A missing reference is recoverable even if Hangfire accepted the job.
            try
            {
                var jobId = _backgroundJobClient.Schedule<ITripService>(
                    service => service.MarkTripOverdueIfStartedAsync(tripId), expectedEndAt);
                if (!string.IsNullOrWhiteSpace(jobId))
                    await _tripRepository.TrySetScheduledJobIdAsync(tripId, jobId);
                else
                    _logger.LogWarning("No overdue job ID returned for trip {TripId}.", tripId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Could not schedule or record the overdue check for trip {TripId} ({ErrorType}). Reconciliation will retry.",
                    tripId, ex.GetType().Name);
            }
        }

        public async Task MarkTripOverdueIfStartedAsync(Guid tripId)
        {
            var trip = await _tripRepository.GetStartedTripForLifecycleAsync(tripId);
            if (trip == null)
                return;

            await ProcessDueTripAsync(trip);
        }

        public async Task ReconcileTripSchedulesAsync()
        {
            var dueTrips = await _tripRepository.GetDueStartedTripsAsync(_timeProvider.GetUtcNow());
            foreach (var trip in dueTrips)
            {
                await ProcessDueTripAsync(trip);
            }

            var missingSchedules = await _tripRepository.GetStartedTripsMissingScheduleAsync(_timeProvider.GetUtcNow());
            foreach (var (tripId, expectedEndAt) in missingSchedules)
            {
                if (expectedEndAt <= _timeProvider.GetUtcNow())
                    await MarkTripOverdueIfStartedAsync(tripId);
                else
                    await ScheduleOverdueCheckAsync(tripId, expectedEndAt);
            }
        }

        // Apply only the most recent stage after downtime. If another writer wins, a
        // later sweep can pick up any remaining work using the new persisted deadline.
        private async Task ProcessDueTripAsync(DueTripSnapshot trip)
        {
            var now = _timeProvider.GetUtcNow();
            if (trip.ExpiresAt is { } cutoff && cutoff <= now)
            {
                if (await _tripRepository.TryExpireStartedTripAsync(trip.TripId, now, cutoff))
                {
                    _logger.LogInformation("Expired trip {TripId} after timeout.", trip.TripId);
                    await NotifyTripExpiredAsync(trip, cutoff);
                }
                return;
            }

            if (trip.ExpectedEndAt is not { } eta || eta > now || trip.ReminderSentAt != null)
                return;

            if (trip.ExpiresAt is { } expires && eta <= now - TripDeadlines.ReminderDelay)
            {
                if (await _tripRepository.TryMarkReminderSentAsync(trip.TripId, now, expires))
                    await SendAlertAsync(trip, TripDeadlines.ReminderStage, expires);
                return;
            }

            if (trip.OverdueAt == null &&
                await _tripRepository.TryMarkOverdueIfStartedAsync(trip.TripId, now, trip.ExpiresAt) &&
                trip.ExpiresAt is { } deadline)
                await SendAlertAsync(trip, TripDeadlines.OverdueStage, deadline);
        }

        private Task SendAlertAsync(DueTripSnapshot trip, string stage, DateTimeOffset expiresAt) =>
            TryNotifyAsync(trip.TripId, stage, () =>
                _driverDashboardRealtime.SendTripAlert(trip.DriverId, trip.TripId, stage, expiresAt));

        private async Task NotifyTripExpiredAsync(DueTripSnapshot trip, DateTimeOffset expiresAt)
        {
            try
            {
                _routeTrackingNotificationService.RemoveTripEta(trip.RouteId, trip.TripId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    "Trip {TripId} expired, ETA cleanup failed ({ErrorType}).",
                    trip.TripId, ex.GetType().Name);
            }

            await SendAlertAsync(trip, TripDeadlines.ExpiredStage, expiresAt);

            await TryNotifyAsync(trip.TripId, "driver dashboard update", () =>
                _driverDashboardRealtime.PushDashboard(trip.DriverId));

            await TryNotifyAsync(trip.TripId, "route update", () =>
                _routeTrackingNotificationService.NotifyRouteUpdated(trip.RouteId));

            await TryNotifyAsync(trip.TripId, "reverse route update", async () =>
            {
                var reverse = await _routeRepository.GetByStationsAsync(trip.ToStationId, trip.FromStationId);
                if (reverse != null)
                    await _routeTrackingNotificationService.NotifyRouteUpdated(reverse.Id);
            });
        }

        private async Task TryNotifyAsync(Guid tripId, string operation, Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    "Trip {TripId} lifecycle update saved, {Operation} failed ({ErrorType}).",
                    tripId, operation, ex.GetType().Name);
            }
        }

        public Task<ApiResponse> GetDriverHistoryAsync(Guid driverId, DriverHistoryRequest request) =>
            ReadHistoryAsync(driverId, request, null);

        public Task<ApiResponse> GetDriverHistoryForStationAsync(
            Guid driverId, Guid stationId, DriverHistoryRequest request) =>
            ReadHistoryAsync(driverId, request, stationId);

        private async Task<ApiResponse> ReadHistoryAsync(Guid driverId, DriverHistoryRequest request, Guid? stationId)
        {
            if (stationId == Guid.Empty)
                return ApiResponseFactory.Forbidden("Invalid station.");

            var todayOnly = !request.FromDate.HasValue && !request.ToDate.HasValue;
            var normalized = new DriverHistoryRequest
            {
                PageNumber = request.PageNumber,
                PageSize = request.PageSize,
                FromDate = todayOnly ? DateTime.Today : request.FromDate ?? DateTime.MinValue,
                ToDate = todayOnly ? DateTime.Today.AddDays(1) : request.ToDate ?? DateTime.MaxValue
            };

            var tripsHistory = stationId.HasValue
                ? await _tripRepository.GetDriverTripsForStationAsync(driverId, stationId.Value, normalized)
                : await _tripRepository.GetDriverTripsAsync(driverId, normalized);

            if (tripsHistory == null || !tripsHistory.Trips.Any())
                return ApiResponseFactory.NotFound(_localizer["NoTripsFoundForPeriod"]);

            var history = _mapper.Map<List<TripHistoryDTO>>(tripsHistory.Trips);

            var response = new DriverHistoryResponse(
                tripsHistory.TotalAmount,
                history,
                tripsHistory.TotalCount);

            return ApiResponseFactory.Success(_localizer["DriverTripHistoryRetrieved"], response);
        }
    }
}
