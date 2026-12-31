using SmartMicrobus.Core.DTO.Common;
using SmartMicrobus.Core.DTO.Driver;
using SmartMicrobus.Core.DTO.Microbus;
using SmartMicrobus.Core.DTO.Report;
using SmartMicrobus.Core.DTO.Staff;

namespace SmartMicrobus.Core.ServiceContracts.Manager
{
    public interface IManagerService
    {
        Task<ApiResponse> AddDriverAsync(DriverAddRequest driverAddRequest, Guid stationId);
        Task<ApiResponse> AddMicrobusAsync(MicrobusAddRequest microbusAddRequest, Guid stationId);
        Task<ApiResponse> UpdateMicrobusAsync(Guid microbusId, MicrobusUpdateRequest updateRequest, Guid stationId);
        Task<ApiResponse> DeleteMicrobusAsync(Guid microbusId, Guid stationId);
        Task<ApiResponse> GetManagerStationAsync(Guid managerId);
        Task<ApiResponse> AssignDriverToMicrobusAsync(DriverAssignRequest driverAssignRequest, Guid stationId);
        Task<ApiResponse> GetStationDashboardAsync(Guid stationId);
        Task<ApiResponseWithData<byte[]>> ExportStationDataExcelAsync(Guid stationId, DateTimeOffset startDate, DateTimeOffset endDate);
        Task <ApiResponseWithData<byte[]>> ExportStationRoutesExcelAsync(Guid stationId);
        Task<ApiResponseWithData<byte[]>> ExportStationDriversExcelAsync(Guid stationId);
        Task<ApiResponseWithData<byte[]>> ExportMicrobusesExcelAsync(Guid stationId);
        Task<ApiResponseWithData<byte[]>> ExportReportsExcelAsync(GetReportsQuery query, Guid stationId);
        Task<ApiResponse> GetPaginatedStationMicrobusesAsync(MicrobusQuery query, Guid stationId);
        Task<ApiResponse> GetPaginatedStationDriversAsync(DriverQuery query, Guid stationId);
        

        // Staff CRUD
        Task<ApiResponse> AddStaffAsync(AddStaffDTO dto, Guid stationId);
        Task<ApiResponse> UpdateStaffAsync(Guid staffId, UpdateStaffDTO dto, Guid stationId);
        Task<ApiResponse> DeleteStaffAsync(Guid staffId, Guid stationId);
        Task<ApiResponse> GetPaginatedStationStaffAsync(StaffQuery query, Guid stationId);
    }
}
