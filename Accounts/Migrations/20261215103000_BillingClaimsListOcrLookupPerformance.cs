using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Reflection;

#nullable disable
namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261215103000_BillingClaimsListOcrLookupPerformance")]
public sealed class BillingClaimsListOcrLookupPerformance : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE object_id = OBJECT_ID(N'dbo.tblUploadedOcrEobRecords')
      AND name = N'IX_tblUploadedOcrEobRecords_CheckEft_Created')
BEGIN
    CREATE NONCLUSTERED INDEX IX_tblUploadedOcrEobRecords_CheckEft_Created
        ON dbo.tblUploadedOcrEobRecords (Check_EFT)
        INCLUDE (CreatedDate, Id)
        WHERE Check_EFT IS NOT NULL;
END
""");

        ApplyEmbeddedProcedure(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Billing_Claims_List.sql");
    }

    private static void ApplyEmbeddedProcedure(MigrationBuilder migrationBuilder, string resourceName)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Missing embedded SQL resource: {resourceName}");
        using var reader = new StreamReader(stream);
        var sql = reader.ReadToEnd();
        foreach (var batch in System.Text.RegularExpressions.Regex.Split(sql, @"^\s*GO\s*$",
                     System.Text.RegularExpressions.RegexOptions.Multiline |
                     System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            if (!string.IsNullOrWhiteSpace(batch)) migrationBuilder.Sql(batch);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
DROP INDEX IF EXISTS IX_tblUploadedOcrEobRecords_CheckEft_Created ON dbo.tblUploadedOcrEobRecords;
""");
    }
}