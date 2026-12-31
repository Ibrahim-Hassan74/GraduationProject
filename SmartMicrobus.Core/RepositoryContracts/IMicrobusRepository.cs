using SmartMicrobus.Core.Domain.Entities;
using SmartMicrobus.Core.DTO.Microbus;

namespace SmartMicrobus.Core.RepositoryContracts
{
    public enum ReportTargetLookupStatus
    {
        Found,
        NotFound,
        Ambiguous
    }

    public sealed record ReportTargetResolution(
        ReportTargetLookupStatus Status,
        Guid? DriverId = null,
        Guid? StationId = null,
        string? PlateNumber = null)
    {
        public static ReportTargetResolution Found(Guid driverId, Guid stationId, string plateNumber) =>
            new(ReportTargetLookupStatus.Found, driverId, stationId, plateNumber);

        public static ReportTargetResolution NotFound() =>
            new(ReportTargetLookupStatus.NotFound);

        public static ReportTargetResolution Ambiguous() =>
            new(ReportTargetLookupStatus.Ambiguous);
    }

    public interface IMicrobusRepository : IGenericRepository<Microbus>
    {
        Task<Microbus?> LockByIdAsync(Guid microbusId);
        Task<bool> ExistsByRouteIdAsync(Guid routeId);
        Task<bool> IsDriverAssignedToOtherMicrobusAsync(Guid driverId, Guid excludeMicrobusId);
        Task<Microbus?> GetByQrCodeAsync(string qrCode);
        Task<ReportTargetResolution> ResolveReportTargetByPlateAsync(string plateNumber);

        Task<List<Microbus>> GetAllStationMicrobusesAsync(Guid stationId);
        Task<List<Microbus>> GetActiveMicrobusesByStationAsync(Guid stationId);
        Task<(IEnumerable<Microbus> Microbuses, int TotalCount)> GetFilteredMicrobusesAsync(Guid stationId, MicrobusQuery filter);
        Task<Microbus?> GetByIdWithDetailsAsync(Guid microbusId, Guid stationId);
    }
}