using SmartMicrobus.Core.Domain.Entities;

namespace SmartMicrobus.Core.RepositoryContracts
{
    public interface IDriverRepository : IGenericRepository<Driver>
    {
        Task<Driver?> LockByIdAsync(Guid driverId);
        Task<Driver?> GetDriverByLicense(string licenseNumber);
        Task<Driver?> GetDriverByPlateNumber(string plateNumber);
        Task<List<Driver>> GetDriversByStationAsync(Guid stationId);
        Task<(List<Driver> Drivers, int TotalCount)> GetPaginatedByStationAsync(Guid stationId, SmartMicrobus.Core.DTO.Driver.DriverQuery query);
    }
}
