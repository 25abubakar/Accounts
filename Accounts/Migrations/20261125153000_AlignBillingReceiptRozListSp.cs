using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Reflection;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261125153000_AlignBillingReceiptRozListSp")]
public sealed class AlignBillingReceiptRozListSp : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ApplySql(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Billing_ReceiptRoz_List.sql");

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

    private static void ApplySql(MigrationBuilder migrationBuilder, string resourceName)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Missing embedded SQL resource: {resourceName}");
        using var reader = new StreamReader(stream);
        var sql = reader.ReadToEnd();
        foreach (var batch in System.Text.RegularExpressions.Regex.Split(
                     sql, @"^\s*GO\s*$",
                     System.Text.RegularExpressions.RegexOptions.Multiline |
                     System.Text.RegularExpressions.RegexOptions.IgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(batch)) migrationBuilder.Sql(batch);
        }
    }
}