using Microsoft.Extensions.Logging;
using SmartMicrobus.Core.DTO.Common;
using SmartMicrobus.Core.DTO.Trip;
using SmartMicrobus.Core.Enums;
using SmartMicrobus.Core.Helper;
using SmartMicrobus.Core.RepositoryContracts;
using SmartMicrobus.Core.ServiceContracts.Manager;
using SmartMicrobus.Core.ServiceContracts.Route;
using SmartMicrobus.Core.Services.Common;

namespace SmartMicrobus.Core.Services.Manager;

public sealed class TripReviewService(ITripReviewRepository reviews, IUnitOfWork unitOfWork,
    DriverDashboardRealtimeService dashboard, IRouteTrackingNotificationService routes,
    TimeProvider clock, ILogger<TripReviewService> logger) : ITripReviewService
{
    public async Task<ApiResponse> ListAsync(ReviewingManager manager, int page)
    {
        if (page < 1 || page > int.MaxValue / 50)
            return ApiResponseFactory.BadRequest("Invalid page.");
        var now = clock.GetUtcNow();
        if (!await reviews.IsAuthorizedAsync(manager, now))
            return ApiResponseFactory.Forbidden();
        return ApiResponseFactory.Success("Trips awaiting review.", await reviews.ListAsync(manager, now, page));
    }

    public async Task<ApiResponse> ReviewAsync(ReviewingManager manager, Guid tripId,
        TripReviewAction action, TripReviewRequest request)
    {
        if (!Enum.IsDefined(action) || string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Length > 500)
            return ApiResponseFactory.BadRequest("Provide a review reason of up to 500 characters.");
        if (action == TripReviewAction.Extend
            ? request.ExtensionMinutes is not (>= 1 and <= 120)
            : request.ExtensionMinutes != null)
            return ApiResponseFactory.BadRequest("Only extensions accept a duration of 1 to 120 minutes.");

        var now = clock.GetUtcNow();
        if (!await reviews.IsAuthorizedAsync(manager, now))
            return ApiResponseFactory.Forbidden();
        var trip = await reviews.FindAsync(manager, tripId, now);
        if (trip == null)
            return ApiResponseFactory.NotFound("No matching trip awaiting review.");

        if (!await reviews.TryReviewAsync(manager, trip, action, request, clock.GetUtcNow()))
            return ApiResponseFactory.Conflict("Trip changed or extension unavailable. Refresh the review list.");

        // A later trip may already be using this driver's live ETA after expiry.
        if (trip.Status == TripStatus.Started)
        {
            try
            {
                if (action != TripReviewAction.Extend)
                {
                    routes.RemoveTripEta(trip.RouteId, trip.Id);
                    await routes.NotifyRouteUpdated(trip.RouteId);
                    var reverse = await unitOfWork.RouteRepository.GetReverseRouteAsync(trip.Route);
                    if (reverse != null) await routes.NotifyRouteUpdated(reverse.Id);
                }
                await dashboard.PushDashboard(trip.DriverId);
            }
            catch (Exception ex)
            {
                logger.LogWarning("Trip {TripId} review saved, live update failed ({ErrorType}).", tripId, ex.GetType().Name);
            }
        }
        return ApiResponseFactory.Success("Trip review saved.");
    }
}
