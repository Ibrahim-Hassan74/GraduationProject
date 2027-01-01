using System.Security.Claims;

namespace SmartMicrobus.Core.ServiceContracts.Common
{
    public interface IAuthSessionValidator
    {
        Task<bool> IsValidAsync(ClaimsPrincipal principal);
    }
}
