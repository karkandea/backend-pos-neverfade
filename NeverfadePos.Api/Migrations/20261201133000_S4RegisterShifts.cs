using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NeverfadePos.Api.Migrations;

public partial class S4RegisterShifts : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(name: "register_shifts", columns: table => new
        {
            Id = table.Column<Guid>(type: "uuid", nullable: false),
            CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
            TenantId = table.Column<Guid>(type: "uuid", nullable: false),
            OutletId = table.Column<Guid>(type: "uuid", nullable: false),
            CashierId = table.Column<Guid>(type: "uuid", nullable: false),
            OpenRequestId = table.Column<Guid>(type: "uuid", nullable: false),
            OpeningCash = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
            ClosedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
            ClosedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
            ExpectedCash = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
            ActualCash = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
            Difference = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
            CloseReason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
        }, constraints: table =>
        {
            table.PrimaryKey("PK_register_shifts", x => x.Id);
            table.CheckConstraint("CK_register_shifts_opening", "\"OpeningCash\" >= 0");
            table.CheckConstraint("CK_register_shifts_close", "(\"ClosedAt\" IS NULL AND \"ActualCash\" IS NULL AND \"ExpectedCash\" IS NULL AND \"Difference\" IS NULL AND \"ClosedByUserId\" IS NULL) OR (\"ClosedAt\" IS NOT NULL AND \"ActualCash\" >= 0 AND \"ActualCash\" IS NOT NULL AND \"ExpectedCash\" IS NOT NULL AND \"Difference\" = \"ActualCash\" - \"ExpectedCash\" AND \"Difference\" IS NOT NULL AND \"ClosedByUserId\" IS NOT NULL)");
            table.ForeignKey(name: "FK_register_shifts_tenants_TenantId", column: x => x.TenantId, principalTable: "tenants", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
            table.ForeignKey(name: "FK_register_shifts_outlets_OutletId", column: x => x.OutletId, principalTable: "outlets", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
        });
        migrationBuilder.CreateIndex(name: "IX_register_shifts_OutletId", table: "register_shifts", column: "OutletId");
        migrationBuilder.CreateIndex(name: "IX_register_shifts_TenantId_OpenRequestId", table: "register_shifts", columns: new[] { "TenantId", "OpenRequestId" }, unique: true);
        migrationBuilder.CreateIndex(name: "IX_register_shifts_TenantId_OutletId_CashierId", table: "register_shifts", columns: new[] { "TenantId", "OutletId", "CashierId" }, unique: true, filter: "\"ClosedAt\" IS NULL");
        migrationBuilder.CreateIndex(name: "IX_register_shifts_TenantId_OutletId_CreatedAt", table: "register_shifts", columns: new[] { "TenantId", "OutletId", "CreatedAt" });
        migrationBuilder.CreateTable(name: "cash_movements", columns: table => new
        {
            Id = table.Column<Guid>(type: "uuid", nullable: false),
            CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
            TenantId = table.Column<Guid>(type: "uuid", nullable: false),
            RegisterShiftId = table.Column<Guid>(type: "uuid", nullable: false),
            RequestId = table.Column<Guid>(type: "uuid", nullable: false),
            ActorUserId = table.Column<Guid>(type: "uuid", nullable: false),
            Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
            Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
            Reason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
            TransactionId = table.Column<Guid>(type: "uuid", nullable: true),
            RetailReturnId = table.Column<Guid>(type: "uuid", nullable: true),
        }, constraints: table =>
        {
            table.PrimaryKey("PK_cash_movements", x => x.Id);
            table.CheckConstraint("CK_cash_movements_amount", "\"Amount\" > 0");
            table.CheckConstraint("CK_cash_movements_kind", "(\"Kind\" = 'sale' AND \"TransactionId\" IS NOT NULL AND \"RetailReturnId\" IS NULL) OR (\"Kind\" = 'refund' AND \"RetailReturnId\" IS NOT NULL AND \"TransactionId\" IS NULL) OR (\"Kind\" IN ('cash_in','cash_out') AND \"TransactionId\" IS NULL AND \"RetailReturnId\" IS NULL)");
            table.ForeignKey(name: "FK_cash_movements_tenants_TenantId", column: x => x.TenantId, principalTable: "tenants", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
            table.ForeignKey(name: "FK_cash_movements_register_shifts_RegisterShiftId", column: x => x.RegisterShiftId, principalTable: "register_shifts", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
            table.ForeignKey(name: "FK_cash_movements_transactions_TransactionId", column: x => x.TransactionId, principalTable: "transactions", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
            table.ForeignKey(name: "FK_cash_movements_retail_returns_RetailReturnId", column: x => x.RetailReturnId, principalTable: "retail_returns", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
        });
        migrationBuilder.CreateIndex(name: "IX_cash_movements_RegisterShiftId", table: "cash_movements", column: "RegisterShiftId");
        migrationBuilder.CreateIndex(name: "IX_cash_movements_TenantId_RequestId", table: "cash_movements", columns: new[] { "TenantId", "RequestId" }, unique: true);
        migrationBuilder.CreateIndex(name: "IX_cash_movements_TransactionId", table: "cash_movements", column: "TransactionId", unique: true, filter: "\"TransactionId\" IS NOT NULL");
        migrationBuilder.CreateIndex(name: "IX_cash_movements_RetailReturnId", table: "cash_movements", column: "RetailReturnId", unique: true, filter: "\"RetailReturnId\" IS NOT NULL");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable("cash_movements");
        migrationBuilder.DropTable("register_shifts");
    }
}
