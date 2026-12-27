using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NeverfadePos.Api.Entities;
namespace NeverfadePos.Api.Data.Configurations;

public sealed class SalonAppointmentConfiguration : IEntityTypeConfiguration<SalonAppointment>
{
    public void Configure(EntityTypeBuilder<SalonAppointment> b)
    {
        b.ToTable("salon_appointments",t=>{
            t.HasCheckConstraint("CK_salon_appointment_interval","\"StartUtc\" < \"EndUtc\" AND \"EndUtc\" <= \"BlockedUntilUtc\"");
            t.HasCheckConstraint("CK_salon_appointment_status","\"Status\" IN ('booked','cancelled','rescheduled','in_service','completed')");
            t.HasCheckConstraint("CK_salon_appointment_price","\"Price\" >= 0");
        });
        b.HasKey(x=>x.Id);
        b.HasIndex(x=>x.TransactionId).IsUnique();
        b.HasOne<Transaction>().WithMany().HasForeignKey(x=>x.TransactionId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x=>new{x.TenantId,x.RequestId}).IsUnique().HasDatabaseName("IX_salon_appt_request");
        b.HasIndex(x=>new{x.TenantId,x.StaffId,x.Status,x.StartUtc}).HasDatabaseName("IX_salon_appt_staff_start");
        b.HasIndex(x=>new{x.TenantId,x.OutletId,x.ChairId,x.Status,x.StartUtc}).HasDatabaseName("IX_salon_appt_chair_start");
        b.HasIndex(x=>new{x.TenantId,x.OutletId,x.StartUtc}).HasDatabaseName("IX_salon_appt_outlet_start");
        b.Property(x=>x.Price).HasPrecision(18,2);
        b.Property(x=>x.CommissionPercentSnapshot).HasPrecision(5,2);
        b.Property(x=>x.CommissionAmount).HasPrecision(18,2);
        b.Property(x=>x.RequestHash).HasMaxLength(64);
        b.Property(x=>x.ProductName).HasMaxLength(200);
        b.Property(x=>x.StaffName).HasMaxLength(200);
        b.Property(x=>x.CustomerName).HasMaxLength(200);
        b.Property(x=>x.ChairCode).HasMaxLength(30);
        b.Property(x=>x.Status).HasMaxLength(20);
        b.Property(x=>x.CancellationReason).HasMaxLength(200);
        b.HasOne<Tenant>().WithMany().HasForeignKey(x=>x.TenantId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Outlet>().WithMany().HasForeignKey(x=>x.OutletId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Product>().WithMany().HasForeignKey(x=>x.ProductId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Karyawan>().WithMany().HasForeignKey(x=>x.StaffId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Customer>().WithMany().HasForeignKey(x=>x.CustomerId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<User>().WithMany().HasForeignKey(x=>x.CreatedBy).OnDelete(DeleteBehavior.Restrict);
    }
}
