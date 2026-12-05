using Microsoft.EntityFrameworkCore.Migrations;
#nullable disable
namespace NeverfadePos.Api.Migrations;
public partial class S8SalonConfiguration : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<string>("SalonConfigurationJson","outlets",type:"text",nullable:true);
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$ BEGIN
              IF EXISTS (SELECT 1 FROM outlets WHERE "SalonConfigurationJson" IS NOT NULL) THEN
                RAISE EXCEPTION 'Salon configuration exists; use compatible forward migration.';
              END IF;
            END $$;
            """);
        migrationBuilder.DropColumn("SalonConfigurationJson","outlets");
    }
}
