using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NeverfadePos.Api.Entities;

namespace NeverfadePos.Api.Data.Configurations;

public sealed class StockTransferConfiguration : IEntityTypeConfiguration<StockTransfer>
{
    public void Configure(EntityTypeBuilder<StockTransfer> b)
    {
        b.ToTable("stock_transfers", t =>
        {
            t.HasCheckConstraint("CK_stock_transfers_outlets", "\"SourceOutletId\" <> \"DestinationOutletId\"");
            t.HasCheckConstraint("CK_stock_transfers_status", "\"Status\" IN ('in_transit','received','received_with_discrepancy')");
        });
        b.HasKey(x => x.Id);
        b.HasIndex(x => new { x.TenantId, x.RequestId }).IsUnique();
        b.HasIndex(x => new { x.TenantId, x.SourceOutletId, x.CreatedAt });
        b.HasIndex(x => new { x.TenantId, x.DestinationOutletId, x.CreatedAt });
        b.Property(x => x.Status).HasMaxLength(32).IsRequired();
        b.Property(x => x.Reason).HasMaxLength(200).IsRequired();
        b.Property(x => x.DiscrepancyReason).HasMaxLength(200);
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Outlet>().WithMany().HasForeignKey(x => x.SourceOutletId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Outlet>().WithMany().HasForeignKey(x => x.DestinationOutletId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.StockTransferId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class StockTransferLineConfiguration : IEntityTypeConfiguration<StockTransferLine>
{
    public void Configure(EntityTypeBuilder<StockTransferLine> b)
    {
        b.ToTable("stock_transfer_lines", t =>
        {
            t.HasCheckConstraint("CK_stock_transfer_lines_qty", "\"SentQuantity\" > 0 AND (\"ReceivedQuantity\" IS NULL OR (\"ReceivedQuantity\" >= 0 AND \"ReceivedQuantity\" <= \"SentQuantity\"))");
        });
        b.HasKey(x => x.Id);
        b.HasIndex(x => new { x.StockTransferId, x.ProductId }).IsUnique().HasFilter("\"ProductVariantId\" IS NULL");
        b.HasIndex(x => new { x.StockTransferId, x.ProductId, x.ProductVariantId }).IsUnique().HasFilter("\"ProductVariantId\" IS NOT NULL");
        b.Property(x => x.Sku).HasMaxLength(100).IsRequired();
        b.Property(x => x.Label).HasMaxLength(200).IsRequired();
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ProductVariant>().WithMany().HasForeignKey(x => x.ProductVariantId).OnDelete(DeleteBehavior.Restrict);
    }
}
