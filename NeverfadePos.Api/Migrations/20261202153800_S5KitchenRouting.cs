using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable
namespace NeverfadePos.Api.Migrations;

public partial class S5KitchenRouting : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>("RestaurantStation", "products", type: "character varying(20)", maxLength: 20, nullable: true);
        migrationBuilder.AddColumn<string>("KitchenStation", "restaurant_order_items", type: "character varying(20)", maxLength: 20, nullable: true);
        migrationBuilder.AddColumn<int>("DispatchRevision", "restaurant_order_items", type: "integer", nullable: true);
    }
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$ BEGIN
              IF EXISTS (SELECT 1 FROM restaurant_order_items WHERE "DispatchRevision" IS NOT NULL OR "KitchenStation" IS NOT NULL)
                 OR EXISTS (SELECT 1 FROM products WHERE "RestaurantStation" IS NOT NULL) THEN
                RAISE EXCEPTION 'Kitchen routing history exists; use compatible forward migration.';
              END IF;
            END $$;
            """);
        migrationBuilder.DropColumn("DispatchRevision", "restaurant_order_items");
        migrationBuilder.DropColumn("KitchenStation", "restaurant_order_items");
        migrationBuilder.DropColumn("RestaurantStation", "products");
    }
}
