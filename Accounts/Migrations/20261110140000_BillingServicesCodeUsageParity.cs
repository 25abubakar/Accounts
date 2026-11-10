using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Reflection;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261110140000_BillingServicesCodeUsageParity")]
public sealed class BillingServicesCodeUsageParity : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
IF COL_LENGTH('dbo.tblApptCodes', 'ProcessDate') IS NULL
    ALTER TABLE dbo.tblApptCodes ADD ProcessDate datetime2 NULL;
IF COL_LENGTH('dbo.tblClaimCodeAmountDetails', 'RemovedAmount') IS NULL
    ALTER TABLE dbo.tblClaimCodeAmountDetails ADD RemovedAmount decimal(18,2) NULL;
IF COL_LENGTH('dbo.tblClaimCodeAmountDetails', 'InactiveDays') IS NULL
    ALTER TABLE dbo.tblClaimCodeAmountDetails ADD InactiveDays int NULL;
""");
        ApplySql(migrationBuilder, "Accounts.Sql.Views.BillingLegacyCompatibilityViews.sql");
        ApplySql(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Billing_CodeUsage_List.sql");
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

    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
