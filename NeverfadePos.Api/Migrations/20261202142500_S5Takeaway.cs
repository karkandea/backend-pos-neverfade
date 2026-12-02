using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable
namespace NeverfadePos.Api.Migrations;

public partial class S5Takeaway : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>("OutletId", "restaurant_orders", type: "uuid", nullable: true);
        migrationBuilder.Sql("""
            UPDATE restaurant_orders o SET "OutletId" = t."OutletId"
            FROM restaurant_tables t WHERE o."TableId" = t."Id" AND o."TenantId" = t."TenantId";
            """);
        migrationBuilder.AlterColumn<Guid>("OutletId", "restaurant_orders", type: "uuid", nullable: false,
            oldClrType: typeof(Guid), oldType: "uuid", oldNullable: true);
        migrationBuilder.AlterColumn<Guid>("TableId", "restaurant_orders", type: "uuid", nullable: true,
            oldClrType: typeof(Guid), oldType: "uuid");
        migrationBuilder.AddColumn<Guid>("OpenRequestId", "restaurant_orders", type: "uuid", nullable: true);
        migrationBuilder.CreateIndex("IX_restaurant_orders_OutletId", "restaurant_orders", "OutletId");
        migrationBuilder.CreateIndex("IX_restaurant_orders_TenantId_OpenRequestId", "restaurant_orders",
            new[] {"TenantId", "OpenRequestId"}, unique: true, filter: "\"OpenRequestId\" IS NOT NULL");
        migrationBuilder.CreateIndex("IX_restaurant_orders_TenantId_OutletId_Status_CreatedAt", "restaurant_orders",
            new[] {"TenantId", "OutletId", "Status", "CreatedAt"});
        migrationBuilder.AddForeignKey("FK_restaurant_orders_outlets_OutletId", "restaurant_orders", "OutletId",
            "outlets", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Deliberately fail rather than invent a table or destroy takeaway history.
        migrationBuilder.Sql("""
            DO $$ BEGIN
              IF EXISTS (SELECT 1 FROM restaurant_orders WHERE "TableId" IS NULL) THEN
                RAISE EXCEPTION 'Takeaway history exists; use a compatible forward migration.';
              END IF;
            END $$;
            """);
        migrationBuilder.DropForeignKey("FK_restaurant_orders_outlets_OutletId", "restaurant_orders");
        migrationBuilder.DropIndex("IX_restaurant_orders_OutletId", "restaurant_orders");
        migrationBuilder.DropIndex("IX_restaurant_orders_TenantId_OpenRequestId", "restaurant_orders");
        migrationBuilder.DropIndex("IX_restaurant_orders_TenantId_OutletId_Status_CreatedAt", "restaurant_orders");
        migrationBuilder.DropColumn("OutletId", "restaurant_orders");
        migrationBuilder.DropColumn("OpenRequestId", "restaurant_orders");
        migrationBuilder.AlterColumn<Guid>("TableId", "restaurant_orders", type: "uuid", nullable: false,
            oldClrType: typeof(Guid), oldType: "uuid", oldNullable: true);
    }
}
