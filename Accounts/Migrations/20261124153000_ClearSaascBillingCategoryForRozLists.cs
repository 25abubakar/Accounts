using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261124153000_ClearSaascBillingCategoryForRozLists")]
public sealed class ClearSaascBillingCategoryForRozLists : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Tenant 3 (legacy org 204 / SAASC) payment roz lists all voucher categories like LTAccount.
        // BillingCategoryId is used by billing workflows only, not to hide general payment rows.
        migrationBuilder.Sql("""
            UPDATE dbo.AccountsModuleSettings
            SET BillingCategoryId = NULL
            WHERE TenantId = 3 AND BillingCategoryId IS NOT NULL;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            UPDATE dbo.AccountsModuleSettings
            SET BillingCategoryId = 37
            WHERE TenantId = 3 AND BillingCategoryId IS NULL;
            """);
    }
}