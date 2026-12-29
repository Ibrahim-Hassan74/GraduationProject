using AutoMapper;
using Microsoft.Extensions.Localization;
using SmartMicrobus.Core.Domain.Entities;
using SmartMicrobus.Core.DTO.Common;
using SmartMicrobus.Core.DTO.Queue;
using SmartMicrobus.Core.Enums;
using SmartMicrobus.Core.Helper;
using SmartMicrobus.Core.RepositoryContracts;
using SmartMicrobus.Core.ServiceContracts.Common;
using SmartMicrobus.Core.ServiceContracts.Driver;
using SmartMicrobus.Core.ServiceContracts.Notification;
using SmartMicrobus.Core.ServiceContracts.Route;
using SmartMicrobus.Core.ServiceContracts.Staff;
using SmartMicrobus.Core.Services.Common;

namespace SmartMicrobus.Core.Services.Staff
{
    public class StaffService : IStaffService
    {
        private const double MinBusSpeedKmPerHour = 30;

        private readonly IUnitOfWork _unitOfWork;
        private readonly IMicrobusRepository _microbusRepository;
        private readonly IQueueRepository _queueRepository;
        private readonly IQueueItemRepository _queueItemRepository;
        private readonly IQueueNotificationService _queueNotificationService;
        private readonly IMapper _mapper;
        private readonly IQrTokenService _qrTokenService;
        private readonly ITripRepository _tripRepository;
        private readonly IRouteRepository _routeRepository;
        private readonly IStringLocalizer<StaffService> _localizer;
        private readonly DriverDashboardRealtimeService _dashboardRealtimeService;
        private readonly ITripService _tripService;
        private readonly IRouteTrackingNotificationService _routeTrackingNotificationService;
        private readonly TimeProvider _timeProvider;

        public StaffService(IUnitOfWork unitOfWork,
            IQueueNotificationService queueNotificationService,
            IMapper mapper,
            IQrTokenService qrTokenService,
            IStringLocalizer<StaffService> localizer,
            DriverDashboardRealtimeService dashboardRealtimeService,
            ITripService tripService,
            IRouteTrackingNotificationService routeTrackingNotificationService,
            TimeProvider timeProvider)
        {
            _unitOfWork = unitOfWork;
            _microbusRepository = _unitOfWork.MicrobusRepository;
            _queueRepository = _unitOfWork.QueueRepository;
            _queueItemRepository = _unitOfWork.QueueItemRepository;
            _queueNotificationService = queueNotificationService;
            _mapper = mapper;
            _qrTokenService = qrTokenService;
            _tripRepository = _unitOfWork.TripRepository;
            _routeRepository = _unitOfWork.RouteRepository;
            _localizer = localizer;
            _dashboardRealtimeService = dashboardRealtimeService;
            _tripService = tripService;
            _routeTrackingNotificationService = routeTrackingNotificationService;
            _timeProvider = timeProvider;
        }

        public async Task<ApiResponse> CheckInAtGateAsync(string qrCode, Guid stationId)
        {
            var payload = _qrTokenService.DecryptToken(qrCode);

            if (payload == null)
                return ApiResponseFactory.BadRequest(_localizer["Queue_Invalid_QR"]);

            ApiResponse? failureResponse = null;
            Guid committedQueueId = Guid.Empty;
            Guid committedRouteId = Guid.Empty;
            Guid committedFromStationId = Guid.Empty;
            Guid committedToStationId = Guid.Empty;
            Trip? endedTrip = null;
            QueueItemResponse? queueResponse = null;

            try
            {
                await _unitOfWork.ExecuteInTransactionAsync(async () =>
                {
                    _unitOfWork.ClearTracker();
                    failureResponse = null;
                    endedTrip = null;
                    queueResponse = null;

                    var driver = await _unitOfWork.DriverRepository.LockByIdAsync(payload.DriverId);
                    if (driver == null)
                    {
                        failureResponse = ApiResponseFactory.BadRequest(_localizer["Queue_Invalid_QR"]);
                        return;
                    }

                    var microbus = await _microbusRepository.LockByIdAsync(payload.MicrobusId);
                    if (microbus == null)
                    {
                        failureResponse = ApiResponseFactory.NotFound(_localizer["Queue_Microbus_Not_Found"]);
                        return;
                    }

                    var baseRoute = await _routeRepository.GetByIdAsync(payload.RouteId);
                    if (baseRoute == null)
                    {
                        failureResponse = ApiResponseFactory.BadRequest(_localizer["InvalidRoute"]);
                        return;
                    }

                    Guid destinationStationId;
                    if (baseRoute.FromStationId == stationId)
                        destinationStationId = baseRoute.ToStationId;
                    else if (baseRoute.ToStationId == stationId)
                        destinationStationId = baseRoute.FromStationId;
                    else
                    {
                        failureResponse = ApiResponseFactory.BadRequest(_localizer["MicrobusInvalidStartStation"]);
                        return;
                    }

                    var route = await _routeRepository.GetByStationsAsync(stationId, destinationStationId);
                    // Match deletion's route → queue lock order before taking any queue index locks.
                    if (route == null || await _routeRepository.LockByIdAsync(route.Id) == null)
                    {
                        failureResponse = ApiResponseFactory.BadRequest(_localizer["InvalidRoute"]);
                        return;
                    }

                    var queue = await _queueRepository.LockByStationAndRouteAsync(stationId, route.Id);
                    if (queue == null)
                    {
                        failureResponse = ApiResponseFactory.BadRequest(_localizer["Queue_Not_Found"]);
                        return;
                    }

                    if (await _queueItemRepository.ExistsActiveByDriverIdAsync(payload.DriverId) ||
                        await _queueItemRepository.ExistsActiveByMicrobusIdAsync(payload.MicrobusId))
                    {
                        failureResponse = ApiResponseFactory.BadRequest(_localizer["Queue_Already_In_Queue"]);
                        return;
                    }

                    var now = _timeProvider.GetUtcNow();

                    var startedTrips = await _tripRepository.GetStartedTripsForDriverOrMicrobusAsync(
                        payload.DriverId,
                        payload.MicrobusId);

                    if (startedTrips.Count > 1)
                    {
                        failureResponse = ApiResponseFactory.Conflict(_localizer["ActiveTripArrivalMismatch"]);
                        return;
                    }

                    if (startedTrips.Count == 1)
                    {
                        var activeTrip = startedTrips[0];
                        if (activeTrip.DriverId != payload.DriverId ||
                            activeTrip.MicrobusId != payload.MicrobusId ||
                            activeTrip.Route == null ||
                            activeTrip.Route.ToStationId != stationId)
                        {
                            failureResponse = ApiResponseFactory.Conflict(_localizer["ActiveTripArrivalMismatch"]);
                            return;
                        }

                        var completed = await _tripRepository.TryCompleteStartedTripAsync(
                            activeTrip.Id,
                            payload.DriverId,
                            now,
                            TripCompletionReasons.Arrival,
                            payload.MicrobusId);

                        if (completed)
                        {
                            endedTrip = activeTrip;
                        }
                        else if (await _tripRepository.ExistsStartedForDriverOrMicrobusAsync(payload.DriverId, payload.MicrobusId))
                        {
                            failureResponse = ApiResponseFactory.Conflict(_localizer["ActiveTripArrivalMismatch"]);
                            return;
                        }
                    }

                    var activeCount = await _queueItemRepository.CountActiveAsync(queue.Id);
                    var sequence = queue.NextSequence;
                    queue.NextSequence = checked(sequence + 1);

                    var item = new QueueItem
                    {
                        Id = Guid.NewGuid(),
                        QueueId = queue.Id,
                        DriverId = payload.DriverId,
                        MicrobusId = payload.MicrobusId,
                        Sequence = sequence,
                        Status = QueueStatus.Waiting,
                        JoinedAt = now,
                        LeftAt = null
                    };

                    await _queueItemRepository.AddAsync(item);

                    committedQueueId = queue.Id;
                    committedRouteId = route.Id;
                    committedFromStationId = route.FromStationId;
                    committedToStationId = route.ToStationId;

                    queueResponse = _mapper.Map<QueueItemResponse>(item);
                    queueResponse.DriverName = driver.ApplicationUser?.DisplayName ?? string.Empty;
                    queueResponse.PlateNumber = microbus.PlateNumber;
                    queueResponse.Position = activeCount + 1;
                });
            }
            catch (Exception ex) when (_unitOfWork.IsUniqueConstraintViolation(ex))
            {
                return ApiResponseFactory.BadRequest(_localizer["Queue_Already_In_Queue"]);
            }

            if (failureResponse != null)
                return failureResponse;

            if (endedTrip != null)
                _routeTrackingNotificationService.RemoveDriverEta(endedTrip.RouteId, payload.DriverId);

            await _dashboardRealtimeService.PushDashboard(payload.DriverId);
            await _queueNotificationService.NotifyDriverAdded(committedQueueId, queueResponse!);

            var routesToNotify = new HashSet<Guid> { committedRouteId };

            var reverseRoute = await _routeRepository.GetByStationsAsync(committedToStationId, committedFromStationId);
            if (reverseRoute != null)
                routesToNotify.Add(reverseRoute.Id);

            if (endedTrip != null)
            {
                routesToNotify.Add(endedTrip.RouteId);

                if (endedTrip.RouteId != reverseRoute?.Id)
                {
                    var endedTripReverseRoute = await _routeRepository.GetByStationsAsync(
                        endedTrip.Route.ToStationId, endedTrip.Route.FromStationId);
                    if (endedTripReverseRoute != null)
                        routesToNotify.Add(endedTripReverseRoute.Id);
                }
            }

            foreach (var routeIdToNotify in routesToNotify)
            {
                await _routeTrackingNotificationService.NotifyRouteUpdated(routeIdToNotify);
            }

            return ApiResponseFactory.Success(_localizer["Queue_Scan_Success"]);
        }

        public async Task<ApiResponse> CheckOutAtGateAsync(string qrCode)
        {
            var payload = _qrTokenService.DecryptToken(qrCode);

            if (payload == null)
                return ApiResponseFactory.BadRequest(_localizer["Queue_Invalid_QR"]);

            ApiResponse? failureResponse = null;
            Guid committedTripId = Guid.Empty;
            DateTimeOffset committedExpectedEndAt = default;
            Guid committedQueueId = Guid.Empty;
            Guid committedRouteId = Guid.Empty;
            Guid committedFromStationId = Guid.Empty;
            Guid committedToStationId = Guid.Empty;

            try
            {
                await _unitOfWork.ExecuteInTransactionAsync(async () =>
                {
                    _unitOfWork.ClearTracker();
                    failureResponse = null;

                    var driver = await _unitOfWork.DriverRepository.LockByIdAsync(payload.DriverId);
                    if (driver == null)
                    {
                        failureResponse = ApiResponseFactory.BadRequest(_localizer["Queue_Driver_Not_In_Queue"]);
                        return;
                    }

                    var activeRef = await _queueItemRepository.GetActiveReferenceByDriverIdAsync(payload.DriverId);
                    if (activeRef == null)
                    {
                        failureResponse = ApiResponseFactory.BadRequest(_localizer["Queue_Driver_Not_In_Queue"]);
                        return;
                    }

                    if (activeRef.Value.MicrobusId != payload.MicrobusId)
                    {
                        failureResponse = ApiResponseFactory.BadRequest(_localizer["Queue_Invalid_QR"]);
                        return;
                    }

                    var microbus = await _microbusRepository.LockByIdAsync(activeRef.Value.MicrobusId);
                    if (microbus == null)
                    {
                        failureResponse = ApiResponseFactory.NotFound(_localizer["Queue_Microbus_Not_Found"]);
                        return;
                    }

                    var queue = await _queueRepository.LockByIdAsync(activeRef.Value.QueueId);
                    if (queue == null)
                    {
                        failureResponse = ApiResponseFactory.BadRequest(_localizer["Queue_Not_Found"]);
                        return;
                    }

                    var queueItem = await _queueItemRepository.GetActiveByDriverIdAsync(payload.DriverId);
                    if (queueItem == null || queueItem.QueueId != queue.Id || queueItem.MicrobusId != microbus.Id)
                    {
                        failureResponse = ApiResponseFactory.BadRequest(_localizer["Queue_Driver_Not_In_Queue"]);
                        return;
                    }

                    var route = await _routeRepository.GetByIdAsync(queue.RouteId, r => r.FromStation, r => r.ToStation);
                    if (route == null)
                    {
                        failureResponse = ApiResponseFactory.BadRequest(_localizer["RouteNotFound"]);
                        return;
                    }

                    if (route.FromStation == null || route.ToStation == null)
                    {
                        failureResponse = ApiResponseFactory.NotFound(_localizer["StationsNotFound"]);
                        return;
                    }

                    if (await _tripRepository.ExistsStartedForDriverOrMicrobusAsync(payload.DriverId, microbus.Id))
                    {
                        failureResponse = ApiResponseFactory.Conflict(_localizer["ActiveTripAlreadyExists"]);
                        return;
                    }

                    var now = _timeProvider.GetUtcNow();
                    if (!TryCalculateExpectedEndAt(route.DistanceKm, now, out var expectedEndAt))
                    {
                        failureResponse = ApiResponseFactory.BadRequest(_localizer["InvalidRoute"]);
                        return;
                    }

                    var trip = new Trip
                    {
                        Id = Guid.NewGuid(),
                        DriverId = payload.DriverId,
                        MicrobusId = queueItem.MicrobusId,
                        RouteId = route.Id,
                        StationId = route.FromStationId,
                        StartedAt = now,
                        ExpectedEndAt = expectedEndAt,
                        Status = TripStatus.Started,
                        PassengerCount = microbus.PassengerCount,
                        TotalAmount = microbus.PassengerCount * route.Price,
                        DistanceKm = route.DistanceKm,
                        StartLat = route.FromStation.Latitude,
                        StartLng = route.FromStation.Longitude,
                        EndLat = route.ToStation.Latitude,
                        EndLng = route.ToStation.Longitude,
                    };

                    await _tripRepository.AddAsync(trip);

                    queueItem.Status = QueueStatus.InTrip;
                    queueItem.LeftAt = now;

                    committedTripId = trip.Id;
                    committedExpectedEndAt = expectedEndAt;
                    committedQueueId = queue.Id;
                    committedRouteId = route.Id;
                    committedFromStationId = route.FromStationId;
                    committedToStationId = route.ToStationId;
                });
            }
            catch (Exception ex) when (_unitOfWork.IsUniqueConstraintViolation(ex))
            {
                return ApiResponseFactory.Conflict(_localizer["ActiveTripAlreadyExists"]);
            }

            if (failureResponse != null)
                return failureResponse;

            await _tripService.ScheduleOverdueCheckAsync(committedTripId, committedExpectedEndAt);

            await _dashboardRealtimeService.PushDashboard(payload.DriverId);
            await _queueNotificationService.NotifyDriverRemoved(committedQueueId, payload.DriverId);
            await _routeTrackingNotificationService.NotifyRouteUpdated(committedRouteId);

            var reverseRoute = await _routeRepository.GetByStationsAsync(committedToStationId, committedFromStationId);
            if (reverseRoute != null)
                await _routeTrackingNotificationService.NotifyRouteUpdated(reverseRoute.Id);

            return ApiResponseFactory.Success(_localizer["Queue_Scan_Success"]);
        }

        private static bool TryCalculateExpectedEndAt(
            double distanceKm,
            DateTimeOffset startedAt,
            out DateTimeOffset expectedEndAt)
        {
            expectedEndAt = default;
            if (!double.IsFinite(distanceKm) || distanceKm < 0)
                return false;

            var estimatedHours = distanceKm / MinBusSpeedKmPerHour;
            if (estimatedHours >= (DateTimeOffset.MaxValue - startedAt).TotalHours)
                return false;

            var duration = TimeSpan.FromHours(estimatedHours);
            if (duration < TimeSpan.Zero || duration > DateTimeOffset.MaxValue - startedAt)
                return false;

            expectedEndAt = startedAt.Add(duration);
            return true;
        }
    }
}
