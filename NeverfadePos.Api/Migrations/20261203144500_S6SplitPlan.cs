using Microsoft.EntityFrameworkCore.Migrations;
#nullable disable
namespace NeverfadePos.Api.Migrations;
public partial class S6SplitPlan : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<string>("SplitPlanJson", "restaurant_orders", type: "text", nullable: true);

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$ BEGIN
              IF EXISTS (SELECT 1 FROM restaurant_orders WHERE "SplitPlanJson" IS NOT NULL) THEN
                RAISE EXCEPTION 'Split plans exist; use compatible forward migration.';
              END IF;
            END $$;
            """);
        migrationBuilder.DropColumn("SplitPlanJson", "restaurant_orders");
    }
}
