using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261113153000_PreserveLegacyReportFilterDisplayValues")]
public sealed class PreserveLegacyReportFilterDisplayValues : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        foreach (var table in new[] { "AccountsReportFilterAccounts", "AccountsReportFilterSubAccounts" })
        {
            migrationBuilder.AddColumn<int>(name: "LegacyCategoryId", table: table, type: "int", nullable: true);
            migrationBuilder.AddColumn<string>(name: "LegacyAccountName", table: table, type: "nvarchar(200)", maxLength: 200, nullable: true);
            migrationBuilder.AddColumn<string>(name: "LegacyAccountNumber", table: table, type: "nvarchar(80)", maxLength: 80, nullable: true);
            migrationBuilder.AddColumn<string>(name: "LegacyCategoryName", table: table, type: "nvarchar(160)", maxLength: 160, nullable: true);
        }
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        foreach (var table in new[] { "AccountsReportFilterAccounts", "AccountsReportFilterSubAccounts" })
        {
            migrationBuilder.DropColumn(name: "LegacyCategoryId", table: table);
            migrationBuilder.DropColumn(name: "LegacyAccountName", table: table);
            migrationBuilder.DropColumn(name: "LegacyAccountNumber", table: table);
            migrationBuilder.DropColumn(name: "LegacyCategoryName", table: table);
        }
    }
}
