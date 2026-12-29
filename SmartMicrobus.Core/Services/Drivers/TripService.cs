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

            _routeTrackingNotificationService.RemoveDriverEta(trip.RouteId, actorId);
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
            if (await _tripRepository.TryMarkOverdueIfStartedAsync(tripId, _timeProvider.GetUtcNow()))
                _logger.LogWarning("Flagged trip {TripId} as overdue.", tripId);
        }

        public async Task ReconcileTripSchedulesAsync()
        {
            var now = _timeProvider.GetUtcNow();
            var marked = await _tripRepository.MarkDueStartedTripsOverdueAsync(now);
            if (marked > 0)
                _logger.LogWarning("Flagged {Count} overdue trips during reconciliation.", marked);

            var missingSchedules = await _tripRepository.GetStartedTripsMissingScheduleAsync(now);
            foreach (var (tripId, expectedEndAt) in missingSchedules)
            {
                if (expectedEndAt <= _timeProvider.GetUtcNow())
                    await MarkTripOverdueIfStartedAsync(tripId);
                else
                    await ScheduleOverdueCheckAsync(tripId, expectedEndAt);
            }
        }

        public async Task<ApiResponse> GetDriverHistoryAsync(Guid driverId, DriverHistoryRequest request)
        {
            if (!request.FromDate.HasValue && !request.ToDate.HasValue)
            {
                request.FromDate = DateTime.Today;
                request.ToDate = DateTime.Today.AddDays(1);
            }
            else
            {
                request.FromDate = request.FromDate ?? DateTime.MinValue;
                request.ToDate = request.ToDate ?? DateTime.MaxValue;
            }

            var tripsHistory = await _tripRepository.GetDriverTripsAsync(driverId, request);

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
