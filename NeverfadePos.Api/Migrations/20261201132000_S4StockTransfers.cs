using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NeverfadePos.Api.Migrations;

public partial class S4StockTransfers : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(name: "stock_transfers", columns: table => new
        {
            Id = table.Column<Guid>(type: "uuid", nullable: false),
            CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
            TenantId = table.Column<Guid>(type: "uuid", nullable: false),
            RequestId = table.Column<Guid>(type: "uuid", nullable: false),
            SourceOutletId = table.Column<Guid>(type: "uuid", nullable: false),
            DestinationOutletId = table.Column<Guid>(type: "uuid", nullable: false),
            SentByUserId = table.Column<Guid>(type: "uuid", nullable: false),
            ReceivedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
            ReceivedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
            Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
            Reason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
            DiscrepancyReason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
        }, constraints: table =>
        {
            table.PrimaryKey("PK_stock_transfers", x => x.Id);
            table.CheckConstraint("CK_stock_transfers_outlets", "\"SourceOutletId\" <> \"DestinationOutletId\"");
            table.CheckConstraint("CK_stock_transfers_status", "\"Status\" IN ('in_transit','received','received_with_discrepancy')");
            table.ForeignKey(name: "FK_stock_transfers_tenants_TenantId", column: x => x.TenantId, principalTable: "tenants", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
            table.ForeignKey(name: "FK_stock_transfers_outlets_SourceOutletId", column: x => x.SourceOutletId, principalTable: "outlets", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
            table.ForeignKey(name: "FK_stock_transfers_outlets_DestinationOutletId", column: x => x.DestinationOutletId, principalTable: "outlets", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
        });
        migrationBuilder.CreateIndex(name: "IX_stock_transfers_SourceOutletId", table: "stock_transfers", column: "SourceOutletId");
        migrationBuilder.CreateIndex(name: "IX_stock_transfers_DestinationOutletId", table: "stock_transfers", column: "DestinationOutletId");
        migrationBuilder.CreateIndex(name: "IX_stock_transfers_TenantId_RequestId", table: "stock_transfers", columns: new[] { "TenantId", "RequestId" }, unique: true);
        migrationBuilder.CreateIndex(name: "IX_stock_transfers_TenantId_SourceOutletId_CreatedAt", table: "stock_transfers", columns: new[] { "TenantId", "SourceOutletId", "CreatedAt" });
        migrationBuilder.CreateIndex(name: "IX_stock_transfers_TenantId_DestinationOutletId_CreatedAt", table: "stock_transfers", columns: new[] { "TenantId", "DestinationOutletId", "CreatedAt" });
        migrationBuilder.CreateTable(name: "stock_transfer_lines", columns: table => new
        {
            Id = table.Column<Guid>(type: "uuid", nullable: false),
            CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
            TenantId = table.Column<Guid>(type: "uuid", nullable: false),
            StockTransferId = table.Column<Guid>(type: "uuid", nullable: false),
            ProductId = table.Column<Guid>(type: "uuid", nullable: false),
            ProductVariantId = table.Column<Guid>(type: "uuid", nullable: true),
            Sku = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
            Label = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
            SentQuantity = table.Column<int>(type: "integer", nullable: false),
            ReceivedQuantity = table.Column<int>(type: "integer", nullable: true),
        }, constraints: table =>
        {
            table.PrimaryKey("PK_stock_transfer_lines", x => x.Id);
            table.CheckConstraint("CK_stock_transfer_lines_qty", "\"SentQuantity\" > 0 AND (\"ReceivedQuantity\" IS NULL OR (\"ReceivedQuantity\" >= 0 AND \"ReceivedQuantity\" <= \"SentQuantity\"))");
            table.ForeignKey(name: "FK_stock_transfer_lines_tenants_TenantId", column: x => x.TenantId, principalTable: "tenants", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
            table.ForeignKey(name: "FK_stock_transfer_lines_stock_transfers_StockTransferId", column: x => x.StockTransferId, principalTable: "stock_transfers", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
            table.ForeignKey(name: "FK_stock_transfer_lines_products_ProductId", column: x => x.ProductId, principalTable: "products", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
            table.ForeignKey(name: "FK_stock_transfer_lines_product_variants_ProductVariantId", column: x => x.ProductVariantId, principalTable: "product_variants", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
        });
        migrationBuilder.CreateIndex(name: "IX_stock_transfer_lines_TenantId", table: "stock_transfer_lines", column: "TenantId");
        migrationBuilder.CreateIndex(name: "IX_stock_transfer_lines_ProductId", table: "stock_transfer_lines", column: "ProductId");
        migrationBuilder.CreateIndex(name: "IX_stock_transfer_lines_ProductVariantId", table: "stock_transfer_lines", column: "ProductVariantId");
        migrationBuilder.CreateIndex(name: "IX_stock_transfer_lines_StockTransferId_ProductId", table: "stock_transfer_lines", columns: new[] { "StockTransferId", "ProductId" }, unique: true, filter: "\"ProductVariantId\" IS NULL");
        migrationBuilder.CreateIndex(name: "IX_stock_transfer_lines_StockTransferId_ProductId_ProductVaria~", table: "stock_transfer_lines", columns: new[] { "StockTransferId", "ProductId", "ProductVariantId" }, unique: true, filter: "\"ProductVariantId\" IS NOT NULL");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable("stock_transfer_lines");
        migrationBuilder.DropTable("stock_transfers");
    }
}
