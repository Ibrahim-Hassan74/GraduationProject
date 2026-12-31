using SmartMicrobus.Core.Domain.Entities;

namespace SmartMicrobus.Core.RepositoryContracts
{
    public interface IDriverRepository : IGenericRepository<Driver>
    {
        Task<Driver?> LockByIdAsync(Guid driverId);
        Task<Driver?> GetByIdForStationAsync(Guid driverId, Guid stationId);
        Task<Driver?> GetDriverByLicense(string licenseNumber, Guid stationId);
        Task<Driver?> GetDriverByPlateNumber(string plateNumber, Guid stationId);
        Task<List<Driver>> GetDriversByStationAsync(Guid stationId);
        Task<(List<Driver> Drivers, int TotalCount)> GetPaginatedByStationAsync(Guid stationId, SmartMicrobus.Core.DTO.Driver.DriverQuery query);
    }
}
