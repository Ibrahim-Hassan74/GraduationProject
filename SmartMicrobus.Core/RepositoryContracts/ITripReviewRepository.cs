using SmartMicrobus.Core.DTO.Trip;

namespace SmartMicrobus.Core.RepositoryContracts;

public interface ITripReviewRepository
{
    Task<bool> IsAuthorizedAsync(ReviewingManager manager, DateTimeOffset now);
    Task<List<TripReviewItem>> ListAsync(ReviewingManager manager, DateTimeOffset now, int page);
    Task<Domain.Entities.Trip?> FindAsync(ReviewingManager manager, Guid tripId, DateTimeOffset now);
    Task<bool> TryReviewAsync(ReviewingManager manager, Domain.Entities.Trip trip,
        TripReviewAction action, TripReviewRequest request, DateTimeOffset now);
}
