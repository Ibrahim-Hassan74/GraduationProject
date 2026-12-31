using SmartMicrobus.Core.Domain.IdentityEntities;

namespace SmartMicrobus.Core.Domain.Entities
{
    public class Driver : BaseEntity<Guid>
    {
        // Explicit owner. Legacy rows stay unscoped until their ownership is verified.
        public Guid? StationId { get; set; }

        public string LicenseNumber { get; set; }
        public ApplicationUser ApplicationUser { get; set; }
        public virtual Microbus? Microbus { get; set; }
    }
}
