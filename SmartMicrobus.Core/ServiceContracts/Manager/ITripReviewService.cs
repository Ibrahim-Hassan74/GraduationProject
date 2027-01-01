using SmartMicrobus.Core.DTO.Common;
using SmartMicrobus.Core.DTO.Trip;

namespace SmartMicrobus.Core.ServiceContracts.Manager;

public interface ITripReviewService
{
    Task<ApiResponse> ListAsync(ReviewingManager manager, int page);
    Task<ApiResponse> ReviewAsync(ReviewingManager manager, Guid tripId, TripReviewAction action, TripReviewRequest request);
}
