using AutoMapper;
using Hangfire.Console;
using Hangfire.Server;
using Microsoft.Extensions.Localization;
using SmartMicrobus.Core.Domain.Entities;
using SmartMicrobus.Core.DTO.Common;
using SmartMicrobus.Core.DTO.Driver;
using SmartMicrobus.Core.DTO.Queue;
using SmartMicrobus.Core.DTO.Trip;
using SmartMicrobus.Core.Enums;
using SmartMicrobus.Core.Helper;
using SmartMicrobus.Core.RepositoryContracts;
using SmartMicrobus.Core.Resources;
using SmartMicrobus.Core.Resources.Services.Drivers;
using SmartMicrobus.Core.ServiceContracts.Drivers;
using SmartMicrobus.Core.ServiceContracts.Notification;
using SmartMicrobus.Core.ServiceContracts.Route;

namespace SmartMicrobus.Core.Services.Drivers
{
    public class DriverService : IDriverService
    {
        private readonly IMapper _mapper;
        private readonly IQueueItemRepository _queueItemRepository;
        private readonly ITripRepository _tripRepository;
        private readonly IUnitOfWork _unitOfWork;
        private readonly IStringLocalizer<DriverService> _localizer;
        private readonly IDriverRepository _driverRepository;
        private readonly IRouteTrackingNotificationService _routeTrackingNotificationService;
        private readonly IQueueNotificationService _queueNotificationService;
        private readonly IDashboardNotificationService _dashboardNotificationService;
        public DriverService(
            IUnitOfWork unitOfWork,
            IMapper mapper,
            IStringLocalizer<DriverService> localizer,
            IRouteTrackingNotificationService routeTrackingNotificationService,
            IQueueNotificationService queueNotificationService,
            IDashboardNotificationService dashboardNotificationService)
        {
            _queueItemRepository = unitOfWork.QueueItemRepository;
            _tripRepository = unitOfWork.TripRepository;
            _mapper = mapper;
            _unitOfWork = unitOfWork;
            _localizer = localizer;
            _driverRepository = unitOfWork.DriverRepository;
            _routeTrackingNotificationService = routeTrackingNotificationService;
            _queueNotificationService = queueNotificationService;
            _dashboardNotificationService = dashboardNotificationService;
        }


        public async Task<ApiResponseWithData<DriverDashboardDTO>> GetDashboardAsync(Guid driverId)
        {
            var activeTrip = await _tripRepository.GetActiveTripAsync(driverId);

            if (activeTrip != null)
            {
                var tripDto = _mapper.Map<TripDashboardDTO>(activeTrip);

                var dashboard = new DriverDashboardDTO
                {
                    DriverId = driverId,
                    Status = DriverDashboardStatus.OnTrip.ToString(),
                    Trip = tripDto
                };

                return ApiResponseFactory.Success(_localizer["DriverOnTrip"], dashboard);
            }

            var queueItem = await _queueItemRepository.GetActiveByDriverIdAsync(driverId);

            if (queueItem == null)
            {
                return ApiResponseFactory.Success(_localizer["DriverAvailable"],
                    new DriverDashboardDTO
                    {
                        DriverId = driverId,
                        Status = DriverDashboardStatus.Available.ToString()
                    });
            }

            var driversBefore =
                await _queueItemRepository.CountDriversBeforeAsync(queueItem.QueueId, queueItem.Sequence);

            var totalDrivers =
                await _queueItemRepository.CountActiveAsync(queueItem.QueueId);

            var queueDto = _mapper.Map<QueueDashboardDTO>(queueItem);
            queueDto.DriversBefore = driversBefore;
            queueDto.Position = driversBefore + 1;
            queueDto.TotalDrivers = totalDrivers;

            var dashboardResult = new DriverDashboardDTO
            {
                DriverId = driverId,
                Status = DriverDashboardStatus.InQueue.ToString(),
                Queue = queueDto
            };

            return ApiResponseFactory.Success(_localizer["DriverInQueue"], dashboardResult);
        }


        public async Task<ApiResponseWithData<int>> GetDriversBeforeMeAsync(Guid driverId)
        {
            var queueItem = await _queueItemRepository.GetActiveByDriverIdAsync(driverId);

            if (queueItem == null)
                return ApiResponseFactory.NotFound<int>(_localizer["DriverNotInQueue"]);

            var count = await _queueItemRepository
                .CountDriversBeforeAsync(queueItem.QueueId, queueItem.Sequence);

            return ApiResponseFactory.Success(_localizer["DriversCountRetrieved"], count);
        }
        public async Task<ApiResponseWithData<IEnumerable<QueueItemResponse>>> GetMyQueueAsync(Guid driverId)
        {
            var queueItem = await _queueItemRepository.GetActiveByDriverIdAsync(driverId);

            if (queueItem == null)
                return ApiResponseFactory.NotFound<IEnumerable<QueueItemResponse>>(_localizer["DriverNotInQueue"]);

            var items = await _queueItemRepository.GetActiveQueueItemsAsync(queueItem.QueueId);

            var result = _mapper.Map<List<QueueItemResponse>>(items);
            for (int i = 0; i < result.Count; i++)
            {
                result[i].Position = i + 1;
            }

            return ApiResponseFactory.Success<IEnumerable<QueueItemResponse>>(_localizer["QueueRetrievedSuccessfully"], result);
        }

        public async Task<ApiResponse> SkipAsync(Guid driverId)
        {
            if (driverId == Guid.Empty)
                return ApiResponseFactory.NotFound(_localizer["DriverNotInQueue"]);

            ApiResponse? failureResponse = null;
            Guid committedQueueId = Guid.Empty;
            Guid committedRouteId = Guid.Empty;

            await _unitOfWork.ExecuteInTransactionAsync(async () =>
            {
                _unitOfWork.ClearTracker();

                var driver = await _driverRepository.LockByIdAsync(driverId);
                if (driver == null)
                {
                    failureResponse = ApiResponseFactory.NotFound(_localizer["DriverNotInQueue"]);
                    return;
                }

                var activeRef = await _queueItemRepository.GetActiveReferenceByDriverIdAsync(driverId);
                if (activeRef == null)
                {
                    failureResponse = ApiResponseFactory.NotFound(_localizer["DriverNotInQueue"]);
                    return;
                }

                await _unitOfWork.MicrobusRepository.LockByIdAsync(activeRef.Value.MicrobusId);

                var queue = await _unitOfWork.QueueRepository.LockByIdAsync(activeRef.Value.QueueId);
                if (queue == null)
                {
                    failureResponse = ApiResponseFactory.NotFound(_localizer["DriverNotInQueue"]);
                    return;
                }

                var queueItem = await _queueItemRepository.GetActiveByDriverIdAsync(driverId);
                if (queueItem == null || queueItem.QueueId != queue.Id)
                {
                    failureResponse = ApiResponseFactory.NotFound(_localizer["DriverNotInQueue"]);
                    return;
                }

                queueItem.Status = QueueStatus.Skipped;
                queueItem.LeftAt = DateTimeOffset.UtcNow;

                committedQueueId = queue.Id;
                committedRouteId = queue.RouteId;
            });

            if (failureResponse != null)
                return failureResponse;

            await _queueNotificationService.NotifyDriverRemoved(committedQueueId, driverId);
            var dashboard = await GetDashboardAsync(driverId);
            if (dashboard.Data != null)
                await _dashboardNotificationService.SendDashboard(driverId, dashboard.Data);

            await _routeTrackingNotificationService.NotifyRouteUpdated(committedRouteId);

            return ApiResponseFactory.Success(_localizer["QueueSkipped"]);
        }

        public async Task ResetDailyQueueAsync(PerformContext? context = null)
        {
            var queueIds = await _unitOfWork.QueueRepository.GetAllIdsAsync();
            var resetCount = 0;

            foreach (var queueId in queueIds)
            {
                await _unitOfWork.ExecuteInTransactionAsync(async () =>
                {
                    _unitOfWork.ClearTracker();

                    var queue = await _unitOfWork.QueueRepository.LockByIdAsync(queueId);
                    if (queue == null)
                        return;

                    if (!await _queueItemRepository.HasActiveItemsAsync(queue.Id) && queue.NextSequence != 1)
                    {
                        queue.NextSequence = 1;
                        resetCount++;
                    }
                });
            }

            context?.WriteLine($"Reset sequence counters for {resetCount} empty queues.");
        }

        

        public async Task<ApiResponse> GetDriverByPlateNumber(string plateNumber)
        {
            var driver = await _driverRepository.GetDriverByPlateNumber(plateNumber);
            if (driver == null)
                return ApiResponseFactory.NotFound(_localizer["Driver_Not_Found_By_Plate"]);
            var driverInfo = _mapper.Map<DriverResponse>(driver);
            return ApiResponseFactory.Success(_localizer["Driver_Fetch_Success"], driverInfo);
        }
        public async Task<ApiResponseWithData<DriverResponse>> GetDriverByLicenseAsync(string licenseNumber)
        {
            var driver = await _driverRepository.GetDriverByLicense(licenseNumber);
            if (driver == null)
                return ApiResponseFactory.NotFound<DriverResponse>(_localizer["Driver_Not_Found_By_License"]);

            var driverInfo = _mapper.Map<DriverResponse>(driver);
            return ApiResponseFactory.Success(_localizer["Driver_Fetch_Success"], driverInfo);
        }

        public async Task<ApiResponseWithData<DriverResponse>> GetDriverByIdAsync(Guid driverId)
        {
            var driver = await _driverRepository.GetByIdAsync(driverId,
                d => d.ApplicationUser,
                d => d.Microbus!,
                d => d.Microbus!.Route);
            if (driver == null)
                return ApiResponseFactory.NotFound<DriverResponse>(_localizer["Driver_Not_Found_By_Id"]);

            var driverInfo = _mapper.Map<DriverResponse>(driver);
            return ApiResponseFactory.Success(_localizer["Driver_Fetch_Success"], driverInfo);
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

            return ApiResponseFactory.Success(_localizer["Driver_Fetch_Success"], response);
        }
    }
}
