using AutoMapper;
using Hangfire;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Localization;
using SmartMicrobus.Core.Domain.Entities;
using SmartMicrobus.Core.Domain.IdentityEntities;
using SmartMicrobus.Core.DTO.Common;
using SmartMicrobus.Core.DTO.Report;
using SmartMicrobus.Core.Enums;
using SmartMicrobus.Core.Helper;
using SmartMicrobus.Core.RepositoryContracts;
using SmartMicrobus.Core.ServiceContracts.Common;
using SmartMicrobus.Core.ServiceContracts.Report;
using System.Globalization;

namespace SmartMicrobus.Core.Services.Report
{
    public class ReportService : IReportService
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly IReportRepository _reportRepository;
        private readonly IReportReasonRepository _reasonRepository;
        private readonly IMapper _mapper;
        private readonly IStringLocalizer<ReportService> _localizer;
        private readonly IBackgroundJobClient _backgroundJobClient;
        private readonly UserManager<ApplicationUser> _userManager;
        public ReportService(
            IUnitOfWork unitOfWork,
            IMapper mapper,
            IStringLocalizer<ReportService> localizer,
            IBackgroundJobClient backgroundJobClient,
            UserManager<ApplicationUser> userManager)
        {
            _unitOfWork = unitOfWork;
            _reportRepository = unitOfWork.ReportRepository;
            _reasonRepository = unitOfWork.ReportReasonRepository;
            _mapper = mapper;
            _localizer = localizer;
            _backgroundJobClient = backgroundJobClient;
            _userManager = userManager;
        }

        public async Task<ApiResponse> GetAllReportsAsync(GetReportsQuery query, Guid stationId)
        {
            if (stationId == Guid.Empty)
                return ApiResponseFactory.Forbidden("Invalid station.");

            var (items, totalCount) = await _reportRepository.GetPagedReportsForAdminAsync(query, stationId);

            var reportResponses = _mapper.Map<List<ReportResponse>>(items);

            var pagedResponse = new PagedResponse<ReportResponse>
            {
                Items = reportResponses,
                TotalCount = totalCount,
                PageNumber = query.PageNumber,
                PageSize = query.PageSize
            };

            return ApiResponseFactory.Success(_localizer["ReportsRetrieved"], pagedResponse);
        }

        public async Task<ApiResponse> GetReportByIdForAdminAsync(Guid reportId, Guid stationId)
        {
            if (stationId == Guid.Empty)
                return ApiResponseFactory.Forbidden("Invalid station.");

            var report = await _reportRepository.GetByIdWithReasonsAsync(reportId, stationId);

            if (report == null)
                return ApiResponseFactory.NotFound(_localizer["ReportNotFound"]);

            var reportResponse = _mapper.Map<ReportResponseForManager>(report);

            return ApiResponseFactory.Success(_localizer["ReportRetrieved"], reportResponse);
        }

        public async Task<ApiResponse> UpdateReportStatusAsync(Guid reportId, Guid stationId, UpdateReportStatusRequest request)
        {
            if (stationId == Guid.Empty)
                return ApiResponseFactory.Forbidden("Invalid station.");

            if (request is null || !Enum.IsDefined(request.Status))
                return ApiResponseFactory.BadRequest("Invalid report status.");

            var resolvedAt = request.Status == ReportStatus.Reviewed ? DateTimeOffset.UtcNow : (DateTimeOffset?)null;
            var updated = await _reportRepository.TryUpdateStatusForStationAsync(reportId, stationId, request.Status, resolvedAt);

            if (!updated)
                return ApiResponseFactory.NotFound(_localizer["ReportNotFound"]);

            return ApiResponseFactory.Success(_localizer["ReportUpdated"]);
        }

        public async Task<ApiResponse> CreateReportAsync(Guid passengerId, CreateReportRequest request)
        {
            var validate = ValidationHelper.ModelValidation(request);
            if (!validate.Success)
                return validate;

            var target = await _unitOfWork.MicrobusRepository.ResolveReportTargetByPlateAsync(request.PlateNumber);
            if (target.Status == ReportTargetLookupStatus.NotFound)
                return ApiResponseFactory.NotFound(
                    _localizer["Report_Invalid_Plate"]
                );

            if (target.Status != ReportTargetLookupStatus.Found ||
                !target.DriverId.HasValue ||
                !target.StationId.HasValue ||
                string.IsNullOrWhiteSpace(target.PlateNumber))
            {
                return ApiResponseFactory.BadRequest(
                    _localizer["Report_Invalid_Plate"]
                );
            }

            var recentReports = await _reportRepository.HasRecentReportAsync(passengerId, target.PlateNumber);

            if (recentReports)
                return ApiResponseFactory.Conflict(
                    _localizer["Report_Already_Submitted"]
                );

            var reasons = await _reasonRepository.GetByIdsAsync(request.ReasonIds);
            if (reasons == null || reasons.Count != request.ReasonIds.Count)
                return ApiResponseFactory.BadRequest(
                    _localizer["Report_Invalid_Reasons"]
                );

            var report = new DriverReport
            {
                Id = Guid.NewGuid(),
                StationId = target.StationId.Value,
                PassengerId = passengerId,
                DriverId = target.DriverId.Value,
                PlateNumber = target.PlateNumber,
                Description = request.Description,
                CreatedAt = DateTimeOffset.UtcNow,
                Status = ReportStatus.Pending
            };

            foreach (var reason in reasons)
            {
                report.Reasons.Add(new DriverReportReason
                {
                    Id = Guid.NewGuid(),
                    DriverReportId = report.Id,
                    ReportReasonId = reason.Id
                });
            }

            await _reportRepository.AddAsync(report);
            await _unitOfWork.CompleteAsync();
            var user = await _userManager.FindByIdAsync(passengerId.ToString());
            if (user != null && !string.IsNullOrWhiteSpace(user.PhoneNumber))
            {
                var phoneNumber = user.PhoneNumber;
                var message = _localizer["Report_Submitted_Message"].Value;
                _backgroundJobClient.Enqueue<ICustomWhatsAppService>(service =>
                    service.SendMessageAsync(phoneNumber, message));
            }

            return ApiResponseFactory.Success(
                _localizer["Report_Submitted_Success"]
            );
        }

        public async Task<ApiResponse> GetReasonsAsync()
        {
            var reasons = await _reasonRepository.GetAllAsync();
            if (reasons == null || !reasons.Any())
                return ApiResponseFactory.NotFound(
                    _localizer["Report_Reasons_Not_Found"]
                );

            var list = reasons.Select(r => new ReportReasonResponse
            {
                Id = r.Id,
                Name = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar" ? r.NameAr : r.NameEn
            }).ToList();

            return ApiResponseFactory.Success(
                _localizer["Report_Reasons_Retrieved"],
                list
            );
        }

        public async Task<ApiResponse> GetReportsAsync(Guid passengerId, GetReportsQuery query)
        {
            var (items, totalCount) = await _reportRepository.GetPagedReportsAsync(passengerId, query);

            var reportResponses = _mapper.Map<List<ReportResponse>>(items);

            var pagedResponse = new PagedResponse<ReportResponse>
            {
                Items = reportResponses,
                TotalCount = totalCount,
                PageNumber = query.PageNumber,
                PageSize = query.PageSize
            };

            return ApiResponseFactory.Success(_localizer["ReportsRetrieved"], pagedResponse);
        }

        public async Task<ApiResponse> GetReportByIdAsync(Guid passengerId, Guid reportId)
        {
            var report = await _reportRepository.GetByIdWithReasonsAsync(reportId);

            if (report == null)
                return ApiResponseFactory.NotFound(_localizer["ReportNotFound"]);

            if (report.PassengerId != passengerId)
                return ApiResponseFactory.Failure(_localizer["UnauthorizedAccessReport"], 403);

            var reportResponse = _mapper.Map<ReportResponseWithDetails>(report);

            return ApiResponseFactory.Success(_localizer["ReportRetrieved"], reportResponse);
        }

        public async Task<ApiResponse> UpdateReportAsync(Guid passengerId, Guid reportId, UpdateReportRequest request)
        {
            var validate = ValidationHelper.ModelValidation(request);
            if (!validate.Success)
                return validate;

            var report = await _reportRepository.GetByIdAsync(reportId, x => x.Reasons);

            if (report == null)
                return ApiResponseFactory.NotFound(_localizer["ReportNotFound"]);

            if (report.PassengerId != passengerId)
                return ApiResponseFactory.Failure(_localizer["UnauthorizedUpdateReport"], 403);

            if (report.Status != ReportStatus.Pending)
                return ApiResponseFactory.Conflict(_localizer["ReportUpdateOnlyPending"]);

            // A text edit must preserve the original driver even if the plate has been reassigned.
            if (!string.Equals(report.PlateNumber.Trim(), request.PlateNumber.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                var target = await _unitOfWork.MicrobusRepository.ResolveReportTargetByPlateAsync(request.PlateNumber);
                if (target.Status != ReportTargetLookupStatus.Found ||
                    !report.StationId.HasValue || target.StationId != report.StationId ||
                    !target.DriverId.HasValue || string.IsNullOrWhiteSpace(target.PlateNumber))
                    return ApiResponseFactory.BadRequest(_localizer["InvalidPlateNumber"]);

                report.PlateNumber = target.PlateNumber;
                report.DriverId = target.DriverId.Value;
            }

            var reasons = await _reasonRepository.GetByIdsAsync(request.ReasonIds);
            if (reasons == null || reasons.Count != request.ReasonIds.Count)
                return ApiResponseFactory.BadRequest(_localizer["InvalidReasons"]);

            report.Description = request.Description;
            foreach (var removed in report.Reasons.Where(r => !request.ReasonIds.Contains(r.ReportReasonId)).ToList())
                report.Reasons.Remove(removed);

            foreach (var reasonId in request.ReasonIds.Except(report.Reasons.Select(r => r.ReportReasonId)))
            {
                report.Reasons.Add(new DriverReportReason
                {
                    Id = Guid.NewGuid(),
                    DriverReportId = report.Id,
                    ReportReasonId = reasonId
                });
            }

            await _unitOfWork.CompleteAsync();
            return ApiResponseFactory.Success(_localizer["ReportUpdated"]);
        }

        public async Task<ApiResponse> DeleteReportAsync(Guid passengerId, Guid reportId)
        {
            var report = await _reportRepository.GetByIdAsync(reportId);

            if (report == null)
                return ApiResponseFactory.NotFound(_localizer["ReportNotFound"]);

            if (report.PassengerId != passengerId)
                return ApiResponseFactory.Failure(_localizer["UnauthorizedDeleteReport"], 403);

            if (report.Status != ReportStatus.Pending)
                return ApiResponseFactory.Conflict(_localizer["ReportDeleteOnlyPending"]);

            await _reportRepository.DeleteAsync(report.Id);
            await _unitOfWork.CompleteAsync();

            return ApiResponseFactory.Success(_localizer["ReportDeleted"]);
        }
    }
}
