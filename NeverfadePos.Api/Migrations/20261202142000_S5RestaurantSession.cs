using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable
namespace NeverfadePos.Api.Migrations;

public partial class S5RestaurantSession : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>("GuestCount", "restaurant_orders", type: "integer", nullable: true);
        migrationBuilder.AddColumn<long>("Version", "restaurant_orders", type: "bigint", nullable: false, defaultValue: 1L);
    }
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn("Version", "restaurant_orders");
        migrationBuilder.DropColumn("GuestCount", "restaurant_orders");
    }
}
