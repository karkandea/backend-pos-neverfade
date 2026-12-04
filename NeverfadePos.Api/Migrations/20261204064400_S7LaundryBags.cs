using Microsoft.EntityFrameworkCore.Migrations;
#nullable disable
namespace NeverfadePos.Api.Migrations;
public partial class S7LaundryBags : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<string>("BagsJson", "laundry_work_orders", type:"text", nullable:true);
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$ BEGIN
              IF EXISTS (SELECT 1 FROM laundry_work_orders WHERE "BagsJson" IS NOT NULL) THEN
                RAISE EXCEPTION 'Bag history exists; use compatible forward migration.';
              END IF;
            END $$;
            """);
        migrationBuilder.DropColumn("BagsJson", "laundry_work_orders");
    }
}
