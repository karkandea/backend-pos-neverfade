using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NeverfadePos.Api.Migrations
{
    /// <inheritdoc />
    public partial class S1PrivilegedPriceOverride : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_transaction_items_TransactionId",
                table: "transaction_items");

            migrationBuilder.AddColumn<string>(
                name: "PriceSource",
                table: "transaction_items",
                type: "character varying(24)",
                maxLength: 24,
                nullable: false,
                defaultValue: "legacy");

            migrationBuilder.AddColumn<decimal>(
                name: "ReferenceUnitPrice",
                table: "transaction_items",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.Sql("UPDATE transaction_items SET \"ReferenceUnitPrice\" = \"HargaJual\" WHERE \"ReferenceUnitPrice\" = 0;");

            migrationBuilder.AddColumn<string>(
                name: "RetailPriceOverrideAllowedRolesJson",
                table: "settings",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "[\"owner\"]");

            migrationBuilder.AddColumn<bool>(
                name: "RetailPriceOverrideEnabled",
                table: "settings",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.CreateTable(
                name: "price_adjustments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    QuoteId = table.Column<Guid>(type: "uuid", nullable: false),
                    LineKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    QuoteVersion = table.Column<Guid>(type: "uuid", nullable: false),
                    ActorUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    TransactionId = table.Column<Guid>(type: "uuid", nullable: true),
                    TransactionItemId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReferenceUnitPrice = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    PreviousUnitPrice = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    AdjustedUnitPrice = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Reason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    InternalNote = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false, defaultValue: ""),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_price_adjustments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_price_adjustments_sale_quotes_QuoteId",
                        column: x => x.QuoteId,
                        principalTable: "sale_quotes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_price_adjustments_tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_price_adjustments_transaction_items_TransactionItemId",
                        column: x => x.TransactionItemId,
                        principalTable: "transaction_items",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_price_adjustments_transactions_TransactionId",
                        column: x => x.TransactionId,
                        principalTable: "transactions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_price_adjustments_users_ActorUserId",
                        column: x => x.ActorUserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_price_adjustments_ActorUserId",
                table: "price_adjustments",
                column: "ActorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_price_adjustments_QuoteId",
                table: "price_adjustments",
                column: "QuoteId");

            migrationBuilder.CreateIndex(
                name: "IX_price_adjustments_TenantId_QuoteId_LineKey",
                table: "price_adjustments",
                columns: new[] { "TenantId", "QuoteId", "LineKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_price_adjustments_TransactionId",
                table: "price_adjustments",
                column: "TransactionId");

            migrationBuilder.CreateIndex(
                name: "IX_price_adjustments_TransactionItemId",
                table: "price_adjustments",
                column: "TransactionItemId",
                unique: true,
                filter: "\"TransactionItemId\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "price_adjustments");

            migrationBuilder.DropColumn(
                name: "PriceSource",
                table: "transaction_items");

            migrationBuilder.DropColumn(
                name: "ReferenceUnitPrice",
                table: "transaction_items");

            migrationBuilder.DropColumn(
                name: "RetailPriceOverrideAllowedRolesJson",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "RetailPriceOverrideEnabled",
                table: "settings");

            migrationBuilder.CreateIndex(
                name: "IX_transaction_items_TransactionId",
                table: "transaction_items",
                column: "TransactionId");
        }
    }
}
