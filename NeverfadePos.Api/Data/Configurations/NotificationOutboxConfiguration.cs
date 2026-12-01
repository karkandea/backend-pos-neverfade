using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NeverfadePos.Api.Entities;

namespace NeverfadePos.Api.Data.Configurations;

public sealed class NotificationOutboxConfiguration : IEntityTypeConfiguration<NotificationOutbox>
{
    public void Configure(EntityTypeBuilder<NotificationOutbox> b)
    {
        b.ToTable("notification_outbox", t => {
            t.HasCheckConstraint("CK_notification_outbox_state", "\"State\" IN ('queued','sending','retry','accepted','unknown','failed','delivered')");
            t.HasCheckConstraint("CK_notification_outbox_attempts", "\"Attempts\" >= 0");
        });
        b.HasKey(x => x.Id);
        b.HasIndex(x => new { x.TenantId, x.EventId, x.Recipient, x.Template }).IsUnique();
        b.HasIndex(x => new { x.TenantId, x.State, x.NextAttemptAt });
        b.Property(x => x.Template).HasMaxLength(50).IsRequired();
        b.Property(x => x.Recipient).HasMaxLength(32).IsRequired();
        b.Property(x => x.DeviceId).HasMaxLength(220).IsRequired();
        b.Property(x => x.Message).HasMaxLength(12000).IsRequired();
        b.Property(x => x.State).HasMaxLength(20).IsRequired();
        b.Property(x => x.ProviderMessageId).HasMaxLength(220);
        b.Property(x => x.ErrorCode).HasMaxLength(80);
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Outlet>().WithMany().HasForeignKey(x => x.OutletId).OnDelete(DeleteBehavior.Restrict);
    }
}
