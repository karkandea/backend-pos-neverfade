using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NeverfadePos.Api.Migrations;

public partial class S1PriceLevelBelowMinimum : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "AllowBelowMinimum",
            table: "price_levels",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        // Preserve the manual-below-minimum behavior already used by existing tiers.
        // New tiers default to false and require an explicit owner choice.
        migrationBuilder.Sql(
            "UPDATE price_levels SET \"AllowBelowMinimum\" = TRUE;");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "AllowBelowMinimum",
            table: "price_levels");
    }
}
