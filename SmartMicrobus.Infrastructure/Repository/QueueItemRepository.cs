using Microsoft.EntityFrameworkCore;
using SmartMicrobus.Core.Domain.Entities;
using SmartMicrobus.Core.Enums;
using SmartMicrobus.Core.RepositoryContracts;
using SmartMicrobus.Infrastructure.Data;

namespace SmartMicrobus.Infrastructure.Repository
{
    public class QueueItemRepository : GenericRepository<QueueItem>, IQueueItemRepository
    {
        private readonly ApplicationDbContext _context;
        public QueueItemRepository(ApplicationDbContext context) : base(context)
        {
            _context = context;
        }

        private IQueryable<QueueItem> ActiveItems()
        {
            return _context.QueueItems.Where(x =>
                x.LeftAt == null &&
                (x.Status == QueueStatus.Waiting || x.Status == QueueStatus.YourTurn));
        }

        public async Task<QueueItem?> GetActiveByDriverIdAsync(Guid driverId)
        {
            return await ActiveItems()
                .Include(x => x.Microbus)
                .Include(x => x.Queue)
                    .ThenInclude(q => q.Route)
                .Include(x => x.Driver)
                    .ThenInclude(u => u.ApplicationUser)
                .FirstOrDefaultAsync(x => x.DriverId == driverId);
        }

        public async Task<(Guid QueueId, Guid MicrobusId)?> GetActiveReferenceByDriverIdAsync(Guid driverId)
        {
            var active = await ActiveItems()
                .AsNoTracking()
                .Where(x => x.DriverId == driverId)
                .Select(x => new { x.QueueId, x.MicrobusId })
                .FirstOrDefaultAsync();

            return active == null ? null : (active.QueueId, active.MicrobusId);
        }

        public async Task<bool> ExistsActiveByDriverIdAsync(Guid driverId)
        {
            return await ActiveItems().AnyAsync(x => x.DriverId == driverId);
        }

        public async Task<bool> ExistsActiveByMicrobusIdAsync(Guid microbusId)
        {
            return await ActiveItems().AnyAsync(x => x.MicrobusId == microbusId);
        }

        public async Task<bool> HasActiveItemsAsync(Guid queueId)
        {
            return await ActiveItems().AnyAsync(x => x.QueueId == queueId);
        }

        public async Task<bool> ExistsAnyByRouteIdAsync(Guid routeId)
        {
            return await _context.QueueItems.AnyAsync(x => x.Queue.RouteId == routeId);
        }

        public async Task<int> CountDriversBeforeAsync(Guid queueId, long sequence)
        {
            return await ActiveItems()
                .CountAsync(x => x.QueueId == queueId && x.Sequence < sequence);
        }

        public async Task<int> CountActiveAsync(Guid queueId)
        {
            return await ActiveItems()
                .CountAsync(x => x.QueueId == queueId);
        }

        public async Task<List<QueueItem>> GetActiveQueueItemsAsync(Guid queueId)
        {
            return await ActiveItems()
                .Include(x => x.Microbus)
                .Include(x => x.Driver)
                    .ThenInclude(y => y.ApplicationUser)
                .Where(x => x.QueueId == queueId)
                .OrderBy(x => x.Sequence)
                .ToListAsync();
        }

        public async Task<List<QueueItem>> GetMicrobusesAtStationAsync(Guid routeId)
        {
            return await ActiveItems()
                .Include(q => q.Microbus)
                .Include(q => q.Driver)
                    .ThenInclude(x => x.ApplicationUser)
                .Include(q => q.Queue)
                .Where(q => q.Queue.RouteId == routeId)
                .OrderBy(q => q.Sequence)
                .ToListAsync();
        }

        public async Task<int> GetMicrobusesAtStationCountAsync(Guid routeId)
        {
            return await ActiveItems()
                .CountAsync(q => q.Queue.RouteId == routeId);
        }
    }
}
