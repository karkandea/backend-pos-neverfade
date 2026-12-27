using Microsoft.EntityFrameworkCore.Migrations;
#nullable disable
namespace NeverfadePos.Api.Migrations;
public partial class S8SalonReschedule : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(name:"CK_salon_appointment_status",table:"salon_appointments");
        migrationBuilder.AddCheckConstraint(name:"CK_salon_appointment_status",table:"salon_appointments",sql:"\"Status\" IN ('booked','cancelled','rescheduled')");
    }
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$ BEGIN
              IF EXISTS (SELECT 1 FROM salon_appointments WHERE "Status" = 'rescheduled') THEN
                RAISE EXCEPTION 'Reschedule history exists; use compatible forward migration.';
              END IF;
            END $$;
            """);
        migrationBuilder.DropCheckConstraint(name:"CK_salon_appointment_status",table:"salon_appointments");
        migrationBuilder.AddCheckConstraint(name:"CK_salon_appointment_status",table:"salon_appointments",sql:"\"Status\" IN ('booked','cancelled')");
    }
}
