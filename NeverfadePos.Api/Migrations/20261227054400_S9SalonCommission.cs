using Microsoft.EntityFrameworkCore.Migrations;
#nullable disable
namespace NeverfadePos.Api.Migrations;
public partial class S9SalonCommission : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<decimal>("CommissionPercentSnapshot","salon_appointments",type:"numeric(5,2)",nullable:true);
        migrationBuilder.AddColumn<decimal>("CommissionAmount","salon_appointments",type:"numeric(18,2)",nullable:true);
    }
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$ BEGIN
              IF EXISTS (SELECT 1 FROM salon_appointments WHERE "CommissionPercentSnapshot" IS NOT NULL OR "CommissionAmount" IS NOT NULL) THEN
                RAISE EXCEPTION 'Commission history exists; use forward migration.';
              END IF;
            END $$;
            """);
        migrationBuilder.DropColumn("CommissionAmount","salon_appointments");
        migrationBuilder.DropColumn("CommissionPercentSnapshot","salon_appointments");
    }
}
