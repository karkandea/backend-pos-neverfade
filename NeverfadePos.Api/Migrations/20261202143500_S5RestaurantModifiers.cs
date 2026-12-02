using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable
namespace NeverfadePos.Api.Migrations;

public partial class S5RestaurantModifiers : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>("RestaurantModifiersJson", "products", type: "text", nullable: true);
        migrationBuilder.AddColumn<string>("ModifiersJson", "restaurant_order_items", type: "text", nullable: true);
    }
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$ BEGIN
              IF EXISTS (SELECT 1 FROM restaurant_order_items WHERE "ModifiersJson" IS NOT NULL)
                OR EXISTS (SELECT 1 FROM products WHERE "RestaurantModifiersJson" IS NOT NULL) THEN
                RAISE EXCEPTION 'Modifier history/configuration exists; use a compatible forward migration.';
              END IF;
            END $$;
            """);
        migrationBuilder.DropColumn("ModifiersJson", "restaurant_order_items");
        migrationBuilder.DropColumn("RestaurantModifiersJson", "products");
    }
}
