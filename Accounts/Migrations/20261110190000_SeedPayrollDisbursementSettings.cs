using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261110190000_SeedPayrollDisbursementSettings")]
public sealed class SeedPayrollDisbursementSettings : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            INSERT INTO dbo.AccountsModuleSettings (
                TenantId,
                DefaultFromAccountId,
                PayrollDisbursementFromAccountId,
                PayrollStaffAccountCategoryId,
                PayrollEntryStatusId)
            SELECT
                t.Id,
                pay.Id,
                pay.Id,
                staffCat.CategoryId,
                18
            FROM dbo.Tenants t
            CROSS APPLY (
                SELECT TOP (1) a.Id
                FROM dbo.AccountsChartAccounts a
                WHERE a.TenantId = t.Id
                  AND a.IsActive = 1
                  AND (a.Id = 37 OR a.AccountName LIKE N'%Pay Roll%')
                ORDER BY
                    CASE WHEN a.AccountName = N'Pay Roll' THEN 0 WHEN a.Id = 37 THEN 1 ELSE 2 END,
                    a.Id
            ) pay
            OUTER APPLY (
                SELECT TOP (1) c.Id AS CategoryId
                FROM dbo.AccountsCategories c
                WHERE c.TenantId = t.Id AND (c.Id = 14 OR c.Name LIKE N'%Staff%')
                ORDER BY CASE WHEN c.Id = 14 THEN 0 ELSE 1 END
            ) staffCat
            WHERE NOT EXISTS (
                SELECT 1 FROM dbo.AccountsModuleSettings s WHERE s.TenantId = t.Id);

            UPDATE dbo.AccountsModuleSettings
            SET PayrollDisbursementFromAccountId = COALESCE(PayrollDisbursementFromAccountId, DefaultFromAccountId),
                PayrollStaffAccountCategoryId = COALESCE(PayrollStaffAccountCategoryId, 14),
                PayrollEntryStatusId = COALESCE(PayrollEntryStatusId, 18)
            WHERE PayrollDisbursementFromAccountId IS NULL
               OR PayrollStaffAccountCategoryId IS NULL
               OR PayrollEntryStatusId IS NULL;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
