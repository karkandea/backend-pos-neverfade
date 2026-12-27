using System;
using Microsoft.EntityFrameworkCore.Migrations;
#nullable disable
namespace NeverfadePos.Api.Migrations;
public partial class S8SalonWaitlist : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(name:"salon_waitlist",columns:table=>new
        {
            Id=table.Column<Guid>(type:"uuid",nullable:false),
            TenantId=table.Column<Guid>(type:"uuid",nullable:false),
            OutletId=table.Column<Guid>(type:"uuid",nullable:false),
            ProductId=table.Column<Guid>(type:"uuid",nullable:false),
            CustomerId=table.Column<Guid>(type:"uuid",nullable:false),
            CreatedBy=table.Column<Guid>(type:"uuid",nullable:false),
            RequestId=table.Column<Guid>(type:"uuid",nullable:false),
            AppointmentId=table.Column<Guid>(type:"uuid",nullable:true),
            Date=table.Column<DateOnly>(type:"date",nullable:false),
            CreatedAt=table.Column<DateTime>(type:"timestamp with time zone",nullable:false),
            Status=table.Column<string>(type:"character varying(20)",maxLength:20,nullable:false),
            ProductName=table.Column<string>(type:"character varying(200)",maxLength:200,nullable:false),
            CustomerName=table.Column<string>(type:"character varying(200)",maxLength:200,nullable:false)
        },constraints:table=>
        {
            table.PrimaryKey("PK_salon_waitlist",x=>x.Id);
            table.ForeignKey("FK_salon_waitlist_tenants_TenantId",x=>x.TenantId,"tenants","Id",onDelete:ReferentialAction.Restrict);
            table.ForeignKey("FK_salon_waitlist_outlets_OutletId",x=>x.OutletId,"outlets","Id",onDelete:ReferentialAction.Restrict);
            table.ForeignKey("FK_salon_waitlist_products_ProductId",x=>x.ProductId,"products","Id",onDelete:ReferentialAction.Restrict);
            table.ForeignKey("FK_salon_waitlist_customers_CustomerId",x=>x.CustomerId,"customers","Id",onDelete:ReferentialAction.Restrict);
            table.ForeignKey("FK_salon_waitlist_users_CreatedBy",x=>x.CreatedBy,"users","Id",onDelete:ReferentialAction.Restrict);
            table.ForeignKey("FK_salon_waitlist_salon_appointments_AppointmentId",x=>x.AppointmentId,"salon_appointments","Id",onDelete:ReferentialAction.Restrict);
            table.CheckConstraint("CK_salon_waitlist_status","\"Status\" IN ('waiting','cancelled','booked')");
            table.CheckConstraint("CK_salon_waitlist_link","(\"Status\" = 'booked') = (\"AppointmentId\" IS NOT NULL)");
        });
        foreach(var key in new[]{"OutletId","ProductId","CustomerId","CreatedBy"})
            migrationBuilder.CreateIndex("IX_salon_waitlist_"+key,"salon_waitlist",key);
        migrationBuilder.CreateIndex("IX_salon_waitlist_AppointmentId","salon_waitlist","AppointmentId",unique:true);
        migrationBuilder.CreateIndex("IX_salon_waitlist_TenantId_RequestId","salon_waitlist",new[]{"TenantId","RequestId"},unique:true);
        migrationBuilder.CreateIndex("IX_salon_waitlist_TenantId_OutletId_Date_CustomerId_ProductId","salon_waitlist",new[]{"TenantId","OutletId","Date","CustomerId","ProductId"},unique:true,filter:"\"Status\" = 'waiting'");
        migrationBuilder.CreateIndex("IX_salon_waitlist_TenantId_OutletId_Date_Status_CreatedAt","salon_waitlist",new[]{"TenantId","OutletId","Date","Status","CreatedAt"});
    }
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$ BEGIN
              IF EXISTS (SELECT 1 FROM salon_waitlist) THEN
                RAISE EXCEPTION 'Salon waitlist history exists; use compatible forward migration.';
              END IF;
            END $$;
            """);
        migrationBuilder.DropTable("salon_waitlist");
    }
}
