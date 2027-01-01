using SmartMicrobus.Core.Domain.Entities;

namespace SmartMicrobus.Core.RepositoryContracts
{
    public interface IQueueRepository : IGenericRepository<Queue>
    {
        Task<Queue?> LockByIdAsync(Guid queueId);
        Task<Queue?> LockByStationAndRouteAsync(Guid stationId, Guid routeId);
        Task<List<Queue>> LockByRouteIdAsync(Guid routeId);
        Task<List<Guid>> GetAllIdsAsync();
        void RemoveRange(IEnumerable<Queue> queues);
        Task<Queue?> GetByStationAndRouteAsync(Guid stationId, Guid routeId);
        Task<Queue?> GetByIdWithItemsAsync(Guid queueId);
        Task<Queue> GetOrCreateQueueAsync(Guid routeId, Guid stationId);
    }
}