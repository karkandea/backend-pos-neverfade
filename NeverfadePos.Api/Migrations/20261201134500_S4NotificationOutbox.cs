using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NeverfadePos.Api.Migrations;

public partial class S4NotificationOutbox : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(name: "notification_outbox", columns: table => new
        {
            Id = table.Column<Guid>(type: "uuid", nullable: false),
            CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
            TenantId = table.Column<Guid>(type: "uuid", nullable: false),
            OutletId = table.Column<Guid>(type: "uuid", nullable: false),
            EventId = table.Column<Guid>(type: "uuid", nullable: false),
            ConsentActorId = table.Column<Guid>(type: "uuid", nullable: false),
            ConsentedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
            Template = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
            Recipient = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
            DeviceId = table.Column<string>(type: "character varying(220)", maxLength: 220, nullable: false),
            Message = table.Column<string>(type: "character varying(12000)", maxLength: 12000, nullable: false),
            State = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
            Attempts = table.Column<int>(type: "integer", nullable: false),
            NextAttemptAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
            UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
            ProviderMessageId = table.Column<string>(type: "character varying(220)", maxLength: 220, nullable: true),
            ErrorCode = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
        }, constraints: table =>
        {
            table.PrimaryKey("PK_notification_outbox", x => x.Id);
            table.CheckConstraint("CK_notification_outbox_state", "\"State\" IN ('queued','sending','retry','accepted','unknown','failed','delivered')");
            table.CheckConstraint("CK_notification_outbox_attempts", "\"Attempts\" >= 0");
            table.ForeignKey(name: "FK_notification_outbox_tenants_TenantId", column: x => x.TenantId, principalTable: "tenants", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
            table.ForeignKey(name: "FK_notification_outbox_outlets_OutletId", column: x => x.OutletId, principalTable: "outlets", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
        });
        migrationBuilder.CreateIndex(name: "IX_notification_outbox_OutletId", table: "notification_outbox", column: "OutletId");
        migrationBuilder.CreateIndex(name: "IX_notification_outbox_TenantId_EventId_Recipient_Template", table: "notification_outbox", columns: new[] { "TenantId", "EventId", "Recipient", "Template" }, unique: true);
        migrationBuilder.CreateIndex(name: "IX_notification_outbox_TenantId_State_NextAttemptAt", table: "notification_outbox", columns: new[] { "TenantId", "State", "NextAttemptAt" });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable("notification_outbox");
    }
}
