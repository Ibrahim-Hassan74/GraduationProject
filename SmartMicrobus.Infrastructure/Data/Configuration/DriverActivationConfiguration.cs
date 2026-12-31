using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SmartMicrobus.Core.Domain.Entities;

namespace SmartMicrobus.Infrastructure.Data.Configuration
{
    public class DriverActivationConfiguration : IEntityTypeConfiguration<DriverActivation>
    {
        public void Configure(EntityTypeBuilder<DriverActivation> builder)
        {
            builder.ToTable("DriverActivations");

            builder.HasKey(a => a.UserId);

            builder.Property(a => a.UserId)
                .ValueGeneratedNever();

            builder.Property(a => a.AttemptId)
                .IsRequired();

            builder.HasIndex(a => a.AttemptId)
                .IsUnique();

            builder.Property(a => a.PhoneNumber)
                .IsRequired()
                .HasMaxLength(32);

            builder.Property(a => a.LicenseNumber)
                .IsRequired()
                .HasMaxLength(50);

            builder.Property(a => a.AuthVersion)
                .IsRequired();

            builder.Property(a => a.PendingPasswordHash)
                .IsRequired()
                .HasMaxLength(1024);

            builder.Property(a => a.OtpVerifierHash)
                .IsRequired()
                .HasMaxLength(1024);

            builder.Property(a => a.DeliveryStatus)
                .IsRequired();

            builder.Property(a => a.FailedAttempts)
                .IsRequired();

            builder.Property(a => a.CreatedAt)
                .IsRequired();

            builder.Property(a => a.ExpiresAt)
                .IsRequired();

            builder.Property(a => a.CooldownUntil)
                .IsRequired();

            builder.Property(a => a.DeliveredAt);

            builder.HasOne(a => a.ApplicationUser)
                .WithOne()
                .HasForeignKey<DriverActivation>(a => a.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        }
    }
}
