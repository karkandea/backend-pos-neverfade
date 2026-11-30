using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NeverfadePos.Api.Migrations;

public partial class S1StableSaleLineKey : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "LineKey",
            table: "transaction_items",
            type: "character varying(64)",
            maxLength: 64,
            nullable: false,
            defaultValue: "");

        migrationBuilder.CreateIndex(
            name: "IX_transaction_items_TransactionId_LineKey",
            table: "transaction_items",
            columns: new[] { "TransactionId", "LineKey" },
            unique: true,
            filter: "\"LineKey\" <> ''");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_transaction_items_TransactionId_LineKey",
            table: "transaction_items");

        migrationBuilder.DropColumn(
            name: "LineKey",
            table: "transaction_items");
    }
}
