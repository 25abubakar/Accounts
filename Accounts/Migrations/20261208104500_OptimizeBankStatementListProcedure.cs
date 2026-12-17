using System.Reflection;
using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("20261208104500_OptimizeBankStatementListProcedure")]
public sealed class OptimizeBankStatementListProcedure : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE object_id = OBJECT_ID(N'dbo.RoznamchaEntries')
      AND name = N'IX_RoznamchaEntries_Tenant_BankLtRef')
BEGIN
    CREATE NONCLUSTERED INDEX IX_RoznamchaEntries_Tenant_BankLtRef
    ON dbo.RoznamchaEntries (TenantId, BankLtRef, Id DESC)
    INCLUDE (Ref)
    WHERE IsDeleted = 0 AND BankLtRef IS NOT NULL;
END;
""");

        ApplySql(migrationBuilder, "Accounts.Sql.StoredProcedures.usp_Accounts_BankStatementList.sql");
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