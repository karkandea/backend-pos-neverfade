using System;
using Microsoft.EntityFrameworkCore.Migrations;
#nullable disable
namespace NeverfadePos.Api.Migrations;
public partial class S9SalonCheckout : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>("TransactionId","salon_appointments",type:"uuid",nullable:true);
        migrationBuilder.AddColumn<string>("CheckoutJson","salon_appointments",type:"text",nullable:true);
        migrationBuilder.CreateIndex("IX_salon_appointments_TransactionId","salon_appointments","TransactionId",unique:true);
        migrationBuilder.AddForeignKey("FK_salon_appointments_transactions_TransactionId","salon_appointments","TransactionId","transactions",principalColumn:"Id",onDelete:ReferentialAction.Restrict);
    }
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$ BEGIN
              IF EXISTS (SELECT 1 FROM salon_appointments WHERE "TransactionId" IS NOT NULL OR "CheckoutJson" IS NOT NULL) THEN
                RAISE EXCEPTION 'Checkout history exists; use forward migration.';
              END IF;
            END $$;
            """);
        migrationBuilder.DropForeignKey("FK_salon_appointments_transactions_TransactionId","salon_appointments");
        migrationBuilder.DropIndex("IX_salon_appointments_TransactionId","salon_appointments");
        migrationBuilder.DropColumn("TransactionId","salon_appointments");
        migrationBuilder.DropColumn("CheckoutJson","salon_appointments");
    }
}
