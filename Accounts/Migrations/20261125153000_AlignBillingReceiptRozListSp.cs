using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261125153000_AlignBillingReceiptRozListSp")]
public sealed class AlignBillingReceiptRozListSp : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        MigrationStoredProcedures.Deploy(
            migrationBuilder,
            "Accounts.Sql.StoredProcedures.usp_Billing_ReceiptRoz_List.sql");

        migrationBuilder.Sql("""
            UPDATE s
            SET s.BillingCategoryId = c.Id
            FROM dbo.AccountsModuleSettings s
            INNER JOIN dbo.AccountsCategories c
                ON c.TenantId = s.TenantId
               AND c.IsActive = 1
               AND (LOWER(c.Name) = N'billing' OR LOWER(c.Code) = N'billing')
            WHERE s.BillingCategoryId IS NULL;
            """);
    }

}