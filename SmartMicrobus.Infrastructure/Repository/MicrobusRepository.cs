using Microsoft.EntityFrameworkCore;
using SmartMicrobus.Core.Domain.Entities;
using SmartMicrobus.Core.DTO.Microbus;
using SmartMicrobus.Core.Enums;
using SmartMicrobus.Core.RepositoryContracts;
using SmartMicrobus.Infrastructure.Data;

namespace SmartMicrobus.Infrastructure.Repository
{
    public class MicrobusRepository : GenericRepository<Microbus>, IMicrobusRepository
    {
        private readonly ApplicationDbContext _context;
        public MicrobusRepository(ApplicationDbContext context) : base(context)
        {
            _context = context;
        }

        public async Task<Microbus?> LockByIdAsync(Guid microbusId)
        {
            return await _context.Microbuses
                .FromSqlInterpolated($"SELECT * FROM [Microbuses] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {microbusId}")
                .FirstOrDefaultAsync();
        }

        public async Task<bool> ExistsByRouteIdAsync(Guid routeId)
        {
            return await _context.Microbuses.AnyAsync(m => m.RouteId == routeId);
        }

        public async Task<bool> IsDriverAssignedToOtherMicrobusAsync(Guid driverId, Guid excludeMicrobusId)
        {
            return await _context.Microbuses
                .AsNoTracking()
                .AnyAsync(m => m.DriverId == driverId && m.Id != excludeMicrobusId);
        }

        public Task<List<Microbus>> GetActiveMicrobusesByStationAsync(Guid stationId) =>
            StationMicrobuses(stationId).Where(m => m.IsActive).ToListAsync();

        public Task<List<Microbus>> GetAllStationMicrobusesAsync(Guid stationId) =>
            StationMicrobuses(stationId).ToListAsync();

        private IQueryable<Microbus> StationMicrobuses(Guid stationId) =>
            _context.Microbuses.AsNoTracking()
                .Where(m => stationId != Guid.Empty && m.StationId == stationId);

        public async Task<Microbus?> GetByQrCodeAsync(string qrCode)
        {
            return await _context.Microbuses
                .Include(x => x.Route)
                .Include(x => x.Driver)
                    .ThenInclude(d => d!.ApplicationUser)
                .FirstOrDefaultAsync(x => x.QrCode == qrCode);
        }

        public async Task<ReportTargetResolution> ResolveReportTargetByPlateAsync(string plateNumber)
        {
            if (string.IsNullOrWhiteSpace(plateNumber))
                return ReportTargetResolution.NotFound();

            var normalizedPlate = plateNumber.Trim().ToLower();

            var matches = await _context.Microbuses
                .AsNoTracking()
                .Include(m => m.Driver)
                .Where(m => m.PlateNumber != null && m.PlateNumber.Trim().ToLower() == normalizedPlate)
                .Take(2)
                .ToListAsync();

            if (matches.Count == 0)
                return ReportTargetResolution.NotFound();

            if (matches.Count > 1)
                return ReportTargetResolution.Ambiguous();

            var microbus = matches[0];
            if (microbus.DriverId is null || microbus.Driver is null)
                return ReportTargetResolution.NotFound();

            if (!microbus.StationId.HasValue || microbus.StationId.Value == Guid.Empty ||
                !microbus.Driver.StationId.HasValue || microbus.Driver.StationId.Value == Guid.Empty ||
                microbus.StationId.Value != microbus.Driver.StationId.Value)
            {
                return ReportTargetResolution.Ambiguous();
            }

            return ReportTargetResolution.Found(
                microbus.Driver.Id,
                microbus.StationId.Value,
                microbus.PlateNumber.Trim());
        }

        public async Task<(IEnumerable<Microbus> Microbuses, int TotalCount)> GetFilteredMicrobusesAsync(Guid stationId, MicrobusQuery filter)
        {
            if (stationId == Guid.Empty)
                return (Enumerable.Empty<Microbus>(), 0);

            IQueryable<Microbus> query = StationMicrobuses(stationId)
                .Include(m => m.Driver)
                    .ThenInclude(d => d!.ApplicationUser)
                .Include(m => m.Route);

            // Search
            if (!string.IsNullOrWhiteSpace(filter.SearchString))
            {
                string search = filter.SearchString.Trim().ToLower();

                query = filter.SearchBy switch
                {
                    MicrobusSearchBy.PlateNumber =>
                        query.Where(m =>
                            m.PlateNumber.ToLower().Contains(search)),

                    MicrobusSearchBy.DriverName =>
                        query.Where(m =>
                            m.Driver != null &&
                            m.Driver.StationId == stationId &&
                            m.Driver.ApplicationUser.DisplayName
                                .ToLower()
                                .Contains(search)),

                    MicrobusSearchBy.Model =>
                        query.Where(m =>
                            m.Model.ToLower().Contains(search)),

                    MicrobusSearchBy.Color =>
                        query.Where(m =>
                            m.Color.ToLower().Contains(search)),

                    MicrobusSearchBy.Route =>
                        query.Where(m =>
                            m.Route.FromAr.ToLower().Contains(search) ||
                            m.Route.ToAr.ToLower().Contains(search)),

                    _ => query
                };
            }

            // Filters
            if (filter.IsActive.HasValue)
                query = query.Where(x => x.IsActive == filter.IsActive);

            if (filter.RouteId.HasValue)
                query = query.Where(x => x.RouteId == filter.RouteId);

            if (filter.DriverId.HasValue)
                query = query.Where(x =>
                    x.DriverId == filter.DriverId &&
                    x.Driver != null &&
                    x.Driver.StationId == stationId);

            // Sorting
            query = filter.SortBy switch
            {
                MicrobusSortBy.DriverName =>
                    filter.OrderOptions == SortOrderOptions.ASC
                        ? query.OrderBy(x => x.Driver != null && x.Driver.StationId == stationId ? x.Driver.ApplicationUser.DisplayName : null)
                        : query.OrderByDescending(x => x.Driver != null && x.Driver.StationId == stationId ? x.Driver.ApplicationUser.DisplayName : null),

                MicrobusSortBy.PassengerCount =>
                    filter.OrderOptions == SortOrderOptions.ASC
                        ? query.OrderBy(x => x.PassengerCount)
                        : query.OrderByDescending(x => x.PassengerCount),

                MicrobusSortBy.RouteName =>
                    filter.OrderOptions == SortOrderOptions.ASC
                        ? query.OrderBy(x => x.Route.FromAr)
                        : query.OrderByDescending(x => x.Route.FromAr),

                MicrobusSortBy.Model =>
                    filter.OrderOptions == SortOrderOptions.ASC
                        ? query.OrderBy(x => x.Model)
                        : query.OrderByDescending(x => x.Model),

                MicrobusSortBy.Color =>
                    filter.OrderOptions == SortOrderOptions.ASC
                        ? query.OrderBy(x => x.Color)
                        : query.OrderByDescending(x => x.Color),

                _ =>
                    filter.OrderOptions == SortOrderOptions.ASC
                        ? query.OrderBy(x => x.PlateNumber)
                        : query.OrderByDescending(x => x.PlateNumber)
            };

            var totalCount = await query.CountAsync();
            var pageNumber = filter.PageNumber < 1 ? 1 : filter.PageNumber;
            var pageSize = filter.PageSize < 1 ? 10 : filter.PageSize;

            var microbuses = await query
                .Skip((pageNumber - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();

            foreach (var microbus in microbuses)
            {
                SanitizeRelatedDriver(microbus, stationId);
            }

            return (microbuses, totalCount);
        }

        public async Task<Microbus?> GetByIdWithDetailsAsync(Guid microbusId, Guid stationId)
        {
            if (microbusId == Guid.Empty || stationId == Guid.Empty)
                return null;

            var microbus = await StationMicrobuses(stationId)
                .Include(m => m.Driver)
                    .ThenInclude(d => d!.ApplicationUser)
                .Include(m => m.Route)
                .FirstOrDefaultAsync(m => m.Id == microbusId);

            return microbus is null ? null : SanitizeRelatedDriver(microbus, stationId);
        }

        private static Microbus SanitizeRelatedDriver(Microbus microbus, Guid stationId)
        {
            if (microbus.Driver?.StationId != stationId)
            {
                microbus.Driver = null;
                microbus.DriverId = null;
                microbus.QrCode = null;
            }

            return microbus;
        }
    }
}
