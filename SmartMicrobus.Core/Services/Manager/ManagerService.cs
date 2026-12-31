using AutoMapper;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Identity;
using SmartMicrobus.Core.Domain.Entities;
using SmartMicrobus.Core.Domain.IdentityEntities;
using SmartMicrobus.Core.DTO.Common;
using SmartMicrobus.Core.DTO.Driver;
using SmartMicrobus.Core.DTO.Microbus;
using SmartMicrobus.Core.DTO.Report;
using SmartMicrobus.Core.DTO.Staff;
using SmartMicrobus.Core.Helper;
using SmartMicrobus.Core.RepositoryContracts;
using SmartMicrobus.Core.ServiceContracts.Common;
using SmartMicrobus.Core.ServiceContracts.Manager;
using Microsoft.EntityFrameworkCore;
using SmartMicrobus.Core.Enums;
using StaffEntity = SmartMicrobus.Core.Domain.Entities.Staff;

namespace SmartMicrobus.Core.Services.Manager
{
    public class ManagerService(
        IUnitOfWork unitOfWork,
        IQrTokenService qrService,
        UserManager<ApplicationUser> userManager,
        IMapper mapper,
        TimeProvider timeProvider) : IManagerService
    {
        private sealed class DriverCreationAbortedException(ApiResponse response) : Exception
        {
            public ApiResponse Response { get; } = response;
        }

        public async Task<ApiResponse> AddDriverAsync(DriverAddRequest driverAddRequest, Guid stationId)
        {
            if (stationId == Guid.Empty)
                return ApiResponseFactory.Forbidden("Invalid station.");

            if (driverAddRequest is null)
                return ApiResponseFactory.BadRequest("driver data cannot be empty");

            var displayName = driverAddRequest.DriverName?.Trim();
            if (string.IsNullOrWhiteSpace(displayName))
                return ApiResponseFactory.BadRequest("Driver name is required.");

            var licenseNumber = driverAddRequest.LicenseNumber?.Trim();
            if (string.IsNullOrWhiteSpace(licenseNumber) ||
                licenseNumber.Length > 50 ||
                licenseNumber.Any(char.IsControl))
            {
                return ApiResponseFactory.BadRequest("License number must be between 1 and 50 characters.");
            }

            var normalizedPhone = EgyptianPhoneAttribute.NormalizePhone(driverAddRequest.PhoneNumber);
            if (normalizedPhone is null)
                return ApiResponseFactory.BadRequest("Invalid Egyptian phone number format.");

            var createdDriverId = Guid.Empty;
            try
            {
                await unitOfWork.ExecuteInTransactionAsync(async () =>
                {
                    var hasConflict = await unitOfWork.DriverActivationRepository.HasPhoneOrUserNameConflictAsync(normalizedPhone);

                    if (hasConflict)
                    {
                        throw new DriverCreationAbortedException(
                            ApiResponseFactory.BadRequest("A user with this phone number already exists."));
                    }

                    ApplicationUser user = new()
                    {
                        Id = Guid.NewGuid(),
                        DisplayName = displayName,
                        UserName = normalizedPhone,
                        PhoneNumber = normalizedPhone,
                        PhoneNumberConfirmed = false,
                        IsDeleted = false
                    };

                    var result = await userManager.CreateAsync(user);
                    if (!result.Succeeded)
                    {
                        throw new DriverCreationAbortedException(
                            ApiResponseFactory.BadRequest("this user can't register for now"));
                    }

                    var driver = new Driver
                    {
                        Id = user.Id,
                        StationId = stationId,
                        LicenseNumber = licenseNumber
                    };

                    var driverResponse = await unitOfWork.DriverRepository.AddAsync(driver);
                    if (driverResponse is null)
                    {
                        throw new DriverCreationAbortedException(
                            ApiResponseFactory.BadRequest("this user can't register for now"));
                    }

                    createdDriverId = driverResponse.Id;
                });
            }
            catch (DriverCreationAbortedException ex)
            {
                return ex.Response;
            }
            catch (Exception ex) when (unitOfWork.IsUniqueConstraintViolation(ex))
            {
                return ApiResponseFactory.BadRequest("A user with this phone number already exists.");
            }

            return ApiResponseFactory.Success("driver added successfully", createdDriverId);
        }

        public async Task<ApiResponse> AddMicrobusAsync(MicrobusAddRequest microbusAddRequest, Guid stationId)
        {
            if (stationId == Guid.Empty)
                return ApiResponseFactory.Forbidden("Invalid station.");

            if (microbusAddRequest is null)
                return ApiResponseFactory.BadRequest("microbus data cannot be empty");

            var plateNumber = microbusAddRequest.PlateNumber?.Trim();
            if (string.IsNullOrWhiteSpace(plateNumber))
                return ApiResponseFactory.BadRequest("Plate number is required.");
            if (plateNumber.Length > 20)
                return ApiResponseFactory.BadRequest("Plate number cannot exceed 20 characters.");

            if (microbusAddRequest.RouteId == Guid.Empty)
                return ApiResponseFactory.BadRequest("Route is required.");

            ApiResponse? failureResponse = null;
            var createdMicrobusId = Guid.Empty;

            try
            {
                await unitOfWork.ExecuteInTransactionAsync(async () =>
                {
                    unitOfWork.ClearTracker();

                    var route = await unitOfWork.RouteRepository.LockByIdAsync(microbusAddRequest.RouteId);
                    if (route is null)
                    {
                        failureResponse = ApiResponseFactory.NotFound("Route not found.");
                        return;
                    }

                    if (route.FromStationId != stationId)
                    {
                        failureResponse = ApiResponseFactory.Forbidden("Route does not originate from your station.");
                        return;
                    }

                    var microbus = new Core.Domain.Entities.Microbus
                    {
                        Id = Guid.NewGuid(),
                        StationId = stationId,
                        Color = microbusAddRequest.Color,
                        Model = microbusAddRequest.Model,
                        PassengerCount = microbusAddRequest.PassengerCount,
                        PlateNumber = plateNumber,
                        RouteId = route.Id,
                        IsActive = true
                    };

                    var result = await unitOfWork.MicrobusRepository.AddAsync(microbus);
                    if (result == null)
                    {
                        failureResponse = ApiResponseFactory.BadRequest("failed to add microbus");
                        return;
                    }

                    createdMicrobusId = result.Id;
                });
            }
            catch (Exception ex) when (unitOfWork.IsUniqueConstraintViolation(ex))
            {
                return ApiResponseFactory.Conflict("A microbus with this plate number already exists.");
            }
            catch (Exception ex) when (unitOfWork.IsForeignKeyViolation(ex))
            {
                return ApiResponseFactory.NotFound("Station or route not found.");
            }

            if (failureResponse is not null)
                return failureResponse;

            return ApiResponseFactory.Success("microbus added successfully", createdMicrobusId);
        }

        public async Task<ApiResponse> UpdateMicrobusAsync(Guid microbusId, MicrobusUpdateRequest updateRequest, Guid stationId)
        {
            if (stationId == Guid.Empty)
                return ApiResponseFactory.Forbidden("Invalid station.");

            if (updateRequest is null)
                return ApiResponseFactory.BadRequest("microbus data cannot be empty");

            if (microbusId == Guid.Empty)
                return ApiResponseFactory.NotFound("Microbus not found");

            string? trimmedPlate = null;
            if (updateRequest.PlateNumber != null)
            {
                trimmedPlate = updateRequest.PlateNumber.Trim();
                if (string.IsNullOrWhiteSpace(trimmedPlate))
                    return ApiResponseFactory.BadRequest("Plate number cannot be empty.");
                if (trimmedPlate.Length > 20)
                    return ApiResponseFactory.BadRequest("Plate number cannot exceed 20 characters.");
            }

            ApiResponse? failureResponse = null;

            try
            {
                await unitOfWork.ExecuteInTransactionAsync(async () =>
                {
                    unitOfWork.ClearTracker();
                    failureResponse = null;

                    // Match gate scans, which lock the vehicle before its outbound route.
                    var microbus = await unitOfWork.MicrobusRepository.LockByIdAsync(microbusId);
                    if (microbus is null || microbus.StationId != stationId)
                    {
                        failureResponse = ApiResponseFactory.NotFound("Microbus not found");
                        return;
                    }

                    var revokeQr = false;

                    if (updateRequest.RouteId.HasValue)
                    {
                        var targetRoute = await unitOfWork.RouteRepository.LockByIdAsync(updateRequest.RouteId.Value);
                        if (targetRoute is null)
                        {
                            failureResponse = ApiResponseFactory.NotFound("Route not found.");
                            return;
                        }

                        if (targetRoute.FromStationId != stationId)
                        {
                            failureResponse = ApiResponseFactory.Forbidden("Route does not originate from your station.");
                            return;
                        }

                        if (targetRoute.Id != microbus.RouteId)
                        {
                            if (await unitOfWork.QueueItemRepository.ExistsActiveByMicrobusIdAsync(microbus.Id) ||
                                await unitOfWork.TripRepository.ExistsStartedForDriverOrMicrobusAsync(microbus.DriverId ?? Guid.Empty, microbus.Id))
                            {
                                failureResponse = ApiResponseFactory.Conflict("Cannot change route while microbus is in an active queue or on a started trip.");
                                return;
                            }

                            microbus.RouteId = targetRoute.Id;
                            revokeQr = true;
                        }
                    }

                    if (trimmedPlate != null && !string.Equals(microbus.PlateNumber, trimmedPlate, StringComparison.Ordinal))
                    {
                        microbus.PlateNumber = trimmedPlate;
                        revokeQr = true;
                    }

                    if (updateRequest.PassengerCount.HasValue) microbus.PassengerCount = updateRequest.PassengerCount.Value;
                    if (updateRequest.Model != null) microbus.Model = updateRequest.Model;
                    if (updateRequest.Color != null) microbus.Color = updateRequest.Color;

                    if (updateRequest.IsActive.HasValue)
                    {
                        // An inactive legacy vehicle can still carry a pre-upgrade code.
                        revokeQr |= !microbus.IsActive || !updateRequest.IsActive.Value;
                        microbus.IsActive = updateRequest.IsActive.Value;
                    }

                    if (revokeQr)
                        microbus.QrCode = null;
                });
            }
            catch (Exception ex) when (unitOfWork.IsUniqueConstraintViolation(ex))
            {
                return ApiResponseFactory.Conflict("A microbus with this plate number already exists.");
            }
            catch (DbUpdateConcurrencyException)
            {
                return ApiResponseFactory.NotFound("Microbus not found");
            }

            if (failureResponse is not null)
                return failureResponse;

            return ApiResponseFactory.Success("Microbus updated successfully");
        }

        public async Task<ApiResponse> DeleteMicrobusAsync(Guid microbusId, Guid stationId)
        {
            if (stationId == Guid.Empty)
                return ApiResponseFactory.Forbidden("Invalid station.");

            if (microbusId == Guid.Empty)
                return ApiResponseFactory.NotFound("Microbus not found");

            ApiResponse? failureResponse = null;

            try
            {
                await unitOfWork.ExecuteInTransactionAsync(async () =>
                {
                    unitOfWork.ClearTracker();
                    failureResponse = null;

                    var microbus = await unitOfWork.MicrobusRepository.LockByIdAsync(microbusId);
                    if (microbus is null || microbus.StationId != stationId)
                    {
                        failureResponse = ApiResponseFactory.NotFound("Microbus not found");
                        return;
                    }

                    microbus.IsActive = false;
                    microbus.QrCode = null;
                });
            }
            catch (DbUpdateConcurrencyException)
            {
                return ApiResponseFactory.NotFound("Microbus not found");
            }

            if (failureResponse is not null)
                return failureResponse;

            return ApiResponseFactory.Success("Microbus deleted successfully");
        }

        public async Task<ApiResponse> AssignDriverToMicrobusAsync(DriverAssignRequest driverAssignRequest, Guid stationId)
        {
            if (stationId == Guid.Empty)
                return ApiResponseFactory.Forbidden("Invalid station.");

            if (driverAssignRequest is null)
                return ApiResponseFactory.BadRequest("assignment data cannot be empty");

            if (driverAssignRequest.DriverId == Guid.Empty || driverAssignRequest.MicrobusId == Guid.Empty)
                return ApiResponseFactory.NotFound("driver or microbus not found");

            var newDriverId = driverAssignRequest.DriverId;
            var expectedPreviousDriverId = driverAssignRequest.ExpectedPreviousDriverId;
            ApiResponse? failureResponse = null;
            string? qrCode = null;

            try
            {
                await unitOfWork.ExecuteInTransactionAsync(async () =>
                {
                    unitOfWork.ClearTracker();
                    failureResponse = null;
                    qrCode = null;

                    // Lock both drivers in stable order before the bus, including concurrent swaps.
                    Driver? previousDriver = null;
                    if (expectedPreviousDriverId is Guid lower && lower.CompareTo(newDriverId) < 0)
                        previousDriver = await unitOfWork.DriverRepository.LockByIdAsync(lower);
                    var driver = await unitOfWork.DriverRepository.LockByIdAsync(newDriverId);
                    if (expectedPreviousDriverId is Guid higher && higher.CompareTo(newDriverId) > 0)
                        previousDriver = await unitOfWork.DriverRepository.LockByIdAsync(higher);

                    var microbus = await unitOfWork.MicrobusRepository.LockByIdAsync(driverAssignRequest.MicrobusId);

                    if (driver is null || driver.StationId != stationId ||
                        microbus is null || microbus.StationId != stationId)
                    {
                        failureResponse = ApiResponseFactory.NotFound("driver or microbus not found");
                        return;
                    }

                    if (expectedPreviousDriverId.HasValue && microbus.DriverId != expectedPreviousDriverId)
                    {
                        failureResponse = ApiResponseFactory.Conflict("Microbus driver assignment has changed.");
                        return;
                    }

                    var replacing = microbus.DriverId.HasValue && microbus.DriverId != driver.Id;
                    if (replacing && !expectedPreviousDriverId.HasValue)
                    {
                        failureResponse = ApiResponseFactory.BadRequest("this microbus is already assigned to another driver");
                        return;
                    }
                    if (replacing && previousDriver?.StationId != stationId)
                    {
                        failureResponse = ApiResponseFactory.NotFound("driver or microbus not found");
                        return;
                    }

                    if (!microbus.IsActive)
                    {
                        failureResponse = ApiResponseFactory.BadRequest("Cannot assign a driver to an inactive microbus.");
                        return;
                    }

                    var now = timeProvider.GetUtcNow();
                    if (driver.ApplicationUser is null ||
                        driver.ApplicationUser.IsDeleted ||
                        driver.ApplicationUser.LockoutEnd > now)
                    {
                        failureResponse = ApiResponseFactory.BadRequest("Driver account is not eligible for assignment.");
                        return;
                    }

                    if (await unitOfWork.MicrobusRepository.IsDriverAssignedToOtherMicrobusAsync(driver.Id, microbus.Id))
                    {
                        failureResponse = ApiResponseFactory.BadRequest("this driver is already assigned to another microbus");
                        return;
                    }

                    // Reissuing the same pair must remain possible at the gate.
                    if (microbus.DriverId != driver.Id &&
                        (await unitOfWork.QueueItemRepository.ExistsActiveByMicrobusIdAsync(microbus.Id) ||
                         await unitOfWork.QueueItemRepository.ExistsActiveByDriverIdAsync(driver.Id) ||
                         await unitOfWork.TripRepository.ExistsStartedForDriverOrMicrobusAsync(driver.Id, microbus.Id)))
                    {
                        failureResponse = ApiResponseFactory.Conflict("Cannot change driver while queued or on a started trip.");
                        return;
                    }

                    var qrPayload = new MicrobusQrPayload
                    {
                        MicrobusId = microbus.Id,
                        DriverId = driver.Id,
                        RouteId = microbus.RouteId,
                        DriverName = driver.ApplicationUser.DisplayName ?? string.Empty,
                        PlateNumber = microbus.PlateNumber,
                        ExpiresAt = now.UtcDateTime.AddYears(1)
                    };

                    qrCode = qrService.GenerateToken(qrPayload);

                    if (qrCode == null)
                    {
                        failureResponse = ApiResponseFactory.BadRequest("failed to generate qr code");
                        return;
                    }

                    microbus.DriverId = driver.Id;
                    microbus.Driver = driver;
                    microbus.QrCode = qrCode;
                });
            }
            catch (Exception ex) when (unitOfWork.IsUniqueConstraintViolation(ex))
            {
                return ApiResponseFactory.BadRequest("this driver is already assigned to another microbus");
            }
            catch (DbUpdateConcurrencyException)
            {
                return ApiResponseFactory.NotFound("driver or microbus not found");
            }

            if (failureResponse is not null)
                return failureResponse;

            return ApiResponseFactory.Success("driver assigned to microbus successfully", qrCode!);
        }

        public async Task<ApiResponse> GetManagerStationAsync(Guid managerId)
        {
            var manager = await unitOfWork.ManagerRepository.GetByIdAsync(managerId, m => m.Station);
            if (manager == null)
                return ApiResponseFactory.NotFound("Manager not found");

            return ApiResponseFactory.Success("Manager station retrieved successfully", manager.StationId);
        }
        public async Task<ApiResponse> GetStationDashboardAsync(Guid stationId)
        {
            if (stationId == Guid.Empty)
                return ApiResponseFactory.Forbidden("Invalid station.");

            var stats = await unitOfWork.StationRepository.GetDashboardStatsAsync(stationId);
            return ApiResponseFactory.Success("Dashboard stats retrieved successfully", stats);
        }

        public async Task<ApiResponseWithData<byte[]>> ExportStationDataExcelAsync(Guid stationId, DateTimeOffset startDate, DateTimeOffset endDate)
        {
            if (stationId == Guid.Empty)
                return ApiResponseFactory.Forbidden<byte[]>("Invalid station.");

            var station = await unitOfWork.StationRepository.GetByIdAsync(stationId);
            if (station == null)
                return ApiResponseFactory.NotFound<byte[]>("Station not found");

            var trips = await unitOfWork.TripRepository.GetTripsByStationAndDateAsync(stationId, startDate, endDate);

            using var workbook = new XLWorkbook();
            var worksheet = workbook.Worksheets.Add("Trips");

            worksheet.Cell(1, 1).Value = "Trip ID";
            worksheet.Cell(1, 2).Value = "Driver Name";
            worksheet.Cell(1, 3).Value = "Microbus Plate";
            worksheet.Cell(1, 4).Value = "Route";
            worksheet.Cell(1, 5).Value = "Started At";
            worksheet.Cell(1, 6).Value = "Ended At";
            worksheet.Cell(1, 7).Value = "Distance (Km)";
            worksheet.Cell(1, 8).Value = "Total Amount";
            worksheet.Cell(1, 9).Value = "Status";

            var headerRow = worksheet.Row(1);
            headerRow.Style.Font.Bold = true;

            int row = 2;
            foreach (var trip in trips)
            {
                worksheet.Cell(row, 1).Value = trip.Id.ToString();
                worksheet.Cell(row, 2).Value = trip.DriverName ?? "N/A";
                worksheet.Cell(row, 3).Value = trip.PlateNumber ?? "N/A";
                worksheet.Cell(row, 4).Value = trip.Origin != null && trip.Destination != null
                    ? $"{trip.Origin} to {trip.Destination}"
                    : "N/A";
                worksheet.Cell(row, 5).Value = trip.StartedAt.ToString("yyyy-MM-dd HH:mm");
                worksheet.Cell(row, 6).Value = trip.EndedAt?.ToString("yyyy-MM-dd HH:mm") ?? "N/A";
                worksheet.Cell(row, 7).Value = trip.DistanceKm;
                if (trip.Status == TripStatus.Completed)
                    worksheet.Cell(row, 8).Value = trip.TotalAmount;
                worksheet.Cell(row, 9).Value = trip.Status.ToString();
                row++;
            }

            worksheet.Columns().AdjustToContents();

            using var stream = new MemoryStream();
            workbook.SaveAs(stream);
            var content = stream.ToArray();

            return ApiResponseFactory.Success("Excel generated successfully", content);
        }


        public async Task<ApiResponseWithData<byte[]>> ExportStationDriversExcelAsync(Guid stationId)
        {
            if (stationId == Guid.Empty)
                return ApiResponseFactory.Forbidden<byte[]>("Invalid station.");

            var station = await unitOfWork.StationRepository.GetByIdAsync(stationId);
            if (station == null)
                return ApiResponseFactory.NotFound<byte[]>("Station not found");

            var drivers = await unitOfWork.DriverRepository.GetDriversByStationAsync(stationId);

            using var workbook = new XLWorkbook();
            var worksheet = workbook.Worksheets.Add("Drivers");

            worksheet.Cell(1, 1).Value = "Driver ID";
            worksheet.Cell(1, 2).Value = "Name";
            worksheet.Cell(1, 3).Value = "Phone Number";
            worksheet.Cell(1, 4).Value = "License Number";
            worksheet.Cell(1, 5).Value = "Microbus Plate";
            worksheet.Cell(1, 6).Value = "Assigned Route";

            var headerRow = worksheet.Row(1);
            headerRow.Style.Font.Bold = true;

            int row = 2;
            foreach (var driver in drivers)
            {
                var ownedBus = driver.Microbus?.StationId == stationId ? driver.Microbus : null;
                worksheet.Cell(row, 1).Value = driver.Id.ToString();
                worksheet.Cell(row, 2).Value = driver.ApplicationUser?.DisplayName ?? "N/A";
                worksheet.Cell(row, 3).Value = driver.ApplicationUser?.PhoneNumber ?? "N/A";
                worksheet.Cell(row, 4).Value = driver.LicenseNumber ?? "N/A";
                worksheet.Cell(row, 5).Value = ownedBus?.PlateNumber ?? "N/A";
                worksheet.Cell(row, 6).Value = (ownedBus?.Route?.FromEn != null && ownedBus?.Route?.ToEn != null) ? $"{ownedBus.Route.FromEn} to {ownedBus.Route.ToEn}" : "N/A";
                row++;
            }

            worksheet.Columns().AdjustToContents();

            using var stream = new MemoryStream();
            workbook.SaveAs(stream);
            var content = stream.ToArray();

            return ApiResponseFactory.Success("Excel generated successfully", content);
        }

        public async Task<ApiResponseWithData<byte[]>> ExportStationRoutesExcelAsync(Guid stationId)
        {
            if (stationId == Guid.Empty)
                return ApiResponseFactory.Forbidden<byte[]>("Invalid station.");

            var station = await unitOfWork.StationRepository.GetByIdAsync(stationId);
            if (station == null)
                return ApiResponseFactory.NotFound<byte[]>("Station not found");

            var routes = await unitOfWork.RouteRepository.GetRoutesByFromAsync(stationId);
            var activeBuses = await unitOfWork.MicrobusRepository.GetActiveMicrobusesByStationAsync(stationId);

            using var workbook = new XLWorkbook();
            var worksheet = workbook.Worksheets.Add("Drivers");

            worksheet.Cell(1, 1).Value = "Route ID";
            worksheet.Cell(1, 2).Value = "Name";
            worksheet.Cell(1, 3).Value = "Price";
            worksheet.Cell(1, 4).Value = "Distance";
            worksheet.Cell(1, 5).Value = "Active Buses";

            var headerRow = worksheet.Row(1);
            headerRow.Style.Font.Bold = true;

            int row = 2;
            foreach (var route in routes)
            {
                worksheet.Cell(row, 1).Value = route.Id.ToString();
                worksheet.Cell(row, 2).Value = route.FromEn + " to " + route.ToEn;
                worksheet.Cell(row, 3).Value = route.Price;
                worksheet.Cell(row, 4).Value = route.DistanceKm;
                worksheet.Cell(row, 5).Value = activeBuses.Where(m => m.RouteId == route.Id).Count();
                row++;
            }

            worksheet.Columns().AdjustToContents();

            using var stream = new MemoryStream();
            workbook.SaveAs(stream);
            var content = stream.ToArray();

            return ApiResponseFactory.Success("Excel generated successfully", content);
        }

        public async Task<ApiResponseWithData<byte[]>> ExportMicrobusesExcelAsync(Guid stationId)
        {
            if (stationId == Guid.Empty)
                return ApiResponseFactory.Forbidden<byte[]>("Invalid station.");

            var station = await unitOfWork.StationRepository.GetByIdAsync(stationId);
            if (station == null)
                return ApiResponseFactory.NotFound<byte[]>("Station not found");

            var microbuses = await unitOfWork.MicrobusRepository.GetAllStationMicrobusesAsync(stationId);

            using var workbook = new XLWorkbook();
            var worksheet = workbook.Worksheets.Add("Drivers");

            worksheet.Cell(1, 1).Value = "Microbus ID";
            worksheet.Cell(1, 2).Value = "Model";
            worksheet.Cell(1, 3).Value = "Capacity";
            worksheet.Cell(1, 4).Value = "Color";
            worksheet.Cell(1, 5).Value = "Status";

            var headerRow = worksheet.Row(1);
            headerRow.Style.Font.Bold = true;

            int row = 2;
            foreach (var microbus in microbuses)
            {
                worksheet.Cell(row, 1).Value = microbus.Id.ToString();
                worksheet.Cell(row, 2).Value = microbus.Model;
                worksheet.Cell(row, 3).Value = microbus.PassengerCount;
                worksheet.Cell(row, 4).Value = microbus.Color;
                worksheet.Cell(row, 5).Value = microbus.IsActive ? "Active" : "Inactive";
                row++;
            }

            worksheet.Columns().AdjustToContents();

            using var stream = new MemoryStream();
            workbook.SaveAs(stream);
            var content = stream.ToArray();

            return ApiResponseFactory.Success("Excel generated successfully", content);
        }

        public async Task<ApiResponseWithData<byte[]>> ExportReportsExcelAsync(GetReportsQuery query, Guid stationId)
        {
            if (stationId == Guid.Empty)
                return ApiResponseFactory.Forbidden<byte[]>("Invalid station.");

            var exportQuery = new GetReportsQuery
            {
                PlateNumber = query?.PlateNumber,
                FromDate = query?.FromDate,
                ToDate = query?.ToDate,
                Status = query?.Status,
                OrderOptions = query?.OrderOptions ?? SortOrderOptions.ASC,
                OrderByOptions = query?.OrderByOptions ?? OrderByOptions.CreatedAt,
                PageNumber = 1,
                PageSize = int.MaxValue
            };

            var (items, totalCount) = await unitOfWork.ReportRepository.GetPagedReportsForAdminAsync(exportQuery, stationId);

            using var workbook = new XLWorkbook();
            var worksheet = workbook.Worksheets.Add("Reports");

            worksheet.Cell(1, 1).Value = "Report ID";
            worksheet.Cell(1, 2).Value = "Passenger Name";
            worksheet.Cell(1, 3).Value = "Plate Number";
            worksheet.Cell(1, 4).Value = "Driver Name";
            worksheet.Cell(1, 5).Value = "Description";
            worksheet.Cell(1, 6).Value = "Status";
            worksheet.Cell(1, 7).Value = "Created At";
            worksheet.Cell(1, 8).Value = "Resolved At";

            var headerRow = worksheet.Row(1);
            headerRow.Style.Font.Bold = true;

            int row = 2;
            foreach (var report in items)
            {
                worksheet.Cell(row, 1).Value = report.Id.ToString();
                worksheet.Cell(row, 2).Value = report.Passenger?.ApplicationUser?.DisplayName ?? "N/A";
                worksheet.Cell(row, 3).Value = report.PlateNumber ?? "N/A";
                worksheet.Cell(row, 4).Value = report.GetStationDriverName() ?? "N/A";
                worksheet.Cell(row, 5).Value = report.Description ?? "N/A";
                worksheet.Cell(row, 6).Value = report.Status.ToString();
                worksheet.Cell(row, 7).Value = report.CreatedAt.ToString("yyyy-MM-dd HH:mm");
                worksheet.Cell(row, 8).Value = report.ResolvedAt?.ToString("yyyy-MM-dd HH:mm") ?? "N/A";
                row++;
            }

            worksheet.Columns().AdjustToContents();

            using var stream = new System.IO.MemoryStream();
            workbook.SaveAs(stream);
            var content = stream.ToArray();

            return ApiResponseFactory.Success("Excel generated successfully", content);
        }
        public async Task<ApiResponse> GetPaginatedStationMicrobusesAsync(MicrobusQuery query, Guid stationId)
        {
            if (stationId == Guid.Empty)
                return ApiResponseFactory.Forbidden("Invalid station.");

            var (microbuses, totalCount) = await unitOfWork.MicrobusRepository.GetFilteredMicrobusesAsync(stationId, query);

            var mappedMicrobuses = mapper.Map<List<MicrobusResponse>>(microbuses);
            var result = new Pagination<List<MicrobusResponse>>(query.PageNumber, query.PageSize, totalCount, mappedMicrobuses);

            return ApiResponseFactory.Success("Paginated microbuses retrieved successfully.", result);
        }

        public async Task<ApiResponse> GetPaginatedStationDriversAsync(DriverQuery query, Guid stationId)
        {
            if (stationId == Guid.Empty)
                return ApiResponseFactory.Forbidden("Invalid station.");

            var (drivers, totalCount) = await unitOfWork.DriverRepository.GetPaginatedByStationAsync(stationId, query);

            var mappedDrivers = mapper.Map<List<DriverResponse>>(drivers);
            var result = new Pagination<List<DriverResponse>>(query.PageNumber, query.PageSize, totalCount, mappedDrivers);

            return ApiResponseFactory.Success("Paginated drivers retrieved successfully.", result);
        }

        public async Task<ApiResponse> AddStaffAsync(AddStaffDTO dto, Guid stationId)
        {
            if (stationId == Guid.Empty)
                return ApiResponseFactory.Forbidden("Invalid station.");
            var existingUser = await userManager.Users.FirstOrDefaultAsync(u => u.PhoneNumber == dto.PhoneNumber);
            if (existingUser != null)
                return ApiResponseFactory.BadRequest("A user with this phone number already exists.");

            var user = new ApplicationUser
            {
                Id = Guid.NewGuid(),
                DisplayName = dto.Name,
                UserName = dto.PhoneNumber,
                PhoneNumber = dto.PhoneNumber,
                PhoneNumberConfirmed = true
            };

            var result = await userManager.CreateAsync(user, dto.Password);
            if (!result.Succeeded)
            {
                var errors = string.Join(", ", result.Errors.Select(e => e.Description));
                return ApiResponseFactory.BadRequest($"Failed to create user: {errors}");
            }

            // Ensure the Staff role is assigned
            await userManager.AddToRoleAsync(user, UserRole.Staff.ToString());

            var staff = new StaffEntity
            {
                Id = Guid.NewGuid(),
                UserId = user.Id,
                StationId = stationId,
                IsActive = true
            };

            await unitOfWork.StaffRepository.AddAsync(staff);
            await unitOfWork.CompleteAsync();

            return ApiResponseFactory.Success("Staff added successfully.");
        }

        public async Task<ApiResponse> UpdateStaffAsync(Guid staffId, UpdateStaffDTO dto, Guid stationId)
        {
            if (stationId == Guid.Empty)
                return ApiResponseFactory.Forbidden("Invalid station.");

            var staff = await unitOfWork.StaffRepository.GetByIdAsync(staffId, s => s.User);
            if (staff == null || staff.StationId != stationId || staff.User.IsDeleted)
                return ApiResponseFactory.NotFound("Staff not found.");

            var existingUser = await userManager.Users.FirstOrDefaultAsync(u => u.PhoneNumber == dto.PhoneNumber && u.Id != staff.UserId);
            if (existingUser != null)
                return ApiResponseFactory.BadRequest("A user with this phone number already exists.");

            staff.User.DisplayName = dto.Name;
            staff.User.PhoneNumber = dto.PhoneNumber;
            staff.User.UserName = dto.PhoneNumber;
            staff.IsActive = dto.IsActive;

            var updateResult = await userManager.UpdateAsync(staff.User);
            if (!updateResult.Succeeded)
            {
                var errors = string.Join(", ", updateResult.Errors.Select(e => e.Description));
                return ApiResponseFactory.BadRequest($"Failed to update staff: {errors}");
            }

            return ApiResponseFactory.Success("Staff updated successfully.");
        }

        public async Task<ApiResponse> DeleteStaffAsync(Guid staffId, Guid stationId)
        {
            if (stationId == Guid.Empty)
                return ApiResponseFactory.Forbidden("Invalid station.");

            var staff = await unitOfWork.StaffRepository.GetByIdAsync(staffId, s => s.User);
            if (staff == null || staff.StationId != stationId || staff.User.IsDeleted)
                return ApiResponseFactory.NotFound("Staff not found.");

            staff.IsActive = false;

            // Soft delete user
            var originalPhone = staff.User.PhoneNumber;
            staff.User.IsDeleted = true;
            staff.User.PhoneNumber = $"DELETED_{staff.User.Id}_{originalPhone}";
            staff.User.UserName = staff.User.PhoneNumber;
            staff.User.PhoneNumberConfirmed = false;

            var updateResult = await userManager.UpdateAsync(staff.User);
            if (!updateResult.Succeeded)
            {
                var errors = string.Join(", ", updateResult.Errors.Select(e => e.Description));
                return ApiResponseFactory.BadRequest($"Failed to delete staff: {errors}");
            }

            return ApiResponseFactory.Success("Staff deleted successfully.");
        }

        public async Task<ApiResponse> GetPaginatedStationStaffAsync(StaffQuery query, Guid stationId)
        {
            if (stationId == Guid.Empty)
                return ApiResponseFactory.Forbidden("Invalid station.");

            var (staffs, totalCount) = await unitOfWork.StaffRepository.GetPaginatedByStationAsync(stationId, query);

            var mappedStaff = staffs.Select(staff => new StaffResponseDTO
            {
                Id = staff.Id,
                UserId = staff.UserId,
                Name = staff.User.DisplayName,
                PhoneNumber = staff.User.PhoneNumber ?? "",
                IsActive = staff.IsActive,
                HasPassword = true
            }).ToList();

            var result = new Pagination<List<StaffResponseDTO>>(query.PageNumber, query.PageSize, totalCount, mappedStaff);
            return ApiResponseFactory.Success("Paginated staff retrieved successfully.", result);
        }
    }
}
