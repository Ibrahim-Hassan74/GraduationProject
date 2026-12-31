using Microsoft.EntityFrameworkCore;
using SmartMicrobus.Core.Domain.Entities;
using SmartMicrobus.Core.DTO.Driver;
using SmartMicrobus.Core.Enums;
using SmartMicrobus.Core.RepositoryContracts;
using SmartMicrobus.Infrastructure.Data;

namespace SmartMicrobus.Infrastructure.Repository
{
    public class DriverRepository(ApplicationDbContext context) : GenericRepository<Driver>(context) ,IDriverRepository
    {
        public async Task<Driver?> LockByIdAsync(Guid driverId)
        {
            return await context.Drivers
                .FromSqlInterpolated($"SELECT * FROM [Drivers] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {driverId}")
                .Include(d => d.ApplicationUser)
                .FirstOrDefaultAsync();
        }

        private IQueryable<Driver> StationDrivers(Guid stationId) =>
            context.Drivers.AsNoTracking()
                .Include(d => d.ApplicationUser)
                .Include(d => d.Microbus)
                    .ThenInclude(m => m!.Route)
                .Where(d => d.StationId == stationId);

        public async Task<Driver?> GetByIdForStationAsync(Guid driverId, Guid stationId)
        {
            if (driverId == Guid.Empty || stationId == Guid.Empty)
                return null;

            var driver = await StationDrivers(stationId)
                .FirstOrDefaultAsync(d => d.Id == driverId);

            return driver is null ? null : SanitizeRelatedMicrobus(driver, stationId);
        }

        public async Task<Driver?> GetDriverByLicense(string licenseNumber, Guid stationId)
        {
            if (stationId == Guid.Empty || string.IsNullOrWhiteSpace(licenseNumber))
                return null;

            var normalizedLicense = licenseNumber.Trim();
            var driver = await StationDrivers(stationId)
                .FirstOrDefaultAsync(d =>
                    d.LicenseNumber == normalizedLicense);

            return driver is null ? null : SanitizeRelatedMicrobus(driver, stationId);
        }

        public async Task<Driver?> GetDriverByPlateNumber(string plateNumber, Guid stationId)
        {
            if (stationId == Guid.Empty || string.IsNullOrWhiteSpace(plateNumber))
                return null;

            var normalizedPlate = plateNumber.Trim().ToLower();
            return await StationDrivers(stationId)
                .FirstOrDefaultAsync(d =>
                    d.Microbus != null &&
                    d.Microbus.StationId == stationId &&
                    d.Microbus.PlateNumber.Trim().ToLower() == normalizedPlate);
        }

        public async Task<List<Driver>> GetDriversByStationAsync(Guid stationId)
        {
            if (stationId == Guid.Empty)
                return new List<Driver>();

            var drivers = await StationDrivers(stationId)
                .ToListAsync();

            foreach (var driver in drivers)
            {
                SanitizeRelatedMicrobus(driver, stationId);
            }

            return drivers;
        }

        public async Task<(List<Driver> Drivers, int TotalCount)> GetPaginatedByStationAsync(Guid stationId, DriverQuery queryObj)
        {
            if (stationId == Guid.Empty)
                return (new List<Driver>(), 0);

            var query = StationDrivers(stationId);

            if (!string.IsNullOrWhiteSpace(queryObj.Search))
            {
                var search = queryObj.Search.Trim().ToLower();
                query = query.Where(d =>
                    (d.ApplicationUser.DisplayName != null && d.ApplicationUser.DisplayName.ToLower().Contains(search)) ||
                    (d.LicenseNumber != null && d.LicenseNumber.ToLower().Contains(search)) ||
                    (d.Microbus != null && d.Microbus.StationId == stationId && (
                        (d.Microbus.PlateNumber != null && d.Microbus.PlateNumber.ToLower().Contains(search)) ||
                        (d.Microbus.Route != null && (
                            (d.Microbus.Route.FromEn != null && d.Microbus.Route.FromEn.ToLower().Contains(search)) ||
                            (d.Microbus.Route.FromAr != null && d.Microbus.Route.FromAr.ToLower().Contains(search)) ||
                            (d.Microbus.Route.ToEn != null && d.Microbus.Route.ToEn.ToLower().Contains(search)) ||
                            (d.Microbus.Route.ToAr != null && d.Microbus.Route.ToAr.ToLower().Contains(search)))))));
            }

            var isDescending = queryObj.SortOrder == SortOrderOptions.DESC;

            query = queryObj.SortBy switch
            {
                DriverSortBy.DriverName => isDescending
                    ? query.OrderByDescending(d => d.ApplicationUser.DisplayName)
                    : query.OrderBy(d => d.ApplicationUser.DisplayName),

                DriverSortBy.LicenseNumber => isDescending
                    ? query.OrderByDescending(d => d.LicenseNumber)
                    : query.OrderBy(d => d.LicenseNumber),

                DriverSortBy.PlateNumber => isDescending
                    ? query.OrderByDescending(d => d.Microbus != null && d.Microbus.StationId == stationId ? d.Microbus.PlateNumber : null)
                    : query.OrderBy(d => d.Microbus != null && d.Microbus.StationId == stationId ? d.Microbus.PlateNumber : null),

                _ => query.OrderBy(d => d.ApplicationUser.DisplayName)
            };

            var totalCount = await query.CountAsync();
            var pageNumber = queryObj.PageNumber < 1 ? 1 : queryObj.PageNumber;
            var pageSize = queryObj.PageSize < 1 ? 10 : queryObj.PageSize;

            var drivers = await query
                .Skip((pageNumber - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();

            foreach (var driver in drivers)
            {
                SanitizeRelatedMicrobus(driver, stationId);
            }

            return (drivers, totalCount);
        }

        private static Driver SanitizeRelatedMicrobus(Driver driver, Guid stationId)
        {
            if (driver.Microbus != null && driver.Microbus.StationId != stationId)
            {
                driver.Microbus = null;
            }

            return driver;
        }
    }
}
