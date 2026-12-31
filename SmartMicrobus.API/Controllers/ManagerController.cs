using Azure.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SmartMicrobus.Core.DTO.Common;
using SmartMicrobus.Core.DTO.Driver;
using SmartMicrobus.Core.DTO.Microbus;
using SmartMicrobus.Core.DTO.Report;
using SmartMicrobus.Core.DTO.Staff;
using SmartMicrobus.Core.DTO.Station;
using SmartMicrobus.Core.ServiceContracts.Manager;
using SmartMicrobus.Core.ServiceContracts.Staff;
using SmartMicrobus.Core.Enums;
using SmartMicrobus.Core.Helper;
using SmartMicrobus.Core.ServiceContracts.Driver;
using SmartMicrobus.Core.DTO.Trip;
using System.Security.Claims;

namespace SmartMicrobus.API.Controllers
{
    [Authorize(Roles = nameof(UserRole.Manager))]
    public class ManagerController(IManagerService managerService, IStaffService staffService, ITripService tripService,
        ITripReviewService tripReviews) : CustomControllerBase
    {
        /// <summary>Lists overdue and expired trips at the manager's departure station, 50 per page.</summary>
        [HttpGet("trips/overdue")]
        public async Task<IActionResult> OverdueTrips([FromQuery] int page = 1) =>
            GetReviewer() is { } manager
                ? ToActionResult(await tripReviews.ListAsync(manager, page))
                : Forbid();

        /// <summary>Extends an overdue trip once by 1 to 120 minutes.</summary>
        [HttpPost("trips/{tripId:guid}/extend")]
        public Task<IActionResult> ExtendTrip(Guid tripId, [FromBody] TripReviewRequest request) =>
            ReviewTrip(tripId, TripReviewAction.Extend, request);

        /// <summary>Verifies completion so the trip counts toward earnings.</summary>
        [HttpPost("trips/{tripId:guid}/confirm")]
        public Task<IActionResult> ConfirmTrip(Guid tripId, [FromBody] TripReviewRequest request) =>
            ReviewTrip(tripId, TripReviewAction.Confirm, request);

        /// <summary>Closes an interrupted trip without counting it as completed.</summary>
        [HttpPost("trips/{tripId:guid}/cancel")]
        public Task<IActionResult> CancelTrip(Guid tripId, [FromBody] TripReviewRequest request) =>
            ReviewTrip(tripId, TripReviewAction.Cancel, request);

        private async Task<IActionResult> ReviewTrip(Guid tripId, TripReviewAction action, TripReviewRequest request) =>
            GetReviewer() is { } manager
                ? ToActionResult(await tripReviews.ReviewAsync(manager, tripId, action, request))
                : Forbid();

        private ReviewingManager? GetReviewer()
        {
            if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) || id == Guid.Empty)
                return null;
            return User.TryGetStationId(out var stationId) ? new ReviewingManager(id, stationId) : null;
        }

        [HttpPost]
        [Route("add-driver")]
        public async Task<IActionResult> AddDriver([FromBody] DriverAddRequest driverAddRequest)
        {
            if (!User.TryGetStationId(out var stationId))
                return Forbid();

            if (driverAddRequest == null)
                return BadRequest("driver data cannot be empty");

            var result = await managerService.AddDriverAsync(driverAddRequest, stationId);

            if (result is null)
                return BadRequest("failed to add driver");

            return ToActionResult(result);
        }

        [HttpPost]
        [Route("add-microbus")]
        public async Task<IActionResult> AddMicrobus([FromBody] MicrobusAddRequest microbusAddRequest)
        {
            if (!User.TryGetStationId(out var stationId))
                return Forbid();

            if (microbusAddRequest == null)
                return BadRequest("microbus data cannot be empty");

            var result = await managerService.AddMicrobusAsync(microbusAddRequest, stationId);

            if (result is null)
                return BadRequest("failed to add microbus");

            return ToActionResult(result);
        }

        [HttpPut]
        [Route("update-microbus/{microbusId}")]
        public async Task<IActionResult> UpdateMicrobus([FromRoute] Guid microbusId, [FromBody] MicrobusUpdateRequest microbusUpdateRequest)
        {
            if (!User.TryGetStationId(out var stationId))
                return Forbid();

            if (microbusUpdateRequest == null)
                return BadRequest("microbus data cannot be empty");

            var result = await managerService.UpdateMicrobusAsync(microbusId, microbusUpdateRequest, stationId);

            return ToActionResult(result);
        }

        [HttpDelete]
        [Route("delete-microbus/{microbusId}")]
        public async Task<IActionResult> DeleteMicrobus([FromRoute] Guid microbusId)
        {
            if (!User.TryGetStationId(out var stationId))
                return Forbid();

            var result = await managerService.DeleteMicrobusAsync(microbusId, stationId);

            return ToActionResult(result);
        }

        [HttpPost]
        [Route("assign-driver-microbus")]
        public async Task<IActionResult> AssignDriverToMicrobus([FromBody] DriverAssignRequest driverAssignRequest)
        {
            if (!User.TryGetStationId(out var stationId))
                return Forbid();

            if (driverAssignRequest == null)
                return BadRequest("assignment data cannot be empty");

            var result = await managerService.AssignDriverToMicrobusAsync(driverAssignRequest, stationId);

            if (result is null)
                return BadRequest("failed to assign driver");

            return ToActionResult(result);
        }
        [HttpGet("dashboard/overview")]
        public async Task<IActionResult> GetDashboard()
        {
            if (!User.TryGetStationId(out var stationId))
                return Forbid();

            var result = await managerService.GetStationDashboardAsync(stationId);

            if (!result.Success)
                return ToActionResult(result);

            var response = result as ApiResponseWithData<StationDashboardDTO>;

            return Ok(response?.Data);
        }

        [HttpGet]
        [Route("export-station-data")]
        public async Task<IActionResult> ExportStationData([FromQuery] DateTimeOffset startDate, [FromQuery] DateTimeOffset endDate)
        {
            if (!User.TryGetStationId(out var stationId))
                return Forbid();

            var response = await managerService.ExportStationDataExcelAsync(stationId, startDate, endDate);

            if (!response.Success)
            {
                return ToActionResult(response);
            }

            var fileName = $"StationData_{startDate:yyyyMMdd}_{endDate:yyyyMMdd}.xlsx";
            return File(response.Data!, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
        }
        [HttpPost("check-in")]
        public async Task<IActionResult> CheckInAtGate([FromBody] CheckInRequest request)
        {
            if (!User.TryGetStationId(out var stationId))
                return Forbid();

            var response = await staffService.CheckInAtGateAsync(request.QrCode, stationId);
            return ToActionResult(response);
        }



        [HttpGet]
        [Route("export-station-drivers")]
        public async Task<IActionResult> ExportStationDrivers()
        {
            if (!User.TryGetStationId(out var stationId))
                return Forbid();

            var response = await managerService.ExportStationDriversExcelAsync(stationId);

            if (!response.Success)
            {
                return ToActionResult(response);
            }

            var fileName = $"StationDrivers_{DateTime.UtcNow:yyyyMMdd_HHmm}.xlsx";
            return File(response.Data!, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
        }

        [HttpGet]
        [Route("export-station-routes")]
        public async Task<IActionResult> ExportStationRoutes()
        {
            if (!User.TryGetStationId(out var stationId))
                return Forbid();

            var response = await managerService.ExportStationRoutesExcelAsync(stationId);

            if (!response.Success)
            {
                return ToActionResult(response);
            }

            var fileName = $"StationRoutes_{DateTime.UtcNow:yyyyMMdd_HHmm}.xlsx";
            return File(response.Data!, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
        }

        [HttpGet]
        [Route("export-station-microbuses")]
        public async Task<IActionResult> ExportMicrobuses()
        {
            if (!User.TryGetStationId(out var stationId))
                return Forbid();

            var response = await managerService.ExportMicrobusesExcelAsync(stationId);

            if (!response.Success)
            {
                return ToActionResult(response);
            }

            var fileName = $"Microbuses_{DateTime.UtcNow:yyyyMMdd_HHmm}.xlsx";
            return File(response.Data!, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
        }

        [HttpGet]
        [Route("export-reports")]
        public async Task<IActionResult> ExportReports([FromQuery] GetReportsQuery query)
        {
            if (!User.TryGetStationId(out var stationId))
                return Forbid();

            var response = await managerService.ExportReportsExcelAsync(query, stationId);
            if (!response.Success)
            {
                return ToActionResult(response);
            }

            var fileContent = response.Data!;
            return File(fileContent, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"Reports_Export_{DateTime.Now:yyyyMMddHHmmss}.xlsx");
        }

        //[HttpGet]
        //[Route("station-microbuses")]
        //public async Task<IActionResult> GetPaginatedStationMicrobuses([FromQuery] MicrobusQuery query)
        //{
        //    if (!User.TryGetStationId(out var stationId))
        //        return Forbid();

        //    var response = await managerService.GetPaginatedStationMicrobusesAsync(query, stationId);
        //    if (!response.Success)
        //        return ToActionResult(response);

        //    var result = response as ApiResponseWithData<Pagination<List<MicrobusResponse>>>;
        //    return Ok(result?.Data);
        //}

        [HttpGet]
        [Route("station-drivers")]
        public async Task<IActionResult> GetPaginatedStationDrivers([FromQuery] DriverQuery query)
        {
            if (!User.TryGetStationId(out var stationId))
                return Forbid();

            var response = await managerService.GetPaginatedStationDriversAsync(query, stationId);
            if (!response.Success)
                return ToActionResult(response);

            var result = response as ApiResponseWithData<Pagination<List<DriverResponse>>>;
            return Ok(result?.Data);
        }

        [HttpPost]
        [Route("station-staff")]
        public async Task<IActionResult> AddStaff([FromBody] AddStaffDTO dto)
        {
            if (!User.TryGetStationId(out var stationId))
                return Forbid();

            var response = await managerService.AddStaffAsync(dto, stationId);
            return ToActionResult(response);
        }

        [HttpPut]
        [Route("station-staff/{id}")]
        public async Task<IActionResult> UpdateStaff(Guid id, [FromBody] UpdateStaffDTO dto)
        {
            if (!User.TryGetStationId(out var stationId))
                return Forbid();

            var response = await managerService.UpdateStaffAsync(id, dto, stationId);
            return ToActionResult(response);
        }

        [HttpDelete]
        [Route("station-staff/{id}")]
        public async Task<IActionResult> DeleteStaff(Guid id)
        {
            if (!User.TryGetStationId(out var stationId))
                return Forbid();

            var response = await managerService.DeleteStaffAsync(id, stationId);
            return ToActionResult(response);
        }

        [HttpGet]
        [Route("station-staff")]
        public async Task<IActionResult> GetPaginatedStationStaff([FromQuery] StaffQuery query)
        {
            if (!User.TryGetStationId(out var stationId))
                return Forbid();

            var response = await managerService.GetPaginatedStationStaffAsync(query, stationId);
            if (!response.Success)
                return ToActionResult(response);

            var result = response as ApiResponseWithData<Pagination<List<StaffResponseDTO>>>;
            return Ok(result?.Data);
        }

        [HttpGet("{driverId}/driver-history")]
        public async Task<IActionResult> GetDriverHistory(Guid driverId, [FromQuery] DriverHistoryRequest request)
        {
            if (!User.TryGetStationId(out var stationId))
                return Forbid();

            var response = await tripService.GetDriverHistoryForStationAsync(driverId, stationId, request);

            if (!response.Success || response is not ApiResponseWithData<DriverHistoryResponse> result || result.Data is null)
            {
                return ToActionResult(response);
            }

            var pagination = new Pagination<DriverHistoryResponse>(request.PageNumber, request.PageSize, result.Data.TotalCount, result.Data);

            return Ok(pagination);
        }
    }
}
