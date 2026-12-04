using Microsoft.EntityFrameworkCore.Migrations;
#nullable disable
namespace NeverfadePos.Api.Migrations;
public partial class S7LaundryIntakeDetails : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>("IntakeCondition", "laundry_work_order_items", type:"character varying(500)", maxLength:500, nullable:true);
        migrationBuilder.AddColumn<bool>("IsPackageFee", "laundry_work_order_items", type:"boolean", nullable:false, defaultValue:false);
    }
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$ BEGIN
              IF EXISTS (SELECT 1 FROM laundry_work_order_items WHERE "IntakeCondition" IS NOT NULL OR "IsPackageFee") THEN
                RAISE EXCEPTION 'Laundry intake history exists; use compatible forward migration.';
              END IF;
            END $$;
            """);
        migrationBuilder.DropColumn("IntakeCondition", "laundry_work_order_items");
        migrationBuilder.DropColumn("IsPackageFee", "laundry_work_order_items");
    }
}
