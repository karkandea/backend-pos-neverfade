using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NeverfadePos.Api.Entities;

namespace NeverfadePos.Api.Data.Configurations;

public sealed class RegisterShiftConfiguration : IEntityTypeConfiguration<RegisterShift>
{
    public void Configure(EntityTypeBuilder<RegisterShift> b)
    {
        b.ToTable("register_shifts", t => {
            t.HasCheckConstraint("CK_register_shifts_opening", "\"OpeningCash\" >= 0");
            t.HasCheckConstraint("CK_register_shifts_close", "(\"ClosedAt\" IS NULL AND \"ActualCash\" IS NULL AND \"ExpectedCash\" IS NULL AND \"Difference\" IS NULL AND \"ClosedByUserId\" IS NULL) OR (\"ClosedAt\" IS NOT NULL AND \"ActualCash\" >= 0 AND \"ActualCash\" IS NOT NULL AND \"ExpectedCash\" IS NOT NULL AND \"Difference\" = \"ActualCash\" - \"ExpectedCash\" AND \"Difference\" IS NOT NULL AND \"ClosedByUserId\" IS NOT NULL)");
        });
        b.HasKey(x => x.Id);
        b.HasIndex(x => new { x.TenantId, x.OpenRequestId }).IsUnique();
        b.HasIndex(x => new { x.TenantId, x.OutletId, x.CashierId }).IsUnique().HasFilter("\"ClosedAt\" IS NULL");
        b.HasIndex(x => new { x.TenantId, x.OutletId, x.CreatedAt });
        b.Property(x => x.OpeningCash).HasPrecision(18,2);
        b.Property(x => x.ExpectedCash).HasPrecision(18,2);
        b.Property(x => x.ActualCash).HasPrecision(18,2);
        b.Property(x => x.Difference).HasPrecision(18,2);
        b.Property(x => x.CloseReason).HasMaxLength(200);
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Outlet>().WithMany().HasForeignKey(x => x.OutletId).OnDelete(DeleteBehavior.Restrict);
    }
}
public sealed class CashMovementConfiguration : IEntityTypeConfiguration<CashMovement>
{
    public void Configure(EntityTypeBuilder<CashMovement> b)
    {
        b.ToTable("cash_movements", t => {
            t.HasCheckConstraint("CK_cash_movements_amount", "\"Amount\" > 0");
            t.HasCheckConstraint("CK_cash_movements_kind", "(\"Kind\" = 'sale' AND \"TransactionId\" IS NOT NULL AND \"RetailReturnId\" IS NULL) OR (\"Kind\" = 'refund' AND \"RetailReturnId\" IS NOT NULL AND \"TransactionId\" IS NULL) OR (\"Kind\" IN ('cash_in','cash_out') AND \"TransactionId\" IS NULL AND \"RetailReturnId\" IS NULL)");
        });
        b.HasKey(x => x.Id);
        b.HasIndex(x => new { x.TenantId, x.RequestId }).IsUnique();
        b.HasIndex(x => x.TransactionId).IsUnique().HasFilter("\"TransactionId\" IS NOT NULL");
        b.HasIndex(x => x.RetailReturnId).IsUnique().HasFilter("\"RetailReturnId\" IS NOT NULL");
        b.Property(x => x.Amount).HasPrecision(18,2);
        b.Property(x => x.Kind).HasMaxLength(20).IsRequired();
        b.Property(x => x.Reason).HasMaxLength(200).IsRequired();
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<RegisterShift>().WithMany().HasForeignKey(x => x.RegisterShiftId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Transaction>().WithMany().HasForeignKey(x => x.TransactionId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<RetailReturn>().WithMany().HasForeignKey(x => x.RetailReturnId).OnDelete(DeleteBehavior.Restrict);
    }
}
