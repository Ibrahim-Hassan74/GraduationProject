using Microsoft.AspNetCore.Identity;
using SmartMicrobus.Core.Domain.Entities;

namespace SmartMicrobus.Core.Domain.IdentityEntities
{
    public class ApplicationUser : IdentityUser<Guid>
    {
        public string DisplayName { get; set; } = string.Empty;
        public string? RefreshTokenHash { get; set; }
        public bool IsDeleted { get; set; }
        public DateTimeOffset RefreshTokenExpirationDateTime { get; set; }
        public Guid AuthVersion { get; set; } = Guid.NewGuid();
        public virtual Photo? Photo { get; set; }
        public virtual Staff? Staff { get; set; }

        public void RevokeSessions()
        {
            AuthVersion = Guid.NewGuid();
            RefreshTokenHash = null;
            RefreshTokenExpirationDateTime = DateTimeOffset.MinValue;
        }
    }
}
