using SmartMicrobus.Core.Domain.IdentityEntities;

namespace SmartMicrobus.Core.Domain.Entities
{
    public enum DriverActivationDeliveryStatus
    {
        Pending = 0,
        Delivered = 1,
        Failed = 2
    }

    public class DriverActivation
    {
        public Guid UserId { get; set; }
        public Guid AttemptId { get; set; }
        public string PhoneNumber { get; set; } = string.Empty;
        public string LicenseNumber { get; set; } = string.Empty;
        public Guid AuthVersion { get; set; }
        public string PendingPasswordHash { get; set; } = string.Empty;
        public string OtpVerifierHash { get; set; } = string.Empty;
        public DriverActivationDeliveryStatus DeliveryStatus { get; set; }
        public int FailedAttempts { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public DateTimeOffset ExpiresAt { get; set; }
        public DateTimeOffset CooldownUntil { get; set; }
        public DateTimeOffset? DeliveredAt { get; set; }
        public virtual ApplicationUser ApplicationUser { get; set; } = null!;
    }
}
