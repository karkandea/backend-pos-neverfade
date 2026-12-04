using Microsoft.EntityFrameworkCore.Migrations;
#nullable disable
namespace NeverfadePos.Api.Migrations;
public partial class S7LaundryCalendar : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>("LaundryCalendarJson", "outlets", type: "text", nullable: true);
        migrationBuilder.AddColumn<string>("ServicePlanJson", "laundry_work_orders", type: "text", nullable: true);
    }
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$ BEGIN
              IF EXISTS (SELECT 1 FROM laundry_work_orders WHERE "ServicePlanJson" IS NOT NULL)
                OR EXISTS (SELECT 1 FROM outlets WHERE "LaundryCalendarJson" IS NOT NULL) THEN
                RAISE EXCEPTION 'Laundry calendar history exists; use compatible forward migration.';
              END IF;
            END $$;
            """);
        migrationBuilder.DropColumn("ServicePlanJson", "laundry_work_orders");
        migrationBuilder.DropColumn("LaundryCalendarJson", "outlets");
    }
}
