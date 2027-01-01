
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SmartMicrobus.Core.Domain.Entities;

namespace SmartMicrobus.Infrastructure.Data.Configuration
{
    public class QueueItemConfiguration: IEntityTypeConfiguration<QueueItem>
    {
        private const string ActiveQueueItemFilter = "[LeftAt] IS NULL AND [Status] IN (1, 2)";

        public void Configure(EntityTypeBuilder<QueueItem> builder)
        {
            builder.HasKey(q => q.Id);

            builder.Property(q => q.Sequence)
                .HasColumnName("Position")
                .HasColumnType("bigint")
                .IsRequired();

            builder.Property(q => q.Status)
                .IsRequired();

            builder.Property(q => q.JoinedAt)
                .IsRequired();

            builder.HasOne(q => q.Queue)
                .WithMany(q => q.Items)
                .HasForeignKey(q => q.QueueId)
                .OnDelete(DeleteBehavior.Cascade);

            builder.HasOne(q => q.Driver)
                .WithMany()
                .HasForeignKey(q => q.DriverId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.HasIndex(q => q.DriverId, "IX_QueueItems_Active_DriverId")
                .IsUnique()
                .HasFilter(ActiveQueueItemFilter);

            builder.HasIndex(q => q.MicrobusId, "IX_QueueItems_Active_MicrobusId")
                .IsUnique()
                .HasFilter(ActiveQueueItemFilter);

            builder.HasIndex(q => new { q.QueueId, q.Sequence }, "IX_QueueItems_Active_QueueId_Position")
                .IsUnique()
                .HasFilter(ActiveQueueItemFilter);
        }
    }
}
