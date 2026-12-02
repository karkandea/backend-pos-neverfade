using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable
namespace NeverfadePos.Api.Migrations;

public partial class S5KitchenVoid : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>("VoidReason", "restaurant_order_items", type: "character varying(500)", maxLength: 500, nullable: true);
        migrationBuilder.AddColumn<string>("VoidPreviousStatus", "restaurant_order_items", type: "character varying(20)", maxLength: 20, nullable: true);
        migrationBuilder.AddColumn<DateTime>("VoidedAt", "restaurant_order_items", type: "timestamp with time zone", nullable: true);
        migrationBuilder.AddColumn<Guid>("VoidedBy", "restaurant_order_items", type: "uuid", nullable: true);
        migrationBuilder.AddColumn<DateTime>("VoidAcknowledgedAt", "restaurant_order_items", type: "timestamp with time zone", nullable: true);
        migrationBuilder.AddColumn<Guid>("VoidAcknowledgedBy", "restaurant_order_items", type: "uuid", nullable: true);
    }
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$ BEGIN
              IF EXISTS (SELECT 1 FROM restaurant_order_items WHERE "VoidedAt" IS NOT NULL) THEN
                RAISE EXCEPTION 'Void history exists; use compatible forward migration.';
              END IF;
            END $$;
            """);
        foreach (var name in new[] {"VoidAcknowledgedBy", "VoidAcknowledgedAt", "VoidedBy", "VoidedAt", "VoidPreviousStatus", "VoidReason"})
            migrationBuilder.DropColumn(name, "restaurant_order_items");
    }
}
