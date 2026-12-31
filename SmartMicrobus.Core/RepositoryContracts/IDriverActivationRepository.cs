using SmartMicrobus.Core.Domain.Entities;
using SmartMicrobus.Core.Domain.IdentityEntities;

namespace SmartMicrobus.Core.RepositoryContracts
{
    public enum DriverActivationLookupStatus
    {
        NotFound = 0,
        Found = 1,
        Ambiguous = 2
    }

    public sealed class DriverActivationAccountState
    {
        public required ApplicationUser User { get; init; }
        public Driver? Driver { get; init; }
        public DriverActivation? Activation { get; init; }
        public bool HasPassenger { get; init; }
        public bool HasManager { get; init; }
        public bool HasStaff { get; init; }
        public required IReadOnlyList<string> Roles { get; init; }
    }

    public sealed class DriverActivationLookupResult
    {
        public DriverActivationLookupStatus Status { get; init; }
        public DriverActivationAccountState? Account { get; init; }

        public static DriverActivationLookupResult NotFound() =>
            new() { Status = DriverActivationLookupStatus.NotFound };

        public static DriverActivationLookupResult Ambiguous() =>
            new() { Status = DriverActivationLookupStatus.Ambiguous };

        public static DriverActivationLookupResult Found(DriverActivationAccountState account) =>
            new() { Status = DriverActivationLookupStatus.Found, Account = account };
    }

    public interface IDriverActivationRepository
    {
        Task<bool> HasPhoneOrUserNameConflictAsync(string normalizedPhone);
        Task<DriverActivationLookupResult> LockAccountByPhoneAsync(string normalizedPhone);
        Task<bool> CompleteDeliveryAsync(Guid userId, Guid attemptId, bool sent, DateTimeOffset now);

        void Add(DriverActivation activation);

        void Remove(DriverActivation activation);

        Task RemoveLegacyOtpTokensAsync(Guid userId);
    }
}
