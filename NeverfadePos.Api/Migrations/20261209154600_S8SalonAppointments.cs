using System;
using Microsoft.EntityFrameworkCore.Migrations;
#nullable disable
namespace NeverfadePos.Api.Migrations;
public partial class S8SalonAppointments : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(name: "salon_appointments", columns: table => new
        {
            Id=table.Column<Guid>(type:"uuid",nullable:false),
            TenantId=table.Column<Guid>(type:"uuid",nullable:false),
            OutletId=table.Column<Guid>(type:"uuid",nullable:false),
            ProductId=table.Column<Guid>(type:"uuid",nullable:false),
            StaffId=table.Column<Guid>(type:"uuid",nullable:false),
            ChairId=table.Column<Guid>(type:"uuid",nullable:false),
            CustomerId=table.Column<Guid>(type:"uuid",nullable:false),
            CreatedBy=table.Column<Guid>(type:"uuid",nullable:false),
            RequestId=table.Column<Guid>(type:"uuid",nullable:false),
            CreatedAt=table.Column<DateTime>(type:"timestamp with time zone",nullable:false),
            StartUtc=table.Column<DateTime>(type:"timestamp with time zone",nullable:false),
            EndUtc=table.Column<DateTime>(type:"timestamp with time zone",nullable:false),
            BlockedUntilUtc=table.Column<DateTime>(type:"timestamp with time zone",nullable:false),
            CancelledAt=table.Column<DateTime>(type:"timestamp with time zone",nullable:true),
            RequestHash=table.Column<string>(type:"character varying(64)",maxLength:64,nullable:false),
            ProductName=table.Column<string>(type:"character varying(200)",maxLength:200,nullable:false),
            StaffName=table.Column<string>(type:"character varying(200)",maxLength:200,nullable:false),
            ChairCode=table.Column<string>(type:"character varying(30)",maxLength:30,nullable:false),
            CustomerName=table.Column<string>(type:"character varying(200)",maxLength:200,nullable:false),
            Status=table.Column<string>(type:"character varying(20)",maxLength:20,nullable:false),
            CancellationReason=table.Column<string>(type:"character varying(200)",maxLength:200,nullable:true),
            Price=table.Column<decimal>(type:"numeric(18,2)",precision:18,scale:2,nullable:false)
        }, constraints: table =>
        {
            table.PrimaryKey("PK_salon_appointments",x=>x.Id);
            table.ForeignKey("FK_salon_appointments_tenants_TenantId",x=>x.TenantId,"tenants","Id",onDelete:ReferentialAction.Restrict);
            table.ForeignKey("FK_salon_appointments_outlets_OutletId",x=>x.OutletId,"outlets","Id",onDelete:ReferentialAction.Restrict);
            table.ForeignKey("FK_salon_appointments_products_ProductId",x=>x.ProductId,"products","Id",onDelete:ReferentialAction.Restrict);
            table.ForeignKey("FK_salon_appointments_karyawans_StaffId",x=>x.StaffId,"karyawans","Id",onDelete:ReferentialAction.Restrict);
            table.ForeignKey("FK_salon_appointments_customers_CustomerId",x=>x.CustomerId,"customers","Id",onDelete:ReferentialAction.Restrict);
            table.ForeignKey("FK_salon_appointments_users_CreatedBy",x=>x.CreatedBy,"users","Id",onDelete:ReferentialAction.Restrict);
            table.CheckConstraint("CK_salon_appointment_interval","\"StartUtc\" < \"EndUtc\" AND \"EndUtc\" <= \"BlockedUntilUtc\"");
            table.CheckConstraint("CK_salon_appointment_status","\"Status\" IN ('booked','cancelled')");
            table.CheckConstraint("CK_salon_appointment_price","\"Price\" >= 0");
        });
        migrationBuilder.CreateIndex("IX_salon_appointments_OutletId","salon_appointments","OutletId");
        migrationBuilder.CreateIndex("IX_salon_appointments_ProductId","salon_appointments","ProductId");
        migrationBuilder.CreateIndex("IX_salon_appointments_StaffId","salon_appointments","StaffId");
        migrationBuilder.CreateIndex("IX_salon_appointments_CustomerId","salon_appointments","CustomerId");
        migrationBuilder.CreateIndex("IX_salon_appointments_CreatedBy","salon_appointments","CreatedBy");
        migrationBuilder.CreateIndex("IX_salon_appt_request","salon_appointments",new[]{"TenantId","RequestId"},unique:true);
        migrationBuilder.CreateIndex("IX_salon_appt_staff_start","salon_appointments",new[]{"TenantId","StaffId","Status","StartUtc"});
        migrationBuilder.CreateIndex("IX_salon_appt_chair_start","salon_appointments",new[]{"TenantId","OutletId","ChairId","Status","StartUtc"});
        migrationBuilder.CreateIndex("IX_salon_appt_outlet_start","salon_appointments",new[]{"TenantId","OutletId","StartUtc"});
    }
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$ BEGIN
              IF EXISTS (SELECT 1 FROM salon_appointments) THEN
                RAISE EXCEPTION 'Salon booking history exists; use compatible forward migration.';
              END IF;
            END $$;
            """);
        migrationBuilder.DropTable("salon_appointments");
    }
}
