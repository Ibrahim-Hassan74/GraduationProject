

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SmartMicrobus.Core.Domain.Entities;

namespace SmartMicrobus.Infrastructure.Data.Configuration
{
    public class TripConfiguration : IEntityTypeConfiguration<Trip>
    {
        private const string StartedTripFilter = "[Status] = 1";

        public void Configure(EntityTypeBuilder<Trip> builder)
        {
            builder.HasKey(t => t.Id);

            builder.Property(t => t.Status)
                .IsRequired();

            builder.Property(t => t.StartedAt)
                .IsRequired();

            builder.Property(t => t.ScheduledJobId)
                .HasMaxLength(128);

            builder.Property(t => t.CompletionReason)
                .HasMaxLength(32);

            builder.Property(t => t.ExtensionReason).HasMaxLength(500);
            builder.Property(t => t.ReviewReason).HasMaxLength(500);

            builder.HasOne(t => t.Driver)
                .WithMany()
                .HasForeignKey(t => t.DriverId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.HasOne(t => t.Route)
                .WithMany(r => r.Trips)
                .HasForeignKey(t => t.RouteId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.Property(t => t.TotalAmount)
                .HasPrecision(18, 4);

            builder.HasIndex(t => t.DriverId);
            builder.HasIndex(t => t.MicrobusId);

            builder.HasIndex(t => t.DriverId, "IX_Trips_Started_DriverId")
                .IsUnique()
                .HasFilter(StartedTripFilter);

            builder.HasIndex(t => t.MicrobusId, "IX_Trips_Started_MicrobusId")
                .IsUnique()
                .HasFilter(StartedTripFilter);
        }
    }
}
