using System.Security.Claims;
using SmartMicrobus.Core.DTO.Common;

namespace SmartMicrobus.Core.ServiceContracts.Staff
{
    public interface IStaffService
    {
        Task<ApiResponse> CheckInAtGateAsync(string qrCode, ClaimsPrincipal actor);

        Task<ApiResponse> CheckOutAtGateAsync(string qrCode, ClaimsPrincipal actor);
    }
}
