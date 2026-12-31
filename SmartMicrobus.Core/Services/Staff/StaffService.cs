using System.Security.Claims;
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
        private readonly IAuthSessionValidator _authSessionValidator;
        private readonly TimeProvider _timeProvider;

        public StaffService(IUnitOfWork unitOfWork,
            IQueueNotificationService queueNotificationService,
            IMapper mapper,
            IQrTokenService qrTokenService,
            IStringLocalizer<StaffService> localizer,
            DriverDashboardRealtimeService dashboardRealtimeService,
            ITripService tripService,
            IRouteTrackingNotificationService routeTrackingNotificationService,
            IAuthSessionValidator authSessionValidator,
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
            _authSessionValidator = authSessionValidator;
            _timeProvider = timeProvider;
        }

        public async Task<ApiResponse> CheckInAtGateAsync(string qrCode, ClaimsPrincipal actor)
        {
            if (ValidateActor(actor, allowManager: true, out var stationId) is { } actorError)
                return actorError;

            var payload = _qrTokenService.DecryptToken(qrCode);

            if (payload == null || payload.DriverId == Guid.Empty || payload.MicrobusId == Guid.Empty)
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

                    var scan = await LockGateAsync(payload, qrCode, stationId);
                    if (scan.Gate is null)
                    {
                        failureResponse = scan.Error;
                        return;
                    }
                    var (driver, microbus, route, queue) = scan.Gate;

                    if (await _queueItemRepository.ExistsActiveByDriverIdAsync(payload.DriverId) ||
                        await _queueItemRepository.ExistsActiveByMicrobusIdAsync(payload.MicrobusId))
                    {
                        failureResponse = ApiResponseFactory.BadRequest(_localizer["Queue_Already_In_Queue"]);
                        return;
                    }

                    var startedTrips = await _tripRepository.GetStartedTripsForDriverOrMicrobusAsync(
                        payload.DriverId,
                        payload.MicrobusId);

                    if (startedTrips.Count > 1)
                    {
                        failureResponse = ApiResponseFactory.Conflict(_localizer["ActiveTripArrivalMismatch"]);
                        return;
                    }

                    Trip? arrivingTrip = null;
                    if (startedTrips.Count == 1)
                    {
                        var activeTrip = startedTrips[0];
                        if (!IsMatchingIncomingTrip(
                            activeTrip,
                            payload.DriverId,
                            payload.MicrobusId,
                            stationId,
                            route.ToStationId))
                        {
                            failureResponse = ApiResponseFactory.Conflict(_localizer["ActiveTripArrivalMismatch"]);
                            return;
                        }

                        arrivingTrip = activeTrip;
                    }

                    failureResponse = await ValidateScanAsync(actor, payload);
                    if (failureResponse is not null)
                        return;

                    var now = _timeProvider.GetUtcNow();
                    if (arrivingTrip != null)
                    {
                        var completed = await _tripRepository.TryCompleteStartedTripAsync(
                            arrivingTrip.Id,
                            payload.DriverId,
                            now,
                            TripCompletionReasons.Arrival,
                            payload.MicrobusId);

                        if (completed)
                        {
                            endedTrip = arrivingTrip;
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
                _routeTrackingNotificationService.RemoveTripEta(endedTrip.RouteId, endedTrip.Id);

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

        public async Task<ApiResponse> CheckOutAtGateAsync(string qrCode, ClaimsPrincipal actor)
        {
            if (ValidateActor(actor, allowManager: false, out var stationId) is { } actorError)
                return actorError;

            var payload = _qrTokenService.DecryptToken(qrCode);

            if (payload == null || payload.DriverId == Guid.Empty || payload.MicrobusId == Guid.Empty)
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

                    var scan = await LockGateAsync(payload, qrCode, stationId);
                    if (scan.Gate is null)
                    {
                        failureResponse = scan.Error;
                        return;
                    }
                    var (driver, microbus, route, queue) = scan.Gate;

                    var queueItem = await _queueItemRepository.GetActiveByDriverIdAsync(payload.DriverId);
                    if (queueItem == null ||
                        queueItem.DriverId != driver.Id ||
                        queueItem.LeftAt != null ||
                        (queueItem.Status != QueueStatus.Waiting && queueItem.Status != QueueStatus.YourTurn))
                    {
                        failureResponse = ApiResponseFactory.BadRequest(_localizer["Queue_Driver_Not_In_Queue"]);
                        return;
                    }

                    if (queueItem.MicrobusId != microbus.Id)
                    {
                        failureResponse = ApiResponseFactory.BadRequest(_localizer["Queue_Invalid_QR"]);
                        return;
                    }

                    if (queueItem.QueueId != queue.Id ||
                        queueItem.Queue == null ||
                        queueItem.Queue.StationId != stationId ||
                        queueItem.Queue.RouteId != route.Id)
                    {
                        failureResponse = ApiResponseFactory.BadRequest(
                            queueItem.Queue?.StationId == stationId
                                ? _localizer["InvalidRoute"]
                                : _localizer["MicrobusInvalidStartStation"]);
                        return;
                    }

                    if (await _tripRepository.ExistsStartedForDriverOrMicrobusAsync(payload.DriverId, microbus.Id))
                    {
                        failureResponse = ApiResponseFactory.Conflict(_localizer["ActiveTripAlreadyExists"]);
                        return;
                    }

                    failureResponse = await ValidateScanAsync(actor, payload);
                    if (failureResponse is not null)
                        return;

                    var now = _timeProvider.GetUtcNow();
                    if (!TripDeadlines.TryCalculate(route.DistanceKm, now, out var expectedEndAt, out var expiresAt))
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
                        StationId = stationId,
                        StartedAt = now,
                        ExpectedEndAt = expectedEndAt,
                        ExpiresAt = expiresAt,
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

        private static ApiResponse? ValidateActor(
            ClaimsPrincipal? actor,
            bool allowManager,
            out Guid stationId)
        {
            stationId = Guid.Empty;

            if (actor?.Identity?.IsAuthenticated != true)
                return ApiResponseFactory.Unauthorized();

            if (!AuthTokenHelper.TryGetRoleSet(actor, out var roles))
                return ApiResponseFactory.Unauthorized();

            var allowedRole = roles.Contains(nameof(UserRole.Staff)) ||
                (allowManager && roles.Contains(nameof(UserRole.Manager)));
            if (!allowedRole)
                return ApiResponseFactory.Forbidden();

            if (!actor.TryGetStationId(out stationId))
                return ApiResponseFactory.Forbidden();

            return null;
        }

        private sealed record GateEntry(Driver Driver, Domain.Entities.Microbus Vehicle,
            Domain.Entities.Route Route, Domain.Entities.Queue Queue);

        private async Task<(GateEntry? Gate, ApiResponse? Error)> LockGateAsync(
            MicrobusQrPayload payload, string presentedCode, Guid stationId)
        {
            // All scans lock in the same order as assignment, route changes and queue mutations.
            var driver = await _unitOfWork.DriverRepository.LockByIdAsync(payload.DriverId);
            if (driver is null)
                return (null, ApiResponseFactory.BadRequest(_localizer["Queue_Invalid_QR"]));

            var bus = await _microbusRepository.LockByIdAsync(payload.MicrobusId);
            if (bus is null)
                return (null, ApiResponseFactory.NotFound(_localizer["Queue_Microbus_Not_Found"]));

            // The code identifies the assigned line. The acting station decides the direction.
            if (!bus.IsActive || bus.DriverId != driver.Id || bus.RouteId != payload.RouteId ||
                bus.StationId is null || bus.StationId == Guid.Empty || bus.StationId != driver.StationId ||
                !string.Equals(bus.PlateNumber, payload.PlateNumber, StringComparison.Ordinal) ||
                !string.Equals(bus.QrCode, presentedCode, StringComparison.Ordinal))
                return (null, ApiResponseFactory.BadRequest(_localizer["Queue_Invalid_QR"]));

            var assigned = await _routeRepository.GetByIdAsync(bus.RouteId);
            if (assigned is null || assigned.FromStationId == assigned.ToStationId)
                return (null, ApiResponseFactory.BadRequest(_localizer["InvalidRoute"]));

            if (stationId != assigned.FromStationId && stationId != assigned.ToStationId)
                return (null, ApiResponseFactory.BadRequest(_localizer["MicrobusInvalidStartStation"]));

            var opposite = stationId == assigned.FromStationId ? assigned.ToStationId : assigned.FromStationId;
            var route = await _routeRepository.LockByStationsAsync(stationId, opposite);
            if (route is null)
                return (null, ApiResponseFactory.BadRequest(_localizer["InvalidRoute"]));
            if (route.FromStation is null || route.ToStation is null)
                return (null, ApiResponseFactory.NotFound(_localizer["StationsNotFound"]));

            var queue = await _queueRepository.LockByStationAndRouteAsync(stationId, route.Id);
            if (queue is null)
                return (null, ApiResponseFactory.BadRequest(_localizer["Queue_Not_Found"]));

            return (new GateEntry(driver, bus, route, queue), null);
        }

        private async Task<ApiResponse?> ValidateScanAsync(ClaimsPrincipal actor, MicrobusQrPayload payload)
        {
            // Recheck both accounts and expiry after lock waits, immediately before changing state.
            if (!await _authSessionValidator.IsValidAsync(actor))
                return ApiResponseFactory.Unauthorized();
            var account = await _unitOfWork.UserRepository.GetAuthSessionSnapshotAsync(payload.DriverId);
            var now = _timeProvider.GetUtcNow();
            if (payload.ExpiresAt <= now.UtcDateTime || account is null ||
                !account.HasRole(nameof(UserRole.Driver)) || !account.IsAccountEligible(now))
                return ApiResponseFactory.BadRequest(_localizer["Queue_Invalid_QR"]);

            return null;
        }

        private static bool IsMatchingIncomingTrip(
            Trip activeTrip,
            Guid driverId,
            Guid microbusId,
            Guid arrivalStationId,
            Guid expectedDepartureStationId)
        {
            return activeTrip.DriverId == driverId &&
                activeTrip.MicrobusId == microbusId &&
                activeTrip.Route != null &&
                activeTrip.StationId == expectedDepartureStationId &&
                activeTrip.Route.FromStationId == expectedDepartureStationId &&
                activeTrip.Route.ToStationId == arrivalStationId;
        }
    }
}
