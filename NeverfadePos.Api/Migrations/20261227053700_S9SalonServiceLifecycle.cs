using System;
using Microsoft.EntityFrameworkCore.Migrations;
#nullable disable
namespace NeverfadePos.Api.Migrations;
public partial class S9SalonServiceLifecycle : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>("ActualStartUtc","salon_appointments",type:"timestamp with time zone",nullable:true);
        migrationBuilder.AddColumn<DateTime>("ActualEndUtc","salon_appointments",type:"timestamp with time zone",nullable:true);
        migrationBuilder.DropCheckConstraint("CK_salon_appointment_status","salon_appointments");
        migrationBuilder.AddCheckConstraint("CK_salon_appointment_status","salon_appointments","\"Status\" IN ('booked','cancelled','rescheduled','in_service','completed')");
    }
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$ BEGIN
              IF EXISTS (SELECT 1 FROM salon_appointments WHERE "ActualStartUtc" IS NOT NULL OR "ActualEndUtc" IS NOT NULL OR "Status" IN ('in_service','completed')) THEN
                RAISE EXCEPTION 'Service history exists; use forward migration.';
              END IF;
            END $$;
            """);
        migrationBuilder.DropCheckConstraint("CK_salon_appointment_status","salon_appointments");
        migrationBuilder.AddCheckConstraint("CK_salon_appointment_status","salon_appointments","\"Status\" IN ('booked','cancelled','rescheduled')");
        migrationBuilder.DropColumn("ActualStartUtc","salon_appointments");
        migrationBuilder.DropColumn("ActualEndUtc","salon_appointments");
    }
}
