using Microsoft.EntityFrameworkCore.Migrations;
#nullable disable
namespace NeverfadePos.Api.Migrations;
public partial class S7LaundrySettlement : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<decimal>("PriorDepositAmount","transactions",type:"numeric(18,2)",precision:18,scale:2,nullable:false,defaultValue:0m);
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$ BEGIN
              IF EXISTS (SELECT 1 FROM transactions WHERE "PriorDepositAmount" <> 0) THEN
                RAISE EXCEPTION 'Laundry settlement history exists; use compatible forward migration.';
              END IF;
            END $$;
            """);
        migrationBuilder.DropColumn("PriorDepositAmount","transactions");
    }
}
