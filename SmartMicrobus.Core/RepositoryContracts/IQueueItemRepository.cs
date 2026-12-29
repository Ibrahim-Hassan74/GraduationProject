
using SmartMicrobus.Core.Domain.Entities;

namespace SmartMicrobus.Core.RepositoryContracts
{
    public interface IQueueItemRepository : IGenericRepository<QueueItem>
    {
        Task<QueueItem?> GetActiveByDriverIdAsync(Guid driverId);

        Task<(Guid QueueId, Guid MicrobusId)?> GetActiveReferenceByDriverIdAsync(Guid driverId);

        Task<bool> ExistsActiveByDriverIdAsync(Guid driverId);

        Task<bool> ExistsActiveByMicrobusIdAsync(Guid microbusId);

        Task<bool> HasActiveItemsAsync(Guid queueId);

        Task<bool> ExistsAnyByRouteIdAsync(Guid routeId);

        Task<int> CountDriversBeforeAsync(Guid queueId, long sequence);

        Task<int> CountActiveAsync(Guid queueId);

        Task<List<QueueItem>> GetActiveQueueItemsAsync(Guid queueId);

        Task<List<QueueItem>> GetMicrobusesAtStationAsync(Guid routeId);
        Task<int> GetMicrobusesAtStationCountAsync(Guid routeId);

    }
}
