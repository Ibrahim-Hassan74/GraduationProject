using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SmartMicrobus.Core.Domain.IdentityEntities;

namespace SmartMicrobus.Infrastructure.Data.Configuration
{
    public class ApplicationUserConfiguration : IEntityTypeConfiguration<ApplicationUser>
    {
        public void Configure(EntityTypeBuilder<ApplicationUser> builder)
        {
            builder.Property(u => u.RefreshTokenHash)
                .HasMaxLength(64);

            builder.Property(u => u.AuthVersion)
                .IsRequired()
                .HasDefaultValueSql("NEWID()");
        }
    }
}
