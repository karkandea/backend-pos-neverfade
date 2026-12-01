using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable
namespace NeverfadePos.Api.Migrations;

public partial class S4NotificationConsent : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<Guid>("ConsentRecordId", "notification_outbox", type: "uuid", nullable: true);
    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn("ConsentRecordId", "notification_outbox");
}
