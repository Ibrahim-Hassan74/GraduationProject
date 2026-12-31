
using Microsoft.Data.SqlClient;
using SmartMicrobus.Core.RepositoryContracts;
using SmartMicrobus.Infrastructure.Data;

namespace SmartMicrobus.Infrastructure.Repository
{
    public class UnitOfWork : IUnitOfWork
    {
        private readonly ApplicationDbContext _context;
        public IPhotoRepository PhotoRepository { get; }
        public IDriverRepository DriverRepository { get; }
        public IPassengerRepository PassengerRepository { get; }
        public IManagerRepository ManagerRepository { get; }
        public IMicrobusRepository MicrobusRepository { get; }
        public ITripRepository TripRepository { get; }
        public IQueueRepository QueueRepository { get; }
        public IQueueItemRepository QueueItemRepository { get; }
        public IRouteRepository RouteRepository { get; }
        public IStationRepository StationRepository { get; }
        public IReportRepository ReportRepository { get; }
        public IReportReasonRepository ReportReasonRepository { get; }
        public IFavoriteRouteRepository FavoriteRouteRepository { get; }
        public IStaffRepository StaffRepository { get; }
        public IUserRepository UserRepository { get; }
        public IDriverActivationRepository DriverActivationRepository { get; }

        public UnitOfWork(ApplicationDbContext context)
        {
            _context = context;
            PhotoRepository = new PhotoRepository(_context);
            DriverRepository = new DriverRepository(_context);
            PassengerRepository = new PassengerRepository(_context);
            ManagerRepository = new ManagerRepository(_context);
            MicrobusRepository = new MicrobusRepository(_context);
            TripRepository = new TripRepository(_context);
            QueueRepository = new QueueRepository(_context);
            QueueItemRepository = new QueueItemRepository(_context);
            RouteRepository = new RouteRepository(_context);
            StationRepository = new StationRepository(_context);
            ReportRepository = new ReportRepository(_context);
            ReportReasonRepository = new ReportReasonRepository(_context);
            FavoriteRouteRepository = new FavoriteRouteRepository(_context); 
            StaffRepository = new StaffRepository(_context);
            UserRepository = new UserRepository(_context);
            DriverActivationRepository = new DriverActivationRepository(_context);
        }

        public async Task<int> CompleteAsync()
        {
            return await _context.SaveChangesAsync();
        }

        public void ClearTracker()
        {
            _context.ChangeTracker.Clear();
        }

        public bool IsUniqueConstraintViolation(Exception exception)
        {
            return HasSqlError(exception, 2601, 2627);
        }

        public bool IsForeignKeyViolation(Exception exception)
        {
            return HasSqlError(exception, 547);
        }

        public async Task ExecuteInTransactionAsync(Func<Task> action)
        {
            await using var tran = await _context.Database.BeginTransactionAsync();
            try
            {
                await action();
                await _context.SaveChangesAsync();
                await tran.CommitAsync();
            }
            catch
            {
                await tran.RollbackAsync();
                _context.ChangeTracker.Clear();
                throw;
            }
        }

        private static bool HasSqlError(Exception exception, params int[] errorNumbers)
        {
            for (var current = exception; current != null; current = current.InnerException)
            {
                if (current is SqlException sqlEx)
                {
                    foreach (SqlError error in sqlEx.Errors)
                    {
                        if (errorNumbers.Contains(error.Number))
                            return true;
                    }

                    if (errorNumbers.Contains(sqlEx.Number))
                        return true;
                }
            }

            return false;
        }
    }
}
