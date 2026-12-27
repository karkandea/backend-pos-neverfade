using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NeverfadePos.Api.Entities;
namespace NeverfadePos.Api.Data.Configurations;
public sealed class SalonWaitlistEntryConfiguration : IEntityTypeConfiguration<SalonWaitlistEntry>
{
    public void Configure(EntityTypeBuilder<SalonWaitlistEntry> b)
    {
        b.ToTable("salon_waitlist",t=>{
            t.HasCheckConstraint("CK_salon_waitlist_status","\"Status\" IN ('waiting','cancelled','booked')");
            t.HasCheckConstraint("CK_salon_waitlist_link","(\"Status\" = 'booked') = (\"AppointmentId\" IS NOT NULL)");
        });
        b.HasKey(x=>x.Id);
        b.HasIndex(x=>new{x.TenantId,x.RequestId}).IsUnique();
        b.HasIndex(x=>new{x.TenantId,x.OutletId,x.Date,x.CustomerId,x.ProductId}).IsUnique().HasFilter("\"Status\" = 'waiting'");
        b.HasIndex(x=>new{x.TenantId,x.OutletId,x.Date,x.Status,x.CreatedAt});
        b.HasIndex(x=>x.AppointmentId).IsUnique();
        b.Property(x=>x.Status).HasMaxLength(20);
        b.Property(x=>x.ProductName).HasMaxLength(200);
        b.Property(x=>x.CustomerName).HasMaxLength(200);
        b.HasOne<Tenant>().WithMany().HasForeignKey(x=>x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Outlet>().WithMany().HasForeignKey(x=>x.OutletId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Product>().WithMany().HasForeignKey(x=>x.ProductId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Customer>().WithMany().HasForeignKey(x=>x.CustomerId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<User>().WithMany().HasForeignKey(x=>x.CreatedBy).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<SalonAppointment>().WithMany().HasForeignKey(x=>x.AppointmentId).OnDelete(DeleteBehavior.Restrict);
    }
}
