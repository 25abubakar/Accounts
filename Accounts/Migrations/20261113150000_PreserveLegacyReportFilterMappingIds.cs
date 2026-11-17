using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261113150000_PreserveLegacyReportFilterMappingIds")]
public sealed class PreserveLegacyReportFilterMappingIds : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "LegacyId",
            table: "AccountsReportFilterAccounts",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "LegacyId",
            table: "AccountsReportFilterSubAccounts",
            type: "int",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_AccountsReportFilterAccounts_LegacyId",
            table: "AccountsReportFilterAccounts",
            column: "LegacyId");

        migrationBuilder.CreateIndex(
            name: "IX_AccountsReportFilterSubAccounts_LegacyId",
            table: "AccountsReportFilterSubAccounts",
            column: "LegacyId");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_AccountsReportFilterAccounts_LegacyId",
            table: "AccountsReportFilterAccounts");
        migrationBuilder.DropIndex(
            name: "IX_AccountsReportFilterSubAccounts_LegacyId",
            table: "AccountsReportFilterSubAccounts");
        migrationBuilder.DropColumn(name: "LegacyId", table: "AccountsReportFilterAccounts");
        migrationBuilder.DropColumn(name: "LegacyId", table: "AccountsReportFilterSubAccounts");
    }
}
