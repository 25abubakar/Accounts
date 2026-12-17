using Accounts.Data;
using Accounts.Migrations;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261214210000_FixSaleRoznamchaSettingProcQuotedIdentifier")]
public sealed class FixSaleRoznamchaSettingProcQuotedIdentifier : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(MigrationStoredProcedures.ExecutableBatch(SaleRoznamchaSql.SettingsListWithColorsProcedure));
        migrationBuilder.Sql(MigrationStoredProcedures.ExecutableBatch(SaleRoznamchaSql.SettingsSaveWithColorsProcedure));
        migrationBuilder.Sql(MigrationStoredProcedures.ExecutableBatch(SaleRoznamchaSql.SettingsDeactivateProcedure));
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}