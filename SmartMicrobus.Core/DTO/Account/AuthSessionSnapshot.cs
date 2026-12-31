using SmartMicrobus.Core.Enums;

namespace SmartMicrobus.Core.DTO.Account
{
    public sealed class AuthSessionSnapshot
    {
        public Guid AuthVersion { get; init; }
        public bool IsDeleted { get; init; }
        public bool PhoneNumberConfirmed { get; init; }
        public DateTimeOffset? LockoutEnd { get; init; }
        public IReadOnlyList<string> Roles { get; init; } = [];
        public Guid? ManagerStationId { get; init; }
        public Guid? StaffStationId { get; init; }

        public bool HasRole(string role) => Roles.Contains(role, StringComparer.OrdinalIgnoreCase);

        // IsAccountEligible requires both assignments to agree for dual-role accounts.
        public Guid? StationId => HasRole(nameof(UserRole.Manager)) ? ManagerStationId :
            HasRole(nameof(UserRole.Staff)) ? StaffStationId : null;

        public bool IsAccountEligible(DateTimeOffset now) =>
            !IsDeleted && PhoneNumberConfirmed && !(LockoutEnd > now) &&
            (!HasRole(nameof(UserRole.Manager)) || ManagerStationId.GetValueOrDefault() != Guid.Empty) &&
            (!HasRole(nameof(UserRole.Staff)) || StaffStationId.GetValueOrDefault() != Guid.Empty) &&
            (!HasRole(nameof(UserRole.Manager)) || !HasRole(nameof(UserRole.Staff)) || ManagerStationId == StaffStationId);
    }
}
